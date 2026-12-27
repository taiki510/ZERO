using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Modules.Access;

namespace Zero.Api.Tests.Auth;

/// <summary>
/// 実装担当が足した試験（docs/specs/authentication.md の決めごとのうち、qa の受入テストが仮定に留めた・触れなかったもの）。
/// </summary>
public sealed class AuthDesignTests : AuthTestBase
{
    private async Task<(TestTenant Tenant, TestUser User)> OneUserAsync()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        await SetTenantSettingAsync(tenant, "auth.idle_lock_after", "10");
        return (tenant, await CreateUserAsync(tenant, "test-user-01", "試験 太郎"));
    }

    [Fact]
    [Trait("Req", "NFR-001-3")]
    public void NFR001_3_the_endpoints_marked_anonymous_in_code_are_exactly_the_list_in_the_access_module()
    {
        _ = NewBrowser();
        var anonymous = Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .SelectMany(TenantIsolation.ApiIsolationHarnessTests.EndpointKeys)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(AccessModule.AnonymousEndpoints.Order(StringComparer.Ordinal), anonymous.Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Req", "NFR-012-1")]
    public async Task NFR012_1_a_locked_session_reply_names_only_the_locked_user_so_a_reloaded_screen_shows_the_lock_screen()
    {
        var (tenant, user) = await OneUserAsync();
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(user, Clock.GetUtcNow());
        using var lockResponse = await browser.PostAsync(AuthApi.Lock);

        var json = await JsonOf(await browser.GetAsync(AuthApi.Session));

        Assert.Equal(true, json?["locked"]?.GetValue<bool>());
        Assert.Equal(user.UserId, json?["userId"]?.GetValue<string>());
        Assert.Equal(tenant.Code, json?["tenantCode"]?.GetValue<string>());
        Assert.Null(json?["displayName"]);
        Assert.Null(json?["permissions"]);
    }

    [Fact]
    [Trait("Req", "NFR-012-2")]
    public async Task NFR012_2_using_a_business_api_counts_as_activity_but_checking_the_session_does_not()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        await SetTenantSettingAsync(tenant, "auth.idle_lock_after", "10");
        var admin = await CreateUserAsync(tenant, "test-admin-01", "試験 管理者", isAdmin: true);
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(admin, Clock.GetUtcNow());

        Clock.Advance(TimeSpan.FromMinutes(9));
        using var business = await browser.SendAsync(HttpMethod.Put, AuthApi.EnrollSecondFactor + "/test-nobody-99", AuthApi.EnrollSecondFactorBody); // 業務のAPI（404 でも操作）
        Assert.Equal(HttpStatusCode.NotFound, business.StatusCode);
        Clock.Advance(TimeSpan.FromMinutes(9));

        using var stillValid = await browser.GetAsync(AuthApi.Session); // ログインから18分、最後の操作から9分
        await AssertWorkspaceAsync(stillValid, admin);
    }

    [Fact]
    [Trait("Req", "NFR-006-2")]
    public async Task NFR006_2_the_reset_code_expires_and_the_user_is_told_only_that_the_login_failed()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var admin = await CreateUserAsync(tenant, "test-admin-01", "試験 管理者", isAdmin: true);
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");
        var adminBrowser = NewBrowser();
        using var adminLogin = await adminBrowser.LoginAsync(admin, Clock.GetUtcNow());
        using var reset = await adminBrowser.PostAsync(AuthApi.AdminResetPassword(user.UserId), new { identityVerificationMethod = "窓口で確認" });
        var code = (await JsonOf(reset))?["resetCode"]?.GetValue<string>();

        Clock.Advance(TimeSpan.FromHours(24) + TimeSpan.FromSeconds(1));
        using var expired = await NewBrowser().LoginAsync(user, Clock.GetUtcNow(), password: code);
        using var oldPassword = await NewBrowser().LoginAsync(user, Clock.GetUtcNow().AddSeconds(31));

        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, oldPassword.StatusCode); // 再設定の後は前のパスワードも使えない
    }

    [Fact]
    [Trait("Req", "NFR-006-2")]
    public async Task NFR006_2_login_with_the_reset_code_says_a_new_password_is_required_and_after_choosing_it_the_workspace_opens()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var admin = await CreateUserAsync(tenant, "test-admin-01", "試験 管理者", isAdmin: true);
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");
        var adminBrowser = NewBrowser();
        using var adminLogin = await adminBrowser.LoginAsync(admin, Clock.GetUtcNow());
        using var reset = await adminBrowser.PostAsync(AuthApi.AdminResetPassword(user.UserId), new { identityVerificationMethod = "窓口で確認" });
        var code = (await JsonOf(reset))?["resetCode"]?.GetValue<string>();

        var browser = NewBrowser();
        using var login = await browser.LoginAsync(user, Clock.GetUtcNow(), password: code);
        Assert.Equal(HttpStatusCode.Forbidden, login.StatusCode);
        Assert.Equal(true, (await JsonOf(login))?["passwordChangeRequired"]?.GetValue<bool>());

        using var choose = await browser.PostAsync(AuthApi.ChangePassword, new { currentPassword = code, newPassword = NewOne });
        Assert.Equal(HttpStatusCode.NoContent, choose.StatusCode);
        await AssertWorkspaceAsync(await browser.GetAsync(AuthApi.Session), user);
        Assert.DoesNotContain(Logs.Lines, l => l.Contains(code!, StringComparison.Ordinal) || l.Contains(NewOne, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "NFR-003-2")]
    public async Task NFR003_2_removing_the_second_factor_ends_the_users_sessions_and_blocks_login_until_re_enrolled()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var admin = await CreateUserAsync(tenant, "test-admin-01", "試験 管理者", isAdmin: true);
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");
        var userBrowser = NewBrowser();
        using var userLogin = await userBrowser.LoginAsync(user, Clock.GetUtcNow());
        var adminBrowser = NewBrowser();
        using var adminLogin = await adminBrowser.LoginAsync(admin, Clock.GetUtcNow());

        using var remove = await adminBrowser.SendAsync(HttpMethod.Delete, AuthApi.EnrollSecondFactor + "/" + user.UserId);
        Clock.Advance(TimeSpan.FromSeconds(31));
        using var again = await NewBrowser().LoginAsync(user, Clock.GetUtcNow());

        Assert.Equal(HttpStatusCode.NoContent, remove.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await userBrowser.GetAsync(AuthApi.Session)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-002-2")]
    public async Task NFR002_2_the_auth_event_log_is_append_only_for_the_application_role()
    {
        var (tenant, user) = await OneUserAsync();
        using var login = await NewBrowser().LoginAsync(user, Clock.GetUtcNow());

        await using var connection = new NpgsqlConnection(Root.Database.ConnectionString);
        await connection.OpenAsync(Ct);
        foreach (var table in new[] { "auth_event", "password_reset" })
        {
            foreach (var privilege in new[] { "UPDATE", "DELETE", "TRUNCATE" })
            {
                await using var command = new NpgsqlCommand($"SELECT has_table_privilege('access.{table}', '{privilege}')", connection);
                Assert.False((bool)(await command.ExecuteScalarAsync(Ct))!, $"zero_app が access.{table} に {privilege} を持つ");
            }
        }

        Assert.NotEmpty(await ReadAuthAuditAsync(tenant));
    }

    [Fact]
    [Trait("Req", "NFR-015-1")]
    public async Task NFR015_1_the_auth_settings_of_one_clinic_do_not_apply_to_another()
    {
        var a = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var b = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        await SetTenantSettingAsync(a, "auth.idle_lock_after", "1");
        var userB = await CreateUserAsync(b, "test-user-11", "架空 ビー二郎");
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(userB, Clock.GetUtcNow());

        var json = await JsonOf(await browser.GetAsync(AuthApi.Session));

        Assert.Equal(600, json?["idleTimeoutSeconds"]?.GetValue<int>()); // B は既定の10分。A の1分は効かない
    }

    // ---- PR #115 のレビューを受けて足したもの ----

    [Fact]
    [Trait("Req", "NFR-012-1")]
    public async Task NFR012_1_when_the_server_session_expired_behind_the_lock_screen_the_screen_recovers_by_fetching_a_new_token_before_logging_in()
    {
        // コードレビュー必須1。手元のトークンは失効したセッションに結びついているので、そのままでは 400 になる。
        // 画面（session.ts の login）はログインの前に GET /api/auth/session でトークンを取り直す。その形で再認証できることを確かめる。
        var (_, user) = await OneUserAsync();
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(user, Clock.GetUtcNow());
        using var lockResponse = await browser.PostAsync(AuthApi.Lock);
        Assert.Equal(HttpStatusCode.NoContent, lockResponse.StatusCode);
        Clock.Advance(TimeSpan.FromMinutes(15));

        using var stale = await browser.PostAsync(AuthApi.Login, Browser.LoginBody(user, Clock.GetUtcNow()));
        Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode); // 取り直さないと通らない（画面が取り直す理由）

        using var refresh = await browser.GetAsync(AuthApi.Session);
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
        using var reAuth = await browser.PostAsync(AuthApi.Login, Browser.LoginBody(user, Clock.GetUtcNow()));
        await AssertWorkspaceAsync(reAuth, user);
    }

    [Fact]
    [Trait("Req", "NFR-012-3")]
    public async Task NFR012_3_when_the_server_session_expired_behind_the_lock_screen_switching_user_recovers_by_fetching_a_new_token_before_logging_out()
    {
        // コードレビュー（2回目）必須1。上の再認証と同じ原因の兄弟の経路「別の利用者でログインする」（ログアウト）。
        // ログアウトは認証なしで受け付けるので、失効の後は匿名の要求として偽造リクエスト対策の確かめに進み、手元の古いトークンでは 400 になる。
        // 画面（session.ts の logout）は送る前に GET /api/auth/session でトークンを取り直す。その形で終えられ、次の利用者がログインできることを確かめる。
        var (tenant, user) = await OneUserAsync();
        var next = await CreateUserAsync(tenant, "test-user-02", "試験 次郎");
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(user, Clock.GetUtcNow());
        using var lockResponse = await browser.PostAsync(AuthApi.Lock);
        Assert.Equal(HttpStatusCode.NoContent, lockResponse.StatusCode);
        Clock.Advance(TimeSpan.FromMinutes(15));

        using var stale = await browser.PostAsync(AuthApi.Logout);
        Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode); // 取り直さないと通らない（画面が取り直す理由）

        using var refresh = await browser.GetAsync(AuthApi.Session);
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
        using var logout = await browser.PostAsync(AuthApi.Logout);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.False(browser.Cookies.ContainsKey(AuthApi.SessionCookie));

        using var nextLogin = await browser.LoginAsync(next, Clock.GetUtcNow());
        await AssertWorkspaceAsync(nextLogin, next);
    }

    [Theory]
    [Trait("Req", "NFR-012-1")]
    [InlineData(AuthApi.Lock)]
    [InlineData(AuthApi.Activity)]
    [InlineData(AuthApi.ChangePassword)]
    public async Task NFR012_1_after_the_server_session_expired_the_other_writes_answer_401_not_a_token_error_so_the_screen_moves_to_login(string path)
    {
        // 同じ原因の兄弟の経路を並べて確かめる。ログインとログアウト（認証なし）は、失効の後に古いトークンで 400 になるので画面が取り直す（上の2つ）。
        // 認証が要るロック・操作の知らせ・パスワードの変更は、偽造リクエスト対策の確かめより先に認可が 401 にする。
        // 画面は 401 でログイン画面に移るので、古いトークンのまま詰まらない（取り直しは要らない）。
        var (_, user) = await OneUserAsync();
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(user, Clock.GetUtcNow());
        using var lockResponse = await browser.PostAsync(AuthApi.Lock);
        Assert.Equal(HttpStatusCode.NoContent, lockResponse.StatusCode);
        Clock.Advance(TimeSpan.FromMinutes(15));

        using var response = await browser.PostAsync(path, new { currentPassword = Password, newPassword = NewOne });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-012-2")]
    public async Task NFR012_2_reporting_screen_activity_keeps_the_server_session_alive_while_the_user_types_and_it_still_expires_afterwards()
    {
        // 臨床安全レビュー必須1。入力欄に打つだけで業務のAPIを呼ばない間も、画面が操作を知らせればサーバーは失効させない。
        var (_, user) = await OneUserAsync();
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(user, Clock.GetUtcNow());

        Clock.Advance(TimeSpan.FromMinutes(9));
        using var activity = await browser.PostAsync(AuthApi.Activity);
        Assert.Equal(HttpStatusCode.NoContent, activity.StatusCode);
        Clock.Advance(TimeSpan.FromMinutes(9));
        await AssertWorkspaceAsync(await browser.GetAsync(AuthApi.Session), user); // ログインから18分、知らせてから9分

        Clock.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync(AuthApi.Session)).StatusCode); // 知らせてから10分を過ぎた
    }

    [Fact]
    [Trait("Req", "NFR-012-2")]
    public async Task NFR012_2_activity_reported_from_a_locked_session_is_refused_and_does_not_extend_the_limit()
    {
        var (_, user) = await OneUserAsync();
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(user, Clock.GetUtcNow());
        using var lockResponse = await browser.PostAsync(AuthApi.Lock);
        Clock.Advance(TimeSpan.FromMinutes(9));

        using var activity = await browser.PostAsync(AuthApi.Activity);
        Clock.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1));

        Assert.Equal(HttpStatusCode.Forbidden, activity.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync(AuthApi.Session)).StatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-012-2")]
    public async Task NFR012_2_the_system_status_check_answers_without_authentication_and_does_not_count_as_activity()
    {
        // コードレビュー推奨4。認証なしで応答するエンドポイントは業務の操作ではない。
        var (_, user) = await OneUserAsync();
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(user, Clock.GetUtcNow());
        Clock.Advance(TimeSpan.FromMinutes(9));

        using var status = await browser.GetAsync("/api/system/status");
        Clock.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1));

        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync(AuthApi.Session)).StatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-001-1")]
    public async Task ADR0005_every_api_other_than_get_requires_the_antiforgery_token_even_with_a_valid_admin_session()
    {
        // セキュリティレビュー R-1。エンドポイントごとの付け忘れを、登録されたすべての書き込み系のAPIを列挙して見つける。
        // 操作の権限は偽造リクエスト対策（エンドポイントの絞り込み）より先に確かめるので、管理者に診療の職種（医師・医事職員）も持たせ、
        // 職種で 403 になって偽造リクエスト対策まで届かない口をなくす（#87 で患者の口が増え、管理者だけでは 403 になったため）。
        // 管理栄養士だけの書き込みの口（栄養指導の依頼の受け付け。#537）が増えたので、管理栄養士の職種も持たせる。
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        await Zero.Modules.Access.AccessOperator.CreateUserAsync(
            Root.Database.OwnerConnectionString, new Zero.Kernel.Identifiers.TenantId(tenant.Id), Zero.Modules.Access.LoginId.Parse("test-admin-01"), "試験 管理者", Password,
            [Zero.Modules.Access.StaffRole.Admin, Zero.Modules.Access.StaffRole.Physician, Zero.Modules.Access.StaffRole.Clerk, Zero.Modules.Access.StaffRole.Dietitian], SecretFor("test-admin-01"), requireNoUsers: false, Clock, Ct);
        var admin = new TestUser(tenant, "test-admin-01", "試験 管理者", Password, SecretFor("test-admin-01"), true);
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(admin, Clock.GetUtcNow());

        var writes = Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(TenantIsolation.ApiIsolationHarnessTests.EndpointKeys)
            .Where(key => key.Contains("/api/", StringComparison.Ordinal) && !key.Contains("{**path}", StringComparison.Ordinal))
            .Where(key => !key.StartsWith("GET ", StringComparison.Ordinal) && !key.StartsWith("HEAD ", StringComparison.Ordinal))
            .ToList();
        foreach (var known in new[] { $"POST {AuthApi.Login}", $"POST {AuthApi.Logout}", $"POST {AuthApi.Lock}", $"POST {AuthApi.ChangePassword}", $"POST {AuthApi.Activity}" })
            Assert.Contains(known, writes); // 列挙が空振りしていない

        foreach (var key in writes)
        {
            var parts = key.Split(' ', 2);
            Assert.NotEqual("*", parts[0]); // 方法を決めていない書き込み系のエンドポイントは作らない
            using var response = await browser.SendAsync(new HttpMethod(parts[0]), Concretize(parts[1]), new { }, withAntiforgery: false);
            var body = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest && body.Contains("偽造リクエスト対策", StringComparison.Ordinal),
                $"{key} がトークンなしで偽造リクエスト対策の 400 にならない：{(int)response.StatusCode} {body}");
        }

        await AssertWorkspaceAsync(await browser.GetAsync(AuthApi.Session), admin); // どの要求も処理まで進んでいない（ログアウト・ロックされていない）
    }

    [Fact]
    [Trait("Req", "NFR-002-2")]
    public async Task NFR002_2_re_enrolling_the_second_factor_ends_the_users_sessions_and_the_old_key_stops_working()
    {
        // セキュリティレビュー R-2。端末をなくした・乗っ取りを疑ったときの再登録で、入っている者のセッションを残さない。
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var admin = await CreateUserAsync(tenant, "test-admin-01", "試験 管理者", isAdmin: true);
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");
        var userBrowser = NewBrowser();
        using var userLogin = await userBrowser.LoginAsync(user, Clock.GetUtcNow());
        var adminBrowser = NewBrowser();
        using var adminLogin = await adminBrowser.LoginAsync(admin, Clock.GetUtcNow());

        using var replace = await adminBrowser.SendAsync(HttpMethod.Put, AuthApi.EnrollSecondFactor + "/" + user.UserId, AuthApi.EnrollSecondFactorBody);
        Clock.Advance(TimeSpan.FromSeconds(31));
        using var withOldKey = await NewBrowser().LoginAsync(user, Clock.GetUtcNow());

        Assert.Equal(HttpStatusCode.OK, replace.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await userBrowser.GetAsync(AuthApi.Session)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, withOldKey.StatusCode);
        await AssertWorkspaceAsync(await adminBrowser.GetAsync(AuthApi.Session), admin); // 操作した管理者のセッションは続く
    }

    [Fact]
    [Trait("Req", "NFR-005-2")]
    public async Task NFR005_2_failed_password_changes_during_the_lock_do_not_extend_it_and_do_not_end_the_session_in_use()
    {
        // コードレビュー推奨3。ロック中の試行は、ログインでもパスワードの変更でも、回数も期限も動かさない（authentication.md 7.3節）。
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        await SetTenantSettingAsync(tenant, "auth.idle_lock_after", "60");
        await SetTenantSettingAsync(tenant, "auth.lockout_failure_count", "3");
        await SetTenantSettingAsync(tenant, "auth.lockout_duration", "30");
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(user, Clock.GetUtcNow());
        for (var i = 0; i < 3; i++)
        {
            using var failed = await NewBrowser().LoginAsync(user, Clock.GetUtcNow(), password: Wrong); // 3回目で30分のロック
        }

        Clock.Advance(TimeSpan.FromMinutes(20));
        for (var i = 0; i < 3; i++)
        {
            using var change = await browser.PostAsync(AuthApi.ChangePassword, new { currentPassword = Wrong, newPassword = NewOne });
            Assert.Equal(HttpStatusCode.Forbidden, change.StatusCode);
        }

        await AssertWorkspaceAsync(await browser.GetAsync(AuthApi.Session), user);
        Clock.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1)); // 最初のロックから30分を過ぎた
        using var after = await NewBrowser().LoginAsync(user, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-005-3")]
    public async Task NFR005_3_an_admin_reset_that_releases_a_lock_records_the_release_with_the_admin()
    {
        // 臨床安全レビューの推奨。誰がロックを解いたかを監査で追える。
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var admin = await CreateUserAsync(tenant, "test-admin-01", "試験 管理者", isAdmin: true);
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");
        for (var i = 0; i < 5; i++)
        {
            using var failed = await NewBrowser().LoginAsync(user, Clock.GetUtcNow(), password: Wrong);
        }

        var adminBrowser = NewBrowser();
        using var adminLogin = await adminBrowser.LoginAsync(admin, Clock.GetUtcNow());
        using var reset = await adminBrowser.PostAsync(AuthApi.AdminResetPassword(user.UserId), new { identityVerificationMethod = "窓口で確認" });

        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        var audit = await ReadAuthAuditAsync(tenant);
        Assert.Contains(audit, r => r.Action == "account.lockout" && r.SubjectUserId == user.UserId);
        Assert.Contains(audit, r => r.Action == "account.unlock" && r.SubjectUserId == user.UserId && r.Body.Contains("actor=" + admin.UserId, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "NFR-002-1")]
    public void ADR0005_sha1_and_md5_appear_only_in_the_one_time_code()
    {
        // コード・セキュリティレビュー（R-7）。HashAlgorithmName.SHA1 の指定は解析器 CA5350 にも関門にも見えないので、
        // RFC 6238 の互換のための OneTimeCode.cs の外で SHA-1・MD5 を使い始めたら、ここで止める。
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "CLAUDE.md"))) root = root.Parent;
        Assert.NotNull(root);
        var allowed = Path.GetFullPath(Path.Combine(root.FullName, "src", "Modules", "Zero.Modules.Access", "OneTimeCode.cs"));
        Assert.Contains("HashAlgorithmName.SHA1", File.ReadAllText(allowed), StringComparison.Ordinal); // 許した1か所が実在する
        var pattern = new System.Text.RegularExpressions.Regex("SHA-?1|MD5", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        // #307：記録の Provenance の id を、名前から作る UUID（RFC 9562 の版5。定義が SHA-1）にする（fhir-interchange.md 5.3）。
        // 書き出すたびに同じ id にするためで、暗号の用途ではない。版5だけを入れた小さなファイルを例外にし、
        // そのファイルの中でも出現の数を固定する（説明の1か所と HashAlgorithmName.SHA1 の1か所）。ファイル単位の例外だと、
        // 同じファイルに足した2本目の SHA-1 の使い方（鍵の導出など）が素通りするため（PR #569 のセキュリティ審査 M1）。
        var allowedUuid5 = Path.GetFullPath(Path.Combine(root.FullName, "src", "Modules", "Zero.Modules.FhirApi", "Interchange", "NameBasedUuid.cs"));
        var uuid5Source = File.ReadAllText(allowedUuid5);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(uuid5Source, @"HashAlgorithmName\.SHA1\b")); // 許した1か所が実在し、2本目がない
        Assert.Equal(2, pattern.Count(uuid5Source)); // 増えたら、このファイルに SHA-1・MD5 の別の使い方が入った

        var separator = Path.DirectorySeparatorChar;
        var hits = Directory.EnumerateFiles(Path.Combine(root.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{separator}obj{separator}", StringComparison.Ordinal) && !f.Contains($"{separator}bin{separator}", StringComparison.Ordinal))
            .Where(f => !string.Equals(Path.GetFullPath(f), allowed, StringComparison.Ordinal) && !string.Equals(Path.GetFullPath(f), allowedUuid5, StringComparison.Ordinal))
            .Where(f => pattern.IsMatch(File.ReadAllText(f)))
            .ToList();

        Assert.Empty(hits);
    }
}
