using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Patients.Insurance;

/// <summary>
/// 保険の記録（#90、docs/specs/insurance.md）の試験の共通部分。API の形（5節）だけを使う。
/// 番号はすべて架空（8.4節の決まり：保険者番号・公費負担者番号の3〜4桁目を 00、記号は「カクウ」を含め番号は4桁まで、受給者番号は 0000001 からの連番）。
/// 番号はこの工場の関数でだけ作り、手で書いた値を散らばらせない。
/// </summary>
public abstract class Issue90InsuranceTestBase : PatientsTestBase
{
    // ---- 架空の番号の工場（8.4節） ----

    /// <summary>架空の保険者番号（8桁。法別 06・都道府県 00）。i で末尾を変える。</summary>
    protected static string InsurerNumber(int i = 3) => $"060000{i:D2}";

    /// <summary>架空の国保の保険者番号（6桁。都道府県 00 から始まる）。</summary>
    protected static string NationalInsurerNumber(int i = 1) => $"0000{i:D2}";

    /// <summary>架空の公費負担者番号（8桁。法別 54・都道府県 00）。</summary>
    protected static string PayerNumber(int i = 4) => $"540000{i:D2}";

    /// <summary>架空の受給者番号（0000001 からの連番）。</summary>
    protected static string RecipientNumber(int i = 1) => $"{i:D7}";

    protected sealed record Recorded(string InsuranceId, string VersionId);

    protected sealed record Staff(Browser Doctor, Browser Nurse, Browser Dietitian, Browser Clerk, Browser Clerk2);

    protected async Task<(TestTenant Tenant, Staff Staff)> SetUpStaffAsync(string code = "kakuu-90", int offset = 0)
    {
        var tenant = await CreateTenantAsync(code, "架空第九十クリニック " + code);
        var doctor = await LoginAsync(tenant, $"test-doc-{offset + 1}", "架空 医師一", Role.Physician);
        var nurse = await LoginAsync(tenant, $"test-nrs-{offset + 1}", "架空 看護一", Role.Nurse);
        var dietitian = await LoginAsync(tenant, $"test-dtt-{offset + 1}", "架空 栄養一", Role.Dietitian);
        var clerk = await LoginAsync(tenant, $"test-clk-{offset + 1}", "架空 事務一", Role.Clerk);
        var clerk2 = await LoginAsync(tenant, $"test-clk-{offset + 2}", "架空 事務二", Role.Clerk);
        return (tenant, new Staff(doctor, nurse, dietitian, clerk, clerk2));
    }

    protected static async Task<string> NewPatientAsync(Browser registrar, int i) => (await RegisterOkAsync(registrar, Person(i))).Id;

    // ---- 本文 ----

    protected static JsonObject Medical(string? insurer = null, string? symbol = "カクウ１", string number = "1234", string? branch = "00", string relationship = "insured", string? from = "2026-04-01", string? to = null) => new()
    {
        ["kind"] = "medical",
        ["insurerNumber"] = insurer ?? InsurerNumber(),
        ["insuredSymbol"] = symbol,
        ["insuredNumber"] = number,
        ["insuredBranch"] = branch,
        ["insuredRelationship"] = relationship,
        ["validFrom"] = from,
        ["validTo"] = to,
    };

    protected static JsonObject Public(string? payer = null, string? recipient = null, string? from = null, string? to = null) => new()
    {
        ["kind"] = "public_expense",
        ["payerNumber"] = payer ?? PayerNumber(),
        ["recipientNumber"] = recipient,
        ["validFrom"] = from,
        ["validTo"] = to,
    };

    /// <summary>記録の本文から、直すときの本文（kind を除き、版と患者を足す）を作る。</summary>
    protected static JsonObject AsUpdate(JsonObject content, string patientId, string expectedVersionId, string? reason = null)
    {
        var body = (JsonObject)content.DeepClone();
        body.Remove("kind");
        body["patientId"] = patientId;
        body["expectedVersionId"] = expectedVersionId;
        if (reason is not null) body["reason"] = reason;
        return body;
    }

    protected static string Base(string pid) => $"{Api}/{pid}/insurances";

    protected static Task<HttpResponseMessage> RecordAsync(Browser b, string pid, JsonObject content, Guid? requestId = null, string? bodyPatientId = null)
    {
        var body = (JsonObject)content.DeepClone();
        body["patientId"] = bodyPatientId ?? pid;
        body["requestId"] = (requestId ?? Guid.NewGuid()).ToString();
        return b.PostAsync(Base(pid), body);
    }

    protected static async Task<Recorded> RecordOkAsync(Browser b, string pid, JsonObject content, Guid? requestId = null)
    {
        var r = await RecordAsync(b, pid, content, requestId);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var j = (await JsonOf(r))!;
        return new Recorded((string)j["insuranceId"]!, (string)j["version"]!["versionId"]!);
    }

    protected static Task<HttpResponseMessage> UpdateAsync(Browser b, string pid, string iid, JsonObject body) => b.PostAsync($"{Base(pid)}/{iid}/versions", body);

    protected static async Task<string> UpdateOkAsync(Browser b, string pid, string iid, JsonObject body)
    {
        var r = await UpdateAsync(b, pid, iid, body);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return (string)(await JsonOf(r))!["version"]!["versionId"]!;
    }

    protected static Task<HttpResponseMessage> RetractAsync(Browser b, string pid, string iid, string expectedVersionId, string? reason = "別の患者に記録した", string? bodyPatientId = null) =>
        b.PostAsync($"{Base(pid)}/{iid}/retraction", new JsonObject { ["patientId"] = bodyPatientId ?? pid, ["expectedVersionId"] = expectedVersionId, ["reason"] = reason });

    protected static Task<HttpResponseMessage> VerifyAsync(Browser b, string pid, string iid, string verifiedOn, string method = "online_qualification", Guid? requestId = null, string? bodyPatientId = null) =>
        b.PostAsync($"{Base(pid)}/{iid}/verifications", new JsonObject
        {
            ["patientId"] = bodyPatientId ?? pid, ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(), ["verifiedOn"] = verifiedOn, ["method"] = method,
        });

    protected static Task<HttpResponseMessage> AckAsync(Browser b, string pid, string iid, string versionId) =>
        b.PostAsync($"{Base(pid)}/{iid}/versions/{versionId}/review-acknowledgement", new JsonObject());

    protected static async Task<JsonNode> ReadAsync(Browser b, string pid, bool history = false)
    {
        var r = await b.GetAsync(Base(pid) + (history ? "?include=history" : ""));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return (await JsonOf(r))!;
    }

    protected static async Task<JsonArray> ReviewItemsAsync(Browser b)
    {
        var r = await b.GetAsync($"{Api}/correction-reviews");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return (JsonArray)(await JsonOf(r))!["items"]!;
    }

    protected static string ProblemType(JsonNode? body) => (string?)body?["type"] ?? "";

    protected static string Urn(string type) => "urn:zero:problem:" + type;

    protected static async Task AssertProblemAsync(HttpResponseMessage r, HttpStatusCode status, string type)
    {
        var text = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == status, $"{(int)r.StatusCode} {text}");
        Assert.Equal(Urn(type), ProblemType(JsonNode.Parse(text)));
    }

    private static readonly JsonSerializerOptions Unescaped = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    protected static string Text(JsonNode node) => node.ToJsonString(Unescaped);

    protected DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Clock.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo")).DateTime);

    protected static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>4つの表の行数（管理用の接続）。何も書かれていないことの確かめ用。</summary>
    protected async Task<long[]> InsuranceCountsAsync(TestTenant tenant) =>
    [
        await CountRowsAsync("patients.insurance", tenant),
        await CountRowsAsync("patients.insurance_version", tenant),
        await CountRowsAsync("patients.insurance_verification", tenant),
        await CountRowsAsync("patients.insurance_review_acknowledgement", tenant),
    ];

    /// <summary>管理用の接続で数を1つ読む。</summary>
    protected async Task<long> AdminCountAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>管理用の接続で SQL を1つ流す（DB の制約の試験用）。</summary>
    protected async Task<PostgresException?> AdminExecAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        try
        {
            await command.ExecuteNonQueryAsync(Ct);
            return null;
        }
        catch (PostgresException ex)
        {
            return ex;
        }
    }
}
