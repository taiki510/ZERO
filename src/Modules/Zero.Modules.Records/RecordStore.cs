using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Reception;

namespace Zero.Modules.Records;

/// <summary>
/// 記録の読み書きの中身（docs/specs/visit-flow.md 5.2・6.2・6.3節）。公開の口（受付の <see cref="IEncounterRecordPresence"/>、
/// <see cref="IEncounterRecordFacts"/>）を実装し、記録の API（<see cref="RecordsEndpoints"/>）もこれを使う。どれも作業の単位のトランザクションの中で動く。
/// 時刻は DB の now()（トランザクションの開始の時刻）から取り、端末やアプリの時計を使わない（REQ-320 の2）。
/// </summary>
internal sealed class RecordStore(RecordsDbContext db, IUnitOfWork unitOfWork, ICurrentUser user, ITenantContext tenant)
    : IEncounterRecordPresence, IEncounterRecordFacts, IEncounterRecordStateSource
{
    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    public RecordsDbContext Db => db;

    public StaffId CurrentStaff => user.StaffId ?? throw new InvalidOperationException("職員でない利用者が記録の操作を呼びました。");

    /// <summary>診療の日時を Asia/Tokyo の日付にする（受付の診療日と比べる。visit-flow.md 13節の1）。</summary>
    public static DateOnly ServiceDateOf(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, Tokyo).DateTime);

    /// <summary>Asia/Tokyo のその日の始まり（期間の絞り込みの境。診療日は Asia/Tokyo で数える。visit-flow.md 13節の1）。</summary>
    public static DateTimeOffset StartOfServiceDate(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, Tokyo.GetUtcOffset(local));
    }

    /// <summary>日本の時刻にする（引用の文の測った日時。record-quotations.md 6.5）。</summary>
    public static DateTimeOffset InJapan(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, Tokyo);

    /// <summary>DB の今の時刻（トランザクションの開始の時刻）。</summary>
    public async Task<DateTimeOffset> NowAsync(CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        return (await db.Database.SqlQuery<DateTimeOffset>($"""SELECT now() AS "Value" """).ToListAsync(ct)).Single();
    }

    /// <summary>
    /// 記録の最新の下書きの行（版・試みの番号の大きいもの）を FOR UPDATE で読む（同じ下書きへの保存・確定を1件ずつにする。visit-flow.md 6.2・6.3節、
    /// record-corrections.md 5.2）。
    /// </summary>
    public Task<RecordDraftRow?> LockLatestDraftAsync(RecordId record, CancellationToken ct)
    {
        var id = record.Value;
        return db.Drafts
            .FromSql($"SELECT * FROM records.record_draft WHERE record_id = {id} ORDER BY version_number DESC, attempt_number DESC LIMIT 1 FOR UPDATE")
            .AsNoTracking()
            .SingleOrDefaultAsync(ct);
    }

    /// <summary>版・試みを指した下書きの行を FOR UPDATE で読む（破棄。record-corrections.md 6.5）。</summary>
    public Task<RecordDraftRow?> LockDraftAsync(RecordId record, int versionNumber, short attemptNumber, CancellationToken ct)
    {
        var id = record.Value;
        return db.Drafts
            .FromSql($"SELECT * FROM records.record_draft WHERE record_id = {id} AND version_number = {versionNumber} AND attempt_number = {attemptNumber} FOR UPDATE")
            .AsNoTracking()
            .SingleOrDefaultAsync(ct);
    }

    /// <summary>
    /// 記録ごとの勧告ロック（トランザクションの終わりで外れる。record-corrections.md 5.4）。所有者のトリガーと同じ鍵なので、取消と版・下書きの追加、
    /// 2つの書き直しの作成を、同じ記録について1件ずつにする。アプリは、確かめる前にこのロックを取る（409 の理由を正しく返すため）。
    /// </summary>
    public async Task LockRecordAsync(RecordId record, CancellationToken ct)
    {
        var tenantId = tenant.Required.Value;
        var key = $"{tenantId}:{record.Value}";
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, {RecordsModule.RecordLockSeed}))", ct);
    }

    /// <summary>
    /// 測定の項目を足す・変える操作を、医療機関ごとに1件ずつにする勧告ロック（トランザクションの終わりで外れる。preinterview.md 17.4）。同時の2人が同じに見える名前を
    /// 使わないようにする。表のロックにしないのは、ほかの医療機関の操作と取り込みを待たせないため。予診の記録はこのロックを取らないので待たない。
    /// </summary>
    public Task LockMeasurementItemsAsync(CancellationToken ct) => LockMeasurementItemsAsync(db, tenant.Required, ct);

    /// <summary>開発用の種の道具（<see cref="RecordsModule"/>）からも使う形。</summary>
    internal static async Task LockMeasurementItemsAsync(RecordsDbContext db, TenantId tenant, CancellationToken ct)
    {
        var key = $"records.measurement_item:{tenant.Value}";
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
    }

    /// <summary>その下書きの試みを破棄したか。</summary>
    public Task<RecordDraftDiscardRow?> DiscardOfAsync(RecordDraftRow draft, CancellationToken ct) =>
        db.Discards.AsNoTracking().SingleOrDefaultAsync(
            x => x.RecordId == draft.RecordId && x.VersionNumber == draft.VersionNumber && x.AttemptNumber == draft.AttemptNumber, ct);

    /// <summary>記録の取消の行（なければ null）。</summary>
    public Task<RecordVoidingRow?> VoidingOfAsync(RecordId record, CancellationToken ct) =>
        db.Voidings.AsNoTracking().SingleOrDefaultAsync(x => x.RecordId == record, ct);

    /// <summary>破棄していない確定前の下書き（生きている下書き）の行。</summary>
    public IQueryable<RecordDraftRow> LiveDrafts =>
        db.Drafts.AsNoTracking().Where(d => d.FinalizedVersionId == null
            && !db.Discards.Any(x => x.RecordId == d.RecordId && x.VersionNumber == d.VersionNumber && x.AttemptNumber == d.AttemptNumber));

    /// <summary>
    /// 生きている記録（破棄していない確定前の下書きがあるか、確定した版があり取消していない記録。record-corrections.md 4.2・3.4.2）の行。
    /// </summary>
    public IQueryable<ClinicalRecordRow> LiveRecords =>
        db.Records.AsNoTracking().Where(r =>
            LiveDrafts.Any(d => d.RecordId == r.Id)
            || (db.Versions.Any(v => v.RecordId == r.Id) && !db.Voidings.Any(x => x.RecordId == r.Id)));

    /// <summary>
    /// 下書きの4欄・診療の日時を書き、revision を1つ増やし、最後に保存した時刻を DB の now() にする。
    /// 条件に読んだ revision と「確定していない」を入れ、1行も変わらなければ不具合として例外にする（行のロックを取っているので通常は起きない）。
    /// </summary>
    public async Task SaveDraftAsync(RecordDraftRow draft, DraftContent content, CancellationToken ct)
    {
        var tenantId = tenant.Required.Value;
        var clinicalAt = content.ClinicalAt.ToUniversalTime();
        var updated = await db.Database.ExecuteSqlAsync($"""
            UPDATE records.record_draft
            SET subjective = {content.Subjective}, objective = {content.Objective}, assessment = {content.Assessment}, plan = {content.Plan},
                clinical_at = {clinicalAt}, correction_reason = {content.CorrectionReason},
                guidance_minutes = {content.GuidanceMinutes}, guidance_form = {content.GuidanceForm},
                revision = revision + 1, last_drafted_at = now()
            WHERE tenant_id = {tenantId} AND record_id = {draft.RecordId.Value} AND version_number = {draft.VersionNumber}
              AND attempt_number = {draft.AttemptNumber} AND revision = {draft.Revision} AND finalized_version_id IS NULL
            """, ct);
        if (updated != 1)
        {
            throw new InvalidOperationException("下書きを保存できませんでした（ロックの下で起きないはずの食い違い）。");
        }
    }

    /// <summary>下書きに確定した版を結び付ける（同じ記録の版だけを指せることは外部キーが守る）。</summary>
    public async Task MarkFinalizedAsync(RecordDraftRow draft, RecordVersionId version, CancellationToken ct)
    {
        var tenantId = tenant.Required.Value;
        var updated = await db.Database.ExecuteSqlAsync($"""
            UPDATE records.record_draft SET finalized_version_id = {version.Value}
            WHERE tenant_id = {tenantId} AND record_id = {draft.RecordId.Value} AND version_number = {draft.VersionNumber}
              AND attempt_number = {draft.AttemptNumber} AND revision = {draft.Revision} AND finalized_version_id IS NULL
            """, ct);
        if (updated != 1)
        {
            throw new InvalidOperationException("下書きを確定済みにできませんでした（ロックの下で起きないはずの食い違い）。");
        }
    }

    // ---- 受付が頼る口 ----

    /// <summary>
    /// 受付の取消の 409 で残っている種類として示す符号（栄養指導の記録でない記録。#531、preinterview.md 6.7）。栄養指導の記録は
    /// <see cref="NutritionRecordStore"/> が別の符号で数える（nutrition-records.md 7.7 の A5、#1126）。
    /// </summary>
    public string RecordKind => "clinical_record";

    /// <summary>
    /// 受付に生きている記録が1件でもあるか（受付の取消の確かめ。受付の行のロックの下で呼ばれる。visit-flow.md 6.4節）。破棄した下書きしかない記録・
    /// 取消した記録は数えない（#422、record-corrections.md 4.2・6.6）。「医師の SOAP だけ」とは書かない：追記や後で足す種類がどちらにも数えられず、
    /// 記録のある受付を取り消せてしまう（#1126 の A5）。
    /// </summary>
    public async Task<bool> HasAnyRecordAsync(EncounterId encounter, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        return await LiveRecords.AnyAsync(r => r.EncounterId == encounter && r.RecordType != RecordCodes.NutritionGuidance, cancellationToken);
    }

    /// <summary>
    /// 受付の医師の記録の事実（visit-flow.md 4.2節、record-corrections.md 4.2）：取消していない確定した記録の件数と、版1の確定・訂正の確定・取消の最後の時刻。
    /// 取消した記録の版の時刻も最後の時刻に数える。時刻はどれも DB の now() で入れた値。
    /// </summary>
    public async Task<EncounterRecordFacts> GetAsync(EncounterId encounter, CancellationToken cancellationToken) =>
        (await GetManyAsync([encounter], cancellationToken))[encounter];

    /// <summary>受付の集まりの記録の事実（<see cref="GetAsync(EncounterId, CancellationToken)"/> と同じ決まり。記録のない受付は値0）。</summary>
    public async Task<IReadOnlyDictionary<EncounterId, EncounterRecordFacts>> GetManyAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(encounters);
        await unitOfWork.BeginAsync(cancellationToken);
        var ids = encounters.Distinct().Select(e => (EncounterId?)e).ToList();
        var versions = await (from r in db.Records.AsNoTracking()
                              join v in db.Versions.AsNoTracking() on r.Id equals v.RecordId
                              where ids.Contains(r.EncounterId) && r.RecordType == RecordCodes.PhysicianSoap
                              select new { r.EncounterId, v.RecordId, v.VersionNumber, v.FinalizedAt }).ToListAsync(cancellationToken);
        var voidings = await (from r in db.Records.AsNoTracking()
                              join x in db.Voidings.AsNoTracking() on r.Id equals x.RecordId
                              where ids.Contains(r.EncounterId) && r.RecordType == RecordCodes.PhysicianSoap
                              select new { r.EncounterId, x.RecordId, x.VoidedAt }).ToListAsync(cancellationToken);
        var result = new Dictionary<EncounterId, EncounterRecordFacts>();
        foreach (var id in ids)
        {
            var mine = versions.Where(v => v.EncounterId == id).ToList();
            var myVoidings = voidings.Where(x => x.EncounterId == id).ToList();
            var voided = myVoidings.Select(x => x.RecordId).ToHashSet();
            result[id!.Value] = new EncounterRecordFacts(
                mine.Select(v => v.RecordId).Distinct().Count(rid => !voided.Contains(rid)),
                mine.Where(v => v.VersionNumber == 1).Select(v => (DateTimeOffset?)v.FinalizedAt).Max(),
                mine.Where(v => v.VersionNumber > 1).Select(v => (DateTimeOffset?)v.FinalizedAt).Max(),
                myVoidings.Select(x => (DateTimeOffset?)x.VoidedAt).Max(),
                mine.Count + myVoidings.Count);
        }

        return result;
    }

    /// <summary>受付ごとの記録の状態（受付一覧の「記録はすべて取消」の印。record-corrections.md 4.2・7.5）。記録のない受付は返さない。</summary>
    public async Task<IReadOnlyDictionary<EncounterId, EncounterRecordState>> GetAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var ids = encounters.Select(e => (EncounterId?)e).ToList();
        var rows = await db.Records.AsNoTracking()
            .Where(r => ids.Contains(r.EncounterId) && r.RecordType == RecordCodes.PhysicianSoap)
            .Select(r => new
            {
                r.EncounterId,
                Live = LiveDrafts.Any(d => d.RecordId == r.Id) || (db.Versions.Any(v => v.RecordId == r.Id) && !db.Voidings.Any(x => x.RecordId == r.Id)),
                Voided = db.Voidings.Any(x => x.RecordId == r.Id),
            })
            .ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.EncounterId!.Value)
            .ToDictionary(g => g.Key, g => new EncounterRecordState(g.Any(r => r.Live), g.Any(r => r.Voided)));
    }
}

/// <summary>保存する下書きの中身（入力の検査を通ったもの）。指導の時間・形は栄養指導の記録だけ（医師の記録は常に null。#538）。</summary>
internal sealed record DraftContent(
    string Subjective, string Objective, string Assessment, string Plan, DateTimeOffset ClinicalAt, string? CorrectionReason = null,
    short? GuidanceMinutes = null, string? GuidanceForm = null)
{
    /// <summary>全部の欄が空（空白だけを含む）か（REQ-303 の1）。</summary>
    public static bool AllBlank(string subjective, string objective, string assessment, string plan) =>
        string.IsNullOrWhiteSpace(subjective) && string.IsNullOrWhiteSpace(objective) && string.IsNullOrWhiteSpace(assessment) && string.IsNullOrWhiteSpace(plan);
}
