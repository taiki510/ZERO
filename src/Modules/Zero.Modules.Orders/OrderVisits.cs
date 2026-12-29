using System.Globalization;
using Zero.Kernel.Identifiers;
using Zero.Modules.Patients;
using Zero.Modules.Reception;

namespace Zero.Modules.Orders;

/// <summary>
/// 処方・検査の指示・栄養指導の依頼が「どの受診のものか」（#1397、docs/specs/record-history.md 3節・7.9）。並び・期間・件数の切り方・受診の日の項目を、
/// どの一覧でもここの1つの決まりで作る。確定の日時では並べない・絞らない・切らない：前の受診のものを後の日に訂正・確定すると、今日の受診や前回のものに見えるため。
/// </summary>
internal static class OrderVisits
{
    private static readonly TimeSpan Japan = TimeSpan.FromHours(9);

    /// <summary>
    /// 患者の項目を、受診の新しい順（受付の診療日・受付の時刻・受付の ID の大きい順）に並べ、診療日が期間に入るものを <paramref name="limit"/> 件まで返す。
    /// 同じ受付の中は <paramref name="items"/> の順のまま。期間の端は診療日の始まりの時刻（<paramref name="from"/> 以上・<paramref name="before"/> 未満）。
    /// 受付が見えない・別の患者の受付なら例外にし、受診の分からない項目を黙って落とさない・別の患者の受診の日を付けない。
    /// </summary>
    public static async Task<List<(T Item, EncounterSummary Visit)>> NewestVisitFirstAsync<T>(
        IEncounterDirectory encounters, PatientId patient, IReadOnlyCollection<T> items, Func<T, Guid> encounterOf,
        DateTimeOffset? from, DateTimeOffset? before, int limit, CancellationToken cancellationToken)
    {
        var visits = await VisitsAsync(encounters, patient, items.Select(encounterOf), cancellationToken);
        return items.Select(i => (Item: i, Visit: visits[encounterOf(i)]))
            .Where(x => StartOf(x.Visit.ServiceDate) is var day && (from is null || day >= from) && (before is null || day < before))
            .OrderByDescending(x => x.Visit.ServiceDate).ThenByDescending(x => x.Visit.AcceptedAt).ThenByDescending(x => x.Visit.EncounterId.Value)
            .Take(limit).ToList();
    }

    /// <summary>患者の受付（取消した受付も含む）を ID で引く。見えない受付・別の患者の受付があれば例外。</summary>
    public static async Task<IReadOnlyDictionary<Guid, EncounterSummary>> VisitsAsync(
        IEncounterDirectory encounters, PatientId patient, IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        var wanted = ids.Distinct().Select(EncounterId.From).ToList();
        var visits = (await encounters.GetManyAsync(wanted, cancellationToken)).ToDictionary(e => e.EncounterId.Value);
        if (visits.Count != wanted.Count || visits.Values.Any(v => v.PatientId != patient))
        {
            throw new InvalidOperationException("指示の受付が、その患者の受付として見えません。");
        }

        return visits;
    }

    /// <summary>行に足す受診の日の項目。名前・形・意味は受付1件の読み（GET /api/encounters/{id}）の同じ名前の項目と同じ。</summary>
    public static void AddVisit(this Dictionary<string, object?> row, EncounterSummary visit)
    {
        row["serviceDate"] = visit.ServiceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        row["acceptedAt"] = visit.AcceptedAt;
        row["department"] = new { id = visit.DepartmentId.Value, code = visit.DepartmentCode, name = visit.DepartmentName };
    }

    private static DateTimeOffset StartOf(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), Japan);
}
