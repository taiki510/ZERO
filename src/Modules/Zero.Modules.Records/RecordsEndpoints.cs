using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Patients;
using Zero.Modules.Reception;

namespace Zero.Modules.Records;

/// <summary>
/// 記録の API（docs/specs/visit-flow.md 7.2節）。判定の順は、認証 → 操作の権限（403）→ 対象の取得（404。別の医療機関の ID は存在しない ID と
/// 1バイトも違わない応答）→ 入力の検査（400）→ 業務の判断（409・作成者でない 403）。
/// 書き込みの本文は操作の対象の患者 patientId（保存・確定は受付 encounterId も）を持ち、記録・受付が属する患者・受付と食い違えば 409 record-context-mismatch
/// （本文に実際の患者・受付を入れない）。保存・確定は、画面で見ている下書きを versionNumber・attemptNumber・expectedRevision で名指しし、
/// サーバーは名指しされた下書きだけを見る（最新の下書きに読み替えない。#1183、HZ-104）。記録の中身（4欄）を返すのは GET だけ。書き込みの応答・失敗の本文・ログに中身を写さない。
/// 確定した版を変える口（PUT・PATCH・DELETE）は作らない（REQ-320 の3）。
/// </summary>
internal static partial class RecordsEndpoints
{
    /// <summary>拒否の記録の上限の時間。要求の取り消し（RequestAborted）とは切り離す（接続を切って拒否の記録を避けさせない。lessons #85）。</summary>
    private static readonly TimeSpan DenialRecordTimeout = TimeSpan.FromSeconds(10);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapPost("/encounters/{encounterId}/records", CreateAsync).RequireOperation(Operation.PhysicianRecordWrite);
        api.MapGet("/encounters/{encounterId}/records", ListAsync).RequireOperation(Operation.PhysicianRecordWriteView);
        api.MapGet("/record-history/{patientId}", HistoryAsync).RequireOperation(Operation.RecordHistoryReadView);
        api.MapPut("/records/{recordId}/draft", SaveAsync).RequireOperation(Operation.PhysicianRecordWrite);
        api.MapPost("/records/{recordId}/finalize", FinalizeAsync).RequireOperation(Operation.PhysicianRecordWrite);
        api.MapGet("/encounters/{encounterId}/previous-visits", PreviousVisitsAsync).RequireOperation(Operation.PhysicianRecordWriteView);
        MapCorrections(api);
        MapPrints(api);
        MapAddenda(api);
        MapPreinterviews(api);
        MapNutrition(api);
        MapRecordTemplates(api);
        MapQuotations(api);
        MapUnfinalized(api);
    }

    /// <summary>
    /// 記録を書く API の種類（#538、nutrition-records.md 3.3・6.0、ADR-0053 の決定1）。医師の記録の API（/api/records/…）と栄養指導の記録の API
    /// （/api/nutrition-records/…）は、中の手順を共有し、記録の種類が自分の種類でなければ 404（存在しない ID と同じ本文）にする。
    /// </summary>
    internal enum RecordApi
    {
        /// <summary>医師の記録（SOAP と追記）。入口は record.physician.write。</summary>
        Physician,

        /// <summary>栄養指導の記録。入口は record.nutrition.write。</summary>
        Nutrition,
    }

    /// <summary>記録の種類が、その API の種類か（違えば 404 にする）。</summary>
    private static bool Owns(this RecordApi api, ClinicalRecordRow record) =>
        (record.RecordType == RecordCodes.NutritionGuidance) == (api == RecordApi.Nutrition);

    // ---- 共通 ----

    private static IResult Problem(int status, string type, string title, Dictionary<string, object?>? extra = null)
    {
        var body = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "urn:zero:problem:" + type,
            ["title"] = title,
            ["status"] = status,
        };
        foreach (var (key, value) in extra ?? [])
        {
            body[key] = value;
        }

        return Results.Json(body, contentType: "application/problem+json", statusCode: status);
    }

    /// <summary>本文の患者・受付が、記録・受付の患者・受付と食い違う（古い画面・別のタブ）。本文に実際の患者・受付（ID・氏名）を入れない（7節）。</summary>
    private static IResult ContextMismatch() =>
        Problem(StatusCodes.Status409Conflict, "record-context-mismatch", "開いている患者・受付と記録の患者・受付が違います。受付一覧から開き直してください");

    private static IResult NotDraftAuthor() =>
        Problem(StatusCodes.Status403Forbidden, "not-draft-author", "この下書きは別の利用者のものなので、保存・確定できません");

    private static bool IsUniqueViolation(DbUpdateException ex) => ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    private static PatientId? ReadPatientId(RequestBody input)
    {
        if (PatientId.TryParse(input.String("patientId", "患者の指定が正しくありません"), out var patient))
        {
            return patient;
        }

        input.Errors["patientId"] = ["患者の指定が正しくありません"];
        return null;
    }

    private static EncounterId? ReadEncounterId(RequestBody input)
    {
        if (EncounterId.TryParse(input.String("encounterId", "受付の指定が正しくありません"), out var encounter))
        {
            return encounter;
        }

        input.Errors["encounterId"] = ["受付の指定が正しくありません"];
        return null;
    }

    private static Guid ReadRequestId(RequestBody input)
    {
        if (Guid.TryParse(input.String("requestId", "要求の識別子が正しくありません"), out var requestId) && requestId != Guid.Empty)
        {
            return requestId;
        }

        input.Errors["requestId"] = ["要求の識別子が正しくありません"];
        return Guid.Empty;
    }

    /// <summary>画面が読んだ下書きの revision（1以上の整数）。</summary>
    private static int ReadExpectedRevision(RequestBody input)
    {
        if (input.Element("expectedRevision") is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var revision) && revision >= 1)
        {
            return revision;
        }

        input.Errors["expectedRevision"] = ["下書きの版の指定が正しくありません"];
        return 0;
    }

    /// <summary>
    /// 保存・確定の本文が名指しした下書きの版・試みの番号。どちらも必須（ない・形が違えば 400）。省いた本文を「最新の下書き」と読まない：revision は
    /// 版・試みごとに 1 から数え直すので、revision だけでは、画面に出ていない訂正の下書きと区別できない（#1183、HZ-104）。
    /// </summary>
    private static (int VersionNumber, short AttemptNumber) ReadDraftNumbers(RequestBody input) =>
        (ReadPositiveInt(input, "versionNumber", int.MaxValue), (short)ReadPositiveInt(input, "attemptNumber", short.MaxValue));

    private static IResult DraftNotFound() =>
        Problem(StatusCodes.Status409Conflict, "draft-not-found", "指定された下書きがありません。開き直してください");

    /// <summary>4欄のひとつ。必ず文字列（空は可）、20,000文字以下、NUL を含まない。誤りの文に入力の値を含めない。</summary>
    private static string ReadField(RequestBody input, string name)
    {
        var text = input.Has(name) ? input.String(name, "文字で入れてください") : null;
        if (text is null)
        {
            input.Errors.TryAdd(name, ["欄の内容がありません"]);
            return string.Empty;
        }

        if (text.Length > RecordsDbContext.FieldMaxLength)
        {
            input.Errors[name] = [$"{RecordsDbContext.FieldMaxLength}文字以内で入れてください"];
        }
        else if (text.Contains('\0', StringComparison.Ordinal))
        {
            input.Errors[name] = ["使えない文字が含まれています"];
        }

        return text;
    }

    /// <summary>ISO 8601 の日時で、時差（Z か ±hh:mm）が付いているもの。</summary>
    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?(Z|[+-]\d{2}:\d{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex IsoDateTimeWithOffset();

    private static DateTimeOffset? ReadClinicalAt(RequestBody input, DateTimeOffset now)
    {
        var text = input.String("clinicalAt", "診療の日時が正しくありません");
        if (text is null || !IsoDateTimeWithOffset().IsMatch(text)
            || !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
        {
            input.Errors["clinicalAt"] = ["診療の日時が正しくありません"];
            return null;
        }

        if (at > now)
        {
            input.Errors["clinicalAt"] = ["今より後の日時は入れられません"];
            return null;
        }

        return at;
    }

    private static Task<IResult> DenyAsync(IAuditRecorder recorder, AuditAction action, ClinicalRecordRow record) =>
        DenyAsync(recorder, action, record, NotDraftAuthor());

    private static async Task<IResult> DenyAsync(IAuditRecorder recorder, AuditAction action, ClinicalRecordRow record, IResult result)
    {
        // 作成者でない職員の保存・確定（NFR-012 の3、REQ-320 の1）。拒否の記録を新しいトランザクションで書く（開いていたトランザクションは取り消される）。
        using var timeout = new CancellationTokenSource(DenialRecordTimeout);
        await recorder.RecordFailureAsync(
            new AuditEvent(action, AuditOutcome.Denied)
            {
                Patient = record.PatientId,
                Target = new AuditTarget(AuditTargetType.ClinicalRecord, AuditTargetId.From(record.Id.Value)),
            },
            timeout.Token);
        return result;
    }

    private static async Task<Func<StaffId, object>> StaffRefsAsync(IStaffDirectory staff, IEnumerable<StaffId> ids, CancellationToken ct)
    {
        var names = await staff.GetDisplayNamesAsync(ids.Distinct().ToList(), ct);
        return id => new { staffId = id.Value, displayName = names.TryGetValue(id, out var name) ? name : null };
    }

    /// <summary>受付の状態の符号（変換は Reception の1か所。#531、preinterview.md 6.6）。</summary>
    private static string EncounterStatusCode(EncounterStatus status) => EncounterStatusCodeNames.Of(status);

    // ---- 下書きの作成（6.3） ----

    private static async Task<IResult> CreateAsync(
        EncounterId encounterId, JsonElement body, HttpContext context, RecordStore store, IEncounterProgress progress, IEncounterDirectory encounters,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct) =>
        await CreateCoreAsync(encounterId, body, context, store, progress, encounters, unitOfWork, recorder, retried: false, ct);

    private static async Task<IResult> CreateCoreAsync(
        EncounterId encounterId, JsonElement body, HttpContext context, RecordStore store, IEncounterProgress progress, IEncounterDirectory encounters,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, bool retried, CancellationToken ct)
    {
        // 1. 受付をロックする（取消・同じ受付への作成と1件ずつ。6.0・6.4節）。見えなければ（存在しない・別の医療機関）404。
        var locked = await progress.LockAsync(encounterId, ct);
        if (locked is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "recordType", "rewriteOfRecordId");
        var requestId = ReadRequestId(input);
        var patient = ReadPatientId(input);
        RecordId? rewriteOf = null;
        if (input.Has("rewriteOfRecordId"))
        {
            // 書き直し（record-corrections.md 6.4）。写す元は取消した記録の ID。
            if (RecordId.TryParse(input.String("rewriteOfRecordId", "写す元の記録の指定が正しくありません"), out var source))
            {
                rewriteOf = source;
            }
            else
            {
                input.Errors.TryAdd("rewriteOfRecordId", ["写す元の記録の指定が正しくありません"]);
            }
        }

        if (input.String("recordType", "記録の種類が正しくありません") != RecordCodes.PhysicianSoap)
        {
            // M2.5 は医師の SOAP だけ（看護・栄養指導の記録は M3。visit-flow.md 10.4節）。
            input.Errors.TryAdd("recordType", ["記録の種類が正しくありません"]);
        }

        if (input.ErrorResult() is { } invalid || patient is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (locked.PatientId != patient.Value)
        {
            await unitOfWork.RollbackAsync(ct);
            return ContextMismatch();
        }

        // 2. 同じ職員の同じ requestId：同じ受付・患者・種類なら1回目の記録を 200 で返す（結果が分からなかった送り直し）。違えば 409（1回目を返さない）。
        var staff = store.CurrentStaff;
        var existing = await store.Db.Records.AsNoTracking().SingleOrDefaultAsync(r => r.Author == staff && r.CreateRequestId == requestId, ct);
        if (existing is not null)
        {
            var same = existing.EncounterId == encounterId && existing.PatientId == patient.Value && existing.RecordType == RecordCodes.PhysicianSoap
                && existing.RewriteOfRecordId == rewriteOf;
            if (!same)
            {
                await unitOfWork.RollbackAsync(ct);
                return Problem(StatusCodes.Status409Conflict, "request-id-reused", "この要求は既に別の内容で受け付けています");
            }

            var revision = await store.Db.Drafts.AsNoTracking().Where(d => d.RecordId == existing.Id)
                .OrderByDescending(d => d.VersionNumber).ThenByDescending(d => d.AttemptNumber).Select(d => d.Revision).FirstAsync(ct);
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(new { recordId = existing.Id.Value, revision });
        }

        // 3. 取消の受付には作らない。
        if (locked.Status == EncounterStatus.Cancelled)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "encounter-cancelled", "取り消された受付です");
        }

        // 3の2. 書き直しなら、写す元を確かめる（record-corrections.md 6.4 の手順4）。
        var summary = await encounters.GetAsync(encounterId, ct) ?? throw new InvalidOperationException("ロックの下で受付が見えなくなりました。");
        RewriteSource? copied = null;
        if (rewriteOf is { } sourceId)
        {
            var checkedSource = await CheckRewriteSourceAsync(sourceId, summary, store, encounters, recorder, unitOfWork, ct);
            if (checkedSource.Refused is { } refused)
            {
                return refused;
            }

            copied = checkedSource.Source;
        }

        // 4. 同じ職員の、同じ受付・同じ種類の確定していない（破棄していない）記録があれば 409（二度押し・別のタブで記録が2つにならないように）。
        var open = await (from r in store.Db.Records.AsNoTracking()
                          join d in store.LiveDrafts on r.Id equals d.RecordId
                          where r.EncounterId == encounterId && r.Author == staff && r.RecordType == RecordCodes.PhysicianSoap
                          orderby r.CreatedAt, r.Id
                          select r.Id).FirstOrDefaultAsync(ct);
        if (open != default)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "open-draft-exists", "この受付には、確定していないあなたの記録があります", new() { ["recordId"] = open.Value });
        }

        // 5. 記録と版1の下書きを足す。診療の日時は受付時刻（REQ-303 の3）。受付の状態は変えない（診察の開始は受付の操作）。
        // 書き直しなら、4欄と診療の日時は取消したときの版の写し（診療日は実際の診察の日のまま。record-corrections.md 3.4.1）。自動では確定しない。
        var now = await store.NowAsync(ct);
        var record = new ClinicalRecordRow
        {
            Id = RecordId.New(),
            PatientId = patient.Value,
            RecordContext = RecordCodes.EncounterContext,
            EncounterId = encounterId,
            RecordType = RecordCodes.PhysicianSoap,
            Author = staff,
            CreatedAt = now,
            CreateRequestId = requestId,
            RewriteOfRecordId = copied?.Record.Id,
            RewriteOfPatientId = copied?.Record.PatientId,
        };
        store.Db.Records.Add(record);
        store.Db.Drafts.Add(new RecordDraftRow
        {
            RecordId = record.Id,
            VersionNumber = 1,
            PatientId = patient.Value,
            Author = staff,
            Subjective = copied?.Version.Subjective ?? string.Empty,
            Objective = copied?.Version.Objective ?? string.Empty,
            Assessment = copied?.Version.Assessment ?? string.Empty,
            Plan = copied?.Version.Plan ?? string.Empty,
            ClinicalAt = copied?.Version.ClinicalAt ?? summary.AcceptedAt.ToUniversalTime(),
            Revision = 1,
            LastDraftedAt = now,
        });
        try
        {
            await store.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex) && !retried)
        {
            // 同じ requestId を別の受付で同時に送った（ロックの行が別々）。やり直して同じ鍵の結果を読み直す（6.0節）。
            await unitOfWork.RollbackAsync(ct);
            return await CreateCoreAsync(encounterId, body, context, store, progress, encounters, unitOfWork, recorder, retried: true, ct);
        }

        recorder.Record(new AuditEvent(AuditAction.RecordDraftCreated, AuditOutcome.Succeeded)
        {
            Patient = record.PatientId,
            Target = new AuditTarget(AuditTargetType.ClinicalRecord, AuditTargetId.From(record.Id.Value)),
        });
        if (copied is not null)
        {
            // 写す元の患者の側からも、記録が別の患者の下書きに写されたことを辿れるように（record-corrections.md 8節）。
            recorder.Record(new AuditEvent(AuditAction.RecordRewriteSourceCopied, AuditOutcome.Succeeded)
            {
                Patient = copied.Record.PatientId,
                Target = new AuditTarget(AuditTargetType.ClinicalRecord, AuditTargetId.From(copied.Record.Id.Value)),
            });
        }

        await unitOfWork.CommitAsync(ct);
        context.Response.Headers.Location = $"/api/encounters/{encounterId}/records";
        return Results.Json(new { recordId = record.Id.Value, revision = 1 }, statusCode: StatusCodes.Status201Created);
    }

    // ---- 下書きの保存（6.3） ----

    private static Task<IResult> SaveAsync(
        RecordId recordId, JsonElement body, RecordStore store, QuotationStore quotations, IEncounterDirectory encounters, IStaffDirectory staffDirectory,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct) =>
        SaveCoreAsync(RecordApi.Physician, recordId, body, store, quotations, encounters, staffDirectory, unitOfWork, recorder, ct);

    private static async Task<IResult> SaveCoreAsync(
        RecordApi api, RecordId recordId, JsonElement body, RecordStore store, QuotationStore quotations, IEncounterDirectory encounters, IStaffDirectory staffDirectory,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct)
    {
        // 受付のロックは取らない（受付の状態を変えないため）。下書きの行のロックで同じ下書きへの保存・確定を1件ずつにする。
        var now = await store.NowAsync(ct);
        var record = await store.Db.Records.AsNoTracking().SingleOrDefaultAsync(r => r.Id == recordId, ct);
        if (record is null || !api.Owns(record))
        {
            // 種類が API の種類と違う記録は、存在しない ID と同じ 404（nutrition-records.md 6.0）。
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        // 栄養指導の記録だけ、指導の時間（分）・形を受ける（医師の記録の本文に足すと知らない項目で 400。7.1）。
        var isNutrition = api == RecordApi.Nutrition;
        string[] keys = isNutrition
            ? ["patientId", "encounterId", "versionNumber", "attemptNumber", "expectedRevision", "subjective", "objective", "assessment", "plan", "clinicalAt", "correctionReason", "guidanceMinutes", "guidanceForm"]
            : ["patientId", "encounterId", "versionNumber", "attemptNumber", "expectedRevision", "subjective", "objective", "assessment", "plan", "clinicalAt", "correctionReason", "quotations"];
        var input = RequestBody.Read(body, keys);
        var patient = ReadPatientId(input);
        var encounter = ReadEncounterId(input);
        var (versionNumber, attemptNumber) = ReadDraftNumbers(input);
        var expectedRevision = ReadExpectedRevision(input);
        var subjective = ReadField(input, "subjective");
        var objective = ReadField(input, "objective");
        var assessment = ReadField(input, "assessment");
        var plan = ReadField(input, "plan");
        var (minutes, minutesOutOfRange) = isNutrition ? ReadGuidanceMinutes(input) : (null, false);
        var form = isNutrition ? ReadGuidanceForm(input) : null;
        var wantedQuotations = isNutrition ? null : ReadQuotations(input); // なければ引用を変えない（record-quotations.md 6.2）

        // 追記の診療の日時は作成の時刻のまま（保存で変えさせない。record-addenda.md 3.5・6.2）。送られたら 400。
        var isAddendum = record.RecordType == RecordCodes.PhysicianAddendum;
        var clinicalAt = isAddendum ? null : ReadClinicalAt(input, now);
        var hasCorrectionReason = input.Has("correctionReason");
        var correctionReason = ReadCorrectionReason(input);
        if (minutesOutOfRange && input.Errors.Count == 0)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status400BadRequest, "guidance-minutes-out-of-range", "指導の時間は1〜600分で入れてください");
        }

        if (input.ErrorResult() is { } invalid || patient is null || encounter is null || (!isAddendum && clinicalAt is null))
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (isAddendum && input.Has("clinicalAt"))
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status400BadRequest, "addendum-clinical-at-fixed", "追記の日時は書き始めた時刻のまま変えられません");
        }

        if (wantedQuotations is not null && CheckQuotationList(wantedQuotations) is { } listProblem)
        {
            await unitOfWork.RollbackAsync(ct);
            return listProblem;
        }

        if (record.PatientId != patient.Value || record.EncounterId != encounter.Value)
        {
            if (wantedQuotations is not null)
            {
                // 引用を含む保存の食い違いは、引用の向きの取り違えの未遂に当たる（record-quotations.md 6.0）。
                return await DenyQuotationAsync(recorder, record, ContextMismatch());
            }

            await unitOfWork.RollbackAsync(ct);
            return ContextMismatch();
        }

        // 本文で名指しした版・試みの下書き（最新の下書きではない。別の画面で確定・破棄された後の、次の下書きに書かない。#1183）。
        var draft = await store.LockDraftAsync(record.Id, versionNumber, attemptNumber, ct);
        if ((draft?.Author ?? record.Author) != store.CurrentStaff)
        {
            return await DenyAsync(recorder, AuditAction.RecordDraftSaved, record);
        }

        if (draft is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return DraftNotFound();
        }

        if (await store.DiscardOfAsync(draft, ct) is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return DraftDiscarded();
        }

        if (draft.VersionNumber == 1 && hasCorrectionReason)
        {
            // 訂正の理由は版2以降の下書きだけ（record-corrections.md 6.2）。
            await unitOfWork.RollbackAsync(ct);
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["correctionReason"] = ["訂正でない下書きに訂正の理由は入れられません"] });
        }

        if (draft.FinalizedVersionId is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "draft-already-finalized", "この記録は既に確定されています");
        }

        if (draft.Revision != expectedRevision)
        {
            // 今の revision と保存した時刻だけを返す（中身は返さない。画面は一覧を読み直して並べる。7.2節）。
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "draft-revision-conflict", "この下書きは別の画面で保存されています", new()
            {
                ["currentRevision"] = draft.Revision,
                ["lastDraftedAt"] = draft.LastDraftedAt,
            });
        }

        // 引用の確かめは4欄を書く前に行い、拒んだら4欄も書かない（record-quotations.md 6.2）。
        QuotationChange? quotationChange = null;
        if (wantedQuotations is not null)
        {
            var (refusal, change) = await CheckQuotationsAsync(record, draft, wantedQuotations, quotations, store.CurrentStaff, unitOfWork, recorder, ct);
            if (refusal is not null)
            {
                return refusal;
            }

            quotationChange = change;
        }

        // 診療の日時の日付が受付の診療日と違っても、保存は受け付けて印を返す（止めるのは確定だけ。6.3節）。受付の行は変わらないのでロックは要らない。
        // 追記は受付の診療日と照らさない（別の日に書く。record-addenda.md 3.5）ので、印は立てない。
        var summary = await encounters.GetAsync(encounter.Value, ct) ?? throw new InvalidOperationException("記録の受付が見えません。");
        var at = clinicalAt ?? draft.ClinicalAt;
        var outside = !isAddendum && RecordStore.ServiceDateOf(at) != summary.ServiceDate;
        await store.SaveDraftAsync(
            draft, new DraftContent(subjective, objective, assessment, plan, at, draft.VersionNumber > 1 ? correctionReason : null, minutes, form), ct);
        if (quotationChange is { IsEmpty: false })
        {
            await quotations.ApplyAsync(record, draft, quotationChange, draft.Revision + 1, now, store.CurrentStaff, ct);
        }

        recorder.Record(new AuditEvent(AuditAction.RecordDraftSaved, AuditOutcome.Succeeded)
        {
            Patient = record.PatientId,
            Target = new AuditTarget(AuditTargetType.ClinicalRecord, AuditTargetId.From(record.Id.Value)),
        });
        if (isNutrition)
        {
            await unitOfWork.CommitAsync(ct);
            return Results.Ok(new { revision = draft.Revision + 1, lastDraftedAt = now, clinicalAtOutsideServiceDate = outside });
        }

        // 今の引用の一覧（7.3 の形）を添える（引用を送らなかった保存でも、引用の状態を画面が新しくできる）。
        var view = await quotations.ViewAsync(record.PatientId, [], [draft], ct);
        var names = await StaffRefsAsync(staffDirectory, view.Staff, ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new
        {
            revision = draft.Revision + 1,
            lastDraftedAt = now,
            clinicalAtOutsideServiceDate = outside,
            quotations = view.OfDraft(draft, record.EncounterId, names),
        });
    }

    // ---- 確定（6.2） ----

    private static async Task<IResult> FinalizeAsync(
        RecordId recordId, JsonElement body, RecordStore store, QuotationStore quotations, IEncounterProgress progress, IEncounterDirectory encounters,
        IPatientDirectory patients, IEncounterOpenOrderDrafts orderDrafts, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct) =>
        await FinalizeCoreAsync(RecordApi.Physician, recordId, body, store, quotations, progress, encounters, patients, orderDrafts, unitOfWork, recorder, retried: false, ct);

    private static async Task<IResult> FinalizeCoreAsync(
        RecordApi api, RecordId recordId, JsonElement body, RecordStore store, QuotationStore quotations, IEncounterProgress progress, IEncounterDirectory encounters,
        IPatientDirectory patients, IEncounterOpenOrderDrafts orderDrafts, IUnitOfWork unitOfWork, IAuditRecorder recorder, bool retried, CancellationToken ct)
    {
        // 1. 記録を読む（見えなければ 404。種類が API の種類と違っても 404）。本文の患者・受付と照らす。
        var now = await store.NowAsync(ct);
        var record = await store.Db.Records.AsNoTracking().SingleOrDefaultAsync(r => r.Id == recordId, ct);
        var isNutrition = api == RecordApi.Nutrition;
        if (record is null || !api.Owns(record))
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        // 端末から送られた確定日時・確定した職員は受け付けない（知らない項目は 400。REQ-320 の2）。
        var input = RequestBody.Read(body, "requestId", "patientId", "encounterId", "versionNumber", "attemptNumber", "expectedRevision");
        var requestId = ReadRequestId(input);
        var patient = ReadPatientId(input);
        var encounter = ReadEncounterId(input);
        var (versionNumber, attemptNumber) = ReadDraftNumbers(input);
        var expectedRevision = ReadExpectedRevision(input);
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

        // 2. 受付の行をロックする（ロックの順番：受付 → 自分の行 → 監査。6.0節）。
        var locked = await progress.LockAsync(encounter.Value, ct) ?? throw new InvalidOperationException("記録の受付が見えません。");

        // 3. 同じ職員の同じ requestId で確定した版があれば：同じ記録・同じ下書き（版・試み）・同じ revision なら
        // その版を返す（何も足さない）。違えば 409（訂正の下書きを名指ししたのに、前の版の結果を「確定した」と返さない。#1183）。
        var staff = store.CurrentStaff;
        var done = await store.Db.Versions.AsNoTracking().SingleOrDefaultAsync(v => v.FinalizedBy == staff && v.FinalizeRequestId == requestId, ct);
        if (done is not null)
        {
            var sameDraft = await store.Db.Drafts.AsNoTracking().AnyAsync(
                d => d.RecordId == record.Id && d.VersionNumber == versionNumber && d.AttemptNumber == attemptNumber && d.FinalizedVersionId == done.Id, ct);
            if (!sameDraft || done.FinalizedFromRevision != expectedRevision)
            {
                await unitOfWork.RollbackAsync(ct);
                return Problem(StatusCodes.Status409Conflict, "request-id-reused", "この要求は既に別の内容で受け付けています");
            }

            var current = await encounters.GetAsync(encounter.Value, ct) ?? throw new InvalidOperationException("記録の受付が見えません。");
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(isNutrition ? NutritionFinalizedBody(record, done) : FinalizedBody(record, done, current.Status));
        }

        // 4. 本文で名指しした版・試みの下書きを FOR UPDATE で読み（最新の下書きではない。#1183）、作成者・確定済み・revision・中身・診療の日時を確かめる。
        var draft = await store.LockDraftAsync(record.Id, versionNumber, attemptNumber, ct);
        if ((draft?.Author ?? record.Author) != staff)
        {
            return await DenyAsync(recorder, AuditAction.RecordFinalized, record);
        }

        // 4の0. 取消した記録・破棄した下書きは確定しない（record-corrections.md 6.2）。
        if (await store.VoidingOfAsync(record.Id, ct) is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return RecordVoided();
        }

        if (draft is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return DraftNotFound();
        }

        if (await store.DiscardOfAsync(draft, ct) is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return DraftDiscarded();
        }

        if (draft.FinalizedVersionId is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "draft-already-finalized", "この記録は既に確定されています");
        }

        if (draft.Revision != expectedRevision)
        {
            // 医師が画面で見た内容と違う内容を確定させない（NFR-022）。
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "draft-revision-conflict", "確かめている間に、この下書きは別の画面で保存されました", new()
            {
                ["currentRevision"] = draft.Revision,
                ["lastDraftedAt"] = draft.LastDraftedAt,
            });
        }

        if (DraftContent.AllBlank(draft.Subjective, draft.Objective, draft.Assessment, draft.Plan))
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status400BadRequest, "all-fields-empty", "4つの欄がすべて空のため、確定できません");
        }

        if (draft.VersionNumber > 1 && IsBlankReason(draft.CorrectionReason))
        {
            // 訂正の理由が空・空白だけ（全角の空白を含む）では確定しない（REQ-321 の3。DB の CHECK も拒む）。
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status400BadRequest, "correction-reason-required", "訂正の理由を入れてください");
        }

        // 4の1. 栄養指導の記録は、指導の時間・形の両方がなければ確定しない（どちらが欠けたかを返す。nutrition-records.md 6.3。DB のトリガーも拒む）。
        if (isNutrition && (draft.GuidanceMinutes is null || draft.GuidanceForm is null))
        {
            await unitOfWork.RollbackAsync(ct);
            var missing = new List<string>();
            if (draft.GuidanceMinutes is null)
            {
                missing.Add("guidanceMinutes");
            }

            if (draft.GuidanceForm is null)
            {
                missing.Add("guidanceForm");
            }

            return Problem(StatusCodes.Status400BadRequest, "nutrition-record-incomplete", "指導の時間と形を選んでから確定してください", new() { ["missing"] = missing });
        }

        // 4の2. 医師の SOAP なら、同じ受付に確定も破棄もしていない処方の下書きがあれば止める（docs/specs/prescriptions.md 6.5節、ADR-0036 の決定3）。
        // 受付の行は手順2でロック済みで、処方の下書きを作る操作も同じ行をロックするので、数えた後に下書きが増えて記録が確定することはない。
        // 他の医師の下書きも数える。件数と作成者だけを返し、中身は返さない。
        // 処方の下書きがあれば今までどおり open-prescription-drafts、処方はないがほかの種類（検査の指示など）の下書きがあれば open-order-drafts
        // （lab-orders-and-nutrition-requests.md 4.2節）。どちらも種類・件数と作成者だけを返し、中身は返さない。
        // 止めるのは新しい処方（版1）の下書きと、ほかの種類の下書き。処方の訂正の下書き（版2以降）は記録の確定を止めない（prescriptions.md 15.3 の3、ADR-0041。#540）。
        if (record.RecordType == RecordCodes.PhysicianSoap
            && (await orderDrafts.ListAsync(encounter.Value, ct)).Where(d => !d.IsCorrection).ToList() is { Count: > 0 } openDrafts)
        {
            await unitOfWork.RollbackAsync(ct);
            var prescriptionDrafts = openDrafts.Where(d => d.Kind == "prescription").ToList();
            if (prescriptionDrafts.Count > 0)
            {
                return Problem(StatusCodes.Status409Conflict, "open-prescription-drafts", "確定していない処方の下書きがあるため、記録を確定できません。処方を確定するか、下書きを破棄してください", new()
                {
                    ["count"] = prescriptionDrafts.Count,
                    ["authors"] = prescriptionDrafts.Select(d => d.Author.Value).Distinct().ToList(),
                    ["kinds"] = openDrafts.Select(d => d.Kind).Distinct().Order(StringComparer.Ordinal).ToList(),
                });
            }

            return Problem(StatusCodes.Status409Conflict, "open-order-drafts", "確定していない指示の下書きがあるため、記録を確定できません。指示を確定するか、下書きを破棄してください", new()
            {
                ["count"] = openDrafts.Count,
                ["authors"] = openDrafts.Select(d => d.Author.Value).Distinct().ToList(),
                ["kinds"] = openDrafts.Select(d => d.Kind).Distinct().Order(StringComparer.Ordinal).ToList(),
            });
        }

        // 4の3. 追記なら、元の記録が取消されていれば 409（元に生きた追記があれば元は取消せないので通常は起きない。不変条件が崩れた印として止める。
        // record-addenda.md 6.2）。追記は受付の診療日と照らさない（後から別の日に書く。3.5）。
        var isAddendum = record.RecordType == RecordCodes.PhysicianAddendum;
        if (isAddendum && record.AddendumOfRecordId is { } originalId && await store.VoidingOfAsync(originalId, ct) is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return RecordVoided();
        }

        var summary = await encounters.GetAsync(encounter.Value, ct) ?? throw new InvalidOperationException("記録の受付が見えません。");
        if (!isAddendum && RecordStore.ServiceDateOf(draft.ClinicalAt) != summary.ServiceDate)
        {
            // 年や月の打ち間違いを確定させない（7.2節、PR #251 の臨床安全の推奨7）。
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status400BadRequest, "clinical-at-outside-service-date", "診療の日時が受付の日と違うため、確定できません");
        }

        // 4の4. 下書きの引用を、出所の今の値と照らし直す（引用した後に訂正・取消された値、別の患者の値を確定させない。record-quotations.md 6.3）。
        var liveQuotations = isNutrition ? [] : await quotations.LiveOfDraftAsync(draft, ct);
        if (await RecheckQuotationsAsync(record, liveQuotations, quotations, unitOfWork, recorder, ct) is { } quotationRefusal)
        {
            return quotationRefusal;
        }

        // 5. 確定時点の患者の基本情報の版（ADR-0022）。
        var demographicsVersion = await patients.GetCurrentDemographicsVersionAsync(record.PatientId, ct)
            ?? throw new InvalidOperationException("記録の患者の基本情報が見えません。");

        // 6. 版を足し、下書きに結び付ける。7. 同じトランザクションで受付を「診察終了」へ（REQ-320 の6、ADR-0023。医師の SOAP だけ。追記は受付を動かさない）。
        var version = new RecordVersionRow
        {
            Id = RecordVersionId.New(),
            RecordId = record.Id,
            PatientId = record.PatientId,
            VersionNumber = draft.VersionNumber,
            SupersedesVersionId = draft.BaseVersionId,
            SupersedesVersionNumber = draft.BaseVersionNumber,
            CorrectionReason = draft.VersionNumber > 1 ? draft.CorrectionReason : null,
            Subjective = draft.Subjective,
            Objective = draft.Objective,
            Assessment = draft.Assessment,
            Plan = draft.Plan,
            ClinicalAt = draft.ClinicalAt,
            LastDraftedAt = draft.LastDraftedAt,
            GuidanceMinutes = draft.GuidanceMinutes,
            GuidanceForm = draft.GuidanceForm,
            Author = draft.Author,
            FinalizedAt = now,
            FinalizedBy = staff,
            PatientDemographicsVersion = demographicsVersion,
            FinalizedFromRevision = draft.Revision,
            FinalizeRequestId = requestId,
        };
        try
        {
            // 引用は版の行より先に書く（版の行ができた後は、DB が引用を足させない。record-quotations.md 5.1）。
            await quotations.WriteVersionAsync(liveQuotations, version.Id, ct);
            store.Db.Versions.Add(version);
            await store.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex) && !retried)
        {
            // ロックの下で起きないはずの一意の違反（実装の誤り）。500 にせず、やり直して同じ鍵の結果を読み直す（6.0節）。
            await unitOfWork.RollbackAsync(ct);
            return await FinalizeCoreAsync(api, recordId, body, store, quotations, progress, encounters, patients, orderDrafts, unitOfWork, recorder, retried: true, ct);
        }

        await store.MarkFinalizedAsync(draft, version.Id, ct);
        if (record.RecordType == RecordCodes.PhysicianSoap
            && await progress.RecordFinalizedAsync(locked, version.Id.Value, ct) == EncounterTransitionResult.Cancelled)
        {
            // 取消は記録があると行えないので、通常は起きない（6.1節）。
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "encounter-cancelled", "取り消された受付です");
        }

        recorder.Record(new AuditEvent(AuditAction.RecordFinalized, AuditOutcome.Succeeded)
        {
            Patient = record.PatientId,
            Target = new AuditTarget(AuditTargetType.RecordVersion, AuditTargetId.From(version.Id.Value)),
        });
        var after = await encounters.GetAsync(encounter.Value, ct) ?? throw new InvalidOperationException("記録の受付が見えません。");
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(isNutrition ? NutritionFinalizedBody(record, version) : FinalizedBody(record, version, after.Status));
    }

    private static object FinalizedBody(ClinicalRecordRow record, RecordVersionRow version, EncounterStatus status) => new
    {
        recordId = record.Id.Value,
        versionId = version.Id.Value,
        versionNumber = version.VersionNumber,
        finalizedAt = version.FinalizedAt,
        encounterStatus = EncounterStatusCode(status),
    };

    /// <summary>栄養指導の記録の確定の応答（受付の状態は変えないので返さない。nutrition-records.md 6.3）。</summary>
    private static object NutritionFinalizedBody(ClinicalRecordRow record, RecordVersionRow version) => new
    {
        recordId = record.Id.Value,
        versionId = version.Id.Value,
        versionNumber = version.VersionNumber,
        finalizedAt = version.FinalizedAt,
    };

    // ---- 受付の記録の一覧と中身（7.2） ----

    private static async Task<IResult> ListAsync(
        EncounterId encounterId, string? accessReason, RecordStore store, QuotationStore quotations, IEncounterDirectory encounters, IStaffDirectory staffDirectory,
        IPatientAccessAudit access, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var now = await store.NowAsync(ct);
        var summary = await encounters.GetAsync(encounterId, ct);
        if (summary is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        // 患者の情報を返すので、読む前に閲覧の記録を積む（受付が今日で取消でなければ「受付あり」。visit-flow.md 7.2節）。
        var today = RecordStore.ServiceDateOf(now);
        var hasVisitToday = summary.ServiceDate == today && summary.Status != EncounterStatus.Cancelled;
        switch (await access.OpenAsync(summary.PatientId, hasVisitToday, accessReason, ct))
        {
            case PatientOpenDecision.ReasonRequired:
                return Problem(StatusCodes.Status403Forbidden, "access-reason-required", "開く理由を選んでください");
            case PatientOpenDecision.InvalidReason:
                await unitOfWork.RollbackAsync(ct);
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["accessReason"] = ["開く理由の指定が正しくありません"] });
        }

        var staff = store.CurrentStaff;
        // 医師の記録の一覧には、栄養指導の記録を出さない（種類で絞る。nutrition-records.md 4.3。栄養指導の記録は /nutrition-records で読む）。
        var records = await store.Db.Records.AsNoTracking()
            .Where(r => r.EncounterId == encounterId && r.RecordType != RecordCodes.NutritionGuidance)
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync(ct);
        var ids = records.Select(r => r.Id).ToList();
        var versions = await store.Db.Versions.AsNoTracking().Where(v => ids.Contains(v.RecordId)).ToListAsync(ct);
        var drafts = await store.LiveDrafts.Where(d => ids.Contains(d.RecordId)).ToListAsync(ct);
        var voidings = await store.Db.Voidings.AsNoTracking().Where(x => ids.Contains(x.RecordId)).ToListAsync(ct);
        var rewriteSources = records.Where(r => r.RewriteOfRecordId is not null).Select(r => r.RewriteOfRecordId!.Value).ToList();
        var sourceVoidings = await store.Db.Voidings.AsNoTracking().Where(x => rewriteSources.Contains(x.RecordId)).ToListAsync(ct);
        // 引用と、出所の今の状態（自分の下書きと、各記録の最新の確定した版。record-quotations.md 6.5）。他人の下書きの引用は読まない。
        var latestVersions = versions.GroupBy(v => v.RecordId).Select(g => g.MaxBy(v => v.VersionNumber)!.Id).ToList();
        var quoted = await quotations.ViewAsync(summary.PatientId, latestVersions, drafts.Where(d => d.Author == staff).ToList(), ct);
        var names = await StaffRefsAsync(staffDirectory, records.Select(r => r.Author).Concat(drafts.Select(d => d.Author))
            .Concat(versions.SelectMany(v => new[] { v.Author, v.FinalizedBy })).Concat(voidings.Select(x => x.VoidedBy)).Concat(quoted.Staff), ct);

        // 写した元は記録の ID と、その取消の時刻だけ（写した元の患者・理由・中身は返さない。record-corrections.md 7.2）。
        object? RewriteOf(ClinicalRecordRow r) => r.RewriteOfRecordId is { } src
            ? new { recordId = src.Value, voidedAt = sourceVoidings.SingleOrDefault(x => x.RecordId == src)?.VoidedAt }
            : null;

        // 追記（record-addenda.md 7.2）は独立の行にせず、元の記録の行の addenda に入れ子で出す（取消した追記も含める。画面が畳む）。
        // 追記の受付は元と同じなので、この受付の記録の中にある。
        var addenda = records.Where(r => r.RecordType == RecordCodes.PhysicianAddendum).ToList();
        object? AddendumOf(ClinicalRecordRow r) => r.AddendumOfRecordId is { } of
            ? new { recordId = of.Value, versionNumber = r.AddendumOfVersionNumber }
            : null;

        var finalizedVersions = new List<object>();
        var myDrafts = new List<object>();
        var otherDrafts = new List<object>();
        foreach (var record in records)
        {
            // 各記録の最新の確定した版だけ（取消した記録も含む。古い版は版の一覧から開く。record-corrections.md 7.2・7.3）。
            if (record.RecordType != RecordCodes.PhysicianAddendum && versions.Where(v => v.RecordId == record.Id).MaxBy(v => v.VersionNumber) is { } v)
            {
                finalizedVersions.Add(new
                {
                    recordId = record.Id.Value,
                    versionId = v.Id.Value,
                    versionNumber = v.VersionNumber,
                    author = names(v.Author),
                    finalizedAt = v.FinalizedAt,
                    finalizedBy = names(v.FinalizedBy),
                    clinicalAt = v.ClinicalAt,
                    lastDraftedAt = v.LastDraftedAt,
                    subjective = v.Subjective,
                    objective = v.Objective,
                    assessment = v.Assessment,
                    plan = v.Plan,
                    quotations = quoted.OfVersion(v.Id, record.EncounterId, names),
                    voiding = VoidingJson(voidings.SingleOrDefault(x => x.RecordId == record.Id), names),
                    rewriteOf = RewriteOf(record),
                    addenda = FinalizedAddendaOf(record.Id, addenda, versions, voidings, names, staff, includeVoided: true,
                        (row, a, latest) => row["quotations"] = quoted.OfVersion(latest.Id, a.EncounterId, names)).Rows,
                });
            }

            foreach (var d in drafts.Where(d => d.RecordId == record.Id).OrderBy(d => d.VersionNumber))
            {
                if (d.Author == staff)
                {
                    myDrafts.Add(new
                    {
                        recordId = record.Id.Value,
                        versionNumber = d.VersionNumber,
                        attemptNumber = (int)d.AttemptNumber,
                        revision = d.Revision,
                        clinicalAt = d.ClinicalAt,
                        clinicalAtOutsideServiceDate = record.RecordType != RecordCodes.PhysicianAddendum && RecordStore.ServiceDateOf(d.ClinicalAt) != summary.ServiceDate,
                        lastDraftedAt = d.LastDraftedAt,
                        subjective = d.Subjective,
                        objective = d.Objective,
                        assessment = d.Assessment,
                        plan = d.Plan,
                        quotations = quoted.OfDraft(d, record.EncounterId, names),
                        baseVersionId = d.BaseVersionId?.Value,
                        correctionReason = d.CorrectionReason,
                        rewriteOf = RewriteOf(record),
                        addendumOf = AddendumOf(record),
                    });
                }
                else
                {
                    // 他人の下書きは「下書きあり（書き手）」だけ。中身・revision・時刻を返さない（REQ-302 の4、NFR-012 の3）。
                    // 追記の下書きなら、元の記録の ID だけを添える（画面が「他の医師が追記を書いています」と出す。record-addenda.md 7.2）。
                    otherDrafts.Add(new { recordId = record.Id.Value, author = names(d.Author), addendumOfRecordId = record.AddendumOfRecordId?.Value });
                }
            }
        }

        await unitOfWork.CommitAsync(ct); // 閲覧の記録を書いてから患者の情報を返す（ADR-0012）
        return Results.Ok(new
        {
            encounterId = summary.EncounterId.Value,
            patientId = summary.PatientId.Value,
            finalizedVersions,
            myDrafts,
            otherDrafts,
        });
    }
}
