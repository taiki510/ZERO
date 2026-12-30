using System.Net.Http.Json;

namespace Zero.Api.Tests.TenantIsolation;

// 記録のエンドポイント（#245、docs/specs/visit-flow.md 7.2節）の分離の事例。ApiIsolationHarnessTests がエンドポイントの一覧と照らす。
// 分離そのものの確かめ（別の医療機関の受付・記録の一覧・作成・保存・確定が、存在しないIDと同じ応答）は、
// Records/Issue245RecordsAcceptanceTests.cs の ISO_ の試験が実際に要求を送って確かめる。
// ResourceIds のキー：encounter（Bの受付）、patient（Bの患者）、record（Bの記録）。

internal sealed class CreateRecordCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/records";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{b.ResourceIds["encounter"]}/records", Body(b.ResourceIds["patient"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/records", Body(Guid.NewGuid()), ct);

    private static object Body(Guid patient) => new { requestId = Guid.NewGuid(), patientId = patient, recordType = "physician_soap" };
}

internal sealed class ListRecordsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/encounters/{encounterId}/records";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{b.ResourceIds["encounter"]}/records", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{Guid.NewGuid()}/records", ct);
}

internal sealed class SaveDraftCase : ITenantIsolationCase
{
    public string Method => "PUT";

    public string RoutePattern => "/api/records/{recordId}/draft";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/records/{b.ResourceIds["record"]}/draft", Body(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/records/{Guid.NewGuid()}/draft", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter) => new
    {
        patientId = patient, encounterId = encounter, versionNumber = 1, attemptNumber = 1, expectedRevision = 1, subjective = "試験", objective = "", assessment = "", plan = "",
        clinicalAt = DateTimeOffset.UtcNow.AddMinutes(-1),
    };
}

internal sealed class FinalizeRecordCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/records/{recordId}/finalize";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/records/{b.ResourceIds["record"]}/finalize", Body(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/records/{Guid.NewGuid()}/finalize", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter) => new { requestId = Guid.NewGuid(), patientId = patient, encounterId = encounter, versionNumber = 1, attemptNumber = 1, expectedRevision = 1 };
}

internal sealed class RecordHistoryCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/record-history/{patientId}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/record-history/{b.ResourceIds["patient"]}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/record-history/{Guid.NewGuid()}", ct);
}

/// <summary>前の受診の読み（#1364）。同じ患者を指す続きの位置（before）の照らしは Issue1364PagingAcceptanceTests の PV15 が確かめる。</summary>
internal sealed class PreviousVisitsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/encounters/{encounterId}/previous-visits";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{b.ResourceIds["encounter"]}/previous-visits", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{Guid.NewGuid()}/previous-visits", ct);
}

// 訂正・取消・破棄・書き直しの候補・版の閲覧（#422、docs/specs/record-corrections.md 7節）。分離そのものの確かめは
// Records/Issue422*Tests の REQ703_ の試験が実際に要求を送って確かめる。版のキー version がなければ新しい ID を使う（記録が見えなければ 404）。

internal sealed class StartCorrectionCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/records/{recordId}/corrections";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/records/{b.ResourceIds["record"]}/corrections", Body(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/records/{Guid.NewGuid()}/corrections", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter) => new { requestId = Guid.NewGuid(), patientId = patient, encounterId = encounter, baseVersionId = Guid.NewGuid() };
}

internal sealed class VoidRecordCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/records/{recordId}/void";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/records/{b.ResourceIds["record"]}/void", Body(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/records/{Guid.NewGuid()}/void", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter) =>
        new { requestId = Guid.NewGuid(), patientId = patient, encounterId = encounter, versionId = Guid.NewGuid(), reason = "架空の理由" };
}

// 追記の作成（#548、docs/specs/record-addenda.md 7.1）。分離そのものの確かめは Records/Issue548AddendumAcceptanceTests の REQ703_ の試験が実際に要求を送って確かめる。
internal sealed class CreateAddendumCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/records/{recordId}/addenda";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/records/{b.ResourceIds["record"]}/addenda", Body(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/records/{Guid.NewGuid()}/addenda", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter) =>
        new { requestId = Guid.NewGuid(), patientId = patient, encounterId = encounter, baseVersionId = Guid.NewGuid() };
}

internal sealed class DiscardDraftCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/records/{recordId}/discard";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/records/{b.ResourceIds["record"]}/discard", Body(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/records/{Guid.NewGuid()}/discard", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter) =>
        new { patientId = patient, encounterId = encounter, versionNumber = 1, attemptNumber = 1, expectedRevision = 1, reason = "架空の理由" };
}

internal sealed class RewriteSourcesCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/records/rewrite-sources";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/records/rewrite-sources?encounterId={b.ResourceIds["encounter"]}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/records/rewrite-sources?encounterId={Guid.NewGuid()}", ct);
}

internal sealed class RecordVersionsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/records/{recordId}/versions";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/records/{b.ResourceIds["record"]}/versions", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/records/{Guid.NewGuid()}/versions", ct);
}

internal sealed class RecordVersionCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/records/{recordId}/versions/{versionId}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/records/{b.ResourceIds["record"]}/versions/{Guid.NewGuid()}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/records/{Guid.NewGuid()}/versions/{Guid.NewGuid()}", ct);
}

// 記録の版の印刷（#550 の D、docs/specs/documents.md 7.4.1）。分離そのものの確かめは Documents/Issue550RecordPrintRoleAuditTests の試験が、実在する版の ID で実際に要求を送って確かめる。
internal sealed class PrintRecordVersionCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/records/{recordId}/versions/{versionId}/prints";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/records/{b.ResourceIds["record"]}/versions/{Guid.NewGuid()}/prints", Body(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/records/{Guid.NewGuid()}/versions/{Guid.NewGuid()}/prints", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter) => new { patientId = patient, encounterId = encounter, purpose = "disclosure_request" };
}
