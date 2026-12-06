using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;
using Zero.Modules.Patients;

namespace Zero.Modules.Reception;

/// <summary>
/// 予約の読み書きの中身（docs/specs/appointments.md 5.2・6.1・6.6節）。予約の行・出来事・いまの状態の行は、ここの SQL だけで書く
/// （EF の変更の追跡を使わない。一意制約の違反でやり直すときに、追跡に残った行を書き直さないため）。
/// 出来事を足すときは、同じトランザクションで「出来事の行を足す → いまの状態の行を last_sequence + 1 に変える」。
/// 時刻は DB の now()（トランザクションの開始の時刻）から取る（EncounterStore.ClockAsync）。
/// </summary>
internal sealed class AppointmentStore(ReceptionDbContext db, EncounterStore encounters, ITenantContext tenant, IAuditRecorder recorder)
{
    public ReceptionDbContext Db => db;

    public StaffId CurrentStaff => encounters.CurrentStaff;

    public Task<(DateTimeOffset Now, DateOnly Today)> ClockAsync(CancellationToken ct) => encounters.ClockAsync(ct);

    /// <summary>出来事の中身（5.2節の日時・長さ・診療科・担当医・種類・メモ）。状態だけの出来事は前の行から写す。</summary>
    public sealed record Content(DateOnly ServiceDate, TimeOnly StartTime, int DurationMinutes, DepartmentId Department, StaffId? Physician, string Kind, string? Memo)
    {
        public static Content Of(AppointmentEventRow row) =>
            new(row.ServiceDate, row.StartTime, row.DurationMinutes, row.DepartmentId, row.AttendingPhysician, row.Kind, row.Memo);
    }

    /// <summary>ロックした予約（いまの状態の行を FOR UPDATE で取った後に読んだもの）。</summary>
    public sealed record Locked(AppointmentRow Appointment, AppointmentStateRow State, AppointmentEventRow Last);

    // ---- 作成 ----

    /// <summary>この職員が同じ requestId で作った予約と、その1件目の出来事（二重送信の鍵。5.2節、7.1節の v0.5）。</summary>
    public async Task<(AppointmentRow Appointment, AppointmentEventRow First, AppointmentStateRow State)?> ByRequestIdAsync(StaffId staff, Guid requestId, CancellationToken ct)
    {
        var row = await (from a in db.Appointments.AsNoTracking()
                         join e in db.AppointmentEvents.AsNoTracking() on a.Id equals e.AppointmentId
                         join s in db.AppointmentStates.AsNoTracking() on a.Id equals s.AppointmentId
                         where a.CreatedBy == staff && a.CreateRequestId == requestId && e.Sequence == 1
                         select new { a, e, s }).SingleOrDefaultAsync(ct);
        return row is null ? null : (row.a, row.e, row.s);
    }

    /// <summary>
    /// 同じ患者・同じ日の、取り消し・来院せずでない予約（REQ-101 の5）。自分自身（変更のとき）は除く。ロックせずに読む（6.6節）。
    /// nutritionOnly のときは栄養指導の予約だけを読む（appointment.manage を持たない職員に、ほかの種類の予約を知らせない。7.1節。#385）。
    /// </summary>
    public async Task<IReadOnlyList<(AppointmentId Id, TimeOnly StartTime, string Kind)>> SameDayAsync(
        PatientId patient, DateOnly date, AppointmentId? except, bool nutritionOnly, CancellationToken ct)
    {
        var query = from a in db.Appointments.AsNoTracking()
                    join s in db.AppointmentStates.AsNoTracking() on a.Id equals s.AppointmentId
                    join e in db.AppointmentEvents.AsNoTracking() on new { s.AppointmentId, Sequence = s.LastSequence } equals new { e.AppointmentId, e.Sequence }
                    where a.PatientId == patient && s.ServiceDate == date && s.Status != AppointmentCodes.Cancelled && s.Status != AppointmentCodes.NoShow
                    select new { a.Id, e.StartTime, e.Kind };
        if (nutritionOnly)
        {
            query = query.Where(r => r.Kind == AppointmentCodes.NutritionGuidance);
        }

        var rows = await query.OrderBy(r => r.StartTime).ThenBy(r => r.Id).ToListAsync(ct);
        return rows.Where(r => except is null || r.Id != except.Value).Select(r => (r.Id, r.StartTime, r.Kind)).ToList();
    }

    /// <summary>予約・1件目の出来事（created・booked）・いまの状態の行を書き、監査を積む。create_request_id の一意制約の違反は呼ぶ側がやり直す。</summary>
    public async Task<AppointmentId> InsertAsync(PatientId patient, bool identityLinkAcknowledged, Guid requestId, Content content, CancellationToken ct)
    {
        var id = AppointmentId.New();
        var tenantId = tenant.Required.Value;
        var staff = CurrentStaff.Value;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO reception.appointment (id, tenant_id, patient_id, created_by, identity_link_acknowledged, create_request_id)
            VALUES ({id.Value}, {tenantId}, {patient.Value}, {staff}, {identityLinkAcknowledged}, {requestId})
            """, ct);
        await InsertEventAsync(id, 1, null, AppointmentCodes.Booked, AppointmentCodes.Causes.Created, content, null, null, null, ct);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO reception.appointment_state (tenant_id, appointment_id, status, service_date, last_sequence, updated_at)
            VALUES ({tenantId}, {id.Value}, {AppointmentCodes.Booked}, {content.ServiceDate}, 1, now())
            """, ct);
        recorder.Record(new AuditEvent(AuditAction.ReceptionAppointmentCreated, AuditOutcome.Succeeded)
        {
            Patient = patient,
            Target = new AuditTarget(AuditTargetType.Appointment, AuditTargetId.From(id.Value)),
        });
        return id;
    }

    // ---- ロックと出来事 ----

    /// <summary>予約のいまの状態の行を FOR UPDATE で読み（見えなければ null）、予約の行と最後の出来事と組にして返す（6.6節：予約だけの操作はこの行だけを取る）。</summary>
    public async Task<Locked?> LockAsync(AppointmentId appointment, CancellationToken ct)
    {
        var id = appointment.Value;
        var state = await db.AppointmentStates.FromSql($"SELECT * FROM reception.appointment_state WHERE appointment_id = {id} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if (state is null)
        {
            return null;
        }

        var row = await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == appointment, ct);
        var last = await db.AppointmentEvents.AsNoTracking().SingleAsync(e => e.AppointmentId == appointment && e.Sequence == state.LastSequence, ct);
        return new Locked(row, state, last);
    }

    /// <summary>
    /// 出来事を足し、いまの状態の行を進める（同じトランザクション。5.2節）。更新の条件に読んだ last_sequence を入れ、1行も変わらなければ
    /// 不具合として例外にする（ロックを取っているので通常は起きない）。監査も積む（変更は appointment_changed、ほかは appointment_status_changed）。
    /// </summary>
    public Task<int> AppendAsync(Locked locked, string to, string cause, Content content, string? cancelReasonKind, string? reason, CancellationToken ct) =>
        AppendAsync(locked, to, cause, content, cancelReasonKind, reason, null, ct);

    /// <summary>
    /// 受付を指す出来事（来院・受診済み。5.2節の CHECK で、この2つだけが受付を持つ）も足せる形。<paramref name="encounter"/> は、その予約から作った受付
    /// （DB の外部キー (tenant_id, encounter_id, appointment_id) → 受付でも守る）。
    /// </summary>
    public async Task<int> AppendAsync(
        Locked locked, string to, string cause, Content content, string? cancelReasonKind, string? reason, EncounterId? encounter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(locked);
        var sequence = locked.State.LastSequence + 1;
        var eventId = await InsertEventAsync(locked.Appointment.Id, sequence, locked.State.Status, to, cause, content, encounter, cancelReasonKind, reason, ct);
        var tenantId = tenant.Required.Value;
        var updated = await db.Database.ExecuteSqlAsync($"""
            UPDATE reception.appointment_state SET status = {to}, service_date = {content.ServiceDate}, last_sequence = {sequence}, updated_at = now()
            WHERE tenant_id = {tenantId} AND appointment_id = {locked.Appointment.Id.Value} AND last_sequence = {locked.State.LastSequence}
            """, ct);
        if (updated != 1)
        {
            throw new InvalidOperationException("予約のいまの状態の行を進められませんでした（ロックの下で起きないはずの食い違い）。");
        }

        var action = cause == AppointmentCodes.Causes.Changed ? AuditAction.ReceptionAppointmentChanged : AuditAction.ReceptionAppointmentStatusChanged;
        recorder.Record(new AuditEvent(action, AuditOutcome.Succeeded)
        {
            Patient = locked.Appointment.PatientId,
            Target = new AuditTarget(AuditTargetType.AppointmentEvent, AuditTargetId.From(eventId)),
        });
        return sequence;
    }

    /// <summary>
    /// この受付の取消で予約を予約済みに戻した出来事（encounter_cancelled）の予約。出来事 encounter_cancelled は受付を持たない（5.2節の CHECK）ので、
    /// すぐ前の出来事（来院）がこの受付を指すものを探す。受付の取消の送り直しの応答に使う（6.4節：予約のいまの状態からでなく、出来事から引く）。
    /// </summary>
    public async Task<AppointmentId?> RestoredByCancellingAsync(EncounterId encounter, AppointmentId appointment, CancellationToken ct)
    {
        var found = await (from e in db.AppointmentEvents.AsNoTracking()
                           join p in db.AppointmentEvents.AsNoTracking() on new { e.AppointmentId, Sequence = e.Sequence - 1 } equals new { p.AppointmentId, p.Sequence }
                           where e.AppointmentId == appointment && e.Cause == AppointmentCodes.Causes.EncounterCancelled && p.EncounterId == encounter.Value
                           select e.AppointmentId).AnyAsync(ct);
        return found ? appointment : null;
    }

    private async Task<Guid> InsertEventAsync(
        AppointmentId appointment, int sequence, string? from, string to, string cause, Content content, EncounterId? encounter, string? cancelReasonKind,
        string? reason, CancellationToken ct)
    {
        Guid? encounterId = encounter?.Value;
        var id = Guid.NewGuid();
        var tenantId = tenant.Required.Value;
        int? previous = sequence == 1 ? null : sequence - 1;
        Guid? physician = content.Physician?.Value;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO reception.appointment_event
              (id, tenant_id, appointment_id, sequence, previous_sequence, from_status, to_status, cause, service_date, start_time, duration_minutes,
               department_id, attending_physician, kind, memo, encounter_id, cancel_reason_kind, reason, changed_by)
            VALUES ({id}, {tenantId}, {appointment.Value}, {sequence}, {previous}, {from}, {to}, {cause}, {content.ServiceDate}, {content.StartTime},
                    {content.DurationMinutes}, {content.Department.Value}, {physician}, {content.Kind}, {content.Memo}, {encounterId}, {cancelReasonKind}, {reason},
                    {CurrentStaff.Value})
            """, ct);
        return id;
    }
}
