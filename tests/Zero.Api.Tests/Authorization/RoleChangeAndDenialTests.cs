using Zero.Api.Tests.Auth;
using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Authorization;

/// <summary>
/// REQ-701 の3（職種を変えると次の操作から新しい範囲が効く。変更した管理者・日時が残る）、
/// REQ-701 の4（一人が複数の職種を持てる）、REQ-701 の5（拒まれた操作が記録に残る。患者情報の中身は出さない）。実装より先に qa が書いた（#85）。
/// </summary>
[Trait("Status", "Pending")]
public sealed class RoleChangeAndDenialTests : AuthzTestBase
{
    // ---- REQ-701 の3 ----

    [Fact]
    [Trait("Req", "REQ-701-3")]
    public async Task REQ701_3_after_an_admin_changes_the_role_the_next_operation_uses_the_new_range_without_logging_in_again()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        var (user, staff) = await LoggedInAsync(tenant, "test-user-01", Role.Nurse);
        using var nurseCan = await CallAsync(user, "procedure.execution.record");
        using var nurseCannot = await CallAsync(user, "order.confirm");
        Assert.Equal(HttpStatusCode.OK, nurseCan.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, nurseCannot.StatusCode);

        await PutRolesAsync(admin, staff.StaffId, "試験のため", Role.Physician);

        using var nowAllowed = await CallAsync(user, "order.confirm");
        using var respond = await CallAsync(user, "lab_result.respond");
        using var execution = await CallAsync(user, "procedure.execution.record");
        Assert.Equal(HttpStatusCode.OK, nowAllowed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, respond.StatusCode); // 医師も結果への対応は ○
        Assert.Equal(HttpStatusCode.OK, execution.StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-701-3")]
    public async Task REQ701_3_taking_the_physician_role_away_stops_the_physician_only_operations_from_the_very_next_request()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        var (user, staff) = await LoggedInAsync(tenant, "test-user-01", Role.Physician);
        using var before = await CallAsync(user, "order.confirm");
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);

        await PutRolesAsync(admin, staff.StaffId, "試験のため", Role.Clerk);

        using var after = await CallAsync(user, "order.confirm");
        await AssertForbiddenAsync(after, "医師の職種を外した直後");
    }

    [Fact]
    [Trait("Req", "REQ-701-3")]
    public async Task REQ701_3_the_role_change_leaves_who_changed_it_when_and_the_roles_before_and_after()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, adminStaff) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        var (_, staff) = await LoggedInAsync(tenant, "test-user-01", Role.Nurse);
        Clock.Advance(TimeSpan.FromMinutes(3));
        var at = Clock.GetUtcNow();

        await PutRolesAsync(admin, staff.StaffId, "試験のため", Role.Nurse, Role.Dietitian);

        var changes = await ReadRoleChangesAsync(tenant, staff.StaffId);
        var last = Assert.Single(changes, c => c.After.Count == 2);
        Assert.Equal(adminStaff.User.UserId, last.ChangedBy);
        Assert.Equal(at, last.At);
        Assert.Equal(["nurse"], last.Before);
        Assert.Equal(["dietitian", "nurse"], last.After.Order(StringComparer.Ordinal));
        using var history = await admin.GetAsync(AuthzApi.StaffRoleHistory(staff.StaffId));
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-701-3")]
    public async Task REQ701_3_only_an_admin_can_change_roles_and_a_refused_change_leaves_the_roles_as_they_were()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (physician, physicianStaff) = await LoggedInAsync(tenant, "test-physician-01", Role.Physician);
        var (nurse, nurseStaff) = await LoggedInAsync(tenant, "test-nurse-01", Role.Nurse);

        // 医師でも、管理者の職種がなければ職種を変えられない。自分に管理者を付けることもできない。
        using var byNurse = await nurse.SendAsync(HttpMethod.Put, AuthzApi.StaffRoles(nurseStaff.StaffId), RolesBody(PhysicianNames));
        using var byPhysician = await physician.SendAsync(HttpMethod.Put, AuthzApi.StaffRoles(physicianStaff.StaffId), RolesBody(PhysicianAndAdmin));

        await AssertForbiddenAsync(byNurse, "看護師が自分を医師にする");
        await AssertForbiddenAsync(byPhysician, "医師が自分に管理者を付ける");
        using var stillRefused = await CallAsync(nurse, "order.confirm");
        await AssertForbiddenAsync(stillRefused, "職種は変わっていない");
    }

    [Theory]
    [InlineData("""["no-such-role"]""")]
    [InlineData("""[]""")]
    [InlineData("""["nurse","nurse"]""")]
    [InlineData("""null""")]
    [InlineData("""[1]""")]
    [Trait("Req", "REQ-701-3")]
    public async Task REQ701_3_a_role_change_with_an_invalid_role_list_is_rejected_with_400_and_nothing_changes(string rolesJson)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        var (user, staff) = await LoggedInAsync(tenant, "test-user-01", Role.Nurse);
        var body = new JsonObject { ["roles"] = JsonNode.Parse(rolesJson), ["reason"] = "試験のため" };
        var changesBefore = (await ReadRoleChangesAsync(tenant, staff.StaffId)).Count;

        using var response = await admin.SendAsync(HttpMethod.Put, AuthzApi.StaffRoles(staff.StaffId), body);

        // 空の一覧（職種なし）は職員を無権限にする操作で、NFR-008 の3の既定と同じ。拒むかは設計で決める（仮定：職種は1つ以上を求める）。
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var unchanged = await CallAsync(user, "procedure.execution.record");
        Assert.Equal(HttpStatusCode.OK, unchanged.StatusCode);
        Assert.Equal(changesBefore, (await ReadRoleChangesAsync(tenant, staff.StaffId)).Count);
    }

    [Fact]
    [Trait("Req", "REQ-701-3")]
    public async Task REQ701_3_sending_the_same_role_change_twice_leaves_one_change_in_the_history_per_actual_change()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        var (_, staff) = await LoggedInAsync(tenant, "test-user-01", Role.Nurse);

        var before = (await ReadRoleChangesAsync(tenant, staff.StaffId)).Count;
        await PutRolesAsync(admin, staff.StaffId, "試験のため", Role.Clerk);
        await PutRolesAsync(admin, staff.StaffId, "試験のため", Role.Clerk);

        var changes = await ReadRoleChangesAsync(tenant, staff.StaffId);
        Assert.Equal(before + 1, changes.Count); // 看護師から医事職員への1回だけが変更。同じ内容の2回目は変更ではない（仮定）
    }

    // ---- REQ-701 の4 ----

    [Fact]
    [Trait("Req", "REQ-701-4")]
    public async Task REQ701_4_one_staff_member_can_hold_physician_and_admin_and_gets_both_ranges()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (both, staff) = await LoggedInAsync(tenant, "test-physician-01", Role.Physician, Role.Admin);
        var (nurse, nurseStaff) = await LoggedInAsync(tenant, "test-nurse-01", Role.Nurse);

        using var physicianPart = await CallAsync(both, "order.confirm");
        await PutRolesAsync(both, nurseStaff.StaffId, "試験のため", Role.Nurse, Role.Clerk); // 管理者の部分
        using var clerkPartNowWorks = await CallAsync(nurse, "billing.operate");

        Assert.Equal(HttpStatusCode.OK, physicianPart.StatusCode);
        Assert.Equal(HttpStatusCode.OK, clerkPartNowWorks.StatusCode);
        Assert.Equal(2, staff.Roles.Count);
    }

    [Fact]
    [Trait("Req", "REQ-701-4")]
    public async Task REQ701_4_with_several_roles_the_range_is_the_union_but_an_x_in_every_role_stays_refused()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (browser, _) = await LoggedInAsync(tenant, "test-user-01", Role.Nurse, Role.Clerk);

        using var nursePart = await CallAsync(browser, "procedure.execution.record"); // 看護師 ○、医事職員 ×
        using var clerkPart = await CallAsync(browser, "billing.operate"); // 看護師 閲、医事職員 ○
        using var neither = await CallAsync(browser, "order.confirm"); // どちらも ×

        Assert.Equal(HttpStatusCode.OK, nursePart.StatusCode);
        Assert.Equal(HttpStatusCode.OK, clerkPart.StatusCode);
        await AssertForbiddenAsync(neither, "どの職種も ×");
    }

    // ---- REQ-701 の5 ----

    [Fact]
    [Trait("Req", "REQ-701-5")]
    public async Task REQ701_5_a_refused_operation_leaves_who_when_and_what_in_the_record()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (browser, staff) = await LoggedInAsync(tenant, "test-nurse-01", Role.Nurse);
        Clock.Advance(TimeSpan.FromMinutes(1));
        var at = Clock.GetUtcNow();

        using var response = await CallAsync(browser, "order.confirm");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        var denied = Assert.Single(await ReadDeniedRecordsAsync(tenant));
        Assert.Equal("order.confirm", denied.Operation);
        Assert.Equal(staff.User.UserId, denied.Actor);
        Assert.Equal(at, denied.At);
    }

    [Fact]
    [Trait("Req", "REQ-701-5")]
    public async Task REQ701_5_the_denial_record_and_the_logs_contain_no_patient_information()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (browser, _) = await LoggedInAsync(tenant, "test-nurse-01", Role.Nurse);

        using var response = await CallAsync(browser, "order.confirm"); // 本文に架空の患者の名前を入れて送る

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        foreach (var record in await ReadDeniedRecordsAsync(tenant))
            Assert.DoesNotContain(FictionalPatientName, record.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(Logs.Lines, line => line.Contains(FictionalPatientName, StringComparison.Ordinal));
        Assert.DoesNotContain(Logs.Lines, line => line.Contains("試験 花子", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "REQ-701-5")]
    public async Task REQ701_5_allowed_operations_do_not_create_denial_records_and_each_denial_creates_exactly_one()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (browser, _) = await LoggedInAsync(tenant, "test-nurse-01", Role.Nurse);

        using var allowed = await CallAsync(browser, "procedure.execution.record");
        using var first = await CallAsync(browser, "order.confirm");
        using var second = await CallAsync(browser, "lab_result.confirm");

        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Equal(["order.confirm", "lab_result.confirm"], (await ReadDeniedRecordsAsync(tenant)).Select(r => r.Operation));
    }

    [Fact]
    [Trait("Req", "REQ-701-5")]
    public async Task REQ701_5_a_refused_role_change_and_a_refused_settings_read_are_recorded_too()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (nurse, staff) = await LoggedInAsync(tenant, "test-nurse-01", Role.Nurse);

        using var roles = await nurse.SendAsync(HttpMethod.Put, AuthzApi.StaffRoles(staff.StaffId), RolesBody(PhysicianNames));
        using var settings = await nurse.GetAsync("/api/settings");

        Assert.Equal(HttpStatusCode.Forbidden, roles.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, settings.StatusCode);
        Assert.Equal(2, (await ReadDeniedRecordsAsync(tenant)).Count);
    }
}
