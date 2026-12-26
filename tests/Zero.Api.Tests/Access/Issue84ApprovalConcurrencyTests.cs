using System.Net;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 申請・承認が同時に重なったとき（#84 の実装B。docs/specs/staff-administration.md 7節、SA-15）。実装前の受入テスト。
/// 医療機関ごとの勧告ロックを試験の接続で握り、要求を順に並べてから放す。あわせて、#1257 のセキュリティの指摘 E1（停止と本人のパスワードの変更の重なり）を固定する。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
public sealed class Issue84ApprovalConcurrencyTests : Issue84ApprovalTestBase
{
    /// <summary>要求を、渡した順に列に並べてから一度に放し、応答の番号を順に返す。</summary>
    private async Task<IReadOnlyList<HttpStatusCode>> InOrderAsync(TestTenant tenant, params Func<Task<HttpResponseMessage>>[] sends)
    {
        List<Task<HttpResponseMessage>> waiting = [];
        await using (var gate = await StaffOperationGate.HoldAsync(Root, tenant.Id))
        {
            foreach (var send in sends)
            {
                waiting.Add(send());
                Assert.True(await gate.WaitForWaitersAsync(waiting.Count, waiting[^1]), $"{waiting.Count} 番目の要求が、職員の操作の勧告ロックを待たずに終わった");
            }

            await gate.ReleaseAsync();
        }

        var responses = await Task.WhenAll(waiting);
        var codes = responses.Select(r => r.StatusCode).ToList();
        foreach (var response in responses) response.Dispose();
        return codes;
    }

    [Theory]
    [InlineData("approve", "approve")]
    [InlineData("approve", "reject")]
    [InlineData("reject", "approve")]
    [InlineData("withdraw", "approve")]
    [Trait("Req", "SA-15")]
    public async Task SA15_two_people_deciding_at_once_leave_one_decision_and_at_most_one_application(string first, string second)
    {
        var w = await TwoAdminsAsync();
        var (c, _) = await LoggedInAsync(w.Tenant, "test-admin-03", Role.Admin);
        var target = await NurseAsync(w.Tenant);
        var id = await RequestRolesAsync(w.A, target, Role.Nurse, Role.Clerk);

        var codes = await InOrderAsync(w.Tenant, () => Decide(first == "withdraw" ? w.A : w.B, first, id), () => Decide(c, second, id));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], codes);
        Assert.Equal(first switch { "approve" => "approved", "reject" => "rejected", _ => "withdrawn" }, Assert.Single(await DecisionsAsync(w.Tenant)).Outcome);
        var applied = first == "approve" ? 1 : 0;
        Assert.Equal(applied, (await RoleHistoryAsync(target)).Count);
        Assert.Equal((applied == 1 ? "clerk,nurse" : "nurse", applied), await RolesOfAsync(target));
        Assert.Equal(applied, await AuditCountAsync(w.Tenant, "staff.roles_changed"));
    }

    [Fact]
    [Trait("Req", "SA-15")]
    [Trait("Req", "SA-19")]
    public async Task SA15_a_double_press_of_approve_applies_once_and_both_answers_are_200()
    {
        var w = await TwoAdminsAsync();
        var target = await NurseAsync(w.Tenant);
        var id = await RequestRolesAsync(w.A, target, Role.Nurse, Role.Clerk);

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK], await InOrderAsync(w.Tenant, () => StaffApproval.ApproveAsync(w.B, id), () => StaffApproval.ApproveAsync(w.B, id)));

        Assert.Single(await DecisionsAsync(w.Tenant));
        Assert.Equal(("clerk,nurse", 1), await RolesOfAsync(target));
        Assert.Equal(1, await AuditCountAsync(w.Tenant, "staff.change_approved"));
    }

    [Fact]
    [Trait("Req", "SA-15")]
    [Trait("Req", "SA-19")]
    public async Task SA15_two_changes_for_the_same_person_at_once_leave_one_pending_change()
    {
        var w = await TwoAdminsAsync();
        var target = await NurseAsync(w.Tenant);

        var codes = await InOrderAsync(w.Tenant,
            () => StaffApproval.PutRolesAsync(w.A, target.StaffId, 0, StaffApproval.Reason, Role.Clerk),
            () => StaffApproval.PutRolesAsync(w.B, target.StaffId, 0, StaffApproval.Reason, Role.Nurse, Role.Admin),
            () => StaffApproval.PutRolesAsync(w.A, target.StaffId, 0, StaffApproval.Reason, Role.Clerk)); // A の二度押し

        Assert.Equal([HttpStatusCode.Accepted, HttpStatusCode.Conflict, HttpStatusCode.Accepted], codes);
        Assert.Equal("clerk", Assert.Single(await RequestsAsync(w.Tenant)).RequestedRoles);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Req", "SA-6")]
    [Trait("Req", "SA-15")]
    public async Task SA6_SA15_two_admins_removing_each_other_at_once_leave_one_usable_admin(bool disable)
    {
        var w = await TwoAdminsAsync();
        var aboutB = disable ? await RequestUsageAsync(w.A, w.BStaff, StaffUsage.Disabled) : await RequestRolesAsync(w.A, w.BStaff, Role.Nurse);
        var aboutA = disable ? await RequestUsageAsync(w.B, w.AStaff, StaffUsage.Disabled) : await RequestRolesAsync(w.B, w.AStaff, Role.Nurse);

        var codes = await InOrderAsync(w.Tenant, () => StaffApproval.ApproveAsync(w.A, aboutA), () => StaffApproval.ApproveAsync(w.B, aboutB));

        Assert.Equal(HttpStatusCode.OK, codes[0]);
        Assert.Equal(HttpStatusCode.Conflict, codes[1]); // 申請した A の職種・利用状態が動いたので、A の申請は承認できない
        Assert.Equal(1, await StaffUsage.UsableAdminsAsync(Root, w.Tenant.Id));
        Assert.Equal(("admin", StaffUsage.Active), ((await RolesOfAsync(w.BStaff)).Roles, (await StateAsync(w.BStaff)).Status));
    }

    [Theory]
    [InlineData("suspend")]
    [InlineData("remove-factor")]
    [Trait("Req", "SA-15")]
    [Trait("Req", "SA-19")]
    public async Task SA15_an_approver_who_lost_their_standing_while_waiting_is_403_and_nothing_is_applied(string lost)
    {
        var w = await TwoAdminsAsync();
        var (c, _) = await LoggedInAsync(w.Tenant, "test-admin-03", Role.Admin);
        var target = await NurseAsync(w.Tenant);
        var id = await RequestRolesAsync(w.A, target, Role.Nurse, Role.Admin);
        var denied = await DeniedCountAsync(w.Tenant, ApproveOperation, w.BStaff);

        var codes = await InOrderAsync(w.Tenant,
            () => lost == "suspend" ? StaffUsage.SendAsync(c, w.BStaff.StaffId, StaffUsage.Suspended, 0) : RemoveFactorAsync(c, w.BStaff),
            () => StaffApproval.ApproveAsync(w.B, id));

        Assert.True((int)codes[0] is >= 200 and < 300, $"先の操作が {(int)codes[0]}");
        Assert.Equal(HttpStatusCode.Forbidden, codes[1]);
        Assert.Empty(await DecisionsAsync(w.Tenant));
        Assert.Equal(("nurse", 0), await RolesOfAsync(target));
        Assert.Equal(denied + 1, await DeniedCountAsync(w.Tenant, ApproveOperation, w.BStaff));
    }

    [Fact]
    [Trait("Req", "SA-4")]
    [Trait("Req", "SA-14")]
    public async Task A_person_suspended_while_their_password_change_waits_does_not_get_a_new_password()
    {
        // #1257 のセキュリティの指摘 E1：本人のパスワードの変更は、行のロックを取った後に、利用状態とセッションを読み直さない。
        // 停止の確定を、変更がロックを待っている間に割り込ませる（待ちは pg_stat_activity で確かめる）。
        var w = await TwoAdminsAsync();
        var (nurse, staff) = await LoggedInAsync(w.Tenant, "test-nurse-01", Role.Nurse);
        var before = await StateAsync(staff);
        var hash = await HashAsync(staff);
        await using var connection = await StaffUsage.OpenAdminAsync(Root);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        (string, object)[] who = [("s", staff.StaffId)];
        await IsolationDb.ScalarAsync(connection, "SELECT u.id FROM access.user_account u JOIN access.staff s ON s.tenant_id = u.tenant_id AND s.user_id = u.id WHERE s.id = @s FOR UPDATE OF u", transaction, who);

        var change = nurse.PostAsync(AuthApi.ChangePassword, new { currentPassword = Password, newPassword = NewOne });
        Assert.True(await WaitsForLockAsync(change), "パスワードの変更が、利用者の行のロックを待たずに終わった");
        await IsolationDb.ExecAsync(connection,
            """
            INSERT INTO access.user_usage_change (id, tenant_id, user_id, revision, status_before, status_after, actor_kind, changed_by, approval_kind, change_request_id, approved_by, reason, changed_at)
            SELECT gen_random_uuid(), u.tenant_id, u.id, 1, 'active', 'suspended', 'operator', NULL, 'operator', NULL, NULL, '乗っ取りの疑い（試験の準備）', now()
            FROM access.staff s JOIN access.user_account u ON u.tenant_id = s.tenant_id AND u.id = s.user_id WHERE s.id = @s;
            UPDATE access.user_account u SET usage_status = 'suspended', usage_revision = 1 FROM access.staff s WHERE s.tenant_id = u.tenant_id AND s.user_id = u.id AND s.id = @s;
            UPDATE access.session x SET ended_at = now(), end_reason = 'usage_stopped' FROM access.staff s WHERE s.tenant_id = x.tenant_id AND s.user_id = x.user_id AND s.id = @s AND x.ended_at IS NULL;
            """, transaction, who);
        await transaction.CommitAsync(Ct);

        using var response = await change;

        StaffUsage.AssertRefused(response, "止められた人のパスワードの変更");
        Assert.True(hash == await HashAsync(staff), "止められた人のパスワードが変わった");
        Assert.Equal(before with { Status = StaffUsage.Suspended, Revision = 1 }, await StateAsync(staff));
        Assert.Equal(0, await StaffUsage.LiveSessionsAsync(Root, staff.StaffId));
    }

    private static Task<HttpResponseMessage> Decide(Browser who, string decision, Guid id) => decision switch
    {
        "approve" => StaffApproval.ApproveAsync(who, id),
        "reject" => StaffApproval.RejectAsync(who, id),
        _ => StaffApproval.WithdrawAsync(who, id),
    };

    private async Task<string> HashAsync(TestStaff staff) =>
        (string)(await StaffUsage.ScalarAsync(Root, "SELECT md5(u.password_hash) FROM access.user_account u JOIN access.staff s ON s.tenant_id = u.tenant_id AND s.user_id = u.id WHERE s.id = @s", ("s", staff.StaffId)))!;

    /// <summary>この DB で、行のロックを待っている接続が出るまで待つ。その前に要求が終わったら false。</summary>
    private async Task<bool> WaitsForLockAsync(Task request)
    {
        await using var watcher = await StaffUsage.OpenAdminAsync(Root);
        for (var i = 0; i < 1200; i++)
        {
            var waiting = (long)(await IsolationDb.ScalarAsync(watcher, "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'"))!;
            if (waiting > 0) return true;
            if (request.IsCompleted) return false;
            await Task.Delay(50, Ct);
        }

        return false;
    }
}
