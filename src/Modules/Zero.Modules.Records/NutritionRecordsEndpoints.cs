using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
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
/// 栄養指導の記録の API（#538、docs/specs/nutrition-records.md 6・7節、ADR-0053）。書く操作は入口 record.nutrition.write（管理栄養士）、読む操作は
/// record.nutrition.write.view（医師・看護師は閲）。保存・確定・訂正・取消・破棄は医師の記録と同じ手順を種類 <see cref="RecordApi.Nutrition"/> で使い、
/// 記録の種類が栄養指導でなければ 404（存在しない ID と同じ本文）。作成は依頼に結び付けるときに、ロックの下で依頼の患者を記録の受付の患者と照らす
/// （共通の【患者の照合】）。書き込みの応答と 409 は記録の中身を返さない。
/// </summary>
internal static partial class RecordsEndpoints
{
    /// <summary>未読の一覧の上限（6.7）。</summary>
    internal const int NutritionUnreadLimit = 100;

    private static void MapNutrition(IEndpointRouteBuilder api)
    {
        api.MapPost("/encounters/{encounterId}/nutrition-records", NutritionCreateAsync).RequireOperation(Operation.NutritionRecordWrite);
        api.MapGet("/encounters/{encounterId}/nutrition-records", NutritionListAsync).RequireOperation(Operation.NutritionRecordWriteView);
        api.MapPut("/nutrition-records/{recordId}/draft", NutritionSaveAsync).RequireOperation(Operation.NutritionRecordWrite);
        api.MapPost("/nutrition-records/{recordId}/finalize", NutritionFinalizeAsync).RequireOperation(Operation.NutritionRecordWrite);
        api.MapPost("/nutrition-records/{recordId}/corrections", NutritionStartCorrectionAsync).RequireOperation(Operation.NutritionRecordWrite);
        api.MapPost("/nutrition-records/{recordId}/void", NutritionVoidAsync).RequireOperation(Operation.NutritionRecordWrite);
        api.MapPost("/nutrition-records/{recordId}/discard", NutritionDiscardAsync).RequireOperation(Operation.NutritionRecordWrite);
        api.MapGet("/nutrition-records/unread", NutritionUnreadAsync).RequireOperation(Operation.NutritionRecordWriteView);
        // 左の列の件数。自動の読み直しから呼ぶので無操作の時刻を進めず、患者の情報を返さないので閲覧の記録も積まない（6.7、#1126 の A4）。
        api.MapGet("/nutrition-records/unread/count", NutritionUnreadCountAsync).RequireOperation(Operation.NutritionRecordWriteView)
            .WithMetadata(DoesNotExtendSessionMetadata.Instance);
        api.MapPost("/nutrition-records/{recordId}/reads", NutritionMarkReadAsync).RequireOperation(Operation.NutritionRecordWriteView);
        api.MapPost("/nutrition-records/{recordId}/void-acknowledgements", NutritionAckVoidAsync).RequireOperation(Operation.NutritionRecordWriteView);
    }

    // ---- 共通 ----

    private static readonly JsonSerializerOptions NutritionJson = new(JsonSerializerDefaults.Web);

    /// <summary>指導の時間（分）：null か 1〜600 の整数。整数でなければ入力の誤り、範囲の外なら out-of-range（6.2）。</summary>
    private static (short? Minutes, bool OutOfRange) ReadGuidanceMinutes(RequestBody input)
    {
        if (input.Element("guidanceMinutes") is not { } value)
        {
            return (null, false);
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var minutes))
        {
            input.Errors["guidanceMinutes"] = ["指導の時間は分の整数で入れてください"];
            return (null, false);
        }

        return minutes is >= 1 and <= 600 ? ((short)minutes, false) : (null, true);
    }

    /// <summary>指導の形：null か individual・group（6.2）。</summary>
    private static string? ReadGuidanceForm(RequestBody input)
    {
        var form = input.String("guidanceForm", "指導の形の指定が正しくありません");
        if (form is not null && !RecordCodes.GuidanceForms.Contains(form))
        {
            input.Errors["guidanceForm"] = ["指導の形の指定が正しくありません"];
            return null;
        }

        return form;
    }

    /// <summary>依頼の表示（依頼のない記録は null。画面は「依頼なし」と出す。7.2・7.4）。</summary>
    private static JsonObject? NutritionRequestJson(
        ClinicalRecordRow record, IReadOnlyDictionary<NutritionRequestRef, DateTimeOffset> requestDates, Func<StaffId, object> names) =>
        record.NutritionRequestId is { } request && record.NutritionRequestedBy is { } by
            ? new JsonObject
            {
                ["nutritionRequestId"] = request.Value,
                ["requestedBy"] = JsonSerializer.SerializeToNode(names(by), NutritionJson),
                // 依頼の確定の日時（同じ医師の依頼が2つある患者で見分ける）。引けなければ null にし、例外にしない（7.7）。
                ["finalizedAt"] = requestDates.TryGetValue(request, out var at) ? JsonSerializer.SerializeToNode(at, NutritionJson) : null,
            }
            : null;

    /// <summary>記録の結び付いた依頼の確定の日時を、応答の記録の分をまとめて1回で読む（7.7）。結び付いた記録がなければ読まない。</summary>
    private static async Task<IReadOnlyDictionary<NutritionRequestRef, DateTimeOffset>> NutritionRequestDatesAsync(
        INutritionRequestLinks links, IEnumerable<ClinicalRecordRow> records, CancellationToken ct)
    {
        var refs = records.Where(r => r.NutritionRequestId is not null).Select(r => r.NutritionRequestId!.Value).Distinct().ToList();
        return refs.Count == 0 ? new Dictionary<NutritionRequestRef, DateTimeOffset>() : await links.GetFinalizedAtAsync(refs, ct);
    }

    /// <summary>時系列の栄養指導の行に、読んだ職員の読みの状態を足す（7.4、#1126 の A6）。ほかの種類の行には項目を足さない。</summary>
    private static object WithNutritionReadState(object row, NutritionRecordReadState? state)
    {
        if (row is JsonObject json)
        {
            json["readStateForViewer"] = state is { } s ? NutritionRecordReadStateCodes.Of(s) : null;
        }

        return row;
    }

    /// <summary>栄養指導の記録の行に、時間・形・依頼を足す（医師の記録の行は変えない。7.4）。</summary>
    private static object WithNutritionFields(
        ClinicalRecordRow record, short? minutes, string? form, IReadOnlyDictionary<NutritionRequestRef, DateTimeOffset> requestDates, Func<StaffId, object> names, object row)
    {
        if (record.RecordType != RecordCodes.NutritionGuidance)
        {
            return row;
        }

        var json = JsonSerializer.SerializeToNode(row, NutritionJson)!.AsObject();
        json["guidanceMinutes"] = minutes;
        json["guidanceForm"] = form;
        json["nutritionRequest"] = NutritionRequestJson(record, requestDates, names);
        return json;
    }

    /// <summary>版の一覧・中身の栄養指導の項目（7.4）。読んだ職員が依頼した医師なら readStateForViewer と、その職員が既読にした版の ID の一覧。</summary>
    private static async Task<JsonObject> NutritionVersionsExtrasAsync(
        object result, ClinicalRecordRow record, RecordVersionRow? one, RecordStore store, NutritionRecordStore nutrition, INutritionRequestLinks links,
        Func<StaffId, object> names, CancellationToken ct)
    {
        var json = JsonSerializer.SerializeToNode(result, NutritionJson)!.AsObject();
        json["nutritionRequest"] = NutritionRequestJson(record, await NutritionRequestDatesAsync(links, [record], ct), names);
        if (one is not null)
        {
            json["guidanceMinutes"] = one.GuidanceMinutes;
            json["guidanceForm"] = one.GuidanceForm;
        }

        var viewer = store.CurrentStaff;
        if (record.NutritionRequestedBy == viewer)
        {
            var states = await nutrition.ReadStatesAsync([record.Id], viewer, ct);
            json["readStateForViewer"] = states.TryGetValue(record.Id, out var state) ? NutritionRecordReadStateCodes.Of(state) : null;
            var readVersions = await store.Db.NutritionReads.AsNoTracking().Where(x => x.RecordId == record.Id && x.ReadBy == viewer)
                .Select(x => x.VersionId).ToListAsync(ct);
            json["readVersionIds"] = new JsonArray(readVersions.Select(v => (JsonNode?)JsonValue.Create(v.Value)).ToArray());
        }
        else
        {
            json["readStateForViewer"] = null;
        }

        return json;
    }

    /// <summary>取り違えの未遂などの拒否を、新しいトランザクションで記録して応答を返す（開いていたトランザクションは取り消される。8節）。</summary>
    private static async Task<IResult> DenyNutritionAsync(IAuditRecorder recorder, AuditAction action, PatientId patient, AuditTarget target, IResult result)
    {
        using var timeout = new CancellationTokenSource(DenialRecordTimeout);
        await recorder.RecordFailureAsync(new AuditEvent(action, AuditOutcome.Denied) { Patient = patient, Target = target }, timeout.Token);
        return result;
    }

    private static IResult NutritionRequestNotFound() =>
        Problem(StatusCodes.Status404NotFound, "nutrition-request-not-found", "栄養指導の依頼が見つかりません");

    // ---- 作成（6.1） ----

    private static Task<IResult> NutritionCreateAsync(
        EncounterId encounterId, JsonElement body, HttpContext context, RecordStore store, IEncounterProgress progress, IEncounterDirectory encounters,
        INutritionRequestLinks links, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct) =>
        NutritionCreateCoreAsync(encounterId, body, context, store, progress, encounters, links, unitOfWork, recorder, retried: false, ct);

    private static async Task<IResult> NutritionCreateCoreAsync(
        EncounterId encounterId, JsonElement body, HttpContext context, RecordStore store, IEncounterProgress progress, IEncounterDirectory encounters,
        INutritionRequestLinks links, IUnitOfWork unitOfWork, IAuditRecorder recorder, bool retried, CancellationToken ct)
    {
        var now = await store.NowAsync(ct);
        var input = RequestBody.Read(body, "requestId", "patientId", "nutritionRequestId");
        var requestId = ReadRequestId(input);
        var patient = ReadPatientId(input);
        NutritionRequestRef? request = null;
        if (input.Has("nutritionRequestId"))
        {
            if (NutritionRequestRef.TryParse(input.String("nutritionRequestId", "依頼の指定が正しくありません"), out var parsed))
            {
                request = parsed;
            }
            else
            {
                input.Errors.TryAdd("nutritionRequestId", ["依頼の指定が正しくありません"]);
            }
        }

        if (input.ErrorResult() is { } invalid || patient is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        // 1. 依頼の受付を読む（ロックなし。ロックの順を決めるためだけ。見えなければ 404。別の医療機関の依頼も同じ本文）。
        EncounterId? requestEncounter = null;
        if (request is { } r1)
        {
            if (await links.GetAsync(r1, ct) is not { } first)
            {
                await unitOfWork.RollbackAsync(ct);
                return NutritionRequestNotFound();
            }

            requestEncounter = first.Encounter;
        }

        // 2. パスの受付と依頼の受付を、EncounterId の小さい順にロックする（同じ受付なら1回。2つの作成が逆の順で待ち合わないように。3.2、ADR-0053 の決定2）。
        LockedEncounter? locked;
        if (requestEncounter is { } other && other != encounterId)
        {
            var pathFirst = string.CompareOrdinal(encounterId.Value.ToString("D"), other.Value.ToString("D")) < 0;
            var a = await progress.LockAsync(pathFirst ? encounterId : other, ct);
            var b = await progress.LockAsync(pathFirst ? other : encounterId, ct);
            locked = pathFirst ? a : b;
            var otherLocked = pathFirst ? b : a;
            if (locked is null)
            {
                await unitOfWork.RollbackAsync(ct);
                return NotFoundResults.NotFound();
            }

            if (otherLocked is null)
            {
                await unitOfWork.RollbackAsync(ct);
                return NutritionRequestNotFound();
            }
        }
        else
        {
            locked = await progress.LockAsync(encounterId, ct);
            if (locked is null)
            {
                await unitOfWork.RollbackAsync(ct);
                return NotFoundResults.NotFound();
            }
        }

        // 3. パスの受付の患者と本文の患者を照らす（6.0）。何も書かず、拒否を記録に残す（取り違えの未遂）。
        if (locked.PatientId != patient.Value)
        {
            await unitOfWork.RollbackAsync(ct);
            return await DenyNutritionAsync(recorder, AuditAction.RecordDraftCreated, locked.PatientId,
                new AuditTarget(AuditTargetType.Encounter, AuditTargetId.From(encounterId.Value)), ContextMismatch()); // 記録はまだないので、対象はパスの受付
        }

        // 4. 同じ職員の同じ requestId：受付・患者・種類・依頼がすべて同じなら1回目の記録を 200 で返す。違えば 409（前の記録・依頼を返さない）。
        var staff = store.CurrentStaff;
        var existing = await store.Db.Records.AsNoTracking().SingleOrDefaultAsync(r => r.Author == staff && r.CreateRequestId == requestId, ct);
        if (existing is not null)
        {
            var same = existing.EncounterId == encounterId && existing.PatientId == patient.Value && existing.RecordType == RecordCodes.NutritionGuidance
                && existing.NutritionRequestId == request;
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

        if (locked.Status == EncounterStatus.Cancelled)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "encounter-cancelled", "取り消された受付です");
        }

        // 5. 依頼があれば、ロックの下で読み直して照らす（1で読んだ値は使わない。3.2 の「照らすこと」の2〜6）。
        StaffId? requestedBy = null;
        if (request is { } r2)
        {
            var link = await links.GetAsync(r2, ct);
            if (link is null)
            {
                await unitOfWork.RollbackAsync(ct);
                return NutritionRequestNotFound();
            }

            if (link.Patient != locked.PatientId)
            {
                // 別の患者の依頼に結び付けようとした（共通の【患者の照合】。取り違えの未遂）。何も書かず、拒否を記録に残す。本文に依頼の患者を入れない。
                await unitOfWork.RollbackAsync(ct);
                return await DenyNutritionAsync(recorder, AuditAction.RecordDraftCreated, locked.PatientId,
                    new AuditTarget(AuditTargetType.NutritionRequest, AuditTargetId.From(r2.Value)),
                    Problem(StatusCodes.Status409Conflict, "nutrition-request-patient-mismatch", "選んだ依頼は、この受付の患者の依頼ではありません"));
            }

            IResult? refused = !link.HasCurrentVersion
                ? Problem(StatusCodes.Status409Conflict, "nutrition-request-not-finalized", "確定していない依頼には結び付けられません")
                : link.Cancelled
                    ? Problem(StatusCodes.Status409Conflict, "nutrition-request-cancelled", "取消した依頼には結び付けられません")
                    : !link.Accepted
                        ? Problem(StatusCodes.Status409Conflict, "nutrition-request-not-accepted", "受け付けていない依頼には結び付けられません")
                        : null;
            if (refused is null)
            {
                var summary = await encounters.GetAsync(encounterId, ct) ?? throw new InvalidOperationException("ロックの下で受付が見えなくなりました。");
                if (link.ServiceDate > summary.ServiceDate)
                {
                    refused = Problem(StatusCodes.Status409Conflict, "nutrition-request-after-guidance", "指導より後の日に出た依頼には結び付けられません");
                }
            }

            if (refused is not null)
            {
                await unitOfWork.RollbackAsync(ct);
                return refused;
            }

            // 受け付けの時刻が、このトランザクションの始まり（記録の created_at になる now）より後：同時に送られ、受け付けが先に依頼の受付のロックを取った。
            // このまま作ると created_at が accepted_at より前になり、取り込みの orders.nutrition_record_before_acceptance が正しいデータを拒む（PR #926 のコード M1）。
            // 受け付けはコミット済みなので、新しいトランザクションで一度だけやり直す（やり直しの now は受け付けの後になる）。
            if (link.AcceptedAt is { } acceptedAt && acceptedAt > now)
            {
                if (retried)
                {
                    // やり直しは、受け付けのコミットの後に始まるので起きない。起きたら何も書かずに止める。
                    throw new InvalidOperationException("やり直した作成の始まりが、依頼の受け付けより前でした（起きないはずの順）。");
                }

                store.Db.ChangeTracker.Clear();
                await unitOfWork.RollbackAsync(ct);
                return await NutritionCreateCoreAsync(encounterId, body, context, store, progress, encounters, links, unitOfWork, recorder, retried: true, ct);
            }

            requestedBy = link.RequestedBy;
        }

        // 6. 同じ職員・同じ受付・同じ種類の確定していない記録があれば 409。
        var open = await (from r in store.Db.Records.AsNoTracking()
                          join d in store.LiveDrafts on r.Id equals d.RecordId
                          where r.EncounterId == encounterId && r.Author == staff && r.RecordType == RecordCodes.NutritionGuidance
                          orderby r.CreatedAt, r.Id
                          select r.Id).FirstOrDefaultAsync(ct);
        if (open != default)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "open-draft-exists", "この受付には、確定していないあなたの栄養指導の記録があります", new() { ["recordId"] = open.Value });
        }

        // 7. 記録と版1の下書き（4欄は空、時間・形は NULL、指導の日時は今の時刻。ソフトは中身を何も入れない。4.4）。受付の状態は変えない。
        var record = new ClinicalRecordRow
        {
            Id = RecordId.New(),
            PatientId = patient.Value,
            RecordContext = RecordCodes.EncounterContext,
            EncounterId = encounterId,
            RecordType = RecordCodes.NutritionGuidance,
            Author = staff,
            CreatedAt = now,
            CreateRequestId = requestId,
            NutritionRequestId = request,
            NutritionRequestedBy = requestedBy,
        };
        store.Db.Records.Add(record);
        store.Db.Drafts.Add(new RecordDraftRow
        {
            RecordId = record.Id,
            VersionNumber = 1,
            PatientId = patient.Value,
            Author = staff,
            Subjective = string.Empty,
            Objective = string.Empty,
            Assessment = string.Empty,
            Plan = string.Empty,
            ClinicalAt = now,
            GuidanceMinutes = null,
            GuidanceForm = null,
            Revision = 1,
            LastDraftedAt = now,
        });
        try
        {
            await store.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex) && !retried)
        {
            // 同じ requestId を別の受付で同時に送った。やり直して同じ鍵の結果を読み直す。
            store.Db.ChangeTracker.Clear();
            await unitOfWork.RollbackAsync(ct);
            return await NutritionCreateCoreAsync(encounterId, body, context, store, progress, encounters, links, unitOfWork, recorder, retried: true, ct);
        }

        // 8. 監査（対象は記録。依頼は記録の行から辿れる）。
        recorder.Record(new AuditEvent(AuditAction.RecordDraftCreated, AuditOutcome.Succeeded)
        {
            Patient = record.PatientId,
            Target = new AuditTarget(AuditTargetType.ClinicalRecord, AuditTargetId.From(record.Id.Value)),
        });
        await unitOfWork.CommitAsync(ct);
        context.Response.Headers.Location = $"/api/encounters/{encounterId}/nutrition-records";
        return Results.Json(new { recordId = record.Id.Value, revision = 1 }, statusCode: StatusCodes.Status201Created);
    }

    // ---- 保存・確定・訂正・取消・破棄（6.2〜6.4。医師の記録と同じ手順を種類 Nutrition で） ----

    private static Task<IResult> NutritionSaveAsync(
        RecordId recordId, JsonElement body, RecordStore store, QuotationStore quotations, IEncounterDirectory encounters, IStaffDirectory staffDirectory,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct) =>
        SaveCoreAsync(RecordApi.Nutrition, recordId, body, store, quotations, encounters, staffDirectory, unitOfWork, recorder, ct);

    private static Task<IResult> NutritionFinalizeAsync(
        RecordId recordId, JsonElement body, RecordStore store, QuotationStore quotations, IEncounterProgress progress, IEncounterDirectory encounters,
        IPatientDirectory patients, IEncounterOpenOrderDrafts orderDrafts, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct) =>
        FinalizeCoreAsync(RecordApi.Nutrition, recordId, body, store, quotations, progress, encounters, patients, orderDrafts, unitOfWork, recorder, retried: false, ct);

    private static Task<IResult> NutritionStartCorrectionAsync(
        RecordId recordId, JsonElement body, RecordStore store, QuotationStore quotations, IEncounterProgress progress, IUnitOfWork unitOfWork,
        IAuditRecorder recorder, CancellationToken ct) =>
        StartCorrectionCoreAsync(RecordApi.Nutrition, recordId, body, store, quotations, progress, unitOfWork, recorder, ct);

    private static Task<IResult> NutritionVoidAsync(
        RecordId recordId, JsonElement body, RecordStore store, IEncounterProgress progress, IEncounterDirectory encounters, IStaffDirectory staffDirectory,
        IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct) =>
        VoidCoreAsync(RecordApi.Nutrition, recordId, body, store, progress, encounters, staffDirectory, unitOfWork, recorder, ct);

    private static Task<IResult> NutritionDiscardAsync(
        RecordId recordId, JsonElement body, RecordStore store, IEncounterProgress progress, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct) =>
        DiscardCoreAsync(RecordApi.Nutrition, recordId, body, store, progress, unitOfWork, recorder, ct);

    // ---- 受付ごとの栄養指導の記録（7.2） ----

    private static async Task<IResult> NutritionListAsync(
        EncounterId encounterId, string? accessReason, RecordStore store, IEncounterDirectory encounters, IStaffDirectory staffDirectory,
        IPatientAccessAudit access, INutritionRequestLinks links, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var now = await store.NowAsync(ct);
        var summary = await encounters.GetAsync(encounterId, ct);
        if (summary is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        // 患者の情報を返すので、読む前に閲覧の記録を積む（対象は受付の記録。7.2）。
        var hasVisitToday = summary.ServiceDate == RecordStore.ServiceDateOf(now) && summary.Status != EncounterStatus.Cancelled;
        switch (await access.OpenAsync(summary.PatientId, hasVisitToday, accessReason, ct))
        {
            case PatientOpenDecision.ReasonRequired:
                return Problem(StatusCodes.Status403Forbidden, "access-reason-required", "開く理由を選んでください");
            case PatientOpenDecision.InvalidReason:
                await unitOfWork.RollbackAsync(ct);
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["accessReason"] = ["開く理由の指定が正しくありません"] });
        }

        var staff = store.CurrentStaff;
        var records = await store.Db.Records.AsNoTracking()
            .Where(r => r.EncounterId == encounterId && r.RecordType == RecordCodes.NutritionGuidance)
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync(ct);
        var ids = records.Select(r => r.Id).ToList();
        var versions = await store.Db.Versions.AsNoTracking().Where(v => ids.Contains(v.RecordId)).ToListAsync(ct);
        var drafts = await store.LiveDrafts.Where(d => ids.Contains(d.RecordId)).ToListAsync(ct);
        var voidings = await store.Db.Voidings.AsNoTracking().Where(x => ids.Contains(x.RecordId)).ToListAsync(ct);
        var names = await StaffRefsAsync(staffDirectory, records.Select(r => r.Author).Concat(drafts.Select(d => d.Author))
            .Concat(versions.SelectMany(v => new[] { v.Author, v.FinalizedBy })).Concat(voidings.Select(x => x.VoidedBy))
            .Concat(records.Where(r => r.NutritionRequestedBy is not null).Select(r => r.NutritionRequestedBy!.Value)).Append(summary.AttendingPhysician), ct);
        var requestDates = await NutritionRequestDatesAsync(links, records, ct);

        var finalizedVersions = new List<object>();
        var myDrafts = new List<object>();
        var otherDrafts = new List<object>();
        foreach (var record in records)
        {
            if (versions.Where(v => v.RecordId == record.Id).MaxBy(v => v.VersionNumber) is { } v)
            {
                finalizedVersions.Add(WithNutritionFields(record, v.GuidanceMinutes, v.GuidanceForm, requestDates, names, new
                {
                    recordId = record.Id.Value,
                    versionId = v.Id.Value,
                    versionNumber = v.VersionNumber,
                    author = names(v.Author),
                    // 書き手が今の職員か（画面が［訂正する］［取消にする］を出すかの補助。表示名では同じ氏名の職員と見分けられない。許可は書き込みの口が決める）。
                    authoredByMe = record.Author == staff,
                    finalizedAt = v.FinalizedAt,
                    finalizedBy = names(v.FinalizedBy),
                    clinicalAt = v.ClinicalAt,
                    lastDraftedAt = v.LastDraftedAt,
                    subjective = v.Subjective,
                    objective = v.Objective,
                    assessment = v.Assessment,
                    plan = v.Plan,
                    voiding = VoidingJson(voidings.SingleOrDefault(x => x.RecordId == record.Id), names),
                }));
            }

            foreach (var d in drafts.Where(d => d.RecordId == record.Id).OrderBy(d => d.VersionNumber))
            {
                if (d.Author == staff)
                {
                    myDrafts.Add(WithNutritionFields(record, d.GuidanceMinutes, d.GuidanceForm, requestDates, names, new
                    {
                        recordId = record.Id.Value,
                        versionNumber = d.VersionNumber,
                        attemptNumber = (int)d.AttemptNumber,
                        revision = d.Revision,
                        author = names(d.Author),
                        clinicalAt = d.ClinicalAt,
                        clinicalAtOutsideServiceDate = RecordStore.ServiceDateOf(d.ClinicalAt) != summary.ServiceDate,
                        // 版1を書き始めた日時（記録の作成の時刻）。訂正を書き始めた日時は DB にないので null（7.7）。
                        draftStartedAt = d.VersionNumber == 1 ? record.CreatedAt : (DateTimeOffset?)null,
                        lastDraftedAt = d.LastDraftedAt,
                        subjective = d.Subjective,
                        objective = d.Objective,
                        assessment = d.Assessment,
                        plan = d.Plan,
                        baseVersionId = d.BaseVersionId?.Value,
                        correctionReason = d.CorrectionReason,
                    }));
                }
                else
                {
                    // 他人の下書きは「下書きあり（書き手）」だけ。中身・revision・時刻を返さない（REQ-302 の4）。
                    otherDrafts.Add(new { recordId = record.Id.Value, author = names(d.Author) });
                }
            }
        }

        await unitOfWork.CommitAsync(ct); // 閲覧の記録を書いてから患者の情報を返す（ADR-0012）
        return Results.Ok(new
        {
            encounterId = summary.EncounterId.Value,
            patientId = summary.PatientId.Value,
            serverNow = now,
            encounter = NutritionEncounterView.Of(summary, names(summary.AttendingPhysician)),
            finalizedVersions,
            myDrafts,
            otherDrafts,
        });
    }

    // ---- 未読の一覧（6.7） ----

    private static string SexCodeOf(Sex sex) => sex switch
    {
        Sex.Male => "male",
        Sex.Female => "female",
        Sex.Other => "other",
        _ => "unknown",
    };

    private static async Task<IResult> NutritionUnreadAsync(
        RecordStore store, NutritionRecordStore nutrition, IPatientDirectory patients, IStaffDirectory staffDirectory, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        CancellationToken ct)
    {
        var today = RecordStore.ServiceDateOf(await store.NowAsync(ct));
        var staff = store.CurrentStaff;
        // 範囲は今の職員が依頼した医師である記録だけ（依頼した医師でない職員は空）。中身を返さないので閲覧の記録（OpenAsync）は呼ばない（6.7）。
        // 識別情報を返すので、一覧を読んだ記録（患者IDなし）を1件残す（patients.md 5節の表の行。記録をコミットできなければ一覧を返さない）。
        var states = await nutrition.UnreadForAsync(staff, ct);
        var ids = states.Keys.ToList();
        var records = await store.Db.Records.AsNoTracking().Where(r => ids.Contains(r.Id)).ToListAsync(ct);
        var versions = await store.Db.Versions.AsNoTracking().Where(v => ids.Contains(v.RecordId)).ToListAsync(ct);
        var voidings = await store.Db.Voidings.AsNoTracking().Where(x => ids.Contains(x.RecordId)).ToListAsync(ct);
        var rows = records
            .Select(r => (Record: r, Latest: versions.Where(v => v.RecordId == r.Id).MaxBy(v => v.VersionNumber)!))
            .OrderByDescending(x => x.Latest.FinalizedAt).ThenBy(x => x.Record.Id.Value)
            .ToList();
        var truncated = rows.Count > NutritionUnreadLimit;
        rows = rows.Take(NutritionUnreadLimit).ToList();

        // 行の患者は、その行の記録の患者（records.clinical_record.patient_id）の今の基本情報の版から引く（HZ-010。依頼の受付から引かない）。
        var banners = await patients.GetBannersAsync(rows.Select(x => x.Record.PatientId).Distinct().ToList(), ct);
        var names = await StaffRefsAsync(staffDirectory, rows.Select(x => x.Latest.Author), ct);
        var items = rows.Select(x =>
        {
            var banner = banners.TryGetValue(x.Record.PatientId, out var b) ? b : throw new InvalidOperationException("記録の患者の識別情報を読めませんでした。");
            var voiding = voidings.SingleOrDefault(v => v.RecordId == x.Record.Id);
            return new
            {
                recordId = x.Record.Id.Value,
                patient = new
                {
                    patientId = x.Record.PatientId.Value,
                    patientNumber = banner.PatientNumber.ToString(),
                    name = banner.Name,
                    nameKana = banner.NameKana,
                    birthDate = banner.BirthDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    age = PatientAge.On(banner.BirthDate, today),
                    sex = SexCodeOf(banner.Sex),
                    hasSameKana = banner.HasSameKana,
                },
                nutritionRequestId = x.Record.NutritionRequestId?.Value,
                state = NutritionRecordReadStateCodes.Of(states[x.Record.Id]),
                versionId = x.Latest.Id.Value,
                versionNumber = x.Latest.VersionNumber,
                author = names(x.Latest.Author),
                finalizedAt = x.Latest.FinalizedAt,
                clinicalAt = x.Latest.ClinicalAt,
                guidanceMinutes = x.Latest.GuidanceMinutes,
                guidanceForm = x.Latest.GuidanceForm,
                voidedAt = voiding?.VoidedAt,
            };
        }).ToList();
        recorder.Record(new AuditEvent(AuditAction.RecordNutritionUnreadViewed, AuditOutcome.Succeeded));
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { items, truncated });
    }

    /// <summary>未読の件数だけ（6.7 の最後、#1126 の A4）。一覧と同じ集まりを数え、一覧の上限では切らない。依頼した医師でない職員は 0。</summary>
    private static async Task<IResult> NutritionUnreadCountAsync(RecordStore store, NutritionRecordStore nutrition, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var count = (await nutrition.UnreadForAsync(store.CurrentStaff, ct)).Count;
        await unitOfWork.RollbackAsync(ct); // 何も書かない
        return Results.Ok(new { count });
    }

    // ---- 既読と取消の確かめ（6.6） ----

    private static IResult NotRequestingPhysician() =>
        Problem(StatusCodes.Status403Forbidden, "not-requesting-physician", "依頼した医師だけが「読んだ」にできます");

    private static Task<IResult> NutritionMarkReadAsync(
        RecordId recordId, JsonElement body, RecordStore store, NutritionRecordStore nutrition, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct) =>
        NutritionMarkReadCoreAsync(recordId, body, store, nutrition, unitOfWork, recorder, retried: false, ct);

    private static async Task<IResult> NutritionMarkReadCoreAsync(
        RecordId recordId, JsonElement body, RecordStore store, NutritionRecordStore nutrition, IUnitOfWork unitOfWork, IAuditRecorder recorder, bool retried,
        CancellationToken ct)
    {
        // 1. 記録を読む（見えなければ・種類が栄養指導でなければ 404）。本文の患者と照らす（受付をまたぐ一覧から開くので受付は求めない。6.0）。
        await store.NowAsync(ct);
        var record = await store.Db.Records.AsNoTracking().SingleOrDefaultAsync(r => r.Id == recordId, ct);
        if (record is null || !RecordApi.Nutrition.Owns(record))
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "versionId");
        var requestId = ReadRequestId(input);
        var patient = ReadPatientId(input);
        var versionId = ReadVersionId(input, "versionId");
        if (input.ErrorResult() is { } invalid || patient is null || versionId is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (record.PatientId != patient.Value)
        {
            // 別の患者の行から送った（取り違えの未遂）。何も書かず、拒否を記録に残す（6.0・8節）。
            await unitOfWork.RollbackAsync(ct);
            return await DenyNutritionAsync(recorder, AuditAction.RecordNutritionReadMarked, record.PatientId,
                new AuditTarget(AuditTargetType.ClinicalRecord, AuditTargetId.From(record.Id.Value)), ContextMismatch());
        }

        // 2. 冪等キー：同じ職員・同じ requestId の既読があれば、記録・患者・版が同じなら同じ結果、違えば 409。
        var staff = store.CurrentStaff;
        var done = await store.Db.NutritionReads.AsNoTracking().SingleOrDefaultAsync(x => x.ReadBy == staff && x.ReadRequestId == requestId, ct);
        if (done is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return done.RecordId == record.Id && done.PatientId == record.PatientId && done.VersionId == versionId.Value
                ? Results.Ok(new { recordId = record.Id.Value, versionId = done.VersionId.Value, readAt = done.ReadAt, state = "read" })
                : Problem(StatusCodes.Status409Conflict, "request-id-reused", "この要求は既に別の内容で受け付けています");
        }

        // 3. 依頼した医師でなければ 403（依頼のない記録も同じ。拒否の記録）。
        if (record.NutritionRequestedBy != staff)
        {
            await unitOfWork.RollbackAsync(ct);
            return await DenyNutritionAsync(recorder, AuditAction.RecordNutritionReadMarked, record.PatientId,
                new AuditTarget(AuditTargetType.ClinicalRecord, AuditTargetId.From(record.Id.Value)), NotRequestingPhysician());
        }

        // 4. 取消した記録は「読んだ」にしない（取消の確かめを使う）。
        if (await store.VoidingOfAsync(record.Id, ct) is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return RecordVoided();
        }

        // 5. 今の確定版でなければ 409（医師が古い版を読んで「読んだ」にしない）。
        var latest = await store.Db.Versions.AsNoTracking().Where(v => v.RecordId == record.Id).OrderByDescending(v => v.VersionNumber).FirstOrDefaultAsync(ct);
        if (latest is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "record-not-finalized", "確定していない記録は「読んだ」にできません");
        }

        if (latest.Id != versionId.Value)
        {
            await unitOfWork.RollbackAsync(ct);
            return VersionNotLatest(latest.Id);
        }

        // 6. 同じ版の既読があれば前の結果（行を足さない）。なければ足す。
        var previous = await store.Db.NutritionReads.AsNoTracking().SingleOrDefaultAsync(x => x.VersionId == latest.Id && x.ReadBy == staff, ct);
        if (previous is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(new { recordId = record.Id.Value, versionId = previous.VersionId.Value, readAt = previous.ReadAt, state = "read" });
        }

        var now = await store.NowAsync(ct);
        store.Db.NutritionReads.Add(new NutritionRecordReadRow
        {
            VersionId = latest.Id,
            ReadBy = staff,
            RecordId = record.Id,
            VersionNumber = latest.VersionNumber,
            PatientId = record.PatientId,
            ReadAt = now,
            ReadRequestId = requestId,
        });
        try
        {
            await store.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex) && !retried)
        {
            // 7. 同じ版・同じ requestId を同時に送った。新しいトランザクションで2からやり直す。
            store.Db.ChangeTracker.Clear();
            await unitOfWork.RollbackAsync(ct);
            return await NutritionMarkReadCoreAsync(recordId, body, store, nutrition, unitOfWork, recorder, retried: true, ct);
        }

        recorder.Record(new AuditEvent(AuditAction.RecordNutritionReadMarked, AuditOutcome.Succeeded)
        {
            Patient = record.PatientId,
            Target = new AuditTarget(AuditTargetType.RecordVersion, AuditTargetId.From(latest.Id.Value)),
        });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { recordId = record.Id.Value, versionId = latest.Id.Value, readAt = now, state = "read" });
    }

    private static Task<IResult> NutritionAckVoidAsync(
        RecordId recordId, JsonElement body, RecordStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct) =>
        NutritionAckVoidCoreAsync(recordId, body, store, unitOfWork, recorder, retried: false, ct);

    private static async Task<IResult> NutritionAckVoidCoreAsync(
        RecordId recordId, JsonElement body, RecordStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder, bool retried, CancellationToken ct)
    {
        await store.NowAsync(ct);
        var record = await store.Db.Records.AsNoTracking().SingleOrDefaultAsync(r => r.Id == recordId, ct);
        if (record is null || !RecordApi.Nutrition.Owns(record))
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId");
        var requestId = ReadRequestId(input);
        var patient = ReadPatientId(input);
        if (input.ErrorResult() is { } invalid || patient is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (record.PatientId != patient.Value)
        {
            // 別の患者の行から送った（取り違えの未遂）。何も書かず、拒否を記録に残す（6.0・8節）。
            await unitOfWork.RollbackAsync(ct);
            return await DenyNutritionAsync(recorder, AuditAction.RecordNutritionVoidAcknowledged, record.PatientId,
                new AuditTarget(AuditTargetType.ClinicalRecord, AuditTargetId.From(record.Id.Value)), ContextMismatch());
        }

        var staff = store.CurrentStaff;
        var done = await store.Db.NutritionVoidAcks.AsNoTracking().SingleOrDefaultAsync(x => x.AckedBy == staff && x.AckRequestId == requestId, ct);
        if (done is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return done.RecordId == record.Id && done.PatientId == record.PatientId
                ? Results.Ok(new { recordId = record.Id.Value, ackedAt = done.AckedAt })
                : Problem(StatusCodes.Status409Conflict, "request-id-reused", "この要求は既に別の内容で受け付けています");
        }

        if (record.NutritionRequestedBy != staff)
        {
            await unitOfWork.RollbackAsync(ct);
            return await DenyNutritionAsync(recorder, AuditAction.RecordNutritionVoidAcknowledged, record.PatientId,
                new AuditTarget(AuditTargetType.ClinicalRecord, AuditTargetId.From(record.Id.Value)), NotRequestingPhysician());
        }

        if (await store.VoidingOfAsync(record.Id, ct) is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "record-not-voided", "この記録は取消されていません");
        }

        // 読む前に取消された記録には知らせを出さないので、確かめるものがない（6.6）。
        if (!await store.Db.NutritionReads.AsNoTracking().AnyAsync(x => x.RecordId == record.Id && x.ReadBy == staff, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "nothing-to-acknowledge", "読む前に取消された記録なので、確かめるものはありません");
        }

        var previous = await store.Db.NutritionVoidAcks.AsNoTracking().SingleOrDefaultAsync(x => x.RecordId == record.Id && x.AckedBy == staff, ct);
        if (previous is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(new { recordId = record.Id.Value, ackedAt = previous.AckedAt });
        }

        var now = await store.NowAsync(ct);
        store.Db.NutritionVoidAcks.Add(new NutritionRecordVoidAckRow
        {
            RecordId = record.Id,
            AckedBy = staff,
            PatientId = record.PatientId,
            AckedAt = now,
            AckRequestId = requestId,
        });
        try
        {
            await store.Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex) && !retried)
        {
            store.Db.ChangeTracker.Clear();
            await unitOfWork.RollbackAsync(ct);
            return await NutritionAckVoidCoreAsync(recordId, body, store, unitOfWork, recorder, retried: true, ct);
        }

        recorder.Record(new AuditEvent(AuditAction.RecordNutritionVoidAcknowledged, AuditOutcome.Succeeded)
        {
            Patient = record.PatientId,
            Target = new AuditTarget(AuditTargetType.ClinicalRecord, AuditTargetId.From(record.Id.Value)),
        });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { recordId = record.Id.Value, ackedAt = now });
    }
}
