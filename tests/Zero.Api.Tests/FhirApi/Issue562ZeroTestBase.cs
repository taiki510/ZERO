using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.CareSupport;
using Zero.Api.Tests.Orders;
using Zero.Contracts.FhirRead;
using Zero.Kernel.Fhir;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 検査漏れの抽出（#562 M5-08、リスクA）の受入試験のうち、本体の検査の指示・結果（Orders）を標準の読み（FhirApi）と抽出を通して確かめるものの共通部分。
/// 実装より先に、実装者とは独立に qa が書いた（設計メモ docs/specs/missed-lab-follow-up.md v0.7 の 4・5・10.1、ADR-0060）。
/// 指示と結果は本体の業務の API で作る（Issue532LabTestBase・Issue533LabResultTestBase）。読みの口は HTTP の口を持たないので、探り口を試験のホストに足す
/// （FhirApiTestBase と同じ形。土台の継承が別なので、ここに小さく置く）。探り口そのものは認可をかけない（読みの口の中の認可を確かめるため）。
/// 抽出が口に送った要求は、口の包みで1件ずつ記録し、応答を差し替えられる（Issue417ZeroExtractionBatchAcceptanceTests と同じ考え方）。
///
/// 設計メモが決めていなくて推測した点：
/// Z1 詳細を開いたときの読みが、束（ReadBatchAsync）か1件ずつ（ReadAsync）かは決まっていないので、どちらも数える。
/// Z2 指示・受付の日時は DB の時計で決まる（試験の時計では動かせない）ので、試験の時計を先へ進めて「14日たった」場面を作る。
/// 架空のデータだけを使う。
/// </summary>
public abstract class Issue562ZeroTestBase : Issue533LabResultTestBase
{
    protected const string Care = "/api/care";
    protected const string LabCategory = "http://terminology.hl7.org/CodeSystem/v2-0074|LAB";
    protected const string PatientNumberSystem = ZeroFhirCanonical.SidBase + "patient-number";
    protected const string LabOrderSystem = ZeroFhirCanonical.SidBase + "lab-order";
    protected const string LabReportSystem = ZeroFhirCanonical.SidBase + "lab-report";
    private const string Probe = "/api/test-fhir562/read";
    private const string BatchProbe = "/api/test-fhir562/batch";

    protected PortSpy Spy { get; } = new();

    // ---------- 口の包み ----------

    /// <summary>口に届いた要求の記録と、応答の差し替え。</summary>
    protected internal sealed class PortSpy
    {
        public ConcurrentQueue<FhirReadRequest> Requests { get; } = new();

        /// <summary>束の応答の、要求1件に対する entry を書き換える（要求, entry）。</summary>
        public Action<FhirReadRequest, JsonNode>? Rewrite { get; set; }

        /// <summary>当たる要求を含む束（か1件の読み）を、本体を呼ばずに 503 にする。</summary>
        public Func<FhirReadRequest, bool>? Fail { get; set; }

        public void Clear() => Requests.Clear();

        public List<FhirReadRequest> LabReads => Requests.Where(r => r.ResourceType is "ServiceRequest" or "DiagnosticReport").ToList();

        public int CountOf(string resourceType) => Requests.Count(r => r.ResourceType == resourceType);

        /// <summary>検査の読みに載った患者（引数 patient）。</summary>
        public HashSet<string> LabPatients(string resourceType) => Requests.Where(r => r.ResourceType == resourceType)
            .SelectMany(r => r.Parameters.Where(p => p.Key == "patient").Select(p => p.Value)).ToHashSet(StringComparer.Ordinal);
    }

    private sealed class SpyPort(IFhirReadPort inner, PortSpy spy) : IFhirReadPort
    {
        private static FhirReadResponse Unavailable() =>
            new(503, """{"resourceType":"OperationOutcome","issue":[{"severity":"error","code":"transient"}]}""");

        public async Task<FhirReadResponse> ReadAsync(FhirReadRequest request, CancellationToken cancellationToken)
        {
            spy.Requests.Enqueue(request);
            if (spy.Fail?.Invoke(request) == true) return Unavailable();
            var response = await inner.ReadAsync(request, cancellationToken);
            if (spy.Rewrite is not { } rewrite || response.StatusCode != 200) return response;
            var entry = new JsonObject { ["resource"] = JsonNode.Parse(response.Json) };
            rewrite(request, entry);
            return new FhirReadResponse(200, entry["resource"]!.ToJsonString());
        }

        public async Task<FhirReadResponse> ReadBatchAsync(IReadOnlyList<FhirReadRequest> entries, CancellationToken cancellationToken)
        {
            foreach (var entry in entries) spy.Requests.Enqueue(entry);
            if (spy.Fail is { } fail && entries.Any(fail)) return Unavailable();
            var response = await inner.ReadBatchAsync(entries, cancellationToken);
            if (spy.Rewrite is not { } rewrite || response.StatusCode != 200) return response;
            var node = JsonNode.Parse(response.Json)!;
            for (var i = 0; i < entries.Count; i++) rewrite(entries[i], node["entry"]![i]!);
            return new FhirReadResponse(200, node.ToJsonString());
        }
    }

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        AddSpyAndProbe(builder, Spy);
    }

    /// <summary>連携元を本体（zero）にし、口の包みと探り口を足す。土台の違う試験（Issue561ZeroTestBase）からも使う。</summary>
    protected internal static void AddSpyAndProbe(IWebHostBuilder builder, PortSpy spy)
    {
        builder.UseSetting("CareSupport:Sources:kakuu-01:Kind", "zero");
        builder.ConfigureTestServices(services =>
        {
            var original = services.Last(d => d.ServiceType == typeof(IFhirReadPort));
            services.Remove(original);
            services.Add(new ServiceDescriptor(typeof(IFhirReadPort), provider =>
            {
                var inner = (IFhirReadPort)(original.ImplementationInstance
                    ?? original.ImplementationFactory?.Invoke(provider)
                    ?? ActivatorUtilities.CreateInstance(provider, original.ImplementationType!));
                return new SpyPort(inner, spy);
            }, original.Lifetime));
            services.AddSingleton<IStartupFilter>(new ProbeFilter());
        });
    }

    // ---------- 探り口 ----------

    private sealed class ProbeFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseEndpoints(endpoints =>
            {
                endpoints.MapPost(Probe, async (HttpContext http, JsonElement body, CancellationToken ct) =>
                {
                    var request = RequestOf(body);
                    if (body.TryGetProperty("scopes", out var scopes))
                    {
                        var (status, json) = await FhirReadReflection.ReadViaServiceAsync(http.RequestServices, "test-limited-client",
                            scopes.EnumerateArray().Select(s => s.GetString()!), request, ct);
                        return Results.Ok(new { status, json });
                    }

                    var response = await http.RequestServices.GetRequiredService<IFhirReadPort>().ReadAsync(request, ct);
                    return Results.Ok(new { status = response.StatusCode, json = response.Json });
                });
                endpoints.MapPost(BatchProbe, async (HttpContext http, JsonElement body, CancellationToken ct) =>
                {
                    var response = await http.RequestServices.GetRequiredService<IFhirReadPort>()
                        .ReadBatchAsync(body.GetProperty("entries").EnumerateArray().Select(RequestOf).ToList(), ct);
                    return Results.Ok(new { status = response.StatusCode, json = response.Json });
                });
            });
        };

        private static FhirReadRequest RequestOf(JsonElement body) => (FhirReadRequest)FhirReadReflection.NewRequest(
            body.GetProperty("resourceType").GetString()!,
            body.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null,
            body.GetProperty("parameters").EnumerateArray()
                .Select(p => new KeyValuePair<string, string>(p.GetProperty("name").GetString()!, p.GetProperty("value").GetString()!)).ToList());
    }

    protected internal sealed record FhirResult(int Status, string Json)
    {
        public JsonNode Node => JsonNode.Parse(Json)!;

        public List<JsonNode> Resources => Node["entry"] is JsonArray entries ? entries.Select(e => e!["resource"]!).ToList() : [];

        public string[] Ids => Resources.Select(r => (string)r["id"]!).Order(StringComparer.Ordinal).ToArray();

        public string IssueCode => (string?)Node["issue"]?[0]?["code"] ?? "";

        public JsonNode ById(string id) => Resources.SingleOrDefault(r => (string?)r["id"] == id)
            ?? throw new Xunit.Sdk.XunitException($"searchset に id {id} がない：{Json}");
    }

    protected static (string, string) P(string name, string value) => (name, value);

    private static JsonObject EntryBody(string resourceType, string? id, (string Name, string Value)[] parameters) => new()
    {
        ["resourceType"] = resourceType,
        ["id"] = id,
        ["parameters"] = new JsonArray(parameters.Select(p => (JsonNode?)new JsonObject { ["name"] = p.Name, ["value"] = p.Value }).ToArray()),
    };

    private static async Task<FhirResult> SendProbeAsync(Browser browser, string path, JsonObject body)
    {
        var response = await browser.PostAsync(path, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = (await JsonOf(response))!;
        return new FhirResult((int)json["status"]!, (string)json["json"]!);
    }

    protected internal static Task<FhirResult> FhirAsync(Browser browser, string resourceType, string? id, params (string Name, string Value)[] parameters) =>
        SendProbeAsync(browser, Probe, EntryBody(resourceType, id, parameters));

    /// <summary>範囲（scope）を限った架空のクライアントで読む。</summary>
    protected internal static Task<FhirResult> LimitedAsync(Browser browser, string[] scopes, string resourceType, params (string Name, string Value)[] parameters)
    {
        var body = EntryBody(resourceType, null, parameters);
        body["scopes"] = new JsonArray(scopes.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());
        return SendProbeAsync(browser, Probe, body);
    }

    /// <summary>束の読み。entry ごとの (HTTP の状態, 中身)。</summary>
    protected internal static async Task<List<(int Status, FhirResult Result)>> BatchAsync(Browser browser, params (string ResourceType, (string Name, string Value)[] Parameters)[] entries)
    {
        var body = new JsonObject { ["entries"] = new JsonArray(entries.Select(e => (JsonNode?)EntryBody(e.ResourceType, null, e.Parameters)).ToArray()) };
        var response = await SendProbeAsync(browser, BatchProbe, body);
        Assert.True(response.Status == 200, $"束が {response.Status}：{response.Json}");
        return response.Node["entry"]!.AsArray().Select(e =>
        {
            var status = int.Parse(((string)e!["response"]!["status"]!)[..3], CultureInfo.InvariantCulture);
            var content = e["resource"] ?? e["response"]!["outcome"];
            return (status, new FhirResult(status, content?.ToJsonString() ?? "{}"));
        }).ToList();
    }

    protected static (string Name, string Value)[] LabParams(string patient, params (string Name, string Value)[] more) =>
        [P("patient", patient), P("category", LabCategory), .. more];

    protected static Task<FhirResult> OrdersAsync(Browser browser, string patient, params (string Name, string Value)[] more) =>
        FhirAsync(browser, "ServiceRequest", null, LabParams(patient, more));

    protected static Task<FhirResult> ReportsAsync(Browser browser, string patient, params (string Name, string Value)[] more) =>
        FhirAsync(browser, "DiagnosticReport", null, LabParams(patient, more));

    protected Task<long> CountDenialRowsAsync(TestTenant tenant) =>
        CountAsync("SELECT count(*) FROM access.authorization_denial WHERE tenant_id = @t", ("t", tenant.Id));

    // ---------- 抽出 ----------

    /// <summary>試験の時計を、DB の今日から days 日後の同じ時刻へ進める（Z2）。職員のログインより前に呼ぶ。</summary>
    protected void AdvanceClockPastNow(int days) => Clock.Advance(DateTimeOffset.UtcNow.AddDays(days) - Clock.GetUtcNow());

    protected static async Task SetDaysAsync(Browser admin, string key, int? days, int revision = 0)
    {
        var response = await admin.SendAsync(HttpMethod.Put, $"/api/settings/{key}", new JsonObject
        {
            ["value"] = days is null ? new JsonObject { ["off"] = true } : new JsonObject { ["days"] = days },
            ["useDefault"] = false,
            ["expectedRevision"] = revision,
            ["reason"] = "試験の設定",
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"設定 {key} が {(int)response.StatusCode}");
    }

    /// <summary>台帳に登録する。person は Person(i) の番号（生年月日は 1980-04-01 の i 日後）。</summary>
    protected static async Task EnrollAsync(Browser browser, string number, int person)
    {
        var body = EnrollmentSteps.BodyOf(await EnrollmentSteps.UsableLookupAsync(browser, CareKey(number)));
        body["confirmedBirthDate"] = new DateOnly(1980, 4, 1).AddDays(person).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var response = await EnrollmentSteps.SendEnrollAsync(browser, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"台帳の登録が {(int)response.StatusCode}");
    }

    protected static JsonObject CareKey(string number) => new() { ["system"] = PatientNumberSystem, ["value"] = number };

    protected static Task<HttpResponseMessage> ExtractAsync(LrCtx c) => c.S.Clerk.PostAsync($"{Care}/extraction-runs");

    protected async Task ExtractOkAsync(LrCtx c)
    {
        Clock.Advance(TimeSpan.FromSeconds(1));
        var response = await ExtractAsync(c);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"抽出が {(int)response.StatusCode}：{await response.Content.ReadAsStringAsync(Ct)}");
    }

    protected async Task<Guid?> OpenTaskAsync(LrCtx c, string number, string kind = "missed_lab_follow_up") =>
        await ScalarAdminAsync("SELECT id FROM care.task WHERE tenant_id = @t AND patient_key_value = @n AND kind = @k AND status = 'open'",
            ("t", c.S.Tenant.Id), ("n", number), ("k", kind)) as Guid?;

    protected async Task<string> TaskColumnAsync(Guid task, string column) =>
        (string?)await ScalarAdminAsync($"SELECT coalesce({column}::text, '-') FROM care.task WHERE id = @i", ("i", task)) ?? "(行なし)";

    protected static async Task<JsonNode> TaskDetailAsync(Browser browser, Guid task)
    {
        var response = await browser.GetAsync($"{Care}/tasks/{task}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    /// <summary>この医療機関の、抽出の実行の記録を除く継続管理の行（何も変わらないことの確かめ）。</summary>
    protected async Task<string> CareSnapshotAsync(LrCtx c)
    {
        var parts = new List<string>();
        foreach (var table in new[] { "enrollment", "task", "task_trigger", "task_assignment", "contact_attempt" })
            parts.Add($"{table}：" + (string?)await ScalarAdminAsync($"SELECT coalesce(string_agg(to_jsonb(x)::text, ' ' ORDER BY to_jsonb(x)::text), '') FROM care.{table} x WHERE tenant_id = @t", ("t", c.S.Tenant.Id)));
        return string.Join('\n', parts);
    }

    /// <summary>抽出の実行の数（成否ごと）。</summary>
    protected Task<long> RunCountAsync(LrCtx c, string outcome) =>
        CountAsync("SELECT count(*) FROM care.extraction_run WHERE tenant_id = @t AND outcome = @o", ("t", c.S.Tenant.Id), ("o", outcome));

    /// <summary>
    /// 14日前に出した当日の指示が、2人の患者に1つずつある場面。2人とも台帳に登録し、検査漏れの条件を14日にする。O1・O2（次回の受診時）は間の受診がないので当たらない。
    /// </summary>
    protected async Task<OverdueCtx> OverdueSetupAsync(bool useLab = true)
    {
        AdvanceClockPastNow(14);
        var c = await LrSetupAsync();
        var (order1, version1) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1, "same_day");
        var (order2, _) = await FinalizedLabAsync(c.S, c.M, c.P2, c.E2, "same_day");
        var (admin, _) = await StaffOfAsync(c.S.Tenant, Role.Admin, 91);
        await EnrollAsync(c.S.Physician, c.N1, 1);
        await EnrollAsync(c.S.Physician, c.N2, 2);
        if (useLab) await SetDaysAsync(admin, "care.extraction.lab_overdue_days", 14);
        Spy.Clear();
        return new OverdueCtx(c, admin, order1, version1, order2);
    }

    protected sealed record OverdueCtx(LrCtx C, Browser Admin, string Order1, string Version1, string Order2);
}
