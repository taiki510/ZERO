using System.Net.Http.Json;

namespace Zero.Api.Tests.TenantIsolation;

// 予約のエンドポイント（#345、docs/specs/appointments.md 7.1節）の分離の事例。ApiIsolationHarnessTests がエンドポイントの一覧と照らす。
// 分離そのものの確かめ（別の医療機関の予約を読む・変える・来院せず・戻し・取消が存在しないIDと同じ応答、別の医療機関の患者・診療科・医師での作成、
// 一覧・患者ごとの予約への漏れ）は、Reception/Issue345AppointmentAcceptanceTests.cs の ISO_ の試験と、順番を変える試験（種 345003）が要求を送って確かめる。
// ResourceIds のキー：appointment（Bの予約）、patient（Bの患者）、department（Bの診療科）、physician（Bの医師の職員ID）。

internal sealed class ListAppointmentsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/appointments";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/appointments?physician={b.ResourceIds["physician"]}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class PatientAppointmentsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/patients/{patientId}/appointments";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/patients/{b.ResourceIds["patient"]}/appointments", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/patients/{Guid.NewGuid()}/appointments", ct);
}

internal sealed class AppointmentDetailCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/appointments/{appointmentId}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/appointments/{b.ResourceIds["appointment"]}?patientId={b.ResourceIds["patient"]}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/appointments/{Guid.NewGuid()}?patientId={Guid.NewGuid()}", ct);
}

internal sealed class CreateAppointmentCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/appointments";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/appointments", Body(b.ResourceIds["patient"], b.ResourceIds["department"], b.ResourceIds["physician"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/appointments", Body(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid department, Guid physician) => new
    {
        requestId = Guid.NewGuid(), patientId = patient, serviceDate = "2099-01-05", startTime = "10:00", durationMinutes = 15, departmentId = department,
        attendingPhysician = physician, kind = "consultation", memo = (string?)null, sameDayAcknowledged = false, identityLinkAcknowledged = false,
    };
}

/// <summary>予約の書き込みの口（変更・来院せず・戻し・取消）の共通の形。</summary>
internal abstract class AppointmentWriteCase(string action, object extra) : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => $"/api/appointments/{{appointmentId}}/{action}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/appointments/{b.ResourceIds["appointment"]}/{action}", Body(b.ResourceIds["patient"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/appointments/{Guid.NewGuid()}/{action}", Body(Guid.NewGuid()), ct);

    private Dictionary<string, object?> Body(Guid patient)
    {
        var body = new Dictionary<string, object?> { ["patientId"] = patient, ["expectedSequence"] = 1 };
        foreach (var property in extra.GetType().GetProperties()) body[property.Name] = property.GetValue(extra);
        return body;
    }
}

internal sealed class ChangeAppointmentCase() : AppointmentWriteCase("change", new { memo = "試験" });

internal sealed class NoShowAppointmentCase() : AppointmentWriteCase("no-show", new { });

internal sealed class RevertNoShowAppointmentCase() : AppointmentWriteCase("revert-no-show", new { });

internal sealed class CancelAppointmentCase() : AppointmentWriteCase("cancel", new { cancelReasonKind = "patient_request" });
