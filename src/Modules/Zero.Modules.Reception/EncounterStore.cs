using Microsoft.EntityFrameworkCore;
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
internal sealed class EncounterStore(ReceptionDbContext db, IUnitOfWork unitOfWork, ICurrentUser user, ITenantContext tenant, IAuditRecorder recorder)
    : IEncounterProgress, IEncounterDirectory, IPatientVisitInfo
{
    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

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
        ProgressAsync(encounter, recordVersionId, Causes.RecordFinalized, cancellationToken);

    public Task<EncounterTransitionResult> BillingSubmittedAsync(LockedEncounter encounter, Guid submissionId, CancellationToken cancellationToken) =>
        ProgressAsync(encounter, submissionId, Causes.BillingSubmitted, cancellationToken);

    private async Task<EncounterTransitionResult> ProgressAsync(LockedEncounter encounter, Guid source, string cause, CancellationToken ct)
    {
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

        var target = cause == Causes.RecordFinalized ? EncounterStatus.ExaminationFinished : EncounterStatus.AwaitingBilling;
        if (status >= target)
        {
            return EncounterTransitionResult.AlreadyAhead;
        }

        if (cause == Causes.BillingSubmitted && status != EncounterStatus.ExaminationFinished)
        {
            throw new EncounterTransitionNotAllowedException("診察終了より前の受付は、送信で会計待ちに進めません。");
        }

        await TransitionAsync(encounter.EncounterId, encounter.PatientId, state, target, cause, null, source, ct);
        return EncounterTransitionResult.Advanced;
    }

    /// <summary>
    /// 遷移の行を足し、いまの状態の行を進める（同じトランザクション。5.1節）。更新の条件に読んだ last_sequence を入れ、
    /// 1行も変わらなければ不具合として例外にする（ロックを取っているので通常は起きない）。監査は取消のときは積まない（呼ぶ側が積む）。
    /// </summary>
    public async Task<StatusChangeRow> TransitionAsync(
        EncounterId encounter, PatientId patient, StateRow state, EncounterStatus to, string cause, string? reason, Guid? source, CancellationToken ct)
    {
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
            ChangedBy = CurrentStaff,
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

        if (cause != Causes.Cancelled)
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
                row.e.AttendingPhysician, VisitKinds.Parse(row.e.VisitKind), EncounterStatusCodes.Parse(row.Status));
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
