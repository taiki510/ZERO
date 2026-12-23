namespace Zero.Api.Tests.TenantIsolation;

// O欄への引用の候補の口（#535、docs/specs/record-quotations.md 7.1）の分離の事例。ApiIsolationHarnessTests がエンドポイントの一覧と照らす。
// 保存・確定・訂正・一覧の口は、もとの記録の口の事例がそのまま覆う。引用の表の行単位の分離は TenantCatalogTests と
// Records/Issue535QuotationDatabaseTests.cs、候補・保存の別の医療機関の値は Records/Issue535QuotationCandidateTests.cs・Issue535QuotationDraftTests.cs が確かめる。
internal sealed class QuotationCandidatesCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/records/{recordId}/quotation-candidates";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        SendAsync(clientOfA, b.ResourceIds.TryGetValue("record", out var record) ? record : Guid.NewGuid(),
            b.ResourceIds.TryGetValue("patient", out var patient) ? patient : Guid.NewGuid(), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => SendAsync(clientOfA, Guid.NewGuid(), Guid.NewGuid(), ct);

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, Guid record, Guid patient, CancellationToken ct) =>
        client.GetAsync($"/api/records/{record}/quotation-candidates?patientId={patient}", ct);
}
