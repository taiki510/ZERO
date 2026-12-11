using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Zero.CareSupport.Core;
using Zero.CareSupport.Fhir;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Audit;

namespace Zero.Modules.CareSupport;

/// <summary>
/// 継続管理の読みの API と抽出の API（docs/specs/care-followup.md 8.1節と 8.2節の POST /extraction-runs）。
/// 連携元の患者の表示（氏名・電話番号）は毎回連携元から読み、保存しない。連携元で読めないときは患者番号だけを出し、氏名を出さない（5.3節）。
/// </summary>
internal static class CareReadEndpoints
{
    private static readonly string Open = CareCodes.Code(CareTaskStatus.Open);
    private static readonly string Active = CareCodes.Code(EnrollmentStatus.Active);

    // ---- 条件（GET /conditions） ----

    /// <summary>条件の利用者向けの文と、いつも出す限界の文（8.1節。HZ-202・CASE-02-S5・F-23）。</summary>
    internal static (object[] Conditions, List<string> Limitations) DescribeConditions(ExtractionSettings settings, IReadOnlyDictionary<string, CareSettingSource> sources)
    {
        static string SourceName(CareSettingSource source) => source switch
        {
            CareSettingSource.Stored => "stored",
            CareSettingSource.Default => "default",
            _ => "failsafe",
        };

        var c1Source = sources.GetValueOrDefault(CareSettingKeys.OverdueDays, CareSettingSource.Default);
        var c2Source = sources.GetValueOrDefault(CareSettingKeys.SinceLastVisitDays, CareSettingSource.Default);
        const string Unreadable = "設定が読めないため、いまは使っていない";
        var conditions = new object[]
        {
            new
            {
                kind = CareCodes.Code(ConditionKind.AppointmentOverdue),
                name = "予定の超過",
                inUse = settings.OverdueDays is not null,
                days = settings.OverdueDays,
                source = SourceName(c1Source),
                text = settings.OverdueDays is { } d1 ? $"最後の予定の日から{d1}日以上たっても受診がなく、先の予定がない"
                    : c1Source == CareSettingSource.FailSafe ? Unreadable : "使っていない",
            },
            new
            {
                kind = CareCodes.Code(ConditionKind.SinceLastVisit),
                name = "最終受診からの期間",
                inUse = settings.SinceLastVisitDays is not null,
                days = settings.SinceLastVisitDays,
                source = SourceName(c2Source),
                text = settings.SinceLastVisitDays is { } d2 ? $"最後の受診から{d2}日以上たち、先の予定がない（{ExtractionRules.LookbackDays}日以内に受診がなければ、すぐに拾う）"
                    : c2Source == CareSettingSource.FailSafe ? Unreadable : "使っていない",
            },
        };

        var limitations = new List<string>
        {
            "診療科で絞っていないので、予定の日の後に別の用件で受診した患者は拾えない",
            "診療科で絞っていないので、別の用件・別の診療科の先の予約がある患者は拾えない",
        };
        if (settings.SinceLastVisitDays is null)
        {
            limitations.Add("最終受診からの期間の条件を使っていないので、予定を取り消して取り直していない患者・次の予定がない患者は拾えない");
        }

        var failsafe = new List<string>();
        if (c1Source == CareSettingSource.FailSafe)
        {
            failsafe.Add("予定の超過");
        }

        if (c2Source == CareSettingSource.FailSafe)
        {
            failsafe.Add("最終受診からの期間");
        }

        if (settings.NoConditionInUse)
        {
            limitations.Add(failsafe.Count > 0 ? "設定が読めないため、いまは何も拾っていない" : "条件が設定されていないので、何も拾わない");
        }

        foreach (var name in failsafe)
        {
            limitations.Add($"設定が読めないため、「{name}」で拾っていない。設定を確かめてください");
        }

        if (sources.GetValueOrDefault(CareSettingKeys.VisitClasses) == CareSettingSource.FailSafe)
        {
            limitations.Add("受診に数える区分の設定が読めないため、外来（AMB）だけを数えている。設定を確かめてください");
        }

        return (conditions, limitations);
    }

    public static async Task<IResult> ConditionsAsync(CareDb care, CareSourceResolver sources, CareSettingStore settingsStore, CancellationToken ct)
    {
        await care.UnitOfWork.BeginAsync(ct);
        var source = await sources.CurrentAsync(ct);
        var (settings, settingSources) = await settingsStore.ReadExtractionSettingsAsync(ct);
        var lastRun = await care.Db.ExtractionRuns.AsNoTracking().OrderByDescending(r => r.RunAt).FirstOrDefaultAsync(ct);
        var needsCheck = await care.Db.Enrollments.AsNoTracking().CountAsync(e => e.Status == Active && e.LastSourceState != null && e.LastSourceState != "readable", ct);
        await care.UnitOfWork.RollbackAsync(ct);
        var (conditions, limitations) = DescribeConditions(settings, settingSources);
        if (source?.Configuration.Kind == CareSourceConfigurations.ZeroKind)
        {
            // 本体には死亡の記録がまだないので、連携元が本体のときは「連携元で死亡」が起きない（fhir-read-api.md 5.3節、15節の順2）。
            limitations.Add("連携元（本体）には死亡の記録がないため、亡くなった患者も台帳を終えるまで拾われる。亡くなったと分かったら台帳を終えてください");
        }

        return Results.Ok(new
        {
            sourceConfigured = source is not null,

            // 連携元の種類（zero・fixture）。画面は、本体のときだけ［本体で患者を開く］を出す（12.11 の1）。
            sourceKind = source?.Configuration.Kind,
            conditions,
            earlyWindowDays = settings.EarlyWindowDays,
            repickAfterCloseDays = settings.RepickAfterCloseDays,
            visitClasses = settings.VisitClasses.Order(StringComparer.Ordinal).ToArray(),
            limitations,
            lastRun = lastRun is null ? null : RunBody(lastRun, null),
            enrollmentsToCheckCount = needsCheck,
        });
    }

    internal static object RunBody(ExtractionRunRow run, string? notice) => new
    {
        runId = run.Id,
        runAt = run.RunAt,
        asOfDate = CareInput.Iso(run.AsOfDate),
        outcome = run.Outcome,
        overdueDays = run.OverdueDays,
        sinceLastVisitDays = run.SinceLastVisitDays,
        earlyWindowDays = run.EarlyWindowDays,
        repickAfterCloseDays = run.RepickAfterCloseDays,
        failsafeSettingKeys = run.FailsafeSettingKeys,
        visitClasses = run.VisitClasses,
        enrolledCount = run.EnrolledCount,
        createdCount = run.CreatedCount,
        alreadyOpenCount = run.AlreadyOpenCount,
        suppressedCount = run.SuppressedCount,
        unreadableCount = run.UnreadableCount,
        outOfScopeCount = run.OutOfScopeCount,
        notMatchingCount = run.NotMatchingCount,
        notice,
    };

    // ---- 抽出（POST /extraction-runs、GET /extraction-runs/latest） ----

    public static async Task<IResult> ExtractAsync(ExtractionService service, CancellationToken ct) =>
        await service.RunAsync(ct) switch
        {
            ExtractionResult.NotConfigured => CareInput.NotConfigured(),
            ExtractionResult.SourceFailed => CareInput.SourceUnavailable(),
            ExtractionResult.InProgress => CareInput.Problem(StatusCodes.Status409Conflict, "extraction-in-progress", "ほかの職員の抽出が動いています。終わってから一覧を開き直してください"),
            ExtractionResult.Completed completed => Results.Ok(RunBody(completed.Run, completed.Notice)),
            _ => throw new InvalidOperationException(),
        };

    public static async Task<IResult> LatestRunAsync(CareDb care, CancellationToken ct)
    {
        await care.UnitOfWork.BeginAsync(ct);
        var lastRun = await care.Db.ExtractionRuns.AsNoTracking().OrderByDescending(r => r.RunAt).FirstOrDefaultAsync(ct);
        await care.UnitOfWork.RollbackAsync(ct);
        return lastRun is null ? CareInput.NotFound() : Results.Ok(RunBody(lastRun, null));
    }

    // ---- 一覧（GET /tasks） ----

    private sealed record PatientView(object Patient, string? LastVisitDate, object? LastAppointment, string? Phone, IReadOnlyList<AppointmentFact> Appointments);

    /// <summary>
    /// 読めなかった理由（12.11 の8 の unreadableReason）。画面は readable=false のとき、予定・受診・電話番号の値を「ない」と読まず「分かりません」と出す。
    /// </summary>
    private static string UnreadableReason(SourceState state) => state switch
    {
        SourceState.NotFound => "not-found",
        SourceState.Ambiguous => "ambiguous",
        SourceState.Malformed => "malformed",
        SourceState.KeySystemMismatch => "key-system-mismatch",
        SourceState.IdentityMismatch => "identity-mismatch",
        SourceState.IdentityUnconfirmed => "identity-unconfirmed",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "読める状態に読めなかった理由はありません"),
    };

    /// <summary>
    /// 連携元の患者の表示を読む。読めなければ患者番号と読めなかった理由だけ（氏名を出さない。5.3節）。
    /// 患者をちょうど1人読めたら、登録のときに確かめた生年月日（<paramref name="identityBirthDate"/>）と照らし（6.7節の本人の照らし）、
    /// 合わなければ読めないとして、氏名・カナ・生年月日・電話番号・予定・受診を返さない（別の人の情報を出さない。予定・受診はそもそも読まない）。
    /// </summary>
    private static async Task<PatientView> ReadPatientAsync(
        CareSource? source, SourcePatientKey key, DateOnly? identityBirthDate, IReadOnlySet<string> visitClasses, DateOnly today, CancellationToken ct)
    {
        PatientView Fallback(string reason) => new(
            new { patientKey = new { system = key.System, value = key.Value }, readable = false, unreadableReason = reason, name = (string?)null }, null, null, null, []);
        if (source is null)
        {
            return Fallback("source-not-configured");
        }

        if (!string.Equals(source.Configuration.PatientIdentifierSystem, key.System, StringComparison.Ordinal))
        {
            return Fallback(UnreadableReason(SourceState.KeySystemMismatch));
        }

        try
        {
            var lookup = await source.Source.FindPatientAsync(key, ct);
            if (lookup.Patient is not { } patient)
            {
                return Fallback(UnreadableReason(lookup.State));
            }

            var identity = IdentityRules.Check(lookup.State, identityBirthDate, patient.Display.BirthDate);
            if (IdentityRules.IsIdentityFailure(identity))
            {
                return Fallback(UnreadableReason(identity));
            }

            var since = today.AddDays(-ExtractionRules.LookbackDays);
            var appointments = await source.Source.ReadAppointmentsAsync(patient.Handle, since, ct);
            var encounters = await source.Source.ReadEncountersAsync(patient.Handle, since, ct);
            var lastVisit = encounters.Where(e => ExtractionRules.IsCountedEncounter(e, visitClasses)).OrderByDescending(e => e.Start).FirstOrDefault();
            var lastAppointment = appointments.OrderByDescending(a => a.Start).FirstOrDefault();
            var display = patient.Display;
            return new PatientView(
                new
                {
                    patientKey = new { system = key.System, value = key.Value },
                    readable = true,
                    unreadableReason = (string?)null,
                    name = display.Name,
                    kana = display.Kana,
                    birthDate = display.BirthDate is { } birth ? CareInput.Iso(birth) : null,
                    age = display.BirthDate is { } born ? CareDb.Age(born, today) : (int?)null,
                    gender = display.Gender,
                    sourceState = CareCodes.Code(lookup.State),
                },
                lastVisit is null ? null : CareInput.Iso(lastVisit.StartDate),
                lastAppointment is null
                    ? null
                    : new
                    {
                        appointmentRef = lastAppointment.Ref.Value,
                        date = CareInput.Iso(lastAppointment.StartDate),
                        start = CareDb.JapanIso(lastAppointment.Start),
                        status = lastAppointment.State.FhirCode(),
                        // 予定が fulfilled でも、果たした受診がなければ食い違いとして印を出す（6.2節。E2 の S21）
                        fulfilledWithoutVisit = lastAppointment.State == AppointmentState.Fulfilled
                            && !encounters.Any(e => ExtractionRules.IsCountedEncounter(e, visitClasses) && (e.AppointmentSourceIds.Contains(lastAppointment.SourceId) || e.StartDate >= lastAppointment.StartDate)),
                    },
                display.Phone,
                appointments);
        }
        catch (ClinicalSourceReadException)
        {
            return Fallback("source-unavailable");
        }
    }

    private static object TriggerBody(TaskTriggerRow t) => new
    {
        condition = t.ConditionKind,
        basis = t.ReferenceBasis,
        referenceRef = t.ReferenceRef,
        referenceDate = CareInput.Iso(t.ReferenceDate),
        thresholdDays = t.ThresholdDays,
        elapsedDays = t.ElapsedDays,
        asOfDate = CareInput.Iso(t.AsOfDate),
        text = t.ReferenceBasis switch
        {
            "no_visit_in_lookback" => $"{ExtractionRules.LookbackDays}日以内に受診なし（{t.ThresholdDays}日以上の条件）",
            "last_visit" => $"最後の受診（{CareInput.Iso(t.ReferenceDate)}）から{t.ElapsedDays}日（{t.ThresholdDays}日以上の条件）",
            _ => $"予定の日（{CareInput.Iso(t.ReferenceDate)}）から{t.ElapsedDays}日たって受診なし（{t.ThresholdDays}日以上の条件）",
        },
    };

    private static string? MatchStateText(string? state) => state switch
    {
        "no_longer_matching" => "条件に当たらなくなった（先の予定か受診がある）。確かめて閉じてください",
        "out_of_scope" => "管理対象から外れた",
        "unreadable" => "連携元で患者を読めない",
        _ => null,
    };

    private static string SourceStateText(string state) => state switch
    {
        "not_found" => "連携元で患者が見つからない",
        "ambiguous" => "連携元で同じ番号の患者が複数いる",
        "inactive" => "連携元で使われていない記録",
        "deceased" => "連携元で死亡",
        "key_system_mismatch" => "連携元の構成と番号の種類が違う",
        "malformed" => "連携元の患者の記録の形が正しくない",
        "identity_mismatch" => "連携元の患者の生年月日が、登録のときに確かめた日と違う（別の人を指している可能性）",
        "identity_unconfirmed" => "登録のときの本人の確かめの記録がない",
        _ => state,
    };

    public static async Task<IResult> ListAsync(
        string? state, string? assignee, string? from, string? to, CareDb care, CareSourceResolver sources, CareSettingStore settingsStore, IStaffDirectory staff,
        IAuditRecorder audit, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var closedList = state switch
        {
            null or "open" => false,
            "closed" => true,
            _ => (bool?)null,
        };
        if (closedList is null)
        {
            errors["state"] = ["open か closed を指定してください"];
        }

        StaffId? assigneeStaff = null;
        if (assignee is not (null or "me" or "none"))
        {
            if (StaffId.TryParse(assignee, out var parsed))
            {
                assigneeStaff = parsed;
            }
            else
            {
                errors["assignee"] = ["me・none・職員のIDのどれかを指定してください"];
            }
        }

        DateOnly? fromDate = null;
        DateOnly? toDate = null;
        foreach (var (name, text) in new[] { ("from", from), ("to", to) })
        {
            if (text is null)
            {
                continue;
            }

            if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                if (name == "from")
                {
                    fromDate = date;
                }
                else
                {
                    toDate = date;
                }
            }
            else
            {
                errors[name] = ["yyyy-MM-dd で指定してください"];
            }
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var db = care.Db;
        await care.UnitOfWork.BeginAsync(ct);
        var source = await sources.CurrentAsync(ct);
        var (settings, _) = await settingsStore.ReadExtractionSettingsAsync(ct);
        var query = closedList == true ? db.Tasks.AsNoTracking().Where(t => t.Status != Open) : db.Tasks.AsNoTracking().Where(t => t.Status == Open);
        var tasks = await query.OrderBy(t => t.CreatedAt).ThenBy(t => t.Id).ToListAsync(ct);
        tasks = tasks.Where(t =>
        {
            var on = CareDb.JapanDate(closedList == true ? t.ClosedAt ?? t.CreatedAt : t.CreatedAt);
            return (fromDate is null || on >= fromDate) && (toDate is null || on <= toDate);
        }).ToList();

        // 絞り込みの件数は、いつも開いた作業について数える。閉じた作業を読むときも、開いた作業を別に読んで数える
        // （K1 は［閉じた作業］を選んでいる間も、選んでいない絞り込みの件数を出す。12.4。PR #615 の画面の確認の必須5）。
        var openTasks = closedList == true
            ? await db.Tasks.AsNoTracking().Where(t => t.Status == Open).ToListAsync(ct) // 期間（from・to）は閉じた日の範囲なので、開いた作業の件数には当てない（K1 の開いた作業の読みも期間を付けない）
            : tasks;
        var assigneeIds = tasks.Concat(openTasks).Select(t => t.AssigneeStaffId).OfType<StaffId>().Distinct().ToList();
        var assigneeStates = await staff.GetStaffOperationStatesAsync(assigneeIds, Operation.CareTaskHandle, ct);
        var me = care.CurrentStaff;
        bool Unassigned(TaskRow t) => t.AssigneeStaffId is not { } a || !assigneeStates.GetValueOrDefault(a);

        // 絞り込みごとの件数（K1 は選んでいない絞り込みの件数もいつも出す。12.4）。判定は下の assignee=none・me と同じ。
        var counts = new { all = openTasks.Count, unassigned = openTasks.Count(Unassigned), mine = openTasks.Count(t => t.AssigneeStaffId == me) };
        tasks = assignee switch
        {
            "me" => tasks.Where(t => t.AssigneeStaffId == me).ToList(),
            // 担当なしと、担当が無効（いまの医療機関の職員でない・作業を扱う操作を持たない）の作業（CASE-02-R9・S3。6.6節）
            "none" => tasks.Where(Unassigned).ToList(),
            _ when assigneeStaff is { } s => tasks.Where(t => t.AssigneeStaffId == s).ToList(),
            _ => tasks,
        };

        var taskIds = tasks.Select(t => t.Id).ToList();
        var triggers = (await db.TaskTriggers.AsNoTracking().Where(t => taskIds.Contains(t.TaskId)).ToListAsync(ct)).ToLookup(t => t.TaskId);
        var enrollmentIds = tasks.Select(t => t.EnrollmentId).Distinct().ToList();
        var identities = await db.Enrollments.AsNoTracking().Where(e => enrollmentIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.IdentityBirthDate, ct);
        var contacts = (await db.ContactAttempts.AsNoTracking().Where(c => taskIds.Contains(c.TaskId)).ToListAsync(ct)).ToLookup(c => c.TaskId);

        // 閉じた後も条件に当たり続けている患者（6.4節）と、台帳の要確認（6.7節）
        var stillMatching = await db.Enrollments.AsNoTracking()
            .Where(e => e.Status == Active && e.StillMatchingClosedTaskId != null)
            .Join(db.Tasks.AsNoTracking(), e => e.StillMatchingClosedTaskId, t => (Guid?)t.Id, (e, t) => new
            {
                e.Id, e.PatientKeySystem, e.PatientKeyValue, e.IdentityBirthDate, TaskId = t.Id, t.Status, t.Outcome, t.ClosedAt,
            })
            .ToListAsync(ct);
        var needsCheck = await db.Enrollments.AsNoTracking()
            .Where(e => e.Status == Active && e.LastSourceState != null && e.LastSourceState != "readable").OrderBy(e => e.StartedAt).ToListAsync(ct);
        var sinceRuns = needsCheck.Select(e => e.SourceStateSinceRunId).OfType<Guid>().ToList();
        var sinceDates = await db.ExtractionRuns.AsNoTracking().Where(r => sinceRuns.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.AsOfDate, ct);
        var openByKey = (await db.Tasks.AsNoTracking().Where(t => t.Status == Open).Select(t => new { t.Id, t.PatientKeySystem, t.PatientKeyValue }).ToListAsync(ct))
            .ToDictionary(t => (t.PatientKeySystem, t.PatientKeyValue), t => t.Id);
        var names = await staff.GetDisplayNamesAsync(
            assigneeIds.Concat(needsCheck.Select(e => e.PrimaryStaffId).OfType<StaffId>()).Distinct().ToList(), ct);
        var lastRun = await db.ExtractionRuns.AsNoTracking().OrderByDescending(r => r.RunAt).FirstOrDefaultAsync(ct);
        audit.Record(new AuditEvent(AuditAction.CareTasksListed, AuditOutcome.Succeeded));
        await care.UnitOfWork.CommitAsync(ct);

        var today = care.Today();
        var items = new List<object>();
        foreach (var task in tasks)
        {
            var key = SourcePatientKey.FromStored(task.PatientKeySystem, task.PatientKeyValue);
            var view = await ReadPatientAsync(source, key, identities.GetValueOrDefault(task.EnrollmentId), settings.VisitClasses, today, ct);
            var attempts = contacts[task.Id].ToList();
            var retracted = attempts.Where(a => a.EntryKind == "retraction").Select(a => a.EnteredInErrorOf).ToHashSet();
            var counted = attempts.Where(a => a.EntryKind == "attempt" && !retracted.Contains(a.Id)).OrderBy(a => a.AttemptedAt).ThenBy(a => a.RecordedAt).ToList();
            items.Add(new
            {
                taskId = task.Id,
                version = task.Version,
                kind = task.Kind,
                status = task.Status,
                patient = view.Patient,
                triggers = triggers[task.Id].OrderBy(t => t.Seq).Select(TriggerBody).ToList(),
                lastVisitDate = view.LastVisitDate,
                lastAppointment = view.LastAppointment,
                assignee = task.AssigneeStaffId is { } a
                    ? new { staffId = a.Value, displayName = names.GetValueOrDefault(a), valid = assigneeStates.GetValueOrDefault(a), isCurrentUser = a == me }
                    : null,
                contactCount = counted.Count,
                lastContactResult = counted.LastOrDefault()?.Result,
                matchState = task.LastMatchState,
                matchStateText = MatchStateText(task.LastMatchState),
                createdAt = task.CreatedAt,
                closedAt = task.ClosedAt,
                outcome = task.Outcome,
            });
        }

        // 閉じた後も条件に当たり続けている患者の行にも、一覧の行と同じ形の患者の表示を付ける（読めなければ患者IDと理由だけ。12.11 の5）。
        var stillPatients = new List<object>();
        foreach (var s in stillMatching)
        {
            var key = SourcePatientKey.FromStored(s.PatientKeySystem, s.PatientKeyValue);
            stillPatients.Add((await ReadPatientAsync(source, key, s.IdentityBirthDate, settings.VisitClasses, today, ct)).Patient);
        }

        return Results.Ok(new
        {
            items,
            counts,
            stillMatchingAfterClose = stillMatching.Select((s, i) => new
            {
                enrollmentId = s.Id,
                patientKey = new { system = s.PatientKeySystem, value = s.PatientKeyValue },
                patient = stillPatients[i],
                closedTaskId = s.TaskId,
                closedStatus = s.Status,
                closedOutcome = s.Outcome,
                closedAt = s.ClosedAt,
                text = "閉じた後も条件に当たり続けている（同じ事実のまま。拾い直しの日数を使っていないか、まだ満たない）",
            }).ToList(),
            enrollmentsToCheck = needsCheck.Select(e => new
            {
                enrollmentId = e.Id,
                version = e.Version,
                patientKey = new { system = e.PatientKeySystem, value = e.PatientKeyValue },
                state = e.LastSourceState,
                stateText = SourceStateText(e.LastSourceState!),
                sinceDate = e.SourceStateSinceRunId is { } run && sinceDates.TryGetValue(run, out var date) ? CareInput.Iso(date) : null,
                primaryStaff = e.PrimaryStaffId is { } p ? new { staffId = p.Value, displayName = names.GetValueOrDefault(p) } : null,
                startedAt = e.StartedAt, // 登録の開始日（K8 の手がかり。12.7）
                openTaskId = openByKey.TryGetValue((e.PatientKeySystem, e.PatientKeyValue), out var openTask) ? openTask : (Guid?)null,
            }).ToList(),
            lastRun = lastRun is null ? null : RunBody(lastRun, null),
            ranToday = lastRun is not null && lastRun.AsOfDate == today && lastRun.Outcome == "completed",
        });
    }

    // ---- 詳細（GET /tasks/{taskId}） ----

    public static async Task<IResult> DetailAsync(
        Guid taskId, CareDb care, CareSourceResolver sources, CareSettingStore settingsStore, IStaffDirectory staff, IAuditRecorder audit, CancellationToken ct)
    {
        var db = care.Db;
        await care.UnitOfWork.BeginAsync(ct);
        var task = await db.Tasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null)
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return CareInput.NotFound();
        }

        var source = await sources.CurrentAsync(ct);
        var (settings, _) = await settingsStore.ReadExtractionSettingsAsync(ct);
        var triggers = await db.TaskTriggers.AsNoTracking().Where(t => t.TaskId == taskId).OrderBy(t => t.Seq).ToListAsync(ct);
        var enrollment = await db.Enrollments.AsNoTracking().SingleAsync(e => e.Id == task.EnrollmentId, ct);
        var identityBirthDate = enrollment.IdentityBirthDate;
        var assignments = await db.TaskAssignments.AsNoTracking().Where(a => a.TaskId == taskId).OrderBy(a => a.ChangedAt).ThenBy(a => a.Id).ToListAsync(ct);
        var attempts = await db.ContactAttempts.AsNoTracking().Where(c => c.TaskId == taskId).OrderBy(c => c.RecordedAt).ThenBy(c => c.Id).ToListAsync(ct);
        var staffIds = assignments.SelectMany(a => new[] { a.FromStaffId, a.ToStaffId, a.ChangedBy })
            .Concat(attempts.Select(a => (StaffId?)a.RecordedBy)).Append(task.AssigneeStaffId).Append(task.ClosedBy).Append(enrollment.PrimaryStaffId)
            .OfType<StaffId>().Distinct().ToList();
        var names = await staff.GetDisplayNamesAsync(staffIds, ct);
        var assigneeValid = task.AssigneeStaffId is { } current && await staff.CanStaffPerformAsync(current, Operation.CareTaskHandle, ct);
        audit.Record(new AuditEvent(AuditAction.CareTaskViewed, AuditOutcome.Succeeded) { Target = new AuditTarget(AuditTargetType.CareTask, new AuditTargetId(taskId)) });
        await care.UnitOfWork.CommitAsync(ct);

        object? StaffRef(StaffId? id) => id is { } s ? new { staffId = s.Value, displayName = names.GetValueOrDefault(s) } : null;
        var key = SourcePatientKey.FromStored(task.PatientKeySystem, task.PatientKeyValue);
        var today = care.Today();
        var view = await ReadPatientAsync(source, key, identityBirthDate, settings.VisitClasses, today, ct);
        var retractions = attempts.Where(a => a.EntryKind == "retraction").ToDictionary(a => a.EnteredInErrorOf!.Value);
        return Results.Ok(new
        {
            taskId = task.Id,
            version = task.Version,
            kind = task.Kind,
            status = task.Status,
            patient = view.Patient,
            phone = view.Phone,
            triggers = triggers.Select(TriggerBody).ToList(),
            lastVisitDate = view.LastVisitDate,
            lastAppointment = view.LastAppointment,
            appointments = view.Appointments.OrderBy(a => a.Start).Select(a => new
            {
                appointmentRef = a.Ref.Value, date = CareInput.Iso(a.StartDate), start = CareDb.JapanIso(a.Start), status = a.State.FhirCode(), cancelReason = a.CancelReason,
            }).ToList(),
            assignee = task.AssigneeStaffId is { } assigned
                ? new { staffId = assigned.Value, displayName = names.GetValueOrDefault(assigned), valid = assigneeValid, isCurrentUser = assigned == care.CurrentStaff }
                : null,
            assignments = assignments.Select(a => new
            {
                kind = a.Kind, from = StaffRef(a.FromStaffId), to = StaffRef(a.ToStaffId), memo = a.Memo, changedAt = a.ChangedAt, changedBy = StaffRef(a.ChangedBy),
            }).ToList(),
            contacts = attempts.Where(a => a.EntryKind == "attempt").Select(a => new
            {
                attemptId = a.Id,
                attemptedAt = a.AttemptedAt,
                method = a.Method,
                result = a.Result,
                note = a.Note,
                recordedAt = a.RecordedAt,
                recordedBy = StaffRef(a.RecordedBy),
                retraction = retractions.TryGetValue(a.Id, out var r) ? new { reason = r.Note, recordedAt = r.RecordedAt, recordedBy = StaffRef(r.RecordedBy) } : null,
            }).ToList(),
            matchState = task.LastMatchState,
            matchStateText = MatchStateText(task.LastMatchState),
            createdAt = task.CreatedAt,
            outcome = task.Outcome,
            outcomeAppointmentRef = task.OutcomeAppointmentRef,
            cancelReason = task.CancelReason,
            closedAt = task.ClosedAt,
            closedBy = StaffRef(task.ClosedBy),
            closeNote = task.CloseNote,

            // 台帳の登録（12.11 の6）。K6 で台帳も終えるときの版は、いま描いているこの応答の version から取る（12.5 の6）。
            enrollment = new
            {
                enrollmentId = enrollment.Id, version = enrollment.Version, status = enrollment.Status, primaryStaff = StaffRef(enrollment.PrimaryStaffId),
                startedAt = enrollment.StartedAt,
            },

            // サーバーの今日（日本時間）。K6 の予約の候補（今日以後）を画面の時計で決めない。
            serverToday = CareInput.Iso(today),
        });
    }

    // ---- 担当の候補（GET /staff-candidates） ----

    /// <summary>
    /// 担当の候補：この医療機関の、作業を扱える（care.task.handle）職員（12.11 の4）。職員ID・表示名・職種だけを返し、ログインに使う利用者IDは返さない
    /// （PR #581 の申し送り。応答が画面やログに残っても、ログインの手がかりにしない）。
    /// </summary>
    public static async Task<IResult> StaffCandidatesAsync(CareDb care, IStaffDirectory staff, CancellationToken ct)
    {
        await care.UnitOfWork.BeginAsync(ct);
        var rows = await staff.ListStaffWithOperationAsync(Operation.CareTaskHandle, ct);
        await care.UnitOfWork.RollbackAsync(ct);
        return Results.Ok(new
        {
            items = rows.Select(r => new { staffId = r.StaffId.Value, displayName = r.DisplayName, roles = r.Roles, isCurrentUser = r.StaffId == care.CurrentStaff }).ToList(),
        });
    }

    // ---- FHIR の Task の形（GET /tasks/{taskId}/fhir） ----

    public static async Task<IResult> FhirAsync(Guid taskId, CareDb care, IStaffDirectory staff, IAuditRecorder audit, CancellationToken ct)
    {
        await care.UnitOfWork.BeginAsync(ct);
        var task = await care.Db.Tasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null)
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return CareInput.NotFound();
        }

        string? owner = null;
        if (task.AssigneeStaffId is { } assignee)
        {
            owner = (await staff.GetDisplayNamesAsync([assignee], ct)).GetValueOrDefault(assignee);
        }

        audit.Record(new AuditEvent(AuditAction.CareTaskViewed, AuditOutcome.Succeeded) { Target = new AuditTarget(AuditTargetType.CareTask, new AuditTargetId(taskId)) });
        await care.UnitOfWork.CommitAsync(ct);
        var json = CareSupportCodeSystems.ToFhirTaskJson(
            task.Id, CareCodes.Parse<CareTaskKind>(task.Kind), CareCodes.Parse<CareTaskStatus>(task.Status),
            SourcePatientKey.FromStored(task.PatientKeySystem, task.PatientKeyValue), owner, task.CreatedAt);
        return Results.Text(json, "application/fhir+json", System.Text.Encoding.UTF8);
    }
}
