using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Auth;

/// <summary>
/// セッションの応答の `roles` を、職種を指定して作った職員で値まで確かめる（#185、実装担当が書いた補足。受入テストは Issue185SessionRolesTests）。
/// 受入テストは職種を集合として比べるので、ここでは authentication.md 7.1節の「並びは職種の定義の順」を、付けた順と逆の職員で確かめる。
/// 根拠：authentication.md 7.1節（並びは職種の定義の順、ログインの応答も同じ形）、ui-guidelines.md UI-2-2。
/// </summary>
public sealed class Issue185SessionRolesByStaffTests : AuthzTestBase
{
    private static string?[] RolesOf(JsonNode? json) =>
        Assert.IsType<JsonArray>(json?["roles"]).Select(r => r?.GetValue<string>()).ToArray();

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task UI2_2_a_nurse_only_staff_gets_exactly_nurse_in_the_session_reply()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (browser, _) = await LoggedInAsync(tenant, "test-nurse-01", Role.Nurse);

        var json = await JsonOf(await browser.GetAsync(AuthApi.Session));

        Assert.Equal(["nurse"], RolesOf(json));
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task UI2_2_a_staff_with_several_roles_gets_all_of_them_in_definition_order_in_the_session_and_login_replies()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        // 定義の順（医師・…・管理者）と逆に渡しても、応答は定義の順になる。
        var staff = await CreateStaffAsync(tenant, "test-doctor-01", "試験 医師", Role.Admin, Role.Physician);
        var browser = NewBrowser();

        using var login = await browser.LoginAsync(staff.User, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal(["physician", "admin"], RolesOf(await JsonOf(login)));

        var session = await JsonOf(await browser.GetAsync(AuthApi.Session));
        Assert.Equal(["physician", "admin"], RolesOf(session));
    }

    [Fact]
    [Trait("Req", "NFR-008-3")]
    public async Task UI2_2_a_staff_without_roles_gets_an_empty_array_not_a_missing_field()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (browser, _) = await LoggedInAsync(tenant, "test-user-09");

        var json = await JsonOf(await browser.GetAsync(AuthApi.Session));

        Assert.Empty(RolesOf(json));
    }
}
