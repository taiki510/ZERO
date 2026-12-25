using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Patients;
using Zero.Modules.Reception;

namespace Zero.Modules.Records;

/// <summary>
/// 確定した記録への追記（#548、docs/specs/record-addenda.md 6・7節）。追記は種類 <see cref="RecordCodes.PhysicianAddendum"/> の別の記録で、
/// 元の記録と、書き始めたときの元の版を指す。下書き → 確定・訂正・取消・破棄は今の記録の手順を通る（種類ごとの違いは各手順の中）。
/// ロックの順は 受付の行 → 元の記録の勧告ロック → 自分の行 → 監査。書き込みの応答と 409 は記録の中身を返さない。
/// </summary>
internal static partial class RecordsEndpoints
{
    private static void MapAddenda(IEndpointRouteBuilder api) =>
        api.MapPost("/records/{recordId}/addenda", CreateAddendumAsync).RequireOperation(Operation.PhysicianRecordWrite);

    // ---- 共通 ----

    /// <summary>
    /// 元の記録を元とする、生きている追記（取消しておらず、確定した版があるか、版1の下書きを破棄していないもの）。
    /// 元の取消のトリガー（移行 RecordAddenda）と同じ決め方（下書きの行のない追記も生きているとみなす安全な向き。アプリの作成では起きない）。
    /// </summary>
    private static IQueryable<ClinicalRecordRow> LiveAddendaOf(RecordStore store, RecordId original) =>
        store.Db.Records.AsNoTracking().Where(a => a.AddendumOfRecordId == original
            && !store.Db.Voidings.Any(x => x.RecordId == a.Id)
            && (store.Db.Versions.Any(v => v.RecordId == a.Id) || !store.Db.Discards.Any(x => x.RecordId == a.Id && x.VersionNumber == 1)));

    /// <summary>
    /// 元の記録の取消の前の確かめ（6.4 の手順5の2）：生きている追記があれば 409 record-has-live-addenda。件数と、追記ごとの recordId・書き手・状態だけを返す（中身は返さない）。
    /// 元の記録の勧告ロックの下で呼ぶ（追記の作成も同じロックを取るので、数えた後に追記が増えない）。
    /// </summary>
    private static async Task<IResult?> RefuseIfLiveAddendaAsync(RecordStore store, IStaffDirectory staffDirectory, RecordId original, CancellationToken ct)
    {
        var live = await LiveAddendaOf(store, original).OrderBy(a => a.CreatedAt).ThenBy(a => a.Id)
            .Select(a => new { a.Id, a.Author, Finalized = store.Db.Versions.Any(v => v.RecordId == a.Id) })
            .ToListAsync(ct);
        if (live.Count == 0)
        {
            return null;
        }

        var names = await StaffRefsAsync(staffDirectory, live.Select(a => a.Author), ct);
        return Problem(StatusCodes.Status409Conflict, "record-has-live-addenda",
            "この記録には有効な追記があるため取消せません。追記を書いた医師が先に追記を取消（下書きなら破棄）してください", new()
            {
                ["count"] = live.Count,
                ["addenda"] = live.Select(a => new { recordId = a.Id.Value, author = names(a.Author), status = a.Finalized ? "finalized" : "draft" }).ToList(),
            });
    }

    // ---- 追記の下書きを作る（6.1） ----

    private static async Task<IResult> CreateAddendumAsync(
        RecordId recordId, JsonElement body, HttpContext context, RecordStore store, IEncounterProgress progress, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        CancellationToken ct) =>
        await CreateAddendumCoreAsync(recordId, body, context, store, progress, unitOfWork, recorder, retried: false, ct);

    private static async Task<IResult> CreateAddendumCoreAsync(
        RecordId recordId, JsonElement body, HttpContext context, RecordStore store, IEncounterProgress progress, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        bool retried, CancellationToken ct)
    {
        // 1. 元の記録を読む（見えなければ 404。別の医療機関の記録は存在しないのと同じ）。本文の患者・受付と照らす（6.0）。
        var now = await store.NowAsync(ct);
        var original = await store.Db.Records.AsNoTracking().SingleOrDefaultAsync(r => r.Id == recordId, ct);
        if (original is null || !RecordApi.Physician.Owns(original))
        {
            // 栄養指導の記録は医師の記録の API では存在しないのと同じ（追記の元にしない。nutrition-records.md 4.3・6.0）。
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "encounterId", "baseVersionId");
        var requestId = ReadRequestId(input);
        var patient = ReadPatientId(input);
        var encounter = ReadEncounterId(input);
        var baseVersion = ReadVersionId(input, "baseVersionId");
        if (input.ErrorResult() is { } invalid || patient is null || encounter is null || baseVersion is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (original.PatientId != patient.Value || original.EncounterId != encounter.Value)
        {
            // 別の患者・受付の画面からの追記（HZ-101）。何も書かず、拒否を記録に残す（11.1）。本文に実際の患者・受付を入れない。
            return await DenyAsync(recorder, AuditAction.RecordAddendumCreated, original, ContextMismatch());
        }

        // 2. 受付の行をロックする（追記の作成・元の取消・受付の取消を1件ずつ）。
        var locked = await progress.LockAsync(encounter.Value, ct) ?? throw new InvalidOperationException("記録の受付が見えません。");

        // 3. 同じ職員の同じ requestId：同じ元・同じ元の版の追記なら、その追記を 200 で返す。違えば 409（1回目を返さない）。
        var staff = store.CurrentStaff;
        var existing = await store.Db.Records.AsNoTracking().SingleOrDefaultAsync(r => r.Author == staff && r.CreateRequestId == requestId, ct);
        if (existing is not null)
        {
            if (existing.AddendumOfRecordId != original.Id || existing.AddendumOfVersionId != baseVersion.Value)
            {
                await unitOfWork.RollbackAsync(ct);
                return Problem(StatusCodes.Status409Conflict, "request-id-reused", "この要求は既に別の内容で受け付けています");
            }

            var revision = await store.Db.Drafts.AsNoTracking().Where(d => d.RecordId == existing.Id)
                .OrderByDescending(d => d.VersionNumber).ThenByDescending(d => d.AttemptNumber).Select(d => d.Revision).FirstAsync(ct);
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(new { recordId = existing.Id.Value, revision });
        }

        // 4. 取消の受付には作らない（元が生きていれば起きないが、記録の作成と同じ経路にそろえる）。
        if (locked.Status == EncounterStatus.Cancelled)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "encounter-cancelled", "取り消された受付です");
        }

        // 5. 元の記録の勧告ロックを取ってから確かめる（元の取消・訂正と1件ずつ。DB のトリガーも同じロックで同じことを確かめる）。
        await store.LockRecordAsync(original.Id, ct);
        if (original.RecordType != RecordCodes.PhysicianSoap)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "addendum-target-not-allowed", "追記には追記できません。元の記録に追記してください");
        }

        if (await store.VoidingOfAsync(original.Id, ct) is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return RecordVoided();
        }

        var latest = await store.Db.Versions.AsNoTracking().Where(v => v.RecordId == original.Id).OrderByDescending(v => v.VersionNumber).FirstOrDefaultAsync(ct);
        if (latest is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "record-not-finalized", "確定していない記録には追記できません。下書きに書き足してください");
        }

        if (latest.Id != baseVersion.Value)
        {
            // 医師が見ている版が最新でなければ 409（最新の版の ID だけを返す。中身は返さない）。
            await unitOfWork.RollbackAsync(ct);
            return VersionNotLatest(latest.Id);
        }

        // 6. 同じ職員の、同じ元への生きている確定前の追記の下書きがあれば 409（二度押し・別のタブで追記が2つにならないように）。他の医師の下書きは止めない。
        var open = await (from a in store.Db.Records.AsNoTracking()
                          join d in store.LiveDrafts on a.Id equals d.RecordId
                          where a.AddendumOfRecordId == original.Id && a.Author == staff
                          orderby a.CreatedAt, a.Id
                          select a.Id).FirstOrDefaultAsync(ct);
        if (open != default)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "open-draft-exists", "この記録には、確定していないあなたの追記があります", new() { ["recordId"] = open.Value });
        }

        // 7. 追記の記録と版1の下書きを足す。患者・受付は元の値、書き手は今の職員。診療の日時は作成の時刻（DB の now()。保存で変えさせない。3.5）。
        var addendum = new ClinicalRecordRow
        {
            Id = RecordId.New(),
            PatientId = original.PatientId,
            RecordContext = original.RecordContext,
            EncounterId = original.EncounterId,
            RecordType = RecordCodes.PhysicianAddendum,
            Author = staff,
            CreatedAt = now,
            CreateRequestId = requestId,
            AddendumOfRecordId = original.Id,
            AddendumOfVersionId = latest.Id,
            AddendumOfVersionNumber = latest.VersionNumber,
        };
        store.Db.Records.Add(addendum);
        store.Db.Drafts.Add(new RecordDraftRow
        {
            RecordId = addendum.Id,
            VersionNumber = 1,
            PatientId = original.PatientId,
            Author = staff,
            Subjective = string.Empty,
            Objective = string.Empty,
            Assessment = string.Empty,
            Plan = string.Empty,
            ClinicalAt = now,
            Revision = 1,
            LastDraftedAt = now,
        });
        try
        {
            await store.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex) && !retried)
        {
            // 同じ requestId を別の元で同時に送った（受付のロックが別々）。やり直して同じ鍵の結果を読み直す。
            store.Db.ChangeTracker.Clear();
            await unitOfWork.RollbackAsync(ct);
            return await CreateAddendumCoreAsync(recordId, body, context, store, progress, unitOfWork, recorder, retried: true, ct);
        }

        // 8. 監査（患者は元の記録の患者＝追記の患者、対象は追記の記録。本文は入れない）。受付の状態は変えない。
        recorder.Record(new AuditEvent(AuditAction.RecordAddendumCreated, AuditOutcome.Succeeded)
        {
            Patient = addendum.PatientId,
            Target = new AuditTarget(AuditTargetType.ClinicalRecord, AuditTargetId.From(addendum.Id.Value)),
        });
        await unitOfWork.CommitAsync(ct);
        context.Response.Headers.Location = $"/api/records/{addendum.Id.Value}/versions";
        return Results.Json(new { recordId = addendum.Id.Value, revision = 1 }, statusCode: StatusCodes.Status201Created);
    }

    // ---- 一覧に入れ子で出す追記（7.2〜7.4） ----

    /// <summary>
    /// 元の記録の確定した追記の1行（追記の最新の確定した版）。中身つき（読める職員だけが呼ぶ一覧の中）。
    /// <c>writtenByMe</c> は、追記の記録を書いた職員が今の職員か（画面が［この追記を取消にする］を書き手にだけ出す表示の補助。許可は取消の口が決める。#548 の画面の確認の必須2）。
    /// </summary>
    private static Dictionary<string, object?> AddendumJson(
        ClinicalRecordRow addendum, RecordVersionRow latest, RecordVoidingRow? voiding, Func<StaffId, object> names, StaffId currentStaff) => new(StringComparer.Ordinal)
    {
        ["recordId"] = addendum.Id.Value,
        ["status"] = "finalized",
        ["writtenByMe"] = addendum.Author == currentStaff,
        ["versionId"] = latest.Id.Value,
        ["versionNumber"] = latest.VersionNumber,
        ["author"] = names(latest.Author),
        ["finalizedAt"] = latest.FinalizedAt,
        ["finalizedBy"] = names(latest.FinalizedBy),
        ["addendumOfVersionNumber"] = addendum.AddendumOfVersionNumber,
        ["clinicalAt"] = latest.ClinicalAt,
        ["subjective"] = latest.Subjective,
        ["objective"] = latest.Objective,
        ["assessment"] = latest.Assessment,
        ["plan"] = latest.Plan,
        ["voiding"] = VoidingJson(voiding, names),
    };

    /// <summary>
    /// 元の記録ごとの、確定した版のある追記（版1の確定の古い順）。<paramref name="includeVoided"/> が偽なら取消した追記を除き、除いた件数を返す。
    /// <paramref name="addQuotations"/> は、行に引用（または引用の件数）を足す。
    /// </summary>
    private static (List<object> Rows, int VoidedCount) FinalizedAddendaOf(
        RecordId original, IEnumerable<ClinicalRecordRow> addenda, IReadOnlyCollection<RecordVersionRow> versions, IReadOnlyCollection<RecordVoidingRow> voidings,
        Func<StaffId, object> names, StaffId currentStaff, bool includeVoided,
        Action<Dictionary<string, object?>, ClinicalRecordRow, RecordVersionRow> addQuotations)
    {
        var rows = new List<object>();
        var voidedCount = 0;
        var finalized = addenda.Where(a => a.AddendumOfRecordId == original)
            .Select(a => (Addendum: a, Versions: versions.Where(v => v.RecordId == a.Id).ToList()))
            .Where(x => x.Versions.Count > 0)
            .OrderBy(x => x.Versions.Min(v => v.FinalizedAt)).ThenBy(x => x.Addendum.Id.Value);
        foreach (var (addendum, mine) in finalized)
        {
            var voiding = voidings.SingleOrDefault(x => x.RecordId == addendum.Id);
            if (voiding is not null && !includeVoided)
            {
                voidedCount++;
                continue;
            }

            var latest = mine.MaxBy(v => v.VersionNumber)!;
            var row = AddendumJson(addendum, latest, voiding, names, currentStaff);
            addQuotations(row, addendum, latest); // 受付ごとの一覧は引用の中身、時系列は件数だけ（record-quotations.md 6.5）
            rows.Add(row);
        }

        return (rows, voidedCount);
    }
}
