using System.Globalization;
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
/// 検査の指示・検査マスタ・検査のセットの API（docs/specs/lab-orders-and-nutrition-requests.md 6・7節、#532）。判定の順は処方と同じ：
/// 認証 → 操作の権限（403。医師だけ）→ 対象の取得（404。別の医療機関の ID は存在しない ID と同じ応答）→ 入力の検査（400）→ 照合（409 lab-order-context-mismatch）
/// → 業務の判断（409・作成者でない 403）。書き込みの本文は操作の対象の患者 patientId（指示をパスに持つ操作は受付 encounterId も）を持ち、開いている受付と照らす（6.1節）。
/// 書き込みの 409 は指示の中身を返さない。検査の推奨・既定の日・既定の外注か院内か・漏れの判定は持たない（4.4節）。
/// </summary>
internal static class LabOrdersEndpoints
{
    private static readonly TimeSpan DenialRecordTimeout = TimeSpan.FromSeconds(10);

    private const int MaxItems = 50;

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/order-masters/lab-tests", SearchTestsAsync).RequireOperation(Operation.OrderConfirmView);
        api.MapGet("/lab-sets", ListSetsAsync).RequireOperation(Operation.OrderConfirmView);
        api.MapGet("/admin/lab-sets", ListAdminSetsAsync).RequireOperation(Operation.SettingsRead);
        api.MapPost("/admin/lab-sets", CreateSetAsync).RequireOperation(Operation.SettingsUpdate);
        api.MapPut("/admin/lab-sets/{setId:guid}", UpdateSetAsync).RequireOperation(Operation.SettingsUpdate);
        api.MapPost("/encounters/{encounterId}/lab-orders", CreateAsync).RequireOperation(Operation.OrderConfirm);
        api.MapGet("/encounters/{encounterId}/lab-orders", ListAsync).RequireOperation(Operation.OrderConfirmView);
        api.MapGet("/encounters/{encounterId}/lab-orders/due", DueAsync).RequireOperation(Operation.SpecimenCollectView);
        api.MapPut("/lab-orders/{labOrderId}/draft", SaveAsync).RequireOperation(Operation.OrderConfirm);
        api.MapPost("/lab-orders/{labOrderId}/finalize", FinalizeAsync).RequireOperation(Operation.OrderConfirm);
        api.MapPost("/lab-orders/{labOrderId}/discard", DiscardAsync).RequireOperation(Operation.OrderConfirm);
        api.MapPost("/lab-orders/{labOrderId}/cancel", CancelAsync).RequireOperation(Operation.OrderConfirm);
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

    private static IResult BadRequest(string type, string title, Dictionary<string, object?>? extra = null) => Problem(StatusCodes.Status400BadRequest, type, title, extra);

    private static IResult DraftRevisionConflict(LabDraftRow draft) =>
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
    /// 取り違えの未遂（本文の患者・受付が指示・受付と違う）と、作成者でない職員の書き込みを、開いていたトランザクションを取り消した後の新しいトランザクションで、
    /// 拒否の記録（access.authorization_denial）と監査（denied）に残す（8節）。患者は指示・受付の行の値（本文の値ではない）。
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
        await RecordDenialAsync(unitOfWork, denials, recorder, "order.lab_order_context_mismatch", action, patient, target);
        return Conflict("lab-order-context-mismatch", "開いている患者・受付と検査の指示の患者・受付が違います。受付一覧から開き直してください");
    }

    private static async Task<IResult> NotAuthorAsync(IUnitOfWork unitOfWork, IAuthorizationDenialLog denials, IAuditRecorder recorder, AuditAction action, LabOrderRow order,
        string type, string title)
    {
        await RecordDenialAsync(unitOfWork, denials, recorder, "order.lab_order_not_author", action, PatientId.From(order.PatientId), OrderTarget(order.Id));
        return Problem(StatusCodes.Status403Forbidden, type, title);
    }

    private static AuditTarget OrderTarget(Guid id) => new(AuditTargetType.LabOrder, AuditTargetId.From(id));

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static async Task<Func<Guid, object>> StaffRefsAsync(IStaffDirectory staff, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var names = await staff.GetDisplayNamesAsync(ids.Distinct().Select(StaffId.From).ToList(), ct);
        return id => new { staffId = id, displayName = names.TryGetValue(StaffId.From(id), out var name) ? name : null };
    }

    /// <summary>患者の情報を返す読みの前に、閲覧の記録を積む（処方の一覧と同じ）。null なら続けてよい。</summary>
    private static async Task<IResult?> OpenPatientAsync(EncounterSummary summary, string? accessReason, LabOrderStore store, IPatientAccessAudit access, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var now = await store.NowAsync(ct);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo")).DateTime);
        var hasVisitToday = summary.ServiceDate == today && summary.Status != EncounterStatus.Cancelled;
        switch (await access.OpenAsync(summary.PatientId, hasVisitToday, accessReason, ct))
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

    // ---- 検査マスタとセット（7.1節） ----

    private static async Task<IResult> SearchTestsAsync(string? q, int? limit, LabOrderStore store, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var query = (q ?? "").Trim();
        if (query.Length > 50 || limit is < 1 or > 50)
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["q"] = ["検索の指定が正しくありません"] });
        }

        var current = await store.CurrentReleaseAsync(ct);
        if (current is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(new { items = Array.Empty<object>() });
        }

        var tests = await store.SearchTestsAsync(current.Id, query, limit ?? 20, ct);
        await unitOfWork.RollbackAsync(ct);
        return Results.Ok(new
        {
            items = tests.Select(t => new { releaseId = t.ReleaseId, source = current.Source, version = current.Version, code = t.Code, name = t.Name, nameKana = t.NameKana, specimen = t.Specimen }).ToList(),
        });
    }

    /// <summary>セットの各項目を今の版で引き直す（3.4節。ない・使えない符号は availability の印を付けて返す。画面はその検査を足さない）。</summary>
    private static async Task<object> SetsJsonAsync(LabOrderStore store, bool activeOnly, CancellationToken ct)
    {
        var sets = await store.SetsAsync(activeOnly, ct);
        var current = await store.CurrentReleaseAsync(ct);
        var tests = current is null ? [] : await store.TestsAsync(current.Id, sets.SelectMany(s => s.Codes).ToList(), ct);
        return new
        {
            sets = sets.Select(s => new
            {
                setId = s.Id,
                name = s.Name,
                displayOrder = (int)s.DisplayOrder,
                active = s.Active,
                items = s.Codes.Select(code =>
                {
                    var test = tests.FirstOrDefault(t => t.Code == code);
                    return new
                    {
                        code,
                        releaseId = test?.ReleaseId,
                        name = test?.Name,
                        specimen = test?.Specimen,
                        availability = test is null ? "not-in-release" : test.Available ? "ok" : "unavailable",
                    };
                }).ToList(),
            }).ToList(),
        };
    }

    private static async Task<IResult> ListSetsAsync(LabOrderStore store, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var body = await SetsJsonAsync(store, activeOnly: true, ct);
        await unitOfWork.RollbackAsync(ct);
        return Results.Ok(body);
    }

    private static async Task<IResult> ListAdminSetsAsync(LabOrderStore store, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var body = await SetsJsonAsync(store, activeOnly: false, ct);
        await unitOfWork.RollbackAsync(ct);
        return Results.Ok(body);
    }

    private static Task<IResult> CreateSetAsync(JsonElement body, LabOrderStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct) =>
        SaveSetAsync(null, body, store, unitOfWork, recorder, ct);

    private static Task<IResult> UpdateSetAsync(Guid setId, JsonElement body, LabOrderStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct) =>
        SaveSetAsync(setId, body, store, unitOfWork, recorder, ct);

    private static async Task<IResult> SaveSetAsync(Guid? setId, JsonElement body, LabOrderStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        if (setId is Guid existing && !await store.SetExistsAsync(existing, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "name", "displayOrder", "active", "items");
        var name = (input.String("name", "セットの名前が正しくありません") ?? "").Trim();
        if (!LabTextRules.IsValidSetName(name))
        {
            input.Errors["name"] = ["セットの名前は1〜50文字で入れてください"];
        }

        short displayOrder = 0;
        if (input.Element("displayOrder") is { ValueKind: JsonValueKind.Number } order && order.TryGetInt16(out var parsed) && parsed >= 0)
        {
            displayOrder = parsed;
        }
        else
        {
            input.Errors["displayOrder"] = ["並びの指定が正しくありません"];
        }

        var active = input.Bool("active", "使うかどうかの指定が正しくありません");
        var codes = new List<string>();
        if (input.Element("items") is { ValueKind: JsonValueKind.Array } items && items.GetArrayLength() is >= 1 and <= MaxItems
            && items.EnumerateArray().All(i => i.ValueKind == JsonValueKind.String && LabTestCode.TryParse(i.GetString(), out _)))
        {
            codes = items.EnumerateArray().Select(i => i.GetString()!).ToList();
        }
        else
        {
            input.Errors["items"] = ["検査の指定が正しくありません"];
        }

        if (input.ErrorResult() is { } invalid)
        {
            await unitOfWork.RollbackAsync(ct);
            return invalid;
        }

        if (codes.Distinct(StringComparer.Ordinal).Count() != codes.Count)
        {
            await unitOfWork.RollbackAsync(ct);
            return BadRequest("duplicate-lab-test", "同じ検査が2回入っています");
        }

        // 各符号が今の版の検査マスタにあり、使えること（3.4節）。
        var current = await store.CurrentReleaseAsync(ct);
        var tests = current is null ? [] : await store.TestsAsync(current.Id, codes, ct);
        var unavailable = codes.Where(c => !tests.Any(t => t.Code == c && t.Available)).ToList();
        if (unavailable.Count > 0)
        {
            await unitOfWork.RollbackAsync(ct);
            return BadRequest("lab-test-unavailable", "検査マスタにない、または使えない検査が入っています", new() { ["codes"] = unavailable });
        }

        if (await store.SetNameTakenAsync(name, setId, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-set-name-taken", "同じ名前のセットがあります");
        }

        var id = setId ?? Guid.NewGuid();
        try
        {
            await store.UpsertSetAsync(id, name, displayOrder, active, codes, create: setId is null, ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex))
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-set-name-taken", "同じ名前のセットがあります");
        }

        recorder.Record(new AuditEvent(setId is null ? AuditAction.LabSetCreated : AuditAction.LabSetUpdated, AuditOutcome.Succeeded)
        {
            Target = new AuditTarget(AuditTargetType.LabSet, AuditTargetId.From(id)),
        });
        await unitOfWork.CommitAsync(ct);
        return setId is null ? Results.Json(new { setId = id }, statusCode: StatusCodes.Status201Created) : Results.Ok(new { setId = id });
    }

    // ---- 作成（6.2節） ----

    private static Task<IResult> CreateAsync(
        EncounterId encounterId, JsonElement body, HttpContext context, LabOrderStore store, IEncounterProgress progress, IEncounterDirectory encounters,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct) =>
        CreateCoreAsync(encounterId, body, context, store, progress, encounters, unitOfWork, recorder, denials, retried: false, ct);

    private static async Task<IResult> CreateCoreAsync(
        EncounterId encounterId, JsonElement body, HttpContext context, LabOrderStore store, IEncounterProgress progress, IEncounterDirectory encounters,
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
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.LabOrderDraftCreated, locked.PatientId, null);
        }

        // 2. 同じ職員の同じ requestId：同じ受付・患者なら1回目の指示を 200 で返す。違えば 409（前の指示の中身は返さない）。
        var staff = store.CurrentStaff;
        if (await store.OrderByRequestAsync(staff.Value, requestId, ct) is { } existing)
        {
            if (existing.EncounterId != encounterId.Value || existing.PatientId != patient.Value.Value)
            {
                await unitOfWork.RollbackAsync(ct);
                return Conflict("request-id-reused", "この要求は既に別の内容で受け付けています");
            }

            var revision = (await store.DraftAsync(existing.Id, ct))!.Revision;
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(new { labOrderId = existing.Id, revision });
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
            return Conflict("encounter-examination-finished", "記録を確定した後の受付には、検査の指示を作れません");
        }

        // 4. 受付の診療日を写して、指示・空の中身（日・外注か院内かは選んでいない）・版1の下書きを足す。
        var summary = await encounters.GetAsync(encounterId, ct) ?? throw new InvalidOperationException("検査の指示の受付が見えません。");
        var order = new LabOrderRow(Guid.NewGuid(), patient.Value.Value, encounterId.Value, summary.ServiceDate, staff.Value, default, requestId);
        try
        {
            await store.InsertOrderAsync(order, ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex) && !retried)
        {
            // 同じ requestId を別の受付で同時に送った（ロックの行が別々）。やり直して同じ鍵の結果を読み直す。
            await unitOfWork.RollbackAsync(ct);
            return await CreateCoreAsync(encounterId, body, context, store, progress, encounters, unitOfWork, recorder, denials, retried: true, ct);
        }

        var contentId = Guid.NewGuid();
        await store.InsertContentAsync(contentId, order, null, null, null, complete: false, [], ct);
        await store.InsertDraftAsync(order, contentId, ct);

        // 5. 監査。
        recorder.Record(new AuditEvent(AuditAction.LabOrderDraftCreated, AuditOutcome.Succeeded) { Patient = patient.Value, Target = OrderTarget(order.Id) });
        await unitOfWork.CommitAsync(ct);
        context.Response.Headers.Location = $"/api/encounters/{encounterId}/lab-orders";
        return Results.Json(new { labOrderId = order.Id, revision = 1 }, statusCode: StatusCodes.Status201Created);
    }

    // ---- 保存（6.3節） ----

    private sealed record RawItem(short ItemNo, Guid ReleaseId, string Code);

    private static List<RawItem>? ReadItems(RequestBody input)
    {
        if (input.Element("items") is not { ValueKind: JsonValueKind.Array } array || array.GetArrayLength() > MaxItems)
        {
            input.Errors["items"] = ["検査の指定が正しくありません"];
            return null;
        }

        var result = new List<RawItem>();
        foreach (var element in array.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object
                || element.EnumerateObject().Any(p => p.Name is not ("itemNo" or "testReleaseId" or "testCode"))
                || !element.TryGetProperty("itemNo", out var no) || no.ValueKind != JsonValueKind.Number || !no.TryGetInt16(out var itemNo) || itemNo is < 1 or > MaxItems
                || !element.TryGetProperty("testReleaseId", out var release) || release.ValueKind != JsonValueKind.String
                || !Guid.TryParse(release.GetString(), out var releaseId) || releaseId == Guid.Empty
                || !element.TryGetProperty("testCode", out var code) || code.ValueKind != JsonValueKind.String || !LabTestCode.TryParse(code.GetString(), out var testCode))
            {
                input.Errors["items"] = ["検査の指定が正しくありません"];
                return null;
            }

            result.Add(new RawItem(itemNo, releaseId, testCode.Value));
        }

        if (result.Select(i => i.ItemNo).Distinct().Count() != result.Count)
        {
            input.Errors["items"] = ["検査の行の番号が重なっています"];
            return null;
        }

        return result.OrderBy(i => i.ItemNo).ToList();
    }

    private static async Task<IResult> SaveAsync(
        LabOrderId labOrderId, JsonElement body, LabOrderStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct)
    {
        // 受付のロックは取らない（処方の保存と同じ。保存は下書きを増やさない）。下書きの行のロックで同じ下書きへの保存・確定を1件ずつにする。
        var order = await store.OrderAsync(labOrderId.Value, ct);
        if (order is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "patientId", "encounterId", "expectedRevision", "timing", "scheduledOn", "destination", "items");
        var patient = ReadPatientId(input);
        var encounter = ReadEncounterId(input);
        var expectedRevision = ReadExpectedRevision(input);
        string? timing = null;
        if (input.Has("timing"))
        {
            timing = input.String("timing", "検査の日の指定が正しくありません");
            if (timing is not ("same_day" or "next_visit" or "date"))
            {
                input.Errors["timing"] = ["検査の日の指定が正しくありません"];
            }
        }

        DateOnly? scheduledOn = null;
        if (input.Has("scheduledOn"))
        {
            if (DateOnly.TryParseExact(input.String("scheduledOn", "検査の日付が正しくありません"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var on))
            {
                scheduledOn = on;
            }
            else
            {
                input.Errors["scheduledOn"] = ["検査の日付が正しくありません"];
            }
        }

        if ((timing == "date") != scheduledOn.HasValue && !input.Errors.ContainsKey("scheduledOn") && !input.Errors.ContainsKey("timing"))
        {
            input.Errors["scheduledOn"] = ["検査の日付は、日付で指示するときだけ入れてください"];
        }

        string? destination = null;
        if (input.Has("destination"))
        {
            destination = input.String("destination", "外注・院内の指定が正しくありません");
            if (destination is not ("outside" or "inside"))
            {
                input.Errors["destination"] = ["外注・院内の指定が正しくありません"];
            }
        }

        var raw = ReadItems(input);
        if (input.ErrorResult() is { } invalid || patient is null || encounter is null || raw is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (order.PatientId != patient.Value.Value || order.EncounterId != encounter.Value.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.LabOrderDraftSaved, PatientId.From(order.PatientId), OrderTarget(order.Id));
        }

        var draft = await store.LockDraftAsync(order.Id, ct) ?? throw new InvalidOperationException("検査の指示に下書きがありません。");
        if (draft.Author != store.CurrentStaff.Value)
        {
            return await NotAuthorAsync(unitOfWork, denials, recorder, AuditAction.LabOrderDraftSaved, order, "not-draft-author", "この下書きは別の利用者のものなので、保存・確定・破棄できません");
        }

        if (draft.DiscardedAt is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("draft-discarded", "この検査の指示の下書きは破棄されています");
        }

        if (draft.FinalizedVersionId is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("draft-already-finalized", "この検査の指示は既に確定されています");
        }

        if (draft.Revision != expectedRevision)
        {
            await unitOfWork.RollbackAsync(ct);
            return DraftRevisionConflict(draft);
        }

        if (scheduledOn is DateOnly day && day <= order.ServiceDate)
        {
            // 当日は same_day を使う（DB の CHECK も拒む）。
            await unitOfWork.RollbackAsync(ct);
            return BadRequest("scheduled-on-not-after-order-date", "検査の日付は、指示の日より後の日を入れてください（当日は「当日」を選ぶ）");
        }

        if (raw.Select(i => i.Code).Distinct(StringComparer.Ordinal).Count() != raw.Count)
        {
            await unitOfWork.RollbackAsync(ct);
            return BadRequest("duplicate-lab-test", "同じ検査が2回入っています");
        }

        var current = await store.CurrentReleaseAsync(ct);
        if (current is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("master-not-loaded", "検査マスタが読み込まれていません");
        }

        if (raw.Any(i => i.ReleaseId != current.Id))
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("master-release-changed", "検査マスタの版が変わりました。読み直してから入れ直してください");
        }

        var tests = await store.TestsAsync(current.Id, raw.Select(i => i.Code).ToList(), ct);
        var unknown = raw.Where(i => !tests.Any(t => t.Code == i.Code && t.Available)).Select(i => (int)i.ItemNo).ToList();
        if (unknown.Count > 0)
        {
            await unitOfWork.RollbackAsync(ct);
            return BadRequest("lab-test-unavailable", "検査マスタにない、または使えない検査が入っています", new() { ["items"] = unknown });
        }

        var items = raw.Select(i => new LabItemRow(i.ItemNo, i.ReleaseId, i.Code, tests.Single(t => t.Code == i.Code).Name)).ToList();
        var complete = items.Count > 0 && timing is not null && destination is not null;
        var contentId = Guid.NewGuid();
        await store.InsertContentAsync(contentId, order, timing, scheduledOn, destination, complete, items, ct);
        await store.ReplaceDraftContentAsync(draft, contentId, ct);
        var now = await store.NowAsync(ct);
        recorder.Record(new AuditEvent(AuditAction.LabOrderDraftSaved, AuditOutcome.Succeeded) { Patient = PatientId.From(order.PatientId), Target = OrderTarget(order.Id) });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new
        {
            revision = draft.Revision + 1,
            lastDraftedAt = now,
            complete,
            availability = items.Select(i => new { itemNo = (int)i.ItemNo, availability = "ok" }).ToList(),
        });
    }

    // ---- 確定（6.3節） ----

    private static Task<IResult> FinalizeAsync(
        LabOrderId labOrderId, JsonElement body, LabOrderStore store, IEncounterProgress progress, IPatientDirectory patients,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct) =>
        FinalizeCoreAsync(labOrderId, body, store, progress, patients, unitOfWork, recorder, denials, retried: false, ct);

    private static async Task<IResult> FinalizeCoreAsync(
        LabOrderId labOrderId, JsonElement body, LabOrderStore store, IEncounterProgress progress, IPatientDirectory patients,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, bool retried, CancellationToken ct)
    {
        // 1. 指示を読む（見えなければ 404）。本文の患者・受付と照らす。端末から送られた確定日時・確定した職員は受け付けない（知らない項目は 400）。
        var order = await store.OrderAsync(labOrderId.Value, ct);
        if (order is null)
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

        if (order.PatientId != patient.Value.Value || order.EncounterId != encounter.Value.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.LabOrderFinalized, PatientId.From(order.PatientId), OrderTarget(order.Id));
        }

        // 2. 受付の行をロックする（ロックの順番：受付 → 自分の行 → 監査）。
        var locked = await progress.LockAsync(encounter.Value, ct) ?? throw new InvalidOperationException("検査の指示の受付が見えません。");
        if (locked.Status == EncounterStatus.Cancelled)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("encounter-cancelled", "取り消された受付です");
        }

        // 3. 同じ職員の同じ requestId の版：同じ指示・同じ revision ならその版を返す（何も足さない）。違えば 409。
        var staff = store.CurrentStaff;
        if (await store.VersionByRequestAsync(staff.Value, requestId, ct) is { } done)
        {
            await unitOfWork.RollbackAsync(ct);
            return done.LabOrderId != order.Id || done.FinalizedFromRevision != expectedRevision
                ? Conflict("request-id-reused", "この要求は既に別の内容で受け付けています")
                : Results.Ok(new { labOrderId = order.Id, versionId = done.Id, finalizedAt = done.FinalizedAt });
        }

        // 4. 下書きを FOR UPDATE で読み、作成者・破棄・確定済み・revision・揃っているかを確かめる。
        var draft = await store.LockDraftAsync(order.Id, ct) ?? throw new InvalidOperationException("検査の指示に下書きがありません。");
        if (draft.Author != staff.Value)
        {
            return await NotAuthorAsync(unitOfWork, denials, recorder, AuditAction.LabOrderFinalized, order, "not-draft-author", "この下書きは別の利用者のものなので、保存・確定・破棄できません");
        }

        if (draft.DiscardedAt is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("draft-discarded", "この検査の指示の下書きは破棄されています");
        }

        if (draft.FinalizedVersionId is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("draft-already-finalized", "この検査の指示は既に確定されています");
        }

        if (draft.Revision != expectedRevision)
        {
            await unitOfWork.RollbackAsync(ct);
            return DraftRevisionConflict(draft);
        }

        var content = (await store.ContentsAsync([draft.ContentId], ct)).Single();
        var items = (await store.ItemsAsync([content.Id], ct))[content.Id];
        if (!content.Complete || items.Count == 0)
        {
            await unitOfWork.RollbackAsync(ct);
            return BadRequest("lab-order-incomplete", "検査・検査の日・外注か院内かが揃っていないため、確定できません", new()
            {
                ["missing"] = new[] { items.Count == 0 ? "items" : null, content.Timing is null ? "timing" : null, content.Destination is null ? "destination" : null }
                    .Where(x => x is not null).ToList(),
            });
        }

        // 5. 各行の検査を今の版で確かめる（今の版にない・使えない検査では確定しない）。
        var current = await store.CurrentReleaseAsync(ct);
        var currentTests = current is null ? [] : await store.TestsAsync(current.Id, items.Select(i => i.Code).ToList(), ct);
        var unavailable = items
            .Select(i => (Item: (int)i.ItemNo, Reason: current is null || i.ReleaseId != current.Id || currentTests.FirstOrDefault(t => t.Code == i.Code) is not { } t
                ? "not-in-current-release" : t.Available ? null : "unavailable"))
            .Where(x => x.Reason is not null).ToList();
        if (unavailable.Count > 0)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("master-entry-unavailable", "検査マスタで使えない検査があるため、確定できません。選び直してください", new()
            {
                ["items"] = unavailable.Select(x => new { itemNo = x.Item, reason = x.Reason }).ToList(),
            });
        }

        // 6. 確定時点の患者の基本情報の版（ADR-0022）。
        var demographicsVersion = await patients.GetCurrentDemographicsVersionAsync(PatientId.From(order.PatientId), ct)
            ?? throw new InvalidOperationException("検査の指示の患者の基本情報が見えません。");

        // 7. 版を足し（中身は下書きの今の中身＝医師が見た中身）、下書きに結び付ける。受付の状態は変えない（6.3節）。
        var version = new LabVersionRow(Guid.NewGuid(), order.Id, order.PatientId, draft.VersionNumber, content.Id, draft.Author, staff.Value, default, draft.Revision, requestId);
        try
        {
            await store.InsertVersionAsync(version, demographicsVersion, ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex) && !retried)
        {
            // ロックの下で起きないはずの一意の違反。500 にせず、やり直して同じ鍵の結果を読み直す。
            await unitOfWork.RollbackAsync(ct);
            return await FinalizeCoreAsync(labOrderId, body, store, progress, patients, unitOfWork, recorder, denials, retried: true, ct);
        }

        await store.MarkFinalizedAsync(draft, version.Id, ct);
        if (version.VersionNumber == 1)
        {
            // 依頼番号（docs/specs/specimen-collection.md 3.1）。指示1件に1つなので、最初の確定でだけ付ける。同じ鍵の送り直しは上で前の結果を返すので、ここへは来ない。
            await store.IssueNumberAsync(order.Id, ct);
        }

        var saved = await store.VersionAsync(version.Id, ct) ?? throw new InvalidOperationException("確定した版が見えません。");

        // 8. 監査。
        recorder.Record(new AuditEvent(AuditAction.LabOrderFinalized, AuditOutcome.Succeeded)
        {
            Patient = PatientId.From(order.PatientId),
            Target = new AuditTarget(AuditTargetType.LabOrderVersion, AuditTargetId.From(version.Id)),
        });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { labOrderId = order.Id, versionId = saved.Id, finalizedAt = saved.FinalizedAt });
    }

    // ---- 破棄（6.3節） ----

    private static async Task<IResult> DiscardAsync(
        LabOrderId labOrderId, JsonElement body, LabOrderStore store, IEncounterProgress progress, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IAuthorizationDenialLog denials, CancellationToken ct)
    {
        var order = await store.OrderAsync(labOrderId.Value, ct);
        if (order is null)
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

        if (order.PatientId != patient.Value.Value || order.EncounterId != encounter.Value.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.LabOrderDraftDiscarded, PatientId.From(order.PatientId), OrderTarget(order.Id));
        }

        // 受付の行をロックする（記録の確定の「下書きを数える」と1件ずつ）。
        _ = await progress.LockAsync(encounter.Value, ct) ?? throw new InvalidOperationException("検査の指示の受付が見えません。");
        var draft = await store.LockDraftAsync(order.Id, ct) ?? throw new InvalidOperationException("検査の指示に下書きがありません。");
        if (draft.Author != store.CurrentStaff.Value)
        {
            return await NotAuthorAsync(unitOfWork, denials, recorder, AuditAction.LabOrderDraftDiscarded, order, "not-draft-author", "この下書きは別の利用者のものなので、保存・確定・破棄できません");
        }

        if (draft.FinalizedVersionId is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("draft-already-finalized", "この検査の指示は既に確定されています");
        }

        if (draft.DiscardedAt is not null)
        {
            // 二度目は同じ結果（何も書かない）。
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(new { labOrderId = order.Id, discardedAt = draft.DiscardedAt });
        }

        if (draft.Revision != expectedRevision)
        {
            await unitOfWork.RollbackAsync(ct);
            return DraftRevisionConflict(draft);
        }

        await store.MarkDiscardedAsync(draft, ct);
        var now = await store.NowAsync(ct);
        recorder.Record(new AuditEvent(AuditAction.LabOrderDraftDiscarded, AuditOutcome.Succeeded) { Patient = PatientId.From(order.PatientId), Target = OrderTarget(order.Id) });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { labOrderId = order.Id, discardedAt = now });
    }

    // ---- 取消（6.4節） ----

    private static Task<IResult> CancelAsync(
        LabOrderId labOrderId, JsonElement body, LabOrderStore store, IEncounterProgress progress, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IAuthorizationDenialLog denials, CancellationToken ct) =>
        CancelCoreAsync(labOrderId, body, store, progress, unitOfWork, recorder, denials, retried: false, ct);

    private static async Task<IResult> CancelCoreAsync(
        LabOrderId labOrderId, JsonElement body, LabOrderStore store, IEncounterProgress progress, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IAuthorizationDenialLog denials, bool retried, CancellationToken ct)
    {
        // 1. 指示を読む（見えなければ 404）。照合（患者と受付の両方）。受付の行をロックし、以下の確かめはすべてロックの下で読み直して行う。
        var order = await store.OrderAsync(labOrderId.Value, ct);
        if (order is null)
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
        if (!LabTextRules.IsValidCancellationReason(reason))
        {
            input.Errors["reason"] = ["取消の理由を500文字以内で入れてください"];
        }

        if (input.ErrorResult() is { } invalid || patient is null || encounter is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (order.PatientId != patient.Value.Value || order.EncounterId != encounter.Value.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.LabOrderCancelled, PatientId.From(order.PatientId), OrderTarget(order.Id));
        }

        var locked = await progress.LockAsync(EncounterId.From(order.EncounterId), ct) ?? throw new InvalidOperationException("検査の指示の受付が見えません。");

        // 2. 冪等キー：同じ職員・同じ requestId の取消の行があれば、その行の指示・患者・取り消した版を今回と比べる。3つとも同じなら 200 で同じ結果、
        //    1つでも違えば 409 request-id-reused（何も書かない。前の取消の指示・患者・日時は応答に入れない）。3以降より先に行う。
        var staff = store.CurrentStaff;
        if (await store.CancellationByRequestAsync(staff.Value, requestId, ct) is { } previous)
        {
            await unitOfWork.RollbackAsync(ct);
            return previous.LabOrderId == order.Id && previous.PatientId == patient.Value.Value && previous.CancelledVersionId == expectedVersionId
                ? Results.Ok(new { labOrderId = order.Id, cancelledAt = previous.CancelledAt })
                : Conflict("request-id-reused", "この要求は既に別の内容で受け付けています");
        }

        // 3. 取消の受付は 409。作成者でなければ 403（書き手だけ。ADR-0041）。
        if (locked.Status == EncounterStatus.Cancelled)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("encounter-cancelled", "取り消された受付です");
        }

        if (order.Author != staff.Value)
        {
            return await NotAuthorAsync(unitOfWork, denials, recorder, AuditAction.LabOrderCancelled, order, "not-order-author", "この検査の指示は別の医師のものなので、取り消せません");
        }

        // 4. 既に取消の行がある（別の操作による取消）。
        if (await store.CancellationAsync(order.Id, ct) is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("already-cancelled", "この検査の指示は既に取り消されています");
        }

        // 5. 確定していなければ 409（下書きは破棄する）。今の確定版が expectedVersionId でなければ 409。
        var version = await store.LatestVersionAsync(order.Id, ct);
        if (version is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-order-not-finalized", "確定していない検査の指示は取り消せません。下書きを破棄してください");
        }

        if (version.Id != expectedVersionId)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-order-version-conflict", "検査の指示の版が変わっています。開き直してください");
        }

        // 6. 生きている結果の結び付けがある指示は取り消せない（先に結び付けを取り消す。lab-results-import.md 5.4。DB のトリガーも拒む）。
        if ((await store.OrdersWithResultsAsync([order.Id], ct)).Count > 0)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-order-has-results", "結果が結び付いた検査の指示は取り消せません。先に結果の結び付けを取り消してください");
        }

        // 7. 取消の行を足す。受付の状態は変えない（診察終了の後でも取り消せる。取消は下書きを作らない）。
        try
        {
            await store.InsertCancellationAsync(order, version, cause!, reason, requestId, ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex) && !retried)
        {
            // 8. ロックを通らない書き込みの道ができたときの守り。戻して1から一度だけやり直す（2で同じ結果か request-id-reused、4で already-cancelled になる）。
            await unitOfWork.RollbackAsync(ct);
            return await CancelCoreAsync(labOrderId, body, store, progress, unitOfWork, recorder, denials, retried: true, ct);
        }

        var cancelled = await store.CancellationAsync(order.Id, ct) ?? throw new InvalidOperationException("取消の行が見えません。");
        recorder.Record(new AuditEvent(AuditAction.LabOrderCancelled, AuditOutcome.Succeeded)
        {
            Patient = PatientId.From(order.PatientId),
            Target = new AuditTarget(AuditTargetType.LabOrderVersion, AuditTargetId.From(version.Id)),
        });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { labOrderId = order.Id, cancelledAt = cancelled.CancelledAt });
    }

    // ---- 受付の検査の指示の一覧（7.3節）と本日の検査（7.4節） ----

    private static List<object> ItemsJson(IEnumerable<LabItemRow> items, IReadOnlyList<ReleaseRow> releases, IReadOnlyList<LabTestRow> tests, ReleaseRow? current) =>
        items.Select(i =>
        {
            var release = releases.FirstOrDefault(r => r.Id == i.ReleaseId);
            var test = tests.FirstOrDefault(t => t.ReleaseId == i.ReleaseId && t.Code == i.Code);
            return (object)new
            {
                itemNo = (int)i.ItemNo,
                releaseId = i.ReleaseId,
                code = i.Code,
                name = i.Name,
                source = release?.Source,
                version = release?.Version,
                specimen = test?.Specimen,
                availability = current is null || i.ReleaseId != current.Id ? "not-in-current-release" : test is { Available: true } ? "ok" : "unavailable",
            };
        }).ToList();

    private static async Task<(Dictionary<Guid, LabContentRow> Contents, Dictionary<Guid, List<LabItemRow>> Items, List<ReleaseRow> Releases, List<LabTestRow> Tests, ReleaseRow? Current)>
        LoadContentsAsync(LabOrderStore store, IReadOnlyCollection<Guid> contentIds, CancellationToken ct)
    {
        var contents = (await store.ContentsAsync(contentIds, ct)).ToDictionary(c => c.Id);
        var items = await store.ItemsAsync(contentIds, ct);
        var all = items.Values.SelectMany(i => i).ToList();
        var releases = await store.ReleasesAsync(all.Select(i => i.ReleaseId).ToList(), ct);
        var tests = await store.TestsOfItemsAsync(all, ct);
        var current = await store.CurrentReleaseAsync(ct);
        return (contents, items, releases, tests, current);
    }

    private static async Task<List<(Guid LabOrderId, object Json)>> DueJsonAsync(EncounterSummary summary, LabOrderStore store, IEncounterDirectory encounters, IStaffDirectory staffDirectory, CancellationToken ct)
    {
        if (summary.Status == EncounterStatus.Cancelled)
        {
            return [];
        }

        // 前回の受診日は受付一覧と同じ定義（Reception の1か所）を使う。
        var previous = await encounters.GetPreviousServiceDateAsync(summary.EncounterId, ct);
        var due = await store.DueAsync([new EncounterOrderStateQuery(summary.EncounterId, summary.PatientId, summary.ServiceDate, previous)], ct);
        if (due.Count == 0)
        {
            return [];
        }

        var loaded = await LoadContentsAsync(store, due.Select(d => d.Version.ContentId).ToList(), ct);
        var names = await StaffRefsAsync(staffDirectory, due.Select(d => d.Version.Author), ct);
        return due.Select(d =>
        {
            var content = loaded.Contents[d.Version.ContentId];
            return (d.Order.Id, (object)new
            {
                labOrderId = d.Order.Id,
                versionId = d.Version.Id,
                orderEncounterId = d.Order.EncounterId,
                author = names(d.Version.Author),
                orderedOn = Iso(d.Order.ServiceDate),
                finalizedAt = d.Version.FinalizedAt,
                timing = content.Timing,
                scheduledOn = content.ScheduledOn is DateOnly on ? Iso(on) : null,
                destination = content.Destination,
                items = ItemsJson(loaded.Items[content.Id], loaded.Releases, loaded.Tests, loaded.Current),
                progress = nameof(LabOrderProgress.Ordered),
                // 指示した医師が今の職員か（画面が［取消にする］を出すかの補助。lab-orders-ui.md 6.1。許可は取消の 403 not-order-author）。
                authoredByMe = d.Order.Author == store.CurrentStaff.Value,
            });
        }).ToList();
    }

    private static async Task<IResult> ListAsync(
        EncounterId encounterId, string? accessReason, LabOrderStore store, IEncounterDirectory encounters, IStaffDirectory staffDirectory,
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
        var orders = await store.OrdersOfEncounterAsync(encounterId.Value, ct);
        var ids = orders.Select(o => o.Id).ToList();
        var versions = await store.CurrentVersionsOfOrdersAsync(ids, ct);
        var drafts = await store.OpenDraftsAsync(ids, ct);
        var myDrafts = drafts.Where(d => d.Author == staff).ToList();
        var cancellations = await store.CancellationsAsync(ids, ct);
        var cancelledVersions = new List<LabVersionRow>();
        foreach (var c in cancellations)
        {
            cancelledVersions.Add((await store.VersionAsync(c.CancelledVersionId, ct))!);
        }

        var loaded = await LoadContentsAsync(store,
            versions.Select(v => v.ContentId).Concat(myDrafts.Select(d => d.ContentId)).Concat(cancelledVersions.Select(v => v.ContentId)).ToList(), ct);
        var names = await StaffRefsAsync(staffDirectory,
            versions.Select(v => v.Author).Concat(drafts.Select(d => d.Author)).Concat(cancellations.Select(c => c.CancelledBy)), ct);

        var withResults = await store.OrdersWithResultsAsync(versions.Select(v => v.LabOrderId).ToList(), ct);
        object VersionJson(LabVersionRow v)
        {
            var content = loaded.Contents[v.ContentId];
            return new
            {
                labOrderId = v.LabOrderId,
                versionId = v.Id,
                versionNumber = v.VersionNumber,
                author = names(v.Author),
                finalizedAt = v.FinalizedAt,
                timing = content.Timing,
                scheduledOn = content.ScheduledOn is DateOnly on ? Iso(on) : null,
                destination = content.Destination,
                items = ItemsJson(loaded.Items[content.Id], loaded.Releases, loaded.Tests, loaded.Current),
                // 結果あり：生きている結果の結び付けがある（列に持たず読むときに決める。4.3節、lab-results-import.md 6.5）。
                progress = withResults.Contains(v.LabOrderId) ? nameof(LabOrderProgress.ResultAvailable) : nameof(LabOrderProgress.Ordered),
                // 指示した医師が今の職員か（画面の［取消にする］の出し分けの補助。lab-orders-ui.md 6節。許可は取消の 403 not-order-author）。
                authoredByMe = orders.Single(o => o.Id == v.LabOrderId).Author == staff,
            };
        }

        var finalized = versions.Select(VersionJson).ToList();
        var cancelled = cancellations.Select(c =>
        {
            var v = cancelledVersions.Single(x => x.Id == c.CancelledVersionId);
            var content = loaded.Contents[v.ContentId];
            return new
            {
                labOrderId = c.LabOrderId,
                versionId = v.Id,
                author = names(v.Author),
                finalizedAt = v.FinalizedAt,
                timing = content.Timing,
                scheduledOn = content.ScheduledOn is DateOnly on ? Iso(on) : null,
                destination = content.Destination,
                items = ItemsJson(loaded.Items[content.Id], loaded.Releases, loaded.Tests, loaded.Current),
                cause = c.Cause,
                reason = c.Reason,
                cancelledBy = names(c.CancelledBy),
                cancelledAt = c.CancelledAt,
            };
        }).ToList();
        var mine = myDrafts.Select(d =>
        {
            var content = loaded.Contents[d.ContentId];
            return new
            {
                labOrderId = d.LabOrderId,
                versionNumber = d.VersionNumber,
                revision = d.Revision,
                lastDraftedAt = d.LastDraftedAt,
                timing = content.Timing,
                scheduledOn = content.ScheduledOn is DateOnly on ? Iso(on) : null,
                destination = content.Destination,
                complete = content.Complete && loaded.Items[content.Id].Count > 0,
                items = ItemsJson(loaded.Items[content.Id], loaded.Releases, loaded.Tests, loaded.Current),
            };
        }).ToList();
        // 他人の下書きは「下書きあり（書き手）」だけ。中身・revision・時刻を返さない（処方と同じ）。
        var others = drafts.Where(d => d.Author != staff).Select(d => new { labOrderId = d.LabOrderId, author = names(d.Author) }).ToList();
        // この受付に当たる、ほかの受付で出した指示（7.4 と同じ形。この受付で出した当日の指示は finalized に出ているので除く）。
        var due = (await DueJsonAsync(summary, store, encounters, staffDirectory, ct)).Where(d => !ids.Contains(d.LabOrderId)).Select(d => d.Json).ToList();

        await unitOfWork.CommitAsync(ct); // 閲覧の記録を書いてから患者の情報を返す（ADR-0012）
        return Results.Ok(new
        {
            encounterId = summary.EncounterId.Value,
            patientId = summary.PatientId.Value,
            finalized,
            cancelled,
            myDrafts = mine,
            otherDrafts = others,
            due,
        });
    }

    private static async Task<IResult> DueAsync(
        EncounterId encounterId, string? accessReason, LabOrderStore store, IEncounterDirectory encounters, IStaffDirectory staffDirectory,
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

        var items = (await DueJsonAsync(summary, store, encounters, staffDirectory, ct)).Select(d => d.Json).ToList();
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { encounterId = summary.EncounterId.Value, patientId = summary.PatientId.Value, items });
    }
}
