using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Auth;

/// <summary>
/// 業務画面の帯1に職種を出すための、セッションの応答の `roles`（#185、リスクA。qa が実装より先に書いた）。
/// 設計：docs/specs/ui-guidelines.md 11節（業務画面に進める状態の応答に `roles`（職種の名前の配列）を足す。ロック中には足さない）、
/// authentication.md 7.1節（実装の PR で表を直す）、authorization.md 2節（職種は名前の配列。既知の名前は physician・nurse・dietitian・clerk・admin）。
/// 実装前なので Status=Pending（CI の対象から外すかは PM が決める）。実装の PR で Pending を外す。
/// 職種ごとの値の確かめは、テスト用の利用者を作る道具が管理者かどうかしか持たないため管理者だけ。医師・看護師などの値は、
/// 開発用の架空の利用者を使うブラウザの通し試験（web/e2e/shell-frame.e2e.ts）が確かめる。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue185SessionRolesTests : AuthTestBase
{
    private async Task<(Browser Browser, TestUser Admin, TestUser Other)> LoggedInAsync()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        await SetTenantSettingAsync(tenant, "auth.idle_lock_after", "10");
        var admin = await CreateUserAsync(tenant, "test-admin-01", "試験 管理者", isAdmin: true);
        var other = await CreateUserAsync(tenant, "test-user-02", "試験 花子");
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(admin, Clock.GetUtcNow());
        Assert.True(login.IsSuccessStatusCode);
        return (browser, admin, other);
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task UI2_2_the_session_reply_of_a_workspace_login_carries_the_roles_of_the_user_as_names()
    {
        var (browser, admin, _) = await LoggedInAsync();

        var json = await JsonOf(await browser.GetAsync(AuthApi.Session));

        var roles = Assert.IsType<JsonArray>(json?["roles"]);
        Assert.Equal(["admin"], roles.Select(r => r?.GetValue<string>()).ToArray());
        Assert.Equal(admin.UserId, json?["userId"]?.GetValue<string>());
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task UI2_2_the_login_reply_also_carries_the_roles_so_the_screen_does_not_need_a_second_call()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var admin = await CreateUserAsync(tenant, "test-admin-01", "試験 管理者", isAdmin: true);
        var browser = NewBrowser();

        using var login = await browser.LoginAsync(admin, Clock.GetUtcNow());

        var json = await JsonOf(login);
        var roles = Assert.IsType<JsonArray>(json?["roles"]);
        Assert.Equal(["admin"], roles.Select(r => r?.GetValue<string>()).ToArray());
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task UI2_2_a_user_without_the_admin_role_does_not_get_the_admin_name_in_the_reply()
    {
        var (_, _, other) = await LoggedInAsync();
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(other, Clock.GetUtcNow());

        var json = await JsonOf(await browser.GetAsync(AuthApi.Session));

        var roles = Assert.IsType<JsonArray>(json?["roles"]);
        Assert.DoesNotContain("admin", roles.Select(r => r?.GetValue<string>()));
    }

    [Fact]
    [Trait("Req", "NFR-012-1")]
    public async Task UI2_2_a_locked_session_reply_does_not_carry_the_roles()
    {
        var (browser, _, _) = await LoggedInAsync();
        using var lockResponse = await browser.PostAsync(AuthApi.Lock);
        Assert.True(lockResponse.IsSuccessStatusCode);

        var json = await JsonOf(await browser.GetAsync(AuthApi.Session));

        Assert.Equal(true, json?["locked"]?.GetValue<bool>());
        Assert.Null(json?["roles"]);
    }
}
