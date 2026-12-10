using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.Reception;
using Zero.Kernel.Data;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 本体の標準 API の読みの基本形（#308、リスクA）の受入試験の共通部分。実装より先に、実装者とは別に qa が書いた
/// （設計メモ docs/specs/fhir-read-api.md v0.3、ADR-0033）。
/// 読みの口 IFhirReadPort は HTTP の口を持たない（3.3 の c、7.3）。そこで試験のホストに「探り口」POST /api/test-fhir/read を足し、
/// 認証したセッションの要求のスコープの中で DI から IFhirReadPort を受け取って呼ぶ（4.2 の「呼んだ側の要求のスコープの ITenantContext と ICurrentUser」の形）。
/// 探り口そのものは認可をかけない（読みの口の中の認可 7.1 を確かめるため）。型は FhirReadReflection で名前から引く。
/// 予約・受付は #306 の API と、予約の試験の補助（Issue368Base）で作る。
/// 設計メモが決めていなくて推測した点（食い違えば、設計メモか試験のどちらかを直す。PR 本文にも書いた）：
/// F1 機能の宣言は ResourceType = "metadata"、Id = null で要求する。
/// F2 読み方（_history・$everything）は Id に「&lt;id&gt;/_history」「&lt;id&gt;/$everything」と続けて表す（FhirReadRequest に読み方の項目がないため）。
/// F3 拒否の記録は access.authorization_denial に医療機関つきで1行。監査は audit.audit_entry の outcome = denied。
/// F4 searchset の Bundle は entry[].resource にリソースを並べ、total を持たなくてもよい（件数は entry の数で数える）。
/// F5 OperationOutcome の issue[0].code は 11節の値（invalid・not-supported・forbidden・login・too-costly・transient）。
/// 架空のデータだけ（「架空　太郎」、医療機関「架空第一クリニック」）。
/// </summary>
public abstract class FhirApiTestBase : Issue368Base
{
    protected const string Probe = "/api/test-fhir/read";
    // 正規URLの土台は ZeroFhirCanonical から組み立て、パスは試験の中で書く（#307、fhir-interchange.md 4.2。製品の名前空間の定数そのものとは比べない）。
    protected const string PatientNumberSystem = Zero.Kernel.Fhir.ZeroFhirCanonical.SidBase + "patient-number";
    protected const string AppointmentSystem = Zero.Kernel.Fhir.ZeroFhirCanonical.SidBase + "appointment";
    protected const string EncounterSystem = Zero.Kernel.Fhir.ZeroFhirCanonical.SidBase + "encounter";
    protected const string AppointmentKindSystem = Zero.Kernel.Fhir.ZeroFhirCanonical.CodeSystemBase + "appointment-kind";
    protected const string DepartmentSystem = Zero.Kernel.Fhir.ZeroFhirCanonical.CodeSystemBase + "department";

    /// <summary>口に来た要求（リソースの種類）の記録（T-B2）。RecordsPortCalls が true のときだけ記録する。</summary>
    protected System.Collections.Concurrent.ConcurrentQueue<string> PortCalls { get; } = new();

    protected virtual bool RecordsPortCalls => false;

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.ConfigureServices(services => services.AddSingleton<Microsoft.AspNetCore.Hosting.IStartupFilter>(new ProbeFilter()));
        if (RecordsPortCalls)
        {
            builder.ConfigureTestServices(services => PortCallRecorder.Wrap(services, PortCalls)); // アプリの登録の後に差し替える
        }
    }

    private sealed class ProbeFilter : Microsoft.AspNetCore.Hosting.IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseEndpoints(MapFhirProbe);
        };
    }

    /// <summary>
    /// 探り口。本文 { resourceType, id, parameters: [{name, value}], mode, scopes }。応答 { status, json }。
    /// mode：
    ///  - port（既定）：DI の IFhirReadPort を、この要求の CancellationToken で呼ぶ。
    ///  - port-in-caller-transaction：この要求の作業の単位（IUnitOfWork）でトランザクションを開いたまま口を呼び、その後で取り消す（T-Z8）。
    ///  - port-cancelled：取り消し済みの CancellationToken で口を呼ぶ（T-Z11）。応答の status は取り消されたら 499。
    ///  - service：試験用のクライアント（scopes の範囲だけ）で FhirReadService を呼ぶ（T-Z9）。
    /// </summary>
    private static void MapFhirProbe(IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost(Probe, async (HttpContext http, JsonElement body, CancellationToken ct) =>
        {
            var request = FhirReadReflection.NewRequest(
                body.GetProperty("resourceType").GetString()!,
                body.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null,
                body.TryGetProperty("parameters", out var ps)
                    ? ps.EnumerateArray().Select(p => new KeyValuePair<string, string>(p.GetProperty("name").GetString()!, p.GetProperty("value").GetString()!)).ToList()
                    : []);
            var mode = body.TryGetProperty("mode", out var m) ? m.GetString() : "port";
            var services = http.RequestServices;
            (int Status, string Json) result;
            switch (mode)
            {
                case "port-in-caller-transaction":
                {
                    var unitOfWork = services.GetRequiredService<IUnitOfWork>();
                    await unitOfWork.BeginAsync(ct);
                    result = await FhirReadReflection.ReadViaPortAsync(services.GetRequiredService(FhirReadReflection.PortType), request, ct);
                    await unitOfWork.RollbackAsync(ct);
                    break;
                }

                case "port-cancelled":
                {
                    using var cancelled = new CancellationTokenSource();
                    await cancelled.CancelAsync();
                    try
                    {
                        result = await FhirReadReflection.ReadViaPortAsync(services.GetRequiredService(FhirReadReflection.PortType), request, cancelled.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        result = (499, "");
                    }

                    break;
                }

                case "service":
                    result = await FhirReadReflection.ReadViaServiceAsync(services, "test-limited-client",
                        body.GetProperty("scopes").EnumerateArray().Select(s => s.GetString()!), request, ct);
                    break;
                default:
                    result = await FhirReadReflection.ReadViaPortAsync(services.GetRequiredService(FhirReadReflection.PortType), request, ct);
                    break;
            }

            return Results.Ok(new { status = result.Status, json = result.Json });
        });

    // ---- 読みの補助 ----

    protected sealed record FhirResult(int Status, string Json)
    {
        public JsonNode Node => JsonNode.Parse(Json)!;

        /// <summary>searchset の entry[].resource（F4）。</summary>
        public List<JsonNode> Resources =>
            Node["entry"] is JsonArray entries ? entries.Select(e => e!["resource"]!).ToList() : [];

        public string IssueCode => (string?)Node["issue"]?[0]?["code"] ?? "";
    }

    protected static (string, string) P(string name, string value) => (name, value);

    protected static async Task<FhirResult> FhirAsync(Browser browser, string resourceType, string? id, params (string Name, string Value)[] parameters) =>
        await FhirModeAsync(browser, "port", resourceType, id, null, parameters);

    protected static async Task<FhirResult> FhirModeAsync(Browser browser, string mode, string resourceType, string? id, string[]? scopes, params (string Name, string Value)[] parameters)
    {
        var body = new JsonObject
        {
            ["resourceType"] = resourceType,
            ["id"] = id,
            ["parameters"] = new JsonArray(parameters.Select(p => (JsonNode?)new JsonObject { ["name"] = p.Name, ["value"] = p.Value }).ToArray()),
            ["mode"] = mode,
        };
        if (scopes is not null) body["scopes"] = new JsonArray(scopes.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());
        var response = await browser.PostAsync(Probe, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = (await JsonOf(response))!;
        return new FhirResult((int)json["status"]!, (string)json["json"]!);
    }

    protected static Task<FhirResult> PatientByNumberAsync(Browser browser, string number) =>
        FhirAsync(browser, "Patient", null, P("identifier", $"{PatientNumberSystem}|{number}"));

    protected static Task<FhirResult> AppointmentsAsync(Browser browser, string patientId, params (string Name, string Value)[] more) =>
        FhirAsync(browser, "Appointment", null, [P("patient", patientId), .. more]);

    protected static Task<FhirResult> EncountersAsync(Browser browser, string patientId, params (string Name, string Value)[] more) =>
        FhirAsync(browser, "Encounter", null, [P("patient", patientId), .. more]);

    protected static JsonNode ResourceWithId(FhirResult result, string id) =>
        result.Resources.SingleOrDefault(r => (string?)r["id"] == id) ?? throw new Xunit.Sdk.XunitException($"searchset に id {id} がない：{result.Json}");

    protected static string? IdentifierValue(JsonNode resource, string system) =>
        resource["identifier"] is JsonArray ids ? (string?)ids.FirstOrDefault(i => (string?)i!["system"] == system)?["value"] : null;

    /// <summary>その医療機関の拒否の記録（access.authorization_denial）の件数（F3）。</summary>
    protected Task<long> CountDenialRowsAsync(TestTenant tenant) =>
        CountAsync("SELECT count(*) FROM access.authorization_denial WHERE tenant_id = @t", ("t", tenant.Id));

    /// <summary>fhir.* の監査の件数（8.1）。</summary>
    protected Task<long> CountFhirAuditAsync(TestTenant tenant, string action, string? patientId, string outcome) =>
        CountAuditAsync(tenant, action, patientId, outcome);

    protected Task<long> CountAllFhirAuditAsync(TestTenant tenant) =>
        CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action LIKE 'fhir.%'", ("t", tenant.Id));

    /// <summary>医事職員（care.* を持つ）・管理者（持たない）・管理栄養士（care.task.read を持ち care.enrollment.manage を持たない）・看護師。</summary>
    protected sealed record Staffs(Browser Clerk, Browser Admin, Browser Dietitian, Browser Nurse);

    protected async Task<Staffs> CareStaffsAsync(Setup s, string prefix = "f")
    {
        var (admin, _) = await LoginStaffAsync(s.Tenant, $"test-{prefix}-admin", "架空 管理一", Role.Admin);
        var (dietitian, _) = await LoginStaffAsync(s.Tenant, $"test-{prefix}-diet", "架空 栄養一", Role.Dietitian);
        var (nurse, _) = await LoginStaffAsync(s.Tenant, $"test-{prefix}-nurse", "架空 看護一", Role.Nurse);
        return new Staffs(s.Clerk, admin, dietitian, nurse);
    }

    /// <summary>
    /// 1人の患者に、予約を数多く入れる（件数の上限 5.1 の試験）。業務の道では時間がかかるので、管理用の接続で 5.2 の列のとおりに入れる。
    /// </summary>
    protected async Task SeedManyBookedAsync(Setup s, string patientId, DateOnly firstDate, int count)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand("""
            WITH ids AS (SELECT gen_random_uuid() AS id, g AS n FROM generate_series(0, @count - 1) g),
            a AS (INSERT INTO reception.appointment (id, tenant_id, patient_id, created_by, identity_link_acknowledged, create_request_id)
                  SELECT id, @t, @p, @by, false, gen_random_uuid() FROM ids),
            e AS (INSERT INTO reception.appointment_event (id, tenant_id, appointment_id, sequence, previous_sequence, from_status, to_status, cause, service_date, start_time,
                    duration_minutes, department_id, attending_physician, kind, memo, changed_by)
                  SELECT gen_random_uuid(), @t, id, 1, NULL, NULL, 'booked', 'created', @d + (n / 20), make_time(9 + (n % 20) / 4, ((n % 20) % 4) * 15, 0), 15, @dep, @ph, 'consultation', NULL, @by FROM ids)
            INSERT INTO reception.appointment_state (tenant_id, appointment_id, status, service_date, last_sequence, updated_at)
            SELECT @t, id, 'booked', @d + (n / 20), 1, now() FROM ids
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

    // ---- 試験の前提を正しくする補助（#411 の直し。#414 で受入テストの誤りと分かったもの） ----

    /// <summary>同じ日・同じ診療科の2回目からの受付に付ける理由（REQ-103 の4。理由がないと 409 same-day-encounter-exists）。FHIR の応答には出ない。</summary>
    protected const string SameDayReason = "架空の同日の理由";

    /// <summary>予約から受付する。その患者・その日・その診療科で2回目からの受付なので、同日の理由を付けて送る。</summary>
    protected static async Task<string> ArriveSameDayOkAsync(Browser browser, string patientId, Setup s, string appointmentId)
    {
        var body = ArriveBody(patientId, s, appointmentId);
        body["sameDayReason"] = SameDayReason;
        var response = await CreateAsync(browser, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (string)(await JsonOf(response))!["encounterId"]!;
    }

    /// <summary>
    /// 患者番号が長く、まれな値になるように、その医療機関の連番を先へ進めてから登録する（T-L3・T-E2）。
    /// 最初の患者の番号（例「13」）は短く、監査の行やログの GUID・時刻の中に偶然現れて、照合が誤って落ちるため。
    /// 連番の本体を 4829317064 にすると、登録される患者の本体は 4829317065、番号はそれに検査数字を足した11桁になる。
    /// </summary>
    protected async Task<Registered> RegisterWithLongNumberAsync(Setup s, JsonObject person)
    {
        await ScalarAdminAsync(
            "INSERT INTO patients.patient_number_counter (tenant_id, last_body) VALUES (@t, 4829317064) ON CONFLICT (tenant_id) DO UPDATE SET last_body = 4829317064",
            ("t", s.Tenant.Id));
        var registered = await RegisterOkAsync(s.Clerk, person);
        Assert.StartsWith("4829317065", registered.Number, StringComparison.Ordinal);
        Assert.Equal(11, registered.Number.Length);
        return registered;
    }

    /// <summary>
    /// 患者番号が、識別子として独立した形で現れるかを見る正規表現（PostgreSQL の ARE と .NET の両方で同じ意味）。
    /// 前後が英数字・「.」「:」「+」「-」でないところに番号がそのまま現れたら当たる（「13」「"13"」「|13」「=13」「 13 」など）。
    /// GUID（16進と「-」）、時刻（「:」「.」「+」）、日付（「-」）の中に番号の数字が偶然並んだものには当たらない。
    /// </summary>
    protected static string StandaloneTokenPattern(string token)
    {
        Assert.Matches("^[0-9]+$", token); // 患者番号は数字だけ。正規表現の特別な文字を含まない
        return "(^|[^0-9A-Za-z.:+-])" + token + "([^0-9A-Za-z.:+-]|$)";
    }

    /// <summary>その医療機関の監査の行（row_to_json）に、患者番号が識別子として独立した形で現れるか。</summary>
    protected async Task<bool> AuditRowsContainStandaloneAsync(TestTenant tenant, string number) =>
        await CountAsync("SELECT count(*) FROM audit.audit_entry e WHERE e.tenant_id = @t AND row_to_json(e)::text ~ @re",
            ("t", tenant.Id), ("re", StandaloneTokenPattern(number))) > 0;

    /// <summary>集めたログのどの行にも、患者番号が識別子として独立した形で現れないこと。</summary>
    protected void AssertLogsDoNotContainStandalone(string number)
    {
        var pattern = new System.Text.RegularExpressions.Regex(StandaloneTokenPattern(number), System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        Assert.NotEmpty(Logs.Lines); // ログを集められていること（空だと何も確かめていない）
        foreach (var line in Logs.Lines)
            Assert.False(pattern.IsMatch(line), $"ログに患者番号が現れた：{line}");
    }

    protected static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>DI の IFhirReadPort を、呼ばれたリソースの種類を記録する包みに替える（T-B2）。生存期間は元の登録のまま。</summary>
internal static class PortCallRecorder
{
    public static void Wrap(IServiceCollection services, System.Collections.Concurrent.ConcurrentQueue<string> calls)
    {
        var portType = FhirReadReflection.PortType;
        var original = services.Last(d => d.ServiceType == portType);
        services.Remove(original);
        services.Add(new ServiceDescriptor(portType, provider =>
        {
            var inner = original.ImplementationInstance
                ?? original.ImplementationFactory?.Invoke(provider)
                ?? ActivatorUtilities.CreateInstance(provider, original.ImplementationType!);
            var proxy = System.Reflection.DispatchProxy.Create(portType, typeof(RecordingProxy));
            ((RecordingProxy)proxy).Inner = inner;
            ((RecordingProxy)proxy).Calls = calls;
            return proxy;
        }, original.Lifetime));
    }
}

public class RecordingProxy : System.Reflection.DispatchProxy
{
    internal object Inner { get; set; } = null!;

    internal System.Collections.Concurrent.ConcurrentQueue<string> Calls { get; set; } = null!;

    protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
    {
        // 束の読み（ReadBatchAsync。#417）では、束の entry ごとにリソースの種類を記録する（T-B2 が束にしても口に来た要求を見られるように）。
        var requests = args![0] is System.Collections.IEnumerable list && args[0] is not string ? list.Cast<object>().ToList() : [args[0]!];
        foreach (var request in requests)
        {
            Calls.Enqueue((string)request.GetType().GetProperty("ResourceType")!.GetValue(request)!);
        }

        return targetMethod!.Invoke(Inner, args);
    }
}
