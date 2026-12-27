using System.Net;
using Zero.Api.Tests.Access;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 運用者のコマンドを使った医療機関の、書き出しと取り込みの往復（#84 の実装D。docs/specs/staff-administration.md 14節、SA-70 の「運用者が戻した人」、HZ-808）。実装前の受入テスト。
/// 取り込みが、正しく使った医療機関の書き出しを拒む誤りは、操作の間に別の操作を挟んだときに起きてきた。そこで、申請と承認の間にコマンドを挟む並びと、コマンドの間に画面の操作を挟む並びを1つずつ往復させる。
/// 並びを乱数で変えた後の往復は、Access の Issue84OperatorCommandOrderTests が見る。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
public sealed class Issue84OperatorCommandExportTests : Issue84OperatorTestBase
{
    [Theory]
    [InlineData("recovered-while-the-attacker-was-stopped")]
    [InlineData("disabling-requested-suspended-recovered-then-approved")]
    [InlineData("role-requested-disabled-and-reactivated-by-the-operator-then-approved")]
    [InlineData("return-requested-reactivated-disabled-again-then-returned-by-approval")]
    [InlineData("admin-disabled-by-the-operator-recovered-and-then-requesting")]
    [InlineData("requester-recovered-before-the-approval")]
    [InlineData("other-admin-disabled-dual-role-allowed-then-self-approved")]
    [InlineData("unlocked-with-a-trusted-source")]
    [Trait("Req", "SA-70")]
    [Trait("Req", "SA-14")]
    public async Task SA70_part_D_operator_commands_between_the_other_operations_survive_the_round_trip(string sequence)
    {
        var w = await TwoAdminsAsync();
        var nurse = await NurseAsync(w.Tenant);
        var (target, expected) = (nurse, (Status: StaffUsage.Active, UsageRevision: 0, Roles: "nurse", RolesRevision: 0));
        switch (sequence)
        {
            case "recovered-while-the-attacker-was-stopped":
                await SuspendOkAsync(w.A, w.BStaff);
                await StaffOperator.RecoverOkAsync(Root, w.BStaff, w.AStaff);
                (target, expected) = (w.BStaff, (StaffUsage.Active, 2, "admin", 0));
                Assert.Equal(StaffUsage.Suspended, (await StateAsync(w.AStaff)).Status);
                break;
            case "disabling-requested-suspended-recovered-then-approved":
                var (_, c) = await ThirdAdminAsync(w.Tenant);
                var disabling = await RequestUsageAsync(w.A, c, StaffUsage.Disabled);
                await SuspendOkAsync(w.B, c);
                await StaffOperator.RecoverOkAsync(Root, c);
                await ApproveOkAsync(w.B, disabling); // 停止と、停止からの戻しを挟んでも、無効化の前提は変わらない（4.3）
                (target, expected) = (c, (StaffUsage.Disabled, 3, "admin", 0));
                break;
            case "role-requested-disabled-and-reactivated-by-the-operator-then-approved":
                var roles = await RequestRolesAsync(w.A, nurse, Role.Clerk);
                await SuspendOkAsync(w.A, nurse);
                await StaffOperator.ConfirmedOkAsync(Root, StaffOperator.Disable, nurse);
                await StaffOperator.ConfirmedOkAsync(Root, StaffOperator.Reactivate, nurse);
                await ApproveOkAsync(w.B, roles);
                expected = (StaffUsage.Active, 3, "clerk", 1);
                break;
            case "return-requested-reactivated-disabled-again-then-returned-by-approval":
                await DisableOkAsync(w.A, nurse);
                var first = await RequestUsageAsync(w.A, nurse, StaffUsage.Active);
                await StaffOperator.ConfirmedOkAsync(Root, StaffOperator.Reactivate, nurse);
                await DisableOkAsync(w.A, nurse);
                await AssertApprovalRefusedAsync(w.Tenant, w.B, first, StaffApproval.Stale); // 1回目の無効への申請で、2回目の無効を戻さない
                using (var withdrawn = await StaffApproval.WithdrawAsync(w.A, first)) Assert.Equal(HttpStatusCode.OK, withdrawn.StatusCode);
                await ApproveOkAsync(w.B, await RequestUsageAsync(w.A, nurse, StaffUsage.Active));
                expected = (StaffUsage.Active, 6, "nurse", 0);
                break;
            case "admin-disabled-by-the-operator-recovered-and-then-requesting":
                await StaffOperator.ConfirmedOkAsync(Root, StaffOperator.Disable, w.BStaff);
                var (b, _) = await ComeBackAsync((await StaffOperator.RecoverOkAsync(Root, w.BStaff)).User);
                await ApproveOkAsync(w.A, await RequestRolesAsync(b, nurse, Role.Nurse, Role.Clerk));
                Assert.Equal((StaffUsage.Active, 2), ((await StateAsync(w.BStaff)).Status, (await StateAsync(w.BStaff)).Revision));
                expected = (StaffUsage.Active, 0, "clerk,nurse", 1);
                break;
            case "requester-recovered-before-the-approval":
                var old = await RequestRolesAsync(w.B, nurse, Role.Clerk);
                var (again, _) = await ComeBackAsync((await StaffOperator.RecoverOkAsync(Root, w.BStaff)).User);
                await AssertApprovalRefusedAsync(w.Tenant, w.A, old, StaffApproval.RequesterChanged); // 決まらないまま残る
                await ApproveOkAsync(w.A, await RequestRolesAsync(again, nurse, Role.Clerk));
                expected = (StaffUsage.Active, 0, "clerk", 1);
                break;
            case "other-admin-disabled-dual-role-allowed-then-self-approved":
                await SuspendOkAsync(w.A, w.BStaff);
                await StaffOperator.ConfirmedOkAsync(Root, StaffOperator.Disable, w.BStaff);
                var (exit, output) = await StaffOperator.RunAsync(Root, w.Tenant.Code + "\n", StaffOperator.AllowSelfApproval, w.Tenant.Code, "--reason", StaffOperator.Reason);
                Assert.True(exit == 0, output);
                using (var promoted = await PutRolesNowAsync(w.A, nurse, Role.Admin, Role.Nurse)) Assert.Equal(HttpStatusCode.OK, promoted.StatusCode);
                expected = (StaffUsage.Active, 0, "admin,nurse", 1);
                break;
            default:
                await LockByFailuresAsync(w.BStaff.User);
                var unlocked = await StaffOperator.RunAsync(Root, "", StaffOperator.Unlock, w.Tenant.Code, w.BStaff.User.UserId, "--trust-source", "192.0.2.10", "--reason", StaffOperator.Reason);
                Assert.True(unlocked.Exit == 0, unlocked.Output);
                (target, expected) = (w.BStaff, (StaffUsage.Active, 0, "admin", 0));
                break;
        }

        var (usage, now) = (await StateAsync(target), await RolesOfAsync(target));
        Assert.Equal(expected, (usage.Status, usage.Revision, now.Roles, now.Revision)); // 並びが、名乗ったとおりに起きている
        await StaffRoundTrip.VerifyAsync(Root.Database, Clock, w.Tenant, m => $"{sequence}：{m}");
    }
}
