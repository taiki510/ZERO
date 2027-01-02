using System.Net.Http.Json;

namespace Zero.Api.Tests.TenantIsolation;

// 患者のエンドポイント（#87、docs/specs/patients.md 5節・9.4節）の分離の事例。ApiIsolationHarnessTests がエンドポイントの一覧と照らす。
// 分離そのものの確かめ（別の医療機関の患者を開く・検索・訂正・確かめ終わり・印を付ける・外す・一覧が、存在しないIDと同じ応答になり、
// 目印が本文に出ない）は、Patients/Issue87PatientsSecurityTests.cs の Issue87PatientsIsolationTests が実際に要求を送って確かめる。
// ResourceIds のキー：patient（Bの患者）、other（Bの別の患者）、version（Bの患者の今の版）、link（Bの患者どうしの印）。

internal sealed class RegisterPatientCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/patients";

    // 登録は医療機関を入力に取らない。Bの患者を候補に入れても、記録に残らない（Issue87PatientsIsolationTests）。
    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/patients", new
        {
            requestId = Guid.NewGuid(), name = "架空　花子", nameKana = "カクウ　ハナコ", birthDate = "1990-01-01", sex = "female",
            duplicateDecision = new { kind = "register_as_distinct", candidatePatientIds = new[] { b.ResourceIds["patient"] } },
        }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class SearchPatientsCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/patients/search";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/patients/search", new { nameKanaPrefix = b.Marker }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class PatientDetailCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/patients/{patientId}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/patients/{b.ResourceIds["patient"]}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/patients/{Guid.NewGuid()}", ct);
}

internal sealed class CorrectPatientCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/patients/{patientId}/demographics-versions";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/patients/{b.ResourceIds["patient"]}/demographics-versions", Body(b.ResourceIds["version"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/patients/{Guid.NewGuid()}/demographics-versions", Body(Guid.NewGuid()), ct);

    private static object Body(Guid version) => new
    {
        expectedVersionId = version, name = "架空　花子", nameKana = "カクウ　ハナコ", birthDate = "1990-01-01", sex = "female", reason = "試験",
    };
}

internal sealed class AcknowledgeCorrectionCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/patients/{patientId}/demographics-versions/{versionId}/review-acknowledgement";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/patients/{b.ResourceIds["patient"]}/demographics-versions/{b.ResourceIds["version"]}/review-acknowledgement", new { }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/patients/{Guid.NewGuid()}/demographics-versions/{Guid.NewGuid()}/review-acknowledgement", new { }, ct);
}

internal sealed class CorrectionReviewsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/patients/correction-reviews";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/patients/correction-reviews", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

/// <summary>新しい患者を登録できるか（患者番号の門。#1643）。いまの医療機関の答えだけで、患者の情報を返さない。</summary>
internal sealed class RegistrationStatusCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/patients/registration-status";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/patients/registration-status", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class CorrectionReviewCountCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/patients/correction-reviews/count";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/patients/correction-reviews/count", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class AddIdentityLinkCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/patients/{patientId}/identity-links";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/patients/{b.ResourceIds["patient"]}/identity-links", new { otherPatientId = b.ResourceIds["other"], reason = "試験" }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/patients/{Guid.NewGuid()}/identity-links", new { otherPatientId = Guid.NewGuid(), reason = "試験" }, ct);
}

internal sealed class RemoveIdentityLinkCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/patients/{patientId}/identity-links/{linkId}/removal";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/patients/{b.ResourceIds["patient"]}/identity-links/{b.ResourceIds["link"]}/removal", new { reason = "試験" }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/patients/{Guid.NewGuid()}/identity-links/{Guid.NewGuid()}/removal", new { reason = "試験" }, ct);
}

internal sealed class ActiveIdentityLinksCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/patients/identity-links";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/patients/identity-links?offset=0&limit=100", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}
