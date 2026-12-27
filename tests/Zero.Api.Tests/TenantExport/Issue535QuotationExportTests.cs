using System.Globalization;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Authorization;
using static Zero.Api.Tests.TenantExport.TenantExportTestBase;
using Issue1244Support = Zero.Api.Tests.Records.Issue1244Support;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 引用を医療機関の書き出し・取り込みの範囲に入れる（#535、リスクA。docs/specs/record-quotations.md 9節、11.1 の QT-13）の受入試験。実装より先に qa が書いた。
/// 運用者の手順（--export-tenant / --import-tenant）・HTTP の API・DB の表・書き出しのファイルだけを使う。危険事象は HZ-308（取り込みで別の患者・別の出所に結び付く）、HZ-529（値の文字が変わる）。
/// 場面の準備が検査結果の試験と同じなので、書き出しの土台でなく引用の試験の土台を継ぎ、書き出しの部品は TenantExportTestBase のものを使う。
///
/// 設計メモが決めていなくて推測した点（食い違えば、試験か設計メモのどちらかを直す）：
/// X1 規則の符号は 9.2・9.3 の「符号（案）」。出力は今の取り込みと同じ「規則 R 」の形。1つの細工に2つの規則が当たりうるものは、どちらでもよい形で書いた。
/// X2 形の版は「実装の時点の main の次」なので番号を固定しない。古い版は「今の版 − 1」（この変更だけが今の版で足した分、と見る）。
/// X3 重なりの試験：(1) と (2) の訂正が先に始まる向きと (3) は、本物のトランザクションを重ねる。(2) の保存が先に始まる向きは、保存の要求が先に始まるときに新しい版の ID を
///    まだ誰も知らず API では作れないので、同じ形になる行（引用の時刻が新しい版の記録の時刻より前）を、訂正の時刻をずらして作る。
/// </summary>
[Trait("Issue", "535")]
public sealed class Issue535QuotationExportTests : Records.Issue535QuotationTestBase, IAsyncLifetime
{
    private const string DraftFile = "records/record_draft_quotation.ndjson";
    private const string VersionFile = "records/record_version_quotation.ndjson";

    private readonly List<DirectoryInfo> _directories = [];
    private readonly List<TargetSite> _targets = [];

    public new ValueTask InitializeAsync() => base.InitializeAsync();

    public new async ValueTask DisposeAsync()
    {
        foreach (var target in _targets) await target.DisposeAsync();
        foreach (var directory in _directories)
        {
            try { directory.Delete(recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        await base.DisposeAsync();
    }

    // ---------- 書き出し・取り込みの部品 ----------

    private async Task<TargetSite> NewTargetAsync()
    {
        var root = new ZeroApiFactory();
        await root.InitializeAsync();
        var target = new TargetSite(root, Clock);
        _targets.Add(target);
        var (exit, output) = await RunAsync(root.Database, "", "--migrate");
        Assert.True(exit == 0, output);
        return target;
    }

    private async Task<string> ExportOkAsync(QCtx q)
    {
        var parent = Directory.CreateTempSubdirectory("zero-export-535-");
        _directories.Add(parent);
        var folder = Path.Combine(parent.FullName, "out");
        var (exit, output) = await RunAsync(Root.Database, "", "--export-tenant", q.S.Tenant.Code, folder);
        Assert.True(exit == 0, output);
        return folder;
    }

    private static Task<List<string>> QuoteRowsAsync(TestDatabase db, string table, Guid tenant) =>
        TextsAsync(db, $"SELECT (to_jsonb(x) - 'tenant_id')::text FROM {table} x WHERE x.tenant_id = @t ORDER BY 1", ("t", tenant));

    /// <summary>書き出して別の DB に取り込み、引用の行が元と同じであることを確かめる。取り込み先と書き出しを返す。</summary>
    private async Task<(TargetSite Target, string Folder)> RoundTripAsync(QCtx q)
    {
        var folder = await ExportOkAsync(q);
        var target = await NewTargetAsync();
        var (exit, output) = await TenantExportTestBase.ImportAsync(target, folder);
        Assert.True(exit == 0, $"正しい書き出しが取り込めない：{output}");
        foreach (var table in new[] { DraftTable, VersionTable })
            Assert.Equal(await QuoteRowsAsync(Root.Database, table, q.Tenant), await QuoteRowsAsync(target.Database, table, q.Tenant));
        return (target, folder);
    }

    /// <summary>細工した書き出しが、狙った規則で拒まれ、何も書かれず、出力に値・ID が出ないこと。</summary>
    private async Task AssertRefusedAsync(QCtx q, string folder, string[] rules, params string[] secrets)
    {
        var target = await NewTargetAsync();
        var (exit, output) = await TenantExportTestBase.ImportAsync(target, folder);
        Assert.True(exit != 0, "細工した書き出しが入った");
        Assert.True(rules.Any(rule => output.Contains($"規則 {rule} ", StringComparison.Ordinal)), $"{string.Join("・", rules)} のどれでもない理由で拒んだ：{output}");
        foreach (var secret in secrets) Assert.DoesNotContain(secret, IdentifierNoise.StripTimingFractions(output), StringComparison.OrdinalIgnoreCase);
        foreach (var table in new[] { DraftTable, VersionTable, "records.record_draft", "records.clinical_record", "patients.patient" })
            Assert.True((await TextsAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", q.Tenant))).Single() == "0", $"{table} に行が入った");
        Assert.Equal("0", (await TextsAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t AND status = 'active'", ("t", q.Tenant))).Single());
    }

    // ---------- 場面 ----------

    /// <summary>
    /// 場面の ID。
    /// 記録A（P1、E1）：体重・脈拍・HbA1c を引用し、脈拍を外して確定（版1）。検査会社の訂正の後、版2の HbA1c に引用し直した訂正を確定（版2）。
    /// 記録B（P1'、E2）：P1' の体重・HbA1c を引用して確定し、取消。記録C（P1、別の受付）：記録B の書き直し（引用なし）を確定。
    /// 記録D（P1'、別の受付）：P1' の体重・HbA1c を引用し、脈拍を外した、確定していない下書き（細工の対象）。
    /// </summary>
    private sealed record Scene(QCtx Q, Pre Pre, Pre TheirPre, string Report, string TheirReport, Src Pulse, Src Hba1cV1, Src TheirWeight, Src TheirPulse, Src TheirHba1c,
        string RecordC, string VersionC, string RecordD, string V1);

    private async Task<Scene> SeedAsync(string code = "kakuu-01", string name = "架空第一クリニック", int slot = 0)
    {
        var q = await QSetupAsync(code, name, slot);
        var pre = await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.0"), (Pulse, "72"));
        var theirPre = await PreinterviewAsync(q, q.P2, q.E2, (Weight, "87.3"), (Pulse, "64"));
        var report = await LabAsync(q, "Q-1", hba1c: "7.40");
        var theirReport = await LabAsync(q, "Q-2", person: 2, hba1c: "8.30");
        var (weight, pulse, hba1c) = (await MeasuredAsync(pre, Weight), await MeasuredAsync(pre, Pulse), await LabValueAsync(report));
        var (theirWeight, theirPulse, theirHba1c) = (await MeasuredAsync(theirPre, Weight), await MeasuredAsync(theirPre, Pulse), await LabValueAsync(theirReport));

        var (a, _) = await QuoteAsync(q.Doctor, await NewDraftAsync(q.Doctor, q.P1, q.E1), weight, pulse, hba1c);
        (a, _) = await QuoteAsync(q.Doctor, a, weight, hba1c);
        var v1 = await FinalizeOkAsync(q.Doctor, a);
        await CorrectLabAsync(q, "Q-1", hba1c: "7.10");
        a = await CorrectionDraftAsync(q.Doctor, a, v1);
        var saved = await ReadAsync(await SaveAsync(q.Doctor, a.RecordId, await QuoteBodyAsync(a, [weight, await LabValueAsync(report, version: 2)], correctionReason: "検査結果の訂正に合わせた（試験）")));
        await FinalizeOkAsync(q.Doctor, a with { Revision = (int)saved["revision"]! });

        var (b, _) = await QuoteAsync(q.Doctor, await NewDraftAsync(q.Doctor, q.P2, q.E2), theirWeight, theirHba1c);
        await VoidRecordAsync(q.Doctor, b, await FinalizeOkAsync(q.Doctor, b));
        var c = await RewriteAsync(q.Doctor, q.P1, await SecondEncounterAsync(q, q.P1), b.RecordId);
        var versionC = await FinalizeOkAsync(q.Doctor, c);

        var (d, _) = await QuoteAsync(q.Doctor, await NewDraftAsync(q.Doctor, q.P2, await SecondEncounterAsync(q, q.P2)), theirWeight, theirHba1c, theirPulse);
        await QuoteAsync(q.Doctor, d, theirWeight, theirHba1c);
        return new Scene(q, pre, theirPre, report, theirReport, pulse, hba1c, theirWeight, theirPulse, theirHba1c, c.RecordId, versionC, d.RecordId, v1);
    }

    // ---------- 往復 ----------

    [Fact]
    [Trait("Hazard", "HZ-308")]
    [Trait("Hazard", "HZ-529")]
    public async Task QT13_HZ308_HZ529_quotes_removed_quotes_correction_versions_and_a_rewritten_record_round_trip_unchanged()
    {
        var x = await SeedAsync();
        // 場面に、確かめたい行がある（場面の作り方の誤りを先に落とす）
        Assert.Equal(["0", "1"], (await TextsAsync(Root.Database, $"SELECT DISTINCT (removed_revision IS NOT NULL)::int FROM {DraftTable} WHERE tenant_id = @t", ("t", x.Q.Tenant))).Order());
        Assert.Equal(6, (await QuoteRowsAsync(Root.Database, VersionTable, x.Q.Tenant)).Count); // 記録A の版1・版2 と記録B

        var (target, folder) = await RoundTripAsync(x.Q);

        Assert.Contains(RowsOf(folder, VersionFile), r => (string?)r["valueText"] == "7.40");
        Assert.Contains(RowsOf(folder, VersionFile), r => (string?)r["valueText"] == "58.0");
        Assert.DoesNotContain(RowsOf(folder, DraftFile), r => (string?)r["recordId"] == x.RecordC);
        var files = ManifestOf(folder)["files"]!.AsArray();
        Assert.Contains(files, f => (string?)f!["path"] == DraftFile && (string?)f["itemType"] == DraftTable);
        Assert.Contains(files, f => (string?)f!["path"] == VersionFile && (string?)f["itemType"] == VersionTable);

        // 取り込み先でも、確定した版に後から引用を足せない（取り込みがトリガーを外したままにしない）
        await using var connection = new NpgsqlConnection(target.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var late = new NpgsqlCommand($"""
            INSERT INTO {VersionTable} SELECT * FROM jsonb_populate_record(NULL::{VersionTable},
              (SELECT to_jsonb(q) || jsonb_build_object('id', gen_random_uuid(), 'position', 90, 'source_id', @s::text) FROM {VersionTable} q WHERE q.version_id = @v AND q.source_kind = 'preinterview_measurement'))
            """, connection);
        late.Parameters.AddWithValue("s", x.Pulse.Id);
        late.Parameters.AddWithValue("v", Guid.Parse(x.V1));
        var refused = await Assert.ThrowsAsync<PostgresException>(() => late.ExecuteNonQueryAsync(Ct));
        Assert.StartsWith("ZR", refused.SqlState, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task QT13_the_export_of_one_clinic_has_no_quote_of_the_other_clinic()
    {
        var a = await SeedAsync();
        var b = await SeedAsync("kakuu-02", "架空第二クリニック", 50);

        var raw = RawOf(await ExportOkAsync(a.Q));

        Assert.Contains(a.TheirWeight.Id, raw, StringComparison.OrdinalIgnoreCase);
        foreach (var id in new[] { b.TheirWeight.Id, b.TheirHba1c.Id, b.RecordD, b.Q.P1, b.Q.P2 }) Assert.DoesNotContain(id, raw, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- 細工 ----------

    private const string PatientMismatch = "reference.patient_mismatch";
    private const string Missing = "reference.missing";

    [Theory]
    [Trait("Hazard", "HZ-308")]
    [InlineData("qx-a 引用の患者だけを別の患者に", PatientMismatch, "")]
    [InlineData("qx-b 予診の出所を別の患者の測定値に", PatientMismatch, Missing)]
    [InlineData("qx-b2 予診の出所と引用の患者をそろえて別の患者に", PatientMismatch, "")]
    [InlineData("qx-c 結び付けを別の患者のものに", "orders.quotation_link_mismatch", "")]
    [InlineData("qx-d 予診の写しの値", "records.quotation_snapshot_mismatch", "")]
    [InlineData("qx-d 予診の写しの単位", "records.quotation_snapshot_mismatch", "")]
    [InlineData("qx-d 予診の写しの測った日時", "records.quotation_snapshot_mismatch", "")]
    [InlineData("qx-d 検査結果の写しの値", "orders.quotation_snapshot_mismatch", "")]
    [InlineData("qx-d 検査結果の写しの項目の名前", "orders.quotation_snapshot_mismatch", "")]
    [InlineData("qx-d 検査結果の写しの採取日", "orders.quotation_snapshot_mismatch", "")]
    [InlineData("qx-e 項目が持ったことのない名前", "records.quotation_snapshot_mismatch", "")]
    [InlineData("検査結果の版の番号", "orders.quotation_source_mismatch", "")]
    [InlineData("検査結果の報告を別の患者のものに", "orders.quotation_source_mismatch", "orders.quotation_link_mismatch")]
    [InlineData("見つからない検査結果", Missing, "")]
    [InlineData("引用した人が書き手でない", "records.quotation_quoted_by_not_author", "")]
    [InlineData("足した revision が下書きより先", "records.quotation_revision_out_of_range", "")]
    [InlineData("外した revision が下書きより先", "records.quotation_revision_out_of_range", "")]
    [InlineData("同じ出所を2回", "value.duplicate", "")]
    public async Task QT13_HZ308_a_tampered_draft_quote_is_refused_by_its_rule_and_nothing_is_written(string tamper, string rule, string orRule)
    {
        var x = await SeedAsync();
        var folder = await ExportOkAsync(x.Q);
        var ourWeight = await MeasuredAsync(x.Pre, Weight);
        var (ourLink, theirRecordedBy) = ((await LiveLinkIdAsync(x.Report)).ToString(), x.Q.V.DoctorBStaff.StaffId.ToString());
        Rewrite(folder, DraftFile, rows =>
        {
            // 記録D（確定していない下書き）の、外していない引用だけを変える
            JsonObject Row(Src source) => rows.Single(r => (string?)r["recordId"] == x.RecordD && (string?)r["sourceId"] == source.Id && r["removedRevision"] is null);
            var (m, l) = (Row(x.TheirWeight), Row(x.TheirHba1c));
            switch (tamper)
            {
                case "qx-a 引用の患者だけを別の患者に": l["patientId"] = x.Q.P1; break;
                case "qx-b 予診の出所を別の患者の測定値に": m["sourceId"] = ourWeight.Id; m["preinterviewVersionId"] = x.Pre.VersionId; m["valueText"] = "58.0"; break;
                case "qx-b2 予診の出所と引用の患者をそろえて別の患者に":
                    m["sourceId"] = ourWeight.Id; m["preinterviewVersionId"] = x.Pre.VersionId; m["valueText"] = "58.0"; m["patientId"] = x.Q.P1; break;
                case "qx-c 結び付けを別の患者のものに": l["labLinkId"] = ourLink; break;
                case "qx-d 予診の写しの値": m["valueText"] = "78.3"; break;
                case "qx-d 予診の写しの単位": m["unit"] = "g"; break;
                case "qx-d 予診の写しの測った日時":
                    m["measuredAt"] = DateTimeOffset.Parse((string)m["measuredAt"]!, CultureInfo.InvariantCulture).AddDays(-1).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture); break;
                case "qx-d 検査結果の写しの値": l["valueText"] = "8.3"; break; // 末尾の 0 だけの違いも食い違い（HZ-529）
                case "qx-d 検査結果の写しの項目の名前": l["itemName"] = "空腹時血糖"; break;
                case "qx-d 検査結果の写しの採取日": l["collectedOn"] = x.Q.C.Today; break;
                case "qx-e 項目が持ったことのない名前": m["itemName"] = "架空の測定"; break;
                case "検査結果の版の番号": l["labResultVersion"] = 2; break;
                case "検査結果の報告を別の患者のものに": l["labReportId"] = x.Report; break;
                case "見つからない検査結果": l["sourceId"] = "00000000-0000-4000-8000-000000000535"; break;
                case "引用した人が書き手でない": m["quotedBy"] = theirRecordedBy; break;
                case "足した revision が下書きより先": m["addedRevision"] = 900; break;
                case "外した revision が下書きより先": m["removedRevision"] = 900; break;
                case "同じ出所を2回":
                    var copy = m.DeepClone().AsObject();
                    copy["id"] = "00000000-0000-4000-8000-000000000536";
                    copy["position"] = 50;
                    rows.Insert(rows.IndexOf(m) + 1, copy);
                    break;
                default: throw new InvalidOperationException(tamper);
            }

            return rows;
        });

        await AssertRefusedAsync(x.Q, folder, orRule.Length == 0 ? [rule] : [rule, orRule],
            ourWeight.Id, x.TheirWeight.Id, x.TheirHba1c.Id, ourLink, x.Q.P1, x.Q.P2, "87.3", "78.3", "8.30", "架空の測定", "00000000-0000-4000-8000-000000000535", "架空　太郎");
    }

    /// <summary>
    /// (QL2) の「結び付けの患者」の照らしだけを確かめる。qx-c は結び付けの報告も違うので、患者の照らしを外しても報告の照らしで拒まれる。
    /// ここでは同じ報告を P1' から P1 へ結び付け直し、P1 の引用の結び付けだけを、取り消した P1' の結び付けに替える（報告は同じで、患者だけが違う）。
    /// </summary>
    [Fact]
    [Trait("Hazard", "HZ-315")]
    [Trait("Hazard", "HZ-528")]
    public async Task QT13_HZ315_a_quote_pointing_to_the_cancelled_link_of_the_same_report_to_another_patient_is_refused()
    {
        var q = await QSetupAsync();
        var report = await LabAsync(q, "Q-1", person: 2, hba1c: "8.30");
        var theirLink = (await LiveLinkIdAsync(report)).ToString();
        await UnlinkOkAsync(q, report, q.P2);
        AssertSuccess(await LinkNoOrderAsync(q.C, report, q.P1, expectedLinkNo: 2, reason: "結び付けのやり直し（試験の理由）"));
        var ourLink = (await LiveLinkIdAsync(report)).ToString();
        await QuoteAsync(q.Doctor, await NewDraftAsync(q.Doctor, q.P1, q.E1), await LabValueAsync(report));
        var (_, folder) = await RoundTripAsync(q); // 細工の前は取り込める

        // 2つの結び付けは同じ報告のもので、患者だけが違う（場面の作り方の誤りを先に落とす）
        var links = RowsOf(folder, "orders/lab_result_link.ndjson").ToDictionary(r => (string)r["id"]!, r => ((string)r["reportId"]!, (string)r["patientId"]!));
        Assert.Equal((report, q.P2), links[theirLink]);
        Assert.Equal((report, q.P1), links[ourLink]);
        Rewrite(folder, DraftFile, rows =>
        {
            var row = Assert.Single(rows);
            Assert.Equal((ourLink, q.P1), ((string)row["labLinkId"]!, (string)row["patientId"]!));
            row["labLinkId"] = theirLink;
            return rows;
        });

        await AssertRefusedAsync(q, folder, ["orders.quotation_link_mismatch"], theirLink, ourLink, report, q.P1, q.P2, "8.30", "架空　太郎");
    }

    [Theory]
    [Trait("Hazard", "HZ-308")]
    [Trait("Hazard", "HZ-103")]
    [InlineData("qx-f 版の引用を下書きで外した出所に")]
    [InlineData("版の引用を1行減らす")]
    [InlineData("版の引用の番号")]
    [InlineData("版の引用の時刻")]
    public async Task QT13_HZ103_version_quotes_that_differ_from_the_finalized_draft_are_refused(string tamper)
    {
        var x = await SeedAsync();
        var folder = await ExportOkAsync(x.Q);
        Rewrite(folder, VersionFile, rows =>
        {
            var row = rows.Single(r => (string?)r["versionId"] == x.V1 && (string?)r["sourceKind"] == Measurement);
            switch (tamper)
            {
                // 写しも出所にそろえるので、当たるのは「確定した下書きの組と違う」だけ
                case "qx-f 版の引用を下書きで外した出所に": row["sourceId"] = x.Pulse.Id; row["itemName"] = "脈拍"; row["valueText"] = "72"; row["unit"] = "/min"; break;
                case "版の引用を1行減らす": rows.Remove(row); break;
                case "版の引用の番号": row["position"] = 60; break;
                default: row["quotedAt"] = DateTimeOffset.Parse((string)row["quotedAt"]!, CultureInfo.InvariantCulture).AddSeconds(-1).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture); break;
            }

            // 並べ方（versionId・position）を保つ
            return [.. rows.OrderBy(r => (string)r["versionId"]!, StringComparer.Ordinal).ThenBy(r => (int)r["position"]!)];
        });

        await AssertRefusedAsync(x.Q, folder, ["records.quotation_version_mismatch"], x.Pulse.Id, x.V1, "架空　太郎");
    }

    [Fact]
    [Trait("Hazard", "HZ-308")]
    [Trait("Hazard", "HZ-108")]
    public async Task QT13_HZ108_qx_g_quotes_of_the_voided_record_copied_into_the_rewritten_record_are_refused()
    {
        var x = await SeedAsync();
        var folder = await ExportOkAsync(x.Q);
        var quoteId = "00000000-0000-4000-8000-000000000537";
        // 記録D の P1' の HbA1c の引用を、記録C（P1' の記録を P1 へ書き直したもの）の下書きと版に写す。引用の患者は P1 にそろえる
        JsonObject? copied = null;
        Rewrite(folder, DraftFile, rows =>
        {
            copied = rows.Single(r => (string?)r["recordId"] == x.RecordD && (string?)r["sourceId"] == x.TheirHba1c.Id).DeepClone().AsObject();
            (copied["id"], copied["recordId"], copied["patientId"], copied["position"], copied["addedRevision"]) = (quoteId, x.RecordC, x.Q.P1, 1, 1);
            rows.Add(copied);
            return [.. rows.OrderBy(r => (string)r["recordId"]!, StringComparer.Ordinal).ThenBy(r => (int)r["versionNumber"]!).ThenBy(r => (int)r["attemptNumber"]!).ThenBy(r => (int)r["position"]!)];
        });
        Rewrite(folder, VersionFile, rows =>
        {
            var template = rows[0].DeepClone().AsObject();
            foreach (var key in template.Select(p => p.Key).ToList())
                if (copied!.ContainsKey(key)) template[key] = copied[key]?.DeepClone();
            template["versionId"] = x.VersionC;
            rows.Add(template);
            return [.. rows.OrderBy(r => (string)r["versionId"]!, StringComparer.Ordinal).ThenBy(r => (int)r["position"]!)];
        });

        await AssertRefusedAsync(x.Q, folder, ["records.quotation_copied_by_rewrite"], x.TheirHba1c.Id, "8.30", x.Q.P2);
    }

    /// <summary>
    /// 取り違えを正しく直した医療機関の書き出しが取り込める（PR #1016 のレビューの必須。実装者が足した）。検査結果の値の ID は、報告を別の患者へ結び付け直しても変わらないので、
    /// 書き直しの記録が、写す元と同じ値を（自分の患者の結び付けで）正しく引用しうる。P1 の検査を P1' に結び付けて引用・確定 → 結び付けを直す → 記録を取消して P1 へ書き直す → 引用する。
    /// 同じ場面で、引用の結び付けまで写す元のもの（P1' の取り消した結び付け）にした細工は拒む。
    /// </summary>
    [Fact]
    [Trait("Hazard", "HZ-315")]
    [Trait("Hazard", "HZ-108")]
    public async Task QT13_HZ315_a_rewritten_record_quoting_the_same_result_after_the_report_was_relinked_to_its_own_patient_round_trips()
    {
        var q = await QSetupAsync();
        var report = await LabAsync(q, "Q-1", person: 2);
        var hba1c = await LabValueAsync(report);
        var theirLink = (await LiveLinkIdAsync(report)).ToString();
        var (wrong, _) = await QuoteAsync(q.Doctor, await NewDraftAsync(q.Doctor, q.P2, q.E2), hba1c);
        var wrongVersion = await FinalizeOkAsync(q.Doctor, wrong);
        await UnlinkOkAsync(q, report, q.P2);
        AssertSuccess(await LinkNoOrderAsync(q.C, report, q.P1, expectedLinkNo: 2, reason: "結び付けのやり直し（試験の理由）"));
        await VoidRecordAsync(q.Doctor, wrong, wrongVersion);
        var (right, _) = await QuoteAsync(q.Doctor, await RewriteAsync(q.Doctor, q.P1, q.E1, wrong.RecordId), hba1c);

        await RoundTripAsync(q); // 確定の前（下書きの引用だけ）でも入る
        await FinalizeOkAsync(q.Doctor, right);
        var (_, folder) = await RoundTripAsync(q);

        // 2つの記録の引用は同じ値を指し、結び付けだけが違う（場面の作り方の誤りを見つける）
        var rows = RowsOf(folder, DraftFile).ToDictionary(r => (string)r["recordId"]!);
        Assert.Equal([hba1c.Id, hba1c.Id], new[] { wrong.RecordId, right.RecordId }.Select(r => (string)rows[r]["sourceId"]!));
        Assert.Equal(theirLink, (string)rows[wrong.RecordId]["labLinkId"]!);
        var ourLink = (string)rows[right.RecordId]["labLinkId"]!;
        Assert.NotEqual(theirLink, ourLink);

        Rewrite(folder, DraftFile, all =>
        {
            all.Single(r => (string?)r["recordId"] == right.RecordId)["labLinkId"] = theirLink;
            return all;
        });
        await AssertRefusedAsync(q, folder, ["records.quotation_copied_by_rewrite"], hba1c.Id, theirLink, ourLink, q.P1, q.P2, "7.40", "架空　太郎");
    }

    [Fact]
    public async Task QT13_the_guarantee_stops_there_a_quote_moved_to_an_older_value_of_the_same_patient_comes_in_and_is_marked_superseded_when_read()
    {
        // 設計メモ 3.3・9.3 の「保証しない」：同じ患者の古い版の値に、写しごとそろえたものは入る（知られた残り）。ここで固定し、黙って変わらないようにする
        var x = await SeedAsync();
        await CorrectLabAsync(x.Q, "Q-2", person: 2, hba1c: "8.10"); // 記録D の引用は古い版（版1）のまま
        await RoundTripAsync(x.Q);
        var list = await ListRecordsOkAsync(x.Q.Doctor, (string)(await ScalarAdminAsync("SELECT encounter_id::text FROM records.clinical_record WHERE id = @r", ("r", Guid.Parse(x.RecordD))))!);
        var draft = list["myDrafts"]!.AsArray().Single(r => (string)r!["recordId"]! == x.RecordD)!;
        Assert.Equal("superseded", (string)QuoteOf(QuotesOf(draft), x.TheirHba1c)["sourceState"]!);
    }

    // ---------- 古い版 ----------

    [Fact]
    public async Task QT13_an_export_of_the_previous_format_comes_in_without_quotes_and_one_that_still_carries_the_quote_files_is_refused()
    {
        var x = await SeedAsync();
        var folder = await ExportOkAsync(x.Q);
        const int beforeQuotations = 28; // 引用は版29で足した。#562（検査漏れの列）が版30に上げたので、「今の1つ前」でなく、引用の前の版に固定した（#562 の PR で合わせた）
        Issue345FormatVersionTests.MakeVersion30(folder); // 後の版で足した分（#609 の患者の背景、#557 の台帳の登録の確かめと主担当の履歴）を先に除き、引用のファイルだけの違いにする
        RewriteManifest(folder, m => m["formatVersion"] = beforeQuotations);
        var refusing = await NewTargetAsync();
        var (refusedExit, _) = await TenantExportTestBase.ImportAsync(refusing, folder);
        Assert.NotEqual(0, refusedExit);
        Assert.Equal("0", (await TextsAsync(refusing.Database, "SELECT count(*) FROM records.clinical_record WHERE tenant_id = @t", ("t", x.Q.Tenant))).Single());

        foreach (var path in new[] { DraftFile, VersionFile }) System.IO.File.Delete(Path.Combine(folder, path));
        RewriteManifest(folder, m =>
        {
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => (string?)f!["path"] is DraftFile or VersionFile).ToList()) files.Remove(entry);
        });
        var target = await NewTargetAsync();
        var (exit, output) = await TenantExportTestBase.ImportAsync(target, folder);
        Assert.True(exit == 0, output);
        foreach (var table in new[] { DraftTable, VersionTable }) Assert.Empty(await QuoteRowsAsync(target.Database, table, x.Q.Tenant));
        Assert.NotEqual("0", (await TextsAsync(target.Database, "SELECT count(*) FROM records.record_version WHERE tenant_id = @t", ("t", x.Q.Tenant))).Single());
    }

    // ---------- 重なり（9.3。now() どうしの前後を拒否の条件にしない） ----------

    /// <summary>
    /// <paramref name="late"/> の要求のトランザクションを、<paramref name="table"/> への INSERT の手前で待たせたまま（読みは通る SHARE のロック）、<paramref name="during"/> を済ませ、
    /// その後に late をコミットさせる。アプリのロックの待ちの上限（5秒）があるので、during は要求1つだけにする。
    /// </summary>
    private async Task OverlapAsync(string table, Func<Task<HttpResponseMessage>> late, Func<Task<HttpResponseMessage>> during)
    {
        await using var holder = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await holder.OpenAsync(Ct);
        await using var tx = await holder.BeginTransactionAsync(Ct);
        await using (var command = new NpgsqlCommand($"LOCK TABLE {table} IN SHARE MODE", holder, tx)) await command.ExecuteNonQueryAsync(Ct);
        var waiting = Task.Run(late, Ct);
        while (await CountAsync("SELECT count(*) FROM pg_stat_activity a WHERE a.datname = current_database() AND @p = ANY(pg_blocking_pids(a.pid))", ("p", holder.ProcessID)) == 0)
        {
            if (waiting.IsCompleted) Assert.Fail($"{table} の手前で待たなかった（{(int)(await waiting).StatusCode}）");
            await Task.Delay(20, Ct);
        }

        await ReadAsync(await during());
        await tx.CommitAsync(Ct);
        await ReadAsync(await waiting);
    }

    [Fact]
    public async Task QT13_overlap_1_a_quote_saved_while_the_import_of_the_correction_was_still_open_round_trips()
    {
        var q = await QSetupAsync();
        var hba1c = await LabValueAsync(await LabAsync(q, "Q-1"));
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);
        var body = await QuoteBodyAsync(draft, [hba1c]);
        var file = LabCorrectionFile(q, "Q-1", hba1c: "7.10");

        await OverlapAsync("orders.lab_report_correction", () => ImportRawAsync(q.S.Clerk, file), () => SaveAsync(q.Doctor, draft.RecordId, body));

        // 時刻だけを見ると「訂正の後に古い版を引用した」形になっている
        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM {DraftTable} x JOIN orders.lab_report_correction c ON c.report_id = x.lab_report_id JOIN orders.lab_result_import i ON i.id = c.import_id
            WHERE x.lab_result_version = 1 AND x.quoted_at > i.imported_at
            """));
        await RoundTripAsync(q);
    }

    [Fact]
    public async Task QT13_overlap_2_a_quote_saved_while_the_nurses_correction_was_still_open_round_trips()
    {
        var q = await QSetupAsync();
        var pre = await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.4"));
        var weight = await MeasuredAsync(pre, Weight);
        var draft = await NewDraftAsync(q.Doctor, q.P1, await SecondEncounterAsync(q, q.P1)); // 別の受付の記録（受付のロックで1件ずつにならない）
        var body = await QuoteBodyAsync(draft, [weight]);
        var correction = await CorrectPreBodyAsync(q, pre, (Weight, "57.9"));

        await OverlapAsync("records.preinterview_version", () => q.Nurse.PostAsync($"/api/preinterviews/{pre.Id}/corrections", correction), () => SaveAsync(q.Doctor, draft.RecordId, body));

        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM {DraftTable} x JOIN records.preinterview_version o ON o.id = x.preinterview_version_id
            JOIN records.preinterview_version n ON n.preinterview_id = o.preinterview_id AND n.version_number = o.version_number + 1 WHERE x.quoted_at > n.recorded_at
            """));
        await RoundTripAsync(q);
    }

    [Fact]
    public async Task QT13_overlap_2_reverse_a_quote_of_a_version_recorded_after_the_save_began_round_trips()
    {
        var q = await QSetupAsync();
        var pre = await CorrectPreAsync(q, await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.4")), (Weight, "57.9"));
        var (draft, _) = await QuoteAsync(q.Doctor, await NewDraftAsync(q.Doctor, q.P1, q.E1), await MeasuredAsync(pre, Weight));
        // X3：保存のトランザクションが訂正より先に始まっていたときと同じ行（引用の時刻 < 新しい版の記録の時刻）
        await using (var connection = new NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand($"""
                BEGIN; SET LOCAL session_replication_role = replica;
                UPDATE records.preinterview_version v SET recorded_at = x.quoted_at + interval '1 millisecond' FROM {DraftTable} x WHERE x.preinterview_version_id = v.id;
                COMMIT;
                """, connection);
            await command.ExecuteNonQueryAsync(Ct);
        }

        Assert.Equal(1, await CountAsync($"SELECT count(*) FROM {DraftTable} x JOIN records.preinterview_version v ON v.id = x.preinterview_version_id WHERE x.quoted_at < v.recorded_at"));
        await FinalizeOkAsync(q.Doctor, draft);
        await RoundTripAsync(q);
    }

    [Fact]
    public async Task QT13_overlap_3_a_quote_saved_while_the_name_of_the_item_was_being_changed_round_trips_with_the_old_name()
    {
        var q = await QSetupAsync();
        var weight = await MeasuredAsync(await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.4")), Weight);
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);
        var body = await QuoteBodyAsync(draft, [weight]);
        var oldName = (string)(await ScalarAdminAsync("SELECT name FROM records.measurement_item WHERE id = @i", ("i", Guid.Parse(q.Items[Weight]))))!;
        await ReadAsync(await SaveAsync(q.Doctor, draft.RecordId, body));

        // 名前の変更は断られるようになった（#1244）ので、重なりは API では起こせない。#1244 の前に重なったときと同じ行（引用は前の名前、変更の時刻 < 引用の時刻）を、管理用の接続で作る
        var item = q.Items[Weight];
        var admin = Guid.Parse(await Issue1244Support.TextAsync(Root.Database, "SELECT changed_by FROM records.measurement_item_change WHERE item_id = @i AND revision = 1", ("i", Guid.Parse(item))));
        await Issue1244Support.RenamedBefore1244Async(Root.Database, item, "体重（着衣）", admin);
        await Issue1244Support.AsBefore1244Async(Root.Database,
            $"UPDATE records.measurement_item_change c SET changed_at = x.quoted_at - interval '1 millisecond' FROM {DraftTable} x WHERE c.item_id = @i AND c.name = '体重（着衣）'", ("i", Guid.Parse(item)));

        Assert.Equal(oldName, (string)(await QuoteRowAsync(DraftTable, weight.Id))["item_name"]!);
        Assert.Equal(1, await CountAsync($"SELECT count(*) FROM {DraftTable} x JOIN records.measurement_item_change c ON c.name = '体重（着衣）' WHERE x.quoted_at > c.changed_at"));
        await RoundTripAsync(q);
    }
}
