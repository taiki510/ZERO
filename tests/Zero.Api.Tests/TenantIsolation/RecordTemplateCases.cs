using System.Net.Http.Json;

namespace Zero.Api.Tests.TenantIsolation;

// 記録のひな形のエンドポイント（#547、docs/specs/record-templates.md 7節）の分離の事例。ApiIsolationHarnessTests がエンドポイントの一覧と照らす。
// 分離そのものの確かめ（別の医療機関のひな形が一覧に出ず、存在しない ID と同じ応答）は Records/Issue547RecordTemplateTests.cs の RT-03 が実際に要求を送って確かめる。
// ResourceIds のキー：recordTemplate（Bのひな形）。

internal static class RecordTemplateCaseBodies
{
    private static readonly object[] Items = [new { section = "subjective", kind = "text", body = "試験" }];

    public static object Create() => new { requestId = Guid.NewGuid(), target = "physician_soap", name = "試験", displayOrder = 1, active = true, items = Items };

    public static object Update() => new { name = "試験", displayOrder = 1, active = true, expectedRevision = 1, items = Items };
}

internal sealed class ListRecordTemplatesCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/record-templates";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/record-templates?target=physician_soap", ct); // 医療機関を入力に取らない

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class GetRecordTemplateCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/record-templates/{templateId}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/record-templates/{b.ResourceIds["recordTemplate"]}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/record-templates/{Guid.NewGuid()}", ct);
}

internal sealed class CreateRecordTemplateCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/record-templates";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/record-templates", RecordTemplateCaseBodies.Create(), ct); // 医療機関を入力に取らない（今の医療機関に作る）

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class UpdateRecordTemplateCase : ITenantIsolationCase
{
    public string Method => "PUT";

    public string RoutePattern => "/api/record-templates/{templateId}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/record-templates/{b.ResourceIds["recordTemplate"]}", RecordTemplateCaseBodies.Update(), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/record-templates/{Guid.NewGuid()}", RecordTemplateCaseBodies.Update(), ct);
}

internal sealed class ListAdminRecordTemplatesCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/admin/record-templates";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/admin/record-templates", ct); // 医療機関を入力に取らない

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class GetAdminRecordTemplateCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/admin/record-templates/{templateId}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/admin/record-templates/{b.ResourceIds["recordTemplate"]}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/admin/record-templates/{Guid.NewGuid()}", ct);
}

internal sealed class CreateAdminRecordTemplateCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/admin/record-templates";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/admin/record-templates", RecordTemplateCaseBodies.Create(), ct); // 医療機関を入力に取らない

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class UpdateAdminRecordTemplateCase : ITenantIsolationCase
{
    public string Method => "PUT";

    public string RoutePattern => "/api/admin/record-templates/{templateId}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/admin/record-templates/{b.ResourceIds["recordTemplate"]}", RecordTemplateCaseBodies.Update(), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/admin/record-templates/{Guid.NewGuid()}", RecordTemplateCaseBodies.Update(), ct);
}
