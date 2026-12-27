using System.Net;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 登録した人が、資格情報を2人で受け取って入れるようになるまで（#84 の実装C。docs/specs/staff-administration.md 5.1・8.2、SA-21・23・24）。実装前の受入テスト。
/// 未発行（not_issued）の間はだれも入れないこと、1人の管理者が登録から乗っ取りまでを通せないこと、管理者が1人の医療機関で2人目を最後まで作れることを確かめる。
/// </summary>
[Trait("Issue", "84")]
public sealed class Issue84RegistrationCredentialTests : Issue84RegistrationTestBase
{
    protected override void ConfigureHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.UseSetting("Zero:LoginProtection:PerSourcePermitLimit", "1000"); // ログインの回数の制限は、この試験の対象でない
        builder.UseSetting("Zero:LoginProtection:PerLoginIdPermitLimit", "1000");
    }

    private async Task<string> StatusAsync(Admins w, string userId = NewUser) => (await RowAsync(w.Tenant, userId)).CredentialStatus;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Req", "SA-21")]
    [Trait("Req", "NFR-007-1")]
    [Trait("Req", "NFR-010-1")]
    public async Task SA21_register_approve_issue_by_two_admins_and_log_in(bool passwordFirst)
    {
        var w = await TwoAdminsAsync();
        var person = await RegisterOkAsync(w.Tenant, w.A, NewUser, NewName, Role.Nurse);
        await ApproveOkAsync(w.B, person.ChangeId);
        await AssertLooksLikeNobodyAsync(person.Staff.User, "未発行"); // 職種が承認されていても、資格情報がなければ入れない

        // 片方だけでは、まだ入れない。もう片方を同じ管理者が行うことはできない（1人で両方を持つと、その人になりすませる）
        TestUser user;
        if (passwordFirst)
        {
            user = await ResetOkAsync(w.A, person.Staff, person.Staff.User);
            using (var both = await EnrolAsync(w.A, person.Staff)) await StaffUsage.AssertProblemAsync(both, HttpStatusCode.Conflict, NeedsAnotherAdmin);
        }
        else
        {
            user = await EnrolOkAsync(w.A, person.Staff, person.Staff.User);
            using (var both = await ResetAsync(w.A, person.Staff)) await StaffUsage.AssertProblemAsync(both, HttpStatusCode.Conflict, NeedsAnotherAdmin);
        }

        var half = await RowAsync(w.Tenant, NewUser);
        Assert.Equal((StaffRegistration.NotIssued, passwordFirst, !passwordFirst), (half.CredentialStatus, half.HasPassword, half.HasFactor));
        await AssertLooksLikeNobodyAsync(user, "片方だけ");

        // もう1人の管理者がそろえた操作で、有効になる
        user = passwordFirst ? await EnrolOkAsync(w.B, person.Staff, user) : await ResetOkAsync(w.B, person.Staff, user);
        Assert.Equal(StaffRegistration.Active, await StatusAsync(w));

        var (browser, _) = await FirstLoginOkAsync(user);
        Assert.Contains("preinterview.record", await PermissionsAsync(browser)); // 看護師の操作ができる
        using var forbidden = await browser.GetAsync(StaffApproval.ChangesPath);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(StaffRegistration.Active, await StatusAsync(w));
    }

    [Fact]
    [Trait("Req", "SA-21")]
    public async Task SA21_a_person_who_logs_in_before_the_first_role_is_approved_can_do_nothing()
    {
        var w = await TwoAdminsAsync();
        var person = await RegisterOkAsync(w.Tenant, w.A, NewUser, NewName, Role.Physician, Role.Admin);
        var (browser, user) = await FirstLoginOkAsync(await IssueOkAsync(w.A, w.B, person.Staff));

        Assert.Empty(await PermissionsAsync(browser));
        using (var approve = await StaffApproval.ApproveAsync(browser, person.ChangeId)) Assert.Equal(HttpStatusCode.Forbidden, approve.StatusCode); // 自分の職種を自分で承認できない
        using (var register = await StaffRegistration.SendAsync(browser, StaffRegistration.Body("yamada.hanako", "試験 花子", Guid.NewGuid(), Role.Nurse))) Assert.Equal(HttpStatusCode.Forbidden, register.StatusCode);
        using (var search = await browser.PostAsync("/api/patients/search", new { nameKanaPrefix = "カクウ" })) Assert.Equal(HttpStatusCode.Forbidden, search.StatusCode);
        Assert.Equal(("", 0), await RolesOfAsync(person.Staff));

        await ApproveOkAsync(w.B, person.ChangeId); // 資格情報が先で、職種の承認が後でもよい。資格情報を出した後でも、登録の申請は古くならない
        var again = await LoginAgainOkAsync(user);
        Assert.Contains("record.physician.write", await PermissionsAsync(again));
    }

    [Fact]
    [Trait("Req", "SA-21")]
    public async Task SA21_once_active_a_person_never_returns_to_not_issued()
    {
        var w = await TwoAdminsAsync();
        var person = await RegisterOkAsync(w.Tenant, w.A, NewUser, NewName, Role.Nurse);
        await IssueOkAsync(w.A, w.B, person.Staff);
        Assert.Equal(StaffRegistration.Active, await StatusAsync(w));

        using (var removed = await RemoveFactorAsync(w.B, person.Staff)) Assert.True(removed.IsSuccessStatusCode);
        var row = await RowAsync(w.Tenant, NewUser);
        Assert.Equal((StaffRegistration.Active, true, false), (row.CredentialStatus, row.HasPassword, row.HasFactor)); // 前からいる人が鍵を外されたときと同じ
    }

    [Fact]
    [Trait("Req", "SA-21")]
    public async Task SA21_removing_the_only_half_that_was_issued_leaves_the_person_not_issued_and_it_can_be_issued_again()
    {
        var w = await TwoAdminsAsync();
        var person = await RegisterOkAsync(w.Tenant, w.A, NewUser, NewName, Role.Nurse);
        await EnrolOkAsync(w.A, person.Staff, person.Staff.User);
        using (var removed = await RemoveFactorAsync(w.B, person.Staff)) Assert.True(removed.IsSuccessStatusCode);
        var row = await RowAsync(w.Tenant, NewUser);
        Assert.Equal((StaffRegistration.NotIssued, false, false), (row.CredentialStatus, row.HasPassword, row.HasFactor));

        await FirstLoginOkAsync(await IssueOkAsync(w.A, w.B, person.Staff));
        Assert.Equal(StaffRegistration.Active, await StatusAsync(w));
    }

    [Fact]
    [Trait("Req", "SA-21")]
    [Trait("Req", "SA-1")]
    public async Task SA21_a_suspended_newcomer_can_be_issued_but_cannot_log_in_until_resumed()
    {
        var w = await TwoAdminsAsync();
        var person = await RegisterOkAsync(w.Tenant, w.A, NewUser, NewName, Role.Nurse);
        await SuspendOkAsync(w.A, person.Staff);
        var user = await IssueOkAsync(w.A, w.B, person.Staff); // 停止中の人への再設定・登録は、今ある決まりでできる（7.3）
        await AssertLooksLikeNobodyAsync(user, "停止中");
        await ResumeOkAsync(w.A, person.Staff);
        await FirstLoginOkAsync(user);
    }

    // ---- 管理者が1人の医療機関（SA-24） ----

    [Fact]
    [Trait("Req", "SA-24")]
    [Trait("Req", "SA-6")]
    [Trait("Req", "NFR-007-1")]
    public async Task SA24_the_only_admin_can_make_a_second_admin_to_the_end_after_the_operator_allowed_the_dual_role()
    {
        var (tenant, a, aStaff) = await OneAdminAsync();
        var nurse = await NurseAsync(tenant);
        var (exit, _) = await TenantExportTestBase.RunAsync(Root.Database, tenant.Code + "\n", "--allow-self-approval", tenant.Code, "--reason", "管理者が1人のため（試験）");
        Assert.Equal(0, exit);

        var second = await RegisterOkAsync(tenant, a, NewUser, NewName, Role.Admin);
        Assert.Equal(("admin", 1), await RolesOfAsync(second.Staff));

        // 2人目がまだ入れない間は、管理者として数えない：最後の1人を減らせず、守る変更も1人でできるまま
        Assert.Equal(1, await StaffUsage.UsableAdminsAsync(Root, tenant.Id, Clock.GetUtcNow()));
        using (var demote = await PutRolesNowAsync(a, aStaff, Role.Clerk)) await StaffUsage.AssertProblemAsync(demote, HttpStatusCode.Conflict, LastAdmin);
        using (var suspendSelf = await StaffUsage.SendAsync(a, aStaff.StaffId, StaffUsage.Disabled, 0)) StaffUsage.AssertRefused(suspendSelf, "最後の管理者の無効化");
        using (var stillAlone = await PutRolesNowAsync(a, nurse, Role.Nurse, Role.Admin)) Assert.Equal(HttpStatusCode.OK, stillAlone.StatusCode);
        // 看護師は資格情報があるので、付けた時から数える。外すのは守る変更で、兼務でも別の管理者の承認が要る（4.4）。対象の本人が承認できる（4.3）
        await ApproveOkAsync(await LoginAgainOkAsync(nurse.User), await RequestRolesAsync(a, nurse, Role.Nurse));
        Assert.Equal(1, await StaffUsage.UsableAdminsAsync(Root, tenant.Id, Clock.GetUtcNow()));

        var user = await IssueOkAsync(a, a, second.Staff); // ほかに数える管理者がいないので、1人で両方できる
        var (b, _) = await FirstLoginOkAsync(user);

        // 入れるようになったら、管理者として数える：守る変更には、もう1人の承認が要る
        Assert.Equal(2, await StaffUsage.UsableAdminsAsync(Root, tenant.Id, Clock.GetUtcNow()));
        a = await LoginAgainOkAsync(aStaff.User);
        await ApproveOkAsync(b, await RequestRolesAsync(a, nurse, Role.Nurse, Role.Admin, Role.Clerk));
        await ApproveOkAsync(b, await RequestRolesAsync(a, nurse, Role.Nurse)); // 下の確かめで、別の管理者が2人目だけになるように戻す
        Assert.Equal(2, await StaffUsage.UsableAdminsAsync(Root, tenant.Id, Clock.GetUtcNow()));

        // 2人目の資格情報を、1人で取り替えられない。鍵を登録したのは自分なので、パスワードを出せない。鍵を外して出し直しても、今度は鍵を登録できない
        using (var reset = await ResetAsync(a, second.Staff)) await StaffUsage.AssertProblemAsync(reset, HttpStatusCode.Conflict, NeedsAnotherAdmin);
        using (var removed = await RemoveFactorAsync(a, second.Staff)) Assert.True(removed.IsSuccessStatusCode);
        await ResetOkAsync(a, second.Staff, user);
        using var both = await EnrolAsync(a, second.Staff);
        await StaffUsage.AssertProblemAsync(both, HttpStatusCode.Conflict, NeedsAnotherAdmin);
        var left = await RowAsync(tenant, NewUser);
        Assert.Equal((true, false), (left.HasPassword, left.HasFactor)); // 断られた操作で、鍵は付かない
    }

    [Fact]
    [Trait("Req", "SA-24")]
    [Trait("Req", "SA-17")]
    public async Task SA24_without_the_dual_role_the_only_admin_can_register_but_the_first_role_waits_and_says_nobody_can_approve()
    {
        var (tenant, a, _) = await OneAdminAsync();
        var second = await RegisterOkAsync(tenant, a, NewUser, NewName, Role.Admin);

        await AssertApprovalRefusedAsync(tenant, a, second.ChangeId, NeedsAnotherAdmin);
        await IssueOkAsync(a, a, second.Staff);
        Assert.Equal(("", 0), await RolesOfAsync(second.Staff)); // 資格情報がそろっても、職種は付かない
        await AssertApprovalRefusedAsync(tenant, a, second.ChangeId, NeedsAnotherAdmin);
    }

    // ---- 取り込みの後のためのコマンドを使えない（SA-23） ----

    [Theory]
    [InlineData("nothing")]
    [InlineData("password-only")]
    [InlineData("factor-only")]
    [Trait("Req", "SA-23")]
    public async Task SA23_the_command_for_imported_admins_cannot_be_used_on_an_admin_whose_credentials_were_never_issued(string issued)
    {
        var w = await TwoAdminsAsync();
        var person = await RegisterOkAsync(w.Tenant, w.A, NewUser, NewName, Role.Admin);
        await ApproveOkAsync(w.B, person.ChangeId);
        if (issued == "password-only") await ResetOkAsync(w.A, person.Staff, person.Staff.User);
        if (issued == "factor-only") await EnrolOkAsync(w.A, person.Staff, person.Staff.User);
        var before = (await StaffUsage.CredentialsAsync(Root, person.Staff.StaffId), await RowAsync(w.Tenant, NewUser));

        var (exit, output) = await TenantExportTestBase.RunAsync(Root.Database, NewOne + "\n", "--reissue-imported-admin", w.Tenant.Code, NewUser);

        Assert.NotEqual(0, exit);
        Assert.DoesNotContain("otpauth", output, StringComparison.Ordinal);
        Assert.Equal(before, (await StaffUsage.CredentialsAsync(Root, person.Staff.StaffId), await RowAsync(w.Tenant, NewUser)));
    }

    // ---- 前からいる、共有を思わせる利用者IDの人 ----

    [Fact]
    [Trait("Req", "SA-22")]
    [Trait("Req", "NFR-010-1")]
    public async Task SA22_a_person_who_already_has_a_shared_login_id_can_still_log_in_and_be_issued()
    {
        var w = await TwoAdminsAsync();
        var nurse = await NurseAsync(w.Tenant);
        Assert.Equal(1, await StaffUsage.ExecAsync(Root, "UPDATE access.user_account SET login_id = 'nurse' WHERE id = @u", ("u", await UserIdOf(nurse))));
        var renamed = nurse with { User = nurse.User with { UserId = "nurse" } };

        await LoginAgainOkAsync(renamed.User); // 拒むのは登録の口だけ。前からいる人を締め出さない
        await FirstLoginOkAsync(await IssueOkAsync(w.A, w.B, renamed));
    }
}
