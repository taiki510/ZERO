using System.Net;

namespace Zero.Api.Tests.Auth;

/// <summary>
/// NFR-060 の1（アプリの最初の起動時に、初期の管理者の資格情報を設定しないと使い始められない。既定のパスワードを持つ利用者を同梱しない）。
/// NFR-060 の2（本番の構成で開発用のDB資格情報を使えない）は #83 の範囲外で、別の検査（#79 の起動時の確かめなど）が持つ。最終報告に書く。
/// 初期の管理者を作る入口の形は設計メモにない（仮定は <see cref="AuthApi"/>）。
/// </summary>
[Trait("Status", "Pending")]
public sealed class InitialAdminTests : AuthTestBase
{
    private static object SetupBody(TestTenant tenant, string password) =>
        new { tenantCode = tenant.Code, userId = "test-admin-01", displayName = "試験 管理者", password };

    [Fact]
    [Trait("Req", "NFR-060-1")]
    public async Task NFR060_1_a_fresh_installation_ships_no_user_at_all()
    {
        _ = NewBrowser(); // 起動して移行を当てる

        Assert.Equal(0, await CountUsersAsync());
    }

    [Theory]
    [InlineData("admin", "admin")]
    [InlineData("admin", "password")]
    [InlineData("administrator", "Administrator1")]
    [InlineData("test-admin-01", "changeme")]
    [InlineData("root", "root")]
    [Trait("Req", "NFR-060-1")]
    public async Task NFR060_1_no_default_credentials_work_on_a_fresh_installation(string userId, string password)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var browser = NewBrowser();
        await browser.VisitAsync();

        using var response = await browser.PostAsync(AuthApi.Login, new { tenantCode = tenant.Code, userId, password, secondFactorCode = "000000" });
        using var session = await browser.GetAsync(AuthApi.Session);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, session.StatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-060-1")]
    public async Task NFR060_1_the_setup_status_says_setup_is_required_until_the_first_admin_exists_and_the_work_screens_stay_closed()
    {
        _ = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var browser = NewBrowser();

        using var status = await browser.GetAsync(AuthApi.SetupStatus);
        var json = await JsonOf(status);

        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        Assert.Equal(true, json?["setupRequired"]?.GetValue<bool>());
        foreach (var (method, pattern) in BusinessEndpoints())
        {
            using var response = await browser.SendAsync(MethodOf(method), Concretize(pattern), method is "GET" or "HEAD" ? null : new { });
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ab1xyz9")]
    [InlineData("password1")]
    [InlineData("test-admin-01Aa9")]
    [Trait("Req", "NFR-060-1")]
    public async Task NFR060_1_the_first_admin_cannot_be_created_with_a_weak_or_empty_password(string password)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var browser = NewBrowser();
        await browser.VisitAsync();

        using var response = await browser.PostAsync(AuthApi.SetupInitialAdmin, SetupBody(tenant, password));

        Assert.InRange((int)response.StatusCode, 400, 422);
        Assert.Equal(0, await CountUsersAsync());
    }

    [Fact]
    [Trait("Req", "NFR-060-1")]
    public async Task NFR060_1_setting_the_first_admin_works_once_and_a_second_call_cannot_replace_or_add_an_admin()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var browser = NewBrowser();
        await browser.VisitAsync();
        using var first = await browser.PostAsync(AuthApi.SetupInitialAdmin, SetupBody(tenant, Password));
        Assert.True(first.IsSuccessStatusCode);

        using var second = await NewBrowser().PostAsync(AuthApi.SetupInitialAdmin, new { tenantCode = tenant.Code, userId = "test-admin-02", displayName = "試験 乗っ取り", password = "Intruder-Pass-1x" });
        using var status = await NewBrowser().GetAsync(AuthApi.SetupStatus);

        Assert.True(second.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized);
        Assert.Equal(1, await CountUsersAsync());
        Assert.Equal(false, (await JsonOf(status))?["setupRequired"]?.GetValue<bool>());
    }

    [Fact]
    [Trait("Req", "NFR-060-1")]
    public async Task NFR060_1_two_setup_requests_sent_at_the_same_time_create_exactly_one_admin()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var browsers = Enumerable.Range(0, 5).Select(_ => NewBrowser()).ToList();
        foreach (var b in browsers) await b.VisitAsync();

        var responses = await Task.WhenAll(browsers.Select((b, i) =>
            b.PostAsync(AuthApi.SetupInitialAdmin, new { tenantCode = tenant.Code, userId = $"test-admin-0{i + 1}", displayName = "試験 管理者", password = Password })));

        Assert.Equal(1, responses.Count(r => r.IsSuccessStatusCode));
        Assert.Equal(1, await CountUsersAsync());
        Assert.All(responses, r => Assert.True((int)r.StatusCode < 500));
    }

    [Fact]
    [Trait("Req", "NFR-060-1")]
    public async Task NFR060_1_the_first_admin_password_is_not_in_the_reply_or_the_logs()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var browser = NewBrowser();
        await browser.VisitAsync();

        using var response = await browser.PostAsync(AuthApi.SetupInitialAdmin, SetupBody(tenant, Password));
        var text = await response.Content.ReadAsStringAsync(Ct);

        Assert.True(response.IsSuccessStatusCode, "初期の管理者の設定が成功していない（入口がないと、この確認は何も見ない）");
        Assert.DoesNotContain(Password, text, StringComparison.Ordinal);
        Assert.DoesNotContain(Logs.Lines, l => l.Contains(Password, StringComparison.Ordinal));
    }
}
