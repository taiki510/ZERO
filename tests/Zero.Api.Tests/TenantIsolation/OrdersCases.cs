using System.Net.Http.Json;

namespace Zero.Api.Tests.TenantIsolation;

// 処方とマスタのエンドポイント（#421、docs/specs/prescriptions.md 7節）の分離の事例。ApiIsolationHarnessTests がエンドポイントの一覧と照らす。
// 分離そのものの確かめ（別の医療機関の受付・処方の一覧・写す元の候補・作成・写す・保存・確定・破棄が、存在しないIDと同じ応答）は、
// Orders/Issue421PrescriptionMixupAcceptanceTests.cs の ISO_ の試験が、DB の分離は Issue421PrescriptionDatabaseTests.cs の ISO_ の試験が確かめる。
// ResourceIds のキー：encounter（Bの受付）、patient（Bの患者）、prescription（Bの処方）。

internal sealed class SearchDrugsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/order-masters/drugs";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/order-masters/drugs?q=ZX", ct); // 医療機関を入力に取らない（今の医療機関のマスタだけ）

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class ListUsagesCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/order-masters/usages";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/order-masters/usages", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class CreatePrescriptionCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/prescriptions";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{b.ResourceIds["encounter"]}/prescriptions", Body(b.ResourceIds["patient"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/prescriptions", Body(Guid.NewGuid()), ct);

    private static object Body(Guid patient) => new { requestId = Guid.NewGuid(), patientId = patient };
}

internal sealed class ListPrescriptionsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/encounters/{encounterId}/prescriptions";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{b.ResourceIds["encounter"]}/prescriptions", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{Guid.NewGuid()}/prescriptions", ct);
}

internal sealed class PrescriptionSourcesCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/encounters/{encounterId}/prescription-sources";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{b.ResourceIds["encounter"]}/prescription-sources", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{Guid.NewGuid()}/prescription-sources", ct);
}

internal sealed class SavePrescriptionCase : ITenantIsolationCase
{
    public string Method => "PUT";

    public string RoutePattern => "/api/prescriptions/{prescriptionId}/draft";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/prescriptions/{b.ResourceIds["prescription"]}/draft", Body(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/prescriptions/{Guid.NewGuid()}/draft", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter) => new { patientId = patient, encounterId = encounter, expectedRevision = 1, dispensing = "outside", lines = Array.Empty<object>() };
}

internal sealed class FinalizePrescriptionCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/prescriptions/{prescriptionId}/finalize";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/prescriptions/{b.ResourceIds["prescription"]}/finalize", Body(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/prescriptions/{Guid.NewGuid()}/finalize", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter) =>
        new { requestId = Guid.NewGuid(), patientId = patient, encounterId = encounter, expectedRevision = 1, acknowledgedNoteLines = Array.Empty<int>() };
}

internal sealed class DiscardPrescriptionCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/prescriptions/{prescriptionId}/discard";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/prescriptions/{b.ResourceIds["prescription"]}/discard", Body(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/prescriptions/{Guid.NewGuid()}/discard", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter) => new { patientId = patient, encounterId = encounter, expectedRevision = 1 };
}
