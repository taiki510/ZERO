using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Patients;
using Zero.Modules.Reception;

namespace Zero.Modules.Records;

/// <summary>
/// 確定していない記録の一覧（#1599、REQ-325。docs/specs/unfinalized-records.md）。医師の記録・追記・栄養指導の記録の、確定も破棄もしていない下書きを、
/// 日をまたいで並べる。読むだけで、何も変えない。要求の本文も引数も取らず、自分の分の範囲はセッションの職員だけで決める（3.1）。
/// 患者を開く前に、どれを開くかを選ぶ一覧なので、閲覧の記録（<see cref="IPatientAccessAudit"/>）は呼ばず、一覧を読んだ記録を患者IDなしで1件残す（8節）。
/// </summary>
internal static partial class RecordsEndpoints
{
    /// <summary>一覧の上限（6.4）。超えたら古いほうを返し、truncated と全部の件数で切れたことを示す。</summary>
    internal const int UnfinalizedLimit = 200;

    private static void MapUnfinalized(IEndpointRouteBuilder api)
    {
        api.MapGet("/unfinalized-records", UnfinalizedMineAsync).RequireAnyOperation(Operation.PhysicianRecordWrite, Operation.NutritionRecordWrite);
        // 左の列の件数。自動の読み直しから呼ぶので無操作の時刻を進めず、患者の情報を返さないので監査も積まない（6.2）。一覧の2つには付けない。
        api.MapGet("/unfinalized-records/count", UnfinalizedMineCountAsync).RequireAnyOperation(Operation.PhysicianRecordWrite, Operation.NutritionRecordWrite)
            .WithMetadata(DoesNotExtendSessionMetadata.Instance);
        api.MapGet("/admin/unfinalized-records", UnfinalizedAllAsync).RequireOperation(Operation.UnfinalizedRecordReadAll);
    }

    /// <summary>
    /// 記録の種類ごとの、書く操作（書き手が今も確定できるかの判定に使う。6.3）。表にない種類を「書ける」「書けない」のどちらにも倒さず、例外にする（既定の枝を作らない）。
    /// 種類を足したら、この表にも足す（抜けは <c>UnfinalizedRecordsImplementationTests</c> が落とす）。
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, Operation> WriteOperationsByRecordType = new Dictionary<string, Operation>(StringComparer.Ordinal)
    {
        [RecordCodes.PhysicianSoap] = Operation.PhysicianRecordWrite,
        [RecordCodes.PhysicianAddendum] = Operation.PhysicianRecordWrite,
        [RecordCodes.NutritionGuidance] = Operation.NutritionRecordWrite,
    };

    /// <summary>一覧の1行に要る列だけ（4欄・訂正の理由・指導の時間と形は DB から読まない。6.4）。</summary>
    private sealed record UnfinalizedRow(
        RecordId RecordId, string RecordType, PatientId PatientId, EncounterId? EncounterId, int VersionNumber, DateTimeOffset ClinicalAt, DateTimeOffset LastDraftedAt,
        StaffId Author, int Total);

    /// <summary>
    /// 生きている下書きと、その記録。3つの口がこの1つの問い合わせを使い、自分の分は書き手の条件だけを足す（6.4）。日・受付の状態・記録の種類では絞らない（4.1）。
    /// </summary>
    private static IQueryable<RecordDraftRow> UnfinalizedDrafts(RecordStore store, StaffId? author) =>
        author is { } staff ? store.LiveDrafts.Where(d => d.Author == staff) : store.LiveDrafts;

    /// <summary>
    /// 診療の日時の古い順に、上限まで読む。下書き・記録・全部の件数を1つの文で読む（分けて読むと、間に確定された記録が混ざったり、件数と行が食い違ったりする）。
    /// </summary>
    private static Task<List<UnfinalizedRow>> ReadUnfinalizedAsync(RecordStore store, StaffId? author, CancellationToken ct)
    {
        var drafts = UnfinalizedDrafts(store, author);
        return (from d in drafts
                join r in store.Db.Records.AsNoTracking() on d.RecordId equals r.Id
                orderby d.ClinicalAt, r.Id
                select new UnfinalizedRow(r.Id, r.RecordType, r.PatientId, r.EncounterId, d.VersionNumber, d.ClinicalAt, d.LastDraftedAt, d.Author, drafts.Count()))
            .Take(UnfinalizedLimit)
            .ToListAsync(ct);
    }

    /// <summary>行に要る、記録の外の値（患者・受付の日）。引けないものがあれば行を落とさずに止める（6.4）。例外の文に値を入れない。</summary>
    private sealed record UnfinalizedContext(IReadOnlyDictionary<PatientId, PatientBanner> Banners, IReadOnlyDictionary<EncounterId, EncounterSummary> Encounters, DateOnly Today)
    {
        /// <summary>記録の行の患者（clinical_record.patient_id）を鍵に引く。受付の患者や並び順で組み合わせない（HZ-010）。</summary>
        public PatientBanner BannerOf(UnfinalizedRow row) =>
            Banners.TryGetValue(row.PatientId, out var banner) ? banner : throw new InvalidOperationException("確定していない記録の患者の識別情報を読めませんでした。");

        public EncounterSummary EncounterOf(UnfinalizedRow row) =>
            row.EncounterId is { } id && Encounters.TryGetValue(id, out var encounter) ? encounter : throw new InvalidOperationException("確定していない記録の受付を読めませんでした。");

        /// <summary>受付一覧の行と同じ、患者の識別情報（6.1）。</summary>
        public object PatientOf(UnfinalizedRow row)
        {
            var banner = BannerOf(row);
            return new
            {
                patientId = row.PatientId.Value,
                patientNumber = banner.PatientNumber.ToString(),
                name = banner.Name,
                nameKana = banner.NameKana,
                birthDate = DayOf(banner.BirthDate),
                age = PatientAge.On(banner.BirthDate, Today),
                sex = SexCodeOf(banner.Sex),
                hasSameKana = banner.HasSameKana,
                hasActiveIdentityLink = banner.ActiveIdentityLinks.Count > 0,
            };
        }
    }

    private static string DayOf(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static async Task<UnfinalizedContext> UnfinalizedContextAsync(
        IReadOnlyList<UnfinalizedRow> rows, DateTimeOffset now, IPatientDirectory patients, IEncounterDirectory encounters, CancellationToken ct)
    {
        var banners = await patients.GetBannersAsync(rows.Select(r => r.PatientId).Distinct().ToList(), ct);
        var visits = (await encounters.GetManyAsync(rows.Where(r => r.EncounterId is not null).Select(r => r.EncounterId!.Value).Distinct().ToList(), ct)).ToDictionary(e => e.EncounterId);
        return new UnfinalizedContext(banners, visits, RecordStore.ServiceDateOf(now));
    }

    /// <summary>自分の分（6.1）。</summary>
    private static async Task<IResult> UnfinalizedMineAsync(
        RecordStore store, IPatientDirectory patients, IEncounterDirectory encounters, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct)
    {
        var now = await store.NowAsync(ct);
        var rows = await ReadUnfinalizedAsync(store, store.CurrentStaff, ct);
        var context = await UnfinalizedContextAsync(rows, now, patients, encounters, ct);
        var items = rows.Select(r => new
        {
            recordId = r.RecordId.Value,
            recordType = r.RecordType,
            versionNumber = r.VersionNumber,
            clinicalAt = r.ClinicalAt,
            lastDraftedAt = r.LastDraftedAt,
            encounter = new { encounterId = context.EncounterOf(r).EncounterId.Value, serviceDate = DayOf(context.EncounterOf(r).ServiceDate) },
            patient = context.PatientOf(r),
        }).ToList();
        var total = rows.Count == 0 ? 0 : rows[0].Total;

        // 読んだことを書けなければ一覧を返さない（ADR-0012）。空の一覧でも残す。
        recorder.Record(new AuditEvent(AuditAction.RecordUnfinalizedViewed, AuditOutcome.Succeeded));
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { items, total, truncated = total > rows.Count });
    }

    /// <summary>自分の分の件数だけ（6.2）。一覧と同じ集まりを数え、一覧の上限では切らない。</summary>
    private static async Task<IResult> UnfinalizedMineCountAsync(RecordStore store, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var count = await UnfinalizedDrafts(store, store.CurrentStaff).CountAsync(ct);
        await unitOfWork.RollbackAsync(ct); // 何も書かない
        return Results.Ok(new { count });
    }

    /// <summary>
    /// 全職員の分（6.3。管理者だけ）。氏名などの患者の識別情報は、患者を探せる職員（patient.basic.read）にだけ返し、ほかの管理者には患者番号だけを返す（3.4）。
    /// 受付と患者の内部IDは行に出さない（開く操作がない）。
    /// </summary>
    private static async Task<IResult> UnfinalizedAllAsync(
        RecordStore store, IPatientDirectory patients, IEncounterDirectory encounters, IStaffDirectory staffDirectory, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        CancellationToken ct)
    {
        var now = await store.NowAsync(ct);
        var withheld = !await staffDirectory.CanStaffPerformAsync(store.CurrentStaff, Operation.PatientBasicRead, ct);
        var rows = await ReadUnfinalizedAsync(store, author: null, ct);
        var context = await UnfinalizedContextAsync(rows, now, patients, encounters, ct);

        var authors = rows.Select(r => r.Author).Distinct().ToList();
        var names = await staffDirectory.GetDisplayNamesAsync(authors, ct);
        var accounts = await staffDirectory.GetAccountsAsync(authors, ct);
        var canWrite = new Dictionary<Operation, IReadOnlyDictionary<StaffId, bool>>();
        foreach (var operation in rows.Select(WriteOperationOf).Distinct().ToList())
        {
            canWrite[operation] = await staffDirectory.GetStaffOperationStatesAsync(authors, operation, ct);
        }

        var items = rows.Select(r =>
        {
            if (!names.TryGetValue(r.Author, out var displayName) || !accounts.TryGetValue(r.Author, out var account))
            {
                throw new InvalidOperationException("確定していない記録の書き手を読めませんでした。");
            }

            return new
            {
                recordId = r.RecordId.Value,
                recordType = r.RecordType,
                versionNumber = r.VersionNumber,
                clinicalAt = r.ClinicalAt,
                lastDraftedAt = r.LastDraftedAt,
                serviceDate = DayOf(context.EncounterOf(r).ServiceDate),
                author = new { staffId = r.Author.Value, displayName, userId = account.UserId, usageStatus = account.UsageStatus },
                authorCanFinalize = canWrite[WriteOperationOf(r)][r.Author],
                patientNumber = context.BannerOf(r).PatientNumber.ToString(),
                patient = withheld ? null : context.PatientOf(r),
            };
        }).ToList();
        var total = rows.Count == 0 ? 0 : rows[0].Total;

        recorder.Record(new AuditEvent(AuditAction.RecordUnfinalizedAllViewed, AuditOutcome.Succeeded));
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { patientIdentityWithheld = withheld, items, total, truncated = total > rows.Count });
    }

    private static Operation WriteOperationOf(UnfinalizedRow row) =>
        WriteOperationsByRecordType.TryGetValue(row.RecordType, out var operation) ? operation : throw new InvalidOperationException("記録の種類に対応する、書く操作がありません。");
}
