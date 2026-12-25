using System.Net.Http.Json;

namespace Zero.Api.Tests.TenantIsolation;

// 継続管理（診療支援層。#273、docs/specs/care-followup.md 8節）のエンドポイントの分離の事例。ApiIsolationHarnessTests がエンドポイントの一覧と照らす。
// 分離そのものの確かめ（別の医療機関の作業の読み・割当・連絡・閉じる・取消が存在しないIDと同じ 404、別の医療機関の職員を担当にできないこと、
// 一覧への漏れ、行単位のセキュリティ）は、CareSupport/CareFailureTests.cs の TENANT_ の試験と CareOrderIndependenceTests の (C) が実際に要求を送って確かめる。
// 医療機関は本文・パスから受け取らず、セッションからだけ決まる（e2e 用の口 /api/dev/care-source も同じ。本文に医療機関の欄があれば 400）。
// ResourceIds のキー：careTask（Bの作業）、careEnrollment（Bの台帳の登録）、careAttempt（Bの連絡の試み）。

internal sealed class CareConditionsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/care/conditions";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/care/conditions", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

// 担当の候補（#556、12.11 の4）。医療機関はセッションからだけ決まり、Bの職員が載らないことは
// Issue556CareScreenApiAcceptanceTests の STAFF1 が実際に2つの医療機関を作って確かめる。
internal sealed class CareStaffCandidatesCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/care/staff-candidates";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/care/staff-candidates", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

// 集計（#558）は件数と名前の列だけを返し、IDを受け取らない。別の医療機関の行が数に入らないことは、
// CareSupport/Issue558CareMetricsTests の MT-14 が2つの医療機関を作って確かめる。
internal sealed class CareMetricsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/care/metrics";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/care/metrics", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class CareTaskListCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/care/tasks";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/care/tasks", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class CareTaskDetailCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/care/tasks/{taskId}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/care/tasks/{b.ResourceIds["careTask"]}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/care/tasks/{Guid.NewGuid()}", ct);
}

internal sealed class CareTaskFhirCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/care/tasks/{taskId}/fhir";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/care/tasks/{b.ResourceIds["careTask"]}/fhir", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/care/tasks/{Guid.NewGuid()}/fhir", ct);
}

internal sealed class CareLatestRunCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/care/extraction-runs/latest";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/care/extraction-runs/latest", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class CareExtractionCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/care/extraction-runs";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsync("/api/care/extraction-runs", null, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class CareEnrollmentSearchCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/care/enrollments/search";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/care/enrollments/search", Body, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;

    private static object Body => new { patientKey = new { system = "https://example.invalid/fhir/sid/kakuu-patient-number", value = "P-0002" }, expectedVersion = 1 };
}

internal sealed class CareSourcePatientLookupCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/care/source-patients/lookup";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/care/source-patients/lookup", Body, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;

    private static object Body => new { patientKey = new { system = "https://example.invalid/fhir/sid/kakuu-patient-number", value = "P-0002" }, expectedVersion = 1 };
}

internal sealed class CareEnrollmentCreateCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/care/enrollments";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/care/enrollments", Body, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;

    private static object Body => new { patientKey = new { system = "https://example.invalid/fhir/sid/kakuu-patient-number", value = "P-0002" }, expectedVersion = 1 };
}

internal sealed class CareEnrollmentPrimaryStaffCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/care/enrollments/{enrollmentId}/primary-staff";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/care/enrollments/{b.ResourceIds["careEnrollment"]}/primary-staff", Body, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/care/enrollments/{Guid.NewGuid()}/primary-staff", Body, ct);

    private static object Body => new { patientKey = new { system = "https://example.invalid/fhir/sid/kakuu-patient-number", value = "P-0002" }, expectedVersion = 1 };
}

internal sealed class CareEnrollmentEndCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/care/enrollments/{enrollmentId}/end";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/care/enrollments/{b.ResourceIds["careEnrollment"]}/end", Body, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/care/enrollments/{Guid.NewGuid()}/end", Body, ct);

    private static object Body => new { patientKey = new { system = "https://example.invalid/fhir/sid/kakuu-patient-number", value = "P-0002" }, expectedVersion = 1 };
}

internal sealed class CareTaskAssignmentCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/care/tasks/{taskId}/assignment";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/care/tasks/{b.ResourceIds["careTask"]}/assignment", Body, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/care/tasks/{Guid.NewGuid()}/assignment", Body, ct);

    private static object Body => new { patientKey = new { system = "https://example.invalid/fhir/sid/kakuu-patient-number", value = "P-0002" }, expectedVersion = 1 };
}

internal sealed class CareTaskContactCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/care/tasks/{taskId}/contacts";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/care/tasks/{b.ResourceIds["careTask"]}/contacts", Body, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/care/tasks/{Guid.NewGuid()}/contacts", Body, ct);

    private static object Body => new { patientKey = new { system = "https://example.invalid/fhir/sid/kakuu-patient-number", value = "P-0002" }, expectedVersion = 1 };
}

internal sealed class CareTaskRetractionCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/care/tasks/{taskId}/contacts/{attemptId}/retraction";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/care/tasks/{b.ResourceIds["careTask"]}/contacts/{b.ResourceIds["careAttempt"]}/retraction", Body, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/care/tasks/{Guid.NewGuid()}/contacts/{Guid.NewGuid()}/retraction", Body, ct);

    private static object Body => new { patientKey = new { system = "https://example.invalid/fhir/sid/kakuu-patient-number", value = "P-0002" }, expectedVersion = 1 };
}

internal sealed class CareTaskCloseCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/care/tasks/{taskId}/close";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/care/tasks/{b.ResourceIds["careTask"]}/close", Body, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/care/tasks/{Guid.NewGuid()}/close", Body, ct);

    private static object Body => new { patientKey = new { system = "https://example.invalid/fhir/sid/kakuu-patient-number", value = "P-0002" }, expectedVersion = 1 };
}

internal sealed class CareTaskCancelCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/care/tasks/{taskId}/cancel";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/care/tasks/{b.ResourceIds["careTask"]}/cancel", Body, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/care/tasks/{Guid.NewGuid()}/cancel", Body, ct);

    private static object Body => new { patientKey = new { system = "https://example.invalid/fhir/sid/kakuu-patient-number", value = "P-0002" }, expectedVersion = 1 };
}

internal sealed class CareDevBundlesCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/dev/care-source/bundles";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/dev/care-source/bundles", Body, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;

    private static object Body => new { patientKey = new { system = "https://example.invalid/fhir/sid/kakuu-patient-number", value = "P-0002" }, expectedVersion = 1 };
}

internal sealed class CareDevAvailabilityCase : ITenantIsolationCase
{
    public string Method => "PUT";

    public string RoutePattern => "/api/dev/care-source/availability";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync("/api/dev/care-source/availability", new { available = true }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;

    private static object Body => new { patientKey = new { system = "https://example.invalid/fhir/sid/kakuu-patient-number", value = "P-0002" }, expectedVersion = 1 };
}
