using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 認証の設定（ロックの回数・時間、無操作の時間）を画面から変える口と、その記録（#84 の実装F。docs/specs/staff-administration.md 11.1、SA-60、SA-9、NFR-013 の1）。実装前の受入テスト。
/// これまでは運用者が DB で直接変えるしかなく、だれが・いつ・何から何へ変えたかが残らなかった。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
[Trait("Req", "SA-60")]
[Trait("Req", "NFR-013-1")]
public sealed class Issue84AuthSettingTests : Issue84SecuritySettingsTestBase
{
    private const string Table = "access.auth_setting_change";

    /// <summary>設定・既定値・下限・上限（tenant-settings.md 7.2）。</summary>
    private static readonly (string Key, int Default, int Min, int Max)[] Settings =
        [(SecuritySettings.LockoutCount, 5, 3, 10), (SecuritySettings.LockoutDuration, 30, 5, 1440), (SecuritySettings.IdleLock, 10, 1, 60)];

    private async Task<bool> LockedAfterAsync(TestUser user, int failures)
    {
        for (var i = 0; i < failures; i++)
        {
            Clock.Advance(TimeSpan.FromSeconds(1));
            using var wrong = await NewBrowser().LoginAsync(user, Clock.GetUtcNow(), password: Wrong);
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        return (await TryLoginAsync(user)).Status == HttpStatusCode.Unauthorized;
    }

    // ---- 記録 ----

    [Theory]
    [InlineData(SecuritySettings.LockoutCount, 3, 7)]
    [InlineData(SecuritySettings.LockoutDuration, 60, 15)]
    [InlineData(SecuritySettings.IdleLock, 5, 30)]
    public async Task SA60_a_change_keeps_who_when_what_from_and_to_and_why_and_the_audit_points_to_that_row_without_the_reason(string key, int first, int second)
    {
        var w = await TwoAdminsAsync();
        var initial = await SecuritySettings.ItemAsync(w.A, key);
        var (_, standard, min, max) = Settings.Single(s => s.Key == key);
        Assert.Equal((standard, "default", 0L, min, max), ((int)initial["value"]!, (string?)initial["source"], (long)initial["revision"]!, (int)initial["min"]!, (int)initial["max"]!));

        var firstAt = Clock.GetUtcNow();
        await SecuritySettings.PutOkAsync(w.A, key, first);
        Clock.Advance(TimeSpan.FromMinutes(3));
        var secondAt = Clock.GetUtcNow();
        await SecuritySettings.PutOkAsync(w.B, key, second, "2回目の見直し（試験）"); // 別の人が、続きから変える。別の管理者の承認は要らない（11.3）

        var after = await SecuritySettings.ItemAsync(w.A, key);
        Assert.Equal((second, "stored", 2L), ((int)after["value"]!, (string?)after["source"], (long)after["revision"]!));
        var rows = await AuthChangesAsync(w.Tenant);
        Assert.Equal(
            [
                (key, null, Invariant(first), 1L, w.AStaff.User.UserId, SecuritySettings.Reason, firstAt),
                (key, Invariant(first), Invariant(second), 2L, w.BStaff.User.UserId, "2回目の見直し（試験）", secondAt),
            ],
            rows.Select(r => (r.Key, r.Old, r.New, r.Revision, r.ChangedBy, r.Reason, r.ChangedAt)));
        foreach (var (row, actor) in rows.Zip(new[] { w.AStaff, w.BStaff }))
        {
            Assert.Equal(1, await AuditRowsAsync(w.Tenant, SecuritySettings.Changed, await UserIdOf(actor), Guid.Parse(row.Id)));
            Assert.Equal("auth_setting_change", await AuditTargetTypeAsync(w.Tenant, SecuritySettings.Changed, row.Id));
        }

        Assert.Equal(2, await AuditCountAsync(w.Tenant, SecuritySettings.Changed));
        var audited = (string)(await StaffUsage.ScalarAsync(Root,
            "SELECT string_agg((to_jsonb(a) - 'occurred_at')::text, ' ') FROM audit.audit_entry a WHERE tenant_id = @t AND action = 'settings.changed'", ("t", w.Tenant.Id)))!;
        foreach (var hidden in new[] { SecuritySettings.ReasonMark, "2回目の見直し", key }) Assert.DoesNotContain(hidden, audited, StringComparison.Ordinal); // 中身は履歴の表にだけ置く（13節）
        Assert.Empty(await RequestsAsync(w.Tenant)); // 申請は作らない
        foreach (var (other, value, _, _) in Settings.Where(s => s.Key != key)) Assert.Equal(value, (int)(await SecuritySettings.ItemAsync(w.A, other))["value"]!); // ほかの設定は動かない
    }

    [Fact]
    public async Task SA60_putting_a_setting_back_to_the_default_is_also_a_recorded_change()
    {
        var (tenant, admin, _) = await OneAdminAsync();
        await SecuritySettings.PutOkAsync(admin, SecuritySettings.LockoutCount, 3);
        using (var response = await SecuritySettings.PutDefaultAsync(admin, SecuritySettings.LockoutCount, 1)) await SecuritySettings.SavedAsync(response, SecuritySettings.LockoutCount, 1);

        var item = await SecuritySettings.ItemAsync(admin, SecuritySettings.LockoutCount);
        Assert.Equal((5, "default", 2L), ((int)item["value"]!, (string?)item["source"], (long)item["revision"]!));
        Assert.Equal([(null, "3"), ("3", null)], (await AuthChangesAsync(tenant)).Select(r => (r.Old, r.New)));
        var nurse = await NurseAsync(tenant);
        Assert.False(await LockedAfterAsync(nurse.User, 3), "既定（5回）に戻したのに、3回でロックされた");
    }

    // ---- 効く ----

    [Fact]
    [Trait("Req", "SA-9")]
    [Trait("Req", "NFR-005")]
    [Trait("Req", "NFR-012")]
    [Trait("Req", "NFR-007-1")]
    public async Task SA60_SA9_the_saved_values_take_effect_in_this_clinic_only()
    {
        var w = await TwoAdminsAsync();
        var other = await TwoAdminsAsync("kakuu-85", "架空八五医院");
        var (nurse, elsewhere) = (await NurseAsync(w.Tenant), await NurseAsync(other.Tenant));
        await SecuritySettings.PutOkAsync(w.A, SecuritySettings.LockoutCount, 3);
        await SecuritySettings.PutOkAsync(w.A, SecuritySettings.LockoutDuration, 5);

        Assert.True(await LockedAfterAsync(nurse.User, 3), "3回で止める設定なのに、止まらない");
        Assert.False(await LockedAfterAsync(elsewhere.User, 3), "別の医療機関（既定の5回）が、3回で止まった");
        Clock.Advance(TimeSpan.FromMinutes(6));
        await LoginAgainOkAsync(nurse.User); // 5分で解ける（既定の30分ではない）

        var (a, b) = (await LoginAgainOkAsync(w.AStaff.User), await LoginAgainOkAsync(other.AStaff.User));
        await SecuritySettings.PutOkAsync(a, SecuritySettings.IdleLock, 1);
        await SecuritySettings.ItemAsync(b, SecuritySettings.IdleLock);
        Clock.Advance(TimeSpan.FromMinutes(2));
        using (var locked = await a.GetAsync("/api/settings")) StaffUsage.AssertRefused(locked, "無操作1分の医療機関で、2分後");
        Assert.Equal((10, 0L), ((int)(await SecuritySettings.ItemAsync(b, SecuritySettings.IdleLock))["value"]!, await SecuritySettings.RevisionAsync(b, SecuritySettings.IdleLock)));
        Assert.Empty(await AuthChangesAsync(other.Tenant));
    }

    // ---- 断る ----

    [Fact]
    public async Task SA60_values_outside_the_range_wrong_types_and_malformed_bodies_are_400_and_nothing_is_left()
    {
        var (tenant, admin, _) = await OneAdminAsync();
        foreach (var (key, _, min, max) in Settings)
        {
            var before = await SettingsSnapshotAsync(tenant);
            foreach (var value in new[] { Invariant(min - 1), Invariant(max + 1), "0", "-1", "2147483648", "9223372036854775808", "5.5", "\"5\"", "true", "[5]", "{\"minutes\":5}", "null" })
            {
                using var response = await admin.SendAsync(HttpMethod.Put, AuthzApi.Setting(key), new JsonObject { ["value"] = JsonNode.Parse(value), ["useDefault"] = false, ["expectedRevision"] = 0, ["reason"] = "試験" });
                Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{key} = {value} が {(int)response.StatusCode}");
            }

            JsonObject Body(string field, JsonNode? value)
            {
                var body = new JsonObject { ["value"] = min, ["useDefault"] = false, ["expectedRevision"] = 0, ["reason"] = "試験" };
                body[field] = value;
                return body;
            }

            foreach (var body in new[] { Body("reason", "　 "), Body("reason", null), Body("reason", new string('あ', 501)), Body("expectedRevision", -1), Body("expectedRevision", "0"), Body("tenantId", tenant.Id.ToString()), Body("useDefault", true) })
            {
                using var response = await admin.SendAsync(HttpMethod.Put, AuthzApi.Setting(key), body);
                Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{key} の誤った本文が {(int)response.StatusCode}");
            }

            Assert.Equal(before, await SettingsSnapshotAsync(tenant));
            await SecuritySettings.PutOkAsync(admin, key, min); // 対照：範囲の端は通る
            await SecuritySettings.PutOkAsync(admin, key, max);
            using (var response = await SecuritySettings.PutDefaultAsync(admin, key, await SecuritySettings.RevisionAsync(admin, key))) Assert.Equal(HttpStatusCode.OK, response.StatusCode); // 次のキーの操作の間に、無操作で切れないように
        }

        using var unknown = await SecuritySettings.PutAsync(admin, "auth.password_length", 8, 0);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task SA60_a_stale_revision_and_two_changes_at_once_leave_exactly_one_change()
    {
        var w = await TwoAdminsAsync();
        await SecuritySettings.PutOkAsync(w.A, SecuritySettings.LockoutCount, 3);
        using (var again = await SecuritySettings.PutAsync(w.A, SecuritySettings.LockoutCount, 3, 0)) Assert.Equal(HttpStatusCode.Conflict, again.StatusCode); // 二度押し
        using (var stale = await SecuritySettings.PutAsync(w.B, SecuritySettings.LockoutCount, 10, 0))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            Assert.Equal(1L, (long)(await JsonOf(stale))!["revision"]!);
        }

        Assert.Equal(["3"], (await AuthChangesAsync(w.Tenant)).Select(r => r.New));

        var responses = await InOrderAsync(w.Tenant,
            () => SecuritySettings.PutAsync(w.A, SecuritySettings.IdleLock, 5, 0), () => SecuritySettings.PutAsync(w.B, SecuritySettings.IdleLock, 60, 0));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode));
        foreach (var response in responses) response.Dispose();
        Assert.Equal(5, (int)(await SecuritySettings.ItemAsync(w.A, SecuritySettings.IdleLock))["value"]!);
        Assert.Equal(2, (await AuthChangesAsync(w.Tenant)).Count);
        Assert.Equal(2, await AuditCountAsync(w.Tenant, SecuritySettings.Changed));
    }

    [Fact]
    public async Task SA60_only_an_admin_whose_session_is_open_and_whose_use_is_not_stopped_can_change_them()
    {
        var w = await TwoAdminsAsync();
        List<(Browser Browser, TestStaff Staff)> others = [];
        foreach (var role in new[] { Role.Physician, Role.Nurse, Role.Dietitian, Role.Clerk }) others.Add(await LoggedInAsync(w.Tenant, $"test-{role.ToString().ToLowerInvariant()}-11", role));
        var before = await SettingsSnapshotAsync(w.Tenant);

        foreach (var (browser, staff) in others)
        {
            using var response = await SecuritySettings.PutAsync(browser, SecuritySettings.LockoutCount, 10, 0);
            await AssertForbiddenAsync(response, staff.User.UserId);
            Assert.Equal(1, await DeniedCountAsync(w.Tenant, SettingsOperation, staff));
        }

        using (var anonymous = await SecuritySettings.PutAsync(NewBrowser(), SecuritySettings.LockoutCount, 10, 0)) StaffUsage.AssertRefused(anonymous, "ログインしていない人");
        using (var forged = await w.A.SendAsync(HttpMethod.Put, AuthzApi.Setting(SecuritySettings.LockoutCount), new { value = 10, useDefault = false, expectedRevision = 0, reason = "試験" }, withAntiforgery: false))
            Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        (await w.B.PostAsync(AuthApi.Lock)).Dispose();
        using (var locked = await SecuritySettings.PutAsync(w.B, SecuritySettings.LockoutCount, 10, 0)) StaffUsage.AssertRefused(locked, "ロック中の人");
        Assert.Equal(before, await SettingsSnapshotAsync(w.Tenant));

        // ロックを待つ間に止められた管理者の変更は、通らない（7.1）
        var b = await LoginAgainOkAsync(w.BStaff.User);
        var responses = await InOrderAsync(w.Tenant,
            () => StaffUsage.SendAsync(w.A, w.BStaff.StaffId, StaffUsage.Suspended, 0), () => SecuritySettings.PutAsync(b, SecuritySettings.LockoutCount, 10, 0));
        Assert.Equal(HttpStatusCode.OK, responses[0].StatusCode);
        StaffUsage.AssertRefused(responses[1], "待つ間に止められた人");
        foreach (var response in responses) response.Dispose();
        Assert.Equal(before, await SettingsSnapshotAsync(w.Tenant));
        await SecuritySettings.PutOkAsync(w.A, SecuritySettings.LockoutCount, 10); // 対照
    }

    [Fact]
    public async Task SA60_a_change_that_cannot_be_audited_leaves_nothing_and_the_same_request_works_afterwards()
    {
        var (tenant, admin, _) = await OneAdminAsync();
        var before = await SettingsSnapshotAsync(tenant);
        await using (await HoldAuditLockAsync(tenant))
        {
            using var failed = await SecuritySettings.PutAsync(admin, SecuritySettings.LockoutCount, 3, 0);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        }

        Assert.Equal(before, await SettingsSnapshotAsync(tenant));
        using (var retried = await SecuritySettings.PutAsync(admin, SecuritySettings.LockoutCount, 3, 0)) await SecuritySettings.SavedAsync(retried, SecuritySettings.LockoutCount, 0);
        Assert.Single(await AuthChangesAsync(tenant));
    }

    // ---- DB の守り ----

    [Fact]
    [Trait("Req", "SA-9")]
    [Trait("Req", "NFR-007")]
    public async Task SA60_SA9_the_application_can_only_append_to_the_history_and_never_sees_or_writes_rows_of_another_clinic()
    {
        var w = await TwoAdminsAsync();
        var other = await TwoAdminsAsync("kakuu-85", "架空八五医院");
        await SecuritySettings.PutOkAsync(w.A, SecuritySettings.LockoutCount, 3);
        await SecuritySettings.PutOkAsync(other.A, SecuritySettings.LockoutCount, 4);
        Assert.Equal(true, await StaffUsage.ScalarAsync(Root, "SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = @n::regclass", ("n", Table)));
        Assert.Equal(false, await StaffUsage.ScalarAsync(Root, "SELECT has_any_column_privilege('zero_app', @n, 'UPDATE') OR has_table_privilege('zero_app', @n, 'DELETE, TRUNCATE, TRIGGER')", ("n", Table)));
        Assert.Equal(false, await StaffUsage.ScalarAsync(Root, "SELECT has_table_privilege('zero_app', 'access.auth_setting', 'DELETE, TRUNCATE, TRIGGER')"));

        await using var app = await new IsolationDb(Root).OpenAppAsync();
        foreach (var sql in new[] { $"DELETE FROM {Table}", $"UPDATE {Table} SET reason = reason", $"TRUNCATE {Table}" })
        {
            await using var transaction = await IsolationDb.BeginForAsync(app, w.Tenant.Id.ToString());
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => IsolationDb.ExecAsync(app, sql, transaction))).SqlState);
        }

        await using (var transaction = await IsolationDb.BeginForAsync(app, w.Tenant.Id.ToString()))
        {
            Assert.Equal("3", await IsolationDb.ScalarAsync(app, $"SELECT string_agg(new_value::text, ',') FROM {Table}", transaction));
            Assert.Equal(1, await IsolationDb.ExecAsync(app, "UPDATE access.auth_setting SET lockout_failure_count = 4", transaction)); // 自分の医療機関の1行だけ
            var range = await Assert.ThrowsAsync<PostgresException>(() => IsolationDb.ExecAsync(app, "UPDATE access.auth_setting SET lockout_failure_count = 11", transaction));
            Assert.Equal(PostgresErrorCodes.CheckViolation, range.SqlState);
        }

        // 別の医療機関を名乗る行（別の医療機関の行の写し）は書けない
        await using (var foreign = await IsolationDb.BeginForAsync(app, w.Tenant.Id.ToString()))
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => IsolationDb.ExecAsync(app, "INSERT INTO access.auth_setting (tenant_id, lockout_failure_count) VALUES (@o, 10) ON CONFLICT (tenant_id) DO UPDATE SET lockout_failure_count = 10", foreign, ("o", other.Tenant.Id)));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }

        Assert.Equal(4, (int)(await SecuritySettings.ItemAsync(other.A, SecuritySettings.LockoutCount))["value"]!);
    }

    // ---- ほかの管理者への知らせ（9節） ----

    [Fact]
    [Trait("Req", "SA-52")]
    [Trait("Hazard", "HZ-803")]
    public async Task SA60_the_other_admins_are_told_who_changed_which_setting_from_what_to_what_and_the_one_who_did_it_is_not()
    {
        var w = await ClinicAsync();
        await SecuritySettings.PutOkAsync(w.A, SecuritySettings.LockoutCount, 10);
        var row = Assert.Single(await AuthChangesAsync(w.Tenant));

        foreach (var admin in new[] { w.B, w.C })
        {
            var notice = Assert.Single(await StaffDirectoryApi.NoticesAsync(admin));
            Assert.Equal(("auth_setting_change", row.Id, Notice.Admins, "user", SecuritySettings.LockoutCount, SecuritySettings.Reason),
                (notice.Kind, notice.Id, notice.Audience, notice.ActorKind, (string?)notice.Json["settingKey"], notice.Reason));
            StaffDirectoryApi.AssertPerson(w.AStaff, notice.Json["performedBy"], "変えた人");
            Assert.True(notice.Json["target"] is null, "医療機関の設定の変更に、対象の人が付いている");
            Assert.Equal((5, 10), ((int)notice.Json["before"]!["settingValue"]!, (int)notice.Json["after"]!["settingValue"]!)); // 初めての変更でも、前に効いていた値（既定値）を出す
            Assert.Equal((1, 0), await StaffDirectoryApi.CountAsync(admin));
        }

        Assert.Empty(await StaffDirectoryApi.NoticesAsync(w.A));
        using (var own = await StaffDirectoryApi.AckAsync(w.A, ("auth_setting_change", row.Id))) Assert.Equal(HttpStatusCode.NotFound, own.StatusCode);
        await StaffDirectoryApi.AckOkAsync(w.B, ("auth_setting_change", row.Id));
        Assert.Equal(((0, 0), (1, 0)), (await StaffDirectoryApi.CountAsync(w.B), await StaffDirectoryApi.CountAsync(w.C)));
    }
}
