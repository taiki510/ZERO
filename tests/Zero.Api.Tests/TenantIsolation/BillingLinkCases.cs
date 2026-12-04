using System.Net.Http.Json;

namespace Zero.Api.Tests.TenantIsolation;

// 会計連携のエンドポイント（#246、docs/specs/visit-flow.md 7.3節）の分離の事例。ApiIsolationHarnessTests がエンドポイントの一覧と照らす。
// 分離そのものの確かめ（別の医療機関の患者・受付・送信の ID が、存在しない ID と同じ応答）は、
// BillingLink/Issue246BillingLinkAcceptanceTests.cs の ISO_ の試験が実際に要求を送って確かめる。
// ResourceIds のキー：patient（Bの患者）、encounter（Bの受付）、submission（Bの送信）。

internal sealed class GetReceiptSystemLinkCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/patients/{patientId}/receipt-system-link";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/patients/{b.ResourceIds["patient"]}/receipt-system-link", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/patients/{Guid.NewGuid()}/receipt-system-link", ct);
}

internal sealed class LinkReceiptSystemCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/patients/{patientId}/receipt-system-link";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/patients/{b.ResourceIds["patient"]}/receipt-system-link", Body, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/patients/{Guid.NewGuid()}/receipt-system-link", Body, ct);

    private static object Body => new { externalPatientNumber = "ZQ0001Y", confirmedPatientNumber = "1" };
}

internal sealed class SubmitBillingCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/billing-submissions";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{b.ResourceIds["encounter"]}/billing-submissions", Body(b.ResourceIds["patient"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/billing-submissions", Body(Guid.NewGuid()), ct);

    private static object Body(Guid patient) => new { idempotencyKey = Guid.NewGuid(), patientId = patient };
}

internal sealed class GetBillingLedgerCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/encounters/{encounterId}/billing-submissions";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{b.ResourceIds["encounter"]}/billing-submissions", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{Guid.NewGuid()}/billing-submissions", ct);
}

internal sealed class InquireBillingCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/billing-submissions/{submissionId}/inquiries";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/billing-submissions/{b.ResourceIds["submission"]}/inquiries", Body(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/billing-submissions/{Guid.NewGuid()}/inquiries", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    internal static object Body(Guid patient, Guid encounter) => new { attemptKey = Guid.NewGuid(), patientId = patient, encounterId = encounter };
}

internal sealed class ResendBillingCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/billing-submissions/{submissionId}/resends";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/billing-submissions/{b.ResourceIds["submission"]}/resends", InquireBillingCase.Body(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/billing-submissions/{Guid.NewGuid()}/resends", InquireBillingCase.Body(Guid.NewGuid(), Guid.NewGuid()), ct);
}
