using System.Net.Http.Json;

namespace Zero.Api.Tests.TenantIsolation;

// 予診と測定の項目のエンドポイント（#531、docs/specs/preinterview.md 7節）の分離の事例。ApiIsolationHarnessTests がエンドポイントの一覧と照らす。
// 分離そのものの確かめ（別の医療機関の受付・予診・項目が、存在しないIDと同じ応答）は Records/Issue531PreinterviewTests.cs の PI-15 が実際に要求を送って確かめる。
// ResourceIds のキー：encounter（Bの受付）、patient（Bの患者）、preinterview（Bの予診）、item（Bの測定の項目）。

internal static class PreinterviewCaseBodies
{
    public static object CreateBody(Guid patient) =>
        new { requestId = Guid.NewGuid(), patientId = patient, measuredAt = DateTimeOffset.UtcNow, interview = "試験", measurements = Array.Empty<object>() };

    public static object CorrectBody(Guid patient, Guid encounter) =>
        new { requestId = Guid.NewGuid(), patientId = patient, encounterId = encounter, expectedVersionNumber = 1, reason = "試験", measuredAt = DateTimeOffset.UtcNow, interview = "試験", measurements = Array.Empty<object>() };

    public static object VoidBody(Guid patient, Guid encounter) =>
        new { requestId = Guid.NewGuid(), patientId = patient, encounterId = encounter, expectedVersionNumber = 1, reason = "試験" };

    public static readonly object ItemBody = new { name = "試験", displayOrder = 1, active = true, rangeLow = (decimal?)null, rangeHigh = (decimal?)null, expectedRevision = 1 };
}

internal sealed class ListMeasurementItemsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/measurement-items";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/measurement-items?includeInactive=true", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        null;
}

internal sealed class CreateMeasurementItemCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/admin/measurement-items";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/admin/measurement-items", new { requestId = Guid.NewGuid(), code = "iso_case", name = "試験", unit = "kg", decimalPlaces = 1, displayOrder = 1 }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        null;
}

internal sealed class AddStandardMeasurementItemsCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/admin/measurement-items/standard";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/admin/measurement-items/standard", new { }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        null;
}

internal sealed class UpdateMeasurementItemCase : ITenantIsolationCase
{
    public string Method => "PUT";

    public string RoutePattern => "/api/admin/measurement-items/{itemId}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/admin/measurement-items/{b.ResourceIds["item"]}", PreinterviewCaseBodies.ItemBody, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/admin/measurement-items/{Guid.NewGuid()}", PreinterviewCaseBodies.ItemBody, ct);
}

internal sealed class CreatePreinterviewCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/preinterviews";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{b.ResourceIds["encounter"]}/preinterviews", PreinterviewCaseBodies.CreateBody(b.ResourceIds["patient"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/preinterviews", PreinterviewCaseBodies.CreateBody(Guid.NewGuid()), ct);
}

internal sealed class ListPreinterviewsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/encounters/{encounterId}/preinterviews";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{b.ResourceIds["encounter"]}/preinterviews?patientId={b.ResourceIds["patient"]}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{Guid.NewGuid()}/preinterviews?patientId={Guid.NewGuid()}", ct);
}

internal sealed class CorrectPreinterviewCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/preinterviews/{preinterviewId}/corrections";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/preinterviews/{b.ResourceIds["preinterview"]}/corrections", PreinterviewCaseBodies.CorrectBody(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/preinterviews/{Guid.NewGuid()}/corrections", PreinterviewCaseBodies.CorrectBody(Guid.NewGuid(), Guid.NewGuid()), ct);
}

internal sealed class VoidPreinterviewCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/preinterviews/{preinterviewId}/void";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/preinterviews/{b.ResourceIds["preinterview"]}/void", PreinterviewCaseBodies.VoidBody(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/preinterviews/{Guid.NewGuid()}/void", PreinterviewCaseBodies.VoidBody(Guid.NewGuid(), Guid.NewGuid()), ct);
}

internal sealed class ListPreinterviewVersionsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/preinterviews/{preinterviewId}/versions";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/preinterviews/{b.ResourceIds["preinterview"]}/versions?patientId={b.ResourceIds["patient"]}&encounterId={b.ResourceIds["encounter"]}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/preinterviews/{Guid.NewGuid()}/versions?patientId={Guid.NewGuid()}&encounterId={Guid.NewGuid()}", ct);
}
