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
/// 受診中断と検査漏れの抽出（docs/specs/care-followup.md 6.1節、docs/specs/missed-lab-follow-up.md 5節）。職員の操作で動かす（3.4節）。
/// 1. 有効な設定を値と出どころの組で読む。条件が1つも使われていなければ、読みをせずに件数0の実行を記録する（登録・作業の状態は更新しない）。
/// 2・3. 台帳の active の登録の患者・予定・受診を、連携元の束の読みでまとめて読む（DB のトランザクションの外。fhir-read-batch.md 8.3節）。
///    次回の目安の条件を使っているときだけ、続けて目安を読み（next-visit-follow-up.md 4.5）、検査漏れの条件を使っているときだけ、検査の指示と結果の有無を読む（missed-lab-follow-up.md 4.4）。
///    1人の患者の記録の形が崩れていれば、その登録だけを malformed（読めない）として数え、ほかの登録は続ける。
/// 4. 連携元そのものが読めなければ、途中まで読めた結果も使わず、source_failed を記録する（読めなかった患者を「受診あり」「対象外」に数えない。
///    登録の状態・作業の印も更新しない）。
/// 5. Core が登録ごと・種類ごとに判定する。使っていない種類の作業の印・「閉じた後も」・件数には触らない（missed-lab-follow-up.md 5.4）。
/// 6・7. 1つの作業の単位で、医療機関ごとのロックを待たずに取り、作業・理由・割当・印・登録の状態・実行の行・監査を書く。
/// </summary>
internal sealed class ExtractionService(CareDb care, CareSourceResolver sources, CareSettingStore settingsStore, IStaffDirectory staffDirectory, IAuditRecorder audit)
{
    /// <summary>
    /// 抽出の読み全体の時間の上限（docs/specs/fhir-read-batch.md 8.3節、care-followup.md 4.2節。設定ではなく宿主の構成）。
    /// 1回の口の呼び出しの上限（本体の口の側の 10秒）とは別の段。一覧を開いた職員が待つ時間なので、これ以上は延ばさない。超えたら source_failed。
    /// </summary>
    internal static readonly TimeSpan SourceReadDeadline = TimeSpan.FromSeconds(30);

    private static readonly string VisitKind = CareCodes.Code(CareTaskKind.MissedVisitFollowUp);
    private static readonly string LabKind = CareCodes.Code(CareTaskKind.MissedLabFollowUp);

    private sealed record EnrollmentInfo(Guid Id, SourcePatientKey Key, StaffId? PrimaryStaff, DateOnly? IdentityBirthDate);

    private sealed record Reading(EnrollmentInfo Enrollment, SourceState State, PatientFacts? Facts, IReadOnlyList<AppointmentFact> Appointments, IReadOnlyList<EncounterFact> Encounters)
    {
        /// <summary>検査の指示と結果の有無。読むのは、検査漏れの条件を使っていて連携元の状態が「読める」患者だけ（ほかは null）。</summary>
        public SourceLabHistory.Read? Lab { get; init; }

        /// <summary>次回の目安。読むのは、次回の目安の条件を使っていて連携元の状態が「読める」患者だけ（ほかは null）。</summary>
        public NextVisitGuideFacts? Guides { get; init; }
    }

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
            readings = await ReadSourceAsync(source, enrollments, today, settings.NextVisitOverdueDays is not null, settings.LabOverdueDays is not null, ct);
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
            .Select(e => new { e.Id, e.PatientKeySystem, e.PatientKeyValue, e.PrimaryStaffId, e.IdentityBirthDate })
            .ToListAsync(ct);
        return rows.Select(r => new EnrollmentInfo(r.Id, SourcePatientKey.FromStored(r.PatientKeySystem, r.PatientKeyValue), r.PrimaryStaffId, r.IdentityBirthDate)).ToList();
    }

    /// <summary>
    /// 台帳の登録の患者・予定・受診を、連携元の束の読みでまとめて読む（docs/specs/fhir-read-batch.md 8.3・8.4節）。
    /// 1. 鍵の system が構成と違う登録は読まずに KeySystemMismatch（架空の連携元は構成の system を知らないので、ここで決める）。
    /// 2. 残りの登録の鍵を FindPatientsAsync で全員まとめて引く。
    /// 3. Patient が返った患者（Readable・Inactive・Deceased。対象外の患者も指紋の計算に予定・受診を使うので Readable に絞らない）のうち、
    ///    本人の照らし（6.7節。<see cref="IdentityRules"/>）に合う患者だけを ReadHistoriesAsync で全員まとめて読む。
    ///    合わない登録は identity_mismatch・identity_unconfirmed（読めない）とし、別の人かもしれない患者の予定・受診は読まない。
    ///    次回の目安の条件を使っているとき（<paramref name="readGuides"/>）は、そのうち状態が「読める」で予定・受診の形が崩れていない患者の目安を ReadNextVisitGuidesAsync で読む
    ///    （next-visit-follow-up.md 4.5。予定を遡る期間より古い目安の患者の予定の読み直しも、この中で行う）。目安の記録の形の崩れも、その登録だけを malformed とする。
    ///    検査漏れの条件を使っているとき（<paramref name="readLabs"/>）は、そのうち状態が「読める」で予定・受診の形が崩れていない患者の検査を ReadLabHistoriesAsync で読む
    ///    （死亡・使われていない記録では読まない。missed-lab-follow-up.md 4.4）。検査の記録の形の崩れも、その登録だけを malformed とする。
    /// 4. 結果を登録へ戻した直後に、登録ごとに、結果が答えた鍵・患者がその登録のものかを照らす（8.4 の (2)。HZ-208）。
    /// 5. 書き込みの前に、読みの結果が登録とちょうど1つずつあることを確かめる（8.3 の件数の不変条件）。
    /// どれかが合わない・読み全体が時間の上限（<see cref="SourceReadDeadline"/>）を超えた・連携元が読めないときは <see cref="ClinicalSourceUnavailableException"/>（途中まで読めた結果も使わない。6.1 の4）。
    /// </summary>
    private static async Task<List<Reading>> ReadSourceAsync(CareSource source, List<EnrollmentInfo> enrollments, DateOnly today, bool readGuides, bool readLabs, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(SourceReadDeadline);
        var since = today.AddDays(-ExtractionRules.LookbackDays);
        var system = source.Configuration.PatientIdentifierSystem;
        var asked = enrollments.Where(e => string.Equals(e.Key.System, system, StringComparison.Ordinal)).ToList();
        var lookups = new Dictionary<Guid, SourcePatientKeyedLookup>();
        var histories = new Dictionary<Guid, SourcePatientHistory>();
        var guides = new Dictionary<Guid, SourceNextVisitHistory>();
        var labs = new Dictionary<Guid, SourceLabHistory>();
        try
        {
            if (asked.Count > 0)
            {
                var found = await source.Source.FindPatientsAsync(asked.Select(e => e.Key).ToList(), deadline.Token);
                if (found.Count != asked.Count)
                {
                    throw new ClinicalSourceUnavailableException("連携元の患者の引きの結果の数が、台帳の登録の数と合いません。");
                }

                for (var i = 0; i < asked.Count; i++)
                {
                    lookups.Add(asked[i].Id, found[i]);
                }

                var withPatient = asked.Where(e => lookups[e.Id].Lookup.Patient is { } p && !IdentityRules.IsIdentityFailure(IdentityOf(e, lookups[e.Id].Lookup, p))).ToList();
                if (withPatient.Count > 0)
                {
                    var read = await source.Source.ReadHistoriesAsync(withPatient.Select(e => lookups[e.Id].Lookup.Patient!.Handle).ToList(), since, deadline.Token);
                    if (read.Count != withPatient.Count)
                    {
                        throw new ClinicalSourceUnavailableException("連携元の履歴の読みの結果の数が、読んだ患者の数と合いません。");
                    }

                    for (var i = 0; i < withPatient.Count; i++)
                    {
                        histories.Add(withPatient[i].Id, read[i]);
                    }

                    var readable = withPatient.Where(e => lookups[e.Id].Lookup.State == SourceState.Readable && histories[e.Id] is SourcePatientHistory.Read).ToList();
                    if (readGuides && readable.Count > 0)
                    {
                        var guideRead = await source.Source.ReadNextVisitGuidesAsync(
                            readable.Select(e => lookups[e.Id].Lookup.Patient!.Handle).ToList(), today.AddDays(-NextVisitRules.LookbackDays), since, deadline.Token);
                        if (guideRead.Count != readable.Count)
                        {
                            throw new ClinicalSourceUnavailableException("連携元の次回の目安の読みの結果の数が、読んだ患者の数と合いません。");
                        }

                        for (var i = 0; i < readable.Count; i++)
                        {
                            guides.Add(readable[i].Id, guideRead[i]);
                        }
                    }

                    // 目安の形が崩れた患者は、この後どの種類も判定しないので、検査も読まない。
                    var withLabs = readLabs ? readable.Where(e => guides.GetValueOrDefault(e.Id) is not SourceNextVisitHistory.Malformed).ToList() : [];
                    if (withLabs.Count > 0)
                    {
                        var labRead = await source.Source.ReadLabHistoriesAsync(withLabs.Select(e => lookups[e.Id].Lookup.Patient!.Handle).ToList(), since, deadline.Token);
                        if (labRead.Count != withLabs.Count)
                        {
                            throw new ClinicalSourceUnavailableException("連携元の検査の読みの結果の数が、読んだ患者の数と合いません。");
                        }

                        for (var i = 0; i < withLabs.Count; i++)
                        {
                            labs.Add(withLabs[i].Id, labRead[i]);
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new ClinicalSourceUnavailableException("連携元の読みが時間の上限を超えました。");
        }

        var readings = new List<Reading>(enrollments.Count);
        foreach (var enrollment in enrollments)
        {
            if (!string.Equals(enrollment.Key.System, system, StringComparison.Ordinal))
            {
                readings.Add(new Reading(enrollment, SourceState.KeySystemMismatch, null, [], []));
                continue;
            }

            // 8.4 の (2)：登録へ戻した結果が、この登録の鍵に答えたものか（位置の数え直しをせず、登録と結果を突き合わせるだけ）。
            if (!lookups.TryGetValue(enrollment.Id, out var keyed) || keyed.Key != enrollment.Key)
            {
                throw new ClinicalSourceUnavailableException("連携元の患者の引きの結果が、台帳の登録の鍵に答えていません。");
            }

            if (keyed.Lookup.Patient is not { } patient)
            {
                readings.Add(new Reading(enrollment, keyed.Lookup.State, null, [], []));
                continue;
            }

            // 本人の照らし（6.7節）：合わなければ読めないとし、作業を作らず閉じもしない（Facts を渡さない）。
            var identity = IdentityOf(enrollment, keyed.Lookup, patient);
            if (IdentityRules.IsIdentityFailure(identity))
            {
                readings.Add(new Reading(enrollment, identity, null, [], []));
                continue;
            }

            // 8.4 の (2)：履歴が、この登録の Patient（の handle）に答えたものか。
            if (!histories.TryGetValue(enrollment.Id, out var history) || history.Patient != patient.Handle)
            {
                throw new ClinicalSourceUnavailableException("連携元の履歴の読みの結果が、台帳の登録の患者に答えていません。");
            }

            // 次回の目安の読みが、この登録の Patient に答えたものか（8.4 の (2) と同じ照らし。別の患者の目安で拾わない）。
            guides.TryGetValue(enrollment.Id, out var guide);
            if (guide is not null && guide.Patient != patient.Handle)
            {
                throw new ClinicalSourceUnavailableException("連携元の次回の目安の読みの結果が、台帳の登録の患者に答えていません。");
            }

            // 検査の読みが、この登録の Patient に答えたものか（8.4 の (2) と同じ照らし）。
            labs.TryGetValue(enrollment.Id, out var lab);
            if (lab is not null && lab.Patient != patient.Handle)
            {
                throw new ClinicalSourceUnavailableException("連携元の検査の読みの結果が、台帳の登録の患者に答えていません。");
            }

            // この患者の記録（予定・受診・次回の目安・検査）の形だけが崩れている。この登録は読めない（malformed）とし、ほかの登録の判定は続ける（6.1 の3）。
            // 目安・検査だけが崩れているときも、どちらの種類も判定しない（一部だけ判定して「条件に当たらない」と見せない。missed-lab-follow-up.md 8節）。
            readings.Add(history is SourcePatientHistory.Read r && lab is not SourceLabHistory.Malformed && guide is not SourceNextVisitHistory.Malformed
                ? new Reading(enrollment, keyed.Lookup.State, patient.Facts, r.Appointments, r.Encounters)
                {
                    Lab = lab as SourceLabHistory.Read, Guides = (guide as SourceNextVisitHistory.Read)?.Facts,
                }
                : new Reading(enrollment, SourceState.Malformed, null, [], []));
        }

        // 8.3 の件数の不変条件：読みの結果が台帳の登録とちょうど1つずつ（黙って一部の登録を落として書かない）。
        if (readings.Count != enrollments.Count || readings.Select(r => r.Enrollment.Id).Distinct().Count() != enrollments.Count)
        {
            throw new ClinicalSourceUnavailableException("連携元の読みの結果の数が、台帳の登録の数と合いません。");
        }

        return readings;
    }

    private static SourceState IdentityOf(EnrollmentInfo enrollment, SourcePatientLookup lookup, SourcePatientRecord patient) =>
        IdentityRules.Check(lookup.State, enrollment.IdentityBirthDate, patient.Display.BirthDate);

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
        LabOverdueDays = settings.LabOverdueDays,
        NextVisitOverdueDays = settings.NextVisitOverdueDays,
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

    private sealed record OpenTask(Guid Id, string Kind, string System, string Value, DateTimeOffset CreatedAt);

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
        var visitInUse = settings.VisitConditionInUse;
        var labInUse = settings.LabOverdueDays is not null;

        // 判定に使う作業の状態は、ロックを取った後に読む（読みの間に閉じた・作られた作業を見落とさない）。
        var stillActive = (await db.Enrollments.AsNoTracking().Where(e => e.Status == active).Select(e => e.Id).ToListAsync(ct)).ToHashSet();
        var openTasks = (await db.Tasks.AsNoTracking().Where(t => t.Status == open)
            .Select(t => new OpenTask(t.Id, t.Kind, t.PatientKeySystem, t.PatientKeyValue, t.CreatedAt)).ToListAsync(ct))
            .ToDictionary(t => (t.Kind, t.System, t.Value));

        // 閉じた作業は、同じ台帳の登録のものだけを見る（6.4節の「登録し直した患者」。#1019）。患者の鍵だけで選ぶと、登録し直した患者が前の登録の閉じた作業で
        // 抑えられ、「閉じた後も」の列が前の登録の作業を指して、取り込みの規則 care.still_matching_task_mismatch と DB の外部キーに反する。
        // 最後の1つだけでなく全部を読む：次回の目安の拾い直しは、同じ目安で拾った作業のうち最後に閉じたもので決める（next-visit-follow-up.md 5.3）。
        var (visitReasons, closedVisits) = visitInUse ? await VisitTasksAsync(ct) : (null, []);
        var closedLabs = labInUse ? await ClosedLabTasks.ByActiveEnrollmentAsync(care, ct) : [];
        var openLabIds = labInUse ? openTasks.Values.Where(t => t.Kind == LabKind).Select(t => t.Id).ToList() : [];
        var openLabReasons = (await db.TaskTriggers.AsNoTracking().Where(t => openLabIds.Contains(t.TaskId)).OrderBy(t => t.Seq)
            .Select(t => new { t.TaskId, t.ReferenceRef }).ToListAsync(ct)).ToLookup(t => t.TaskId, t => t.ReferenceRef!);
        var staffStates = await staffDirectory.GetStaffOperationStatesAsync(
            readings.Select(r => r.Enrollment.PrimaryStaff).OfType<StaffId>().Distinct().ToList(), Operation.CareTaskHandle, ct);

        var enrolledOpenTasks = new HashSet<Guid>();
        foreach (var reading in readings)
        {
            var enrollment = reading.Enrollment;
            if (!stillActive.Contains(enrollment.Id))
            {
                continue; // 読みの間に登録が終わった
            }

            // 開いた作業は患者・種類ごとに1つ（前の登録のものが残っていれば、それも「開いている」。部分一意と同じ数え方）。閉じた作業は登録ごと。
            var openVisit = openTasks.GetValueOrDefault((VisitKind, enrollment.Key.System, enrollment.Key.Value));
            var openLab = openTasks.GetValueOrDefault((LabKind, enrollment.Key.System, enrollment.Key.Value));
            foreach (var task in new[] { openVisit, openLab }.OfType<OpenTask>())
            {
                enrolledOpenTasks.Add(task.Id); // 使っていない種類の作業も、「管理対象から外れた」にはしない
            }

            // 読めない・対象外は、種類で分けず登録ごとに1回だけ数える（missed-lab-follow-up.md 5.4）。
            if (reading.Facts is not { } facts)
            {
                run.UnreadableCount++;
            }
            else if (!facts.Active || facts.Deceased)
            {
                run.OutOfScopeCount++;
            }

            var assignee = enrollment.PrimaryStaff is { } primary && staffStates.GetValueOrDefault(primary) ? primary : (StaffId?)null;
            var target = new TaskTarget(run, today, now, enrollment, assignee);
            var visitStill = visitInUse ? await ApplyVisitAsync(
                    target, settings, reading, openVisit, openVisit is null ? [] : visitReasons![openVisit.Id].ToList(), closedVisits.GetValueOrDefault(enrollment.Id, []), ct)
                : null;
            var labStill = labInUse
                ? await ApplyLabAsync(target, settings, reading, openLab, openLab is null ? null : openLabReasons[openLab.Id].ToList(), closedLabs.GetValueOrDefault(enrollment.Id, []), ct)
                : null;

            // 使っていない種類の「閉じた後も」の列は、前の抽出の値のまま残す（missed-lab-follow-up.md 5.4）。
            var state = CareCodes.Code(reading.State);
            await care.ExecuteAsync($"""
                UPDATE care.enrollment
                SET source_state_since_run_id = CASE WHEN last_source_state IS DISTINCT FROM {state} THEN {run.Id} ELSE source_state_since_run_id END,
                    last_source_state = {state}, last_run_id = {run.Id},
                    still_matching_closed_task_id = CASE WHEN {visitInUse} THEN {visitStill} ELSE still_matching_closed_task_id END,
                    still_matching_closed_lab_task_id = CASE WHEN {labInUse} THEN {labStill} ELSE still_matching_closed_lab_task_id END
                WHERE tenant_id = {tenant} AND id = {enrollment.Id} AND status = 'active'
                """, ct);
        }

        // 台帳が終わった患者の開いた作業は、種類によらず「管理対象から外れた」（6.6節）。作業は自動では閉じない。
        foreach (var task in openTasks.Values.Where(t => !enrolledOpenTasks.Contains(t.Id)))
        {
            await SetOpenTaskStateAsync(task.Id, run.Id, MatchState.OutOfScope, ct);
        }
    }

    /// <summary>作業を作る先：実行・今日・時刻・登録・担当（主担当が有効なときだけ）。</summary>
    private sealed record TaskTarget(ExtractionRunRow Run, DateOnly Today, DateTimeOffset Now, EnrollmentInfo Enrollment, StaffId? Assignee);

    /// <summary>
    /// 受診中断の作業の拾った理由（作業ごと）と、いま有効な台帳の登録の、閉じた受診中断の作業（登録ごと）を読む（next-visit-follow-up.md 5.3・5.4）。
    /// </summary>
    private async Task<(ILookup<Guid, VisitReason> Reasons, Dictionary<Guid, IReadOnlyList<ClosedVisitTask>> Closed)> VisitTasksAsync(CancellationToken ct)
    {
        var tenant = care.Tenant;
        var rows = await care.Db.Database.SqlQuery<ClosedTaskQueryRow>($"""
            SELECT t.id AS id, t.enrollment_id AS enrollment_id, t.status AS status, t.created_at AS created_at, t.closed_at AS closed_at, t.outcome AS outcome,
                   t.outcome_appointment_ref AS appointment_ref, t.fact_fingerprint AS fingerprint,
                   EXISTS (SELECT 1 FROM care.contact_attempt c
                           WHERE c.tenant_id = t.tenant_id AND c.task_id = t.id AND c.entry_kind = 'retraction' AND c.recorded_at > t.closed_at) AS retracted
            FROM care.task t
            JOIN care.enrollment e ON e.tenant_id = t.tenant_id AND e.id = t.enrollment_id AND e.status = 'active'
            WHERE t.tenant_id = {tenant} AND t.kind = {VisitKind} AND t.status <> 'open'
            """).ToListAsync(ct);
        var reasons = (await (from r in care.Db.TaskTriggers.AsNoTracking()
                              join t in care.Db.Tasks.AsNoTracking() on r.TaskId equals t.Id
                              where t.Kind == VisitKind
                              orderby r.TaskId, r.Seq
                              select r).ToListAsync(ct)).ToLookup(r => r.TaskId, ReasonOf);
        var closed = rows.GroupBy(r => r.EnrollmentId).ToDictionary(g => g.Key, g => (IReadOnlyList<ClosedVisitTask>)g.Select(r => new ClosedVisitTask(
            r.Id, CareCodes.Parse<CareTaskStatus>(r.Status), CareDb.JapanDate(r.CreatedAt), r.ClosedAt, CareDb.JapanDate(r.ClosedAt),
            r.Outcome is { } outcome ? CareCodes.Parse<TaskOutcome>(outcome) : null, r.AppointmentRef, r.Fingerprint, r.Retracted, reasons[r.Id].ToList())).ToList());
        return (reasons, closed);
    }

    /// <summary>受診中断の拾った理由の行を、判定に使う形にする（一覧・詳細の印の文も同じ形を使う）。</summary>
    internal static VisitReason ReasonOf(TaskTriggerRow row) => new(CareCodes.Parse<ConditionKind>(row.ConditionKind), row.ReferenceRef, row.ReferenceDate, row.ThresholdDays);

    /// <summary>受診中断の判定（care-followup.md 6.2〜6.6、next-visit-follow-up.md 5節）を書く。「閉じた後も」に出す作業を返す。</summary>
    private async Task<Guid?> ApplyVisitAsync(
        TaskTarget target, ExtractionSettings settings, Reading reading, OpenTask? openTask, IReadOnlyList<VisitReason> openReasons, IReadOnlyList<ClosedVisitTask> closed,
        CancellationToken ct)
    {
        var run = target.Run;
        Guid? stillMatching = null;
        var marks = new VisitTaskMarks(MatchState.Unreadable, false);
        if (reading.Facts is { } facts)
        {
            var open = openTask is null ? null : new OpenVisitTask(CareDb.JapanDate(openTask.CreatedAt), openReasons);
            var decision = ExtractionRules.Decide(target.Today, settings, facts, reading.Appointments, reading.Encounters, reading.Guides, open, closed);
            marks = decision.Marks ?? marks;
            stillMatching = decision.StillMatchingTaskId;
            switch (decision.Outcome)
            {
                case DecisionOutcome.OutOfScope:
                    break; // 数えるのは登録ごとに1回（呼び出し側）
                case DecisionOutcome.NotMatching:
                    run.NotMatchingCount++;
                    break;
                case DecisionOutcome.AlreadyOpen:
                    run.AlreadyOpenCount++;
                    break;
                case DecisionOutcome.Suppressed:
                    run.SuppressedCount++;
                    break;
                case DecisionOutcome.Create when await CreateTaskAsync(target, VisitKind, decision.Fingerprint, decision.Triggers, ct):
                    run.CreatedCount++;
                    break;
                case DecisionOutcome.Create:
                    run.AlreadyOpenCount++; // 部分一意に当たった（同時の操作で開いた作業ができていた）
                    break;
                default:
                    throw new InvalidOperationException("知らない判定の結果です。");
            }
        }

        if (openTask is not null)
        {
            await SetOpenTaskStateAsync(openTask.Id, run.Id, marks.State, ct, marks.VisitOrBookingFound);
        }

        return stillMatching;
    }

    /// <summary>検査漏れの判定（missed-lab-follow-up.md 5節）を書く。「閉じた後も」に出す作業を返す。</summary>
    private async Task<Guid?> ApplyLabAsync(
        TaskTarget target, ExtractionSettings settings, Reading reading, OpenTask? openTask, List<string>? openReasons, IReadOnlyList<ClosedLabTask> closed, CancellationToken ct)
    {
        var run = target.Run;
        if (reading.Facts is not { } facts)
        {
            if (openTask is not null)
            {
                await SetOpenTaskStateAsync(openTask.Id, run.Id, MatchState.Unreadable, ct);
            }

            return null;
        }

        // 検査を読んでいない（死亡・使われていない記録）ときは、判定が指示を見ないので空を渡す。「読める」のに読んでいないのは起きないはずの食い違い。
        if (reading.Lab is null && facts.Active && !facts.Deceased)
        {
            throw new InvalidOperationException("検査漏れの条件を使っているのに、読める患者の検査を読んでいません。");
        }

        var orders = reading.Lab is { } lab
            ? LabRules.Evaluate(target.Today, settings.LabOverdueDays!.Value, settings.VisitClasses, lab.Orders, lab.Reports ?? [], reading.Encounters)
            : [];
        var decision = LabRules.Decide(target.Today, settings, facts, orders, reading.Appointments, openReasons, closed);
        switch (decision.Outcome)
        {
            case DecisionOutcome.OutOfScope:
                break;
            case DecisionOutcome.NotMatching:
                run.LabNotMatchingCount++;
                break;
            case DecisionOutcome.AlreadyOpen:
                run.LabAlreadyOpenCount++;
                break;
            case DecisionOutcome.Suppressed:
                run.LabSuppressedCount++;
                break;
            case DecisionOutcome.Create when await CreateTaskAsync(target, LabKind, null, decision.Triggers, ct):
                run.LabCreatedCount++;
                break;
            case DecisionOutcome.Create:
                run.LabAlreadyOpenCount++; // 部分一意に当たった（同時の操作で開いた作業ができていた）
                break;
            default:
                throw new InvalidOperationException("知らない判定の結果です。");
        }

        if (openTask is not null && decision.Marks is { } marks)
        {
            if (marks.State == MatchState.OutOfScope)
            {
                await SetOpenTaskStateAsync(openTask.Id, run.Id, marks.State, ct);
            }
            else
            {
                await care.ExecuteAsync($"""
                    UPDATE care.task SET last_run_id = {run.Id}, last_match_state = {CareCodes.Code(marks.State)},
                           lab_reasons_resolved = {marks.ReasonsResolved}, lab_uncovered_count = {decision.Uncovered.Count}
                    WHERE tenant_id = {care.Tenant} AND id = {openTask.Id} AND status = 'open'
                    """, ct);
            }
        }

        return decision.StillMatchingTaskId;
    }

    /// <summary>
    /// 開いた作業の印を更新する。version は上げない（6.6節）。閉じた行は書き換えない（WHERE status='open'）。
    /// 検査漏れの「済んだと確かめた」印はここで外し、理由の外の漏れの数は最後に確かめたまま残す（読めない・対象外のとき。missed-lab-follow-up.md 5.4）。
    /// 受診中断の「先の予定か、作業の後の受診がある」も、判定できたときだけ真を渡し、読めない・対象外では偽に戻す（next-visit-follow-up.md 5.5）。
    /// </summary>
    private Task<int> SetOpenTaskStateAsync(Guid taskId, Guid runId, MatchState state, CancellationToken ct, bool visitOrBookingFound = false) =>
        care.ExecuteAsync($"""
            UPDATE care.task SET last_run_id = {runId}, last_match_state = {CareCodes.Code(state)}, lab_reasons_resolved = false,
                   visit_or_booking_found = {visitOrBookingFound}
            WHERE tenant_id = {care.Tenant} AND id = {taskId} AND status = 'open'
            """, ct);

    /// <summary>
    /// 新しい作業を INSERT … ON CONFLICT DO NOTHING で入れる（部分一意「患者ごと・種類ごとに開いた作業は1つ」に当たれば入らない。6.1 の6）。
    /// 入ったら拾った理由と、主担当がいて有効なら auto の割当を入れる。
    /// </summary>
    private async Task<bool> CreateTaskAsync(TaskTarget target, string kind, string? fingerprint, IReadOnlyList<Trigger> triggers, CancellationToken ct)
    {
        var tenant = care.Tenant;
        var enrollment = target.Enrollment;
        var taskId = Guid.CreateVersion7();
        var assigneeValue = target.Assignee?.Value;
        var inserted = await care.ExecuteAsync($"""
            INSERT INTO care.task (tenant_id, id, kind, enrollment_id, patient_key_system, patient_key_value, status, assignee_staff_id,
                                   created_at, created_by_run_id, fact_fingerprint, last_run_id, last_match_state, version)
            VALUES ({tenant}, {taskId}, {kind}, {enrollment.Id}, {enrollment.Key.System}, {enrollment.Key.Value}, 'open', {assigneeValue},
                    {target.Now}, {target.Run.Id}, {fingerprint}, {target.Run.Id}, 'matching', 1)
            ON CONFLICT (tenant_id, patient_key_system, patient_key_value, kind) WHERE status = 'open' DO NOTHING
            """, ct);
        if (inserted != 1)
        {
            return false;
        }

        var seq = 0;
        foreach (var trigger in triggers)
        {
            seq++;
            care.Db.TaskTriggers.Add(new TaskTriggerRow
            {
                TaskId = taskId, Seq = seq, ConditionKind = CareCodes.Code(trigger.Condition), ReferenceBasis = CareCodes.Code(trigger.Basis),
                ReferenceRef = trigger.Reference?.Value, ReferenceDate = trigger.ReferenceDate, ThresholdDays = trigger.ThresholdDays, ElapsedDays = trigger.ElapsedDays,
                AsOfDate = target.Today,
            });
        }

        if (target.Assignee is { } staff)
        {
            care.Db.TaskAssignments.Add(new TaskAssignmentRow
            {
                Id = Guid.CreateVersion7(), TaskId = taskId, FromStaffId = null, ToStaffId = staff, Kind = CareCodes.Code(AssignmentKind.Auto),
                ChangedAt = target.Now, ChangedBy = target.Run.RunBy,
            });
        }

        await care.Db.SaveChangesAsync(ct);
        return true;
    }
}

/// <summary>
/// 対応済みで閉じた検査漏れの作業を、いま有効な台帳の登録ごとに読む（missed-lab-follow-up.md 5.3）。抽出と、作業の詳細の「前の作業で対応済み」が同じ読み方をする。
/// 前の登録の作業は読まない（登録し直した患者の漏れを、前の登録の対応で隠さないため）。
/// </summary>
internal static class ClosedLabTasks
{
    public static async Task<Dictionary<Guid, IReadOnlyList<ClosedLabTask>>> ByActiveEnrollmentAsync(CareDb care, CancellationToken ct) =>
        await ReadAsync(care, null, ct);

    /// <summary>この患者の、いま有効な登録の分だけ。有効な登録がなければ空。</summary>
    public static async Task<IReadOnlyList<ClosedLabTask>> OfPatientAsync(CareDb care, SourcePatientKey key, CancellationToken ct) =>
        (await ReadAsync(care, key, ct)).Values.SelectMany(t => t).ToList();

    private static async Task<Dictionary<Guid, IReadOnlyList<ClosedLabTask>>> ReadAsync(CareDb care, SourcePatientKey? key, CancellationToken ct)
    {
        var (system, value) = (key?.System, key?.Value);
        var kind = CareCodes.Code(CareTaskKind.MissedLabFollowUp);
        var rows = await care.Db.Database.SqlQuery<ClosedLabTaskQueryRow>($"""
            SELECT t.id AS id, t.enrollment_id AS enrollment_id, t.closed_at AS closed_at, t.outcome AS outcome, t.outcome_appointment_ref AS appointment_ref,
                   EXISTS (SELECT 1 FROM care.contact_attempt c
                           WHERE c.tenant_id = t.tenant_id AND c.task_id = t.id AND c.entry_kind = 'retraction' AND c.recorded_at > t.closed_at) AS retracted,
                   ARRAY(SELECT r.reference_ref FROM care.task_trigger r WHERE r.tenant_id = t.tenant_id AND r.task_id = t.id ORDER BY r.seq) AS order_refs
            FROM care.task t
            JOIN care.enrollment e ON e.tenant_id = t.tenant_id AND e.id = t.enrollment_id AND e.status = 'active'
            WHERE t.tenant_id = {care.Tenant} AND t.kind = {kind} AND t.status = 'done'
              AND ({system}::text IS NULL OR (t.patient_key_system = {system}::text AND t.patient_key_value = {value}::text))
            """).ToListAsync(ct);
        return rows.GroupBy(r => r.EnrollmentId).ToDictionary(g => g.Key, g => (IReadOnlyList<ClosedLabTask>)g.Select(r => new ClosedLabTask(
            r.Id, r.ClosedAt, CareDb.JapanDate(r.ClosedAt), CareCodes.Parse<TaskOutcome>(r.Outcome), r.AppointmentRef, r.Retracted, r.OrderRefs)).ToList());
    }
}

/// <summary>対応済みの検査漏れの作業を読む SQL の行（EF の SqlQuery の受け皿）。</summary>
internal sealed class ClosedLabTaskQueryRow
{
    public Guid Id { get; set; }

    public Guid EnrollmentId { get; set; }

    public DateTimeOffset ClosedAt { get; set; }

    public string Outcome { get; set; } = "";

    public string? AppointmentRef { get; set; }

    public bool Retracted { get; set; }

    public string[] OrderRefs { get; set; } = [];
}

/// <summary>閉じた作業を読む SQL の行（EF の SqlQuery の受け皿）。</summary>
internal sealed class ClosedTaskQueryRow
{
    public Guid Id { get; set; }

    public Guid EnrollmentId { get; set; }

    public string Status { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ClosedAt { get; set; }

    public string? Outcome { get; set; }

    public string? AppointmentRef { get; set; }

    public string Fingerprint { get; set; } = "";

    public bool Retracted { get; set; }
}
