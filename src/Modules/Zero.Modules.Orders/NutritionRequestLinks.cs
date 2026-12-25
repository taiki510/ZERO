using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Modules.Orders;

/// <summary>
/// 記録のモジュールが栄養指導の記録を依頼に結び付けるときに読む、依頼の事実（docs/specs/nutrition-records.md 4.2・3.2、ADR-0053 の決定2）。
/// 中身（目的など）は渡さない。依頼の識別子は口の境界で Records の型（<see cref="NutritionRequestRef"/>）と相互に変える。作業の単位のトランザクションの中で呼ぶ
/// （呼ぶ側が依頼の受付の行をロックしてから読み直す）。
/// </summary>
internal sealed class NutritionRequestLinks(NutritionRequestStore store, IEncounterDirectory encounters) : INutritionRequestLinks
{
    public async Task<NutritionRequestLinkInfo?> GetAsync(NutritionRequestRef request, CancellationToken cancellationToken)
    {
        var row = await store.RequestAsync(request.Value, cancellationToken);
        if (row is null)
        {
            return null;
        }

        var encounter = await encounters.GetAsync(EncounterId.From(row.EncounterId), cancellationToken);
        if (encounter is null)
        {
            return null;
        }

        var version = await store.LatestVersionAsync(row.Id, cancellationToken);
        var cancellation = await store.CancellationAsync(row.Id, cancellationToken);
        var acceptance = await store.AcceptanceAsync(row.Id, cancellationToken);
        return new NutritionRequestLinkInfo(
            PatientId.From(row.PatientId), EncounterId.From(row.EncounterId), encounter.ServiceDate, StaffId.From(row.Author),
            HasCurrentVersion: version is not null, Cancelled: cancellation is not null, AcceptedAt: acceptance?.AcceptedAt);
    }

    public async Task<IReadOnlyDictionary<NutritionRequestRef, DateTimeOffset>> GetFinalizedAtAsync(
        IReadOnlyCollection<NutritionRequestRef> requests, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count == 0)
        {
            return new Dictionary<NutritionRequestRef, DateTimeOffset>();
        }

        var versions = await store.LatestVersionsAsync(requests.Select(r => r.Value).ToList(), cancellationToken);
        return versions.ToDictionary(v => NutritionRequestRef.From(v.NutritionRequestId), v => v.FinalizedAt);
    }
}
