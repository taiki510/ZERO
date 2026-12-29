using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;
using Zero.Modules.Access;
using Zero.Modules.Records;

namespace Zero.Modules.Orders;

/// <summary>
/// 前の受診の処方を読む口（#1364、docs/specs/record-history.md 7.5）。受付の集まりで処方の状態を読み、返す版だけ中身を読む。どの照会も患者で絞り、処方の数で照会を増やさない。
/// 処方を読めない職員（order.confirm.view のない職員）には、どちらも空を返す。
/// </summary>
internal sealed class VisitPrescriptions(PrescriptionStore store, IStaffDirectory staff) : IVisitPrescriptions
{
    public Task<bool> CanReadAsync(CancellationToken cancellationToken) =>
        staff.CanStaffPerformAsync(store.CurrentStaff, Operation.OrderConfirmView, cancellationToken);

    public async Task<IReadOnlyList<VisitPrescriptionState>> StatesAsync(
        PatientId patient, IReadOnlyCollection<EncounterId> encounters, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(encounters);
        if (encounters.Count == 0 || !await CanReadAsync(cancellationToken))
        {
            return [];
        }

        // 照会は「下書き（訂正の下書きも）→ 今の版 → 取消」の順（7.5）。照会ごとに見える時点が違うので、今の版を先に読むと、間に確定した処方がどちらにも出ず「処方なし」になり、
        // 訂正が間に確定すると古い版が訂正中の印なしで出る。
        var ids = encounters.Select(e => e.Value).Distinct().ToArray();
        var drafts = await store.OpenDraftHeadsOfVisitsAsync(patient.Value, ids, cancellationToken);
        var versions = await store.CurrentVersionHeadsOfVisitsAsync(patient.Value, ids, cancellationToken);
        var cancelled = await store.CancelledOfVisitsAsync(patient.Value, ids, cancellationToken);

        // 今の版と取消の両方に出たら、後に読んだ取消を採る。下書きと今の版（か取消）の両方に出たら、確定した方を採る。
        var gone = cancelled.Select(c => c.Prescription).ToHashSet();
        var current = versions.Where(v => !gone.Contains(v.Prescription)).ToList();
        var finalized = versions.Select(v => v.Prescription).Concat(gone).ToHashSet();
        var unfinalized = drafts.Where(d => !finalized.Contains(d.Prescription)).ToList();
        return current.Select(v => v.Encounter).Concat(cancelled.Select(c => c.Encounter)).Concat(unfinalized.Select(d => d.Encounter)).Distinct()
            .Select(encounter =>
            {
                var mine = current.Where(v => v.Encounter == encounter).ToList();
                return new VisitPrescriptionState(
                    EncounterId.From(encounter),
                    mine.Select(v => PrescriptionVersionRef.From(v.Version)).ToList(),
                    cancelled.Count(c => c.Encounter == encounter),
                    unfinalized.Where(d => d.Encounter == encounter).Select(d => StaffId.From(d.Author)).ToList(),
                    mine.Select(v => (v.Version, Draft: drafts.FirstOrDefault(d => d.Prescription == v.Prescription && d.VersionNumber > v.VersionNumber)))
                        .Where(x => x.Draft is not null)
                        .ToDictionary(x => PrescriptionVersionRef.From(x.Version), x => new VisitPrescriptionCorrection(StaffId.From(x.Draft!.Author), x.Draft.VersionNumber)));
            }).ToList();
    }

    public async Task<IReadOnlyList<VisitPrescriptionItem>> ContentsAsync(
        PatientId patient, IReadOnlyCollection<PrescriptionVersionRef> versions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(versions);
        if (versions.Count == 0 || !await CanReadAsync(cancellationToken))
        {
            return [];
        }

        var found = await store.VersionsOfPatientByIdAsync(patient.Value, versions.Select(v => v.Value).ToList(), cancellationToken);
        var (rows, _) = await PrescriptionRows.BuildAsync(store, staff, found, [], cancellationToken);
        return found.Select(x => new VisitPrescriptionItem(
            PatientId.From(x.Version.PatientId), EncounterId.From(x.Encounter), PrescriptionVersionRef.From(x.Version.Id), rows[x.Version.Id])).ToList();
    }
}

/// <summary>
/// 確定した版の行の、どの一覧でも同じ項目（過去の記録の画面の処方の行 <see cref="PrescriptionTimelineSource"/> と、前の受診の読み <see cref="VisitPrescriptions"/>。
/// record-history.md 7.2）。一覧ごとに違う項目（受診の日・取消・訂正中の印）は、呼ぶ側が足す。
/// </summary>
internal static class PrescriptionRows
{
    /// <summary>版ごとの行と、職員の参照（<paramref name="otherStaff"/> の名前も一緒に引く）を作る。照会の数は版の数で増えない。</summary>
    public static async Task<(IReadOnlyDictionary<Guid, Dictionary<string, object?>> Rows, Func<Guid, object> Name)> BuildAsync(
        PrescriptionStore store, IStaffDirectory staff, IReadOnlyCollection<(VersionRow Version, Guid Encounter)> versions, IEnumerable<Guid> otherStaff, CancellationToken ct)
    {
        var contentIds = versions.Select(x => x.Version.ContentId).ToList();
        var contents = (await store.ContentsAsync(contentIds, ct)).ToDictionary(c => c.Id);
        var lines = await store.LinesAsync(contentIds, ct);
        var masters = await MasterIndex.LoadAsync(store, lines.Values.SelectMany(l => l), ct);
        var names = await staff.GetDisplayNamesAsync(
            versions.SelectMany(x => new[] { x.Version.Author, x.Version.FinalizedBy }).Concat(otherStaff).Distinct().Select(StaffId.From).ToList(), ct);
        object Name(Guid id) => new { staffId = id, displayName = names.TryGetValue(StaffId.From(id), out var n) ? n : null };

        var rows = versions.ToDictionary(x => x.Version.Id, x => new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["patientId"] = x.Version.PatientId,
            ["encounterId"] = x.Encounter,
            ["prescriptionId"] = x.Version.PrescriptionId,
            ["versionId"] = x.Version.Id,
            ["versionNumber"] = x.Version.VersionNumber,
            ["author"] = Name(x.Version.Author),
            ["finalizedAt"] = x.Version.FinalizedAt,
            ["finalizedBy"] = Name(x.Version.FinalizedBy),
            ["dispensing"] = contents[x.Version.ContentId].Dispensing,
            ["lines"] = lines[x.Version.ContentId].Select(l => masters.LineJson(l, null)).ToList(),
        });
        return (rows, Name);
    }
}
