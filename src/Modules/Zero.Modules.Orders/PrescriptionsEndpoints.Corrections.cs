using System.Text.Json;
using Microsoft.AspNetCore.Http;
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
/// 処方の訂正・取消の API（docs/specs/prescriptions.md 15.6・15.7、ADR-0041。#540）。判定の順は処方の API と同じ（認証 → 操作の権限 → 対象（404）→ 入力の形（400）
/// → 照合（409 prescription-context-mismatch）→ 業務の判断）。ロックの順は「受付の行 → 処方の勧告ロック → 自分の行 → 監査」（15.6）。
/// アプリはトリガーに任せず、同じ勧告ロックを先に取って確かめる（409 の理由を正しく返すため）。書き込みの応答・409 は処方の中身を返さない。
/// 訂正・取消の理由と取消の区分は、監査とアプリのログに出さない（15.11）。
/// </summary>
internal static partial class PrescriptionsEndpoints
{
    /// <summary>訂正・取消の理由の上限（DB の CHECK と同じ。15.5）。</summary>
    private const int MaxReasonLength = 500;

    private static readonly string[] CancelCauses = ["mixup", "other"];

    private static int ReadPositive(RequestBody input, string name, string message)
    {
        if (input.Element(name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var number) && number >= 1)
        {
            return number;
        }

        input.Errors[name] = [message];
        return 0;
    }

    /// <summary>
    /// 理由が空・空白だけ（全角の空白を含む）・上限を超えるなら 400。<paramref name="kind"/> は correction か cancel（問題の符号の頭）。
    /// .NET の空白の判定は DB の CHECK（半角の空白類と全角の空白）より広いので、DB が拒む理由はすべてここで拒む。
    /// </summary>
    private static IResult? ReasonProblem(string? reason, string kind)
    {
        var label = kind == "cancel" ? "取消" : "訂正";
        if (string.IsNullOrWhiteSpace(reason))
        {
            return Problem(StatusCodes.Status400BadRequest, $"{kind}-reason-required", $"{label}の理由を入れてください");
        }

        return reason.Length > MaxReasonLength
            ? Problem(StatusCodes.Status400BadRequest, $"{kind}-reason-too-long", $"{label}の理由は{MaxReasonLength}文字以内で入れてください")
            : null;
    }

    /// <summary>処方の訂正中の印（書き手と版の番号だけ。なければ null。15.7）。</summary>
    private static object? CorrectionJson(Dictionary<Guid, (Guid Author, int VersionNumber)> correcting, Guid prescription, Func<Guid, object> names) =>
        correcting.TryGetValue(prescription, out var c) ? new { author = names(c.Author), versionNumber = c.VersionNumber } : null;

    private static object CancellationJson(CancellationRow c, Func<Guid, object> names) => new
    {
        cancelledVersionNumber = c.CancelledVersionNumber,
        cancelledAt = c.CancelledAt,
        cancelledBy = names(c.CancelledBy),
        cause = c.Cause,
        reason = c.Reason,
    };

    private static async Task<IResult> NotPrescriptionAuthorAsync(
        IUnitOfWork unitOfWork, IAuthorizationDenialLog denials, IAuditRecorder recorder, AuditAction action, PrescriptionRow rx)
    {
        await RecordDenialAsync(unitOfWork, denials, recorder, "order.not_prescription_author", action, PatientId.From(rx.PatientId), RxTarget(rx.Id));
        return Problem(StatusCodes.Status403Forbidden, "not-prescription-author", "この処方は別の医師が確定したものなので、訂正・取消できません");
    }

    /// <summary>医師が見ている版が最新でない（別のタブで訂正された後の古い画面）。最新の版の ID と番号だけを返し、中身は返さない。通常の競合として拒否の記録に残す（15.11）。</summary>
    private static async Task<IResult> VersionNotLatestAsync(
        IUnitOfWork unitOfWork, IAuthorizationDenialLog denials, IAuditRecorder recorder, AuditAction action, PrescriptionRow rx, VersionRow latest)
    {
        await RecordDenialAsync(unitOfWork, denials, recorder, "order.prescription_version_not_latest", action, PatientId.From(rx.PatientId), RxTarget(rx.Id));
        return Conflict("version-not-latest", "見ている処方は最新の版ではありません。開き直してください", new()
        {
            ["latestVersionId"] = latest.Id,
            ["latestVersionNumber"] = latest.VersionNumber,
        });
    }

    private static IResult OpenDraftExists(DraftRow open) =>
        Conflict("open-draft-exists", "この処方には確定も破棄もしていない下書きがあります。先に確定か破棄をしてください", new()
        {
            ["versionNumber"] = open.VersionNumber,
            ["author"] = open.Author,
        });

    // ---- 訂正の下書きを作る（15.6.1） ----

    private static Task<IResult> StartCorrectionAsync(
        PrescriptionId prescriptionId, JsonElement body, PrescriptionStore store, IEncounterProgress progress, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IAuthorizationDenialLog denials, CancellationToken ct) =>
        StartCorrectionCoreAsync(prescriptionId, body, store, progress, unitOfWork, recorder, denials, retried: false, ct);

    private static async Task<IResult> StartCorrectionCoreAsync(
        PrescriptionId prescriptionId, JsonElement body, PrescriptionStore store, IEncounterProgress progress, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IAuthorizationDenialLog denials, bool retried, CancellationToken ct)
    {
        // 1. 処方を読む（見えなければ 404）。本文の患者・受付と照らす。
        var rx = await store.PrescriptionAsync(prescriptionId.Value, ct);
        if (rx is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "encounterId", "baseVersionId");
        var requestId = ReadRequestId(input);
        var patient = ReadPatientId(input);
        var encounter = ReadEncounterId(input);
        var baseVersion = Guid.Empty;
        if (!PrescriptionVersionId.TryParse(input.String("baseVersionId", "元の版の指定が正しくありません"), out var parsedBase))
        {
            input.Errors["baseVersionId"] = ["元の版の指定が正しくありません"];
        }
        else
        {
            baseVersion = parsedBase.Value;
        }

        if (input.ErrorResult() is { } invalid || patient is null || encounter is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (rx.PatientId != patient.Value.Value || rx.EncounterId != encounter.Value.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.PrescriptionCorrectionStarted, PatientId.From(rx.PatientId), RxTarget(rx.Id));
        }

        // 2. 受付をロックする。取消の受付には作らない。診察終了・会計待ちでも作れる（15.3 の3）。
        var locked = await progress.LockAsync(encounter.Value, ct) ?? throw new InvalidOperationException("処方の受付が見えません。");
        if (locked.Status == EncounterStatus.Cancelled)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("encounter-cancelled", "取り消された受付です");
        }

        // 3. 同じ職員の同じ requestId：同じ処方・同じ元の版なら1回目の下書きを 200 で返す。違えば 409。
        var staff = store.CurrentStaff;
        if (await store.CorrectionDraftByRequestAsync(staff.Value, requestId, ct) is { } existing)
        {
            await unitOfWork.RollbackAsync(ct);
            return existing.PrescriptionId == rx.Id && existing.BaseVersionId == baseVersion
                ? Results.Ok(CorrectionStartedBody(existing))
                : Conflict("request-id-reused", "この要求は既に別の内容で受け付けています");
        }

        // 4. 処方の書き手だけ（15.14 の1）。
        if (rx.Author != staff.Value)
        {
            return await NotPrescriptionAuthorAsync(unitOfWork, denials, recorder, AuditAction.PrescriptionCorrectionStarted, rx);
        }

        // 5. 処方の勧告ロック。取消した処方は訂正しない。
        await store.LockPrescriptionAdvisoryAsync(rx.Id, ct);
        if (await store.CancellationAsync(rx.Id, ct) is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("prescription-cancelled", "この処方は取消されています");
        }

        // 6. 確定も破棄もしていない下書きがあれば止める（処方ごとに生きている下書きは1つ）。確定した版がなければ止める。
        if (await store.LockLatestDraftAsync(rx.Id, ct) is { FinalizedVersionId: null, DiscardedAt: null } open)
        {
            await unitOfWork.RollbackAsync(ct);
            return OpenDraftExists(open);
        }

        var latest = await store.LatestVersionAsync(rx.Id, ct);
        if (latest is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("prescription-not-finalized", "確定していない処方は訂正できません。下書きを確定するか破棄してください");
        }

        // 7. 医師が見ている版が最新の確定版か。
        if (latest.Id != baseVersion)
        {
            return await VersionNotLatestAsync(unitOfWork, denials, recorder, AuditAction.PrescriptionCorrectionStarted, rx, latest);
        }

        // 8. 元の版の行を、写すと同じ関数で新しい中身に写す（今の版に同じ内容があれば今の版を指し、なければ印が付き確定で止まる。6.4 の3・4）。
        var source = (await store.LinesAsync([latest.ContentId], ct))[latest.ContentId];
        var masters = await MasterIndex.LoadAsync(store, source, ct);
        var lines = source.Select(masters.Repoint).ToList();
        var complete = lines.Count > 0 && lines.All(masters.IsComplete);
        var dispensing = (await store.ContentAsync(latest.ContentId, ct)).Dispensing;
        var contentId = Guid.NewGuid();
        await store.InsertContentAsync(contentId, rx.Id, rx.PatientId, dispensing, complete, lines, ct);

        // 9. 訂正の下書きを足す（版 = 最新 + 1、試み = 同じ版の最後の試み + 1）。すり抜けた同時の作成は一意の索引で止まるので、1回だけやり直す：
        //    同じ requestId の二重送りなら3で1回目の下書きを 200 で返し、別の要求なら6で 409 になる（#636 の1、prescriptions-ui.md 14.15 の2）。
        var attempt = await store.LastAttemptAsync(rx.Id, latest.VersionNumber + 1, ct) + 1;
        try
        {
            await store.InsertCorrectionDraftAsync(rx.Id, rx.PatientId, contentId, latest, attempt, requestId, ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex))
        {
            await unitOfWork.RollbackAsync(ct);
            if (!retried)
            {
                return await StartCorrectionCoreAsync(prescriptionId, body, store, progress, unitOfWork, recorder, denials, retried: true, ct);
            }

            return Conflict("open-draft-exists", "この処方には確定も破棄もしていない下書きがあります。先に確定か破棄をしてください");
        }

        // 10. 監査（元の版は版の行から辿れる）。受付の状態は変えない。
        recorder.Record(new AuditEvent(AuditAction.PrescriptionCorrectionStarted, AuditOutcome.Succeeded) { Patient = PatientId.From(rx.PatientId), Target = RxTarget(rx.Id) });
        var created = await store.LockDraftAsync(rx.Id, latest.VersionNumber + 1, attempt, ct) ?? throw new InvalidOperationException("作った訂正の下書きが見えません。");
        await unitOfWork.CommitAsync(ct);
        return Results.Json(CorrectionStartedBody(created), statusCode: StatusCodes.Status201Created);
    }

    private static object CorrectionStartedBody(DraftRow draft) => new
    {
        prescriptionId = draft.PrescriptionId,
        versionNumber = draft.VersionNumber,
        attemptNumber = draft.AttemptNumber,
        revision = draft.Revision,
    };

    // ---- 取消（15.6.3） ----

    private static async Task<IResult> CancelAsync(
        PrescriptionId prescriptionId, JsonElement body, PrescriptionStore store, IEncounterProgress progress, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        IAuthorizationDenialLog denials, CancellationToken ct)
    {
        // 1. 処方を読む（404）。本文の患者・受付と照らす。
        var rx = await store.PrescriptionAsync(prescriptionId.Value, ct);
        if (rx is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "encounterId", "versionId", "cause", "reason");
        var requestId = ReadRequestId(input);
        var patient = ReadPatientId(input);
        var encounter = ReadEncounterId(input);
        var versionId = Guid.Empty;
        if (!PrescriptionVersionId.TryParse(input.String("versionId", "版の指定が正しくありません"), out var parsedVersion))
        {
            input.Errors["versionId"] = ["版の指定が正しくありません"];
        }
        else
        {
            versionId = parsedVersion.Value;
        }

        var cause = input.String("cause", "取消の区分の指定が正しくありません");
        var reason = input.String("reason", "取消の理由の指定が正しくありません");
        if (input.ErrorResult() is { } invalid || patient is null || encounter is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return input.ErrorResult()!;
        }

        if (rx.PatientId != patient.Value.Value || rx.EncounterId != encounter.Value.Value)
        {
            return await ContextMismatchAsync(unitOfWork, denials, recorder, AuditAction.PrescriptionCancelled, PatientId.From(rx.PatientId), RxTarget(rx.Id));
        }

        // 2. 受付の行をロックする（取消と、受付の取消・記録の確定・会計連携の送信を1件ずつにする）。
        var locked = await progress.LockAsync(encounter.Value, ct) ?? throw new InvalidOperationException("処方の受付が見えません。");

        // 3. 取消の行があれば：同じ職員・同じ requestId なら同じ結果。違えば 409。
        var staff = store.CurrentStaff;
        if (await store.CancellationAsync(rx.Id, ct) is { } done)
        {
            if (done.CancelledBy != staff.Value || done.CancelRequestId != requestId)
            {
                await unitOfWork.RollbackAsync(ct);
                return Conflict("prescription-already-cancelled", "この処方は既に取消されています");
            }

            var again = await CancelledBodyAsync(store, rx, done, locked.Status, done.CancelledAt, ct);
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(again);
        }

        // 4. 書き手だけ。4a. 取消の受付には行わない（止める側に倒す。15.12）。
        if (rx.Author != staff.Value)
        {
            return await NotPrescriptionAuthorAsync(unitOfWork, denials, recorder, AuditAction.PrescriptionCancelled, rx);
        }

        if (locked.Status == EncounterStatus.Cancelled)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("encounter-cancelled", "取り消された受付です");
        }

        // 5. 処方の勧告ロック。確定した版がなければ止める（版1の下書きは破棄する）。訂正の途中の下書きがあれば止める（先に破棄）。
        await store.LockPrescriptionAdvisoryAsync(rx.Id, ct);
        var latest = await store.LatestVersionAsync(rx.Id, ct);
        if (latest is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return Conflict("prescription-not-finalized", "確定していない処方は取消せません。下書きを破棄してください");
        }

        if (await store.LockLatestDraftAsync(rx.Id, ct) is { FinalizedVersionId: null, DiscardedAt: null } open)
        {
            await unitOfWork.RollbackAsync(ct);
            return OpenDraftExists(open);
        }

        // 6. 医師が見ている版が最新の確定版か。
        if (latest.Id != versionId)
        {
            return await VersionNotLatestAsync(unitOfWork, denials, recorder, AuditAction.PrescriptionCancelled, rx, latest);
        }

        // 7. 区分と理由。
        if (cause is null || !CancelCauses.Contains(cause))
        {
            await unitOfWork.RollbackAsync(ct);
            return Problem(StatusCodes.Status400BadRequest, "invalid-cancel-cause", "取消の区分の指定が正しくありません");
        }

        if (ReasonProblem(reason, "cancel") is { } badReason)
        {
            await unitOfWork.RollbackAsync(ct);
            return badReason;
        }

        // 8. 取消の行を足す。受付の状態は変えない。9. 監査（理由と区分は入れない）。
        await store.InsertCancellationAsync(rx, latest, cause, reason!, requestId, ct);
        recorder.Record(new AuditEvent(AuditAction.PrescriptionCancelled, AuditOutcome.Succeeded) { Patient = PatientId.From(rx.PatientId), Target = RxTarget(rx.Id) });
        var row = await store.CancellationAsync(rx.Id, ct) ?? throw new InvalidOperationException("足した取消の行が見えません。");
        var result = await CancelledBodyAsync(store, rx, row, locked.Status, null, ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(result);
    }

    /// <summary>
    /// 取消の応答。encounterPrescriptionsAllCancelled は、この受付に生きている処方がなくなったか（画面が「受付の取消を医事職員に頼む」か「正しい患者の処方を出す」かを示す）。
    /// </summary>
    private static async Task<object> CancelledBodyAsync(PrescriptionStore store, PrescriptionRow rx, CancellationRow row, EncounterStatus status, DateTimeOffset? doneAt, CancellationToken ct) => new
    {
        prescriptionId = rx.Id,
        cancelledAt = row.CancelledAt,
        encounterStatus = EncounterStatusCode(status),
        encounterPrescriptionsAllCancelled = !await store.HasAnyRecordAsync(EncounterId.From(rx.EncounterId), ct),
        printedSlipAffected = await store.Slips.AffectedAsync(rx.Id, row.CancelledVersionNumber, doneAt, ct),
    };

    // ---- 版の一覧（15.7。古い版を開く） ----

    private static async Task<IResult> VersionListAsync(
        PrescriptionId prescriptionId, string? accessReason, PrescriptionStore store, IPatientVisitInfo visits, IStaffDirectory staffDirectory,
        IPatientAccessAudit access, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var rx = await store.PrescriptionAsync(prescriptionId.Value, ct);
        if (rx is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        // 開く理由が要るかは、処方の受付の日でなく患者の今日の受付で決める（記録の版の一覧・処方箋の口と同じ。record-history.md 7.6）：今日の診察から前の受診の処方の
        // 古い版を開いても「受付なしの閲覧」にしない。
        var patient = PatientId.From(rx.PatientId);
        if (await OpenPatientAsync(patient, await visits.HasVisitTodayAsync(patient, ct), accessReason, access, unitOfWork, ct) is { } refused)
        {
            return refused;
        }

        var versions = await store.VersionsOfPrescriptionAsync(rx.Id, ct);
        var cancellation = await store.CancellationAsync(rx.Id, ct);
        var contentIds = versions.Select(v => v.ContentId).ToList();
        var contents = (await store.ContentsAsync(contentIds, ct)).ToDictionary(c => c.Id);
        var lines = await store.LinesAsync(contentIds, ct);
        var masters = await MasterIndex.LoadAsync(store, lines.Values.SelectMany(l => l), ct);
        var names = await StaffRefsAsync(staffDirectory, versions.Select(v => v.FinalizedBy).Concat(cancellation is null ? [] : [cancellation.CancelledBy]), ct);

        await unitOfWork.CommitAsync(ct); // 閲覧の記録を書いてから患者の情報を返す（ADR-0012）
        return Results.Ok(new
        {
            prescriptionId = rx.Id,
            patientId = rx.PatientId,
            encounterId = rx.EncounterId,
            versions = versions.Select(v => new
            {
                versionId = v.Id,
                versionNumber = v.VersionNumber,
                finalizedAt = v.FinalizedAt,
                finalizedBy = names(v.FinalizedBy),
                correctionReason = v.CorrectionReason,
                dispensing = contents[v.ContentId].Dispensing,
                lines = lines[v.ContentId].Select(l => masters.LineJson(l, null)).ToList(),
                acknowledgedNoteLines = v.AcknowledgedNoteLines.Select(n => (int)n).ToList(),
            }).ToList(),
            cancellation = cancellation is null ? null : CancellationJson(cancellation, names),
        });
    }

    // ---- 書き手の閉じていない訂正の下書き（15.7。置き去りを書き手に見せる） ----

    private static async Task<IResult> OpenCorrectionsAsync(
        PrescriptionStore store, IEncounterDirectory encounters, IPatientDirectory patients, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        // 受付一覧と同じく一覧の読みとして扱い、患者ごとの閲覧の記録（OpenAsync）は呼ばない（中身を開くのは受付の処方の一覧で、そこで呼ぶ）。処方の中身は返さない。
        var rows = await store.OpenCorrectionsOfAuthorAsync(store.CurrentStaff.Value, ct);
        var banners = await patients.GetBannersAsync(rows.Select(r => PatientId.From(r.PatientId)).Distinct().ToList(), ct);
        var dates = new Dictionary<Guid, DateOnly?>();
        foreach (var encounter in rows.Select(r => r.EncounterId).Distinct())
        {
            dates[encounter] = (await encounters.GetAsync(EncounterId.From(encounter), ct))?.ServiceDate;
        }

        await unitOfWork.RollbackAsync(ct);
        return Results.Ok(new
        {
            items = rows.Select(r =>
            {
                var banner = banners.TryGetValue(PatientId.From(r.PatientId), out var b) ? b : null;
                return new
                {
                    prescriptionId = r.PrescriptionId,
                    patientId = r.PatientId,
                    patientNumber = banner?.PatientNumber.ToString(),
                    name = banner?.Name,
                    nameKana = banner?.NameKana,
                    // 同じ読みの患者を見分けて開くため（prescriptions-ui.md 14.9・14.15 の1、patients.md 5節）。読めないときは null のまま返し、印なしと言い切らない。
                    birthDate = banner?.BirthDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    age = banner?.Age,
                    hasSameKana = banner?.HasSameKana,
                    encounterId = r.EncounterId,
                    serviceDate = dates[r.EncounterId]?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    versionNumber = r.VersionNumber,
                    attemptNumber = r.AttemptNumber,
                    createdAt = r.CreatedAt,
                };
            }).ToList(),
        });
    }
}
