using Zero.CareSupport.Core;

namespace Zero.Api.Tests.CareSupport;

/// <summary>継続管理の指標の数え方（#558、REQ-811。docs/specs/care-metrics.md 5節）。DB を使わずに、境目と条件の分け方を確かめる。</summary>
[Trait("Req", "REQ-811")]
public sealed class Issue558MetricsRulesTests
{
    private static readonly DateOnly Today = new(2027, 1, 15);
    private const CareTaskKind Visit = CareTaskKind.MissedVisitFollowUp;
    private const CareTaskKind Lab = CareTaskKind.MissedLabFollowUp;

    private static MetricsPeriod Period(DateOnly from, DateOnly to)
    {
        Assert.True(MetricsPeriod.TryCreate(from, to, Today, out var period, out _));
        return period!;
    }

    private static readonly MetricsPeriod November = Period(new(2026, 11, 1), new(2026, 11, 30));

    private static DateTimeOffset Jst(int year, int month, int day, int hour = 0, int minute = 0, int second = 0) =>
        new(year, month, day, hour, minute, second, TimeSpan.FromHours(9));

    private static MetricsTask Task(DateTimeOffset created, DateTimeOffset? closed = null, CareTaskStatus status = CareTaskStatus.Open,
        CareTaskKind kind = Visit, TaskOutcome? outcome = null, DateTimeOffset? assigned = null, DateTimeOffset? attempted = null,
        DateTimeOffset? recorded = null, params ConditionKind[] conditions) =>
        new(kind, status, created, closed, outcome, status == CareTaskStatus.Cancelled ? TaskCancelReason.CreatedInError : null,
            conditions.Length == 0 ? [ConditionKind.SinceLastVisit] : conditions, assigned, attempted, recorded);

    private static bool In(TaskMetric metric, MetricsTask task, MetricsPeriod? period = null) =>
        MetricsRules.Includes(new TaskMetricSelector(metric, task.Kind), task, period ?? November);

    [Fact]
    public void MT2_期間は日本時間の日付で切る()
    {
        var first = Task(Jst(2026, 11, 1));
        var before = Task(Jst(2026, 10, 31, 23, 59, 59));
        var last = Task(Jst(2026, 11, 30, 23, 59, 59));
        var after = Task(Jst(2026, 12, 1));
        Assert.True(In(TaskMetric.Created, first));
        Assert.False(In(TaskMetric.Created, before));
        Assert.True(In(TaskMetric.Created, last));
        Assert.False(In(TaskMetric.Created, after));
        Assert.Equal(new DateOnly(2026, 12, 1), MetricsPeriod.PreviousMonth(new DateOnly(2027, 1, 1)).From);
        Assert.Equal(new DateOnly(2026, 12, 31), MetricsPeriod.PreviousMonth(new DateOnly(2027, 1, 1)).To);
    }

    [Theory]
    [InlineData("1999-12-31", "2000-01-10", "from")]
    [InlineData("2027-01-01", "2027-01-16", "to")]
    [InlineData("2026-11-02", "2026-11-01", "to")]
    [InlineData("2025-01-01", "2026-01-02", "to")]
    public void MT9_受け付けない期間(string from, string to, string field)
    {
        Assert.False(MetricsPeriod.TryCreate(DateOnly.Parse(from, System.Globalization.CultureInfo.InvariantCulture),
            DateOnly.Parse(to, System.Globalization.CultureInfo.InvariantCulture), Today, out _, out var error));
        Assert.Equal(field, error.Field);
    }

    [Fact]
    public void MT3_期間の終わりの数は_後の割当_連絡_閉じるで変わらない()
    {
        var task = Task(Jst(2026, 11, 5), closed: Jst(2026, 12, 3), status: CareTaskStatus.Done, outcome: TaskOutcome.Other,
            assigned: Jst(2026, 12, 1), attempted: Jst(2026, 11, 20), recorded: Jst(2026, 12, 2));
        Assert.True(In(TaskMetric.OpenAtEnd, task));
        Assert.True(In(TaskMetric.NeverAssignedAtEnd, task));
        // 期間の中の日時の連絡でも、記録が終わりの後なら、その時点では「試みがない」。
        Assert.True(In(TaskMetric.NeverContactedAtEnd, task));
        Assert.False(In(TaskMetric.Done, task));
        Assert.False(In(TaskMetric.NeverContactedAtEnd, task with { FirstContactRecordedAt = Jst(2026, 11, 20) }));
    }

    [Fact]
    public void MT5_中央値と最大は件数が0なら値なし()
    {
        Assert.Equal(new DayStats(0, null, null), DayStats.Of([]));
        Assert.Equal(new DayStats(3, 2, 9), DayStats.Of([9, 0, 2]));
        Assert.Equal(new DayStats(4, 1.5m, 3), DayStats.Of([3, 0, 1, 2]));
    }

    [Fact]
    public void MT5_作る前の日時の連絡は0日()
    {
        var task = Task(Jst(2026, 11, 5), closed: Jst(2026, 11, 8), status: CareTaskStatus.Done, outcome: TaskOutcome.Other,
            attempted: Jst(2026, 11, 3), recorded: Jst(2026, 11, 5));
        var summary = MetricsRules.Summarize(Visit, [task], [], November);
        Assert.Equal(new DayStats(1, 0, 0), summary.DaysToFirstContact);
    }

    private static MetricsRun Run(DateTimeOffset at, int? overdue = null, int? since = 42, int? lab = null, bool completed = true,
        params ConditionKind[] unreadable) =>
        new(at, MetricsPeriod.JapanDate(at), completed, new ConditionValues(overdue, since, lab, null, null, null, ["AMB"], []), unreadable, 0, 0);

    [Fact]
    public void MT6_条件の値は完了した実行だけで_期間の最初の実行はいつも入る()
    {
        var before = Run(Jst(2026, 10, 30), since: 42);
        var runs = new[]
        {
            before,
            Run(Jst(2026, 11, 2), since: 42),
            Run(Jst(2026, 11, 3), since: 30, completed: false),
            Run(Jst(2026, 11, 4), since: 42),
            Run(Jst(2026, 11, 5), since: 60),
            Run(Jst(2026, 11, 6), since: 60),
            Run(Jst(2026, 12, 2), since: 90),
        };
        var history = MetricsRules.Conditions(runs, November);
        Assert.Same(before, history.Before);
        Assert.Equal([2, 5], history.Changes.Select(r => r.AsOfDate.Day));
        Assert.Equal(6, history.AtEnd!.AsOfDate.Day);
        Assert.Null(MetricsRules.Conditions([before], November).AtEnd);
    }

    [Fact]
    public void MT15_種類ごとに_探した実行と探さなかった理由を分ける()
    {
        var both = Run(Jst(2026, 11, 2), lab: 14);
        var visitOnly = Run(Jst(2026, 11, 3));
        var labUnreadable = Run(Jst(2026, 11, 4), unreadable: ConditionKind.LabOrderWithoutResult);
        var failed = Run(Jst(2026, 11, 5), lab: 14, completed: false);
        var runs = new[] { both, visitOnly, labUnreadable, failed };

        var lab = MetricsRules.Summarize(Lab, [], runs, November).Search;
        Assert.Equal((1, 1, 1, 1), (lab.Completed, lab.DaysCompleted, lab.SettingUnreadable, lab.NotInUse));
        Assert.Equal(both.RunAt, lab.LastCompletedAt);
        var visit = MetricsRules.Summarize(Visit, [], runs, November).Search;
        Assert.Equal((3, 3, 0, 0), (visit.Completed, visit.DaysCompleted, visit.SettingUnreadable, visit.NotInUse));

        var none = MetricsRules.Summarize(Visit, [], [failed], November).Search;
        Assert.Equal((0, 0, 0, 0), (none.Completed, none.DaysCompleted, none.SettingUnreadable, none.NotInUse));
        Assert.Null(none.LastCompletedAt);
        var noCondition = Run(Jst(2026, 11, 6), since: null);
        Assert.False(noCondition.Effective);
        Assert.Equal(RunResult.NoCondition, MetricsRules.ResultOf(noCondition));
        Assert.Equal(RunResult.SourceFailed, MetricsRules.ResultOf(failed));
    }

    [Fact]
    public void MT4_条件の組ごとの数を足すと合計になる()
    {
        var at = Jst(2026, 11, 5);
        var tasks = new[]
        {
            Task(at, conditions: [ConditionKind.AppointmentOverdue]),
            Task(at, conditions: [ConditionKind.SinceLastVisit, ConditionKind.AppointmentOverdue]),
            Task(at, conditions: [ConditionKind.AppointmentOverdue, ConditionKind.SinceLastVisit, ConditionKind.AppointmentOverdue]),
            Task(at, kind: Lab, conditions: [ConditionKind.LabOrderWithoutResult, ConditionKind.LabOrderWithoutResult]),
        };
        var visit = MetricsRules.Summarize(Visit, tasks, [], November);
        Assert.Equal(3, visit.CreatedTotal);
        Assert.Equal([1, 2], visit.CreatedByConditions.Select(g => g.Count));
        Assert.Equal(visit.CreatedTotal, visit.CreatedByConditions.Sum(g => g.Count));
        var lab = MetricsRules.Summarize(Lab, tasks, [], November);
        Assert.Equal((1, 1), (lab.CreatedTotal, lab.CreatedByConditions.Single().Count));
    }

    [Fact]
    public void MT7_台帳の数は登録の件数で数える()
    {
        var summary = MetricsRules.Enrollments(
        [
            new(Jst(2026, 10, 1), null, null),
            new(Jst(2026, 10, 1), Jst(2026, 11, 3), EnrollmentEndReason.Deceased),
            new(Jst(2026, 11, 3), Jst(2026, 12, 1), EnrollmentEndReason.Other),
            new(Jst(2026, 12, 1), null, null),
        ], November);
        Assert.Equal((2, 1), (summary.ActiveAtEnd, summary.Started));
        Assert.Equal(1, summary.EndedByReason.Sum(r => r.Count));
    }
}
