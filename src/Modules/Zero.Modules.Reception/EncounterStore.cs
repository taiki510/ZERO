using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;
using Zero.Modules.Patients;

namespace Zero.Modules.Reception;

/// <summary>
/// 受付の読み書きの中身（docs/specs/visit-flow.md 5.1・6.1節）。状態の遷移の規則はここだけに置く。
/// 公開の口（<see cref="IEncounterProgress"/>・<see cref="IEncounterDirectory"/>・Patients の <see cref="IPatientVisitInfo"/>）を実装し、
/// 受付の API（<see cref="ReceptionEndpoints"/>）もこれを使う。どれも作業の単位のトランザクションの中で動く。
/// 時刻は DB の now()（トランザクションの開始の時刻）から取り、端末やアプリの時計を使わない（visit-flow.md 5節）。
/// </summary>
internal sealed class EncounterStore(
    ReceptionDbContext db, IUnitOfWork unitOfWork, ICurrentUser user, ITenantContext tenant, IAuditRecorder recorder, BackgroundExecution background, ILogger<EncounterStore> logger)
    : IEncounterProgress, IEncounterDirectory, IPatientVisitInfo, IDepartmentDirectory, IAppointmentSchedule
{
    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    private AppointmentStore? _appointments;

    /// <summary>予約の読み書き（同じ DbContext・作業の単位。受付の取消・確定による予約の連動は Reception の中で閉じる。appointments.md 3.1・4.2節）。</summary>
    public AppointmentStore Appointments => _appointments ??= new AppointmentStore(db, this, tenant, recorder);

    public ReceptionDbContext Db => db;

    /// <summary>DB の今の時刻（トランザクションの開始の時刻）と、それを Asia/Tokyo で日付にした診療日。</summary>
    public async Task<(DateTimeOffset Now, DateOnly Today)> ClockAsync(CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var now = (await db.Database.SqlQuery<DateTimeOffset>($"""SELECT now() AS "Value" """).ToListAsync(ct)).Single();
        return (now, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Tokyo).DateTime));
    }

    public StaffId CurrentStaff => user.StaffId ?? throw new InvalidOperationException("職員でない利用者が受付の操作を呼びました。");

    // ---- 受付を作る（7.1） ----

    /// <summary>
    /// 同じ患者・同じ日の受付の作成を1件ずつにするロック（reception.patient_day の行。6.0節）。
    /// 医療機関はいまの医療機関から取り、パラメータで渡す。行単位のセキュリティの WITH CHECK も別の医療機関の行を拒む。
    /// </summary>
    public async Task LockPatientDayAsync(PatientId patient, DateOnly serviceDate, CancellationToken ct)
    {
        var tenantId = tenant.Required.Value;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO reception.patient_day (tenant_id, patient_id, service_date, encounter_count)
            VALUES ({tenantId}, {patient.Value}, {serviceDate}, 1)
            ON CONFLICT (tenant_id, patient_id, service_date) DO UPDATE SET encounter_count = reception.patient_day.encounter_count + 1
            """, ct);
    }

    /// <summary>この職員が同じ requestId で作った受付（二重送信の鍵。5.1節）。</summary>
    public Task<EncounterRow?> ByRequestIdAsync(StaffId staff, Guid requestId, CancellationToken ct) =>
        db.Encounters.AsNoTracking().SingleOrDefaultAsync(e => e.AcceptedBy == staff && e.CreateRequestId == requestId, ct);

    /// <summary>同じ患者・同じ日・同じ診療科の、取り消されていない受付（REQ-103 の4）。最も早いもの。</summary>
    public Task<EncounterRow?> SameDayEncounterAsync(PatientId patient, DateOnly serviceDate, DepartmentId department, CancellationToken ct) =>
        (from e in db.Encounters.AsNoTracking()
         join s in db.States.AsNoTracking() on e.Id equals s.EncounterId
         where e.PatientId == patient && e.ServiceDate == serviceDate && e.DepartmentId == department && s.Status != EncounterStatusCodes.Cancelled
         orderby e.AcceptedAt, e.Id
         select e).FirstOrDefaultAsync(ct);

    /// <summary>受付・最初の遷移（受付済み）・いまの状態の行を書き、監査を積む。</summary>
    public async Task<EncounterRow> InsertAsync(EncounterRow encounter, CancellationToken ct)
    {
        db.Encounters.Add(encounter);
        await db.SaveChangesAsync(ct);
        var first = new StatusChangeRow
        {
            Id = Guid.NewGuid(),
            EncounterId = encounter.Id,
            Sequence = 1,
            FromStatus = null,
            ToStatus = EncounterStatusCodes.Accepted,
            Cause = Causes.Accepted,
            ChangedBy = encounter.AcceptedBy,
        };
        db.StatusChanges.Add(first);
        await db.SaveChangesAsync(ct);
        var tenantId = tenant.Required.Value;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO reception.encounter_state (tenant_id, encounter_id, status, last_sequence, updated_at)
            VALUES ({tenantId}, {encounter.Id.Value}, {EncounterStatusCodes.Accepted}, 1, now())
            """, ct);
        recorder.Record(new AuditEvent(AuditAction.ReceptionEncounterCreated, AuditOutcome.Succeeded)
        {
            Patient = encounter.PatientId,
            Target = new AuditTarget(AuditTargetType.Encounter, AuditTargetId.From(encounter.Id.Value)),
        });
        return encounter;
    }

    // ---- ロックと遷移（4.2・6.1節） ----

    /// <summary>受付のいまの状態の行を FOR UPDATE で読む（見えなければ null）。受付の行と組にして返す。</summary>
    public async Task<(EncounterRow Encounter, StateRow State)?> LockRowsAsync(EncounterId encounter, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var id = encounter.Value;
        var state = await db.States.FromSql($"SELECT * FROM reception.encounter_state WHERE encounter_id = {id} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if (state is null)
        {
            return null;
        }

        var row = await db.Encounters.AsNoTracking().SingleAsync(e => e.Id == encounter, ct);
        return (row, state);
    }

    public async Task<LockedEncounter?> LockAsync(EncounterId encounter, CancellationToken cancellationToken)
    {
        var rows = await LockRowsAsync(encounter, cancellationToken);
        return rows is not { } r
            ? null
            : new LockedEncounter(r.Encounter.Id, r.Encounter.PatientId, EncounterStatusCodes.Parse(r.State.Status), unitOfWork, unitOfWork.TransactionNumber);
    }

    public Task<EncounterTransitionResult> RecordFinalizedAsync(LockedEncounter encounter, Guid recordVersionId, CancellationToken cancellationToken) =>
        ProgressAsync(encounter, recordVersionId, Causes.RecordFinalized, null, cancellationToken);

    public Task<EncounterTransitionResult> PreinterviewRecordedAsync(LockedEncounter encounter, PreinterviewVersionRef preinterviewVersion, CancellationToken cancellationToken) =>
        ProgressAsync(encounter, preinterviewVersion.Value, Causes.PreinterviewRecorded, null, cancellationToken);

    public Task<EncounterTransitionResult> BillingSubmittedAsync(LockedEncounter encounter, Guid submissionId, EncounterTransitionActor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return ProgressAsync(encounter, submissionId, Causes.BillingSubmitted, actor, cancellationToken);
    }

    public Task<EncounterTransitionResult> SettlementConfirmedAsync(LockedEncounter encounter, Guid confirmationId, EncounterTransitionActor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.StaffId is null)
        {
            throw new InvalidOperationException("会計済みの遷移の主体は職員だけです（billing-link-m3.md 14.3）。");
        }

        return ProgressAsync(encounter, confirmationId, Causes.SettlementConfirmed, actor, cancellationToken);
    }

    /// <summary>
    /// 遷移を書かせる主体を、今の範囲と照らして確かめる（ADR-0038 決定4、billing-automation.md 8.2）。職員の要求の中で system と書く道、
    /// 背景の処理が職員として書く道を作らない。食い違いは不具合なので例外にする。
    /// </summary>
    private void EnsureActorMatchesScope(EncounterTransitionActor actor)
    {
        if (actor.StaffId is { } staff)
        {
            if (background.IsActive || user.StaffId != staff)
            {
                throw new InvalidOperationException("遷移の主体の職員が、今の利用者の職員と違います。");
            }

            return;
        }

        if (!background.IsActive || user.IsAuthenticated || user.StaffId is not null)
        {
            throw new InvalidOperationException("背景の処理の範囲の外で、職員のいない遷移を書こうとしました。");
        }
    }

    private async Task<EncounterTransitionResult> ProgressAsync(LockedEncounter encounter, Guid source, string cause, EncounterTransitionActor? actor, CancellationToken ct)
    {
        if (actor is not null)
        {
            EnsureActorMatchesScope(actor);
        }

        ArgumentNullException.ThrowIfNull(encounter);
        if (source == Guid.Empty)
        {
            throw new ArgumentException("遷移の出どころのIDが空です。", nameof(source));
        }

        // 前のトランザクション・別の作業の単位で取った手形は使わせない（ロックが切れている。4.2節）。
        if (!ReferenceEquals(encounter.UnitOfWork, unitOfWork) || !unitOfWork.IsActive || unitOfWork.TransactionNumber != encounter.TransactionNumber)
        {
            throw new EncounterLockNotHeldException();
        }

        // ロックを持っているので、いまの状態は手形を取った後に同じトランザクションで変わった分も含めて読み直す。
        var state = await db.States.AsNoTracking().SingleAsync(s => s.EncounterId == encounter.EncounterId, ct);
        var status = EncounterStatusCodes.Parse(state.Status);
        if (status == EncounterStatus.Cancelled)
        {
            return EncounterTransitionResult.Cancelled;
        }

        var target = cause switch
        {
            Causes.RecordFinalized => EncounterStatus.ExaminationFinished,
            Causes.PreinterviewRecorded => EncounterStatus.PreExamined,
            Causes.SettlementConfirmed => EncounterStatus.Settled,
            _ => EncounterStatus.AwaitingBilling,
        };

        // 会計済みは、記録の確定・送信の操作から見て「既に先にいる」（billing-link-m3.md 14.3。会計済みの後の送信・訂正を止めない）。
        if (status >= target)
        {
            return EncounterTransitionResult.AlreadyAhead;
        }

        if (cause == Causes.BillingSubmitted && status != EncounterStatus.ExaminationFinished)
        {
            throw new EncounterTransitionNotAllowedException("診察終了より前の受付は、送信で会計待ちに進めません。");
        }

        if (cause == Causes.SettlementConfirmed && status is not (EncounterStatus.ExaminationFinished or EncounterStatus.AwaitingBilling))
        {
            throw new EncounterTransitionNotAllowedException("記録の確定より前の受付は、会計済みに進めません。");
        }

        await TransitionAsync(encounter.EncounterId, encounter.PatientId, state, target, cause, null, source, ct, actor);
        if (cause == Causes.RecordFinalized)
        {
            await FulfilAppointmentAsync(encounter.EncounterId, ct);
        }

        return EncounterTransitionResult.Advanced;
    }

    // ---- 予約との連動（appointments.md 6.4・6.5節。ロックの順は 6.6節：受付のいまの状態の行 →（呼ぶ側のモジュールの行）→ 予約のいまの状態の行） ----

    /// <summary>
    /// 記録の確定で受付が「診察終了」に進んだとき（6.5節）：予約から作った受付なら、予約のいまの状態の行をロックし、来院で最後の出来事がこの受付なら
    /// 出来事「受診済み」を足す。既に受診済み（この受付）なら変えない。それ以外は不具合の印として、予約を変えずに確定を通し、監査とログで知らせる（14節の8）。
    /// </summary>
    private async Task FulfilAppointmentAsync(EncounterId encounter, CancellationToken ct)
    {
        var appointmentId = await db.Encounters.AsNoTracking().Where(e => e.Id == encounter).Select(e => e.AppointmentId).SingleAsync(ct);
        if (appointmentId is not { } appointment)
        {
            return;
        }

        var locked = await Appointments.LockAsync(appointment, ct) ?? throw new InvalidOperationException("受付が指す予約が見えません（外部キーの下で起きないはずの食い違い）。");
        var linked = locked.Last.EncounterId == encounter.Value;
        if (linked && locked.State.Status == AppointmentCodes.Arrived)
        {
            await Appointments.AppendAsync(locked, AppointmentCodes.Fulfilled, AppointmentCodes.Causes.Fulfilled, AppointmentStore.Content.Of(locked.Last), null, null, encounter, ct);
        }
        else if (!(linked && locked.State.Status == AppointmentCodes.Fulfilled))
        {
            ReportInconsistency(locked, encounter, "record_finalized");
        }
    }

    /// <summary>
    /// 受付を取り消したとき（6.4節。受付の遷移と同じトランザクション）：予約から作った受付なら、予約のいまの状態の行をロックし、来院で最後の出来事が
    /// この受付なら、出来事「受付の取消」を足して予約済みに戻し、その予約を返す。それ以外の状態は不具合の印として、予約を変えずに取消を通し、
    /// 監査とログで知らせる（14節の8）。予約なしの受付は何もしない（null）。
    /// </summary>
    public async Task<AppointmentId?> ReturnAppointmentOnCancelAsync(EncounterRow encounter, EncounterStatus cancelledFrom, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(encounter);
        if (encounter.AppointmentId is not { } appointment)
        {
            return null;
        }

        var locked = await Appointments.LockAsync(appointment, ct) ?? throw new InvalidOperationException("受付が指す予約が見えません（外部キーの下で起きないはずの食い違い）。");
        // 来院、または記録がすべて取消された「診察終了」の受付の取消での「受診済み」（#422、record-corrections.md 6.6）で、最後の出来事がこの受付なら戻す。
        // 会計連携へ送った「会計待ち」の受付も、レセコンの受付を取り消した後（billing-link-m3.md 12.6。#431）なら同じく戻す。
        // 「診察終了」から手で戻した「診察中」の受付の取消も同じく戻す（#545、reception-list-remaining.md 4.3。受診済みの予約に結び付いた「診察中」は戻した受付だけ）。
        // それより前の受付の「受診済み」は、今までどおり食い違いとして知らせる（14節の8）。
        var returnable = locked.State.Status == AppointmentCodes.Arrived
            || (locked.State.Status == AppointmentCodes.Fulfilled
                && cancelledFrom is EncounterStatus.InExamination or EncounterStatus.ExaminationFinished or EncounterStatus.AwaitingBilling);
        if (returnable && locked.Last.EncounterId == encounter.Id.Value)
        {
            await Appointments.AppendAsync(locked, AppointmentCodes.Booked, AppointmentCodes.Causes.EncounterCancelled, AppointmentStore.Content.Of(locked.Last), null, null, ct);
            return appointment;
        }

        ReportInconsistency(locked, encounter.Id, "encounter_cancelled");
        return null;
    }

    /// <summary>食い違いの監査（患者IDは予約の行から。対象は予約）とログ（予約と受付の ID・予約の状態の符号だけ。8.3節）。</summary>
    private void ReportInconsistency(AppointmentStore.Locked locked, EncounterId encounter, string operation)
    {
        recorder.Record(new AuditEvent(AuditAction.ReceptionAppointmentInconsistencyDetected, AuditOutcome.Succeeded)
        {
            Patient = locked.Appointment.PatientId,
            Target = new AuditTarget(AuditTargetType.Appointment, AuditTargetId.From(locked.Appointment.Id.Value)),
        });
        ReceptionLog.AppointmentInconsistency(logger, operation, locked.Appointment.Id.Value, encounter.Value, locked.State.Status);
    }

    /// <summary>
    /// 遷移の行を足し、いまの状態の行を進める（同じトランザクション。5.1節）。更新の条件に読んだ last_sequence を入れ、
    /// 1行も変わらなければ不具合として例外にする（ロックを取っているので通常は起きない）。監査は取消のときは積まない（呼ぶ側が積む）。
    /// </summary>
    public async Task<StatusChangeRow> TransitionAsync(
        EncounterId encounter, PatientId patient, StateRow state, EncounterStatus to, string cause, string? reason, Guid? source, CancellationToken ct,
        EncounterTransitionActor? actor = null, Guid? requestId = null)
    {
        // 手での戻しだけが二重送信の鍵を持つ（DB の CHECK と同じ。#545、reception-list-remaining.md 6.1）。
        if ((cause == Causes.ManualRevert) != (requestId is not null))
        {
            throw new ArgumentException("手での戻しの遷移だけが二重送信の鍵を持ちます。", nameof(requestId));
        }

        // 主体を渡さない遷移（受付・診察の開始・記録の確定・取消・手での戻し）は今の職員（ADR-0038 決定4 の範囲の外）。
        var changedBy = actor is null ? CurrentStaff : actor.StaffId;
        var change = new StatusChangeRow
        {
            Id = Guid.NewGuid(),
            EncounterId = encounter,
            Sequence = state.LastSequence + 1,
            FromStatus = state.Status,
            ToStatus = EncounterStatusCodes.Code(to),
            Cause = cause,
            Reason = reason,
            SourceId = source,
            ChangedBy = changedBy,
            ChangedByKind = changedBy is null ? "system" : "staff",
            RequestId = requestId,
        };
        db.StatusChanges.Add(change);
        await db.SaveChangesAsync(ct);

        var tenantId = tenant.Required.Value;
        var updated = await db.Database.ExecuteSqlAsync($"""
            UPDATE reception.encounter_state SET status = {change.ToStatus}, last_sequence = {change.Sequence}, updated_at = now()
            WHERE tenant_id = {tenantId} AND encounter_id = {encounter.Value} AND last_sequence = {state.LastSequence}
            """, ct);
        if (updated != 1)
        {
            throw new InvalidOperationException("受付のいまの状態の行を進められませんでした（ロックの下で起きないはずの食い違い）。");
        }

        // 取消と手での戻しは、呼ぶ側が別の符号の監査を積む（手での戻しは reception.status_reverted。8.2）。
        if (cause is not (Causes.Cancelled or Causes.ManualRevert))
        {
            recorder.Record(new AuditEvent(AuditAction.ReceptionStatusChanged, AuditOutcome.Succeeded)
            {
                Patient = patient,
                Target = new AuditTarget(AuditTargetType.EncounterStatusChange, AuditTargetId.From(change.Id)),
            });
        }

        return change;
    }

    // ---- 読み取りの口 ----

    public async Task<DepartmentFacts?> GetAsync(DepartmentId department, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        return await db.Departments.AsNoTracking().Where(d => d.Id == department)
            .Select(d => new DepartmentFacts(d.Id, d.Code, d.Name, d.Active)).SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<DepartmentFacts>> ListAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        return await db.Departments.AsNoTracking().OrderBy(d => d.DisplayOrder).ThenBy(d => d.Code)
            .Select(d => new DepartmentFacts(d.Id, d.Code, d.Name, d.Active)).ToListAsync(cancellationToken);
    }

    public async Task<EncounterSummary?> GetAsync(EncounterId encounter, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var row = await (from e in db.Encounters.AsNoTracking()
                         join s in db.States.AsNoTracking() on e.Id equals s.EncounterId
                         join d in db.Departments.AsNoTracking() on e.DepartmentId equals d.Id
                         where e.Id == encounter
                         select new { e, s.Status, d.Code, d.Name }).SingleOrDefaultAsync(cancellationToken);
        return row is null
            ? null
            : new EncounterSummary(row.e.Id, row.e.PatientId, row.e.ServiceDate, row.e.AcceptedAt, row.e.DepartmentId, row.Code, row.Name,
                row.e.AttendingPhysician, VisitKinds.Parse(row.e.VisitKind), EncounterStatusCodes.Parse(row.Status), row.e.AppointmentId);
    }

    public async Task<IReadOnlyList<EncounterSummary>> GetManyAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(encounters);
        var ids = encounters.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var rows = await (from e in db.Encounters.AsNoTracking()
                          join s in db.States.AsNoTracking() on e.Id equals s.EncounterId
                          join d in db.Departments.AsNoTracking() on e.DepartmentId equals d.Id
                          where ids.Contains(e.Id)
                          select new { e, s.Status, d.Code, d.Name }).ToListAsync(cancellationToken);
        return [.. rows.Select(row => new EncounterSummary(row.e.Id, row.e.PatientId, row.e.ServiceDate, row.e.AcceptedAt, row.e.DepartmentId, row.Code, row.Name,
            row.e.AttendingPhysician, VisitKinds.Parse(row.e.VisitKind), EncounterStatusCodes.Parse(row.Status), row.e.AppointmentId))];
    }

    public async Task<IReadOnlyList<EncounterSummary>> ListOfPatientsOnDateAsync(IReadOnlyCollection<PatientId> patients, DateOnly serviceDate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patients);
        var ids = patients.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var rows = await (from e in db.Encounters.AsNoTracking()
                          join s in db.States.AsNoTracking() on e.Id equals s.EncounterId
                          join d in db.Departments.AsNoTracking() on e.DepartmentId equals d.Id
                          where e.ServiceDate == serviceDate && ids.Contains(e.PatientId) && s.Status != EncounterStatusCodes.Cancelled
                          orderby e.AcceptedAt, e.Id
                          select new { e, s.Status, d.Code, d.Name }).ToListAsync(cancellationToken);
        return [.. rows.Select(row => new EncounterSummary(row.e.Id, row.e.PatientId, row.e.ServiceDate, row.e.AcceptedAt, row.e.DepartmentId, row.Code, row.Name,
            row.e.AttendingPhysician, VisitKinds.Parse(row.e.VisitKind), EncounterStatusCodes.Parse(row.Status), row.e.AppointmentId))];
    }

    public async Task<IReadOnlyList<EncounterSummary>> ListAddableOfPatientAsync(PatientId patient, CancellationToken cancellationToken)
    {
        string[] addable = [EncounterStatusCodes.Accepted, EncounterStatusCodes.PreExamined, EncounterStatusCodes.InExamination];
        await unitOfWork.BeginAsync(cancellationToken);
        var rows = await (from e in db.Encounters.AsNoTracking()
                          join s in db.States.AsNoTracking() on e.Id equals s.EncounterId
                          join d in db.Departments.AsNoTracking() on e.DepartmentId equals d.Id
                          where e.PatientId == patient && addable.Contains(s.Status)
                          orderby e.AcceptedAt, e.Id
                          select new { e, s.Status, d.Code, d.Name }).ToListAsync(cancellationToken);
        return [.. rows.Select(row => new EncounterSummary(row.e.Id, row.e.PatientId, row.e.ServiceDate, row.e.AcceptedAt, row.e.DepartmentId, row.Code, row.Name,
            row.e.AttendingPhysician, VisitKinds.Parse(row.e.VisitKind), EncounterStatusCodes.Parse(row.Status), row.e.AppointmentId))];
    }

    public async Task<IReadOnlyList<EncounterSummary>> ListOfPatientAsync(PatientId patient, DateOnly firstDate, DateOnly lastDate, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var rows = await (from e in db.Encounters.AsNoTracking()
                          join s in db.States.AsNoTracking() on e.Id equals s.EncounterId
                          join d in db.Departments.AsNoTracking() on e.DepartmentId equals d.Id
                          where e.PatientId == patient && e.ServiceDate >= firstDate && e.ServiceDate <= lastDate && s.Status != EncounterStatusCodes.Cancelled
                          orderby e.ServiceDate descending, e.AcceptedAt descending, e.Id
                          select new { e, s.Status, d.Code, d.Name }).ToListAsync(cancellationToken);
        return [.. rows.Select(row => new EncounterSummary(row.e.Id, row.e.PatientId, row.e.ServiceDate, row.e.AcceptedAt, row.e.DepartmentId, row.Code, row.Name,
            row.e.AttendingPhysician, VisitKinds.Parse(row.e.VisitKind), EncounterStatusCodes.Parse(row.Status), row.e.AppointmentId))];
    }

    public async Task<DateOnly?> GetPreviousServiceDateAsync(EncounterId encounter, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var self = await db.Encounters.AsNoTracking().Where(e => e.Id == encounter).Select(e => new { e.PatientId, e.ServiceDate }).SingleOrDefaultAsync(cancellationToken);
        if (self is null)
        {
            return null;
        }

        return (await PreviousServiceDatesAsync([(encounter, self.PatientId, self.ServiceDate)], cancellationToken)).GetValueOrDefault(encounter);
    }

    /// <summary>
    /// 受付の集まりの前回の受診日（<see cref="GetPreviousServiceDateAsync"/> と同じ定義）を1回の照会で決める（受付一覧。lab-orders-and-nutrition-requests.md 6.6）。
    /// 前回のない受付は結果に含めない。
    /// </summary>
    internal async Task<IReadOnlyDictionary<EncounterId, DateOnly>> PreviousServiceDatesAsync(
        IReadOnlyCollection<(EncounterId Encounter, PatientId Patient, DateOnly ServiceDate)> encounters, CancellationToken cancellationToken)
    {
        if (encounters.Count == 0)
        {
            return new Dictionary<EncounterId, DateOnly>();
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var patients = encounters.Select(e => e.Patient).Distinct().ToList();
        var latest = encounters.Max(e => e.ServiceDate);
        // 同じ患者の、取消していない受付の診療日（日付だけ）。受付ごとに「より前の最大」を選ぶ。
        var dates = await (from e in db.Encounters.AsNoTracking()
                           join s in db.States.AsNoTracking() on e.Id equals s.EncounterId
                           where patients.Contains(e.PatientId) && e.ServiceDate < latest && s.Status != EncounterStatusCodes.Cancelled
                           select new { e.PatientId, e.ServiceDate }).Distinct().ToListAsync(cancellationToken);
        var result = new Dictionary<EncounterId, DateOnly>();
        foreach (var (encounter, patient, serviceDate) in encounters)
        {
            var previous = dates.Where(d => d.PatientId == patient && d.ServiceDate < serviceDate).Select(d => (DateOnly?)d.ServiceDate).Max();
            if (previous is DateOnly date)
            {
                result[encounter] = date;
            }
        }

        return result;
    }

    public async Task<IReadOnlyList<EncounterSummary>> ListRecordFinalizedSinceAsync(DateOnly firstDate, DateOnly lastDate, DateTimeOffset since, CancellationToken cancellationToken)
    {
        since = since.ToUniversalTime(); // Npgsql は timestamptz に UTC の値だけを書ける
        await unitOfWork.BeginAsync(cancellationToken);
        var rows = await (from e in db.Encounters.AsNoTracking()
                          join s in db.States.AsNoTracking() on e.Id equals s.EncounterId
                          join d in db.Departments.AsNoTracking() on e.DepartmentId equals d.Id
                          where e.ServiceDate >= firstDate && e.ServiceDate <= lastDate
                                && (s.Status == EncounterStatusCodes.ExaminationFinished || s.Status == EncounterStatusCodes.AwaitingBilling
                                    || s.Status == EncounterStatusCodes.Settled)
                          let finalizedAt = db.StatusChanges.Where(c => c.EncounterId == e.Id && c.Cause == Causes.RecordFinalized
                                                                         && c.ToStatus == EncounterStatusCodes.ExaminationFinished)
                                                            .Max(c => (DateTimeOffset?)c.ChangedAt)
                          where finalizedAt != null && finalizedAt >= since
                          orderby finalizedAt, e.Id
                          select new { e, s.Status, d.Code, d.Name }).ToListAsync(cancellationToken);
        return [.. rows.Select(row => new EncounterSummary(row.e.Id, row.e.PatientId, row.e.ServiceDate, row.e.AcceptedAt, row.e.DepartmentId, row.Code, row.Name,
            row.e.AttendingPhysician, VisitKinds.Parse(row.e.VisitKind), EncounterStatusCodes.Parse(row.Status), row.e.AppointmentId))];
    }

    /// <summary>最終来院日（取り消されていない受付の最も新しい診療日）。取消の受付は数えない（visit-flow.md 4.1節）。</summary>
    public async Task<IReadOnlyDictionary<PatientId, DateOnly?>> GetLastVisitDatesAsync(IReadOnlyCollection<PatientId> patients, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patients);
        var ids = patients.Distinct().ToList();
        var result = ids.ToDictionary(p => p, _ => (DateOnly?)null);
        if (ids.Count == 0)
        {
            return result;
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var rows = await (from e in db.Encounters.AsNoTracking()
                          join s in db.States.AsNoTracking() on e.Id equals s.EncounterId
                          where ids.Contains(e.PatientId) && s.Status != EncounterStatusCodes.Cancelled
                          group e by e.PatientId into g
                          select new { Patient = g.Key, Last = g.Max(x => x.ServiceDate) }).ToListAsync(cancellationToken);
        foreach (var r in rows)
        {
            result[r.Patient] = r.Last;
        }

        return result;
    }

    /// <summary>
    /// その日の、種類「栄養指導」の予約（取り消した予約は除く。開始の時刻の順。lab-orders-and-nutrition-requests.md 4.2・6.8節）。
    /// 予約のいまの状態の行と最後の出来事（日時・種類・結び付いた受付）から読む（予約一覧と同じ読み方。appointments.md 5.2節）。
    /// </summary>
    public async Task<IReadOnlyList<AppointmentSummary>> ListNutritionGuidanceOnDateAsync(DateOnly serviceDate, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var rows = await (from a in db.Appointments.AsNoTracking()
                          join st in db.AppointmentStates.AsNoTracking() on a.Id equals st.AppointmentId
                          join e in db.AppointmentEvents.AsNoTracking() on new { st.AppointmentId, Sequence = st.LastSequence } equals new { e.AppointmentId, e.Sequence }
                          where st.ServiceDate == serviceDate && st.Status != AppointmentCodes.Cancelled && e.Kind == AppointmentCodes.NutritionGuidance
                          select new { a.Id, a.PatientId, e.ServiceDate, e.StartTime, st.Status, e.EncounterId }).ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.StartTime).ThenBy(r => r.Id.Value).Select(r => new AppointmentSummary(r.Id, r.PatientId, r.ServiceDate, r.StartTime,
            AppointmentCodes.ParseStatus(r.Status), r.EncounterId is Guid id ? EncounterId.From(id) : null))];
    }

    /// <summary>
    /// 患者の今日（DB の時刻の Asia/Tokyo の日付）の受付を、取り消したものも含めて受付時刻の順に読む（#1302、patient-today-encounters.md 4節）。
    /// ほかの公開の読み（<see cref="ListOfPatientsOnDateAsync"/> など）は取消を除くので、使い分ける。
    /// </summary>
    internal async Task<(DateOnly Today, IReadOnlyList<EncounterSummary> Encounters)> TodayOfPatientAsync(PatientId patient, CancellationToken cancellationToken)
    {
        var (_, today) = await ClockAsync(cancellationToken);
        var rows = await (from e in db.Encounters.AsNoTracking()
                          join s in db.States.AsNoTracking() on e.Id equals s.EncounterId
                          join d in db.Departments.AsNoTracking() on e.DepartmentId equals d.Id
                          where e.PatientId == patient && e.ServiceDate == today
                          orderby e.AcceptedAt, e.Id
                          select new { e, s.Status, d.Code, d.Name }).ToListAsync(cancellationToken);
        return (today, [.. rows.Select(row => new EncounterSummary(row.e.Id, row.e.PatientId, row.e.ServiceDate, row.e.AcceptedAt, row.e.DepartmentId, row.Code, row.Name,
            row.e.AttendingPhysician, VisitKinds.Parse(row.e.VisitKind), EncounterStatusCodes.Parse(row.Status), row.e.AppointmentId))]);
    }

    /// <summary>今日（DB の時刻の Asia/Tokyo の日付）の、取り消されていない受付があるか（閲覧の記録の「受付あり・なし」）。</summary>
    public async Task<bool> HasVisitTodayAsync(PatientId patient, CancellationToken cancellationToken)
    {
        var (_, today) = await ClockAsync(cancellationToken);
        return await (from e in db.Encounters.AsNoTracking()
                      join s in db.States.AsNoTracking() on e.Id equals s.EncounterId
                      where e.PatientId == patient && e.ServiceDate == today && s.Status != EncounterStatusCodes.Cancelled
                      select e.Id).AnyAsync(cancellationToken);
    }
}
