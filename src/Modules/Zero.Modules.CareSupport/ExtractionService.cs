using Microsoft.EntityFrameworkCore;
using Zero.CareSupport.Core;
using Zero.CareSupport.Fhir;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Audit;

namespace Zero.Modules.CareSupport;

/// <summary>抽出の結果。</summary>
internal abstract record ExtractionResult
{
    private ExtractionResult()
    {
    }

    public sealed record NotConfigured : ExtractionResult;

    public sealed record SourceFailed : ExtractionResult;

    public sealed record InProgress : ExtractionResult;

    public sealed record Completed(ExtractionRunRow Run, string? Notice) : ExtractionResult;
}

/// <summary>
/// 受診中断の抽出（docs/specs/care-followup.md 6.1節）。職員の操作で動かす（3.4節）。
/// 1. 有効な設定を値と出どころの組で読む。条件が2つとも使われていなければ、読みをせずに件数0の実行を記録する（登録・作業の状態は更新しない）。
/// 2・3. 台帳の active の登録ごとに、連携元から患者・予定・受診を読む（DB のトランザクションの外）。1人の患者の記録の形が崩れていれば、
///    その登録だけを malformed（読めない）として数え、ほかの登録は続ける。
/// 4. 連携元そのものが読めなければ、途中まで読めた結果も使わず、source_failed を記録する（読めなかった患者を「受診あり」「対象外」に数えない。
///    登録の状態・作業の印も更新しない）。
/// 5. Core が登録ごとに判定する。
/// 6・7. 1つの作業の単位で、医療機関ごとのロックを待たずに取り、作業・理由・割当・印・登録の状態・実行の行・監査を書く。
/// </summary>
internal sealed class ExtractionService(CareDb care, CareSourceResolver sources, CareSettingStore settingsStore, IStaffDirectory staffDirectory, IAuditRecorder audit)
{
    /// <summary>連携元の読みの時間の上限（4.2節。設定ではなく宿主の構成）。</summary>
    internal static readonly TimeSpan SourceTimeout = TimeSpan.FromSeconds(10);

    private static readonly string Kind = CareCodes.Code(CareTaskKind.MissedVisitFollowUp);

    private sealed record EnrollmentInfo(Guid Id, SourcePatientKey Key, StaffId? PrimaryStaff);

    private sealed record Reading(EnrollmentInfo Enrollment, SourceState State, PatientFacts? Facts, IReadOnlyList<AppointmentFact> Appointments, IReadOnlyList<EncounterFact> Encounters);

    public async Task<ExtractionResult> RunAsync(CancellationToken ct)
    {
        var db = care.Db;
        var unitOfWork = care.UnitOfWork;
        await unitOfWork.BeginAsync(ct);
        if (await sources.CurrentAsync(ct) is not { } source)
        {
            await unitOfWork.RollbackAsync(ct);
            return new ExtractionResult.NotConfigured();
        }

        var (settings, settingSources) = await settingsStore.ReadExtractionSettingsAsync(ct);
        var failsafeKeys = settingSources.Where(s => s.Value == CareSettingSource.FailSafe).Select(s => s.Key).Order(StringComparer.Ordinal).ToArray();
        var enrollments = await ActiveEnrollmentsAsync(ct);
        await unitOfWork.RollbackAsync(ct); // 連携元の読みの間は DB の接続とロックを持たない（6.1 の7）

        var today = care.Today();
        if (settings.NoConditionInUse)
        {
            // 連携元を読まないので、状態を決められない。登録の状態も作業の印も更新しない（前の状態が残り、「台帳の要確認」の欄から消える側に倒れない）。
            var notice = failsafeKeys.Length > 0 ? "設定が読めないため、何も拾っていない" : "条件が設定されていないので拾っていない";
            return await WriteAsync(today, settings, failsafeKeys, [], 0, notice, ct);
        }

        List<Reading> readings;
        try
        {
            readings = await ReadSourceAsync(source, enrollments, today, ct);
        }
        catch (ClinicalSourceUnavailableException)
        {
            await RecordFailedRunAsync(today, settings, failsafeKeys, enrollments.Count, ct);
            return new ExtractionResult.SourceFailed();
        }

        return await WriteAsync(today, settings, failsafeKeys, readings, enrollments.Count, null, ct);
    }

    private async Task<List<EnrollmentInfo>> ActiveEnrollmentsAsync(CancellationToken ct)
    {
        var active = CareCodes.Code(EnrollmentStatus.Active);
        var rows = await care.Db.Enrollments.AsNoTracking().Where(e => e.Status == active)
            .OrderBy(e => e.StartedAt).ThenBy(e => e.Id)
            .Select(e => new { e.Id, e.PatientKeySystem, e.PatientKeyValue, e.PrimaryStaffId })
            .ToListAsync(ct);
        return rows.Select(r => new EnrollmentInfo(r.Id, SourcePatientKey.FromStored(r.PatientKeySystem, r.PatientKeyValue), r.PrimaryStaffId)).ToList();
    }

    /// <summary>登録ごとに、患者・予定・受診を読む（1人につき3回。患者が読めないときは予定・受診を読まない）。時間の上限を超えたら読めないとする。</summary>
    private static async Task<List<Reading>> ReadSourceAsync(CareSource source, List<EnrollmentInfo> enrollments, DateOnly today, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(SourceTimeout);
        var since = today.AddDays(-ExtractionRules.LookbackDays);
        var readings = new List<Reading>();
        try
        {
            foreach (var enrollment in enrollments)
            {
                if (!string.Equals(enrollment.Key.System, source.Configuration.PatientIdentifierSystem, StringComparison.Ordinal))
                {
                    readings.Add(new Reading(enrollment, SourceState.KeySystemMismatch, null, [], []));
                    continue;
                }

                try
                {
                    var lookup = await source.Source.FindPatientAsync(enrollment.Key, timeout.Token);
                    if (lookup.Patient is not { } patient)
                    {
                        readings.Add(new Reading(enrollment, lookup.State, null, [], []));
                        continue;
                    }

                    var appointments = await source.Source.ReadAppointmentsAsync(patient.Handle, since, timeout.Token);
                    var encounters = await source.Source.ReadEncountersAsync(patient.Handle, since, timeout.Token);
                    readings.Add(new Reading(enrollment, lookup.State, patient.Facts, appointments, encounters));
                }
                catch (ClinicalSourceRecordMalformedException)
                {
                    // この患者の記録（Patient・Appointment・Encounter）の形だけが崩れている。この登録は読めない（malformed）とし、
                    // ほかの登録の読みは続ける（6.1 の3）。連携元そのものの失敗（ClinicalSourceUnavailableException）はここで受けない。
                    readings.Add(new Reading(enrollment, SourceState.Malformed, null, [], []));
                }
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new ClinicalSourceUnavailableException("連携元の読みが時間の上限を超えました。");
        }

        return readings;
    }

    /// <summary>連携元が読めなかった実行を、別の短いトランザクションで残す（8.4節。件数はどれも0。登録・作業は何も変えない）。</summary>
    private async Task RecordFailedRunAsync(DateOnly today, ExtractionSettings settings, string[] failsafeKeys, int enrolled, CancellationToken ct)
    {
        var unitOfWork = care.UnitOfWork;
        await unitOfWork.BeginAsync(ct);
        var run = NewRun(today, settings, failsafeKeys, await RunAtAsync(ct), "source_failed");
        run.EnrolledCount = enrolled;
        care.Db.ExtractionRuns.Add(run);
        audit.Record(new AuditEvent(AuditAction.CareExtractionRun, AuditOutcome.Failed) { Target = new AuditTarget(AuditTargetType.CareExtractionRun, new AuditTargetId(run.Id)) });
        await care.Db.SaveChangesAsync(ct);
        await unitOfWork.CommitAsync(ct);
    }

    private ExtractionRunRow NewRun(DateOnly today, ExtractionSettings settings, string[] failsafeKeys, DateTimeOffset runAt, string outcome) => new()
    {
        Id = Guid.CreateVersion7(),
        RunAt = runAt,
        AsOfDate = today,
        RunBy = care.CurrentStaff,
        OverdueDays = settings.OverdueDays,
        SinceLastVisitDays = settings.SinceLastVisitDays,
        EarlyWindowDays = settings.EarlyWindowDays,
        RepickAfterCloseDays = settings.RepickAfterCloseDays,
        FailsafeSettingKeys = failsafeKeys,
        VisitClasses = settings.VisitClasses.Order(StringComparer.Ordinal).ToArray(),
        Outcome = outcome,
    };

    /// <summary>実行の時刻。同じ医療機関の前の実行より必ず後にする（「最後の実行」が一つに決まるように）。</summary>
    private async Task<DateTimeOffset> RunAtAsync(CancellationToken ct)
    {
        var latest = await care.Db.ExtractionRuns.AsNoTracking().MaxAsync(r => (DateTimeOffset?)r.RunAt, ct);
        return CareDb.After(latest, care.Now());
    }

    private sealed record OpenTask(Guid Id, string System, string Value);

    private async Task<ExtractionResult> WriteAsync(
        DateOnly today, ExtractionSettings settings, string[] failsafeKeys, List<Reading> readings, int enrolled, string? notice, CancellationToken ct)
    {
        var db = care.Db;
        var unitOfWork = care.UnitOfWork;
        var tenant = care.Tenant;
        await unitOfWork.BeginAsync(ct);

        // 同じ医療機関の抽出は同時に1つだけ。待たずに取れなければ何も書かない（6.1 の7）。
        var locked = (await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock(hashtextextended('care.extraction:' || {tenant.ToString()}, 0)) AS \"Value\"").ToListAsync(ct)).Single();
        if (!locked)
        {
            await unitOfWork.RollbackAsync(ct);
            return new ExtractionResult.InProgress();
        }

        var run = NewRun(today, settings, failsafeKeys, await RunAtAsync(ct), "completed");
        run.EnrolledCount = enrolled;
        if (readings.Count > 0)
        {
            await ApplyReadingsAsync(run, today, settings, readings, ct);
        }

        db.ExtractionRuns.Add(run); // 実行の行を指す外部キーは遅らせて照らすので、最後に件数の決まった行を1度だけ入れる（5.2節）
        audit.Record(new AuditEvent(AuditAction.CareExtractionRun, AuditOutcome.Succeeded) { Target = new AuditTarget(AuditTargetType.CareExtractionRun, new AuditTargetId(run.Id)) });
        await db.SaveChangesAsync(ct);
        await unitOfWork.CommitAsync(ct);
        return new ExtractionResult.Completed(run, notice);
    }

    private async Task ApplyReadingsAsync(ExtractionRunRow run, DateOnly today, ExtractionSettings settings, List<Reading> readings, CancellationToken ct)
    {
        var db = care.Db;
        var tenant = care.Tenant;
        var now = care.Now();
        var active = CareCodes.Code(EnrollmentStatus.Active);
        var open = CareCodes.Code(CareTaskStatus.Open);

        // 判定に使う作業の状態は、ロックを取った後に読む（読みの間に閉じた・作られた作業を見落とさない）。
        var stillActive = (await db.Enrollments.AsNoTracking().Where(e => e.Status == active).Select(e => e.Id).ToListAsync(ct)).ToHashSet();
        var openTasks = (await db.Tasks.AsNoTracking().Where(t => t.Status == open && t.Kind == Kind)
            .Select(t => new OpenTask(t.Id, t.PatientKeySystem, t.PatientKeyValue)).ToListAsync(ct))
            .ToDictionary(t => (t.System, t.Value));
        var closed = (await db.Database.SqlQuery<ClosedTaskQueryRow>($"""
            SELECT DISTINCT ON (t.patient_key_system, t.patient_key_value)
                   t.id AS id, t.patient_key_system AS system, t.patient_key_value AS value, t.status AS status, t.closed_at AS closed_at,
                   t.fact_fingerprint AS fingerprint,
                   EXISTS (SELECT 1 FROM care.contact_attempt c
                           WHERE c.tenant_id = t.tenant_id AND c.task_id = t.id AND c.entry_kind = 'retraction' AND c.recorded_at > t.closed_at) AS retracted
            FROM care.task t
            WHERE t.tenant_id = {tenant} AND t.kind = {Kind} AND t.status <> 'open'
            ORDER BY t.patient_key_system, t.patient_key_value, t.closed_at DESC, t.id DESC
            """).ToListAsync(ct))
            .ToDictionary(c => (c.System, c.Value));
        var staffStates = await staffDirectory.GetStaffOperationStatesAsync(
            readings.Select(r => r.Enrollment.PrimaryStaff).OfType<StaffId>().Distinct().ToList(), Operation.CareTaskHandle, ct);

        var touchedOpenTasks = new HashSet<Guid>();
        foreach (var reading in readings)
        {
            var enrollment = reading.Enrollment;
            if (!stillActive.Contains(enrollment.Id))
            {
                continue; // 読みの間に登録が終わった
            }

            var keyTuple = (enrollment.Key.System, enrollment.Key.Value);
            openTasks.TryGetValue(keyTuple, out var openTask);
            closed.TryGetValue(keyTuple, out var lastClosed);
            Guid? stillMatching = null;
            MatchState? openState;
            if (reading.Facts is null)
            {
                run.UnreadableCount++;
                openState = MatchState.Unreadable;
            }
            else
            {
                var closedInfo = lastClosed is null
                    ? null
                    : new ClosedTaskInfo(CareCodes.Parse<CareTaskStatus>(lastClosed.Status), CareDb.JapanDate(lastClosed.ClosedAt), lastClosed.Fingerprint, lastClosed.Retracted);
                var decision = ExtractionRules.Decide(today, settings, reading.Facts, reading.Appointments, reading.Encounters, openTask is not null, closedInfo);
                openState = decision.OpenTaskState;
                switch (decision.Outcome)
                {
                    case DecisionOutcome.OutOfScope:
                        run.OutOfScopeCount++;
                        break;
                    case DecisionOutcome.NotMatching:
                        run.NotMatchingCount++;
                        break;
                    case DecisionOutcome.AlreadyOpen:
                        run.AlreadyOpenCount++;
                        break;
                    case DecisionOutcome.Suppressed:
                        run.SuppressedCount++;
                        stillMatching = lastClosed!.Id;
                        break;
                    case DecisionOutcome.Create:
                        var assignee = enrollment.PrimaryStaff is { } primary && staffStates.GetValueOrDefault(primary) ? primary : (StaffId?)null;
                        if (await CreateTaskAsync(run, today, now, enrollment, decision, assignee, ct))
                        {
                            run.CreatedCount++;
                        }
                        else
                        {
                            run.AlreadyOpenCount++; // 部分一意に当たった（同時の操作で開いた作業ができていた）
                        }

                        break;
                }
            }

            if (openTask is not null && touchedOpenTasks.Add(openTask.Id))
            {
                await SetOpenTaskStateAsync(openTask.Id, run.Id, openState.Value, ct);
            }

            var state = CareCodes.Code(reading.State);
            await care.ExecuteAsync($"""
                UPDATE care.enrollment
                SET source_state_since_run_id = CASE WHEN last_source_state IS DISTINCT FROM {state} THEN {run.Id} ELSE source_state_since_run_id END,
                    last_source_state = {state}, last_run_id = {run.Id}, still_matching_closed_task_id = {stillMatching}
                WHERE tenant_id = {tenant} AND id = {enrollment.Id} AND status = 'active'
                """, ct);
        }

        // 台帳が終わった患者の開いた作業は「管理対象から外れた」（6.6節）。作業は自動では閉じない。
        foreach (var openTask in openTasks.Values.Where(t => !touchedOpenTasks.Contains(t.Id)))
        {
            await SetOpenTaskStateAsync(openTask.Id, run.Id, MatchState.OutOfScope, ct);
        }
    }

    /// <summary>開いた作業の印を更新する。version は上げない（6.6節）。閉じた行は書き換えない（WHERE status='open'）。</summary>
    private Task<int> SetOpenTaskStateAsync(Guid taskId, Guid runId, MatchState state, CancellationToken ct) =>
        care.ExecuteAsync($"""
            UPDATE care.task SET last_run_id = {runId}, last_match_state = {CareCodes.Code(state)}
            WHERE tenant_id = {care.Tenant} AND id = {taskId} AND status = 'open'
            """, ct);

    /// <summary>
    /// 新しい作業を INSERT … ON CONFLICT DO NOTHING で入れる（部分一意「患者ごと・種類ごとに開いた作業は1つ」に当たれば入らない。6.1 の6）。
    /// 入ったら拾った理由と、主担当がいて有効なら auto の割当を入れる。
    /// </summary>
    private async Task<bool> CreateTaskAsync(
        ExtractionRunRow run, DateOnly today, DateTimeOffset now, EnrollmentInfo enrollment, PatientDecision decision, StaffId? assignee, CancellationToken ct)
    {
        var tenant = care.Tenant;
        var taskId = Guid.CreateVersion7();
        var assigneeValue = assignee?.Value;
        var inserted = await care.ExecuteAsync($"""
            INSERT INTO care.task (tenant_id, id, kind, enrollment_id, patient_key_system, patient_key_value, status, assignee_staff_id,
                                   created_at, created_by_run_id, fact_fingerprint, last_run_id, last_match_state, version)
            VALUES ({tenant}, {taskId}, {Kind}, {enrollment.Id}, {enrollment.Key.System}, {enrollment.Key.Value}, 'open', {assigneeValue},
                    {now}, {run.Id}, {decision.Fingerprint}, {run.Id}, 'matching', 1)
            ON CONFLICT (tenant_id, patient_key_system, patient_key_value, kind) WHERE status = 'open' DO NOTHING
            """, ct);
        if (inserted != 1)
        {
            return false;
        }

        var seq = 0;
        foreach (var trigger in decision.Triggers)
        {
            seq++;
            care.Db.TaskTriggers.Add(new TaskTriggerRow
            {
                TaskId = taskId, Seq = seq, ConditionKind = CareCodes.Code(trigger.Condition), ReferenceBasis = CareCodes.Code(trigger.Basis),
                ReferenceRef = trigger.Reference?.Value, ReferenceDate = trigger.ReferenceDate, ThresholdDays = trigger.ThresholdDays, ElapsedDays = trigger.ElapsedDays,
                AsOfDate = today,
            });
        }

        if (assignee is { } staff)
        {
            care.Db.TaskAssignments.Add(new TaskAssignmentRow
            {
                Id = Guid.CreateVersion7(), TaskId = taskId, FromStaffId = null, ToStaffId = staff, Kind = CareCodes.Code(AssignmentKind.Auto),
                ChangedAt = now, ChangedBy = run.RunBy,
            });
        }

        await care.Db.SaveChangesAsync(ct);
        return true;
    }
}

/// <summary>閉じた作業を読む SQL の行（EF の SqlQuery の受け皿）。</summary>
internal sealed class ClosedTaskQueryRow
{
    public Guid Id { get; set; }

    public string System { get; set; } = "";

    public string Value { get; set; } = "";

    public string Status { get; set; } = "";

    public DateTimeOffset ClosedAt { get; set; }

    public string Fingerprint { get; set; } = "";

    public bool Retracted { get; set; }
}
