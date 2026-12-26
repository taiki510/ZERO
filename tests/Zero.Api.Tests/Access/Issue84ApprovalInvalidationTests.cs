using System.Net;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 承認できなくなる申請（#84 の実装B。docs/specs/staff-administration.md 4.3・7.2、SA-14、不変条件6「一度承認できなくなった申請は、承認できる状態に戻らない」）。実装前の受入テスト。
/// 乗っ取られた管理者が出した申請を、その人を止めて復旧した後に、本人の申請として承認してしまわないためのもの。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
public sealed class Issue84ApprovalInvalidationTests : Issue84ApprovalTestBase
{
    [Theory]
    [InlineData("suspend-reset-resume")]
    [InlineData("suspend-resume")]
    [InlineData("reset")]
    [InlineData("replace-factor")]
    [InlineData("remove-factor")]
    [InlineData("own-password")]
    [InlineData("add-and-remove-role")]
    [Trait("Req", "SA-14")]
    public async Task SA14_a_change_cannot_be_approved_after_anything_about_the_requester_moved_even_if_it_moved_back(string step)
    {
        var w = await TwoAdminsAsync();
        var target = await NurseAsync(w.Tenant);
        var id = await RequestRolesAsync(w.A, target, Role.Nurse, Role.Admin); // 乗っ取った側が、仲間に管理者を付けようとした
        var before = await RolesOfAsync(target);
        Assert.Equal(StaffApproval.Pending, await StaffApproval.StatusAsync(w.B, id));

        var a = await ChangeRequesterAsync(w, step);

        var detail = await StaffApproval.DetailAsync(w.B, id);
        Assert.Equal((StaffApproval.RequesterChanged, StaffApproval.RequesterChanged), ((string?)detail["status"], (string?)detail["approveBlockedBy"]));
        Assert.True(!(bool)detail["canApprove"]! && (bool)detail["canReject"]!);
        await AssertApprovalRefusedAsync(w.Tenant, w.B, id, StaffApproval.RequesterChanged);
        Assert.Equal(before, await RolesOfAsync(target));
        Assert.DoesNotContain(await StaffApproval.ListAsync(w.B, StaffApproval.Pending), c => StaffApproval.IdOf(c) == id);

        // 片づけ（却下か取り下げ）はできる
        using (var closed = a is null ? await StaffApproval.RejectAsync(w.B, id) : await StaffApproval.WithdrawAsync(a, id)) Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        Assert.Equal(before, await RolesOfAsync(target));
    }

    /// <summary>申請者A の利用状態・資格情報・職種を動かす。A がそのまま操作できるなら、A のブラウザを返す。</summary>
    private async Task<Browser?> ChangeRequesterAsync(Admins w, string step)
    {
        switch (step)
        {
            case "suspend-reset-resume":
                await SuspendOkAsync(w.B, w.AStaff);
                await OkAsync(ResetAsync(w.B, w.AStaff));
                await ResumeOkAsync(w.B, w.AStaff);
                return null;
            case "suspend-resume":
                await SuspendOkAsync(w.B, w.AStaff);
                await ResumeOkAsync(w.B, w.AStaff);
                return await LoginAgainOkAsync(w.AStaff.User);
            case "reset":
                await OkAsync(ResetAsync(w.B, w.AStaff));
                return null;
            case "replace-factor":
                await OkAsync(EnrolAsync(w.B, w.AStaff));
                return null;
            case "remove-factor":
                await OkAsync(RemoveFactorAsync(w.B, w.AStaff));
                return null;
            case "own-password":
                await OkAsync(w.A.PostAsync(AuthApi.ChangePassword, new { currentPassword = Password, newPassword = NewOne }));
                return await LoginAgainOkAsync(w.AStaff.User with { Password = NewOne });
            default:
                await ApproveOkAsync(w.A, await RequestRolesAsync(w.B, w.AStaff, Role.Admin, Role.Clerk));
                await ApproveOkAsync(w.A, await RequestRolesAsync(w.B, w.AStaff, Role.Admin));
                Assert.Equal(("admin", 2), await RolesOfAsync(w.AStaff)); // 職種は申請したときと同じに戻っている
                return w.A;
        }
    }

    private static async Task OkAsync(Task<HttpResponseMessage> sending)
    {
        using var response = await sending;
        Assert.True(response.IsSuccessStatusCode, $"準備の操作が {(int)response.StatusCode}");
    }

    [Fact]
    [Trait("Req", "SA-14")]
    public async Task SA14_a_new_change_made_while_the_old_one_is_blocked_stays_the_only_pending_one_after_the_requester_returns()
    {
        var w = await TwoAdminsAsync();
        var target = await NurseAsync(w.Tenant);
        var old = await RequestRolesAsync(w.A, target, Role.Nurse, Role.Admin);
        await SuspendOkAsync(w.B, w.AStaff);
        var renewed = await RequestRolesAsync(w.B, target, Role.Nurse, Role.Clerk); // 前の申請は承認待ちでないので、妨げない
        Assert.NotEqual(old, renewed);

        await ResumeOkAsync(w.B, w.AStaff);

        var a = await LoginAgainOkAsync(w.AStaff.User);
        Assert.Equal(renewed, StaffApproval.IdOf(Assert.Single(await StaffApproval.ListAsync(a, StaffApproval.Pending))));
        Assert.Equal(StaffApproval.RequesterChanged, await StaffApproval.StatusAsync(a, old));
        await ApproveOkAsync(a, renewed);

        // 対象の職種が動いたので、前の申請は stale になる（4.3 の順は stale が先）。どちらにしても承認できない
        Assert.Equal(StaffApproval.Stale, await StaffApproval.StatusAsync(w.B, old));
        await AssertApprovalRefusedAsync(w.Tenant, w.B, old, StaffApproval.Stale);
        Assert.Equal(("clerk,nurse", 1), await RolesOfAsync(target));
    }

    [Fact]
    [Trait("Req", "SA-14")]
    public async Task SA14_a_change_expires_after_seven_days_and_can_only_be_made_again()
    {
        var w = await TwoAdminsAsync();
        var (inTime, late) = (await NurseAsync(w.Tenant), await NurseAsync(w.Tenant, 2));
        var first = await RequestRolesAsync(w.A, inTime, Role.Nurse, Role.Clerk);
        var second = await RequestRolesAsync(w.A, late, Role.Nurse, Role.Clerk);

        Clock.Advance(StaffApproval.Lifetime - TimeSpan.FromMinutes(5));
        var (a, b) = (await LoginAgainOkAsync(w.AStaff.User), await LoginAgainOkAsync(w.BStaff.User)); // ログインだけでは、申請者の版番号は動かない
        await ApproveOkAsync(b, first);

        Clock.Advance(TimeSpan.FromMinutes(5));
        var detail = await StaffApproval.DetailAsync(b, second);
        Assert.Equal((StaffApproval.Expired, StaffApproval.Expired), ((string?)detail["status"], (string?)detail["approveBlockedBy"]));
        Assert.True(!(bool)detail["canApprove"]! && !(bool)detail["canReject"]! && !(bool)detail["canWithdraw"]!);
        await AssertApprovalRefusedAsync(w.Tenant, b, second, StaffApproval.Expired);
        using (var reject = await StaffApproval.RejectAsync(b, second)) await StaffUsage.AssertProblemAsync(reject, HttpStatusCode.Conflict, StaffApproval.Expired);
        using (var withdraw = await StaffApproval.WithdrawAsync(a, second)) await StaffUsage.AssertProblemAsync(withdraw, HttpStatusCode.Conflict, StaffApproval.Expired);
        Assert.Equal(("nurse", 0), await RolesOfAsync(late));

        var again = await RequestRolesAsync(a, late, Role.Nurse, Role.Clerk); // 同じ中身でも、新しい申請になる
        Assert.NotEqual(second, again);
        await ApproveOkAsync(b, again);
        Assert.Equal(("clerk,nurse", 1), await RolesOfAsync(late));
    }

    [Fact]
    [Trait("Req", "SA-14")]
    public async Task SA14_suspending_and_resuming_the_person_does_not_block_their_disabling_but_disabling_and_returning_does()
    {
        var w = await TwoAdminsAsync();
        var c = await CreateStaffAsync(w.Tenant, "test-admin-03", "架空 管理三", Role.Admin);
        var first = await RequestUsageAsync(w.A, c, StaffUsage.Disabled);
        await SuspendOkAsync(w.B, c); // 無効化を申請した後に、急いで止めた
        Assert.Equal(StaffApproval.Pending, await StaffApproval.StatusAsync(w.B, first));
        await ResumeOkAsync(w.B, c);
        await SuspendOkAsync(w.B, c);
        await ApproveOkAsync(w.B, first);
        Assert.Equal(StaffUsage.Disabled, (await StateAsync(c)).Status);

        var d = await CreateStaffAsync(w.Tenant, "test-admin-04", "架空 管理四", Role.Admin);
        var second = await RequestUsageAsync(w.A, d, StaffUsage.Disabled);
        await StaffUsage.DisableByOperatorInDbAsync(Root, d.StaffId); // 運用者が先に無効にし、後で戻った
        Assert.Equal(StaffApproval.Stale, await StaffApproval.StatusAsync(w.B, second));
        await ApproveOkAsync(w.B, await RequestUsageAsync(w.A, d, StaffUsage.Active));
        var before = await StateAsync(d);
        Assert.Equal(StaffApproval.Stale, await StaffApproval.StatusAsync(w.B, second));
        await AssertApprovalRefusedAsync(w.Tenant, w.B, second, StaffApproval.Stale);
        Assert.Equal(before, await StateAsync(d));
        using var withdraw = await StaffApproval.WithdrawAsync(w.A, second);
        Assert.Equal(HttpStatusCode.OK, withdraw.StatusCode);
    }

    [Fact]
    [Trait("Req", "SA-14")]
    [Trait("Req", "SA-19")]
    public async Task SA14_a_usage_change_is_stale_when_the_roles_moved_and_a_role_change_does_not_apply_to_a_person_disabled_meanwhile()
    {
        var w = await TwoAdminsAsync();
        var c = await CreateStaffAsync(w.Tenant, "test-admin-03", "架空 管理三", Role.Admin);
        var disable = await RequestUsageAsync(w.A, c, StaffUsage.Disabled);
        await ApproveOkAsync(w.B, await RequestRolesAsync(w.A, c, Role.Admin, Role.Physician));
        await AssertApprovalRefusedAsync(w.Tenant, w.B, disable, StaffApproval.Stale); // 承認する人が見た職種と違う
        Assert.Equal(StaffUsage.Active, (await StateAsync(c)).Status);

        var nurse = await NurseAsync(w.Tenant);
        var roles = await RequestRolesAsync(w.A, nurse, Role.Nurse, Role.Clerk);
        await DisableOkAsync(w.B, nurse);
        await AssertApprovalRefusedAsync(w.Tenant, w.B, roles, "staff-disabled");
        Assert.Equal(("nurse", 0), await RolesOfAsync(nurse));
    }

    [Fact]
    [Trait("Req", "SA-14")]
    [Trait("Req", "SA-19")]
    public async Task SA19_canApprove_is_true_exactly_when_the_approval_goes_through()
    {
        // 予告（canApprove・approveBlockedBy）と、押した結果が食い違わない。5つの状態と自分の申請（4.3・4.4）を1つずつ
        var w = await TwoAdminsAsync();
        var people = new List<TestStaff>();
        for (var i = 1; i <= 4; i++) people.Add(await NurseAsync(w.Tenant, i));
        var admin = await CreateStaffAsync(w.Tenant, "test-admin-03", "架空 管理三", Role.Admin);
        var pending = await RequestRolesAsync(w.A, people[0], Role.Clerk);
        var own = await RequestRolesAsync(w.B, people[1], Role.Clerk);
        var decided = await RequestRolesAsync(w.A, people[2], Role.Clerk);
        using (var reject = await StaffApproval.RejectAsync(w.B, decided)) Assert.Equal(HttpStatusCode.OK, reject.StatusCode);
        var stale = await RequestUsageAsync(w.A, admin, StaffUsage.Disabled);
        await StaffUsage.DisableByOperatorInDbAsync(Root, admin.StaffId);
        var (c, cStaff) = await LoggedInAsync(w.Tenant, "test-admin-04", Role.Admin);
        var changed = await RequestRolesAsync(c, people[3], Role.Clerk);
        await SuspendOkAsync(w.A, cStaff);

        (Guid Id, string? BlockedBy)[] expected =
            [(own, "own_request"), (decided, "decided"), (stale, StaffApproval.Stale), (changed, StaffApproval.RequesterChanged), (pending, null)];
        foreach (var (id, blockedBy) in expected)
        {
            var detail = await StaffApproval.DetailAsync(w.B, id);
            Assert.Equal((blockedBy, blockedBy is null), ((string?)detail["approveBlockedBy"], (bool)detail["canApprove"]!));
            using var approve = await StaffApproval.ApproveAsync(w.B, id);
            Assert.Equal(blockedBy is null ? HttpStatusCode.OK : HttpStatusCode.Conflict, approve.StatusCode);
        }

        Assert.Equal(("clerk", 1), await RolesOfAsync(people[0]));
        foreach (var untouched in people.Skip(1)) Assert.Equal(("nurse", 0), await RolesOfAsync(untouched));
    }
}
