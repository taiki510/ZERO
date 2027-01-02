using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Reception;

/// <summary>診療科の設定（#1635、M4-07a）の API の試験。職員・診療科はすべて架空。</summary>
[Trait("Issue", "1635")]
public sealed class Issue1635DepartmentSettingsTests : ReceptionTestBase
{
    private const string Admin = "/api/admin/departments";

    private async Task<(Setup S, Browser Admin, TestStaff Staff)> AdminAsync()
    {
        var s = await SetUpReceptionAsync();
        var (admin, staff) = await LoginStaffAsync(s.Tenant, "test-admin-01", "架空 管理一", Role.Admin);
        return (s, admin, staff);
    }

    private static JsonObject AddBody(string name, int order = 30, Guid? requestId = null) =>
        new() { ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(), ["name"] = name, ["displayOrder"] = order };

    private static JsonObject ChangeBody(JsonNode item, string? name = null, bool? active = null, int? order = null, int? revision = null) => new()
    {
        ["name"] = name ?? (string)item["name"]!,
        ["displayOrder"] = order ?? (int)item["displayOrder"]!,
        ["active"] = active ?? (bool)item["active"]!,
        ["expectedRevision"] = revision ?? (int)item["revision"]!,
    };

    private static async Task<JsonArray> ReadAllAsync(Browser browser)
    {
        var response = await browser.GetAsync(Admin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!["departments"]!.AsArray();
    }

    private static async Task<JsonNode> ReadAsync(Browser browser, Guid id) =>
        (await ReadAllAsync(browser)).Single(d => (string?)d!["departmentId"] == id.ToString())!;

    private static Task<HttpResponseMessage> PutAsync(Browser browser, Guid id, JsonObject body) => browser.SendAsync(HttpMethod.Put, $"{Admin}/{id}", body);

    private static async Task<string[]> OptionNamesAsync(Browser browser)
    {
        var response = await browser.GetAsync("/api/reception/options");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await JsonOf(response))!["departments"]!.AsArray().Select(d => (string)d!["name"]!)];
    }

    private async Task<long> ChangeRowsAsync() =>
        Convert.ToInt64(await ScalarAdminAsync("SELECT count(*) FROM reception.department_change"), System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task Added_renamed_and_stopped_departments_are_recorded_with_who_when_and_the_previous_name()
    {
        var (s, admin, staff) = await AdminAsync();

        var added = await admin.PostAsync(Admin, AddBody("小児科"));
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var id = Guid.Parse((string)(await JsonOf(added))!["departmentId"]!);
        Assert.Equal(["内科", "糖尿病内科", "小児科"], await OptionNamesAsync(s.Clerk));

        var renamed = await PutAsync(admin, id, ChangeBody(await ReadAsync(admin, id), name: "小児内科"));
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        var row = await ReadAsync(admin, id);
        Assert.Equal("小児内科", (string?)row["name"]);
        Assert.Equal("小児科", (string?)row["lastChange"]!["previousName"]);
        Assert.Equal(staff.StaffId.ToString(), (string?)row["lastChange"]!["changedBy"]!["staffId"]);
        Assert.NotNull((string?)row["lastChange"]!["changedAt"]);

        Assert.Equal(HttpStatusCode.OK, (await PutAsync(admin, id, ChangeBody(row, active: false))).StatusCode);
        Assert.Null((await ReadAsync(admin, id))["lastChange"]!["previousName"]);
        Assert.Equal(["内科", "糖尿病内科"], await OptionNamesAsync(s.Clerk));

        Assert.Equal(3, await ChangeRowsAsync());
        Assert.Equal(3L, await ScalarAdminAsync("SELECT count(*) FROM audit.audit_entry WHERE action = 'department.changed'"));
    }

    [Fact]
    public async Task A_used_department_cannot_be_deleted_and_the_past_encounter_shows_the_current_name()
    {
        var (s, admin, _) = await AdminAsync();
        var patient = (await RegisterOkAsync(s.Clerk, Person(1))).Id;
        var encounter = await CreateOkAsync(s.Clerk, CreateBody(patient, s));

        // 消す口はない
        var deleted = await admin.SendAsync(HttpMethod.Delete, $"{Admin}/{s.Internal}");
        Assert.Equal(HttpStatusCode.NotFound, deleted.StatusCode);
        Assert.Equal("内科", await ScalarAdminAsync("SELECT name FROM reception.department WHERE id = @i", ("i", s.Internal)));

        Assert.Equal(HttpStatusCode.OK, (await PutAsync(admin, s.Internal, ChangeBody(await ReadAsync(admin, s.Internal), active: false))).StatusCode);
        Assert.Equal("内科", (string?)(await GetEncounterAsync(s.Clerk, encounter))["department"]!["name"]);
        var refused = await CreateAsync(s.Clerk, CreateBody((await RegisterOkAsync(s.Clerk, Person(2))).Id, s));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }

    [Fact]
    public async Task Only_staff_with_settings_permission_can_read_or_change()
    {
        var (s, _, _) = await AdminAsync();
        var (nurse, _) = await LoginStaffAsync(s.Tenant, "test-user-21", "架空 看護一", Role.Nurse);
        var (dietitian, _) = await LoginStaffAsync(s.Tenant, "test-user-31", "架空 栄養一", Role.Dietitian);
        var before = await ChangeRowsAsync();
        foreach (var browser in new[] { s.Clerk, s.Physician, nurse, dietitian })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync(Admin)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsync(Admin, AddBody("小児科"))).StatusCode);
            var body = new JsonObject { ["name"] = "内科", ["displayOrder"] = 1, ["active"] = false, ["expectedRevision"] = 1 };
            Assert.Equal(HttpStatusCode.Forbidden, (await PutAsync(browser, s.Internal, body)).StatusCode);
        }

        Assert.Equal(before, await ChangeRowsAsync());
        Assert.Equal(["内科", "糖尿病内科"], await OptionNamesAsync(s.Clerk));
    }

    [Fact]
    public async Task Another_tenants_department_is_not_found_and_not_listed()
    {
        var (s, admin, _) = await AdminAsync();
        var other = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        var theirs = await SeedDepartmentAsync(other, "01", "架空の別の科", 1);

        var body = new JsonObject { ["name"] = "書き換え", ["displayOrder"] = 1, ["active"] = false, ["expectedRevision"] = 1 };
        Assert.Equal(HttpStatusCode.NotFound, (await PutAsync(admin, theirs, body)).StatusCode);
        Assert.DoesNotContain(await ReadAllAsync(admin), d => (string?)d!["departmentId"] == theirs.ToString());
        Assert.Equal("架空の別の科", await ScalarAdminAsync("SELECT name FROM reception.department WHERE id = @i", ("i", theirs)));
        Assert.Equal(0, await ChangeRowsAsync());
        Assert.Equal(["内科", "糖尿病内科"], await OptionNamesAsync(s.Clerk));
    }

    [Fact]
    public async Task Same_name_stale_revision_invalid_input_and_the_last_active_department_are_refused()
    {
        var (s, admin, _) = await AdminAsync();
        foreach (var name in new[] { "内科", " 内科 ", "内科︀", "糖尿病内科" })
        {
            var same = await admin.PostAsync(Admin, AddBody(name));
            Assert.Equal(HttpStatusCode.Conflict, same.StatusCode);
            Assert.Equal("urn:zero:problem:department-name-exists", await ProblemTypeAsync(same));
        }

        foreach (var name in new[] { "", "　", "小児\n科", "小児​科", "￾", "ㅤ", new string('科', 41) })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync(Admin, AddBody(name))).StatusCode);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync(Admin, AddBody("眼科", order: 10000))).StatusCode);

        var item = await ReadAsync(admin, s.Internal);
        var renameToOther = await PutAsync(admin, s.Internal, ChangeBody(item, name: "糖尿病内科"));
        Assert.Equal("urn:zero:problem:department-name-exists", await ProblemTypeAsync(renameToOther));
        var stale = await PutAsync(admin, s.Internal, ChangeBody(item, order: 5, revision: 7));
        Assert.Equal("urn:zero:problem:department-revision-conflict", await ProblemTypeAsync(stale));

        Assert.Equal(HttpStatusCode.OK, (await PutAsync(admin, s.Diabetes, ChangeBody(await ReadAsync(admin, s.Diabetes), active: false))).StatusCode);
        var last = await PutAsync(admin, s.Internal, ChangeBody(item, active: false));
        Assert.Equal("urn:zero:problem:department-last-active", await ProblemTypeAsync(last));
        Assert.Equal(["内科"], await OptionNamesAsync(s.Clerk));
        Assert.Equal(1, await ChangeRowsAsync());
    }

    [Fact]
    public async Task Resending_the_same_request_adds_only_one_department()
    {
        var (_, admin, _) = await AdminAsync();
        var requestId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsync(Admin, AddBody("小児科", requestId: requestId))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync(Admin, AddBody("小児科", requestId: requestId))).StatusCode);
        var changed = await admin.PostAsync(Admin, AddBody("眼科", requestId: requestId));
        Assert.Equal("urn:zero:problem:department-request-conflict", await ProblemTypeAsync(changed));

        Assert.Single(await ReadAllAsync(admin), d => (string?)d!["name"] == "小児科");
        Assert.Equal(3, (await ReadAllAsync(admin)).Count);
        Assert.Equal(1, await ChangeRowsAsync());
    }

    [Fact]
    public async Task The_change_log_cannot_be_rewritten_by_the_application_role()
    {
        var granted = await ScalarAdminAsync(
            "SELECT has_table_privilege('zero_app', 'reception.department_change', 'UPDATE') OR has_table_privilege('zero_app', 'reception.department_change', 'DELETE')"
            + " OR has_table_privilege('zero_app', 'reception.department', 'DELETE')");
        Assert.Equal(false, granted);
        Assert.Contains("reception.department_change", Zero.Api.DatabaseRoleGuard.AppendOnlyTables);
    }
}
