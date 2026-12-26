using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 実装で決めた振る舞い（#84 の実装A。docs/specs/staff-administration.md 21.1）。受入テスト（Issue84UsageTransitionTests など）は、
/// 設計メモに番号や項目名のないところを広く（4xx であることだけを）見ているので、決めた形をここで確かめる。実装者が書いた。
/// </summary>
[Trait("Issue", "84")]
public sealed class Issue84DecidedInImplementationTests : Issue84UsageTestBase
{
    private static readonly string[] Clerk = ["clerk"];

    [Fact]
    [Trait("Req", "SA-5")]
    public async Task The_same_status_at_the_current_revision_is_200_without_a_record_and_leaving_disabled_is_409_user_disabled()
    {
        var (tenant, admin, _) = await OneAdminAsync();
        var nurse = await CreateStaffAsync(tenant, "test-user-01", "架空 看護一", Role.Nurse);
        using (var same = await StaffUsage.SendAsync(admin, nurse.StaffId, StaffUsage.Active, 0))
        {
            Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        }

        Assert.Empty(await ChangesAsync(nurse));
        var disabled = await DisableOkAsync(admin, nurse);
        foreach (var status in new[] { StaffUsage.Active, StaffUsage.Suspended })
        {
            using var refused = await StaffUsage.SendAsync(admin, nurse.StaffId, status, disabled.Revision);
            await StaffUsage.AssertProblemAsync(refused, HttpStatusCode.Conflict, UserDisabled);
        }

        Assert.Equal(disabled, await StateAsync(nurse));
        Assert.Equal(2, (await ChangesAsync(nurse)).Count);
    }

    [Fact]
    [Trait("Req", "SA-8")]
    public async Task Removing_the_second_factor_of_a_disabled_member_is_409_user_disabled_and_changes_nothing()
    {
        var (tenant, admin, _) = await OneAdminAsync();
        var nurse = await CreateStaffAsync(tenant, "test-user-01", "架空 看護一", Role.Nurse);
        await DisableOkAsync(admin, nurse);
        var before = await StaffUsage.CredentialsAsync(Root, nurse.StaffId);
        using (var refused = await RemoveFactorAsync(admin, nurse))
        {
            await StaffUsage.AssertProblemAsync(refused, HttpStatusCode.Conflict, UserDisabled);
        }

        Assert.Equal(before, await StaffUsage.CredentialsAsync(Root, nurse.StaffId));
    }

    [Fact]
    [Trait("Req", "SA-8")]
    public async Task An_admin_may_clear_their_own_login_failures_because_no_credential_changes()
    {
        var (tenant, admin, adminStaff) = await OneAdminAsync();
        var before = await StaffUsage.CredentialsAsync(Root, adminStaff.StaffId);
        using (var unlocked = await UnlockAsync(admin, adminStaff))
        {
            Assert.Equal(HttpStatusCode.NoContent, unlocked.StatusCode);
        }

        Assert.Equal(before, await StaffUsage.CredentialsAsync(Root, adminStaff.StaffId));
        Assert.Equal(0, await DeniedCountAsync(tenant, CredentialOperation, adminStaff));
    }

    [Fact]
    [Trait("Req", "SA-5")]
    [Trait("Req", "SA-6")]
    public async Task An_admin_disabling_themselves_is_last_admin_when_alone_and_needs_another_admin_otherwise()
    {
        var (tenant, admin, adminStaff) = await OneAdminAsync();
        using (var alone = await StaffUsage.SendAsync(admin, adminStaff.StaffId, StaffUsage.Disabled, 0))
        {
            await StaffUsage.AssertProblemAsync(alone, HttpStatusCode.Conflict, LastAdmin);
        }

        Assert.Equal(0, await DeniedCountAsync(tenant, ManageOperation, adminStaff));
        await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        using (var withAnother = await StaffUsage.SendAsync(admin, adminStaff.StaffId, StaffUsage.Disabled, 0))
        {
            await StaffUsage.AssertProblemAsync(withAnother, HttpStatusCode.Conflict, NeedsAnotherAdmin);
        }

        Assert.Equal(1, await DeniedCountAsync(tenant, ManageOperation, adminStaff));
        Assert.Equal(StaffUsage.Active, (await StateAsync(adminStaff)).Status);
    }

    [Fact]
    [Trait("Req", "SA-31")]
    public async Task A_request_refused_after_waiting_for_the_lock_names_the_problem_not_allowed_for_usage_roles_and_credentials()
    {
        var (tenant, admin, adminStaff) = await OneAdminAsync();
        var (otherAdmin, _) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        var nurse = await CreateStaffAsync(tenant, "test-user-01", "架空 看護一", Role.Nurse);
        var requests = new Func<Task<HttpResponseMessage>>[]
        {
            () => StaffUsage.SendAsync(admin, nurse.StaffId, StaffUsage.Suspended, 0),
            () => admin.SendAsync(HttpMethod.Put, $"/api/admin/staff/{nurse.StaffId}/roles", new { roles = Clerk, reason = "配置換え（試験）" }),
            () => ResetAsync(admin, nurse),
        };
        List<Task<HttpResponseMessage>> waiting = [];
        await using (var gate = await StaffOperationGate.HoldAsync(Root, tenant.Id))
        {
            foreach (var request in requests)
            {
                waiting.Add(request());
                Assert.True(await gate.WaitForWaitersAsync(waiting.Count, waiting[^1]), "ロックを待たずに終わった");
            }

            // 待っている間に、この管理者のセッションが終わる
            Assert.Equal(1, await StaffUsage.ExecAsync(Root,
                "UPDATE access.session SET ended_at = now(), end_reason = 'logout' WHERE user_id = @u AND ended_at IS NULL", ("u", await StaffUsage.UserIdAsync(Root, adminStaff.StaffId))));
            await gate.ReleaseAsync();
        }

        foreach (var request in waiting)
        {
            using var response = await request;
            await StaffUsage.AssertProblemAsync(response, HttpStatusCode.Forbidden, "not-allowed");
        }

        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(otherAdmin));
        Assert.Equal((StaffUsage.Active, 0), ((await StateAsync(nurse)).Status, (await StateAsync(nurse)).Revision));
    }

    [Fact]
    [Trait("Req", "SA-5")]
    public async Task The_history_is_newest_first_with_the_people_and_an_operator_row_has_no_person()
    {
        var (tenant, admin, adminStaff) = await OneAdminAsync();
        var nurse = await CreateStaffAsync(tenant, "test-user-01", "架空 看護一", Role.Nurse);
        await SuspendOkAsync(admin, nurse);
        await ResumeOkAsync(admin, nurse);
        await StaffUsage.DisableByOperatorInDbAsync(Root, nurse.StaffId);

        using var response = await admin.GetAsync(StaffUsage.HistoryPath(nurse.StaffId));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var changes = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!["changes"]!.AsArray();
        Assert.Equal([3, 2, 1], changes.Select(c => (int)c!["usageRevision"]!));
        Assert.Equal(["operator", "user", "user"], changes.Select(c => (string)c!["actorKind"]!));
        Assert.Equal(["operator", "not_required", "not_required"], changes.Select(c => (string)c!["approvalKind"]!));
        Assert.Null(changes[0]!["changedBy"]);
        var suspended = changes[2]!.AsObject();
        Assert.Equal(["usageRevision", "statusBefore", "statusAfter", "changedAt", "reason", "actorKind", "changedBy", "approvalKind", "approvedBy"], suspended.Select(p => p.Key));
        Assert.Equal((StaffUsage.Active, StaffUsage.Suspended, StaffUsage.Reason), ((string)suspended["statusBefore"]!, (string)suspended["statusAfter"]!, (string)suspended["reason"]!));
        Assert.Equal((adminStaff.User.UserId, adminStaff.User.DisplayName), ((string)suspended["changedBy"]!["userId"]!, (string)suspended["changedBy"]!["displayName"]!));
        Assert.Null(suspended["approvedBy"]);
    }

    [Fact]
    [Trait("Req", "SA-3")]
    public async Task The_last_login_is_recorded_on_success_and_not_on_failure()
    {
        var (tenant, _, _) = await OneAdminAsync();
        var nurse = await CreateStaffAsync(tenant, "test-user-01", "架空 看護一", Role.Nurse);
        async Task<DateTime?> LastLoginAsync() =>
            await StaffUsage.ScalarAsync(Root, "SELECT last_login_at FROM access.user_account WHERE id = @u", ("u", await StaffUsage.UserIdAsync(Root, nurse.StaffId))) as DateTime?;

        var before = await LastLoginAsync();
        await LoginAgainOkAsync(nurse.User);
        var after = await LastLoginAsync();
        Assert.Equal(Clock.GetUtcNow().UtcDateTime, after!.Value, TimeSpan.FromSeconds(1));
        Assert.NotEqual(before, after);

        Clock.Advance(TimeSpan.FromSeconds(30));
        using var failed = await NewBrowser().LoginAsync(nurse.User with { Password = "chigau-aikotoba-84" }, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
        Assert.Equal(after, await LastLoginAsync());
    }
}
