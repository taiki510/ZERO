using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>診療科の版と変更の記録の書き出し・取り込み（#1635、tenant-export.md 36節）。職員・診療科はすべて架空。</summary>
[Trait("Issue", "1635")]
public sealed class Issue1635DepartmentExportTests : TenantExportTestBase
{
    private const string Admin = "/api/admin/departments";
    private const string Departments = "reception/department.ndjson";
    private const string Changes = "reception/department_change.ndjson";

    private const string Facts =
        "SELECT format('%s|%s|%s|%s|%s|%s|%s', department_id, kind, name, previous_name, active, revision, changed_by) FROM reception.department_change ORDER BY department_id, revision";

    /// <summary>診療科を足し、名前を変え、使わないにした医療機関。</summary>
    private async Task<TestTenant> SeedChangedAsync()
    {
        var (tenant, _, _, _, _) = await SeedLightAsync();
        var (admin, _) = await LoginStaffAsync(tenant, "test-admin-09", "架空 管理九", Role.Admin);
        var first = await admin.PostAsync(Admin, new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["name"] = "内科", ["displayOrder"] = 10 });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var added = await admin.PostAsync(Admin, new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["name"] = "小児科", ["displayOrder"] = 20 });
        var id = (string)(await JsonOf(added))!["departmentId"]!;
        var renamed = await admin.SendAsync(HttpMethod.Put, $"{Admin}/{id}", new JsonObject { ["name"] = "小児内科", ["displayOrder"] = 20, ["active"] = true, ["expectedRevision"] = 1 });
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        var stopped = await admin.SendAsync(HttpMethod.Put, $"{Admin}/{id}", new JsonObject { ["name"] = "小児内科", ["displayOrder"] = 20, ["active"] = false, ["expectedRevision"] = 2 });
        Assert.Equal(HttpStatusCode.OK, stopped.StatusCode);
        return tenant;
    }

    [Fact]
    public async Task Changes_survive_export_and_import()
    {
        var tenant = await SeedChangedAsync();
        var before = await TextsAsync(Root.Database, Facts);
        Assert.Equal(4, before.Count);

        var (target, _) = await RoundTripAsync(tenant);
        await using (target)
        {
            Assert.Equal(before, await TextsAsync(target.Database, Facts));
        }
    }

    [Theory]
    [InlineData("name")]
    [InlineData("active")]
    [InlineData("missing-latest")]
    public async Task An_export_whose_history_does_not_match_the_department_is_refused(string tampering)
    {
        var folder = await ExportOkAsync(await SeedChangedAsync());
        var tampered = Clone(folder);
        Rewrite(tampered, Changes, rows =>
        {
            var latest = rows.Single(r => (int)r["revision"]! == 3);
            if (tampering == "name")
            {
                latest["name"] = "架空の別の科";
            }
            else if (tampering == "active")
            {
                latest["active"] = true;
            }
            else
            {
                rows.Remove(latest);
            }

            return rows;
        });
        Assert.Contains(RowsOf(tampered, Departments), r => (int)r["revision"]! == 3);

        await using var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, tampered);
        Assert.NotEqual(0, exit);
        Assert.Contains("reception.department_history_mismatch", output, StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM reception.department"));
    }
}
