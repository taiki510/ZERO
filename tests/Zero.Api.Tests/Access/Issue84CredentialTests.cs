using System.Net;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 管理者による資格情報の操作の決まり（#84 の実装A。SA-8、SA-6 と SA-13 のうち実装Aの分、F2 の2。
/// docs/specs/staff-administration.md 4.2・5.1・7.3・8.1）。実装前の受入テスト。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "84")]
public sealed class Issue84CredentialTests : Issue84UsageTestBase
{
    private static Task<HttpResponseMessage> CallAsync(string operation, Browser admin, TestStaff target) => operation switch
    {
        "reset" => ResetAsync(admin, target),
        "enrol" => EnrolAsync(admin, target),
        "remove" => RemoveFactorAsync(admin, target),
        "unlock" => UnlockAsync(admin, target),
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
    };

    private static byte[] SecretOf(System.Text.Json.Nodes.JsonNode enrolled) => TenantExportTestBase.Base32Decode((string)enrolled["secret"]!);

    // ---- SA-8：自分を対象にした操作 ----

    [Theory]
    [InlineData("reset", true)]
    [InlineData("reset", false)]
    [InlineData("enrol", true)]
    [InlineData("enrol", false)]
    [InlineData("remove", true)]
    [InlineData("remove", false)]
    [Trait("Req", "SA-8")]
    public async Task SA8_an_admin_changing_their_own_credentials_through_the_admin_endpoints_is_409_self_target_with_a_denial_record(string operation, bool anotherAdmin)
    {
        // 乗っ取った管理者のセッションだけで、パスワードも鍵も付け替えて居座ることを止める（F2 の2）。管理者が1人でも例外にしない（8.1）。
        var (tenant, admin, self) = await OneAdminAsync();
        if (anotherAdmin) await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        var before = await StaffUsage.CredentialsAsync(Root, self.StaffId);
        var denied = await DeniedCountAsync(tenant, CredentialOperation, self);

        using var response = await CallAsync(operation, admin, self);

        await StaffUsage.AssertProblemAsync(response, HttpStatusCode.Conflict, SelfTarget);
        Assert.True(before == await StaffUsage.CredentialsAsync(Root, self.StaffId), "自分の資格情報かセッションが変わった");
        Assert.Equal(denied + 1, await DeniedCountAsync(tenant, CredentialOperation, self));
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(admin));
        await LoginAgainOkAsync(self.User); // 今までの資格情報で入れる
    }

    // ---- SA-8：無効の人・停止中の人 ----

    [Theory]
    [InlineData("reset")]
    [InlineData("enrol")]
    [InlineData("unlock")]
    [Trait("Req", "SA-8")]
    public async Task SA8_resetting_enrolling_or_unlocking_a_disabled_member_is_409_user_disabled_and_changes_nothing(string operation)
    {
        // 2つ目の要素の解除（DELETE）を無効の人にしたときの答えは、設計メモに書かれていないので確かめない。
        var (tenant, admin, _) = await OneAdminAsync();
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        await DisableOkAsync(admin, nurse);
        var before = await StaffUsage.CredentialsAsync(Root, nurse.StaffId);
        var state = await StateAsync(nurse);
        var resets = await StaffUsage.ScalarAsync(Root, "SELECT count(*) FROM access.password_reset WHERE tenant_id = @t", ("t", tenant.Id));

        using var response = await CallAsync(operation, admin, nurse);

        await StaffUsage.AssertProblemAsync(response, HttpStatusCode.Conflict, UserDisabled);
        Assert.True(before == await StaffUsage.CredentialsAsync(Root, nurse.StaffId), "無効の人の資格情報が変わった");
        Assert.Equal(state, await StateAsync(nurse));
        Assert.Equal(resets, await StaffUsage.ScalarAsync(Root, "SELECT count(*) FROM access.password_reset WHERE tenant_id = @t", ("t", tenant.Id)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await TryLoginAsync(nurse.User)).Status);
    }

    [Fact]
    [Trait("Req", "SA-8")]
    public async Task SA8_the_credentials_of_a_suspended_member_are_replaced_and_only_the_new_ones_work_after_the_resumption()
    {
        // 乗っ取りの疑いで止め、資格情報を替えてから停止を解く（7.3）。
        var (tenant, admin, _) = await OneAdminAsync();
        var (admin2, _) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        var physician = await CreateStaffAsync(tenant, "test-user-11", "架空 医師一", Role.Physician);
        await SuspendOkAsync(admin, physician);

        using var reset = await ResetAsync(admin, physician);
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        using var enrol = await EnrolAsync(admin2, physician);
        Assert.Equal(HttpStatusCode.OK, enrol.StatusCode);
        using var unlock = await UnlockAsync(admin, physician);
        Assert.Equal(HttpStatusCode.NoContent, unlock.StatusCode);
        var renewed = physician.User with { Password = (string)(await JsonOf(reset))!["resetCode"]!, SecondFactorSecret = SecretOf((await JsonOf(enrol))!) };

        Assert.Equal(StaffUsage.Suspended, (await StateAsync(physician)).Status); // 資格情報を替えても、停止は解けない
        Assert.Equal(HttpStatusCode.Unauthorized, (await TryLoginAsync(renewed)).Status);

        await ResumeOkAsync(admin, physician);
        Assert.Equal(HttpStatusCode.Unauthorized, (await TryLoginAsync(physician.User)).Status); // 前の資格情報では入れない
        var browser = await LoginAgainOkAsync(renewed);
        using var change = await browser.PostAsync(AuthApi.ChangePassword, new { currentPassword = renewed.Password, newPassword = NewOne });
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        await LoginAgainOkAsync(renewed with { Password = NewOne });
    }

    // ---- 資格情報の版（5.1。実装Bの申請が、出した後に資格情報の替わった人の申請を止めるために使う） ----

    [Fact]
    [Trait("Req", "SA-8")]
    public async Task SA8_the_credential_revision_grows_by_one_for_each_credential_change_and_not_for_logins_locks_or_usage_changes()
    {
        var (tenant, admin, _) = await OneAdminAsync();
        var (admin2, _) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        var start = (await StateAsync(nurse)).CredentialRevision;
        async Task ExpectAsync(int added, string after) =>
            Assert.True(start + added == (await StateAsync(nurse)).CredentialRevision, $"{after}の後の資格情報の版が {start + added} でなく {(await StateAsync(nurse)).CredentialRevision}");

        await LoginAgainOkAsync(nurse.User);
        await ExpectAsync(0, "ログイン");
        for (var i = 0; i < 5; i++)
        {
            Clock.Advance(TimeSpan.FromSeconds(30));
            using var wrong = await NewBrowser().LoginAsync(nurse.User, Clock.GetUtcNow(), password: Wrong);
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        await ExpectAsync(0, "失敗のロック");
        using (var unlock = await UnlockAsync(admin, nurse)) Assert.Equal(HttpStatusCode.NoContent, unlock.StatusCode);
        await ExpectAsync(0, "ロックの解除");
        await SuspendOkAsync(admin, nurse);
        await ResumeOkAsync(admin, nurse);
        await ExpectAsync(0, "停止と解除");

        using var reset = await ResetAsync(admin, nurse);
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        await ExpectAsync(1, "再設定");
        using (var remove = await RemoveFactorAsync(admin2, nurse)) Assert.Equal(HttpStatusCode.NoContent, remove.StatusCode);
        await ExpectAsync(2, "2つ目の要素の解除");
        using (var enrol = await EnrolAsync(admin2, nurse)) Assert.Equal(HttpStatusCode.OK, enrol.StatusCode);
        await ExpectAsync(3, "2つ目の要素の登録");
        using var again = await EnrolAsync(admin2, nurse);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        await ExpectAsync(4, "2つ目の要素の再登録");

        var renewed = nurse.User with { Password = (string)(await JsonOf(reset))!["resetCode"]!, SecondFactorSecret = SecretOf((await JsonOf(again))!) };
        var browser = await LoginAgainOkAsync(renewed);
        await ExpectAsync(4, "仮のパスワードでのログイン");
        using (var bad = await browser.PostAsync(AuthApi.ChangePassword, new { currentPassword = Wrong, newPassword = NewOne })) Assert.Equal(HttpStatusCode.Forbidden, bad.StatusCode);
        await ExpectAsync(4, "断られたパスワードの変更");
        using (var change = await browser.PostAsync(AuthApi.ChangePassword, new { currentPassword = renewed.Password, newPassword = NewOne })) Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        await ExpectAsync(5, "本人のパスワードの変更");
    }

    // ---- SA-6（実装Aの分）：使える管理者を0人にする降格 ----

    [Theory]
    [InlineData("suspended")]
    [InlineData("no-second-factor")]
    [InlineData("disabled")]
    [Trait("Req", "SA-6")]
    public async Task SA6_the_last_usable_admin_cannot_drop_the_admin_role_when_the_other_admin_cannot_log_in(string other)
    {
        // 自分は停止・無効化の対象にできないので、使える管理者が0人になりうる道は、実装Aでは降格だけ（停止どうしの競合は SA-31）。
        var (tenant, admin, self) = await OneAdminAsync();
        var admin2 = await CreateStaffAsync(tenant, "test-admin-02", "架空 管理二", Role.Admin);
        if (other == "suspended") await SuspendOkAsync(admin, admin2);
        else if (other == "disabled") await StaffUsage.DisableByOperatorInDbAsync(Root, admin2.StaffId);
        else
        {
            using var removed = await RemoveFactorAsync(admin, admin2);
            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        }

        Assert.Equal(1, await StaffUsage.UsableAdminsAsync(Root, tenant.Id));

        using var response = await admin.SendAsync(HttpMethod.Put, AuthzApi.StaffRoles(self.StaffId), RolesBody(NurseNames));

        await StaffUsage.AssertProblemAsync(response, HttpStatusCode.Conflict, LastAdmin);
        Assert.Equal("admin", await StaffUsage.ScalarAsync(Root, "SELECT array_to_string(roles, ',') FROM access.staff WHERE id = @s", ("s", self.StaffId)));
        Assert.Empty(await ReadRoleChangesAsync(tenant, self.StaffId));
        Assert.Equal(1, await StaffUsage.UsableAdminsAsync(Root, tenant.Id));
    }

    // ---- SA-13 の前半：「別の管理者」の数え方 ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Req", "SA-13")]
    public async Task SA13_first_half_suspending_the_other_admin_does_not_let_one_admin_take_over_an_account(bool resetFirst)
    {
        // 別の管理者を止めて「自分しかいない」ことにし、同じ人の再設定と2つ目の要素の登録の両方を行う道を塞ぐ（4.2、ADR-0065）。
        var (tenant, admin, _) = await OneAdminAsync();
        var admin2 = await CreateStaffAsync(tenant, "test-admin-02", "架空 管理二", Role.Admin);
        var physician = await CreateStaffAsync(tenant, "test-user-11", "架空 医師一", Role.Physician);
        await SuspendOkAsync(admin, admin2);

        using var first = resetFirst ? await ResetAsync(admin, physician) : await EnrolAsync(admin, physician);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var before = await StaffUsage.CredentialsAsync(Root, physician.StaffId);
        using var second = resetFirst ? await EnrolAsync(admin, physician) : await ResetAsync(admin, physician);

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.True(before == await StaffUsage.CredentialsAsync(Root, physician.StaffId), "断られた操作で資格情報が変わった");
    }

    [Fact]
    [Trait("Req", "SA-13")]
    public async Task SA13_first_half_a_disabled_admin_is_not_counted_so_the_remaining_admin_can_do_both()
    {
        // 辞めた管理者しかほかにいない医療機関で、残った1人が職員の再発行に行き詰まらない（4.1 の表の「数えない」）。
        var (tenant, admin, _) = await OneAdminAsync();
        var admin2 = await CreateStaffAsync(tenant, "test-admin-02", "架空 管理二", Role.Admin);
        var physician = await CreateStaffAsync(tenant, "test-user-11", "架空 医師一", Role.Physician);
        await StaffUsage.DisableByOperatorInDbAsync(Root, admin2.StaffId);

        using var reset = await ResetAsync(admin, physician);
        using var enrol = await EnrolAsync(admin, physician);

        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.Equal(HttpStatusCode.OK, enrol.StatusCode);
    }
}
