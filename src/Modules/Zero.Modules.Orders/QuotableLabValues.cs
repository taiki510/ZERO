using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Modules.Records;

namespace Zero.Modules.Orders;

/// <summary>
/// 引用できる検査結果の値と、引用した値の今の状態（docs/specs/record-quotations.md 4.2・4.3、ADR-0052）。「今の値」は、検査結果の表・グラフと同じ1つの照会
/// （<see cref="LabResultStore.CurrentPatientLabValuesAsync"/>。lab-results-review.md 6.3）だけで決め、別の照会を書かない。
/// 権限の確かめと閲覧の記録は呼ぶ側（Records）が行う。
/// </summary>
internal sealed class QuotableLabValues(LabResultStore store, IUnitOfWork unitOfWork) : IQuotableLabValues
{
    public async Task<QuotableLabValuePage> ListCurrentAsync(
        PatientId patient, DateOnly? collectedFrom, DateOnly? collectedBefore, int limit, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var values = await store.CurrentPatientLabValuesAsync(patient.Value, collectedFrom, collectedBefore, cancellationToken);
        var shown = values.Take(limit).ToList();
        var summaries = shown.Count == 0 ? [] : await SummariesAsync(patient, cancellationToken);

        // 2つの照会の間に結び付けが取り消された報告の値は出さない。
        return new QuotableLabValuePage(
            shown.Where(v => summaries.ContainsKey(v.ReportId)).Select(v => ToQuotable(v, summaries[v.ReportId])).ToList(), values.Count > limit);
    }

    public async Task<IReadOnlyDictionary<LabResultRef, QuotedLabValueState>> GetStatesAsync(
        PatientId patient, IReadOnlyCollection<LabResultRef> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        await unitOfWork.BeginAsync(cancellationToken);
        var wanted = ids.Distinct().ToList();
        var result = new Dictionary<LabResultRef, QuotedLabValueState>();
        if (wanted.Count == 0)
        {
            return result;
        }

        var facts = (await store.QuotedResultsAsync(patient.Value, wanted.Select(i => i.Value).ToArray(), cancellationToken)).ToDictionary(f => f.ResultId);
        var current = facts.Count == 0 ? [] : await store.CurrentPatientLabValuesAsync(patient.Value, null, null, cancellationToken);
        var byItem = current.ToDictionary(v => (v.ReportId, v.ItemCode));
        var summaries = current.Count == 0 ? [] : await SummariesAsync(patient, cancellationToken);
        foreach (var id in wanted)
        {
            if (!facts.TryGetValue(id.Value, out var fact))
            {
                result[id] = new QuotedLabValueState.NotOfPatient();
                continue;
            }

            var links = fact.LinkIds.Zip(fact.LinkNumbers).ToDictionary(x => new LabResultLinkRef(x.First), x => (int)x.Second);
            if (!summaries.TryGetValue(fact.ReportId, out var summary))
            {
                result[id] = new QuotedLabValueState.Withdrawn(fact.SourceName, links, fact.Blocked) { BlockedRejectionId = Rejection(fact), LastUnlinkedAt = fact.LastUnlinkedAt }; // その患者への生きている結び付けがない
            }
            else if (byItem.TryGetValue((fact.ReportId, fact.ItemCode), out var value) && value.ResultId == id.Value)
            {
                result[id] = new QuotedLabValueState.Current(ToQuotable(value, summary), fact.SourceName, links, summary.Blocked is not null)
                {
                    BlockedRejectionId = summary.Blocked is null ? null : Rejection(fact), LastUnlinkedAt = fact.LastUnlinkedAt,
                    ReviewedOnLiveLink = fact.ReviewedOnLinks.Contains(value.LinkId), SameSpecimenUnlinkExists = summary.SameSpecimenUnlinkExists,
                };
            }
            else
            {
                result[id] = new QuotedLabValueState.Superseded(value is null ? null : new LabResultRef(value.ResultId), fact.SourceName, links, summary.Blocked is not null)
                {
                    BlockedRejectionId = summary.Blocked is null ? null : Rejection(fact), LastUnlinkedAt = fact.LastUnlinkedAt,
                    SameSpecimenUnlinkExists = summary.SameSpecimenUnlinkExists,

                    // 訂正の前の版は、結び付け直した後の確認の項目に入らないので、どの版を確認したかは問わない（documents.md 6.8）。
                    ReviewedOnLiveLink = fact.LinksWithReview.Contains(summary.LinkId),
                };
            }
        }

        return result;

        static LabRejectionRef? Rejection(QuotedResultRow fact) => fact.BlockedRejectionId is { } id ? new LabRejectionRef(id) : null;
    }

    /// <summary>患者の生きている結び付けの報告の要約（確認の状態と、取り込めていない訂正の印。検査結果の画面と同じ照会）。</summary>
    private async Task<Dictionary<Guid, LiveReportSummary>> SummariesAsync(PatientId patient, CancellationToken ct) =>
        (await store.LiveReportSummariesAsync(patient.Value, null, ct)).ToDictionary(s => s.ReportId);

    private static QuotableLabValue ToQuotable(PatientLabValue v, LiveReportSummary summary) => new(
        new LabResultRef(v.ResultId), new LabReportRef(v.ReportId), new LabResultLinkRef(v.LinkId), v.LinkNo, v.VersionNumber, v.ItemCode, v.ItemName, v.ValueText, v.Unit,
        v.CollectedOn, v.ReportedOn, new LabSourceRef(v.SourceId), v.SourceName, v.LabFlag, LabReportCorrections.ReferenceComparison(v.ValueKind, v.ValueNumeric, v.ReferenceLow, v.ReferenceHigh),
        LabResultsEndpoints.CorrectionStateOf(v.VersionNumber, v.FromCorrection), summary.Blocked is not null, summary.ReviewState);
}
