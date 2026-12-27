using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Routing;

namespace Zero.Api.Tests.Auth;

/// <summary>NFR-001（利用者の識別・認証）、NFR-002（二要素認証）、偽造リクエスト対策（ADR-0005、ログインCSRFを含む）。</summary>
public sealed class LoginTests : AuthTestBase
{
    private async Task<(TestTenant Tenant, TestUser User)> OneUserAsync()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");
        return (tenant, user);
    }

    // ---- NFR-001 ----

    [Fact]
    [Trait("Req", "NFR-001-1")]
    public async Task NFR001_1_every_registered_api_other_than_the_anonymous_list_rejects_an_unauthenticated_request()
    {
        _ = NewBrowser(); // 起動
        var anonymous = NewBrowser();

        var endpoints = BusinessEndpoints().ToList();
        Assert.NotEmpty(endpoints);
        foreach (var (method, pattern) in endpoints)
        {
            using var response = await anonymous.SendAsync(MethodOf(method), Concretize(pattern), method is "GET" or "HEAD" ? null : new { }, withAntiforgery: false);
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{method} {pattern} が認証なしで 401 以外：{(int)response.StatusCode}");
        }
    }

    [Fact]
    [Trait("Req", "NFR-001-1")]
    public async Task NFR001_1_a_forged_or_garbage_session_cookie_is_rejected_like_no_cookie()
    {
        var (_, user) = await OneUserAsync();
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(user, Clock.GetUtcNow());
        // セッションの Cookie を名前で選ぶ（偽造リクエスト対策の Cookie を選んでしまうと、セッションの Cookie の偽造を確かめないまま通る）。
        var cookieName = AuthApi.SessionCookie;
        Assert.True(browser.Cookies.ContainsKey(cookieName), "ログインしてもセッションの Cookie がない");
        var copy = browser.CopyCookies();

        foreach (var value in new[] { "", "garbage", new string('A', 4096), browser.Cookies[cookieName] + "x" })
        {
            var attacker = NewBrowser().WithCookies(new Dictionary<string, string> { [cookieName] = value });
            using var response = await attacker.GetAsync(AuthApi.Session);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        using var stillValid = await copy.GetAsync(AuthApi.Session);
        await AssertWorkspaceAsync(stillValid, user);
    }

    [Fact]
    [Trait("Req", "NFR-001-2")]
    public async Task NFR001_2_a_user_id_cannot_be_shared_by_creating_the_same_id_twice_even_with_different_case()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        await CreateUserAsync(tenant, "test-user-01", "試験 太郎");

        // 利用者IDの一意は医療機関の中（tenant-isolation.md 3.3節の4）。DBの制約で守られ、大文字小文字の違いでも別人にならない。
        await Assert.ThrowsAnyAsync<Exception>(() => CreateUserAsync(tenant, "TEST-USER-01", "試験 次郎"));
    }

    [Fact]
    [Trait("Req", "NFR-001-3")]
    public async Task NFR001_3_the_endpoints_that_answer_without_authentication_are_exactly_the_listed_ones_and_carry_no_patient_data()
    {
        _ = NewBrowser();
        var registered = Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(TenantIsolation.ApiIsolationHarnessTests.EndpointKeys)
            .Where(key => key.Contains("/api/", StringComparison.Ordinal) && !key.Contains("{**path}", StringComparison.Ordinal) || key.StartsWith("GET /healthz", StringComparison.Ordinal))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var entrance in new[] { $"GET {AuthApi.Session}", $"POST {AuthApi.Login}", $"POST {AuthApi.Logout}", $"POST {AuthApi.Lock}" })
            Assert.Contains(entrance, registered, StringComparer.OrdinalIgnoreCase); // 入口が実在する（なければ下の確認は何も見ない）

        // 認証の入口として足せるのは、この一覧に書いたものだけ。足すときは一覧（コードとこの試験の両方）を変える。
        var unlisted = registered.Where(key => !AuthApi.AnonymousAllowed.Contains(key)).ToList();
        var anonymous = NewBrowser();
        foreach (var key in unlisted)
        {
            var parts = key.Split(' ', 2);
            using var response = await anonymous.SendAsync(MethodOf(parts[0]), Concretize(parts[1]), parts[0] is "GET" ? null : new { }, withAntiforgery: false);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "NFR-001-1")]
    public async Task NFR001_1_every_login_failure_gives_the_same_answer_whatever_was_wrong()
    {
        var (tenant, user) = await OneUserAsync();
        var browser = NewBrowser();
        await browser.VisitAsync();
        var now = Clock.GetUtcNow();

        // tenant-isolation.md 3.3節の3：医療機関コードがない・利用者IDが違う・パスワードが違う・2つ目の要素が違う、のどれでも同じ応答。
        var wrongPassword = await browser.PostAsync(AuthApi.Login, Browser.LoginBody(user, now, password: Wrong));
        var wrongCode = await browser.PostAsync(AuthApi.Login, Browser.LoginBody(user, now, code: "000000"));
        var unknownUser = await browser.PostAsync(AuthApi.Login, Browser.LoginBody(user with { UserId = "test-nobody-99" }, now));
        var unknownTenant = await browser.PostAsync(AuthApi.Login, Browser.LoginBody(user with { Tenant = tenant with { Code = "no-such-clinic" } }, now));

        var bodies = new List<string>();
        foreach (var response in new[] { wrongPassword, wrongCode, unknownUser, unknownTenant })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            bodies.Add(await response.Content.ReadAsStringAsync(Ct));
        }

        Assert.All(bodies, b => Assert.True(TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(bodies[0], b), "失敗の理由が応答から分かる"));
    }

    [Fact]
    [Trait("Req", "NFR-001-1")]
    public async Task NFR001_1_a_missing_or_malformed_login_body_is_a_client_error_not_a_server_error()
    {
        var browser = NewBrowser();
        await browser.VisitAsync();

        foreach (var body in new object?[] { new { }, new { tenantCode = "kakuu-01" }, new { tenantCode = "kakuu-01", userId = "", password = "" }, new { tenantCode = 1, userId = 2, password = 3 } })
        {
            using var response = await browser.PostAsync(AuthApi.Login, body);
            Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.UnprocessableEntity, $"入口がない（404）か、不正な本文への応答が誤り：{(int)response.StatusCode}");
        }
    }

    // ---- NFR-002 ----

    [Fact]
    [Trait("Req", "NFR-002-1")]
    public async Task NFR002_1_the_password_alone_does_not_complete_the_login_and_no_session_is_issued()
    {
        var (_, user) = await OneUserAsync();
        var browser = NewBrowser();
        await browser.VisitAsync();
        var cookiesBefore = browser.Cookies.Keys.ToHashSet();

        using var response = await browser.PostAsync(AuthApi.Login, new { tenantCode = user.Tenant.Code, userId = user.UserId, password = user.Password });
        using var session = await browser.GetAsync(AuthApi.Session);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, session.StatusCode);
        Assert.Empty(browser.Cookies.Keys.Except(cookiesBefore)); // セッションの Cookie は発行されない
    }

    [Fact]
    [Trait("Req", "NFR-002-1")]
    public async Task NFR002_1_a_wrong_second_factor_with_the_right_password_issues_no_session()
    {
        var (_, user) = await OneUserAsync();
        var browser = NewBrowser();

        using var response = await browser.LoginAsync(user, Clock.GetUtcNow(), code: "123456" == Totp.Code(user.SecondFactorSecret, Clock.GetUtcNow()) ? "654321" : "123456");
        using var session = await browser.GetAsync(AuthApi.Session);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, session.StatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-002-1")]
    public async Task NFR002_1_the_second_factor_alone_is_not_enough_a_wrong_password_with_a_valid_code_fails()
    {
        var (_, user) = await OneUserAsync();
        var browser = NewBrowser();

        using var response = await browser.LoginAsync(user, Clock.GetUtcNow(), password: Wrong);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-002-1")]
    public async Task NFR002_1_both_factors_correct_issues_a_session_for_that_user()
    {
        var (_, user) = await OneUserAsync();
        var browser = NewBrowser();

        using var login = await browser.LoginAsync(user, Clock.GetUtcNow());
        using var session = await browser.GetAsync(AuthApi.Session);

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        await AssertWorkspaceAsync(session, user);
    }

    [Fact]
    [Trait("Req", "NFR-002-1")]
    public async Task NFR002_1_a_one_time_code_already_used_cannot_be_used_again_and_an_old_code_is_rejected()
    {
        var (_, user) = await OneUserAsync();
        var first = NewBrowser();
        var code = Totp.Code(user.SecondFactorSecret, Clock.GetUtcNow());
        using var login = await first.LoginAsync(user, Clock.GetUtcNow(), code: code);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        using var replay = await NewBrowser().LoginAsync(user, Clock.GetUtcNow(), code: code); // 盗み見たコードの使い回し
        Clock.Advance(TimeSpan.FromMinutes(5));
        using var stale = await NewBrowser().LoginAsync(user, Clock.GetUtcNow(), code: code); // 時間が過ぎたコード

        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-002-2")]
    public async Task NFR002_2_enrolling_replacing_and_removing_the_second_factor_are_recorded_in_the_audit_log()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var admin = await CreateUserAsync(tenant, "test-admin-01", "試験 管理者", isAdmin: true);
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎", enrolSecondFactor: false);
        var browser = NewBrowser();
        using var adminLogin = await browser.LoginAsync(admin, Clock.GetUtcNow());

        using var enrol = await browser.SendAsync(HttpMethod.Put, AuthApi.EnrollSecondFactor + "/" + user.UserId, AuthApi.EnrollSecondFactorBody);
        using var replace = await browser.SendAsync(HttpMethod.Put, AuthApi.EnrollSecondFactor + "/" + user.UserId, AuthApi.EnrollSecondFactorBody);
        using var remove = await browser.SendAsync(HttpMethod.Delete, AuthApi.EnrollSecondFactor + "/" + user.UserId);

        Assert.All(new[] { enrol, replace, remove }, r => Assert.True(r.IsSuccessStatusCode, $"登録・再登録・解除の操作が成功しない：{(int)r.StatusCode}"));
        var audit = await ReadAuthAuditAsync(tenant);
        Assert.Contains(audit, a => a.Action.Contains("enrol", StringComparison.OrdinalIgnoreCase) && a.SubjectUserId == user.UserId);
        Assert.Contains(audit, a => a.Action.Contains("replace", StringComparison.OrdinalIgnoreCase) && a.SubjectUserId == user.UserId);
        Assert.Contains(audit, a => a.Action.Contains("remove", StringComparison.OrdinalIgnoreCase) && a.SubjectUserId == user.UserId);
    }

    [Fact]
    [Trait("Req", "NFR-002-2")]
    public async Task NFR002_2_the_audit_log_never_holds_the_second_factor_secret_or_the_codes()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(user, Clock.GetUtcNow());

        var audit = await ReadAuthAuditAsync(tenant);

        var secretText = Convert.ToHexString(user.SecondFactorSecret);
        Assert.DoesNotContain(audit, a => a.Body.Contains(secretText, StringComparison.OrdinalIgnoreCase)
                                          || a.Body.Contains(Convert.ToBase64String(user.SecondFactorSecret), StringComparison.Ordinal)
                                          || a.Body.Contains(Totp.Code(user.SecondFactorSecret, Clock.GetUtcNow()), StringComparison.Ordinal));
    }

    // ---- 偽造リクエスト対策（ADR-0005）。ログインの偽造（ログインCSRF）も対象 ----

    [Fact]
    [Trait("Req", "NFR-001-1")]
    public async Task NFR001_1_a_login_without_the_antiforgery_token_is_rejected_and_issues_no_session()
    {
        var (_, user) = await OneUserAsync();
        var attacker = NewBrowser(); // 他のサイトのページから、被害者のブラウザにログインさせる（ログインCSRF）

        using var response = await attacker.SendAsync(HttpMethod.Post, AuthApi.Login, Browser.LoginBody(user, Clock.GetUtcNow()), withAntiforgery: false);

        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized);
        Assert.Empty(attacker.Cookies);
    }

    [Fact]
    [Trait("Req", "NFR-001-1")]
    public async Task NFR001_1_a_login_with_a_token_from_another_browser_is_rejected()
    {
        var (_, user) = await OneUserAsync();
        var victim = NewBrowser();
        await victim.VisitAsync();
        var attacker = NewBrowser();
        await attacker.VisitAsync();
        var attackersToken = attacker.Cookies[AuthApi.AntiforgeryCookie];

        // 被害者の Cookie に、攻撃者が用意した別のブラウザのトークンのヘッダーだけを付ける。
        using var response = await victim.SendAsync(HttpMethod.Post, AuthApi.Login, Browser.LoginBody(user, Clock.GetUtcNow()), antiforgeryToken: attackersToken);

        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden);
    }

    [Fact]
    [Trait("Req", "NFR-012-1")]
    public async Task NFR012_1_locking_without_the_antiforgery_token_is_rejected_and_the_session_is_unchanged()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(user, Clock.GetUtcNow());

        using var response = await browser.SendAsync(HttpMethod.Post, AuthApi.Lock, new { }, withAntiforgery: false);
        using var session = await browser.GetAsync(AuthApi.Session);

        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden);
        await AssertWorkspaceAsync(session, user);
    }
}
