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
        using var business = await browser.SendAsync(HttpMethod.Put, AuthApi.EnrollSecondFactor + "/test-nobody-99", new { }); // 業務のAPI（404 でも操作）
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

        using var choose = await browser.PostAsync(AuthApi.ChangePassword, new { currentPassword = code, newPassword = "Kakuu-Pass-new2027" });
        Assert.Equal(HttpStatusCode.NoContent, choose.StatusCode);
        await AssertWorkspaceAsync(await browser.GetAsync(AuthApi.Session), user);
        Assert.DoesNotContain(Logs.Lines, l => l.Contains(code!, StringComparison.Ordinal) || l.Contains("Kakuu-Pass-new2027", StringComparison.Ordinal));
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
}
