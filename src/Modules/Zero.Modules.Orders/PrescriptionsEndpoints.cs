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

namespace Zero.Modules.Orders;

/// <summary>
/// 処方の API（docs/specs/prescriptions.md 6・7節）。判定の順は、認証 → 操作の権限（403。医師だけ）→ 対象の取得（404。別の医療機関の ID は存在しない ID と
/// 1バイトも違わない応答）→ 入力の検査（400）→ 照合（409 prescription-context-mismatch）→ 業務の判断（409・作成者でない 403）。
/// 書き込みの本文は操作の対象の患者 patientId（保存・確定・破棄は受付 encounterId も）を持ち、開いている受付（URL・処方の行）と照らす（6.1節。記録と同じ形）。
/// 書き込みの応答・409 は処方の中身を返さない（保存の 200 だけは、その要求の本文とマスタから作る review・availability を返す。7節）。
/// 量の上限・相互作用・禁忌・重複の判定は持たない（4.6節）。
/// </summary>
internal static partial class PrescriptionsEndpoints
{
    private static readonly TimeSpan DenialRecordTimeout = TimeSpan.FromSeconds(10);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/order-masters/drugs", SearchDrugsAsync).RequireOperation(Operation.OrderConfirmView);
        api.MapGet("/order-masters/usages", ListUsagesAsync).RequireOperation(Operation.OrderConfirmView);
        api.MapPost("/encounters/{encounterId}/prescriptions", CreateAsync).RequireOperation(Operation.OrderConfirm);
        api.MapGet("/encounters/{encounterId}/prescriptions", ListAsync).RequireOperation(Operation.OrderConfirmView);
        api.MapGet("/encounters/{encounterId}/prescription-sources", SourcesAsync).RequireOperation(Operation.OrderConfirmView);
        api.MapPut("/prescriptions/{prescriptionId}/draft", SaveAsync).RequireOperation(Operation.OrderConfirm);
        api.MapPost("/prescriptions/{prescriptionId}/finalize", FinalizeAsync).RequireOperation(Operation.OrderConfirm);
        api.MapPost("/prescriptions/{prescriptionId}/discard", DiscardAsync).RequireOperation(Operation.OrderConfirm);
        // 訂正・取消（#540、15.7）
        api.MapPost("/prescriptions/{prescriptionId}/corrections", StartCorrectionAsync).RequireOperation(Operation.OrderConfirm);
        api.MapPost("/prescriptions/{prescriptionId}/cancel", CancelAsync).RequireOperation(Operation.OrderConfirm);
        api.MapGet("/prescriptions/{prescriptionId}/versions", VersionListAsync).RequireOperation(Operation.OrderConfirmView);
        api.MapGet("/prescriptions/open-corrections", OpenCorrectionsAsync).RequireOperation(Operation.OrderConfirmView);
        MapSlips(api); // 処方箋の発行・交付・始末と一覧（#541、prescription-slips.md 7・8節）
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

    private static IResult LineErrors(List<LineError> errors) =>
        Problem(StatusCodes.Status400BadRequest, "invalid-prescription-lines", "処方の行の内容が正しくありません", new()
        {
            ["errors"] = errors.Select(e => new { lineNo = e.LineNo, field = e.Field, code = e.Code, allowedDecimals = e.AllowedDecimals }).ToList(),
        });

    private static IResult DraftRevisionConflict(DraftRow draft) =>
        Conflict("draft-revision-conflict", "この下書きは別の画面で保存されています", new() { ["currentRevision"] = draft.Revision, ["lastDraftedAt"] = draft.LastDraftedAt });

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

    private static Guid ReadRequestId(RequestBody input)
    {
        if (Guid.TryParse(input.String("requestId", "要求の識別子が正しくありません"), out var requestId) && requestId != Guid.Empty)
        {
            return requestId;
        }

        input.Errors["requestId"] = ["要求の識別子が正しくありません"];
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
    /// 保存・確定の本文が指す下書きの版と試み（15.6.2。HZ-136）。revision は下書きごとに1から数え直すので、番号がないと、別のタブで入れ替わった
    /// 下書きに、見ていない医師の保存・確定が届く。画面は必ず両方を送る。送らない本文は最新の下書きを指す（#1071 より前の形）。片方だけは 400。
    /// </summary>
    private static (int Version, int Attempt)? ReadDraftNumbers(RequestBody input) =>
        input.Element("versionNumber") is null && input.Element("attemptNumber") is null
            ? null
            : (ReadPositive(input, "versionNumber", "版の番号の指定が正しくありません"), ReadPositive(input, "attemptNumber", "試みの番号の指定が正しくありません"));

    /// <summary>本文が指した下書きを FOR UPDATE で読む。番号に合う下書きがなければ null（確定済み・破棄済みの下書きは返し、呼ぶ側がその理由で断る）。</summary>
    private static async Task<DraftRow?> LockNamedDraftAsync(PrescriptionStore store, Guid prescription, (int Version, int Attempt)? named, CancellationToken ct) =>
        named is { } n
            ? await store.LockDraftAsync(prescription, n.Version, n.Attempt, ct)
            : await store.LockLatestDraftAsync(prescription, ct) ?? throw new InvalidOperationException("処方に下書きがありません。");

    private static IResult DraftNotFound() => Conflict("draft-not-found", "指した処方の下書きがありません。画面を開き直してください");

    private static string ReadDispensing(RequestBody input)
    {
        var text = input.String("dispensing", "院外・院内の指定が正しくありません") ?? "outside";
        if (text is not ("outside" or "inside"))
        {
            input.Errors["dispensing"] = ["院外・院内の指定が正しくありません"];
        }

        return text;
    }

    /// <summary>
    /// 取り違えの未遂（本文の患者・受付が開いている受付と違う、別の患者の処方を写そうとした）と、作成者でない職員の書き込みを、
    /// 開いていたトランザクションを取り消した後の新しいトランザクションで、拒否の記録（access.authorization_denial）と監査（denied）に残す（8節）。
    /// 患者は処方・受付の行の値（本文の値ではない）。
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
        await RecordDenialAsync(unitOfWork, denials, recorder, "order.prescription_context_mismatch", action, patient, target);
        return Conflict("prescription-context-mismatch", "開いている患者・受付と処方の患者・受付が違います。受付一覧から開き直してください");
    }

    private static async Task<IResult> NotDraftAuthorAsync(IUnitOfWork unitOfWork, IAuthorizationDenialLog denials, IAuditRecorder recorder, AuditAction action, PrescriptionRow rx)
    {
        await RecordDenialAsync(unitOfWork, denials, recorder, "order.not_draft_author", action, PatientId.From(rx.PatientId), RxTarget(rx.Id));
        return Problem(StatusCodes.Status403Forbidden, "not-draft-author", "この下書きは別の利用者のものなので、保存・確定・破棄できません");
    }

    private static AuditTarget RxTarget(Guid id) => new(AuditTargetType.Prescription, AuditTargetId.From(id));

    /// <summary>受付の状態の符号（変換は Reception の1か所。#531、preinterview.md 6.6）。</summary>
    private static string EncounterStatusCode(EncounterStatus status) => EncounterStatusCodeNames.Of(status);

    private static async Task<Func<Guid, object>> StaffRefsAsync(IStaffDirectory staff, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var names = await staff.GetDisplayNamesAsync(ids.Distinct().Select(StaffId.From).ToList(), ct);
        return id => new { staffId = id, displayName = names.TryGetValue(StaffId.From(id), out var name) ? name : null };
    }

    // ---- マスタ（7.1節） ----

    private static async Task<IResult> SearchDrugsAsync(string? q, int? limit, PrescriptionStore store, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var query = (q ?? "").Trim();
        if (query.Length > 50 || limit is < 1 or > 50)
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["q"] = ["検索の指定が正しくありません"] });
        }

        var current = await store.CurrentReleasesAsync(ct);
        if (current.Drug is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(new { items = Array.Empty<object>() });
        }

        var drugs = await store.SearchDrugsAsync(current.Drug.Id, query, limit ?? 20, ct);
        await unitOfWork.RollbackAsync(ct);
        return Results.Ok(new
        {
            items = drugs.Select(d => new
            {
                releaseId = d.ReleaseId,
                source = current.Drug.Source,
                version = current.Drug.Version,
                code = d.Code,
                name = d.Name,
                nameKana = d.NameKana,
                productUnit = d.ProductUnit,
                strength = d.StrengthAmount is decimal a ? new { amount = (a / 1.0000000000000000000000000000m).ToString(System.Globalization.CultureInfo.InvariantCulture), unit = d.StrengthUnit } : null,
                route = d.Route,
                units = d.Units.Select(u => new { code = u.UnitCode, label = u.Label, substance = u.Substance, decimals = (int)u.Decimals }).ToList(),
                // 投与総量（prescription-slips.md 3.4・5.2）：要るか（投与経路で決める）と、使える単位。画面は要る薬の行にだけ投与総量の欄を出す（17.11）
                totalRequired = d.TotalRequired,
                totalUnits = d.TotalUnits.Select(u => new { code = u.UnitCode, label = u.Label, decimals = (int)u.Decimals }).ToList(),
            }).ToList(),
        });
    }

    private static async Task<IResult> ListUsagesAsync(PrescriptionStore store, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var current = await store.CurrentReleasesAsync(ct);
        if (current.Usage is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(new { items = Array.Empty<object>() });
        }

        var usages = await store.AvailableUsagesAsync(current.Usage.Id, ct);
        await unitOfWork.RollbackAsync(ct);
        return Results.Ok(new
        {
            items = usages.Select(u => new
            {
                releaseId = u.ReleaseId,
                source = current.Usage.Source,
                version = current.Usage.Version,
                code = u.Code,
                name = u.Name,
                timings = u.Timings,
                timesPerDay = (int?)u.TimesPerDay,
                durationKind = u.DurationKind,
            }).ToList(),
        });
    }

    // ---- 作成と写す（6.2・6.4節） ----

    private static Task<IResult> CreateAsync(
        EncounterId encounterId, JsonElement body, HttpContext context, PrescriptionStore store, IEncounterProgress progress,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct) =>
        CreateCoreAsync(encounterId, body, context, store, progress, unitOfWork, recorder, denials, retried: false, ct);

    private static async Task<IResult> CreateCoreAsync(
        EncounterId encounterId, JsonElement body, HttpContext context, PrescriptionStore store, IEncounterProgress progress,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, bool retried, CancellationToken ct)
    {
        // 1. 受付をロックする（取消・記録の確定と1件ずつ。3.3節の不変条件）。見えなければ 404。
        await unitOfWork.BeginAsync(ct);
        var locked = await progress.LockAsync(encounterId, ct);
        if (locked is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "dispensing", "copyFromVersionId");
        var requestId = ReadRequestId(input);
        var patient = ReadPatientId(input);
        var dispensing = ReadDispensing(input);
        PrescriptionVersionId? copyFrom = null;
        if (input.Has("copyFromVersionId"))
        {
            if (PrescriptionVersionId.TryParse(input.String("copyFromVersionId", "写す元の指定が正しくありません"), out var source))
            {
                copyFrom = source;
            }
            else
            {
                input.Errors["copyFromVersionId"] = ["写す元の指定が正しくありません"];
            }
        }

        if (input.ErrorResult() is { } invalid || patient is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (locked.PatientId != patient.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.PrescriptionDraftCreated, locked.PatientId, null);
        }

        // 2. 同じ職員の同じ requestId：同じ受付・患者・写した元なら1回目の処方を 200 で返す。違えば 409。
        var staff = store.CurrentStaff;
        if (await store.PrescriptionByRequestAsync(staff.Value, requestId, ct) is { } existing)
        {
            var same = existing.EncounterId == encounterId.Value && existing.PatientId == patient.Value.Value && existing.CopiedFromVersionId == copyFrom?.Value;
            if (!same)
            {
                await unitOfWork.RollbackAsync(ct);
                return Conflict("request-id-reused", "この要求は既に別の内容で受け付けています");
            }

            var revision = (await store.LatestDraftAsync(existing.Id, ct))!.Revision;
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(new { prescriptionId = existing.Id, revision });
        }

        // 3. 取消の受付・記録の確定の後の受付には作らない（3.3節。下書きが「診察終了」のまま漏れる経路を作らない）。
        if (locked.Status == EncounterStatus.Cancelled)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("encounter-cancelled", "取り消された受付です");
        }

        if (locked.Status is EncounterStatus.ExaminationFinished or EncounterStatus.AwaitingBilling or EncounterStatus.Settled)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("encounter-examination-finished", "記録を確定した後の受付には、処方を作れません");
        }

        var prescriptionId = Guid.NewGuid();
        var contentId = Guid.NewGuid();
        var lines = new List<LineRow>();
        var complete = false;
        if (copyFrom is { } copy)
        {
            // 6.4節の1. 写す元の版。見えなければ 404。元の患者が受付の患者と違えば 409（中身を返さない）。
            var version = await store.VersionAsync(copy.Value, ct);
            if (version is null)
            {
                await unitOfWork.RollbackAsync(ct);
                return Problem(StatusCodes.Status404NotFound, "copy-source-not-found", "写す元の処方が見つかりません");
            }

            if (version.PatientId != patient.Value.Value)
            {
                await RecordDenialAsync(unitOfWork, denials, recorder, "order.copy_source_mismatch", AuditAction.PrescriptionDraftCreated, locked.PatientId, null);
                return Conflict("copy-source-mismatch", "写す元の処方は、開いている患者の処方ではありません");
            }

            // 6.4節の2. 元の処方の勧告ロックを取ってから、今の確定版かを確かめる（訂正・取消と1件ずつ）。
            await store.LockPrescriptionAdvisoryAsync(version.PrescriptionId, ct);
            if (!await store.IsCurrentVersionAsync(version.Id, ct))
            {
                await unitOfWork.RollbackAsync(ct);
                return Conflict("copy-source-not-current", "写す元の処方は、訂正・取消されています。候補を開き直してください");
            }

            // 6.4節の3・4. 元の行を写す。今の版に同じ内容があれば今の版を指し、なければ元の版を指したまま（印が付き、確定で止まる）。
            var source = (await store.LinesAsync([version.ContentId], ct))[version.ContentId];
            var masters = await MasterIndex.LoadAsync(store, source, ct);
            lines = source.Select(masters.Repoint).ToList();
            complete = lines.Count > 0 && lines.All(masters.IsComplete);
            dispensing = input.Has("dispensing") ? dispensing : (await store.ContentAsync(version.ContentId, ct)).Dispensing;
        }

        // 4. 処方・中身・版1の下書きを足す（6.4節の5：写した元の版を指す。元は変えない）。
        try
        {
            await store.InsertPrescriptionAsync(new PrescriptionRow(prescriptionId, patient.Value.Value, encounterId.Value, staff.Value, copyFrom?.Value, default, requestId), ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex) && !retried)
        {
            // 同じ requestId を別の受付で同時に送った（ロックの行が別々）。やり直して同じ鍵の結果を読み直す。
            await unitOfWork.RollbackAsync(ct);
            return await CreateCoreAsync(encounterId, body, context, store, progress, unitOfWork, recorder, denials, retried: true, ct);
        }

        await store.InsertContentAsync(contentId, prescriptionId, patient.Value.Value, dispensing, complete, lines, ct);
        await store.InsertDraftAsync(prescriptionId, patient.Value.Value, contentId, ct);

        // 5. 監査。
        recorder.Record(new AuditEvent(AuditAction.PrescriptionDraftCreated, AuditOutcome.Succeeded) { Patient = patient.Value, Target = RxTarget(prescriptionId) });
        await unitOfWork.CommitAsync(ct);
        context.Response.Headers.Location = $"/api/encounters/{encounterId}/prescriptions";
        return Results.Json(new { prescriptionId, revision = 1 }, statusCode: StatusCodes.Status201Created);
    }

    // ---- 保存（6.7節） ----

    private static async Task<IResult> SaveAsync(
        PrescriptionId prescriptionId, JsonElement body, PrescriptionStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials,
        CancellationToken ct)
    {
        // 受付のロックは取らない（記録の保存と同じ。保存は下書きを増やさない）。下書きの行のロックで同じ下書きへの保存・確定を1件ずつにする。
        var rx = await store.PrescriptionAsync(prescriptionId.Value, ct);
        if (rx is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "patientId", "encounterId", "versionNumber", "attemptNumber", "expectedRevision", "dispensing", "lines", "correctionReason");
        var patient = ReadPatientId(input);
        var correctionReason = input.String("correctionReason", "訂正の理由の指定が正しくありません");
        var encounter = ReadEncounterId(input);
        var expectedRevision = ReadExpectedRevision(input);
        var named = ReadDraftNumbers(input);
        var dispensing = ReadDispensing(input);
        if (!input.Has("lines"))
        {
            input.Errors["lines"] = ["処方の行がありません"];
        }

        if (input.ErrorResult() is { } invalid || patient is null || encounter is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (rx.PatientId != patient.Value.Value || rx.EncounterId != encounter.Value.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.PrescriptionDraftSaved, PatientId.From(rx.PatientId), RxTarget(rx.Id));
        }

        var draft = await LockNamedDraftAsync(store, rx.Id, named, ct);
        if (draft is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return DraftNotFound();
        }

        if (draft.Author != store.CurrentStaff.Value)
        {
            return await NotDraftAuthorAsync(unitOfWork, denials, recorder, AuditAction.PrescriptionDraftSaved, rx);
        }

        if (draft.DiscardedAt is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("draft-discarded", "この処方の下書きは破棄されています");
        }

        if (draft.FinalizedVersionId is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("draft-already-finalized", "この処方は既に確定されています");
        }

        if (draft.Revision != expectedRevision)
        {
            await unitOfWork.RollbackAsync(ct);
            return DraftRevisionConflict(draft);
        }

        // 訂正の理由（15.6.2）。版1の下書きには送れない。送らなければ今の理由のまま。下書きでは空を許し、長さだけを確かめる（確定で空を止める）。
        if (correctionReason is not null && !draft.IsCorrection)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status400BadRequest, "correction-reason-not-allowed", "新しい処方の下書きには訂正の理由を付けられません");
        }

        if (correctionReason is { Length: > MaxReasonLength })
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status400BadRequest, "correction-reason-too-long", $"訂正の理由は{MaxReasonLength}文字以内で入れてください");
        }

        // 行を読む（4.4節の規則）。形の誤りを先に、マスタと照らした誤りを後に返す。
        var errors = new List<LineError>();
        var raw = PrescriptionInput.ReadShape(input.Element("lines"), errors);
        if (errors.Count > 0)
        {
            await unitOfWork.RollbackAsync(ct);
            return LineErrors(errors);
        }

        var current = await store.CurrentReleasesAsync(ct);
        if (current.Drug is null || current.Usage is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("master-not-loaded", "医薬品・用法のマスタが読み込まれていません");
        }

        // 版が今の版でない行は、今の下書きにある（写した行を変えずに送り直した）ときだけ受け付ける。それ以外は 409（画面はマスタを読み直す）。
        var existingLines = (await store.LinesAsync([draft.ContentId], ct))[draft.ContentId];
        foreach (var line in raw)
        {
            var drugOk = line.DrugReleaseId == current.Drug.Id || existingLines.Any(l => l.DrugReleaseId == line.DrugReleaseId && l.DrugCode == line.DrugCode);
            var usageOk = line.UsageReleaseId is null || line.UsageReleaseId == current.Usage.Id
                || existingLines.Any(l => l.UsageReleaseId == line.UsageReleaseId && l.UsageCode == line.UsageCode);
            if (!drugOk || !usageOk)
            {
                await unitOfWork.RollbackAsync(ct);
                return Conflict("master-release-changed", "医薬品・用法のマスタの版が変わりました。読み直してから入れ直してください");
            }
        }

        var masters = await MasterIndex.LoadAsync(store, raw.Select(l => new LineRow(0, l.DrugReleaseId, l.DrugCode, "", null, null, null, null, null, null,
            l.UsageReleaseId, l.UsageCode, null, null, "", [])), ct);
        var parsed = PrescriptionInput.Validate(raw, masters, errors);
        if (errors.Count > 0)
        {
            await unitOfWork.RollbackAsync(ct);
            return LineErrors(errors);
        }

        var complete = parsed.Lines.Count > 0 && parsed.Lines.All(masters.IsComplete);
        var contentId = Guid.NewGuid();
        await store.InsertContentAsync(contentId, rx.Id, rx.PatientId, dispensing, complete, parsed.Lines, ct);
        await store.ReplaceDraftContentAsync(draft, contentId, input.Has("correctionReason") ? correctionReason : draft.CorrectionReason, ct);
        var now = await store.NowAsync(ct);
        recorder.Record(new AuditEvent(AuditAction.PrescriptionDraftSaved, AuditOutcome.Succeeded) { Patient = PatientId.From(rx.PatientId), Target = RxTarget(rx.Id) });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new
        {
            revision = draft.Revision + 1,
            lastDraftedAt = now,
            complete,
            normalized = parsed.Normalized,
            review = parsed.Lines.Select(l => masters.ReviewJson(l, masters.AvailabilityOf(l))).ToList(),
            availability = parsed.Lines.Select(l => new { lineNo = (int)l.LineNo, availability = masters.AvailabilityOf(l) }).ToList(),
        });
    }

    // ---- 確定（6.3節） ----

    private static Task<IResult> FinalizeAsync(
        PrescriptionId prescriptionId, JsonElement body, PrescriptionStore store, IEncounterProgress progress, IEncounterDirectory encounters, IPatientDirectory patients,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct) =>
        FinalizeCoreAsync(prescriptionId, body, store, progress, encounters, patients, unitOfWork, recorder, denials, retried: false, ct);

    private static async Task<IResult> FinalizeCoreAsync(
        PrescriptionId prescriptionId, JsonElement body, PrescriptionStore store, IEncounterProgress progress, IEncounterDirectory encounters, IPatientDirectory patients,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, bool retried, CancellationToken ct)
    {
        // 1. 処方を読む（見えなければ 404）。本文の患者・受付と照らす。端末から送られた確定日時・確定した職員は受け付けない（知らない項目は 400）。
        var rx = await store.PrescriptionAsync(prescriptionId.Value, ct);
        if (rx is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "encounterId", "versionNumber", "attemptNumber", "expectedRevision", "acknowledgedNoteLines");
        var requestId = ReadRequestId(input);
        var patient = ReadPatientId(input);
        var encounter = ReadEncounterId(input);
        var expectedRevision = ReadExpectedRevision(input);
        var named = ReadDraftNumbers(input);
        var acknowledged = new List<int>();
        if (input.Element("acknowledgedNoteLines") is { } ack)
        {
            if (ack.ValueKind != JsonValueKind.Array || ack.GetArrayLength() > PrescriptionInput.MaxLines
                || ack.EnumerateArray().Any(e => e.ValueKind != JsonValueKind.Number || !e.TryGetInt32(out _)))
            {
                input.Errors["acknowledgedNoteLines"] = ["確かめた行の指定が正しくありません"];
            }
            else
            {
                acknowledged = ack.EnumerateArray().Select(e => e.GetInt32()).ToList();
            }
        }

        if (input.ErrorResult() is { } invalid || patient is null || encounter is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (rx.PatientId != patient.Value.Value || rx.EncounterId != encounter.Value.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.PrescriptionFinalized, PatientId.From(rx.PatientId), RxTarget(rx.Id));
        }

        // 2. 受付の行をロックする（ロックの順番：受付 → 自分の行 → 監査）。
        var locked = await progress.LockAsync(encounter.Value, ct) ?? throw new InvalidOperationException("処方の受付が見えません。");
        if (locked.Status == EncounterStatus.Cancelled)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("encounter-cancelled", "取り消された受付です");
        }

        // 2の2. 処方の勧告ロックを取り、取消した処方なら止める（15.6.2。取消・写すと1件ずつ）。
        await store.LockPrescriptionAdvisoryAsync(rx.Id, ct);
        if (await store.CancellationAsync(rx.Id, ct) is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("prescription-cancelled", "この処方は取消されています");
        }

        // 3. 同じ職員の同じ requestId の版：同じ処方・同じ revision ならその版を返す（何も足さない）。違えば 409。
        var staff = store.CurrentStaff;
        if (await store.VersionByRequestAsync(staff.Value, requestId, ct) is { } done)
        {
            if (done.PrescriptionId != rx.Id || done.FinalizedFromRevision != expectedRevision || (named is { } n && n.Version != done.VersionNumber))
            {
                await unitOfWork.RollbackAsync(ct);
                return Conflict("request-id-reused", "この要求は既に別の内容で受け付けています");
            }

            var affected = done.VersionNumber > 1 && await store.Slips.AffectedAsync(rx.Id, done.VersionNumber - 1, done.FinalizedAt, ct);
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(FinalizedBody(rx, done, locked.Status, affected));
        }

        // 4. 下書きを FOR UPDATE で読み、作成者・破棄・確定済み・revision・揃っているかを確かめる。
        var draft = await LockNamedDraftAsync(store, rx.Id, named, ct);
        if (draft is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return DraftNotFound();
        }

        if (draft.Author != staff.Value)
        {
            return await NotDraftAuthorAsync(unitOfWork, denials, recorder, AuditAction.PrescriptionFinalized, rx);
        }

        if (draft.DiscardedAt is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("draft-discarded", "この処方の下書きは破棄されています");
        }

        if (draft.FinalizedVersionId is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("draft-already-finalized", "この処方は既に確定されています");
        }

        if (draft.Revision != expectedRevision)
        {
            // 医師が確定前の確認で見た内容と違う内容を確定させない（REQ-404 の5）。
            await unitOfWork.RollbackAsync(ct);
            return DraftRevisionConflict(draft);
        }

        var content = await store.ContentAsync(draft.ContentId, ct);
        var lines = (await store.LinesAsync([content.Id], ct))[content.Id];
        var masters = await MasterIndex.LoadAsync(store, lines, ct);
        // 揃っているかは、保存のときの complete だけでなく、今読んだ行でも同じ関数で確かめる（投与総量の要る薬の行。prescription-slips.md 3.4・7.6）。
        // 移行の前に保存した下書き（complete = true のまま投与総量のない注射・外用の行）も、ここで止まる。
        var incomplete = lines.Where(l => !masters.IsComplete(l)).ToList();
        if (!content.Complete || incomplete.Count > 0)
        {
            await unitOfWork.RollbackAsync(ct);
            var masterUpdate = incomplete.Any(l => masters.TotalMissing(l) == MasterIndex.TotalCauses.MasterUpdateRequired);
            return Problem(StatusCodes.Status400BadRequest, "prescription-incomplete",
                masterUpdate
                    ? "医薬品マスタに投与総量の単位がない薬の行があるため、確定できません。マスタの更新が要ります"
                    : "揃っていない行があるため、確定できません",
                new()
                {
                    ["lines"] = incomplete.Select(l => (int)l.LineNo).ToList(),
                    // 行ごとの理由（7.6：揃っていない行の番号と理由 total-quantity-missing）。投与総量の欠けは細目（3.4 の R9：マスタの更新が要るのか、医師が入れていないのか）と文を添える
                    ["lineProblems"] = incomplete.Select(l =>
                    {
                        var reasons = new List<string>();
                        var cause = masters.TotalMissing(l);
                        if (!masters.IsDoseComplete(l))
                        {
                            reasons.Add("incomplete");
                        }

                        if (cause is not null)
                        {
                            reasons.Add(TotalQuantityRules.Missing);
                        }

                        return new
                        {
                            lineNo = (int)l.LineNo,
                            reasons,
                            totalQuantityCause = cause,
                            message = cause is null ? null : MasterIndex.TotalMissingMessage(cause),
                        };
                    }).ToList(),
                });
        }

        // 5. 各行の薬・用法を今の版で確かめる（REQ-403 の3）。
        var unavailable = lines.Select(l => (Line: (int)l.LineNo, Reason: masters.AvailabilityOf(l))).Where(x => x.Reason != Availability.Ok).ToList();
        if (unavailable.Count > 0)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("master-entry-unavailable", "マスタで使えない薬・用法の行があるため、確定できません。選び直してください", new()
            {
                ["lines"] = unavailable.Select(x => new { lineNo = x.Line, reason = x.Reason }).ToList(),
            });
        }

        // 6. 補足の量（4.5節）：当たった行だけを、重複なく受ける（13節の22）。当たった行のすべてがなければ 409。
        var flagged = lines.Where(l => masters.NoteHasQuantity(l.Note)).Select(l => (int)l.LineNo).ToList();
        if (acknowledged.Distinct().Count() != acknowledged.Count || acknowledged.Any(n => !flagged.Contains(n)))
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status400BadRequest, "invalid-acknowledged-note-lines", "確かめた行の指定が、補足に量が書かれた行と合いません", new() { ["lines"] = flagged });
        }

        if (flagged.Except(acknowledged).Any())
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("note-quantity-unacknowledged", "補足に量が書かれた行を確かめてください", new() { ["lines"] = flagged });
        }

        // 6の2. 訂正の理由（15.6.2。DB の CHECK と同じく全角の空白を含む空白だけを拒む）。マスタ・補足の確かめの後に置く（医師が選び直す誤りを先に返す）。
        if (draft.IsCorrection && ReasonProblem(draft.CorrectionReason, "correction") is { } badReason)
        {
            await unitOfWork.RollbackAsync(ct);
            return badReason;
        }

        // 7. 確定時点の患者の基本情報の版（ADR-0022）。
        var demographicsVersion = await patients.GetCurrentDemographicsVersionAsync(PatientId.From(rx.PatientId), ct)
            ?? throw new InvalidOperationException("処方の患者の基本情報が見えません。");

        // 8. 版を足し（中身は下書きの今の中身＝医師が見た中身）、下書きに結び付ける。受付の状態は変えない（3.3節）。
        var version = new VersionRow(Guid.NewGuid(), rx.Id, rx.PatientId, draft.VersionNumber, content.Id, draft.Author, staff.Value, default, draft.Revision, requestId,
            acknowledged.Order().Select(n => (short)n).ToArray())
        {
            SupersedesVersionId = draft.BaseVersionId,
            CorrectionReason = draft.IsCorrection ? draft.CorrectionReason : null,
        };
        try
        {
            await store.InsertVersionAsync(version, demographicsVersion, ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex) && !retried)
        {
            // ロックの下で起きないはずの一意の違反。500 にせず、やり直して同じ鍵の結果を読み直す。
            await unitOfWork.RollbackAsync(ct);
            return await FinalizeCoreAsync(prescriptionId, body, store, progress, encounters, patients, unitOfWork, recorder, denials, retried: true, ct);
        }

        await store.MarkFinalizedAsync(draft, version.Id, ct);
        var saved = await store.VersionAsync(version.Id, ct) ?? throw new InvalidOperationException("確定した版が見えません。");

        // 9. 監査。
        recorder.Record(new AuditEvent(AuditAction.PrescriptionFinalized, AuditOutcome.Succeeded)
        {
            Patient = PatientId.From(rx.PatientId),
            Target = new AuditTarget(AuditTargetType.PrescriptionVersion, AuditTargetId.From(version.Id)),
        });
        var after = await encounters.GetAsync(encounter.Value, ct) ?? throw new InvalidOperationException("処方の受付が見えません。");
        var slipAffected = draft.IsCorrection && await store.Slips.AffectedAsync(rx.Id, draft.VersionNumber - 1, null, ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(FinalizedBody(rx, saved, after.Status, slipAffected));
    }

    /// <summary>確定の応答。printedSlipAffected は、この訂正の確定で古くなった処方箋の紙があるか（15.9、prescription-slips.md 4.3）。</summary>
    private static object FinalizedBody(PrescriptionRow rx, VersionRow version, EncounterStatus status, bool printedSlipAffected) => new
    {
        prescriptionId = rx.Id,
        versionId = version.Id,
        versionNumber = version.VersionNumber,
        finalizedAt = version.FinalizedAt,
        encounterStatus = EncounterStatusCode(status),
        printedSlipAffected,
    };

    // ---- 破棄（6.6節） ----

    private static async Task<IResult> DiscardAsync(
        PrescriptionId prescriptionId, JsonElement body, PrescriptionStore store, IEncounterProgress progress, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IAuthorizationDenialLog denials, CancellationToken ct)
    {
        var rx = await store.PrescriptionAsync(prescriptionId.Value, ct);
        if (rx is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        // 破棄する下書きは本文の版・試みで指す（最新の下書きではない。試み1の破棄を送り直しても、別のタブで始めた試み2を破棄しない。15.6.4）。
        var input = RequestBody.Read(body, "patientId", "encounterId", "expectedRevision", "versionNumber", "attemptNumber");
        var patient = ReadPatientId(input);
        var encounter = ReadEncounterId(input);
        var expectedRevision = ReadExpectedRevision(input);
        var versionNumber = ReadPositive(input, "versionNumber", "版の番号の指定が正しくありません");
        var attemptNumber = ReadPositive(input, "attemptNumber", "試みの番号の指定が正しくありません");
        if (input.ErrorResult() is { } invalid || patient is null || encounter is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (rx.PatientId != patient.Value.Value || rx.EncounterId != encounter.Value.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.PrescriptionDraftDiscarded, PatientId.From(rx.PatientId), RxTarget(rx.Id));
        }

        // 受付の行をロックする（記録の確定の「下書きを数える」と1件ずつ）。
        _ = await progress.LockAsync(encounter.Value, ct) ?? throw new InvalidOperationException("処方の受付が見えません。");
        var draft = await store.LockDraftAsync(rx.Id, versionNumber, attemptNumber, ct);
        if (draft is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return DraftNotFound();
        }

        if (draft.Author != store.CurrentStaff.Value)
        {
            return await NotDraftAuthorAsync(unitOfWork, denials, recorder, AuditAction.PrescriptionDraftDiscarded, rx);
        }

        if (draft.FinalizedVersionId is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("draft-already-finalized", "この処方は既に確定されています");
        }

        if (draft.DiscardedAt is not null)
        {
            // 二度目は同じ結果（何も書かない）。
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(new { prescriptionId = rx.Id, discardedAt = draft.DiscardedAt });
        }

        if (draft.Revision != expectedRevision)
        {
            await unitOfWork.RollbackAsync(ct);
            return DraftRevisionConflict(draft);
        }

        await store.MarkDiscardedAsync(draft, ct);
        var now = await store.NowAsync(ct);
        recorder.Record(new AuditEvent(AuditAction.PrescriptionDraftDiscarded, AuditOutcome.Succeeded) { Patient = PatientId.From(rx.PatientId), Target = RxTarget(rx.Id) });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { prescriptionId = rx.Id, discardedAt = now });
    }

    // ---- 受付の処方の一覧（7.3節）と写す元の候補（7.4節） ----

    /// <summary>患者の情報を返す読みの前に、閲覧の記録を積む（記録の一覧と同じ）。null なら続けてよい。</summary>
    private static async Task<IResult?> OpenPatientAsync(EncounterSummary summary, string? accessReason, PrescriptionStore store, IPatientAccessAudit access, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var now = await store.NowAsync(ct);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo")).DateTime);
        return await OpenPatientAsync(summary.PatientId, summary.ServiceDate == today && summary.Status != EncounterStatus.Cancelled, accessReason, access, unitOfWork, ct);
    }

    private static async Task<IResult?> OpenPatientAsync(PatientId patient, bool hasVisitToday, string? accessReason, IPatientAccessAudit access, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        switch (await access.OpenAsync(patient, hasVisitToday, accessReason, ct))
        {
            case PatientOpenDecision.ReasonRequired:
                return Problem(StatusCodes.Status403Forbidden, "access-reason-required", "開く理由を選んでください");
            case PatientOpenDecision.InvalidReason:
                await unitOfWork.RollbackAsync(ct);
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["accessReason"] = ["開く理由の指定が正しくありません"] });
            default:
                return null;
        }
    }

    private static async Task<IResult> ListAsync(
        EncounterId encounterId, string? accessReason, PrescriptionStore store, IEncounterDirectory encounters, IStaffDirectory staffDirectory,
        IPatientAccessAudit access, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var summary = await encounters.GetAsync(encounterId, ct);
        if (summary is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        if (await OpenPatientAsync(summary, accessReason, store, access, unitOfWork, ct) is { } refused)
        {
            return refused;
        }

        var staff = store.CurrentStaff.Value;
        var prescriptions = await store.PrescriptionsOfEncounterAsync(encounterId.Value, ct);
        var ids = prescriptions.Select(p => p.Id).ToList();
        var versions = await store.CurrentVersionsOfPrescriptionsAsync(ids, ct);
        var drafts = await store.OpenDraftsAsync(ids, ct);
        var myDrafts = drafts.Where(d => d.Author == staff).ToList();
        var sourceIds = prescriptions.Where(p => p.CopiedFromVersionId is not null).Select(p => p.CopiedFromVersionId!.Value).ToList();
        var sources = await store.VersionsAsync(sourceIds, ct);
        var sourceVisits = await SourceVisitsAsync(store, encounters, summary.PatientId, sources, ct);
        // 訂正の元の版（myDrafts の base）・取消した処方の版（cancelled）・訂正中の印（15.7）。
        var bases = await store.VersionsAsync(myDrafts.Where(d => d.BaseVersionId is not null).Select(d => d.BaseVersionId!.Value).ToList(), ct);
        var cancellations = await store.CancellationsAsync(ids, ct);
        var cancelledVersions = await store.CancelledVersionsOfPrescriptionsAsync(cancellations.Select(c => c.PrescriptionId).ToList(), ct);
        // 写した元の処方（別の受付のものを含む）の訂正中の印も出す（prescriptions-ui.md 14.15 の5）。
        var correcting = await store.CorrectionsInProgressAsync(ids.Concat(sources.Select(s => s.PrescriptionId)).ToList(), ct);
        var contentIds = versions.Select(v => v.ContentId).Concat(myDrafts.Select(d => d.ContentId)).Concat(sources.Select(s => s.ContentId))
            .Concat(bases.Select(b => b.ContentId)).Concat(cancelledVersions.Select(v => v.ContentId)).ToList();
        var contents = (await store.ContentsAsync(contentIds, ct)).ToDictionary(c => c.Id);
        var lines = await store.LinesAsync(contentIds, ct);
        var masters = await MasterIndex.LoadAsync(store, lines.Values.SelectMany(l => l), ct);
        var names = await StaffRefsAsync(staffDirectory,
            versions.SelectMany(v => new[] { v.Author, v.FinalizedBy }).Concat(drafts.Select(d => d.Author)).Concat(sources.Select(s => s.FinalizedBy))
                .Concat(bases.Select(b => b.FinalizedBy)).Concat(cancellations.Select(c => c.CancelledBy)).Concat(correcting.Values.Select(c => c.Author)), ct);

        object? CopiedFrom(PrescriptionRow rx, bool withLines)
        {
            if (sources.FirstOrDefault(s => s.Id == rx.CopiedFromVersionId) is not { } s)
            {
                return null;
            }

            var result = CopiedFromJson(s, sourceVisits[s.PrescriptionId], contents[s.ContentId], names);
            result["correctionInProgress"] = CorrectionJson(correcting, s.PrescriptionId, names);
            if (withLines)
            {
                result["lines"] = lines[s.ContentId].Select(l => masters.LineJson(l, null)).ToList();
            }

            return result;
        }

        var finalized = versions.Select(v =>
        {
            var rx = prescriptions.Single(p => p.Id == v.PrescriptionId);
            return FinalizedJson(v, rx, contents[v.ContentId], lines[v.ContentId], masters, names, CopiedFrom(rx, false), withAvailability: false,
                CorrectionJson(correcting, rx.Id, names));
        }).ToList();
        // 取消した処方（15.7）。取消した版の行と、取消の誰が・いつ・なぜ。画面は既定で畳む（取消した別の患者の処方を、この患者の処方として読ませない）。
        var cancelled = cancellations.OrderBy(c => c.CancelledAt).ThenBy(c => c.PrescriptionId).Select(c =>
        {
            var v = cancelledVersions.Single(x => x.Id == c.CancelledVersionId);
            return new
            {
                prescriptionId = c.PrescriptionId,
                versionId = v.Id,
                lastVersionNumber = c.CancelledVersionNumber,
                finalizedAt = v.FinalizedAt,
                dispensing = contents[v.ContentId].Dispensing,
                cancellation = CancellationJson(c, names),
                lines = lines[v.ContentId].Select(l => masters.LineJson(l, null)).ToList(),
            };
        }).ToList();
        var mine = myDrafts.Select(d =>
        {
            var rx = prescriptions.Single(p => p.Id == d.PrescriptionId);
            var content = contents[d.ContentId];
            var draftLines = lines[d.ContentId];
            var b = bases.FirstOrDefault(x => x.Id == d.BaseVersionId);
            return new
            {
                prescriptionId = d.PrescriptionId,
                versionNumber = d.VersionNumber,
                attemptNumber = d.AttemptNumber,
                revision = d.Revision,
                // 訂正の下書きの元の版と理由（元の版と見比べる。15.7）。版1の下書きは null。
                @base = b is null ? null : new
                {
                    versionId = b.Id,
                    versionNumber = b.VersionNumber,
                    finalizedAt = b.FinalizedAt,
                    finalizedBy = names(b.FinalizedBy),
                    dispensing = contents[b.ContentId].Dispensing,
                    lines = lines[b.ContentId].Select(l => masters.LineJson(l, null)).ToList(),
                },
                correctionReason = d.CorrectionReason,
                lastDraftedAt = d.LastDraftedAt,
                copiedFrom = CopiedFrom(rx, true),
                dispensing = content.Dispensing,
                complete = content.Complete,
                lines = draftLines.Select(l => masters.LineJson(l, masters.AvailabilityOf(l))).ToList(),
                review = draftLines.Select(l => masters.ReviewJson(l, masters.AvailabilityOf(l))).ToList(),
            };
        }).ToList();
        // 他人の下書きは「下書きあり（書き手）」だけ。中身・revision・時刻を返さない（REQ-302 の4、NFR-012 の3）。
        var others = drafts.Where(d => d.Author != staff).Select(d => new { prescriptionId = d.PrescriptionId, author = names(d.Author) }).ToList();

        await unitOfWork.CommitAsync(ct); // 閲覧の記録を書いてから患者の情報を返す（ADR-0012）
        return Results.Ok(new
        {
            encounterId = summary.EncounterId.Value,
            patientId = summary.PatientId.Value,
            // 読んでいる職員（14.15 の4）。画面は、処方の書き手かを氏名でなくこの ID で決める（出し分けだけ。許可はサーバー）。
            viewerStaffId = staff,
            finalized,
            cancelled,
            myDrafts = mine,
            otherDrafts = others,
        });
    }

    /// <summary>写した元の処方の受付（処方ごと）。写した先と同じ患者の受付でなければ例外（写す操作が同じ患者に限る。6.4節）。</summary>
    private static async Task<Dictionary<Guid, EncounterSummary>> SourceVisitsAsync(
        PrescriptionStore store, IEncounterDirectory encounters, PatientId patient, List<VersionRow> sources, CancellationToken ct)
    {
        if (sources.Count == 0)
        {
            return [];
        }

        var wanted = sources.Select(s => s.PrescriptionId).ToHashSet();
        var prescriptions = (await store.PrescriptionsOfPatientAsync(patient.Value, ct)).Where(p => wanted.Contains(p.Id)).ToList();
        var visits = await OrderVisits.VisitsAsync(encounters, patient, prescriptions.Select(p => p.EncounterId), ct);
        return prescriptions.ToDictionary(p => p.Id, p => visits[p.EncounterId]);
    }

    /// <summary>写した元の版の要約。serviceDate・acceptedAt・department は、写した先でなく元の処方の受付の値（#1397）。</summary>
    private static Dictionary<string, object?> CopiedFromJson(VersionRow source, EncounterSummary visit, ContentRow content, Func<Guid, object> names)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["versionId"] = source.Id,
            ["versionNumber"] = source.VersionNumber,
            ["finalizedAt"] = source.FinalizedAt,
            ["finalizedBy"] = names(source.FinalizedBy),
            ["dispensing"] = content.Dispensing,
        };
        result.AddVisit(visit);
        return result;
    }

    private static Dictionary<string, object?> FinalizedJson(VersionRow v, PrescriptionRow rx, ContentRow content, List<LineRow> lines, MasterIndex masters, Func<Guid, object> names,
        object? copiedFrom, bool withAvailability, object? correctionInProgress) => new(StringComparer.Ordinal)
        {
            ["prescriptionId"] = rx.Id,
            ["versionId"] = v.Id,
            ["versionNumber"] = v.VersionNumber,
            ["correctionReason"] = v.CorrectionReason,
            // 訂正の下書きがあるか（書き手と版の番号だけ。なければ null。15.7）。写すことは止めないが、画面は訂正中であることを示す。
            ["correctionInProgress"] = correctionInProgress,
            ["encounterId"] = rx.EncounterId,
            ["author"] = names(v.Author),
            ["finalizedBy"] = names(v.FinalizedBy),
            ["finalizedAt"] = v.FinalizedAt,
            ["copiedFrom"] = copiedFrom,
            ["dispensing"] = content.Dispensing,
            ["lines"] = lines.Select(l => masters.LineJson(l, withAvailability ? masters.AvailabilityOf(l, asCandidate: true) : null)).ToList(),
            ["acknowledgedNoteLines"] = v.AcknowledgedNoteLines.Select(n => (int)n).ToList(),
        };

    private static async Task<IResult> SourcesAsync(
        EncounterId encounterId, int? limit, string? accessReason, PrescriptionStore store, IEncounterDirectory encounters, IStaffDirectory staffDirectory,
        IPatientAccessAudit access, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        if (limit is < 1 or > 20)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["limit"] = ["件数の指定が正しくありません"] });
        }

        await unitOfWork.BeginAsync(ct);
        var summary = await encounters.GetAsync(encounterId, ct);
        if (summary is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        if (await OpenPatientAsync(summary, accessReason, store, access, unitOfWork, ct) is { } refused)
        {
            return refused;
        }

        // 受付から患者を決める（画面が別の患者の ID を渡す経路を作らない。6.4節の最後）。今の確定版だけ（訂正済み・取消は出さない。REQ-403 の6）。
        // 並びも件数の切り方も受診の新しい順（確定の日時で切ると、古い処方を訂正したときに前回の処方が落ちる。#1397）。
        // 版を先に読む（処方は版より前に作られるので、間に確定が入っても、版の処方が見つからないことはない）。
        var allVersions = await store.VersionsOfPatientAsync(summary.PatientId.Value, includeCancelled: false, ct);
        var allPrescriptions = (await store.PrescriptionsOfPatientAsync(summary.PatientId.Value, ct)).ToDictionary(p => p.Id);
        var shown = await OrderVisits.NewestVisitFirstAsync(
            encounters, summary.PatientId, allVersions, v => allPrescriptions[v.PrescriptionId].EncounterId, from: null, before: null, limit ?? 20, ct);
        var versions = shown.Select(x => x.Item).ToList();
        var prescriptions = versions.Select(v => allPrescriptions[v.PrescriptionId]).ToList();

        var sourceIds = prescriptions.Where(p => p.CopiedFromVersionId is not null).Select(p => p.CopiedFromVersionId!.Value).ToList();
        var sources = await store.VersionsAsync(sourceIds, ct);
        var sourceVisits = await SourceVisitsAsync(store, encounters, summary.PatientId, sources, ct);
        var contentIds = versions.Select(v => v.ContentId).Concat(sources.Select(s => s.ContentId)).ToList();
        var contents = (await store.ContentsAsync(contentIds, ct)).ToDictionary(c => c.Id);
        var lines = await store.LinesAsync(contentIds, ct);
        var masters = await MasterIndex.LoadAsync(store, lines.Values.SelectMany(l => l), ct);
        var correcting = await store.CorrectionsInProgressAsync(prescriptions.Select(p => p.Id).ToList(), ct);
        var names = await StaffRefsAsync(staffDirectory,
            versions.SelectMany(v => new[] { v.Author, v.FinalizedBy }).Concat(sources.Select(s => s.FinalizedBy)).Concat(correcting.Values.Select(c => c.Author)), ct);
        var items = shown.Select(item =>
        {
            var (v, visit) = item;
            var rx = allPrescriptions[v.PrescriptionId];
            var source = sources.FirstOrDefault(s => s.Id == rx.CopiedFromVersionId);
            var copiedFrom = source is null ? null : CopiedFromJson(source, sourceVisits[source.PrescriptionId], contents[source.ContentId], names);
            var row = FinalizedJson(v, rx, contents[v.ContentId], lines[v.ContentId], masters, names, copiedFrom, withAvailability: true, CorrectionJson(correcting, rx.Id, names));
            row.AddVisit(visit);
            return row;
        }).ToList();

        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { encounterId = summary.EncounterId.Value, patientId = summary.PatientId.Value, items });
    }
}
