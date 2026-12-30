using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Patients;
using Zero.Modules.Reception;
using static Zero.Modules.Documents.DocumentHttp;

namespace Zero.Modules.Documents;

/// <summary>
/// 文書の書き込みと読み（documents.md 6・7.1節）。書き込みの順は、操作の権限（口の側）→ 対象（404）→ 画面が開いている患者・受付の照合（409 と拒否の記録）→
/// ロック（受付 → 文書）→ 冪等キー → 状態の確かめ。出所と写す元を探す患者は、いつも文書の行から取る（受けた患者は照合にだけ使う）。
/// </summary>
internal sealed partial class DocumentService(
    DocumentStore store, SourceReader sources, DocumentReader reader, IEncounterProgress progress, IEncounterDirectory encounters, IPatientAccessAudit access,
    IPatientIdentityMatching identities, IFacilityProfileDirectory facilities, IStaffDirectory staff, IAuthorizationDenialLog denials, IAuditRecorder audit, IUnitOfWork unitOfWork,
    IServiceProvider services)
{
    /// <summary>拒否の記録の上限の時間（要求の取り消しとは切り離す。接続を切って記録を避けられないようにする）。</summary>
    private static readonly TimeSpan DenialRecordTimeout = TimeSpan.FromSeconds(10);

    /// <summary>今日の日本の日付（DB の時計。作業の単位を始めたときに読む）。</summary>
    private DateOnly Today { get; set; }

    // ---- 共通 ----

    /// <summary>取り違えの未遂の記録を残してから断る。開いていたトランザクションは取り消される。</summary>
    private async Task<IResult> DenyAsync(DocumentRow document, IResult result)
    {
        await RecordDenialAsync(document.PatientId, new AuditTarget(AuditTargetType.Document, AuditTargetId.From(document.Id)));
        return result;
    }

    private async Task RecordDenialAsync(Guid patient, AuditTarget target)
    {
        using var timeout = new CancellationTokenSource(DenialRecordTimeout);
        await audit.RecordFailureAsync(new AuditEvent(AuditAction.DocumentSourceDenied, AuditOutcome.Denied) { Patient = new PatientId(patient), Target = target }, timeout.Token);
    }

    /// <summary>
    /// 口の権限は通ったが、中身に要る操作がない職員を断る。口の認可の仕組みの外なので、口で断るときと同じ2つの記録（拒否の記録と監査）を自分で残す（REQ-701 の5）。
    /// 文書を読む前に断るので、要求の患者・文書の ID は入れない。
    /// </summary>
    private async Task<IResult> ForbidAsync(Operation operation)
    {
        using var timeout = new CancellationTokenSource(DenialRecordTimeout);
        await unitOfWork.RollbackAsync(timeout.Token);
        await unitOfWork.BeginAsync(timeout.Token);
        await denials.RecordAsync(operation.Id, timeout.Token);
        audit.Record(new AuditEvent(AuditAction.AuthorizationDenied, AuditOutcome.Denied));
        await unitOfWork.CommitAsync(timeout.Token);
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    private static IResult ContextMismatch() => Conflict("document-context-mismatch", "開いている患者・受付が、この文書と違います");

    private void Record(AuditAction action, DocumentRow document, AuditTargetType type, Guid target) =>
        audit.Record(new AuditEvent(action, AuditOutcome.Succeeded) { Patient = new PatientId(document.PatientId), Target = new AuditTarget(type, AuditTargetId.From(target)) });

    private void Record(AuditAction action, DocumentRow document) => Record(action, document, AuditTargetType.Document, document.Id);

    /// <summary>
    /// 文書への書き込みの、共通の手順。<paramref name="parse"/> は本文だけを見る。<paramref name="run"/> は、ロックを取った後に、読み直した患者の文書を渡して呼ぶ。
    /// </summary>
    private async Task<IResult> WriteAsync(Guid id, RequestBody body, Func<DocumentRow, PatientDocuments, Task<IResult>> run, CancellationToken ct)
    {
        var (patientId, encounterId) = (body.RequiredId("patientId"), body.RequiredId("encounterId"));
        if (body.ErrorResult() is { } invalid)
        {
            return invalid;
        }

        await unitOfWork.BeginAsync(ct);
        Today = await store.TodayAsync(ct);
        if (await store.DocumentAsync(id, ct) is not { } document)
        {
            return Results.NotFound();
        }

        if (document.PatientId != patientId || document.EncounterId != encounterId)
        {
            return await DenyAsync(document, ContextMismatch());
        }

        try
        {
            _ = await progress.LockAsync(new EncounterId(document.EncounterId), ct) ?? throw new InvalidOperationException("文書の受付が見つかりません。");
            await store.LockDocumentAsync(id, ct);
            return await run(document, await store.PatientAsync(document.PatientId, ct));
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex))
        {
            // 同じ requestId が別の文書で同時に使われた、同じ試み・版が同時に作られた。何も残っていない。
            await unitOfWork.RollbackAsync(CancellationToken.None);
            return Conflict("document-conflict", "同時にほかの操作がありました。読み直してください");
        }
    }

    private async Task<IResult> OkAsync(object body, CancellationToken ct, int status = StatusCodes.Status200OK)
    {
        await unitOfWork.CommitAsync(ct);
        return Results.Json(body, statusCode: status);
    }

    /// <summary>
    /// 名指しされた、書き手の、生きている下書き。番号 → 書き手 → revision の順に見て、違えば 409・403・409（6.4 の1）。
    /// 番号を先に見るのは、訂正を始めたのが別の医師でも、断る理由を「見ていた下書きはもうない」にそろえるため。
    /// </summary>
    private (DraftRow Draft, IResult? Refused) OwnDraft(DocumentRow document, PatientDocuments all, DraftNumbers named, int expectedRevision)
    {
        if (all.LiveDraft(document.Id) is not { } draft || !named.Names(draft.Key))
        {
            return (null!, NoOpenDraft());
        }

        return draft.Author != store.CurrentStaff.Value ? (draft, Problem(StatusCodes.Status403Forbidden, "not-draft-author", "この下書きを書いているのは別の医師です"))
            : draft.Revision != expectedRevision ? (draft, Conflict("draft-revision-conflict", "下書きが別のところで変わりました。読み直してください"))
            : (draft, null);
    }

    private static IResult NoOpenDraft() => Conflict("no-open-draft", "書きかけの下書きがありません（確定か破棄が済んでいます）");

    // ---- 作成（6.2） ----

    public async Task<IResult> CreateAsync(Guid encounterId, JsonElement json, CancellationToken ct)
    {
        var body = RequestBody.Read(json, "requestId", "patientId", "templateId");
        var (requestId, patientId, templateId) = (body.RequiredId("requestId"), body.RequiredId("patientId"), body.RequiredId("templateId"));
        if (encounterId == Guid.Empty)
        {
            return Results.NotFound();
        }

        if (body.ErrorResult() is { } invalid)
        {
            return invalid;
        }

        await unitOfWork.BeginAsync(ct);
        var encounter = new EncounterId(encounterId);
        if (await encounters.GetAsync(encounter, ct) is not { } visit)
        {
            return Results.NotFound();
        }

        if (visit.PatientId.Value != patientId)
        {
            await RecordDenialAsync(visit.PatientId.Value, new AuditTarget(AuditTargetType.Encounter, AuditTargetId.From(encounterId)));
            return ContextMismatch();
        }

        _ = await progress.LockAsync(encounter, ct);
        if (await store.DocumentByRequestAsync(requestId, ct) is { } earlier)
        {
            return earlier.EncounterId == encounterId && earlier.PatientId == patientId && earlier.TemplateId == templateId
                ? Results.Ok(new { documentId = earlier.Id, revision = 1 }) : RequestReused();
        }

        if ((await encounters.GetAsync(encounter, ct))!.Status == EncounterStatus.Cancelled)
        {
            return Conflict("encounter-cancelled", "取消した受付には文書を作れません");
        }

        if (await store.TemplateAsync(templateId, ct) is not { } template)
        {
            return Results.NotFound();
        }

        if (!template.Active)
        {
            return Conflict("template-inactive", "使わない様式です");
        }

        if (await store.OwnOpenDocumentAsync(encounterId, template.Kind, ct) is { } open)
        {
            return Conflict("open-draft-exists", "この受付に、書きかけの同じ種類の文書があります", ("documentId", open));
        }

        var versionId = (await store.CurrentTemplateVersionIdsAsync([templateId], ct))[templateId];
        var version = (await store.TemplateVersionsAsync([versionId], ct))[versionId];
        var document = new DocumentRow(Guid.CreateVersion7(), patientId, encounterId, template.Kind, templateId, default, store.CurrentStaff.Value, requestId);
        var draft = new DraftRow(new DraftKey(document.Id, 1, 1), patientId, versionId, store.CurrentStaff.Value, null, null, null, 1, null, null, null, default, null, false);
        try
        {
            await store.InsertDocumentAsync(document, ct);
            await store.InsertDraftAsync(draft, new ContentRows(
                version.Fields.Select(f => new FieldRow(f.No, f.Kind)).ToList(),
                version.Fields.SelectMany(f => f.Choices.Select(c => new ChoiceRow(f.No, f.Kind, c.No, false))).ToList(), []), ct);
            Record(AuditAction.DocumentDraftCreated, document);
            return await OkAsync(new { documentId = document.Id, revision = 1 }, ct, StatusCodes.Status201Created);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex))
        {
            await unitOfWork.RollbackAsync(CancellationToken.None);
            return RequestReused();
        }
    }

    // ---- 確定（6.5） ----

    public Task<IResult> FinalizeAsync(Guid id, JsonElement json, CancellationToken ct)
    {
        var body = RequestBody.Read(json, "requestId", "patientId", "encounterId", "versionNumber", "attemptNumber", "expectedRevision", "acknowledged");
        var requestId = body.RequiredId("requestId");
        var (named, expected) = (body.DraftNumbers(), body.RequiredInt("expectedRevision"));
        var acknowledged = ReadNotices(body);
        return WriteAsync(id, body, async (document, all) =>
        {
            if ((await store.VersionByRequestAsync(requestId, ct)) is [var earlier])
            {
                // 送り直しは番号より先に見る。その後に訂正が始まっていても1回目の結果を返し、訂正の下書きには触れない（6.5 の1）。
                return earlier.Document == id && all.Version(earlier.Version) is { } done && new DraftNumbers(done.Number, done.DraftAttempt) == named && done.FromRevision == expected
                    ? Results.Ok(new { versionId = done.Id, versionNumber = done.Number }) : RequestReused();
            }

            var (draft, refused) = OwnDraft(document, all, named, expected);
            if (refused is not null)
            {
                return refused;
            }

            var template = all.TemplateOf(draft);
            var content = await store.DraftContentAsync(draft.Key, ct);
            if (MissingItems(draft, template, content) is { Count: > 0 } missing)
            {
                return Problem(StatusCodes.Status400BadRequest, "document-incomplete", "まだ書かれていない欄があります", ("fields", missing));
            }

            var patient = new PatientId(document.PatientId);
            var rows = content.LiveSources.ToList();
            var states = await sources.StatesAsync(patient, all.VersionContents.Values.Append(content).SelectMany(c => c.LiveSources).Select(s => s.Copy.Ref), ct);
            if (rows.Any(s => states[s.Copy.Ref].Code == SourceStateCodes.NotOfPatient))
            {
                return await DenyAsync(document, NotOfPatient());
            }

            if (rows.Any(s => states[s.Copy.Ref].Code == SourceStateCodes.Unknown))
            {
                return Unreadable();
            }

            object Where(SourceRow s) => new
            {
                fieldKey = template.Field(s.FieldNo).Key, sourceId = s.Copy.Ref.Id, state = states[s.Copy.Ref].Code, currentSourceId = states[s.Copy.Ref].CurrentRef?.Id,
            };
            if (rows.Where(s => states[s.Copy.Ref].Code != SourceStateCodes.Current).ToList() is { Count: > 0 } changed)
            {
                return Conflict("document-source-changed", "差し込んだ値の元が変わりました。差し込み直すか外してください", ("sources", changed.Select(Where)));
            }

            if (rows.Where(s => !states[s.Copy.Ref].Reviewed).ToList() is { Count: > 0 } unreviewed)
            {
                return Conflict("lab-result-unreviewed", "まだ確認していない検査結果があります", ("sources", unreviewed.Select(Where)));
            }

            var facility = template.Has(FieldKinds.Facility) ? await facilities.GetCurrentAsync(ct) : null;
            if (facility is null && template.Has(FieldKinds.Facility))
            {
                return Conflict("facility-profile-missing", "医療機関の名称・所在地が登録されていません");
            }

            var me = store.CurrentStaff;
            var identity = (await identities.GetCurrentAsync([patient], ct))[patient];
            var name = (await staff.GetDisplayNamesAsync([me], ct))[me];
            var version = new VersionRow(Guid.CreateVersion7(), id, document.PatientId, draft.Key.Version, draft.TemplateVersionId, draft.Key.Attempt, me.Value, default, draft.Revision,
                requestId, draft.CorrectionReason, draft.EntryDate, draft.RoundKind, draft.RoundNumber, identity.Version, facility?.Id.Value, name, DocumentContent.Schema);
            var final = content with { Sources = rows };

            // 枚数は、刷るときと同じ部品で組み立てて数える（見積もりを別に持つと、確定できた文書の枚数が食い違う。22.4）。
            var paper = DocumentPaper.Compose(new PaperInput(template, version, final, identity, await reader.AddressAsync(template, patient, identity.Version, ct), facility,
                draft.EntryDate ?? (all.Versions[id].MinBy(v => v.Number) is { } first ? JapanDate(first.FinalizedAt) : Today)), null);
            if (paper.PageCount > DocumentPaper.MaxPages)
            {
                return Conflict("document-too-long", "紙が10枚を超えます。短くしてください");
            }

            var notices =DocumentState.Notices(all, id, content, states);
            if (!notices.SetEquals(Match(template, acknowledged)) || acknowledged.Count != notices.Count)
            {
                var facts = await reader.LoadAsync(patient, content, ct);
                return Conflict("document-notices-unacknowledged", "確かめていない知らせがあります",
                    ("notices", DocumentState.Sorted(notices).Select(n => DocumentReader.NoticeBody(facts!, template, n)).ToList()));
            }

            await store.InsertVersionAsync(draft, version, final, DocumentContent.Hash(version, final), notices, ct);
            Record(AuditAction.DocumentFinalized, document, AuditTargetType.DocumentVersion, version.Id);
            return await OkAsync(new { versionId = version.Id, versionNumber = version.Number }, ct);
        }, ct);
    }

    /// <summary>確定に要るのに書かれていない欄の符号（6.5 の2）。</summary>
    private List<string> MissingItems(DraftRow draft, TemplateVersion template, ContentRows content)
    {
        var missing = template.Fields.Where(f => f.Kind switch
        {
            FieldKinds.EntryDate => draft.EntryDate is not { } on || on > Today,
            FieldKinds.PlanRound => draft.RoundKind is null,
            _ when !f.Required => false,
            FieldKinds.Text => string.IsNullOrEmpty(content.Field(f.No).Text) || DocumentText.IsBlank(content.Field(f.No).Text!),
            FieldKinds.UnderstoodCheck => content.Field(f.No).Checked != true,
            _ when FieldKinds.IsValue(f.Kind) => content.Field(f.No).Value is null,
            _ when FieldKinds.IsChoice(f.Kind) => !content.Choices.Any(c => c.FieldNo == f.No && c.Selected),
            _ when FieldKinds.IsList(f.Kind) => !content.SourcesOf(f.No).Any(),
            _ => false,
        }).Select(f => f.Key).ToList();
        if (draft.Key.Version > 1 && draft.CorrectionReason is null)
        {
            missing.Add("correctionReason");
        }

        return missing;
    }

    private static IResult NotOfPatient() => Conflict("document-source-not-of-patient", "この患者の値ではありません");

    private static IResult Unreadable() => Problem(StatusCodes.Status503ServiceUnavailable, "document-source-unreadable", "差し込みの元を読めませんでした。少し待ってからやり直してください");

    private static List<(string Field, string Kind, Guid Observed)> ReadNotices(RequestBody body)
    {
        var result = new List<(string, string, Guid)>();
        foreach (var item in body.Items("acknowledged", required: true))
        {
            var n = RequestBody.Read(item, "fieldKey", "kind", "observedId");
            const string wrong = "知らせの指定が正しくありません";
            var read = (n.String("fieldKey", wrong) ?? string.Empty, n.String("kind", wrong) ?? string.Empty, n.RequiredId("observedId"));
            if (n.Errors.Count > 0 || result.Contains(read))
            {
                body.Errors["acknowledged"] = [wrong];
                break;
            }

            result.Add(read);
        }

        return result;
    }

    /// <summary>送られた知らせを欄の番号に直す。様式にない欄の符号は、どの知らせとも一致しない番号（0）にする。</summary>
    private static HashSet<Notice> Match(TemplateVersion template, List<(string Field, string Kind, Guid Observed)> sent) =>
        sent.Select(s => new Notice(template.Fields.FirstOrDefault(f => f.Key == s.Field)?.No ?? 0, s.Kind, s.Observed)).ToHashSet();

    // ---- 訂正・取消・破棄・確かめ（6.6・6.7） ----

    public Task<IResult> CorrectAsync(Guid id, JsonElement json, CancellationToken ct)
    {
        var body = RequestBody.Read(json, "requestId", "patientId", "encounterId", "baseVersionId");
        var (requestId, baseId) = (body.RequiredId("requestId"), body.RequiredId("baseVersionId"));
        return WriteAsync(id, body, async (document, all) =>
        {
            static object Started(DraftKey key) => new { versionNumber = key.Version, attemptNumber = key.Attempt, revision = 1 };
            if ((await store.CorrectionByRequestAsync(requestId, ct)) is [var earlier])
            {
                return earlier.DocumentId == id && all.Drafts[id].Single(d => d.Key == earlier).BaseVersionId == baseId ? Results.Ok(Started(earlier)) : RequestReused();
            }

            if (all.Cancellations.ContainsKey(id))
            {
                return Conflict("document-cancelled", "取消した文書です");
            }

            if (all.Latest(id) is not { } latest || latest.Id != baseId)
            {
                return Conflict("version-not-latest", "最新の版ではありません。読み直してください");
            }

            if (all.LiveDraft(id) is not null)
            {
                return Conflict("open-correction-exists", "訂正の下書きが既にあります");
            }

            var attempts = all.Drafts[id].Where(d => d.Key.Version == latest.Number + 1).Select(d => (int)d.Key.Attempt);
            var key = new DraftKey(id, latest.Number + 1, (short)(attempts.DefaultIfEmpty(0).Max() + 1));
            var content = all.VersionContents[latest.Id];
            await store.InsertDraftAsync(
                new DraftRow(key, document.PatientId, latest.TemplateVersionId, store.CurrentStaff.Value, latest.Id, null, requestId, 1, latest.EntryDate, latest.RoundKind, latest.RoundNumber,
                    default, null, false),
                content with { Sources = content.LiveSources.Select(s => s with { Id = Guid.CreateVersion7() }).ToList() }, ct);
            Record(AuditAction.DocumentCorrectionStarted, document);
            return await OkAsync(Started(key), ct, StatusCodes.Status201Created);
        }, ct);
    }

    public Task<IResult> CancelAsync(Guid id, JsonElement json, CancellationToken ct)
    {
        var body = RequestBody.Read(json, "requestId", "patientId", "encounterId", "versionId", "reason");
        var (requestId, versionId, reason) = (body.RequiredId("requestId"), body.RequiredId("versionId"), body.Reason("reason"));
        return WriteAsync(id, body, async (document, all) =>
        {
            if ((await store.CancellationByRequestAsync(requestId, ct)) is [var earlier])
            {
                return earlier.DocumentId == id && earlier.VersionId == versionId && earlier.Reason == reason ? Results.Ok(new { documentId = id, versionId }) : RequestReused();
            }

            if (all.Cancellations.ContainsKey(id))
            {
                return Conflict("document-cancelled", "取消した文書です");
            }

            if (all.Latest(id) is not { } latest || latest.Id != versionId)
            {
                return Conflict("version-not-latest", "最新の版ではありません。読み直してください");
            }

            if (all.LiveDraft(id) is not null)
            {
                return Conflict("open-correction-exists", "訂正の下書きがあります。先に破棄してください");
            }

            await store.InsertCancellationAsync(latest, reason, requestId, ct);
            Record(AuditAction.DocumentCancelled, document);
            return await OkAsync(new { documentId = id, versionId }, ct);
        }, ct);
    }

    /// <summary>破棄。書き手でない医師もできる（書き手が不在のときに、受付を取り消せなくなるのを避ける）。中身は返さない。</summary>
    public Task<IResult> DiscardAsync(Guid id, JsonElement json, CancellationToken ct)
    {
        var body = RequestBody.Read(json, "requestId", "patientId", "encounterId", "versionNumber", "attemptNumber", "reason");
        var (requestId, version, attempt, reason) = (body.RequiredId("requestId"), body.RequiredInt("versionNumber"), body.RequiredInt("attemptNumber"), body.Reason("reason"));
        return WriteAsync(id, body, async (document, all) =>
        {
            bool IsTarget(DraftKey key) => key.DocumentId == id && key.Version == version && key.Attempt == attempt;
            if ((await store.DiscardByRequestAsync(requestId, ct)) is [var earlier])
            {
                return IsTarget(earlier.Key) && earlier.Reason == reason ? Results.Ok(new { documentId = id }) : RequestReused();
            }

            if (all.LiveDraft(id) is not { } draft || !IsTarget(draft.Key))
            {
                return NoOpenDraft();
            }

            await store.InsertDiscardAsync(draft.Key, reason, requestId, ct);
            Record(AuditAction.DocumentDraftDiscarded, document);
            return await OkAsync(new { documentId = id }, ct);
        }, ct);
    }

    public Task<IResult> AcknowledgeAsync(Guid id, JsonElement json, CancellationToken ct)
    {
        var body = RequestBody.Read(json, "requestId", "patientId", "encounterId", "versionId", "acknowledged");
        var (requestId, versionId, sent) = (body.RequiredId("requestId"), body.RequiredId("versionId"), ReadNotices(body));
        return WriteAsync(id, body, async (document, all) =>
        {
            if (await store.AcksByRequestAsync(requestId, ct) is { Count: > 0 } earlier)
            {
                return all.Version(versionId) is { } seen && seen.DocumentId == id && earlier.All(a => a.VersionId == versionId)
                    && Match(all.TemplateOf(seen), sent).SetEquals(earlier.Select(a => new Notice(a.FieldNo, a.Kind, a.ObservedId))) ? Results.Ok(new { versionId }) : RequestReused();
            }

            if (all.Cancellations.ContainsKey(id))
            {
                return Conflict("document-cancelled", "取消した文書です");
            }

            if (all.Latest(id) is not { } latest || latest.Id != versionId)
            {
                return Conflict("version-not-latest", "最新の版ではありません。読み直してください");
            }

            var states = await sources.StatesAsync(new PatientId(document.PatientId), all.VersionContents[latest.Id].LiveSources.Select(s => s.Copy.Ref), ct);
            var notices = DocumentState.Unacknowledged(all, latest, states);
            if (notices.Count == 0 || !Match(all.TemplateOf(latest), sent).SetEquals(notices))
            {
                return Conflict("document-notices-changed", "知らせが変わりました。読み直してください");
            }

            await store.InsertAcksAsync(latest, notices, requestId, ct);
            Record(AuditAction.DocumentNoticesAcknowledged, document, AuditTargetType.DocumentVersion, versionId);
            return await OkAsync(new { versionId }, ct);
        }, ct);
    }

    // ---- 読み（7.1・9.1） ----

    /// <summary>文書を指す読みの、共通の手順：対象 → 患者・受付の照合 → 開く理由と閲覧の記録 → 中身。</summary>
    private async Task<IResult> ReadAsync(Guid id, HttpContext http, Func<DocumentRow, Task<IResult>> run, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var query = http.Request.Query;
        if (ParseId(query["patientId"]) is not { } patientId)
        {
            return Invalid("patientId", "患者を指定してください");
        }

        if (ParseId(query["encounterId"]) is not { } encounterId)
        {
            return Invalid("encounterId", "受付を指定してください");
        }

        await unitOfWork.BeginAsync(ct);
        Today = await store.TodayAsync(ct);
        if (await store.DocumentAsync(id, ct) is not { } document)
        {
            return Results.NotFound();
        }

        if (document.PatientId != patientId || document.EncounterId != encounterId)
        {
            return await DenyAsync(document, ContextMismatch());
        }

        return await OpenAsync(http.Request.Query["accessReason"], document.PatientId, new AuditTarget(AuditTargetType.Document, AuditTargetId.From(id)), ct) ?? await run(document);
    }

    /// <summary>患者を開いてよいかを確かめ、閲覧の記録を積む。null なら続けてよい。</summary>
    /// <param name="reason">開く理由（読みはクエリ、書き込みは本文の <c>accessReason</c>）。</param>
    private async Task<IResult?> OpenAsync(string? reason, Guid patient, AuditTarget target, CancellationToken ct)
    {
        var id = new PatientId(patient);
        var hasVisitToday = services.GetService<IPatientVisitInfo>() is { } visit && await visit.HasVisitTodayAsync(id, ct);
        switch (await access.OpenAsync(id, hasVisitToday, reason, target, ct))
        {
            case PatientOpenDecision.ReasonRequired:
                return Problem(StatusCodes.Status403Forbidden, "access-reason-required", "開く理由を選んでください");
            case PatientOpenDecision.InvalidReason:
                await unitOfWork.RollbackAsync(ct);
                return Invalid("accessReason", "開く理由の指定が正しくありません");
            default:
                return null;
        }
    }

    private Task<bool> CanReadContentAsync(CancellationToken ct) => staff.CanStaffPerformAsync(store.CurrentStaff, Operation.DocumentWriteView, ct);

    public Task<IResult> ReadAsync(Guid id, HttpContext http, CancellationToken ct) => ReadAsync(id, http, async document =>
    {
        var physician = await CanReadContentAsync(ct);
        if (physician)
        {
            // 中身と revision は別の文で読むので、間に保存が入ると「古い中身＋新しい revision」になり、見ていない中身を確定できてしまう（6.5）。
            // 書き込みと同じ文書のロックの下で読み、いつも同じ保存の中身と revision を返す（7.1）。
            await store.LockDocumentAsync(id, ct);
        }

        var draft = physician ? (await store.PatientAsync(document.PatientId, ct)).LiveDraft(id) : null;
        var content = draft is not null && draft.Author == store.CurrentStaff.Value ? await store.DraftContentAsync(draft.Key, ct) : null;
        var facts = (await reader.LoadAsync(new PatientId(document.PatientId), content, ct))!;
        var visit = (await encounters.GetAsync(new EncounterId(document.EncounterId), ct))!;

        // 渡せる状態の今の版だけ、渡す紙の中身を全職種に返す（渡せない版・古い版の中身は、医師でない職員に返さない。8.1）。
        var paper = facts.All.Latest(id) is { } latest && facts.HandoutBlock(latest) is null ? await reader.PaperAsync(facts, latest, null, ct) : null;
        return await OkAsync(reader.DocumentBody(facts, document, visit, Today, physician, content, paper), ct);
    }, ct);

    public Task<IResult> VersionsAsync(Guid id, HttpContext http, CancellationToken ct) => ReadAsync(id, http, async document =>
    {
        var physician = await CanReadContentAsync(ct);
        var facts = (await reader.LoadAsync(new PatientId(document.PatientId), null, ct))!;
        return await OkAsync(new { documentId = id, versions = DocumentReader.VersionsBody(facts, id, physician) }, ct);
    }, ct);

    public Task<IResult> VersionAsync(Guid id, Guid versionId, HttpContext http, CancellationToken ct) => ReadAsync(id, http, async document =>
    {
        var facts = (await reader.LoadAsync(new PatientId(document.PatientId), null, ct))!;
        if (facts.All.Version(versionId) is not { } version || version.DocumentId != id)
        {
            // 別の文書の版。中身を返さないので、閲覧の記録も残さない。
            await unitOfWork.RollbackAsync(ct);
            return Results.NotFound();
        }

        // 写しの窓が見せ、届いた紙と照らす紙（6.8）。fields・notices と同じ1回の読みから作る。渡せない版・印刷を止める版でも返す（止めるのは印刷の口）。
        // VersionBody に入れない：文書の読み（version）にも出てしまう。
        var body = DocumentReader.VersionBody(facts, version);
        body["documentId"] = document.Id;
        body["patientId"] = document.PatientId;
        body["copyPaper"] = await reader.PaperAsync(facts, version, DocumentReader.CopyOf(facts, version), ct);
        return await OkAsync(body, ct);
    }, ct);

    public Task<IResult> CandidatesAsync(Guid id, HttpContext http, CancellationToken ct)
    {
        var text = (string?)http.Request.Query["before"];
        var before = ParseDate(text);
        if (text is not null && before is null)
        {
            return Task.FromResult(Invalid("before", "日付の形が正しくありません"));
        }

        return ReadAsync(id, http, async document =>
        {
            var all = await store.PatientAsync(document.PatientId, ct);
            if (all.LiveDraft(id) is not { } draft || draft.Author != store.CurrentStaff.Value)
            {
                await unitOfWork.RollbackAsync(ct);
                return Conflict("no-open-draft", "自分の書きかけの下書きがありません");
            }

            var template = all.TemplateOf(draft);
            if (!await CanReadSourcesAsync(template.Fields.Select(SourceKindOf).OfType<string>(), ct))
            {
                await unitOfWork.RollbackAsync(ct);
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            if (await sources.CandidatesAsync(new PatientId(document.PatientId), template, before, ct) is not { } fields)
            {
                await unitOfWork.RollbackAsync(ct);
                return Unreadable();
            }

            return await OkAsync(DocumentReader.CandidatesBody(fields), ct);
        }, ct);
    }

    private static string? SourceKindOf(TemplateField f) => f.Kind switch
    {
        FieldKinds.DiseaseList => SourceKinds.Disease,
        FieldKinds.PrescriptionList => SourceKinds.Prescription,
        FieldKinds.LabList => SourceKinds.LabResult,
        FieldKinds.MeasurementList => SourceKinds.Preinterview,
        _ => f.Origin switch { ValueOrigins.Lab => SourceKinds.LabResult, ValueOrigins.Preinterview => SourceKinds.Preinterview, _ => null },
    };

    /// <summary>出所の種類ごとの読みの操作も持つか（8節）。文書を書けることだけを、出所を読んでよい理由にしない。</summary>
    private async Task<bool> CanReadSourcesAsync(IEnumerable<string> kinds, CancellationToken ct)
    {
        foreach (var kind in kinds.Distinct())
        {
            if (!await staff.CanStaffPerformAsync(store.CurrentStaff, kind switch
            {
                SourceKinds.Preinterview => Operation.PreinterviewRecordView,
                SourceKinds.LabResult => Operation.RecordHistoryReadView,
                SourceKinds.Disease => Operation.DiseaseReadView,
                _ => Operation.OrderConfirmView,
            }, ct))
            {
                return false;
            }
        }

        return true;
    }

    public Task<IResult> CopySourcesAsync(Guid id, HttpContext http, CancellationToken ct) => ReadAsync(id, http, async document =>
    {
        var facts = (await reader.LoadAsync(new PatientId(document.PatientId), null, ct))!;
        return await OkAsync(DocumentReader.CopySourcesBody(facts, id), ct);
    }, ct);

    public async Task<IResult> ListAsync(Guid patientId, HttpContext http, CancellationToken ct)
    {
        var kind = (string?)http.Request.Query["kind"];
        return kind is not null && !DocumentKinds.All.Contains(kind) ? Invalid("kind", "種類が正しくありません")
            : await ReadPatientAsync(patientId, http, AuditTargetType.PatientDocuments,
                async (facts, patient, physician) => await reader.ListBodyAsync(facts, patient, kind, Today, physician, ct), ct);
    }

    /// <summary>患者を指す読みの、共通の手順：患者 → 開く理由と閲覧の記録（対象の種類は口ごと。9.1）→ 中身。</summary>
    private async Task<IResult> ReadPatientAsync(
        Guid patientId, HttpContext http, AuditTargetType target, Func<DocumentFacts, PatientId, bool, Task<object>> body, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        await unitOfWork.BeginAsync(ct);
        Today = await store.TodayAsync(ct);
        if (patientId == Guid.Empty || !(await identities.GetCurrentAsync([new PatientId(patientId)], ct)).ContainsKey(new PatientId(patientId)))
        {
            return Results.NotFound();
        }

        if (await OpenAsync(http.Request.Query["accessReason"], patientId, new AuditTarget(target, AuditTargetId.From(patientId)), ct) is { } refused)
        {
            return refused;
        }

        var facts = (await reader.LoadAsync(new PatientId(patientId), null, ct))!;
        return await OkAsync(await body(facts, new PatientId(patientId), await CanReadContentAsync(ct)), ct);
    }
}
