using Microsoft.EntityFrameworkCore;

namespace Zero.Modules.Audit;

/// <summary>
/// 条件による抽出（NFR-019 の2）。条件の値は医療機関が決める（OQ-16）。値の決まっていない条件は何も拾わない（既定の値を持たない）。
/// <list type="bullet">
/// <item><c>after_hours</c>：設定した業務時間の外に行われた、患者に関わる操作（患者IDのある記録）。</item>
/// <item><c>bulk_view</c>：同じ利用者が、設定した分数の間に、設定した人数以上の別々の患者を開いた。その範囲の閲覧の記録を拾う。</item>
/// <item><c>reset_and_enrol</c>：同じ管理者が、同じ利用者（自分以外）のパスワードの再設定と2つ目の要素の登録・再登録の両方を行った
/// （docs/specs/authorization.md 7.1節。値を持たない固定の条件なので、設定がなくても拾う）。</item>
/// </list>
/// 対象は audit の連鎖だけ。期間は [from, to)。
/// </summary>
internal sealed class AuditScreening(AuditDbContext db, AuditSettingStore settings, DateTimeOffset? from, DateTimeOffset? to, int maxRows)
{
    public static readonly IReadOnlyList<string> Rules = ["after_hours", "bulk_view", "reset_and_enrol"];

    private static readonly string[] ViewActions = [AuditAction.PatientViewed.Code, AuditAction.PatientViewedWithoutAppointment.Code];

    private static readonly string[] EnrolActions = [AuditAction.SecondFactorEnrol.Code, AuditAction.SecondFactorReplace.Code];

    public async Task<(IReadOnlyList<AuditEntryRow> Flagged, bool Truncated)> RunAsync(string rule, CancellationToken cancellationToken) => rule switch
    {
        "after_hours" => await AfterHoursAsync(cancellationToken),
        "bulk_view" => await BulkViewAsync(cancellationToken),
        "reset_and_enrol" => await ResetAndEnrolAsync(cancellationToken),
        _ => throw new ArgumentOutOfRangeException(nameof(rule), rule, null),
    };

    private IQueryable<AuditEntryRow> InRange()
    {
        var entries = db.Entries.AsNoTracking().Where(e => e.ChainKind == "audit");
        if (from is { } f)
        {
            entries = entries.Where(e => e.OccurredAt >= f);
        }

        if (to is { } t)
        {
            entries = entries.Where(e => e.OccurredAt < t);
        }

        return entries;
    }

    private async Task<(List<AuditEntryRow>, bool)> LoadAsync(IQueryable<AuditEntryRow> query, CancellationToken cancellationToken)
    {
        var rows = await query.OrderBy(e => e.ChainSeq).Take(maxRows + 1).ToListAsync(cancellationToken);
        var truncated = rows.Count > maxRows;
        return (truncated ? rows.Take(maxRows).ToList() : rows, truncated);
    }

    private async Task<(IReadOnlyList<AuditEntryRow>, bool)> AfterHoursAsync(CancellationToken cancellationToken)
    {
        if (await settings.AfterHoursAsync(cancellationToken) is not { } hours)
        {
            return ([], false);
        }

        var (rows, truncated) = await LoadAsync(InRange().Where(e => e.PatientId != null), cancellationToken);
        return (rows.Where(e => !hours.IsWithin(e.OccurredAt)).ToList(), truncated);
    }

    private async Task<(IReadOnlyList<AuditEntryRow>, bool)> BulkViewAsync(CancellationToken cancellationToken)
    {
        if (await settings.BulkViewAsync(cancellationToken) is not { } rule)
        {
            return ([], false);
        }

        var (rows, truncated) = await LoadAsync(
            InRange().Where(e => ViewActions.Contains(e.Action) && e.ActorUserId != null && e.PatientId != null && e.Outcome == "succeeded"), cancellationToken);
        var window = TimeSpan.FromMinutes(rule.Minutes);
        var flagged = new HashSet<long>();
        foreach (var byActor in rows.GroupBy(e => e.ActorUserId))
        {
            var views = byActor.OrderBy(e => e.OccurredAt).ThenBy(e => e.ChainSeq).ToList();
            var start = 0;
            for (var end = 0; end < views.Count; end++)
            {
                while (views[end].OccurredAt - views[start].OccurredAt >= window)
                {
                    start++;
                }

                var inWindow = views.GetRange(start, end - start + 1);
                if (inWindow.Select(e => e.PatientId).Distinct().Count() >= rule.Patients)
                {
                    flagged.UnionWith(inWindow.Select(e => e.ChainSeq));
                }
            }
        }

        return (rows.Where(e => flagged.Contains(e.ChainSeq)).ToList(), truncated);
    }

    private async Task<(IReadOnlyList<AuditEntryRow>, bool)> ResetAndEnrolAsync(CancellationToken cancellationToken)
    {
        var reset = AuditAction.PasswordReset.Code;
        var (rows, truncated) = await LoadAsync(
            InRange().Where(e => (e.Action == reset || EnrolActions.Contains(e.Action)) && e.Outcome == "succeeded" && e.ActorUserId != null && e.TargetId != null),
            cancellationToken);
        var flagged = rows
            .Where(e => e.TargetId != e.ActorUserId!.Value.Value)
            .GroupBy(e => (Actor: e.ActorUserId, Target: e.TargetId))
            .Where(g => g.Any(e => e.Action == reset) && g.Any(e => EnrolActions.Contains(e.Action)))
            .SelectMany(g => g)
            .OrderBy(e => e.ChainSeq)
            .ToList();
        return (flagged, truncated);
    }
}
