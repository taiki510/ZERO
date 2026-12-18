using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;

namespace Zero.Modules.Records;

/// <summary>
/// 受付に残る記録（docs/specs/reception-list-remaining.md 4.4・5.2 の <see cref="IEncounterOpenWork"/>）：医師の記録（physician_soap）の
/// 破棄していない確定前の下書き（版1と訂正の下書き）と、取消していない確定した記録、取消していない予診。種類と件数だけで、中身・書き手は返さない。
/// 受付の取消の判定（<see cref="IEncounterRecordPresence"/>）とは別の、表示のための口。
/// </summary>
internal sealed class RecordOpenWork(RecordStore records, IUnitOfWork unitOfWork) : IEncounterOpenWork
{
    public const string ClinicalRecordKind = "clinical_record";

    public const string PreinterviewKind = "preinterview";

    public async Task<IReadOnlyList<EncounterOpenWorkItem>> GetAsync(EncounterId encounter, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var db = records.Db;
        var soap = db.Records.AsNoTracking().Where(r => r.EncounterId == encounter && r.RecordType == RecordCodes.PhysicianSoap);
        var drafts = await records.LiveDrafts.CountAsync(d => soap.Any(r => r.Id == d.RecordId), cancellationToken);
        var finalized = await soap.CountAsync(r => db.Versions.Any(v => v.RecordId == r.Id) && !db.Voidings.Any(x => x.RecordId == r.Id), cancellationToken);
        var preinterviews = await db.Preinterviews.AsNoTracking()
            .CountAsync(p => p.EncounterId == encounter && !db.PreinterviewVoidings.Any(v => v.PreinterviewId == p.Id), cancellationToken);

        var items = new List<EncounterOpenWorkItem>();
        if (drafts > 0)
        {
            items.Add(new EncounterOpenWorkItem(ClinicalRecordKind, EncounterOpenWorkState.Draft, drafts));
        }

        if (finalized > 0)
        {
            items.Add(new EncounterOpenWorkItem(ClinicalRecordKind, EncounterOpenWorkState.Finalized, finalized));
        }

        if (preinterviews > 0)
        {
            items.Add(new EncounterOpenWorkItem(PreinterviewKind, EncounterOpenWorkState.Finalized, preinterviews));
        }

        return items;
    }
}
