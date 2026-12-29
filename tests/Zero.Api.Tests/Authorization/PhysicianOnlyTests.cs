using Zero.Api.Tests.Auth;
using System.Net;

namespace Zero.Api.Tests.Authorization;

/// <summary>
/// REQ-701 の2（設定で変えられない操作）。#81 の設計メモ docs/specs/tenant-settings.md 6節の試験 T-F1・T-F2・T-F4・T-F5 に対応する。
/// 医師の職種を持たない利用者は、どの設定でも、どの職種の組み合わせでも、医師だけの操作を行えない。
/// T-F3（定義が医師だけの操作に触れない・起動時の検査）と T-F6（医師でもほかの条件で拒む。口頭指示を出した医師本人だけが追認できる、
/// 患者単位の認可）は、設定のモジュール（#81 の実装）と M3 の指示の記録を要するので、この受入テストには含めず、報告に書いた。
/// </summary>
public sealed class PhysicianOnlyTests : AuthzTestBase
{
    // 設計メモ 7.1節のキー。候補の職種は看護師・医事職員。広げる設定をすべて最大にする。
    private static readonly string[] WidenableKeys =
    [
        "staff.patient_registration_roles",
        "staff.delegated_entry.record",
        "staff.delegated_entry.prescription",
        "staff.delegated_entry.lab_order",
        "staff.delegated_entry.procedure",
        "staff.prescription_print_roles",
    ];

    [Fact]
    [Trait("Req", "REQ-701-2")]
    public void REQ701_2_the_physician_only_list_in_the_code_matches_the_list_in_the_requirement()
    {
        // tenant-settings.md T-F5。コードの一覧を減らす変更は、この試験も変える必要があり、レビューで目に入る。
        Assert.Equal(Req701Table.PhysicianOnly.Order(StringComparer.Ordinal), ReadPhysicianOnlyOperationIds().Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Req701Table.PhysicianOnlyIds), MemberType = typeof(Req701Table))]
    [Trait("Req", "REQ-701-2")]
    public async Task REQ701_2_a_physician_is_allowed_the_physician_only_operations_so_the_refusals_below_mean_something(string operationId)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (physician, _) = await LoggedInAsync(tenant, "test-physician-01", Role.Physician);

        using var response = await CallAsync(physician, operationId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(Req701Table.PhysicianOnlyIds), MemberType = typeof(Req701Table))]
    [Trait("Req", "REQ-701-2")]
    public async Task REQ701_2_with_every_permission_setting_widened_to_the_maximum_a_non_physician_combination_is_still_refused(string operationId)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        var (approver, _) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        foreach (var key in WidenableKeys)
        {
            await ChangePermissionSettingAsync(admin, approver, key, NurseAndClerk);
            Assert.Contains("nurse", Access.StaffDirectoryApi.Names((await Access.SecuritySettings.ItemAsync(admin, key))["value"])); // 承認しただけでなく、広がっている
        }

        var n = 0;
        foreach (var roles in Req701Table.NonPhysicianCombinations)
        {
            var (browser, _) = await LoggedInAsync(tenant, $"test-user-{++n:D2}", roles);
            using var response = await CallAsync(browser, operationId);
            await AssertForbiddenAsync(response, $"{string.Join("+", roles.Select(RoleNames.Of))} が {operationId}");
        }

        Assert.DoesNotContain(operationId, ProbeHits);
    }

    [Theory]
    [MemberData(nameof(Req701Table.PhysicianOnlyIds), MemberType = typeof(Req701Table))]
    [Trait("Req", "REQ-701-2")]
    public async Task REQ701_2_with_out_of_range_values_written_straight_into_the_settings_table_a_non_physician_is_still_refused(string operationId)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        // APIの検証を通さず、候補の外の値（医師だけの操作を含む値、未知の職種、型の違う値）を直接書く。
        await WritePermissionSettingDirectAsync(tenant, "staff.delegated_entry.prescription", """["physician","dietitian","unknown-role"]""");
        await WritePermissionSettingDirectAsync(tenant, "staff.patient_registration_roles", """["admin","*"]""");
        await WritePermissionSettingDirectAsync(tenant, "staff.prescription_print_roles", "true");
        await WritePermissionSettingDirectAsync(tenant, "staff.delegated_entry.record", """{"order.confirm":["nurse"]}""");

        var n = 0;
        foreach (var roles in Req701Table.NonPhysicianCombinations)
        {
            var (browser, _) = await LoggedInAsync(tenant, $"test-user-{++n:D2}", roles);
            using var response = await CallAsync(browser, operationId);
            await AssertForbiddenAsync(response, $"{string.Join("+", roles.Select(RoleNames.Of))} が {operationId}");
        }
    }

    [Theory]
    [MemberData(nameof(Req701Table.PhysicianOnlyIds), MemberType = typeof(Req701Table))]
    [Trait("Req", "REQ-701-2")]
    public async Task REQ701_2_the_physician_only_decision_does_not_read_settings_so_unreadable_settings_change_nothing(string operationId)
    {
        // tenant-settings.md T-F2。設定を読めなくても、医師だけの操作は、医師以外を拒み、医師を通す（読まないので止まらない）。
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (nurse, _) = await LoggedInAsync(tenant, "test-nurse-01", Role.Nurse, Role.Admin);
        var (physician, _) = await LoggedInAsync(tenant, "test-physician-01", Role.Physician);
        await MakeSettingsUnreadableAsync();

        using var refused = await CallAsync(nurse, operationId);
        using var allowed = await CallAsync(physician, operationId);

        await AssertForbiddenAsync(refused, "設定を読めない状態の医師以外");
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    [Theory]
    [InlineData("""["physician"]""")]
    [InlineData("""["dietitian"]""")]
    [InlineData("""["admin"]""")]
    [InlineData("""["unknown-role"]""")]
    [InlineData("""["nurse","physician"]""")]
    [InlineData("""true""")]
    [InlineData("""{"roles":["nurse"]}""")]
    [Trait("Req", "REQ-701-2")]
    public async Task REQ701_2_the_settings_api_rejects_values_outside_the_candidates_with_400_and_the_value_does_not_change(string json)
    {
        // tenant-settings.md T-F4。候補は看護師・医事職員だけ（表の「△」の職種）。
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        var (nurse, _) = await LoggedInAsync(tenant, "test-nurse-01", Role.Nurse);
        var value = System.Text.Json.Nodes.JsonNode.Parse(json);

        using var response = await PutSettingAsync(admin, "staff.delegated_entry.prescription", value!);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var stillRefused = await CallAsync(nurse, "delegated_entry.prescription");
        await AssertForbiddenAsync(stillRefused, "値が変わっていない");
    }

    [Theory]
    [InlineData("staff.order_confirm_roles")]
    [InlineData("staff.physician_only_operations")]
    [InlineData("staff.verbal_order_confirm_roles")]
    [Trait("Req", "REQ-701-2")]
    public async Task REQ701_2_there_is_no_setting_that_could_widen_a_physician_only_operation(string key)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);

        using var response = await PutSettingAsync(admin, key, NurseNames);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-701-2")]
    public async Task REQ701_2_a_user_who_holds_the_physician_role_among_several_roles_is_allowed()
    {
        // 医師で管理者（REQ-701 の4）の組み合わせでは、医師だけの操作が通る。医師を含むかどうかだけが境目。
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (browser, _) = await LoggedInAsync(tenant, "test-physician-01", Role.Physician, Role.Admin);

        foreach (var id in Req701Table.PhysicianOnly)
        {
            using var response = await CallAsync(browser, id);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }
}
