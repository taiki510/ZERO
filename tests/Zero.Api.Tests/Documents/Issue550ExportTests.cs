using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.TenantExport;
using static Zero.Api.Tests.TenantExport.TenantExportTestBase;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 文書を医療機関の書き出し・取り込みの範囲に入れる（#550 の A・B。docs/specs/documents.md 11節、13.1 の DOC-27）の受入試験。実装より先に qa が書いた。
/// 往復の形は (a)〜(d)・(f)・(g)。(h) と、印刷・交付・渡し方・設定の行、X8 のうち氏名の確かめは C の受入試験に置く。
/// (e) 前の作り方の text_schema の文は、作り方の版が2つ以上できるまで API でも DB でも正しい行を作れないので、ここでは「知らない text_schema は拒む」だけを確かめる。
///
/// 設計メモが決めていなくて推測した点：
/// E1 ファイルは documents/表の名前.ndjson、行の項目は列の名前の camelCase（今の書き出しと同じ形）。写しの値の列は、引用メモ 5.1 と同じ value_text・unit。
/// E2 規則の符号は設計メモにないので、実装の後に、細工ごとに止まるべき規則の名前を決めて照らす（別の規則で止まったのを、狙った守りが効いたと読まないため）。
/// E3 写しと出所の照らし（X1〜X4）は、要約値のない、確定していない下書きの行で確かめる。確定した版の細工のうち、要約値が先に止めてしまうものは、
///    <see cref="Issue550PortabilityRuleTests.Rehash"/>（本物の計算）で要約値を作り直してから確かめる。
///
/// 処方のマスタは、取り込み先の ZERO が持つ「マスタの目録」の版を使う。試験だけの出典で入れたマスタを指す処方は、正しい実装でも取り込めない（tenant-export.md 15.9）。
/// </summary>
[Trait("Issue", "550")]
public sealed class Issue550ExportTests : Issue550Base, IAsyncLifetime
{
    private const string Unknown = "00000000-0000-4000-8000-000000000550";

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

    // ---------- 部品 ----------

    private static string FileOf(string table) => $"documents/{table["documents.".Length..]}.ndjson";

    private static readonly string DraftSources = FileOf("documents.draft_source");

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

    private async Task<string> ExportOkAsync(World w)
    {
        var parent = Directory.CreateTempSubdirectory("zero-export-550-");
        _directories.Add(parent);
        var folder = Path.Combine(parent.FullName, "out");
        var (exit, output) = await RunAsync(Root.Database, "", "--export-tenant", w.Q.S.Tenant.Code, folder);
        Assert.True(exit == 0, output);
        return folder;
    }

    private static Task<List<string>> RowsAsync(TestDatabase db, string table, Guid tenant) =>
        TextsAsync(db, $"SELECT (to_jsonb(x) - 'tenant_id')::text FROM {table} x WHERE x.tenant_id = @t ORDER BY 1", ("t", tenant));

    /// <summary>書き出して別の DB に取り込み、文書のどの表も全列が元と同じであることを確かめる。</summary>
    private async Task<(TargetSite Target, string Folder)> RoundTripAsync(World w)
    {
        var folder = await ExportOkAsync(w);
        var target = await NewTargetAsync();
        var (exit, output) = await TenantExportTestBase.ImportAsync(target, folder);
        Assert.True(exit == 0, $"正しい書き出しが取り込めない：{output}");
        foreach (var table in TemplateTables.Concat(DocumentTables))
        {
            var (expected, actual) = (await RowsAsync(Root.Database, table, w.Tenant), await RowsAsync(target.Database, table, w.Tenant));
            Assert.True(expected.SequenceEqual(actual), $"{table} の行が元と違う（元 {expected.Count} 行、取り込み先 {actual.Count} 行）");
        }

        return (target, folder);
    }

    /// <summary>細工した書き出しが規則で拒まれ、何も書かれず、出力に値・ID が出ないこと。当たった規則の名前を返す。</summary>
    private async Task<string> AssertRefusedAsync(World w, string folder, string what, params string[] secrets)
    {
        var target = await NewTargetAsync();
        var (exit, output) = await TenantExportTestBase.ImportAsync(target, folder);
        Assert.True(exit != 0, $"細工した書き出しが入った：{what}");
        var rules = string.Join(",", Regex.Matches(output, @"規則 (\S+) ").Select(m => m.Groups[1].Value).Distinct().Order(StringComparer.Ordinal));
        Assert.True(rules.Length > 0, $"{what}：規則でない理由で拒んだ：{output}");
        foreach (var secret in secrets) Assert.False(IdentifierNoise.StripTimingFractions(output).Contains(secret, StringComparison.OrdinalIgnoreCase), $"{what}：出力に値か ID が出た");
        foreach (var table in TemplateTables.Concat(DocumentTables).Append("patients.patient"))
            Assert.True((await TextsAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", w.Tenant))).Single() == "0", $"{what}：{table} に行が入った");
        return rules;
    }

    // ---------- 場面 ----------

    /// <summary>
    /// A（P1、療養計画書）：第1版 → 訂正を破棄 → もう一度訂正し、B から目標を写して第2版 → 第3版の下書きの途中。B（P1、別の受付）：A の第1版から目標を写して第1版（A と写し合う。確かめていない知らせがある）。
    /// C（P1、紹介状）：病名・処方・検査結果・測定値を差し込んで確定し、その後に出所を訂正。D（P1）：確定して取消。
    /// E（P1）：D から目標を写して確定し、D の取消の知らせを医師が確かめた（E1）。
    /// Gone（P1'）：下書きを破棄。Open（P1'、療養計画書）：身長・体重・血圧・HbA1c を差し込み、体重を手で直し、選択を選び直した、確定していない下書き。
    /// Letter（P1'、紹介状）：病名・処方・検査結果・測定値を差し込んだ、確定していない下書き。Open と Letter が、要約値のない細工の対象。
    /// Gone と Open は同じ受付・同じ種類なので、Gone を破棄してから Open を作る（6.2 の open-draft-exists）。OtherDbp は P1' の、別の回の予診の拡張期。
    /// </summary>
    private sealed record Scene(World W, Sources Ours, Sources Theirs, Src OtherDbp, Doc A, string A1, string A2, string B1, Doc C, string C1, Doc D, string D1, string E1, Doc Open, Doc Letter, Doc Gone);

    private async Task<Scene> SeedAsync(string code = "kakuu-01", string name = "架空第一クリニック", int slot = 0)
    {
        var w = await WorldAsync(code, name, slot, catalogDrugs: true);
        var (ours, theirs) = (await SourcesAsync(w), await SourcesAsync(w, 2));
        var otherDbp = await PreAsync(await PreinterviewAsync(w.Q, w.P2, await SecondEncounterAsync(w.Q, w.P2), (Sbp, "121"), (Dbp, "66")), Dbp);
        var (a, a1) = await FinalPlanAsync(w, goal: $"目印{code}の目標");
        var (_, b1) = await CopiedPlanAsync(w, a1, await SecondEncounterAsync(w.Q, w.P1), w.P1);
        await DiscardDocAsync(w.Doctor, await CorrectAsync(w.Doctor, a, a1));
        var again = await CorrectAsync(w.Doctor, a, a1);
        Assert.Equal((2, 2), (again.Version, again.Attempt));
        again = await CopyAsync(w.Doctor, again, b1, ["goal"], "goal");
        again.CorrectionReason = "架空の理由：直し";
        var a2 = await FinalizeDocAsync(w.Doctor, await SaveDocAsync(w.Doctor, WithValues(again, ours)));
        await SaveDocAsync(w.Doctor, (await CorrectAsync(w.Doctor, a, a2)).Text("goal", "架空の書きかけの訂正"));

        var c = await SaveDocAsync(w.Doctor, WithLists(await LetterAsync(w), ours));
        var c1 = await FinalizeDocAsync(w.Doctor, c);
        foreach (var change in new[] { "予診の訂正", "検査結果の訂正", "病名の訂正", "処方の取消" }) await ChangeAsync(w, ours, change);
        var (d, d1) = await FinalPlanAsync(w);
        var (e, e1) = await CopiedPlanAsync(w, d1);
        await CancelDocAsync(w.Doctor, d, d1);
        await ReadAsync(await AcknowledgeRawAsync(w.Doctor, e, e1, Notices(("goal", "copied_cancelled", d1))));

        var gone = await PlanAsync(w, null, w.E2, w.P2);
        await DiscardDocAsync(w.Doctor, gone);
        var open = await SaveDocAsync(w.Doctor, WithValues(await PlanAsync(w, null, w.E2, w.P2, "架空の目標乙"), theirs));
        open = await SaveDocAsync(w.Doctor, open.Value("weight", "86.1", w.Today).Select("focus", "exercise").Select("main_disease", "htn"));
        var letter = await SaveDocAsync(w.Doctor, WithLists(await LetterAsync(w, w.E2, w.P2), theirs));
        return new Scene(w, ours, theirs, otherDbp, a, a1, a2, b1, c, c1, d, d1, e1, open, letter, gone);
    }

    // ---------- 往復 ----------

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-308")]
    public async Task DOC27_HZ308_corrections_discarded_attempts_mutual_copies_cancelled_documents_and_changed_sources_round_trip_unchanged()
    {
        var x = await SeedAsync();
        // (d) 差し込んで確定した後に、検査会社・測定の項目の名前を変える
        var item = x.W.Q.Items[Weight];
        await ReadAsync(await x.W.Admin.SendAsync(HttpMethod.Put, $"/api/admin/measurement-items/{item}", new JsonObject
        {
            ["name"] = "体重（着衣）", ["displayOrder"] = 50, ["active"] = true, ["rangeLow"] = null, ["rangeHigh"] = null,
            ["expectedRevision"] = (int)await CountAsync("SELECT revision FROM records.measurement_item WHERE id = @i", ("i", Guid.Parse(item))),
        }));
        AssertSuccess(await x.W.Admin.SendAsync(HttpMethod.Put, $"/api/admin/lab-result-sources/{x.W.Q.C.SourceId}", new JsonObject { ["name"] = "架空の別名の検査所", ["active"] = true }));

        var (target, folder) = await RoundTripAsync(x.W);

        // 場面に、確かめたい行がある（場面の作り方の誤りを先に落とす）
        foreach (var table in TemplateTables.Concat(DocumentTables)) Assert.True(RowsOf(folder, FileOf(table)).Count > 0, $"{table} の行がない");
        Assert.Contains(RowsOf(folder, FileOf("documents.version_field")), r => (string?)r["copiedFromVersionId"] == x.B1);
        Assert.Contains(RowsOf(folder, FileOf("documents.version_field")), r => (string?)r["copiedFromVersionId"] == x.A1);
        var files = ManifestOf(folder)["files"]!.AsArray().Select(f => (string)f!["path"]!).ToArray();
        Assert.Empty(TemplateTables.Concat(DocumentTables).Select(FileOf).Except(files));

        // 取り込み先でも、確定した版に後から行を足せず、書き換えられない（取り込みがトリガーを外したままにしない）
        await using var connection = new NpgsqlConnection(target.Database.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
        {
            set.Parameters.AddWithValue("t", x.W.Tenant.ToString());
            await set.ExecuteScalarAsync(Ct);
        }

        foreach (var sql in new[]
                 {
                     "INSERT INTO documents.version_source SELECT r.* FROM documents.version_source q, jsonb_populate_record(NULL::documents.version_source, to_jsonb(q) || jsonb_build_object('id', gen_random_uuid(), 'position', 40, 'source_id', gen_random_uuid())) r WHERE q.version_id = @v AND q.source_kind = 'disease'",
                     "UPDATE documents.version_field SET text = '書き換え' WHERE version_id = @v AND kind = 'text'",
                 })
        {
            await tx.SaveAsync("s", Ct);
            await using var late = new NpgsqlCommand(sql, connection, tx);
            late.Parameters.AddWithValue("v", Guid.Parse(x.C1));
            var refused = await Assert.ThrowsAsync<PostgresException>(() => late.ExecuteNonQueryAsync(Ct));
            Assert.StartsWith("ZR", refused.SqlState, StringComparison.Ordinal);
            await tx.RollbackAsync("s", Ct);
        }
    }

    /// <summary>(f) 報告を正しい患者へ結び付け直すと、同じ値の ID が両方の患者の文書にありうる。どちらも正しい操作の後なので入る。</summary>
    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-315")]
    public async Task DOC27_HZ315_the_same_result_in_the_documents_of_both_patients_after_the_report_was_relinked_round_trips()
    {
        var w = await WorldAsync(catalogDrugs: true);
        var report = await ReviewedLabAsync(w, "D-1", person: 2, hba1c: "8.30");
        var value = await LabAsync(report);
        await FinalizeDocAsync(w.Doctor, await SaveDocAsync(w.Doctor, (await PlanAsync(w, null, w.E2, w.P2)).Source("hba1c", value)));
        await UnlinkOkAsync(w.Q, report, w.P2);
        AssertSuccess(await LinkNoOrderAsync(w.Q.C, report, w.P1, expectedLinkNo: 2, reason: "結び付けのやり直し（試験の理由）"));
        await ReviewCurrentOkAsync(w.Doctor, report, w.P1);
        await FinalizeDocAsync(w.Doctor, await SaveDocAsync(w.Doctor, (await PlanAsync(w)).Source("hba1c", value)));

        var (_, folder) = await RoundTripAsync(w);

        Assert.Equal(new[] { w.P1, w.P2 }.Order(StringComparer.Ordinal), RowsOf(folder, FileOf("documents.version_source")).Where(r => (string?)r["sourceId"] == value.Id).Select(r => (string)r["patientId"]!).Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task DOC27_REQ703_the_export_of_one_clinic_has_no_document_row_of_the_other_clinic_in_any_file()
    {
        var a = await SeedAsync();
        var b = await SeedAsync("kakuu-02", "架空第二クリニック", 50);

        var raw = RawOf(await ExportOkAsync(a.W));

        Assert.Contains(a.Open.Id, raw, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("目印kakuu-01の目標", raw, StringComparison.Ordinal);
        foreach (var other in new[] { "目印kakuu-02の目標", b.A.Id, b.A1, b.A2, b.B1, b.C1, b.D.Id, b.Open.Id, b.Gone.Id, b.W.Care, b.W.Referral, b.W.P1, b.W.P2, b.Ours.Hba1c.Id, b.Theirs.Weight.Id })
            Assert.False(raw.Contains(other, StringComparison.OrdinalIgnoreCase), "別の医療機関の行か目印が、書き出しにある");
    }

    // ---------- 細工 ----------

    [Theory]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-308")]
    [InlineData("X1 文書の患者を別の患者に", "documents.encounter_patient")]
    [InlineData("X1 文書の受付を別の患者の受付に", "documents.encounter_patient")]
    [InlineData("X1 差し込みの患者を別の患者に", "documents.document_patient")]
    [InlineData("X1 下書きの患者を別の患者に", "documents.document_patient")]
    [InlineData("X2 予診の値を別の患者のものに", "documents.source_not_of_patient")]
    [InlineData("X2 予診の値と差し込みの患者を別の患者のものに", "documents.document_patient")]
    [InlineData("X2 検査結果を別の患者のものに", "documents.source_not_of_patient")]
    [InlineData("X2 病名を別の患者のものに", "documents.source_not_of_patient")]
    [InlineData("X2 処方を別の患者のものに", "documents.source_not_of_patient")]
    [InlineData("X2 見つからない出所", "documents.source_not_of_patient")]
    [InlineData("X2 写しの値", "documents.source_copy")]
    [InlineData("X2 写しの単位", "documents.source_copy")]
    [InlineData("X2 病名の写しの文", "documents.source_copy")]
    [InlineData("X2 処方の写しの文", "documents.source_copy")]
    [InlineData("X3 血圧の下を別の人の測定に", "documents.source_not_of_patient")]
    [InlineData("X3 血圧の下を同じ患者の別の回の測定に", "documents.blood_pressure_pair")]
    [InlineData("X3 血圧の上と下を入れ替え", "documents.blood_pressure_pair")]
    [InlineData("X4 身長の欄に体重", "documents.source_field")]
    [InlineData("X4 様式の検査の欄の単位", "documents.source_unit")]
    [InlineData("X4 差し込みのままの値に日付", "documents.value_date_not_allowed")]
    [InlineData("X4 様式の氏名の欄を別の欄に", "template.patient-identity-required")]
    [InlineData("X5 版の文", "documents.version_content")]
    [InlineData("X5 版の要約値", "documents.content_sha256")]
    [InlineData("X5 版の差し込みを1行減らす", "documents.version_content")]
    [InlineData("X5 知らない content_schema", "documents.content_schema_unknown")]
    [InlineData("X6 確定した職員を看護師に", "documents.staff_not_physician")]
    [InlineData("X6 取消した職員を看護師に", "documents.staff_not_physician")]
    [InlineData("X6 破棄した職員を看護師に", "documents.staff_not_physician")]
    [InlineData("X6 知らせを確かめた職員を看護師に", "documents.staff_not_physician")]
    [InlineData("X7 写した元を別の患者の版に", "documents.copied_from")]
    [InlineData("X7 写した元を別の欄に", "documents.copied_from")]
    [InlineData("X7 写した元が輪になる", "documents.copied_from_cycle")]
    [InlineData("X7 確かめた知らせの相手が見つからない", "documents.notice")]
    [InlineData("X8 見つからない基本情報の版", "documents.demographics_version")]
    [InlineData("X8 見つからない医療機関の情報の版", "documents.facility_version")]
    [InlineData("X8 破棄の理由に制御文字", "documents.text_characters")]
    [InlineData("X8 様式の欄の名前に制御文字", "documents.text_characters")]
    [InlineData("知らない text_schema", "documents.text_schema_unknown")]
    public async Task DOC27_HZ308_a_tampered_export_is_refused_by_the_rule_that_guards_it_and_nothing_is_written(string tamper, string rule)
    {
        var x = await SeedAsync();
        var (w, theirs, ours) = (x.W, x.Theirs, x.Ours);
        var folder = await ExportOkAsync(w);
        var nurse = w.Q.NurseStaff.StaffId.ToString();

        void Change(string table, Func<JsonObject, bool> which, Action<JsonObject> edit)
        {
            var hits = 0;
            Rewrite(folder, FileOf(table), rows =>
            {
                foreach (var row in rows.Where(which)) { edit(row); hits++; }
                return rows;
            });
            Assert.True(hits > 0, $"細工の対象の行がない：{tamper}");
        }

        void Set(JsonObject row, string key, JsonNode? value)
        {
            Assert.True(row.ContainsKey(key), $"書き出しの行に {key} がない（推測 E1）");
            row[key] = value;
        }

        // 確定していない下書き（P1' の Open・Letter）の、外していない差し込み
        bool IsLive(JsonObject r, Doc doc, Src source) => (string?)r["documentId"] == doc.Id && (string?)r["sourceId"] == source.Id && r["removedRevision"] is null;
        void SourceOf(Doc doc, Src source, params (string Key, JsonNode? Value)[] edits) => Change("documents.draft_source", r => IsLive(r, doc, source),
            r => { foreach (var (key, value) in edits) Set(r, key, value); });
        void Source(Src source, params (string Key, JsonNode? Value)[] edits) => SourceOf(x.Open, source, edits);

        // 確定した版の行を変え、要約値を作り直す（要約値の食い違いで先に止まらないように）
        void Version(string id, Action<JsonObject> edit)
        {
            Change("documents.document_version", r => (string?)r["id"] == id, edit);
            Issue550PortabilityRuleTests.Rehash(folder, id);
        }

        int FieldNo(string key) => RowsOf(folder, FileOf("documents.template_field")).Where(r => (string?)r["fieldKey"] == key).Select(r => (int)r["fieldNo"]!).Distinct().Single();

        switch (tamper)
        {
            case "X1 文書の患者を別の患者に": Change("documents.document", r => (string?)r["id"] == x.Open.Id, r => Set(r, "patientId", w.P1)); break;
            case "X1 文書の受付を別の患者の受付に": Change("documents.document", r => (string?)r["id"] == x.Open.Id, r => Set(r, "encounterId", w.E1)); break;
            case "X1 差し込みの患者を別の患者に": Source(theirs.Hba1c, ("patientId", w.P1)); break;
            case "X1 下書きの患者を別の患者に": Change("documents.document_draft", r => (string?)r["documentId"] == x.Open.Id, r => Set(r, "patientId", w.P1)); break;
            case "X2 予診の値を別の患者のものに": Source(theirs.Height, ("sourceId", ours.Height.Id)); break;
            case "X2 予診の値と差し込みの患者を別の患者のものに": Source(theirs.Height, ("sourceId", ours.Height.Id), ("patientId", w.P1)); break;
            case "X2 検査結果を別の患者のものに": Source(theirs.Hba1c, ("sourceId", ours.Hba1c.Id)); break;
            case "X2 病名を別の患者のものに": SourceOf(x.Letter, theirs.Disease, ("sourceId", ours.Disease.Id)); break;
            case "X2 処方を別の患者のものに": SourceOf(x.Letter, theirs.Rx, ("sourceId", ours.Rx.Id)); break;
            case "X2 病名の写しの文": SourceOf(x.Letter, theirs.Disease, ("text", "架空の書き換え")); break;
            case "X2 処方の写しの文": SourceOf(x.Letter, theirs.Rx, ("text", "架空の書き換え")); break;
            case "X2 見つからない出所": Source(theirs.Hba1c, ("sourceId", Unknown)); break;
            case "X2 写しの値": Source(theirs.Hba1c, ("valueText", "8.3")); break;
            case "X2 写しの単位": Source(theirs.Height, ("unit", "m")); break;
            case "X3 血圧の下を別の人の測定に": Source(theirs.Sbp, ("source2Id", ours.Dbp.Id)); break;
            case "X3 血圧の下を同じ患者の別の回の測定に": Source(theirs.Sbp, ("source2Id", x.OtherDbp.Id), ("value2Text", "66")); break;
            case "X3 血圧の上と下を入れ替え": Source(theirs.Sbp, ("sourceId", theirs.Dbp.Id), ("source2Id", theirs.Sbp.Id)); break;
            case "X4 身長の欄に体重":
                // 同じ患者の、実在する体重の写しを、列ごとそっくり身長の欄に入れる（欄が受ける出所だけが違う）
                var weight = RowsOf(folder, FileOf("documents.draft_source")).Single(r => IsLive(r, x.Open, theirs.Weight));
                Source(theirs.Height, [.. weight.Where(p => p.Key is not ("id" or "fieldNo")).Select(p => (p.Key, p.Value?.DeepClone()))]);
                break;
            case "X4 様式の検査の欄の単位": Change("documents.template_field", r => (string?)r["fieldKey"] == "hba1c", r => Set(r, "unitText", "mg/dL")); break;
            case "X4 差し込みのままの値に日付":
                Change("documents.draft_field", r => (string?)r["documentId"] == x.Open.Id && (string?)r["valueText"] == "8.31", r => Set(r, "valueDate", w.Today)); break;
            case "X4 様式の氏名の欄を別の欄に": Change("documents.template_version", r => (string?)r["templateId"] == w.Care, r => Set(r, "identityFieldNo", 2)); break;
            case "X5 版の文": Change("documents.version_field", r => (string?)r["versionId"] == x.C1 && r["text"] is not null, r => Set(r, "text", "架空の書き換え")); break;
            case "X5 版の要約値":
                Change("documents.document_version", r => (string?)r["id"] == x.C1, r =>
                {
                    var digest = (string)r["contentSha256"]!;
                    Set(r, "contentSha256", digest[..^1] + (digest[^1] == '0' ? '1' : '0'));
                });
                break;
            case "X5 版の差し込みを1行減らす": Rewrite(folder, FileOf("documents.version_source"), rows => { Assert.True(rows.Remove(rows.First(r => (string?)r["versionId"] == x.C1))); return rows; }); break;
            case "X5 知らない content_schema": Change("documents.document_version", r => (string?)r["id"] == x.C1, r => Set(r, "contentSchema", 900)); break;
            case "X6 確定した職員を看護師に":
                Change("documents.document_draft", r => (string?)r["documentId"] == x.C.Id, r => Set(r, "author", nurse));
                Version(x.C1, r => Set(r, "finalizedBy", nurse));
                break;
            case "X6 知らせを確かめた職員を看護師に": Change("documents.document_notice_ack", r => (string?)r["versionId"] == x.E1, r => Set(r, "acknowledgedBy", nurse)); break;
            case "X6 取消した職員を看護師に": Change("documents.document_cancellation", r => (string?)r["documentId"] == x.D.Id, r => Set(r, "cancelledBy", nurse)); break;
            case "X6 破棄した職員を看護師に": Change("documents.draft_discard", r => (string?)r["documentId"] == x.Gone.Id, r => Set(r, "discardedBy", nurse)); break;
            case "X7 写した元を別の患者の版に" or "X7 写した元を別の欄に":
                // 目標の欄を、P1 の版からの写しにする／同じ版の別の欄（指導）からの写しにする。後のほうは P1 の書きかけの訂正（第3版）で確かめる
                var guidance = tamper.EndsWith("別の欄に", StringComparison.Ordinal);
                var no = RowsOf(folder, FileOf("documents.template_field")).Where(r => (string?)r["kind"] == "text").ToLookup(r => (string)r["fieldKey"]!, r => (int)r["fieldNo"]!);
                Change("documents.draft_field", r => (string?)r["documentId"] == (guidance ? x.A.Id : x.Open.Id) && (int)r["versionNumber"]! == (guidance ? 3 : 1) && no["goal"].Contains((int)r["fieldNo"]!) && r["text"] is not null,
                    r => { Set(r, "copiedFromVersionId", x.A1); Set(r, "copiedFromFieldNo", no[guidance ? "guidance" : "goal"].First()); });
                break;
            case "X7 写した元が輪になる":
                // B の第1版は A の第1版からの写し。A の第1版（と、その下書き）の目標を、B の第1版からの写しにする
                var loop = FieldNo("goal");
                void Loop(JsonObject r) { Set(r, "copiedFromVersionId", x.B1); Set(r, "copiedFromFieldNo", loop); }
                Change("documents.draft_field", r => (string?)r["documentId"] == x.A.Id && (int)r["versionNumber"]! == 1 && (int)r["fieldNo"]! == loop, Loop);
                Change("documents.version_field", r => (string?)r["versionId"] == x.A1 && (int)r["fieldNo"]! == loop, Loop);
                Issue550PortabilityRuleTests.Rehash(folder, x.A1);
                break;
            case "X7 確かめた知らせの相手が見つからない": Change("documents.document_notice_ack", r => (string?)r["versionId"] == x.E1, r => Set(r, "observedId", Unknown)); break;
            case "X8 見つからない基本情報の版": Version(x.C1, r => Set(r, "patientDemographicsVersion", 900)); break;
            case "X8 見つからない医療機関の情報の版": Version(x.C1, r => Set(r, "facilityProfileVersionId", Unknown)); break;
            case "X8 破棄の理由に制御文字": Change("documents.draft_discard", r => (string?)r["documentId"] == x.Gone.Id, r => Set(r, "reason", "架空\u0001の理由")); break;
            case "X8 様式の欄の名前に制御文字": Change("documents.template_field", r => (string?)r["fieldKey"] == "goal", r => Set(r, "label", "目\u0001標")); break;
            case "知らない text_schema": SourceOf(x.Letter, theirs.Disease, ("textSchema", 900)); break;
            default: throw new InvalidOperationException(tamper);
        }

        var refusedBy = await AssertRefusedAsync(w, folder, tamper, [w.P1, w.P2, w.E1, x.Open.Id, x.Letter.Id, x.A1, x.B1, x.C1, x.D1, x.E1, nurse, x.OtherDbp.Id, .. theirs.Ids, .. ours.Ids, Unknown, "87.3", "8.31", "165.2", "架空の書き換え", "架空の病名", "太郎"]);
        Assert.Equal(rule, refusedBy);
    }

    /// <summary>同じ DB に実在する別の医療機関の ID を指す書き出しは、見つからない ID と同じ規則で拒む（あることを知らせない）。</summary>
    [Theory]
    [Trait("Req", "REQ-703")]
    [Trait("Req", "NFR-015-1")]
    [InlineData("受付", "documents.encounter_patient")]
    [InlineData("患者", "documents.encounter_patient")]
    [InlineData("予診", "documents.source_not_of_patient")]
    [InlineData("検査結果", "documents.source_not_of_patient")]
    [InlineData("病名", "documents.source_not_of_patient")]
    [InlineData("処方", "documents.source_not_of_patient")]
    [InlineData("写した元", "documents.copied_from")]
    [InlineData("様式の版", "documents.template_version")]
    public async Task DOC27_REQ703_an_id_of_another_clinic_in_the_same_database_is_refused_for_the_same_reason_as_an_unknown_id(string what, string rule)
    {
        var a = await SeedAsync();
        var b = await SeedAsync("kakuu-02", "架空第二クリニック", 50);
        // 取り込み先に、別の医療機関（b）が先に入っている形にする
        async Task<(int Exit, string Output)> ImportBesideAsync(string folder)
        {
            var target = await NewTargetAsync();
            var (first, output) = await TenantExportTestBase.ImportAsync(target, await ExportOkAsync(b.W));
            Assert.True(first == 0, output);
            var result = await TenantExportTestBase.ImportAsync(target, folder);
            Assert.True((await TextsAsync(target.Database, "SELECT count(*) FROM documents.document WHERE tenant_id = @t", ("t", a.W.Tenant))).Single() == (result.Exit == 0 ? (await RowsAsync(Root.Database, "documents.document", a.W.Tenant)).Count.ToString(System.Globalization.CultureInfo.InvariantCulture) : "0"));
            return result;
        }

        async Task<string> TamperedAsync(string id)
        {
            var folder = await ExportOkAsync(a.W);
            var (file, key, value) = what switch
            {
                "受付" => ("documents.document", "encounterId", a.W.E2),
                "患者" => ("documents.document", "patientId", a.W.P2),
                "予診" => ("documents.draft_source", "sourceId", a.Theirs.Height.Id),
                "検査結果" => ("documents.draft_source", "sourceId", a.Theirs.Hba1c.Id),
                "病名" => ("documents.draft_source", "sourceId", a.Theirs.Disease.Id),
                "処方" => ("documents.draft_source", "sourceId", a.Theirs.Rx.Id),
                "写した元" => ("documents.draft_field", "copiedFromVersionId", a.B1),
                _ => ("documents.document_draft", "templateVersionId", ""),
            };
            Rewrite(folder, FileOf(file), rows =>
            {
                var row = rows.First(r => what switch
                {
                    "受付" or "患者" => (string?)r["id"] == a.Open.Id,
                    "写した元" => (string?)r[key] == value && (string?)r["documentId"] == a.A.Id && (int)r["versionNumber"]! == 3, // 確定した版の写しでない、書きかけの訂正の行
                    "様式の版" => (string?)r["documentId"] == a.Open.Id,
                    _ => ((string?)r["documentId"] == a.Open.Id || (string?)r["documentId"] == a.Letter.Id) && (string?)r[key] == value,
                });
                row[key] = id;
                return rows;
            });
            var (exit, output) = await ImportBesideAsync(folder);
            Assert.True(exit != 0, $"{what}：別の医療機関か見つからない ID の書き出しが入った");
            Assert.False(output.Contains(id, StringComparison.OrdinalIgnoreCase), $"{what}：出力に ID が出た");
            return string.Join(",", Regex.Matches(output, @"規則 (\S+) ").Select(m => m.Groups[1].Value).Distinct().Order(StringComparer.Ordinal));
        }

        var foreign = what switch
        {
            "受付" => b.W.E2,
            "患者" => b.W.P2,
            "予診" => b.Theirs.Height.Id,
            "検査結果" => b.Theirs.Hba1c.Id,
            "病名" => b.Theirs.Disease.Id,
            "処方" => b.Theirs.Rx.Id,
            "写した元" => b.B1,
            _ => (string)(await ScalarAdminAsync("SELECT id::text FROM documents.template_version WHERE template_id = @i", ("i", Guid.Parse(b.W.Care))))!,
        };
        var (clean, message) = await ImportBesideAsync(await ExportOkAsync(a.W));
        Assert.True(clean == 0, message); // 対照：細工がなければ、別の医療機関の横に入る
        var (theirRules, unknownRules) = (await TamperedAsync(foreign), await TamperedAsync(Unknown));
        Assert.Equal((rule, rule), (unknownRules, theirRules));
    }
}
