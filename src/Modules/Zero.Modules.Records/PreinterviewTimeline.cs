using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;

namespace Zero.Modules.Records;

/// <summary>
/// 患者の時系列に足す予診（REQ-302、docs/specs/preinterview.md 6.8、record-history.md 3節）。今の版を、測った日時を診療の日時として返す。
/// 職種の絞り込みは宣言（nurse）でなく行の記録した職種に当てる。取消した予診は既定では出さず、<see cref="PatientTimelineQuery.IncludeVoided"/> のとき印つきで出す。
/// 読みの権限は広げない：preinterview.record.view を持つ職員は全部、height_weight.view だけの職員（管理栄養士）は身長・体重だけで、聞き取り・ほかの測定値・理由の欄を外し
/// withheld を付ける。身長・体重を持たない予診は出さない。範囲の写し・確かめの印・計算値は返さない（3.3・10節）。
/// </summary>
internal sealed class PreinterviewTimelineSource(PreinterviewStore store, IStaffDirectory staff) : IPatientTimelineSource
{
    public const string ItemType = "preinterview";

    public IReadOnlyDictionary<string, string> ItemTypes { get; } = new Dictionary<string, string>(StringComparer.Ordinal) { [ItemType] = RecordKinds.Nurse };

    public async Task<bool> CanReadAsync(CancellationToken cancellationToken) => await store.ReadScopeAsync(cancellationToken) != PreinterviewReadScope.None;

    public async Task<IReadOnlyList<string>> PartiallyOmittedItemTypesAsync(CancellationToken cancellationToken) =>
        await store.ReadScopeAsync(cancellationToken) == PreinterviewReadScope.HeightWeightOnly ? [ItemType] : [];

    public async Task<IReadOnlyList<PatientTimelineItem>> ListAsync(PatientTimelineQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.ItemType is not null && query.ItemType != ItemType)
        {
            return [];
        }

        var scope = await store.ReadScopeAsync(cancellationToken);
        if (scope == PreinterviewReadScope.None)
        {
            return [];
        }

        var db = store.Db;
        var patient = query.Patient;
        var since = query.From?.ToUniversalTime();
        var before = query.Before?.ToUniversalTime();
        // 管理栄養士（身長・体重だけ）の絞り込みは、上限で切る前に SQL で当てる（身長・体重のない予診が上限の枠を占めて、古い身長・体重が
        // 黙って落ちないように。PR #593 のレビューの推奨。lessons「守られた行が上限つきの処理の枠を占めて黙って止まらないか」）。
        var heightWeightOnly = scope != PreinterviewReadScope.Full;
        string[] heightWeight = ["body_height", "body_weight"];
        var current = await (from v in db.PreinterviewVersions.AsNoTracking()
                             where v.PatientId == patient
                                   && (!heightWeightOnly || (from m in db.PreinterviewMeasurements
                                                             join i in db.MeasurementItems on m.ItemId equals i.Id
                                                             where m.VersionId == v.Id && i.StandardKind != null && heightWeight.Contains(i.StandardKind)
                                                             select m.Id).Any())
                                   && !db.PreinterviewVersions.Any(n => n.PreinterviewId == v.PreinterviewId && n.VersionNumber > v.VersionNumber)
                                   && (query.IncludeVoided || !db.PreinterviewVoidings.Any(x => x.PreinterviewId == v.PreinterviewId))
                                   && (query.Profession == null || v.RecordedProfession == query.Profession)
                                   && (since == null || v.MeasuredAt >= since)
                                   && (before == null || v.MeasuredAt < before)
                             orderby v.MeasuredAt descending
                             select v).Take(query.Limit).ToListAsync(cancellationToken);
        var measurements = await store.MeasurementsAsync(current.Select(v => v.Id).ToList(), cancellationToken);
        var ids = current.Select(v => v.PreinterviewId).ToList();
        var voidings = await db.PreinterviewVoidings.AsNoTracking().Where(x => ids.Contains(x.PreinterviewId)).ToListAsync(cancellationToken);
        var names = await staff.GetDisplayNamesAsync(current.Select(v => v.RecordedBy).Concat(voidings.Select(x => x.VoidedBy)).Distinct().ToList(), cancellationToken);
        object Name(StaffId id) => new { staffId = id.Value, displayName = names.TryGetValue(id, out var n) ? n : null };

        return [.. current
            .Where(v => !heightWeightOnly || measurements[v.Id].Any(m => MeasurementCodes.IsHeightOrWeight(m.Item.StandardKind))) // SQL と同じ条件（念のため）
            .Select(v =>
            {
                var row = RecordsEndpoints.PreinterviewVersionJson(v, measurements[v.Id], scope, Name);
                row["patientId"] = v.PatientId.Value;
                row["preinterviewId"] = v.PreinterviewId.Value;
                row["encounterId"] = v.EncounterId.Value;
                row["recordType"] = ItemType;
                row["author"] = Name(v.RecordedBy);
                row["clinicalAt"] = v.MeasuredAt;
                row["voiding"] = RecordsEndpoints.PreinterviewVoidingJson(voidings.SingleOrDefault(x => x.PreinterviewId == v.PreinterviewId), scope, Name);
                return new PatientTimelineItem(v.PatientId, v.PreinterviewId.Value, v.MeasuredAt, row);
            })];
    }
}
