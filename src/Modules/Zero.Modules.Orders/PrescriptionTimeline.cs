using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Patients;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Modules.Orders;

/// <summary>
/// 過去の記録の時系列に足す、前回の処方の一覧（REQ-302 の5、#448。prescriptions.md 4.2・7.4節、record-history.md 3節）。
/// 患者の今の確定版だけを、受診の新しい順に返す（並び・期間・件数の切り方は <see cref="OrderVisits"/>。確定の日時では並べない。#1397）。どの受診のものかは
/// serviceDate・acceptedAt・department（受付の値）、確定した日時は finalizedAt。clinicalAt は、時系列を並べ合わせるための受付の時刻。（訂正された古い版は出ない。訂正した版は「第N版」の印で出す）。取消した処方は今の確定版の照会が除き、
/// 要求の IncludeVoided が真のときだけ、取消した版を cancellation の印つきで出す（prescriptions.md 15.7。#540）。訂正の下書きがある処方には correctionInProgress を付ける。受付ではなく患者で読むので、受付をまたいだ前回の処方が出る。
/// 読みの権限は広げない：処方を読める職員（order.confirm.view。今は医師だけ）にだけ返し、ほかの職種には空を返す（prescriptions.md 13節の15）。
/// 下書きは出さない（処方の下書きは受付の画面の中のもの）。
/// </summary>
internal sealed class PrescriptionTimelineSource(PrescriptionStore store, IEncounterDirectory encounters, IStaffDirectory staff) : IPatientTimelineSource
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

        // 版を先に読む（処方は版より前に作られるので、間に確定が入っても、版の処方が見つからないことはない）。
        var all = await store.VersionsOfPatientAsync(query.Patient.Value, query.IncludeVoided, cancellationToken);
        var prescriptions = (await store.PrescriptionsOfPatientAsync(query.Patient.Value, cancellationToken)).ToDictionary(p => p.Id);
        var shown = await OrderVisits.NewestVisitFirstAsync(
            encounters, query.Patient, all, v => prescriptions[v.PrescriptionId].EncounterId, query.From, query.Before, query.Limit, cancellationToken);
        if (shown.Count == 0)
        {
            return [];
        }

        var versions = shown.Select(x => x.Item).ToList();

        var prescriptionIds = versions.Select(v => v.PrescriptionId).Distinct().ToList();
        var cancellations = (await store.CancellationsAsync(prescriptionIds, cancellationToken)).ToDictionary(c => c.PrescriptionId);
        var correcting = await store.CorrectionsInProgressAsync(prescriptionIds, cancellationToken);

        var contentIds = versions.Select(v => v.ContentId).ToList();
        var contents = (await store.ContentsAsync(contentIds, cancellationToken)).ToDictionary(c => c.Id);
        var lines = await store.LinesAsync(contentIds, cancellationToken);
        var masters = await MasterIndex.LoadAsync(store, lines.Values.SelectMany(l => l), cancellationToken);
        var staffIds = versions.SelectMany(v => new[] { v.Author, v.FinalizedBy }).Concat(correcting.Values.Select(c => c.Author))
            .Concat(cancellations.Values.Select(c => c.CancelledBy)).Distinct().Select(StaffId.From).ToList();
        var names = await staff.GetDisplayNamesAsync(staffIds, cancellationToken);
        object Name(Guid id) => new { staffId = id, displayName = names.TryGetValue(StaffId.From(id), out var n) ? n : null };

        return shown.Select(item =>
        {
            var (v, visit) = item;
            var row = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["patientId"] = v.PatientId,
                ["prescriptionId"] = v.PrescriptionId,
                ["versionId"] = v.Id,
                ["versionNumber"] = v.VersionNumber,
                ["encounterId"] = visit.EncounterId.Value,
                ["recordType"] = ItemType,
                ["profession"] = "physician",
                ["status"] = cancellations.ContainsKey(v.PrescriptionId) ? "cancelled" : "finalized",
                ["correctionReason"] = v.CorrectionReason,
                ["correctionInProgress"] = correcting.TryGetValue(v.PrescriptionId, out var c) ? new { author = Name(c.Author), versionNumber = c.VersionNumber } : null,
                ["cancellation"] = cancellations.TryGetValue(v.PrescriptionId, out var x)
                    ? new { cancelledAt = x.CancelledAt, cancelledBy = Name(x.CancelledBy), cause = x.Cause, reason = x.Reason }
                    : null,
                ["author"] = Name(v.Author),
                ["clinicalAt"] = visit.AcceptedAt,
                ["finalizedAt"] = v.FinalizedAt,
                ["finalizedBy"] = Name(v.FinalizedBy),
                ["dispensing"] = contents[v.ContentId].Dispensing,
                ["lines"] = lines[v.ContentId].Select(l => masters.LineJson(l, null)).ToList(),
            };
            row.AddVisit(visit);
            return new PatientTimelineItem(PatientId.From(v.PatientId), v.PrescriptionId, visit.AcceptedAt, row);
        }).ToList();
    }
}
