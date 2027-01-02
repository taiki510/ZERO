using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #1641：対応づける管理者の画面の一覧（GET /api/billing/mappings）と、別の管理者が先に変えた対応を上書きしないこと（expectedReceiptCode）。
/// 患者・職員・診療科はすべて架空。
/// </summary>
public sealed class Issue1641MappingTests : Issue427Base
{
    private const string Mappings = "/api/billing/mappings";

    private static async Task<JsonNode> MappingsAsync(Browser browser)
    {
        var response = await browser.GetAsync(Mappings);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"一覧が {(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static JsonNode Row(JsonNode all, string list, string key, Guid id) =>
        Assert.Single(all[list]!.AsArray(), r => (Guid)r![key]! == id)!;

    private static async Task AssertConflictAsync(HttpResponseMessage response, string type)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{(int)response.StatusCode}: {text}");
        Assert.Equal("urn:zero:problem:" + type, (string?)JsonNode.Parse(text)!["type"]);
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    public async Task The_admin_list_shows_unlinked_departments_and_physicians_including_stopped_ones_and_the_current_codes()
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminAsync(s);
        var (_, stopped) = await LoginStaffAsync(s.Tenant, "test-user-14", "架空 停止医師", Role.Physician);
        var (_, former) = await LoginStaffAsync(s.Tenant, "test-user-15", "架空 元医師", Role.Physician);
        await LinkPhysicianOkAsync(admin, former.StaffId, "D0009");
        await AdminRunAsync($"UPDATE access.staff SET roles = ARRAY['nurse'], roles_revision = roles_revision + 1 WHERE id = '{former.StaffId}'");
        await AdminRunAsync($"UPDATE access.user_account SET usage_status = 'suspended', usage_revision = usage_revision + 1 WHERE id = (SELECT user_id FROM access.staff WHERE id = '{stopped.StaffId}')");
        await LinkDepartmentOkAsync(admin, s.Diabetes, DiabetesReceiptCode);

        var all = await MappingsAsync(admin);

        Assert.Null(Row(all, "departments", "departmentId", s.Internal)["link"]);
        Assert.Equal(DiabetesReceiptCode, (string?)Row(all, "departments", "departmentId", s.Diabetes)["link"]!["receiptDepartmentCode"]);
        var doctor = Row(all, "physicians", "staffId", s.PhysicianStaff.StaffId);
        Assert.Null(doctor["link"]);
        Assert.True((bool)doctor["isPhysician"]!);
        Assert.Equal("suspended", (string?)Row(all, "physicians", "staffId", stopped.StaffId)["usageStatus"]);
        var old = Row(all, "physicians", "staffId", former.StaffId);
        Assert.False((bool)old["isPhysician"]!);
        Assert.Equal("D0009", (string?)old["link"]!["receiptPhysicianCode"]);
        Assert.Equal("架空 管理者", (string?)old["link"]!["linkedBy"]!["displayName"]);
        Assert.DoesNotContain(all["physicians"]!.AsArray(), r => (Guid)r!["staffId"]! == s.ClerkStaffId);
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task Only_the_mapping_permission_can_read_the_admin_list()
    {
        var s = await SetUpReceptionAsync();
        var (nurse, _) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 看護一", Role.Nurse);
        var (dietitian, _) = await LoginStaffAsync(s.Tenant, "test-user-13", "架空 栄養一", Role.Dietitian);

        foreach (var browser in new[] { s.Clerk, s.Physician, nurse, dietitian })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync(Mappings)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await NewBrowser().GetAsync(Mappings)).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task The_admin_list_never_shows_another_clinic()
    {
        var a = await SetUpReceptionAsync();
        var (adminA, _) = await AdminAsync(a);
        await LinkAllAsync(a, adminA);
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var (adminB, _) = await AdminAsync(b);

        var all = await MappingsAsync(adminB);

        Assert.Equal(new[] { b.Internal, b.Diabetes }.Order(), all["departments"]!.AsArray().Select(r => (Guid)r!["departmentId"]!).Order());
        Assert.All(all["departments"]!.AsArray(), r => Assert.Null(r!["link"]));
        var physician = Assert.Single(all["physicians"]!.AsArray())!;
        Assert.Equal(b.PhysicianStaff.StaffId, (Guid)physician["staffId"]!);
        Assert.Null(physician["link"]);
    }

    [Theory]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    [InlineData(null)] // 対応なしと見ていた（先に別の管理者が対応づけた）
    [InlineData("99")] // 古いコードを見ていた（先に別の管理者が付け替えた）
    public async Task A_department_link_changed_by_someone_else_is_not_overwritten(string? seen)
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminAsync(s);
        await LinkDepartmentOkAsync(admin, s.Diabetes, DiabetesReceiptCode);

        var response = await admin.PostAsync(DepartmentLinks, new JsonObject
        {
            ["departmentId"] = s.Diabetes.ToString(), ["receiptDepartmentCode"] = "08", ["reason"] = seen is null ? null : "架空の理由", ["expectedReceiptCode"] = seen,
        });

        await AssertConflictAsync(response, "department-link-changed");
        Assert.Equal(1, await CountAsync("department_link", s.Tenant));
        Assert.Equal(DiabetesReceiptCode, (string?)Row(await MappingsAsync(admin), "departments", "departmentId", s.Diabetes)["link"]!["receiptDepartmentCode"]);
    }

    [Theory]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    [InlineData(null)]
    [InlineData("D0099")]
    public async Task A_physician_link_changed_by_someone_else_is_not_overwritten(string? seen)
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminAsync(s);
        await LinkPhysicianOkAsync(admin, s.PhysicianStaff.StaffId, DoctorCode1);

        var response = await admin.PostAsync(PhysicianLinks, new JsonObject
        {
            ["staffId"] = s.PhysicianStaff.StaffId.ToString(), ["receiptPhysicianCode"] = DoctorCode2, ["reason"] = seen is null ? null : "架空の理由", ["expectedReceiptCode"] = seen,
        });

        await AssertConflictAsync(response, "physician-link-changed");
        Assert.Equal(1, await CountAsync("physician_link", s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task Two_admins_replacing_the_same_link_at_the_same_time_leave_only_one_change()
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminAsync(s);
        var (admin2, _) = await LoginStaffAsync(s.Tenant, "test-user-22", "架空 管理者二", Role.Admin);
        await LinkDepartmentOkAsync(admin, s.Diabetes, DiabetesReceiptCode);

        Task<HttpResponseMessage> Replace(Browser browser, string code) => browser.PostAsync(DepartmentLinks, new JsonObject
        {
            ["departmentId"] = s.Diabetes.ToString(), ["receiptDepartmentCode"] = code, ["reason"] = "架空の理由", ["expectedReceiptCode"] = DiabetesReceiptCode,
        });
        var calls = await Task.WhenAll(Replace(admin, "08"), Replace(admin2, "09"));

        Assert.Single(calls, c => c.StatusCode == HttpStatusCode.Created);
        await AssertConflictAsync(calls.Single(c => c.StatusCode != HttpStatusCode.Created), "department-link-changed");
        Assert.Equal(2, await CountAsync("department_link", s.Tenant));
    }
}
