using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;
using static Zero.Api.Tests.TenantExport.TenantExportTestBase;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 印刷・交付・渡し方・設定の取り込みで当たる規則の符号（#550 の C。docs/specs/documents.md 11節の X1・X4・X6・X8、tenant-export.md 31節）と、設計メモの21節で決めた API の振る舞いの、実装の試験。
/// 断った取り込みは、取り込み先に無効の医療機関を残す（tenant-export.md 6節）。同じ取り込み先へ2回目を入れると「既にある」で断られ、細工の規則に当たらないので、1つの細工ごとに新しい取り込み先を使う。
/// </summary>
[Trait("Issue", "550")]
public sealed class Issue550OutputRuleTests : Issue550PrintBase, IAsyncLifetime
{
    private const string Unknown = "00000000-0000-4000-8000-000000000550";

    private readonly List<DirectoryInfo> _directories = [];
    private readonly List<TargetSite> _targets = [];

    public new ValueTask InitializeAsync() => base.InitializeAsync();

    public new async ValueTask DisposeAsync()
    {
        foreach (var target in _targets) await target.DisposeAsync();
        foreach (var directory in _directories) directory.Delete(recursive: true);
        await base.DisposeAsync();
    }

    private string NewFolder()
    {
        var parent = Directory.CreateTempSubdirectory("zero-export-550o-");
        _directories.Add(parent);
        return Path.Combine(parent.FullName, "out");
    }

    private async Task<string> ExportAsync(World w)
    {
        var folder = NewFolder();
        var (exit, output) = await RunAsync(Root.Database, "", "--export-tenant", w.Q.S.Tenant.Code, folder);
        Assert.True(exit == 0, output);
        return folder;
    }

    private async Task<(int Exit, string Output)> ImportToNewTargetAsync(string folder)
    {
        var root = new ZeroApiFactory();
        await root.InitializeAsync();
        var target = new TargetSite(root, Clock);
        _targets.Add(target);
        var (migrated, log) = await RunAsync(root.Database, "", "--migrate");
        Assert.True(migrated == 0, log);
        return await TenantExportTestBase.ImportAsync(target, folder);
    }

    private string Tampered(string folder, string table, Func<JsonObject, bool> which, Action<JsonObject> edit)
    {
        var copy = NewFolder();
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(copy, Path.GetRelativePath(folder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            System.IO.File.Copy(file, to);
        }

        Rewrite(copy, $"documents/{table}.ndjson", rows =>
        {
            var hits = rows.Where(which).ToList();
            Assert.NotEmpty(hits);
            hits.ForEach(edit);
            return rows;
        });
        return copy;
    }

    /// <summary>細工1つごとに、当たった規則がちょうどその符号で、出力に ID・氏名が出ない。直していない書き出しは入る。</summary>
    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-308")]
    [Trait("Hazard", "HZ-583")]
    [Trait("Hazard", "HZ-590")]
    [Trait("Hazard", "HZ-592")]
    public async Task DOC27_HZ308_each_tampering_of_a_print_a_handover_a_method_or_a_setting_is_refused_by_its_own_rule()
    {
        var w = await WorldAsync(catalogDrugs: true);
        AssertSuccess(await PutSettingAsync(w.Admin, ReviewSetting, 4));
        var dietitian = (await StaffOfAsync(w.Q.S.Tenant, Role.Dietitian, 47)).Staff.StaffId.ToString();
        var admin = w.Q.V.AdminStaff.StaffId.ToString();
        var (doc, version) = await FinalPlanAsync(w);
        await ChangePatientAsync(w, name: "架空　花太郎", birthDate: "1980-04-20");
        var now = await ChangePatientAsync(w, birthDate: "1980-04-02");
        await PrintOkAsync(w.Clerk, doc, version, now);
        await CopyPrintOkAsync(w.Doctor, doc, version);
        await HandOverOkAsync(w, w.Clerk, doc, version, demographics: now);
        var folder = await ExportAsync(w);
        string[] secrets = [w.P1, w.P2, w.E1, w.E2, doc.Id, version, dietitian, admin, Unknown, "太郎"];

        const string print = "document_print", handover = "document_handover", method = "handover_method", setting = "setting_change";
        static bool Handout(JsonObject r) => (string?)r["printKind"] == "handout";
        static bool Copy(JsonObject r) => (string?)r["printKind"] == "copy";
        static bool Any(JsonObject r) => true;
        static bool InPerson(JsonObject r) => (string?)r["code"] == "in_person";
        foreach (var (what, table, which, edit, rule) in new (string, string, Func<JsonObject, bool>, Action<JsonObject>, string)[]
                 {
                     ("印刷の患者", print, Handout, r => r["patientId"] = w.P2, "documents.document_patient"),
                     ("交付の患者", handover, Any, r => r["patientId"] = w.P2, "documents.document_patient"),
                     ("印刷の版", print, Handout, r => r["versionId"] = Unknown, "documents.version_missing"),
                     ("交付の版", handover, Any, r => r["versionId"] = Unknown, "documents.version_missing"),
                     ("交付の受付が別の患者", handover, Any, r => r["encounterId"] = w.E2, "documents.encounter_patient"),
                     ("交付の受付が見つからない", handover, Any, r => r["encounterId"] = Unknown, "documents.encounter_patient"),
                     ("渡し方が見つからない", handover, Any, r => r["methodId"] = Unknown, "documents.handover_method_missing"),
                     ("確かめた版が、氏名の同じ確定の時点の版", print, Handout, r => r["acknowledgedDemographicsVersion"] = 1, "documents.acknowledged_demographics"),
                     ("確かめた版が、生年月日の違う途中の版", handover, Any, r => r["acknowledgedDemographicsVersion"] = 2, "documents.acknowledged_demographics"),
                     ("確かめた版がない", handover, Any, r => r["acknowledgedDemographicsVersion"] = 900, "documents.acknowledged_demographics"),
                     ("刷った行がないのに、刷ってあった交付", print, Handout, r => (r["printKind"], r["purpose"], r["acknowledgedDemographicsVersion"]) = ("copy", "referral", null), "documents.handover_not_printed"),
                     ("刷った職員が管理栄養士", print, Handout, r => r["printedBy"] = dietitian, "documents.staff_cannot_print"),
                     ("渡した職員が管理者だけ", handover, Any, r => r["handedBy"] = admin, "documents.staff_cannot_print"),
                     ("目的のない写し", print, Copy, r => r["purpose"] = null, "documents.print"),
                     ("知らない目的", print, Copy, r => r["purpose"] = "unknown", "documents.print"),
                     ("目的のある渡すための印刷", print, Handout, r => r["purpose"] = "referral", "documents.print"),
                     ("渡すための印刷に、別の患者の値を確かめた印", print, Handout, r => r["unlinkedSourcesAcknowledged"] = true, "documents.print"),
                     ("要約値の長さ", print, Handout, r => r["composedSha256"] = "00", "documents.print"),
                     ("印刷の番号の重なり", print, Copy, r => r["printNumber"] = 1, "value.duplicate"),
                     ("窓口で手渡しを使わない", method, InPerson, r => r["active"] = false, "documents.handover_method_required"),
                     ("渡し方の名前が空白だけ", method, InPerson, r => r["label"] = "　", "documents.handover_method"),
                     ("設定の値が範囲の外", setting, Any, r => r["value"] = "25", "documents.setting_invalid"),
                     ("設定の値が JSON でない", setting, Any, r => r["value"] = "四", "documents.setting_invalid"),
                     ("設定の記録が途切れる", setting, Any, r => r["revision"] = 2, "documents.setting_history_inconsistent"),
                 })
        {
            var (exit, output) = await ImportToNewTargetAsync(Tampered(folder, table, which, edit));
            var rules = string.Join(",", Regex.Matches(output, @"規則 (\S+) ").Select(m => m.Groups[1].Value).Distinct());
            Assert.True(exit != 0 && rules == rule, $"{what}：{rule} のはずが {rules}（{exit}）");
            foreach (var secret in secrets) Assert.False(output.Contains(secret, StringComparison.OrdinalIgnoreCase), $"{what}：出力に値か ID が出た");
        }

        var (ok, log) = await ImportToNewTargetAsync(folder); // 対照
        Assert.True(ok == 0, log);
    }

    /// <summary>
    /// 設定を変えた理由の入口（職員の設定の共通の口）は、タブ・CRLF・ゼロ幅の文字・並びを変える印も受け付ける。変更の記録は直せないので、取り込みが拒むと、その医療機関の書き出しを二度と戻せない（X8）。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-333")]
    [Trait("Hazard", "HZ-308")]
    public async Task DOC27_X8_a_reason_of_a_setting_change_with_a_tab_a_line_break_or_an_invisible_character_does_not_stop_the_import()
    {
        var w = await WorldAsync(catalogDrugs: true);
        string[] reasons = ["架空の理由\t表から貼った", "架空の理由\r\n2行目", "架空の\u200B理由", "架空の\u202E理由\u2028次"];
        foreach (var (reason, revision) in reasons.Select((r, i) => (r, i)))
        {
            AssertSuccess(await w.Admin.SendAsync(HttpMethod.Put, AuthzApi.Setting(ReviewSetting), new { value = 4 + revision, useDefault = false, expectedRevision = revision, reason }));
        }

        var folder = await ExportAsync(w);
        Assert.Equal(reasons, RowsOf(folder, "documents/setting_change.ndjson").OrderBy(r => (int)r["revision"]!).Select(r => (string)r["reason"]!)); // 直されずに残っている
        var (exit, output) = await ImportToNewTargetAsync(folder);
        Assert.True(exit == 0, output);
    }

    /// <summary>
    /// 写しを刷ろうとして断られたことは、口の権限で断る職員（管理栄養士）だけでなく、口を通ってから断る職員（看護師・医事職員）でも、拒否の記録と監査に1件ずつ残る（REQ-701 の5）。
    /// 要求の患者・文書の ID は残さない。医師が刷れたときは増えない。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-600")]
    public async Task DOC19_REQ701_5_every_refused_copy_leaves_one_denial_and_one_audit_entry_whatever_the_role()
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w);
        Task<long> Denials() => CountAsync("SELECT count(*) FROM access.authorization_denial WHERE tenant_id = @t", ("t", w.Tenant));
        Task<long> Audits() => CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'authorization.denied' AND outcome = 'denied'", ("t", w.Tenant));
        Task<long> OfContent(Guid staff) => CountAsync("SELECT count(*) FROM access.authorization_denial WHERE tenant_id = @t AND operation = 'document.write.view' AND actor_user_id = (SELECT user_id FROM access.staff WHERE id = @s)", ("t", w.Tenant), ("s", staff));

        foreach (var (browser, staff) in new[] { (w.Nurse, w.Q.NurseStaff.StaffId), (w.Clerk, w.Q.S.ClerkStaffId), (w.Dietitian, (Guid?)null) })
        {
            for (var n = 1; n <= 2; n++)
            {
                var (denials, audits) = (await Denials(), await Audits());
                Assert.Equal(HttpStatusCode.Forbidden, (await CopyPrintRawAsync(browser, doc, version)).StatusCode);
                Assert.Equal((denials + 1, audits + 1), (await Denials(), await Audits()));
                if (staff is { } id) Assert.Equal(n, await OfContent(id));
            }
        }

        Assert.Equal(0, await CountAsync("""
            SELECT (SELECT count(*) FROM audit.audit_entry a WHERE a.tenant_id = @t AND a.action = 'authorization.denied' AND (a.patient_id IS NOT NULL OR a.target_id IS NOT NULL))
                 + (SELECT count(*) FROM access.authorization_denial d WHERE d.tenant_id = @t AND (to_jsonb(d)::text LIKE '%' || @p || '%' OR to_jsonb(d)::text LIKE '%' || @d || '%'))
            """, ("t", w.Tenant), ("p", w.P1), ("d", doc.Id)));
        var before = (await Denials(), await Audits());
        await CopyPrintOkAsync(w.Doctor, doc, version);
        Assert.Equal(before, (await Denials(), await Audits()));
    }

    /// <summary>刷った後に職種の変わった職員の行は拒まない（X6）。役割の変更は印刷より後の時刻でなければ、試験の場面にならない。</summary>
    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-308")]
    public async Task DOC27_K3_the_print_and_the_handover_of_staff_who_later_became_only_administrators_are_imported()
    {
        var w = await WorldAsync(catalogDrugs: true);
        var (doc, version) = await FinalPlanAsync(w);
        await PrintOkAsync(w.Nurse, doc, version);
        await HandOverOkAsync(w, w.Clerk, doc, version);
        var (approver, _) = await StaffOfAsync(w.Q.S.Tenant, Role.Admin, 49); // 管理者の職種を付けるので、別の管理者の承認が要る（#84）
        foreach (var staff in new[] { w.Q.NurseStaff.StaffId, w.Q.S.ClerkStaffId })
        {
            await PutRolesApprovedAsync(w.Admin, approver, staff, "架空の理由：職種の変更", Role.Admin);

            // 職種の変更の日時は試験の固定の時計で、印刷・交付は DB の now() で入る。刷った後に変わった並びになるよう、DB の今にそろえる（#609 の PB8 と同じ）
            await ExecAdminAsync("UPDATE access.staff_role_change SET changed_at = now() WHERE id = (SELECT max(id) FROM access.staff_role_change WHERE staff_id = @n)", ("n", staff));
        }

        var (exit, output) = await ImportToNewTargetAsync(await ExportAsync(w));

        Assert.True(exit == 0, output);
    }

    /// <summary>
    /// 6.8 の表の7は差し込みごとに見る：2つの報告の片方だけを確認しても、渡すための印刷・写し・交付は止まる（「どれか1つに確認があれば通す」誤りを落とす）。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-585")]
    [Trait("Hazard", "HZ-589")]
    public async Task DOC18_HZ585_a_review_of_one_of_two_relinked_reports_is_not_enough_to_print_copy_or_hand_over()
    {
        var w = await WorldAsync();
        var (one, two) = (await ReviewedLabAsync(w, "R-1"), await ReviewedLabAsync(w, "R-2", fpg: "133"));
        var (doc, version) = await LabPlanAsync(w, ("hba1c", await LabAsync(one)), ("fpg", await LabAsync(two, "FPG")));
        foreach (var report in new[] { one, two })
        {
            await UnlinkOkAsync(w.Q, report, w.P1);

            // 同じ採取日の別の報告の取消を知らせたうえで結び付ける（#1133）
            AssertSuccess(await LinkSeeingUnlinksAsync(w.Clerk, report, w.P1, await DemographicsVersionOfAsync(w.Clerk, w.P1), 2, null, w.Q.S.PhysicianStaff.StaffId, "結び直し（試験の理由）"));
        }

        await ReviewCurrentOkAsync(w.DoctorB, one, w.P1);
        await CannotHandOutAsync(w, doc, version, Unreviewed);
        await StoppedAsync(w, Unreviewed, () => CopyPrintRawAsync(w.DoctorB, doc, version));

        await ReviewCurrentOkAsync(w.DoctorB, two, w.P1);
        await PrintAndHandOverAsync(w, doc, version);
        await CopyPrintOkAsync(w.DoctorB, doc, version);
    }

    /// <summary>21節：取消した文書の古い版の交付は「取消の後」。写しの頭は、取消と、置き換えられた版であることの両方を言う。</summary>
    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-592")]
    [Trait("Hazard", "HZ-596")]
    public async Task DOC21_HZ592_HZ596_an_old_version_of_a_cancelled_document_says_cancelled_and_its_copy_also_says_it_was_replaced()
    {
        var w = await WorldAsync();
        var (doc, v1) = await FinalPlanAsync(w);
        await PrintAndHandOverAsync(w, doc, v1);
        var v2 = await NextVersionAsync(w, doc, v1);
        await CancelDocAsync(w.Doctor, doc, v2);

        Assert.Equal("cancelled-after-handover", (string?)(await RowAsync(w.Clerk, doc, v1))[HandoverStateName]);
        Assert.Equal($"写し　取消（{SlashDate(w.Today)}。この版は第2版に置き換え）", (string)PagesOf(await CopyPrintOkAsync(w.Doctor, doc, v1))[0]["copyText"]!);
        Assert.Equal($"写し　取消（{SlashDate(w.Today)}）", (string)PagesOf(await CopyPrintOkAsync(w.Doctor, doc, v2))[0]["copyText"]!);
    }

    /// <summary>渡し方：同じ要求の送り直しは増やさず、中身が違えば 409。別の医療機関の渡し方は、見つからないものと同じ 404 で変わらない。</summary>
    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Req", "NFR-015-1")]
    [Trait("Hazard", "HZ-592")]
    public async Task DOC20_K7_a_method_is_added_once_and_another_clinics_method_is_the_same_404_as_an_unknown_one()
    {
        var w = await WorldAsync();
        var b = await WorldAsync("kakuu-02", "架空第二クリニック", 50);
        var body = new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["label"] = "架空の訪問で手渡し", ["displayOrder"] = 40 };
        var added = await ReadAsync(await w.Admin.PostAsync(Methods, body.DeepClone()));
        var again = await w.Admin.PostAsync(Methods, body.DeepClone());
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.True(JsonNode.DeepEquals(added, await ReadAsync(again)));
        await FailAsync(await w.Admin.PostAsync(Methods, With(body.DeepClone().AsObject(), ("label", "架空の別の名前"))), HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal(4, (await MethodsAsync(w.Clerk)).Length);

        var before = await DocumentsFingerprintAsync(w.Tenant, "documents.handover_method");
        foreach (var id in new[] { (string)added[MethodIdName]!, Unknown })
            Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.SendAsync(HttpMethod.Patch, $"{Methods}/{id}", new JsonObject { ["active"] = false })).StatusCode);
        Assert.Equal(before, await DocumentsFingerprintAsync(w.Tenant, "documents.handover_method"));
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Admin.SendAsync(HttpMethod.Patch, $"{Methods}/{(string)added[MethodIdName]!}", new JsonObject { ["active"] = null })).StatusCode);
    }

    /// <summary>見直しの月数は、設定の画面が読む一覧に、範囲・単位と、保存した値・出どころつきで出る。既定の数は出さない（12節）。</summary>
    [Fact]
    [Trait("Req", "REQ-333")]
    [Trait("Hazard", "HZ-595")]
    public async Task DOC22_the_setting_is_listed_with_its_range_and_without_a_suggested_number()
    {
        var w = await WorldAsync();
        async Task<JsonObject> Item() => Objects(await ReadAsync(await w.Admin.GetAsync("/api/settings"))).Single(o => (string?)o["key"] == ReviewSetting);

        var unset = await Item();
        Assert.Equal((1, 24, "month", null, null), ((int)unset["min"]!, (int)unset["max"]!, (string)unset["unit"]!, unset["value"]?.ToJsonString(), unset["default"]?.ToJsonString()));
        AssertSuccess(await PutSettingAsync(w.Admin, ReviewSetting, 6));
        Assert.Equal(("6", "stored"), ((await Item())["value"]!.ToJsonString(), (string)(await Item())["source"]!));
    }
}
