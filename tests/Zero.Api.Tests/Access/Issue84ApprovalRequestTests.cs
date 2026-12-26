using System.Net;
using System.Text;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 職種と利用状態の変更の申請・承認・却下・取り下げ（#84 の実装B。docs/specs/staff-administration.md 5.2〜5.4・6.2〜6.4、NFR-009 の1・2）。実装前の受入テスト。
/// 兼務（自分で承認してよい）は既定の「許さない」のまま。兼務の組は <see cref="Issue84SelfApprovalTests"/>、承認できなくなる申請は <see cref="Issue84ApprovalInvalidationTests"/>。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
public sealed class Issue84ApprovalRequestTests : Issue84ApprovalTestBase
{
    private static readonly string[] UnknownRole = ["nurse", "owner"];
    private static readonly string[] NoRole = [];
    private static readonly string[] ClerkName = ["clerk"];

    // ---- 承認まで効かない・承認で効く ----

    [Theory]
    [InlineData(Role.Clerk)]
    [InlineData(Role.Physician)]
    [InlineData(Role.Admin)]
    [Trait("Req", "SA-10")]
    [Trait("Req", "SA-11")]
    [Trait("Req", "NFR-009-1")]
    [Trait("Req", "NFR-009-2")]
    public async Task SA10_SA11_a_role_change_has_no_effect_until_another_admin_approves_and_the_history_names_both_people(Role added)
    {
        var w = await TwoAdminsAsync();
        var target = await NurseAsync(w.Tenant);
        var bystander = await NurseAsync(w.Tenant, 2);
        var bystanderBefore = await RolesOfAsync(bystander);
        var targetBrowser = await LoginAgainOkAsync(target.User);

        var id = await RequestRolesAsync(w.A, target, Role.Nurse, added);

        Assert.Empty(await RoleHistoryAsync(target));
        Assert.Empty(await DecisionsAsync(w.Tenant));
        var request = Assert.Single(await RequestsAsync(w.Tenant));
        var (a, b) = (await UserIdOf(w.AStaff), await UserIdOf(w.BStaff));
        Assert.Equal((id, "roles", (Guid?)target.StaffId, "nurse", (int?)0, StaffApproval.Reason, a),
            (request.Id, request.Kind, request.StaffId, request.BaseRoles, request.BaseRolesRevision, request.Reason, request.RequestedBy));
        Assert.Equal(StaffApproval.Lifetime, request.ExpiresAt - request.RequestedAt);
        var requestedAt = Clock.GetUtcNow();

        Clock.Advance(TimeSpan.FromMinutes(5)); // 無操作のロック（既定10分）に掛からない長さ
        await ApproveOkAsync(w.B, id);

        var names = string.Join(",", new[] { "nurse", RoleNames.Of(added) }.Order(StringComparer.Ordinal));
        Assert.Equal((names, 1), await RolesOfAsync(target));
        var history = Assert.Single(await RoleHistoryAsync(target));
        Assert.Equal((a, (Guid?)b, "other_admin", (Guid?)id, "nurse", names, StaffApproval.Reason),
            (history.ChangedBy, history.ApprovedBy, history.ApprovalKind, history.ChangeRequestId, history.Before, history.After, history.Reason));
        Assert.InRange(history.ChangedAt - requestedAt.UtcDateTime, TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(5)); // 適用した時刻で、申請した時刻でない
        Assert.Equal(new DecisionRow(id, "approved", a, b, "other_admin", null), Assert.Single(await DecisionsAsync(w.Tenant)));
        Assert.Equal(bystanderBefore, await RolesOfAsync(bystander));
        Assert.Empty(await RoleHistoryAsync(bystander));
        Assert.Equal(1, await AuditRowsAsync(w.Tenant, "staff.change_requested", a, id));
        Assert.Equal(1, await AuditRowsAsync(w.Tenant, "staff.change_approved", b, id));
        Assert.Equal(1, await AuditRowsAsync(w.Tenant, "staff.roles_changed", b, target.StaffId)); // 行為者は適用した人（承認者）
        Assert.Equal(0, await AuditRowsAsync(w.Tenant, "staff.roles_changed", a, target.StaffId));
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(targetBrowser)); // 職種が変わっても、ログインは切れない

        using var read = await w.B.GetAsync(AuthzApi.StaffRoleHistory(target.StaffId));
        var json = (await JsonOf(read))!;
        Assert.True(StaffApproval.ShowsPerson(json, w.AStaff.User), "履歴に、変えた人（申請者）の氏名と利用者IDが組で出ない");
        Assert.True(StaffApproval.ShowsPerson(json, w.BStaff.User), "履歴に、承認者の氏名と利用者IDが組で出ない");
        Assert.Contains("\"approvalKind\"", json.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SA-10")]
    [Trait("Req", "SA-11")]
    public async Task SA10_SA11_removing_roles_also_waits_for_another_admin()
    {
        var w = await TwoAdminsAsync();
        var target = await CreateStaffAsync(w.Tenant, "test-user-01", "架空 兼任一", Role.Nurse, Role.Clerk);
        var id = await RequestRolesAsync(w.A, target, Role.Clerk);
        Assert.Equal(StaffApproval.Pending, await StaffApproval.StatusAsync(w.B, id));

        await ApproveOkAsync(w.B, id);

        Assert.Equal(("clerk", 1), await RolesOfAsync(target));
        Assert.Equal(("clerk,nurse", "clerk"), (Assert.Single(await RoleHistoryAsync(target)).Before, Assert.Single(await RoleHistoryAsync(target)).After));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Req", "SA-6")]
    [Trait("Req", "SA-10")]
    [Trait("Req", "SA-12")]
    public async Task SA10_SA12_disabling_an_admin_waits_for_another_admin_and_ends_their_sessions_when_applied(bool suspendedFirst)
    {
        // 管理者を無効にするのは、停止の後でも1人ではできない。3人目の管理者（C）が対象
        var w = await TwoAdminsAsync();
        var (c, target) = await LoggedInAsync(w.Tenant, "test-admin-03", Role.Admin);
        if (suspendedFirst) await SuspendOkAsync(w.A, target);
        var before = await StateAsync(target);

        var id = await RequestUsageAsync(w.A, target, StaffUsage.Disabled);
        Assert.Equal(suspendedFirst ? HttpStatusCode.Unauthorized : HttpStatusCode.OK, await SessionStatusAsync(c));
        await ApproveOkAsync(w.B, id);

        Assert.Equal(before with { Status = StaffUsage.Disabled, Revision = before.Revision + 1 }, await StateAsync(target));
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(c));
        Assert.Equal(0, await StaffUsage.LiveSessionsAsync(Root, target.StaffId));
        var change = (await ChangesAsync(target))[^1];
        Assert.Equal(("user", w.AStaff.User.UserId, "other_admin", (Guid?)id, (Guid?)await UserIdOf(w.BStaff), StaffApproval.Reason),
            (change.ActorKind, change.ChangedBy, change.ApprovalKind, change.ChangeRequestId, change.ApprovedBy, change.Reason));
        Assert.Equal(1, await AuditRowsAsync(w.Tenant, "staff.disabled", await UserIdOf(w.BStaff), change.Id));
        Assert.Equal(StaffUsage.Active, (await StateAsync(w.AStaff)).Status);
    }

    [Theory]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Admin)]
    [Trait("Req", "SA-5")]
    [Trait("Req", "SA-10")]
    public async Task SA10_returning_a_disabled_person_waits_for_another_admin_and_old_sessions_stay_dead(Role role)
    {
        var w = await TwoAdminsAsync();
        var (old, target) = await LoggedInAsync(w.Tenant, "test-user-01", role);
        if (role == Role.Admin) await StaffUsage.DisableByOperatorInDbAsync(Root, target.StaffId);
        else await DisableOkAsync(w.A, target);
        var before = await StateAsync(target);

        var id = await RequestUsageAsync(w.A, target, StaffUsage.Active);
        Assert.NotEqual(HttpStatusCode.OK, (await TryLoginAsync(target.User)).Status);
        await ApproveOkAsync(w.B, id);

        Assert.Equal(before with { Status = StaffUsage.Active, Revision = before.Revision + 1 }, await StateAsync(target));
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(old));
        await LoginAgainOkAsync(target.User);
        var change = (await ChangesAsync(target))[^1];
        Assert.Equal((StaffUsage.Disabled, StaffUsage.Active, "other_admin", (Guid?)id), (change.Before, change.After, change.ApprovalKind, change.ChangeRequestId));
        Assert.Equal(1, await AuditRowsAsync(w.Tenant, "staff.reactivated", await UserIdOf(w.BStaff), change.Id));
    }

    // ---- 却下・取り下げ ----

    [Fact]
    [Trait("Req", "SA-19")]
    [Trait("Req", "NFR-009-2")]
    public async Task SA19_a_rejected_change_never_applies_and_keeps_who_rejected_it_and_why()
    {
        var w = await TwoAdminsAsync();
        var target = await NurseAsync(w.Tenant);
        var before = await RolesOfAsync(target);
        var id = await RequestRolesAsync(w.A, target, Role.Nurse, Role.Physician);
        const string Why = "医師の免許を確かめてから（試験）";

        using (var rejected = await StaffApproval.RejectAsync(w.B, id, Why)) Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);

        Assert.Equal(before, await RolesOfAsync(target));
        Assert.Empty(await RoleHistoryAsync(target));
        var (a, b) = (await UserIdOf(w.AStaff), await UserIdOf(w.BStaff));
        Assert.Equal(new DecisionRow(id, "rejected", a, b, null, Why), Assert.Single(await DecisionsAsync(w.Tenant)));
        Assert.Equal(1, await AuditRowsAsync(w.Tenant, "staff.change_rejected", b, id));
        var detail = await StaffApproval.DetailAsync(w.A, id);
        Assert.Equal(StaffApproval.Rejected, (string?)detail["status"]);
        Assert.Contains(Why, Values(detail));
        Assert.True(StaffApproval.ShowsPerson(detail, w.BStaff.User), "却下した人の氏名と利用者IDが組で出ない");

        // 却下の後は、もう承認できない。申請者も、却下した本人も
        foreach (var admin in new[] { w.A, w.B })
        {
            using var approve = await StaffApproval.ApproveAsync(admin, id);
            await StaffUsage.AssertProblemAsync(approve, HttpStatusCode.Conflict, "already-decided");
        }

        Assert.Equal(before, await RolesOfAsync(target));
    }

    [Fact]
    [Trait("Req", "SA-19")]
    public async Task SA19_only_the_requester_can_withdraw_and_a_withdrawn_change_cannot_be_approved()
    {
        var w = await TwoAdminsAsync();
        var target = await NurseAsync(w.Tenant);
        var before = await RolesOfAsync(target);
        var id = await RequestRolesAsync(w.A, target, Role.Nurse, Role.Clerk);
        var denied = await DeniedCountAsync(w.Tenant, ManageOperation, w.BStaff);

        using (var other = await StaffApproval.WithdrawAsync(w.B, id)) await StaffUsage.AssertProblemAsync(other, HttpStatusCode.Forbidden, "not-requester");
        Assert.Equal(denied + 1, await DeniedCountAsync(w.Tenant, ManageOperation, w.BStaff));
        Assert.Empty(await DecisionsAsync(w.Tenant));

        using (var own = await StaffApproval.WithdrawAsync(w.A, id)) Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        var a = await UserIdOf(w.AStaff);
        Assert.Equal(new DecisionRow(id, "withdrawn", a, a, null, null), Assert.Single(await DecisionsAsync(w.Tenant)));
        Assert.Equal(1, await AuditRowsAsync(w.Tenant, "staff.change_withdrawn", a, id));
        using (var approve = await StaffApproval.ApproveAsync(w.B, id)) await StaffUsage.AssertProblemAsync(approve, HttpStatusCode.Conflict, "already-decided");
        Assert.Equal(before, await RolesOfAsync(target));
        Assert.Equal(StaffApproval.Withdrawn, await StaffApproval.StatusAsync(w.A, id));
    }

    // ---- 自分の申請は自分で承認できない ----

    [Fact]
    [Trait("Req", "SA-12")]
    [Trait("Req", "NFR-009-1")]
    public async Task SA12_the_requester_cannot_approve_their_own_change_while_dual_role_is_not_allowed()
    {
        var w = await TwoAdminsAsync();
        var target = await NurseAsync(w.Tenant);
        var id = await RequestRolesAsync(w.A, target, Role.Nurse, Role.Clerk);
        var before = await RolesOfAsync(target);
        var denied = await DeniedCountAsync(w.Tenant, ApproveOperation, w.AStaff);

        await AssertApprovalRefusedAsync(w.Tenant, w.A, id, NeedsAnotherAdmin);

        Assert.Equal(before, await RolesOfAsync(target));
        Assert.Equal(denied + 1, await DeniedCountAsync(w.Tenant, ApproveOperation, w.AStaff));
        Assert.Equal(StaffApproval.Pending, await StaffApproval.StatusAsync(w.A, id)); // 断られても、申請は生きている
        await ApproveOkAsync(w.B, id);
    }

    [Fact]
    [Trait("Req", "SA-12")]
    public async Task SA12_the_person_the_change_is_about_may_approve_it_when_they_are_a_usable_admin()
    {
        // 4.3：対象の本人は承認してよい（管理者が2人の医療機関で、承認できる人がいなくなるため）
        var w = await TwoAdminsAsync();
        var id = await RequestRolesAsync(w.A, w.BStaff, Role.Physician);
        var detail = await StaffApproval.DetailAsync(w.B, id);
        Assert.True((bool)detail["targetIsMe"]!);
        Assert.True((bool)detail["canApprove"]!);
        Assert.False((bool)(await StaffApproval.DetailAsync(w.A, id))["targetIsMe"]!);

        await ApproveOkAsync(w.B, id);

        Assert.Equal(("physician", 1), await RolesOfAsync(w.BStaff));
        using var after = await w.B.GetAsync(StaffApproval.ChangesPath); // 管理者の職種が外れた人は、次の要求からもう管理の操作ができない
        Assert.Equal(HttpStatusCode.Forbidden, after.StatusCode);
    }

    // ---- 応答と一覧（承認する人が取り違えないため） ----

    [Fact]
    [Trait("Req", "SA-19")]
    public async Task SA19_the_change_shows_target_requester_reason_before_and_after_so_that_a_namesake_is_not_approved_by_mistake()
    {
        var w = await TwoAdminsAsync();
        // 同じ氏名の職員が2人。見分けは利用者IDと今の職種
        var target = await CreateStaffAsync(w.Tenant, "test-hanako-01", "架空 花子", Role.Nurse);
        var namesake = await CreateStaffAsync(w.Tenant, "test-hanako-02", "架空 花子", Role.Clerk);
        await SuspendOkAsync(w.A, target);

        Guid id;
        using (var accepted = await PutRolesNowAsync(w.A, target, Role.Nurse, Role.Dietitian))
        {
            id = await StaffApproval.AcceptedIdAsync(accepted);
            var body = (await JsonOf(accepted))!;
            Assert.True(StaffApproval.ShowsPerson(body["change"], target.User), "申請の応答に、対象の氏名と利用者IDが組で出ない"); // #1241 の臨床安全 R4
        }

        foreach (var detail in new[] { await StaffApproval.DetailAsync(w.B, id), Assert.Single(await StaffApproval.ListAsync(w.B, StaffApproval.Pending), c => StaffApproval.IdOf(c) == id) })
        {
            Assert.Equal(("roles", StaffApproval.Pending), ((string?)detail["kind"], (string?)detail["status"]));
            Assert.True(StaffApproval.ShowsPerson(detail, target.User, "nurse", StaffUsage.Suspended), "対象の氏名・利用者ID・今の職種・利用状態が、1つの組で出ない");
            Assert.True(StaffApproval.ShowsPerson(detail, w.AStaff.User, "admin", StaffUsage.Active), "申請者の氏名・利用者ID・今の職種・利用状態が、1つの組で出ない");
            Assert.False(StaffApproval.ShowsPerson(detail, namesake.User), "同じ氏名の別の職員が出ている");
            var values = Values(detail);
            Assert.Contains(StaffApproval.Reason, values);
            Assert.Contains("dietitian", values);
            Assert.True((bool)detail["canApprove"]! && (bool)detail["canReject"]! && !(bool)detail["canWithdraw"]!);
            Assert.True(detail.ContainsKey("approveBlockedBy") && detail["approveBlockedBy"] is null);
        }

        var mine = await StaffApproval.DetailAsync(w.A, id);
        Assert.True(!(bool)mine["canApprove"]! && (bool)mine["canWithdraw"]!);
        Assert.Equal("own_request", (string?)mine["approveBlockedBy"]);

        await ApproveOkAsync(w.B, id);
        var decided = await StaffApproval.DetailAsync(w.A, id);
        Assert.Equal((StaffApproval.Approved, "decided"), ((string?)decided["status"], (string?)decided["approveBlockedBy"]));
        Assert.True(!(bool)decided["canApprove"]! && !(bool)decided["canReject"]! && !(bool)decided["canWithdraw"]!);
        Assert.True(StaffApproval.ShowsPerson(decided, w.BStaff.User), "決めた人の氏名と利用者IDが組で出ない");
        Assert.DoesNotContain(await StaffApproval.ListAsync(w.B, StaffApproval.Pending), c => StaffApproval.IdOf(c) == id);
        Assert.Contains(await StaffApproval.ListAsync(w.B, StaffApproval.Approved), c => StaffApproval.IdOf(c) == id);
        Assert.Equal(("clerk", 0), await RolesOfAsync(namesake));
    }

    // ---- 承認できる人がいない ----

    [Theory]
    [InlineData("alone", 0)]
    [InlineData("suspended", 0)]
    [InlineData("no-factor", 0)]
    [InlineData("expired-password", 0)] // 仮のパスワードの期限が切れた管理者は、入れないので承認できない（HZ-804 の決定）
    [InlineData("temporary-password", 1)] // 期限の内なら、まだ入れる
    [InlineData("usable", 1)]
    [Trait("Req", "SA-17")]
    public async Task SA17_the_answer_says_how_many_admins_can_approve_and_the_change_is_still_recorded(string other, int approvers)
    {
        var (tenant, a, aStaff) = await OneAdminAsync();
        if (other != "alone")
        {
            var (_, bStaff) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
            if (other == "suspended") await SuspendOkAsync(a, bStaff);
            if (other == "expired-password") a = await ExpireTemporaryPasswordAsync(a, bStaff, aStaff);
            if (other == "temporary-password")
            {
                using var reset = await ResetAsync(a, bStaff);
                Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
            }

            if (other == "no-factor")
            {
                using var removed = await RemoveFactorAsync(a, bStaff);
                Assert.True(removed.IsSuccessStatusCode, $"2つ目の要素の解除が {(int)removed.StatusCode}");
            }
        }

        var target = await NurseAsync(tenant);

        using var response = await PutRolesNowAsync(a, target, Role.Nurse, Role.Clerk);

        var id = await StaffApproval.AcceptedIdAsync(response);
        Assert.Equal(approvers, (int)(await JsonOf(response))!["approversAvailable"]!);
        Assert.Equal(id, Assert.Single(await RequestsAsync(tenant)).Id);
        Assert.Equal(("nurse", 0), await RolesOfAsync(target));
    }

    // ---- 二重に送った・同じ対象に別の申請 ----

    [Fact]
    [Trait("Req", "SA-19")]
    public async Task SA19_sending_the_same_change_twice_returns_the_same_request_and_a_different_one_is_409_change_pending()
    {
        var w = await TwoAdminsAsync();
        var target = await NurseAsync(w.Tenant);
        var other = await NurseAsync(w.Tenant, 2);
        var id = await RequestRolesAsync(w.A, target, Role.Nurse, Role.Clerk);

        Assert.Equal(id, await RequestRolesAsync(w.A, target, Role.Clerk, Role.Nurse)); // 並びだけ違う同じ組は、同じ中身
        Assert.Single(await RequestsAsync(w.Tenant));

        (Browser Admin, Role[] Roles)[] conflicting = [(w.B, [Role.Nurse, Role.Clerk]), (w.A, [Role.Clerk]), (w.B, [Role.Nurse, Role.Admin])];
        foreach (var (admin, roles) in conflicting)
        {
            using var response = await PutRolesNowAsync(admin, target, roles);
            var problem = await StaffUsage.AssertProblemAsync(response, HttpStatusCode.Conflict, "change-pending");
            Assert.Contains(id.ToString(), problem.ToJsonString(), StringComparison.Ordinal);
        }

        Assert.Single(await RequestsAsync(w.Tenant));
        Assert.Equal(1, await AuditCountAsync(w.Tenant, "staff.change_requested"));
        Assert.NotEqual(id, await RequestRolesAsync(w.A, other, Role.Nurse, Role.Clerk)); // 別の職員の申請は、妨げない
    }

    [Fact]
    [Trait("Req", "SA-19")]
    public async Task SA19_repeating_the_same_decision_is_200_and_applies_once_and_another_decision_is_409_already_decided()
    {
        var w = await TwoAdminsAsync();
        var (c, _) = await LoggedInAsync(w.Tenant, "test-admin-03", Role.Admin);
        var approved = await NurseAsync(w.Tenant);
        var rejected = await NurseAsync(w.Tenant, 2);
        var withdrawn = await NurseAsync(w.Tenant, 3);
        var approveId = await RequestRolesAsync(w.A, approved, Role.Nurse, Role.Clerk);
        var rejectId = await RequestRolesAsync(w.A, rejected, Role.Nurse, Role.Clerk);
        var withdrawId = await RequestRolesAsync(w.A, withdrawn, Role.Nurse, Role.Clerk);

        for (var i = 0; i < 2; i++)
        {
            using var approve = await StaffApproval.ApproveAsync(w.B, approveId);
            using var reject = await StaffApproval.RejectAsync(w.B, rejectId);
            using var withdraw = await StaffApproval.WithdrawAsync(w.A, withdrawId);
            Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK], [approve.StatusCode, reject.StatusCode, withdraw.StatusCode]);
        }

        // 承認の後の却下・取り下げ、却下の後の承認、別の人の同じ決定は、どれも「もう決まっている」。決めた人が分かる
        foreach (var send in new Func<Task<HttpResponseMessage>>[]
                 {
                     () => StaffApproval.RejectAsync(w.B, approveId), () => StaffApproval.WithdrawAsync(w.A, approveId),
                     () => StaffApproval.ApproveAsync(c, approveId), () => StaffApproval.ApproveAsync(w.B, rejectId), () => StaffApproval.RejectAsync(c, rejectId),
                 })
        {
            using var response = await send();
            var problem = await StaffUsage.AssertProblemAsync(response, HttpStatusCode.Conflict, "already-decided");
            Assert.True(StaffApproval.ShowsPerson(problem, w.BStaff.User), "決めた人の氏名と利用者IDが組で出ない");
        }

        Assert.Equal(3, (await DecisionsAsync(w.Tenant)).Count);
        Assert.Equal(("clerk,nurse", 1), await RolesOfAsync(approved));
        Assert.Single(await RoleHistoryAsync(approved));
        Assert.Equal(("nurse", 0), await RolesOfAsync(rejected));
        Assert.Equal(("nurse", 0), await RolesOfAsync(withdrawn));
        Assert.Equal((1, 1, 1),
            (await AuditCountAsync(w.Tenant, "staff.change_approved"), await AuditCountAsync(w.Tenant, "staff.change_rejected"), await AuditCountAsync(w.Tenant, "staff.change_withdrawn")));
    }

    [Fact]
    [Trait("Req", "SA-19")]
    public async Task SA19_asking_for_the_same_roles_creates_nothing_and_an_old_roles_revision_is_409_with_the_current_values()
    {
        var w = await TwoAdminsAsync();
        var target = await NurseAsync(w.Tenant);
        using (var same = await PutRolesNowAsync(w.A, target, Role.Nurse))
        {
            Assert.Equal(HttpStatusCode.OK, same.StatusCode);
            Assert.Equal(0, (int)(await JsonOf(same))!["rolesRevision"]!);
        }

        Assert.Empty(await RequestsAsync(w.Tenant));
        await ApproveOkAsync(w.B, await RequestRolesAsync(w.A, target, Role.Nurse, Role.Clerk)); // 版 0 → 1
        var counts = await RowCountsAsync(w.Tenant);

        // 前の一覧（版0）を見ている B が、別の中身を頼む
        using (var old = await StaffApproval.PutRolesAsync(w.B, target.StaffId, 0, StaffApproval.Reason, Role.Nurse, Role.Dietitian))
        {
            var problem = await StaffUsage.AssertProblemAsync(old, HttpStatusCode.Conflict, RevisionMismatch);
            Assert.Equal(1, (int)problem["rolesRevision"]!);
            Assert.Contains("clerk", Values(problem));
        }

        // A が前の送信を送り直す（応答を受け取れなかった）：もう効いているので 200。記録は増えない
        using (var again = await StaffApproval.PutRolesAsync(w.A, target.StaffId, 0, StaffApproval.Reason, Role.Nurse, Role.Clerk)) Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(counts, await RowCountsAsync(w.Tenant));
        Assert.Equal(("clerk,nurse", 1), await RolesOfAsync(target));
    }

    [Fact]
    [Trait("Req", "SA-19")]
    public async Task SA19_the_roles_of_a_disabled_person_cannot_be_changed_until_they_are_returned()
    {
        var w = await TwoAdminsAsync();
        var target = await NurseAsync(w.Tenant);
        await DisableOkAsync(w.A, target);
        var counts = await RowCountsAsync(w.Tenant);

        using (var response = await PutRolesNowAsync(w.A, target, Role.Nurse, Role.Clerk)) await StaffUsage.AssertProblemAsync(response, HttpStatusCode.Conflict, "staff-disabled");

        Assert.Equal(counts, await RowCountsAsync(w.Tenant));
        await ApproveOkAsync(w.B, await RequestUsageAsync(w.A, target, StaffUsage.Active));
        await ApproveOkAsync(w.B, await RequestRolesAsync(w.A, target, Role.Nurse, Role.Clerk));
        Assert.Equal(("clerk,nurse", 1), await RolesOfAsync(target));
    }

    // ---- 権限がない・ログインしていない・別の医療機関・形の誤り ----

    [Theory]
    [InlineData(Role.Physician)]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Clerk)]
    [Trait("Req", "SA-19")]
    [Trait("Req", "NFR-009-1")]
    public async Task NFR009_1_people_without_the_admin_role_get_403_with_a_denial_record_and_change_nothing(Role role)
    {
        var w = await TwoAdminsAsync();
        var target = await NurseAsync(w.Tenant);
        var id = await RequestRolesAsync(w.A, target, Role.Nurse, Role.Clerk);
        var (person, staff) = await LoggedInAsync(w.Tenant, "test-user-09", role);
        var counts = await RowCountsAsync(w.Tenant);

        foreach (var (operation, send) in Calls(person, id, target))
        {
            var denied = await DeniedCountAsync(w.Tenant, operation, staff);
            using var response = await send();
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.DoesNotContain(target.User.DisplayName, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
            Assert.Equal(denied + 1, await DeniedCountAsync(w.Tenant, operation, staff));
        }

        Assert.Equal(counts, await RowCountsAsync(w.Tenant));
        Assert.Equal(("nurse", 0), await RolesOfAsync(target));
        Assert.Equal((false, 0), await StaffApproval.PolicyAsync(Root, w.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "SA-19")]
    public async Task SA19_without_a_login_while_locked_or_without_the_antiforgery_token_nothing_changes()
    {
        var w = await TwoAdminsAsync();
        var target = await NurseAsync(w.Tenant);
        var id = await RequestRolesAsync(w.A, target, Role.Nurse, Role.Clerk);
        var counts = await RowCountsAsync(w.Tenant);
        var stranger = NewBrowser();
        await stranger.VisitAsync();

        foreach (var (_, send) in Calls(stranger, id, target))
        {
            using var response = await send();
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        foreach (var action in new[] { "approve", "reject", "withdraw" })
        {
            using var response = await w.B.SendAsync(HttpMethod.Post, $"{StaffApproval.ChangesPath}/{id}/{action}", new { reason = "試験" }, withAntiforgery: false);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        using (var policy = await w.B.SendAsync(HttpMethod.Put, StaffApproval.PolicyPath, new { selfApproval = true, reason = "試験", revision = 0 }, withAntiforgery: false))
            Assert.Equal(HttpStatusCode.BadRequest, policy.StatusCode);

        (await w.B.PostAsync(AuthApi.Lock)).Dispose();
        foreach (var (_, send) in Calls(w.B, id, target))
        {
            using var response = await send();
            StaffUsage.AssertRefused(response, "ロック中の操作");
        }

        Assert.Equal(counts, await RowCountsAsync(w.Tenant));
        Assert.Equal(("nurse", 0), await RolesOfAsync(target));
    }

    [Fact]
    [Trait("Req", "SA-9")]
    [Trait("Req", "NFR-007")]
    public async Task SA9_changes_and_staff_of_another_clinic_are_404_exactly_like_missing_ones_and_stay_untouched()
    {
        var w = await TwoAdminsAsync();
        var other = await TwoAdminsAsync("kakuu-85", "架空八五医院");
        var target = await NurseAsync(other.Tenant);
        var id = await RequestRolesAsync(other.A, target, Role.Nurse, Role.Clerk);
        var counts = await RowCountsAsync(other.Tenant);

        foreach (var send in new Func<Guid, Guid, Task<HttpResponseMessage>>[]
                 {
                     (c, _) => w.A.GetAsync(StaffApproval.DetailPath(c)), (c, _) => StaffApproval.ApproveAsync(w.A, c), (c, _) => StaffApproval.RejectAsync(w.A, c),
                     (c, _) => StaffApproval.WithdrawAsync(w.A, c), (_, s) => StaffApproval.PutRolesAsync(w.A, s, 0, StaffApproval.Reason, Role.Clerk),
                     (_, s) => StaffUsage.SendAsync(w.A, s, StaffUsage.Disabled, 0), (_, s) => w.A.GetAsync(AuthzApi.StaffRoleHistory(s)),
                 })
        {
            using var foreign = await send(id, target.StaffId);
            using var missing = await send(Missing, Missing);
            Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (foreign.StatusCode, missing.StatusCode));
            Assert.True(TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(
                await foreign.Content.ReadAsStringAsync(Ct), await missing.Content.ReadAsStringAsync(Ct)), "別の医療機関のものと、ないものの応答が違う");
        }

        Assert.Empty(await StaffApproval.ListAsync(w.A));
        Assert.Equal(counts, await RowCountsAsync(other.Tenant));
        Assert.Equal(("nurse", 0), await RolesOfAsync(target));
        await ApproveOkAsync(other.B, id); // 自分の医療機関では、変わらず承認できる
    }

    [Fact]
    [Trait("Req", "SA-19")]
    public async Task Malformed_requests_are_400_and_nothing_is_recorded()
    {
        var w = await TwoAdminsAsync();
        var target = await NurseAsync(w.Tenant);
        var id = await RequestRolesAsync(w.A, target, Role.Nurse, Role.Physician);
        var counts = await RowCountsAsync(w.Tenant);
        var roles = AuthzApi.StaffRoles(target.StaffId);
        var tooLong = new string('長', 501);
        (HttpMethod Method, string Path, object Body)[] bad =
        [
            (HttpMethod.Put, roles, new { roles = ClerkName, reason = "試験" }), // 版番号がない
            (HttpMethod.Put, roles, new { roles = ClerkName, rolesRevision = 0 }), // 理由がない
            (HttpMethod.Put, roles, new { roles = ClerkName, reason = "　 ", rolesRevision = 0 }),
            (HttpMethod.Put, roles, new { roles = ClerkName, reason = tooLong, rolesRevision = 0 }),
            (HttpMethod.Put, roles, new { roles = UnknownRole, reason = "試験", rolesRevision = 0 }),
            (HttpMethod.Put, roles, new { roles = NoRole, reason = "試験", rolesRevision = 0 }),
            (HttpMethod.Put, roles, new { roles = ClerkName, reason = "試験", rolesRevision = 0, approvedBy = target.StaffId }), // 知らない項目
            (HttpMethod.Post, $"{StaffApproval.ChangesPath}/{id}/reject", new { }),
            (HttpMethod.Post, $"{StaffApproval.ChangesPath}/{id}/reject", new { reason = " " }),
            (HttpMethod.Post, $"{StaffApproval.ChangesPath}/{id}/reject", new { reason = tooLong }),
            (HttpMethod.Put, StaffApproval.PolicyPath, new { selfApproval = true, reason = "試験" }),
            (HttpMethod.Put, StaffApproval.PolicyPath, new { selfApproval = true, revision = 0 }),
            (HttpMethod.Put, StaffApproval.PolicyPath, new { reason = "試験", revision = 0 }),
        ];
        foreach (var (method, path, body) in bad)
        {
            using var response = await w.B.SendAsync(method, path, body);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"400 のはずが {(int)response.StatusCode}：{method} {path} {body.GetType().Name}");
        }

        Assert.Equal(counts, await RowCountsAsync(w.Tenant));
        Assert.Equal(StaffApproval.Pending, await StaffApproval.StatusAsync(w.B, id));
    }

    [Theory]
    [InlineData("\\u0000")]
    [InlineData("\\ud800")]
    [Trait("Req", "SA-19")]
    public async Task A_reason_that_the_database_cannot_store_is_400_not_500_on_every_reason_field(string escaped)
    {
        // #1257 の動作確認の推奨1：NUL と、対にならないサロゲートは 500 になっていた。停止・再設定・職種の変更に、申請で足す口（却下・兼務）を加える
        var w = await TwoAdminsAsync();
        var target = await NurseAsync(w.Tenant);
        var id = await RequestRolesAsync(w.A, target, Role.Nurse, Role.Physician);
        var counts = await RowCountsAsync(w.Tenant);
        var credentials = await StaffUsage.CredentialsAsync(Root, target.StaffId);
        var reason = $"\"試験{escaped}の理由\"";
        (HttpMethod Method, string Path, string Json)[] sends =
        [
            (HttpMethod.Put, AuthzApi.StaffRoles(target.StaffId), $$"""{"roles":["clerk"],"rolesRevision":0,"reason":{{reason}}}"""),
            (HttpMethod.Post, StaffUsage.Path(target.StaffId), $$"""{"status":"suspended","usageRevision":0,"reason":{{reason}}}"""),
            (HttpMethod.Post, AuthApi.AdminResetPassword(target.User.UserId), $$"""{"identityVerificationMethod":{{reason}}}"""),
            (HttpMethod.Post, $"{StaffApproval.ChangesPath}/{id}/reject", $$"""{"reason":{{reason}}}"""),
            (HttpMethod.Put, StaffApproval.PolicyPath, $$"""{"selfApproval":true,"revision":0,"reason":{{reason}}}"""),
        ];
        foreach (var (method, path, json) in sends)
        {
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await w.B.SendAsync(method, path, content);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"400 のはずが {(int)response.StatusCode}：{method} {path}");
        }

        Assert.Equal(counts, await RowCountsAsync(w.Tenant));
        Assert.Equal(credentials, await StaffUsage.CredentialsAsync(Root, target.StaffId));
    }

    // ---- 途中で失敗した ----

    [Fact]
    [Trait("Req", "SA-10")]
    [Trait("Req", "SA-19")]
    public async Task When_the_audit_cannot_be_written_neither_the_request_nor_the_decision_nor_the_change_remains()
    {
        var w = await TwoAdminsAsync();
        var target = await NurseAsync(w.Tenant);
        var other = await NurseAsync(w.Tenant, 2);
        var id = await RequestRolesAsync(w.A, target, Role.Nurse, Role.Clerk);
        var counts = await RowCountsAsync(w.Tenant);

        await using (await HoldAuditLockAsync(w.Tenant))
        {
            using var approve = await StaffApproval.ApproveAsync(w.B, id);
            using var request = await PutRolesNowAsync(w.A, other, Role.Clerk);
            Assert.Equal((HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable), (approve.StatusCode, request.StatusCode));
        }

        Assert.Equal(counts, await RowCountsAsync(w.Tenant));
        Assert.Equal(("nurse", 0), await RolesOfAsync(target));
        await ApproveOkAsync(w.B, id); // 送り直せば、1回だけ効く
        Assert.Equal(("clerk,nurse", 1), await RolesOfAsync(target));
    }

    /// <summary>実装Bの口の全部。拒否の記録に残る操作の符号（6.1）と組にする。</summary>
    private static (string Operation, Func<Task<HttpResponseMessage>> Send)[] Calls(Browser who, Guid change, TestStaff target) =>
    [
        (ReadOperation, () => who.GetAsync(StaffApproval.ChangesPath)),
        (ReadOperation, () => who.GetAsync(StaffApproval.DetailPath(change))),
        (ReadOperation, () => who.GetAsync(StaffApproval.PolicyPath)), // 兼務の設定と、最後に変えた管理者を返す
        (ApproveOperation, () => StaffApproval.ApproveAsync(who, change)),
        (ApproveOperation, () => StaffApproval.RejectAsync(who, change)),
        (ManageOperation, () => StaffApproval.WithdrawAsync(who, change)),
        (RolesOperation, () => StaffApproval.PutRolesAsync(who, target.StaffId, 0, StaffApproval.Reason, Role.Clerk)),
        (ManageOperation, () => StaffApproval.PutPolicyAsync(who, true, 0)),
        (ManageOperation, () => StaffApproval.PutPolicyAsync(who, false, 0)),
    ];

    /// <summary>応答の中の文字の値の全部。</summary>
    private static List<string> Values(System.Text.Json.Nodes.JsonNode? node) => node switch
    {
        System.Text.Json.Nodes.JsonObject item => [.. item.SelectMany(p => Values(p.Value))],
        System.Text.Json.Nodes.JsonArray list => [.. list.SelectMany(Values)],
        System.Text.Json.Nodes.JsonValue value when value.GetValueKind() == System.Text.Json.JsonValueKind.String => [(string)value!],
        _ => [],
    };
}
