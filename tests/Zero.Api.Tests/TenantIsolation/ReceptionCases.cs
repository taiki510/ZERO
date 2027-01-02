using System.Net.Http.Json;

namespace Zero.Api.Tests.TenantIsolation;

// 受付のエンドポイント（#244、docs/specs/visit-flow.md 7.1節）の分離の事例。ApiIsolationHarnessTests がエンドポイントの一覧と照らす。
// 分離そのものの確かめ（別の医療機関の受付を読む・開始・取消が存在しないIDと同じ応答、別の医療機関の患者・診療科・医師での作成、
// 一覧・選択肢への漏れ）は、Reception/Issue244ReceptionAcceptanceTests.cs の ISO_ の試験が実際に要求を送って確かめる。
// ResourceIds のキー：encounter（Bの受付）、patient（Bの患者）、department（Bの診療科）、physician（Bの医師の職員ID）。

internal sealed class ReceptionOptionsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/reception/options";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/reception/options", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

// 診療科の設定（#1635）。確かめは Reception/Issue1635DepartmentSettingsTests の Another_tenants_department_is_not_found_and_not_listed。
internal sealed class ListAdminDepartmentsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/admin/departments";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/admin/departments", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class CreateDepartmentCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/admin/departments";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/admin/departments", new { requestId = Guid.NewGuid(), name = "分離の確かめの科", displayOrder = 1 }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class UpdateDepartmentCase : ITenantIsolationCase
{
    public string Method => "PUT";

    public string RoutePattern => "/api/admin/departments/{departmentId}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/admin/departments/{b.ResourceIds["department"]}", Body, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/admin/departments/{Guid.NewGuid()}", Body, ct);

    private static object Body => new { name = "分離の確かめの科", displayOrder = 1, active = false, expectedRevision = 1 };
}

internal sealed class CreateEncounterCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/encounters", Body(b.ResourceIds["patient"], b.ResourceIds["department"], b.ResourceIds["physician"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/encounters", Body(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid department, Guid physician) => new
    {
        requestId = Guid.NewGuid(), patientId = patient, departmentId = department, attendingPhysician = physician, visitKind = "first",
        identityLinkAcknowledged = false,
    };
}

internal sealed class ListEncountersCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/encounters";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/encounters", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class EncounterDetailCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/encounters/{encounterId}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{b.ResourceIds["encounter"]}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{Guid.NewGuid()}", ct);
}

/// <summary>患者ごとの今日の受付（#1302）。中身の確かめ（404 が存在しない患者と同じ本文・閲覧の記録が残らない）は Issue1302TodayEncountersAcceptanceTests の TE4。</summary>
internal sealed class PatientTodayEncountersCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/patients/{patientId}/encounters/today";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/patients/{b.ResourceIds["patient"]}/encounters/today", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/patients/{Guid.NewGuid()}/encounters/today", ct);
}

internal sealed class StartExaminationCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/start-examination";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{b.ResourceIds["encounter"]}/start-examination", new { patientId = b.ResourceIds["patient"] }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/start-examination", new { patientId = Guid.NewGuid() }, ct);
}

internal sealed class CancelEncounterCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/cancel";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{b.ResourceIds["encounter"]}/cancel", new { patientId = b.ResourceIds["patient"], reason = "試験" }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/cancel", new { patientId = Guid.NewGuid(), reason = "試験" }, ct);
}

// 受付一覧の残り（#545、docs/specs/reception-list-remaining.md 7.2〜7.5）。別の医療機関の受付は、存在しない受付と同じ 404。
// 実際に何も書かれないこと・名前が混ざらないことは Reception/Issue545RevertAcceptanceTests.cs の RL06 と Issue545LabelsRefreshHistoryTests.cs の RL29 が確かめる。
internal sealed class RevertEncounterStatusCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/status-reverts";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{b.ResourceIds["encounter"]}/status-reverts", Body(b.ResourceIds["patient"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/status-reverts", Body(Guid.NewGuid()), ct);

    private static object Body(Guid patient) => new
    {
        requestId = Guid.NewGuid(), patientId = patient, fromStatus = "in_examination", toStatus = "accepted", expectedSequence = 2, reason = "試験",
    };
}

internal sealed class EncounterStatusHistoryCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/encounters/{encounterId}/status-history";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{b.ResourceIds["encounter"]}/status-history", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{Guid.NewGuid()}/status-history", ct);
}

internal sealed class RefreshEncountersCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/encounters/refresh";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/encounters/refresh", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class ReceptionStatusLabelsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/reception/status-labels";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/reception/status-labels", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

// 受付の保険の選択と資格確認（#530、docs/specs/reception-insurance.md 6.1・6.2節）。別の医療機関の受付は、存在しない受付と同じ 404。
// 実際に何も書かれないことは Reception/Insurance/Issue530SelectionTests.cs の REQ703 の試験と、順番を変える試験（種 530003）が確かめる。
internal sealed class SelectEncounterInsuranceCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/insurance-selections";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{b.ResourceIds["encounter"]}/insurance-selections", Body(b.ResourceIds["patient"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/insurance-selections", Body(Guid.NewGuid()), ct);

    private static object Body(Guid patient) =>
        new { patientId = patient, requestId = Guid.NewGuid(), expectedSelectionId = (Guid?)null, medical = (Guid?)null, publicExpenses = Array.Empty<Guid>() };
}

internal sealed class RecordEligibilityCheckCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/eligibility-checks";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{b.ResourceIds["encounter"]}/eligibility-checks", Body(b.ResourceIds["patient"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/eligibility-checks", Body(Guid.NewGuid()), ct);

    private static object Body(Guid patient) =>
        new { patientId = patient, requestId = Guid.NewGuid(), outcome = "not_verified", method = (string?)null, insuranceId = (Guid?)null, targetKind = "medical" };
}
