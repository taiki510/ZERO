using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 本人とほかの管理者への知らせ（#84 の実装E。docs/specs/staff-administration.md 6.5・9節、SA-52・SA-9）。実装前の受入テスト。
/// 知らせは、なりすましや1人で行われた変更に、本人とほかの管理者が気づくためのもの。漏れないこと、別の人・別の医療機関に出ないこと、確かめた記録が混ざらないことを見る。
/// 自分も関わった自分の変更、兼務の変更、1人で承認した無効化の相手は、#84 の【相談への答え】（2026-12-28）の2・4で決まった。
/// 取り込みの後に運用者が戻した管理者の知らせ（同5）は、取り込みが要るので <c>TenantExport/Issue84ReissuedAdminNoticeTests</c> にある。
/// </summary>
[Trait("Issue", "84")]
[Trait("Req", "SA-52")]
public sealed class Issue84NoticeTests : Issue84DirectoryTestBase
{
    private const string TrustedSource = "192.0.2.77"; // 文書用の番地
    private const string SettingKey = "staff.patient_registration_roles";

    private static Task<IReadOnlyList<Notice>> NoticesAsync(Browser browser) => StaffDirectoryApi.NoticesAsync(browser);

    private static string[] Labels(IEnumerable<Notice> notices, string audience) => [.. notices.Where(n => n.Audience == audience).Select(n => n.Label).Order(StringComparer.Ordinal)];

    private async Task UnlockByOperatorAsync(TestStaff target, params string[] more)
    {
        var (exit, output) = await StaffOperator.RunAsync(Root, "", [StaffOperator.Unlock, target.User.Tenant.Code, target.User.UserId, .. more, "--reason", StaffOperator.Reason]);
        Assert.True(exit == 0, $"{StaffOperator.Unlock} が {exit} で終わった：{output}");
    }

    /// <summary>兼務を許す。準備の行（運用者が許したという知らせ）は、全員が確かめておく。</summary>
    private async Task AllowSelfApprovalSeenAsync(Clinic w)
    {
        await AllowSelfApprovalAsync(w.Tenant);
        foreach (var admin in new[] { w.A, w.B, w.C }) await ConfirmAllAsync(admin);
    }

    private static async Task ConfirmAllAsync(Browser admin) => await StaffDirectoryApi.AckOkAsync(admin, [.. (await NoticesAsync(admin)).Select(n => n.Key)]);

    // ---- 本人あて ----

    [Fact]
    public async Task SA52_a_person_is_told_everything_others_did_to_their_account_with_who_what_and_why()
    {
        var w = await ClinicAsync();
        Assert.Empty(await NoticesAsync(await LoginAgainOkAsync(w.Doctor.User)));

        // 1つずつ時刻をずらし、行った人を交互に替える
        var user = w.Doctor.User;
        Clock.Advance(TimeSpan.FromMinutes(1));
        var resetAt = Clock.GetUtcNow();
        user = await ResetOkAsync(w.A, w.Doctor, user);
        Clock.Advance(TimeSpan.FromMinutes(1));
        user = await EnrolOkAsync(w.B, w.Doctor, user);
        using (var removed = await RemoveFactorAsync(w.A, w.Doctor)) Assert.True(removed.IsSuccessStatusCode);
        user = await EnrolOkAsync(w.B, w.Doctor, user);
        await ApproveOkAsync(w.B, await RequestRolesAsync(w.A, w.Doctor, Role.Physician, Role.Nurse));
        await SuspendOkAsync(w.B, w.Doctor);
        await ResumeOkAsync(w.A, w.Doctor);
        await DisableOkAsync(w.A, w.Doctor);
        await ApproveOkAsync(w.A, await RequestUsageAsync(w.B, w.Doctor, StaffUsage.Active));
        await UnlockByOperatorAsync(w.Doctor, "--trust-source", TrustedSource);
        var doctor = await LoginAfterResetAsync(user);

        var notices = await NoticesAsync(doctor);

        Assert.All(notices, n => Assert.Equal((Notice.Self, false), (n.Audience, n.Acknowledged)));
        Assert.Equal(notices.Count, notices.Select(n => n.Key).Distinct().Count());
        Notice Only(string label) => Assert.Single(notices, n => n.Label == label);
        void By(Notice notice, TestStaff performer)
        {
            Assert.Equal("user", notice.ActorKind);
            StaffDirectoryApi.AssertPerson(performer, notice.Json["performedBy"], notice.Label);
        }

        string[] expected =
        [
            "operator_account_action:unlocked", "password_reset", "second_factor_change:re_enrolled", "second_factor_change:removed", "staff_role_change",
            "user_usage_change:active", "user_usage_change:active", "user_usage_change:disabled", "user_usage_change:suspended", "user_usage_change:suspended",
        ];
        Assert.Equal(expected, notices.Select(n => n.Label).Where(l => l != "second_factor_change:enrolled").Order(StringComparer.Ordinal));
        Assert.Single(notices, n => n.Label == "second_factor_change:enrolled"); // 外した後の登録
        foreach (var notice in notices) StaffDirectoryApi.AssertPerson(w.Doctor, notice.Json["target"], notice.Label + " の対象");

        By(Only("password_reset"), w.AStaff);
        Assert.Equal(resetAt, Only("password_reset").OccurredAt);
        By(Only("second_factor_change:re_enrolled"), w.BStaff);
        By(Only("second_factor_change:removed"), w.AStaff);
        var roles = Only("staff_role_change");
        Assert.Equal("physician", string.Join(',', StaffDirectoryApi.Names(roles.Json["before"]!["roles"])));
        Assert.Equal("nurse,physician", string.Join(',', StaffDirectoryApi.Names(roles.Json["after"]!["roles"])));
        StaffDirectoryApi.AssertPerson(w.AStaff, roles.Json["requestedBy"], "職種の変更を申請した人");
        StaffDirectoryApi.AssertPerson(w.BStaff, roles.Json["approvedBy"], "職種の変更を承認した人");
        Assert.Equal(StaffApproval.Reason, roles.Reason);
        var disabled = Only("user_usage_change:disabled");
        By(disabled, w.AStaff);
        Assert.Equal(("退職のため（試験）", StaffUsage.Suspended), (disabled.Reason, (string?)disabled.Json["before"]!["usageStatus"]));
        var suspended = notices.Where(n => n.Label == "user_usage_change:suspended").ToList();
        Assert.All(suspended, n => Assert.Equal(StaffUsage.Reason, n.Reason));
        Assert.Equal(new[] { w.AStaff, w.BStaff }.Select(s => s.User.UserId), suspended.Select(n => (string)n.Json["performedBy"]!["userId"]!).Order(StringComparer.Ordinal));
        var back = Assert.Single(notices, n => n.Label == "user_usage_change:active" && (string?)n.Json["before"]!["usageStatus"] == StaffUsage.Disabled);
        StaffDirectoryApi.AssertPerson(w.BStaff, back.Json["requestedBy"], "戻しを申請した人");
        StaffDirectoryApi.AssertPerson(w.AStaff, back.Json["approvedBy"], "戻しを承認した人");
        var unlocked = Only("operator_account_action:unlocked");
        Assert.Equal(("operator", null, TrustedSource, StaffOperator.Reason), (unlocked.ActorKind, unlocked.Json["performedBy"], (string?)unlocked.Json["trustedSource"], unlocked.Reason));
    }

    [Fact]
    public async Task SA52_what_i_did_myself_or_to_others_is_not_told_to_me_and_a_bystander_who_is_not_an_admin_is_told_nothing()
    {
        var w = await ClinicAsync();
        await AllowSelfApprovalSeenAsync(w);
        var nurse = await LoginAgainOkAsync(w.Nurse.User);
        using (var own = await nurse.PostAsync(AuthApi.ChangePassword, new { currentPassword = w.Nurse.User.Password, newPassword = NewOne })) Assert.True(own.IsSuccessStatusCode);
        await ResetOkAsync(w.A, w.Doctor, w.Doctor.User);
        await ChangeRolesAloneAsync(w.A, w.Doctor, Role.Physician, Role.Nurse);
        await SuspendOkAsync(w.A, w.CStaff);
        using (var set = await PutSettingAsync(w.A, SettingKey, NurseNames)) Assert.Equal(HttpStatusCode.OK, set.StatusCode);

        Assert.DoesNotContain(await NoticesAsync(w.A), n => !n.Acknowledged);
        Assert.Equal((0, 0), await StaffDirectoryApi.CountAsync(w.A));
        nurse = await LoginAgainOkAsync(w.Nurse.User with { Password = NewOne });
        Assert.Empty(await NoticesAsync(nurse));
        Assert.Equal((0, null), await StaffDirectoryApi.CountAsync(nurse)); // 承認できない人に、承認待ちの数を返さない
        Assert.Equal(3, (await NoticesAsync(w.B)).Count(n => !n.Acknowledged)); // 対照：ほかの管理者には出ている
    }

    /// <summary>
    /// 記録の上の「自分」が本人とは限らない（乗っ取り、ログインしたまま離れた端末）。申請か承認のどちらかをほかの人が行っていれば、本人に知らせる。
    /// </summary>
    [Theory]
    [InlineData("i-requested-and-another-approved")]
    [InlineData("another-requested-and-i-approved")]
    [InlineData("i-did-both")]
    [Trait("Hazard", "HZ-803")]
    public async Task SA52_a_change_of_my_roles_that_i_took_part_in_is_told_to_me_unless_i_did_both_steps(string what)
    {
        var w = await ClinicAsync();
        var (requester, approver) = what == "i-requested-and-another-approved" ? (w.AStaff, w.BStaff) : (w.BStaff, w.AStaff);
        switch (what)
        {
            case "i-requested-and-another-approved":
                await ApproveOkAsync(w.B, await RequestRolesAsync(w.A, w.AStaff, Role.Admin, Role.Nurse));
                break;
            case "another-requested-and-i-approved":
                await ApproveOkAsync(w.A, await RequestRolesAsync(w.B, w.AStaff, Role.Admin, Role.Nurse));
                break;
            default:
                await AllowSelfApprovalSeenAsync(w);
                await ChangeRolesAloneAsync(w.A, w.AStaff, Role.Admin, Role.Nurse);
                break;
        }

        var a = await LoginAgainOkAsync(w.AStaff.User);
        var mine = (await NoticesAsync(a)).Where(n => !n.Acknowledged).ToList();
        Assert.Equal("admin,nurse", (await RolesOfAsync(w.AStaff)).Roles);
        if (what == "i-did-both") // ほかの管理者には出ることは、下の added-a-role-to-myself
        {
            Assert.Empty(mine);
            Assert.Equal((0, 0), await StaffDirectoryApi.CountAsync(a));
            return;
        }

        var notice = Assert.Single(mine);
        Assert.Equal((Notice.Roles, Notice.Self, "user", StaffApproval.Reason), (notice.Label, notice.Audience, notice.ActorKind, notice.Reason));
        StaffDirectoryApi.AssertPerson(w.AStaff, notice.Json["target"], "対象");
        StaffDirectoryApi.AssertPerson(requester, notice.Json["requestedBy"], "申請した人");
        StaffDirectoryApi.AssertPerson(approver, notice.Json["approvedBy"], "承認した人");
        foreach (var other in new[] { w.B, w.C }) Assert.Empty(await NoticesAsync(other)); // 2人が関わった変更
        Assert.Equal((1, 0), await StaffDirectoryApi.CountAsync(a));
        await StaffDirectoryApi.AckOkAsync(a, notice.Key);
        Assert.Equal((0, 0), await StaffDirectoryApi.CountAsync(a));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SA52_my_own_disabling_that_i_took_part_in_is_told_to_me_after_i_am_back(bool requestedByMe)
    {
        var w = await ClinicAsync();
        if (requestedByMe) await ApproveOkAsync(w.B, await RequestUsageAsync(w.C, w.CStaff, StaffUsage.Disabled));
        else await ApproveOkAsync(w.C, await RequestUsageAsync(w.B, w.CStaff, StaffUsage.Disabled));
        Clock.Advance(TimeSpan.FromMinutes(1));
        await ApproveOkAsync(w.B, await RequestUsageAsync(w.A, w.CStaff, StaffUsage.Active));

        var notices = await NoticesAsync(await LoginAgainOkAsync(w.CStaff.User));

        Assert.Equal(["user_usage_change:active", "user_usage_change:disabled"], Labels(notices, Notice.Self));
        Assert.Equal(2, notices.Count);
        var disabled = Assert.Single(notices, n => n.Label == "user_usage_change:disabled");
        StaffDirectoryApi.AssertPerson(requestedByMe ? w.CStaff : w.BStaff, disabled.Json["requestedBy"], "無効化を申請した人");
        StaffDirectoryApi.AssertPerson(requestedByMe ? w.BStaff : w.CStaff, disabled.Json["approvedBy"], "無効化を承認した人");
        foreach (var other in new[] { w.A, w.B }) Assert.Empty(await NoticesAsync(other)); // 2人が関わった変更
    }

    // ---- ほかの管理者あて ----

    [Theory]
    [InlineData("changed-roles", "staff_role_change")]
    [InlineData("added-a-role-to-myself", "staff_role_change")]
    [InlineData("reactivated-a-doctor", "user_usage_change:active")]
    [InlineData("changed-a-permission-setting", "permission_setting_change")]
    [InlineData("suspended-an-admin", "user_usage_change:suspended")]
    [InlineData("resumed-an-admin", "user_usage_change:active")]
    [InlineData("stopped-self-approval", "approval_policy_change")]
    [Trait("Hazard", "HZ-803")]
    [Trait("Hazard", "HZ-806")]
    public async Task SA52_what_one_admin_did_alone_is_told_to_the_other_admins_with_who_and_whom(string what, string label)
    {
        var w = await ClinicAsync();
        await AllowSelfApprovalSeenAsync(w);
        TestStaff? target = w.Doctor;
        switch (what)
        {
            case "changed-roles":
                await ChangeRolesAloneAsync(w.A, w.Doctor, Role.Physician, Role.Nurse);
                break;
            case "added-a-role-to-myself": // 管理者が1人で、患者の記録を読めるようになる
                target = w.AStaff;
                await ChangeRolesAloneAsync(w.A, w.AStaff, Role.Admin, Role.Nurse);
                break;
            case "stopped-self-approval":
                target = null;
                using (var stopped = await StaffApproval.PutPolicyAsync(w.A, false, (await StaffApproval.PolicyAsync(Root, w.Tenant.Id)).Revision)) Assert.Equal(HttpStatusCode.OK, stopped.StatusCode);
                break;
            case "reactivated-a-doctor":
                await StaffUsage.DisableByOperatorInDbAsync(Root, w.Doctor.StaffId);
                foreach (var admin in new[] { w.A, w.B, w.C }) await ConfirmAllAsync(admin); // 準備の無効化
                await StaffUsage.ChangeOkAsync(Root, w.A, w.Doctor.StaffId, StaffUsage.Active, "復職のため（試験）");
                break;
            case "changed-a-permission-setting":
                target = null;
                using (var set = await PutSettingAsync(w.A, SettingKey, NurseNames)) Assert.Equal(HttpStatusCode.OK, set.StatusCode);
                break;
            default:
                target = w.CStaff;
                await SuspendOkAsync(w.A, target);
                if (what == "suspended-an-admin") break;
                await ConfirmAllAsync(w.B);
                await ResumeOkAsync(w.A, target);
                break;
        }

        var viewers = new List<Browser> { w.B };
        if (target != w.CStaff) viewers.Add(w.C); // 対象になった人には、本人あてで出る
        foreach (var viewer in viewers)
        {
            var notice = Assert.Single(await NoticesAsync(viewer), n => !n.Acknowledged && n.Audience == Notice.Admins);
            Assert.Equal((label, "user"), (notice.Label, notice.ActorKind));
            StaffDirectoryApi.AssertPerson(w.AStaff, notice.Json["performedBy"], "行った人");
            StaffDirectoryApi.AssertPerson(target, notice.Json["target"], "対象");
            switch (what)
            {
                case "changed-a-permission-setting":
                    Assert.Equal(SettingKey, (string?)notice.Json["settingKey"]);
                    Assert.Equal(NurseNames, StaffDirectoryApi.Names(notice.Json["after"]!["settingValue"]));
                    break;
                case "added-a-role-to-myself":
                    Assert.Equal(("admin", "admin,nurse"), (string.Join(',', StaffDirectoryApi.Names(notice.Json["before"]!["roles"])), string.Join(',', StaffDirectoryApi.Names(notice.Json["after"]!["roles"]))));
                    break;
                case "stopped-self-approval":
                    Assert.Equal((true, false), ((bool)notice.Json["before"]!["selfApproval"]!, (bool)notice.Json["after"]!["selfApproval"]!));
                    break;
            }
        }

        Assert.DoesNotContain(await NoticesAsync(w.A), n => n.Label == label && !n.Acknowledged); // 行った本人には、どちらの宛先でも出ない
        if (what == "resumed-an-admin") Assert.Equal(["user_usage_change:active", "user_usage_change:suspended"], Labels(await NoticesAsync(await LoginAgainOkAsync(w.CStaff.User)), Notice.Self)); // 同じ行が、管理者あてと重ならない
    }

    [Fact]
    public async Task SA52_changes_seen_by_two_admins_and_the_suspension_of_a_non_admin_are_not_told_to_the_other_admins()
    {
        var w = await ClinicAsync();
        await ApproveOkAsync(w.B, await RequestRolesAsync(w.A, w.Nurse, Role.Nurse, Role.Clerk));
        await SuspendOkAsync(w.A, w.Doctor);
        await ResumeOkAsync(w.A, w.Doctor);
        await ResetOkAsync(w.A, w.Doctor, w.Doctor.User);

        await ChangePermissionSettingAsync(w.A, w.B, SettingKey, NurseNames); // 権限の設定も、2人で変えたものは知らせない（実装F）

        foreach (var admin in new[] { w.A, w.B, w.C }) Assert.Empty(await NoticesAsync(admin));

        await AllowSelfApprovalSeenAsync(w);
        using (var set = await PutSettingAsync(w.A, SettingKey, NurseAndClerk, expectedRevision: 1)) Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        Assert.Equal(Notice.Permission, Assert.Single(await NoticesAsync(w.C), n => !n.Acknowledged).Kind); // 対照：同じ設定でも、1人で行った変更は出る
    }

    [Fact]
    [Trait("Hazard", "HZ-803")]
    public async Task SA52_allowing_self_approval_with_the_approval_of_another_admin_is_told_only_to_the_admins_who_took_no_part()
    {
        // 許した後は1人で通る変更が増えるので、2人が関わっていても、3人目の管理者に知らせる（2人が関わった変更のうち、これだけ）
        var w = await ClinicAsync();
        await ApproveOkAsync(w.B, await RequestSelfApprovalAsync(w.Tenant, w.A));

        var notice = Assert.Single(await NoticesAsync(w.C));

        Assert.Equal((Notice.Policy, Notice.Admins, "user"), (notice.Label, notice.Audience, notice.ActorKind));
        StaffDirectoryApi.AssertPerson(w.AStaff, notice.Json["requestedBy"], "申請した人");
        StaffDirectoryApi.AssertPerson(w.BStaff, notice.Json["approvedBy"], "承認した人");
        Assert.True(notice.Json["target"] is null, "医療機関の決まりの変更に、対象の人が付いている");
        Assert.Equal((false, true), ((bool)notice.Json["before"]!["selfApproval"]!, (bool)notice.Json["after"]!["selfApproval"]!));
        Assert.Equal((1, 0), await StaffDirectoryApi.CountAsync(w.C));
        foreach (var took in new[] { w.A, w.B })
        {
            Assert.Empty(await NoticesAsync(took));
            Assert.Equal((0, 0), await StaffDirectoryApi.CountAsync(took));
            using var response = await StaffDirectoryApi.AckAsync(took, notice.Key);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        Assert.Equal(0, await NoticeAcksAsync(w.Tenant));
        await StaffDirectoryApi.AckOkAsync(w.C, notice.Key); // 対照
        Assert.Equal(1, await NoticeAcksAsync(w.Tenant));
    }

    [Fact]
    [Trait("Hazard", "HZ-803")]
    public async Task SA52_an_admin_disabled_by_the_only_admin_alone_is_told_to_an_admin_who_joins_later_and_not_to_the_one_who_did_it()
    {
        // 1人で管理者を無効にできるのは、ほかに「数える管理者」がいないとき＝相手が未発行の管理者のときだけ（4.4）。その時は、読む人がいない
        var (tenant, a, aStaff) = await OneAdminAsync();
        await AllowSelfApprovalAsync(tenant);
        var newcomer = (await RegisterOkAsync(tenant, a, NewUser, NewName, Role.Admin)).Staff;
        Assert.Equal("admin", (await RolesOfAsync(newcomer)).Roles);
        await StaffUsage.ChangeOkAsync(Root, a, newcomer.StaffId, StaffUsage.Disabled, "登録の誤りのため（試験）");
        Assert.Equal("self", (await ChangesAsync(newcomer))[^1].ApprovalKind);
        Clock.Advance(TimeSpan.FromMinutes(1));

        var (later, _) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);

        var notice = Assert.Single(await NoticesAsync(later), n => n.Kind == Notice.Usage);
        Assert.Equal(("user_usage_change:disabled", Notice.Admins, "user", "登録の誤りのため（試験）"), (notice.Label, notice.Audience, notice.ActorKind, notice.Reason));
        StaffDirectoryApi.AssertPerson(aStaff, notice.Json["performedBy"], "行った人");
        StaffDirectoryApi.AssertPerson(newcomer, notice.Json["target"], "対象");
        a = await LoginAgainOkAsync(aStaff.User);
        Assert.DoesNotContain(await NoticesAsync(a), n => n.Kind == Notice.Usage);
        using var response = await StaffDirectoryApi.AckAsync(a, notice.Key);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    [Trait("Hazard", "HZ-803")]
    public async Task SA52_whether_an_admin_was_suspended_is_decided_by_the_roles_at_that_time()
    {
        // 今の職種で決めると、止めた後に管理者を外すだけで、1人で管理者を止めたという知らせが消える
        var w = await ClinicAsync();
        await SuspendOkAsync(w.A, w.CStaff);
        await SuspendOkAsync(w.A, w.Nurse);
        await ResumeOkAsync(w.A, w.Nurse);
        var key = Assert.Single(await NoticesAsync(w.B)).Key;
        Clock.Advance(TimeSpan.FromMinutes(1));

        await ApproveOkAsync(w.B, await RequestRolesAsync(w.A, w.CStaff, Role.Nurse));
        await ApproveOkAsync(w.B, await RequestRolesAsync(w.A, w.Nurse, Role.Nurse, Role.Admin));

        Assert.Equal([key], (await NoticesAsync(w.B)).Select(n => n.Key));
    }

    // ---- 運用者のコマンド ----

    [Theory]
    [InlineData(StaffOperator.Unlock, "operator_account_action:unlocked")]
    [InlineData(StaffOperator.Disable, "user_usage_change:disabled")]
    [InlineData(StaffOperator.Reactivate, "user_usage_change:active")]
    [Trait("Hazard", "HZ-803")]
    public async Task SA52_every_command_of_the_operator_is_told_to_all_admins_as_the_operators_doing(string command, string label)
    {
        var w = await ClinicAsync();
        if (command == StaffOperator.Reactivate) await DisableOkAsync(w.A, w.Doctor);

        if (command == StaffOperator.Unlock) await UnlockByOperatorAsync(w.Doctor);
        else await StaffOperator.ConfirmedOkAsync(Root, command, w.Doctor);

        foreach (var admin in new[] { w.A, w.B, w.C })
        {
            var notice = Assert.Single(await NoticesAsync(admin), n => n.ActorKind == "operator");
            Assert.Equal((label, Notice.Admins, StaffOperator.Reason), (notice.Label, notice.Audience, notice.Reason));
            Assert.True(notice.Json["performedBy"] is null, "運用者の操作に、職員の名前が付いている");
            StaffDirectoryApi.AssertPerson(w.Doctor, notice.Json["target"], "対象");
        }
    }

    [Fact]
    [Trait("Hazard", "HZ-803")]
    public async Task SA52_allowing_self_approval_by_the_operator_is_told_to_the_admin_left_and_to_one_who_joins_later()
    {
        var (tenant, a, _) = await OneAdminAsync();
        var (exit, output) = await StaffOperator.RunAsync(Root, tenant.Code + "\n", StaffOperator.AllowSelfApproval, tenant.Code, "--reason", StaffOperator.Reason);
        Assert.True(exit == 0, $"{StaffOperator.AllowSelfApproval} が {exit} で終わった：{output}");
        var (later, _) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);

        foreach (var admin in new[] { a, later })
        {
            var notice = Assert.Single(await NoticesAsync(admin));
            Assert.Equal((Notice.Policy, Notice.Admins, "operator", StaffOperator.Reason), (notice.Kind, notice.Audience, notice.ActorKind, notice.Reason));
            Assert.Equal((false, true), ((bool)notice.Json["before"]!["selfApproval"]!, (bool)notice.Json["after"]!["selfApproval"]!));
        }
    }

    [Fact]
    [Trait("Hazard", "HZ-803")]
    public async Task SA52_a_recovery_by_the_operator_is_one_item_for_the_person_and_for_the_admins_and_never_the_key()
    {
        var w = await ClinicAsync();

        var (user, output) = await StaffOperator.RecoverOkAsync(Root, w.AStaff, w.BStaff);

        var a = await LoginAfterResetAsync(user);
        var own = Assert.Single(await NoticesAsync(a), n => n.Audience == Notice.Self); // 復旧に伴う資格情報の行を、別の項目にしない
        Assert.Equal(("operator_account_action:recovered", "operator"), (own.Label, own.ActorKind));
        Assert.Equal(["user_usage_change:suspended"], Labels(await NoticesAsync(a), Notice.Admins)); // 一緒に止めた管理者
        Assert.Equal(["operator_account_action:recovered", "user_usage_change:suspended"], Labels(await NoticesAsync(w.C), Notice.Admins));
        Assert.Empty(Labels(await NoticesAsync(w.C), Notice.Self));
        foreach (var admin in new[] { a, w.C })
        {
            var text = await StaffDirectoryApi.TextAsync(admin, StaffDirectoryApi.Notices);
            Assert.DoesNotContain(StaffOperator.KeyOf(output), text, StringComparison.Ordinal);
            Assert.DoesNotContain(StaffOperator.Temporary, text, StringComparison.Ordinal);
        }
    }

    // ---- 確かめた記録 ----

    [Fact]
    public async Task SA52_confirming_is_kept_for_each_item_and_person_and_sending_it_again_adds_nothing()
    {
        var w = await ClinicAsync();
        await SuspendOkAsync(w.A, w.CStaff);
        await ResumeOkAsync(w.A, w.CStaff);
        var before = await NoticesAsync(w.B);
        Assert.Equal(2, before.Count);

        await StaffDirectoryApi.AckOkAsync(w.B, before[0].Key);
        await StaffDirectoryApi.AckOkAsync(w.B, before[0].Key);
        await StaffDirectoryApi.AckOkAsync(w.B, before[0].Key, before[0].Key);

        Assert.Equal((1, before.Count - 1), (await NoticeAcksAsync(w.Tenant), (await StaffDirectoryApi.CountAsync(w.B)).Unacknowledged));
        var after = await NoticesAsync(w.B);
        Assert.Equal([before[0].Key], after.Where(n => n.Acknowledged).Select(n => n.Key)); // もう1つは残り、確かめたものも消えない
        Assert.Equal(before.Select(n => n.Key).ToHashSet(), after.Select(n => n.Key).ToHashSet());

        var c = await LoginAgainOkAsync(w.CStaff.User); // 同じ行が本人あてに出ている人には、確かめていないまま
        var mine = await NoticesAsync(c);
        Assert.Equal(before.Select(n => n.Key).ToHashSet(), mine.Select(n => n.Key).ToHashSet());
        Assert.All(mine, n => Assert.Equal((Notice.Self, false), (n.Audience, n.Acknowledged)));
        await StaffDirectoryApi.AckOkAsync(c, [.. mine.Select(n => n.Key)]);
        Assert.Equal((3, 0), (await NoticeAcksAsync(w.Tenant), (await StaffDirectoryApi.CountAsync(c)).Unacknowledged));
        Assert.Equal(1, (await StaffDirectoryApi.CountAsync(w.B)).Unacknowledged);
    }

    [Fact]
    public async Task SA52_confirming_the_same_item_at_the_same_time_from_two_tabs_leaves_one_record()
    {
        var w = await ClinicAsync();
        await SuspendOkAsync(w.A, w.CStaff);
        var key = Assert.Single(await NoticesAsync(w.B)).Key;

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => StaffDirectoryApi.AckAsync(w.B.OpenTab(), key)));

        foreach (var response in responses)
        {
            using (response) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Equal(1, await NoticeAcksAsync(w.Tenant));
    }

    [Theory]
    [InlineData("addressed-to-another-person")]
    [InlineData("two-admins-saw-it")]
    [InlineData("done-by-myself")]
    [InlineData("the-same-number-of-another-kind")]
    [InlineData("does-not-exist")]
    [InlineData("a-kind-that-does-not-exist")]
    [Trait("Req", "SA-9")]
    public async Task SA52_an_item_that_is_not_addressed_to_me_is_404_and_nothing_of_the_same_sending_is_kept(string what)
    {
        var w = await ClinicAsync();
        await SuspendOkAsync(w.A, w.CStaff);
        await ResetOkAsync(w.B, w.Doctor, w.Doctor.User);
        await ApproveOkAsync(w.B, await RequestRolesAsync(w.A, w.Nurse, Role.Nurse, Role.Clerk));
        var good = Assert.Single(await NoticesAsync(w.B)).Key; // Cの停止
        async Task<string> IdAsync(string sql, TestStaff of) => (string)(await StaffUsage.ScalarAsync(Root, sql, ("s", of.StaffId)))!;
        const string LastRoleChange = "SELECT id::text FROM access.staff_role_change WHERE staff_id = @s ORDER BY id DESC LIMIT 1";
        const string Reset = "SELECT r.id::text FROM access.password_reset r JOIN access.staff s ON s.tenant_id = r.tenant_id AND s.user_id = r.user_id WHERE s.id = @s";
        var (sender, bad) = what switch
        {
            "addressed-to-another-person" => (w.B, (Notice.Reset, await IdAsync(Reset, w.Doctor))),
            "two-admins-saw-it" => (w.B, (Notice.Roles, await IdAsync(LastRoleChange, w.Nurse))),
            "done-by-myself" => (w.A, good),
            "the-same-number-of-another-kind" => (w.B, (Notice.Operator, good.Id)),
            "does-not-exist" => (w.B, (Notice.Usage, Missing.ToString())),
            _ => (w.B, ("patient_record", good.Id)),
        };
        (string, string)[] items = sender == w.B ? [good, bad] : [bad];

        using var response = await StaffDirectoryApi.AckAsync(sender, items);

        Assert.True(response.StatusCode == HttpStatusCode.NotFound || (what.StartsWith("a-kind", StringComparison.Ordinal) && response.StatusCode == HttpStatusCode.BadRequest), $"{what} が {(int)response.StatusCode}");
        Assert.Equal(0, await NoticeAcksAsync(w.Tenant));
        await StaffDirectoryApi.AckOkAsync(w.B, good); // 対照
        Assert.Equal(1, await NoticeAcksAsync(w.Tenant));
    }

    [Fact]
    [Trait("Req", "SA-9")]
    [Trait("Req", "REQ-703-3")]
    public async Task SA9_the_notices_of_another_clinic_never_appear_and_confirming_one_is_the_same_as_one_that_does_not_exist()
    {
        var w = await ClinicAsync();
        var theirs = await ClinicAsync("kakuu-85", "架空八五医院");
        await SuspendOkAsync(theirs.A, theirs.CStaff);
        var other = Assert.Single(await NoticesAsync(theirs.B));

        Assert.Empty(await NoticesAsync(w.B)); // 利用者IDはどちらも同じ
        Assert.Equal((0, 0), await StaffDirectoryApi.CountAsync(w.B));
        using var foreign = await StaffDirectoryApi.AckAsync(w.B, other.Key);
        using var missing = await StaffDirectoryApi.AckAsync(w.B, (other.Kind, Missing.ToString()));
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (foreign.StatusCode, missing.StatusCode));
        ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await foreign.Content.ReadAsStringAsync(Ct), await missing.Content.ReadAsStringAsync(Ct));
        Assert.Equal((0, 0), (await NoticeAcksAsync(w.Tenant), await NoticeAcksAsync(theirs.Tenant)));
    }

    [Fact]
    [Trait("Req", "SA-9")]
    public async Task SA52_a_malformed_forged_anonymous_or_locked_sending_is_refused_and_keeps_nothing()
    {
        var w = await ClinicAsync();
        await SuspendOkAsync(w.A, w.CStaff);
        var key = Assert.Single(await NoticesAsync(w.B)).Key;
        var good = new { items = new[] { new { kind = key.Kind, id = key.Id } } };
        object[] malformed =
        [
            new { }, new { items = "all" }, new { items = new[] { new { kind = key.Kind } } }, new { items = new[] { new { id = key.Id } } },
            new { items = new[] { new { kind = key.Kind, id = "' OR 1=1 --" } } }, new { items = new[] { new { kind = key.Kind, id = "" } } },
            new { items = Enumerable.Repeat(new { kind = key.Kind, id = key.Id }, 100_000).ToArray() },
        ];
        foreach (var body in malformed)
        {
            using var response = await w.B.PostAsync(StaffDirectoryApi.Ack, body);
            Assert.True((int)response.StatusCode is >= 400 and < 500, $"形の誤った本文が {(int)response.StatusCode}");
        }

        using (var forged = await w.B.SendAsync(HttpMethod.Post, StaffDirectoryApi.Ack, good, withAntiforgery: false)) Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        (await w.B.PostAsync(AuthApi.Lock)).Dispose();
        foreach (var path in new[] { StaffDirectoryApi.Notices, StaffDirectoryApi.Count })
        {
            using (var anonymous = await NewBrowser().GetAsync(path)) Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            using var locked = await w.B.GetAsync(path);
            StaffUsage.AssertRefused(locked, "ロック中の " + path);
        }

        using (var locked = await w.B.PostAsync(StaffDirectoryApi.Ack, good)) StaffUsage.AssertRefused(locked, "ロック中の確かめ");
        using (var anonymous = await NewBrowser().PostAsync(StaffDirectoryApi.Ack, good)) StaffUsage.AssertRefused(anonymous, "ログインしていない確かめ");
        Assert.Equal(0, await NoticeAcksAsync(w.Tenant));
        await StaffDirectoryApi.AckOkAsync(await LoginAgainOkAsync(w.BStaff.User), key); // 対照
    }

    [Fact]
    [Trait("Req", "SA-9")]
    public async Task SA52_a_person_who_is_no_longer_an_admin_is_not_told_what_admins_are_told_and_cannot_confirm_it()
    {
        var w = await ClinicAsync();
        await AllowSelfApprovalSeenAsync(w); // 権限の設定を1人で変えられるのは、兼務の医療機関だけ（実装F）
        using (var set = await PutSettingAsync(w.A, SettingKey, NurseNames)) Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        var key = Assert.Single(await NoticesAsync(w.C), n => !n.Acknowledged).Key;
        using (var stopped = await StaffApproval.PutPolicyAsync(w.A, false, (await StaffApproval.PolicyAsync(Root, w.Tenant.Id)).Revision)) Assert.Equal(HttpStatusCode.OK, stopped.StatusCode); // この後の申請が、承認を待つように戻す
        await RequestRolesAsync(w.A, w.Nurse, Role.Clerk);
        await ApproveOkAsync(w.B, await RequestRolesAsync(w.A, w.CStaff, Role.Nurse));
        var c = await LoginAgainOkAsync(w.CStaff.User);

        var notices = await NoticesAsync(c);

        Assert.Equal([Notice.Roles], notices.Select(n => n.Kind)); // 自分の職種の変更だけ
        Assert.Equal(Notice.Self, notices[0].Audience);
        Assert.Equal((1, null), await StaffDirectoryApi.CountAsync(c));
        using var response = await StaffDirectoryApi.AckAsync(c, key);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(1, (await StaffDirectoryApi.CountAsync(w.B)).PendingApprovals);
    }

    // ---- 期間と件数 ----

    [Fact]
    public async Task SA52_the_notices_stay_for_ninety_days_whether_confirmed_or_not()
    {
        var w = await ClinicAsync();
        await SuspendOkAsync(w.A, w.CStaff);
        await ResumeOkAsync(w.A, w.CStaff);
        await StaffDirectoryApi.AckOkAsync(w.B, (await NoticesAsync(w.B))[0].Key);

        Clock.Advance(TimeSpan.FromDays(89));
        var b = await LoginAgainOkAsync(w.BStaff.User);
        Assert.Equal([false, true], (await NoticesAsync(b)).Select(n => n.Acknowledged).Order());
        Assert.Equal(1, (await StaffDirectoryApi.CountAsync(b)).Unacknowledged);

        Clock.Advance(TimeSpan.FromDays(2));
        b = await LoginAgainOkAsync(w.BStaff.User);
        Assert.Empty(await NoticesAsync(b));
        Assert.Equal(0, (await StaffDirectoryApi.CountAsync(b)).Unacknowledged);
    }

    [Fact]
    public async Task SA52_the_count_is_the_number_of_unconfirmed_items_and_of_all_pending_requests_including_mine()
    {
        var w = await ClinicAsync();
        await SuspendOkAsync(w.A, w.CStaff);
        await ResumeOkAsync(w.A, w.CStaff);
        await ResetOkAsync(w.A, w.BStaff, w.BStaff.User);
        await EnrolOkAsync(w.A, w.Doctor, w.Doctor.User);
        var c = await LoginAgainOkAsync(w.CStaff.User); // 申請は、停止と解除の後のセッションで出す
        await RequestRolesAsync(c, w.Nurse, Role.Clerk);
        await RequestRolesAsync(c, w.Doctor, Role.Nurse);
        using (var withdrawn = await StaffApproval.WithdrawAsync(c, await RequestUsageAsync(c, w.AStaff, StaffUsage.Disabled))) Assert.Equal(HttpStatusCode.OK, withdrawn.StatusCode);

        foreach (var admin in new[] { w.A, c })
        {
            var expected = ((await NoticesAsync(admin)).Count(n => !n.Acknowledged), (int?)(await StaffApproval.ListAsync(admin, StaffApproval.Pending)).Count);
            Assert.Equal(expected, await StaffDirectoryApi.CountAsync(admin));
            Assert.Equal(2, expected.Item2);
        }

        Assert.Equal((0, 2), ((await StaffDirectoryApi.CountAsync(w.A)).Unacknowledged, (await StaffDirectoryApi.CountAsync(c)).Unacknowledged)); // Cは本人あての停止と解除
        Clock.Advance(StaffApproval.Lifetime); // 期限が切れた申請は、承認待ちに数えない
        Assert.Equal(0, (await StaffDirectoryApi.CountAsync(await LoginAgainOkAsync(w.CStaff.User))).PendingApprovals);
    }

    [Fact]
    public async Task SA52_reading_only_the_count_does_not_keep_an_unattended_screen_open_but_reading_the_contents_does()
    {
        var w = await ClinicAsync();
        var (counting, reading) = (await LoginAgainOkAsync(w.Nurse.User), await LoginAgainOkAsync(w.Doctor.User));
        for (var i = 0; i < 9; i++) // 60秒ごとの自動の読み直し
        {
            Clock.Advance(TimeSpan.FromMinutes(1));
            await StaffDirectoryApi.CountAsync(counting);
            await NoticesAsync(reading);
        }

        Clock.Advance(TimeSpan.FromSeconds(90)); // 件数だけの画面は無操作が10分を過ぎた。中身を読んだ画面は90秒

        using (var locked = await counting.GetAsync(StaffDirectoryApi.Count)) StaffUsage.AssertRefused(locked, "無操作の時間を過ぎた、件数の口");
        await NoticesAsync(reading);
    }

    // ---- DB の守り ----

    [Fact]
    public async Task SA52_a_confirmation_cannot_be_changed_or_removed_and_is_invisible_from_another_clinic()
    {
        var w = await ClinicAsync();
        var other = await CreateTenantAsync("kakuu-85", "架空八五医院");
        await SuspendOkAsync(w.A, w.CStaff);
        await StaffDirectoryApi.AckOkAsync(w.B, Assert.Single(await NoticesAsync(w.B)).Key);
        var db = new IsolationDb(Root);

        foreach (var sql in new[] { "UPDATE access.user_notice_ack SET item_kind = item_kind", "DELETE FROM access.user_notice_ack" })
        {
            await using var connection = await db.OpenAppAsync();
            await using var transaction = await IsolationDb.BeginForAsync(connection, w.Tenant.Id.ToString());
            var refused = await Assert.ThrowsAsync<PostgresException>(() => IsolationDb.ScalarAsync(connection, sql, transaction));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }

        foreach (var (tenant, expected) in new[] { (w.Tenant.Id, 1L), (other.Id, 0L) })
        {
            await using var connection = await db.OpenAppAsync();
            await using var transaction = await IsolationDb.BeginForAsync(connection, tenant.ToString());
            Assert.Equal(expected, await IsolationDb.ScalarAsync(connection, "SELECT count(*) FROM access.user_notice_ack", transaction));
        }

        Assert.Equal(1, await NoticeAcksAsync(w.Tenant));
    }
}
