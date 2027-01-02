using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Access;

/// <summary>職員を入れる門（docs/specs/db-backup-restore.md 6.2、#1643 の architect の確かめの 1〜4）。</summary>
public sealed class Issue1643StaffDoorTests : RecoveryTestBase
{
    private const string AnotherPassword = "Kakuu-Pass-afterT9";

    private static readonly string[] ReviewerPermissions =
        ["access.admin", "security_review.confirm", "settings.read", "settings.update", "staff.approve", "staff.manage", "staff.read", "staff.roles.read", "staff.roles.update", "user.credentials.update"];

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task BR16_staff_disabled_or_given_a_new_password_after_T_cannot_enter_before_the_review_and_only_the_recovered_admin_can()
    {
        // 元の環境：T の後に、医師を無効にし、医事職員がパスワードを変えた
        var original = await InitialSiteAsync();
        var clinic = await original.CreateClinicAsync();
        var secondAdmin = await original.CreateStaffAsync(clinic.Tenant, "test-admin-02", "試験 管理二", Role.Admin);
        var generation = await DumpAsync(original);
        var (disabled, says) = await original.RunAsync(clinic.Physician.User.UserId + "\n", StaffOperator.Disable, clinic.Tenant.Code, clinic.Physician.User.UserId, "--reason", StaffOperator.Reason);
        Assert.True(disabled == 0, says);
        var clerk = await original.LoginOkAsync(clinic.Clerk.User);
        using (var change = await clerk.PostAsync(AuthApi.ChangePassword, new { currentPassword = clinic.Clerk.User.Password, newPassword = AnotherPassword })) Assert.True(change.IsSuccessStatusCode);

        // 戻すと、医師は有効に、医事職員は前のパスワードに戻っている
        var site = await RestoredSiteAsync(generation);
        var t = RecoveryOperator.SomeT();
        await RecoveryOperator.BeginOkAsync(site, t);
        Assert.Equal(StaffUsage.Active, await site.ScalarAsync("SELECT u.usage_status FROM access.user_account u WHERE u.tenant_id = @t AND u.login_id = @l", ("t", clinic.Tenant.Id), ("l", clinic.Physician.User.UserId)));
        foreach (var staff in new[] { clinic.Physician, clinic.Clerk, clinic.Admin, secondAdmin })
            await RecoveryDoors.AssertStaffAsync(site, staff.User, open: false, $"見直しの前の {staff.User.UserId}");

        // 運用者が戻した管理者だけが、新しい資格情報で入れる。前のパスワードと鍵では入れない
        var (reviewer, own) = await RecoveryOperator.EnterAsReviewerAsync(site, clinic.Admin);
        await RecoveryDoors.AssertStaffAsync(site, clinic.Admin.User, open: false, "見直し役の、前の資格情報");
        foreach (var staff in new[] { clinic.Physician, clinic.Clerk, secondAdmin })
            await RecoveryDoors.AssertStaffAsync(site, staff.User, open: false, $"見直し役ができた後の {staff.User.UserId}");

        // 見直し：医師を利用停止にする
        using (var list = await reviewer.GetAsync("/api/admin/staff")) Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var revision = (int)await site.CountAsync("SELECT usage_revision FROM access.user_account WHERE tenant_id = @t AND login_id = @l", ("t", clinic.Tenant.Id), ("l", clinic.Physician.User.UserId));
        using (var suspend = await StaffUsage.SendAsync(reviewer, clinic.Physician.StaffId, StaffUsage.Suspended, revision)) Assert.Equal(HttpStatusCode.OK, suspend.StatusCode);

        await RecoveryOperator.OpenOkAsync(site, clinic.Tenant, t);

        await RecoveryDoors.AssertStaffAsync(site, clinic.Clerk.User, open: true, "門を開けた後");
        var stopped = await site.LoginAsync(clinic.Physician.User);
        Assert.Equal(HttpStatusCode.Unauthorized, stopped.Status); // 門は開いたが、止めた人は入れない（門の 403 ではない）
        using (var ended = await reviewer.GetAsync(AuthApi.Session)) Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode); // 見直し役も入り直す
        await site.LoginOkAsync(own);
    }

    [Theory]
    [InlineData("again-during-the-review")] // 見直しの途中で、同じ環境でもう一度 --begin-recovery を動かした
    [InlineData("restored-a-later-generation")] // 前の回が済んだ後の世代を戻した。元の環境では、その後に前の見直し役を無効にしている
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task BR18_the_reviewer_of_the_previous_recovery_cannot_enter_after_a_new_begin_recovery_until_recovered_again(string how)
    {
        var first = await InitialSiteAsync();
        var clinic = await first.CreateClinicAsync();
        var secondAdmin = await first.CreateStaffAsync(clinic.Tenant, "test-admin-02", "試験 管理二", Role.Admin);
        var t = RecoveryOperator.SomeT();
        await RecoveryOperator.BeginOkAsync(first, t);
        var (entered, own) = await RecoveryOperator.EnterAsReviewerAsync(first, clinic.Admin); // 仮のパスワードを変え終え、ふつうに入れる見直し役

        var site = first;
        if (how == "restored-a-later-generation")
        {
            await RecoveryOperator.OpenOkAsync(first, clinic.Tenant, t);
            entered = await first.LoginOkAsync(own);
            var generation = await DumpAsync(first);
            var (disabled, says) = await first.RunAsync(own.UserId + "\n", StaffOperator.Disable, clinic.Tenant.Code, own.UserId, "--reason", StaffOperator.Reason);
            Assert.True(disabled == 0, says);
            site = await RestoredSiteAsync(generation);
        }

        await RecoveryOperator.BeginOkAsync(site, t.AddHours(1));

        // 前の回の見直し役の行は残り、本人は有効のまま。それでも、正しい入力で入れない
        Assert.Equal(1, await site.CountAsync("SELECT count(*) FROM access.recovery_reviewer WHERE tenant_id = @t", ("t", clinic.Tenant.Id)));
        Assert.Equal(StaffUsage.Active, await site.ScalarAsync("SELECT u.usage_status FROM access.user_account u WHERE u.tenant_id = @t AND u.login_id = @l", ("t", clinic.Tenant.Id), ("l", own.UserId)));
        using (var session = await site.BrowserWithCookiesOf(entered).GetAsync(AuthApi.Session)) Assert.Equal(HttpStatusCode.Unauthorized, session.StatusCode);
        await RecoveryDoors.AssertStaffAsync(site, own, open: false, "新しい回の、前の回の見直し役");
        Assert.Equal(0, await site.LiveSessionsAsync(clinic.Tenant));

        // この回で別の管理者を見直し役にしても、前の回の見直し役は入れない
        await RecoveryOperator.EnterAsReviewerAsync(site, secondAdmin);
        await RecoveryDoors.AssertStaffAsync(site, own, open: false, "この回の見直し役が別にいるときの、前の回の見直し役");

        // 運用者がこの回でも戻せば、入れる（新しいパスワードを求める 403 まで進む。門の 403 ではない）
        var again = await site.LoginAsync(await RecoveryOperator.RecoverAdminOkAsync(site, clinic.Admin));
        Assert.Equal((HttpStatusCode.Forbidden, true), (again.Status, JsonNode.Parse(again.Body)!["passwordChangeRequired"]?.GetValue<bool>()));
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task While_the_door_is_closed_every_failed_login_gets_the_same_answer_and_a_wrong_clinic_code_stays_401()
    {
        var site = await InitialSiteAsync();
        var clinic = await site.CreateClinicAsync();
        var lockedOut = await site.CreateStaffAsync(clinic.Tenant, "test-nurse-01", "試験 看護一", Role.Nurse);
        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.Unauthorized, (await site.LoginAsync(lockedOut.User, password: AnotherPassword)).Status);
        await RecoveryOperator.BeginOkAsync(site, RecoveryOperator.SomeT());
        var reviewer = await RecoveryOperator.RecoverAdminOkAsync(site, clinic.Admin);

        var answers = new Dictionary<string, LoginReply>
        {
            ["正しい入力の、見直し役でない職員"] = await site.LoginAsync(clinic.Clerk.User),
            ["パスワードの誤り"] = await site.LoginAsync(clinic.Clerk.User, password: AnotherPassword),
            ["ワンタイムコードの誤り"] = await site.LoginAsync(clinic.Clerk.User, code: "000000"),
            ["いない利用者ID"] = await site.LoginAsync(clinic.Clerk.User with { UserId = "no-such-user" }),
            ["ロック中の職員"] = await site.LoginAsync(lockedOut.User),
            ["見直し役のパスワードの誤り"] = await site.LoginAsync(reviewer, password: AnotherPassword),
            ["見直し役のワンタイムコードの誤り"] = await site.LoginAsync(reviewer, code: "000000"),
        };

        var expected = WithoutTraceId(answers.First().Value.Body);
        Assert.EndsWith(":" + RecoveryOperator.NotOpen, RecoveryDoors.TypeOf(expected), StringComparison.Ordinal);
        foreach (var (what, reply) in answers)
        {
            Assert.True(reply.Status == HttpStatusCode.Forbidden, $"{what}：403 のはずが {(int)reply.Status}");
            Assert.True(expected == WithoutTraceId(reply.Body), $"{what}：ほかの失敗と本文が違う：{reply.Body}");
            Assert.DoesNotContain(AuthApi.SessionCookie, reply.Browser.Cookies.Keys);
            Assert.Contains(AuthApi.AntiforgeryCookie, reply.Browser.Cookies.Keys); // 続けて送り直せる
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await site.LoginAsync(clinic.Clerk.User with { Tenant = clinic.Tenant with { Code = "kakuu-99" } })).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await site.LoginAsync(clinic.Clerk.User with { Tenant = clinic.Tenant with { Code = "!" } })).Status);
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task Failed_attempts_of_a_person_who_is_not_a_reviewer_change_nothing_about_them_and_they_enter_at_the_first_try_after_the_door_opens()
    {
        var site = await InitialSiteAsync();
        var clinic = await site.CreateClinicAsync();
        var t = RecoveryOperator.SomeT();
        await RecoveryOperator.BeginOkAsync(site, t);
        await RecoveryOperator.RecoverAdminOkAsync(site, clinic.Admin);
        Task<object?> StateAsync() => site.ScalarAsync(
            """
            SELECT (SELECT md5(to_jsonb(u)::text) FROM access.user_account u WHERE u.tenant_id = @t AND u.login_id = @l) || '/' ||
                   (SELECT count(*) FROM access.login_source_state s JOIN access.user_account u ON u.id = s.user_id WHERE s.tenant_id = @t AND u.login_id = @l)
            """, ("t", clinic.Tenant.Id), ("l", clinic.Clerk.User.UserId));
        Task<long> EventsAsync(string action) => site.CountAsync(
            "SELECT count(*) FROM access.auth_event e WHERE e.tenant_id = @t AND e.action = @a", ("t", clinic.Tenant.Id), ("a", action));
        var (state, failed, succeeded) = (await StateAsync(), await EventsAsync("login.failed"), await EventsAsync("login.succeeded"));

        for (var i = 0; i < 12; i++) Assert.Equal(HttpStatusCode.Forbidden, (await site.LoginAsync(clinic.Clerk.User, password: AnotherPassword)).Status); // 上限（5回）を超える
        Assert.Equal(HttpStatusCode.Forbidden, (await site.LoginAsync(clinic.Clerk.User)).Status); // 正しい入力でも、最後のログインの時刻や使ったコードを進めない

        Assert.Equal(state, await StateAsync());
        Assert.Equal((failed + 13, succeeded), (await EventsAsync("login.failed"), await EventsAsync("login.succeeded"))); // 試したことは残る
        await RecoveryOperator.OpenOkAsync(site, clinic.Tenant, t);
        await RecoveryDoors.AssertStaffAsync(site, clinic.Clerk.User, open: true, "門が開いた後の1回目");
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task Failed_attempts_on_the_reviewer_are_counted_and_lock_as_usual()
    {
        var site = await InitialSiteAsync();
        var clinic = await site.CreateClinicAsync();
        await RecoveryOperator.BeginOkAsync(site, RecoveryOperator.SomeT());
        var (_, own) = await RecoveryOperator.EnterAsReviewerAsync(site, clinic.Admin);

        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.Forbidden, (await site.LoginAsync(own, password: AnotherPassword)).Status);

        await RecoveryDoors.AssertStaffAsync(site, own, open: false, "続けて間違えた見直し役の、正しい入力（ロック中）");
        site.Clock.Advance(TimeSpan.FromHours(2));
        await site.LoginOkAsync(own);
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task A_session_row_that_lived_at_T_answers_401_everywhere_without_being_ended_by_the_reading()
    {
        var original = await InitialSiteAsync();
        var clinic = await original.CreateClinicAsync();
        var live = await original.LoginOkAsync(clinic.Admin.User); // 管理者でも同じ
        var site = await RestoredSiteAsync(await DumpAsync(original));
        var rows = await site.LiveSessionsAsync();
        Assert.Equal(1, rows);

        var browser = site.BrowserWithCookiesOf(live);
        foreach (var path in new[] { AuthApi.Session, "/api/admin/staff", "/api/patients/correction-reviews/count" })
        {
            using var response = await browser.GetAsync(path);
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{path} が {(int)response.StatusCode}");
        }

        using (var write = await browser.PostAsync("/api/patients", new { })) Assert.Equal(HttpStatusCode.Unauthorized, write.StatusCode);
        Assert.Equal(rows, await site.LiveSessionsAsync());
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task The_reviewer_gets_403_environment_not_open_from_every_endpoint_outside_the_listed_ones()
    {
        // 見直し役が医師を兼ねていても、診療の口は閉じている（権限ではなく、門で断る）。
        var site = await InitialSiteAsync();
        var clinic = await site.CreateClinicAsync();
        var both = await site.CreateStaffAsync(clinic.Tenant, "test-admin-03", "試験 医師兼管理", Role.Admin, Role.Physician);
        var t = RecoveryOperator.SomeT();
        await RecoveryOperator.BeginOkAsync(site, t);
        var (reviewer, own) = await RecoveryOperator.EnterAsReviewerAsync(site, both);
        var registered = Endpoints(site);
        var missing = Allowed.Where(a => !registered.Contains(a, StringComparer.OrdinalIgnoreCase)).ToList();
        Assert.True(missing.Count == 0, "通す口の一覧にあるが、登録されていない口：" + string.Join("、", missing)); // 名前が変わって、空振りしていないこと

        var wrong = new List<string>();
        foreach (var key in registered.Except(AuthApi.AnonymousAllowed, StringComparer.OrdinalIgnoreCase).Except(Allowed, StringComparer.OrdinalIgnoreCase))
        {
            var (method, path) = (key.Split(' ')[0], System.Text.RegularExpressions.Regex.Replace(key.Split(' ')[1], @"\{[^}]+\}", "d0000000-0000-4000-8000-0000000000d0"));
            using var response = await reviewer.SendAsync(method == "*" ? HttpMethod.Get : new HttpMethod(method), path, method is "GET" or "HEAD" or "*" ? null : new { });
            var body = await response.Content.ReadAsStringAsync(Ct);
            if (response.StatusCode != HttpStatusCode.Forbidden || !body.Contains(":" + RecoveryOperator.NotOpen, StringComparison.Ordinal)) wrong.Add($"{key} → {(int)response.StatusCode}");
        }

        Assert.True(wrong.Count == 0, $"一覧の外なのに、門で断っていない口（{wrong.Count}）：" + string.Join("、", wrong));
        Assert.True(registered.Count > Allowed.Length + 50, "口を数えていない");

        // 同じ人でも、門が開けば診療の口を使える（門のせいで断られていた）
        await RecoveryOperator.OpenOkAsync(site, clinic.Tenant, t);
        using var after = await (await site.LoginOkAsync(own)).GetAsync("/api/patients/correction-reviews/count");
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task The_listed_endpoints_let_the_reviewer_through_and_keep_their_own_rules()
    {
        var site = await InitialSiteAsync();
        var clinic = await site.CreateClinicAsync();
        await RecoveryOperator.BeginOkAsync(site, RecoveryOperator.SomeT());
        var (reviewer, own) = await RecoveryOperator.EnterAsReviewerAsync(site, clinic.Admin);

        var blocked = new List<string>();
        foreach (var key in Allowed.Where(a => a != $"POST {AuthApi.Lock}"))
        {
            var (method, path) = (key.Split(' ')[0], System.Text.RegularExpressions.Regex.Replace(key.Split(' ')[1], @"\{[^}]+\}", "d0000000-0000-4000-8000-0000000000d0"));
            using var response = await reviewer.SendAsync(new HttpMethod(method), path, method == "GET" ? null : new { });
            var body = await response.Content.ReadAsStringAsync(Ct);
            if (body.Contains(RecoveryOperator.NotOpen, StringComparison.Ordinal) || response.StatusCode is HttpStatusCode.Unauthorized) blocked.Add($"{key} → {(int)response.StatusCode}");
            if (method == "GET" && !path.Contains("d0000000", StringComparison.Ordinal) && response.StatusCode != HttpStatusCode.OK) blocked.Add($"{key} → {(int)response.StatusCode}");
        }

        Assert.True(blocked.Count == 0, "見直し役を通すはずの口で止まった：" + string.Join("、", blocked));

        // 実際の見直し：ほかの職員のパスワードの再設定と、2つ目の要素の取り外し
        using (var reset = await reviewer.PostAsync(AuthApi.AdminResetPassword(clinic.Clerk.User.UserId), new { identityVerificationMethod = "窓口で職員証を確認（試験）" })) Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        // 画面のロックと、その解除（同じ画面でのログイン）
        using (var locked = await reviewer.PostAsync(AuthApi.Lock)) Assert.True(locked.IsSuccessStatusCode);
        using (var session = await reviewer.GetAsync(AuthApi.Session))
        {
            var body = JsonNode.Parse(await session.Content.ReadAsStringAsync(Ct))!.AsObject();
            Assert.True((bool)body["locked"]!);
            Assert.False(body.ContainsKey("environment")); // ロック中の応答には入れない
        }

        var unlocked = await site.LoginAsync(own, browser: reviewer);
        Assert.Equal(HttpStatusCode.OK, unlocked.Status);
        Assert.Equal("reviewing", (string?)JsonNode.Parse(unlocked.Body)!["environment"]!["phase"]);
        // ログアウトも通る
        using (var logout = await reviewer.PostAsync(AuthApi.Logout)) Assert.True(logout.IsSuccessStatusCode);
        using (var after = await reviewer.GetAsync(AuthApi.Session)) Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task BR19_the_session_answer_says_reviewing_and_T_and_lists_only_the_permissions_of_the_review(bool knowsT)
    {
        var site = await InitialSiteAsync();
        var clinic = await site.CreateClinicAsync();
        var both = await site.CreateStaffAsync(clinic.Tenant, "test-admin-03", "試験 医師兼管理", Role.Admin, Role.Physician);
        DateTimeOffset? t = knowsT ? RecoveryOperator.SomeT() : null;
        await RecoveryOperator.BeginOkAsync(site, t);

        var temporary = await RecoveryOperator.RecoverAdminOkAsync(site, both);
        var first = await site.LoginAsync(temporary);
        Assert.False(JsonNode.Parse(first.Body)!.AsObject().ContainsKey("environment")); // 新しいパスワードを求める応答には入れない
        using (var change = await first.Browser.PostAsync(AuthApi.ChangePassword, new { currentPassword = temporary.Password, newPassword = RecoveryOperator.ReviewerPassword })) Assert.True(change.IsSuccessStatusCode);

        var login = await site.LoginAsync(temporary with { Password = RecoveryOperator.ReviewerPassword });
        Assert.Equal(HttpStatusCode.OK, login.Status);
        foreach (var body in new[] { JsonNode.Parse(login.Body)!, await SessionAsync(login.Browser) })
        {
            AssertEnvironment(body, "reviewing", t);
            Assert.Equal(ReviewerPermissions, body["permissions"]!.AsArray().Select(p => (string)p!).Order(StringComparer.Ordinal));
            Assert.Equal(["admin", "physician"], body["roles"]!.AsArray().Select(p => (string)p!).Order(StringComparer.Ordinal)); // 職種は変えない
        }
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task BR19_the_session_answer_says_open_and_T_to_every_role_after_the_door_opens_and_null_in_an_environment_from_the_start()
    {
        var site = await InitialSiteAsync();
        var clinic = await site.CreateClinicAsync();
        var nurse = await site.CreateStaffAsync(clinic.Tenant, "test-nurse-01", "試験 看護一", Role.Nurse);
        var dietitian = await site.CreateStaffAsync(clinic.Tenant, "test-diet-01", "試験 栄養一", Role.Dietitian);
        var everyone = new[] { clinic.Clerk.User, clinic.Physician.User, nurse.User, dietitian.User };
        foreach (var user in everyone)
        {
            var body = (await SessionAsync(await site.LoginOkAsync(user))).AsObject();
            Assert.True(body.ContainsKey("environment"), "始めからの環境でも、項目は省かない");
            Assert.Null(body["environment"]);
        }

        var permissionsBefore = (await SessionAsync(await site.LoginOkAsync(clinic.Physician.User)))["permissions"]!.ToJsonString();
        var t = RecoveryOperator.SomeT();
        await RecoveryOperator.BeginOkAsync(site, t);
        var reviewer = await RecoveryOperator.RecoverAdminOkAsync(site, clinic.Admin);
        await RecoveryOperator.OpenOkAsync(site, clinic.Tenant, t);

        foreach (var user in everyone) AssertEnvironment(await SessionAsync(await site.LoginOkAsync(user)), "open", t);
        Assert.Equal(permissionsBefore, (await SessionAsync(await site.LoginOkAsync(clinic.Physician.User)))["permissions"]!.ToJsonString()); // 門が開けば、権限は元のまま
        var body403 = await site.LoginAsync(reviewer); // 仮のパスワードのままの見直し役も、ふつうの「新しいパスワードを決める」になる
        Assert.Equal((HttpStatusCode.Forbidden, true), (body403.Status, JsonNode.Parse(body403.Body)!["passwordChangeRequired"]?.GetValue<bool>()));
    }

    [Theory]
    [InlineData("no-reviewer")]
    [InlineData("reviewer-of-another-clinic")]
    [InlineData("not-stopped")]
    [InlineData("not-reviewed")]
    [InlineData("not-told")]
    [InlineData("no-answer")]
    [InlineData("another-T")]
    [InlineData("another-clinic-code")]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task BR24_open_to_staff_refuses_without_a_reviewer_or_an_answer_and_changes_nothing(string mistake)
    {
        var site = await InitialSiteAsync();
        var clinic = await site.CreateClinicAsync();
        var other = await site.CreateClinicAsync("kakuu-44", "架空四四医院");
        var t = RecoveryOperator.SomeT();
        await RecoveryOperator.BeginOkAsync(site, t);
        if (mistake == "reviewer-of-another-clinic") await RecoveryOperator.RecoverAdminOkAsync(site, other.Admin);
        else if (mistake != "no-reviewer") await RecoveryOperator.RecoverAdminOkAsync(site, clinic.Admin);
        var (mine, theirs) = (await site.SnapshotAsync(clinic.Tenant), await site.SnapshotAsync(other.Tenant));

        var (exit, _) = mistake switch
        {
            "not-stopped" => await RecoveryOperator.OpenAsync(site, clinic.Tenant, t, stopped: "いいえ"),
            "not-reviewed" => await RecoveryOperator.OpenAsync(site, clinic.Tenant, t, reviewed: "いいえ"),
            "not-told" => await RecoveryOperator.OpenAsync(site, clinic.Tenant, t, told: ""),
            "no-answer" => await site.RunAsync("", RecoveryOperator.Open, clinic.Tenant.Code, "--by", RecoveryOperator.By),
            "another-T" => await RecoveryOperator.OpenAsync(site, clinic.Tenant, t, retyped: RecoveryOperator.TextOf(t.AddDays(-1))),
            "another-clinic-code" => await RecoveryOperator.OpenAsync(site, clinic.Tenant with { Code = "kakuu-99" }, t),
            _ => await RecoveryOperator.OpenAsync(site, clinic.Tenant, t),
        };

        Assert.NotEqual(0, exit);
        Assert.Equal((mine, theirs), (await site.SnapshotAsync(clinic.Tenant), await site.SnapshotAsync(other.Tenant)));
        await RecoveryDoors.AssertStaffAsync(site, clinic.Clerk.User, open: false, mistake);
        await RecoveryDoors.AssertStaffAsync(site, other.Clerk.User, open: false, mistake + "：隣の医療機関");
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task Open_to_staff_ends_only_that_clinics_sessions_leaves_one_system_row_and_records_who_answered()
    {
        var site = await InitialSiteAsync();
        var clinic = await site.CreateClinicAsync();
        var other = await site.CreateClinicAsync("kakuu-44", "架空四四医院");
        var t = RecoveryOperator.SomeT();
        await RecoveryOperator.BeginOkAsync(site, t);
        var (mine, _) = await RecoveryOperator.EnterAsReviewerAsync(site, clinic.Admin);
        var (theirs, _) = await RecoveryOperator.EnterAsReviewerAsync(site, other.Admin);
        var (audit, otherAudit) = (await site.SystemAuditRowsAsync(clinic.Tenant), await site.SystemAuditRowsAsync(other.Tenant));

        await RecoveryOperator.OpenOkAsync(site, clinic.Tenant, t);

        using (var ended = await mine.GetAsync(AuthApi.Session)) Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode);
        using (var alive = await theirs.GetAsync(AuthApi.Session)) Assert.Equal(HttpStatusCode.OK, alive.StatusCode);
        Assert.Equal((audit + 1, otherAudit), (await site.SystemAuditRowsAsync(clinic.Tenant), await site.SystemAuditRowsAsync(other.Tenant)));
        Assert.Equal(1, await site.CountAsync("SELECT count(*) FROM access.recovery_opening WHERE tenant_id = @t AND to_jsonb(recovery_opening)::text LIKE '%' || @b || '%'", ("t", clinic.Tenant.Id), ("b", RecoveryOperator.By)));
        Assert.Equal(0, await site.CountAsync("SELECT count(*) FROM access.recovery_opening WHERE tenant_id = @t", ("t", other.Tenant.Id)));
        await RecoveryDoors.AssertStaffAsync(site, clinic.Clerk.User, open: true, "開けた医療機関");
        await RecoveryDoors.AssertStaffAsync(site, other.Clerk.User, open: false, "隣の医療機関");
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task When_the_audit_cannot_be_written_opening_either_door_leaves_no_trace_and_the_door_stays_closed()
    {
        var site = await InitialSiteAsync();
        var clinic = await site.CreateClinicAsync();
        var number = await RecoveryDoors.RegisterOkAsync(await site.LoginOkAsync(clinic.Clerk.User), 1);
        var t = RecoveryOperator.SomeT();
        await RecoveryOperator.BeginOkAsync(site, t);
        await RecoveryOperator.RecoverAdminOkAsync(site, clinic.Admin);
        await site.ForceAsync(
            """
            CREATE FUNCTION audit.zz_test_refuse() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'audit is broken for the test'; END $$;
            CREATE TRIGGER zz_test_refuse BEFORE INSERT ON audit.audit_entry FOR EACH ROW EXECUTE FUNCTION audit.zz_test_refuse();
            """);
        var before = await site.SnapshotAsync(clinic.Tenant);

        var (open, _) = await RecoveryOperator.OpenAsync(site, clinic.Tenant, t);
        var (confirm, _) = await RecoveryOperator.ConfirmAsync(site, clinic.Tenant, number);

        Assert.NotEqual(0, open);
        Assert.NotEqual(0, confirm);
        Assert.Equal(before, await site.SnapshotAsync(clinic.Tenant));
        await site.ForceAsync("DROP TRIGGER zz_test_refuse ON audit.audit_entry");
        await RecoveryDoors.AssertBothAsync(site, clinic, staff: false, patients: false, "途中で止まった後");
        await RecoveryOperator.OpenOkAsync(site, clinic.Tenant, t); // 直れば、やり直せる
        await RecoveryOperator.ConfirmOkAsync(site, clinic.Tenant, number);
        await RecoveryDoors.AssertBothAsync(site, clinic, staff: true, patients: true, "やり直した後");
    }

    [Theory]
    [InlineData("no-record")]
    [InlineData("poured-into-initial")]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task Outside_a_recovery_a_closed_door_makes_the_three_admin_commands_refuse_without_touching_credentials(string state)
    {
        var original = await InitialSiteAsync();
        var clinic = await original.CreateClinicAsync();
        var empty = await original.CreateTenantAsync("kakuu-45", "架空四五医院"); // 職員が1人もいない医療機関
        var generation = await DumpAsync(original);
        RecoverySite site;
        if (state == "no-record")
        {
            site = await RestoredSiteAsync(generation);
        }
        else
        {
            site = await MigratedSiteAsync();
            await site.RestoreAsync(generation, RestoreMode.DataOnly);
        }

        await site.AssertArrivedAsync(clinic.Tenant);
        var (before, emptyBefore) = (await site.SnapshotAsync(clinic.Tenant), await site.SnapshotAsync(empty));

        var (recover, says) = await RecoveryOperator.RecoverAdminAsync(site, clinic.Admin);
        var (create, _) = await site.RunAsync(RecoveryOperator.StaffPassword + "\n", "--create-initial-admin", empty.Code, "test-admin-09", "試験 管理九");
        var (reissue, _) = await site.RunAsync(RecoveryOperator.StaffPassword + "\n", "--reissue-imported-admin", clinic.Tenant.Code, clinic.Admin.User.UserId);

        Assert.NotEqual(0, recover);
        Assert.NotEqual(0, create);
        Assert.NotEqual(0, reissue);
        Assert.Contains(RecoveryOperator.Begin, says, StringComparison.Ordinal); // 先に要ることを言う
        Assert.DoesNotContain("otpauth://", says, StringComparison.Ordinal);
        Assert.Equal((before, emptyBefore), (await site.SnapshotAsync(clinic.Tenant), await site.SnapshotAsync(empty)));
        // 断られたことで見直し役になってもいない。--begin-recovery の後は動く
        await RecoveryOperator.BeginOkAsync(site, RecoveryOperator.SomeT());
        Assert.Equal(0, await site.CountAsync("SELECT count(*) FROM access.recovery_reviewer"));
        await RecoveryOperator.EnterAsReviewerAsync(site, clinic.Admin);
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task A_clinic_created_after_the_recovery_is_closed_and_its_first_admin_is_a_reviewer()
    {
        var site = await InitialSiteAsync();
        var t = RecoveryOperator.SomeT();
        await RecoveryOperator.BeginOkAsync(site, t);
        var tenant = await site.CreateTenantAsync("kakuu-46", "架空四六医院");

        var (exit, output) = await site.RunAsync(RecoveryOperator.StaffPassword + "\n", "--create-initial-admin", tenant.Code, "test-admin-01", "試験 管理一");
        Assert.True(exit == 0, output);
        var admin = new TestUser(tenant, "test-admin-01", "試験 管理一", RecoveryOperator.StaffPassword, TenantExport.TenantExportTestBase.Base32Decode(StaffOperator.KeyOf(output)), IsAdmin: true);
        var clerk = await site.CreateStaffAsync(tenant, "test-clerk-01", "試験 事務一", Role.Clerk);

        AssertEnvironment(await SessionAsync(await site.LoginOkAsync(admin)), "reviewing", t);
        await RecoveryDoors.AssertStaffAsync(site, clerk.User, open: false, "復旧の後に作った医療機関の職員");
        await RecoveryDoors.AssertPatientsAsync(site, tenant, open: false, "復旧の後に作った医療機関");
        await RecoveryOperator.OpenOkAsync(site, tenant, t);
        await RecoveryDoors.AssertStaffAsync(site, clerk.User, open: true, "確かめの後");
    }

    /// <summary>見直し役を通す口（#1643 の architect の確かめ 3）。ルートの書き方は、末尾の / を除いて比べる。</summary>
    private static readonly string[] Allowed =
    [
        "POST /api/auth/lock", "POST /api/auth/activity", "POST /api/auth/password",
        "GET /api/auth/notices", "POST /api/auth/notices/ack", "GET /api/auth/notices/count",
        "PUT /api/auth/second-factor/{userId}", "DELETE /api/auth/second-factor/{userId}",
        "GET /api/admin/staff", "POST /api/admin/staff", "GET /api/admin/staff/export",
        "PUT /api/admin/staff/{staffId}/roles", "GET /api/admin/staff/{staffId}/roles/history",
        "POST /api/admin/staff/{staffId}/usage", "GET /api/admin/staff/{staffId}/usage/history",
        "GET /api/admin/staff-changes", "GET /api/admin/staff-changes/{changeId}",
        "POST /api/admin/staff-changes/{changeId}/approve", "POST /api/admin/staff-changes/{changeId}/reject", "POST /api/admin/staff-changes/{changeId}/withdraw",
        "GET /api/admin/approval-policy", "PUT /api/admin/approval-policy",
        "GET /api/admin/privileges", "GET /api/admin/privileges/export",
        "POST /api/admin/users/{userId}/password-reset", "POST /api/admin/users/{userId}/unlock",
        "GET /api/settings", "PUT /api/settings/{key}", "GET /api/settings/security-review/diff", "POST /api/settings/security-review",
    ];

    private static List<string> Endpoints(RecoverySite site) =>
        [.. ((Microsoft.AspNetCore.Routing.EndpointDataSource)site.Services.GetService(typeof(Microsoft.AspNetCore.Routing.EndpointDataSource))!).Endpoints
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .SelectMany(TenantIsolation.ApiIsolationHarnessTests.EndpointKeys)
            .Where(key => key.Contains(" /api/", StringComparison.Ordinal) && !key.Contains("{**", StringComparison.Ordinal))
            .Select(key => key.TrimEnd('/'))
            .Distinct(StringComparer.OrdinalIgnoreCase)];

    private static async Task<JsonNode> SessionAsync(Browser browser)
    {
        using var response = await browser.GetAsync(AuthApi.Session);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
    }

    private static void AssertEnvironment(JsonNode body, string phase, DateTimeOffset? t)
    {
        var environment = body["environment"]!.AsObject();
        Assert.Equal(phase, (string?)environment["phase"]);
        Assert.True(environment.ContainsKey("restoredTo"));
        Assert.Equal(t, environment["restoredTo"] is { } at ? at.GetValue<DateTimeOffset>() : null);
    }

    private static string WithoutTraceId(string body)
    {
        var json = JsonNode.Parse(body)!.AsObject();
        json.Remove("traceId");
        return json.ToJsonString();
    }
}
