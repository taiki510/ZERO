using System.Net;
using Npgsql;
using Zero.Api.Tests.Access;
using Zero.Api.Tests.Auth;
using Zero.Modules.Access;

namespace Zero.Api.Tests.Authorization;

/// <summary>
/// #85 の実装担当が足した試験。qa の受入テストが含めなかった設計メモの試験（tenant-settings.md の T-F2・T-F3）、
/// #85 の申し送り（管理者1人でのなりすまし、最後の管理者）、DB の制約で守る不変条件、設定のAPIの境界を確かめる。
/// </summary>
public sealed class AuthorizationImplementationTests : AuthzTestBase
{
    private static readonly OperationPolicy.SettingReader MustNotRead =
        (_, _) => throw new InvalidOperationException("設定を読んではいけない段で読んだ");

    private static readonly string[] NurseOnly = ["nurse"];

    // ---- T-F2：医師だけの判定は設定を読まない ----

    [Theory]
    [InlineData("order.confirm")]
    [InlineData("order.nutrition_request.confirm")]
    [InlineData("record.physician.write")]
    [InlineData("verbal_order.confirm")]
    [Trait("Req", "REQ-701-2")]
    public async Task REQ701_2_the_physician_only_decision_refuses_non_physicians_without_reading_any_setting(string id)
    {
        var operation = Operation.All.Single(o => o.Id == id);
        foreach (var roles in new[] { new[] { StaffRole.Nurse }, [StaffRole.Clerk, StaffRole.Admin], [StaffRole.Nurse, StaffRole.Dietitian, StaffRole.Clerk, StaffRole.Admin] })
        {
            Assert.False(await OperationPolicy.IsAllowedAsync(operation, roles.ToHashSet(), MustNotRead, Ct));
        }

        Assert.True(await OperationPolicy.IsAllowedAsync(operation, new HashSet<StaffRole> { StaffRole.Physician }, MustNotRead, Ct));
    }

    [Fact]
    [Trait("Req", "NFR-008-3")]
    public async Task NFR008_3_the_by_setting_cell_reads_the_setting_only_when_no_role_already_allows_the_operation()
    {
        var reads = 0;
        OperationPolicy.SettingReader counting = (_, _) =>
        {
            reads++;
            return ValueTask.FromResult<IReadOnlySet<StaffRole>>(new HashSet<StaffRole>());
        };

        Assert.True(await OperationPolicy.IsAllowedAsync(Operation.PatientRegister, new HashSet<StaffRole> { StaffRole.Nurse, StaffRole.Clerk }, counting, Ct));
        Assert.Equal(0, reads); // 医事職員が「○」なので読まない
        Assert.False(await OperationPolicy.IsAllowedAsync(Operation.PatientRegister, new HashSet<StaffRole> { StaffRole.Nurse }, counting, Ct));
        Assert.Equal(1, reads); // 看護師は「△」で、設定が空なら許さない
        Assert.False(await OperationPolicy.IsAllowedAsync(Operation.PatientRegister, new HashSet<StaffRole>(), MustNotRead, Ct));
    }

    // ---- T-F3：権限の設定の定義が医師だけの操作に触れない（起動時の検査） ----

    [Fact]
    [Trait("Req", "REQ-701-2")]
    public void REQ701_2_the_registered_permission_settings_pass_the_startup_check()
    {
        PermissionSettings.EnsureSafe(PermissionSettings.All);
        Assert.All(PermissionSettings.All, d => Assert.DoesNotContain(d.Operation, PhysicianOnlyOperations.All));
    }

    public static TheoryData<string, string, StaffRole[]> ViolatingDefinitions => new()
    {
        { "staff.order_confirm_roles", "order.confirm", [StaffRole.Nurse] }, // 医師だけの操作
        { "staff.verbal_order_confirm_roles", "verbal_order.confirm", [StaffRole.Nurse] },
        { "staff.patient_registration_roles", "patient.register", [StaffRole.Dietitian] }, // 「△」の外（×）
        { "staff.patient_registration_roles", "patient.register", [StaffRole.Clerk] }, // 「△」の外（○）
        { "staff.lab_result_confirm_roles", "lab_result.confirm", [StaffRole.Nurse] }, // 表で × の操作を設定で広げる
        { "orders.delegated", "delegated_entry.record", [StaffRole.Nurse] }, // このモジュールの先頭でない
    };

    [Theory]
    [MemberData(nameof(ViolatingDefinitions))]
    [Trait("Req", "REQ-701-2")]
    public void REQ701_2_a_definition_that_widens_a_physician_only_or_non_delta_cell_stops_the_startup(string key, string operationId, StaffRole[] candidates)
    {
        var definition = new PermissionSettingDefinition(key, Operation.All.Single(o => o.Id == operationId), candidates);

        Assert.Throws<InvalidOperationException>(() => PermissionSettings.EnsureSafe([definition]));
    }

    [Fact]
    [Trait("Req", "REQ-701-2")]
    public void REQ701_2_two_definitions_for_the_same_operation_or_key_stop_the_startup()
    {
        var one = new PermissionSettingDefinition("staff.a", Operation.PrescriptionPrint, StaffRole.Nurse);
        var sameOperation = new PermissionSettingDefinition("staff.b", Operation.PrescriptionPrint, StaffRole.Nurse);
        var sameKey = new PermissionSettingDefinition("staff.a", Operation.PatientRegister, StaffRole.Nurse);

        Assert.Throws<InvalidOperationException>(() => PermissionSettings.EnsureSafe([one, sameOperation]));
        Assert.Throws<InvalidOperationException>(() => PermissionSettings.EnsureSafe([one, sameKey]));
    }

    // ---- 管理者1人でのなりすましを防ぐ（authentication.md 9節、#85 の申し送り） ----

    private async Task<(TestTenant Tenant, Browser AdminA, Browser AdminB, TestStaff User)> TwoAdminsAndUserAsync()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (adminA, _) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        var (adminB, _) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        var user = await CreateStaffAsync(tenant, "test-physician-01", "試験 一郎", Role.Physician);
        return (tenant, adminA, adminB, user);
    }

    private static Task<HttpResponseMessage> ResetAsync(Browser admin, TestStaff user) =>
        admin.PostAsync(AuthApi.AdminResetPassword(user.User.UserId), new { identityVerificationMethod = "窓口で職員証を確認" });

    private static Task<HttpResponseMessage> EnrolAsync(Browser admin, TestStaff user) =>
        admin.SendAsync(HttpMethod.Put, AuthApi.EnrollSecondFactor + "/" + user.User.UserId, AuthApi.EnrollSecondFactorBody);

    [Fact]
    [Trait("Req", "NFR-006-1")]
    public async Task NFR006_1_the_admin_who_enrolled_the_second_factor_cannot_also_reset_the_password_and_another_admin_can()
    {
        var (_, adminA, adminB, user) = await TwoAdminsAndUserAsync();

        using var enrol = await EnrolAsync(adminA, user);
        using var resetBySame = await ResetAsync(adminA, user);
        using var resetByOther = await ResetAsync(adminB, user);

        Assert.Equal(HttpStatusCode.OK, enrol.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, resetBySame.StatusCode);
        Assert.Equal(HttpStatusCode.OK, resetByOther.StatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-006-1")]
    public async Task NFR006_1_the_admin_who_issued_the_temporary_password_cannot_also_enrol_the_second_factor_and_another_admin_can()
    {
        var (_, adminA, adminB, user) = await TwoAdminsAndUserAsync();

        using var reset = await ResetAsync(adminA, user);
        using var enrolBySame = await EnrolAsync(adminA, user);
        using var enrolByOther = await EnrolAsync(adminB, user);

        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, enrolBySame.StatusCode);
        Assert.Equal(HttpStatusCode.OK, enrolByOther.StatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-006-1")]
    public async Task NFR006_1_in_a_clinic_with_a_single_admin_both_are_allowed_and_both_leave_the_admin_in_the_record()
    {
        // 別の管理者がいない医療機関では止めない（#121 の仮の方針：記録を条件に受け入れる）。どちらも操作した管理者が記録に残る。
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        var user = await CreateStaffAsync(tenant, "test-physician-01", "試験 一郎", Role.Physician);

        using var enrol = await EnrolAsync(admin, user);
        using var reset = await ResetAsync(admin, user);

        Assert.Equal(HttpStatusCode.OK, enrol.StatusCode);
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        var events = await ReadAuthAuditAsync(tenant);
        Assert.Contains(events, e => e.Action is "second_factor.enrol" or "second_factor.replace" && e.SubjectUserId == user.User.UserId && e.Body.Contains("actor=test-admin-01", StringComparison.Ordinal));
        Assert.Contains(events, e => e.Action == "password.reset" && e.SubjectUserId == user.User.UserId && e.Body.Contains("actor=test-admin-01", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "NFR-006-1")]
    public async Task NFR006_1_the_same_admin_sending_the_reset_and_the_enrolment_at_once_gets_only_one_of_them()
    {
        // PR #125 のレビュー S-1：対象の利用者の行をロックせずに判定すると、同時に送った2つの要求がどちらも相手の書く前の行を見て通る
        // （ロックのない実装では、レビューの再現で15回中14回、両方が 200 になった）。行をロックしてから読み直すので、必ず片方だけが通る。
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (adminA, _) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        _ = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);

        for (var i = 1; i <= 10; i++)
        {
            var user = await CreateStaffAsync(tenant, $"test-physician-{i:D2}", "試験 一郎", Role.Physician);

            var responses = await Task.WhenAll(EnrolAsync(adminA, user), ResetAsync(adminA, user));

            Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
            foreach (var response in responses) response.Dispose();
        }
    }

    [Fact]
    [Trait("Req", "NFR-006-1")]
    [Trait("Req", "NFR-009-1")]
    [Trait("Req", "SA-13")]
    [Trait("Issue", "84")]
    public async Task NFR006_1_NFR009_1_an_admin_cannot_remove_the_other_admins_role_alone_and_so_cannot_do_both_the_enrolment_and_the_reset()
    {
        // #84 の実装Bまでは「限界の試験」だった（PR #125 のレビュー S-2。authorization.md 7.1節）：管理者Aが管理者Bから管理者の職種を外すと、
        // A は1人で同じ利用者の再設定と2つ目の要素の登録の両方を行えた。管理者の職種を外す変更に別の管理者の承認を求めて（NFR-009）、この道を塞ぐ。
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (adminA, _) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        var (_, adminBStaff) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        var adminB = adminBStaff.StaffId;
        var user = await CreateStaffAsync(tenant, "test-physician-01", "試験 一郎", Role.Physician);

        using var demote = await adminA.SendAsync(HttpMethod.Put, AuthzApi.StaffRoles(adminB), new { roles = NurseOnly, reason = "配置換え（試験）", rolesRevision = 0 });
        var request = await StaffApproval.AcceptedIdAsync(demote);
        using var approve = await StaffApproval.ApproveAsync(adminA, request); // 申請した本人は承認できない
        using var enrol = await EnrolAsync(adminA, user);
        using var reset = await ResetAsync(adminA, user);

        Assert.Equal(HttpStatusCode.Conflict, approve.StatusCode);
        Assert.Equal(HttpStatusCode.OK, enrol.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, reset.StatusCode);
        Assert.Empty(await ReadRoleChangesAsync(tenant, adminB));
        Assert.Equal(("admin", 0), await StaffApproval.RolesAsync(Root, adminB));
        Assert.DoesNotContain(await ReadAuthAuditAsync(tenant), e => e.Action == "password.reset" && e.SubjectUserId == user.User.UserId);
    }

    // ---- 最後の管理者 ----

    [Fact]
    [Trait("Req", "REQ-701-3")]
    public async Task REQ701_3_the_last_admin_cannot_lose_the_admin_role_and_nothing_is_recorded()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, adminStaff) = await LoggedInAsync(tenant, "test-admin-01", Role.Physician, Role.Admin);

        using var demote = await admin.SendAsync(HttpMethod.Put, AuthzApi.StaffRoles(adminStaff.StaffId), RolesBody(PhysicianNames));

        Assert.Equal(HttpStatusCode.Conflict, demote.StatusCode);
        Assert.Empty(await ReadRoleChangesAsync(tenant, adminStaff.StaffId));
        using var stillAdmin = await admin.GetAsync("/api/settings");
        Assert.Equal(HttpStatusCode.OK, stillAdmin.StatusCode);
    }

    // ---- DB の制約で守る不変条件 ----

    [Theory]
    [InlineData("ARRAY['nurse','unknown']::text[]")]
    [InlineData("ARRAY['nurse','nurse']::text[]")]
    [Trait("Req", "REQ-701-4")]
    public async Task REQ701_4_the_database_refuses_an_unknown_or_duplicated_role_even_when_written_directly(string roles)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var staff = await CreateStaffAsync(tenant, "test-nurse-01", "試験 花子", Role.Nurse);
        await using var connection = await new TenantIsolation.IsolationDb(Root).OpenAppAsync();
        await using var transaction = await TenantIsolation.IsolationDb.BeginForAsync(connection, tenant.Id.ToString());
        await using var command = new NpgsqlCommand($"UPDATE access.staff SET roles = {roles} WHERE id = @id", connection, transaction); // 埋め込むのは InlineData の定数だけ
        command.Parameters.AddWithValue("id", staff.StaffId);

        var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
    }

    [Theory]
    [InlineData("staff_role_change")]
    [InlineData("authorization_denial")]
    [InlineData("permission_setting_change")]
    [InlineData("staff")]
    [InlineData("permission_setting")]
    [Trait("Req", "REQ-701-3")]
    public async Task REQ701_3_the_application_role_cannot_delete_records_and_cannot_rewrite_the_append_only_ones(string table)
    {
        _ = NewBrowser(); // アプリを起動する（移行は当て済み）
        await using var connection = await new TenantIsolation.IsolationDb(Root).OpenAppAsync();
        var appendOnly = table is "staff_role_change" or "authorization_denial" or "permission_setting_change";
        foreach (var privilege in appendOnly ? new[] { "UPDATE", "DELETE", "TRUNCATE" } : ["DELETE", "TRUNCATE"])
        {
            await using var command = new NpgsqlCommand("SELECT has_table_privilege(@t, @p)", connection);
            command.Parameters.AddWithValue("t", "access." + table);
            command.Parameters.AddWithValue("p", privilege);
            Assert.False((bool)(await command.ExecuteScalarAsync(Ct))!, $"{table} に {privilege}");
        }

        if (appendOnly)
        {
            // 列単位の UPDATE は has_table_privilege では見えない（lessons、PR #98）。追記だけの表は、どの列も書き換えられないことを確かめる。
            await using var command = new NpgsqlCommand("SELECT has_any_column_privilege(@t, 'UPDATE')", connection);
            command.Parameters.AddWithValue("t", "access." + table);
            Assert.False((bool)(await command.ExecuteScalarAsync(Ct))!, $"{table} のどれかの列に UPDATE");
        }
    }

    [Theory]
    [InlineData(Role.Nurse)] // 医師の列には「×」がない
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Clerk)]
    [InlineData(Role.Admin)]
    [Trait("Req", "REQ-701-1")]
    public async Task REQ701_1_a_cell_marked_x_refuses_the_view_operation_too(Role role)
    {
        // 受入テストは「×」の欄の書く操作だけを呼ぶ。見る操作（.view）も拒まれることを確かめる（PR #125 のコードレビュー 推奨3）。
        // 管理者は表の列にないので、すべての行が「×」。
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (browser, _) = await LoggedInAsync(tenant, "test-staff-01", role);
        var rows = Req701Table.Rows.Where(r => r.For(role) == Cell.No).ToList();
        Assert.NotEmpty(rows);

        foreach (var row in rows)
        {
            using var response = await CallAsync(browser, row.ViewId);
            await AssertForbiddenAsync(response, $"{RoleNames.Of(role)} が {row.ViewId}");
        }

        Assert.DoesNotContain(ProbeHits, hit => rows.Any(r => r.ViewId == hit));
    }

    // ---- 設定のAPIの境界 ----

    [Fact]
    [Trait("Req", "REQ-701-3")]
    public async Task REQ701_3_sending_the_same_setting_change_twice_is_refused_with_409_and_saved_once()
    {
        // 1人で変えられる（兼務を許した）医療機関で見る。許していない医療機関での送り直し（同じ申請が返る）は、Issue84PermissionSettingApprovalTests の SA62_sending_the_same_change_twice_… にある
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        await StaffApproval.AllowSelfApprovalInDbAsync(Root, tenant.Id);
        var (admin, _) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);

        using var first = await PutSettingAsync(admin, "staff.prescription_print_roles", NurseOnly);
        using var second = await PutSettingAsync(admin, "staff.prescription_print_roles", NurseOnly);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(1, (await JsonOf(second))?["revision"]?.GetValue<long>());
        Assert.Single(await SecuritySettings.PermissionChangesAsync(Root, tenant)); // 保存は1回だけ
    }

    [Theory]
    [InlineData(true)] // 兼務を許した医療機関：それぞれ1人で変える
    [InlineData(false)] // 許していない医療機関：申請が1つだけできて、もう1人の承認で変わる（#84 の実装F）
    [Trait("Req", "REQ-701-3")]
    public async Task REQ701_3_two_admins_changing_the_same_setting_at_once_from_the_same_revision_leave_exactly_one_change(bool alone)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (adminA, _) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        var (adminB, _) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        await ChangePermissionSettingAsync(adminA, adminB, "staff.delegated_entry.record", NurseOnly);
        if (alone) await StaffApproval.AllowSelfApprovalInDbAsync(Root, tenant.Id);

        var responses = await Task.WhenAll(
            PutSettingAsync(adminA, "staff.delegated_entry.record", ClerkOnly, expectedRevision: 1),
            PutSettingAsync(adminB, "staff.delegated_entry.record", NurseAndClerk, expectedRevision: 1));

        Assert.Equal([alone ? HttpStatusCode.OK : HttpStatusCode.Accepted, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        var byA = responses[0].IsSuccessStatusCode;
        if (!alone)
        {
            Assert.Single(await SecuritySettings.PermissionChangesAsync(Root, tenant)); // まだ変わっていない
            await ApproveSettingAsync(responses[byA ? 0 : 1], byA ? adminB : adminA);
        }

        foreach (var response in responses) response.Dispose();
        var changes = await SecuritySettings.PermissionChangesAsync(Root, tenant);
        Assert.Equal([1L, 2L], changes.Select(c => c.Revision));
        Assert.Equal((byA ? "test-admin-01" : "test-admin-02", byA ? "clerk" : "clerk,nurse"),
            (changes[1].ChangedBy, string.Join(",", StaffDirectoryApi.Names(System.Text.Json.Nodes.JsonNode.Parse(changes[1].New!))))); // 残ったのは、通った人の値
    }

    private static readonly string[] ClerkOnly = ["clerk"];

    [Fact]
    [Trait("Req", "REQ-701-3")]
    public async Task REQ701_3_going_back_to_the_default_narrows_again_from_the_next_request()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        var (approver, _) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        var (nurse, _) = await LoggedInAsync(tenant, "test-nurse-01", Role.Nurse);
        await ChangePermissionSettingAsync(admin, approver, "staff.prescription_print_roles", NurseOnly);
        using var allowed = await CallAsync(nurse, "prescription.print");

        using var reset = await admin.SendAsync(HttpMethod.Put, AuthzApi.Setting("staff.prescription_print_roles"), new { useDefault = true, expectedRevision = 1, reason = "試験のため" });
        await ApproveSettingAsync(reset, approver);
        using var refused = await CallAsync(nurse, "prescription.print");

        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        await AssertForbiddenAsync(refused, "既定値に戻した後");
    }

    [Fact]
    [Trait("Req", "REQ-701-3")]
    public async Task REQ701_3_a_setting_change_without_a_reason_is_rejected()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);

        using var response = await admin.SendAsync(HttpMethod.Put, AuthzApi.Setting("staff.prescription_print_roles"), new { value = NurseOnly, useDefault = false, expectedRevision = 0, reason = " " });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---- セッションの応答と、ロック中 ----

    [Fact]
    [Trait("Req", "NFR-008-2")]
    public async Task NFR008_2_the_session_lists_the_operations_of_the_roles_for_the_screen_and_a_locked_session_can_do_nothing()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (nurse, _) = await LoggedInAsync(tenant, "test-nurse-01", Role.Nurse);

        using var session = await nurse.GetAsync(AuthApi.Session);
        var permissions = (await JsonOf(session))!["permissions"]!.AsArray().Select(p => p!.GetValue<string>()).ToList();
        Assert.Contains("procedure.execution.record", permissions);
        Assert.Contains("billing.operate.view", permissions);
        Assert.DoesNotContain("billing.operate", permissions);
        Assert.DoesNotContain("order.confirm", permissions);
        Assert.DoesNotContain(AccessModule.AdminPermission, permissions);

        using var locked = await nurse.PostAsync(AuthApi.Lock);
        using var whileLocked = await CallAsync(nurse, "procedure.execution.record");
        Assert.Equal(HttpStatusCode.Forbidden, whileLocked.StatusCode);
        Assert.DoesNotContain("procedure.execution.record", ProbeHits);
    }
}
