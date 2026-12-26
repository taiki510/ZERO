using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 利用状態の移り変わり、二重送信、入力の誤り、権限、途中で失敗したとき（#84 の実装A。SA-5・SA-9・SA-18、SA-13 の前半と SA-6 のうち実装Aの分。
/// docs/specs/staff-administration.md 4.1・6.2〜6.4・13）。実装前の受入テスト。
/// </summary>
[Trait("Issue", "84")]
public sealed class Issue84UsageTransitionTests : Issue84UsageTestBase
{
    private static readonly string[] AllStatuses = [StaffUsage.Active, StaffUsage.Suspended, StaffUsage.Disabled];

    // ---- SA-5・SA-18：移り変わり ----

    [Fact]
    [Trait("Req", "SA-5")]
    [Trait("Req", "SA-18")]
    public async Task SA5_SA18_the_only_admin_suspends_a_physician_and_resumes_at_once_so_the_physician_logs_in_with_the_same_credentials()
    {
        // 診療中の医師を誤って止めたとき。別の管理者はいない。
        var (tenant, admin, _) = await OneAdminAsync();
        var (old, physician) = await LoggedInAsync(tenant, "test-user-11", Role.Physician);
        var before = await StateAsync(physician);
        Assert.Equal(new UsageState(StaffUsage.Active, 0, before.CredentialRevision), before); // 作ったばかりの人は有効・版0

        await SuspendOkAsync(admin, physician);
        Assert.Equal(HttpStatusCode.Unauthorized, (await TryLoginAsync(physician.User)).Status);
        await ResumeOkAsync(admin, physician);

        await LoginAgainOkAsync(physician.User); // 再設定も再登録もせずに戻れる
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(old)); // 停止の前の Cookie は生き返らない
        Assert.Equal(new UsageState(StaffUsage.Active, 2, before.CredentialRevision), await StateAsync(physician));
    }

    [Fact]
    [Trait("Req", "SA-5")]
    public async Task SA5_another_admin_is_suspended_and_resumed_by_one_admin()
    {
        var (tenant, admin, _) = await OneAdminAsync();
        var (otherBrowser, other) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);

        await SuspendOkAsync(admin, other);
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(otherBrowser));
        await ResumeOkAsync(admin, other);
        await LoginAgainOkAsync(other.User);
    }

    [Fact]
    [Trait("Req", "SA-5")]
    public async Task SA5_each_change_leaves_one_history_row_and_one_audit_row_pointing_at_it()
    {
        var (tenant, admin, adminStaff) = await OneAdminAsync();
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        await StaffUsage.ChangeOkAsync(Root, admin, nurse.StaffId, StaffUsage.Suspended, "端末の紛失（試験）");
        await StaffUsage.ChangeOkAsync(Root, admin, nurse.StaffId, StaffUsage.Active, "見つかった（試験）");
        await StaffUsage.ChangeOkAsync(Root, admin, nurse.StaffId, StaffUsage.Suspended, "退職の当日（試験）");
        await StaffUsage.ChangeOkAsync(Root, admin, nurse.StaffId, StaffUsage.Disabled, "退職（試験）");

        var changes = await ChangesAsync(nurse);
        var who = adminStaff.User.UserId;
        Assert.Equal(
            [
                (1, StaffUsage.Active, StaffUsage.Suspended, "user", who, "not_required", "端末の紛失（試験）"),
                (2, StaffUsage.Suspended, StaffUsage.Active, "user", who, "not_required", "見つかった（試験）"),
                (3, StaffUsage.Active, StaffUsage.Suspended, "user", who, "not_required", "退職の当日（試験）"),
                (4, StaffUsage.Suspended, StaffUsage.Disabled, "user", who, "not_required", "退職（試験）"),
            ],
            changes.Select(c => (c.Revision, c.Before, c.After, c.ActorKind, c.ChangedBy!, c.ApprovalKind, c.Reason)));
        Assert.All(changes, c => Assert.True(c.ChangeRequestId is null && c.ApprovedBy is null));

        // 監査ログ：操作した個人と、対象の変更の行（13節）。理由は監査ログに入れない
        var actor = await StaffUsage.UserIdAsync(Root, adminStaff.StaffId);
        string[] actions = ["staff.suspended", "staff.resumed", "staff.suspended", "staff.disabled"];
        for (var i = 0; i < changes.Count; i++) Assert.Equal(1, await AuditRowsAsync(tenant, actions[i], actor, changes[i].Id));
        Assert.Equal(0L, await StaffUsage.ScalarAsync(Root, "SELECT count(*) FROM audit.audit_entry e WHERE tenant_id = @t AND to_jsonb(e)::text LIKE '%退職%'", ("t", tenant.Id)));

        // 履歴の口（管理者が読む）
        using var history = await admin.GetAsync(StaffUsage.HistoryPath(nurse.StaffId));
        var text = await history.Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        Assert.All(changes, c => Assert.Contains(c.Reason, text, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(Role.Physician)]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Clerk)]
    [Trait("Req", "SA-18")]
    public async Task SA18_disabling_an_active_member_without_the_admin_role_is_409_suspend_first_and_changes_nothing(Role role)
    {
        var (tenant, admin, _) = await OneAdminAsync();
        await LoggedInAsync(tenant, "test-admin-02", Role.Admin); // 別の管理者がいても同じ
        var (browser, staff) = await LoggedInAsync(tenant, "test-user-11", role);
        var before = await StateAsync(staff);

        using var response = await StaffUsage.SendAsync(admin, staff.StaffId, StaffUsage.Disabled, before.Revision);

        await StaffUsage.AssertProblemAsync(response, HttpStatusCode.Conflict, SuspendFirst);
        Assert.Equal(before, await StateAsync(staff));
        Assert.Empty(await ChangesAsync(staff));
        Assert.Equal(1, await StaffUsage.LiveSessionsAsync(Root, staff.StaffId));
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(browser)); // 診療を続けられる
    }

    [Fact]
    [Trait("Status", "Pending")] // 実装Bで、無効からの戻しが 4xx から「承認待ちの 202」に変わる
    [Trait("Req", "SA-5")]
    public async Task SA5_a_disabled_member_is_neither_resumed_nor_suspended_and_the_same_status_is_not_recorded_again()
    {
        // 無効からの戻しは、別の管理者の承認まで効かない（実装B。承認した後は SA10_returning_a_disabled_person_…）。無効→停止・同じ状態は作らない（4.1）。
        var (tenant, admin, _) = await OneAdminAsync();
        await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        var disabled = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        await DisableOkAsync(admin, disabled);
        var active = await CreateStaffAsync(tenant, "test-nurse-02", "架空 看護二", Role.Nurse);
        var suspended = await CreateStaffAsync(tenant, "test-nurse-03", "架空 看護三", Role.Nurse);
        await SuspendOkAsync(admin, suspended);

        foreach (var (staff, status) in new[] { (disabled, StaffUsage.Active), (disabled, StaffUsage.Suspended) })
        {
            var before = await StateAsync(staff);
            using var response = await StaffUsage.SendAsync(admin, staff.StaffId, status, before.Revision);
            if (status == StaffUsage.Active) Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            else await StaffUsage.AssertProblemAsync(response, HttpStatusCode.Conflict, UserDisabled);
            Assert.Equal(before, await StateAsync(staff));
            Assert.Equal(before.Revision, (await ChangesAsync(staff)).Count);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await TryLoginAsync(disabled.User)).Status);

        foreach (var (staff, status) in new[] { (active, StaffUsage.Active), (suspended, StaffUsage.Suspended), (disabled, StaffUsage.Disabled) })
        {
            var before = await StateAsync(staff);
            using var response = await StaffUsage.SendAsync(admin, staff.StaffId, status, before.Revision);
            Assert.True((int)response.StatusCode is 200 or (>= 400 and < 500), $"同じ状態 {status} が {(int)response.StatusCode}"); // 200 か断りかは設計メモにない
            Assert.Equal(before, await StateAsync(staff));
            Assert.Equal(before.Revision, (await ChangesAsync(staff)).Count);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Status", "Pending")] // 実装Bで、409 needs-another-admin から「承認待ちの 202」に変わる
    [Trait("Req", "SA-6")]
    [Trait("Req", "SA-13")]
    public async Task SA6_SA13_an_admin_cannot_be_disabled_by_one_admin_and_the_request_waits_for_another(bool suspendedFirst)
    {
        // 管理者の無効化は、停止していても1人ではできない。申請として残り、申請した本人は承認できない（別の管理者が承認した後は SA10_SA12_disabling_an_admin_…）。
        var (tenant, admin, adminStaff) = await OneAdminAsync();
        var (otherBrowser, other) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        if (suspendedFirst) await SuspendOkAsync(admin, other);
        var before = await StateAsync(other);
        var denied = await DeniedCountAsync(tenant, "staff.approve", adminStaff);

        using var response = await StaffUsage.SendAsync(admin, other.StaffId, StaffUsage.Disabled, before.Revision);

        var id = await StaffApproval.AcceptedIdAsync(response);
        Assert.Equal(before, await StateAsync(other));
        using (var own = await StaffApproval.ApproveAsync(admin, id)) await StaffUsage.AssertProblemAsync(own, HttpStatusCode.Conflict, NeedsAnotherAdmin);
        Assert.Equal(before, await StateAsync(other));
        Assert.Equal(denied + 1, await DeniedCountAsync(tenant, "staff.approve", adminStaff));
        Assert.Equal(suspendedFirst ? HttpStatusCode.Unauthorized : HttpStatusCode.OK, await SessionStatusAsync(otherBrowser));
    }

    [Fact]
    [Trait("Status", "Pending")] // 実装Bで、自分の無効化が 4xx から「承認待ちの 202」に変わる
    [Trait("Req", "SA-5")]
    public async Task SA5_an_admin_cannot_suspend_or_disable_themselves()
    {
        var (tenant, admin, self) = await OneAdminAsync();
        await LoggedInAsync(tenant, "test-admin-02", Role.Admin); // ほかに使える管理者がいても、自分は止められない
        var before = await StateAsync(self);

        using (var suspend = await StaffUsage.SendAsync(admin, self.StaffId, StaffUsage.Suspended, before.Revision))
            await StaffUsage.AssertProblemAsync(suspend, HttpStatusCode.Conflict, SelfTarget);
        using (var disable = await StaffUsage.SendAsync(admin, self.StaffId, StaffUsage.Disabled, before.Revision)) // 自分の無効化は、別の管理者の承認まで効かない
            Assert.Equal(HttpStatusCode.Accepted, disable.StatusCode);

        Assert.Equal(before, await StateAsync(self));
        Assert.Empty(await ChangesAsync(self));
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(admin));
    }

    // ---- SA-5：版番号と送り直し ----

    [Fact]
    [Trait("Req", "SA-5")]
    public async Task SA5_an_old_revision_is_409_with_the_current_values_and_a_resent_suspension_does_not_work_after_the_resumption()
    {
        var (tenant, admin, _) = await OneAdminAsync();
        var (_, physician) = await LoggedInAsync(tenant, "test-user-11", Role.Physician);
        await SuspendOkAsync(admin, physician); // 版0 → 1
        await ResumeOkAsync(admin, physician); // 版1 → 2
        var browser = await LoginAgainOkAsync(physician.User); // 診療に戻った
        var before = await StateAsync(physician);

        // 遅れて届いた、最初の停止の送り直し（版0）
        using var late = await StaffUsage.SendAsync(admin, physician.StaffId, StaffUsage.Suspended, 0);

        await StaffUsage.AssertProblemAsync(late, HttpStatusCode.Conflict, RevisionMismatch);
        var text = await late.Content.ReadAsStringAsync(Ct);
        Assert.Contains("\"active\"", text, StringComparison.Ordinal); // 今の値
        Assert.Matches(":\\s*2\\b", text); // 今の版番号
        Assert.Equal(before, await StateAsync(physician));
        Assert.Equal(2, (await ChangesAsync(physician)).Count);
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(browser));
    }

    [Fact]
    [Trait("Req", "SA-5")]
    public async Task SA5_the_same_suspension_resent_by_the_same_admin_is_200_and_recorded_once_but_another_admin_gets_409()
    {
        var (tenant, admin, _) = await OneAdminAsync();
        var (admin2, _) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        await SuspendOkAsync(admin, nurse);

        using (var again = await StaffUsage.SendAsync(admin, nurse.StaffId, StaffUsage.Suspended, 0)) // 応答が届かず、もう一度押した
        {
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
            var json = (await JsonOf(again))!;
            Assert.Equal((StaffUsage.Suspended, 1), ((string?)json["usageStatus"], (int)json["usageRevision"]!));
        }

        using (var other = await StaffUsage.SendAsync(admin2, nurse.StaffId, StaffUsage.Suspended, 0)) // 別の人の停止は、自分の操作が残ったと思わせない
            await StaffUsage.AssertProblemAsync(other, HttpStatusCode.Conflict, RevisionMismatch);

        Assert.Single(await ChangesAsync(nurse));
        Assert.Equal(1, (await StateAsync(nurse)).Revision);
        Assert.Equal(1, await AuditCountAsync(tenant, "staff.suspended"));
    }

    [Fact]
    [Trait("Req", "SA-5")]
    public async Task SA5_two_admins_suspending_at_once_make_one_change()
    {
        var (tenant, admin, _) = await OneAdminAsync();
        var (admin2, _) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);

        var both = await Task.WhenAll(
            StaffUsage.SendAsync(admin, nurse.StaffId, StaffUsage.Suspended, 0),
            StaffUsage.SendAsync(admin2, nurse.StaffId, StaffUsage.Suspended, 0));
        using var a = both[0];
        using var b = both[1];

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], both.Select(r => r.StatusCode).Order());
        Assert.Single(await ChangesAsync(nurse));
        Assert.Equal((StaffUsage.Suspended, 1), ((await StateAsync(nurse)).Status, (await StateAsync(nurse)).Revision));
    }

    // ---- 入力が不正 ----

    public static TheoryData<string, string> InvalidBodies => new()
    {
        { "理由がない", """{"status":"suspended","usageRevision":0}""" },
        { "理由が空", """{"status":"suspended","reason":"","usageRevision":0}""" },
        { "理由が空白だけ", """{"status":"suspended","reason":"   ","usageRevision":0}""" },
        { "理由が501文字", $$"""{"status":"suspended","reason":"{{new string('あ', 501)}}","usageRevision":0}""" },
        { "状態がない", """{"reason":"試験","usageRevision":0}""" },
        { "知らない状態", """{"status":"retired","reason":"試験","usageRevision":0}""" },
        { "状態が大文字", """{"status":"Suspended","reason":"試験","usageRevision":0}""" },
        { "版番号がない", """{"status":"suspended","reason":"試験"}""" },
        { "版番号が負", """{"status":"suspended","reason":"試験","usageRevision":-1}""" },
        { "知らない項目", """{"status":"suspended","reason":"試験","usageRevision":0,"approvedBy":"test-admin-02"}""" },
        { "JSON でない", "status=suspended" },
    };

    [Theory]
    [MemberData(nameof(InvalidBodies))]
    [Trait("Req", "SA-5")]
    public async Task SA5_an_invalid_body_is_400_and_changes_nothing(string because, string body)
    {
        var (tenant, admin, _) = await OneAdminAsync();
        var (_, nurse) = await LoggedInAsync(tenant, "test-nurse-01", Role.Nurse);
        using var content = new StringContent(body, Encoding.UTF8, new MediaTypeHeaderValue("application/json"));

        using var response = await admin.SendAsync(HttpMethod.Post, StaffUsage.Path(nurse.StaffId), content);

        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{because}：400 のはずが {(int)response.StatusCode}");
        Assert.Equal((StaffUsage.Active, 0), ((await StateAsync(nurse)).Status, (await StateAsync(nurse)).Revision));
        Assert.Empty(await ChangesAsync(nurse));
        Assert.Equal(1, await StaffUsage.LiveSessionsAsync(Root, nurse.StaffId));
    }

    [Fact]
    [Trait("Req", "SA-5")]
    public async Task SA5_a_reason_of_500_characters_is_accepted()
    {
        var (tenant, admin, _) = await OneAdminAsync();
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        var reason = new string('あ', 500);
        await StaffUsage.ChangeOkAsync(Root, admin, nurse.StaffId, StaffUsage.Suspended, reason);
        Assert.Equal(reason, Assert.Single(await ChangesAsync(nurse)).Reason);
    }

    // ---- 権限がない・ログインしていない ----

    [Theory]
    [InlineData(Role.Physician)]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Clerk)]
    [Trait("Req", "NFR-007-2")]
    public async Task NFR007_2_a_member_without_the_admin_role_gets_403_and_a_denial_record_for_both_endpoints(Role role)
    {
        var (tenant, _, _) = await OneAdminAsync();
        var (browser, caller) = await LoggedInAsync(tenant, "test-user-11", role);
        var target = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);

        foreach (var status in AllStatuses)
        {
            using var response = await StaffUsage.SendAsync(browser, target.StaffId, status, 0);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        using var history = await browser.GetAsync(StaffUsage.HistoryPath(target.StaffId));
        Assert.Equal(HttpStatusCode.Forbidden, history.StatusCode);
        Assert.Equal(AllStatuses.Length, await DeniedCountAsync(tenant, ManageOperation, caller));
        Assert.Equal(1, await DeniedCountAsync(tenant, ReadOperation, caller));
        Assert.Equal((StaffUsage.Active, 0), ((await StateAsync(target)).Status, (await StateAsync(target)).Revision));
    }

    [Fact]
    [Trait("Req", "NFR-007-2")]
    public async Task NFR007_2_without_a_login_or_while_locked_or_without_the_antiforgery_token_nothing_changes()
    {
        var (tenant, admin, _) = await OneAdminAsync();
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        var body = new { status = StaffUsage.Suspended, reason = StaffUsage.Reason, usageRevision = 0 };

        var anonymous = NewBrowser();
        await anonymous.VisitAsync();
        using (var post = await anonymous.PostAsync(StaffUsage.Path(nurse.StaffId), body)) Assert.Equal(HttpStatusCode.Unauthorized, post.StatusCode);
        using (var get = await anonymous.GetAsync(StaffUsage.HistoryPath(nurse.StaffId))) Assert.Equal(HttpStatusCode.Unauthorized, get.StatusCode);
        using (var forged = await admin.SendAsync(HttpMethod.Post, StaffUsage.Path(nurse.StaffId), body, withAntiforgery: false)) Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        using (var lockIt = await admin.PostAsync(AuthApi.Lock)) Assert.True(lockIt.IsSuccessStatusCode);
        using (var locked = await admin.PostAsync(StaffUsage.Path(nurse.StaffId), body)) await AssertNotWorkspaceAsync(locked, "ロック中の停止");
        using (var locked = await admin.GetAsync(StaffUsage.HistoryPath(nurse.StaffId))) await AssertNotWorkspaceAsync(locked, "ロック中の履歴");

        Assert.Equal((StaffUsage.Active, 0), ((await StateAsync(nurse)).Status, (await StateAsync(nurse)).Revision));
        Assert.Empty(await ChangesAsync(nurse));
    }

    // ---- SA-9：別の医療機関 ----

    [Fact]
    [Trait("Req", "SA-9")]
    public async Task SA9_a_member_of_another_tenant_is_404_the_same_as_one_who_does_not_exist_for_both_endpoints()
    {
        // 実装Aの2つの口の分（AuthorizationCases の事例は、口ができる実装のPRで足す）。
        var (tenant, admin, _) = await OneAdminAsync();
        var otherTenant = await CreateTenantAsync("kakuu-85", "架空八五医院");
        var (otherAdmin, _) = await LoggedInAsync(otherTenant, "test-admin-01", Role.Admin);
        var (victimBrowser, victim) = await LoggedInAsync(otherTenant, "test-nurse-01", Role.Nurse);
        await SuspendOkAsync(otherAdmin, victim);
        await ResumeOkAsync(otherAdmin, victim);
        victimBrowser = await LoginAgainOkAsync(victim.User);
        var before = await StateAsync(victim);
        var missing = Guid.Parse("d0000000-0000-4000-8000-0000000000d0");

        foreach (var status in AllStatuses)
        {
            using var response = await StaffUsage.SendAsync(admin, victim.StaffId, status, before.Revision);
            using var nonexistent = await StaffUsage.SendAsync(admin, missing, status, before.Revision);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, nonexistent.StatusCode);
            Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await nonexistent.Content.ReadAsStringAsync(Ct), await response.Content.ReadAsStringAsync(Ct)), "別の医療機関にいることが分かる");
        }

        using (var history = await admin.GetAsync(StaffUsage.HistoryPath(victim.StaffId)))
        using (var nonexistent = await admin.GetAsync(StaffUsage.HistoryPath(missing)))
        {
            Assert.Equal(HttpStatusCode.NotFound, history.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, nonexistent.StatusCode);
            Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await nonexistent.Content.ReadAsStringAsync(Ct), await history.Content.ReadAsStringAsync(Ct)));
        }

        Assert.Equal(before, await StateAsync(victim));
        Assert.Equal(2, (await ChangesAsync(victim)).Count);
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(victimBrowser));
        Assert.Equal(0, await AuditCountAsync(tenant, "staff.suspended"));
    }

    [Fact]
    [Trait("Req", "SA-9")]
    public async Task SA9_the_same_login_id_in_another_tenant_is_not_stopped()
    {
        // 利用者IDは医療機関ごと。同じ ID の別の人を巻き込まない。
        var (tenant, admin, _) = await OneAdminAsync();
        var target = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        var otherTenant = await CreateTenantAsync("kakuu-85", "架空八五医院");
        var (namesakeBrowser, namesake) = await LoggedInAsync(otherTenant, "test-nurse-01", Role.Nurse);

        await SuspendOkAsync(admin, target);

        Assert.Equal((StaffUsage.Active, 0), ((await StateAsync(namesake)).Status, (await StateAsync(namesake)).Revision));
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(namesakeBrowser));
        await LoginAgainOkAsync(namesake.User);
    }

    // ---- 途中で失敗したとき ----

    [Fact]
    [Trait("Req", "SA-5")]
    public async Task SA5_when_the_audit_log_cannot_be_written_the_suspension_is_503_and_nothing_remains_then_the_retry_works()
    {
        var (tenant, admin, _) = await OneAdminAsync();
        var (browser, nurse) = await LoggedInAsync(tenant, "test-nurse-01", Role.Nurse);
        await using (await HoldAuditLockAsync(tenant))
        {
            using var failed = await StaffUsage.SendAsync(admin, nurse.StaffId, StaffUsage.Suspended, 0);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        }

        Assert.Equal((StaffUsage.Active, 0), ((await StateAsync(nurse)).Status, (await StateAsync(nurse)).Revision));
        Assert.Empty(await ChangesAsync(nurse));
        Assert.Equal(1, await StaffUsage.LiveSessionsAsync(Root, nurse.StaffId));
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(browser)); // 止まっていないのに、止めたと見せない

        await SuspendOkAsync(admin, nurse); // 同じ版番号で送り直せる
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(browser));
    }
}
