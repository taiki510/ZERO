using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Auth;

/// <summary>
/// 業務画面の帯1に職種を出すための、セッションの応答の `roles`（#185、リスクA。qa が実装より先に書いた）。
/// 設計：docs/specs/ui-guidelines.md 11節（業務画面に進める状態の応答に `roles`（職種の名前の配列）を足す。ロック中には足さない）、
/// authentication.md 7.1節（実装の PR で表を直す）、authorization.md 2節（職種は名前の配列。既知の名前は physician・nurse・dietitian・clerk・admin）。
/// 職員の作成とログインは AuthzTestBase の CreateStaffAsync（職種を指定できる）を使い、1職種・複数職種・職種なしの値まで確かめる。
/// 実装前なので Status=Pending。CI では失敗したままにし、実装の PR がこのブランチの上に作られて試験ごと取り込む（lessons #188・#198）。実装の PR で Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue185SessionRolesTests : AuthzTestBase
{
    private async Task<(Browser Browser, TestStaff Staff, TestTenant Tenant)> StaffLoggedInAsync(string userId, params Role[] roles)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        await SetTenantSettingAsync(tenant, "auth.idle_lock_after", "10");
        var (browser, staff) = await LoggedInAsync(tenant, userId, roles);
        return (browser, staff, tenant);
    }

    private static string[] RoleNamesOf(JsonNode? json)
    {
        var roles = Assert.IsType<JsonArray>(json?["roles"]);
        return roles.Select(r => r?.GetValue<string>() ?? "").OrderBy(r => r, StringComparer.Ordinal).ToArray();
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task UI2_2_the_session_reply_carries_only_nurse_for_a_nurse_only_staff()
    {
        var (browser, staff, _) = await StaffLoggedInAsync("test-nurse-01", Role.Nurse);

        var json = await JsonOf(await browser.GetAsync(AuthApi.Session));

        Assert.Equal(["nurse"], RoleNamesOf(json));
        Assert.Equal(staff.User.UserId, json?["userId"]?.GetValue<string>());
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task UI2_2_the_session_reply_carries_all_roles_of_a_staff_with_physician_and_admin()
    {
        var (browser, _, _) = await StaffLoggedInAsync("test-doctor-01", Role.Physician, Role.Admin);

        var json = await JsonOf(await browser.GetAsync(AuthApi.Session));

        Assert.Equal(["admin", "physician"], RoleNamesOf(json));
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task UI2_2_the_session_reply_carries_all_three_roles_of_a_staff_with_nurse_clerk_and_dietitian()
    {
        var (browser, _, _) = await StaffLoggedInAsync("test-multi-01", Role.Nurse, Role.Clerk, Role.Dietitian);

        var json = await JsonOf(await browser.GetAsync(AuthApi.Session));

        Assert.Equal(["clerk", "dietitian", "nurse"], RoleNamesOf(json));
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task UI2_2_the_login_reply_carries_the_same_roles_so_the_screen_does_not_need_a_second_call()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var staff = await CreateStaffAsync(tenant, "test-doctor-01", "試験 医師", Role.Physician, Role.Admin);
        var browser = NewBrowser();

        using var login = await browser.LoginAsync(staff.User, Clock.GetUtcNow());

        Assert.True(login.IsSuccessStatusCode);
        var loginRoles = RoleNamesOf(await JsonOf(login));
        var sessionRoles = RoleNamesOf(await JsonOf(await browser.GetAsync(AuthApi.Session)));
        Assert.Equal(["admin", "physician"], loginRoles);
        Assert.Equal(sessionRoles, loginRoles);
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task UI2_2_a_staff_without_roles_gets_an_empty_array_not_a_missing_field()
    {
        var (browser, _, _) = await StaffLoggedInAsync("test-norole-01");

        var json = await JsonOf(await browser.GetAsync(AuthApi.Session));

        Assert.Empty(RoleNamesOf(json));
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task UI2_2_the_roles_of_another_staff_in_the_same_clinic_do_not_leak_into_the_reply()
    {
        var (_, _, tenant) = await StaffLoggedInAsync("test-doctor-01", Role.Physician, Role.Admin);
        var nurse = await CreateStaffAsync(tenant, "test-nurse-02", "試験 看護", Role.Nurse);
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(nurse.User, Clock.GetUtcNow());

        var json = await JsonOf(await browser.GetAsync(AuthApi.Session));

        Assert.Equal(["nurse"], RoleNamesOf(json));
    }

    [Fact]
    [Trait("Req", "NFR-012-1")]
    public async Task UI2_2_a_locked_session_reply_does_not_carry_the_roles()
    {
        var (browser, _, _) = await StaffLoggedInAsync("test-doctor-01", Role.Physician, Role.Admin);
        using var lockResponse = await browser.PostAsync(AuthApi.Lock);
        Assert.True(lockResponse.IsSuccessStatusCode);

        var raw = await (await browser.GetAsync(AuthApi.Session)).Content.ReadAsStringAsync(Ct);
        var json = JsonNode.Parse(raw);

        Assert.Equal(true, json?["locked"]?.GetValue<bool>());
        Assert.Null(json?["roles"]);
        Assert.DoesNotContain("physician", raw, StringComparison.Ordinal);
    }
}
