namespace Zero.CareSupport.Core;

/// <summary>集計の期間（日本時間の日付。両端を含む。docs/specs/care-metrics.md 5.1）。<see cref="Start"/> 以上 <see cref="End"/> 未満。</summary>
public sealed record MetricsPeriod
{
    public static readonly DateOnly Earliest = new(2000, 1, 1);
    public const int MaxDays = 366;

    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    private MetricsPeriod(DateOnly from, DateOnly to)
    {
        From = from;
        To = to;
        Start = StartOf(from);
        End = StartOf(to.AddDays(1));
    }

    public DateOnly From { get; }

    public DateOnly To { get; }

    public DateTimeOffset Start { get; }

    public DateTimeOffset End { get; }

    private static DateTimeOffset StartOf(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, Tokyo.GetUtcOffset(local)).ToUniversalTime();
    }

    public static DateOnly JapanDate(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, Tokyo).DateTime);

    /// <summary>前の月（両方を省いたとき）。</summary>
    public static MetricsPeriod PreviousMonth(DateOnly today)
    {
        var first = new DateOnly(today.Year, today.Month, 1);
        return new MetricsPeriod(first.AddMonths(-1), first.AddDays(-1));
    }

    /// <summary>受け付ける期間だけを作る。受け付けないときは、どの項目（from・to）の誤りかと理由。</summary>
    public static bool TryCreate(DateOnly from, DateOnly to, DateOnly today, out MetricsPeriod? period, out (string Field, string Message) error)
    {
        period = null;
        error = default;
        if (from < Earliest)
        {
            error = ("from", "2000-01-01 以後を指定してください");
        }
        else if (to > today)
        {
            error = ("to", "今日までの日を指定してください");
        }
        else if (from > to)
        {
            error = ("to", "from と同じか後の日を指定してください");
        }
        else if (to.DayNumber - from.DayNumber + 1 > MaxDays)
        {
            error = ("to", $"期間は{MaxDays}日以内にしてください");
        }
        else
        {
            period = new MetricsPeriod(from, to);
            return true;
        }

        return false;
    }
}

/// <summary>集計の数のうち、作業の一覧に降りられるもの（6.2）。</summary>
public enum TaskMetric
{
    Created,
    OpenAtEnd,
    NeverAssignedAtEnd,
    NeverContactedAtEnd,
    Done,
    Cancelled,
}

/// <summary>1つの数の指定（数の種類・作業の種類・内訳）。内訳は、なければ null。</summary>
public sealed record TaskMetricSelector(TaskMetric Metric, CareTaskKind Kind, IReadOnlyList<ConditionKind>? Conditions = null, TaskOutcome? Outcome = null, TaskCancelReason? CancelReason = null);

/// <summary>作業1件の、数えるのに使う値。</summary>
/// <param name="Conditions">理由の条件（重なりを含んでよい）。</param>
/// <param name="FirstAssignedAt">最初の割当（自動を含む）の時刻。</param>
/// <param name="FirstContactAttemptedAt">誤記の印のない最初の連絡の、試みた日時。</param>
/// <param name="FirstContactRecordedAt">誤記の印のない連絡を最初に記録した時刻。</param>
public sealed record MetricsTask(
    CareTaskKind Kind,
    CareTaskStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ClosedAt,
    TaskOutcome? Outcome,
    TaskCancelReason? CancelReason,
    IReadOnlyList<ConditionKind> Conditions,
    DateTimeOffset? FirstAssignedAt,
    DateTimeOffset? FirstContactAttemptedAt,
    DateTimeOffset? FirstContactRecordedAt);

/// <summary>使っていた条件の値の組（抽出の実行に残った写し。5.4）。</summary>
public sealed record ConditionValues(
    int? OverdueDays,
    int? SinceLastVisitDays,
    int? LabOverdueDays,
    int? NextVisitOverdueDays,
    int? EarlyWindowDays,
    int? RepickAfterCloseDays,
    IReadOnlyList<string> VisitClasses,
    IReadOnlyList<string> FailsafeSettingKeys)
{
    public bool SameAs(ConditionValues other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return OverdueDays == other.OverdueDays && SinceLastVisitDays == other.SinceLastVisitDays && LabOverdueDays == other.LabOverdueDays
            && NextVisitOverdueDays == other.NextVisitOverdueDays && EarlyWindowDays == other.EarlyWindowDays && RepickAfterCloseDays == other.RepickAfterCloseDays
            && VisitClasses.Order(StringComparer.Ordinal).SequenceEqual(other.VisitClasses.Order(StringComparer.Ordinal), StringComparer.Ordinal)
            && FailsafeSettingKeys.Order(StringComparer.Ordinal).SequenceEqual(other.FailsafeSettingKeys.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }
}

/// <summary>抽出の実行1件の、数えるのに使う値。</summary>
/// <param name="UnreadableConditions">設定が読めなかった条件。</param>
public sealed record MetricsRun(
    DateTimeOffset RunAt, DateOnly AsOfDate, bool Completed, ConditionValues Values, IReadOnlyList<ConditionKind> UnreadableConditions, int UnreadableCount, int OutOfScopeCount)
{
    /// <summary>有効な抽出（完了し、条件を1つ以上使った）。条件を使わない実行は台帳を読まないので、件数がどれも0になる（5.3）。</summary>
    public bool Effective => Completed && (MetricsRules.Searched(this, CareTaskKind.MissedVisitFollowUp) || MetricsRules.Searched(this, CareTaskKind.MissedLabFollowUp));
}

public enum RunResult
{
    Completed,
    NoCondition,
    SourceFailed,
}

/// <summary>日数の件数・中央値・最大。件数が0なら中央値も最大も null（0日と分ける）。</summary>
public sealed record DayStats(int Count, decimal? Median, int? Max)
{
    public static DayStats Of(IEnumerable<int> days)
    {
        var sorted = days.Order().ToList();
        if (sorted.Count == 0)
        {
            return new DayStats(0, null, null);
        }

        var middle = sorted.Count / 2;
        var median = sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2m;
        return new DayStats(sorted.Count, median, sorted[^1]);
    }
}

public sealed record SearchSummary(int Completed, int DaysCompleted, int SettingUnreadable, int NotInUse, DateTimeOffset? LastCompletedAt);

public sealed record ConditionGroup(IReadOnlyList<ConditionKind> Conditions, int Count);

public sealed record KindSummary(
    CareTaskKind Kind,
    SearchSummary Search,
    int CreatedTotal,
    IReadOnlyList<ConditionGroup> CreatedByConditions,
    int OpenAtEnd,
    int NeverAssignedAtEnd,
    int NeverContactedAtEnd,
    DayStats OpenAgeDays,
    IReadOnlyList<(TaskOutcome Outcome, int Count)> DoneByOutcome,
    IReadOnlyList<(TaskCancelReason Reason, int Count)> CancelledByReason,
    DayStats DaysToFirstAssignment,
    int NoAssignment,
    DayStats DaysToFirstContact,
    int NoContact,
    DayStats DaysToClose);

public sealed record ConditionHistory(MetricsRun? Before, IReadOnlyList<MetricsRun> Changes, MetricsRun? AtEnd);

/// <summary>台帳の登録1件の、数えるのに使う値。</summary>
public sealed record MetricsEnrollment(DateTimeOffset StartedAt, DateTimeOffset? EndedAt, EnrollmentEndReason? EndReason);

public sealed record EnrollmentSummary(int ActiveAtEnd, int Started, IReadOnlyList<(EnrollmentEndReason Reason, int Count)> EndedByReason);

/// <summary>
/// 継続管理の指標の数え方のすべて（docs/specs/care-metrics.md 5節）。DB も時計も参照しない。
/// 作業を数える側と、数から一覧に降りる側は、同じ <see cref="Includes"/> を使う（数と一覧が食い違わないように。6.2）。
/// </summary>
public static class MetricsRules
{
    private static readonly ConditionKind[] VisitConditions = [ConditionKind.AppointmentOverdue, ConditionKind.SinceLastVisit, ConditionKind.NextVisitUnbooked];
    private static readonly ConditionKind[] LabConditions = [ConditionKind.LabOrderWithoutResult];

    public static IReadOnlyList<ConditionKind> ConditionsOf(CareTaskKind kind) => kind switch
    {
        CareTaskKind.MissedVisitFollowUp => VisitConditions,
        CareTaskKind.MissedLabFollowUp => LabConditions,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>その種類で使える閉じ方（DB の ck_task_outcome_kind と同じ組）。</summary>
    public static IReadOnlyList<TaskOutcome> OutcomesOf(CareTaskKind kind) =>
        [.. Enum.GetValues<TaskOutcome>().Where(o => (o != TaskOutcome.LabResolved || kind == CareTaskKind.MissedLabFollowUp)
            && (o != TaskOutcome.VisitConfirmed || kind == CareTaskKind.MissedVisitFollowUp))];

    /// <summary>理由の条件の組（重なりを除き、定義の順）。</summary>
    public static IReadOnlyList<ConditionKind> ConditionSet(IEnumerable<ConditionKind> conditions) => [.. conditions.Distinct().Order()];

    /// <summary>この作業は、この数に入るか（5.3）。</summary>
    public static bool Includes(TaskMetricSelector selector, MetricsTask task, MetricsPeriod period)
    {
        ArgumentNullException.ThrowIfNull(selector);
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(period);
        if (task.Kind != selector.Kind)
        {
            return false;
        }

        bool InPeriod(DateTimeOffset? at) => at is { } value && value >= period.Start && value < period.End;
        var openAtEnd = task.CreatedAt < period.End && (task.Status == CareTaskStatus.Open || task.ClosedAt >= period.End);
        return selector.Metric switch
        {
            TaskMetric.Created => InPeriod(task.CreatedAt) && (selector.Conditions is null || ConditionSet(task.Conditions).SequenceEqual(selector.Conditions)),
            TaskMetric.OpenAtEnd => openAtEnd,
            TaskMetric.NeverAssignedAtEnd => openAtEnd && !(task.FirstAssignedAt < period.End),
            // 記録した時刻で切る（終わった後に遡って記録した連絡で、過ぎた期間の数が変わらないように。多く数える側に倒れる）。
            TaskMetric.NeverContactedAtEnd => openAtEnd && !(task.FirstContactRecordedAt < period.End),
            TaskMetric.Done => task.Status == CareTaskStatus.Done && InPeriod(task.ClosedAt) && (selector.Outcome is null || task.Outcome == selector.Outcome),
            TaskMetric.Cancelled => task.Status == CareTaskStatus.Cancelled && InPeriod(task.ClosedAt) && (selector.CancelReason is null || task.CancelReason == selector.CancelReason),
            _ => throw new ArgumentOutOfRangeException(nameof(selector)),
        };
    }

    /// <summary>その実行は、この種類を探したか（完了し、その種類の条件の日数の1つ以上がある。抽出の条件の分け方と同じ。5.3）。</summary>
    public static bool Searched(MetricsRun run, CareTaskKind kind)
    {
        ArgumentNullException.ThrowIfNull(run);
        var v = run.Values;
        return run.Completed && kind switch
        {
            CareTaskKind.MissedVisitFollowUp => v.OverdueDays is not null || v.SinceLastVisitDays is not null || v.NextVisitOverdueDays is not null,
            CareTaskKind.MissedLabFollowUp => v.LabOverdueDays is not null,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }

    public static RunResult ResultOf(MetricsRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return !run.Completed ? RunResult.SourceFailed : run.Effective ? RunResult.Completed : RunResult.NoCondition;
    }

    private static SearchSummary Search(IReadOnlyList<MetricsRun> inPeriod, CareTaskKind kind)
    {
        var searched = inPeriod.Where(r => Searched(r, kind)).ToList();
        var others = inPeriod.Where(r => r.Completed && !Searched(r, kind)).ToList();
        var unreadable = others.Count(r => r.UnreadableConditions.Any(c => ConditionsOf(kind).Contains(c)));
        return new SearchSummary(
            searched.Count, searched.Select(r => r.AsOfDate).Distinct().Count(), unreadable, others.Count - unreadable,
            searched.Count == 0 ? null : searched.Max(r => r.RunAt));
    }

    public static IReadOnlyList<MetricsRun> RunsIn(IEnumerable<MetricsRun> runs, MetricsPeriod period) =>
        [.. runs.Where(r => r.RunAt >= period.Start && r.RunAt < period.End).OrderBy(r => r.RunAt)];

    /// <summary>台帳の数（登録の件数で、人数ではない。5.3）。</summary>
    public static EnrollmentSummary Enrollments(IReadOnlyList<MetricsEnrollment> enrollments, MetricsPeriod period)
    {
        ArgumentNullException.ThrowIfNull(enrollments);
        ArgumentNullException.ThrowIfNull(period);
        var ended = enrollments.Where(e => e.EndedAt >= period.Start && e.EndedAt < period.End).ToList();
        return new EnrollmentSummary(
            enrollments.Count(e => e.StartedAt < period.End && !(e.EndedAt < period.End)),
            enrollments.Count(e => e.StartedAt >= period.Start && e.StartedAt < period.End),
            [.. Enum.GetValues<EnrollmentEndReason>().Select(r => (r, ended.Count(e => e.EndReason == r)))]);
    }

    public static KindSummary Summarize(CareTaskKind kind, IReadOnlyList<MetricsTask> tasks, IReadOnlyList<MetricsRun> runs, MetricsPeriod period)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        List<MetricsTask> Of(TaskMetric metric) => [.. tasks.Where(t => Includes(new TaskMetricSelector(metric, kind), t, period))];
        var created = Of(TaskMetric.Created);
        var openAtEnd = Of(TaskMetric.OpenAtEnd);
        var done = Of(TaskMetric.Done);
        var cancelled = Of(TaskMetric.Cancelled);
        var groups = created.GroupBy(t => string.Join(",", ConditionSet(t.Conditions).Select(c => CareCodes.Code(c))), StringComparer.Ordinal)
            .Select(g => new ConditionGroup(ConditionSet(g.First().Conditions), g.Count()))
            .OrderBy(g => g.Conditions.Count).ThenBy(g => string.Concat(g.Conditions.Select(c => (char)('a' + (int)c))), StringComparer.Ordinal)
            .ToList();

        static int Days(DateTimeOffset from, DateTimeOffset to) => Math.Max(0, MetricsPeriod.JapanDate(to).DayNumber - MetricsPeriod.JapanDate(from).DayNumber);
        var assigned = done.Where(t => t.FirstAssignedAt is not null).Select(t => Days(t.CreatedAt, t.FirstAssignedAt!.Value)).ToList();
        var contacted = done.Where(t => t.FirstContactAttemptedAt is not null).Select(t => Days(t.CreatedAt, t.FirstContactAttemptedAt!.Value)).ToList();

        return new KindSummary(
            kind,
            Search(RunsIn(runs, period), kind),
            created.Count,
            groups,
            openAtEnd.Count,
            Of(TaskMetric.NeverAssignedAtEnd).Count,
            Of(TaskMetric.NeverContactedAtEnd).Count,
            DayStats.Of(openAtEnd.Select(t => Math.Max(0, period.To.DayNumber - MetricsPeriod.JapanDate(t.CreatedAt).DayNumber))),
            [.. OutcomesOf(kind).Select(o => (o, done.Count(t => t.Outcome == o)))],
            [.. Enum.GetValues<TaskCancelReason>().Select(r => (r, cancelled.Count(t => t.CancelReason == r)))],
            DayStats.Of(assigned),
            done.Count - assigned.Count,
            DayStats.Of(contacted),
            done.Count - contacted.Count,
            DayStats.Of(done.Select(t => Days(t.CreatedAt, t.ClosedAt!.Value))));
    }

    /// <summary>
    /// 使っていた条件（5.4）。完了した実行だけを見る。期間の最初の実行は、期間の前の最後の値と同じでも <see cref="ConditionHistory.Changes"/> に入れる。
    /// </summary>
    public static ConditionHistory Conditions(IEnumerable<MetricsRun> runs, MetricsPeriod period)
    {
        ArgumentNullException.ThrowIfNull(period);
        var completed = runs.Where(r => r.Completed && r.RunAt < period.End).OrderBy(r => r.RunAt).ToList();
        var before = completed.LastOrDefault(r => r.RunAt < period.Start);
        var inPeriod = completed.Where(r => r.RunAt >= period.Start).ToList();
        var changes = inPeriod.Where((r, i) => i == 0 || !r.Values.SameAs(inPeriod[i - 1].Values)).ToList();
        return new ConditionHistory(before, changes, inPeriod.LastOrDefault());
    }
}
