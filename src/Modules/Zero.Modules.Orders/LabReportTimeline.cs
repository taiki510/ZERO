using System.Globalization;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Records;

namespace Zero.Modules.Orders;

/// <summary>
/// 過去の記録の時系列に足す検査結果（docs/specs/lab-results-review.md 6.8、REQ-302）。1件＝患者の生きている結び付けの報告1つ。時刻は採取日（日本の日付の 0:00）。
/// 取り消した結び付けの報告は <see cref="PatientTimelineQuery.IncludeVoided"/> のときも出さない（前の患者の側に結果を残さない。HZ-528）。
/// 値そのものは出さない（時系列から結果の表へ移って見る）。読めるのは record_history.read を持つ職員（医師・看護師・管理栄養士）で、ほかの職種には空。
/// </summary>
internal sealed class LabReportTimelineSource(LabResultStore store, IStaffDirectory staff) : IPatientTimelineSource
{
    public const string ItemType = "lab-report";

    private static readonly TimeSpan Japan = TimeSpan.FromHours(9);

    public IReadOnlyDictionary<string, string> ItemTypes { get; } = new Dictionary<string, string>(StringComparer.Ordinal) { [ItemType] = "physician" };

    public Task<bool> CanReadAsync(CancellationToken cancellationToken) =>
        staff.CanStaffPerformAsync(store.CurrentStaff, Operation.RecordHistoryReadView, cancellationToken);

    public async Task<IReadOnlyList<PatientTimelineItem>> ListAsync(PatientTimelineQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if ((query.Profession is not null && query.Profession != "physician") || (query.ItemType is not null && query.ItemType != ItemType))
        {
            return [];
        }

        if (!await CanReadAsync(cancellationToken))
        {
            return [];
        }

        var summaries = await store.LiveReportSummariesAsync(query.Patient.Value, null, cancellationToken);
        return summaries
            .Select(s => (Summary: s, At: new DateTimeOffset(s.CollectedOn.ToDateTime(TimeOnly.MinValue), Japan)))
            .Where(x => (query.From is null || x.At >= query.From) && (query.Before is null || x.At < query.Before))
            .OrderByDescending(x => x.At).ThenBy(x => x.Summary.ReportId)
            .Take(query.Limit)
            .Select(x =>
            {
                var s = x.Summary;
                return new PatientTimelineItem(PatientId.From(s.PatientId), s.ReportId, x.At, new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["patientId"] = s.PatientId,
                    ["reportId"] = s.ReportId,
                    ["linkNo"] = s.LinkNo,
                    ["recordType"] = ItemType,
                    ["profession"] = "physician",
                    ["status"] = "finalized",
                    ["clinicalAt"] = x.At,
                    ["collectedOn"] = s.CollectedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["reportedOn"] = s.ReportedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["sourceName"] = s.SourceName,
                    ["itemNames"] = s.ItemNames,
                    ["hasUrgentFlag"] = s.HasUrgentFlag,
                    ["hasAbnormalFlag"] = s.HasAbnormalFlag,
                    ["hasOutOfReference"] = s.HasOutOfReference,
                    ["reviewState"] = s.ReviewState,
                    ["correctionState"] = s.Corrected ? "corrected" : "none",
                    ["blockedCorrection"] = s.Blocked is null ? null : new { latestRejectedAt = s.Blocked.LatestAt, reason = s.Blocked.LatestReason, count = s.Blocked.Count },
                    ["sameSpecimenUnlinked"] = s.SameSpecimenUnlinked, // 同じ検体かもしれない別の報告で、結び付けの取消あり（取り込みメモ 6.4.1。#1145）
                });
            }).ToList();
    }
}
