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

/// <summary>処方箋の口が使う部品（口ごとに長い引数の並びを書かないため）。</summary>
internal sealed class SlipDeps(
    PrescriptionStore store, PrescriptionSlipStore slips, PrescriptionSlipReader reader, IEncounterProgress progress, IEncounterDirectory encounters,
    IPatientDirectory patients, IPatientVisitInfo visits, IStaffDirectory staff, IPatientAccessAudit access, IUnitOfWork unitOfWork, IAuditRecorder recorder,
    IAuthorizationDenialLog denials)
{
    public PrescriptionStore Store => store;

    public PrescriptionSlipStore Slips => slips;

    public PrescriptionSlipReader Reader => reader;

    public IEncounterProgress Progress => progress;

    public IEncounterDirectory Encounters => encounters;

    public IPatientDirectory Patients => patients;

    public IPatientVisitInfo Visits => visits;

    public IStaffDirectory Staff => staff;

    public IPatientAccessAudit Access => access;

    public IUnitOfWork UnitOfWork => unitOfWork;

    public IAuditRecorder Recorder => recorder;

    public IAuthorizationDenialLog Denials => denials;

    /// <summary>処方の今の確定版の ID（取消した処方・確定した版のない処方は null。4.3）。</summary>
    public async Task<Guid?> CurrentVersionAsync(Guid prescription, CancellationToken ct) =>
        (await store.CurrentVersionsOfPrescriptionsAsync([prescription], ct)).SingleOrDefault()?.Id;
}

/// <summary>
/// 処方箋の発行（印刷）・交付・始末・出さないの記録と、一覧・控え（docs/specs/prescription-slips.md 7・8節、REQ-511、ADR-0056、#541）。
/// 判定の順は、操作の権限（403。何も読まない）→ 対象（404）→ 入力の形（400）→ 照合（409 prescription-context-mismatch）→ 業務の判断。
/// ロックの順は、処方の受付の行 → 処方の勧告ロック → 自分の行 → 監査（訂正の確定・取消と同じ。1件ずつ並ぶ）。409 は処方の中身を返さない。
/// </summary>
internal static partial class PrescriptionsEndpoints
{
    /// <summary>患者の処方箋の一覧（8.4）で返す受付の数の上限。</summary>
    private const int MaxPatientSlipEncounters = 50;

    private static void MapSlips(IEndpointRouteBuilder api)
    {
        api.MapPost("/prescriptions/{prescriptionId}/slips", IssueSlipAsync).RequireOperation(Operation.PrescriptionPrint);
        api.MapPost("/prescriptions/{prescriptionId}/slip-waivers", WaiveSlipAsync).RequireOperation(Operation.OrderConfirm);
        api.MapPost("/prescription-slips/{slipId}/handover", HandOverSlipAsync).RequireOperation(Operation.PrescriptionPrint);
        api.MapPost("/prescription-slips/{slipId}/settlement", SettleSlipAsync).RequireOperation(Operation.PrescriptionPrint);
        api.MapGet("/prescription-slips/{slipId}", ReadSlipAsync).RequireOperation(Operation.PrescriptionPrintView);
        api.MapGet("/encounters/{encounterId}/prescription-slips", ListSlipsAsync).RequireOperation(Operation.PrescriptionPrintView);
        api.MapGet("/patients/{patientId}/prescription-slips", ListPatientSlipsAsync).RequireOperation(Operation.PrescriptionPrintView);
        // 始末・印刷の要る処方箋の一覧（8.3）。人が開く口なので無操作の時刻を進める。件数だけの口は画面が自動で読み直すためのもので、進めない（17.9）。
        api.MapGet("/prescription-slips/attention", SlipAttentionAsync).RequireOperation(Operation.PrescriptionPrintView);
        api.MapGet("/prescription-slips/attention/count", SlipAttentionCountAsync).RequireOperation(Operation.PrescriptionPrintView)
            .WithMetadata(DoesNotExtendSessionMetadata.Instance);
    }

    // ---- 共通 ----

    /// <summary>患者の情報を返す応答を、共用の端末のブラウザに残さない（7.1・7.5・8.1・8.3）。</summary>
    private static void NoStore(HttpContext http) => http.Response.Headers.CacheControl = "no-store";

    /// <summary>
    /// 閲覧の記録を積む。「今日の受付があるか」は、読む受付の日でなく患者で決める（9.2。#996）：今日の受付がある患者は、患者の画面が理由なしで開くので、
    /// その患者の前の日の受付の処方箋だけが理由を求めて止まらないようにする。null なら続けてよい。
    /// </summary>
    private static async Task<IResult?> OpenSlipPatientAsync(SlipDeps d, PatientId patient, string? accessReason, CancellationToken ct) =>
        await OpenPatientAsync(patient, await d.Visits.HasVisitTodayAsync(patient, ct), accessReason, d.Access, d.UnitOfWork, ct);

    private static AuditTarget SlipTarget(Guid id) => new(AuditTargetType.PrescriptionSlip, AuditTargetId.From(id));

    private static async Task<IResult> RollbackAsync(SlipDeps d, IResult result, CancellationToken ct)
    {
        await d.UnitOfWork.RollbackAsync(ct);
        return result;
    }

    /// <summary>通常の競合・拒否として拒否の記録に残して 409 を返す（9.2）。</summary>
    private static async Task<IResult> DenyAsync(SlipDeps d, AuditAction action, PrescriptionRow rx, AuditTarget target, string type, string title, Dictionary<string, object?>? extra = null)
    {
        await RecordDenialAsync(d.UnitOfWork, d.Denials, d.Recorder, "order." + type.Replace('-', '_'), action, PatientId.From(rx.PatientId), target);
        return Conflict(type, title, extra);
    }

    private static IResult RequestIdReused() => Conflict("request-id-reused", "同じ要求の識別子で、違う内容が送られました");

    /// <summary>窓で見た中身の要約値（8.1 の previewDigest をそのまま。小文字の16進64字）。必須。</summary>
    private static string ReadPreviewDigest(RequestBody input)
    {
        const string message = "見本の要約値の指定が正しくありません";
        if (input.String("previewDigest", message) is { Length: 64 } digest && digest.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')))
        {
            return digest;
        }

        input.Errors["previewDigest"] = [message];
        return string.Empty;
    }

    private static Guid ReadVersionId(RequestBody input)
    {
        if (PrescriptionVersionId.TryParse(input.String("versionId", "版の指定が正しくありません"), out var version))
        {
            return version.Value;
        }

        input.Errors["versionId"] = ["版の指定が正しくありません"];
        return Guid.Empty;
    }

    /// <summary>理由・補足（任意）。前後の空白を除いた値。空白だけ・200字を超える・制御文字や書式の文字を含む値は 400。</summary>
    private static string? ReadSlipText(RequestBody input, string name, string message, Dictionary<string, string[]> errors, string field)
    {
        var text = input.String(name, message);
        if (text is null)
        {
            return null;
        }

        if (SlipText.IsValid(text))
        {
            return SlipText.Trim(text);
        }

        errors[field] = [message];
        return null;
    }

    /// <summary>
    /// 処方の今の状態が、処方箋を出してよい（出さないと記録してよい）形か（7.1 の手順4・7.7 の手順4）。だめなら 409 を返す。よければ今の確定版を渡す。
    /// </summary>
    private static async Task<(IResult? Refused, VersionRow? Current)> CheckCurrentAsync(SlipDeps d, AuditAction action, PrescriptionRow rx, Guid versionId, CancellationToken ct)
    {
        var target = RxTarget(rx.Id);
        if (await d.Store.CancellationAsync(rx.Id, ct) is not null)
        {
            return (await DenyAsync(d, action, rx, target, "prescription-cancelled", "この処方は取消されています"), null);
        }

        var latest = await d.Store.LatestVersionAsync(rx.Id, ct);
        if (latest is null || latest.Id != versionId)
        {
            return (await DenyAsync(d, action, rx, target, "version-not-latest", "見ている処方は最新の版ではありません。開き直してください",
                new() { ["latestVersionNumber"] = latest?.VersionNumber }), null);
        }

        if ((await d.Store.CorrectionsInProgressAsync([rx.Id], ct)).TryGetValue(rx.Id, out var correcting))
        {
            return (await DenyAsync(d, action, rx, target, "correction-in-progress", "医師がこの処方を訂正しています。訂正が終わるまで処方箋は扱えません",
                new() { ["author"] = correcting.Author }), null);
        }

        if ((await d.Store.ContentAsync(latest.ContentId, ct)).Dispensing != "outside")
        {
            return (await DenyAsync(d, action, rx, target, "not-outside-dispensing", "院内処方には処方箋を出しません"), null);
        }

        return (null, latest);
    }

    // ---- 発行（7.1・7.2） ----

    private static async Task<IResult> IssueSlipAsync(PrescriptionId prescriptionId, JsonElement body, HttpContext http, SlipDeps d, CancellationToken ct)
    {
        NoStore(http);
        // 1. 処方を読む（404）。入力の形（400）。本文の患者・受付と照らす（7.0）。
        if (await d.Store.PrescriptionAsync(prescriptionId.Value, ct) is not { } rx)
        {
            return await RollbackAsync(d, NotFoundResults.NotFound(), ct);
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "encounterId", "versionId", "previewDigest", "reissue", "waiverAcknowledged", "accessReason");
        var requestId = ReadRequestId(input);
        var patient = ReadPatientId(input);
        var encounter = ReadEncounterId(input);
        var versionId = ReadVersionId(input);
        var previewDigest = ReadPreviewDigest(input);
        var acknowledged = input.Bool("waiverAcknowledged", "確かめの印の指定が正しくありません");
        var accessReason = input.String("accessReason", "開く理由の指定が正しくありません");
        string? cause = null;
        string? reason = null;
        if (input.Element("reissue") is { } element)
        {
            var reissue = RequestBody.Read(element, "cause", "reason");
            cause = reissue.String("cause", "再発行の区分の指定が正しくありません");
            reason = ReadSlipText(reissue, "reason", "再発行の理由は200文字以内で入れてください", reissue.Errors, "reason");
            if (cause is null || !ReissueCauses.All.Contains(cause, StringComparer.Ordinal))
            {
                reissue.Errors["cause"] = ["再発行の区分の指定が正しくありません"];
            }

            foreach (var (key, value) in reissue.Errors)
            {
                input.Errors["reissue." + key] = value;
            }
        }

        if (input.ErrorResult() is { } invalid || patient is null || encounter is null)
        {
            return await RollbackAsync(d, input.ErrorResult()!, ct);
        }

        if (rx.PatientId != patient.Value.Value || rx.EncounterId != encounter.Value.Value)
        {
            return await ContextMismatchAsync(d.UnitOfWork, d.Denials, d.Recorder, AuditAction.PrescriptionPrinted, PatientId.From(rx.PatientId), RxTarget(rx.Id));
        }

        // 2. 受付の行をロックする。取消の受付では刷らない。
        var locked = await d.Progress.LockAsync(encounter.Value, ct) ?? throw new InvalidOperationException("処方の受付が見えません。");
        if (locked.Status == EncounterStatus.Cancelled)
        {
            return await RollbackAsync(d, Conflict("encounter-cancelled", "取り消された受付です"), ct);
        }

        // 3. 送り直し。同じ処方・版・再発行の区分と理由で、その紙が今も有効（current）で、訂正中でもなければ、同じ紙を返す。古い紙・医師が直している紙を送り直しで刷らせない。
        await d.Store.LockPrescriptionAdvisoryAsync(rx.Id, ct);
        if (await d.Slips.SlipByRequestAsync(d.Store.CurrentStaff.Value, requestId, ct) is { } done)
        {
            if (done.PrescriptionId != rx.Id || done.VersionId != versionId || done.ReissueCause != cause || done.ReissueReason != reason)
            {
                return await RollbackAsync(d, RequestIdReused(), ct);
            }

            var status = SlipStatus.Of(done, await d.CurrentVersionAsync(rx.Id, ct), await d.Slips.OfPrescriptionsAsync([rx.Id], ct));
            if (status != SlipStatus.Current)
            {
                return await SlipNotCurrentAsync(d, AuditAction.PrescriptionPrinted, rx, done.Id, status);
            }

            // SlipStatus は訂正の下書きを見ない。発行の応答が届かず送り直すまでの間に、医師が訂正を始めていることがある（3.8。HZ-560・HZ-141）。
            if ((await d.Store.CorrectionsInProgressAsync([rx.Id], ct)).TryGetValue(rx.Id, out var correcting))
            {
                return await DenyAsync(d, AuditAction.PrescriptionPrinted, rx, SlipTarget(done.Id), "correction-in-progress",
                    "処方箋の発行は記録されていますが、医師がこの処方を訂正しています。訂正が終わるまで処方箋は刷れません", new()
                    {
                        ["author"] = correcting.Author,
                        ["issueNumber"] = done.IssueNumber,
                        ["issuedAt"] = done.IssuedAt,
                        ["issuedBy"] = done.IssuedBy,
                    });
            }

            return await IssuedAsync(d, rx, done, accessReason, StatusCodes.Status200OK, ct);
        }

        // 4. 今の確定版だけを刷る。訂正中・取消・院内は刷らない。
        var (refused, current) = await CheckCurrentAsync(d, AuditAction.PrescriptionPrinted, rx, versionId, ct);
        if (current is null)
        {
            return refused!;
        }

        var issued = await d.Slips.OfPrescriptionsAsync([rx.Id], ct);
        var last = issued.Count == 0 ? null : issued[^1];
        if (!acknowledged && issued.All(s => s.VersionId != current.Id) && (await d.Slips.WaiversAsync([current.Id], ct)).TryGetValue(current.Id, out var waiver))
        {
            // 補足は返さない（9.2）。
            return await DenyAsync(d, AuditAction.PrescriptionPrinted, rx, RxTarget(rx.Id), "slip-waived", "医師がこの処方の処方箋を出さないと記録しています。刷る前に医師に確かめてください",
                new() { ["reason"] = waiver.Reason, ["recordedAt"] = waiver.RecordedAt, ["recordedBy"] = waiver.RecordedBy });
        }

        // 5. 刷れるか（8.1 の blockers と同じ関数）。
        var context = await d.Reader.ContextAsync(patient.Value, encounter.Value, ct);
        var content = (await d.Reader.ContentsAsync([current], ct))[current.Id];
        var prescriber = (await d.Staff.GetDisplayNamesAsync([StaffId.From(current.FinalizedBy)], ct)).GetValueOrDefault(StaffId.From(current.FinalizedBy));
        var draft = PrescriptionSlipReader.Draft(context, content, last, cause, prescriber);
        if (draft.Blockers.Count > 0)
        {
            var blocked = Conflict("slip-not-printable", "この処方は処方箋に刷れません", new() { ["blockers"] = draft.Blockers.Select(BlockerJson).ToList() });
            if (draft.Blockers.Any(b => b.Code == SlipBlockers.InsurancePatientMismatch))
            {
                // 別の患者の保険が受付に付いている。取り違えの未遂として残す（3.9・9.2）。
                await RecordDenialAsync(d.UnitOfWork, d.Denials, d.Recorder, "order.insurance_patient_mismatch", AuditAction.PrescriptionPrinted, patient.Value, RxTarget(rx.Id));
                return blocked;
            }

            return await RollbackAsync(d, blocked, ct);
        }

        // 6. 前の発行。黙って2枚目を刷らない。再発行の区分は、版の新しさで決まるものをサーバーが確かめる。
        if (last is null && cause is not null)
        {
            return await RollbackAsync(d, Problem(StatusCodes.Status400BadRequest, "reissue-not-allowed", "まだ印刷していない処方です。再発行の指定を外してください"), ct);
        }

        if (last is not null && cause is null)
        {
            return await AlreadyIssuedAsync(d, rx, last);
        }

        if (last is not null && (cause == ReissueCauses.Correction) != (last.VersionNumber < current.VersionNumber))
        {
            return await RollbackAsync(d, Problem(StatusCodes.Status400BadRequest, "reissue-cause-mismatch", "再発行の区分が処方の版と合いません"), ct);
        }

        if (cause == ReissueCauses.Other && reason is null)
        {
            return await RollbackAsync(d, Problem(StatusCodes.Status400BadRequest, "reissue-reason-required", "再発行の理由を入れてください"), ct);
        }

        // 窓で見た中身と照らす。違えば刷らない（窓を開いた後の保険の選び直し・氏名の訂正・日付の変わり、別の端末の再発行。HZ-561・HZ-564）。
        // ほかの理由を先に返すため最後に置き、比べたこの draft をそのまま写しにする。
        if (draft.Digest(context.Today, context.Insurance.OutOfPeriodOn(draft.SlipDay)) != previewDigest)
        {
            return await DenyAsync(d, AuditAction.PrescriptionPrinted, rx, RxTarget(rx.Id), "slip-preview-changed", "確かめた後に、処方箋に刷る内容が変わりました。開き直してください");
        }

        // 7〜9. 写しを1回だけ文字列にし、その文字列を入れる。要約値も同じ文字列から作る（3.3）。
        var slipId = PrescriptionSlipId.New();
        var issueNumber = (last?.IssueNumber ?? 0) + 1;
        var document = draft.ToDocument(slipId.Value, issueNumber);
        var row = new NewSlip(slipId.Value, current, issueNumber, last, cause, reason, draft.SlipDay,
            context.SignatureMode, context.DemographicsVersion, context.Facility!.Id.Value, context.Insurance.Sequence, context.Insurance.Main, context.Insurance.PublicExpense1,
            context.Insurance.PublicExpense2, document.Pages.Count, SlipDocumentJson.Serialize(document), requestId);
        try
        {
            await d.Slips.InsertSlipAsync(row, ct);
        }
        catch (PostgresException ex) when (IsUniqueViolation(ex))
        {
            // 勧告ロックで1件ずつ並ぶので、ここには来ないはず。来ても2枚目を黙って刷らない。
            await d.UnitOfWork.RollbackAsync(ct);
            return (await d.Slips.OfPrescriptionsAsync([rx.Id], ct)) is { Count: > 0 } now ? await AlreadyIssuedAsync(d, rx, now[^1]) : await RollbackAsync(d, RequestIdReused(), ct);
        }

        // 10. 監査と閲覧の記録（発行の行と同じ作業の単位。片方だけ残らない）。
        d.Recorder.Record(new AuditEvent(AuditAction.PrescriptionPrinted, AuditOutcome.Succeeded) { Patient = patient.Value, Target = SlipTarget(slipId.Value) });
        var saved = await d.Slips.SlipAsync(slipId.Value, ct) ?? throw new InvalidOperationException("足した発行の行が見えません。");
        return await IssuedAsync(d, rx, saved, accessReason, StatusCodes.Status201Created, ct);
    }

    private static object BlockerJson(SlipBlocker blocker) => new { code = blocker.Code, lineNo = blocker.LineNo };

    private static Task<IResult> AlreadyIssuedAsync(SlipDeps d, PrescriptionRow rx, SlipRow last) =>
        DenyAsync(d, AuditAction.PrescriptionPrinted, rx, SlipTarget(last.Id), "slip-already-issued", "この処方の処方箋はすでに印刷されています", new()
        {
            ["issueNumber"] = last.IssueNumber,
            ["issuedAt"] = last.IssuedAt,
            ["issuedBy"] = last.IssuedBy,
        });

    private static Task<IResult> SlipNotCurrentAsync(SlipDeps d, AuditAction action, PrescriptionRow rx, Guid slip, string status) =>
        DenyAsync(d, action, rx, SlipTarget(slip), "slip-not-current", "この処方箋は今の処方箋ではありません。開き直してください", new() { ["slipStatus"] = status });

    /// <summary>
    /// 発行の応答（201 と、送り直しの 200）。写しは DB に入れた文字列を読み戻して返す。患者の識別情報と処方の中身を返すので、閲覧の記録を同じ作業の単位に積む。
    /// 開く理由が要るのになければ、作業の単位ごと取り消す（発行の行を残さない。9.2）。
    /// </summary>
    private static async Task<IResult> IssuedAsync(SlipDeps d, PrescriptionRow rx, SlipRow slip, string? accessReason, int status, CancellationToken ct)
    {
        var document = SlipDocumentJson.Deserialize(await d.Slips.ContentAsync(slip.Id, ct));
        var outOfPeriod = await d.Reader.OutOfPeriodAsync(slip, ct);
        if (await OpenSlipPatientAsync(d, PatientId.From(rx.PatientId), accessReason, ct) is { } refused)
        {
            return await RollbackAsync(d, refused, ct);
        }

        await d.UnitOfWork.CommitAsync(ct);
        return Results.Json(new
        {
            prescriptionId = rx.Id,
            patientId = rx.PatientId,
            encounterId = rx.EncounterId,
            slipId = slip.Id,
            issueNumber = slip.IssueNumber,
            slipDate = PrescriptionSlipComposer.IsoDate(slip.SlipDate),
            usePeriodElapsed = PrescriptionSlipComposer.UsePeriodElapsed(slip.SlipDate, TokyoDate(slip.IssuedAt)),
            insuranceOutOfPeriod = outOfPeriod,
            document,
        }, statusCode: status);
    }

    private static DateOnly TokyoDate(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo")).DateTime);

    // ---- 交付（7.3）・始末（7.4） ----

    /// <summary>発行をパスに持つ書き込みの共通の始まり：発行と処方を読み（404）、入力の形（400）、照合（409）、受付の行と処方の勧告ロック。</summary>
    private static async Task<(IResult? Refused, SlipRow? Slip, PrescriptionRow? Rx, Guid RequestId)> StartSlipWriteAsync(
        PrescriptionSlipId slipId, RequestBody input, AuditAction action, SlipDeps d, CancellationToken ct)
    {
        var slip = await d.Slips.SlipAsync(slipId.Value, ct);
        var rx = slip is null ? null : await d.Store.PrescriptionAsync(slip.PrescriptionId, ct);
        if (slip is null || rx is null)
        {
            return (await RollbackAsync(d, NotFoundResults.NotFound(), ct), null, null, Guid.Empty);
        }

        var requestId = ReadRequestId(input);
        var patient = ReadPatientId(input);
        var encounter = ReadEncounterId(input);
        if (input.ErrorResult() is { } invalid || patient is null || encounter is null)
        {
            return (await RollbackAsync(d, input.ErrorResult()!, ct), null, null, Guid.Empty);
        }

        if (rx.PatientId != patient.Value.Value || rx.EncounterId != encounter.Value.Value)
        {
            return (await ContextMismatchAsync(d.UnitOfWork, d.Denials, d.Recorder, action, PatientId.From(rx.PatientId), SlipTarget(slip.Id)), null, null, Guid.Empty);
        }

        _ = await d.Progress.LockAsync(encounter.Value, ct) ?? throw new InvalidOperationException("処方の受付が見えません。");
        await d.Store.LockPrescriptionAdvisoryAsync(rx.Id, ct);
        return (null, await d.Slips.SlipAsync(slip.Id, ct), rx, requestId); // ロックの後の行（交付・始末の記録を含む）を読み直す
    }

    private static async Task<IResult> HandOverSlipAsync(PrescriptionSlipId slipId, JsonElement body, SlipDeps d, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "requestId", "patientId", "encounterId");
        var (refused, slip, rx, requestId) = await StartSlipWriteAsync(slipId, input, AuditAction.PrescriptionSlipHandedOver, d, ct);
        if (slip is null || rx is null)
        {
            return refused!;
        }

        // 3. 送り直しと、別の要求の交付。
        var staff = d.Store.CurrentStaff.Value;
        if (await d.Slips.HandoverSlipByRequestAsync(staff, requestId, ct) is { } same)
        {
            return await RollbackAsync(d, same == slip.Id ? Results.Ok(new { slipId = slip.Id, handedAt = slip.Handover!.HandedAt }) : RequestIdReused(), ct);
        }

        if (slip.Handover is { } handed)
        {
            return await RollbackAsync(d, Conflict("slip-already-handed-over", "この処方箋の交付はすでに記録されています", new() { ["handedBy"] = handed.HandedBy, ["handedAt"] = handed.HandedAt }), ct);
        }

        // 4. 古い版・置き換わった紙・始末した紙を渡したと記録させない。
        var status = SlipStatus.Of(slip, await d.CurrentVersionAsync(rx.Id, ct), await d.Slips.OfPrescriptionsAsync([rx.Id], ct));
        if (status != SlipStatus.Current)
        {
            return await SlipNotCurrentAsync(d, AuditAction.PrescriptionSlipHandedOver, rx, slip.Id, status);
        }

        // 5. 医師が訂正している版の紙も渡したと記録させない（臨床安全の S5）。
        if ((await d.Store.CorrectionsInProgressAsync([rx.Id], ct)).TryGetValue(rx.Id, out var correcting))
        {
            return await DenyAsync(d, AuditAction.PrescriptionSlipHandedOver, rx, SlipTarget(slip.Id), "correction-in-progress",
                "医師がこの処方を訂正しています。この処方箋を渡さないでください", new() { ["author"] = correcting.Author });
        }

        await d.Slips.InsertHandoverAsync(slip, requestId, ct);
        d.Recorder.Record(new AuditEvent(AuditAction.PrescriptionSlipHandedOver, AuditOutcome.Succeeded) { Patient = PatientId.From(rx.PatientId), Target = SlipTarget(slip.Id) });
        var saved = await d.Slips.SlipAsync(slip.Id, ct) ?? throw new InvalidOperationException("発行の行が見えません。");
        await d.UnitOfWork.CommitAsync(ct);
        return Results.Ok(new { slipId = slip.Id, handedAt = saved.Handover!.HandedAt });
    }

    /// <summary>始末の結果の符号（5.6。DB の CHECK と同じ一覧）。</summary>
    internal static readonly IReadOnlyList<string> SettlementOutcomes = ["retrieved", "pharmacy_notified"];

    private static async Task<IResult> SettleSlipAsync(PrescriptionSlipId slipId, JsonElement body, SlipDeps d, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "requestId", "patientId", "encounterId", "outcome", "note");
        var outcome = input.String("outcome", "始末の結果の指定が正しくありません");
        if (outcome is null || !SettlementOutcomes.Contains(outcome, StringComparer.Ordinal))
        {
            input.Errors["outcome"] = ["始末の結果の指定が正しくありません"];
        }

        var note = ReadSlipText(input, "note", "補足は200文字以内で入れてください", input.Errors, "note");
        var (refused, slip, rx, requestId) = await StartSlipWriteAsync(slipId, input, AuditAction.PrescriptionSlipSettled, d, ct);
        if (slip is null || rx is null)
        {
            return refused!;
        }

        // 3. 送り直しと、別の要求の始末（状態は始末の後に settled に変わるので、状態より先に見る）。
        if (await d.Slips.SettlementSlipByRequestAsync(d.Store.CurrentStaff.Value, requestId, ct) is { } same)
        {
            if (same != slip.Id || slip.Settlement!.Outcome != outcome)
            {
                return await RollbackAsync(d, RequestIdReused(), ct);
            }

            return await RollbackAsync(d, SettledBody(slip, await WasCurrentAsync(d, slip, slip.Settlement.SettledAt, ct)), ct);
        }

        if (slip.Settlement is { } settled)
        {
            return await RollbackAsync(d, Conflict("slip-already-settled", "この処方箋の始末はすでに記録されています", new() { ["settledBy"] = settled.SettledBy, ["settledAt"] = settled.SettledAt }), ct);
        }

        // 4・5. 交付の記録の有無・状態によらず受ける（今の紙も、患者が返したら始末できる）。
        var wasCurrent = SlipStatus.Of(slip, await d.CurrentVersionAsync(rx.Id, ct), await d.Slips.OfPrescriptionsAsync([rx.Id], ct)) == SlipStatus.Current;
        await d.Slips.InsertSettlementAsync(slip, outcome!, note, requestId, ct);
        d.Recorder.Record(new AuditEvent(AuditAction.PrescriptionSlipSettled, AuditOutcome.Succeeded) { Patient = PatientId.From(rx.PatientId), Target = SlipTarget(slip.Id) });
        var saved = await d.Slips.SlipAsync(slip.Id, ct) ?? throw new InvalidOperationException("発行の行が見えません。");
        await d.UnitOfWork.CommitAsync(ct);
        return SettledBody(saved, wasCurrent);
    }

    private static IResult SettledBody(SlipRow slip, bool wasCurrent) =>
        Results.Ok(new { slipId = slip.Id, settledAt = slip.Settlement!.SettledAt, currentSlipSettled = wasCurrent });

    /// <summary>始末した時点で今の紙だったか（送り直しで、始末の後の訂正・取消・再発行に影響されずに同じ答えを返す）。</summary>
    private static async Task<bool> WasCurrentAsync(SlipDeps d, SlipRow slip, DateTimeOffset at, CancellationToken ct) =>
        (await d.Store.CancellationAsync(slip.PrescriptionId, ct) is not { } cancelled || cancelled.CancelledAt > at)
        && (await d.Store.VersionsOfPrescriptionAsync(slip.PrescriptionId, ct)).All(v => v.VersionNumber <= slip.VersionNumber || v.FinalizedAt > at)
        && (await d.Slips.OfPrescriptionsAsync([slip.PrescriptionId], ct)).All(s => s.IssueNumber <= slip.IssueNumber || s.IssuedAt > at);

    // ---- 訂正の後の版の紙を出さない記録（7.7） ----

    /// <summary>出さない理由の区分（5.8。DB の CHECK と同じ一覧）。</summary>
    internal static readonly IReadOnlyList<string> WaiverReasons = ["pharmacy_inquiry", "not_handed_to_patient", "other"];

    private static async Task<IResult> WaiveSlipAsync(PrescriptionId prescriptionId, JsonElement body, SlipDeps d, CancellationToken ct)
    {
        if (await d.Store.PrescriptionAsync(prescriptionId.Value, ct) is not { } rx)
        {
            return await RollbackAsync(d, NotFoundResults.NotFound(), ct);
        }

        var input = RequestBody.Read(body, "requestId", "patientId", "encounterId", "versionId", "reason", "note");
        var requestId = ReadRequestId(input);
        var patient = ReadPatientId(input);
        var encounter = ReadEncounterId(input);
        var versionId = ReadVersionId(input);
        var reason = input.String("reason", "出さない理由の指定が正しくありません");
        var note = ReadSlipText(input, "note", "補足は200文字以内で入れてください", input.Errors, "note");
        if (reason is null || !WaiverReasons.Contains(reason, StringComparer.Ordinal))
        {
            input.Errors["reason"] = ["出さない理由の指定が正しくありません"];
        }
        else if (reason == "other" && note is null && !input.Errors.ContainsKey("note"))
        {
            input.Errors["note"] = ["その他を選んだときは補足を入れてください"];
        }

        if (input.ErrorResult() is { } invalid || patient is null || encounter is null)
        {
            return await RollbackAsync(d, input.ErrorResult()!, ct);
        }

        if (rx.PatientId != patient.Value.Value || rx.EncounterId != encounter.Value.Value)
        {
            return await ContextMismatchAsync(d.UnitOfWork, d.Denials, d.Recorder, AuditAction.PrescriptionSlipWaived, PatientId.From(rx.PatientId), RxTarget(rx.Id));
        }

        var locked = await d.Progress.LockAsync(encounter.Value, ct) ?? throw new InvalidOperationException("処方の受付が見えません。");
        if (locked.Status == EncounterStatus.Cancelled)
        {
            return await RollbackAsync(d, Conflict("encounter-cancelled", "取り消された受付です"), ct);
        }

        await d.Store.LockPrescriptionAdvisoryAsync(rx.Id, ct);

        // 3. 送り直しと、別の要求の記録（記録の後は知らせが消えるので、状態より先に見る）。
        if (await d.Slips.WaiverByRequestAsync(d.Store.CurrentStaff.Value, requestId, ct) is { } same)
        {
            return await RollbackAsync(d, same.PrescriptionId == rx.Id && same.VersionId == versionId && same.Reason == reason && same.Note == note ? WaivedBody(same) : RequestIdReused(), ct);
        }

        if ((await d.Slips.WaiversAsync([versionId], ct)).TryGetValue(versionId, out var other) && other.PrescriptionId == rx.Id)
        {
            return await DenyAsync(d, AuditAction.PrescriptionSlipWaived, rx, RxTarget(rx.Id), "slip-waiver-already-recorded", "この版の処方箋を出さないことはすでに記録されています",
                new() { ["recordedBy"] = other.RecordedBy, ["recordedAt"] = other.RecordedAt });
        }

        // 4. 今の確定版で、一度は刷っていて、今の版をまだ刷っていない処方だけ。
        var (refused, current) = await CheckCurrentAsync(d, AuditAction.PrescriptionSlipWaived, rx, versionId, ct);
        if (current is null)
        {
            return refused!;
        }

        var issued = await d.Slips.OfPrescriptionsAsync([rx.Id], ct);
        if (issued.Count == 0 || issued[^1].VersionNumber >= current.VersionNumber)
        {
            return await DenyAsync(d, AuditAction.PrescriptionSlipWaived, rx, RxTarget(rx.Id), "slip-waiver-not-applicable", "訂正の後の処方箋を待っている処方ではありません");
        }

        // 5. 記録と監査（対象は処方の版。理由と補足は入れない）。
        await d.Slips.InsertWaiverAsync(current, reason!, note, requestId, ct);
        d.Recorder.Record(new AuditEvent(AuditAction.PrescriptionSlipWaived, AuditOutcome.Succeeded)
        {
            Patient = PatientId.From(rx.PatientId),
            Target = new AuditTarget(AuditTargetType.PrescriptionVersion, AuditTargetId.From(current.Id)),
        });
        var saved = (await d.Slips.WaiversAsync([current.Id], ct))[current.Id];
        await d.UnitOfWork.CommitAsync(ct);
        return WaivedBody(saved);
    }

    private static IResult WaivedBody(SlipWaiverRow waiver) =>
        Results.Ok(new { prescriptionId = waiver.PrescriptionId, versionId = waiver.VersionId, recordedAt = waiver.RecordedAt });

    // ---- 控え（7.5） ----

    private static async Task<IResult> ReadSlipAsync(PrescriptionSlipId slipId, string? accessReason, HttpContext http, SlipDeps d, CancellationToken ct)
    {
        NoStore(http);
        var slip = await d.Slips.SlipAsync(slipId.Value, ct);
        var rx = slip is null ? null : await d.Store.PrescriptionAsync(slip.PrescriptionId, ct);
        if (slip is null || rx is null)
        {
            return await RollbackAsync(d, NotFoundResults.NotFound(), ct);
        }

        if (await OpenSlipPatientAsync(d, PatientId.From(rx.PatientId), accessReason, ct) is { } refused)
        {
            return refused;
        }

        var all = await d.Slips.OfPrescriptionsAsync([rx.Id], ct);
        var current = await d.CurrentVersionAsync(rx.Id, ct);
        var context = await d.Reader.ContextAsync(PatientId.From(rx.PatientId), EncounterId.From(rx.EncounterId), ct);
        var changed = await d.Reader.InsuranceChangedAsync(PatientId.From(rx.PatientId), context.Insurance, [slip], ct);
        var names = await StaffRefsAsync(d.Staff, StaffOf(slip), ct);
        var body = SlipJson(slip, current, all, changed, names);
        body["prescriptionId"] = rx.Id;
        body["patientId"] = rx.PatientId;
        body["encounterId"] = rx.EncounterId;
        body["printable"] = false; // 控え。印刷用の CSS の対象にしない（3.1）
        body["document"] = SlipDocumentJson.Deserialize(await d.Slips.ContentAsync(slip.Id, ct));
        await d.UnitOfWork.CommitAsync(ct); // 閲覧の記録を書いてから患者の情報を返す（ADR-0012）
        return Results.Ok(body);
    }

    private static IEnumerable<Guid> StaffOf(SlipRow slip) => new[] { slip.IssuedBy, slip.Handover?.HandedBy, slip.Settlement?.SettledBy }.OfType<Guid>();

    private static Dictionary<string, object?> SlipJson(SlipRow s, Guid? currentVersion, List<SlipRow> all, HashSet<Guid> insuranceChanged, Func<Guid, object> names) => new(StringComparer.Ordinal)
    {
        ["slipId"] = s.Id,
        ["issueNumber"] = s.IssueNumber,
        ["slipLabel"] = PrescriptionSlipComposer.LabelOf(s.Id, s.IssueNumber),
        ["versionNumber"] = s.VersionNumber,
        ["isCurrentVersion"] = s.VersionId == currentVersion,
        ["status"] = SlipStatus.Of(s, currentVersion, all),
        ["issuedAt"] = s.IssuedAt,
        ["issuedBy"] = names(s.IssuedBy),
        ["reissueCause"] = s.ReissueCause,
        ["reissueReason"] = s.ReissueReason,
        ["slipDate"] = PrescriptionSlipComposer.IsoDate(s.SlipDate),
        ["handover"] = s.Handover is { } h ? new { handedAt = h.HandedAt, handedBy = names(h.HandedBy) } : null,
        ["settlement"] = s.Settlement is { } t ? new { outcome = t.Outcome, note = t.Note, settledAt = t.SettledAt, settledBy = names(t.SettledBy) } : null,
        ["insuranceChangedSincePrint"] = insuranceChanged.Contains(s.Id),
    };

    // ---- 受付の処方箋の一覧（8.1） ----

    /// <summary>処方箋の画面に出す処方と、その材料（8.1 と 8.4 で同じ条件・同じ並び）。</summary>
    private sealed record ShownSlips(
        List<PrescriptionRow> Prescriptions, Dictionary<Guid, VersionRow> Latest, Dictionary<Guid, string> Dispensing, Dictionary<Guid, CancellationRow> Cancellations,
        ILookup<Guid, SlipRow> Slips)
    {
        /// <summary>今の確定版（取消した処方は null）。</summary>
        public Guid? CurrentVersion(Guid prescription) => Cancellations.ContainsKey(prescription) ? null : Latest[prescription].Id;
    }

    /// <summary>
    /// 院外の処方と、発行が1つでもある処方（取消・刷った後の院内への訂正を含む。古い紙の始末を記録する入口をなくさない）。下書きだけの処方は出さない。
    /// </summary>
    private static async Task<ShownSlips> ShownAsync(SlipDeps d, List<PrescriptionRow> prescriptions, CancellationToken ct)
    {
        var ids = prescriptions.Select(p => p.Id).ToList();
        var latest = (await d.Store.LatestVersionsOfPrescriptionsAsync(ids, ct)).ToDictionary(v => v.PrescriptionId);
        var contents = (await d.Store.ContentsAsync(latest.Values.Select(v => v.ContentId).ToList(), ct)).ToDictionary(c => c.Id);
        var dispensing = latest.Values.ToDictionary(v => v.PrescriptionId, v => contents[v.ContentId].Dispensing);
        var cancellations = (await d.Store.CancellationsAsync(ids, ct)).ToDictionary(c => c.PrescriptionId);
        var slips = (await d.Slips.OfPrescriptionsAsync(ids, ct)).ToLookup(s => s.PrescriptionId);
        var shown = prescriptions.Where(p => latest.ContainsKey(p.Id) && (slips[p.Id].Any() || (dispensing[p.Id] == "outside" && !cancellations.ContainsKey(p.Id)))).ToList();
        return new ShownSlips(shown, latest, dispensing, cancellations, slips);
    }

    private static async Task<IResult> ListSlipsAsync(EncounterId encounterId, string? accessReason, HttpContext http, SlipDeps d, CancellationToken ct)
    {
        NoStore(http);
        await d.UnitOfWork.BeginAsync(ct);
        if (await d.Encounters.GetAsync(encounterId, ct) is not { } summary)
        {
            return await RollbackAsync(d, NotFoundResults.NotFound(), ct);
        }

        if (await OpenSlipPatientAsync(d, summary.PatientId, accessReason, ct) is { } refused)
        {
            return refused;
        }

        var found = await ShownAsync(d, await d.Store.PrescriptionsOfEncounterAsync(encounterId.Value, ct), ct);
        var (latest, cancellations, slips) = (found.Latest, found.Cancellations, found.Slips);
        var shown = found.Prescriptions.Select(p => p.Id).ToList();
        var contents = await d.Reader.ContentsAsync(shown.Select(id => latest[id]).ToList(), ct);

        var context = await d.Reader.ContextAsync(summary.PatientId, encounterId, ct);
        var correcting = await d.Store.CorrectionsInProgressAsync(shown, ct);
        var flags = await d.Store.Slips.ReadAsync(shown, ct);
        var waivers = await d.Slips.WaiversAsync(shown.Select(id => latest[id].Id).ToList(), ct);
        var ended = await EndedAsync(d, shown, slips, cancellations, ct);
        var shownSlips = shown.SelectMany(id => slips[id]).ToList();
        var changed = await d.Reader.InsuranceChangedAsync(summary.PatientId, context.Insurance, shownSlips, ct);
        var staffIds = shown.Select(id => latest[id].FinalizedBy).Concat(shownSlips.SelectMany(StaffOf)).Concat(correcting.Values.Select(c => c.Author))
            .Concat(waivers.Values.Select(w => w.RecordedBy)).Concat(ended.Values.Select(e => e.By)).Distinct().ToList();
        var displayNames = await d.Staff.GetDisplayNamesAsync(staffIds.Select(StaffId.From).ToList(), ct);
        string? NameOf(Guid id) => displayNames.TryGetValue(StaffId.From(id), out var name) ? name : null;
        object Ref(Guid id) => new { staffId = id, displayName = NameOf(id) };

        var items = shown.Select(id =>
        {
            var version = latest[id];
            var cancelled = cancellations.ContainsKey(id);
            var mine = slips[id].ToList();
            var currentVersion = found.CurrentVersion(id);
            var draft = PrescriptionSlipReader.Draft(context, contents[version.Id], mine.Count == 0 ? null : mine[^1], null, NameOf(version.FinalizedBy));
            var blockers = new List<SlipBlocker>();
            if (cancelled)
            {
                blockers.Add(new SlipBlocker("prescription-cancelled"));
            }

            if (correcting.ContainsKey(id))
            {
                blockers.Add(new SlipBlocker("correction-in-progress"));
            }

            if (contents[version.Id].Dispensing != "outside")
            {
                blockers.Add(new SlipBlocker("not-outside-dispensing"));
            }

            blockers.AddRange(draft.Blockers);
            var flag = flags.TryGetValue(id, out var f) ? f : new PrescriptionSlipFlags(false, false);
            var outOfPeriod = context.Insurance.OutOfPeriodOn(draft.SlipDay); // 今日でなく交付年月日で決める（3.9）
            return new
            {
                prescriptionId = id,
                versionId = version.Id,
                versionNumber = version.VersionNumber,
                state = cancelled ? "cancelled" : "current",
                correctionInProgress = CorrectionJson(correcting, id, Ref),
                slipStatus = mine.Any(s => SlipStatus.Of(s, currentVersion, mine) == SlipStatus.Current) ? "printed" : "not-printed",
                printable = blockers.Count == 0,
                blockers = blockers.Select(BlockerJson).ToList(),
                preview = draft.Preview,
                previewDigest = blockers.Count == 0 ? draft.Digest(context.Today, outOfPeriod) : null,
                usePeriodElapsed = PrescriptionSlipComposer.UsePeriodElapsed(draft.SlipDay, context.Today),
                usePeriodLastDate = PrescriptionSlipComposer.IsoDate(PrescriptionSlipComposer.UsePeriodLastDate(draft.SlipDay)),
                firstSlipAfterServiceDate = mine.Count == 0 && summary.ServiceDate < context.Today,
                insuranceOutOfPeriod = outOfPeriod,
                finalized = new { finalizedAt = version.FinalizedAt, finalizedBy = Ref(version.FinalizedBy) },
                outdatedBy = ended.TryGetValue(id, out var e) ? new { at = e.At, by = Ref(e.By), kind = e.Kind } : null,
                slips = mine.Select(s => SlipJson(s, currentVersion, mine, changed, Ref)).ToList(),
                settlementRequired = flag.SettlementRequired,
                newVersionPending = flag.NewVersionPending,
                slipWaiver = waivers.TryGetValue(version.Id, out var w) ? new { reason = w.Reason, note = w.Note, recordedAt = w.RecordedAt, recordedBy = Ref(w.RecordedBy) } : null,
            };
        }).ToList();

        await d.UnitOfWork.CommitAsync(ct); // 閲覧の記録を書いてから患者の情報を返す（ADR-0012）
        return Results.Ok(new
        {
            encounterId = encounterId.Value,
            patientId = summary.PatientId.Value,
            serviceDate = PrescriptionSlipComposer.IsoDate(summary.ServiceDate),
            serviceDateIsToday = summary.ServiceDate == context.Today,
            insurance = new { state = context.Insurance.State },
            facilityProfile = context.Facility is null ? "missing" : "ok",
            prescriptions = items,
        });
    }

    // ---- 患者の処方箋の一覧（8.4） ----

    /// <summary>
    /// 患者の受付のうち、8.1 が処方を1つ以上返す受付（受付の時刻の新しい順。取消した受付も除かない）。前の日に渡した紙の再発行の入口（HZ-561）。
    /// 薬名・量・写しは返さない（中身を見るのは 8.1）。患者1人の情報なので閲覧の記録を積む。
    /// </summary>
    private static async Task<IResult> ListPatientSlipsAsync(PatientId patientId, string? accessReason, HttpContext http, SlipDeps d, CancellationToken ct)
    {
        NoStore(http);
        await d.UnitOfWork.BeginAsync(ct);
        if (await d.Patients.GetCurrentDemographicsVersionAsync(patientId, ct) is null)
        {
            return await RollbackAsync(d, NotFoundResults.NotFound(), ct);
        }

        if (await OpenSlipPatientAsync(d, patientId, accessReason, ct) is { } refused)
        {
            return refused;
        }

        var found = await ShownAsync(d, await d.Store.PrescriptionsOfPatientAsync(patientId.Value, ct), ct);
        var groups = new List<(EncounterSummary Encounter, List<PrescriptionRow> Prescriptions)>();
        foreach (var group in found.Prescriptions.GroupBy(p => p.EncounterId))
        {
            groups.Add((await d.Encounters.GetAsync(EncounterId.From(group.Key), ct) ?? throw new InvalidOperationException("処方の受付が見えません。"), group.ToList()));
        }

        // 受付の時刻で並べてから、受付の数で切る（処方の数で先に切ると、並びと truncated がずれる）。
        var kept = groups.OrderByDescending(g => g.Encounter.AcceptedAt).ThenByDescending(g => g.Encounter.EncounterId.Value).Take(MaxPatientSlipEncounters).ToList();
        var flags = await d.Store.Slips.ReadAsync(kept.SelectMany(g => g.Prescriptions).Select(p => p.Id).ToList(), ct);
        var physicians = await StaffRefsAsync(d.Staff, kept.Select(g => g.Encounter.AttendingPhysician.Value).Distinct(), ct);
        var encounters = kept.Select(g => new
        {
            encounterId = g.Encounter.EncounterId.Value,
            serviceDate = PrescriptionSlipComposer.IsoDate(g.Encounter.ServiceDate),
            acceptedAt = g.Encounter.AcceptedAt,
            departmentName = g.Encounter.DepartmentName,
            attendingPhysician = physicians(g.Encounter.AttendingPhysician.Value),
            prescriptions = g.Prescriptions.Select(p =>
            {
                var mine = found.Slips[p.Id].ToList();
                var last = mine.Count == 0 ? null : mine[^1];
                var flag = flags.TryGetValue(p.Id, out var f) ? f : new PrescriptionSlipFlags(false, false);
                return new
                {
                    prescriptionId = p.Id,
                    versionNumber = found.Latest[p.Id].VersionNumber,
                    state = found.Cancellations.ContainsKey(p.Id) ? "cancelled" : "current",
                    dispensing = found.Dispensing[p.Id],
                    slipCount = mine.Count,
                    lastSlip = last is null ? null : new
                    {
                        issueNumber = last.IssueNumber,
                        slipLabel = PrescriptionSlipComposer.LabelOf(last.Id, last.IssueNumber),
                        issuedAt = last.IssuedAt,
                        slipDate = PrescriptionSlipComposer.IsoDate(last.SlipDate),
                        status = SlipStatus.Of(last, found.CurrentVersion(p.Id), mine),
                        handover = last.Handover is null ? "not-recorded" : "recorded",
                    },
                    settlementRequired = flag.SettlementRequired,
                    newVersionPending = flag.NewVersionPending,
                };
            }).ToList(),
        }).ToList();
        await d.UnitOfWork.CommitAsync(ct); // 閲覧の記録を書いてから患者の情報を返す（ADR-0012）
        return Results.Ok(new { patientId = patientId.Value, encounters, truncated = groups.Count > kept.Count });
    }

    /// <summary>紙を古くした操作（時刻・医師・種類）。</summary>
    private sealed record SlipEnded(DateTimeOffset At, Guid By, string Kind);

    /// <summary>
    /// 処方が古くなった操作（8.1 の outdatedBy・8.3 の「古くなった時刻」）。取消した処方は取消、そうでなければ、始末の済んでいない最も古い版の紙
    /// （どれも済んでいれば最後の紙）を置き換えた訂正の確定。今の版の紙しかない処方は含めない。
    /// </summary>
    private static async Task<Dictionary<Guid, SlipEnded>> EndedAsync(
        SlipDeps d, IReadOnlyCollection<Guid> prescriptions, ILookup<Guid, SlipRow> slips, Dictionary<Guid, CancellationRow> cancellations, CancellationToken ct)
    {
        var result = new Dictionary<Guid, SlipEnded>();
        foreach (var id in prescriptions.Where(id => slips[id].Any()))
        {
            if (cancellations.TryGetValue(id, out var cancelled))
            {
                result[id] = new SlipEnded(cancelled.CancelledAt, cancelled.CancelledBy, "cancellation");
                continue;
            }

            var versions = await d.Store.VersionsOfPrescriptionAsync(id, ct);
            var old = slips[id].Where(s => s.VersionNumber < versions[^1].VersionNumber).ToList();
            if (old.Count == 0)
            {
                continue;
            }

            var paper = old.FirstOrDefault(s => s.Settlement is null) ?? old[^1];
            var next = versions.Single(v => v.VersionNumber == paper.VersionNumber + 1);
            result[id] = new SlipEnded(next.FinalizedAt, next.FinalizedBy, "correction");
        }

        return result;
    }

    // ---- 始末・印刷の要る処方箋の一覧（8.3） ----

    private static async Task<IResult> SlipAttentionAsync(HttpContext http, SlipDeps d, CancellationToken ct)
    {
        NoStore(http);
        var flags = await d.Slips.AttentionAsync(ct);
        var rxs = await d.Slips.PrescriptionsAsync(flags.Keys, ct);
        var slips = (await d.Slips.OfPrescriptionsAsync(flags.Keys, ct)).ToLookup(s => s.PrescriptionId);
        var cancellations = (await d.Store.CancellationsAsync(flags.Keys, ct)).ToDictionary(c => c.PrescriptionId);
        var latest = (await d.Store.LatestVersionsOfPrescriptionsAsync(flags.Keys, ct)).ToDictionary(v => v.PrescriptionId);
        var ended = await EndedAsync(d, flags.Keys, slips, cancellations, ct);
        var banners = await d.Patients.GetBannersAsync(rxs.Values.Select(r => PatientId.From(r.PatientId)).Distinct().ToList(), ct);
        var dates = new Dictionary<Guid, DateOnly?>();
        foreach (var encounter in rxs.Values.Select(r => r.EncounterId).Distinct())
        {
            dates[encounter] = (await d.Encounters.GetAsync(EncounterId.From(encounter), ct))?.ServiceDate;
        }

        var items = flags.OrderBy(x => ended[x.Key].At).ThenBy(x => x.Key).Select(x =>
        {
            var rx = rxs[x.Key];
            Guid? currentVersion = cancellations.ContainsKey(x.Key) ? null : latest[x.Key].Id;
            var mine = slips[x.Key].ToList();
            var banner = banners.TryGetValue(PatientId.From(rx.PatientId), out var b) ? b : null;
            return new
            {
                prescriptionId = x.Key,
                patientId = rx.PatientId,
                patientNumber = banner?.PatientNumber.ToString(),
                name = banner?.Name,
                nameKana = banner?.NameKana,
                birthDate = banner is null ? null : PrescriptionSlipComposer.IsoDate(banner.BirthDate),
                encounterId = rx.EncounterId,
                serviceDate = dates[rx.EncounterId] is { } date ? PrescriptionSlipComposer.IsoDate(date) : null,
                settlementRequired = x.Value.SettlementRequired,
                newVersionPending = x.Value.NewVersionPending,
                slips = mine.Where(s => SlipStatus.Of(s, currentVersion, mine) == SlipStatus.Outdated).Select(s => new
                {
                    slipId = s.Id,
                    slipLabel = PrescriptionSlipComposer.LabelOf(s.Id, s.IssueNumber),
                    issueNumber = s.IssueNumber,
                    issuedAt = s.IssuedAt,
                    handover = s.Handover is null ? "not-recorded" : "recorded",
                }).ToList(),
                outdatedAt = ended[x.Key].At,
            };
        }).ToList();

        // 医療機関全体の患者の表示名を返すので、一覧を開いたことを1件だけ残す（患者ごとの閲覧の記録は積まない。8.3 の P1）。
        d.Recorder.Record(new AuditEvent(AuditAction.PrescriptionSlipAttentionViewed, AuditOutcome.Succeeded));
        await d.UnitOfWork.CommitAsync(ct);
        return Results.Ok(new { items });
    }

    /// <summary>件数だけ（受付一覧の見出しが自動で読み直す。患者の情報を返さないので、記録を積まず、無操作の時刻も進めない。17.9）。</summary>
    private static async Task<IResult> SlipAttentionCountAsync(HttpContext http, SlipDeps d, CancellationToken ct)
    {
        NoStore(http);
        var count = (await d.Slips.AttentionAsync(ct)).Count;
        return await RollbackAsync(d, Results.Ok(new { count }), ct);
    }
}
