using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;

namespace Zero.Modules.Records;

/// <summary>
/// 栄養指導の記録の読み（#538、docs/specs/nutrition-records.md 3.5・4.2・5.4）。依頼した医師ごとの読みの状態は列に持たず、ここの1つの照会
/// （<see cref="ReadStatesAsync"/>）で決める。未読の一覧・依頼の読みの要約・版の読みが同じ照会を通る。公開の読み <see cref="INutritionRecordFacts"/> を実装する。
/// どれも作業の単位のトランザクションの中で動く。中身（4欄）は返さない。
/// </summary>
internal sealed class NutritionRecordStore(RecordsDbContext db, IUnitOfWork unitOfWork, RecordStore records) : INutritionRecordFacts, IEncounterRecordPresence
{
    /// <summary>受付の取消の 409 で残っている種類として示す符号（7.7 の A5、#1126。頼む相手が管理栄養士なので、医師の記録と分ける）。</summary>
    public string RecordKind => "nutrition_record";

    /// <summary>受付に生きている栄養指導の記録が1件でもあるか（受付の取消の確かめ。<see cref="RecordStore.HasAnyRecordAsync"/> と合わせて全部の種類を数える）。</summary>
    public async Task<bool> HasAnyRecordAsync(EncounterId encounter, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        return await records.LiveRecords.AnyAsync(r => r.EncounterId == encounter && r.RecordType == RecordCodes.NutritionGuidance, cancellationToken);
    }

    /// <summary>記録ごとの、依頼した医師の読みの状態を決めるための事実。</summary>
    private sealed record StateFacts(RecordId RecordId, StaffId RequestedBy, int LatestVersionNumber, bool Voided, IReadOnlySet<int> ReadVersionNumbers, bool Acknowledged);

    /// <summary>
    /// 記録ごとの、依頼した医師の読みの状態（5.4 の表）。確定した版がない記録・依頼のない記録は返さない。
    /// <paramref name="physician"/> が null なら各記録の依頼した医師の状態、値があればその職員が依頼した医師である記録だけ。
    /// </summary>
    public async Task<IReadOnlyDictionary<RecordId, NutritionRecordReadState>> ReadStatesAsync(
        IReadOnlyCollection<RecordId> recordIds, StaffId? physician, CancellationToken ct)
    {
        var facts = await StateFactsAsync(recordIds, physician, ct);
        return facts.ToDictionary(f => f.RecordId, StateOf);
    }

    private static NutritionRecordReadState StateOf(StateFacts f)
    {
        if (f.Voided)
        {
            return f.ReadVersionNumbers.Count > 0 && !f.Acknowledged ? NutritionRecordReadState.VoidedUnacknowledged : NutritionRecordReadState.Voided;
        }

        if (f.ReadVersionNumbers.Contains(f.LatestVersionNumber))
        {
            return NutritionRecordReadState.Read;
        }

        return f.ReadVersionNumbers.Count > 0 ? NutritionRecordReadState.UnreadCorrected : NutritionRecordReadState.Unread;
    }

    private async Task<List<StateFacts>> StateFactsAsync(IReadOnlyCollection<RecordId> recordIds, StaffId? physician, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var ids = recordIds.Distinct().ToList();
        var rows = await db.Records.AsNoTracking()
            .Where(r => ids.Contains(r.Id) && r.RecordType == RecordCodes.NutritionGuidance && r.NutritionRequestedBy != null)
            .Where(r => physician == null || r.NutritionRequestedBy == physician)
            .Select(r => new { r.Id, RequestedBy = r.NutritionRequestedBy!.Value })
            .ToListAsync(ct);
        var found = rows.Select(r => r.Id).ToList();
        var latest = await db.Versions.AsNoTracking().Where(v => found.Contains(v.RecordId))
            .GroupBy(v => v.RecordId).Select(g => new { RecordId = g.Key, Latest = g.Max(v => v.VersionNumber) }).ToListAsync(ct);
        var voided = (await db.Voidings.AsNoTracking().Where(x => found.Contains(x.RecordId)).Select(x => x.RecordId).ToListAsync(ct)).ToHashSet();
        var reads = await db.NutritionReads.AsNoTracking().Where(x => found.Contains(x.RecordId))
            .Select(x => new { x.RecordId, x.ReadBy, x.VersionNumber }).ToListAsync(ct);
        var acks = await db.NutritionVoidAcks.AsNoTracking().Where(x => found.Contains(x.RecordId))
            .Select(x => new { x.RecordId, x.AckedBy }).ToListAsync(ct);
        var result = new List<StateFacts>();
        foreach (var r in rows)
        {
            if (latest.SingleOrDefault(v => v.RecordId == r.Id) is not { } version)
            {
                continue; // 確定した版がない記録は状態を持たない
            }

            result.Add(new StateFacts(
                r.Id, r.RequestedBy, version.Latest, voided.Contains(r.Id),
                reads.Where(x => x.RecordId == r.Id && x.ReadBy == r.RequestedBy).Select(x => x.VersionNumber).ToHashSet(),
                acks.Any(x => x.RecordId == r.Id && x.AckedBy == r.RequestedBy)));
        }

        return result;
    }

    /// <summary>今の職員が依頼した医師である記録のうち、未読・訂正あり（未読）・取消（未確かめ）のもの（6.7）。</summary>
    public async Task<IReadOnlyDictionary<RecordId, NutritionRecordReadState>> UnreadForAsync(StaffId physician, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var mine = await db.Records.AsNoTracking()
            .Where(r => r.RecordType == RecordCodes.NutritionGuidance && r.NutritionRequestedBy == physician)
            .Select(r => r.Id).ToListAsync(ct);
        var states = await ReadStatesAsync(mine, physician, ct);
        return states.Where(s => s.Value is NutritionRecordReadState.Unread or NutritionRecordReadState.UnreadCorrected or NutritionRecordReadState.VoidedUnacknowledged)
            .ToDictionary(s => s.Key, s => s.Value);
    }

    // ---- 公開の読み（4.2） ----

    public async Task<IReadOnlyDictionary<NutritionRequestRef, NutritionRequestRecordSummary>> GetByRequestsAsync(
        IReadOnlyCollection<NutritionRequestRef> requests, NutritionSummaryViewer viewer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(viewer);
        await unitOfWork.BeginAsync(cancellationToken);
        var ids = requests.Distinct().Select(r => (NutritionRequestRef?)r).ToList();
        var linked = await db.Records.AsNoTracking()
            .Where(r => r.RecordType == RecordCodes.NutritionGuidance && ids.Contains(r.NutritionRequestId))
            .ToListAsync(cancellationToken);
        var recordIds = linked.Select(r => r.Id).ToList();
        var versions = await db.Versions.AsNoTracking().Where(v => recordIds.Contains(v.RecordId))
            .Select(v => new { v.RecordId, v.VersionNumber, v.FinalizedAt, v.ClinicalAt, v.Author }).ToListAsync(cancellationToken);
        var voided = (await db.Voidings.AsNoTracking().Where(x => recordIds.Contains(x.RecordId)).Select(x => new { x.RecordId, x.VoidedAt }).ToListAsync(cancellationToken))
            .ToDictionary(x => x.RecordId, x => x.VoidedAt);
        var liveDrafts = await records.LiveDrafts.Where(d => recordIds.Contains(d.RecordId))
            .Select(d => new { d.RecordId, d.Author, d.VersionNumber, d.LastDraftedAt }).ToListAsync(cancellationToken);
        var states = viewer.ReadStatesOf is { } who
            ? await ReadStatesAsync(recordIds, who, cancellationToken)
            : new Dictionary<RecordId, NutritionRecordReadState>();

        var result = new Dictionary<NutritionRequestRef, NutritionRequestRecordSummary>();
        foreach (var request in requests.Distinct())
        {
            var mine = linked.Where(r => r.NutritionRequestId == request).OrderBy(r => r.CreatedAt).ThenBy(r => r.Id.Value).ToList();
            if (mine.Count == 0)
            {
                result[request] = NutritionRequestRecordSummary.None;
                continue;
            }

            var finalized = new List<(NutritionRecordSummaryItem Item, DateTimeOffset FirstFinalizedAt)>();
            var live = new List<NutritionLiveRecord>();
            var voidedItems = new List<NutritionVoidedRecordItem>();
            var myDrafts = new List<(NutritionMyDraftItem Item, DateTimeOffset LastDraftedAt)>();
            var otherAuthors = new HashSet<StaffId>();
            var openDrafts = 0;
            foreach (var r in mine)
            {
                var vs = versions.Where(v => v.RecordId == r.Id).ToList();
                var hasDraft = liveDrafts.Any(d => d.RecordId == r.Id);
                foreach (var d in liveDrafts.Where(d => d.RecordId == r.Id))
                {
                    openDrafts++;
                    if (viewer.DraftsOf == d.Author)
                    {
                        myDrafts.Add((new NutritionMyDraftItem(r.Id, r.EncounterId!.Value, d.VersionNumber), d.LastDraftedAt));
                    }
                    else
                    {
                        otherAuthors.Add(d.Author); // 書き手だけ。記録 ID・受付・時刻は渡さない（REQ-302 の4）
                    }
                }

                // 依頼した医師本人のときだけ値を返す（ReadStatesAsync が今の職員で絞るのに加えて、ここでも照らす）。
                NutritionRecordReadState? stateForViewer = viewer.ReadStatesOf is { } reader && r.NutritionRequestedBy == reader && states.TryGetValue(r.Id, out var s) ? s : null;
                var isVoided = voided.TryGetValue(r.Id, out var voidedAt);
                if (vs.Count > 0 && !isVoided)
                {
                    var latest = vs.MaxBy(v => v.VersionNumber)!;
                    finalized.Add((new NutritionRecordSummaryItem(
                        r.Id, latest.VersionNumber, latest.Author, latest.FinalizedAt, latest.ClinicalAt, false, stateForViewer), vs.Min(v => v.FinalizedAt)));
                    live.Add(new NutritionLiveRecord(r.Id, r.Author, "finalized"));
                }
                else if (vs.Count > 0)
                {
                    var latest = vs.MaxBy(v => v.VersionNumber)!;
                    voidedItems.Add(new NutritionVoidedRecordItem(r.Id, latest.VersionNumber, latest.Author, voidedAt, stateForViewer));
                    if (hasDraft)
                    {
                        live.Add(new NutritionLiveRecord(r.Id, r.Author, "finalized")); // 取消の後に下書きは残らない（所有者のトリガー）。残っていれば今までどおり生きていると数える
                    }
                }
                else if (hasDraft)
                {
                    live.Add(new NutritionLiveRecord(r.Id, r.Author, "draft"));
                }
            }

            result[request] = new NutritionRequestRecordSummary(
                live.Count > 0, finalized.Count > 0, openDrafts,
                finalized.OrderBy(f => f.FirstFinalizedAt).Select(f => f.Item).ToList(), live,
                voidedItems.OrderByDescending(v => v.VoidedAt).ThenBy(v => v.RecordId.Value).ToList(),
                myDrafts.OrderBy(d => d.LastDraftedAt).ThenBy(d => d.Item.RecordId.Value).Select(d => d.Item).ToList(),
                otherAuthors.OrderBy(a => a.Value).ToList());
        }

        return result;
    }

    public async Task<IReadOnlyList<NutritionOpenDraft>> ListOpenDraftsOfPatientAsync(PatientId patient, StaffId author, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        // 患者・書き手・種類の3つを SQL の条件に入れる（「依頼なし」の下書きは依頼から辿れず、患者から引くので混ざりやすい。HZ-010）。
        var rows = await (from r in db.Records.AsNoTracking()
                          join d in records.LiveDrafts on r.Id equals d.RecordId
                          where r.PatientId == patient && d.Author == author && r.RecordType == RecordCodes.NutritionGuidance
                          orderby d.LastDraftedAt, r.Id
                          select new { r.Id, r.PatientId, r.EncounterId, d.VersionNumber, r.CreatedAt, d.LastDraftedAt, r.NutritionRequestId, r.NutritionRequestedBy })
            .ToListAsync(cancellationToken);
        return rows.Select(x => new NutritionOpenDraft(
            x.Id, x.PatientId, x.EncounterId!.Value, x.VersionNumber, x.VersionNumber == 1 ? x.CreatedAt : null, x.LastDraftedAt, x.NutritionRequestId, x.NutritionRequestedBy)).ToList();
    }

    public async Task<EncounterNutritionRecordsForBilling> ListForBillingAsync(EncounterId encounter, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        EncounterId? key = encounter;
        var rows = await db.Records.AsNoTracking()
            .Where(r => r.RecordType == RecordCodes.NutritionGuidance && r.EncounterId == key)
            .Select(r => new { r.Id, r.PatientId, r.EncounterId, r.NutritionRequestId, r.CreatedAt })
            .ToListAsync(cancellationToken);
        var recordIds = rows.Select(r => r.Id).ToList();
        var versions = await db.Versions.AsNoTracking().Where(v => recordIds.Contains(v.RecordId))
            .Select(v => new { v.Id, v.RecordId, v.VersionNumber, v.ClinicalAt, v.GuidanceMinutes, v.GuidanceForm, v.Author })
            .ToListAsync(cancellationToken);
        var voided = (await db.Voidings.AsNoTracking().Where(x => recordIds.Contains(x.RecordId)).Select(x => x.RecordId).ToListAsync(cancellationToken)).ToHashSet();
        var drafts = await records.LiveDrafts.Where(d => recordIds.Contains(d.RecordId)).Select(d => new { d.RecordId, d.Author }).ToListAsync(cancellationToken);

        var finalized = new List<(FinalizedNutritionRecordForBilling Item, DateTimeOffset CreatedAt)>();
        foreach (var r in rows.Where(r => !voided.Contains(r.Id)))
        {
            if (versions.Where(v => v.RecordId == r.Id).MaxBy(v => v.VersionNumber) is not { } latest)
            {
                continue; // 確定した版がない（下書きだけの）記録は送らない
            }

            // 栄養指導の確定した版は時間・形を持つ（records.record_version の CHECK）。読めなければ不具合として止める（値は文言に入れない）。
            if (latest.GuidanceMinutes is not short minutes || !GuidanceFormCodes.TryParse(latest.GuidanceForm, out var form))
            {
                throw new InvalidOperationException("栄養指導の記録の確定した版に時間・形がありません。");
            }

            finalized.Add((new FinalizedNutritionRecordForBilling(r.Id, latest.Id, latest.VersionNumber, r.PatientId, r.EncounterId!.Value, latest.ClinicalAt, minutes, form,
                r.NutritionRequestId, latest.Author), r.CreatedAt));
        }

        return new EncounterNutritionRecordsForBilling(
            finalized.OrderBy(f => f.Item.ClinicalAt).ThenBy(f => f.CreatedAt).ThenBy(f => f.Item.RecordId.Value).Select(f => f.Item).ToList(),
            drafts.Count, drafts.Select(d => d.Author).Distinct().ToList());
    }

    public async Task<IReadOnlyDictionary<EncounterId, EncounterNutritionRecordFacts>> GetEncounterFactsManyAsync(
        IReadOnlyCollection<EncounterId> encounters, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(encounters);
        var result = encounters.Distinct().ToDictionary(e => e, _ => EncounterNutritionRecordFacts.None);
        if (result.Count == 0)
        {
            return result;
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var keys = result.Keys.Select(e => (EncounterId?)e).ToList();
        var rows = await db.Records.AsNoTracking()
            .Where(r => r.RecordType == RecordCodes.NutritionGuidance && keys.Contains(r.EncounterId))
            .Select(r => new { r.Id, r.EncounterId })
            .ToListAsync(cancellationToken);
        var recordIds = rows.Select(r => r.Id).ToList();
        var versions = await db.Versions.AsNoTracking().Where(v => recordIds.Contains(v.RecordId))
            .Select(v => new { v.Id, v.RecordId, v.VersionNumber, v.FinalizedAt }).ToListAsync(cancellationToken);
        var voidings = await db.Voidings.AsNoTracking().Where(x => recordIds.Contains(x.RecordId)).Select(x => new { x.RecordId, x.VoidedAt }).ToListAsync(cancellationToken);
        foreach (var group in rows.GroupBy(r => r.EncounterId!.Value))
        {
            if (!result.ContainsKey(group.Key))
            {
                throw new InvalidOperationException("栄養指導の記録の読みが、頼んでいない受付の行を返しました。");
            }

            var ids = group.Select(r => r.Id).ToHashSet();
            var voidedIds = voidings.Where(x => ids.Contains(x.RecordId)).Select(x => x.RecordId).ToHashSet();
            var current = versions.Where(v => ids.Contains(v.RecordId) && !voidedIds.Contains(v.RecordId)).GroupBy(v => v.RecordId)
                .Select(g => g.MaxBy(v => v.VersionNumber)!.Id).ToHashSet();
            var last = versions.Where(v => ids.Contains(v.RecordId)).Select(v => (DateTimeOffset?)v.FinalizedAt)
                .Concat(voidings.Where(x => ids.Contains(x.RecordId)).Select(x => (DateTimeOffset?)x.VoidedAt)).Max();
            result[group.Key] = new EncounterNutritionRecordFacts(current, voidedIds, last);
        }

        return result;
    }

    public async Task<IReadOnlyCollection<NutritionRequestRef>> ListRequestsFinalizedOnAsync(DateOnly serviceDate, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        // Npgsql は UTC の時刻だけを timestamptz に渡せる（日本の日の始まりは +09:00 で返るので UTC に直す）。
        var dayStart = RecordStore.StartOfServiceDate(serviceDate).ToUniversalTime();
        var dayEnd = RecordStore.StartOfServiceDate(serviceDate.AddDays(1)).ToUniversalTime();
        var rows = await (from r in db.Records.AsNoTracking()
                          join v in db.Versions.AsNoTracking() on r.Id equals v.RecordId
                          where r.RecordType == RecordCodes.NutritionGuidance && r.NutritionRequestId != null
                                && v.FinalizedAt >= dayStart && v.FinalizedAt < dayEnd
                                && !db.Voidings.Any(x => x.RecordId == r.Id)
                          select r.NutritionRequestId).Distinct().ToListAsync(cancellationToken);
        return rows.Select(r => r!.Value).ToList();
    }
}
