using System.Net.Http.Json;

namespace Zero.Api.Tests.TenantIsolation;

// 栄養指導の記録のエンドポイント（#538、docs/specs/nutrition-records.md 6節）の分離の事例。ApiIsolationHarnessTests がエンドポイントの一覧と照らす。
// 分離そのものの確かめ（別の医療機関の受付・記録・依頼が、存在しないIDと同じ応答。未読の一覧・結び付けられる依頼の一覧に出ない）は、
// Records/Issue538NutritionRecordAcceptanceTests.cs と Orders/Issue538NutritionRequestLinkTests.cs の試験が、表の行単位の分離は TenantCatalogTests が確かめる。
// ResourceIds のキー（無ければ新しい ID）：encounter・patient・record・nutritionRequest。#538 の PR で足した。

internal static class NutritionRecordCaseIds
{
    public static Guid Of(OtherTenantData b, string key) => b.ResourceIds.TryGetValue(key, out var id) ? id : Guid.NewGuid();

    public static object Body(Guid patient, Guid encounter) =>
        new { requestId = Guid.NewGuid(), patientId = patient, encounterId = encounter, versionNumber = 1, attemptNumber = 1, expectedRevision = 1, expectedVersionId = Guid.NewGuid() };
}

/// <summary>記録の ID を路に持つ書き込みの口（保存・確定・訂正・取消・破棄・既読・取消の確認）の共通の形。</summary>
internal abstract class NutritionRecordIdCase(string method, string action) : ITenantIsolationCase
{
    public string Method => method;

    public string RoutePattern => $"/api/nutrition-records/{{recordId}}/{action}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        SendAsync(clientOfA, NutritionRecordCaseIds.Of(b, "record"),
            NutritionRecordCaseIds.Body(NutritionRecordCaseIds.Of(b, "patient"), NutritionRecordCaseIds.Of(b, "encounter")), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        SendAsync(clientOfA, Guid.NewGuid(), NutritionRecordCaseIds.Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    private Task<HttpResponseMessage> SendAsync(HttpClient client, Guid record, object body, CancellationToken ct) =>
        method == "PUT"
            ? client.PutAsJsonAsync($"/api/nutrition-records/{record}/{action}", body, ct)
            : client.PostAsJsonAsync($"/api/nutrition-records/{record}/{action}", body, ct);
}

internal sealed class SaveNutritionRecordCase() : NutritionRecordIdCase("PUT", "draft");

internal sealed class FinalizeNutritionRecordCase() : NutritionRecordIdCase("POST", "finalize");

internal sealed class CorrectNutritionRecordCase() : NutritionRecordIdCase("POST", "corrections");

internal sealed class VoidNutritionRecordCase() : NutritionRecordIdCase("POST", "void");

internal sealed class DiscardNutritionRecordCase() : NutritionRecordIdCase("POST", "discard");

internal sealed class ReadNutritionRecordCase() : NutritionRecordIdCase("POST", "reads");

internal sealed class AcknowledgeNutritionRecordVoidCase() : NutritionRecordIdCase("POST", "void-acknowledgements");

internal sealed class CreateNutritionRecordCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/nutrition-records";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{NutritionRecordCaseIds.Of(b, "encounter")}/nutrition-records",
            Body(NutritionRecordCaseIds.Of(b, "patient"), NutritionRecordCaseIds.Of(b, "nutritionRequest")), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/nutrition-records", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid request) => new { requestId = Guid.NewGuid(), patientId = patient, nutritionRequestId = request };
}

internal sealed class ListNutritionRecordsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/encounters/{encounterId}/nutrition-records";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{NutritionRecordCaseIds.Of(b, "encounter")}/nutrition-records", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{Guid.NewGuid()}/nutrition-records", ct);
}

internal sealed class UnreadNutritionRecordsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/nutrition-records/unread";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/nutrition-records/unread", ct); // 医療機関を入力に取らない（今の医療機関の、自分が依頼した記録だけ）

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class UnreadNutritionRecordCountCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/nutrition-records/unread/count";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/nutrition-records/unread/count", ct); // 医療機関を入力に取らない（件数だけ。#1126）

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class LinkableNutritionRequestsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/patients/{patientId}/nutrition-requests/linkable";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/patients/{NutritionRecordCaseIds.Of(b, "patient")}/nutrition-requests/linkable", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/patients/{Guid.NewGuid()}/nutrition-requests/linkable", ct);
}

internal sealed class AcknowledgeNutritionRequestCancellationCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/nutrition-requests/{nutritionRequestId}/cancellation-acknowledgements";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/nutrition-requests/{NutritionRecordCaseIds.Of(b, "nutritionRequest")}/cancellation-acknowledgements",
            Body(NutritionRecordCaseIds.Of(b, "patient"), NutritionRecordCaseIds.Of(b, "encounter")), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/nutrition-requests/{Guid.NewGuid()}/cancellation-acknowledgements", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter) => new { requestId = Guid.NewGuid(), patientId = patient, encounterId = encounter };
}
