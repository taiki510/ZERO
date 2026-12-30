using System.Globalization;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Patients;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Modules.Orders;

/// <summary>
/// 過去の記録の時系列に足す、確定した検査の指示（docs/specs/lab-orders-and-nutrition-requests.md 4.2節、受入条件「確定した指示が患者の時系列に出る」）。
/// 患者の今の確定版だけを、受診の新しい順に返す（日付の決まりは処方の行と同じ。<see cref="OrderVisits"/>。#1397）。取消した指示は <see cref="PatientTimelineQuery.IncludeVoided"/> のときだけ「取消」の印つきで出す（ADR-0041 の形）。
/// 読めるのは検査の指示を読める職員（order.confirm.view か specimen.collect.view。医師・看護師）だけで、ほかの職種には空を返す（読みの権限を時系列の側で広げない）。
/// 下書きは出さない。取消の理由（<c>cancellation.reason</c>）は、読める職員（看護師を含む）に返す。処方の取消の理由より読める範囲が広い（lab-orders-ui.md 6節・12節）。
/// </summary>
internal sealed class LabOrderTimelineSource(LabOrderStore store, IEncounterDirectory encounters, IStaffDirectory staff) : IPatientTimelineSource
{
    public const string ItemType = "lab-order";

    public IReadOnlyDictionary<string, string> ItemTypes { get; } = new Dictionary<string, string>(StringComparer.Ordinal) { [ItemType] = "physician" };

    public async Task<bool> CanReadAsync(CancellationToken cancellationToken) =>
        await staff.CanStaffPerformAsync(store.CurrentStaff, Operation.OrderConfirmView, cancellationToken)
        || await staff.CanStaffPerformAsync(store.CurrentStaff, Operation.SpecimenCollectView, cancellationToken);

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

        var all = await store.VersionsOfPatientAsync(query.Patient.Value, query.IncludeVoided, cancellationToken);
        var orders = (await store.OrdersAsync(all.Select(v => v.LabOrderId).ToList(), cancellationToken)).ToDictionary(o => o.Id);
        var shown = await OrderVisits.NewestVisitFirstAsync(
            encounters, query.Patient, all, v => orders[v.LabOrderId].EncounterId, query.From, query.Before, query.Limit, cancellationToken);
        if (shown.Count == 0)
        {
            return [];
        }

        var versions = shown.Select(x => x.Item).ToList();
        var cancellations = (await store.CancellationsAsync(versions.Select(v => v.LabOrderId).ToList(), cancellationToken)).ToDictionary(c => c.LabOrderId);
        var contentIds = versions.Select(v => v.ContentId).ToList();
        var contents = (await store.ContentsAsync(contentIds, cancellationToken)).ToDictionary(c => c.Id);
        var items = await store.ItemsAsync(contentIds, cancellationToken);
        // 検体は受付ごとの一覧（ItemsJson）と同じく、指示の行の版・符号でマスタを引いた値（lab-orders-ui.md 10節。引けなければ null で、画面は「検体：不明」）。
        var tests = await store.TestsOfItemsAsync(items.Values.SelectMany(i => i).ToList(), cancellationToken);
        var staffIds = versions.SelectMany(v => new[] { v.Author, v.FinalizedBy }).Concat(cancellations.Values.Select(c => c.CancelledBy)).Distinct().Select(StaffId.From).ToList();
        var names = await staff.GetDisplayNamesAsync(staffIds, cancellationToken);
        object Name(Guid id) => new { staffId = id, displayName = names.TryGetValue(StaffId.From(id), out var n) ? n : null };

        return shown.Select(item =>
        {
            var (v, visit) = item;
            var content = contents[v.ContentId];
            var cancelled = cancellations.TryGetValue(v.LabOrderId, out var c) ? c : null;
            var row = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["patientId"] = v.PatientId,
                ["labOrderId"] = v.LabOrderId,
                ["versionId"] = v.Id,
                ["versionNumber"] = v.VersionNumber,
                ["encounterId"] = visit.EncounterId.Value,
                ["recordType"] = ItemType,
                ["profession"] = "physician",
                ["status"] = cancelled is null ? "finalized" : "cancelled",
                ["author"] = Name(v.Author),
                ["clinicalAt"] = visit.AcceptedAt,
                ["finalizedAt"] = v.FinalizedAt,
                ["finalizedBy"] = Name(v.FinalizedBy),
                ["orderedOn"] = orders[v.LabOrderId].ServiceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["timing"] = content.Timing,
                ["scheduledOn"] = content.ScheduledOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["destination"] = content.Destination,
                ["items"] = items[v.ContentId].Select(i => new
                {
                    itemNo = (int)i.ItemNo,
                    code = i.Code,
                    name = i.Name,
                    specimen = tests.FirstOrDefault(t => t.ReleaseId == i.ReleaseId && t.Code == i.Code)?.Specimen,
                }).ToList(),
                ["cancellation"] = cancelled is null ? null : new { cause = cancelled.Cause, reason = cancelled.Reason, cancelledAt = cancelled.CancelledAt, cancelledBy = Name(cancelled.CancelledBy) },
            };
            row.AddVisit(visit);
            return new PatientTimelineItem(PatientId.From(v.PatientId), v.LabOrderId, visit.AcceptedAt, row);
        }).ToList();
    }
}
