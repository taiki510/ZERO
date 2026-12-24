using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;
using Npgsql;
using Zero.ImageFiles;
using Zero.Kernel.Identifiers;
using Zero.Modules.Audit;
using static Zero.Modules.Reception.Questionnaires.QuestionnaireDeps;

namespace Zero.Modules.Reception.Questionnaires;

/// <summary>
/// 問診の画像の受け取り（6.2a・6.3）と配信（7.3・7.5・7.6）。本文は multipart にせずバイト列そのもので受け、記憶の中だけで読む（一時ファイルを作らない。3.3）。
/// 本文を読み終え、部品 Zero.ImageFiles で確かめ、SHA-256 を計算するまでを、DB のトランザクションとロックの前に行う。
/// </summary>
internal static class QuestionnaireImageEndpoints
{
    /// <summary>1枚の大きさの上限（5 MiB）。受け付けの境目は、この値で <see cref="ReadLimitedAsync"/> が決める。</summary>
    public const int MaxBytes = 5 * 1024 * 1024;

    /// <summary>経路の上限。Kestrel は分割の転送の枠（塊ごとの長さの行と改行）も数えるので、枠の分だけ大きくする（PR #933 の動作確認 R1）。</summary>
    public const int MaxRequestBytes = MaxBytes + (64 * 1024);

    private static readonly string[] AcceptedContentTypes = ["image/jpeg", "image/png", "application/octet-stream"];
    private static readonly string[] ImageKinds = ["questionnaire", "brought_document"];
    private static readonly TimeSpan RejectionRecordTimeout = TimeSpan.FromSeconds(10);

    internal static async Task<IResult> AttachAsync(
        Guid questionnaireId, string? patientId, string? encounterId, string? expectedChangeNumber, string? kind, string? requestId, HttpContext http, QuestionnaireDeps d)
    {
        var ct = http.RequestAborted;
        if (!Guid.TryParse(patientId, out var patient) || !Guid.TryParse(encounterId, out var encounter) || !Guid.TryParse(requestId, out var request)
            || !int.TryParse(expectedChangeNumber, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var expected) || expected < 1
            || kind is null || !ImageKinds.Contains(kind) || patient == Guid.Empty || encounter == Guid.Empty || request == Guid.Empty)
        {
            return Problem(StatusCodes.Status400BadRequest, "questionnaire-image-query-invalid", "画像の添付の指定が正しくありません");
        }

        var (received, rejected) = await ReceiveAsync(http, d, Target(AuditTargetType.Questionnaire, questionnaireId));
        if (rejected is not null)
        {
            return rejected;
        }

        // 4〜7. トランザクション、ロック、照合、冪等キー、状態の確かめ、書き込み
        var (locked, error) = await QuestionnaireWriteEndpoints.LockForImageAsync(d, questionnaireId, encounter, patient, ct);
        if (error is not null)
        {
            return error;
        }

        var me = d.Me;
        var prior = await d.Store.RowsAsync(new NpgsqlCommand("""
            SELECT id, questionnaire_id, original_sha256, kind, change_number, width, height, media_type, transferred_from_image_id IS NOT NULL
            FROM reception.questionnaire_image WHERE attached_by = @by AND request_id = @r
            """), x => (Id: x.GetGuid(0), Q: x.GetGuid(1), Original: x.GetFieldValue<byte[]>(2), Kind: x.GetString(3), Change: x.GetInt32(4), W: x.GetInt32(5), H: x.GetInt32(6), Media: x.GetString(7), Moved: x.GetBoolean(8)),
            ct, ("by", me), ("r", request));
        if (prior.Count > 0)
        {
            var p = prior[0];
            if (p.Moved || p.Q != questionnaireId || p.Kind != kind || !p.Original.AsSpan().SequenceEqual(received!.OriginalSha))
            {
                return await d.RequestIdReusedAsync();
            }

            await d.Store.UnitOfWork.CommitAsync(ct);
            return Results.Ok(QuestionnaireWriteEndpoints.ImageCreated(p.Id, p.Change, p.W, p.H, p.Media));
        }

        if (locked!.ChangeNumber != expected)
        {
            return await d.ChangedAsync(locked.ChangeNumber);
        }

        if (locked.EncounterStatus == EncounterStatusCodes.Cancelled)
        {
            return await d.EncounterCancelledAsync();
        }

        if (await d.Store.LiveImageCountAsync(questionnaireId, ct) >= 10)
        {
            return await d.RefuseAsync(StatusCodes.Status409Conflict, "questionnaire-image-limit", "1つの問診に添付できる画像は10枚までです");
        }

        var next = locked.ChangeNumber + 1;
        Guid id;
        try
        {
            await d.Store.AddChangeAsync(questionnaireId, next, "image_attached", me, ct);
            id = await InsertImageAsync(d, questionnaireId, next, kind, request, locked.Link!.PatientId, received!, ct);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return await d.RequestIdReusedAsync();
        }

        if (await QuestionnaireWriteEndpoints.CommitImageAsync(d, ct) is { } failed)
        {
            return failed;
        }

        return Results.Json(QuestionnaireWriteEndpoints.ImageCreated(id, next, received!.Image.Width, received.Image.Height, received.MediaType), statusCode: StatusCodes.Status201Created);
    }

    /// <summary>受け取って確かめ終えた画像。OriginalSha は受け取ったバイト列（送り直しの見分け）、Sha は落とした後のもの。</summary>
    private sealed record ReceivedImage(byte[] Stored, InspectedImage Image, string MediaType, byte[] Sha, byte[] OriginalSha);

    /// <summary>
    /// 6.3 の1〜3：Content-Type、上限つきの読み、部品での確かめ、ハッシュ。2つの添付の口（6.2a・6.3）で同じものを使う。DB の業務の表には触れない。
    /// 拒んだときは、<paramref name="target"/>（パスの問診か受付）を対象に監査へ拒否を残した応答を返す。
    /// </summary>
    private static async Task<(ReceivedImage? Image, IResult? Rejected)> ReceiveAsync(HttpContext http, QuestionnaireDeps d, AuditTarget target)
    {
        var ct = http.RequestAborted;
        if (!MediaTypeHeaderValue.TryParse(http.Request.ContentType, out var contentType) || !AcceptedContentTypes.Contains(contentType.MediaType.Value?.ToLowerInvariant()))
        {
            return (null, Problem(StatusCodes.Status415UnsupportedMediaType, "questionnaire-image-format-unsupported", "JPEG か PNG の画像を添付してください"));
        }

        // 2. 本文を上限つきで記憶に読む
        byte[] original;
        if (http.Request.ContentLength is > MaxBytes)
        {
            return (null, await RejectAsync(d, target, StatusCodes.Status413PayloadTooLarge, "questionnaire-image-too-large", "画像が大きすぎます（5 MB まで）"));
        }

        try
        {
            original = await ReadLimitedAsync(http.Request.Body, ct);
        }
        catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return (null, await RejectAsync(d, target, StatusCodes.Status413PayloadTooLarge, "questionnaire-image-too-large", "画像が大きすぎます（5 MB まで）"));
        }

        if (original.Length > MaxBytes)
        {
            return (null, await RejectAsync(d, target, StatusCodes.Status413PayloadTooLarge, "questionnaire-image-too-large", "画像が大きすぎます（5 MB まで）"));
        }

        if (original.Length == 0)
        {
            return (null, await RejectAsync(d, target, StatusCodes.Status400BadRequest, "questionnaire-image-empty", "画像のファイルが空です"));
        }

        // 3. 部品で確かめる（宣言の Content-Type は判定に使わない）
        // 部品が例外で止まったときは結果なし（null）とし、下で「読めない」として拒む
        ImageInspectionResult? result;
        try
        {
            result = ImageFileInspector.Inspect(original, ImageLimits.Default);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            LogInspectorFailure(d.Logger, e.GetType().Name, original.Length);
            result = null;
        }

        if (result is not InspectedImage image)
        {
            var code = (result as ImageRejection)?.Code ?? ImageRejectionCode.Unreadable;
            return (null, code switch
            {
                ImageRejectionCode.FormatUnsupported => await RejectAsync(d, target, StatusCodes.Status415UnsupportedMediaType, "questionnaire-image-format-unsupported", "JPEG か PNG の画像を添付してください"),
                ImageRejectionCode.DimensionsTooLarge => await RejectAsync(d, target, StatusCodes.Status422UnprocessableEntity, "questionnaire-image-dimensions-too-large", "画像の画素が多すぎます"),
                _ => await RejectAsync(d, target, StatusCodes.Status422UnprocessableEntity, "questionnaire-image-unreadable", "画像として読めません"),
            });
        }

        var stored = image.SanitizedBytes;
        if (stored.Length > MaxBytes)
        {
            // 作り直した JPEG は、受け取ったものより数バイト大きくなりうる（上限ちょうどの画像。PR #933 のセキュリティ R1）。DB の CHECK で止まる前に拒む
            return (null, await RejectAsync(d, target, StatusCodes.Status413PayloadTooLarge, "questionnaire-image-too-large", "画像が大きすぎます（5 MB まで）"));
        }

        return (new ReceivedImage(stored, image, image.Format == ImageFormat.Jpeg ? "image/jpeg" : "image/png", SHA256.HashData(stored), SHA256.HashData(original)), null);
    }

    /// <summary>画像と中身の行を足す（変更の行は呼ぶ側が足した後）。監査の記録も積む。</summary>
    private static async Task<Guid> InsertImageAsync(QuestionnaireDeps d, Guid questionnaire, int change, string kind, Guid request, Guid patient, ReceivedImage received, CancellationToken ct)
    {
        var id = Guid.CreateVersion7();
        await d.Store.ExecuteAsync(new NpgsqlCommand("""
            INSERT INTO reception.questionnaire_image (id, tenant_id, questionnaire_id, change_number, change_kind, kind, media_type, byte_size, width, height, orientation, sha256, original_sha256, attached_by, request_id)
            VALUES (@id, @t, @q, @n, 'image_attached', @k, @m, @size, @w, @h, @o, @sha, @osha, @by, @r);
            INSERT INTO reception.questionnaire_image_content (tenant_id, image_id, byte_size, sha256, content) VALUES (@t, @id, @size, @sha, @bytes);
            """), ct, ("id", id), ("q", questionnaire), ("n", change), ("k", kind), ("m", received.MediaType), ("size", received.Stored.Length), ("w", received.Image.Width), ("h", received.Image.Height),
            ("o", (short)received.Image.Orientation), ("sha", received.Sha), ("osha", received.OriginalSha), ("by", d.Me), ("r", request), ("bytes", received.Stored));
        d.Recorder.Record(new AuditEvent(AuditAction.QuestionnaireImageAttached, AuditOutcome.Succeeded)
        {
            Patient = PatientId.From(patient), Target = Target(AuditTargetType.QuestionnaireImage, id),
        });
        return id;
    }

    // ---- 6.2a 問診の作成と最初の画像の添付 ----

    /// <summary>
    /// 問診のない受付への最初の添付。作成と添付を1つのトランザクションで行い、どこで断っても問診・変更・結び付け・画像を残さない
    /// （先に問診を作ると、画像が断られたときに中身のない問診が残る。PR #1125 の動作確認 M1）。
    /// </summary>
    internal static async Task<IResult> CreateWithImageAsync(EncounterId encounterId, string? patientId, string? kind, string? requestId, HttpContext http, QuestionnaireDeps d)
    {
        var ct = http.RequestAborted;
        if (!Guid.TryParse(patientId, out var patient) || !Guid.TryParse(requestId, out var request) || kind is null || !ImageKinds.Contains(kind) || patient == Guid.Empty || request == Guid.Empty)
        {
            return Problem(StatusCodes.Status400BadRequest, "questionnaire-image-query-invalid", "画像の添付の指定が正しくありません");
        }

        var encounter = encounterId.Value;
        var (received, rejected) = await ReceiveAsync(http, d, Target(AuditTargetType.Encounter, encounter));
        if (rejected is not null)
        {
            return rejected;
        }

        var rows = await d.Encounters.LockRowsAsync(encounterId, ct);
        if (rows is not { } r)
        {
            return await d.NotFoundAsync();
        }

        if (r.Encounter.PatientId.Value != patient)
        {
            return await d.MismatchAsync(patient, Target(AuditTargetType.Encounter, encounter));
        }

        // 送り直し：同じ職員・同じ requestId の問診と画像が、この口で作った1組で、受付・患者・種類・ファイルが同じときだけ、同じ答えを返す
        var me = d.Me;
        var prior = await d.Store.RowsAsync(new NpgsqlCommand("""
            SELECT q.id, i.id, i.width, i.height, i.media_type,
                   COALESCE(i.questionnaire_id = q.id AND i.change_number = 2 AND i.transferred_from_image_id IS NULL AND i.original_sha256 = @osha AND i.kind = @k
                            AND l.encounter_id = @e AND l.patient_id = @p, false)
            FROM (SELECT id, tenant_id FROM reception.questionnaire WHERE created_by = @by AND create_request_id = @r) q
            FULL JOIN (SELECT * FROM reception.questionnaire_image WHERE attached_by = @by AND request_id = @r) i ON true
            LEFT JOIN reception.questionnaire_link l ON l.tenant_id = q.tenant_id AND l.questionnaire_id = q.id AND l.link_number = 1
            """), x => x.GetBoolean(5) ? (Q: x.GetGuid(0), Image: x.GetGuid(1), W: x.GetInt32(2), H: x.GetInt32(3), Media: x.GetString(4)) : ((Guid Q, Guid Image, int W, int H, string Media)?)null,
            ct, ("by", me), ("r", request), ("osha", received!.OriginalSha), ("k", kind), ("e", encounter), ("p", patient));
        if (prior.Count > 0)
        {
            if (prior is not [{ } same])
            {
                return await d.RequestIdReusedAsync();
            }

            await d.Store.UnitOfWork.CommitAsync(ct);
            return Results.Ok(CreatedWithImage(same.Q, same.Image, same.W, same.H, same.Media));
        }

        if (r.State.Status == EncounterStatusCodes.Cancelled)
        {
            return await d.EncounterCancelledAsync();
        }

        if (await d.Store.LiveLinkOnEncounterAsync(encounter, ct) is { } live)
        {
            return await QuestionnaireWriteEndpoints.EncounterHasQuestionnaireAsync(d, live);
        }

        Guid questionnaire;
        Guid image;
        try
        {
            questionnaire = await QuestionnaireWriteEndpoints.InsertQuestionnaireAsync(d, encounter, patient, request, ct);
            await d.Store.AddChangeAsync(questionnaire, 2, "image_attached", me, ct);
            image = await InsertImageAsync(d, questionnaire, 2, kind, request, patient, received, ct);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return await d.RequestIdReusedAsync();
        }

        if (await QuestionnaireWriteEndpoints.CommitImageAsync(d, ct) is { } failed)
        {
            return failed;
        }

        return Results.Json(CreatedWithImage(questionnaire, image, received.Image.Width, received.Image.Height, received.MediaType), statusCode: StatusCodes.Status201Created);
    }

    private static Dictionary<string, object?> CreatedWithImage(Guid questionnaire, Guid image, int width, int height, string mediaType)
    {
        var body = QuestionnaireWriteEndpoints.ImageCreated(image, 2, width, height, mediaType);
        body["questionnaireId"] = questionnaire;
        return body;
    }

    /// <summary>上限を1バイトでも超えたところで止めて読む（Content-Length のない要求）。上限を超えたら上限+1 バイトの配列を返す。</summary>
    private static async Task<byte[]> ReadLimitedAsync(Stream body, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        while (true)
        {
            var read = await body.ReadAsync(chunk, ct);
            if (read == 0)
            {
                return buffer.ToArray();
            }

            buffer.Write(chunk, 0, read);
            if (buffer.Length > MaxBytes)
            {
                return new byte[MaxBytes + 1];
            }
        }
    }

    /// <summary>
    /// 2・3で拒んだ：DB の業務の表に何も書かず、監査に拒否を残す（対象はパスの問診か受付。患者IDと拒否の符号は入れない。6.3 の3・6.2a の1）。
    /// トランザクションの外で書き、要求の取り消し（RequestAborted）を渡さない。
    /// </summary>
    private static async Task<IResult> RejectAsync(QuestionnaireDeps d, AuditTarget target, int status, string type, string title)
    {
        using var timeout = new CancellationTokenSource(RejectionRecordTimeout);
        await d.Recorder.RecordFailureAsync(
            new AuditEvent(AuditAction.QuestionnaireImageRejected, AuditOutcome.Denied) { Target = target },
            timeout.Token);
        return Problem(status, type, title);
    }

    // ---- 配信 ----

    /// <summary>保存したバイト列を、固定の見出しで返す（7.3）。Content-Type は行の media_type だけ。</summary>
    internal static IResult Serve(HttpContext http, byte[] bytes, string mediaType)
    {
        var headers = http.Response.Headers;
        headers[HeaderNames.XContentTypeOptions] = "nosniff";
        headers[HeaderNames.ContentSecurityPolicy] = "default-src 'none'; sandbox; frame-ancestors 'none'";
        headers[HeaderNames.CacheControl] = "no-store";
        headers[HeaderNames.ContentDisposition] = mediaType == "image/png" ? "inline; filename=\"questionnaire-image.png\"" : "inline; filename=\"questionnaire-image.jpg\"";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        return Results.Bytes(bytes, mediaType);
    }

    internal static Task<List<(byte[] Bytes, string Media, string? Removal)>> ContentAsync(QuestionnaireDeps d, Guid questionnaire, Guid image, CancellationToken ct) =>
        d.Store.RowsAsync(new NpgsqlCommand("""
            SELECT c.content, i.media_type, r.reason_kind FROM reception.questionnaire_image i
            JOIN reception.questionnaire_image_content c ON c.tenant_id = i.tenant_id AND c.image_id = i.id
            LEFT JOIN reception.questionnaire_image_removal r ON r.tenant_id = i.tenant_id AND r.image_id = i.id
            WHERE i.questionnaire_id = @q AND i.id = @i
            """), x => (x.GetFieldValue<byte[]>(0), x.GetString(1), x.IsDBNull(2) ? null : x.GetString(2)), ct, ("q", questionnaire), ("i", image));

    /// <summary>7.3：照合の後、画像を (問診, 画像) の組で引く。wrong_patient で取り除いた画像は 409（中身なし）。</summary>
    internal static async Task<IResult> ContentOfLinkedAsync(
        Guid questionnaireId, Guid imageId, Guid? patientId, Guid? encounterId, string? accessReason, HttpContext http, QuestionnaireDeps d)
    {
        var ct = http.RequestAborted;
        if (patientId is not { } patient || encounterId is not { } encounter)
        {
            return Problem(StatusCodes.Status400BadRequest, "questionnaire-query-invalid", "患者と受付を指定してください");
        }

        await d.Store.UnitOfWork.BeginAsync(ct);
        var link = await d.Store.CurrentLinkAsync(questionnaireId, ct);
        if (link is null)
        {
            return await d.Store.ChangeNumberAsync(questionnaireId, ct) is null ? await d.NotFoundAsync() : await d.UnlinkedAsync(patient, Target(AuditTargetType.Questionnaire, questionnaireId));
        }

        if (link.PatientId != patient || link.EncounterId != encounter)
        {
            return await d.MismatchAsync(patient, Target(AuditTargetType.Questionnaire, questionnaireId));
        }

        var rows = await ContentAsync(d, questionnaireId, imageId, ct);
        if (rows.Count == 0)
        {
            return await d.NotFoundAsync();
        }

        if (rows[0].Removal == "wrong_patient")
        {
            return await d.RefuseAsync(StatusCodes.Status409Conflict, "questionnaire-image-misfiled", "この画像は別の患者のものとして取り除かれています");
        }

        // 中身を返す前に、閲覧の記録を共通の確かめに通す（受付が今日でなければ受付のない閲覧。理由の設定もここで効く。6.9）。
        // そのうえで、画像ごとの閲覧 questionnaire.image_viewed も残す（8節の表。どの画像を読んだかを辿るため）
        var linkedEncounter = await d.Store.EncounterAsync(link.EncounterId, ct) ?? throw new InvalidOperationException("結び付けの受付が見えません。");
        if (await d.OpenAsync(link.PatientId, await d.IsTodayAsync(linkedEncounter, ct), accessReason, Target(AuditTargetType.QuestionnaireImage, imageId), ct) is { } denied)
        {
            return denied;
        }

        d.Recorder.Record(new AuditEvent(AuditAction.QuestionnaireImageViewed, AuditOutcome.Succeeded)
        {
            Patient = PatientId.From(link.PatientId), Target = Target(AuditTargetType.QuestionnaireImage, imageId),
        });
        await d.Store.UnitOfWork.CommitAsync(ct);
        return Serve(http, rows[0].Bytes, rows[0].Media);
    }

    /// <summary>7.5：結び付いていない問診の画像。今の結び付けがあれば 404、画像を (問診, 画像) の組で引き、wrong_patient の画像も 404。</summary>
    internal static async Task<IResult> ContentOfUnlinkedAsync(Guid questionnaireId, Guid imageId, HttpContext http, QuestionnaireDeps d)
    {
        var ct = http.RequestAborted;
        await d.Store.UnitOfWork.BeginAsync(ct);
        if (await d.Store.ChangeNumberAsync(questionnaireId, ct) is null || await d.Store.CurrentLinkAsync(questionnaireId, ct) is not null)
        {
            return await d.NotFoundAsync();
        }

        var rows = await ContentAsync(d, questionnaireId, imageId, ct);
        if (rows.Count == 0)
        {
            return await d.NotFoundAsync();
        }

        if (rows[0].Removal == "wrong_patient")
        {
            // 7.5 の最後・6.9：この口では中身を返さない（7.6 の口で読む）。7.3 と同じ 409、閲覧の記録なし
            return await d.RefuseAsync(StatusCodes.Status409Conflict, "questionnaire-image-misfiled", "この画像は別の患者のものとして取り除かれています");
        }

        d.Recorder.Record(new AuditEvent(AuditAction.QuestionnaireUnlinkedViewed, AuditOutcome.Succeeded) { Target = Target(AuditTargetType.Questionnaire, questionnaireId) });
        await d.Store.UnitOfWork.CommitAsync(ct);
        return Serve(http, rows[0].Bytes, rows[0].Media);
    }

    /// <summary>7.6：移す先を待つ画像。wrong_patient で取り除き、まだ移していない画像だけ。</summary>
    internal static async Task<IResult> ContentOfMisfiledAsync(Guid imageId, HttpContext http, QuestionnaireDeps d)
    {
        var ct = http.RequestAborted;
        await d.Store.UnitOfWork.BeginAsync(ct);
        var rows = await d.Store.RowsAsync(new NpgsqlCommand("""
            SELECT c.content, i.media_type FROM reception.questionnaire_image i
            JOIN reception.questionnaire_image_content c ON c.tenant_id = i.tenant_id AND c.image_id = i.id
            JOIN reception.questionnaire_image_removal r ON r.tenant_id = i.tenant_id AND r.image_id = i.id AND r.reason_kind = 'wrong_patient'
            WHERE i.id = @i AND NOT EXISTS (SELECT 1 FROM reception.questionnaire_image t WHERE t.tenant_id = i.tenant_id AND t.transferred_from_image_id = i.id)
            """), x => (Bytes: x.GetFieldValue<byte[]>(0), Media: x.GetString(1)), ct, ("i", imageId));
        if (rows.Count == 0)
        {
            return await d.NotFoundAsync();
        }

        d.Recorder.Record(new AuditEvent(AuditAction.QuestionnaireMisfiledImageViewed, AuditOutcome.Succeeded) { Target = Target(AuditTargetType.QuestionnaireImage, imageId) });
        await d.Store.UnitOfWork.CommitAsync(ct);
        return Serve(http, rows[0].Bytes, rows[0].Media);
    }
}
