using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Patients;
using Zero.Modules.Records;

namespace Zero.Modules.Orders;

/// <summary>
/// 過去の記録の時系列に足す、前回の処方の一覧（REQ-302 の5、#448。prescriptions.md 4.2・7.4節、record-history.md 3節）。
/// 患者の今の確定版だけを、確定の日時の新しい順に返す（訂正された古い版は出ない。訂正した版は「第N版」の印で出す）。取消した処方は今の確定版の照会が除き、
/// 要求の IncludeVoided が真のときだけ、取消した版を cancellation の印つきで出す（prescriptions.md 15.7。#540）。訂正の下書きがある処方には correctionInProgress を付ける。受付ではなく患者で読むので、受付をまたいだ前回の処方が出る。
/// 読みの権限は広げない：処方を読める職員（order.confirm.view。今は医師だけ）にだけ返し、ほかの職種には空を返す（prescriptions.md 13節の15）。
/// 下書きは出さない（処方の下書きは受付の画面の中のもの）。
/// </summary>
internal sealed class PrescriptionTimelineSource(PrescriptionStore store, IStaffDirectory staff) : IPatientTimelineSource
{
    public const string ItemType = "prescription";

    public IReadOnlyDictionary<string, string> ItemTypes { get; } = new Dictionary<string, string>(StringComparer.Ordinal) { [ItemType] = "physician" };

    public Task<bool> CanReadAsync(CancellationToken cancellationToken) =>
        staff.CanStaffPerformAsync(store.CurrentStaff, Operation.OrderConfirmView, cancellationToken);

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

        var versions = await store.CurrentVersionsOfPatientAsync(query.Patient.Value, query.From, query.Before, query.Limit, cancellationToken);
        if (query.IncludeVoided)
        {
            versions = [.. versions, .. await store.CancelledVersionsOfPatientAsync(query.Patient.Value, query.From, query.Before, query.Limit, cancellationToken)];
        }

        if (versions.Count == 0)
        {
            return [];
        }

        var prescriptionIds = versions.Select(v => v.PrescriptionId).Distinct().ToList();
        var cancellations = (await store.CancellationsAsync(prescriptionIds, cancellationToken)).ToDictionary(c => c.PrescriptionId);
        var correcting = await store.CorrectionsInProgressAsync(prescriptionIds, cancellationToken);

        var prescriptions = new Dictionary<Guid, PrescriptionRow>();
        foreach (var id in versions.Select(v => v.PrescriptionId).Distinct())
        {
            prescriptions[id] = (await store.PrescriptionAsync(id, cancellationToken))!;
        }

        var contentIds = versions.Select(v => v.ContentId).ToList();
        var contents = (await store.ContentsAsync(contentIds, cancellationToken)).ToDictionary(c => c.Id);
        var lines = await store.LinesAsync(contentIds, cancellationToken);
        var masters = await MasterIndex.LoadAsync(store, lines.Values.SelectMany(l => l), cancellationToken);
        var staffIds = versions.SelectMany(v => new[] { v.Author, v.FinalizedBy }).Concat(correcting.Values.Select(c => c.Author))
            .Concat(cancellations.Values.Select(c => c.CancelledBy)).Distinct().Select(StaffId.From).ToList();
        var names = await staff.GetDisplayNamesAsync(staffIds, cancellationToken);
        object Name(Guid id) => new { staffId = id, displayName = names.TryGetValue(StaffId.From(id), out var n) ? n : null };

        return versions.Select(v => new PatientTimelineItem(
            PatientId.From(v.PatientId), v.PrescriptionId, v.FinalizedAt,
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["patientId"] = v.PatientId,
                ["prescriptionId"] = v.PrescriptionId,
                ["versionId"] = v.Id,
                ["versionNumber"] = v.VersionNumber,
                ["encounterId"] = prescriptions[v.PrescriptionId].EncounterId,
                ["recordType"] = ItemType,
                ["profession"] = "physician",
                ["status"] = cancellations.ContainsKey(v.PrescriptionId) ? "cancelled" : "finalized",
                ["correctionReason"] = v.CorrectionReason,
                ["correctionInProgress"] = correcting.TryGetValue(v.PrescriptionId, out var c) ? new { author = Name(c.Author), versionNumber = c.VersionNumber } : null,
                ["cancellation"] = cancellations.TryGetValue(v.PrescriptionId, out var x)
                    ? new { cancelledAt = x.CancelledAt, cancelledBy = Name(x.CancelledBy), cause = x.Cause, reason = x.Reason }
                    : null,
                ["author"] = Name(v.Author),
                ["clinicalAt"] = v.FinalizedAt,
                ["finalizedAt"] = v.FinalizedAt,
                ["finalizedBy"] = Name(v.FinalizedBy),
                ["dispensing"] = contents[v.ContentId].Dispensing,
                ["lines"] = lines[v.ContentId].Select(l => masters.LineJson(l, null)).ToList(),
            })).ToList();
    }
}
