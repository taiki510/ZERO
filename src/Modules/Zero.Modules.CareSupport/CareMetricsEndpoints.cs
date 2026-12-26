using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Zero.CareSupport.Core;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Audit;

namespace Zero.Modules.CareSupport;

/// <summary>
/// 継続管理の指標の集計（docs/specs/care-metrics.md。#558）。care の表だけから、開くたびに数える。連携元も本体も読まず、抽出も動かさず、何も保存しない。
/// 応答は施設全体の数だけで、患者・作業・登録・実行のIDも氏名も返さない（F-27）。
/// </summary>
internal static class CareMetricsEndpoints
{
    private static readonly string Open = CareCodes.Code(CareTaskStatus.Open);
    private static readonly string Active = CareCodes.Code(EnrollmentStatus.Active);

    /// <summary>作業の行と、数えるのに使う値。</summary>
    internal sealed record Counted(TaskRow Row, MetricsTask Facts);

    /// <summary>
    /// 期間の数の元になる作業（開いているか、期間の始まり以後に閉じた作業）を、理由の条件・最初の割当・最初の連絡と一緒に1つの SQL の文で読む（4.2）。
    /// 分けて読むと、間に閉じた作業が二重に数えられうる。集計と、数から降りる一覧が、この1つを使う。
    /// </summary>
    internal static async Task<List<Counted>> ReadTasksAsync(CareSupportDbContext db, MetricsPeriod period, CancellationToken ct)
    {
        var start = period.Start;
        var rows = await db.Tasks.AsNoTracking()
            .Where(t => t.ClosedAt == null || t.ClosedAt >= start)
            .OrderBy(t => t.CreatedAt).ThenBy(t => t.Id)
            .Select(t => new
            {
                Task = t,
                Conditions = db.TaskTriggers.Where(g => g.TaskId == t.Id).Select(g => g.ConditionKind).ToList(),
                AssignedAt = db.TaskAssignments.Where(a => a.TaskId == t.Id).Min(a => (DateTimeOffset?)a.ChangedAt),
                AttemptedAt = db.ContactAttempts
                    .Where(a => a.TaskId == t.Id && a.EntryKind == "attempt" && !db.ContactAttempts.Any(r => r.TaskId == t.Id && r.EnteredInErrorOf == a.Id))
                    .Min(a => a.AttemptedAt),
                ContactRecordedAt = db.ContactAttempts
                    .Where(a => a.TaskId == t.Id && a.EntryKind == "attempt" && !db.ContactAttempts.Any(r => r.TaskId == t.Id && r.EnteredInErrorOf == a.Id))
                    .Min(a => (DateTimeOffset?)a.RecordedAt),
            })
            .ToListAsync(ct);

        return rows.Select(r => new Counted(r.Task, new MetricsTask(
            CareCodes.Parse<CareTaskKind>(r.Task.Kind),
            CareCodes.Parse<CareTaskStatus>(r.Task.Status),
            r.Task.CreatedAt,
            r.Task.ClosedAt,
            r.Task.Outcome is { } outcome ? CareCodes.Parse<TaskOutcome>(outcome) : null,
            r.Task.CancelReason is { } reason ? CareCodes.Parse<TaskCancelReason>(reason) : null,
            r.Conditions.Select(CareCodes.Parse<ConditionKind>).ToList(),
            r.AssignedAt,
            r.AttemptedAt,
            r.ContactRecordedAt))).ToList();
    }

    /// <summary>「閉じた後も残っている患者」の元になる台帳の行（一覧の欄と集計が使う）。</summary>
    internal static IQueryable<EnrollmentRow> StillMatching(CareSupportDbContext db) =>
        db.Enrollments.AsNoTracking().Where(e => e.Status == Active && (e.StillMatchingClosedTaskId != null || e.StillMatchingClosedLabTaskId != null));

    /// <summary>「台帳の要確認」の行（一覧の欄と集計が使う）。</summary>
    internal static IQueryable<EnrollmentRow> NeedsCheck(CareSupportDbContext db) =>
        db.Enrollments.AsNoTracking().Where(e => e.Status == Active && e.LastSourceState != null && e.LastSourceState != "readable");

    /// <summary>`GET /tasks` の集計の数の絞り込み（6.2）。誤った指定は、黙って無視せず 400 にする。</summary>
    internal sealed record MetricQuery(TaskMetricSelector Selector, MetricsPeriod Period, string? Breakdown);

    internal static MetricQuery? ParseMetricQuery(
        string metric, string? breakdown, string? state, string? assignee, string? kind, string? from, string? to, DateOnly today, Dictionary<string, string[]> errors)
    {
        if (state is not null)
        {
            errors["state"] = ["metric と一緒には使えません"];
        }

        if (assignee is not null)
        {
            errors["assignee"] = ["metric と一緒には使えません"];
        }

        CareTaskKind taskKind = default;
        if (!CareCodes.TryParse(kind, out taskKind))
        {
            errors["kind"] = ["metric には作業の種類が必要です"];
        }

        var period = ParsePeriod(from, to, today, required: true, errors);
        if (!CareCodes.TryParse<TaskMetric>(metric, out var code))
        {
            errors["metric"] = ["集計の数の種類を指定してください"];
        }

        if (errors.Count > 0 || period is null)
        {
            return null;
        }

        var selector = new TaskMetricSelector(code, taskKind);
        if (breakdown is not null)
        {
            var parsed = WithBreakdown(selector, breakdown);
            if (parsed is null)
            {
                errors["breakdown"] = ["この数と作業の種類で使える内訳を指定してください"];
                return null;
            }

            selector = parsed;
        }

        return new MetricQuery(selector, period, breakdown);
    }

    private static TaskMetricSelector? WithBreakdown(TaskMetricSelector selector, string breakdown)
    {
        switch (selector.Metric)
        {
            case TaskMetric.Created:
                var conditions = new List<ConditionKind>();
                foreach (var part in breakdown.Split(','))
                {
                    if (!CareCodes.TryParse<ConditionKind>(part, out var condition) || !MetricsRules.ConditionsOf(selector.Kind).Contains(condition))
                    {
                        return null;
                    }

                    conditions.Add(condition);
                }

                // 応答の並びのまま（定義の順で、重なりなし）だけを受け付ける。
                return conditions.SequenceEqual(MetricsRules.ConditionSet(conditions)) ? selector with { Conditions = conditions } : null;
            case TaskMetric.Done:
                return CareCodes.TryParse<TaskOutcome>(breakdown, out var outcome) && MetricsRules.OutcomesOf(selector.Kind).Contains(outcome)
                    ? selector with { Outcome = outcome }
                    : null;
            case TaskMetric.Cancelled:
                return CareCodes.TryParse<TaskCancelReason>(breakdown, out var reason) ? selector with { CancelReason = reason } : null;
            default:
                return null;
        }
    }

    /// <summary>期間の引数（5.1）。集計と一覧の絞り込みが同じ決まりを使う。両方省けるのは集計だけで、前の月になる。</summary>
    private static MetricsPeriod? ParsePeriod(string? from, string? to, DateOnly today, bool required, Dictionary<string, string[]> errors)
    {
        if (from is null && to is null && !required)
        {
            return MetricsPeriod.PreviousMonth(today);
        }

        DateOnly? Parse(string name, string? text)
        {
            if (text is null)
            {
                errors[name] = ["from と to は両方指定してください"];
                return null;
            }

            if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                return date;
            }

            errors[name] = ["yyyy-MM-dd で指定してください"];
            return null;
        }

        var start = Parse("from", from);
        var end = Parse("to", to);
        if (start is not { } f || end is not { } t)
        {
            return null;
        }

        if (!MetricsPeriod.TryCreate(f, t, today, out var period, out var error))
        {
            errors[error.Field] = [error.Message];
            return null;
        }

        return period;
    }

    // ---- 集計（GET /metrics） ----

    public static async Task<IResult> MetricsAsync(
        string? from, string? to, CareDb care, IStaffDirectory staff, IAuditRecorder audit, CancellationToken ct)
    {
        var today = care.Today();
        var errors = new Dictionary<string, string[]>();
        var period = ParsePeriod(from, to, today, required: false, errors);
        if (period is null)
        {
            return Results.ValidationProblem(errors);
        }

        var db = care.Db;
        await care.UnitOfWork.BeginAsync(ct);
        var computedAt = care.Now();
        var tasks = await ReadTasksAsync(db, period, ct);
        var enrollments = await db.Enrollments.AsNoTracking()
            .Select(e => new { e.StartedAt, e.EndedAt, e.EndReason })
            .ToListAsync(ct);
        var stillMatching = await StillMatching(db).Select(e => new { e.StillMatchingClosedTaskId, e.StillMatchingClosedLabTaskId }).ToListAsync(ct);
        var needsCheckCount = await NeedsCheck(db).CountAsync(ct);
        var runs = (await db.ExtractionRuns.AsNoTracking().OrderBy(r => r.RunAt).ToListAsync(ct)).Select(RunOf).ToList();

        var open = tasks.Where(t => t.Row.Status == Open).ToList();
        var assigneeIds = open.Select(t => t.Row.AssigneeStaffId).OfType<StaffId>().Distinct().ToList();
        var states = await staff.GetStaffOperationStatesAsync(assigneeIds, Operation.CareTaskHandle, ct);
        var validIds = assigneeIds.Where(a => states.GetValueOrDefault(a)).ToList();
        var names = await staff.GetDisplayNamesAsync(validIds, ct);
        var me = care.CurrentStaff;

        audit.Record(new AuditEvent(AuditAction.CareMetricsViewed, AuditOutcome.Succeeded));
        await care.UnitOfWork.CommitAsync(ct);

        var facts = tasks.Select(t => t.Facts).ToList();
        var runsInPeriod = MetricsRules.RunsIn(runs, period);
        var history = MetricsRules.Conditions(runs, period);
        var lastBeforeEnd = runs.LastOrDefault(r => r.Effective && r.RunAt < period.End);
        var ledger = MetricsRules.Enrollments(
            enrollments.Select(e => new MetricsEnrollment(e.StartedAt, e.EndedAt, e.EndReason is { } reason ? CareCodes.Parse<EnrollmentEndReason>(reason) : null)).ToList(),
            period);
        var lastRun = runs.LastOrDefault();
        var lastEffective = runs.LastOrDefault(r => r.Effective);
        var kinds = Enum.GetValues<CareTaskKind>();
        bool Unassigned(Counted t) => t.Row.AssigneeStaffId is not { } a || !states.GetValueOrDefault(a);
        DateTimeOffset? LastSearched(CareTaskKind kind) => runs.LastOrDefault(r => MetricsRules.Searched(r, kind))?.RunAt;

        return Results.Ok(new
        {
            period = new { from = CareInput.Iso(period.From), to = CareInput.Iso(period.To), endsToday = period.To == today },
            computedAt,
            enrollments = new
            {
                activeAtEnd = ledger.ActiveAtEnd,
                started = ledger.Started,
                ended = new
                {
                    total = ledger.EndedByReason.Sum(r => r.Count),
                    byReason = ledger.EndedByReason.Select(r => new { reason = CareCodes.Code(r.Reason), count = r.Count }).ToList(),
                },
                toCheckAtLastRun = lastBeforeEnd is null ? null : new { count = lastBeforeEnd.UnreadableCount + lastBeforeEnd.OutOfScopeCount, asOfDate = CareInput.Iso(lastBeforeEnd.AsOfDate) },
            },
            runs = new
            {
                completed = runsInPeriod.Count(r => r.Effective),
                noCondition = runsInPeriod.Count(r => MetricsRules.ResultOf(r) == RunResult.NoCondition),
                sourceFailed = runsInPeriod.Count(r => !r.Completed),
                daysCompleted = runsInPeriod.Where(r => r.Effective).Select(r => r.AsOfDate).Distinct().Count(),
                lastRunAt = runsInPeriod.Count == 0 ? (DateTimeOffset?)null : runsInPeriod[^1].RunAt,
                lastCompletedAt = runsInPeriod.LastOrDefault(r => r.Effective)?.RunAt,
            },
            conditions = new
            {
                before = ValuesBody(history.Before),
                changes = history.Changes.Select(ValuesBody).ToList(),
                atEnd = ValuesBody(history.AtEnd),
            },
            tasks = kinds.Select(k => KindBody(MetricsRules.Summarize(k, facts, runs, period))).ToList(),
            now = new
            {
                lastRun = lastRun is null ? null : new { runAt = lastRun.RunAt, result = CareCodes.Code(MetricsRules.ResultOf(lastRun)) },
                tasks = kinds.Select(k =>
                {
                    var ofKind = open.Where(t => t.Facts.Kind == k).ToList();
                    var searched = LastSearched(k);
                    return new
                    {
                        kind = CareCodes.Code(k),
                        open = ofKind.Count,
                        unassigned = ofKind.Count(Unassigned),
                        stillMatchingAfterClose = searched is null ? (int?)null : stillMatching.Count(e =>
                            (k == CareTaskKind.MissedLabFollowUp ? e.StillMatchingClosedLabTaskId : e.StillMatchingClosedTaskId) is not null),
                        lastCompletedAt = searched,
                    };
                }).ToList(),

                // 配分のための表で、表示名の順。数の多い順にしない（職員の順位に見えるため。REQ-811 の3）。
                byAssignee = validIds
                    .OrderBy(a => names.GetValueOrDefault(a), StringComparer.Ordinal).ThenBy(a => a.Value)
                    .Select(a => new
                    {
                        staffId = a.Value,
                        displayName = names.GetValueOrDefault(a),
                        isCurrentUser = a == me,
                        tasks = kinds.Select(k => new { kind = CareCodes.Code(k), open = open.Count(t => t.Row.AssigneeStaffId == a && t.Facts.Kind == k) }).ToList(),
                    }).ToList(),
                enrollmentsToCheck = lastEffective is null ? null : new { count = needsCheckCount, lastCompletedAt = lastEffective.RunAt },
            },
        });
    }

    private static MetricsRun RunOf(ExtractionRunRow run)
    {
        var unreadable = new List<ConditionKind>();
        foreach (var (key, condition) in new[]
        {
            (CareSettingKeys.OverdueDays, ConditionKind.AppointmentOverdue),
            (CareSettingKeys.SinceLastVisitDays, ConditionKind.SinceLastVisit),
            (CareSettingKeys.LabOverdueDays, ConditionKind.LabOrderWithoutResult),
            (CareSettingKeys.NextVisitOverdueDays, ConditionKind.NextVisitUnbooked),
        })
        {
            if (run.FailsafeSettingKeys.Contains(key, StringComparer.Ordinal))
            {
                unreadable.Add(condition);
            }
        }

        return new MetricsRun(
            run.RunAt, run.AsOfDate, run.Outcome == "completed",
            new ConditionValues(
                run.OverdueDays, run.SinceLastVisitDays, run.LabOverdueDays, run.NextVisitOverdueDays, run.EarlyWindowDays, run.RepickAfterCloseDays,
                run.VisitClasses, run.FailsafeSettingKeys),
            unreadable, run.UnreadableCount, run.OutOfScopeCount);
    }

    private static object? ValuesBody(MetricsRun? run) => run is null ? null : new
    {
        runAt = run.RunAt,
        asOfDate = CareInput.Iso(run.AsOfDate),
        values = new
        {
            overdueDays = run.Values.OverdueDays,
            sinceLastVisitDays = run.Values.SinceLastVisitDays,
            labOverdueDays = run.Values.LabOverdueDays,
            nextVisitOverdueDays = run.Values.NextVisitOverdueDays,
            earlyWindowDays = run.Values.EarlyWindowDays,
            repickAfterCloseDays = run.Values.RepickAfterCloseDays,
            visitClasses = run.Values.VisitClasses.Order(StringComparer.Ordinal).ToList(),
            failsafeSettingKeys = run.Values.FailsafeSettingKeys.Order(StringComparer.Ordinal).ToList(),
        },
    };

    private static object Stats(DayStats s, int? none = null) => none is { } n
        ? new { count = s.Count, none = n, median = s.Median, max = s.Max }
        : new { count = s.Count, median = s.Median, max = s.Max };

    private static object KindBody(KindSummary s) => new
    {
        kind = CareCodes.Code(s.Kind),
        search = new
        {
            completed = s.Search.Completed,
            daysCompleted = s.Search.DaysCompleted,
            settingUnreadable = s.Search.SettingUnreadable,
            notInUse = s.Search.NotInUse,
            lastCompletedAt = s.Search.LastCompletedAt,
        },
        created = new
        {
            total = s.CreatedTotal,
            byConditions = s.CreatedByConditions.Select(g => new { conditions = g.Conditions.Select(c => CareCodes.Code(c)).ToList(), count = g.Count }).ToList(),
        },
        openAtEnd = s.OpenAtEnd,
        neverAssignedAtEnd = s.NeverAssignedAtEnd,
        neverContactedAtEnd = s.NeverContactedAtEnd,
        openAgeDays = Stats(s.OpenAgeDays),
        done = new
        {
            total = s.DoneByOutcome.Sum(o => o.Count),
            byOutcome = s.DoneByOutcome.Select(o => new { outcome = CareCodes.Code(o.Outcome), count = o.Count }).ToList(),
        },
        cancelled = new
        {
            total = s.CancelledByReason.Sum(r => r.Count),
            byReason = s.CancelledByReason.Select(r => new { reason = CareCodes.Code(r.Reason), count = r.Count }).ToList(),
        },
        daysToFirstAssignment = Stats(s.DaysToFirstAssignment, s.NoAssignment),
        daysToFirstContact = Stats(s.DaysToFirstContact, s.NoContact),
        daysToClose = Stats(s.DaysToClose),
    };
}
