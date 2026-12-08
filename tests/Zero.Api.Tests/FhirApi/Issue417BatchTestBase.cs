using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 抽出の読みをまとめる batch の口（#417 順1、リスクA）の受入試験の共通部分。実装より先に、実装者とは別に qa が書いた
/// （設計メモ docs/specs/fhir-read-batch.md v0.2、ADR-0034。13.1 の T-BA1〜T-BA8）。
/// 束の口 <c>IFhirReadPort.ReadBatchAsync</c> は HTTP の口を持たない（設計メモ 5.1・13.3）。#308 の試験（FhirApiTestBase）と同じく、試験のホストに「束の探り口」
/// POST /api/test-fhir/batch を足し、認証したセッションの要求のスコープの中で DI から口を受け取って呼ぶ。探り口そのものは認可をかけない。
/// 設計メモが決めていなくて推測した点（食い違えば、設計メモか試験のどちらかを直す。PR 本文にも書いた）：
/// B1 範囲を限った試験用のクライアントで束を読む FhirReadService.ReadBatchAsync(FhirClient, IReadOnlyList&lt;FhirReadRequest&gt;, CancellationToken)（FhirBatchReflection）。
/// B2 束全体の失敗（5.4）の応答は、1件の読みと同じ OperationOutcome（issue[0].code は invalid・too-costly・transient）で、本文に entry を持たない。
/// B3 束の成功の応答は Bundle.type = batch-response、entry[i].response.status は「200 OK」「404 Not Found」のように状態コードで始まる文字列、
///    200 のときは entry[i].resource、そうでないときは entry[i].response.outcome に OperationOutcome。
/// B4 応答ごとに変わる値は、searchset の Bundle の最上位の id と meta.lastUpdated だけ（同値の約束 6.1）。
/// B5 監査の並び（T-BA2）は audit.audit_entry の chain_kind・chain_seq の順で読む。
/// 架空のデータだけ（「架空　太郎」、医療機関「架空第一クリニック」「架空第二クリニック」）。
/// </summary>
public abstract class Issue417BatchTestBase : FhirApiTestBase
{
    protected const string BatchProbe = "/api/test-fhir/batch";

    /// <summary>束の1つの entry。</summary>
    protected sealed record BatchEntry(string ResourceType, string? Id, (string Name, string Value)[] Parameters);

    protected static BatchEntry PatientByNumberEntry(string number) =>
        new("Patient", null, [P("identifier", $"{PatientNumberSystem}|{number}")]);

    protected static BatchEntry PatientEntry(string id) => new("Patient", id, []);

    protected static BatchEntry AppointmentEntry(string patientId, params (string Name, string Value)[] more) =>
        new("Appointment", null, [P("patient", patientId), .. more]);

    protected static BatchEntry EncounterEntry(string patientId, params (string Name, string Value)[] more) =>
        new("Encounter", null, [P("patient", patientId), .. more]);

    /// <summary>束の応答の entry 1つ。</summary>
    protected sealed record EntryResult(int Status, JsonNode? Resource, JsonNode? Outcome, string Json)
    {
        public List<JsonNode> Resources => Resource?["entry"] is JsonArray entries ? entries.Select(e => e!["resource"]!).ToList() : [];

        public string IssueCode => (string?)Outcome?["issue"]?[0]?["code"] ?? "";
    }

    /// <summary>束の応答。成功（200）のとき Entries が並ぶ。束全体の失敗のとき Entries は空。</summary>
    protected sealed record BatchResult(int Status, string Json)
    {
        public JsonNode Node => JsonNode.Parse(Json)!;

        public string IssueCode => (string?)Node["issue"]?[0]?["code"] ?? "";

        public List<EntryResult> Entries =>
            Node["entry"] is JsonArray array
                ? array.Select(e =>
                {
                    var status = (string?)e!["response"]?["status"] ?? "";
                    Assert.True(status.Length >= 3 && int.TryParse(status.AsSpan(0, 3), out _), $"entry の response.status が状態コードで始まらない：{status}");
                    return new EntryResult(int.Parse(status[..3], System.Globalization.CultureInfo.InvariantCulture), e["resource"], e["response"]?["outcome"], e.ToJsonString());
                }).ToList()
                : [];
    }

    protected static Task<BatchResult> BatchAsync(Browser browser, params BatchEntry[] entries) => BatchModeAsync(browser, "port", null, entries);

    protected static async Task<BatchResult> BatchModeAsync(Browser browser, string mode, string[]? scopes, IEnumerable<BatchEntry> entries)
    {
        var body = new JsonObject
        {
            ["entries"] = new JsonArray(entries.Select(e => (JsonNode?)new JsonObject
            {
                ["resourceType"] = e.ResourceType,
                ["id"] = e.Id,
                ["parameters"] = new JsonArray(e.Parameters.Select(p => (JsonNode?)new JsonObject { ["name"] = p.Name, ["value"] = p.Value }).ToArray()),
            }).ToArray()),
            ["mode"] = mode,
        };
        if (scopes is not null) body["scopes"] = new JsonArray(scopes.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());
        var response = await browser.PostAsync(BatchProbe, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = (await JsonOf(response))!;
        return new BatchResult((int)json["status"]!, (string)json["json"]!);
    }

    /// <summary>1件の読み（今の口）で、entry と同じ要求を呼ぶ（同値の約束 6.1 の比べる相手）。</summary>
    protected static Task<FhirResult> SingleAsync(Browser browser, BatchEntry entry, string mode = "port", string[]? scopes = null) =>
        FhirModeAsync(browser, mode, entry.ResourceType, entry.Id, scopes, entry.Parameters);

    // ---- 同値の約束（6.1）の比べ方 ----

    /// <summary>応答ごとに変わる値（searchset の Bundle の最上位の id と meta.lastUpdated。B4）を除く。</summary>
    protected static JsonNode Normalize(JsonNode node)
    {
        var clone = node.DeepClone();
        if (clone is JsonObject o && (string?)o["resourceType"] == "Bundle")
        {
            o.Remove("id");
            if (o["meta"] is JsonObject meta)
            {
                meta.Remove("lastUpdated");
                if (meta.Count == 0) o.Remove("meta");
            }
        }

        return clone;
    }

    /// <summary>束の entry が、同じ要求を1件で読んだ応答と、状態コードも本文も同じであること。</summary>
    protected static void AssertSameAsSingle(EntryResult entry, FhirResult oneByOne, string label)
    {
        Assert.True(entry.Status == oneByOne.Status, $"{label}：状態コードが違う（束 {entry.Status} / 1件 {oneByOne.Status}）。束：{entry.Json} / 1件：{oneByOne.Json}");
        if (oneByOne.Status == 200)
        {
            Assert.NotNull(entry.Resource);
            Assert.True(JsonNode.DeepEquals(Normalize(oneByOne.Node), Normalize(entry.Resource!)), $"{label}：本文が違う。束：{entry.Resource!.ToJsonString()} / 1件：{oneByOne.Json}");
        }
        else
        {
            Assert.NotNull(entry.Outcome);
            Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(oneByOne.Json, entry.Outcome!.ToJsonString()), $"{label}：OperationOutcome が違う。束：{entry.Outcome!.ToJsonString()} / 1件：{oneByOne.Json}");
        }
    }

    // ---- 監査・拒否の記録の読み出し（管理用の接続） ----

    /// <summary>その医療機関の fhir.* の監査を、連鎖の順（B5）に「種類|成否|患者ID（なければ -）」で。</summary>
    protected async Task<List<string>> FhirAuditRowsAsync(TestTenant tenant)
    {
        var rows = new List<string>();
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT action || '|' || outcome || '|' || coalesce(patient_id::text, '-') FROM audit.audit_entry WHERE tenant_id = @t AND action LIKE 'fhir.%' ORDER BY chain_kind, chain_seq",
            connection);
        command.Parameters.AddWithValue("t", tenant.Id);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct)) rows.Add(reader.GetString(0));
        return rows;
    }

    /// <summary>before の後に増えた分（連鎖は追記だけなので、先頭 before.Count 件を除いた残り）。</summary>
    protected static List<string> Added(List<string> before, List<string> after) => after.Skip(before.Count).ToList();

    /// <summary>その医療機関の拒否の記録と監査の行の全文に、文字列が現れるか（患者の欄・本文の取り違えを見る）。</summary>
    protected async Task<bool> DenialOrAuditRowsContainAsync(TestTenant tenant, string text)
    {
        var inAudit = await CountAsync("SELECT count(*) FROM audit.audit_entry e WHERE e.tenant_id = @t AND row_to_json(e)::text LIKE '%' || @x || '%'", ("t", tenant.Id), ("x", text));
        var inDenial = await CountAsync("SELECT count(*) FROM access.authorization_denial d WHERE d.tenant_id = @t AND row_to_json(d)::text LIKE '%' || @x || '%'", ("t", tenant.Id), ("x", text));
        return inAudit + inDenial > 0;
    }

    // ---- 試験データの補助 ----

    /// <summary>同じ読み・別の生年月日の患者を count 人、続けて登録する（重複の確認は、それまでの全員を別人として決める）。</summary>
    protected static async Task<List<Registered>> RegisterManyAsync(Browser browser, int count, int firstPerson = 1)
    {
        var all = new List<Registered>();
        for (var i = 0; i < count; i++)
        {
            all.Add(await RegisterOkAsync(browser, Person(firstPerson + i), all.Count == 0 ? null : Decision(all.Select(p => p.Id).ToArray())));
        }

        return all;
    }

    /// <summary>
    /// 1人の患者に、受付（診察）を数多く入れる（受診の件数の上限・範囲の境目の試験）。業務の道では時間がかかるので、管理用の接続で
    /// 受付・最初の状態の遷移（受付済）・いまの状態を、visit-flow.md 5.1 の列のとおりに入れる。診療日は firstDate から 1日に 20件ずつ進む。
    /// </summary>
    protected async Task SeedManyEncountersAsync(Setup s, string patientId, DateOnly firstDate, int count)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand("""
            WITH ids AS (SELECT gen_random_uuid() AS id, g AS n FROM generate_series(0, @count - 1) g),
            e AS (INSERT INTO reception.encounter (id, tenant_id, patient_id, service_date, accepted_by, department_id, attending_physician, visit_kind, identity_link_acknowledged, create_request_id)
                  SELECT id, @t, @p, @d + (n / 20), @by, @dep, @ph, 'return', false, gen_random_uuid() FROM ids RETURNING id),
            c AS (INSERT INTO reception.encounter_status_change (id, tenant_id, encounter_id, sequence, from_status, to_status, cause, changed_by)
                  SELECT gen_random_uuid(), @t, id, 1, NULL, 'accepted', 'accepted', @by FROM e RETURNING encounter_id)
            INSERT INTO reception.encounter_state (tenant_id, encounter_id, status, last_sequence, updated_at)
            SELECT @t, encounter_id, 'accepted', 1, now() FROM c
            """, connection, tx);
        command.Parameters.AddWithValue("count", count);
        command.Parameters.AddWithValue("t", s.Tenant.Id);
        command.Parameters.AddWithValue("p", Guid.Parse(patientId));
        command.Parameters.AddWithValue("by", s.ClerkStaffId);
        command.Parameters.AddWithValue("d", firstDate);
        command.Parameters.AddWithValue("dep", s.Internal);
        command.Parameters.AddWithValue("ph", s.PhysicianStaff.StaffId);
        await command.ExecuteNonQueryAsync(Ct);
        await tx.CommitAsync(Ct);
    }

    // ---- 束の探り口 ----

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.ConfigureServices(services => services.AddSingleton<IStartupFilter>(new BatchProbeFilter()));
    }

    private sealed class BatchProbeFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseEndpoints(MapBatchProbe);
        };
    }

    /// <summary>
    /// 束の探り口。本文 { entries: [{resourceType, id, parameters: [{name, value}]}], mode, scopes }。応答 { status, json }。
    /// mode：port（既定。DI の IFhirReadPort.ReadBatchAsync をこの要求の CancellationToken で呼ぶ）、
    /// port-cancelled（取り消し済みの CancellationToken で呼ぶ。取り消されたら 499）、service（範囲を限った試験用のクライアントで FhirReadService を呼ぶ。推測 B1）。
    /// </summary>
    private static void MapBatchProbe(IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost(BatchProbe, async (HttpContext http, JsonElement body, CancellationToken ct) =>
        {
            var requests = body.GetProperty("entries").EnumerateArray().Select(e => FhirReadReflection.NewRequest(
                e.GetProperty("resourceType").GetString()!,
                e.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null,
                e.TryGetProperty("parameters", out var ps)
                    ? ps.EnumerateArray().Select(p => new KeyValuePair<string, string>(p.GetProperty("name").GetString()!, p.GetProperty("value").GetString()!)).ToList()
                    : [])).ToList();
            var mode = body.TryGetProperty("mode", out var m) ? m.GetString() : "port";
            var services = http.RequestServices;
            (int Status, string Json) result;
            switch (mode)
            {
                case "port-cancelled":
                {
                    using var cancelled = new CancellationTokenSource();
                    await cancelled.CancelAsync();
                    try
                    {
                        result = await FhirBatchReflection.ReadBatchViaPortAsync(services.GetRequiredService(FhirReadReflection.PortType), requests, cancelled.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        result = (499, "");
                    }

                    break;
                }

                case "service":
                    result = await FhirBatchReflection.ReadBatchViaServiceAsync(services, "test-limited-client",
                        body.GetProperty("scopes").EnumerateArray().Select(s => s.GetString()!), requests, ct);
                    break;
                default:
                    result = await FhirBatchReflection.ReadBatchViaPortAsync(services.GetRequiredService(FhirReadReflection.PortType), requests, ct);
                    break;
            }

            return Results.Ok(new { status = result.Status, json = result.Json });
        });
}
