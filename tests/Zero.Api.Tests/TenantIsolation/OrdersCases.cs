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

    private static object Body(Guid patient, Guid encounter) => new { patientId = patient, encounterId = encounter, expectedRevision = 1, versionNumber = 1, attemptNumber = 1 };
}

// 処方の訂正・取消のエンドポイント（#540、docs/specs/prescriptions.md 15.7）の分離の事例。分離そのものの確かめ（別の医療機関の処方の訂正・取消・版の一覧が
// 存在しない ID と同じ 404）は Orders/Issue540CorrectionAcceptanceTests.cs の C9 が、DB の分離は Issue540DatabaseTests.cs の D11 が確かめる。

internal sealed class StartPrescriptionCorrectionCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/prescriptions/{prescriptionId}/corrections";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/prescriptions/{b.ResourceIds["prescription"]}/corrections", Body(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/prescriptions/{Guid.NewGuid()}/corrections", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter) => new { requestId = Guid.NewGuid(), patientId = patient, encounterId = encounter, baseVersionId = Guid.NewGuid() };
}

internal sealed class CancelPrescriptionCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/prescriptions/{prescriptionId}/cancel";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/prescriptions/{b.ResourceIds["prescription"]}/cancel", Body(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/prescriptions/{Guid.NewGuid()}/cancel", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter) =>
        new { requestId = Guid.NewGuid(), patientId = patient, encounterId = encounter, versionId = Guid.NewGuid(), cause = "other", reason = "架空の理由" };
}

internal sealed class PrescriptionVersionsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/prescriptions/{prescriptionId}/versions";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/prescriptions/{b.ResourceIds["prescription"]}/versions", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/prescriptions/{Guid.NewGuid()}/versions", ct);
}

internal sealed class OpenPrescriptionCorrectionsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/prescriptions/open-corrections";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/prescriptions/open-corrections", ct); // 医療機関を入力に取らない（今の職員の下書きだけ）

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

// 病名のエンドポイント（#466、docs/specs/diseases.md 7節）の分離の事例。分離そのものの確かめ（別の医療機関の受付・病名・版の ID が存在しない ID と同じ応答、
// 別の医療機関のマスタの版は 409、ListAsync が空）は Orders/Issue466DiseaseAcceptanceTests.cs・Issue466DiseaseBillingReadTests.cs の DZ22 が、
// DB の分離は Issue466DiseaseDatabaseTests.cs の DZ23 が確かめる。ResourceIds のキー：encounter（Bの受付）、patient（Bの患者）、disease（Bの病名）、diseaseVersion（Bの病名の版）。

internal sealed class SearchDiseaseMasterCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/order-masters/diseases";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/order-masters/diseases?q=ZD", ct); // 医療機関を入力に取らない（今の医療機関のマスタだけ）

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class SearchDiseaseModifierMasterCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/order-masters/disease-modifiers";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/order-masters/disease-modifiers?q=ZM", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class AddDiseaseCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/diseases";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{b.ResourceIds["encounter"]}/diseases", Body(b.ResourceIds["patient"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/diseases", Body(Guid.NewGuid()), ct);

    private static object Body(Guid patient) => new
    {
        requestId = Guid.NewGuid(), patientId = patient,
        disease = new { name = new { coded = false, text = "架空の病名" }, modifiers = Array.Empty<object>(), startedOn = "2025-04-01", suspected = false, primary = false, outcome = new { kind = "none" } },
    };
}

internal sealed class ListDiseasesCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/encounters/{encounterId}/diseases";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{b.ResourceIds["encounter"]}/diseases", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{Guid.NewGuid()}/diseases", ct);
}

internal sealed class ChangeDiseaseCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/diseases/{diseaseId}/versions";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/diseases/{b.ResourceIds["disease"]}/versions",
            Body(b.ResourceIds["patient"], b.ResourceIds["encounter"], b.ResourceIds["diseaseVersion"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/diseases/{Guid.NewGuid()}/versions", Body(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter, Guid version) => new
    {
        requestId = Guid.NewGuid(), patientId = patient, encounterId = encounter, expectedVersionId = version, changeKind = "updated",
        disease = new { name = new { coded = false, text = "架空の病名" }, modifiers = Array.Empty<object>(), startedOn = "2025-04-01", suspected = false, primary = true, outcome = new { kind = "none" } },
    };
}

internal sealed class DiseaseHistoryCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/diseases/{diseaseId}/versions";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/diseases/{b.ResourceIds["disease"]}/versions?encounterId={b.ResourceIds["encounter"]}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/diseases/{Guid.NewGuid()}/versions?encounterId={Guid.NewGuid()}", ct);
}
