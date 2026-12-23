using Hl7.Fhir.Model;
using Zero.CareSupport.Core;

namespace Zero.CareSupport.Fhir;

/// <summary>
/// 1人の患者の、読めた検査の指示（docs/specs/missed-lab-follow-up.md 4.4）。本体の口と架空の連携元が同じ規則で読むように、まとめ方と報告を読む範囲をここにだけ書く。
/// </summary>
internal sealed class LabOrderSet
{
    private readonly Dictionary<string, LabOrderFact> _bySourceId;
    private readonly List<LabOrderFact> _orders;

    private LabOrderSet(Dictionary<string, LabOrderFact> bySourceId, DateOnly since)
    {
        _bySourceId = bySourceId;
        _orders = bySourceId.Values.OrderBy(o => o.Ref, StringComparer.Ordinal).ToList();
        var active = _orders.Where(o => o.State == LabOrderState.Active).ToList();
        ReportsFrom = active.Count == 0 ? null : Earlier(since, active.Min(o => o.FinalizedOn));
    }

    /// <summary>
    /// 報告を読む範囲の始まり。遡る期間の始まりと、生きている指示の最も早い確定日の、早いほう（遠い日付の指示を早めに採った結果を読み落として「結果なし」と拾わないため）。
    /// 生きている指示がなければ null（報告を読まない）。
    /// </summary>
    public DateOnly? ReportsFrom { get; }

    /// <summary>
    /// 確定した日で引いた答えと、検査の日で引いた答えを、指示ごとに1つにまとめる。状態が違えば（読みの間に取り消された）「指示が終わった」を採り、
    /// ほかの項目が違う・違う指示が同じ参照を持つなら、その患者の記録の形の崩れとする。
    /// </summary>
    public static LabOrderSet Merge(IEnumerable<ServiceRequest> orders, DateOnly since)
    {
        var merged = new Dictionary<string, LabOrderFact>(StringComparer.Ordinal);
        foreach (var order in orders)
        {
            if (string.IsNullOrEmpty(order.Id))
            {
                throw new ClinicalSourceRecordMalformedException("連携元の検査の指示に論理IDがありません。");
            }

            var fact = FhirFacts.ToFact(order);
            if (!(fact.FinalizedOn >= since || fact.OccurrenceDate >= since))
            {
                continue;
            }

            if (!merged.TryGetValue(order.Id, out var known))
            {
                merged.Add(order.Id, fact);
                continue;
            }

            if (known with { State = fact.State } != fact)
            {
                throw new ClinicalSourceRecordMalformedException("連携元の検査の指示が、2つの読みで食い違っています。");
            }

            merged[order.Id] = known.State == LabOrderState.Ended ? known : fact;
        }

        return merged.Values.Select(o => o.Ref).Distinct(StringComparer.Ordinal).Count() == merged.Count
            ? new LabOrderSet(merged, since)
            : throw new ClinicalSourceRecordMalformedException("連携元の違う検査の指示が、同じ参照を持っています。");
    }

    /// <summary>報告を合わせて、その患者の結果にする。<paramref name="reports"/> が null なら、報告を読んでいない。</summary>
    public SourceLabHistory With(SourcePatientHandle patient, IReadOnlyList<DiagnosticReport>? reports) => new SourceLabHistory.Read(
        patient, _orders, reports?.SelectMany(r => FhirFacts.ToFacts(r, RefOfOrder)).Where(r => r.CollectedOn >= ReportsFrom).ToList());

    private string RefOfOrder(string sourceId) => _bySourceId.TryGetValue(sourceId, out var order) ? order.Ref : "id:" + sourceId;

    private static DateOnly Earlier(DateOnly a, DateOnly b) => a < b ? a : b;
}
