using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;
using static Zero.Api.Tests.TenantExport.TenantExportTestBase;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 印刷・交付・渡し方・見直しの設定を、医療機関の書き出し・取り込みの範囲に入れる（#550 の C。docs/specs/documents.md 11節、13.1 の DOC-27 の (h)・(j)〜(m)、22.3 の K1・K3・K5・K7）の受入試験。実装より先に qa が書いた。
/// A・B の表と規則は <see cref="Issue550ExportTests"/>・<see cref="Issue550PortabilityRuleTests"/>。
///
/// 設計メモが決めていなくて推測した点：ファイルは documents/表の名前.ndjson、項目は列の名前の camelCase（今の書き出しと同じ形）。
/// 規則の符号は設計メモにないので、実装の後に決まった名前（<see cref="Issue550OutputRuleTests"/> と同じもの）で照らす。
/// 断った取り込みは、取り込み先に無効の医療機関を残す（tenant-export.md 6節）。同じ取り込み先に2つ目の細工を入れると「既にある」で断られ、名乗った規則を確かめないので、細工1つごとに新しい取り込み先を使う。
/// </summary>
[Trait("Issue", "550")]
public sealed class Issue550PrintExportTests : Issue550PrintBase, IAsyncLifetime
{
    private const string Unknown = "00000000-0000-4000-8000-000000000550";
    private const string Prints = "documents/document_print.ndjson";
    private const string Handovers = "documents/document_handover.ndjson";
    private const string HandoverMethods = "documents/handover_method.ndjson";

    private static readonly string[] Tables = [.. TemplateTables, .. DocumentTables, .. OutputTables, "documents.handover_method", "documents.setting_change"];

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

    private string NewFolder()
    {
        var parent = Directory.CreateTempSubdirectory("zero-export-550c-");
        _directories.Add(parent);
        return Path.Combine(parent.FullName, "out");
    }

    private async Task<string> ExportOkAsync(World w)
    {
        var folder = NewFolder();
        var (exit, output) = await RunAsync(Root.Database, "", "--export-tenant", w.Q.S.Tenant.Code, folder);
        Assert.True(exit == 0, output);
        return folder;
    }

    /// <summary>細工のために、正しい書き出しを写す。</summary>
    private string CopyOf(string folder)
    {
        var copy = NewFolder();
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(copy, Path.GetRelativePath(folder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            System.IO.File.Copy(file, to);
        }

        return copy;
    }

    private static async Task ImportsAsync(TargetSite target, string folder, string what)
    {
        var (exit, output) = await TenantExportTestBase.ImportAsync(target, folder);
        Assert.True(exit == 0, $"正しい書き出しが取り込めない（{what}）：{output}");
    }

    private async Task AssertSameRowsAsync(World w, TargetSite target)
    {
        foreach (var table in Tables)
        {
            var sql = $"SELECT (to_jsonb(x) - 'tenant_id')::text FROM {table} x WHERE x.tenant_id = @t ORDER BY 1";
            var (expected, actual) = (await TextsAsync(Root.Database, sql, ("t", w.Tenant)), await TextsAsync(target.Database, sql, ("t", w.Tenant)));
            Assert.True(expected.SequenceEqual(actual), $"{table} の行が元と違う（元 {expected.Count} 行、取り込み先 {actual.Count} 行）");
        }

        // 今の設定は、変えた記録から作り直す（時刻の列は比べない）
        const string settings = "SELECT (to_jsonb(x) - 'tenant_id' - 'updated_at')::text FROM documents.setting x WHERE x.tenant_id = @t ORDER BY 1";
        Assert.Equal(await TextsAsync(Root.Database, settings, ("t", w.Tenant)), await TextsAsync(target.Database, settings, ("t", w.Tenant)));
    }

    /// <summary>新しい取り込み先に入れると、ちょうど <paramref name="rule"/> の規則で拒み、何も書かず、出力に ID・値が出ないこと。</summary>
    private async Task RefusedAsync(World w, string folder, string what, string rule, params string[] secrets)
    {
        var target = await NewTargetAsync();
        var (exit, output) = await TenantExportTestBase.ImportAsync(target, folder);
        Assert.True(exit != 0, $"細工した書き出しが入った：{what}");
        var rules = string.Join(",", Regex.Matches(output, @"規則 (\S+) ").Select(m => m.Groups[1].Value).Distinct().Order(StringComparer.Ordinal));
        Assert.True(rules == rule, $"{what}：規則 {rule} のはずが「{rules}」で拒んだ：{output}");
        foreach (var secret in secrets) // 測定の値のような短い数字は、一時フォルダの名前などと偶然重ならない照らし方にする
            Assert.False(secret.All(char.IsAsciiDigit) ? IdentifierNoise.ContainsNumber(output, secret) : output.Contains(secret, StringComparison.OrdinalIgnoreCase), $"{what}：出力に値か ID が出た");
        foreach (var table in Tables.Append("patients.patient"))
            Assert.True((await TextsAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", w.Tenant))).Single() == "0", $"{what}：{table} に行が入った");
    }

    private static void Change(string folder, string file, Func<JsonObject, bool> which, params (string Key, JsonNode? Value)[] edits)
    {
        var hits = 0;
        Rewrite(folder, file, rows =>
        {
            foreach (var row in rows.Where(which))
            {
                hits++;
                foreach (var (key, value) in edits)
                {
                    Assert.True(row.ContainsKey(key), $"書き出しの {file} の行に {key} がない");
                    row[key] = value?.DeepClone();
                }
            }

            return rows;
        });
        Assert.True(hits > 0, $"細工の対象の行が {file} にない");
    }

    private static bool OfVersion(JsonObject row, string version) => (string?)row["versionId"] == version;

    /// <summary>血圧の組を測定の一覧に入れた紹介状を確定する。</summary>
    private async Task<(Doc Doc, string Version)> PairLetterAsync(World w, Src sbp, Src dbp)
    {
        var letter = await LetterAsync(w);
        letter["measurements"]["sources"] = new JsonArray(Doc.SourceJson(sbp, dbp.Id));
        letter = await SaveDocAsync(w.Doctor, letter);
        return (letter, await FinalizeDocAsync(w.Doctor, letter));
    }

    /// <summary>一覧の血圧の組の行を、下書きと版の両方で変え、要約値を作り直す。</summary>
    private static void ChangePair(string folder, Doc doc, string version, params (string Key, JsonNode? Value)[] edits)
    {
        Change(folder, "documents/draft_source.ndjson", r => (string?)r["documentId"] == doc.Id, edits);
        Change(folder, "documents/version_source.ndjson", r => OfVersion(r, version), edits);
        Issue550PortabilityRuleTests.Rehash(folder, version);
    }

    // ---------- 往復：拒まないもの ----------

    /// <summary>
    /// 正しい操作の後にできる形を1つの医療機関に集め、全部が往復する。
    /// (h) 氏名を確かめて通した印刷・交付（途中の版あり）、(j) 後で管理者だけになった看護師・医事職員の印刷・交付（K3）、(k) 結び付け直して未確認の版とその前の印刷・交付、(m) 使わないにした渡し方の交付、
    /// 取消した受付を指す交付、受付なしの交付、古い版・取消した文書の印刷と交付、刷っていない版の交付、結び付けの取り消し中に刷った写し、確かめていない知らせのある版、生年月日の変わった患者、見直しの設定。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-308")]
    [Trait("Hazard", "HZ-590")]
    [Trait("Hazard", "HZ-592")]
    public async Task DOC27_HZ308_K1_K3_prints_handovers_methods_and_the_setting_made_by_ordinary_operations_round_trip_unchanged()
    {
        var w = await WorldAsync(catalogDrugs: true);
        AssertSuccess(await PutSettingAsync(w.Admin, ReviewSetting, 4));
        var mail = await MethodIdAsync(w.Clerk, "mail");

        // (m) 郵送で渡した後に、郵送を使わないにする。取消した受付を指す交付
        var (mailed, mailedVersion) = await FinalPlanAsync(w);
        await PrintOkAsync(w.Nurse, mailed, mailedVersion);
        var gone = await SecondEncounterAsync(w.Q, w.P1);
        await ReadAsync(await w.Clerk.PostAsync($"{Docs}/{mailed.Id}/handovers", HandoverBody(mailed, mailedVersion, mail, gone)));
        AssertSuccess(await CancelAsync(w.Clerk, gone, w.P1, "架空の理由：受付の誤り"));
        await ReadAsync(await PatchMethodAsync(w, mail, ("active", false)));
        // 刷っていない版の交付、渡した後の訂正と取消
        var (cancelled, c1) = await FinalPlanAsync(w);
        await HandOverOkAsync(w, w.Clerk, cancelled, c1, notPrinted: true);
        var c2 = await NextVersionAsync(w, cancelled, c1);
        await PrintAndHandOverAsync(w, cancelled, c2);
        await CancelDocAsync(w.Doctor, cancelled, c2);
        await CopyPrintOkAsync(w.Doctor, cancelled, c1, "disclosure_request");
        // (k) 刷って渡した後に結び付けを取り消し、その間に写しを刷り、同じ患者へ結び付け直して、まだ確認していない
        var relinked = await ReviewedLabAsync(w, "C-K", 1, "7.45");
        var value = await LabAsync(relinked);
        var (plan, planVersion) = await LabPlanAsync(w, ("hba1c", value));
        await PrintAndHandOverAsync(w, plan, planVersion);
        await UnlinkOkAsync(w.Q, relinked, w.P1);
        await CopyPrintOkAsync(w.Doctor, plan, planVersion, unlinked: [await SourceRowAsync(planVersion, value.Id)]);
        AssertSuccess(await UnlinkAckAsync(w.Doctor, relinked, 1, w.P1));
        await LinkAgainAsync(w, relinked, 2);
        Assert.Equal(Unreviewed, await BlockAsync(w, plan, planVersion));
        // 渡した後に、取り込めていない訂正が届いた
        var rejected = await ReviewedLabAsync(w, "C-N", 1, "7.10");
        var (noticed, noticedVersion) = await LabPlanAsync(w, ("hba1c", await LabAsync(rejected)));
        await PrintAndHandOverAsync(w, noticed, noticedVersion);
        await BlockedCorrectionAsync(w, "C-N", "9.90");
        Assert.Equal(NoticesOpen, await BlockAsync(w, noticed, noticedVersion));
        // 受付のない日の交付（P1'）と、その後の生年月日の訂正
        var (theirs, theirVersion) = await FinalPlanAsync(w, w.E2, w.P2);
        await PrintOkAsync(w.Clerk, theirs, theirVersion);
        await ShiftServiceDateAsync(w.E2, -1);
        await ReadAsync(await w.Clerk.PostAsync($"{Docs}/{theirs.Id}/handovers", HandoverBody(theirs, theirVersion, await MethodIdAsync(w.Clerk), null)));
        await ChangePatientAsync(w, birthDate: "1975-11-30", patientId: w.P2);
        // (h) 氏名が変わり、途中に生年月日を誤った版がある
        var (named, namedVersion) = await FinalPlanAsync(w);
        await ChangePatientAsync(w, name: "架空　花太郎", birthDate: "1980-04-20");
        var now = await ChangePatientAsync(w, birthDate: "1980-04-02");
        await PrintOkAsync(w.Nurse, named, namedVersion, now);
        await HandOverOkAsync(w, w.Clerk, named, namedVersion, demographics: now);
        Assert.True(await RegistrationHoldsAsync(namedVersion, (int?)Assert.Single(await HandoverRowsAsync(namedVersion))["acknowledged_demographics_version"]), "場面の誤り：確かめた版が X8 を満たさない");
        // (j)・K3：刷った看護師と渡した医事職員が、管理者だけになる
        var (approver, _) = await StaffOfAsync(w.Q.S.Tenant, Role.Admin, 49); // 管理者の職種を付けるので、別の管理者の承認が要る（#84）
        foreach (var staff in new[] { w.Q.NurseStaff.StaffId, w.Q.S.ClerkStaffId }) await PutRolesApprovedAsync(w.Admin, approver, staff, "架空の理由：職種の変更", Role.Admin);
        // 職種の変更の日時は試験の固定の時計で、印刷・交付は DB の now() で入る。刷った後に変わった並びになるよう、DB の今にそろえる（#609 の PB8 と同じ）
        foreach (var staff in new[] { w.Q.NurseStaff.StaffId, w.Q.S.ClerkStaffId })
            await ExecAdminAsync("UPDATE access.staff_role_change SET changed_at = now() WHERE id = (SELECT max(id) FROM access.staff_role_change WHERE staff_id = @n)", ("n", staff));
        await ShiftServiceDateAsync(w.E2, 1); // 場面のためにずらした診療日を戻す（受付の行だけをずらした形は、受付の取り込みの規則に当たる）。受付なしで記録した交付は残る

        var folder = await ExportOkAsync(w);
        var target = await NewTargetAsync();
        await ImportsAsync(target, folder, "拒まないものの全部");
        await AssertSameRowsAsync(w, target);

        // 場面に、確かめたい行がある
        var (prints, handovers) = (RowsOf(folder, Prints), RowsOf(folder, Handovers));
        Assert.Contains(prints, r => (bool)r["unlinkedSourcesAcknowledged"]!);
        Assert.Contains(prints, r => r["acknowledgedDemographicsVersion"] is not null);
        Assert.Contains(prints, r => (string?)r["purpose"] == "disclosure_request" && OfVersion(r, c1));
        Assert.Contains(handovers, r => (bool)r["notPrintedAcknowledged"]!);
        Assert.Contains(handovers, r => r["encounterId"] is null);
        Assert.Contains(handovers, r => (string?)r["encounterId"] == gone && (string?)r["methodId"] == mail);
        Assert.Contains(RowsOf(folder, HandoverMethods), r => (string?)r["code"] == "mail" && !(bool)r["active"]!);
        Assert.Contains(RowsOf(folder, "documents/setting_change.ndjson"), r => r.ToJsonString().Contains(ReviewSetting, StringComparison.Ordinal));

        // 取り込み先でも、印刷・交付の行は書き換えられない（取り込みがトリガーを外したままにしない）
        foreach (var table in OutputTables)
        {
            await using var connection = new NpgsqlConnection(target.Database.OwnerConnectionString);
            await connection.OpenAsync(Ct);
            await using var update = new NpgsqlCommand($"SELECT set_config('zero.tenant_id', '{w.Tenant}', false); UPDATE {table} SET request_id = gen_random_uuid()", connection);
            await Assert.ThrowsAsync<PostgresException>(() => update.ExecuteNonQueryAsync(Ct));
        }
    }

    /// <summary>
    /// (l) 測定の一覧の血圧の組と、上だけの行（C より前に差し込んだ形。API では作れないので、書き出したファイルを直し、要約値を作り直す）が入り、
    /// 上と下の入れ替え・別の予診の版の下との組は拒む（K5・X3）。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-308")]
    [Trait("Hazard", "HZ-586")]
    public async Task DOC27_K5_HZ586_a_pair_and_an_old_row_with_only_the_upper_pressure_are_imported_and_a_wrong_pair_is_refused()
    {
        var w = await WorldAsync(catalogDrugs: true);
        var pre = await PreinterviewAsync(w.Q, w.P1, w.E1, (Sbp, "138"), (Dbp, "82"));
        var later = await PreinterviewAsync(w.Q, w.P1, await SecondEncounterAsync(w.Q, w.P1), (Sbp, "141"), (Dbp, "82"));
        var (sbp, dbp, otherDbp) = (await PreAsync(pre, Sbp), await PreAsync(pre, Dbp), await PreAsync(later, Dbp));
        await PairLetterAsync(w, sbp, dbp);
        var (old, oldVersion) = await PairLetterAsync(w, sbp, dbp);
        await PrintOkAsync(w.Clerk, old, oldVersion);
        var upperName = (string)(await ScalarAdminAsync("SELECT name FROM records.measurement_item WHERE id = @i", ("i", Guid.Parse(w.Q.Items[Sbp]))))!;
        var folder = await ExportOkAsync(w);

        foreach (var (what, edits) in new (string, (string, JsonNode?)[])[]
                 {
                     ("上と下の入れ替え", [("sourceId", dbp.Id), ("source2Id", sbp.Id), ("valueText", "82"), ("value2Text", "138")]),
                     ("別の予診の版の下との組（値は同じ）", [("source2Id", otherDbp.Id)]),
                 })
        {
            var wrong = CopyOf(folder);
            ChangePair(wrong, old, oldVersion, edits);
            await RefusedAsync(w, wrong, what, "documents.blood_pressure_pair", w.P1, old.Id, oldVersion, sbp.Id, dbp.Id, otherDbp.Id, "138");
        }

        var single = CopyOf(folder);
        ChangePair(single, old, oldVersion, ("source2Id", null), ("value2Text", null), ("itemName", upperName));
        var target = await NewTargetAsync();
        await ImportsAsync(target, single, "組の行と、上だけの行");
        Assert.Equal("82|", string.Join('|', await TextsAsync(target.Database, "SELECT coalesce(value2_text, '') FROM documents.version_source WHERE tenant_id = @t ORDER BY 1 DESC", ("t", w.Tenant)))); // 組の行と、上だけの行
    }

    /// <summary>K7：渡し方を一度も読んでいない（標準の行がない）医療機関の書き出しは入る。</summary>
    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-592")]
    public async Task DOC27_K7_a_clinic_that_never_read_the_handover_methods_round_trips_without_the_standard_rows()
    {
        var w = await WorldAsync(catalogDrugs: true);
        await FinalPlanAsync(w);
        var folder = await ExportOkAsync(w);
        Assert.Empty(RowsOf(folder, HandoverMethods));
        var target = await NewTargetAsync();
        await ImportsAsync(target, folder, "標準の渡し方の行がない");
        await AssertSameRowsAsync(w, target);
    }

    // ---------- 細工 ----------

    /// <summary>
    /// 拒む側（X1・X4・X6・X8）。1つの正しい書き出しを写しては1か所だけ直し、どれも、その細工の規則で拒まれて何も書かれないことと、最後に、直していない書き出しが入ることを見る（止まった理由が細工であることの対照）。
    /// P1 の基本情報：第1版（確定の時点）、第2版（氏名と、誤った生年月日）、第3版（氏名だけが違う。確かめた版）。第4版は P1' にだけある。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-308")]
    [Trait("Hazard", "HZ-583")]
    [Trait("Hazard", "HZ-590")]
    [Trait("Hazard", "HZ-592")]
    public async Task DOC27_HZ308_K1_K3_K7_a_tampered_print_handover_or_method_is_refused_and_nothing_is_written()
    {
        var w = await WorldAsync(catalogDrugs: true);
        var b = await WorldAsync("kakuu-02", "架空第二クリニック", 50, catalogDrugs: true); // 同じ DB に実在する、別の医療機関
        var (foreign, foreignVersion) = await FinalPlanAsync(b);
        var foreignMethod = await MethodIdAsync(b.Clerk);
        var (dietitian, admin) = ((await StaffOfAsync(w.Q.S.Tenant, Role.Dietitian, 47)).Staff.StaffId.ToString(), w.Q.V.AdminStaff.StaffId.ToString());
        foreach (var day in new[] { "1975-01-02", "1975-01-03", "1975-01-04" }) await ChangePatientAsync(w, birthDate: day, patientId: w.P2);

        var (doc, version) = await FinalPlanAsync(w);
        var (_, unprinted) = await FinalPlanAsync(w, goal: "架空の別の目標");
        await ChangePatientAsync(w, name: "架空　花太郎", birthDate: "1980-04-20");
        var now = await ChangePatientAsync(w, birthDate: "1980-04-02");
        await PrintOkAsync(w.Clerk, doc, version, now);
        await CopyPrintOkAsync(w.Doctor, doc, version);
        await HandOverOkAsync(w, w.Clerk, doc, version, demographics: now);
        Assert.Equal((3, 4), ((int)await CountAsync("SELECT max(version)::bigint FROM patients.demographics_version WHERE patient_id = @p", ("p", Guid.Parse(w.P1))),
            (int)await CountAsync("SELECT max(version)::bigint FROM patients.demographics_version WHERE patient_id = @p", ("p", Guid.Parse(w.P2)))));

        var folder = await ExportOkAsync(w);
        string[] secrets = [w.P1, w.P2, w.E1, w.E2, doc.Id, version, unprinted, dietitian, admin, b.E1, b.P1, foreign.Id, foreignVersion, foreignMethod, Unknown, "太郎"];
        bool Handout(JsonObject r) => OfVersion(r, version) && (string?)r["printKind"] == "handout";
        bool Handed(JsonObject r) => OfVersion(r, version);
        async Task Tampered(string what, string rule, string file, Func<JsonObject, bool> which, params (string Key, JsonNode? Value)[] edits)
        {
            var copy = CopyOf(folder);
            Change(copy, file, which, edits);
            await RefusedAsync(w, copy, what, rule, secrets);
        }

        const string patient = "documents.document_patient", demographics = "documents.acknowledged_demographics", cannotPrint = "documents.staff_cannot_print";

        foreach (var (name, file, which) in new (string, string, Func<JsonObject, bool>)[] { ("印刷", Prints, Handout), ("交付", Handovers, Handed) })
        {
            await Tampered($"X1 {name}の患者を P1' に", patient, file, which, ("patientId", w.P2));
            foreach (var (what, number) in new[] { ("X8 確定の時点の版（氏名が同じ）", 1), ("X8 生年月日の違う途中の版", 2), ("X1 P1' にだけある番号の版", 4), ("X8 どこにもない版", 900) })
                await Tampered($"{what}を確かめた{name}", demographics, file, which, ("acknowledgedDemographicsVersion", number));
            await Tampered($"X6 {name}の職員を、その時点で管理栄養士だった職員に", cannotPrint, file, which, (file == Prints ? "printedBy" : "handedBy", dietitian));
            await Tampered($"X6 {name}の職員を、その時点で管理者だけだった職員に", cannotPrint, file, which, (file == Prints ? "printedBy" : "handedBy", admin));
        }

        await Tampered("X1 交付の受付を P1' の受付に", "documents.encounter_patient", Handovers, Handed, ("encounterId", w.E2));
        await Tampered("X8 渡すために刷った行がないのに「刷ってあった」交付", "documents.handover_not_printed", Prints, Handout, ("printKind", "copy"), ("purpose", "referral"), ("acknowledgedDemographicsVersion", null));
        await Tampered("X4 窓口で手渡しを使わない", "documents.handover_method_required", HandoverMethods, r => (string?)r["code"] == "in_person", ("active", false));

        // 別の医療機関に実在する ID は、見つからない ID と同じ規則で拒む
        foreach (var (what, rule, file, which, key, id) in new (string, string, string, Func<JsonObject, bool>, string, string)[]
                 {
                     ("交付の受付", "documents.encounter_patient", Handovers, Handed, "encounterId", b.E1), ("交付の患者", patient, Handovers, Handed, "patientId", b.P1),
                     ("交付の渡し方", "documents.handover_method_missing", Handovers, Handed, "methodId", foreignMethod), ("交付の版", "documents.version_missing", Handovers, Handed, "versionId", foreignVersion),
                     ("印刷の版", "documents.version_missing", Prints, Handout, "versionId", foreignVersion), ("印刷の患者", patient, Prints, Handout, "patientId", b.P1),
                 })
        {
            await Tampered($"{what}を別の医療機関の ID に", rule, file, which, (key, id));
            await Tampered($"{what}を見つからない ID に", rule, file, which, (key, Unknown));
        }

        var target = await NewTargetAsync();
        await ImportsAsync(target, folder, "直していない書き出し"); // 対照
        await AssertSameRowsAsync(w, target);
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Req", "NFR-015-1")]
    public async Task DOC27_REQ703_the_export_of_one_clinic_has_no_print_handover_or_method_of_the_other_clinic_in_any_file()
    {
        async Task<(World W, string[] Marks)> Seed(string code, string name, int slot)
        {
            var w = await WorldAsync(code, name, slot, catalogDrugs: true);
            await ReadAsync(await w.Admin.PostAsync(Methods, new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["label"] = $"目印{code}の渡し方", ["displayOrder"] = 9 }));
            var method = (string)(await MethodsAsync(w.Clerk)).Single(m => (string)m["label"]! == $"目印{code}の渡し方")[MethodIdName]!;
            var (doc, version) = await FinalPlanAsync(w);
            var printed = (string)(await PrintOkAsync(w.Clerk, doc, version))["printId"]!;
            await ReadAsync(await w.Clerk.PostAsync($"{Docs}/{doc.Id}/handovers", HandoverBody(doc, version, method, w.E1)));
            return (w, [$"目印{code}の渡し方", method, doc.Id, version, printed, (string)Assert.Single(await HandoverRowsAsync(version))["id"]!, w.Tenant.ToString("D", CultureInfo.InvariantCulture)]);
        }

        var a = await Seed("kakuu-01", "架空第一クリニック", 0);
        var b = await Seed("kakuu-02", "架空第二クリニック", 50);

        var raw = RawOf(await ExportOkAsync(a.W));

        foreach (var own in a.Marks) Assert.Contains(own, raw, StringComparison.OrdinalIgnoreCase);
        foreach (var other in b.Marks) Assert.False(raw.Contains(other, StringComparison.OrdinalIgnoreCase), "別の医療機関の印刷・交付・渡し方の行か目印が、書き出しにある");
    }
}
