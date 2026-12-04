using System.Net.Http.Json;

namespace Zero.Api.Tests.TenantIsolation;

// 受付のエンドポイント（#244、docs/specs/visit-flow.md 7.1節）の分離の事例。ApiIsolationHarnessTests がエンドポイントの一覧と照らす。
// 分離そのものの確かめ（別の医療機関の受付を読む・開始・取消が存在しないIDと同じ応答、別の医療機関の患者・診療科・医師での作成、
// 一覧・選択肢への漏れ）は、Reception/Issue244ReceptionAcceptanceTests.cs の ISO_ の試験が実際に要求を送って確かめる。
// ResourceIds のキー：encounter（Bの受付）、patient（Bの患者）、department（Bの診療科）、physician（Bの医師の職員ID）。

internal sealed class ReceptionOptionsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/reception/options";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/reception/options", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class CreateEncounterCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/encounters", Body(b.ResourceIds["patient"], b.ResourceIds["department"], b.ResourceIds["physician"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/encounters", Body(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid department, Guid physician) => new
    {
        requestId = Guid.NewGuid(), patientId = patient, departmentId = department, attendingPhysician = physician, visitKind = "first",
        identityLinkAcknowledged = false,
    };
}

internal sealed class ListEncountersCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/encounters";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/encounters", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class EncounterDetailCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/encounters/{encounterId}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{b.ResourceIds["encounter"]}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{Guid.NewGuid()}", ct);
}

internal sealed class StartExaminationCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/start-examination";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{b.ResourceIds["encounter"]}/start-examination", new { patientId = b.ResourceIds["patient"] }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/start-examination", new { patientId = Guid.NewGuid() }, ct);
}

internal sealed class CancelEncounterCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/cancel";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{b.ResourceIds["encounter"]}/cancel", new { patientId = b.ResourceIds["patient"], reason = "試験" }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/cancel", new { patientId = Guid.NewGuid(), reason = "試験" }, ct);
}
