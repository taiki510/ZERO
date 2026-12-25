using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Patients;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Modules.Orders;

/// <summary>
/// 栄養指導の依頼と管理栄養士の一覧の API（docs/specs/lab-orders-and-nutrition-requests.md 6.7〜6.9・7.5・7.6節、#537）。判定の順は検査の指示と同じ：
/// 認証 → 操作の権限（403）→ 対象の取得（404。別の医療機関の ID は存在しない ID と同じ応答）→ 入力の検査（400）→ 照合（409 nutrition-request-context-mismatch）
/// → 業務の判断（409・作成者でない 403）。書き込みの 409 は依頼の中身を返さない。
/// 依頼の中身は医師の入れた3つの自由記述だけで、サーバーは長さと制御文字を確かめて保存するだけ（既定の文・候補・目標・方針を入れない。4.4節、[R-SaMD] F-30、REQ-412 の4）。
/// </summary>
internal static partial class NutritionRequestsEndpoints
{
    private static readonly TimeSpan DenialRecordTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    /// <summary>自由記述の各欄の上限（文字。DB の CHECK の char_length と同じ数え方）。</summary>
    private const int MaxTextLength = 1000;

    private const int MaxReasonLength = 500;

    /// <summary>ほかの受付で出した、記録がまだの依頼を返す件数の上限（7.5節の earlierOpen）。</summary>
    private const int EarlierOpenLimit = 50;

    /// <summary>目的が「空白だけ」かを決める文字（DB の CHECK の btrim と同じ集まり。全角の空白を含む）。</summary>
    private static readonly char[] BlankCharacters = [' ', '\t', '\r', '\n', '　'];

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapPost("/encounters/{encounterId}/nutrition-requests", CreateAsync).RequireOperation(Operation.NutritionRequestConfirm);
        api.MapGet("/encounters/{encounterId}/nutrition-requests", ListAsync).RequireOperation(Operation.NutritionRequestConfirmView);
        api.MapPut("/nutrition-requests/{nutritionRequestId}/draft", SaveAsync).RequireOperation(Operation.NutritionRequestConfirm);
        api.MapPost("/nutrition-requests/{nutritionRequestId}/finalize", FinalizeAsync).RequireOperation(Operation.NutritionRequestConfirm);
        api.MapPost("/nutrition-requests/{nutritionRequestId}/discard", DiscardAsync).RequireOperation(Operation.NutritionRequestConfirm);
        api.MapPost("/nutrition-requests/{nutritionRequestId}/cancel", CancelAsync).RequireOperation(Operation.NutritionRequestConfirm);
        api.MapGet("/nutrition-worklist", WorklistAsync).RequireOperation(Operation.NutritionRecordWriteView);
        api.MapGet("/nutrition-requests/{nutritionRequestId}", OpenAsync).RequireOperation(Operation.NutritionRecordWriteView);
        api.MapPost("/nutrition-requests/{nutritionRequestId}/accept", AcceptAsync).RequireOperation(Operation.NutritionRecordWrite);
        MapRecordLinks(api); // 栄養指導の記録との結び付き（#538、nutrition-records.md 6.8・7.6）
    }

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

    private static IResult Conflict(string type, string title, Dictionary<string, object?>? extra = null) => Problem(StatusCodes.Status409Conflict, type, title, extra);

    private static IResult BadRequest(string type, string title) => Problem(StatusCodes.Status400BadRequest, type, title);

    private static IResult DraftRevisionConflict(NutritionDraftRow draft) =>
        Conflict("draft-revision-conflict", "この下書きは別の画面で保存されています", new() { ["currentRevision"] = draft.Revision, ["lastDraftedAt"] = draft.LastDraftedAt });

    private static IResult RequestIdReused() => Conflict("request-id-reused", "この要求は既に別の内容で受け付けています");

    private static bool IsUniqueViolation(Exception ex) => ex is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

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

    private static Guid ReadGuid(RequestBody input, string name, string message)
    {
        if (Guid.TryParse(input.String(name, message), out var value) && value != Guid.Empty)
        {
            return value;
        }

        input.Errors[name] = [message];
        return Guid.Empty;
    }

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
    /// 自由記述の欄を読む（6.7節）。欠けた欄・null・文字列でない値は誤り（欠けた欄を既定の文で補わない）。空の文字は通す。
    /// 上限は文字（Unicode のコードポイント）で数え、制御文字は改行・CR・タブだけを通す。対になっていないサロゲートは拒む（DB に渡せない）。
    /// 誤りの文に入力の値を含めない。
    /// </summary>
    private static string ReadText(RequestBody input, string name, string message)
    {
        if (input.Element(name) is not { ValueKind: JsonValueKind.String })
        {
            input.Errors[name] = [message];
            return "";
        }

        var text = input.String(name, message);
        if (text is null || !IsAcceptableText(text, MaxTextLength))
        {
            input.Errors[name] = [message];
            return "";
        }

        return text;
    }

    internal static bool IsAcceptableText(string text, int maxLength)
    {
        var count = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1]))
                {
                    return false;
                }

                i++;
            }
            else if (char.IsLowSurrogate(c) || (char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
            {
                return false;
            }

            count++;
            if (count > maxLength)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 目的が書かれているか（DB の CHECK (length(btrim(purpose, …)) >= 1) と同じ判定）。書き出しの取り込みだけが使う（6.7節の「空」の判定）。
    /// 入口の判定（<see cref="HasVisibleText"/>）を取り込みに当てると、前に確定できていた見えない文字だけの目的が1件でもある医療機関の復元が止まる。
    /// </summary>
    internal static bool HasPurpose(string purpose) => purpose.Trim(BlankCharacters).Length > 0;

    /// <summary>
    /// 見える文字が1つでもあるか（6.7節の「空」の判定、#752）。空白・制御文字・書式文字（ノーブレークスペース、ゼロ幅の空白など）だけなら空とみなす。
    /// 確定の目的・取消の理由・下書きの complete の入口だけに当てる。画面の「記載なし」の判定（web/src/nutritionRequests/text.ts）も同じ集まりで決める。
    /// </summary>
    internal static bool HasVisibleText(string text) =>
        text.EnumerateRunes().Any(r => !Rune.IsWhiteSpace(r) && Rune.GetUnicodeCategory(r) is not (UnicodeCategory.Control or UnicodeCategory.Format));

    /// <summary>
    /// 取り違えの未遂（本文の患者・受付が依頼・受付と違う）と、作成者でない職員の書き込みを、開いていたトランザクションを取り消した後の新しいトランザクションで、
    /// 拒否の記録（access.authorization_denial）と監査（denied）に残す（8節）。患者は依頼・受付の行の値（本文の値ではない）。
    /// </summary>
    private static async Task RecordDenialAsync(
        IUnitOfWork unitOfWork, IAuthorizationDenialLog denials, IAuditRecorder recorder, string operationCode, AuditAction action, PatientId patient, AuditTarget? target)
    {
        using var timeout = new CancellationTokenSource(DenialRecordTimeout);
        await unitOfWork.RollbackAsync(timeout.Token);
        await unitOfWork.BeginAsync(timeout.Token);
        await denials.RecordAsync(operationCode, timeout.Token);
        recorder.Record(new AuditEvent(action, AuditOutcome.Denied) { Patient = patient, Target = target });
        await unitOfWork.CommitAsync(timeout.Token);
    }

    private static async Task<IResult> ContextMismatchAsync(
        IUnitOfWork unitOfWork, IAuthorizationDenialLog denials, IAuditRecorder recorder, AuditAction action, PatientId patient, AuditTarget? target)
    {
        await RecordDenialAsync(unitOfWork, denials, recorder, "order.nutrition_request_context_mismatch", action, patient, target);
        return Conflict("nutrition-request-context-mismatch", "開いている患者・受付と栄養指導の依頼の患者・受付が違います。開き直してください");
    }

    private static async Task<IResult> NotAuthorAsync(IUnitOfWork unitOfWork, IAuthorizationDenialLog denials, IAuditRecorder recorder, AuditAction action, NutritionRequestRow request,
        string type, string title)
    {
        await RecordDenialAsync(unitOfWork, denials, recorder, "order.nutrition_request_not_author", action, PatientId.From(request.PatientId), RequestTarget(request.Id));
        return Problem(StatusCodes.Status403Forbidden, type, title);
    }

    private static AuditTarget RequestTarget(Guid id) => new(AuditTargetType.NutritionRequest, AuditTargetId.From(id));

    private static AuditTarget VersionTarget(Guid id) => new(AuditTargetType.NutritionRequestVersion, AuditTargetId.From(id));

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateOnly TokyoDate(DateTimeOffset now) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Tokyo).DateTime);

    /// <summary>API の符号（ほかの一覧と同じ）。</summary>
    private static string SexCode(Sex sex) => sex switch
    {
        Sex.Male => "male",
        Sex.Female => "female",
        Sex.Other => "other",
        Sex.Unknown => "unknown",
        _ => throw new ArgumentOutOfRangeException(nameof(sex), sex, null),
    };

    private static async Task<Func<Guid, object>> StaffRefsAsync(IStaffDirectory staff, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var names = await staff.GetDisplayNamesAsync(ids.Distinct().Select(StaffId.From).ToList(), ct);
        return id => new { staffId = id, displayName = names.TryGetValue(StaffId.From(id), out var name) ? name : null };
    }

    private static object? AcceptanceJson(NutritionAcceptanceRow? acceptance, Func<Guid, object> names) =>
        acceptance is null ? null : new { acceptedBy = names(acceptance.AcceptedBy), acceptedAt = acceptance.AcceptedAt };

    /// <summary>
    /// 管理栄養士・看護師も読む応答の取消（一覧・依頼を開く読み・時系列。7.6・7.7節）。理由（reason）は返さない：取り違えた相手の患者のことが書かれうる（HZ-535）。
    /// 医師の一覧（7.5節）だけが理由を返す。
    /// </summary>
    internal static object? CancellationJson(NutritionCancellationRow? cancellation, Func<Guid, object> names) =>
        cancellation is null ? null : new { cancelledAt = cancellation.CancelledAt, cancelledBy = names(cancellation.CancelledBy), cause = cancellation.Cause };

    /// <summary>
    /// 患者の情報を返す読みの前に、閲覧の記録を積む。null なら続けてよい。決まりにない理由は「理由なし」と同じに扱い、理由を選ばせる設定で今日の受付がなければ
    /// 403 access-reason-required（拒否の記録が残る）、そうでなければ 400 にする（決まりにない理由で開けた形を残さない）。
    /// </summary>
    private static async Task<IResult?> OpenPatientAsync(
        PatientId patient, bool hasVisitToday, string? accessReason, AuditTarget? target, IPatientAccessAudit access, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var decision = await access.OpenAsync(patient, hasVisitToday, accessReason, target, ct);
        if (decision == PatientOpenDecision.InvalidReason)
        {
            decision = await access.OpenAsync(patient, hasVisitToday, null, target, ct);
            if (decision != PatientOpenDecision.ReasonRequired)
            {
                // 理由なしで開ける場面でも、決まりにない理由の要求は 400 にする（積んだ閲覧の記録は取り消す）。
                await unitOfWork.RollbackAsync(ct);
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["accessReason"] = ["開く理由の指定が正しくありません"] });
            }
        }

        return decision switch
        {
            PatientOpenDecision.ReasonRequired => Problem(StatusCodes.Status403Forbidden, "access-reason-required", "開く理由を選んでください"),
            PatientOpenDecision.InvalidReason => throw new InvalidOperationException("開く理由の判定が想定外です。"),
            _ => null,
        };
    }

    // ---- 作成（6.7節。検査の指示の 6.2 と同じ手順） ----

    private static Task<IResult> CreateAsync(
        EncounterId encounterId, JsonElement body, HttpContext context, NutritionRequestStore store, IEncounterProgress progress,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct) =>
        CreateCoreAsync(encounterId, body, context, store, progress, unitOfWork, recorder, denials, retried: false, ct);

    private static async Task<IResult> CreateCoreAsync(
        EncounterId encounterId, JsonElement body, HttpContext context, NutritionRequestStore store, IEncounterProgress progress,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, bool retried, CancellationToken ct)
    {
        // 1. 受付をロックする（取消・記録の確定と1件ずつ。3.3節の不変条件）。見えなければ 404。照合。
        await unitOfWork.BeginAsync(ct);
        var locked = await progress.LockAsync(encounterId, ct);
        if (locked is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId");
        var requestId = ReadGuid(input, "requestId", "要求の識別子が正しくありません");
        var patient = ReadPatientId(input);
        if (input.ErrorResult() is { } invalid || patient is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (locked.PatientId != patient.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.NutritionRequestDraftCreated, locked.PatientId, null);
        }

        // 2. 同じ職員の同じ requestId：同じ受付・患者なら1回目の依頼を 200 で返す。違えば 409（前の依頼の中身・患者は返さない）。
        var staff = store.CurrentStaff;
        if (await store.RequestByCreateRequestAsync(staff.Value, requestId, ct) is { } existing)
        {
            if (existing.EncounterId != encounterId.Value || existing.PatientId != patient.Value.Value)
            {
                await unitOfWork.RollbackAsync(ct);
                return RequestIdReused();
            }

            var revision = (await store.DraftAsync(existing.Id, ct))!.Revision;
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(new { nutritionRequestId = existing.Id, revision });
        }

        // 3. 取消の受付・記録の確定の後の受付には作らない（下書きが「診察終了」のまま漏れる経路を作らない）。
        if (locked.Status == EncounterStatus.Cancelled)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("encounter-cancelled", "取り消された受付です");
        }

        if (locked.Status is EncounterStatus.ExaminationFinished or EncounterStatus.AwaitingBilling or EncounterStatus.Settled)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("encounter-examination-finished", "記録を確定した後の受付には、栄養指導の依頼を作れません");
        }

        // 4. 依頼と、3つの欄とも空の版1の下書きを足す（既定の文・候補を入れない。4.4節）。
        var request = new NutritionRequestRow(Guid.NewGuid(), patient.Value.Value, encounterId.Value, staff.Value, default, requestId);
        try
        {
            await store.InsertRequestAsync(request, ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex) && !retried)
        {
            // 同じ requestId を別の受付で同時に送った（ロックの行が別々）。やり直して同じ鍵の結果を読み直す。
            await unitOfWork.RollbackAsync(ct);
            return await CreateCoreAsync(encounterId, body, context, store, progress, unitOfWork, recorder, denials, retried: true, ct);
        }

        await store.InsertDraftAsync(request, ct);

        // 5. 監査。
        recorder.Record(new AuditEvent(AuditAction.NutritionRequestDraftCreated, AuditOutcome.Succeeded) { Patient = patient.Value, Target = RequestTarget(request.Id) });
        await unitOfWork.CommitAsync(ct);
        context.Response.Headers.Location = $"/api/encounters/{encounterId}/nutrition-requests";
        return Results.Json(new { nutritionRequestId = request.Id, revision = 1 }, statusCode: StatusCodes.Status201Created);
    }

    // ---- 保存（6.7節。文字の列を書き換え revision を1つ増やす） ----

    private static async Task<IResult> SaveAsync(
        NutritionRequestId nutritionRequestId, JsonElement body, NutritionRequestStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials,
        CancellationToken ct)
    {
        // 受付のロックは取らない（処方・検査の指示の保存と同じ。保存は下書きを増やさない）。下書きの行のロックで同じ下書きへの保存・確定を1件ずつにする。
        var request = await store.RequestAsync(nutritionRequestId.Value, ct);
        if (request is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "patientId", "encounterId", "expectedRevision", "purpose", "requestedGuidance", "cautions");
        var patient = ReadPatientId(input);
        var encounter = ReadEncounterId(input);
        var expectedRevision = ReadExpectedRevision(input);
        var text = new NutritionRequestText(
            ReadText(input, "purpose", "依頼の目的は1000文字以内で入れてください（使えない文字が含まれています）"),
            ReadText(input, "requestedGuidance", "指導してほしいことは1000文字以内で入れてください（使えない文字が含まれています）"),
            ReadText(input, "cautions", "注意点は1000文字以内で入れてください（使えない文字が含まれています）"));
        if (input.ErrorResult() is { } invalid || patient is null || encounter is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (request.PatientId != patient.Value.Value || request.EncounterId != encounter.Value.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.NutritionRequestDraftSaved, PatientId.From(request.PatientId), RequestTarget(request.Id));
        }

        var draft = await store.LockDraftAsync(request.Id, ct) ?? throw new InvalidOperationException("栄養指導の依頼に下書きがありません。");
        if (draft.Author != store.CurrentStaff.Value)
        {
            return await NotAuthorAsync(unitOfWork, denials, recorder, AuditAction.NutritionRequestDraftSaved, request, "not-draft-author", "この下書きは別の利用者のものなので、保存・確定・破棄できません");
        }

        if (draft.DiscardedAt is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("draft-discarded", "この栄養指導の依頼の下書きは破棄されています");
        }

        if (draft.FinalizedVersionId is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("draft-already-finalized", "この栄養指導の依頼は既に確定されています");
        }

        if (draft.Revision != expectedRevision)
        {
            await unitOfWork.RollbackAsync(ct);
            return DraftRevisionConflict(draft);
        }

        await store.SaveDraftAsync(draft, text, ct);
        var now = await store.NowAsync(ct);
        recorder.Record(new AuditEvent(AuditAction.NutritionRequestDraftSaved, AuditOutcome.Succeeded) { Patient = PatientId.From(request.PatientId), Target = RequestTarget(request.Id) });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { nutritionRequestId = request.Id, revision = draft.Revision + 1, lastDraftedAt = now, complete = HasVisibleText(text.Purpose) });
    }

    // ---- 確定（6.7節。処方メモ 6.3 の手順） ----

    private static Task<IResult> FinalizeAsync(
        NutritionRequestId nutritionRequestId, JsonElement body, NutritionRequestStore store, IEncounterProgress progress, IPatientDirectory patients,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct) =>
        FinalizeCoreAsync(nutritionRequestId, body, store, progress, patients, unitOfWork, recorder, denials, retried: false, ct);

    private static async Task<IResult> FinalizeCoreAsync(
        NutritionRequestId nutritionRequestId, JsonElement body, NutritionRequestStore store, IEncounterProgress progress, IPatientDirectory patients,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, bool retried, CancellationToken ct)
    {
        // 1. 依頼を読む（見えなければ 404）。本文の患者・受付と照らす。端末から送られた確定日時・確定した職員は受け付けない（知らない項目は 400）。
        var request = await store.RequestAsync(nutritionRequestId.Value, ct);
        if (request is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "encounterId", "expectedRevision");
        var requestId = ReadGuid(input, "requestId", "要求の識別子が正しくありません");
        var patient = ReadPatientId(input);
        var encounter = ReadEncounterId(input);
        var expectedRevision = ReadExpectedRevision(input);
        if (input.ErrorResult() is { } invalid || patient is null || encounter is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (request.PatientId != patient.Value.Value || request.EncounterId != encounter.Value.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.NutritionRequestFinalized, PatientId.From(request.PatientId), RequestTarget(request.Id));
        }

        // 2. 受付の行をロックする（ロックの順番：受付 → 自分の行 → 監査）。
        var locked = await progress.LockAsync(encounter.Value, ct) ?? throw new InvalidOperationException("栄養指導の依頼の受付が見えません。");
        if (locked.Status == EncounterStatus.Cancelled)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("encounter-cancelled", "取り消された受付です");
        }

        // 3. 同じ職員の同じ requestId の版：同じ依頼・同じ revision ならその版を返す（何も足さない）。違えば 409。
        var staff = store.CurrentStaff;
        if (await store.VersionByRequestAsync(staff.Value, requestId, ct) is { } done)
        {
            await unitOfWork.RollbackAsync(ct);
            return done.NutritionRequestId != request.Id || done.FinalizedFromRevision != expectedRevision
                ? RequestIdReused()
                : Results.Ok(new { nutritionRequestId = request.Id, versionId = done.Id, finalizedAt = done.FinalizedAt });
        }

        // 4. 下書きを FOR UPDATE で読み、作成者・破棄・確定済み・revision・目的を確かめる。
        var draft = await store.LockDraftAsync(request.Id, ct) ?? throw new InvalidOperationException("栄養指導の依頼に下書きがありません。");
        if (draft.Author != staff.Value)
        {
            return await NotAuthorAsync(unitOfWork, denials, recorder, AuditAction.NutritionRequestFinalized, request, "not-draft-author", "この下書きは別の利用者のものなので、保存・確定・破棄できません");
        }

        if (draft.DiscardedAt is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("draft-discarded", "この栄養指導の依頼の下書きは破棄されています");
        }

        if (draft.FinalizedVersionId is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("draft-already-finalized", "この栄養指導の依頼は既に確定されています");
        }

        if (draft.Revision != expectedRevision)
        {
            await unitOfWork.RollbackAsync(ct);
            return DraftRevisionConflict(draft);
        }

        if (!HasVisibleText(draft.Text.Purpose))
        {
            // 目的のない依頼は確定させない（空白だけなら DB の CHECK も拒む。見えない文字だけの目的は入口だけで止める）。指導してほしいこと・注意点は空でよい（5.5節）。
            await unitOfWork.RollbackAsync(ct);
            return BadRequest("nutrition-request-incomplete", "依頼の目的を入れてください。目的がないと確定できません");
        }

        // 5. 確定時点の患者の基本情報の版（ADR-0022）。
        var demographicsVersion = await patients.GetCurrentDemographicsVersionAsync(PatientId.From(request.PatientId), ct)
            ?? throw new InvalidOperationException("栄養指導の依頼の患者の基本情報が見えません。");

        // 6. 版を足し（中身は下書きの今の文字＝医師が見た文字）、下書きに結び付ける。受付の状態は変えない。
        var version = new NutritionVersionRow(Guid.NewGuid(), request.Id, request.PatientId, draft.VersionNumber, draft.Text, draft.Author, staff.Value, default, draft.Revision, requestId);
        try
        {
            await store.InsertVersionAsync(version, demographicsVersion, ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex) && !retried)
        {
            // ロックの下で起きないはずの一意の違反。500 にせず、やり直して同じ鍵の結果を読み直す。
            await unitOfWork.RollbackAsync(ct);
            return await FinalizeCoreAsync(nutritionRequestId, body, store, progress, patients, unitOfWork, recorder, denials, retried: true, ct);
        }

        await store.MarkFinalizedAsync(draft, version.Id, ct);
        var saved = await store.VersionAsync(version.Id, ct) ?? throw new InvalidOperationException("確定した版が見えません。");

        // 7. 監査（文字は入れない）。
        recorder.Record(new AuditEvent(AuditAction.NutritionRequestFinalized, AuditOutcome.Succeeded) { Patient = PatientId.From(request.PatientId), Target = VersionTarget(version.Id) });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { nutritionRequestId = request.Id, versionId = saved.Id, finalizedAt = saved.FinalizedAt });
    }

    // ---- 破棄（6.7節） ----

    private static async Task<IResult> DiscardAsync(
        NutritionRequestId nutritionRequestId, JsonElement body, NutritionRequestStore store, IEncounterProgress progress, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IAuthorizationDenialLog denials, CancellationToken ct)
    {
        var request = await store.RequestAsync(nutritionRequestId.Value, ct);
        if (request is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "patientId", "encounterId", "expectedRevision");
        var patient = ReadPatientId(input);
        var encounter = ReadEncounterId(input);
        var expectedRevision = ReadExpectedRevision(input);
        if (input.ErrorResult() is { } invalid || patient is null || encounter is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (request.PatientId != patient.Value.Value || request.EncounterId != encounter.Value.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.NutritionRequestDraftDiscarded, PatientId.From(request.PatientId), RequestTarget(request.Id));
        }

        // 受付の行をロックする（記録の確定の「下書きを数える」と1件ずつ）。
        _ = await progress.LockAsync(encounter.Value, ct) ?? throw new InvalidOperationException("栄養指導の依頼の受付が見えません。");
        var draft = await store.LockDraftAsync(request.Id, ct) ?? throw new InvalidOperationException("栄養指導の依頼に下書きがありません。");
        if (draft.Author != store.CurrentStaff.Value)
        {
            return await NotAuthorAsync(unitOfWork, denials, recorder, AuditAction.NutritionRequestDraftDiscarded, request, "not-draft-author", "この下書きは別の利用者のものなので、保存・確定・破棄できません");
        }

        if (draft.FinalizedVersionId is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("draft-already-finalized", "この栄養指導の依頼は既に確定されています");
        }

        if (draft.DiscardedAt is not null)
        {
            // 二度目は同じ結果（何も書かない）。
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(new { nutritionRequestId = request.Id, discardedAt = draft.DiscardedAt });
        }

        if (draft.Revision != expectedRevision)
        {
            await unitOfWork.RollbackAsync(ct);
            return DraftRevisionConflict(draft);
        }

        await store.MarkDiscardedAsync(draft, ct);
        var now = await store.NowAsync(ct);
        recorder.Record(new AuditEvent(AuditAction.NutritionRequestDraftDiscarded, AuditOutcome.Succeeded) { Patient = PatientId.From(request.PatientId), Target = RequestTarget(request.Id) });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { nutritionRequestId = request.Id, discardedAt = now });
    }

    // ---- 取消（6.7節。検査の指示の 6.4 の1〜5・7・8 と同じ手順） ----

    private static Task<IResult> CancelAsync(
        NutritionRequestId nutritionRequestId, JsonElement body, NutritionRequestStore store, IEncounterProgress progress, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IAuthorizationDenialLog denials, INutritionRecordFacts recordFacts, IStaffDirectory staffDirectory, CancellationToken ct) =>
        CancelCoreAsync(nutritionRequestId, body, store, progress, unitOfWork, recorder, denials, recordFacts, staffDirectory, retried: false, ct);

    private static async Task<IResult> CancelCoreAsync(
        NutritionRequestId nutritionRequestId, JsonElement body, NutritionRequestStore store, IEncounterProgress progress, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IAuthorizationDenialLog denials, INutritionRecordFacts recordFacts, IStaffDirectory staffDirectory, bool retried, CancellationToken ct)
    {
        // 1. 依頼を読む（見えなければ 404）。照合（患者と受付の両方）。受付の行をロックし、以下の確かめはすべてロックの下で読み直して行う。
        var request = await store.RequestAsync(nutritionRequestId.Value, ct);
        if (request is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "encounterId", "expectedVersionId", "cause", "reason");
        var requestId = ReadGuid(input, "requestId", "要求の識別子が正しくありません");
        var patient = ReadPatientId(input);
        var encounter = ReadEncounterId(input);
        var expectedVersionId = ReadGuid(input, "expectedVersionId", "取り消す版の指定が正しくありません");
        var cause = input.String("cause", "取消の原因の指定が正しくありません");
        if (cause is not ("mixup" or "other"))
        {
            input.Errors["cause"] = ["取消の原因の指定が正しくありません"];
        }

        var reason = input.String("reason", "取消の理由を入れてください") ?? "";
        if (!HasVisibleText(reason) || !IsAcceptableText(reason, MaxReasonLength))
        {
            input.Errors["reason"] = ["取消の理由を500文字以内で入れてください"];
        }

        if (input.ErrorResult() is { } invalid || patient is null || encounter is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (request.PatientId != patient.Value.Value || request.EncounterId != encounter.Value.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.NutritionRequestCancelled, PatientId.From(request.PatientId), RequestTarget(request.Id));
        }

        var locked = await progress.LockAsync(EncounterId.From(request.EncounterId), ct) ?? throw new InvalidOperationException("栄養指導の依頼の受付が見えません。");

        // 2. 冪等キー：同じ職員・同じ requestId の取消の行があれば、その行の依頼・患者・取り消した版を今回と比べる。3つとも同じなら 200 で同じ結果、
        //    1つでも違えば 409 request-id-reused（何も書かない。前の取消の依頼・患者・日時は応答に入れない）。3以降より先に行う。
        var staff = store.CurrentStaff;
        if (await store.CancellationByRequestAsync(staff.Value, requestId, ct) is { } previous)
        {
            await unitOfWork.RollbackAsync(ct);
            return previous.NutritionRequestId == request.Id && previous.PatientId == patient.Value.Value && previous.CancelledVersionId == expectedVersionId
                ? Results.Ok(new { nutritionRequestId = request.Id, cancelledAt = previous.CancelledAt })
                : RequestIdReused();
        }

        // 3. 取消の受付は 409。作成者でなければ 403（書き手だけ。ADR-0041）。
        if (locked.Status == EncounterStatus.Cancelled)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("encounter-cancelled", "取り消された受付です");
        }

        if (request.Author != staff.Value)
        {
            return await NotAuthorAsync(unitOfWork, denials, recorder, AuditAction.NutritionRequestCancelled, request, "not-order-author", "この栄養指導の依頼は別の医師のものなので、取り消せません");
        }

        // 4. 既に取消の行がある（別の操作による取消）。
        if (await store.CancellationAsync(request.Id, ct) is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("already-cancelled", "この栄養指導の依頼は既に取り消されています");
        }

        // 5. 確定していなければ 409（下書きは破棄する）。今の確定版が expectedVersionId でなければ 409。
        var version = await store.LatestVersionAsync(request.Id, ct);
        if (version is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("nutrition-request-not-finalized", "確定していない栄養指導の依頼は取り消せません。下書きを破棄してください");
        }

        if (version.Id != expectedVersionId)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("nutrition-request-version-conflict", "栄養指導の依頼の版が変わっています。開き直してください");
        }

        // 5の2. 生きている栄養指導の記録が結び付いていれば 409（nutrition-records.md 6.5、ADR-0053 の決定3）。依頼の受付の行のロックの下で読むので、
        //      記録の作成（同じ受付の行をロックする）と1件ずつになる。本文は件数と、記録ごとの書き手・状態だけ（中身を返さない）。
        if (await HasRecordsConflictAsync(request, recordFacts, staffDirectory, ct) is { } hasRecords)
        {
            await unitOfWork.RollbackAsync(ct);
            return hasRecords;
        }

        // 6. 取消の行を足す。受け付けた後でも取り消せる（一覧に「取消」の印で出る。6.8 の2）。受付の状態は変えない。
        try
        {
            await store.InsertCancellationAsync(request, version, cause!, reason, requestId, ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex) && !retried)
        {
            // 7. ロックを通らない書き込みの道ができたときの守り。戻して1から一度だけやり直す（2で同じ結果か request-id-reused、4で already-cancelled になる）。
            await unitOfWork.RollbackAsync(ct);
            return await CancelCoreAsync(nutritionRequestId, body, store, progress, unitOfWork, recorder, denials, recordFacts, staffDirectory, retried: true, ct);
        }

        var cancelled = await store.CancellationAsync(request.Id, ct) ?? throw new InvalidOperationException("取消の行が見えません。");
        recorder.Record(new AuditEvent(AuditAction.NutritionRequestCancelled, AuditOutcome.Succeeded) { Patient = PatientId.From(request.PatientId), Target = VersionTarget(version.Id) });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { nutritionRequestId = request.Id, cancelledAt = cancelled.CancelledAt });
    }

    // ---- 受付の依頼の一覧（7.5節。診察画面） ----

    private static async Task<IResult> ListAsync(
        EncounterId encounterId, string? accessReason, NutritionRequestStore store, IEncounterDirectory encounters, IStaffDirectory staffDirectory,
        IPatientAccessAudit access, INutritionRecordFacts recordFacts, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var summary = await encounters.GetAsync(encounterId, ct);
        if (summary is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var now = await store.NowAsync(ct);
        var today = TokyoDate(now);
        var hasVisitToday = summary.ServiceDate == today && summary.Status != EncounterStatus.Cancelled;
        if (await OpenPatientAsync(summary.PatientId, hasVisitToday, accessReason, null, access, unitOfWork, ct) is { } refused)
        {
            return refused;
        }

        var staff = store.CurrentStaff.Value;
        var requests = await store.RequestsOfEncounterAsync(encounterId.Value, ct);
        var ids = requests.Select(r => r.Id).ToList();
        var current = await store.CurrentVersionsOfRequestsAsync(ids, ct);
        var drafts = await store.OpenDraftsAsync(ids, ct);
        var cancellations = await store.CancellationsAsync(ids, ct);
        var cancelledVersions = new List<NutritionVersionRow>();
        foreach (var c in cancellations)
        {
            cancelledVersions.Add(await store.VersionAsync(c.CancelledVersionId, ct) ?? throw new InvalidOperationException("取り消した版が見えません。"));
        }

        var acceptances = (await store.AcceptancesAsync(ids, ct)).ToDictionary(a => a.NutritionRequestId);
        // 結び付いた栄養指導の記録（nutrition-records.md 7.5）。1回で読む。readStateForViewer は今の職員が依頼した医師の記録だけ。
        // 取消した依頼の分も同じ1回で読む（読んだ記録の取消に、依頼も取消した後でも気づけるように。7.5 の A7、HZ-517）。
        var recordSummaries = await RecordSummariesAsync(recordFacts,
            current.Select(v => v.NutritionRequestId).Concat(cancellations.Select(c => c.NutritionRequestId)), OwnRecordsViewer(store.CurrentStaff), ct);
        var draftDates = await DraftServiceDatesAsync(encounters, recordSummaries.Values, ct);
        var names = await StaffRefsAsync(staffDirectory,
            current.Select(v => v.Author).Concat(cancelledVersions.Select(v => v.Author)).Concat(drafts.Select(d => d.Author))
                .Concat(cancellations.Select(c => c.CancelledBy)).Concat(acceptances.Values.Select(a => a.AcceptedBy))
                .Concat(RecordAuthors(recordSummaries.Values)), ct);

        var finalized = current.Select(v => new
        {
            nutritionRequestId = v.NutritionRequestId,
            versionId = v.Id,
            versionNumber = v.VersionNumber,
            requestedBy = names(v.Author),
            finalizedAt = v.FinalizedAt,
            purpose = v.Text.Purpose,
            requestedGuidance = v.Text.RequestedGuidance,
            cautions = v.Text.Cautions,
            acceptance = AcceptanceJson(acceptances.GetValueOrDefault(v.NutritionRequestId), names),
            // 依頼した医師が今の職員か（画面が［取消にする］を出すかの補助。許可は取消の 403 not-order-author）。
            authoredByMe = v.Author == staff,
            records = RecordsJson(recordSummaries[v.NutritionRequestId], draftDates, names, withVoided: true),
        }).ToList();
        var cancelled = cancellations.Select(c =>
        {
            var v = cancelledVersions.Single(x => x.Id == c.CancelledVersionId);
            return new
            {
                nutritionRequestId = c.NutritionRequestId,
                versionId = v.Id,
                requestedBy = names(v.Author),
                finalizedAt = v.FinalizedAt,
                purpose = v.Text.Purpose,
                requestedGuidance = v.Text.RequestedGuidance,
                cautions = v.Text.Cautions,
                acceptance = AcceptanceJson(acceptances.GetValueOrDefault(c.NutritionRequestId), names),
                cause = c.Cause,
                reason = c.Reason,
                cancelledBy = names(c.CancelledBy),
                cancelledAt = c.CancelledAt,
                records = RecordsJson(recordSummaries[c.NutritionRequestId], draftDates, names, withVoided: true),
            };
        }).ToList();
        var mine = drafts.Where(d => d.Author == staff).Select(d => new
        {
            nutritionRequestId = d.NutritionRequestId,
            versionNumber = d.VersionNumber,
            revision = d.Revision,
            lastDraftedAt = d.LastDraftedAt,
            purpose = d.Text.Purpose,
            requestedGuidance = d.Text.RequestedGuidance,
            cautions = d.Text.Cautions,
        }).ToList();
        // 他人の下書きは「下書きあり（書き手）」だけ。中身・revision・時刻を返さない（処方・検査の指示と同じ）。
        var others = drafts.Where(d => d.Author != staff).Select(d => new { nutritionRequestId = d.NutritionRequestId, author = names(d.Author) }).ToList();

        var (earlierOpen, earlierOpenTruncated) = await EarlierOpenAsync(summary, store, encounters, staffDirectory, recordFacts, ct);
        await unitOfWork.CommitAsync(ct); // 閲覧の記録を書いてから患者の情報を返す（ADR-0012）
        return Results.Ok(new
        {
            encounterId = summary.EncounterId.Value,
            patientId = summary.PatientId.Value,
            serverNow = now, // この読みの DB の時刻（画面の時点。端末の時計を使わない）
            finalized,
            cancelled,
            myDrafts = mine,
            otherDrafts = others,
            earlierOpen,
            earlierOpenTruncated,
        });
    }

    /// <summary>
    /// この患者の、ほかの受付で出した、記録がまだの依頼（7.5節の earlierOpen、#752）。前の受付で出した誤った依頼を、今の画面から取消すために要る（HZ-533）。
    /// 患者の条件は SQL に入れ（ほかの患者の依頼を読まない。HZ-010）、記録の済んだ依頼を除いた後に上限を数える（先に切ると、残っている依頼が黙って消える）。
    /// </summary>
    private static async Task<(IReadOnlyList<object> Rows, bool Truncated)> EarlierOpenAsync(
        EncounterSummary encounter, NutritionRequestStore store, IEncounterDirectory encounters, IStaffDirectory staffDirectory, INutritionRecordFacts recordFacts,
        CancellationToken ct)
    {
        var candidates = await store.CurrentVersionsOfPatientOutsideEncounterAsync(encounter.PatientId.Value, encounter.EncounterId.Value, ct);
        if (candidates.Count == 0)
        {
            return ([], false);
        }

        var summaries = await RecordSummariesAsync(recordFacts, candidates.Select(v => v.NutritionRequestId), OwnRecordsViewer(store.CurrentStaff), ct);
        var open = candidates.Where(v => !summaries[v.NutritionRequestId].HasLiveFinalizedRecord).ToList();
        var shown = open.Take(EarlierOpenLimit).ToList();
        var ids = shown.Select(v => v.NutritionRequestId).ToList();
        var requests = (await store.RequestsAsync(ids, ct)).ToDictionary(r => r.Id);
        var acceptances = (await store.AcceptancesAsync(ids, ct)).ToDictionary(a => a.NutritionRequestId);
        var serviceDates = new Dictionary<Guid, DateOnly>();
        foreach (var id in requests.Values.Select(r => r.EncounterId).Distinct())
        {
            var origin = await encounters.GetAsync(EncounterId.From(id), ct) ?? throw new InvalidOperationException("栄養指導の依頼の受付が見えません。");
            serviceDates[id] = origin.ServiceDate;
        }

        var names = await StaffRefsAsync(staffDirectory, shown.Select(v => v.Author).Concat(acceptances.Values.Select(a => a.AcceptedBy))
            .Concat(RecordAuthors(shown.Select(v => summaries[v.NutritionRequestId]))), ct);
        var draftDates = await DraftServiceDatesAsync(encounters, shown.Select(v => summaries[v.NutritionRequestId]), ct);
        var staff = store.CurrentStaff.Value;
        var rows = shown.Select(object (v) =>
        {
            var request = requests[v.NutritionRequestId];
            if (request.PatientId != encounter.PatientId.Value)
            {
                throw new InvalidOperationException("ほかの受付の依頼に、別の患者の依頼が混ざりました（起きないはずの読み）。");
            }

            return new
            {
                nutritionRequestId = v.NutritionRequestId,
                versionId = v.Id,
                encounterId = request.EncounterId, // 依頼を出した受付。取消にはこの値を送る（開いている受付ではない）
                serviceDate = Iso(serviceDates[request.EncounterId]),
                requestedBy = names(v.Author),
                finalizedAt = v.FinalizedAt,
                purpose = v.Text.Purpose,
                requestedGuidance = v.Text.RequestedGuidance,
                cautions = v.Text.Cautions,
                acceptance = AcceptanceJson(acceptances.GetValueOrDefault(v.NutritionRequestId), names),
                authoredByMe = v.Author == staff,
                records = RecordsJson(summaries[v.NutritionRequestId], draftDates, names, withVoided: true),
            };
        }).ToList();
        return (rows, open.Count > EarlierOpenLimit);
    }

    // ---- 管理栄養士の一覧（6.8節・7.6節） ----

    private static async Task<IResult> WorklistAsync(
        string? date, NutritionRequestStore store, IAppointmentSchedule appointments, IEncounterDirectory encounters, IPatientDirectory patients,
        IStaffDirectory staffDirectory, IPatientAccessAudit access, INutritionRecordFacts recordFacts, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        CancellationToken ct)
    {
        DateOnly? asked = null;
        if (date is not null)
        {
            if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["date"] = ["日付が正しくありません"] });
            }

            asked = parsed;
        }

        await unitOfWork.BeginAsync(ct);
        // 「今日」は DB の時刻を Asia/Tokyo で表した日付（IPatientVisitInfo.HasVisitTodayAsync と同じ定め）。?date= によらない（6.8 の3）。
        var now = await store.NowAsync(ct);
        var today = TokyoDate(now);
        var day = asked ?? today;

        // 1. その日の栄養指導の予約。
        var booked = await appointments.ListNutritionGuidanceOnDateAsync(day, ct);

        // 2. 依頼（nutrition-records.md 6.8 の (a)〜(e)。重ねて当たっても1行）。候補を DB で絞り、(b) の「生きている確定した記録がない」と (e) は
        //    記録のモジュールの読みを1回ずつ呼んで決める（依頼ごとに往復しない）。
        var candidates = await store.WorklistCandidateIdsAsync(day, ct);
        var finalizedOnDay = (await recordFacts.ListRequestsFinalizedOnAsync(day, ct)).Select(r => r.Value).ToList();
        var allIds = candidates.Concat(finalizedOnDay).Distinct().ToList();
        var cancellations = (await store.CancellationsAsync(allIds, ct)).ToDictionary(c => c.NutritionRequestId);
        var acceptances = (await store.AcceptancesAsync(allIds, ct)).ToDictionary(a => a.NutritionRequestId);
        var cancellationAcks = (await store.CancellationAcksAsync(allIds, ct)).ToDictionary(a => a.NutritionRequestId);
        var recordSummaries = await RecordSummariesAsync(recordFacts, allIds, NutritionSummaryViewer.None, ct);
        var finalizedOnDaySet = finalizedOnDay.ToHashSet();
        bool Shown(Guid id)
        {
            var accepted = acceptances.TryGetValue(id, out var acceptance);
            var cancelled = cancellations.ContainsKey(id);
            return (!accepted && !cancelled) // (a)
                || (accepted && !cancelled && !recordSummaries[id].HasLiveFinalizedRecord) // (b)
                || (accepted && TokyoDate(acceptance!.AcceptedAt) == day) // (c)
                || (accepted && cancelled && !cancellationAcks.ContainsKey(id)) // (d)
                || finalizedOnDaySet.Contains(id); // (e)
        }

        var requestIds = allIds.Where(Shown).ToList();
        var requests = await store.RequestsAsync(requestIds, ct);
        var versions = (await store.LatestVersionsAsync(requestIds, ct)).ToDictionary(v => v.NutritionRequestId);
        var ordered = requests.Where(r => versions.ContainsKey(r.Id)).OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToList();

        // 3. 1・2の患者の、その日の受付（取消を除く）と、2の患者の今日の受付。中身を出すか・閲覧の記録は今日の受付で決める（予約は数えない）。
        var requestPatients = ordered.Select(r => PatientId.From(r.PatientId)).Distinct().ToList();
        var allPatients = booked.Select(a => a.PatientId).Concat(requestPatients).Distinct().ToList();
        var onDay = await encounters.ListOfPatientsOnDateAsync(allPatients, day, ct);
        var onToday = day == today ? onDay : await encounters.ListOfPatientsOnDateAsync(requestPatients, today, ct);
        var withVisitToday = onToday.Select(e => e.PatientId).ToHashSet();

        // 4. 行の見分けの項目（患者番号・氏名・カナ・生年月日・その日の時点の年齢・性別・同じ読みの印・同一人物の疑いの印。UI-3-10、HZ-001）。
        //    予約・依頼の行に氏名を写していないので、患者IDを鍵に組み合わせる。年齢は患者の常時表示と同じ関数で数える（2月29日生まれで食い違わせない）。
        var banners = await patients.GetBannersAsync(allPatients, ct);
        object PatientJson(PatientId patient)
        {
            var banner = banners.TryGetValue(patient, out var b) ? b : throw new InvalidOperationException("一覧の患者の識別情報を読めませんでした。");
            return new
            {
                patientId = patient.Value,
                patientNumber = banner.PatientNumber.ToString(),
                name = banner.Name,
                nameKana = banner.NameKana,
                birthDate = Iso(banner.BirthDate),
                age = Math.Max(PatientAge.On(banner.BirthDate, day), 0), // ?date= に生まれる前の日を指せるので、負にしない
                sex = SexCode(banner.Sex),
                hasSameKana = banner.HasSameKana,
                hasActiveIdentityLink = banner.ActiveIdentityLinks.Count > 0,
            };
        }

        object? EncounterJson(PatientId patient, Guid? preferred)
        {
            var mine = onDay.Where(e => e.PatientId == patient).ToList();
            var chosen = mine.FirstOrDefault(e => e.EncounterId.Value == preferred) ?? mine.FirstOrDefault();
            return chosen is null ? null : new { encounterId = chosen.EncounterId.Value, status = EncounterStatusCodeNames.Of(chosen.Status) };
        }

        var names = await StaffRefsAsync(staffDirectory, versions.Values.Select(v => v.Author).Concat(acceptances.Values.Select(a => a.AcceptedBy))
            .Concat(cancellationAcks.Values.Select(a => a.AckedBy)).Concat(cancellations.Values.Select(c => c.CancelledBy)), ct);

        // 5. 予約と依頼は別の行のまま返す（同じ患者の予約と依頼を1行にまとめない。まとめの誤りで依頼が隠れないため）。
        var appointmentRows = booked.Select(a => new
        {
            appointmentId = a.AppointmentId.Value,
            patient = PatientJson(a.PatientId),
            startsAt = a.StartTime.ToString("HH:mm", CultureInfo.InvariantCulture),
            appointmentStatus = AppointmentStatusCodeNames.Of(a.Status),
            encounter = EncounterJson(a.PatientId, a.EncounterId?.Value),
        }).ToList();

        // 6. 依頼の中身は、今日の受付がある患者の行にだけ入れる。ほかは中身を null にし contentWithheld を付ける（中身は依頼を開く読みで見る）。
        //    取消した依頼の中身も入れない（取り違えで取消した依頼の中身は、別の患者のための文でありうる。画面で隠すだけにしない）。contentWithheld は「今日の受付がない」の
        //    印のままで、取消した行は cancelled で見分ける。
        var requestRows = ordered.Select(r =>
        {
            var patient = PatientId.From(r.PatientId);
            var version = versions[r.Id];
            var withheld = !withVisitToday.Contains(patient);
            var cancellation = cancellations.GetValueOrDefault(r.Id);
            var text = withheld || cancellation is not null ? null : version.Text;
            return new
            {
                nutritionRequestId = r.Id,
                versionId = version.Id,
                patient = PatientJson(patient),
                requestedBy = names(version.Author),
                finalizedAt = version.FinalizedAt,
                contentWithheld = withheld,
                purpose = text?.Purpose,
                requestedGuidance = text?.RequestedGuidance,
                cautions = text?.Cautions,
                acceptance = AcceptanceJson(acceptances.GetValueOrDefault(r.Id), names),
                cancelled = cancellation is not null,
                cancellation = CancellationJson(cancellation, names),
                cancellationAcknowledgement = CancellationAckJson(cancellationAcks.GetValueOrDefault(r.Id), names),
                record = WorklistRecordJson(recordSummaries[r.Id]),
                encounter = EncounterJson(patient, r.EncounterId),
            };
        }).ToList();

        // 今日の受付がある患者の依頼の行の患者ごとに1回、閲覧の記録を積む（patient.viewed。対象は nutrition_worklist、ID は患者ID）。取消した行だけの患者にも積む
        // （中身は返さないが、取消した依頼があることは返すので、前からの記録を減らさない）。今日の受付がない患者の行・予約だけの行には積まない（6.8 の6）。
        // 加えて、一覧を読んだことを患者IDのない記録で1件残す（#960。今日の受付のある患者がいない一覧や ?date= を変えた読みも、誰がいつ読んだかをたどれる）。
        // 記録をコミットできなければ一覧を返さない。
        recorder.Record(new AuditEvent(AuditAction.NutritionRequestWorklistViewed, AuditOutcome.Succeeded));
        foreach (var patient in requestPatients.Where(withVisitToday.Contains))
        {
            var decision = await access.OpenAsync(patient, hasAppointmentToday: true, accessReason: null,
                new AuditTarget(AuditTargetType.NutritionWorklist, AuditTargetId.From(patient.Value)), ct);
            if (decision != PatientOpenDecision.Allowed)
            {
                throw new InvalidOperationException("今日の受付がある患者の閲覧が許されませんでした（起きないはずの判定）。");
            }
        }

        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { date = Iso(day), serverNow = now, appointments = appointmentRows, requests = requestRows });
    }

    // ---- 依頼を開く（7.6節） ----

    private static async Task<IResult> OpenAsync(
        NutritionRequestId nutritionRequestId, string? accessReason, NutritionRequestStore store, IPatientVisitInfo visits, IStaffDirectory staffDirectory,
        IPatientAccessAudit access, INutritionRecordFacts recordFacts, IEncounterDirectory encounters, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var request = await store.RequestAsync(nutritionRequestId.Value, ct);
        var version = request is null ? null : await store.LatestVersionAsync(request.Id, ct);
        if (request is null || version is null)
        {
            // 下書きだけの依頼は開けない（確定した版がない）。存在しない依頼と同じ応答にする。
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var patient = PatientId.From(request.PatientId);
        var hasVisitToday = await visits.HasVisitTodayAsync(patient, ct);
        if (await OpenPatientAsync(patient, hasVisitToday, accessReason, RequestTarget(request.Id), access, unitOfWork, ct) is { } refused)
        {
            return refused;
        }

        var cancellation = await store.CancellationAsync(request.Id, ct);
        var acceptance = await store.AcceptanceAsync(request.Id, ct);
        var cancellationAck = await store.CancellationAckAsync(request.Id, ct);
        // 結び付いた栄養指導の記録（nutrition-records.md 7.6。7.5 と同じ形で、readStateForViewer は null）。
        var recordSummary = (await RecordSummariesAsync(recordFacts, [request.Id], OwnDraftsViewer(store.CurrentStaff), ct))[request.Id];
        var draftDates = await DraftServiceDatesAsync(encounters, [recordSummary], ct);
        var names = await StaffRefsAsync(staffDirectory, new[] { version.Author }.Concat(acceptance is null ? [] : [acceptance.AcceptedBy])
            .Concat(cancellationAck is null ? [] : [cancellationAck.AckedBy]).Concat(cancellation is null ? [] : [cancellation.CancelledBy])
            .Concat(RecordAuthors([recordSummary])), ct);
        var now = await store.NowAsync(ct);
        await unitOfWork.CommitAsync(ct); // 閲覧の記録を書いてから患者の情報を返す（ADR-0012）

        // 先頭に patientId・encounterId（画面が開いている患者と照らす。共通の【患者の照合】）。
        return Results.Ok(new
        {
            patientId = request.PatientId,
            encounterId = request.EncounterId,
            serverNow = now,
            nutritionRequestId = request.Id,
            versionId = version.Id,
            requestedBy = names(version.Author),
            finalizedAt = version.FinalizedAt,
            purpose = version.Text.Purpose,
            requestedGuidance = version.Text.RequestedGuidance,
            cautions = version.Text.Cautions,
            acceptance = AcceptanceJson(acceptance, names),
            cancelled = cancellation is not null,
            cancellation = CancellationJson(cancellation, names),
            cancellationAcknowledgement = CancellationAckJson(cancellationAck, names),
            records = RecordsJson(recordSummary, draftDates, names, withVoided: false),
        });
    }

    // ---- 受け付け（6.9節） ----

    private static Task<IResult> AcceptAsync(
        NutritionRequestId nutritionRequestId, JsonElement body, NutritionRequestStore store, IEncounterProgress progress, IStaffDirectory staffDirectory,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct) =>
        AcceptCoreAsync(nutritionRequestId, body, store, progress, staffDirectory, unitOfWork, recorder, denials, retried: false, ct);

    private static async Task<IResult> AcceptCoreAsync(
        NutritionRequestId nutritionRequestId, JsonElement body, NutritionRequestStore store, IEncounterProgress progress, IStaffDirectory staffDirectory,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, bool retried, CancellationToken ct)
    {
        // 1. 依頼を読む（見えなければ 404）。本文の patientId を依頼の患者と照らす（受付をまたぐ一覧から開くので encounterId は求めない）。
        var request = await store.RequestAsync(nutritionRequestId.Value, ct);
        if (request is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "expectedVersionId");
        var requestId = ReadGuid(input, "requestId", "要求の識別子が正しくありません");
        var patient = ReadPatientId(input);
        var expectedVersionId = ReadGuid(input, "expectedVersionId", "受け付ける版の指定が正しくありません");
        if (input.ErrorResult() is { } invalid || patient is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (request.PatientId != patient.Value.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.NutritionRequestAccepted, PatientId.From(request.PatientId), RequestTarget(request.Id));
        }

        // 2. 依頼の受付の行をロックする（取消と受け付けを同じ行で順に並べる）。以下の確かめはすべてロックの下で読み直して行う。
        _ = await progress.LockAsync(EncounterId.From(request.EncounterId), ct) ?? throw new InvalidOperationException("栄養指導の依頼の受付が見えません。");

        // 3. 冪等キー：同じ職員・同じ requestId の受け付けの行の依頼・患者・版を今回と比べる。3つとも同じなら 200 で同じ結果、違えば 409（前の受け付けは返さない）。
        var staff = store.CurrentStaff;
        if (await store.AcceptanceByRequestAsync(staff.Value, requestId, ct) is { } previous)
        {
            await unitOfWork.RollbackAsync(ct);
            return previous.NutritionRequestId == request.Id && previous.PatientId == patient.Value.Value && previous.AcceptedVersionId == expectedVersionId
                ? Results.Ok(new { nutritionRequestId = request.Id, versionId = previous.AcceptedVersionId, acceptedAt = previous.AcceptedAt })
                : RequestIdReused();
        }

        // 4. 取消した依頼・今の確定版でない版は受け付けない。
        var version = await store.LatestVersionAsync(request.Id, ct);
        if (await store.CancellationAsync(request.Id, ct) is not null || version is null || version.Id != expectedVersionId)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("nutrition-request-not-current", "この栄養指導の依頼は取り消されたか、内容が変わっています。一覧を読み直してください");
        }

        // 5. 既に受け付けていれば 409（受け付けた職員と日時を返す）。
        if (await store.AcceptanceAsync(request.Id, ct) is { } accepted)
        {
            var names = await StaffRefsAsync(staffDirectory, [accepted.AcceptedBy], ct);
            await unitOfWork.RollbackAsync(ct);
            return Conflict("nutrition-request-already-accepted", "この栄養指導の依頼は既に受け付けられています", new()
            {
                ["acceptedBy"] = names(accepted.AcceptedBy),
                ["acceptedAt"] = accepted.AcceptedAt,
            });
        }

        // 6. 受け付けの行を足す。
        try
        {
            await store.InsertAcceptanceAsync(request, version, requestId, ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex) && !retried)
        {
            // 7. ロックを通らない書き込みの道ができたときの守り。戻して一度だけやり直す（3で同じ結果の 200、5で 409 になる）。
            await unitOfWork.RollbackAsync(ct);
            return await AcceptCoreAsync(nutritionRequestId, body, store, progress, staffDirectory, unitOfWork, recorder, denials, retried: true, ct);
        }

        var saved = await store.AcceptanceAsync(request.Id, ct) ?? throw new InvalidOperationException("受け付けの行が見えません。");
        recorder.Record(new AuditEvent(AuditAction.NutritionRequestAccepted, AuditOutcome.Succeeded) { Patient = PatientId.From(request.PatientId), Target = VersionTarget(version.Id) });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { nutritionRequestId = request.Id, versionId = version.Id, acceptedAt = saved.AcceptedAt });
    }
}
