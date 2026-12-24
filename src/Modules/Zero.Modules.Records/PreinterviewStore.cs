using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Reception;

namespace Zero.Modules.Records;

/// <summary>
/// 予診の読み書きの中身（docs/specs/preinterview.md 6節、ADR-0043）。受付の取消を止める口（<see cref="IEncounterRecordPresence"/>。種類 <c>preinterview</c>）を
/// 医師の記録とは別の実装として持つ（受付一覧の「記録はすべて取消」の印 <see cref="IEncounterRecordStateSource"/> には数えない。6.7）。
/// どれも作業の単位のトランザクションの中で動く。
/// </summary>
internal sealed class PreinterviewStore(RecordsDbContext db, IUnitOfWork unitOfWork, IStaffDirectory staffDirectory, RecordStore records) : IEncounterRecordPresence
{
    public const string Kind = "preinterview";

    public RecordsDbContext Db => db;

    public StaffId CurrentStaff => records.CurrentStaff;

    public string RecordKind => Kind;

    /// <summary>取消していない予診が1件でもあれば true（6.7。予診のある受付は取り消せない）。</summary>
    public async Task<bool> HasAnyRecordAsync(EncounterId encounter, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        return await db.Preinterviews.AsNoTracking()
            .AnyAsync(p => p.EncounterId == encounter && !db.PreinterviewVoidings.Any(v => v.PreinterviewId == p.Id), cancellationToken);
    }

    public Task<bool> CanAsync(Operation operation, CancellationToken ct) => staffDirectory.CanStaffPerformAsync(CurrentStaff, operation, ct);

    /// <summary>
    /// 予診を読む範囲（6.8 の管理栄養士の絞り込み）。preinterview.record.view を持てば全部、なければ height_weight.view で身長・体重だけ、どちらもなければ読めない。
    /// </summary>
    public async Task<PreinterviewReadScope> ReadScopeAsync(CancellationToken ct)
    {
        if (await CanAsync(Operation.PreinterviewRecordView, ct))
        {
            return PreinterviewReadScope.Full;
        }

        return await CanAsync(Operation.PreinterviewHeightWeightRecordView, ct) ? PreinterviewReadScope.HeightWeightOnly : PreinterviewReadScope.None;
    }

    /// <summary>
    /// 記録した職種（5.3）：看護師の職種を持てば nurse、なければ医師なら physician、なければ dietitian。職種そのものは Access の外に出ていないので、
    /// 職種で決まる操作（看護記録の作成は看護師だけ、医師の記録は医師だけ。REQ-701 の表。△ のない行）で見分ける。
    /// </summary>
    public async Task<string> ProfessionAsync(CancellationToken ct)
    {
        if (await CanAsync(Operation.NursingRecordWrite, ct))
        {
            return RecordKinds.Nurse;
        }

        return await CanAsync(Operation.PhysicianRecordWrite, ct) ? RecordKinds.Physician : RecordKinds.Dietitian;
    }

    /// <summary>予診の今の版（版の番号が最大のもの）。</summary>
    public Task<PreinterviewVersionRow> CurrentVersionAsync(PreinterviewId preinterview, CancellationToken ct) =>
        db.PreinterviewVersions.AsNoTracking().Where(v => v.PreinterviewId == preinterview).OrderByDescending(v => v.VersionNumber).FirstAsync(ct);

    /// <summary>版の測定値と項目（項目の名前・標準の種類を添える）。</summary>
    public async Task<Dictionary<PreinterviewVersionId, List<(PreinterviewMeasurementRow Row, MeasurementItemRow Item)>>> MeasurementsAsync(
        IReadOnlyCollection<PreinterviewVersionId> versions, CancellationToken ct)
    {
        var ids = versions.Distinct().ToList();
        var rows = await (from m in db.PreinterviewMeasurements.AsNoTracking()
                          join i in db.MeasurementItems.AsNoTracking() on m.ItemId equals i.Id
                          where ids.Contains(m.VersionId)
                          orderby i.DisplayOrder, i.Code
                          select new { m, i }).ToListAsync(ct);
        var result = ids.ToDictionary(v => v, _ => new List<(PreinterviewMeasurementRow, MeasurementItemRow)>());
        foreach (var r in rows)
        {
            result[r.m.VersionId].Add((r.m, r.i));
        }

        return result;
    }

    /// <summary>
    /// M3-06（#535。O欄への引用）が使う読み（6.9）：その患者の、取消していない予診の今の版の測定値。訂正で置き換えられた版の測定値・取消した予診の測定値は返さない。
    /// 測定値の ID は版ごとに変わる（訂正で新しい行になる）。M3-06 は、引用として送られた測定値の ID を、この読みと同じ条件（今の版・取消なし・下書きの患者と同じ患者）で照らす。
    /// </summary>
    public async Task<IReadOnlyList<QuotableMeasurement>> ListQuotableAsync(PatientId patient, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var current = await (from v in db.PreinterviewVersions.AsNoTracking()
                             where v.PatientId == patient
                                   && !db.PreinterviewVoidings.Any(x => x.PreinterviewId == v.PreinterviewId)
                                   && !db.PreinterviewVersions.Any(n => n.PreinterviewId == v.PreinterviewId && n.VersionNumber > v.VersionNumber)
                             select v).ToListAsync(ct);
        var measurements = await MeasurementsAsync(current.Select(v => v.Id).ToList(), ct);
        return [.. current.SelectMany(v => measurements[v.Id].Select(m => new QuotableMeasurement(
            m.Row.Id, v.Id, v.PreinterviewId, v.PatientId, m.Item.Name, MeasurementCodes.ParseUnit(m.Row.Unit),
            MeasurementValue.Format(m.Row.Value, m.Row.DecimalPlaces), v.MeasuredAt, v.RecordedBy, v.EncounterId, v.VersionNumber, m.Item.StandardKind,
            m.Item.DisplayOrder, m.Item.Id)))
            .OrderBy(q => q.MeasuredAt).ThenBy(q => q.MeasurementId)];
    }

    /// <summary>
    /// 引用した測定値の、その患者の値としての今の状態（record-quotations.md 4.1・6.5。<see cref="ListQuotableAsync"/> と同じ「今の値」の条件）。
    /// その患者の測定値でない ID（見つからない・別の患者・別の医療機関）は結果に含めない。
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, QuotedMeasurementState>> GetMeasurementStatesAsync(PatientId patient, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var wanted = ids.Distinct().ToList();
        var rows = await (from m in db.PreinterviewMeasurements.AsNoTracking()
                          join v in db.PreinterviewVersions.AsNoTracking() on m.VersionId equals v.Id
                          join i in db.MeasurementItems.AsNoTracking() on m.ItemId equals i.Id
                          where wanted.Contains(m.Id) && m.PatientId == patient && v.PatientId == patient
                          select new { m, v, i }).ToListAsync(ct);
        var preinterviews = rows.Select(r => r.v.PreinterviewId).Distinct().ToList();
        var voided = (await db.PreinterviewVoidings.AsNoTracking().Where(x => preinterviews.Contains(x.PreinterviewId)).Select(x => x.PreinterviewId).ToListAsync(ct))
            .ToHashSet();
        var latest = (await db.PreinterviewVersions.AsNoTracking().Where(v => preinterviews.Contains(v.PreinterviewId))
                .Select(v => new { v.PreinterviewId, v.Id, v.VersionNumber }).ToListAsync(ct))
            .GroupBy(v => v.PreinterviewId).ToDictionary(g => g.Key, g => g.MaxBy(v => v.VersionNumber)!.Id);
        var latestIds = latest.Values.ToList();
        var currentByItem = (await db.PreinterviewMeasurements.AsNoTracking().Where(m => latestIds.Contains(m.VersionId))
                .Select(m => new { m.VersionId, m.ItemId, m.Id }).ToListAsync(ct))
            .ToDictionary(m => (m.VersionId, m.ItemId), m => m.Id);
        return rows.ToDictionary(r => r.m.Id, r =>
        {
            var measurement = new QuotableMeasurement(r.m.Id, r.v.Id, r.v.PreinterviewId, r.v.PatientId, r.i.Name, MeasurementCodes.ParseUnit(r.m.Unit),
                MeasurementValue.Format(r.m.Value, r.m.DecimalPlaces), r.v.MeasuredAt, r.v.RecordedBy, r.v.EncounterId, r.v.VersionNumber, r.i.StandardKind, r.i.DisplayOrder,
                r.i.Id);
            if (voided.Contains(r.v.PreinterviewId))
            {
                return new QuotedMeasurementState(QuotationCodes.Withdrawn, null, measurement);
            }

            var current = latest[r.v.PreinterviewId];
            return current == r.v.Id
                ? new QuotedMeasurementState(QuotationCodes.Current, null, measurement)
                : new QuotedMeasurementState(QuotationCodes.Superseded, currentByItem.TryGetValue((current, r.m.ItemId), out var id) ? id : null, measurement);
        });
    }
}

/// <summary>予診を読む範囲（6.8）。</summary>
internal enum PreinterviewReadScope
{
    None,
    HeightWeightOnly,
    Full,
}

/// <summary>引用の候補の測定値1つ（6.9。#535 への約束）。値は項目の桁にそろえた文字。</summary>
internal sealed record QuotableMeasurement(
    Guid MeasurementId, PreinterviewVersionId VersionId, PreinterviewId PreinterviewId, PatientId PatientId, string ItemName, MeasurementUnit Unit, string Value,
    DateTimeOffset MeasuredAt, StaffId RecordedBy, EncounterId EncounterId, int VersionNumber, string? StandardKind, int DisplayOrder, MeasurementItemId ItemId);

/// <summary>引用した測定値の今の状態（current・superseded・withdrawn）と、同じ項目の今の測定値の ID（訂正で置き換わったときだけ）。</summary>
internal sealed record QuotedMeasurementState(string State, Guid? CurrentMeasurementId, QuotableMeasurement Measurement);
