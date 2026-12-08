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
    : IEncounterRecordPresence, IEncounterRecordFacts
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

    /// <summary>DB の今の時刻（トランザクションの開始の時刻）。</summary>
    public async Task<DateTimeOffset> NowAsync(CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        return (await db.Database.SqlQuery<DateTimeOffset>($"""SELECT now() AS "Value" """).ToListAsync(ct)).Single();
    }

    /// <summary>
    /// 記録の最新の下書きの行を FOR UPDATE で読む（同じ下書きへの保存・確定を1件ずつにする。visit-flow.md 6.2・6.3節）。M2.5 は版1だけ。
    /// </summary>
    public Task<RecordDraftRow?> LockLatestDraftAsync(RecordId record, CancellationToken ct)
    {
        var id = record.Value;
        return db.Drafts
            .FromSql($"SELECT * FROM records.record_draft WHERE record_id = {id} ORDER BY version_number DESC LIMIT 1 FOR UPDATE")
            .AsNoTracking()
            .SingleOrDefaultAsync(ct);
    }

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
                clinical_at = {clinicalAt}, revision = revision + 1, last_drafted_at = now()
            WHERE tenant_id = {tenantId} AND record_id = {draft.RecordId.Value} AND version_number = {draft.VersionNumber}
              AND revision = {draft.Revision} AND finalized_version_id IS NULL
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
              AND revision = {draft.Revision} AND finalized_version_id IS NULL
            """, ct);
        if (updated != 1)
        {
            throw new InvalidOperationException("下書きを確定済みにできませんでした（ロックの下で起きないはずの食い違い）。");
        }
    }

    // ---- 受付が頼る口 ----

    /// <summary>下書きを含め、受付に記録が1件でもあるか（受付の取消の確かめ。受付の行のロックの下で呼ばれる。visit-flow.md 6.4節）。</summary>
    public async Task<bool> HasAnyRecordAsync(EncounterId encounter, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        return await db.Records.AsNoTracking().AnyAsync(r => r.EncounterId == encounter, cancellationToken);
    }

    /// <summary>受付の確定した医師の記録の件数と、最後に確定した時刻（visit-flow.md 4.2節）。</summary>
    public async Task<EncounterRecordFacts> GetAsync(EncounterId encounter, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var versions = await (from r in db.Records.AsNoTracking()
                              join v in db.Versions.AsNoTracking() on r.Id equals v.RecordId
                              where r.EncounterId == encounter && r.RecordType == RecordCodes.PhysicianSoap
                              select new { v.RecordId, v.FinalizedAt }).ToListAsync(cancellationToken);
        return new EncounterRecordFacts(
            versions.Select(v => v.RecordId).Distinct().Count(),
            versions.Count == 0 ? null : versions.Max(v => v.FinalizedAt));
    }
}

/// <summary>保存する下書きの中身（入力の検査を通ったもの）。</summary>
internal sealed record DraftContent(string Subjective, string Objective, string Assessment, string Plan, DateTimeOffset ClinicalAt)
{
    /// <summary>全部の欄が空（空白だけを含む）か（REQ-303 の1）。</summary>
    public static bool AllBlank(string subjective, string objective, string assessment, string plan) =>
        string.IsNullOrWhiteSpace(subjective) && string.IsNullOrWhiteSpace(objective) && string.IsNullOrWhiteSpace(assessment) && string.IsNullOrWhiteSpace(plan);
}
