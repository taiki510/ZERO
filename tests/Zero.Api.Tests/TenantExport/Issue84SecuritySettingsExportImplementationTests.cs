using System.Net;
using Zero.Api.Tests.Access;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>権限の設定の申請の書き出し・取り込みのうち、実装で決めたことの試験（#84 の実装F。docs/specs/staff-administration.md 21.7節）。実装者が、受入テストのほかに足した。</summary>
[Trait("Issue", "84")]
[Trait("Req", "SA-70")]
public sealed class Issue84SecuritySettingsExportImplementationTests : TenantExportTestBase
{
    private const string RequestFile = "access/staff_change_request.ndjson";
    private static readonly string[] NurseOnly = ["nurse"];

    /// <summary>既定に戻す申請（求めた値は JSON の null）が承認されている医療機関。</summary>
    private async Task<TestTenant> SeedAsync()
    {
        var tenant = await CreateTenantAsync("kakuu-84", "架空八四医院");
        var (a, _) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        var (b, _) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        async Task ApproveAsync(HttpResponseMessage asked)
        {
            using (asked)
            using (var approved = await StaffApproval.ApproveAsync(b, await StaffApproval.AcceptedIdAsync(asked))) Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        }

        await ApproveAsync(await SecuritySettings.PutAsync(a, SecuritySettings.Registration, NurseOnly, 0));
        await ApproveAsync(await SecuritySettings.PutDefaultAsync(a, SecuritySettings.Registration, 1));
        return tenant;
    }

    [Fact]
    public async Task SA70_a_request_to_go_back_to_the_default_is_written_and_read_back_unchanged()
    {
        const string Sql = "SELECT (to_jsonb(r) - 'tenant_id')::text FROM access.staff_change_request r WHERE tenant_id = @t ORDER BY id";
        var tenant = await SeedAsync();
        var before = await TextsAsync(Root.Database, Sql, ("t", tenant.Id));
        var target = await NewTargetAsync();

        await ImportOkAsync(target, await ExportOkAsync(tenant));

        Assert.Equal(2, before.Count);
        Assert.Equal(before, await TextsAsync(target.Database, Sql, ("t", tenant.Id)));
        Assert.Equal(["null"], await TextsAsync(target.Database, "SELECT requested_setting_value::text FROM access.staff_change_request WHERE tenant_id = @t AND base_setting_revision = 1", ("t", tenant.Id)));
    }

    [Fact]
    [Trait("Req", "SA-61")]
    [Trait("Hazard", "HZ-809")]
    public async Task SA70_SA61_an_approved_self_approval_left_behind_by_the_import_is_not_unrecorded_but_one_approved_after_it_still_is()
    {
        // 兼務の値と履歴は書き出さず、承認された申請だけが残る（14節）。差にすると、確かめても消す方法がない
        var tenant = await CreateTenantAsync("kakuu-84", "架空八四医院");
        var (sourceA, sourceAStaff) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        var (sourceB, sourceBStaff) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        static async Task AllowAsync(Browser requester, Browser approver)
        {
            using var asked = await StaffApproval.PutPolicyAsync(requester, true, 0);
            using var approved = await StaffApproval.ApproveAsync(approver, await StaffApproval.AcceptedIdAsync(asked));
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        }

        await AllowAsync(sourceA, sourceB);
        SecurityReview.AssertNothingUnrecorded(await SecurityReview.ConfirmOkAsync(sourceA), "元の医療機関：");
        var target = await NewTargetAsync();
        await ImportOkAsync(target, await ExportOkAsync(tenant));
        Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM access.staff_change_request WHERE tenant_id = @t AND kind = 'self_approval'", ("t", tenant.Id)));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM access.approval_policy_change WHERE tenant_id = @t", ("t", tenant.Id)));
        var (a, _) = await ReissueAndLoginAsync(target, tenant, sourceAStaff.User.UserId, sourceAStaff.User.DisplayName);
        var (b, _) = await ReissueAndLoginAsync(target, tenant, sourceBStaff.User.UserId, sourceBStaff.User.DisplayName);

        SecurityReview.AssertNothingUnrecorded(await SecurityReview.ConfirmOkAsync(a), "取り込んだ直後：");
        SecurityReview.AssertNothingUnrecorded(await SecurityReview.DiffAsync(b), "確かめた後：");

        await AllowAsync(a, b); // 取り込んだ先で、もう一度認める
        SecurityReview.AssertNothingUnrecorded(await SecurityReview.DiffAsync(b), "取り込んだ後の承認：");
        await ExecAsync(target.Database, "SET session_replication_role = replica; DELETE FROM access.approval_policy_change WHERE tenant_id = @t; DELETE FROM access.approval_policy WHERE tenant_id = @t", ("t", tenant.Id));
        var missing = SecurityReview.Of(await SecurityReview.DiffAsync(b), Difference.Unrecorded).Where(e => (bool?)e["after"]?["selfApproval"] == true).ToList();
        Assert.Equal([Difference.MissingRow], missing.Select(e => (string?)e["unrecordedReason"])); // 取り込みの後に承認されたのに行がないものは、今までどおり差に出る
    }

    [Theory]
    [InlineData("""["nurse\u0000ZQNUL"]""")]
    [InlineData("""["\ud800ZQNUL"]""")]
    [InlineData("""{"\u0000ZQNUL":[]}""")]
    [InlineData("""{"\ud800ZQNUL":[]}""")]
    [InlineData("""[{"a":["\u0000ZQNUL"]}]""")]
    [InlineData("[1e1000000]")]
    [InlineData("[1e-1000000]")]
    [Trait("Issue", "1283")]
    public async Task SA70_a_well_formed_json_value_that_jsonb_refuses_is_rejected_with_the_rule_and_the_file(string value)
    {
        // JSON としては正しいので、形の確かめを通り抜けて INSERT で止まる値（書き出しの項目は、JSON の文字列表現）
        var tenant = await SeedAsync();
        var folder = Clone(await ExportOkAsync(tenant));
        Rewrite(folder, RequestFile, rows =>
        {
            rows[0]["requestedSettingValue"] = value;
            return rows;
        });
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, folder);

        Assert.True(exit == 1, $"拒まれない（{exit}）");
        Assert.Contains("value.invalid", output, StringComparison.Ordinal);
        Assert.Contains(RequestFile, output, StringComparison.Ordinal);
        Assert.DoesNotContain("ZQNUL", output, StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM access.user_account WHERE tenant_id = @t", ("t", tenant.Id)));
    }
}
