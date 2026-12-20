using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Records;

/// <summary>
/// 栄養指導の記録の読み（#538、docs/specs/nutrition-records.md 3.5・4.2・5.4）。依頼した医師ごとの読みの状態は列に持たず、ここの1つの照会
/// （<see cref="ReadStatesAsync"/>）で決める。未読の一覧・依頼の読みの要約・版の読みが同じ照会を通る。公開の読み <see cref="INutritionRecordFacts"/> を実装する。
/// どれも作業の単位のトランザクションの中で動く。中身（4欄）は返さない。
/// </summary>
internal sealed class NutritionRecordStore(RecordsDbContext db, IUnitOfWork unitOfWork, RecordStore records) : INutritionRecordFacts
{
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
        IReadOnlyCollection<NutritionRequestRef> requests, StaffId? viewer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requests);
        await unitOfWork.BeginAsync(cancellationToken);
        var ids = requests.Distinct().Select(r => (NutritionRequestRef?)r).ToList();
        var linked = await db.Records.AsNoTracking()
            .Where(r => r.RecordType == RecordCodes.NutritionGuidance && ids.Contains(r.NutritionRequestId))
            .ToListAsync(cancellationToken);
        var recordIds = linked.Select(r => r.Id).ToList();
        var versions = await db.Versions.AsNoTracking().Where(v => recordIds.Contains(v.RecordId))
            .Select(v => new { v.RecordId, v.VersionNumber, v.FinalizedAt, v.ClinicalAt, v.Author }).ToListAsync(cancellationToken);
        var voided = (await db.Voidings.AsNoTracking().Where(x => recordIds.Contains(x.RecordId)).Select(x => x.RecordId).ToListAsync(cancellationToken)).ToHashSet();
        var liveDrafts = await records.LiveDrafts.Where(d => recordIds.Contains(d.RecordId))
            .Select(d => new { d.RecordId, d.Author }).ToListAsync(cancellationToken);
        var states = viewer is { } who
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
            var openDrafts = 0;
            foreach (var r in mine)
            {
                var vs = versions.Where(v => v.RecordId == r.Id).ToList();
                var hasDraft = liveDrafts.Any(d => d.RecordId == r.Id);
                openDrafts += liveDrafts.Count(d => d.RecordId == r.Id);
                var isVoided = voided.Contains(r.Id);
                if (vs.Count > 0 && !isVoided)
                {
                    var latest = vs.MaxBy(v => v.VersionNumber)!;
                    finalized.Add((new NutritionRecordSummaryItem(
                        r.Id, latest.VersionNumber, latest.Author, latest.FinalizedAt, latest.ClinicalAt, false,
                        r.NutritionRequestedBy == viewer && states.TryGetValue(r.Id, out var s) ? s : null), vs.Min(v => v.FinalizedAt)));
                    live.Add(new NutritionLiveRecord(r.Id, r.Author, "finalized"));
                }
                else if (hasDraft)
                {
                    live.Add(new NutritionLiveRecord(r.Id, r.Author, vs.Count > 0 ? "finalized" : "draft"));
                }
            }

            result[request] = new NutritionRequestRecordSummary(
                live.Count > 0, finalized.Count > 0, openDrafts,
                finalized.OrderBy(f => f.FirstFinalizedAt).Select(f => f.Item).ToList(), live);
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
