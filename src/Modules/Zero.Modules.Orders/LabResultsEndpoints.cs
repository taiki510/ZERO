using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.LabResultFiles;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Patients;
using Zero.Modules.Reception;

namespace Zero.Modules.Orders;

/// <summary>
/// 検査結果の取り込みと照合の API（docs/specs/lab-results-import.md 6・7節、#533、ADR-0045）。判定の順は検査の指示と同じ：
/// 認証 → 操作の権限（403）→ 対象の取得（404。別の医療機関の ID は存在しない ID と同じ応答）→ 入力の検査（400）→ 照合（409 lab-result-context-mismatch）→ 業務の判断（409）。
/// 書き込みの 409 は中身を返さない。取り込みの口はファイルを記憶にだけ読み、一時ファイルに書かない（3.2）：multipart の部分を1つずつ読み、上限を数えながら配列に写す。
/// </summary>
internal static partial class LabResultsEndpoints
{
    private static readonly TimeSpan DenialRecordTimeout = TimeSpan.FromSeconds(10);

    /// <summary>取り込みの本文の上限（ファイルの 1 MiB と multipart の分。3.2）。</summary>
    private const int MaxUploadBodyBytes = LabResultFileLimits.MaxFileBytes + (64 * 1024);

    private const string FormatName = "zero-fictional-v1";

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/lab-result-imports", ListImportsAsync).RequireOperation(Operation.LabResultImportView);
        api.MapPost("/lab-result-imports", ImportAsync).RequireOperation(Operation.LabResultImport)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxUploadBodyBytes));
        api.MapGet("/lab-reports/unmatched", UnmatchedAsync).RequireOperation(Operation.LabResultImportView);
        // 60秒ごとの自動の読みに使うので、無操作の時刻を進めない（ADR-0032 の決定4。7.9）。
        api.MapGet("/lab-reports/unmatched/count", UnmatchedCountAsync).RequireOperation(Operation.LabResultImportView).WithMetadata(DoesNotExtendSessionMetadata.Instance);
        api.MapPost("/lab-reports/search", SearchReportsAsync).RequireOperation(Operation.LabResultImportView);
        api.MapGet("/lab-reports/{reportId:guid}", DetailAsync).RequireAnyOperation(Operation.LabResultImportView, Operation.RecordHistoryReadView);
        api.MapGet("/lab-reports/{reportId:guid}/link-preview", PreviewAsync).RequireOperation(Operation.LabResultImportView);
        api.MapPost("/lab-reports/{reportId:guid}/links", LinkAsync).RequireOperation(Operation.LabResultImport);
        api.MapPost("/lab-reports/{reportId:guid}/links/{linkNo}/unlink", UnlinkAsync).RequireOperation(Operation.LabResultImport);
        api.MapGet("/admin/lab-result-sources", ListSourcesAsync).RequireOperation(Operation.SettingsRead);
        api.MapPost("/admin/lab-result-sources", CreateSourceAsync).RequireOperation(Operation.SettingsUpdate);
        api.MapPut("/admin/lab-result-sources/{sourceId:guid}", UpdateSourceAsync).RequireOperation(Operation.SettingsUpdate);
        MapReview(api);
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

    private static IResult Conflict(string type, string title) => Problem(StatusCodes.Status409Conflict, type, title);

    private static IResult BadRequest(string type, string title) => Problem(StatusCodes.Status400BadRequest, type, title);

    private static bool IsUniqueViolation(Exception ex) => ex is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static Guid ReadGuid(RequestBody input, string name, string message)
    {
        if (Guid.TryParse(input.String(name, message), out var value) && value != Guid.Empty)
        {
            return value;
        }

        input.Errors[name] = [message];
        return Guid.Empty;
    }

    /// <summary>識別子の並び。省略・null は空と読み、重なりは1つと数える。並びでない・識別子でないものがあれば誤りにする。</summary>
    private static HashSet<Guid> ReadGuidSet(RequestBody input, string name, string message)
    {
        var values = new HashSet<Guid>();
        if (input.Element(name) is not { } element)
        {
            return values;
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            input.Errors[name] = [message];
            return values;
        }

        foreach (var item in element.EnumerateArray())
        {
            if (ReadGuidText(item) is not { } value)
            {
                input.Errors[name] = [message];
                return values;
            }

            values.Add(value);
        }

        return values;
    }

    private static Guid? ReadGuidText(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        try
        {
            return Guid.TryParse(element.GetString(), out var value) && value != Guid.Empty ? value : null;
        }
        catch (InvalidOperationException)
        {
            return null; // UTF-8 として読めない文字列（#221）
        }
    }

    /// <summary>理由の文字（1〜500文字、空白だけでない、改行・タブのほかの制御文字なし）。null は「理由なし」。</summary>
    private static string? ReadReason(RequestBody input, string message)
    {
        var reason = input.String("reason", message);
        if (reason is null)
        {
            return null;
        }

        if (!LabTextRules.IsValidReasonText(reason))
        {
            input.Errors["reason"] = [message];
            return null;
        }

        return LabTextRules.IsBlankReason(reason) ? null : reason;
    }

    private static async Task<Func<Guid, object>> StaffRefsAsync(IStaffDirectory staff, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var names = await staff.GetDisplayNamesAsync(ids.Distinct().Select(StaffId.From).ToList(), ct);
        return id => new { staffId = id, displayName = names.TryGetValue(StaffId.From(id), out var name) ? name : null };
    }

    private static string SexCode(Sex sex) => sex switch
    {
        Sex.Male => "male",
        Sex.Female => "female",
        Sex.Other => "other",
        _ => "unknown",
    };

    /// <summary>患者の情報を返す読みの前に、閲覧の記録を積む（REQ-702。患者の画面と同じく、今日の受付があれば理由なしで開ける）。null なら続けてよい。</summary>
    private static async Task<IResult?> OpenPatientAsync(HttpContext context, PatientId patient, string? accessReason, IPatientAccessAudit access, IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        var visit = context.RequestServices.GetService<IPatientVisitInfo>();
        var hasVisitToday = visit is not null && await visit.HasVisitTodayAsync(patient, ct);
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

    /// <summary>
    /// 1つの報告の読み（7.4・7.7）で開く患者の全員について、閲覧の記録を積む。理由は1回の読みに1つ（7節「開く理由が要るときの形」）。
    /// 理由の要る患者がいれば、1人目で止めずに全員を確かめ（拒否の記録は患者ごとに残る）、403 に患者の ID と結び付けの番号だけを返す（氏名・生年月日・患者番号は入れない）。
    /// このとき、受付のある患者の成功の記録も残さない（中身を返さないため）。null なら続けてよい。
    /// </summary>
    private static async Task<IResult?> OpenReportPatientsAsync(HttpContext context, IEnumerable<(PatientId Patient, List<short> LinkNos)> patients, string? accessReason,
        IPatientAccessAudit access, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var visit = context.RequestServices.GetService<IPatientVisitInfo>();
        var reasonRequired = new List<object>();
        foreach (var (patient, linkNos) in patients)
        {
            var hasVisitToday = visit is not null && await visit.HasVisitTodayAsync(patient, ct);
            switch (await access.OpenAsync(patient, hasVisitToday, accessReason, ct))
            {
                case PatientOpenDecision.ReasonRequired:
                    reasonRequired.Add(new { patientId = patient.Value, linkNos });
                    break;
                case PatientOpenDecision.InvalidReason:
                    await unitOfWork.RollbackAsync(ct);
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["accessReason"] = ["開く理由の指定が正しくありません"] });
                default:
                    break;
            }
        }

        if (reasonRequired.Count == 0)
        {
            return null;
        }

        await unitOfWork.RollbackAsync(ct); // 拒否の後に積んだ成功の記録を捨てる
        return Problem(StatusCodes.Status403Forbidden, "access-reason-required", "開く理由を選んでください",
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["accessReasonPatients"] = reasonRequired });
    }

    /// <summary>
    /// 取り違えの未遂（本文の患者が、指示・結び付けの患者と違う）を、開いていたトランザクションを取り消した後の新しいトランザクションで、
    /// 拒否の記録と監査（denied）に残す（8節）。患者は指示・結び付けの行の値（本文の値ではない）。
    /// </summary>
    private static async Task<IResult> ContextMismatchAsync(IUnitOfWork unitOfWork, IAuthorizationDenialLog denials, IAuditRecorder recorder, AuditAction action,
        PatientId patient, Guid reportId)
    {
        using (var timeout = new CancellationTokenSource(DenialRecordTimeout))
        {
            await unitOfWork.RollbackAsync(timeout.Token);
            await unitOfWork.BeginAsync(timeout.Token);
            await denials.RecordAsync("order.lab_result_context_mismatch", timeout.Token);
            recorder.Record(new AuditEvent(action, AuditOutcome.Denied) { Patient = patient, Target = ReportTarget(reportId) });
            await unitOfWork.CommitAsync(timeout.Token);
        }

        return Conflict("lab-result-context-mismatch", "選んだ患者と、検査の指示・結び付けの患者が違います。並べ直してください");
    }

    private static AuditTarget ReportTarget(Guid reportId) => new(AuditTargetType.LabReport, AuditTargetId.From(reportId));

    // ---- 取り込み（6.1・7.2） ----

    private sealed record Upload(byte[]? File, string? FileName, string? RequestId, int Status, string? ErrorCode);

    private static string RejectionTitle(string code) => code switch
    {
        "file-too-large" => "ファイルが大きすぎます（1 MiB まで）",
        "file-empty" => "ファイルが空です",
        "file-missing" => "ファイルが選ばれていません",
        "file-name-invalid" => "ファイルの名前に使えない文字があります",
        "multipart-invalid" => "送られた形が正しくありません",
        "encoding-invalid" => "文字の形（UTF-8）が正しくありません",
        "trailer-missing" => "終わりの行がありません（途中で切れたファイルの疑い）",
        "trailer-count-mismatch" => "終わりの行の件数と結果の行の数が合いません",
        "empty-line" => "空の行があります",
        "format-unknown" => "形式が違います",
        "format-version-unsupported" => "形式の版に対応していません",
        "field-count" => "欄の数が違います",
        "field-invalid" => "決まりに合わない欄があります",
        "too-many-rows" => "結果の行が多すぎます（5,000 行まで）",
        "line-too-long" => "長すぎる行があります（2,000 バイトまで）",
        "too-many-reports" => "報告が多すぎます（1,000 件まで）",
        "report-inconsistent" => "同じ受付番号の行で、患者・日付が違います",
        "duplicate-item" => "同じ受付番号の中で項目が重なっています",
        "source-unknown" => "登録していない検査会社のファイルです",
        "source-inactive" => "使っていない検査会社のファイルです",
        "report-identity-changed" => "前に取り込んだ報告と、患者・指示・採取日の欄が違う訂正があります",
        "report-item-missing" => "前に取り込んだ報告にあった項目が、訂正にありません",
        "report-date-regressed" => "前に取り込んだ報告より報告日の古い訂正があります",
        _ => "取り込めませんでした",
    };

    /// <summary>拒んだ取り込みの、ファイルの大きさと要約値（ファイルを読めたときだけ。読む前・読む途中で止めたときは無し）。</summary>
    private readonly record struct RejectedFile(int Size, byte[] Sha256)
    {
        public static RejectedFile Of(byte[] file) => new(file.Length, SHA256.HashData(file));
    }

    /// <summary>
    /// 取り込みを拒む。取り込みは何も書いていない（開いていたトランザクションを取り消す）。新しいトランザクションで、拒否の符号・行・欄・受付番号と
    /// ファイルの大きさ・要約値を拒んだ取り込みの行（orders.lab_result_import_rejection。5.5）に残し、その行を対象にした監査 lab_result.import_rejected を書く（8節）。
    /// ファイルの名前・氏名・値は、どちらにも入れない。応答は { type, title, status, code, line?, field?, accessionNo? }（値は返さない）。
    /// </summary>
    private static async Task<IResult> RejectAsync(LabResultStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder, RejectedFile? file, int status, string code,
        int? line = null, string? field = null, string? accessionNo = null, IReadOnlyList<NewRejectionReport>? blockedReports = null)
    {
        await unitOfWork.RollbackAsync(CancellationToken.None);
        var rejectionId = Guid.NewGuid();
        try
        {
            await store.InsertImportRejectionAsync(rejectionId, code, line, field, accessionNo, file?.Size, file?.Sha256, CancellationToken.None);
            await store.InsertRejectionReportsAsync(rejectionId, blockedReports ?? [], CancellationToken.None); // 拒んだ訂正の子の行（lab-results-review.md 5.7）
            recorder.Record(new AuditEvent(AuditAction.LabResultImportRejected, AuditOutcome.Failed)
            {
                Target = new AuditTarget(AuditTargetType.LabResultImportRejection, AuditTargetId.From(rejectionId)),
            });
            await unitOfWork.CommitAsync(CancellationToken.None);
        }
        catch
        {
            await unitOfWork.RollbackAsync(CancellationToken.None);
            throw;
        }

        var extra = new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = code };
        if (line is not null)
        {
            extra["line"] = line;
        }

        if (field is not null)
        {
            extra["field"] = field;
        }

        if (accessionNo is not null)
        {
            extra["accessionNo"] = accessionNo;
        }

        return Problem(status, code, RejectionTitle(code), extra);
    }

    /// <summary>
    /// multipart/form-data の本文を、部分ごとに記憶にだけ読む（ASP.NET Core のフォームの束ね・読み込み・本文の写しを使わない。既定の閾値を超える部分が一時フォルダのファイルに書かれるため。3.2）。
    /// file の部分は上限を数えながら配列に写し、1バイトでも超えたらそこで読むのをやめる。知らない部分・2つ目の file は拒む。
    /// </summary>
    private static async Task<Upload> ReadUploadAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength > MaxUploadBodyBytes)
        {
            return new Upload(null, null, null, StatusCodes.Status413PayloadTooLarge, "file-too-large");
        }

        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var mediaType)
            || !mediaType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)
            || HeaderUtilities.RemoveQuotes(mediaType.Boundary).Value is not { Length: > 0 and <= 70 } boundary)
        {
            return new Upload(null, null, null, StatusCodes.Status400BadRequest, "multipart-invalid");
        }

        var reader = new MultipartReader(boundary, request.Body);
        byte[]? file = null;
        string? fileName = null;
        string? requestId = null;
        var buffer = new byte[16 * 1024];
        while (await reader.ReadNextSectionAsync(ct) is { } section)
        {
            if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                || !disposition.DispositionType.Equals("form-data", StringComparison.OrdinalIgnoreCase))
            {
                return new Upload(null, null, null, StatusCodes.Status400BadRequest, "multipart-invalid");
            }

            var name = HeaderUtilities.RemoveQuotes(disposition.Name).Value;
            if (name == "file" && file is null && disposition.IsFileDisposition())
            {
                fileName = disposition.FileNameStar.HasValue ? disposition.FileNameStar.Value : HeaderUtilities.RemoveQuotes(disposition.FileName).Value;
                using var memory = new MemoryStream();
                int read;
                while ((read = await section.Body.ReadAsync(buffer, ct)) > 0)
                {
                    if (memory.Length + read > LabResultFileLimits.MaxFileBytes)
                    {
                        return new Upload(null, null, null, StatusCodes.Status413PayloadTooLarge, "file-too-large");
                    }

                    memory.Write(buffer, 0, read);
                }

                file = memory.ToArray();
            }
            else if (name == "requestId" && requestId is null)
            {
                var total = 0;
                int read;
                var text = new byte[100];
                while ((read = await section.Body.ReadAsync(buffer, ct)) > 0)
                {
                    if (total + read > text.Length)
                    {
                        return new Upload(null, null, null, StatusCodes.Status400BadRequest, "multipart-invalid");
                    }

                    Array.Copy(buffer, 0, text, total, read);
                    total += read;
                }

                requestId = Encoding.ASCII.GetString(text, 0, total);
            }
            else
            {
                return new Upload(null, null, null, StatusCodes.Status400BadRequest, "multipart-invalid");
            }
        }

        return file is null
            ? new Upload(null, null, requestId, StatusCodes.Status400BadRequest, "file-missing")
            : new Upload(file, fileName, requestId, 0, null);
    }

    /// <summary>職員が選んだファイルの名前（5.2）。書き出しの取り込みと同じ関数（tenant-export.md 20.5 の (V)）。</summary>
    private static bool IsValidFileName(string? name) => LabTextRules.IsValidFileName(name);

    private static async Task<IResult> ImportAsync(
        HttpContext context, LabResultStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder, IPatientIdentityMatching patients, IEncounterProgress progress, IStaffDirectory staffDirectory,
        CancellationToken ct)
    {
        // 1. 上限つきで本文を記憶にだけ読む。
        Upload upload;
        try
        {
            upload = await ReadUploadAsync(context.Request, ct);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            upload = new Upload(null, null, null, StatusCodes.Status413PayloadTooLarge, "file-too-large");
        }
        catch (InvalidDataException)
        {
            upload = new Upload(null, null, null, StatusCodes.Status400BadRequest, "multipart-invalid");
        }

        if (upload.ErrorCode is { } uploadError)
        {
            return await RejectAsync(store, unitOfWork, recorder, null, upload.Status, uploadError);
        }

        if (!Guid.TryParse(upload.RequestId, out var requestId) || requestId == Guid.Empty)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["requestId"] = ["要求の識別子が正しくありません"] });
        }

        var file = upload.File!;
        if (file.Length == 0)
        {
            return await RejectAsync(store, unitOfWork, recorder, RejectedFile.Of(file), StatusCodes.Status400BadRequest, "file-empty");
        }

        if (!IsValidFileName(upload.FileName))
        {
            return await RejectAsync(store, unitOfWork, recorder, RejectedFile.Of(file), StatusCodes.Status400BadRequest, "file-name-invalid");
        }

        // 2. 取り込む日を DB から読み、DB に書く前に、部品にファイル全体を渡して4節のすべての決まりを確かめる。
        var importDate = await store.ImportDateAsync(ct);
        var read = LabResultFileReader.Read(file, LabResultFileFormat.ZeroFictionalV1, importDate);
        if (read.Rejection is { } rejection)
        {
            await unitOfWork.RollbackAsync(ct);
            return await RejectAsync(store, unitOfWork, recorder, RejectedFile.Of(file),
                rejection.Code == "file-too-large" ? StatusCodes.Status413PayloadTooLarge : StatusCodes.Status400BadRequest, rejection.Code, rejection.Line, rejection.Field);
        }

        var parsed = read.File!;
        var sha = SHA256.HashData(file);
        return await ImportParsedAsync(parsed, sha, file.Length, upload.FileName!, requestId, store, unitOfWork, recorder, patients, progress, staffDirectory, retried: false, ct);
    }

    private static async Task<IResult> ImportParsedAsync(
        LabResultFile parsed, byte[] sha, int size, string fileName, Guid requestId, LabResultStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IPatientIdentityMatching patients, IEncounterProgress progress, IStaffDirectory staffDirectory, bool retried, CancellationToken ct)
    {
        // 3. 医療機関の取り込みの勧告ロックの下で、冪等キーと同じファイルを見る（どちらも何も書かない）。
        await store.LockImportsAsync(ct);
        var staff = store.CurrentStaff.Value;
        if (await store.ImportByRequestAsync(staff, requestId, ct) is { } previous && !previous.FileSha256.AsSpan().SequenceEqual(sha))
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("request-id-reused", "この要求は既に別の内容で受け付けています");
        }

        if (await store.ImportByShaAsync(sha, ct) is { } same)
        {
            // 先に取り込んだ職員（送り直した職員ではない。13.13 の A7）。
            var importer = await StaffRefsAsync(staffDirectory, [same.ImportedBy], ct);
            recorder.Record(new AuditEvent(AuditAction.LabResultImportDuplicate, AuditOutcome.Succeeded)
            {
                Target = new AuditTarget(AuditTargetType.LabResultImport, AuditTargetId.From(same.Id)),
            });
            await unitOfWork.CommitAsync(ct);
            return Results.Ok(ImportJson(same, importer, alreadyImported: true));
        }

        // 4. 検査会社が登録済みで使っているものか。
        var source = await store.SourceByCodeAsync(parsed.SourceCode, ct);
        if (source is null || source.Format != FormatName)
        {
            await unitOfWork.RollbackAsync(ct);
            return await RejectAsync(store, unitOfWork, recorder, new RejectedFile(size, sha), StatusCodes.Status400BadRequest, "source-unknown", 1, "sourceCode");
        }

        if (!source.Active)
        {
            await unitOfWork.RollbackAsync(ct);
            return await RejectAsync(store, unitOfWork, recorder, new RejectedFile(size, sha), StatusCodes.Status400BadRequest, "source-inactive", 1, "sourceCode");
        }

        // 5. 同じ検査会社・受付番号の報告が既にあれば、中身の要約値をその報告のどの改訂とも比べる（lab-results-review.md 6.4）。どれかと同じなら数えるだけ。
        //    どれとも違えば訂正。識別の欄・項目の欠け・報告日の戻りを、最初の違反で止めずにすべての報告で確かめ、1つでも違えばファイル全体を拒む
        //    （既にある報告に当たる中身の違う報告を、すべて拒んだ訂正の子の行に残す。5.7）。
        var existing = await store.ExistingReportStatesAsync(source.Id, parsed.Reports.Select(r => r.AccessionNo).ToList(), ct);
        var fresh = new List<(LabResultFileReport Report, byte[] ContentSha)>();
        var corrections = new List<(LabResultFileReport Report, ExistingReportState State, byte[] ContentSha)>();
        var blockedReports = new List<NewRejectionReport>();
        (string Code, int Line, string Field, string Accession)? firstViolation = null;
        var duplicates = 0;
        foreach (var report in parsed.Reports)
        {
            var contentSha = SHA256.HashData(Encoding.UTF8.GetBytes(report.ContentCanonical));
            if (!existing.TryGetValue(report.AccessionNo, out var state))
            {
                fresh.Add((report, contentSha));
                continue;
            }

            if (state.RevisionShas.Any(s => s.AsSpan().SequenceEqual(contentSha)))
            {
                duplicates++;
                continue;
            }

            var violation = LabReportCorrections.Violation(report, state);
            if (violation is { } found)
            {
                firstViolation ??= (found.Code, found.Line, found.Field, report.AccessionNo);
                blockedReports.Add(new NewRejectionReport(state.Report.Id, found.Reason, contentSha));
            }
            else
            {
                blockedReports.Add(new NewRejectionReport(state.Report.Id, "blocked-by-other", contentSha));
                corrections.Add((report, state, contentSha));
            }
        }

        if (firstViolation is { } first)
        {
            await unitOfWork.RollbackAsync(ct);
            return await RejectAsync(store, unitOfWork, recorder, new RejectedFile(size, sha), StatusCodes.Status400BadRequest, first.Code, first.Line, first.Field,
                first.Accession, blockedReports);
        }

        // 6・7. 照合に使う指示の受付を ID の順にロックし、ロックの下で指示の状態を読み直して照合を決める。
        //      指示の識別子は、ID か、この医療機関の依頼番号（specimen-collection.md 4.4.1）。番号の行は追記だけなので、ロックする受付を決めるために先に引いてよい。
        var orderNumbers = fresh.Select(f => LabOrderNumber.TryParseExact(f.Report.OrderRef, out var n) ? (LabOrderNumber?)n : null).OfType<LabOrderNumber>().Distinct().ToList();
        var orderByNumber = await store.OrdersByNumberAsync(orderNumbers, ct);
        LabFileOrderRef FileOrderOf(LabResultFileReport report) =>
            LabFileOrderRef.Read(report.OrderRef, n => orderByNumber.TryGetValue(n, out var found) ? found : null);
        var orderIds = fresh.Select(f => FileOrderOf(f.Report).Order?.Value).OfType<Guid>().Distinct().ToList();
        var beforeLock = await store.OrderFactsAsync(orderIds, ct);
        foreach (var encounter in beforeLock.Values.Select(o => o.EncounterId).Distinct().Order())
        {
            _ = await progress.LockAsync(EncounterId.From(encounter), ct);
        }

        var orders = await store.OrderFactsAsync(orderIds, ct);
        var numbers = fresh.Select(f => PatientNumber.TryParse(f.Report.PatientNumber, out var n) ? (PatientNumber?)n : null).OfType<PatientNumber>().Distinct().ToList();
        var byNumber = await patients.FindByNumbersAsync(numbers, ct);
        // 前に取り消した検体の送り直し（6.2 の12）の材料。受付のロックの後に読む（同じ受付の指示の取消は、ここまでに確定しているか、この取り込みの後になる）。
        var undone = (await store.UndoneLinksOfPatientsAsync(byNumber.Values.Select(p => p.PatientId.Value).Distinct().ToList(), ct)).Select(u => u.Link).ToList();

        var importId = Guid.NewGuid();
        var newReports = new List<NewLabReport>();
        var newResults = new List<NewLabResult>();
        var newLinks = new List<NewLabResultLink>();
        var autoLinked = new List<(Guid ReportId, PatientId Patient)>();
        foreach (var (report, contentSha) in fresh)
        {
            var outcome = LabResultMatching.Auto(report, FileOrderOf(report), orders, byNumber, undone);
            var reportId = Guid.NewGuid();
            newReports.Add(new NewLabReport(reportId, report.AccessionNo, report.OrderRef.Length == 0 ? null : report.OrderRef,
                report.PatientNumber.Length == 0 ? null : report.PatientNumber, report.SubjectName, report.SubjectNameKana, report.BirthDate, report.Sex, report.CollectedOn,
                report.ReportedOn, contentSha, outcome.Reason is null ? "linked" : "unmatched", outcome.Reason));
            // 項目の順（5.3）：ファイルの行の順に 1..n（読む部品は項目を符号の順で返すので、行の番号で並べ直す）。
            short itemNo = 0;
            foreach (var item in report.Items.OrderBy(i => i.Line))
            {
                itemNo++;
                newResults.Add(new NewLabResult(reportId, item.ItemCode, item.ItemName, item.Kind == LabResultValueKind.Numeric ? "numeric" : "text",
                    new LabResultValue(item.ValueText, item.ValueNumeric), new LabResultUnit(item.Unit), item.ReferenceLow, item.ReferenceHigh, item.ReferenceText,
                    item.LabFlag, itemNo));
            }

            if (outcome is { Reason: null, Order: { } order, Patient: { } patient })
            {
                newLinks.Add(new NewLabResultLink(reportId, 1, patient.PatientId.Value, order.Id, order.CurrentAuthor!.Value, "auto", patient.Version, false, null, null));
                autoLinked.Add((reportId, patient.PatientId));
            }
        }

        // 訂正を受ける報告の勧告ロックを報告 ID の順に取る（6.4 の4。受付の行のロックの後。確認・手の結び付けと順が逆にならない）。
        // 値は取り込みの勧告ロックの下でしか変わらないので、比べ（2・3）はロックの前に読んだもののまま使える。
        foreach (var reportId in corrections.Select(c => c.State.Report.Id).Order())
        {
            await store.LockReportAsync(reportId, ct);
        }

        var correctionRows = new List<(Guid Id, Guid ReportId, short RevisionNo, DateOnly ReportedOn, byte[] Sha, short Changed, short Added, Guid? LivePatient)>();
        foreach (var (report, state, contentSha) in corrections)
        {
            var correctionId = Guid.NewGuid();
            short changed = 0;
            short added = 0;
            // 項目の順（5.3・6.4）：既にある項目は版1の番号のまま。訂正で初めて現れた項目は、今の最大の番号の次から訂正のファイルの行の順に付ける。
            // 今の値は取り込みの勧告ロックの下で読んだもので、同じ報告への訂正どうしで番号は重ならない。
            var lastItemNo = state.CurrentValues.Count == 0 ? (short)0 : state.CurrentValues.Values.Max(v => v.ItemNo);
            foreach (var item in report.Items.OrderBy(i => i.Line))
            {
                var current = state.CurrentValues.GetValueOrDefault(item.ItemCode);
                var next = new NewLabResult(state.Report.Id, item.ItemCode, item.ItemName, item.Kind == LabResultValueKind.Numeric ? "numeric" : "text",
                    new LabResultValue(item.ValueText, item.ValueNumeric), new LabResultUnit(item.Unit), item.ReferenceLow, item.ReferenceHigh, item.ReferenceText,
                    item.LabFlag, current?.ItemNo ?? 0, CorrectionId: correctionId);
                if (current is null)
                {
                    lastItemNo++;
                    newResults.Add(next with { ItemNo = lastItemNo });
                    added++;
                }
                else if (!LabReportCorrections.SameValue(current, next))
                {
                    newResults.Add(next with { VersionNumber = (short)(current.VersionNumber + 1) });
                    changed++;
                }
            }

            correctionRows.Add((correctionId, state.Report.Id, (short)(state.LastRevisionNo + 1), report.ReportedOn, contentSha, changed, added, state.LivePatientId));
        }

        try
        {
            await store.InsertImportAsync(importId, source.Id, sha, size, fileName, parsed.SenderBatchId, parsed.CreatedAt, parsed.ResultRowCount, parsed.Reports.Count,
                fresh.Count, newLinks.Count, fresh.Count - newLinks.Count, duplicates, corrections.Count, requestId, ct);
            await store.InsertReportsAsync(source.Id, importId, newReports, ct);
            foreach (var c in correctionRows)
            {
                await store.InsertCorrectionAsync(c.Id, c.ReportId, c.RevisionNo, importId, c.ReportedOn, c.Sha, c.Changed, c.Added, ct);
            }

            await store.InsertResultsAsync(importId, newResults, ct);
            await store.InsertLinksAsync(newLinks, ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex) && !retried)
        {
            // 8. 同時に別の取り込みが同じ報告・同じファイルを入れた（勧告ロックを通らない道ができたときの守り）。戻して1から一度だけやり直す。
            await unitOfWork.RollbackAsync(ct);
            return await ImportParsedAsync(parsed, sha, size, fileName, requestId, store, unitOfWork, recorder, patients, progress, staffDirectory, retried: true, ct);
        }

        recorder.Record(new AuditEvent(AuditAction.LabResultImported, AuditOutcome.Succeeded)
        {
            Target = new AuditTarget(AuditTargetType.LabResultImport, AuditTargetId.From(importId)),
        });
        foreach (var (reportId, patient) in autoLinked)
        {
            recorder.Record(new AuditEvent(AuditAction.LabReportAutoLinked, AuditOutcome.Succeeded) { Patient = patient, Target = ReportTarget(reportId) });
        }

        foreach (var c in correctionRows)
        {
            recorder.Record(new AuditEvent(AuditAction.LabReportCorrected, AuditOutcome.Succeeded)
            {
                Patient = c.LivePatient is { } live ? PatientId.From(live) : null,
                Target = ReportTarget(c.ReportId),
            });
        }

        await unitOfWork.CommitAsync(ct);
        var saved = await store.ImportByShaAsync(sha, ct) ?? throw new InvalidOperationException("取り込みの行が見えません。");
        var savedBy = await StaffRefsAsync(staffDirectory, [saved.ImportedBy], ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Json(ImportJson(saved, savedBy, alreadyImported: false), statusCode: StatusCodes.Status201Created);
    }

    private static object ImportJson(LabResultImportRow row, Func<Guid, object> names, bool alreadyImported) => new
    {
        importId = row.Id,
        alreadyImported,
        resultRowCount = row.ResultRowCount,
        reportCount = row.ReportCount,
        newReportCount = row.NewReportCount,
        linkedCount = row.LinkedCount,
        unmatchedCount = row.UnmatchedCount,
        duplicateReportCount = row.DuplicateReportCount,
        correctedReportCount = row.CorrectedReportCount,
        importedBy = names(row.ImportedBy),
        importedAt = row.ImportedAt,
    };

    private static async Task<IResult> ListImportsAsync(int? limit, LabResultStore store, IStaffDirectory staffDirectory, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        if (limit is < 1 or > 200)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["limit"] = ["件数の指定が正しくありません"] });
        }

        // 取り込んだ行と拒んだ行を、合わせて新しい順に並べる（13.3・13.13 の A7）。どちらも上限まで読めば、合わせた上位は必ずその中にある。
        var max = limit ?? 50;
        var imports = await store.ImportsAsync(max, ct);
        var rejections = await store.ImportRejectionsAsync(max, ct);
        var names = await StaffRefsAsync(staffDirectory, imports.Select(r => r.Import.ImportedBy).Concat(rejections.Select(r => r.RejectedBy)), ct);
        await unitOfWork.CommitAsync(ct);
        var items = imports.Select(r => (At: r.Import.ImportedAt, r.Import.Id, Row: (object)new
            {
                importId = r.Import.Id,
                importedAt = r.Import.ImportedAt,
                importedBy = names(r.Import.ImportedBy),
                sourceCode = r.SourceCode,
                sourceName = r.SourceName,
                fileName = r.Import.FileName,
                fileSize = r.Import.FileSize,
                resultRowCount = r.Import.ResultRowCount,
                reportCount = r.Import.ReportCount,
                newReportCount = r.Import.NewReportCount,
                linkedCount = r.Import.LinkedCount,
                unmatchedCount = r.Import.UnmatchedCount,
                duplicateReportCount = r.Import.DuplicateReportCount,
                correctedReportCount = r.Import.CorrectedReportCount,
            }))
            .Concat(rejections.Select(r => (At: r.RejectedAt, r.Id, Row: (object)new
            {
                rejectionId = r.Id,
                rejectedAt = r.RejectedAt,
                rejectedBy = names(r.RejectedBy),
                code = r.Code,
                line = r.Line,
                field = r.Field,
                accessionNo = r.AccessionNo,
            })))
            .OrderByDescending(x => x.At).ThenBy(x => x.Id).Take(max).Select(x => x.Row).ToList();
        return Results.Ok(new { items });
    }

    // ---- 検査会社（5.1・7.8） ----

    private static async Task<IResult> ListSourcesAsync(LabResultStore store, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var rows = await store.SourcesAsync(ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new
        {
            items = rows.Select(s => new { sourceId = s.Id, code = s.Code, name = s.Name, format = s.Format, active = s.Active, updatedAt = s.UpdatedAt }).ToList(),
        });
    }

    private static string? ReadSourceName(RequestBody input)
    {
        var name = input.String("name", "検査会社の名前を60文字以内で入れてください");
        if (name is null || !LabTextRules.IsValidSourceName(name))
        {
            input.Errors["name"] = ["検査会社の名前を60文字以内で入れてください"];
            return null;
        }

        return name;
    }

    private static bool ReadActive(RequestBody input)
    {
        if (input.Element("active") is not { ValueKind: JsonValueKind.True or JsonValueKind.False })
        {
            input.Errors["active"] = ["使うかどうかの指定が正しくありません"];
            return false;
        }

        return input.Bool("active", "使うかどうかの指定が正しくありません");
    }

    private static async Task<IResult> CreateSourceAsync(JsonElement body, LabResultStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "code", "name", "format", "active");
        var code = input.String("code", "検査会社の符号は英大文字と数字の2〜8文字です");
        if (code is null || code.Length is < 2 or > 8 || !code.All(c => c is (>= 'A' and <= 'Z') or (>= '0' and <= '9')))
        {
            input.Errors["code"] = ["検査会社の符号は英大文字と数字の2〜8文字です"];
        }

        var name = ReadSourceName(input);
        if (input.String("format", "形式の指定が正しくありません") != FormatName)
        {
            input.Errors["format"] = ["形式の指定が正しくありません"];
        }

        var active = ReadActive(input);
        if (input.ErrorResult() is { } invalid)
        {
            await unitOfWork.RollbackAsync(ct);
            return invalid;
        }

        if (await store.SourceByCodeAsync(code!, ct) is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-result-source-code-taken", "同じ符号の検査会社が登録されています");
        }

        var id = Guid.NewGuid();
        try
        {
            await store.InsertSourceAsync(id, code!, name!, FormatName, active, ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex))
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("lab-result-source-code-taken", "同じ符号の検査会社が登録されています");
        }

        recorder.Record(new AuditEvent(AuditAction.LabResultSourceCreated, AuditOutcome.Succeeded)
        {
            Target = new AuditTarget(AuditTargetType.LabResultSource, AuditTargetId.From(id)),
        });
        await unitOfWork.CommitAsync(ct);
        return Results.Json(new { sourceId = id, code, name, format = FormatName, active }, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> UpdateSourceAsync(Guid sourceId, JsonElement body, LabResultStore store, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        CancellationToken ct)
    {
        var source = await store.SourceAsync(sourceId, ct);
        if (source is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "name", "active");
        var name = ReadSourceName(input);
        var active = ReadActive(input);
        if (input.ErrorResult() is { } invalid)
        {
            await unitOfWork.RollbackAsync(ct);
            return invalid;
        }

        await store.UpdateSourceAsync(sourceId, name!, active, ct);
        recorder.Record(new AuditEvent(AuditAction.LabResultSourceUpdated, AuditOutcome.Succeeded)
        {
            Target = new AuditTarget(AuditTargetType.LabResultSource, AuditTargetId.From(sourceId)),
        });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { sourceId, code = source.Code, name, format = source.Format, active });
    }
}
