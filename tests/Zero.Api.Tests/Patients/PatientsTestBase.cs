using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Patients;

/// <summary>
/// 患者の API（docs/specs/patients.md 5節）の受入試験の共通部分（#87）。患者のモジュールの型は参照せず、HTTP の形だけを使う。
/// 患者のモジュールのテーブル（patients.*）は、管理用の接続（行単位のセキュリティを越える）で数える。
/// </summary>
public abstract class PatientsTestBase : AuthzTestBase
{
    protected const string Api = "/api/patients";

    protected readonly record struct Registered(string Id, string Number);

    /// <summary>架空の医療機関と、医事職員（事務一）でログインしたブラウザを用意する。</summary>
    protected async Task<(TestTenant Tenant, Browser Clerk)> SetUpAsync()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var clerk = await LoginAsync(tenant, "test-user-01", "架空 事務一", Role.Clerk);
        return (tenant, clerk);
    }

    protected async Task<Browser> LoginAsync(TestTenant tenant, string userId, string displayName, params Role[] roles)
    {
        var staff = await CreateStaffAsync(tenant, userId, displayName, roles);
        var browser = NewBrowser();
        var response = await browser.LoginAsync(staff.User, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return browser;
    }

    /// <summary>i 番目の架空の患者。カナはみな同じ（生年月日と電話番号で見分ける）。i=1 は 1980-04-02。</summary>
    protected static JsonObject Person(int i) => new()
    {
        ["name"] = "架空 太郎",
        ["nameKana"] = "カクウ タロウ",
        ["birthDate"] = new DateOnly(1980, 4, 1).AddDays(i).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        ["sex"] = "male",
        ["postalCode"] = "1000001",
        ["address"] = "架空県架空市1-2-3",
        ["phone"] = $"000-0000-{i:D4}",
        ["duplicateDecision"] = null,
    };

    /// <summary>Person(i) と同じ人（同じカナ・生年月日）を、別の入力として送るための新しい本文。</summary>
    protected static JsonObject SamePerson(int i) => Person(i);

    protected static JsonObject Decision(params string[] candidatePatientIds) => new()
    {
        ["kind"] = "register_as_distinct",
        ["candidatePatientIds"] = new JsonArray(candidatePatientIds.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
    };

    protected static Task<HttpResponseMessage> RegisterAsync(Browser browser, JsonObject body, Guid? requestId = null)
    {
        body["requestId"] = (requestId ?? Guid.NewGuid()).ToString();
        return browser.PostAsync(Api, body);
    }

    protected static async Task<Registered> RegisterOkAsync(Browser browser, JsonObject body, JsonObject? decision = null, Guid? requestId = null)
    {
        if (decision is not null) body["duplicateDecision"] = decision;
        var response = await RegisterAsync(browser, body, requestId);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = (await JsonOf(response))!;
        return new Registered((string)json["patientId"]!, (string)json["patientNumber"]!);
    }

    /// <summary>患者を開く（200 を確かめる）。応答は詳細の本文。</summary>
    protected static async Task<JsonNode> OpenAsync(Browser browser, string patientId, string? include = null)
    {
        var response = await browser.GetAsync($"{Api}/{patientId}" + (include is null ? "" : $"?include={include}"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    /// <summary>
    /// 訂正を送る。変えない項目は、開いたときの値（opened）のまま送る（5.5節）。引数で渡した項目だけ差し替える。
    /// expectedVersionId を渡さなければ opened の今の版を使う。
    /// </summary>
    protected static Task<HttpResponseMessage> CorrectAsync(
        Browser browser, string patientId, JsonNode opened, string? expectedVersionId = null,
        string? name = null, string? nameKana = null, string? birthDate = null, string? postalCode = null,
        string? address = null, string? phone = null, string? reason = null)
    {
        var body = new JsonObject
        {
            ["expectedVersionId"] = expectedVersionId ?? (string)opened["demographicsVersion"]!["versionId"]!,
            ["name"] = name ?? (string)opened["name"]!,
            ["nameKana"] = nameKana ?? (string)opened["nameKana"]!,
            ["birthDate"] = birthDate ?? (string)opened["birthDate"]!,
            ["sex"] = (string)opened["sex"]!,
            ["postalCode"] = postalCode ?? (string?)opened["postalCode"],
            ["address"] = address ?? (string?)opened["address"],
            ["phone"] = phone ?? (string?)opened["phone"],
            ["reason"] = reason,
        };
        return browser.PostAsync($"{Api}/{patientId}/demographics-versions", body);
    }

    protected static Task<HttpResponseMessage> SearchAsync(Browser browser, JsonObject condition) => browser.PostAsync($"{Api}/search", condition);

    protected static async Task<JsonNode> SearchOkAsync(Browser browser, JsonObject condition)
    {
        var response = await SearchAsync(browser, condition);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    protected static Task<HttpResponseMessage> LinkAsync(Browser browser, string patientId, string otherPatientId, string reason) =>
        browser.PostAsync($"{Api}/{patientId}/identity-links", new JsonObject { ["otherPatientId"] = otherPatientId, ["reason"] = reason });

    protected static async Task<int> ReviewCountAsync(Browser browser)
    {
        var response = await browser.GetAsync($"{Api}/correction-reviews/count");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (int)(await JsonOf(response))!["count"]!;
    }

    // ---- DB の読み出し（管理用の接続。行単位のセキュリティを越える） ----

    private async Task<long> ScalarAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    protected Task<long> CountRowsAsync(string table, TestTenant tenant) =>
        ScalarAsync($"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", tenant.Id));

    protected Task<long> CountDistinctAsync(string table, string column, TestTenant tenant) =>
        ScalarAsync($"SELECT count(DISTINCT {column}) FROM {table} WHERE tenant_id = @t", ("t", tenant.Id));

    /// <summary>監査ログ（audit 連鎖）の、操作の種類ごとの件数。patientId を渡すと、その患者の分だけ。</summary>
    protected Task<long> CountAuditAsync(TestTenant tenant, string action, string? patientId) =>
        patientId is null
            ? ScalarAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = @a", ("t", tenant.Id), ("a", action))
            : ScalarAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = @a AND patient_id = @p", ("t", tenant.Id), ("a", action), ("p", Guid.Parse(patientId)));

    protected async Task<bool> AuditRowsContainAsync(TestTenant tenant, string text) =>
        await ScalarAsync("SELECT count(*) FROM audit.audit_entry e WHERE e.tenant_id = @t AND row_to_json(e)::text LIKE '%' || @s || '%'", ("t", tenant.Id), ("s", text)) > 0;

    protected void AssertLogsDoNotContain(params string[] fragments)
    {
        foreach (var line in Logs.Lines)
            foreach (var fragment in fragments)
                Assert.DoesNotContain(fragment, line, StringComparison.Ordinal);
    }
}
