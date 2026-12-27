using System.Net;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 登録（#84 の実装C）のうち、受入テストの後に実装で決めたこと（docs/specs/staff-administration.md 21.4節）。受入テストは Issue84Registration*Tests・Issue84SecondFactorVerificationTests。
/// </summary>
[Trait("Issue", "84")]
public sealed class Issue84RegistrationDecidedInImplementationTests : Issue84RegistrationTestBase
{
    /// <summary>だれが・どの要求で登録したか・いつ・どの利用者の職員かは、アプリの接続（staff の UPDATE を持つ）でも、表の所有者でも書き換えられない。</summary>
    [Theory]
    [InlineData("registered_by = NULL, register_request_id = NULL")]
    [InlineData("registered_by = @other")]
    [InlineData("register_request_id = gen_random_uuid()")]
    [InlineData("created_at = created_at + interval '1 day'")]
    [InlineData("user_id = @other")]
    [Trait("Req", "SA-20")]
    [Trait("Req", "SA-22")]
    public async Task Who_registered_a_person_cannot_be_rewritten_through_any_connection(string set)
    {
        var w = await TwoAdminsAsync();
        using (var response = await StaffRegistration.SendAsync(w.A, StaffRegistration.Body(NewUser, NewName, Guid.NewGuid(), Role.Nurse))) Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var before = await StaffRegistration.GetAsync(Root, w.Tenant.Id, NewUser);
        var other = await UserIdOf(w.BStaff);
        var db = new IsolationDb(Root);
        await using var app = await db.OpenAppAsync();
        await using var owner = await db.OpenOwnerAsync();
        foreach (var connection in new[] { app, owner })
        {
            await using var transaction = await IsolationDb.BeginForAsync(connection, w.Tenant.Id.ToString());
            await using var command = new NpgsqlCommand($"UPDATE access.staff SET {set} WHERE id = @id", connection, transaction); // 埋め込むのは InlineData の定数だけ
            command.Parameters.AddWithValue("id", before.StaffId);
            command.Parameters.AddWithValue("other", other);
            var exception = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken));
            Assert.Equal((PostgresErrorCodes.InsufficientPrivilege, "the origin of a member of staff cannot be changed"), (exception.SqlState, exception.MessageText));
        }

        Assert.Equal(before, await StaffRegistration.GetAsync(Root, w.Tenant.Id, NewUser));

        // 対照：同じ接続で、職種は変えられる
        await using var allowed = await IsolationDb.BeginForAsync(app, w.Tenant.Id.ToString());
        await using var roles = new NpgsqlCommand("UPDATE access.staff SET roles = '{nurse}', roles_revision = roles_revision + 1 WHERE id = @id", app, allowed);
        roles.Parameters.AddWithValue("id", before.StaffId);
        Assert.Equal(1, await roles.ExecuteNonQueryAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// 唯一の管理者は、兼務を許された後に、2人目の管理者を、登録から最初のログインまで1人で作れる（未発行の人を「別の管理者」に数えない。4.2・8.2）。
    /// 2人目の資格情報がそろった後は数えるので、鍵を登録した管理者は、もうパスワードを出せない。
    /// </summary>
    [Fact]
    [Trait("Req", "SA-24")]
    [Trait("Req", "SA-6")]
    public async Task The_only_admin_issues_both_credentials_to_a_second_admin_once_and_never_again()
    {
        var (tenant, a, _) = await OneAdminAsync();
        await StaffApproval.AllowSelfApprovalInDbAsync(Root, tenant.Id);
        var second = await RegisterOkAsync(tenant, a, NewUser, NewName, Role.Admin);
        Assert.Equal(("admin", 1), await StaffApproval.RolesAsync(Root, second.Staff.StaffId)); // 申請と承認を1人で行えた
        Assert.Equal(1, await StaffUsage.UsableAdminsAsync(Root, tenant.Id, Clock.GetUtcNow()));

        var user = await IssueOkAsync(a, a, second.Staff);

        await FirstLoginOkAsync(user);
        Assert.Equal(2, await StaffUsage.UsableAdminsAsync(Root, tenant.Id, Clock.GetUtcNow()));
        using var again = await ResetAsync(a, second.Staff); // 鍵を登録した本人なので、パスワードはもう出せない
        await StaffUsage.AssertProblemAsync(again, HttpStatusCode.Conflict, "needs-another-admin");
    }

    /// <summary>
    /// 登録の申請を取り下げ、同じ時刻に（時計が止まった・戻ったとき）別の職種で出し直した後の送り直しは、登録のときの申請を返す。出し直した申請と取り違えて 409 にも 500 にもしない。
    /// </summary>
    [Fact]
    [Trait("Req", "SA-22")]
    public async Task Sending_a_registration_again_returns_its_own_request_even_when_another_was_made_at_the_same_time()
    {
        var w = await TwoAdminsAsync();
        var body = StaffRegistration.Body(NewUser, NewName, Guid.NewGuid(), Role.Nurse);
        Guid staff, first;
        using (var created = await StaffRegistration.SendAsync(w.A, body))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var json = (await JsonOf(created))!;
            (staff, first) = (Guid.Parse((string)json["staffId"]!), Guid.Parse((string)json["change"]!["id"]!));
        }

        using (var withdrawn = await StaffApproval.WithdrawAsync(w.A, first)) Assert.Equal(HttpStatusCode.OK, withdrawn.StatusCode);
        Guid second;
        using (var again = await StaffApproval.PutRolesAsync(w.A, staff, 0, StaffApproval.Reason, Role.Clerk)) second = await StaffApproval.AcceptedIdAsync(again);
        Assert.NotEqual(first, second);
        Assert.Equal(1L, await StaffUsage.ScalarAsync(Root, "SELECT count(DISTINCT requested_at) FROM access.staff_change_request WHERE staff_id = @s", ("s", staff))); // 時計が止まっている

        using var resent = await StaffRegistration.SendAsync(w.A, body);

        Assert.Equal(HttpStatusCode.OK, resent.StatusCode);
        var change = (await JsonOf(resent))!["change"]!;
        Assert.Equal((first.ToString(), "withdrawn"), ((string)change["id"]!, (string)change["status"]!));
    }
}
