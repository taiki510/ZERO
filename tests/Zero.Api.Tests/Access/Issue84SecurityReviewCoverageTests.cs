using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.Records;
using Zero.Api.Tests.TenantIsolation;
using Zero.Kernel.Settings;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 差の一覧に出るはずの変更が、出ない・承認済みに見えることがないか（#84 の実装F、PR #1414 のレビューの必須の指摘。docs/specs/staff-administration.md 11.2・21.7節）。
/// 実装者が、受入テストのほかに足した。取り込みの場面は <see cref="TenantExport.Issue84SecuritySettingsExportImplementationTests"/>。
/// </summary>
[Trait("Issue", "84")]
[Trait("Req", "SA-61")]
[Trait("Req", "NFR-013-2")]
[Trait("Hazard", "HZ-809")]
public sealed class Issue84SecurityReviewCoverageTests : Issue84SecuritySettingsTestBase
{
    private const string RequestMismatch = "request_mismatch";

    private const string OverdueDays = "care.extraction.overdue_days";
    private const string SinceLastVisitDays = "care.extraction.since_last_visit_days";
    private const string EarlyWindowDays = "care.extraction.early_window_days";
    private const string VisitClasses = "care.visit_classes";
    private const string GuideOverdueDays = "orders.next_visit_guide.overdue_after_days";

    /// <summary>変えられるが、設定の画面（GET /api/settings）には並べない設定。</summary>
    private static readonly string[] NotShown = [EarlyWindowDays, OverdueDays, SinceLastVisitDays, VisitClasses, GuideOverdueDays];

    private static List<string?> SettingKeysOf(JsonObject diff) => [.. SecurityReview.Entries(diff).Concat(SecurityReview.Unchanged(diff)).Select(e => (string?)e["settingKey"]).Where(k => k is not null)];

    // ---- 変えられる設定の全部 ----

    [Fact]
    public async Task SA61_every_key_that_the_settings_endpoint_accepts_is_in_the_difference_even_if_the_settings_screen_does_not_list_it()
    {
        var (_, admin, _) = await OneAdminAsync();
        await using var scope = Root.Services.CreateAsyncScope();
        var writable = scope.ServiceProvider.GetServices<ITenantSettingWriter>().SelectMany(w => w.Keys).ToList(); // PUT が渡すのは、この並びにあるキーだけ
        Assert.Subset(writable.ToHashSet(StringComparer.Ordinal), NotShown.ToHashSet(StringComparer.Ordinal)); // 対照：漏れていた5つも、並びにある

        var reviewed = SettingKeysOf(await SecurityReview.DiffAsync(admin));

        var missing = writable.Except(reviewed, StringComparer.Ordinal).ToList();
        Assert.True(missing.Count == 0, $"変えられるのに差の一覧に出ない設定：{string.Join("、", missing)}");
        using var response = await admin.GetAsync("/api/settings");
        var shown = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!.AsArray().Select(s => (string)s!["key"]!).ToList();
        Assert.Equal(NotShown.Order(StringComparer.Ordinal), reviewed.Except(shown).Order(StringComparer.Ordinal)); // 画面に並べるものは増えていない
    }

    [Theory]
    [InlineData(OverdueDays, """{"days":90}""", "null", "90")]
    [InlineData(SinceLastVisitDays, """{"off":true}""", "null", "null")]
    [InlineData(EarlyWindowDays, """{"days":7}""", "null", "7")]
    [InlineData(VisitClasses, """{"classes":["VR","AMB"]}""", """["AMB"]""", """["AMB","VR"]""")]
    [InlineData(GuideOverdueDays, "14", "null", "14")]
    [Trait("Hazard", "HZ-202")]
    public async Task SA61_a_change_to_a_setting_that_the_screen_does_not_list_is_shown_and_stays_after_it_was_put_back(string key, string value, string before, string after)
    {
        var w = await TwoAdminsAsync();
        var seen = SecurityReview.HashOf(await SecurityReview.ConfirmOkAsync(w.A));

        using (var saved = await SecuritySettings.PutAsync(w.B, key, Json(value), 0)) await SecuritySettings.SavedAsync(saved, key, 0);

        var diff = await SecurityReview.DiffAsync(w.A);
        var entry = SecurityReview.Only(diff, Difference.Changed, key);
        Assert.Equal((before, after), (SecurityReview.Value(entry["before"]), SecurityReview.Value(entry["after"])));
        Assert.NotEqual(seen, SecurityReview.HashOf(diff));
        using (var stale = await SecurityReview.ConfirmAsync(w.A, seen)) await StaffUsage.AssertProblemAsync(stale, HttpStatusCode.Conflict, "snapshot-changed");

        using (var back = await SecuritySettings.PutDefaultAsync(w.B, key, 1)) await SecuritySettings.SavedAsync(back, key, 1);
        SecurityReview.Only(await SecurityReview.DiffAsync(w.A), Difference.Changed, key);
    }

    [Theory]
    [InlineData("care.setting", OverdueDays)]
    [InlineData("care.setting", VisitClasses)]
    [InlineData("orders.setting", GuideOverdueDays)]
    [Trait("Hazard", "HZ-202")]
    public async Task SA61_an_unreadable_stored_value_of_a_setting_that_the_screen_does_not_list_is_shown_as_invalid(string table, string key)
    {
        var w = await TwoAdminsAsync();
        await TamperAsync(1, $"INSERT INTO {table} (tenant_id, key, value, revision, updated_at, updated_by) VALUES (@t, @k, '\"読めない値\"'::jsonb, 1, now(), @u)",
            ("t", w.Tenant.Id), ("k", key), ("u", await UserIdOf(w.AStaff)));

        for (var i = 0; i < 2; i++) SecurityReview.Only(await SecurityReview.ConfirmOkAsync(w.A), Difference.Invalid, key); // 確かめた後も残る
    }

    // ---- 予診の測定の範囲 ----

    [Fact]
    [Trait("Hazard", "HZ-132")]
    public async Task SA61_a_measurement_range_that_was_widened_and_put_back_is_still_shown_but_a_change_of_the_order_alone_is_not()
    {
        var w = await TwoAdminsAsync();
        var item = (await Issue1244Support.AddStandardAsync(w.A))["body_weight"];
        var key = $"records.measurement_item.{item}";
        async Task RangeAsync(int low, int high) => await Issue1244Support.ExpectAsync(await Issue1244Support.ChangeAsync(w.B, item, b => (b["rangeLow"], b["rangeHigh"]) = (low, high)), HttpStatusCode.OK, "範囲を変える");
        async Task OrderAsync(int order) => await Issue1244Support.ExpectAsync(await Issue1244Support.ChangeAsync(w.A, item, b => b["displayOrder"] = order), HttpStatusCode.OK, "並び順を変える");
        await RangeAsync(20, 200);
        await SecurityReview.ConfirmOkAsync(w.A);

        await OrderAsync(95);
        Assert.Empty(SecurityReview.Entries(await SecurityReview.DiffAsync(w.A)));

        await RangeAsync(1, 299);
        await RangeAsync(20, 200);
        await OrderAsync(96); // 範囲を変えた人を、後から並べ替えた人の名前で隠さない

        var entry = SecurityReview.Only(await SecurityReview.DiffAsync(w.A), Difference.Changed, key);
        foreach (var side in new[] { "before", "after" }) // 値は同じ範囲に戻っている（前の値は jsonb から読むので、項目の順は違う）
            Assert.Equal((20m, 200m), (entry[side]!["settingValue"]!["rangeLow"]!.GetValue<decimal>(), entry[side]!["settingValue"]!["rangeHigh"]!.GetValue<decimal>()));
        StaffDirectoryApi.AssertPerson(w.BStaff, Assert.Single(entry["changes"]!.AsArray())!["requestedBy"], "範囲を最後に変えた人");
        await SecurityReview.ConfirmOkAsync(w.A);
        Assert.Empty(SecurityReview.Entries(await SecurityReview.DiffAsync(w.A)));
    }

    [Fact]
    [Trait("Hazard", "HZ-132")]
    public async Task SA61_a_measurement_item_that_was_stopped_and_used_again_is_still_shown()
    {
        var w = await TwoAdminsAsync();
        var item = (await Issue1244Support.AddStandardAsync(w.A))["body_weight"];
        await SecurityReview.ConfirmOkAsync(w.A);

        await Issue1244Support.SetActiveAsync(w.B, item, false);
        await Issue1244Support.SetActiveAsync(w.B, item, true);

        SecurityReview.Only(await SecurityReview.DiffAsync(w.A), Difference.Changed, $"records.measurement_item.{item}");
    }

    // ---- 承認の使い回し ----

    /// <summary>この理由の差。確かめても消えないことも見る。</summary>
    private static async Task<JsonObject> AssertMismatchAsync(Browser admin)
    {
        JsonObject? entry = null;
        for (var i = 0; i < 2; i++)
        {
            var diff = await SecurityReview.ConfirmOkAsync(admin);
            var found = SecurityReview.Of(diff, Difference.Unrecorded).Where(e => (string?)e["unrecordedReason"] == RequestMismatch).ToList();
            Assert.True(found.Count == 1, $"{RequestMismatch} が {found.Count} 件。出た差：{string.Join("、", SecurityReview.Entries(diff).Select(SecurityReview.Describe))}");
            entry = found[0];
        }

        return entry!;
    }

    [Theory]
    [InlineData("setting")]
    [InlineData("self-approval")]
    [Trait("Req", "SA-62")]
    public async Task SA61_an_approval_of_another_request_reused_with_the_rights_of_the_application_is_an_unrecorded_difference(string what)
    {
        // 実行用の利用者（zero_app）の権限だけで足せる行。B が承認したのは職種の変更で、この設定・兼務ではない
        var w = await ClinicAsync();
        var approved = await RequestRolesAsync(w.A, w.Nurse, Role.Nurse, Role.Clerk);
        await ApproveOkAsync(w.B, approved);
        SecurityReview.AssertNothingUnrecorded(await SecurityReview.ConfirmOkAsync(w.C)); // 対照
        (string, object)[] forged = [("t", w.Tenant.Id), ("a", await UserIdOf(w.AStaff)), ("b", await UserIdOf(w.BStaff)), ("r", approved)];
        string[] statements = what == "setting"
            ?
            [
                """
                INSERT INTO access.permission_setting_change (tenant_id, key, old_value, new_value, reason, revision, changed_by, changed_at, change_request_id, approved_by, approval_kind)
                VALUES (@t, 'staff.patient_registration_roles', NULL, '["nurse"]'::jsonb, '試験', 1, @a, now(), @r, @b, 'other_admin')
                """,
                """
                INSERT INTO access.permission_setting (tenant_id, key, value, revision, updated_at, updated_by)
                SELECT @t, 'staff.patient_registration_roles', '["nurse"]'::jsonb, 1, now(), @a WHERE @r <> @b
                """,
            ]
            :
            [
                """
                INSERT INTO access.approval_policy_change (id, tenant_id, self_approval_before, self_approval_after, revision, actor_kind, changed_by, change_request_id, approved_by, approval_kind, reason, changed_at)
                VALUES (gen_random_uuid(), @t, false, true, 1, 'user', @a, @r, @b, 'other_admin', '試験', now())
                """,
                "INSERT INTO access.approval_policy (tenant_id, self_approval, revision) SELECT @t, true, 1 WHERE @r <> @b AND @a <> @b",
            ];
        await using (var app = await new IsolationDb(Root).OpenAppAsync())
        await using (var transaction = await IsolationDb.BeginForAsync(app, w.Tenant.Id.ToString()))
        {
            foreach (var sql in statements) Assert.Equal(1, await IsolationDb.ExecAsync(app, sql, transaction, forged));
            await transaction.CommitAsync(TestContext.Current.CancellationToken);
        }

        var entry = await AssertMismatchAsync(w.C);

        Assert.Equal(what == "setting" ? SecuritySettings.Registration : null, (string?)entry["settingKey"]);
        if (what == "setting") Assert.Equal("[\"nurse\"]", SecurityReview.Value(entry["after"]));
        else Assert.True((bool)entry["after"]!["selfApproval"]!);
        Assert.Null(entry["staff"]); // 職種の変更の対象の人の差にはしない
    }

    [Theory]
    [InlineData("setting-value")]
    [InlineData("setting-default")]
    [InlineData("setting-key")]
    [InlineData("roles-value")]
    [InlineData("roles-person")]
    [InlineData("usage-person")]
    [InlineData("usage-direction")]
    [InlineData("requester")]
    public async Task SA61_a_history_row_that_differs_from_the_request_it_points_to_is_an_unrecorded_difference(string what)
    {
        var w = await ClinicAsync();
        var other = await NurseAsync(w.Tenant, 2);
        await ChangeSettingByTwoAsync(w.Tenant, w.A, w.B, SecuritySettings.Registration, "nurse");
        await ApproveOkAsync(w.B, await RequestRolesAsync(w.A, w.Nurse, Role.Nurse, Role.Clerk));
        await StaffUsage.DisableOkAsync(Root, w.A, w.Doctor.StaffId);
        await ApproveOkAsync(w.B, await RequestUsageAsync(w.A, w.Doctor, StaffUsage.Active));
        SecurityReview.AssertNothingUnrecorded(await SecurityReview.DiffAsync(w.C)); // 対照
        (string, object) t = ("t", w.Tenant.Id);
        const string Usage = "UPDATE access.user_usage_change SET {0} WHERE tenant_id = @t AND change_request_id IS NOT NULL AND status_before = 'disabled'";
        await (what switch
        {
            "setting-value" => TamperAsync(1, """UPDATE access.permission_setting_change SET new_value = '["clerk","nurse"]'::jsonb WHERE tenant_id = @t""", t),
            "setting-default" => TamperAsync(1, "UPDATE access.permission_setting_change SET new_value = NULL WHERE tenant_id = @t", t),
            "setting-key" => TamperAsync(1, "UPDATE access.permission_setting_change SET key = 'staff.delegated_entry.record' WHERE tenant_id = @t", t),
            "roles-value" => TamperAsync(1, "UPDATE access.staff_role_change SET roles_after = ARRAY['nurse', 'physician'] WHERE tenant_id = @t AND change_request_id IS NOT NULL", t),
            "roles-person" => TamperAsync(1, "UPDATE access.staff_role_change SET staff_id = @s WHERE tenant_id = @t AND change_request_id IS NOT NULL", t, ("s", other.StaffId)),
            "usage-person" => TamperAsync(1, string.Format(System.Globalization.CultureInfo.InvariantCulture, Usage, "user_id = @u, revision = 1"), t, ("u", await UserIdOf(other))),
            "usage-direction" => TamperAsync(1, string.Format(System.Globalization.CultureInfo.InvariantCulture, Usage, "status_before = 'active', status_after = 'disabled'"), t),
            _ => TamperAsync(1, "UPDATE access.permission_setting_change SET changed_by = @u WHERE tenant_id = @t", t, ("u", await UserIdOf(w.CStaff))),
        });

        var entry = await AssertMismatchAsync(w.C);

        var (key, staff) = what switch
        {
            "setting-key" => (SecuritySettings.DelegatedRecord, null),
            "setting-value" or "setting-default" or "requester" => (SecuritySettings.Registration, null),
            "roles-value" => (null, w.Nurse),
            "usage-direction" => (null, w.Doctor),
            _ => ((string?)null, (TestStaff?)other),
        };
        Assert.Equal((key, staff?.User.UserId), ((string?)entry["settingKey"], (string?)entry["staff"]?["userId"])); // 行に書かれている項目として出す
    }
}
