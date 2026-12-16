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
/// 病名の API（docs/specs/diseases.md 6・7節）。判定の順は、認証 → 操作の権限（403。医師だけ）→ 対象の取得（404。別の医療機関の ID は存在しない ID と
/// 1バイトも違わない応答）→ 入力の検査（400）→ 照合（409 disease-context-mismatch。拒否の記録を残す）→ 送り直し → 業務の判断（409）。
/// 書き込みの本文は操作の対象の患者 patientId（変えるときは受付 encounterId も）を持ち、開いている受付と照らす（6.1節。処方・記録と同じ形）。
/// 書き込みの応答・409 は病名の中身（名前・修飾語・日付）を返さない（409 disease-duplicate は重なる病名の ID と開始日だけ。7節）。
/// 病名は受付の状態を進めない（4.4節）。症状・検査値から病名の候補を出す機能は持たない（10節）。
/// </summary>
internal static partial class DiseasesEndpoints
{
    private static readonly TimeSpan DenialRecordTimeout = TimeSpan.FromSeconds(10);

    private const int MaxQueryLength = 100;

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/order-masters/diseases", SearchDiseasesAsync).RequireOperation(Operation.OrderConfirmView);
        api.MapGet("/order-masters/disease-modifiers", SearchModifiersAsync).RequireOperation(Operation.OrderConfirmView);
        api.MapPost("/encounters/{encounterId}/diseases", AddAsync).RequireOperation(Operation.OrderConfirm);
        api.MapGet("/encounters/{encounterId}/diseases", ListAsync).RequireOperation(Operation.OrderConfirmView);
        api.MapPost("/diseases/{diseaseId}/versions", ChangeAsync).RequireOperation(Operation.OrderConfirm);
        api.MapGet("/diseases/{diseaseId}/versions", HistoryAsync).RequireOperation(Operation.OrderConfirmView);
        // 取消・取消の前の読み・看護師と管理栄養士の今の病名の読み（15.5。#470）。
        api.MapPost("/diseases/{diseaseId}/cancel", CancelAsync).RequireOperation(Operation.OrderConfirm);
        api.MapGet("/diseases/{diseaseId}/cancellation-preview", PreviewAsync).RequireOperation(Operation.OrderConfirmView);
        api.MapGet("/encounters/{encounterId}/diseases/current", CurrentAsync).RequireOperation(Operation.DiseaseReadView);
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

    private static Guid ReadRequestId(RequestBody input)
    {
        if (Guid.TryParse(input.String("requestId", "要求の識別子が正しくありません"), out var requestId) && requestId != Guid.Empty)
        {
            return requestId;
        }

        input.Errors["requestId"] = ["要求の識別子が正しくありません"];
        return Guid.Empty;
    }

    /// <summary>確かめた重なる病名の ID（任意。病名の ID の配列）。</summary>
    private static HashSet<Guid> ReadAcknowledged(RequestBody input)
    {
        var result = new HashSet<Guid>();
        if (input.Element("acknowledgedDuplicateOf") is not { } element)
        {
            return result;
        }

        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() > 100)
        {
            input.Errors["acknowledgedDuplicateOf"] = ["確かめた病名の指定が正しくありません"];
            return result;
        }

        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !DiseaseId.TryParse(item.GetString(), out var id))
            {
                input.Errors["acknowledgedDuplicateOf"] = ["確かめた病名の指定が正しくありません"];
                return result;
            }

            result.Add(id.Value);
        }

        return result;
    }

    /// <summary>
    /// 取り違えの未遂（本文の患者・受付・前提の版が、受付・病名と合わない）を、開いていたトランザクションを取り消した後の新しいトランザクションで、
    /// 拒否の記録（access.authorization_denial）と監査（disease.context_mismatch、denied）に残す（8節）。患者は受付・病名の行の値（本文の値ではない）。
    /// 監査の action は成功の disease.added・disease.version_finalized と分ける（成功の記録の数に未遂が混ざらないように）。
    /// </summary>
    private static async Task<IResult> ContextMismatchAsync(
        IUnitOfWork unitOfWork, IAuthorizationDenialLog denials, IAuditRecorder recorder, PatientId patient, AuditTarget? target)
    {
        using (var timeout = new CancellationTokenSource(DenialRecordTimeout))
        {
            await unitOfWork.RollbackAsync(timeout.Token);
            await unitOfWork.BeginAsync(timeout.Token);
            await denials.RecordAsync("order.disease_context_mismatch", timeout.Token);
            recorder.Record(new AuditEvent(AuditAction.DiseaseContextMismatch, AuditOutcome.Denied) { Patient = patient, Target = target });
            await unitOfWork.CommitAsync(timeout.Token);
        }

        return Conflict("disease-context-mismatch", "開いている患者・受付と病名の患者・受付が違います。受付一覧から開き直してください");
    }

    private static AuditTarget DiseaseTarget(Guid id) => new(AuditTargetType.Disease, AuditTargetId.From(id));

    private static AuditTarget VersionTarget(Guid id) => new(AuditTargetType.DiseaseVersion, AuditTargetId.From(id));

    private static IResult? StatusRefusal(EncounterStatus status) => status switch
    {
        EncounterStatus.Cancelled => Conflict("encounter-cancelled", "取り消された受付です"),
        EncounterStatus.ExaminationFinished or EncounterStatus.AwaitingBilling or EncounterStatus.Settled =>
            Conflict("encounter-examination-finished", "記録を確定した後の受付では、病名を付けたり変えたりできません"),
        _ => null,
    };

    private static object WrittenBody(DiseaseVersionRow version) => new
    {
        diseaseId = version.DiseaseId,
        versionId = version.Id,
        versionNumber = version.VersionNumber,
        finalizedAt = version.FinalizedAt,
    };

    /// <summary>開始日・転帰日が受付の診療日より後なら 400（6.2 の5）。</summary>
    private static IResult? DateRefusal(DiseaseContentRow content, DateOnly serviceDate) =>
        content.StartedOn > serviceDate || content.OutcomeOn > serviceDate
            ? BadRequest("date-after-service-date", "開始日・転帰日は受付の診療日以前にしてください")
            : null;

    /// <summary>
    /// 本文のコード化の病名・修飾語をマスタと照らし、中身の名前をマスタの名前の写しにする。keep は「前の版から変えていない」ので古い版の行のまま受ける項目（6.3 の6）。
    /// それ以外は今の版（master_current）の、使える（available）行でなければ 409。
    /// </summary>
    private static async Task<(DiseaseContentRow? Content, IResult? Refusal)> ResolveMastersAsync(
        DiseaseStore store, DiseaseContentRow input, DiseaseContentRow? previous, CancellationToken ct)
    {
        var keepName = previous is not null && input.Coded && previous.Coded && input.SameName(previous);
        var newModifiers = input.Modifiers.Where(m => previous is null || !previous.Modifiers.Contains(m)).ToList();
        var needsCurrent = (input.Coded && !keepName) || newModifiers.Count > 0;
        var current = needsCurrent ? await store.CurrentReleaseAsync(ct) : null;
        if (needsCurrent && current is null)
        {
            return (null, input.Coded && !keepName
                ? Conflict("master-not-loaded", "病名のマスタが読み込まれていません。マスタにない病名として付けてください")
                : Conflict("master-not-loaded", "病名のマスタが読み込まれていません"));
        }

        var masters = await store.MasterNamesAsync([input], ct);
        var problems = new List<object>();
        var name = input.Name;
        if (input.Coded)
        {
            var row = masters.Disease(input.ReleaseId!.Value, input.Code!);
            if (row is null || (!keepName && (input.ReleaseId != current!.Id || !row.Available)))
            {
                problems.Add(new { field = "name", reason = row is null ? "not-found" : input.ReleaseId != current!.Id ? "release-outdated" : "unavailable" });
            }
            else
            {
                name = row.Name;
            }
        }

        for (var i = 0; i < input.Modifiers.Count; i++)
        {
            var m = input.Modifiers[i];
            var row = masters.Modifier(m.ReleaseId, m.Code);
            if (row is null || (newModifiers.Contains(m) && (m.ReleaseId != current!.Id || !row.Available)))
            {
                problems.Add(new { field = $"modifiers[{i}]", reason = row is null ? "not-found" : m.ReleaseId != current!.Id ? "release-outdated" : "unavailable" });
            }
        }

        if (problems.Count > 0)
        {
            return (null, Conflict("master-entry-unavailable", "マスタで使えない病名・修飾語があります。選び直してください", new() { ["items"] = problems }));
        }

        return (input with { Name = name }, null);
    }

    /// <summary>
    /// 重複の知らせ（6.2 の4、REQ-401 の4）：同じ患者の今の版のうち、転帰が none で同じ病名（コード化は同じ符号、未コード化は前後の空白を除いて同じ名前）のもの。
    /// except は変える病名自身。確かめた ID（acknowledged）に入っていない重なりがあれば 409（重なる病名の ID と開始日だけを返す）。
    /// </summary>
    private static async Task<IResult?> DuplicateRefusalAsync(
        DiseaseStore store, Guid patient, DiseaseContentRow input, Guid? except, HashSet<Guid> acknowledged, CancellationToken ct)
    {
        var current = (await store.CurrentVersionsOfPatientAsync(patient, ct)).Where(v => v.DiseaseId != except).ToList();
        if (current.Count == 0)
        {
            return null;
        }

        var contents = await store.ContentsAsync(current.Select(v => v.ContentId).ToList(), ct);
        var overlaps = current
            .Select(v => (Version: v, Content: contents[v.ContentId]))
            .Where(x => x.Content.Outcome == "none"
                        && (input.Coded ? x.Content.Coded && x.Content.Code == input.Code : !x.Content.Coded && x.Content.Name.Trim() == input.Name.Trim()))
            .ToList();
        if (overlaps.All(x => acknowledged.Contains(x.Version.DiseaseId)))
        {
            return null;
        }

        return Conflict("disease-duplicate", "転帰していない同じ病名がすでにあります。確かめたうえで付けるときは、重なる病名を確かめた印を付けて送り直してください", new()
        {
            ["duplicates"] = overlaps.Select(x => new { diseaseId = x.Version.DiseaseId, startedOn = x.Content.StartedOn }).ToList(),
        });
    }

    // ---- マスタ（7.1節） ----

    private static IResult? SearchRefusal(string query, int? limit) =>
        query.Length > MaxQueryLength || limit is < 1 or > 50
            ? Results.ValidationProblem(new Dictionary<string, string[]> { ["q"] = ["検索の指定が正しくありません"] })
            : null;

    private static async Task<IResult> SearchDiseasesAsync(string? q, int? limit, DiseaseStore store, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var query = (q ?? "").Trim();
        if (SearchRefusal(query, limit) is { } invalid)
        {
            await unitOfWork.RollbackAsync(ct);
            return invalid;
        }

        var current = await store.CurrentReleaseAsync(ct);
        var rows = current is null ? [] : await store.SearchDiseasesAsync(current.Id, query, limit ?? 20, ct);
        await unitOfWork.RollbackAsync(ct);
        return Results.Ok(new
        {
            items = rows.Select(d => new
            {
                releaseId = d.ReleaseId, source = current!.Source, version = current.Version, code = d.Code, name = d.Name, nameKana = d.NameKana, claimCode = d.ClaimCode,
            }).ToList(),
        });
    }

    private static async Task<IResult> SearchModifiersAsync(string? q, int? limit, DiseaseStore store, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var query = (q ?? "").Trim();
        if (SearchRefusal(query, limit) is { } invalid)
        {
            await unitOfWork.RollbackAsync(ct);
            return invalid;
        }

        var current = await store.CurrentReleaseAsync(ct);
        var rows = current is null ? [] : await store.SearchModifiersAsync(current.Id, query, limit ?? 20, ct);
        await unitOfWork.RollbackAsync(ct);
        return Results.Ok(new
        {
            items = rows.Select(m => new
            {
                releaseId = m.ReleaseId, source = current!.Source, version = current.Version, code = m.Code, name = m.Name, nameKana = m.NameKana, position = m.Position,
                claimCode = m.ClaimCode,
            }).ToList(),
        });
    }

    // ---- 付ける（6.2節） ----

    private static Task<IResult> AddAsync(
        EncounterId encounterId, JsonElement body, HttpContext context, DiseaseStore store, IEncounterProgress progress, IEncounterDirectory encounters,
        IPatientDirectory patients, IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct) =>
        AddCoreAsync(encounterId, body, context, store, progress, encounters, patients, unitOfWork, recorder, denials, retried: false, ct);

    private static async Task<IResult> AddCoreAsync(
        EncounterId encounterId, JsonElement body, HttpContext context, DiseaseStore store, IEncounterProgress progress, IEncounterDirectory encounters,
        IPatientDirectory patients, IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, bool retried, CancellationToken ct)
    {
        // 1. 受付をロックする（取消・記録の確定と1件ずつ。4.4節の不変条件）。見えなければ 404。
        await unitOfWork.BeginAsync(ct);
        var locked = await progress.LockAsync(encounterId, ct);
        if (locked is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        // 入力の検査（7.2節。知らない項目・形の違う値は 400）。
        var input = RequestBody.Read(body, "requestId", "patientId", "disease", "acknowledgedDuplicateOf");
        var requestId = ReadRequestId(input);
        var patient = ReadPatientId(input);
        var acknowledged = ReadAcknowledged(input);
        var disease = DiseaseInput.Read(input.Element("disease"), input.Errors, out var problemType);
        if (problemType is not null && input.Errors.Count == 0)
        {
            await unitOfWork.RollbackAsync(ct);
            return BadRequest(problemType, "転帰日は開始日より前にできません");
        }

        if (input.ErrorResult() is { } invalid || patient is null || disease is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        // 本文の患者を、受付の患者（正）と照らす（6.1節）。
        if (locked.PatientId != patient.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, locked.PatientId, null);
        }

        // 2. 同じ職員の同じ requestId：同じ受付・同じ患者・同じ中身なら1回目の版を 200 で返す。違えば 409（1回目の ID を返さない）。
        var staff = store.CurrentStaff.Value;
        var input0 = disease.Content;
        var byRequest = await store.VersionByRequestAsync(staff, requestId, ct);
        if (await store.DiseaseByRequestAsync(staff, requestId, ct) is { } existing)
        {
            var first = byRequest is { VersionNumber: 1 } v && v.DiseaseId == existing.Id ? v : null;
            var same = first is not null && existing.CreatedEncounterId == encounterId.Value && existing.PatientId == patient.Value.Value
                       && (await store.ContentsAsync([first.ContentId], ct))[first.ContentId].SameAs(input0);
            await unitOfWork.RollbackAsync(ct);
            return same
                ? Results.Ok(WrittenBody(first!))
                : Conflict("request-id-reused", "この要求は既に別の内容で受け付けています");
        }

        if (byRequest is not null)
        {
            // 変える操作に使った requestId を付ける操作に使った（版の一意の違反の 500 にしない）。
            await unitOfWork.RollbackAsync(ct);
            return Conflict("request-id-reused", "この要求は既に別の内容で受け付けています");
        }

        // 3. 取消の受付・記録の確定の後の受付には付けない（4.4節）。
        if (StatusRefusal(locked.Status) is { } refused)
        {
            await unitOfWork.RollbackAsync(ct);
            return refused;
        }

        // 4. 患者の病名の勧告ロック（6.0節）の下で、重複を確かめる。
        await store.LockPatientDiseasesAsync(patient.Value.Value, ct);
        if (await DuplicateRefusalAsync(store, patient.Value.Value, input0, null, acknowledged, ct) is { } duplicate)
        {
            await unitOfWork.RollbackAsync(ct);
            return duplicate;
        }

        // 5. マスタ（今の版・使える行）と、受付の診療日。
        var (content, masterRefusal) = await ResolveMastersAsync(store, input0, null, ct);
        if (masterRefusal is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return masterRefusal;
        }

        var summary = await encounters.GetAsync(encounterId, ct) ?? throw new InvalidOperationException("ロックした受付が見えません。");
        if (DateRefusal(content!, summary.ServiceDate) is { } dateRefusal)
        {
            await unitOfWork.RollbackAsync(ct);
            return dateRefusal;
        }

        // 6. 患者の基本情報の版（ADR-0022）。
        var demographicsVersion = await patients.GetCurrentDemographicsVersionAsync(patient.Value, ct)
            ?? throw new InvalidOperationException("病名の患者の基本情報が見えません。");

        // 7. 病名・中身・修飾語・版1（added、確定した受付 = この受付、finalize_request_id = create_request_id）。
        var diseaseId = Guid.NewGuid();
        var contentId = Guid.NewGuid();
        try
        {
            await store.InsertDiseaseAsync(diseaseId, patient.Value.Value, encounterId.Value, requestId, ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex) && !retried)
        {
            // 同じ requestId を別の受付で同時に送った（ロックの行が別々）。やり直して同じ鍵の結果を読み直す。
            await unitOfWork.RollbackAsync(ct);
            return await AddCoreAsync(encounterId, body, context, store, progress, encounters, patients, unitOfWork, recorder, denials, retried: true, ct);
        }

        await store.InsertContentAsync(contentId, diseaseId, patient.Value.Value, content!, ct);
        var version = new DiseaseVersionRow(Guid.NewGuid(), diseaseId, patient.Value.Value, 1, null, "added", null, contentId, encounterId.Value, staff, default, requestId);
        await store.InsertVersionAsync(version, demographicsVersion, ct);
        var saved = await store.VersionAsync(version.Id, ct) ?? throw new InvalidOperationException("確定した病名の版が見えません。");

        // 8. 監査（病名・日付は入れない）。
        recorder.Record(new AuditEvent(AuditAction.DiseaseAdded, AuditOutcome.Succeeded) { Patient = patient.Value, Target = VersionTarget(version.Id) });
        await unitOfWork.CommitAsync(ct);
        context.Response.Headers.Location = $"/api/encounters/{encounterId}/diseases";
        return Results.Json(WrittenBody(saved), statusCode: StatusCodes.Status201Created);
    }

    // ---- 変える（6.3節） ----

    private static Task<IResult> ChangeAsync(
        DiseaseId diseaseId, JsonElement body, HttpContext context, DiseaseStore store, IEncounterProgress progress, IEncounterDirectory encounters,
        IPatientDirectory patients, IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct) =>
        ChangeCoreAsync(diseaseId, body, context, store, progress, encounters, patients, unitOfWork, recorder, denials, retried: false, ct);

    private static async Task<IResult> ChangeCoreAsync(
        DiseaseId diseaseId, JsonElement body, HttpContext context, DiseaseStore store, IEncounterProgress progress, IEncounterDirectory encounters,
        IPatientDirectory patients, IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, bool retried, CancellationToken ct)
    {
        // 1. 病名の行を読む（見えなければ 404）。
        await unitOfWork.BeginAsync(ct);
        var disease = await store.DiseaseAsync(diseaseId.Value, ct);
        if (disease is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        // 入力の検査。確定した人・時刻・版の番号・前の版は本文で受けない（知らない項目は 400。7節）。
        var input = RequestBody.Read(body, "requestId", "patientId", "encounterId", "expectedVersionId", "changeKind", "disease", "correctionReason", "acknowledgedDuplicateOf");
        var requestId = ReadRequestId(input);
        var patient = ReadPatientId(input);
        EncounterId? encounter = EncounterId.TryParse(input.String("encounterId", "受付の指定が正しくありません"), out var e) ? e : null;
        if (encounter is null)
        {
            input.Errors["encounterId"] = ["受付の指定が正しくありません"];
        }

        DiseaseVersionId? expected = DiseaseVersionId.TryParse(input.String("expectedVersionId", "前提の版の指定が正しくありません"), out var ev) ? ev : null;
        if (expected is null)
        {
            input.Errors["expectedVersionId"] = ["前提の版の指定が正しくありません"];
        }

        var kind = input.String("changeKind", "変わり方の指定が正しくありません");
        if (kind is not ("outcome" or "updated" or "corrected"))
        {
            input.Errors["changeKind"] = ["変わり方は outcome・updated・corrected のどれかです"];
        }

        var reasonText = input.String("correctionReason", "訂正の理由の指定が正しくありません");
        var acknowledged = ReadAcknowledged(input);
        var parsed = DiseaseInput.Read(input.Element("disease"), input.Errors, out var problemType);
        if (problemType is not null && input.Errors.Count == 0)
        {
            await unitOfWork.RollbackAsync(ct);
            return BadRequest(problemType, "転帰日は開始日より前にできません");
        }

        if (input.ErrorResult() is { } invalid || patient is null || encounter is null || expected is null || parsed is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult() ?? BadRequest("invalid-disease", "病名の指定が正しくありません");
        }

        string? reason = null;
        if (kind == "corrected")
        {
            reason = reasonText?.Trim();
            if (string.IsNullOrEmpty(reason) || reason.Length > 500)
            {
                await unitOfWork.RollbackAsync(ct);
                return BadRequest("correction-reason-required", "訂正の理由を1〜500文字で書いてください");
            }
        }
        else if (reasonText is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["correctionReason"] = ["訂正の理由は訂正のときだけ送ってください"] });
        }

        // 6.1：病名の患者を本文の患者と照らす。
        if (disease.PatientId != patient.Value.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, PatientId.From(disease.PatientId), DiseaseTarget(disease.Id));
        }

        // 2. 受付の行をロックする（見えなければ 404）。受付の患者を本文の患者と照らす。
        var locked = await progress.LockAsync(encounter.Value, ct);
        if (locked is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        if (locked.PatientId != patient.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, PatientId.From(disease.PatientId), DiseaseTarget(disease.Id));
        }

        // 3. 同じ職員の同じ requestId の版：同じ病名・同じ前提の版・同じ受付・同じ変わり方と中身ならその版を返す。違えば 409（1回目の ID を返さない）。
        var staff = store.CurrentStaff.Value;
        var inputContent = parsed.Content;
        if (await store.VersionByRequestAsync(staff, requestId, ct) is { } done)
        {
            var same = done.DiseaseId == disease.Id && done.SupersedesVersionId == expected.Value.Value && done.EncounterId == encounter.Value.Value
                       && done.ChangeKind == kind && done.CorrectionReason == reason
                       && (await store.ContentsAsync([done.ContentId], ct))[done.ContentId].SameAs(inputContent);
            await unitOfWork.RollbackAsync(ct);
            return same ? Results.Ok(WrittenBody(done)) : Conflict("request-id-reused", "この要求は既に別の内容で受け付けています");
        }

        // 4. 取消の受付・記録の確定の後の受付では変えない（4.4節）。
        if (StatusRefusal(locked.Status) is { } refused)
        {
            await unitOfWork.RollbackAsync(ct);
            return refused;
        }

        // 5. 患者の病名の勧告ロックの下で、前提の版を照らす。別の病名・別の患者の版なら取り違えの未遂。今の版でなければ 409（今の版の ID と番号だけ）。
        // 取消した病名には版を足さない（15.5.4。DB のトリガーも拒む。今の版の読みより先に確かめる）。
        await store.LockPatientDiseasesAsync(disease.PatientId, ct);
        if (await store.CancellationAsync(disease.Id, ct) is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("disease-cancelled", "この病名は取消されています。画面を開き直してください");
        }

        var expectedRow = await store.VersionAsync(expected.Value.Value, ct);
        if (expectedRow is not null && (expectedRow.DiseaseId != disease.Id || expectedRow.PatientId != disease.PatientId))
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, PatientId.From(disease.PatientId), DiseaseTarget(disease.Id));
        }

        var current = await store.LatestVersionOfDiseaseAsync(disease.Id, ct);
        if (expectedRow is null || current.Id != expectedRow.Id)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("disease-version-conflict", "この病名は別の画面で変えられています。開き直して確かめてください", new()
            {
                ["currentVersionId"] = current.Id,
                ["currentVersionNumber"] = current.VersionNumber,
            });
        }

        // 6. 変わり方ごとに変えてよい項目（4.1節）。変化なしは作らない。
        var previous = (await store.ContentsAsync([current.ContentId], ct))[current.ContentId];
        if (inputContent.SameAs(previous))
        {
            await unitOfWork.RollbackAsync(ct);
            return BadRequest("disease-no-change", "前の版から変わっていません");
        }

        var allowed = kind switch
        {
            "outcome" => inputContent.SameNameModifiersStart(previous) && inputContent.SameFlags(previous),
            "updated" => inputContent.SameNameModifiersStart(previous) && inputContent.SameOutcome(previous),
            _ => true,
        };
        if (!allowed)
        {
            await unitOfWork.RollbackAsync(ct);
            return BadRequest("disease-change-kind-mismatch", kind == "outcome"
                ? "転帰の変更で変えられるのは転帰と転帰日だけです。病名・開始日などの誤りは訂正にしてください"
                : "主病・疑いの変更で変えられるのは主病と疑いの印だけです");
        }

        var (content, masterRefusal) = await ResolveMastersAsync(store, inputContent, previous, ct);
        if (masterRefusal is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return masterRefusal;
        }

        var summary = await encounters.GetAsync(encounter.Value, ct) ?? throw new InvalidOperationException("ロックした受付が見えません。");
        if (DateRefusal(content!, summary.ServiceDate) is { } dateRefusal)
        {
            await unitOfWork.RollbackAsync(ct);
            return dateRefusal;
        }

        // 訂正で病名を別の病名に直すとき、転帰・訂正で転帰を継続（none）に戻すときは、付けるときと同じ重複の確かめ（6.3 の6。変える病名自身は除く）。
        var reopened = kind is "outcome" or "corrected" && previous.Outcome != "none" && inputContent.Outcome == "none";
        if (((kind == "corrected" && !inputContent.SameName(previous)) || reopened)
            && await DuplicateRefusalAsync(store, disease.PatientId, inputContent, disease.Id, acknowledged, ct) is { } duplicate)
        {
            await unitOfWork.RollbackAsync(ct);
            return duplicate;
        }

        // 7. 患者の基本情報の版。8. 新しい中身・修飾語・版（前の版・中身は変えない）。
        var demographicsVersion = await patients.GetCurrentDemographicsVersionAsync(PatientId.From(disease.PatientId), ct)
            ?? throw new InvalidOperationException("病名の患者の基本情報が見えません。");
        var contentId = Guid.NewGuid();
        await store.InsertContentAsync(contentId, disease.Id, disease.PatientId, content!, ct);
        var version = new DiseaseVersionRow(Guid.NewGuid(), disease.Id, disease.PatientId, current.VersionNumber + 1, current.Id, kind!, reason, contentId,
            encounter.Value.Value, staff, default, requestId);
        try
        {
            await store.InsertVersionAsync(version, demographicsVersion, ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex) && !retried)
        {
            // ロックの下で起きないはずの一意の違反（同じ requestId の同時の送信など）。500 にせず、やり直して同じ鍵の結果を読み直す。
            await unitOfWork.RollbackAsync(ct);
            return await ChangeCoreAsync(diseaseId, body, context, store, progress, encounters, patients, unitOfWork, recorder, denials, retried: true, ct);
        }

        var saved = await store.VersionAsync(version.Id, ct) ?? throw new InvalidOperationException("確定した病名の版が見えません。");

        // 9. 監査（変わり方・前の版は対象の行から辿れる。病名・理由は入れない）。
        recorder.Record(new AuditEvent(AuditAction.DiseaseVersionFinalized, AuditOutcome.Succeeded)
        {
            Patient = PatientId.From(disease.PatientId),
            Target = VersionTarget(version.Id),
        });
        await unitOfWork.CommitAsync(ct);
        context.Response.Headers.Location = $"/api/encounters/{encounter.Value}/diseases";
        return Results.Json(WrittenBody(saved), statusCode: StatusCodes.Status201Created);
    }

    // ---- 一覧と版の履歴（6.4節） ----

    /// <summary>患者の情報を返す読みの前に、閲覧の記録を積む（処方の一覧と同じ）。null なら続けてよい。</summary>
    private static async Task<IResult?> OpenPatientAsync(EncounterSummary summary, string? accessReason, DiseaseStore store, IPatientAccessAudit access, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var now = await store.NowAsync(ct);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo")).DateTime);
        var hasVisitToday = summary.ServiceDate == today && summary.Status != EncounterStatus.Cancelled;
        switch (await access.OpenAsync(summary.PatientId, hasVisitToday, accessReason, ct))
        {
            case PatientOpenDecision.ReasonRequired:
                await unitOfWork.RollbackAsync(ct);
                return Problem(StatusCodes.Status403Forbidden, "access-reason-required", "開く理由を選んでください");
            case PatientOpenDecision.InvalidReason:
                await unitOfWork.RollbackAsync(ct);
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["accessReason"] = ["開く理由の指定が正しくありません"] });
            default:
                return null;
        }
    }

    private static async Task<Func<Guid, object>> StaffRefsAsync(IStaffDirectory staff, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var names = await staff.GetDisplayNamesAsync(ids.Distinct().Select(StaffId.From).ToList(), ct);
        return id => new { staffId = id, displayName = names.TryGetValue(StaffId.From(id), out var name) ? name : null };
    }

    private static string OutcomeCode(DiseaseOutcome outcome) => DiseaseCodes.OutcomeCodes[(int)outcome];

    /// <summary>
    /// マスタの印（diseases-ui.md 11.1 の3）。今のマスタの版で同じ符号の行を引いて決める。病名を先に、修飾語を後に見る。
    /// disease-unavailable・modifier-unavailable：符号が今の版にない、または available = false。release-outdated：それ以外で、病名か修飾語の版が今の版でない
    /// （今のマスタがない医療機関のコード化の行・修飾語もこれ。廃止と言えないため）。ok：すべて今の版（未コード化の病名は修飾語だけで決める）。
    /// </summary>
    internal static string Availability(DiseaseContentRow c, ReleaseRow? current, DiseaseMasterIndex? currentMasters)
    {
        if (current is null || currentMasters is null)
        {
            return c.Coded || c.Modifiers.Count > 0 ? "release-outdated" : "ok";
        }

        if (c.Coded && currentMasters.Disease(current.Id, c.Code!) is not { Available: true })
        {
            return "disease-unavailable";
        }

        if (c.Modifiers.Any(m => currentMasters.Modifier(current.Id, m.Code) is not { Available: true }))
        {
            return "modifier-unavailable";
        }

        return (c.Coded && c.ReleaseId != current.Id) || c.Modifiers.Any(m => m.ReleaseId != current.Id) ? "release-outdated" : "ok";
    }

    /// <summary>病名の版1件の見せ方（一覧と版の履歴で同じ形）。lastCorrectedVersionNumber は一覧だけに付ける（diseases-ui.md 11.1 の2）。</summary>
    private static Dictionary<string, object?> VersionView(
        DiseaseVersionRow v, DiseaseContentRow c, DiseaseMasterIndex masters, Dictionary<Guid, ReleaseRow> releases, Func<Guid, object> staff, ReleaseRow? current,
        DiseaseMasterIndex? currentMasters, bool? changedInThisEncounter = null, (bool Listed, int? Number) lastCorrected = default)
    {
        var (name, modifiers) = masters.View(c);
        string? SourceOf(Guid release) => releases.TryGetValue(release, out var r) ? r.Source : null;
        string? VersionOf(Guid release) => releases.TryGetValue(release, out var r) ? r.Version : null;
        object nameView = name is CodedDiseaseName coded
            ? new
            {
                coded = true, code = coded.Code.Value, claimCode = coded.ClaimCode.Value, name = coded.Name, releaseId = coded.Release.Value,
                source = SourceOf(coded.Release.Value), version = VersionOf(coded.Release.Value),
            }
            : new { coded = false, name = ((UncodedDiseaseName)name).Name };
        var view = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["diseaseId"] = v.DiseaseId,
            ["versionId"] = v.Id,
            ["versionNumber"] = v.VersionNumber,
            ["changeKind"] = v.ChangeKind,
            ["correctionReason"] = v.CorrectionReason,
            ["name"] = nameView,
            // 修飾語の版（releaseId・source・version）：変えない修飾語を一覧の行の値のまま送るため（diseases-ui.md 5節・11.1 の1）。
            ["modifiers"] = modifiers.Select(m => new
                {
                    code = m.Code.Value, name = m.Name, position = m.Position == ModifierPosition.Prefix ? "prefix" : "suffix", claimCode = m.ClaimCode.Value,
                    releaseId = m.Release.Value, source = SourceOf(m.Release.Value), version = VersionOf(m.Release.Value),
                })
                .ToList(),
            ["displayName"] = masters.DisplayName(c),
            ["startedOn"] = c.StartedOn,
            ["suspected"] = c.Suspected,
            ["primary"] = c.Primary,
            ["outcome"] = c.Outcome,
            ["outcomeOn"] = c.OutcomeOn,
            ["finalizedBy"] = staff(v.FinalizedBy),
            ["finalizedAt"] = v.FinalizedAt,
            ["encounterId"] = v.EncounterId,
            ["availability"] = Availability(c, current, currentMasters),
        };
        if (changedInThisEncounter is bool changed)
        {
            view["changedInThisEncounter"] = changed;
        }

        if (lastCorrected.Listed)
        {
            view["lastCorrectedVersionNumber"] = lastCorrected.Number;
        }

        return view;
    }

    /// <summary>中身が指す病名・修飾語のマスタの版（出典と版の表示。病名と修飾語の両方）。</summary>
    private static async Task<Dictionary<Guid, ReleaseRow>> ReleasesOfAsync(DiseaseStore store, IReadOnlyCollection<DiseaseContentRow> contents, CancellationToken ct) =>
        (await store.ReleasesAsync(
            contents.Where(c => c.Coded).Select(c => c.ReleaseId!.Value).Concat(contents.SelectMany(c => c.Modifiers).Select(m => m.ReleaseId)).ToList(), ct))
        .ToDictionary(r => r.Id);

    private static async Task<IResult> ListAsync(
        EncounterId encounterId, string? accessReason, DiseaseStore store, IEncounterDirectory encounters, IStaffDirectory staffDirectory,
        IPatientAccessAudit access, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        // 受付から患者を決める（パスに患者IDを取らない）。閲覧の記録を書いてから返す。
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

        var versions = await store.CurrentVersionsOfPatientAsync(summary.PatientId.Value, ct);
        var contents = await store.ContentsAsync(versions.Select(v => v.ContentId).ToList(), ct);
        var masters = await store.MasterNamesAsync(contents.Values, ct);
        var releases = await ReleasesOfAsync(store, contents.Values, ct);
        var current = await store.CurrentReleaseAsync(ct);
        var currentMasters = current is null ? null : await store.CurrentMasterRowsAsync(current.Id, contents.Values, ct);
        var lastCorrected = await store.LastCorrectedVersionNumbersAsync(summary.PatientId.Value, ct);
        var staff = await StaffRefsAsync(staffDirectory, versions.Select(v => v.FinalizedBy), ct);
        var changedHere = await store.DiseasesChangedOnEncounterAsync(encounterId.Value, ct);
        var cancelled = await CancelledViewsAsync(store, staffDirectory, summary.PatientId.Value, ct);
        await unitOfWork.CommitAsync(ct); // 閲覧の記録を書いてから患者の情報を返す（ADR-0012）
        return Results.Ok(new
        {
            encounterId = summary.EncounterId,
            patientId = summary.PatientId,
            current = versions.Select(v => VersionView(v, contents[v.ContentId], masters, releases, staff, current, currentMasters, changedHere.Contains(v.DiseaseId),
                (true, lastCorrected.TryGetValue(v.DiseaseId, out var n) ? n : null))).ToList(),
            cancelled,
        });
    }

    private static async Task<IResult> HistoryAsync(
        DiseaseId diseaseId, string? encounterId, string? accessReason, DiseaseStore store, IEncounterDirectory encounters, IStaffDirectory staffDirectory,
        IPatientAccessAudit access, IUnitOfWork unitOfWork, IAuditRecorder recorder, IAuthorizationDenialLog denials, CancellationToken ct)
    {
        // 問い合わせの encounterId は必須（6.4）。省いた・空・形が違うときは 400（病名の患者で読み直す形にしない）。
        if (!EncounterId.TryParse(encounterId, out var encounter))
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["encounterId"] = ["受付の指定が正しくありません"] });
        }

        // 1. 受付から患者を決める。2. 病名を読む。どちらも見えなければ 404。
        await unitOfWork.BeginAsync(ct);
        var summary = await encounters.GetAsync(encounter, ct);
        var disease = summary is null ? null : await store.DiseaseAsync(diseaseId.Value, ct);
        if (summary is null || disease is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        // 3. 病名の患者が受付の患者と違えば 409（中身を返さず、閲覧の記録を残さない。取り違えの未遂として拒否の記録に残す）。
        if (disease.PatientId != summary.PatientId.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, summary.PatientId, DiseaseTarget(disease.Id));
        }

        // 4. 照らし合った後にだけ、受付の患者で閲覧の記録を通して返す。
        if (await OpenPatientAsync(summary, accessReason, store, access, unitOfWork, ct) is { } refused)
        {
            return refused;
        }

        var versions = await store.VersionsOfDiseaseAsync(disease.Id, ct);
        var contents = await store.ContentsAsync(versions.Select(v => v.ContentId).ToList(), ct);
        var masters = await store.MasterNamesAsync(contents.Values, ct);
        var releases = await ReleasesOfAsync(store, contents.Values, ct);
        var current = await store.CurrentReleaseAsync(ct);
        var currentMasters = current is null ? null : await store.CurrentMasterRowsAsync(current.Id, contents.Values, ct);
        var cancellation = await store.CancellationAsync(disease.Id, ct);
        var staff = await StaffRefsAsync(staffDirectory, versions.Select(v => v.FinalizedBy).Concat(cancellation is null ? [] : [cancellation.CancelledBy]), ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new
        {
            encounterId = summary.EncounterId,
            patientId = summary.PatientId,
            diseaseId = disease.Id,
            versions = versions.Select(v => VersionView(v, contents[v.ContentId], masters, releases, staff, current, currentMasters)).ToList(),
            cancellation = cancellation is null ? null : CancellationView(cancellation, staff),
        });
    }
}
