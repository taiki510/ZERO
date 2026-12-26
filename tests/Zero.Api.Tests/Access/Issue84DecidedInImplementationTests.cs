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
    public async Task The_same_status_at_the_current_revision_is_200_without_a_record_and_suspending_a_disabled_member_is_409_user_disabled()
    {
        var (tenant, admin, _) = await OneAdminAsync();
        var nurse = await CreateStaffAsync(tenant, "test-user-01", "架空 看護一", Role.Nurse);
        using (var same = await StaffUsage.SendAsync(admin, nurse.StaffId, StaffUsage.Active, 0))
        {
            Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        }

        Assert.Empty(await ChangesAsync(nurse));
        var disabled = await DisableOkAsync(admin, nurse);
        // 無効 → 有効は、実装Bで申請（202）になる（SA5_a_disabled_member_is_neither_resumed_nor_suspended_… と SA10_returning_a_disabled_person_…）
        using (var refused = await StaffUsage.SendAsync(admin, nurse.StaffId, StaffUsage.Suspended, disabled.Revision))
        {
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
    [Trait("Status", "Pending")] // 実装Bで、ほかに管理者がいるときの 409 needs-another-admin が「承認待ちの 202」に変わる
    [Trait("Req", "SA-6")]
    public async Task An_admin_disabling_themselves_is_last_admin_when_alone_and_waits_for_another_admin_otherwise()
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
            using var own = await StaffApproval.ApproveAsync(admin, await StaffApproval.AcceptedIdAsync(withAnother));
            await StaffUsage.AssertProblemAsync(own, HttpStatusCode.Conflict, NeedsAnotherAdmin);
        }

        Assert.Equal(1, await DeniedCountAsync(tenant, "staff.approve", adminStaff));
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
    [Trait("Req", "SA-8")]
    public async Task After_the_resumption_the_reset_code_gives_the_existing_403_password_change_required_until_the_password_is_changed()
    {
        // 仮のパスワードでのログインの答えは前からの約束（#85 の AuthDesignTests と同じ 403）。停止と解除を挟んでも変わらない
        var (tenant, admin, _) = await OneAdminAsync();
        var (admin2, _) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        var nurse = await CreateStaffAsync(tenant, "test-user-01", "架空 看護一", Role.Nurse);
        var start = (await StateAsync(nurse)).CredentialRevision;
        await SuspendOkAsync(admin, nurse);
        using var reset = await ResetAsync(admin, nurse);
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        using var enrol = await EnrolAsync(admin2, nurse);
        Assert.Equal(HttpStatusCode.OK, enrol.StatusCode);
        var renewed = nurse.User with { Password = (string)(await JsonOf(reset))!["resetCode"]!, SecondFactorSecret = TenantExport.TenantExportTestBase.Base32Decode((string)(await JsonOf(enrol))!["secret"]!) };
        Assert.Equal(HttpStatusCode.Unauthorized, (await TryLoginAsync(renewed)).Status); // 停止中は、新しい資格情報でも入れない

        await ResumeOkAsync(admin, nurse);
        Assert.Equal(HttpStatusCode.Unauthorized, (await TryLoginAsync(nurse.User)).Status); // 前の資格情報では入れない
        var (browser, status, body) = await TryLoginAsync(renewed);
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.True((bool)JsonNode.Parse(body)!["passwordChangeRequired"]!);
        Assert.Equal(start + 2, (await StateAsync(nurse)).CredentialRevision); // 再設定と2つ目の要素の登録で1つずつ。ログインでは増えない
        using (var change = await browser.PostAsync(AuthApi.ChangePassword, new { currentPassword = renewed.Password, newPassword = NewOne }))
        {
            Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        }

        Assert.Equal(start + 3, (await StateAsync(nurse)).CredentialRevision);
        await LoginAgainOkAsync(renewed with { Password = NewOne });
    }

    [Theory]
    [InlineData("reset")]
    [InlineData("enrol")]
    [Trait("Req", "SA-31")]
    public async Task An_admin_whose_credentials_were_replaced_while_waiting_is_refused_but_still_has_credentials_so_both_stay_usable(string first)
    {
        // 再設定・再登録は、相手のセッションを終えるが資格情報を消さないので、相手も「使える管理者」（4.2）のまま。1人に減るのは停止と2つ目の要素の解除
        var (tenant, browserA, staffA) = await OneAdminAsync();
        var (browserB, staffB) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        var credentialsA = await StaffUsage.CredentialsAsync(Root, staffA.StaffId);
        await using var gate = await StaffOperationGate.HoldAsync(Root, tenant.Id);
        var requestA = first == "reset" ? ResetAsync(browserA, staffB) : EnrolAsync(browserA, staffB);
        Assert.True(await gate.WaitForWaitersAsync(1, requestA), "A がロックを待たずに終わった");
        var requestB = StaffUsage.SendAsync(browserB, staffA.StaffId, StaffUsage.Suspended, 0);
        Assert.True(await gate.WaitForWaitersAsync(2, requestB), "B がロックを待たずに終わった");
        await gate.ReleaseAsync();
        using var responseA = await requestA;
        using var responseB = await requestB;

        Assert.Equal(HttpStatusCode.OK, responseA.StatusCode);
        await StaffUsage.AssertProblemAsync(responseB, HttpStatusCode.Forbidden, "not-allowed");
        Assert.Equal(1, await DeniedCountAsync(tenant, ManageOperation, staffB));
        Assert.True(credentialsA == await StaffUsage.CredentialsAsync(Root, staffA.StaffId), "後の人の操作が、A の資格情報かセッションに残った");
        Assert.Equal((StaffUsage.Active, 0), ((await StateAsync(staffA)).Status, (await StateAsync(staffA)).Revision));
        Assert.Equal(2, await StaffUsage.UsableAdminsAsync(Root, tenant.Id));
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(browserA));
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(browserB));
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
        using var failed = await NewBrowser().LoginAsync(nurse.User with { Password = Wrong }, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
        Assert.Equal(after, await LastLoginAsync());
    }
}
