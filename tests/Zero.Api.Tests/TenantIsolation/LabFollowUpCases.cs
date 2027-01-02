using System.Net.Http.Json;

namespace Zero.Api.Tests.TenantIsolation;

// 検査結果への対応の指示と記録のエンドポイント（#536、docs/specs/lab-result-followups.md 7節）の分離の事例。ApiIsolationHarnessTests がエンドポイントの一覧と照らす。
// 分離そのものの確かめ（別の医療機関の指示が 7.2〜7.4・件数に出ず、書き込みは 404）は Orders/Issue536FollowUpUnlinkAndPatientAcceptanceTests.cs の
// LF13_another_tenant_cannot_read_or_write_instructions_even_with_the_same_kind_codes が、表の行単位の分離は TenantCatalogTests が確かめる。
// ResourceIds のキー（無ければ新しい ID）：patient・report・followUp・kind。#536 の PR で足した。

internal static class LabFollowUpCaseIds
{
    public static Guid Of(OtherTenantData b, string key) => b.ResourceIds.TryGetValue(key, out var id) ? id : Guid.NewGuid();
}

/// <summary>指示の ID を路に持つ書き込みの口（記録・取り下げ・訂正の印の確かめ・取り込めていない訂正の確かめ・取消の知らせの確かめ）の共通の形。</summary>
internal abstract class LabFollowUpIdCase(string action) : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => $"/api/lab-followups/{{followUpId:guid}}/{action}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/lab-followups/{LabFollowUpCaseIds.Of(b, "followUp")}/{action}", Body(LabFollowUpCaseIds.Of(b, "patient")), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/lab-followups/{Guid.NewGuid()}/{action}", Body(Guid.NewGuid()), ct);

    protected abstract object Body(Guid patient);
}

internal sealed class RecordLabFollowUpActionCase() : LabFollowUpIdCase("actions")
{
    protected override object Body(Guid patient) =>
        new { requestId = Guid.NewGuid(), patientId = patient, entryKind = "attempt", method = "phone", result = "not_reached" };
}

internal sealed class WithdrawLabFollowUpCase() : LabFollowUpIdCase("withdrawal")
{
    protected override object Body(Guid patient) => new { requestId = Guid.NewGuid(), patientId = patient, reason = "架空の理由" };
}

internal sealed class AcknowledgeLabFollowUpCorrectionCase() : LabFollowUpIdCase("correction-acks")
{
    protected override object Body(Guid patient) => new { requestId = Guid.NewGuid(), patientId = patient, correctionId = Guid.NewGuid(), resultIds = Array.Empty<Guid>() };
}

internal sealed class AcknowledgeLabFollowUpBlockedCorrectionCase() : LabFollowUpIdCase("blocked-correction-acks")
{
    protected override object Body(Guid patient) => new { requestId = Guid.NewGuid(), patientId = patient, rejectionId = Guid.NewGuid() };
}

internal sealed class AcknowledgeLabFollowUpUnlinkCase() : LabFollowUpIdCase("unlink-acks")
{
    protected override object Body(Guid patient) => new { requestId = Guid.NewGuid(), patientId = patient };
}

internal sealed class InstructLabFollowUpCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/lab-reports/{reportId:guid}/follow-ups";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/lab-reports/{LabFollowUpCaseIds.Of(b, "report")}/follow-ups",
            Body(LabFollowUpCaseIds.Of(b, "patient"), LabFollowUpCaseIds.Of(b, "kind")), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/lab-reports/{Guid.NewGuid()}/follow-ups", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid kind) =>
        new { requestId = Guid.NewGuid(), patientId = patient, linkNo = 1, reviewId = Guid.NewGuid(), resultIds = Array.Empty<Guid>(), kindId = kind };
}

internal sealed class PatientLabFollowUpsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/patients/{patientId}/lab-followups";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/patients/{LabFollowUpCaseIds.Of(b, "patient")}/lab-followups", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/patients/{Guid.NewGuid()}/lab-followups", ct);
}

internal sealed class LabFollowUpDetailCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/patients/{patientId}/lab-followups/{followUpId:guid}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/patients/{LabFollowUpCaseIds.Of(b, "patient")}/lab-followups/{LabFollowUpCaseIds.Of(b, "followUp")}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/patients/{Guid.NewGuid()}/lab-followups/{Guid.NewGuid()}", ct);
}

/// <summary>医療機関を入力に取らない読みの口（今の医療機関の一覧・件数・種類の一覧）の共通の形。</summary>
internal abstract class LabFollowUpTenantWideReadCase(string route) : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => route;

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync(route, ct); // 医療機関を入力に取らない（今の医療機関の行だけ）

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class LabFollowUpListCase() : LabFollowUpTenantWideReadCase("/api/lab-followups");

internal sealed class LabFollowUpCountCase() : LabFollowUpTenantWideReadCase("/api/lab-followups/count");

internal sealed class LabFollowUpKindsCase() : LabFollowUpTenantWideReadCase("/api/lab-followup-kinds");

internal sealed class AdminLabFollowUpKindsCase() : LabFollowUpTenantWideReadCase("/api/admin/lab-followup-kinds");

internal sealed class CreateLabFollowUpKindCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/admin/lab-followup-kinds";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/admin/lab-followup-kinds", // 医療機関を入力に取らない（今の医療機関に足す）
            new { requestId = Guid.NewGuid(), code = "kakuu_kind", name = "架空の種類", handling = "contact", assigneeRole = "nurse", active = true, displayOrder = 9 }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class UpdateLabFollowUpKindCase : ITenantIsolationCase
{
    public string Method => "PUT";

    public string RoutePattern => "/api/admin/lab-followup-kinds/{kindId:guid}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/admin/lab-followup-kinds/{LabFollowUpCaseIds.Of(b, "kind")}", Body, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PutAsJsonAsync($"/api/admin/lab-followup-kinds/{Guid.NewGuid()}", Body, ct);

    private static object Body => new { requestId = Guid.NewGuid(), name = "架空の種類", active = true, displayOrder = 9, expected = new { name = "架空の種類", active = true, displayOrder = 9 } };
}
