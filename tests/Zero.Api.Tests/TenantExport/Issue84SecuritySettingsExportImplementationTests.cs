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
