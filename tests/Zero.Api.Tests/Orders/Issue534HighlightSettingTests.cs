using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 目立たせる日数の設定 orders.lab_review.highlight_after_days（lab-results-review.md 5.6・7.3。REQ-604 の5）のうち、受入テストにない確かめ
/// （architect の答え https://github.com/taiki510/ZERO/issues/534#issuecomment-7790073872 の「受入テストにない次の試験」の (a)〜(e)。(f) の書き出しは
/// TenantExport/Issue534OrdersSettingExportTests）。受入テスト（LV3・LV11）の中身は変えず、別の試験として足した。実装の PR（開発担当）が書いた。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "534")]
public sealed class Issue534HighlightSettingTests : Issue534LabReviewTestBase
{
    private static object Put(object? value, long expectedRevision, bool useDefault = false, string reason = "架空の運用の見直し（試験）") =>
        useDefault ? new { useDefault = true, expectedRevision, reason } : new { value, useDefault = false, expectedRevision, reason };

    private static async Task<JsonNode> SettingRowAsync(Browser admin)
    {
        var response = await admin.GetAsync("/api/settings");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Assert.Single((await JsonOf(response))!.AsArray(), s => (string)s!["key"]! == HighlightKey)!;
    }

    private async Task StoreRawAsync(LvCtx v, string jsonValue) =>
        await ScalarAdminAsync($"""
            INSERT INTO orders.setting (tenant_id, key, value, revision, updated_at, updated_by) VALUES (@t, @k, '{jsonValue}'::jsonb, 1, now(), @u)
            ON CONFLICT (tenant_id, key) DO UPDATE SET value = EXCLUDED.value
            """, ("t", v.S.Tenant.Id), ("k", HighlightKey), ("u", Guid.NewGuid()));

    [Theory]
    [InlineData("0")]
    [InlineData("91")]
    [InlineData("\"seven\"")]
    [InlineData("{\"days\": 7}")]
    [Trait("Req", "REQ-604-5")]
    public async Task LV11_an_unreadable_stored_value_falls_back_to_no_highlight_and_both_the_pending_list_and_the_settings_list_say_failSafe(string stored)
    {
        var v = await LvSetupAsync();
        var reportId = await LinkedReportAsync(v, "H-FS");
        await ShiftLinkedAtAsync(reportId, 30);
        await StoreRawAsync(v, stored);

        foreach (var scope in new[] { "mine", "all" })
        {
            var list = await PendingOkAsync(v.DoctorA, scope);
            Assert.Null(list["highlightAfterDays"]);
            Assert.Equal("failSafe", (string)list["highlightAfterDaysSource"]!);
            // 行があることを先に確かめる（行が0件だと次の All が何も確かめずに通る。PR #874 のコードレビューの推奨 R2）
            Assert.Contains(Items(list), i => (string)i["reportId"]! == reportId);
            Assert.All(Items(list), i => Assert.False((bool)i["overdue"]!)); // 読めない値は目立たせない側に倒す
        }

        var row = await SettingRowAsync(v.Admin);
        Assert.Equal("failSafe", (string)row["source"]!);
        Assert.Null(row["value"]);
        Assert.Equal("clinicalRule", (string)row["category"]!);
        Assert.Equal(1, (int)row["min"]!);
        Assert.Equal(90, (int)row["max"]!);
    }

    [Fact]
    [Trait("Req", "REQ-604-5")]
    public async Task LV11_use_default_returns_to_no_value_and_leaves_a_change_record()
    {
        var v = await LvSetupAsync();
        Assert.Equal("default", (string)(await PendingOkAsync(v.DoctorA))["highlightAfterDaysSource"]!);
        Assert.Equal(0, (int)(await SettingRowAsync(v.Admin))["revision"]!);

        AssertSuccess(await v.Admin.SendAsync(HttpMethod.Put, AuthzApi.Setting(HighlightKey), Put(7, 0)));
        var stored = await PendingOkAsync(v.DoctorA);
        Assert.Equal(7, (int)stored["highlightAfterDays"]!);
        Assert.Equal("stored", (string)stored["highlightAfterDaysSource"]!);

        AssertSuccess(await v.Admin.SendAsync(HttpMethod.Put, AuthzApi.Setting(HighlightKey), Put(null, 1, useDefault: true)));
        var back = await PendingOkAsync(v.DoctorA);
        Assert.Null(back["highlightAfterDays"]);
        Assert.Equal("default", (string)back["highlightAfterDaysSource"]!);
        var row = await SettingRowAsync(v.Admin);
        Assert.Equal("default", (string)row["source"]!);
        Assert.Equal(2, (int)row["revision"]!);

        // 変更の記録は2行（7 にした → 値なしに戻した）。値なしは NULL、前の値は 7
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM orders.setting_change WHERE tenant_id = @t", ("t", v.S.Tenant.Id)));
        Assert.Equal(1, await CountAsync(
            "SELECT count(*) FROM orders.setting_change WHERE tenant_id = @t AND revision = 2 AND value IS NULL AND old_value = '7'::jsonb", ("t", v.S.Tenant.Id)));
        // 古い revision での変更は 409 で、値は変わらない
        Assert.Equal(HttpStatusCode.Conflict, (await v.Admin.SendAsync(HttpMethod.Put, AuthzApi.Setting(HighlightKey), Put(14, 1))).StatusCode);
        Assert.Null((await PendingOkAsync(v.DoctorA))["highlightAfterDays"]);
    }

    [Fact]
    [Trait("Req", "REQ-604-5")]
    [Trait("Req", "NFR-017-1")]
    public async Task LV11_a_change_leaves_one_settings_changed_audit_pointing_at_the_change_record_without_the_value_or_the_reason()
    {
        var v = await LvSetupAsync();
        const string Reason = "架空の理由：外来の運用を見直した";
        var before = await AuditCountAsync(v.S.Tenant, "settings.changed");
        AssertSuccess(await v.Admin.SendAsync(HttpMethod.Put, AuthzApi.Setting(HighlightKey), Put(37, 0, reason: Reason)));
        Assert.Equal(before + 1, await AuditCountAsync(v.S.Tenant, "settings.changed"));

        var changeId = (Guid)(await ScalarAdminAsync("SELECT id FROM orders.setting_change WHERE tenant_id = @t", ("t", v.S.Tenant.Id)))!;
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM audit.audit_entry
            WHERE tenant_id = @t AND action = 'settings.changed' AND target_type = 'orders_setting_change' AND target_id = @c
            """, ("t", v.S.Tenant.Id), ("c", changeId)));
        var entry = (string)(await ScalarAdminAsync("""
            SELECT to_jsonb(a)::text FROM audit.audit_entry a WHERE tenant_id = @t AND action = 'settings.changed' AND target_id = @c
            """, ("t", v.S.Tenant.Id), ("c", changeId)))!;
        Assert.DoesNotContain("外来の運用", entry, StringComparison.Ordinal);
        Assert.DoesNotContain("highlight_after_days", entry, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-604-5")]
    [Trait("Hazard", "HZ-011")]
    public async Task LV11_one_tenants_setting_never_applies_to_another_tenants_pending_list_or_settings_list()
    {
        var v = await LvSetupAsync();
        AssertSuccess(await SetHighlightDaysAsync(v.Admin, 7));
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var (otherAdmin, _) = await StaffOfAsync(other.Tenant, Role.Admin, 45);

        var list = await PendingOkAsync(other.Physician);
        Assert.Null(list["highlightAfterDays"]);
        Assert.Equal("default", (string)list["highlightAfterDaysSource"]!);
        var row = await SettingRowAsync(otherAdmin);
        Assert.Equal("default", (string)row["source"]!);
        Assert.Equal(0, (int)row["revision"]!);
        Assert.Equal(7, (int)(await PendingOkAsync(v.DoctorA))["highlightAfterDays"]!); // 自分の医療機関には効いている
        // 別の医療機関の管理者は、revision 1 を名乗っても自分の医療機関の値（行なし＝revision 0）に対して 409 で、A の値を変えられない
        Assert.Equal(HttpStatusCode.Conflict, (await otherAdmin.SendAsync(HttpMethod.Put, AuthzApi.Setting(HighlightKey), Put(30, 1))).StatusCode);
        Assert.Equal(7, (int)(await PendingOkAsync(v.DoctorA))["highlightAfterDays"]!);
    }

    [Fact]
    [Trait("Req", "REQ-604-5")]
    [Trait("Req", "REQ-701")]
    public async Task LV11_only_the_admin_can_change_the_setting_and_a_refused_change_writes_nothing()
    {
        var v = await LvSetupAsync();
        foreach (var browser in new[] { v.DoctorA, v.Nurse, v.Dietitian, v.S.Clerk })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.SendAsync(HttpMethod.Put, AuthzApi.Setting(HighlightKey), Put(7, 0))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync("/api/settings")).StatusCode);
        }

        Assert.Equal(0, await CountAsync("SELECT count(*) FROM orders.setting_change WHERE tenant_id = @t", ("t", v.S.Tenant.Id)));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM orders.setting WHERE tenant_id = @t", ("t", v.S.Tenant.Id)));
        Assert.Null((await PendingOkAsync(v.DoctorA))["highlightAfterDays"]);
        // 整数でない値・小数・理由の欠けは 400
        Assert.Equal(HttpStatusCode.BadRequest, (await v.Admin.SendAsync(HttpMethod.Put, AuthzApi.Setting(HighlightKey), Put("7", 0))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await v.Admin.SendAsync(HttpMethod.Put, AuthzApi.Setting(HighlightKey), Put(7.5, 0))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await v.Admin.SendAsync(HttpMethod.Put, AuthzApi.Setting(HighlightKey), Put(7, 0, reason: " "))).StatusCode);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM orders.setting_change WHERE tenant_id = @t", ("t", v.S.Tenant.Id)));
    }

    // ---------- PR #854 の臨床安全レビューの推奨：LV-9・LV-13 の閲覧の記録を増分で見る ----------

    [Fact]
    [Trait("Req", "REQ-602-4")]
    public async Task LV9_reading_the_pending_list_with_an_unlink_notice_adds_exactly_one_patient_viewed_for_the_previous_patient()
    {
        var v = await LvSetupAsync();
        var reportId = await LinkedReportAsync(v, "H9-1");
        await ReviewCurrentOkAsync(v.DoctorB, reportId, v.C.P1);
        AssertSuccess(await UnlinkAsync(v.S.Clerk, reportId, 1, v.C.P1, reason: "検体の取り違えと検査会社から連絡"));

        var p1 = await CountAuditAsync(v.S.Tenant, "patient.viewed", v.C.P1);
        var p2 = await CountAuditAsync(v.S.Tenant, "patient.viewed", v.C.P2);
        Assert.Single(Items(await PendingOkAsync(v.DoctorB), "unlinkNotices"));
        Assert.Equal(p1 + 1, await CountAuditAsync(v.S.Tenant, "patient.viewed", v.C.P1)); // 知らせだけを読んだ増分
        Assert.Equal(p2, await CountAuditAsync(v.S.Tenant, "patient.viewed", v.C.P2));

        // 知らせのない医師の一覧の読みは、患者の閲覧を残さない（件数と範囲だけの監査）
        var p1Again = await CountAuditAsync(v.S.Tenant, "patient.viewed", v.C.P1);
        Assert.Empty(Items(await PendingOkAsync(v.DoctorA), "unlinkNotices"));
        Assert.Equal(p1Again, await CountAuditAsync(v.S.Tenant, "patient.viewed", v.C.P1));
    }

    [Fact]
    [Trait("Req", "REQ-302")]
    public async Task LV13_reading_the_patient_lab_results_adds_a_patient_viewed_for_that_patient_only()
    {
        var v = await LvSetupAsync();
        await LinkedReportAsync(v, "H13-1");
        foreach (var reader in new[] { v.DoctorA, v.Nurse, v.Dietitian })
        {
            var p1 = await CountAuditAsync(v.S.Tenant, "patient.viewed", v.C.P1);
            var p2 = await CountAuditAsync(v.S.Tenant, "patient.viewed", v.C.P2);
            await LabResultsOkAsync(reader, v.C.P1);
            Assert.Equal(p1 + 1, await CountAuditAsync(v.S.Tenant, "patient.viewed", v.C.P1)); // 7.1 の1回の読みで、ちょうど1件（PR #874 のコードレビューの推奨 R2）
            Assert.Equal(p2, await CountAuditAsync(v.S.Tenant, "patient.viewed", v.C.P2));
        }
    }
}
