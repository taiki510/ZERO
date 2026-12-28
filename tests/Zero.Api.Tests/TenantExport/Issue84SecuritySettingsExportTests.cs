using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Access;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 安全設定と書き出し・取り込み（#84 の実装F。SA-70 のうち実装Fの分・SA-61。docs/specs/staff-administration.md 11.2・14節）。実装前の受入テスト。
/// 取り込んだ先は「前回なし」から始まり、元の連鎖にしか監査のない履歴を「記録がない差」と言わない。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
[Trait("Req", "SA-70")]
public sealed class Issue84SecuritySettingsExportTests : TenantExportTestBase
{
    private const string RequestFile = "access/staff_change_request.ndjson";

    private static readonly string[] Rows =
    [
        "SELECT (to_jsonb(r) - 'tenant_id')::text FROM access.staff_change_request r WHERE tenant_id = @t ORDER BY id",
        "SELECT (to_jsonb(d) - 'tenant_id')::text FROM access.staff_change_decision d WHERE tenant_id = @t ORDER BY change_request_id",
    ];

    private static async Task<Guid> RequestSettingAsync(Browser admin, string key, params string[] roles)
    {
        using var response = await SecuritySettings.PutAsync(admin, key, roles, await SecuritySettings.RevisionAsync(admin, key));
        return await StaffApproval.AcceptedIdAsync(response);
    }

    private static async Task ApproveAsync(Browser admin, Guid id)
    {
        using var response = await StaffApproval.ApproveAsync(admin, id);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"承認が {(int)response.StatusCode}");
    }

    private static async Task<List<string>> RowsAsync(TestDatabase db, Guid tenant)
    {
        var all = new List<string>();
        foreach (var sql in Rows) all.AddRange(await TextsAsync(db, sql, ("t", tenant)));
        return all;
    }

    /// <summary>承認された権限の設定・承認待ちの権限の設定・承認された職種の変更・`auth.*` の変更・確かめた記録がある医療機関。</summary>
    private async Task<(TestTenant Tenant, TestStaff A, TestStaff B, TestStaff Nurse, Guid Pending)> SeedAsync()
    {
        var tenant = await CreateTenantAsync("kakuu-84", "架空八四医院");
        var (a, aStaff) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        var (b, bStaff) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        await ApproveAsync(b, await RequestSettingAsync(a, SecuritySettings.Registration, "nurse"));
        await ApproveAsync(a, await RequestSettingAsync(b, SecuritySettings.Registration)); // 前の値がある申請
        using (var roles = await StaffApproval.PutRolesAsync(a, nurse.StaffId, 0, StaffApproval.Reason, Role.Nurse, Role.Clerk)) await ApproveAsync(b, await StaffApproval.AcceptedIdAsync(roles));
        await SecuritySettings.PutOkAsync(a, SecuritySettings.LockoutCount, 3);
        await SecurityReview.ConfirmOkAsync(a);
        return (tenant, aStaff, bStaff, nurse, await RequestSettingAsync(a, SecuritySettings.DelegatedRecord, "nurse", "clerk"));
    }

    [Fact]
    [Trait("Req", "SA-61")]
    [Trait("Req", "NFR-009-2")]
    public async Task SA70_SA61_an_imported_clinic_starts_without_a_previous_confirmation_and_its_old_history_is_not_reported_as_unrecorded()
    {
        var s = await SeedAsync();
        var before = await RowsAsync(Root.Database, s.Tenant.Id);
        Assert.Equal(4 + 3, before.Count);
        var folder = await ExportOkAsync(s.Tenant);
        foreach (var file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories)) // 認証の設定・その理由・確かめた記録は書き出さない（14節）
        {
            var text = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
            Assert.False(text.Contains(SecuritySettings.LockoutCount, StringComparison.Ordinal), $"{Path.GetFileName(file)} に認証の設定が出ている");
        }

        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);

        Assert.Equal(before, await RowsAsync(target.Database, s.Tenant.Id)); // API で作った権限の設定の申請・決定は、そのまま往復する
        foreach (var table in new[] { "auth_setting", "auth_setting_change", "permission_setting", "permission_setting_change", "security_review" })
            Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM access.{table} WHERE tenant_id = @t", ("t", s.Tenant.Id)));

        var (a, _) = await ReissueAndLoginAsync(target, s.Tenant, s.A.User.UserId, s.A.User.DisplayName);
        var (b, _) = await ReissueAndLoginAsync(target, s.Tenant, s.B.User.UserId, s.B.User.DisplayName);
        var first = await SecurityReview.DiffAsync(a);
        Assert.True(first["previous"] is null, "取り込んだ医療機関に、前回の確かめがある");
        SecurityReview.AssertNothingUnrecorded(first, "取り込んだ直後：");
        Assert.Equal(("5", "[]"), (SecurityReview.CurrentSetting(first, SecuritySettings.LockoutCount), SecurityReview.CurrentSetting(first, SecuritySettings.Registration)));

        using (var old = await StaffApproval.ApproveAsync(b, s.Pending)) await StaffUsage.AssertProblemAsync(old, HttpStatusCode.Conflict, StaffApproval.RequesterChanged);
        await ApproveAsync(b, await RequestSettingAsync(a, SecuritySettings.DelegatedRecord, "nurse")); // 出し直せば通る
        await SecuritySettings.PutOkAsync(a, SecuritySettings.LockoutCount, 4);
        using (var roles = await StaffApproval.PutRolesAsync(a, s.Nurse.StaffId, 1, StaffApproval.Reason, Role.Nurse)) await ApproveAsync(b, await StaffApproval.AcceptedIdAsync(roles));
        SecurityReview.AssertNothingUnrecorded(await SecurityReview.ConfirmOkAsync(b), "取り込んだ後の変更：");

        // 対照：取り込んだ後の、記録のない変更は見つかる（今の値と履歴の最後が違う）
        await ExecAsync(target.Database, "UPDATE access.auth_setting SET lockout_failure_count = 10 WHERE tenant_id = @t", ("t", s.Tenant.Id));
        var direct = SecurityReview.Only(await SecurityReview.DiffAsync(a), Difference.Unrecorded, SecuritySettings.LockoutCount);
        Assert.Equal(Difference.CurrentMismatch, (string?)direct["unrecordedReason"]);
    }

    [Theory]
    [InlineData("requestedSettingValue")]
    [InlineData("baseSettingValue")]
    [Trait("Issue", "1283")]
    public async Task SA70_a_setting_value_that_the_database_cannot_hold_is_rejected_with_the_rule_and_the_line_and_nothing_is_written(string field)
    {
        // #1283 のセキュリティの推奨 R3：NUL を含む値は jsonb に入らない。今は SQLSTATE だけが出て、どの行を直せばよいか分からない
        var s = await SeedAsync();
        var folder = Clone(await ExportOkAsync(s.Tenant));
        var line = 0;
        Rewrite(folder, RequestFile, rows =>
        {
            line = rows.FindIndex(r => (string?)r["kind"] == "permission_setting" && r[field] is not null) + 1;
            Assert.True(line > 0, $"{field} のある申請がない");
            rows[line - 1][field] = new JsonArray("nurse\u0000ZQNUL");
            return rows;
        });
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, folder);

        Assert.True(exit == 1, $"jsonb に入らない {field} が拒まれない（{exit}）");
        Assert.Contains("規則", output, StringComparison.Ordinal);
        Assert.Contains(RequestFile, output, StringComparison.Ordinal);
        Assert.Matches($@"(?<!\d){line}(?!\d)", output);
        Assert.DoesNotContain("ZQNUL", output, StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM access.user_account WHERE tenant_id = @t", ("t", s.Tenant.Id)));
    }
}
