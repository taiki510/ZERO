using Zero.Api.Tests.Auth;
using System.Net;

namespace Zero.Api.Tests.Authorization;

/// <summary>
/// NFR-008 の1（権限は「操作」と「情報の区分」の組み合わせ。職種ごとの既定を医療機関が変えられる）・2（APIでも拒否）・3（新しい利用者は最小の権限）、
/// 操作の種類を足せる形（#85 の受入条件6）、別の医療機関から届かないこと（REQ-703、NFR-015 の1）。実装より先に qa が書いた（#85）。
/// </summary>
public sealed class LeastPrivilegeAndIsolationTests : AuthzTestBase
{
    // ---- NFR-008 の1 ----

    [Fact]
    [Trait("Req", "NFR-008-1")]
    public void NFR008_1_every_operation_is_defined_as_a_pair_of_an_action_and_an_information_category()
    {
        var definitions = ReadOperationDefinitions();

        Assert.NotEmpty(definitions);
        Assert.All(definitions, d =>
        {
            Assert.False(string.IsNullOrWhiteSpace(d.InformationCategory), $"{d.Id} に情報の区分がない");
            Assert.Contains(d.Action, ActionNames); // 参照・作成・更新・確定（NFR-008 の内容）
        });
        Assert.Equal(definitions.Count, definitions.Select(d => d.Id).Distinct(StringComparer.Ordinal).Count());
        foreach (var row in Req701Table.Rows)
            Assert.Contains(definitions, d => d.Id == row.Id);
    }

    [Fact]
    [Trait("Req", "NFR-008-1")]
    public async Task NFR008_1_a_clinic_can_change_the_default_for_a_role_and_the_change_stays_inside_that_clinic()
    {
        var a = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var b = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        var (adminA, _) = await LoggedInAsync(a, "test-admin-01", Role.Admin);
        var (approverA, _) = await LoggedInAsync(a, "test-admin-02", Role.Admin);
        var (nurseA, _) = await LoggedInAsync(a, "test-nurse-01", Role.Nurse);
        var (nurseB, _) = await LoggedInAsync(b, "test-nurse-01", Role.Nurse);

        await ChangePermissionSettingAsync(adminA, approverA, "staff.patient_registration_roles", NurseNames);

        using var inA = await CallAsync(nurseA, "patient.register");
        using var inB = await CallAsync(nurseB, "patient.register");
        Assert.Equal(HttpStatusCode.OK, inA.StatusCode);
        await AssertForbiddenAsync(inB, "別の医療機関の看護師");
    }

    // ---- NFR-008 の2 ----

    [Fact]
    [Trait("Req", "NFR-008-2")]
    public async Task NFR008_2_a_session_whose_roles_were_removed_is_refused_by_the_api_even_if_the_screen_still_shows_the_old_permissions()
    {
        // 画面の出し分けは表示の補助にすぎない（ADR-0005）。画面が古い権限を持ったままAPIを呼んでも、サーバーが拒む。
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        var (user, staff) = await LoggedInAsync(tenant, "test-user-01", Role.Nurse);
        using var session = await user.GetAsync(AuthApi.Session);
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);

        await PutRolesAsync(admin, staff.StaffId, "試験のため", Role.Dietitian);

        using var response = await CallAsync(user, "procedure.execution.record");
        await AssertForbiddenAsync(response, "看護師の職種を外した後の古い画面");
    }

    // ---- NFR-008 の3 ----

    [Theory]
    [MemberData(nameof(Req701Table.AllRowIds), MemberType = typeof(Req701Table))]
    [Trait("Req", "NFR-008-3")]
    public async Task NFR008_3_a_new_user_with_no_role_can_neither_read_nor_write_anything_in_the_table(string operationId)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (browser, _) = await LoggedInAsync(tenant, "test-newcomer-01"); // 職種なし
        var row = Req701Table.Find(operationId);

        using var write = await CallAsync(browser, row.Id);
        using var view = await CallAsync(browser, row.ViewId);

        await AssertForbiddenAsync(write, "職種のない利用者が書く");
        await AssertForbiddenAsync(view, "職種のない利用者が見る（明示的に付与しない限り患者情報を参照できない）");
        Assert.Empty(ProbeHits);
    }

    [Fact]
    [Trait("Req", "NFR-008-3")]
    public async Task NFR008_3_a_new_user_with_no_role_can_log_in_but_the_session_lists_no_permissions()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (browser, _) = await LoggedInAsync(tenant, "test-newcomer-01");

        using var session = await browser.GetAsync(AuthApi.Session);

        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        var permissions = (await JsonOf(session))?["permissions"]?.AsArray();
        Assert.NotNull(permissions);
        Assert.Empty(permissions);
    }

    [Fact]
    [Trait("Req", "NFR-008-3")]
    public async Task NFR008_3_a_user_who_is_not_yet_granted_a_role_cannot_use_the_admin_screens_either()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (browser, _) = await LoggedInAsync(tenant, "test-newcomer-01");

        using var settings = await browser.GetAsync("/api/settings");

        await AssertForbiddenAsync(settings, "職種のない利用者が設定を見る");
    }

    // ---- 操作の種類を足せる形（#85 の受入条件6） ----

    [Fact]
    [Trait("Req", "NFR-008-1")]
    public void NFR008_1_later_operations_such_as_prescription_and_lab_are_defined_as_kinds_with_the_physician_only_ones_marked()
    {
        // M3 以降の操作（処方・検査など）は、この段階では操作の種類の定義と認可の仕組みだけを用意する。
        // 後続のチケットが表の行を足せるよう、種類がすでに定義にある（拒む側の既定で動く）。
        var ids = ReadOperationDefinitions().Select(d => d.Id).ToHashSet(StringComparer.Ordinal);

        Assert.True(Req701Table.PhysicianOnly.IsSubsetOf(ids));
        Assert.Contains("prescription.print", ids);
        Assert.Contains("lab_result.confirm", ids);
    }

    // ---- REQ-703、NFR-015 の1：別の医療機関 ----

    [Fact]
    [Trait("Req", "REQ-703-1")]
    [Trait("Req", "NFR-015-1")]
    public async Task REQ703_1_an_admin_of_another_clinic_cannot_read_or_change_roles_of_staff_and_gets_the_same_answer_as_for_a_nonexistent_one()
    {
        var a = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var b = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        var (adminB, _) = await LoggedInAsync(b, "test-admin-01", Role.Admin);
        var (nurseA, staffA) = await LoggedInAsync(a, "test-nurse-01", Role.Nurse);
        var nonexistent = Guid.Parse("d0000000-0000-4000-8000-0000000000d0");

        using var writeOther = await adminB.SendAsync(HttpMethod.Put, AuthzApi.StaffRoles(staffA.StaffId), RolesBody(PhysicianNames));
        using var writeNone = await adminB.SendAsync(HttpMethod.Put, AuthzApi.StaffRoles(nonexistent), RolesBody(PhysicianNames));
        using var readOther = await adminB.GetAsync(AuthzApi.StaffRoleHistory(staffA.StaffId));
        using var readNone = await adminB.GetAsync(AuthzApi.StaffRoleHistory(nonexistent));

        Assert.Equal(HttpStatusCode.NotFound, writeNone.StatusCode);
        Assert.Equal(writeNone.StatusCode, writeOther.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, readNone.StatusCode);
        Assert.Equal(readNone.StatusCode, readOther.StatusCode);
        Assert.Equal(await writeNone.Content.ReadAsStringAsync(Ct), await writeOther.Content.ReadAsStringAsync(Ct));
        using var unchanged = await CallAsync(nurseA, "order.confirm");
        await AssertForbiddenAsync(unchanged, "Aの看護師の職種は変わっていない");
        var changesOfA = await ReadRoleChangesAsync(a, staffA.StaffId);
        Assert.DoesNotContain(changesOfA, x => x.After.Contains("physician"));
    }

    [Fact]
    [Trait("Req", "REQ-703-1")]
    [Trait("Req", "NFR-015-1")]
    public async Task REQ703_1_the_staff_role_table_shows_a_clinic_only_its_own_rows()
    {
        var a = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var b = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        _ = await CreateStaffAsync(a, "test-nurse-01", "試験 一郎", Role.Nurse);
        _ = await CreateStaffAsync(a, "test-clerk-01", "試験 二郎", Role.Clerk, Role.Admin);
        _ = await CreateStaffAsync(b, "test-nurse-01", "試験 三郎", Role.Nurse);

        var seenByA = await CountStaffRoleRowsVisibleToAsync(a);
        var seenByB = await CountStaffRoleRowsVisibleToAsync(b);

        Assert.Equal(3, seenByA); // 看護師1 + 医事職員 + 管理者
        Assert.Equal(1, seenByB);
    }

    [Fact]
    [Trait("Req", "REQ-703-1")]
    [Trait("Req", "NFR-015-1")]
    public async Task REQ703_1_the_same_login_id_in_another_clinic_does_not_inherit_the_roles()
    {
        var a = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var b = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        var (physicianA, _) = await LoggedInAsync(a, "test-user-01", Role.Physician);
        var (nurseB, _) = await LoggedInAsync(b, "test-user-01", Role.Nurse); // Bの同じ利用者IDは看護師

        using var inA = await CallAsync(physicianA, "order.confirm");
        using var inB = await CallAsync(nurseB, "order.confirm");

        Assert.Equal(HttpStatusCode.OK, inA.StatusCode);
        await AssertForbiddenAsync(inB, "Bの同じ利用者IDはAの職種を引き継がない");
    }
}
