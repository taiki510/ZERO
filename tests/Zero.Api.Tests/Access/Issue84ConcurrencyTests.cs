using System.Net;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 2人の管理者が同時に互いを操作したとき・ロックを待つ間に操作の資格を失ったとき（#84 の実装A。SA-31、SA-6 のうち停止の競合。
/// docs/specs/staff-administration.md 4.2 の不変条件1・6.4・7.1）。実装前の受入テスト。
/// どちらが先かは、医療機関ごとの勧告ロックを試験が握って要求を1つずつ列に並べ、放すことで決める。
/// </summary>
[Trait("Issue", "84")]
public sealed class Issue84ConcurrencyTests : Issue84UsageTestBase
{
    private const string RolesOperation = "staff.roles.update";

    private async Task<HttpResponseMessage> CallAsync(string operation, Browser admin, TestStaff target) => operation switch
    {
        "suspend" => await StaffUsage.SendAsync(admin, target.StaffId, StaffUsage.Suspended, (await StateAsync(target)).Revision),
        "resume" => await StaffUsage.SendAsync(admin, target.StaffId, StaffUsage.Active, (await StateAsync(target)).Revision),
        "disable" => await StaffUsage.SendAsync(admin, target.StaffId, StaffUsage.Disabled, (await StateAsync(target)).Revision),
        "reset" => await ResetAsync(admin, target),
        "enrol" => await EnrolAsync(admin, target),
        "remove" => await RemoveFactorAsync(admin, target),
        "unlock" => await UnlockAsync(admin, target),
        "roles" => await admin.SendAsync(HttpMethod.Put, AuthzApi.StaffRoles(target.StaffId), RolesBody(NurseAndClerk)),
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
    };

    private static string DenialOf(string operation) => operation switch
    {
        "suspend" or "resume" or "disable" => ManageOperation,
        "roles" => RolesOperation,
        _ => CredentialOperation,
    };

    /// <summary>先に並んだ A の操作（対象 B）が通り、後の B の操作（対象 A）が 403 で止まる。組の両方の順を並べる。</summary>
    [Theory]
    [InlineData("remove", "remove")]
    [InlineData("suspend", "reset")]
    [InlineData("reset", "suspend")]
    [InlineData("suspend", "remove")]
    [InlineData("remove", "suspend")]
    [InlineData("reset", "reset")]
    [InlineData("suspend", "suspend")]
    [InlineData("suspend", "enrol")]
    [InlineData("enrol", "suspend")]
    [InlineData("suspend", "roles")]
    [Trait("Req", "SA-31")]
    [Trait("Req", "SA-6")]
    public async Task SA31_when_two_admins_act_on_each_other_the_later_one_is_403_with_a_denial_record_and_a_usable_admin_remains(string first, string later)
    {
        var (tenant, browserA, staffA) = await OneAdminAsync();
        var (browserB, staffB) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        var credentialsA = await StaffUsage.CredentialsAsync(Root, staffA.StaffId);
        var stateA = await StateAsync(staffA);

        await using var gate = await StaffOperationGate.HoldAsync(Root, tenant.Id);
        var requestA = CallAsync(first, browserA, staffB);
        Assert.True(await gate.WaitForWaitersAsync(1, requestA), $"A の {first} が、医療機関の勧告ロックを待たずに終わった");
        var requestB = CallAsync(later, browserB, staffA);
        Assert.True(await gate.WaitForWaitersAsync(2, requestB), $"B の {later} が、医療機関の勧告ロックを待たずに終わった");
        await gate.ReleaseAsync();
        using var responseA = await requestA.WaitAsync(TimeSpan.FromSeconds(60), Ct);
        using var responseB = await requestB.WaitAsync(TimeSpan.FromSeconds(60), Ct);

        Assert.True(responseA.IsSuccessStatusCode, $"先の {first} が {(int)responseA.StatusCode}");
        Assert.True(responseB.StatusCode == HttpStatusCode.Forbidden, $"後の {later} が 403 でなく {(int)responseB.StatusCode}");
        Assert.Equal(1, await DeniedCountAsync(tenant, DenialOf(later), staffB));
        Assert.True(credentialsA == await StaffUsage.CredentialsAsync(Root, staffA.StaffId), "後の人の操作が、A の資格情報かセッションに残った");
        Assert.Equal(stateA, await StateAsync(staffA));
        Assert.Equal("admin", await StaffUsage.ScalarAsync(Root, "SELECT array_to_string(roles, ',') FROM access.staff WHERE id = @s", ("s", staffA.StaffId)));
        // 使える管理者（4.2）が減るのは停止と2つ目の要素の解除だけ。再設定・再登録された B は、セッションは終わるが、パスワードと鍵の両方を持ったまま
        Assert.Equal(first is "reset" or "enrol" ? 2 : 1, await StaffUsage.UsableAdminsAsync(Root, tenant.Id));
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(browserA)); // 操作した人は必ず1人残る
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(browserB));
    }

    [Theory]
    [InlineData("suspend")]
    [InlineData("resume")]
    [InlineData("disable")]
    [InlineData("reset")]
    [InlineData("enrol")]
    [InlineData("remove")]
    [InlineData("unlock")]
    [InlineData("roles")]
    [Trait("Req", "SA-31")]
    public async Task SA31_a_request_whose_session_was_ended_while_it_waited_for_the_lock_is_403_and_changes_nothing(string operation)
    {
        var (tenant, browser, admin) = await OneAdminAsync();
        await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        var target = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        if (operation is "resume" or "disable") await SuspendOkAsync(browser, target);
        var before = (await StateAsync(target), await StaffUsage.CredentialsAsync(Root, target.StaffId), (await ChangesAsync(target)).Count);

        await using var gate = await StaffOperationGate.HoldAsync(Root, tenant.Id);
        var request = CallAsync(operation, browser, target);
        Assert.True(await gate.WaitForWaitersAsync(1, request), $"{operation} が、医療機関の勧告ロックを待たずに終わった");
        Assert.Equal(1, await StaffUsage.ExecAsync(Root,
            "UPDATE access.session x SET ended_at = now(), end_reason = 'password_reset' FROM access.staff s WHERE s.user_id = x.user_id AND s.id = @s AND x.ended_at IS NULL", ("s", admin.StaffId)));
        await gate.ReleaseAsync();
        using var response = await request.WaitAsync(TimeSpan.FromSeconds(60), Ct);

        await AssertStoppedAsync(tenant, response, operation, admin, target, before);
    }

    [Theory]
    [InlineData("role", "suspend")]
    [InlineData("role", "reset")]
    [InlineData("factor", "suspend")]
    [InlineData("factor", "remove")]
    [InlineData("usage", "resume")]
    [InlineData("usage", "enrol")]
    [Trait("Req", "SA-31")]
    public async Task SA31_a_request_whose_actor_stopped_being_a_usable_admin_while_it_waited_is_403_and_changes_nothing(string lost, string operation)
    {
        // セッションが残っていても、管理者の職種・2つ目の要素・有効のどれかを失っていたら通さない（7.1「今も使える管理者か」）。
        var (tenant, browser, admin) = await OneAdminAsync();
        await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        var target = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        if (operation == "resume") await SuspendOkAsync(browser, target);
        var before = (await StateAsync(target), await StaffUsage.CredentialsAsync(Root, target.StaffId), (await ChangesAsync(target)).Count);

        await using var gate = await StaffOperationGate.HoldAsync(Root, tenant.Id);
        var request = CallAsync(operation, browser, target);
        Assert.True(await gate.WaitForWaitersAsync(1, request), $"{operation} が、医療機関の勧告ロックを待たずに終わった");
        var sql = lost switch
        {
            "role" => "UPDATE access.staff SET roles = '{nurse}' WHERE id = @s",
            "factor" => "UPDATE access.user_account u SET second_factor_secret = NULL, second_factor_enrolled_by = NULL FROM access.staff s WHERE s.user_id = u.id AND s.id = @s",
            _ => "UPDATE access.user_account u SET usage_status = 'suspended', usage_revision = 1 FROM access.staff s WHERE s.user_id = u.id AND s.id = @s",
        };
        Assert.Equal(1, await StaffUsage.ExecAsync(Root, sql, ("s", admin.StaffId)));
        await gate.ReleaseAsync();
        using var response = await request.WaitAsync(TimeSpan.FromSeconds(60), Ct);

        await AssertStoppedAsync(tenant, response, operation, admin, target, before);
    }

    [Fact]
    [Trait("Req", "SA-31")]
    public async Task SA31_two_admins_resetting_each_other_over_http_never_deadlock_and_leave_one_usable_admin()
    {
        // 補助：ロックで順を決めずに、実際に同時に送る（今のコードでは、互いの行を待つ形になりうる。7.1）。
        for (var i = 0; i < 5; i++)
        {
            var tenant = await CreateTenantAsync($"kakuu-9{i}", "架空九〇医院");
            var (browserA, staffA) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
            var (browserB, staffB) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);

            var both = await Task.WhenAll(ResetAsync(browserA, staffB), ResetAsync(browserB, staffA));
            using var a = both[0];
            using var b = both[1];

            Assert.Equal(1, both.Count(r => r.StatusCode == HttpStatusCode.OK));
            Assert.All(both, r => Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized, $"{(int)r.StatusCode}")); // 401 は、届く前に終わっていた場合
            Assert.Equal(1, await StaffUsage.LiveSessionsAsync(Root, staffA.StaffId) + await StaffUsage.LiveSessionsAsync(Root, staffB.StaffId));
        }
    }

    private async Task AssertStoppedAsync(TestTenant tenant, HttpResponseMessage response, string operation, TestStaff actor, TestStaff target, (UsageState State, string Credentials, int Changes) before)
    {
        Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{operation} が 403 でなく {(int)response.StatusCode}");
        Assert.Equal(1, await DeniedCountAsync(tenant, DenialOf(operation), actor));
        Assert.Equal(before.State, await StateAsync(target));
        Assert.True(before.Credentials == await StaffUsage.CredentialsAsync(Root, target.StaffId), "止まった操作で、対象の資格情報かセッションが変わった");
        Assert.Equal(before.Changes, (await ChangesAsync(target)).Count);
        Assert.Equal("nurse", await StaffUsage.ScalarAsync(Root, "SELECT array_to_string(roles, ',') FROM access.staff WHERE id = @s", ("s", target.StaffId)));
    }
}
