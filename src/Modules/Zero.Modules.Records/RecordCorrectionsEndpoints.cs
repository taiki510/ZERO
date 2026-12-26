using System.Globalization;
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
/// 確定した記録の訂正・取消・下書きの破棄・書き直しの候補・版の閲覧（#422、docs/specs/record-corrections.md 6・7節、ADR-0037）。
/// どの書き込みも1つの作業の単位のトランザクションで、ロックの順は 受付の行 → 記録の勧告ロック → 自分の行 → 監査（6節の冒頭）。
/// 書き込みの応答と 409 は記録の中身を返さない。理由・本文を監査とログに入れない（8節）。
/// </summary>
internal static partial class RecordsEndpoints
{
    /// <summary>取消・破棄・訂正の理由の上限（除く前の長さ。DB の CHECK と同じ）。</summary>
    internal const int ReasonMaxLength = 500;

    /// <summary>書き直しの候補の上限（7.1）。</summary>
    internal const int RewriteSourceLimit = 20;

    private static void MapCorrections(IEndpointRouteBuilder api)
    {
        api.MapPost("/records/{recordId}/corrections", StartCorrectionAsync).RequireOperation(Operation.PhysicianRecordWrite);
        api.MapPost("/records/{recordId}/void", VoidAsync).RequireOperation(Operation.PhysicianRecordWrite);
        api.MapPost("/records/{recordId}/discard", DiscardAsync).RequireOperation(Operation.PhysicianRecordWrite);
        api.MapGet("/records/rewrite-sources", RewriteSourcesAsync).RequireOperation(Operation.PhysicianRecordWriteView);
        api.MapGet("/records/{recordId}/versions", VersionsAsync).RequireOperation(Operation.RecordHistoryReadView);
        api.MapGet("/records/{recordId}/versions/{versionId}", VersionAsync).RequireOperation(Operation.RecordHistoryReadView);
    }

    // ---- 共通 ----

    private static IResult DraftDiscarded() =>
        Problem(StatusCodes.Status409Conflict, "draft-discarded", "この下書きは破棄されています");

    private static IResult RecordVoided() =>
        Problem(StatusCodes.Status409Conflict, "record-voided", "この記録は取消されています");

    private static IResult NotRecordAuthor() =>
        Problem(StatusCodes.Status403Forbidden, "not-record-author", "この記録を書いた医師だけが、訂正・取消・書き直しをできます");

    private static IResult VersionNotLatest(RecordVersionId latest) =>
        Problem(StatusCodes.Status409Conflict, "version-not-latest", "この記録には、画面で見ている版より新しい版があります。開き直してください", new()
        {
            ["latestVersionId"] = latest.Value,
        });

    /// <summary>理由が空・空白だけか（全角の空白を含む。DB の CHECK の除き方より広い。record-corrections.md 6.2）。</summary>
    private static bool IsBlankReason(string? reason) => string.IsNullOrWhiteSpace(reason);

    /// <summary>訂正の理由（版2以降の下書きの保存）。null・文字列（500文字以下、NUL なし）。空は下書きでは許す。</summary>
    private static string? ReadCorrectionReason(RequestBody input)
    {
        var text = input.String("correctionReason", "訂正の理由は文字で入れてください");
        if (text is null)
        {
            return null;
        }

        if (text.Length > ReasonMaxLength)
        {
            input.Errors["correctionReason"] = [$"訂正の理由は{ReasonMaxLength}文字以内で入れてください"];
        }
        else if (text.Contains('\0', StringComparison.Ordinal))
        {
            input.Errors["correctionReason"] = ["使えない文字が含まれています"];
        }

        return text;
    }

    /// <summary>取消・破棄の理由。空・空白だけ・NULL は <paramref name="required"/>、500文字超は <paramref name="tooLong"/> の 400。</summary>
    private static IResult? CheckReason(string? reason, string required, string tooLong)
    {
        if (IsBlankReason(reason))
        {
            return Problem(StatusCodes.Status400BadRequest, required, "理由を入れてください");
        }

        if (reason!.Length > ReasonMaxLength || reason.Contains('\0', StringComparison.Ordinal))
        {
            return Problem(StatusCodes.Status400BadRequest, tooLong, $"理由は{ReasonMaxLength}文字以内で入れてください");
        }

        return null;
    }

    private static RecordVersionId? ReadVersionId(RequestBody input, string name)
    {
        if (RecordVersionId.TryParse(input.String(name, "版の指定が正しくありません"), out var version))
        {
            return version;
        }

        input.Errors[name] = ["版の指定が正しくありません"];
        return null;
    }

    private static int ReadPositiveInt(RequestBody input, string name, int max)
    {
        if (input.Element(name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var number) && number >= 1 && number <= max)
        {
            return number;
        }

        input.Errors[name] = ["番号の指定が正しくありません"];
        return 0;
    }

    private static object? VoidingJson(RecordVoidingRow? voiding, Func<StaffId, object> names) => voiding is null
        ? null
        : new { voidedBy = names(voiding.VoidedBy), voidedAt = voiding.VoidedAt, reason = voiding.Reason };

    /// <summary>この受付の医師の記録に、取消した記録があり、生きている記録がないか（取消の応答。画面が次の操作を示すため。6.3）。</summary>
    private static async Task<bool> EncounterRecordsAllVoidedAsync(RecordStore store, EncounterId encounter, CancellationToken ct) =>
        !await store.LiveRecords.AnyAsync(r => r.EncounterId == encounter && r.RecordType == RecordCodes.PhysicianSoap, ct)
        && await (from r in store.Db.Records.AsNoTracking()
                  join x in store.Db.Voidings.AsNoTracking() on r.Id equals x.RecordId
                  where r.EncounterId == encounter && r.RecordType == RecordCodes.PhysicianSoap
                  select x.RecordId).AnyAsync(ct);

    // ---- 訂正の下書きを作る（6.1） ----

    private static Task<IResult> StartCorrectionAsync(
        RecordId recordId, JsonElement body, RecordStore store, QuotationStore quotations, IEncounterProgress progress, IUnitOfWork unitOfWork,
        IAuditRecorder recorder, CancellationToken ct) =>
        StartCorrectionCoreAsync(RecordApi.Physician, recordId, body, store, quotations, progress, unitOfWork, recorder, ct);

    private static async Task<IResult> StartCorrectionCoreAsync(
        RecordApi api, RecordId recordId, JsonElement body, RecordStore store, QuotationStore quotations, IEncounterProgress progress, IUnitOfWork unitOfWork,
        IAuditRecorder recorder, CancellationToken ct)
    {
        // 1. 記録を読む（見えなければ 404。種類が API の種類と違っても 404）。本文の患者・受付と照らす（6.0）。
        var now = await store.NowAsync(ct);
        var record = await store.Db.Records.AsNoTracking().SingleOrDefaultAsync(r => r.Id == recordId, ct);
        if (record is null || !api.Owns(record))
        {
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

        if (record.PatientId != patient.Value || record.EncounterId != encounter.Value)
        {
            await unitOfWork.RollbackAsync(ct);
            return ContextMismatch();
        }

        // 2. 受付の行をロックする（訂正の作成・取消・受付の取消を1件ずつ）。
        _ = await progress.LockAsync(encounter.Value, ct) ?? throw new InvalidOperationException("記録の受付が見えません。");

        // 3. 同じ職員の同じ requestId：同じ記録・同じ元の版なら、その下書きを 200 で返す。違えば 409。
        var staff = store.CurrentStaff;
        var existing = await store.Db.Drafts.AsNoTracking().SingleOrDefaultAsync(d => d.Author == staff && d.CreateRequestId == requestId, ct);
        if (existing is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return existing.RecordId == record.Id && existing.BaseVersionId == baseVersion.Value
                ? Results.Ok(new { recordId = record.Id.Value, versionNumber = existing.VersionNumber, revision = existing.Revision })
                : Problem(StatusCodes.Status409Conflict, "request-id-reused", "この要求は既に別の内容で受け付けています");
        }

        // 4. 書き手でなければ 403（拒否の記録。中身を返さない。REQ-321 の5）。
        if (record.Author != staff)
        {
            return await DenyAsync(recorder, AuditAction.RecordCorrectionStarted, record, NotRecordAuthor());
        }

        // 5. 取消した記録は訂正しない。
        if (await store.VoidingOfAsync(record.Id, ct) is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return RecordVoided();
        }

        // 6. 記録の勧告ロックを取ってから、最新の下書きを読む。生きている下書き（訂正の途中・版1が確定していない）があれば 409。
        await store.LockRecordAsync(record.Id, ct);
        var latestDraft = await store.LockLatestDraftAsync(record.Id, ct) ?? throw new InvalidOperationException("記録に下書きがありません。");
        if (latestDraft.FinalizedVersionId is null && await store.DiscardOfAsync(latestDraft, ct) is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "open-draft-exists", "この記録には、確定していない下書きがあります", new()
            {
                ["versionNumber"] = latestDraft.VersionNumber,
                ["author"] = latestDraft.Author.Value,
            });
        }

        var latest = await store.Db.Versions.AsNoTracking().Where(v => v.RecordId == record.Id).OrderByDescending(v => v.VersionNumber).FirstOrDefaultAsync(ct);
        if (latest is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "record-not-finalized", "確定していない記録は訂正できません");
        }

        // 7. 医師が見ている版が最新でなければ 409（見ていない版を元に訂正させない）。
        if (latest.Id != baseVersion.Value)
        {
            await unitOfWork.RollbackAsync(ct);
            return VersionNotLatest(latest.Id);
        }

        // 8. 下書きを足す：版の番号は最新 + 1、試みはその版の最後の試み + 1（前の試みは破棄済み。DB の外部キーが守る）。中身は最新の版の写し。
        var versionNumber = latest.VersionNumber + 1;
        var lastAttempt = await store.Db.Drafts.AsNoTracking().Where(d => d.RecordId == record.Id && d.VersionNumber == versionNumber)
            .Select(d => (short?)d.AttemptNumber).MaxAsync(ct);
        var attempt = (short)((lastAttempt ?? 0) + 1);
        store.Db.Drafts.Add(new RecordDraftRow
        {
            RecordId = record.Id,
            VersionNumber = versionNumber,
            AttemptNumber = attempt,
            PreviousAttemptNumber = attempt == 1 ? null : (short)(attempt - 1),
            BaseVersionId = latest.Id,
            BaseVersionNumber = latest.VersionNumber,
            CorrectionReason = null,
            CreateRequestId = requestId,
            PatientId = record.PatientId,
            Author = staff,
            Subjective = latest.Subjective,
            Objective = latest.Objective,
            Assessment = latest.Assessment,
            Plan = latest.Plan,
            ClinicalAt = latest.ClinicalAt,
            GuidanceMinutes = latest.GuidanceMinutes, // 栄養指導の記録の時間・形も写す（nutrition-records.md 6.4。医師の記録は NULL のまま）
            GuidanceForm = latest.GuidanceForm,
            Revision = 1,
            LastDraftedAt = now,
        });
        await store.Db.SaveChangesAsync(ct);
        // 元の版の引用を、同じ出所・写しのまま持ち越す（今の値かは確定のときに照らし直す。record-quotations.md 6.4）。
        await quotations.CopyToCorrectionAsync(latest.Id, versionNumber, attempt, ct);

        // 9. 監査。受付の状態は変えない。
        recorder.Record(new AuditEvent(AuditAction.RecordCorrectionStarted, AuditOutcome.Succeeded)
        {
            Patient = record.PatientId,
            Target = new AuditTarget(AuditTargetType.ClinicalRecord, AuditTargetId.From(record.Id.Value)),
        });
        await unitOfWork.CommitAsync(ct);
        return Results.Json(new { recordId = record.Id.Value, versionNumber, revision = 1 }, statusCode: StatusCodes.Status201Created);
    }

    // ---- 取消（6.3） ----

    private static Task<IResult> VoidAsync(
        RecordId recordId, JsonElement body, RecordStore store, IEncounterProgress progress, IEncounterDirectory encounters, IStaffDirectory staffDirectory,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct) =>
        VoidCoreAsync(RecordApi.Physician, recordId, body, store, progress, encounters, staffDirectory, unitOfWork, recorder, ct);

    private static async Task<IResult> VoidCoreAsync(
        RecordApi api, RecordId recordId, JsonElement body, RecordStore store, IEncounterProgress progress, IEncounterDirectory encounters,
        IStaffDirectory staffDirectory, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct)
    {
        var now = await store.NowAsync(ct);
        var record = await store.Db.Records.AsNoTracking().SingleOrDefaultAsync(r => r.Id == recordId, ct);
        if (record is null || !api.Owns(record))
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "encounterId", "versionId", "reason");
        var requestId = ReadRequestId(input);
        var patient = ReadPatientId(input);
        var encounter = ReadEncounterId(input);
        var versionId = ReadVersionId(input, "versionId");
        var reason = input.String("reason", "理由は文字で入れてください");
        if (input.ErrorResult() is { } invalid || patient is null || encounter is null || versionId is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (record.PatientId != patient.Value || record.EncounterId != encounter.Value)
        {
            await unitOfWork.RollbackAsync(ct);
            return ContextMismatch();
        }

        // 2. 受付の行をロックする（取消と、記録の作成・確定・受付の取消を1件ずつ）。
        _ = await progress.LockAsync(encounter.Value, ct) ?? throw new InvalidOperationException("記録の受付が見えません。");
        var staff = store.CurrentStaff;

        // 3. 既に取消してあれば：同じ職員・同じ requestId なら同じ結果、違えば 409。
        if (await store.VoidingOfAsync(record.Id, ct) is { } done)
        {
            if (done.VoidedBy == staff && done.VoidRequestId == requestId)
            {
                var result = await VoidedBodyAsync(store, encounters, record, done.VoidedAt, ct);
                await unitOfWork.RollbackAsync(ct);
                return Results.Ok(result);
            }

            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "record-already-voided", "この記録は既に取消されています");
        }

        // 4. 書き手でなければ 403（REQ-323 の6）。
        if (record.Author != staff)
        {
            return await DenyAsync(recorder, AuditAction.RecordVoided, record, NotRecordAuthor());
        }

        // 5・6. 記録の勧告ロックを取ってから、確定した版・訂正の途中の下書き・最新の版を確かめる（取消のトリガーも同じことを確かめる）。
        await store.LockRecordAsync(record.Id, ct);
        var latestDraft = await store.LockLatestDraftAsync(record.Id, ct) ?? throw new InvalidOperationException("記録に下書きがありません。");
        var latest = await store.Db.Versions.AsNoTracking().Where(v => v.RecordId == record.Id).OrderByDescending(v => v.VersionNumber).FirstOrDefaultAsync(ct);
        if (latest is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "record-not-finalized", "確定していない記録は取消せません。下書きを破棄してください");
        }

        if (latestDraft.FinalizedVersionId is null && await store.DiscardOfAsync(latestDraft, ct) is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "open-draft-exists", "訂正の途中の下書きがあります。先に破棄してください", new()
            {
                ["versionNumber"] = latestDraft.VersionNumber,
            });
        }

        // 6の2. 生きている追記があれば 409（追記の書き手が先に取消・破棄する。record-addenda.md 3.3 の V1・6.4。取消のトリガーも拒む）。
        if (await RefuseIfLiveAddendaAsync(store, staffDirectory, record.Id, ct) is { } liveAddenda)
        {
            await unitOfWork.RollbackAsync(ct);
            return liveAddenda;
        }

        if (latest.Id != versionId.Value)
        {
            await unitOfWork.RollbackAsync(ct);
            return VersionNotLatest(latest.Id);
        }

        // 7. 理由。
        if (CheckReason(reason, "void-reason-required", "void-reason-too-long") is { } badReason)
        {
            await unitOfWork.RollbackAsync(ct);
            return badReason;
        }

        // 8. 取消の行を足す。受付の状態・予約は変えない（3.1）。
        store.Db.Voidings.Add(new RecordVoidingRow
        {
            RecordId = record.Id,
            PatientId = record.PatientId,
            Author = record.Author,
            VoidedVersionId = latest.Id,
            VoidedVersionNumber = latest.VersionNumber,
            Reason = reason!,
            VoidedBy = staff,
            VoidedAt = now,
            VoidRequestId = requestId,
        });
        await store.Db.SaveChangesAsync(ct);

        // 9. 監査（理由は入れない）。
        recorder.Record(new AuditEvent(AuditAction.RecordVoided, AuditOutcome.Succeeded)
        {
            Patient = record.PatientId,
            Target = new AuditTarget(AuditTargetType.ClinicalRecord, AuditTargetId.From(record.Id.Value)),
        });
        var body2 = await VoidedBodyAsync(store, encounters, record, now, ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(body2);
    }

    private static async Task<object> VoidedBodyAsync(RecordStore store, IEncounterDirectory encounters, ClinicalRecordRow record, DateTimeOffset voidedAt, CancellationToken ct)
    {
        if (record.RecordType == RecordCodes.NutritionGuidance)
        {
            // 栄養指導の記録は、受付の状態・医師の記録の「すべて取消」を返さない（医師の記録だけの値のため。nutrition-records.md 6.4）。
            return new { recordId = record.Id.Value, voidedAt };
        }

        var encounter = record.EncounterId ?? throw new InvalidOperationException("受付のない記録は #422 では取消しません。");
        var summary = await encounters.GetAsync(encounter, ct) ?? throw new InvalidOperationException("記録の受付が見えません。");
        return new
        {
            recordId = record.Id.Value,
            voidedAt,
            encounterStatus = EncounterStatusCode(summary.Status),
            encounterRecordsAllVoided = await EncounterRecordsAllVoidedAsync(store, encounter, ct),
        };
    }

    // ---- 下書きの破棄（6.5） ----

    private static Task<IResult> DiscardAsync(
        RecordId recordId, JsonElement body, RecordStore store, IEncounterProgress progress, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct) =>
        DiscardCoreAsync(RecordApi.Physician, recordId, body, store, progress, unitOfWork, recorder, ct);

    private static async Task<IResult> DiscardCoreAsync(
        RecordApi api, RecordId recordId, JsonElement body, RecordStore store, IEncounterProgress progress, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        CancellationToken ct)
    {
        var now = await store.NowAsync(ct);
        var record = await store.Db.Records.AsNoTracking().SingleOrDefaultAsync(r => r.Id == recordId, ct);
        if (record is null || !api.Owns(record))
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "patientId", "encounterId", "versionNumber", "attemptNumber", "expectedRevision", "reason");
        var patient = ReadPatientId(input);
        var encounter = ReadEncounterId(input);
        var versionNumber = ReadPositiveInt(input, "versionNumber", int.MaxValue);
        var attemptNumber = (short)ReadPositiveInt(input, "attemptNumber", short.MaxValue);
        var expectedRevision = ReadExpectedRevision(input);
        var reason = input.String("reason", "理由は文字で入れてください");
        if (input.ErrorResult() is { } invalid || patient is null || encounter is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (record.PatientId != patient.Value || record.EncounterId != encounter.Value)
        {
            await unitOfWork.RollbackAsync(ct);
            return ContextMismatch();
        }

        // 2. 受付の行をロックする（破棄で受付を取り消せるようになるので、受付の取消と1件ずつにする）。
        _ = await progress.LockAsync(encounter.Value, ct) ?? throw new InvalidOperationException("記録の受付が見えません。");

        // 3. 本文で指した版・試みの下書き（最新の下書きではない。送り直しが次の試みを破棄しないように）。
        var draft = await store.LockDraftAsync(record.Id, versionNumber, attemptNumber, ct);
        if (draft is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        if (draft.Author != store.CurrentStaff)
        {
            return await DenyAsync(recorder, AuditAction.RecordDraftDiscarded, record);
        }

        if (await store.DiscardOfAsync(draft, ct) is { } discarded)
        {
            // 既に破棄していれば前の結果を返す（理由は書き換えない）。
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(new { recordId = record.Id.Value, versionNumber = draft.VersionNumber, discardedAt = discarded.DiscardedAt });
        }

        if (draft.FinalizedVersionId is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "draft-already-finalized", "この下書きは既に確定されています");
        }

        if (draft.Revision != expectedRevision)
        {
            // 別の画面で書き足した入力を黙って捨てない（HZ-110）。
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "draft-revision-conflict", "この下書きは別の画面で保存されています", new()
            {
                ["currentRevision"] = draft.Revision,
                ["lastDraftedAt"] = draft.LastDraftedAt,
            });
        }

        // 4. 理由。
        if (CheckReason(reason, "discard-reason-required", "discard-reason-too-long") is { } badReason)
        {
            await unitOfWork.RollbackAsync(ct);
            return badReason;
        }

        // 5. 破棄の行を足す。下書きの行は消さない・変えない。
        store.Db.Discards.Add(new RecordDraftDiscardRow
        {
            RecordId = record.Id,
            VersionNumber = draft.VersionNumber,
            AttemptNumber = draft.AttemptNumber,
            PatientId = draft.PatientId,
            Author = draft.Author,
            Reason = reason!,
            DiscardedBy = draft.Author,
            DiscardedAt = now,
        });
        await store.Db.SaveChangesAsync(ct);

        recorder.Record(new AuditEvent(AuditAction.RecordDraftDiscarded, AuditOutcome.Succeeded)
        {
            Patient = record.PatientId,
            Target = new AuditTarget(AuditTargetType.ClinicalRecord, AuditTargetId.From(record.Id.Value)),
        });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { recordId = record.Id.Value, versionNumber = draft.VersionNumber, discardedAt = now });
    }

    // ---- 書き直し（6.4） ----

    /// <summary>写す元（取消した記録）と、取消したときの版。</summary>
    private sealed record RewriteSource(ClinicalRecordRow Record, RecordVersionRow Version);

    private sealed record CheckedRewriteSource(RewriteSource? Source, IResult? Refused);

    /// <summary>
    /// 書き直しの写す元を、写す元の記録の勧告ロックを取ってから確かめる（6.4 の手順4）。拒むときは作業の単位を取り消して応答を返す。
    /// </summary>
    private static async Task<CheckedRewriteSource> CheckRewriteSourceAsync(
        RecordId sourceId, EncounterSummary target, RecordStore store, IEncounterDirectory encounters, IAuditRecorder recorder, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        async Task<CheckedRewriteSource> RefuseAsync(IResult result)
        {
            await unitOfWork.RollbackAsync(ct);
            return new CheckedRewriteSource(null, result);
        }

        var source = await store.Db.Records.AsNoTracking().SingleOrDefaultAsync(r => r.Id == sourceId, ct);
        if (source is null || !RecordApi.Physician.Owns(source))
        {
            // 別の医療機関の記録・栄養指導の記録は存在しないのと同じ（栄養指導の記録は写す元にしない。nutrition-records.md 4.3・6.0）
            return await RefuseAsync(NotFoundResults.NotFound());
        }

        await store.LockRecordAsync(source.Id, ct);

        // 1. 取消していなければ 409。
        var voiding = await store.VoidingOfAsync(source.Id, ct);
        if (voiding is null)
        {
            return await RefuseAsync(Problem(StatusCodes.Status409Conflict, "rewrite-source-not-voided", "取消していない記録は写せません"));
        }

        // 2. 写す元の書き手でなければ 403。
        if (source.Author != store.CurrentStaff)
        {
            return new CheckedRewriteSource(null, await DenyAsync(recorder, AuditAction.RecordDraftCreated, source, NotRecordAuthor()));
        }

        // 3. 同じ患者へは写さない（同じ患者は訂正で直す）。記録の種類が違えば 400。
        if (source.PatientId == target.PatientId)
        {
            return await RefuseAsync(Problem(StatusCodes.Status409Conflict, "rewrite-same-patient", "同じ患者の記録は、取消からでなく訂正で直してください"));
        }

        if (source.RecordType != RecordCodes.PhysicianSoap)
        {
            return await RefuseAsync(Results.ValidationProblem(new Dictionary<string, string[]> { ["rewriteOfRecordId"] = ["記録の種類が違います"] }));
        }

        // 4. 写す元の受付の診療日が、この受付の診療日と違えば 409（3.4.1。写す元の受付の診療日だけを返す）。
        var sourceEncounter = source.EncounterId is { } se ? await encounters.GetAsync(se, ct) : null;
        if (sourceEncounter is null || sourceEncounter.ServiceDate != target.ServiceDate)
        {
            return await RefuseAsync(Problem(StatusCodes.Status409Conflict, "rewrite-service-date-mismatch", "写す元の記録の診療日と、この受付の診療日が違います", new()
            {
                ["sourceServiceDate"] = sourceEncounter?.ServiceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            }));
        }

        // 5. 写す元そのものが書き直しなら 409（元の取消から写す）。
        if (source.RewriteOfRecordId is not null)
        {
            return await RefuseAsync(Problem(StatusCodes.Status409Conflict, "rewrite-source-is-rewrite", "書き直しの記録の取消は写す元にできません。元の取消から写してください"));
        }

        // 6. 写す元を指す生きている書き直しがあれば 409（その書き直しの記録の ID だけを返す。3.4.2）。
        var live = await store.LiveRecords.Where(r => r.RewriteOfRecordId == source.Id).Select(r => (RecordId?)r.Id).FirstOrDefaultAsync(ct);
        if (live is { } rewritten)
        {
            return await RefuseAsync(Problem(StatusCodes.Status409Conflict, "rewrite-source-already-rewritten", "この取消は既に書き直されています", new()
            {
                ["recordId"] = rewritten.Value,
            }));
        }

        var version = await store.Db.Versions.AsNoTracking().SingleAsync(v => v.Id == voiding.VoidedVersionId, ct);
        return new CheckedRewriteSource(new RewriteSource(source, version), null);
    }

    /// <summary>
    /// 書き直しの写す元の候補（7.1）：今の職員が書いて取消した記録のうち、写す元の受付がこの受付と同じ診療日で、患者が違い、書き直しの記録でなく、
    /// 生きている書き直しがないもの。中身は返さない。返した候補の患者ごとに監査を残す（8節）。ロックは取らない（作成のときに確かめ直す）。
    /// </summary>
    private static async Task<IResult> RewriteSourcesAsync(
        Guid? encounterId, RecordStore store, IEncounterDirectory encounters, IPatientDirectory patients, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        if (encounterId is not { } raw || raw == Guid.Empty)
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["encounterId"] = ["受付の指定が正しくありません"] });
        }

        var target = await encounters.GetAsync(EncounterId.From(raw), ct);
        if (target is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var staff = store.CurrentStaff;
        var candidates = await (from r in store.Db.Records.AsNoTracking()
                                join x in store.Db.Voidings.AsNoTracking() on r.Id equals x.RecordId
                                where r.Author == staff && r.PatientId != target.PatientId && r.RewriteOfRecordId == null
                                      && r.RecordType == RecordCodes.PhysicianSoap
                                      && !store.LiveRecords.Any(w => w.RewriteOfRecordId == r.Id)
                                orderby x.VoidedAt descending, r.Id
                                select new { Record = r, Voiding = x }).ToListAsync(ct);

        var items = new List<(ClinicalRecordRow Record, RecordVoidingRow Voiding, RecordVersionRow Version)>();
        foreach (var c in candidates)
        {
            if (items.Count >= RewriteSourceLimit)
            {
                break;
            }

            var sourceEncounter = c.Record.EncounterId is { } se ? await encounters.GetAsync(se, ct) : null;
            if (sourceEncounter is null || sourceEncounter.ServiceDate != target.ServiceDate)
            {
                continue;
            }

            var version = await store.Db.Versions.AsNoTracking().SingleAsync(v => v.Id == c.Voiding.VoidedVersionId, ct);
            items.Add((c.Record, c.Voiding, version));
        }

        // 写す元に付いていた取消した追記の件数（書き直しは追記を写さないことを段W1 で知らせる。record-addenda.md 12節の2・14節の8、HZ-150）。
        // 取消した元に生きた追記は残らない（取消のトリガー）ので、数えるのは取消した追記だけ。中身・書き手は返さない。
        var sourceIds = items.Select(i => (RecordId?)i.Record.Id).ToList();
        var voidedAddenda = (await (from a in store.Db.Records.AsNoTracking()
                                    join x in store.Db.Voidings.AsNoTracking() on a.Id equals x.RecordId
                                    where a.RecordType == RecordCodes.PhysicianAddendum && sourceIds.Contains(a.AddendumOfRecordId)
                                    select a.AddendumOfRecordId).ToListAsync(ct))
            .GroupBy(of => of!.Value)
            .ToDictionary(g => g.Key, g => g.Count());

        // 写す元の版に引用があったか（書き直しは引用も写さないことを段W1 で知らせる。record-quotations.md 6.4・14.2）。値・件数・出所は返さない。
        var sourceVersions = items.Select(i => i.Version.Id).ToList();
        var quoted = (await store.Db.VersionQuotations.AsNoTracking().Where(q => sourceVersions.Contains(q.VersionId)).Select(q => q.VersionId).Distinct().ToListAsync(ct)).ToHashSet();

        var banners = await patients.GetBannersAsync(items.Select(i => i.Record.PatientId).Distinct().ToList(), ct);
        if (items.Count == 0)
        {
            recorder.Record(new AuditEvent(AuditAction.RecordRewriteSourcesListed, AuditOutcome.Succeeded));
        }

        foreach (var item in items)
        {
            recorder.Record(new AuditEvent(AuditAction.RecordRewriteSourcesListed, AuditOutcome.Succeeded)
            {
                Patient = item.Record.PatientId,
                Target = new AuditTarget(AuditTargetType.ClinicalRecord, AuditTargetId.From(item.Record.Id.Value)),
            });
        }

        var body = new
        {
            encounterId = target.EncounterId.Value,
            patientId = target.PatientId.Value,
            items = items.Select(i =>
            {
                var banner = banners.TryGetValue(i.Record.PatientId, out var b) ? b : throw new InvalidOperationException("写す元の患者の識別情報を読めませんでした。");
                return new
                {
                    recordId = i.Record.Id.Value,
                    patient = new
                    {
                        patientNumber = banner.PatientNumber.ToString(),
                        name = banner.Name,
                        nameKana = banner.NameKana,
                        birthDate = banner.BirthDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    },
                    clinicalAt = i.Version.ClinicalAt,
                    voidedAt = i.Voiding.VoidedAt,
                    reason = i.Voiding.Reason,
                    voidedAddendumCount = voidedAddenda.TryGetValue(i.Record.Id, out var n) ? n : 0,
                    hasQuotations = quoted.Contains(i.Version.Id),
                };
            }).ToList(),
        };
        await unitOfWork.CommitAsync(ct); // 監査を書いてから別の患者の識別情報を返す
        return Results.Ok(body);
    }

    // ---- 版の一覧と中身（7.3） ----

    private static string VersionStatus(RecordVersionRow version, int latestNumber, RecordVoidingRow? voiding) =>
        voiding is not null && voiding.VoidedVersionId == version.Id ? "voided"
        : version.VersionNumber == latestNumber ? "current"
        : "superseded";

    private static async Task<IResult> VersionsAsync(
        RecordId recordId, string? accessReason, RecordStore store, NutritionRecordStore nutrition, QuotationStore quotations, IPatientVisitInfo visit, IStaffDirectory staffDirectory,
        IPatientAccessAudit access, INutritionRequestLinks links, IPatientIdentityMatching identities, IUnitOfWork unitOfWork, CancellationToken ct) =>
        await VersionsCoreAsync(recordId, null, accessReason, store, nutrition, quotations, visit, staffDirectory, access, links, identities, unitOfWork, ct);

    private static async Task<IResult> VersionAsync(
        RecordId recordId, RecordVersionId versionId, string? accessReason, RecordStore store, NutritionRecordStore nutrition, QuotationStore quotations, IPatientVisitInfo visit,
        IStaffDirectory staffDirectory, IPatientAccessAudit access, INutritionRequestLinks links, IPatientIdentityMatching identities, IUnitOfWork unitOfWork, CancellationToken ct) =>
        await VersionsCoreAsync(recordId, versionId, accessReason, store, nutrition, quotations, visit, staffDirectory, access, links, identities, unitOfWork, ct);

    private static async Task<IResult> VersionsCoreAsync(
        RecordId recordId, RecordVersionId? versionId, string? accessReason, RecordStore store, NutritionRecordStore nutrition, QuotationStore quotations, IPatientVisitInfo visit,
        IStaffDirectory staffDirectory, IPatientAccessAudit access, INutritionRequestLinks links, IPatientIdentityMatching identities, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var record = await store.Db.Records.AsNoTracking().SingleOrDefaultAsync(r => r.Id == recordId, ct);
        if (record is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var versions = await store.Db.Versions.AsNoTracking().Where(v => v.RecordId == record.Id).OrderByDescending(v => v.VersionNumber).ToListAsync(ct);
        RecordVersionRow? one = null;
        if (versionId is { } wanted)
        {
            one = versions.SingleOrDefault(v => v.Id == wanted);
            if (one is null)
            {
                // 別の記録の版・存在しない版は 404（7.3）。
                await unitOfWork.RollbackAsync(ct);
                return NotFoundResults.NotFound();
            }
        }

        // 患者の情報を返すので、読む前に閲覧の記録を積む（REQ-704。対象は記録か版）。
        var target = one is null
            ? new AuditTarget(AuditTargetType.ClinicalRecord, AuditTargetId.From(record.Id.Value))
            : new AuditTarget(AuditTargetType.RecordVersion, AuditTargetId.From(one.Id.Value));
        var hasVisitToday = await visit.HasVisitTodayAsync(record.PatientId, ct);
        switch (await access.OpenAsync(record.PatientId, hasVisitToday, accessReason, target, ct))
        {
            case PatientOpenDecision.ReasonRequired:
                return Problem(StatusCodes.Status403Forbidden, "access-reason-required", "開く理由を選んでください");
            case PatientOpenDecision.InvalidReason:
                await unitOfWork.RollbackAsync(ct);
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["accessReason"] = ["開く理由の指定が正しくありません"] });
        }

        var voiding = await store.VoidingOfAsync(record.Id, ct);

        // 元の記録なら、結び付いた追記（確定した版のあるもの）の要約。中身は返さない（追記の中身は追記の recordId で版を開く。record-addenda.md 7.4）。
        var addenda = await store.Db.Records.AsNoTracking().Where(a => a.AddendumOfRecordId == record.Id).ToListAsync(ct);
        var addendumIds = addenda.Select(a => a.Id).ToList();
        var addendumVersions = await store.Db.Versions.AsNoTracking().Where(v => addendumIds.Contains(v.RecordId)).ToListAsync(ct);
        var addendumVoided = (await store.Db.Voidings.AsNoTracking().Where(x => addendumIds.Contains(x.RecordId)).Select(x => x.RecordId).ToListAsync(ct)).ToHashSet();
        var addendumRows = addenda
            .Select(a => (Addendum: a, Versions: addendumVersions.Where(v => v.RecordId == a.Id).ToList()))
            .Where(x => x.Versions.Count > 0)
            .OrderBy(x => x.Versions.Min(v => v.FinalizedAt)).ThenBy(x => x.Addendum.Id.Value)
            .Select(x => (x.Addendum, Latest: x.Versions.MaxBy(v => v.VersionNumber)!))
            .ToList();

        // 版ごとの引用（その版の写しのまま）と、出所の今の状態（record-quotations.md 6.5）。
        var quoted = await quotations.ViewAsync(record.PatientId, one is null ? versions.Select(v => v.Id).ToList() : [one.Id], [], ct);
        var names = await StaffRefsAsync(staffDirectory,
            versions.SelectMany(v => new[] { v.Author, v.FinalizedBy }).Append(record.Author).Concat(voiding is null ? [] : [voiding.VoidedBy])
                .Concat(addendumRows.Select(x => x.Latest.Author)).Concat(record.NutritionRequestedBy is { } by ? [by] : []).Concat(quoted.Staff), ct);
        object? addendumOf = record.AddendumOfRecordId is { } of ? new { recordId = of.Value, versionNumber = record.AddendumOfVersionNumber } : null;
        var addendaJson = addendumRows.Select(x => new
        {
            recordId = x.Addendum.Id.Value,
            versionNumber = x.Latest.VersionNumber,
            author = names(x.Latest.Author),
            finalizedAt = x.Latest.FinalizedAt,
            addendumOfVersionNumber = x.Addendum.AddendumOfVersionNumber,
            status = addendumVoided.Contains(x.Addendum.Id) ? "voided" : "current",
        }).ToList();
        var latestNumber = versions.Count == 0 ? 0 : versions[0].VersionNumber;

        object Row(RecordVersionRow v) => new
        {
            versionId = v.Id.Value,
            versionNumber = v.VersionNumber,
            status = VersionStatus(v, latestNumber, voiding),
            supersededByVersionId = versions.SingleOrDefault(n => n.SupersedesVersionId == v.Id)?.Id.Value,
            finalizedAt = v.FinalizedAt,
            finalizedBy = names(v.FinalizedBy),
            correctionReason = v.CorrectionReason,
            clinicalAt = v.ClinicalAt,
            quotations = quoted.OfVersion(v.Id, record.EncounterId, names),
        };

        // 刷る前の窓の材料は、版を刷れる職員（医師）の、1つの版の読みにだけ足す。ほかの職員の応答には項目ごと入れない（documents.md 7.4.2・20.18）。
        var canPrint = one is not null && await CanPrintAsync(staffDirectory, store.CurrentStaff, ct);
        object result;
        if (one is null)
        {
            result = new
            {
                patientId = record.PatientId.Value,
                recordId = record.Id.Value,
                encounterId = record.EncounterId?.Value,
                recordType = record.RecordType,
                author = names(record.Author),
                voiding = VoidingJson(voiding, names),
                rewriteOf = record.RewriteOfRecordId is { } src ? new { recordId = src.Value } : null,
                addendumOf,
                addenda = addendaJson,
                versions = versions.Select(Row).ToList(),
            };
        }
        else
        {
            result = new
            {
                patientId = record.PatientId.Value,
                recordId = record.Id.Value,
                encounterId = record.EncounterId?.Value,
                recordType = record.RecordType,
                author = names(record.Author),
                versionId = one.Id.Value,
                versionNumber = one.VersionNumber,
                status = VersionStatus(one, latestNumber, voiding),
                supersededByVersionId = versions.SingleOrDefault(n => n.SupersedesVersionId == one.Id)?.Id.Value,
                finalizedAt = one.FinalizedAt,
                finalizedBy = names(one.FinalizedBy),
                correctionReason = one.CorrectionReason,
                clinicalAt = one.ClinicalAt,
                lastDraftedAt = one.LastDraftedAt,
                patientDemographicsVersion = one.PatientDemographicsVersion,
                subjective = one.Subjective,
                objective = one.Objective,
                assessment = one.Assessment,
                plan = one.Plan,
                quotations = quoted.OfVersion(one.Id, record.EncounterId, names, forPrint: canPrint),
                addendumOf,
            };
            if (canPrint)
            {
                var json = JsonSerializer.SerializeToNode(result, NutritionJson)!.AsObject();
                json["patientDemographicsChanged"] = JsonSerializer.SerializeToNode(await DemographicsChangedAsync(identities, one, ct));
                result = json;
            }
        }

        if (record.RecordType == RecordCodes.NutritionGuidance)
        {
            // 栄養指導の記録（#538、nutrition-records.md 7.4）：依頼、版の時間・形、読んだ職員が依頼した医師なら読みの状態と既読にした版。
            var json = await NutritionVersionsExtrasAsync(result, record, one, store, nutrition, links, names, ct);
            await unitOfWork.CommitAsync(ct);
            return Results.Ok(json);
        }

        await unitOfWork.CommitAsync(ct); // 閲覧の記録を書いてから患者の情報を返す（ADR-0012）
        return Results.Ok(result);
    }
}
