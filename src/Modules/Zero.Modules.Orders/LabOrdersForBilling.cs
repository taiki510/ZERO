using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Modules.Orders;

/// <summary>
/// 検査の請求用コード（レセプト電算処理用の9桁の診療行為コード。docs/specs/billing-medical-data.md 12.4、#543）。架空の検査マスタの版 2026.12.2 から持つ。
/// 患者の情報ではないので <see cref="ToString"/> は値を出す。DB の CHECK と同じ書式（末尾は \z）。
/// </summary>
public readonly partial record struct LabTestClaimCode
{
    private LabTestClaimCode(string value) => Value = value;

    public string Value { get; }

    public static bool TryParse([NotNullWhen(true)] string? text, out LabTestClaimCode code)
    {
        code = text is not null && Pattern().IsMatch(text) ? new LabTestClaimCode(text) : default;
        return code.Value is not null;
    }

    public override string ToString() => Value ?? "";

    [GeneratedRegex(@"^[0-9]{9}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}

/// <summary>当日の指示の確定版の1行（12.5）。請求用コードは行が指す版の値で、ない版は null（今の版で引き直さない）。</summary>
public sealed record FinalizedLabItemForBilling(int OrderItemNo, LabTestCode LabTestCode, string TestName, string? ClaimCode);

/// <summary>
/// その受付で出した、検査の日が「当日」で確定して取消していない指示の今の版（12.5 の SameDay）。
/// <paramref name="Destination"/> は外注か院内か（outside・inside）。<paramref name="FinalizedAt"/> は並べるためだけ（比べない）。
/// </summary>
public sealed record FinalizedLabOrderForBilling(
    LabOrderId LabOrderId, LabOrderVersionId LabOrderVersionId, PatientId PatientId, EncounterId EncounterId, string Destination, DateTimeOffset FinalizedAt,
    IReadOnlyList<FinalizedLabItemForBilling> Items);

/// <summary>
/// 前の受付で出た「次回の受診時」「日付」の指示で、この受付に当たり結果のないもの（12.5 の DueFromEarlier）。送らない（ADR-0058 の決定1）。
/// <paramref name="PatientId"/> は指示の患者（呼ぶ側が送る受付の患者と照らす）。<paramref name="OrderedBy"/> は指示した医師。
/// </summary>
public sealed record LabOrderDueForBilling(
    LabOrderId LabOrderId, PatientId PatientId, EncounterId OrderEncounterId, DateOnly OrderedOn, StaffId OrderedBy, IReadOnlyList<string> TestNames);

/// <summary>
/// 受付ごとの、会計連携へ送る検査と、送らない検査・記録のない栄養指導の依頼の数（12.5）。
/// 栄養指導の依頼の数を同じ口で返すのは、どちらも Orders が持つ指示を1回の読みで返すため（口の名前は 12.5 の R3 の申し送り）。
/// </summary>
public sealed record EncounterLabOrdersForBilling(
    IReadOnlyList<FinalizedLabOrderForBilling> SameDay, IReadOnlyList<LabOrderDueForBilling> DueFromEarlier, int NutritionRequestsAwaitingRecord);

/// <summary>
/// 受付ごとの、当日の指示の版の集まり（12.5・12.7）。<paramref name="CurrentSameDayVersions"/> は今の確定版（取消を除く）、
/// <paramref name="CancelledSameDayVersions"/> は取消した当日の指示のすべての確定版、<paramref name="LastChangedAt"/> は最後の確定・取消の時刻（示すためだけ）。
/// </summary>
public sealed record EncounterLabOrderFacts(
    IReadOnlySet<LabOrderVersionId> CurrentSameDayVersions, IReadOnlySet<LabOrderVersionId> CancelledSameDayVersions, DateTimeOffset? LastChangedAt)
{
    public static readonly EncounterLabOrderFacts None = new(new HashSet<LabOrderVersionId>(), new HashSet<LabOrderVersionId>(), null);
}

/// <summary>
/// 会計連携が読む検査の指示（docs/specs/billing-medical-data.md 12.5、#543）。Orders が定め Orders が実装する。作業の単位のトランザクションの中で、
/// 受付の行のロックの後に呼ぶ。行単位のセキュリティで今の医療機関の行だけを読む。依頼の自由記述は返さない。
/// </summary>
public interface IEncounterLabOrdersForBilling
{
    /// <summary>受付の当日の指示・この受付に当たる前の受付の指示・記録のない依頼の数。受付が見えなければ空。</summary>
    Task<EncounterLabOrdersForBilling> ListAsync(EncounterId encounter, CancellationToken cancellationToken);

    /// <summary>受付ごとの当日の指示の版の集まり（受付一覧の印。12.7 の8）。指示のない受付も空の集まりで返す。</summary>
    Task<IReadOnlyDictionary<EncounterId, EncounterLabOrderFacts>> GetFactsManyAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken cancellationToken);
}

/// <summary><see cref="IEncounterLabOrdersForBilling"/> の実装（12.5）。</summary>
internal sealed class LabOrdersForBilling(
    LabOrderStore labOrders, NutritionRequestStore nutritionRequests, INutritionRecordFacts nutritionRecords, IEncounterDirectory encounters)
    : IEncounterLabOrdersForBilling
{
    public async Task<EncounterLabOrdersForBilling> ListAsync(EncounterId encounter, CancellationToken cancellationToken)
    {
        var summary = await encounters.GetAsync(encounter, cancellationToken);
        if (summary is null)
        {
            return new EncounterLabOrdersForBilling([], [], 0);
        }

        var sameDay = await labOrders.SameDayForBillingAsync(encounter.Value, cancellationToken);

        // この受付に当たる前の受付の指示（3.2節の規則。受付一覧の「本日の検査あり」と同じ照会で、この受付の患者の指示だけ。前回の受診日もこの患者の受付から決める）。
        var due = new List<LabOrderDueForBilling>();
        if (summary.Status != EncounterStatus.Cancelled)
        {
            var previous = await encounters.GetPreviousServiceDateAsync(encounter, cancellationToken);
            var rows = (await labOrders.DueAsync([new EncounterOrderStateQuery(encounter, summary.PatientId, summary.ServiceDate, previous)], cancellationToken))
                .Where(d => d.Order.EncounterId != encounter.Value)
                .ToList();
            var items = await labOrders.ItemsAsync(rows.Select(d => d.Version.ContentId).ToList(), cancellationToken);
            due.AddRange(rows.Select(d => new LabOrderDueForBilling(
                LabOrderId.From(d.Order.Id), PatientId.From(d.Order.PatientId), EncounterId.From(d.Order.EncounterId), d.Order.ServiceDate,
                StaffId.From(d.Order.Author), items[d.Version.ContentId].Select(i => i.Name).ToList())));
        }

        // その受付で出した、確定して取消していない依頼のうち、生きている確定した記録が結び付いていないもの（記録の有無は Records の公開の読みで決める）。
        var requests = await nutritionRequests.RequestsOfEncounterAsync(encounter.Value, cancellationToken);
        var live = await nutritionRequests.CurrentVersionsOfRequestsAsync(requests.Select(r => r.Id).ToList(), cancellationToken);
        var refs = live.Select(v => NutritionRequestRef.From(v.NutritionRequestId)).Distinct().ToList();
        var summaries = refs.Count == 0
            ? new Dictionary<NutritionRequestRef, NutritionRequestRecordSummary>()
            : await nutritionRecords.GetByRequestsAsync(refs, NutritionSummaryViewer.None, cancellationToken);
        var awaiting = refs.Count(r => !(summaries.TryGetValue(r, out var s) && s.HasLiveFinalizedRecord));

        return new EncounterLabOrdersForBilling(sameDay, due, awaiting);
    }

    public Task<IReadOnlyDictionary<EncounterId, EncounterLabOrderFacts>> GetFactsManyAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken cancellationToken) =>
        labOrders.SameDayFactsAsync(encounters, cancellationToken);
}
