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

// 病名の取消・取消の前の読み・看護師と管理栄養士の今の病名の読み（#470、diseases.md 15.5）。分離そのものの確かめは
// Orders/Issue470DiseaseCancelAcceptanceTests.cs の DZ45_DZ46_another_clinics_ids_are_404_like_nonexistent_ids_… が行う。

internal sealed class CancelDiseaseCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/diseases/{diseaseId}/cancel";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/diseases/{b.ResourceIds["disease"]}/cancel",
            Body(b.ResourceIds["patient"], b.ResourceIds["encounter"], b.ResourceIds["diseaseVersion"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/diseases/{Guid.NewGuid()}/cancel", Body(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter, Guid version) => new
    {
        requestId = Guid.NewGuid(), patientId = patient, encounterId = encounter, versionId = version, cause = "mixup", reason = "架空の取消理由",
    };
}

internal sealed class DiseaseCancellationPreviewCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/diseases/{diseaseId}/cancellation-preview";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/diseases/{b.ResourceIds["disease"]}/cancellation-preview?encounterId={b.ResourceIds["encounter"]}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/diseases/{Guid.NewGuid()}/cancellation-preview?encounterId={Guid.NewGuid()}", ct);
}

internal sealed class CurrentDiseasesCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/encounters/{encounterId}/diseases/current";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{b.ResourceIds["encounter"]}/diseases/current", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{Guid.NewGuid()}/diseases/current", ct);
}

// 検査の指示とセットのエンドポイント（#532、docs/specs/lab-orders-and-nutrition-requests.md 6節）の分離の事例。分離そのものの確かめ（別の医療機関の受付・指示・セットの ID が
// 存在しない ID と同じ応答、一覧に出ない）は Orders/Issue532LabOrderAcceptanceTests.cs の ISO_ の試験が、DB の分離は Issue532LabOrderDatabaseTests.cs が確かめる。
// ResourceIds のキー：encounter（Bの受付）、patient（Bの患者）、labOrder（Bの検査の指示）、labOrderVersion（Bの指示の版）、labSet（Bのセット）。

internal sealed class SearchLabTestsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/order-masters/lab-tests";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/order-masters/lab-tests?q=ZL", ct); // 医療機関を入力に取らない（今の医療機関のマスタだけ）

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class ListLabSetsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/lab-sets";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/lab-sets", ct); // 医療機関を入力に取らない

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class ListAdminLabSetsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/admin/lab-sets";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/admin/lab-sets", ct); // 医療機関を入力に取らない

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class CreateLabSetCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/admin/lab-sets";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/admin/lab-sets", LabCaseBodies.Set(), ct); // 医療機関を入力に取らない（今の医療機関に作る）

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class UpdateLabSetCase : ITenantIsolationCase
{
    public string Method => "PUT";

    public string RoutePattern => "/api/admin/lab-sets/{setId:guid}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/admin/lab-sets/{b.ResourceIds["labSet"]}", LabCaseBodies.Set(), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/admin/lab-sets/{Guid.NewGuid()}", LabCaseBodies.Set(), ct);
}

internal sealed class CreateLabOrderCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/lab-orders";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{b.ResourceIds["encounter"]}/lab-orders", new { requestId = Guid.NewGuid(), patientId = b.ResourceIds["patient"] }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/lab-orders", new { requestId = Guid.NewGuid(), patientId = Guid.NewGuid() }, ct);
}

internal sealed class ListLabOrdersCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/encounters/{encounterId}/lab-orders";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{b.ResourceIds["encounter"]}/lab-orders", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{Guid.NewGuid()}/lab-orders", ct);
}

internal sealed class LabOrdersDueCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/encounters/{encounterId}/lab-orders/due";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{b.ResourceIds["encounter"]}/lab-orders/due", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{Guid.NewGuid()}/lab-orders/due", ct);
}

internal sealed class SaveLabOrderCase : ITenantIsolationCase
{
    public string Method => "PUT";

    public string RoutePattern => "/api/lab-orders/{labOrderId}/draft";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/lab-orders/{b.ResourceIds["labOrder"]}/draft", Body(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/lab-orders/{Guid.NewGuid()}/draft", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter) =>
        new { patientId = patient, encounterId = encounter, expectedRevision = 1, timing = "same_day", destination = "inside", items = Array.Empty<object>() };
}

internal sealed class FinalizeLabOrderCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/lab-orders/{labOrderId}/finalize";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/lab-orders/{b.ResourceIds["labOrder"]}/finalize", Body(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/lab-orders/{Guid.NewGuid()}/finalize", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter) => new { requestId = Guid.NewGuid(), patientId = patient, encounterId = encounter, expectedRevision = 1 };
}

internal sealed class DiscardLabOrderCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/lab-orders/{labOrderId}/discard";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/lab-orders/{b.ResourceIds["labOrder"]}/discard", Body(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/lab-orders/{Guid.NewGuid()}/discard", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter) => new { patientId = patient, encounterId = encounter, expectedRevision = 1 };
}

internal sealed class CancelLabOrderCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/lab-orders/{labOrderId}/cancel";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/lab-orders/{b.ResourceIds["labOrder"]}/cancel",
            Body(b.ResourceIds["patient"], b.ResourceIds["encounter"], b.ResourceIds["labOrderVersion"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/lab-orders/{Guid.NewGuid()}/cancel", Body(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter, Guid version) =>
        new { requestId = Guid.NewGuid(), patientId = patient, encounterId = encounter, expectedVersionId = version, cause = "mixup", reason = "架空の取消の理由" };
}

internal static class LabCaseBodies
{
    public static object Set() => new { name = "架空のセット", displayOrder = 1, active = true, items = new[] { "ZL0001" } };
}

// 検査結果の取り込みと照合のエンドポイント（#533、docs/specs/lab-results-import.md 7節）の分離の事例。分離そのものの確かめ（別の医療機関の報告・取り込み・検査会社が
// 見えない、存在しない ID と同じ応答）は Orders/Issue533ManualLinkAcceptanceTests.cs の LR12 が、DB の分離は行の分離（RLS）が確かめる。
// ResourceIds のキー：labReport（Bの検査結果の報告）、labResultSource（Bの検査会社）、patient（Bの患者）。

internal static class LabResultCaseIds
{
    public static Guid Of(OtherTenantData b, string key) => b.ResourceIds.TryGetValue(key, out var id) ? id : Guid.NewGuid();

    public static HttpContent Upload()
    {
        var content = new MultipartFormDataContent();
        content.Add(new StringContent(Guid.NewGuid().ToString()), "requestId");
        content.Add(new ByteArrayContent("H,ZLR,1,LABX,B-0001,2026-12-12T09:00:00+09:00\nT,0\n"u8.ToArray()), "file", "result-0001.csv");
        return content;
    }
}

internal sealed class ImportLabResultsCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/lab-result-imports";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsync("/api/lab-result-imports", LabResultCaseIds.Upload(), ct); // 医療機関を入力に取らない（今の医療機関の検査会社・患者・指示だけに当てる）

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class ListLabResultImportsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/lab-result-imports";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/lab-result-imports", ct); // 医療機関を入力に取らない

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class UnmatchedLabReportsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/lab-reports/unmatched";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/lab-reports/unmatched", ct); // 医療機関を入力に取らない

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

// 件数の口と受付番号の口（#1092。設計メモ 7.9・7.10）。別の医療機関の報告が数えられない・引けないことは Orders/Issue1092CountLookupImportsAcceptanceTests.cs の
// A1_A6_A7_another_clinic_… が、同じ検査会社の符号・受付番号が両方にある場合も含めて確かめる。

internal sealed class CountUnmatchedLabReportsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/lab-reports/unmatched/count";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/lab-reports/unmatched/count", ct); // 医療機関を入力に取らない

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class SearchLabReportsCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/lab-reports/search";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/lab-reports/search", new { accessionNo = "ISO-0001" }, ct); // 今の医療機関の報告だけに当てる（ID を入力に取らない）

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/lab-reports/search", new { accessionNo = "ISO-9999" }, ct); // ない受付番号と同じ応答（200 で空）
}

internal sealed class LabReportDetailCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/lab-reports/{reportId:guid}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/lab-reports/{LabResultCaseIds.Of(b, "labReport")}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/lab-reports/{Guid.NewGuid()}", ct);
}

internal sealed class LabReportLinkPreviewCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/lab-reports/{reportId:guid}/link-preview";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/lab-reports/{LabResultCaseIds.Of(b, "labReport")}/link-preview?patientId={LabResultCaseIds.Of(b, "patient")}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/lab-reports/{Guid.NewGuid()}/link-preview?patientId={Guid.NewGuid()}", ct);
}

internal sealed class LinkLabReportCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/lab-reports/{reportId:guid}/links";

    private static object Body(Guid patient) => new { requestId = Guid.NewGuid(), patientId = patient, expectedDemographicsVersionId = Guid.NewGuid(), expectedLinkNo = 1, labOrderId = (Guid?)null, reason = "試験" };

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/lab-reports/{LabResultCaseIds.Of(b, "labReport")}/links", Body(LabResultCaseIds.Of(b, "patient")), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/lab-reports/{Guid.NewGuid()}/links", Body(Guid.NewGuid()), ct);
}

internal sealed class UnlinkLabReportCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/lab-reports/{reportId:guid}/links/{linkNo}/unlink";

    private static object Body(Guid patient) => new { requestId = Guid.NewGuid(), patientId = patient, reason = "試験" };

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/lab-reports/{LabResultCaseIds.Of(b, "labReport")}/links/1/unlink", Body(LabResultCaseIds.Of(b, "patient")), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/lab-reports/{Guid.NewGuid()}/links/1/unlink", Body(Guid.NewGuid()), ct);
}

// 検査結果の表示と医師の確認（#534、docs/specs/lab-results-review.md 7節）の分離の事例。別の医療機関の報告・確認・知らせが出ないこと、
// 確認・既読が 404 で何も書かないことは Orders/Issue534PendingListAcceptanceTests.cs の LV19 が確かめる。

internal sealed class PatientLabResultsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/patients/{patientId}/lab-results";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/patients/{LabResultCaseIds.Of(b, "patient")}/lab-results", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/patients/{Guid.NewGuid()}/lab-results", ct);
}

internal sealed class PendingLabReviewsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/lab-reviews/pending";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/lab-reviews/pending?scope=all", ct); // 医療機関を入力に取らない

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class PendingLabReviewCountCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/lab-reviews/pending/count";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/lab-reviews/pending/count", ct); // 医療機関を入力に取らない

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class ReviewLabReportCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/lab-reports/{reportId:guid}/reviews";

    private static object Body(Guid patient) => new { requestId = Guid.NewGuid(), patientId = patient, linkNo = 1, resultIds = new[] { Guid.NewGuid() } };

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/lab-reports/{LabResultCaseIds.Of(b, "labReport")}/reviews", Body(LabResultCaseIds.Of(b, "patient")), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/lab-reports/{Guid.NewGuid()}/reviews", Body(Guid.NewGuid()), ct);
}

internal sealed class AckLabUnlinkNoticeCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/lab-reports/{reportId:guid}/links/{linkNo}/unlink-notices/ack";

    private static object Body(Guid patient) => new { requestId = Guid.NewGuid(), patientId = patient };

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/lab-reports/{LabResultCaseIds.Of(b, "labReport")}/links/1/unlink-notices/ack", Body(LabResultCaseIds.Of(b, "patient")), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/lab-reports/{Guid.NewGuid()}/links/1/unlink-notices/ack", Body(Guid.NewGuid()), ct);
}

internal sealed class AckLabBlockedCorrectionCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/lab-reports/{reportId:guid}/blocked-corrections/{rejectionId:guid}/ack";

    private static object Body(Guid patient) => new { requestId = Guid.NewGuid(), patientId = patient };

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/lab-reports/{LabResultCaseIds.Of(b, "labReport")}/blocked-corrections/{Guid.NewGuid()}/ack", Body(LabResultCaseIds.Of(b, "patient")), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/lab-reports/{Guid.NewGuid()}/blocked-corrections/{Guid.NewGuid()}/ack", Body(Guid.NewGuid()), ct);
}

internal sealed class ListLabResultSourcesCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/admin/lab-result-sources";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/admin/lab-result-sources", ct); // 医療機関を入力に取らない

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class CreateLabResultSourceCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/admin/lab-result-sources";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/admin/lab-result-sources", new { code = "LABQ", name = "架空検査所", format = "zero-fictional-v1", active = true }, ct); // 今の医療機関に作る

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class UpdateLabResultSourceCase : ITenantIsolationCase
{
    public string Method => "PUT";

    public string RoutePattern => "/api/admin/lab-result-sources/{sourceId:guid}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/admin/lab-result-sources/{LabResultCaseIds.Of(b, "labResultSource")}", new { name = "架空検査所", active = false }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/admin/lab-result-sources/{Guid.NewGuid()}", new { name = "架空検査所", active = false }, ct);
}

// 栄養指導の依頼と管理栄養士の一覧のエンドポイント（#537、docs/specs/lab-orders-and-nutrition-requests.md 7.5・7.6節）の分離の事例。分離そのものの確かめ
// （別の医療機関の受付・依頼の ID が存在しない ID と同じ応答、一覧に出ない）は Orders/Issue537NutritionRequestAcceptanceTests.cs の ISO_ の試験が、
// DB の分離は Issue537NutritionDatabaseTests.cs が確かめる。ResourceIds のキー（無ければ新しい ID）：encounter・patient・nutritionRequest・nutritionRequestVersion。

internal static class NutritionCaseIds
{
    public static Guid Of(OtherTenantData b, string key) => b.ResourceIds.TryGetValue(key, out var id) ? id : Guid.NewGuid();

    public static object Save(Guid patient, Guid encounter) =>
        new { patientId = patient, encounterId = encounter, expectedRevision = 1, purpose = "架空の目的", requestedGuidance = "", cautions = "" };

    public static object Settle(Guid patient, Guid encounter) => new { patientId = patient, encounterId = encounter, expectedRevision = 1 };
}

internal sealed class CreateNutritionRequestCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/nutrition-requests";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{NutritionCaseIds.Of(b, "encounter")}/nutrition-requests",
            new { requestId = Guid.NewGuid(), patientId = NutritionCaseIds.Of(b, "patient") }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/nutrition-requests", new { requestId = Guid.NewGuid(), patientId = Guid.NewGuid() }, ct);
}

internal sealed class ListNutritionRequestsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/encounters/{encounterId}/nutrition-requests";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{NutritionCaseIds.Of(b, "encounter")}/nutrition-requests", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{Guid.NewGuid()}/nutrition-requests", ct);
}

internal sealed class SaveNutritionRequestCase : ITenantIsolationCase
{
    public string Method => "PUT";

    public string RoutePattern => "/api/nutrition-requests/{nutritionRequestId}/draft";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/nutrition-requests/{NutritionCaseIds.Of(b, "nutritionRequest")}/draft",
            NutritionCaseIds.Save(NutritionCaseIds.Of(b, "patient"), NutritionCaseIds.Of(b, "encounter")), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/nutrition-requests/{Guid.NewGuid()}/draft", NutritionCaseIds.Save(Guid.NewGuid(), Guid.NewGuid()), ct);
}

internal sealed class FinalizeNutritionRequestCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/nutrition-requests/{nutritionRequestId}/finalize";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/nutrition-requests/{NutritionCaseIds.Of(b, "nutritionRequest")}/finalize",
            new { requestId = Guid.NewGuid(), patientId = NutritionCaseIds.Of(b, "patient"), encounterId = NutritionCaseIds.Of(b, "encounter"), expectedRevision = 1 }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/nutrition-requests/{Guid.NewGuid()}/finalize",
            new { requestId = Guid.NewGuid(), patientId = Guid.NewGuid(), encounterId = Guid.NewGuid(), expectedRevision = 1 }, ct);
}

internal sealed class DiscardNutritionRequestCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/nutrition-requests/{nutritionRequestId}/discard";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/nutrition-requests/{NutritionCaseIds.Of(b, "nutritionRequest")}/discard",
            NutritionCaseIds.Settle(NutritionCaseIds.Of(b, "patient"), NutritionCaseIds.Of(b, "encounter")), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/nutrition-requests/{Guid.NewGuid()}/discard", NutritionCaseIds.Settle(Guid.NewGuid(), Guid.NewGuid()), ct);
}

internal sealed class CancelNutritionRequestCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/nutrition-requests/{nutritionRequestId}/cancel";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/nutrition-requests/{NutritionCaseIds.Of(b, "nutritionRequest")}/cancel",
            Body(NutritionCaseIds.Of(b, "patient"), NutritionCaseIds.Of(b, "encounter"), NutritionCaseIds.Of(b, "nutritionRequestVersion")), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/nutrition-requests/{Guid.NewGuid()}/cancel", Body(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter, Guid version) =>
        new { requestId = Guid.NewGuid(), patientId = patient, encounterId = encounter, expectedVersionId = version, cause = "mixup", reason = "架空の取消の理由" };
}

internal sealed class NutritionWorklistCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/nutrition-worklist";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/nutrition-worklist", ct); // 医療機関を入力に取らない（今の医療機関の予約・依頼だけ）

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class OpenNutritionRequestCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/nutrition-requests/{nutritionRequestId}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/nutrition-requests/{NutritionCaseIds.Of(b, "nutritionRequest")}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/nutrition-requests/{Guid.NewGuid()}", ct);
}

internal sealed class AcceptNutritionRequestCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/nutrition-requests/{nutritionRequestId}/accept";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/nutrition-requests/{NutritionCaseIds.Of(b, "nutritionRequest")}/accept",
            new { requestId = Guid.NewGuid(), patientId = NutritionCaseIds.Of(b, "patient"), expectedVersionId = NutritionCaseIds.Of(b, "nutritionRequestVersion") }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/nutrition-requests/{Guid.NewGuid()}/accept", new { requestId = Guid.NewGuid(), patientId = Guid.NewGuid(), expectedVersionId = Guid.NewGuid() }, ct);
}

// 次回の目安の記録・取り除き・読みと「目安はあるが予約がない」の一覧（#539、docs/specs/next-visit-guide.md 7.1）の分離の事例。分離そのものの確かめ
// （別の医療機関の受付の読み・書きが実在しない受付と同じ 404、一覧・受付一覧に別の医療機関の目安・予約が出ない）は
// Orders/Issue539UnbookedListAcceptanceTests.cs の NV12_REQ703_… と Orders/Issue539PriorGuideAcceptanceTests.cs の NV21_… が、表の行単位の分離が有効なことは TenantCatalogTests が確かめる。
// ResourceIds のキー：encounter（Bの受付）、patient（Bの患者）。

internal sealed class ReadNextVisitGuideCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/encounters/{encounterId}/next-visit-guide";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{b.ResourceIds["encounter"]}/next-visit-guide?patientId={b.ResourceIds["patient"]}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{Guid.NewGuid()}/next-visit-guide?patientId={Guid.NewGuid()}", ct);
}

internal sealed class RecordNextVisitGuideCase : ITenantIsolationCase
{
    public string Method => "PUT";

    public string RoutePattern => "/api/encounters/{encounterId}/next-visit-guide";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/encounters/{b.ResourceIds["encounter"]}/next-visit-guide", Body(b.ResourceIds["patient"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/next-visit-guide", Body(Guid.NewGuid()), ct);

    private static object Body(Guid patient) => new
    {
        requestId = Guid.NewGuid(), patientId = patient, expectedVersionNumber = (int?)null, basis = "weeks", intervalCount = 4,
    };
}

internal sealed class RemoveNextVisitGuideCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/next-visit-guide/remove";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{b.ResourceIds["encounter"]}/next-visit-guide/remove", Body(b.ResourceIds["patient"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/next-visit-guide/remove", Body(Guid.NewGuid()), ct);

    private static object Body(Guid patient) => new
    {
        requestId = Guid.NewGuid(), patientId = patient, expectedVersionNumber = 1, cause = "mixup", reason = "架空の理由：取り違え",
    };
}

internal sealed class UnbookedNextVisitGuidesCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/next-visit-guides/unbooked";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/next-visit-guides/unbooked", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

// 処方箋の発行・出さない・交付・始末・控え・一覧（#541、docs/specs/prescription-slips.md 7・8節）の分離の事例。分離そのものの確かめ
// （別の医療機関の処方・発行・受付の ID が存在しない ID と同じ応答、日をまたぐ一覧と件数に別の医療機関の処方が出ない）は Orders/Issue541Slip*Tests.cs（PS-07・PS-29・PS-33）が、
// DB の分離は Issue541SlipDatabaseTests.cs が確かめる。ResourceIds のキー：encounter（Bの受付）、patient（Bの患者）、prescription（Bの処方）。
// Bの発行の ID は場面に持たないので、発行を名指しする口は Bの処方の ID を渡す（A から見えない ID であることは同じ。中身のある発行での確かめは上の試験）。

internal sealed class IssuePrescriptionSlipCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/prescriptions/{prescriptionId}/slips";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/prescriptions/{b.ResourceIds["prescription"]}/slips", Body(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/prescriptions/{Guid.NewGuid()}/slips", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter) =>
        new { requestId = Guid.NewGuid(), patientId = patient, encounterId = encounter, versionId = Guid.NewGuid(), slipDate = "2026-12-01", previewDigest = new string('0', 64) };
}

internal sealed class WaivePrescriptionSlipCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/prescriptions/{prescriptionId}/slip-waivers";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/prescriptions/{b.ResourceIds["prescription"]}/slip-waivers", Body(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/prescriptions/{Guid.NewGuid()}/slip-waivers", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter) =>
        new { requestId = Guid.NewGuid(), patientId = patient, encounterId = encounter, versionId = Guid.NewGuid(), reason = "pharmacy_inquiry" };
}

internal sealed class HandOverPrescriptionSlipCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/prescription-slips/{slipId}/handover";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/prescription-slips/{b.ResourceIds["prescription"]}/handover", Body(b.ResourceIds["patient"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/prescription-slips/{Guid.NewGuid()}/handover", Body(Guid.NewGuid()), ct);

    private static object Body(Guid patient) => new { requestId = Guid.NewGuid(), patientId = patient };
}

internal sealed class SettlePrescriptionSlipCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/prescription-slips/{slipId}/settlement";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/prescription-slips/{b.ResourceIds["prescription"]}/settlement", Body(b.ResourceIds["patient"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/prescription-slips/{Guid.NewGuid()}/settlement", Body(Guid.NewGuid()), ct);

    private static object Body(Guid patient) => new { requestId = Guid.NewGuid(), patientId = patient, outcome = "pharmacy_notified" };
}

internal sealed class ReadPrescriptionSlipCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/prescription-slips/{slipId}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/prescription-slips/{b.ResourceIds["prescription"]}?patientId={b.ResourceIds["patient"]}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/prescription-slips/{Guid.NewGuid()}?patientId={Guid.NewGuid()}", ct);
}

internal sealed class EncounterPrescriptionSlipsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/encounters/{encounterId}/prescription-slips";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{b.ResourceIds["encounter"]}/prescription-slips?patientId={b.ResourceIds["patient"]}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{Guid.NewGuid()}/prescription-slips?patientId={Guid.NewGuid()}", ct);
}

/// <summary>
/// 患者の処方箋の一覧（8.4。#996）。口ができるまでは「登録されていないエンドポイントの事例」で目録の試験が落ちるので abstract にして目録に載せない。
/// #996 の実装の PR で abstract を sealed に替える（Pending を外すのと同じ扱い）。替え忘れると、目録の試験が「分離の事例がないエンドポイント」で落ちる。
/// 分離そのものの確かめは Orders/Issue996PatientSlipsTests.cs（PS-49）。
/// </summary>
internal sealed class PatientPrescriptionSlipsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/patients/{patientId}/prescription-slips";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/patients/{b.ResourceIds["patient"]}/prescription-slips", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/patients/{Guid.NewGuid()}/prescription-slips", ct);
}

internal sealed class PrescriptionSlipAttentionCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/prescription-slips/attention";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/prescription-slips/attention", ct); // 医療機関を入力に取らない

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class PrescriptionSlipAttentionCountCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/prescription-slips/attention/count";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/prescription-slips/attention/count", ct); // 医療機関を入力に取らない

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}
