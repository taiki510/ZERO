using System.Data.Common;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Patients;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Modules.BillingLink;

/// <summary>
/// 会計連携の操作（docs/specs/billing-link.md 6節、visit-flow.md 6.5・6.6・7.3）。判定の順は、認証 → 操作の権限（403）→ 対象の取得（404。別の医療機関の ID は
/// 存在しない ID と1バイトも違わない応答）→ 入力の検査（400）→ 業務の判断（409）。
/// 外への呼び出しは、試行の行をコミットした後に、トランザクションの外で行う（DB の接続もロックも持たない。3.3・6.0）。結果は別のトランザクションで、
/// 受付の行をロックしてから書く。どの応答・ログにも、レセコンの患者番号・送った内容・相手の応答の文言を入れない（9節）。
/// </summary>
internal sealed class BillingOperations(
    SubmissionLedger ledger, AdapterInvoker invoker, IEncounterProgress progress, IEncounterDirectory encounters, IEncounterRecordFacts facts,
    IPatientDirectory patients, IStaffDirectory staff, IUnitOfWork unitOfWork, IAuditRecorder recorder, ICurrentUser user, ITenantContext tenant,
    BillingLinkOptions options, BillingLinkSettingStore settings, EncounterLedgerReader snapshots, BillingActorContext actors, ILogger<BillingOperations> logger,
    Zero.Modules.Orders.IEncounterDiseasesForBilling diseases, ReceiptPatientCheck patientCheck)
{
    private StaffId Staff => user.StaffId ?? throw new InvalidOperationException("職員でない利用者が会計連携の操作を呼びました。");

    /// <summary>台帳の行の主体（職員の要求では職員、背景の処理では自動の種類。ADR-0038 決定4）。</summary>
    private BillingActor Actor => actors.Current;

    // ---- 送信（6.1、visit-flow.md 6.5） ----

    public Task<IResult> SubmitAsync(EncounterId encounterId, JsonElement body, CancellationToken ct) => SubmitCoreAsync(encounterId, body, retried: false, null, ct);

    /// <param name="preList">送る前の確かめ（billing-link-m3.md 6.1）で読んだ相手の一覧。null なら、送る手前でトランザクションを取り消して一覧を読み、もう一度判定する。</param>
    private async Task<IResult> SubmitCoreAsync(EncounterId encounterId, JsonElement body, bool retried, PreSendList? preList, CancellationToken ct)
    {
        // 1. 受付をロックする（同じ受付の操作を1件ずつ。冪等キーの確かめはロックの後。visit-flow.md 6.0）。
        var locked = await progress.LockAsync(encounterId, ct);
        if (locked is null)
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        // 要求の本文から取るのは idempotencyKey と照らすための patientId だけ。余計な項目は使わない（6.1、B-01）。
        var input = RequestBody.ReadIgnoringUnknown(body, "idempotencyKey", "patientId");
        var key = ReadKey(input, "idempotencyKey");
        var patient = ReadPatientId(input);
        if (input.ErrorResult() is { } invalid || patient is null)
        {
            return await RollbackAsync(input.ErrorResult()!, ct);
        }

        if (locked.Status == EncounterStatus.Cancelled)
        {
            return await RollbackAsync(Problem(StatusCodes.Status409Conflict, "encounter-cancelled", "取り消された受付です"), ct);
        }

        if (locked.PatientId != patient.Value)
        {
            return await RollbackAsync(ContextMismatch(), ct);
        }

        var summary = await encounters.GetAsync(encounterId, ct) ?? throw new InvalidOperationException("ロックの下で受付が見えなくなりました。");

        // 1a. レセコンの受付を取り消した受付には送らない（billing-link-m3.md 12.6 の最後の形。ほかの確かめより先に止める）。
        if ((await snapshots.ReadAsync(encounterId, ct)).ReceiptVisitCancelled)
        {
            return await RollbackAsync(ReceiptVisitCancelled(), ct);
        }

        // 2. 同じ受付の送信が既にある：同じ鍵なら今の状態（二度押し・結果が分からなかった送り直し）、違う鍵なら 409。
        var existing = await ledger.FindByEncounterAsync(encounterId, ct);
        if (existing is not null)
        {
            if (existing.IdempotencyKey == key)
            {
                var first = await ledger.FindAttemptByKeyAsync(existing.Id, key, ct);
                return await StateAfterAttemptAsync(summary, first?.Id, ct);
            }

            var current = await ledger.ReadStateAsync(summary, ct);
            return await RollbackAsync(Problem(StatusCodes.Status409Conflict, "already-submitted", "この受付は既に送っています。送り直しは送信の画面から行ってください", current), ct);
        }

        if (await ledger.KeyUsedElsewhereAsync(key, encounterId, ct))
        {
            return await RollbackAsync(Problem(StatusCodes.Status409Conflict, "idempotency-key-reused", "この要求は既に別の受付で使われています"), ct);
        }

        // 2a. 初めての送信は医療機関の今の持ち主の設定で分ける（ADR-0035 決定2・7、billing-link-m3.md 6.1）。receipt_system なら来院を送らない。
        // zero でも、受付に結び付けがあれば結び付けの形のまま進める（送信と結び付けを1つの受付に並べない）。どちらも受付の行のロックの後に確かめる。
        if (await settings.ReadOwnerAsync(ct) != Owners.Zero || await ledger.HasVisitLinkAsync(encounterId, ct))
        {
            return await RollbackAsync(VisitRegistrationNotUsed(), ct);
        }

        // 3. 確定した医師の記録があること（REQ-501 の1）。
        var recordFacts = await facts.GetAsync(encounterId, ct);
        if (recordFacts.FinalizedPhysicianRecordCount < 1)
        {
            return await RollbackAsync(Problem(StatusCodes.Status409Conflict, "no-finalized-record", "確定した記録がない受付は送れません"), ct);
        }

        // 3a. 「診察終了」から手で戻した受付は、確定した記録があっても「診察中」なので送らない（#545、reception-list-remaining.md 9節。
        // 確かめずに進むと、外へ送った後に遷移で止まる）。中途データの送信と同じ符号。
        if (locked.Status < EncounterStatus.ExaminationFinished)
        {
            return await RollbackAsync(Problem(StatusCodes.Status409Conflict, "encounter-not-finished", "診察が終わっていない受付は送れません"), ct);
        }

        // 4. 患者の対応があること（REQ-501 の5）。対応と送る中身の患者は、本文でなく受付の行の患者から取る（上の照合が後の手直しで崩れても、
        // 別の患者の番号で来院を登録しない。守りを二重にする。HZ-106、PR #287 の臨床安全の推奨1）。
        var encounterPatient = locked.PatientId;
        var link = await ledger.FindCurrentLinkAsync(encounterPatient, ct);
        if (link is null)
        {
            return await RollbackAsync(Problem(StatusCodes.Status409Conflict, "patient-link-missing", "レセコンの患者番号が対応づけられていません"), ct);
        }

        // 4a. 担当医・診療科の対応があること（REQ-501 の5、billing-link-m3.md 6.1）。担当医は受付の行の担当医で引く（医療機関の対応のどれかではない。HZ-106）。
        // なければ何も書かず、部品も呼ばない。
        var physicianLink = await ledger.FindPhysicianLinkAsync(summary.AttendingPhysician, forUpdate: false, ct);
        if (physicianLink is null)
        {
            return await RollbackAsync(Problem(StatusCodes.Status409Conflict, "physician-link-missing",
                "担当医にレセコンの医師コードが対応づけられていません。管理者に対応づけを頼んでください"), ct);
        }

        var departmentLink = await ledger.FindDepartmentLinkAsync(summary.DepartmentId, forUpdate: false, ct);
        if (departmentLink is null)
        {
            return await RollbackAsync(Problem(StatusCodes.Status409Conflict, "department-link-missing",
                "受付の診療科にレセコンの診療科コードが対応づけられていません。管理者に対応づけを頼んでください"), ct);
        }

        // 値は DB の CHECK が形を守っている。読めなければ不具合として止める（値を文言に入れない）。
        var physicianCode = ReceiptPhysicianCode.TryParse(physicianLink.ReceiptCode, out var pc) ? pc : throw new InvalidOperationException("医師の対応の符号の形が誤っています。");
        var department = ReceiptDepartmentCode.TryParse(departmentLink.ReceiptCode, out var dc) ? dc : throw new InvalidOperationException("診療科の対応の符号の形が誤っています。");

        // 5. 同じ患者番号・診療日・診療科の来院の登録が別の受付にあれば送らない（HZ-107）。診療科は送る符号（対応表の値）で照らす（billing-link-m3.md 4.2）。
        // 相手の受付IDは同じ患者のときだけ返す。
        var same = await ledger.FindSameVisitElsewhereAsync(link.Number, summary.ServiceDate, department.Value, summary.DepartmentId, encounterId, ct);
        if (same is not null)
        {
            var extra = same.Patient == encounterPatient ? new Dictionary<string, object?> { ["encounterId"] = same.Encounter.Value } : null;
            return await RollbackAsync(Problem(StatusCodes.Status409Conflict, "same-day-visit-already-submitted",
                "同じ日・同じ診療科の別の受付で既に送っています。この受付はレセコンで直接扱ってください", extra: extra), ct);
        }

        // 5a. 送る前の確かめ（ADR-0035 決定7、billing-link-m3.md 6.1）。外への呼び出しはトランザクションの外で行うので、まだ読んでいなければ
        // ここで取り消して一覧を読み、もう一度はじめから判定する（ロックの後の確かめ・結び付けの確かめをやり直す）。
        if (preList is null)
        {
            await unitOfWork.RollbackAsync(ct);
            var listed = await ReadPreSendListAsync(summary.ServiceDate, link.Number, ct);
            if (listed is null)
            {
                return ListUnavailable();
            }

            return await SubmitCoreAsync(encounterId, body, retried, listed, ct);
        }

        // 5b. 照会した患者が、いま送る番号の患者か（照会している間に対応が変わったら、新しい番号で1回だけ読み直す。orca-adapter.md 4.2）。
        if (preList.Patient.Number.Value != link.Number.Value)
        {
            await unitOfWork.RollbackAsync(ct);
            return preList.PatientReread
                ? ReceiptPatientCheck.LinkChanged()
                : await SubmitCoreAsync(encounterId, body, retried, preList with { Patient = await patientCheck.AskAsync(link.Number), PatientReread = true }, ct);
        }

        // 5c. 送る番号の患者が、この受付の患者か（照らすのは今の版。違えば何も書かない。HZ-106）。相手の受付の有無より先に見る（別の患者の受付を案内しない）。
        if (await patientCheck.PreSendRefusalAsync(preList.Patient, encounterPatient, encounterId, ct) is { } otherPatient)
        {
            return otherPatient;
        }

        if (await ElsewhereAsync(preList, link.Number, summary.ServiceDate, department, ct) is { } elsewhere)
        {
            BillingLinkLog.ReceiptVisitExistsElsewhere(logger, encounterId.Value, elsewhere.Count);
            return await RollbackAsync(ExistsElsewhere(elsewhere), ct);
        }

        // 6. 送る内容を受付・対応・記録の事実からだけ組み立て、送信と試行1を足す。時計は試行の行を足す文の直前から（3.4）。
        // 受付時刻は受付の accepted_at を Asia/Tokyo で表した時刻の秒を0にした値（billing-link-m3.md 6.2.1）。持ち主は今の設定（zero）。
        var links = new SubmissionLinks(
            VisitTimeOf(summary.AcceptedAt), physicianCode, physicianLink.LinkId, departmentLink.LinkId, summary.DepartmentId, Owners.Zero);
        var content = new SubmissionContent(
            BillingSubmissionId.New(), encounterId, encounterPatient, key, link.Number, summary.ServiceDate, department, summary.AttendingPhysician,
            summary.VisitKind == VisitKind.First ? ReceiptVisitKind.First : ReceiptVisitKind.Return, recordFacts.FinalizedPhysicianRecordCount, links);
        var started = Stopwatch.GetTimestamp();
        TenantId rowTenant;
        (SubmissionAttemptId Id, int Number) attempt;
        try
        {
            rowTenant = await ledger.InsertSubmissionAsync(content, link.LinkId, Actor, recordFacts.ChangeCount, ct);
            attempt = await ledger.InsertAttemptAsync(content.Id, AttemptModes.Send, key, Actor, ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation && !retried)
        {
            // 同じ日・同じ診療科の2つの受付を同時に送った（来院の鍵の一意の索引）、同じ鍵を別の受付で同時に使った、など。想定した経路なので
            // エラーのログに出さず、やり直して手順2・5の結果を返す（visit-flow.md 6.0）。
            await unitOfWork.RollbackAsync(ct);
            return await SubmitCoreAsync(encounterId, body, retried: true, preList, ct);
        }

        // 7. 受付を「会計待ち」に（結果を待たない。visit-flow.md 6.5）。
        if (await progress.BillingSubmittedAsync(locked, content.Id.Value, Actor.Transition, ct) == EncounterTransitionResult.Cancelled)
        {
            return await RollbackAsync(Problem(StatusCodes.Status409Conflict, "encounter-cancelled", "取り消された受付です"), ct);
        }

        // 8. 監査を積んでコミットする。コミットの結果が分からなければ部品を呼ばない（例外のまま 503 commit-outcome-unknown。6.0 の1）。
        RecordAttemptStarted(content.Patient, attempt.Id);
        await unitOfWork.CommitAsync(ct);

        AttemptOutcome outcome;
        if (rowTenant != tenant.Required)
        {
            // 起きないはずの経路（部品に別の医療機関を渡さない。visit-flow.md 7.4）。
            BillingLinkLog.TenantMismatch(logger, content.Id.Value, attempt.Id.Value);
            outcome = AttemptOutcome.Unknown(UnknownCause.AdapterFault);
        }
        else
        {
            outcome = await invoker.SubmitAsync(ToSubmission(content, rowTenant, attempt.Number), started, attempt.Id.Value);
        }

        return await FinishAsync("send", summary, content, attempt.Id, AttemptModes.Send, outcome);
    }

    // ---- 送る前の確かめ（billing-link-m3.md 6.1。ADR-0035 決定7） ----

    /// <summary>送る前の確かめで読んだ相手の一覧（その日）と、送る番号の患者の照会の答え（orca-adapter.md 4.2）。<paramref name="PatientReread"/> は患者を読み直した後か（読み直しは1回だけ）。</summary>
    private sealed record PreSendList(DateOnly ServiceDate, IReadOnlyList<ReceiptVisitListItem> Items, PatientAsked Patient, bool PatientReread);

    /// <summary>トランザクションの外で、その日の相手の一覧と、送る番号の患者を読む。一覧を読めなければ null（503 receipt-visit-list-unavailable。患者は照会しない）。</summary>
    private async Task<PreSendList?> ReadPreSendListAsync(DateOnly serviceDate, ExternalPatientNumber number, CancellationToken ct)
    {
        var outcome = await invoker.ListAsync(new ReceiptVisitListQuery(tenant.Required, serviceDate));
        return outcome is ReceiptVisitListOutcome.Listed listed ? new PreSendList(serviceDate, listed.Items, await patientCheck.AskAsync(number), PatientReread: false) : null;
    }

    /// <summary>
    /// 同じ患者番号・診療日・レセコンの診療科コードの相手の受付のうち、owner = zero の結び付け（ZERO の送信の受理か一致した照会で足した行）に載っていないもの。
    /// owner = receipt_system の結び付け（職員の操作で足した行）に載った受付は数える（6.1。PR #435 の臨床安全の再レビューの必須1）。なければ null。
    /// </summary>
    private async Task<IReadOnlyList<string>?> ElsewhereAsync(PreSendList list, ExternalPatientNumber number, DateOnly serviceDate, ReceiptDepartmentCode department, CancellationToken ct)
    {
        if (list.ServiceDate != serviceDate)
        {
            throw new InvalidOperationException("送る前の確かめの一覧の日付が、送る受付の診療日と違います。");
        }

        var onKey = list.Items.Where(i => i.Patient.Value == number.Value && i.ServiceDate == serviceDate && i.Department.Value == department.Value).ToList();
        if (onKey.Count == 0)
        {
            return null;
        }

        var linked = await ledger.VisitLinksOfDayAsync(serviceDate, ct);
        var elsewhere = onKey
            .Where(i => !(linked.TryGetValue(i.Ref.Value, out var l) && l.Owner == Owners.Zero))
            .Select(i => i.Ref.Value)
            .ToList();
        return elsewhere.Count == 0 ? null : elsewhere;
    }

    /// <summary>409 receipt-visit-exists-elsewhere（本文は件数と相手の受付の識別子だけ。患者の情報は返さない）。</summary>
    private static IResult ExistsElsewhere(IReadOnlyList<string> refs) =>
        Problem(StatusCodes.Status409Conflict, "receipt-visit-exists-elsewhere",
            "レセコンの側に、この来院と同じ患者・日・診療科の受付が既にあります。レセコンの側で受付を確かめ、取り消してから送り直してください",
            extra: new Dictionary<string, object?> { ["count"] = refs.Count, ["externalVisitRefs"] = refs });

    private static IResult ListUnavailable() =>
        Problem(StatusCodes.Status503ServiceUnavailable, "receipt-visit-list-unavailable", "レセコンの受付の一覧を取得できませんでした。しばらくしてからやり直してください");

    private static IResult VisitRegistrationNotUsed() =>
        Problem(StatusCodes.Status409Conflict, "visit-registration-not-used",
            "この受付はレセコンの受付に結び付けて扱います（来院は送りません）。レセコンの受付の画面から結び付けてください");

    // ---- 照会（6.2）と送り直し（6.3） ----

    public Task<IResult> InquireAsync(BillingSubmissionId submissionId, JsonElement body, MedicalDataOperations medical, CorrectionOperations corrections, CancellationToken ct) =>
        DispatchAsync(submissionId, body, AttemptModes.Inquire, medical, corrections, ct);

    public Task<IResult> ResendAsync(BillingSubmissionId submissionId, JsonElement body, MedicalDataOperations medical, CorrectionOperations corrections, CancellationToken ct) =>
        DispatchAsync(submissionId, body, AttemptModes.Send, medical, corrections, ct);

    /// <summary>
    /// 送信の種類で分ける。種類は行単位のセキュリティの内側で読む（別の医療機関の送信は見えず、どの種類でも 404。billing-link-m3.md 12.6）。
    /// 削除・取消の照会・送り直しは <see cref="CorrectionOperations"/>（取消の送信には、受付の取消の権限の印が要る）。
    /// </summary>
    private async Task<IResult> DispatchAsync(BillingSubmissionId submissionId, JsonElement body, string mode, MedicalDataOperations medical, CorrectionOperations corrections, CancellationToken ct) =>
        await ledger.KindOfAsync(submissionId, ct) switch
        {
            SubmissionKinds.MedicalData => await medical.RetryAsync(submissionId, body, mode, null, ct),
            SubmissionKinds.MedicalDataDeletion or SubmissionKinds.VisitCancellation => await corrections.RetryAsync(submissionId, body, mode, ct),
            _ => await RetryAsync(submissionId, body, mode, null, ct),
        };

    /// <summary>409 receipt-visit-cancelled（レセコンの受付は取消済み。取り消したレセコンの受付に送らない。12.6）。</summary>
    internal static IResult ReceiptVisitCancelled() =>
        Problem(StatusCodes.Status409Conflict, "receipt-visit-cancelled",
            "レセコンの受付は取消済みです。この受付からは送れません。記録を片付けてから受付を取り消すか、新しい受付を作ってください");

    private async Task<IResult> RetryAsync(BillingSubmissionId submissionId, JsonElement body, string mode, PreSendList? preList, CancellationToken ct)
    {
        var inquiry = mode == AttemptModes.Inquire;

        // 1. 送信の行を読む（行単位のセキュリティの内側。見えなければ 404）。本文の患者・受付が送信と違えば 409（何も書かない）。
        var submission = await ledger.FindAsync(submissionId, ct);
        if (submission is null)
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        var input = RequestBody.Read(body, "attemptKey", "patientId", "encounterId");
        var key = ReadKey(input, "attemptKey");
        var patient = ReadPatientId(input);
        var encounter = ReadEncounterId(input);
        if (input.ErrorResult() is { } invalid || patient is null || encounter is null)
        {
            return await RollbackAsync(input.ErrorResult()!, ct);
        }

        if (submission.Patient != patient.Value || submission.Encounter != encounter.Value)
        {
            return await RollbackAsync(ContextMismatch(), ct);
        }

        // M2.5 の行（医師の対応の記録がない。架空のデータだけ）は照会・送り直しをしない（billing-link-m3.md 6.2）。部品の口が医師コード・受付時刻を
        // 必須にするため、比べずに受理と読む経路を残さない。何も書かない。
        if (submission.Links is null)
        {
            return await RollbackAsync(Problem(StatusCodes.Status409Conflict, "legacy-submission",
                "この送信は医師・診療科の対応表より前の形なので、照会・送り直しはできません。レセコンで直接確かめてください"), ct);
        }

        // 1a. 結び付けのある受付は、行の owner が zero でも送り直し・照会をしない（billing-link-m3.md 6.1。素早く断るロックなしの読み。
        // 同じ操作の二度押しは手順3で今の状態を返すので、ここでは止めない。この送信自身の受理で足した結び付けは数えない＝受理の後は今のとおり状態で断る）。
        if (preList is null && await ledger.HasOtherVisitLinkAsync(submission.Encounter, submissionId, ct) && await ledger.FindAttemptByKeyAsync(submissionId, key, ct) is null)
        {
            return await RollbackAsync(VisitRegistrationNotUsed(), ct);
        }

        // 2. 受付の行をロックする（結果の書き込みと、同じ送信への照会・送り直しを1件ずつにする）。
        _ = await progress.LockAsync(submission.Encounter, ct) ?? throw new InvalidOperationException("送信の受付が見えなくなりました。");
        var summary = await encounters.GetAsync(submission.Encounter, ct) ?? throw new InvalidOperationException("送信の受付が見えなくなりました。");

        // 2c. 受付の患者が送信の行の患者と違えば 409（何も書かない）。自動の送り直しは本文の患者を送信の行から取るので、受付との照らし合わせはここで効く
        // （billing-automation.md 6.1 の表・BL8-19。職員の操作にも同じ確かめを掛ける＝厳しくなるだけ）。
        if (summary.PatientId != submission.Patient)
        {
            return await RollbackAsync(ContextMismatch(), ct);
        }

        // 2b. 背景の処理の自動の送り直しは、自分を動かした前提をロックの後に確かめ直し、変わっていれば何も書かずに手を引く（billing-automation.md 6.3・7.2）。
        if (await PreconditionChangedAsync(ledger, actors, submissionId, SubmissionKinds.VisitRegistration, submission.Encounter, ct))
        {
            return await RollbackAsync(PreconditionChanged(), ct);
        }

        // 2a. レセコンの受付を取り消した受付には送らない・照会しない（12.6 の最後の形）。
        if ((await snapshots.ReadAsync(submission.Encounter, ct)).ReceiptVisitCancelled)
        {
            return await RollbackAsync(ReceiptVisitCancelled(), ct);
        }

        // 3. 同じ鍵の試行：同じ種類の操作なら今の状態を返す（何もしない）。別の種類の操作（試行1は送り直しではない）なら 409。
        var keyed = await ledger.FindAttemptByKeyAsync(submissionId, key, ct);
        if (keyed is not null)
        {
            var sameOperation = inquiry ? keyed.Mode == AttemptModes.Inquire : keyed.Mode == AttemptModes.Send && keyed.Number > 1;
            return sameOperation
                ? await StateAfterAttemptAsync(summary, keyed.Id, ct)
                : await RollbackAsync(Problem(StatusCodes.Status409Conflict, "attempt-key-reused", "この操作の識別子は既に別の操作で使われています"), ct);
        }

        // 3a. 結び付けの確かめ（ロックの後。6.4 の結び付けも同じ受付の行をロックしてから送信の行を見るので、どちらか一方だけが通る）。
        if (await ledger.HasOtherVisitLinkAsync(submission.Encounter, submissionId, ct))
        {
            return await RollbackAsync(VisitRegistrationNotUsed(), ct);
        }

        // 4. 今の状態で、進めるかを決める。
        var state = await ledger.ReadStateAsync(summary, ct);
        var refusal = inquiry ? InquiryRefusal(state.View) : ResendRefusal(state.View);
        if (refusal is { } problem)
        {
            return await RollbackAsync(Problem(StatusCodes.Status409Conflict, problem.Code, problem.Title, state), ct);
        }

        // 4e. 時間切れの送信の直後は照会しない（相手がまだ処理しているかもしれない。orca-adapter.md 5節、HZ-107）。何も書かず、部品も呼ばない。
        if (inquiry && state.Wait is { } wait)
        {
            return await RollbackAsync(TooEarly(wait, state), ct);
        }

        // 4f. 送り直しは台帳の番号を送るので、その番号が患者のいまの対応でなければ送らない（対応がない場合を含む。4.2、HZ-106）。部品を呼ばず、何も書かない。照会は止めない。
        if (!inquiry && (await ledger.FindCurrentLinkAsync(submission.Patient, ct))?.Number.Value != submission.Number.Value)
        {
            return await RollbackAsync(ReceiptPatientCheck.LinkChanged(), ct);
        }

        // 4a. 送り直しの送る前の確かめ（6.1）。今の設定ではなく、送信の行に写した owner で分ける（ADR-0035 決定7。zero の行は、設定を receipt_system に
        // 変えた後でも確かめを通る）。外への呼び出しはトランザクションの外なので、まだ読んでいなければ取り消して読み、はじめから判定し直す。
        if (!inquiry && submission.Links.Owner == Owners.Zero)
        {
            if (preList is null)
            {
                await unitOfWork.RollbackAsync(ct);
                var listed = await ReadPreSendListAsync(submission.ServiceDate, submission.Number, ct);
                return listed is null ? ListUnavailable() : await RetryAsync(submissionId, body, mode, listed, ct);
            }

            // 送る番号（台帳の行の番号）の患者が、この受付の患者か（orca-adapter.md 4.2）。番号は行の値なので、照会の間に変わらない。
            if (await patientCheck.PreSendRefusalAsync(preList.Patient, submission.Patient, submission.Encounter, ct) is { } otherPatient)
            {
                return otherPatient;
            }

            if (await ElsewhereAsync(preList, submission.Number, submission.ServiceDate, submission.Department, ct) is { } elsewhere)
            {
                BillingLinkLog.ReceiptVisitExistsElsewhere(logger, submission.Encounter.Value, elsewhere.Count);
                return await RollbackAsync(ExistsElsewhere(elsewhere), ct);
            }
        }

        // 照会の KnownRef：同じ送信の前の試行で相違として見つかった相手の受付の識別子（6.6）。
        ExternalVisitRef? knownRef = null;
        if (inquiry && await ledger.LatestDifferentRefAsync(submissionId, ct) is { } previousRef && ExternalVisitRef.TryParse(previousRef, out var parsedRef))
        {
            knownRef = parsedRef;
        }

        // 5. 試行を足し、監査を積んでコミットする（時計は試行の行を足す文の直前から）。
        var started = Stopwatch.GetTimestamp();
        var attempt = await ledger.InsertAttemptAsync(submissionId, mode, key, Actor, ct);
        RecordAttemptStarted(submission.Patient, attempt.Id);
        await unitOfWork.CommitAsync(ct);

        // 6. トランザクションの外で呼ぶ。内容は送信の行の値のまま（新しく組み立てない。visit-flow.md 6.6）。
        var current = tenant.Required;
        var outcome = inquiry
            ? await invoker.FindAsync(new ReceiptVisitQuery(current, submission.Number, submission.ServiceDate, submission.Department, MinuteOf(submission.Links.VisitTime), knownRef), started, submissionId.Value, attempt.Id.Value)
            : await invoker.SubmitAsync(ToSubmission(submission, current, attempt.Number), started, attempt.Id.Value);

        // 6a. 照会で見つかったら、送信の行の医師・診療科・受付時刻と比べる（6.2。違えば相違。比べられない項目は違いとして扱う）。
        if (outcome.Outcome == Outcomes.Found)
        {
            outcome = Compare(submission, outcome);
        }

        // 7. 結果を書く。
        return await FinishAsync(inquiry ? "inquire" : "resend", summary, submission, attempt.Id, mode, outcome);
    }

    /// <summary>自動の送り直しの前提が変わった（職員が先に操作した）。背景の処理は何も書かずに手を引く。HTTP の応答にはならない。</summary>
    internal const string PreconditionChangedCode = "automation-precondition-changed";

    internal static IResult PreconditionChanged() =>
        Problem(StatusCodes.Status409Conflict, PreconditionChangedCode, "自動の送り直しの前提が変わりました");

    /// <summary>
    /// 自動の送り直しのときだけ、受付のロックの後に前提を確かめる：その種類の最大の世代の送信がこの送信で、最後の試行が読んだときの番号で、結果が「他端末使用中」
    /// （billing-automation.md 7.2）。外れていれば true。職員の操作では何もしない（false）。
    /// </summary>
    internal static async Task<bool> PreconditionChangedAsync(
        SubmissionLedger ledger, BillingActorContext actors, BillingSubmissionId submissionId, string kind, EncounterId encounter, CancellationToken ct)
    {
        if (actors.Expectation is not { } expected)
        {
            return false;
        }

        if (expected.Submission != submissionId)
        {
            return true;
        }

        var last = await ledger.LatestOfKindAsync(encounter, kind, ct);
        return last is not { } l || l.Submission != submissionId || l.AttemptNumber != expected.AttemptNumber || l.Outcome != Outcomes.OtherTerminalInUse;
    }

    /// <summary>照会の Found の中身を送信の行と比べる（billing-link-m3.md 6.2・6.2.1）。受付時刻は両方の秒を0にして比べる。</summary>
    internal static AttemptOutcome Compare(SubmissionContent submission, AttemptOutcome found)
    {
        var links = submission.Links ?? throw new InvalidOperationException("M2.5 の形の送信を比べようとしました。");
        var facts = found.Facts ?? throw new InvalidOperationException("照会の Found に中身がありません。");
        var different = new List<string>();
        if (facts.Physician is not { } physician || physician.Value != links.Physician.Value)
        {
            different.Add("physician");
        }

        if (facts.Department.Value != submission.Department.Value)
        {
            different.Add("department");
        }

        if (facts.VisitTime is not { } time || MinuteOf(time) != MinuteOf(links.VisitTime))
        {
            different.Add("visit_time");
        }

        return different.Count == 0
            ? found
            : new AttemptOutcome(Outcomes.FoundDifferent, found.ExternalVisitRef, null, null) { DifferentItems = different };
    }

    /// <summary>時刻の秒を0にする（billing-link-m3.md 6.2.1）。</summary>
    internal static TimeOnly MinuteOf(TimeOnly time) => new(time.Hour, time.Minute, 0);

    /// <summary>409 inquiry-too-early（今の状態と、照会できる時刻・残りの秒。orca-adapter.md 5節）。</summary>
    internal static IResult TooEarly(InquiryWait wait, LedgerState? state) =>
        Problem(StatusCodes.Status409Conflict, "inquiry-too-early", "レセコンがまだ処理しているかもしれません。少し待ってから照会してください", state,
            new Dictionary<string, object?> { ["inquirableAt"] = wait.InquirableAt, ["inquiryWaitSeconds"] = wait.Seconds });

    internal static (string Code, string Title)? InquiryRefusal(BillingLinkStatusView view) => view.Status switch
    {
        BillingLinkStatus.Unknown or BillingLinkStatus.Conflict => null,
        BillingLinkStatus.Partial => PartialNeedsManualFix,
        BillingLinkStatus.Sending => ("submission-in-progress", "送信の結果を待っています。少し待ってから状態を読み直してください"),
        _ => ("inquiry-not-needed", "結果が分かっているので、照会は要りません"),
    };

    /// <summary>一部だけ登録は照会も送り直しもしない（相手に一部が残っている。送り直すとエラー80 で止まる。billing-medical-data.md 6.3）。</summary>
    private static readonly (string Code, string Title) PartialNeedsManualFix =
        ("partial-needs-manual-fix", "レセコンに一部だけ登録されています。送り直さず、レセコンで残りを入れてください");

    internal static (string Code, string Title)? ResendRefusal(BillingLinkStatusView view) => view.Status switch
    {
        BillingLinkStatus.Rejected or BillingLinkStatus.Conflict => null,
        BillingLinkStatus.NotSubmitted when view.PreviousAttemptNotDelivered => null,
        BillingLinkStatus.Unknown => ("inquiry-required", "届いたかどうか分かりません。送り直す前に照会してください"),
        BillingLinkStatus.Sending => ("submission-in-progress", "送信の結果を待っています。少し待ってから状態を読み直してください"),
        BillingLinkStatus.Accepted or BillingLinkStatus.AcceptedWithWarning => ("already-accepted", "レセコンが受け付けています。送り直しは要りません"),
        BillingLinkStatus.Partial => PartialNeedsManualFix,
        _ => throw new InvalidOperationException("送信のある受付の状態が、送信のない未送信になりました。"),
    };

    // ---- 結果の書き込み（6.0 の5・6） ----

    /// <summary>
    /// トランザクション2：受付の行をロックしてから結果を書き、今の状態を返す。取り消しの合図は要求の中断とつながない（画面を閉じても最後まで書く）。
    /// 受理（accepted）か一致した照会（found）なら、同じトランザクションで owner = zero の結び付けを足す（billing-link-m3.md 4.1・6.2）。
    /// ZERO の受付の側にすでに結び付けがあれば足さず unknown（encounter_already_linked）、相手の受付がすでに別の受付に結び付いていれば unknown（ambiguous_match）。
    /// 失敗したら 503 attempt-result-not-recorded（今の状態は返さない）。試行は結果のないまま残り、期限の後に「不明」になって照会に回る。
    /// </summary>
    private async Task<IResult> FinishAsync(string operation, EncounterSummary summary, SubmissionContent submission, SubmissionAttemptId attempt, string mode, AttemptOutcome outcome)
    {
        var none = CancellationToken.None;
        var conflict = false; // 一意制約のやり直しで、ZERO の受付の側の重なりと分かった
        for (var round = 0; ; round++)
        {
            try
            {
                _ = await progress.LockAsync(summary.EncounterId, none) ?? throw new InvalidOperationException("送信の受付が見えなくなりました。");
                var linksTheVisit = outcome.Outcome is Outcomes.Accepted or Outcomes.AcceptedWithWarning or Outcomes.Found;
                if (conflict || (linksTheVisit && await ledger.HasVisitLinkAsync(summary.EncounterId, none)))
                {
                    outcome = EncounterAlreadyLinked(submission, attempt);
                    linksTheVisit = false;
                }

                await ledger.InsertResultAsync(attempt, mode, outcome, none);
                if (linksTheVisit)
                {
                    await ledger.InsertZeroVisitLinkAsync(submission.Id, attempt, outcome.ExternalVisitRef!, Actor, none);
                }

                recorder.Record(new AuditEvent(AuditAction.BillingLinkAttemptFinished, AuditOutcome.Succeeded)
                {
                    Patient = submission.Patient,
                    Target = new AuditTarget(AuditTargetType.SubmissionAttempt, AuditTargetId.From(attempt.Value)),
                });
                var state = await ledger.ReadStateAsync(summary, none);
                await unitOfWork.CommitAsync(none);
                BillingLinkLog.AttemptFinished(logger, operation, submission.Id.Value, attempt.Value, outcome.Outcome, outcome.UnknownCause);
                return Results.Ok(StateJson(state));
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation && round == 0
                && ex.ConstraintName is BillingLinkDbContext.VisitLinkEncounterIndex or BillingLinkDbContext.VisitLinkReceiptVisitIndex)
            {
                // 先の読みをすり抜けて結び付けが重なった（同時の結び付け）。取り消して、結び付けを足さない「不明」で書き直す（500 にしない。6.2）。
                await RollbackQuietlyAsync();
                if (ex.ConstraintName == BillingLinkDbContext.VisitLinkEncounterIndex)
                {
                    conflict = true;
                }
                else
                {
                    outcome = AmbiguousLink(submission, attempt);
                }
            }
            catch (Exception ex) when (ex is DbException or CommitOutcomeUnknownException or TimeoutException or IOException)
            {
                await RollbackQuietlyAsync();
                BillingLinkLog.ResultNotRecorded(logger, operation, submission.Id.Value, attempt.Value, outcome.Outcome, ex.GetType().Name);

                return Problem(StatusCodes.Status503ServiceUnavailable, "attempt-result-not-recorded",
                    "結果を記録できませんでした。しばらくしてから状態を読み直してください");
            }
        }
    }

    /// <summary>ZERO の受付の側にすでに結び付けがある（6.1・6.4 の確かめで起きないはずの組）。分類だけをログに出し、監査に受付・患者を残す。</summary>
    private AttemptOutcome EncounterAlreadyLinked(SubmissionContent submission, SubmissionAttemptId attempt)
    {
        BillingLinkLog.VisitLinkConflict(logger, submission.Id.Value, attempt.Value, "encounter_already_linked");
        recorder.Record(new AuditEvent(AuditAction.BillingLinkVisitLinkConflict, AuditOutcome.Succeeded)
        {
            Patient = submission.Patient,
            Target = new AuditTarget(AuditTargetType.Encounter, AuditTargetId.From(submission.Encounter.Value)),
        });
        return AttemptOutcome.Unknown(UnknownCause.EncounterAlreadyLinked);
    }

    /// <summary>相手の受付がすでに別の ZERO の受付に結び付いている（ZERO の中では鍵ごとに送信は一つなので起きないはずの組）。分類だけをログに出す。</summary>
    private AttemptOutcome AmbiguousLink(SubmissionContent submission, SubmissionAttemptId attempt)
    {
        BillingLinkLog.VisitLinkConflict(logger, submission.Id.Value, attempt.Value, "receipt_visit_already_linked");
        return AttemptOutcome.Unknown(UnknownCause.AmbiguousMatch);
    }

    private async Task RollbackQuietlyAsync()
    {
        try
        {
            await unitOfWork.RollbackAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            // 接続が切れているなど。トランザクションはサーバーの側で終わっている。
        }
    }

    /// <summary>
    /// 同じ鍵の操作の今の状態を返す。その試行がまだ結果を持たず、呼び出しの上限の中なら、結果が書かれるのを待ってから読む
    /// （二度押しの2つ目が、1つ目の結果と同じ状態を返すため）。待つ間は接続もロックも持たない。
    /// </summary>
    private async Task<IResult> StateAfterAttemptAsync(EncounterSummary summary, SubmissionAttemptId? attempt, CancellationToken ct)
    {
        await unitOfWork.RollbackAsync(ct); // 受付のロックを放す（1つ目のトランザクション2が書けるように）
        if (attempt is { } id)
        {
            var limit = options.AdapterTimeout + AdapterInvoker.GraceAfterSignal(options);
            while (true)
            {
                var (hasResult, startedAt, now) = await ledger.AttemptProgressAsync(id, ct);
                await unitOfWork.RollbackAsync(ct);
                if (hasResult || now >= startedAt + limit)
                {
                    break;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
            }
        }

        var state = await ledger.ReadStateAsync(summary, ct);
        await unitOfWork.RollbackAsync(ct);
        return Results.Ok(StateJson(state));
    }

    private void RecordAttemptStarted(PatientId patient, SubmissionAttemptId attempt) =>
        recorder.Record(new AuditEvent(AuditAction.BillingLinkAttemptStarted, AuditOutcome.Succeeded)
        {
            Patient = patient,
            Target = new AuditTarget(AuditTargetType.SubmissionAttempt, AuditTargetId.From(attempt.Value)),
        });

    private static ReceiptVisitSubmission ToSubmission(SubmissionContent content, TenantId tenantId, int attemptNumber)
    {
        var links = content.Links ?? throw new InvalidOperationException("M2.5 の形の送信を部品に渡そうとしました。");
        return new(
            tenantId, content.Id, attemptNumber, content.Encounter, content.Number, content.ServiceDate, links.VisitTime, content.Department,
            content.AttendingPhysician, links.Physician, content.VisitKind, content.FinalizedRecordCount);
    }

    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    /// <summary>受付の時刻を Asia/Tokyo の時刻の秒を0にした値（分の単位）にする（billing-link-m3.md 6.2.1。送る受付時刻も比べる受付時刻も分にそろえる）。</summary>
    internal static TimeOnly VisitTimeOf(DateTimeOffset acceptedAt)
    {
        var local = TimeZoneInfo.ConvertTime(acceptedAt, Tokyo);
        return new TimeOnly(local.Hour, local.Minute, 0);
    }

    // ---- 状態と台帳の読み出し（visit-flow.md 7.3） ----

    public async Task<IResult> GetLedgerAsync(EncounterId encounterId, CancellationToken ct)
    {
        var summary = await encounters.GetAsync(encounterId, ct);
        if (summary is null)
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        var state = await ledger.ReadStateAsync(summary, ct);
        var attempts = await ledger.ReadAttemptsAsync(encounterId, ct);
        var medicalData = (await ledger.ReadStatesAsync([summary], SubmissionKinds.MedicalData, ct)).Single();

        // 会計連携の形と結び付けの中身（billing-link-m3-ui.md 6.2・10節の2）。形の決め方は受付一覧と同じ1つの口（GetStatusesAsync）。
        // 「レセコンで直した」の前に職員が見る内容の印は、「送った後に変わった」と同じ読みから作る（billing-link-m3.md 12.5。#1327）。
        var (view, correctionContents) = await ledger.GetStatusWithCorrectionContentsAsync(summary, ct);
        state = state with { View = view };
        medicalData = medicalData with { View = view.MedicalData ?? medicalData.View };
        var link = await ledger.FindVisitLinkAsync(encounterId, ct);
        var names = link is { LinkedBy: { } linkedBy } ? await staff.GetDisplayNamesAsync([linkedBy], ct) : null;

        // 取消・削除の送信の ID・状態・最後の試行（billing-link-m3.md 12.4・12.6）。画面を開き直した後も、照会・送り直しの送信を API から見つけられるようにする
        // （#478 の臨床安全の必須1。「billing.operate だけを持つ職員は visit_cancellation の送信の状態を見ることはできる」）。
        var snapshot = await snapshots.ReadAsync(encounterId, ct);
        var cancellation = snapshot.Cancellation is { } c
            ? FollowUpJson(c, snapshot.CancellationStatus!, await ledger.ReadAttemptsAsync(encounterId, SubmissionKinds.VisitCancellation, ct), snapshot.Now)
            : null;
        var deletionRow = snapshot.LatestMedicalData is { } latest ? snapshot.DeletionOf(latest.Id) : null;
        var deletion = deletionRow is { } d
            ? FollowUpJson(d, snapshot.DeletionStatus(snapshot.LatestMedicalData!)!, await ledger.ReadAttemptsAsync(encounterId, SubmissionKinds.MedicalDataDeletion, ct), snapshot.Now)
            : null;

        // 送った後に取消した病名の数（diseases.md 15.7 の4。名前・理由は返さない）。
        var cancelledDiseaseCount = snapshot.CancelledDiseaseCount(await diseases.CancellationsAsync(encounterId, ct));

        await unitOfWork.RollbackAsync(ct);
        return Results.Ok(new
        {
            state = StateJson(state),
            // 中途データの状態（billing-medical-data.md 6.3。来院の送信の状態とまとめない）。
            medicalData = StateJson(medicalData with { AwaitingBillingMark = medicalData.AwaitingBillingMark ?? "not_tried" }, cancelledDiseaseCount),
            attempts = attempts.Select(a => AttemptJson(a.Attempt, a.Submission)).ToList(),
            mode = view.Mode == BillingLinkMode.ReceiptVisitLink ? "receipt_visit_link" : "submission",
            visitLink = link is { } v
                ? new
                {
                    externalVisitRef = v.ExternalVisitRef,
                    owner = v.Owner,
                    linkedAt = v.LinkedAt,
                    // 自動の試行の受理が足した結び付けは職員がいない（linkedBy は null、linkedByKind が自動の種類。ADR-0038 決定4）。
                    linkedBy = v.LinkedBy is { } by ? new { staffId = by.Value, displayName = names!.TryGetValue(by, out var n) ? n : null } : null,
                    linkedByKind = v.LinkedByKind,
                }
                : null,
            visitCancellation = cancellation,
            medicalDataDeletion = deletion,
            // 一番外側だけに置く。state・medicalData・受付一覧・書き込みの応答に入れると、画面が state だけを差し替えたときに印だけが表より新しくなる（#1327。HZ-111）。
            correctionContentsVersion = correctionContents?.Value,
        });
    }

    /// <summary>取消・削除の送信（後追いの送信）の ID・状態・対象・最後の試行。送った中身（患者番号・理由）は入れない。</summary>
    private object FollowUpJson(SnapSubmission row, string status, IReadOnlyList<(BillingSubmissionId Submission, LastAttempt Attempt)> attempts, DateTimeOffset dbNow)
    {
        var last = attempts.Where(a => a.Submission.Value == row.Id).Select(a => a.Attempt).LastOrDefault();
        var wait = status == Outcomes.Unknown ? InquiryWait.Of(last, dbNow, options.InquiryHold) : null;
        return new
        {
            submissionId = row.Id,
            targetSubmissionId = row.TargetId,
            status,
            needsInquiry = status == Outcomes.Unknown,
            inquirableAt = wait?.InquirableAt,
            inquiryWaitSeconds = wait?.Seconds,
            lastAttempt = last is null ? null : AttemptJson(last, BillingSubmissionId.From(row.Id)),
        };
    }

    /// <summary>連携の今の状態（visit-flow.md 7.3 の state）。患者番号・送った内容は入れない（相手の識別子と符号だけは画面が出すために返す）。</summary>
    internal static object StateJson(LedgerState state, int? cancelledDiseaseCount = null) => new
    {
        status = BillingStatusRules.StatusCode(state.View.Status),
        previousAttemptNotDelivered = state.View.PreviousAttemptNotDelivered,
        rejectionCategory = BillingStatusRules.RejectionCode(state.View.RejectionCategory),
        needsInquiry = state.View.NeedsInquiry,
        // 時間切れの送信の直後、照会を待たせている間だけ（orca-adapter.md 5節。待ちがなければ両方 null）。画面は時刻を inquirableAt で見せ、押せるかは残りの秒から数える。
        inquirableAt = state.Wait?.InquirableAt,
        inquiryWaitSeconds = state.Wait?.Seconds,
        sameDayVisitSubmittedElsewhere = state.View.SameDayVisitSubmittedElsewhere,
        submissionId = state.SubmissionId?.Value,
        lastAttempt = state.Last is null ? null : AttemptJson(state.Last, null),
        // 相違のときは見つかった別の受付の識別子（職員がレセコンで探すため。結び付けには使わない。billing-link-m3.md 4.2）。
        externalVisitRef = state.View.Status is BillingLinkStatus.Accepted or BillingLinkStatus.AcceptedWithWarning or BillingLinkStatus.Conflict
            ? state.Last?.ExternalVisitRef : null,
        differentItems = state.View.DifferentItems,
        unknownCause = state.View.UnknownCause,
        // 警告つき受理の符号・一部だけ登録の残った部分（billing-medical-data.md 6.3）と、中途データの「会計待ち」の印（6.6。来院の送信では null）。
        warningCode = state.View.WarningCode,
        partialRegistered = state.View.PartialRegistered,
        awaitingBillingMark = state.AwaitingBillingMark,
        // 送った後に変わった印・レセコンの側の受付の取消の示し・中途データの削除の状態（billing-link-m3.md 12.3〜12.6。受付一覧と同じ値）。
        changedAfterSubmission = state.View.ChangedAfterSubmission is { } changed ? new { parts = changed.Parts, lastChangedAt = changed.LastChangedAt } : null,
        receiptVisitCancellation = state.View.ReceiptVisitCancellation,
        visitCancellation = state.View.VisitCancellation,
        deletion = state.View.Deletion,
        // 自動の送り直し・確定と同時の送信の状態（billing-automation.md 9節。受付一覧の行と同じ項目・同じ順）。
        automaticResend = state.View.AutomaticResend is { } resend
            ? new { state = resend.State, used = resend.Used, max = resend.Max, nextAt = resend.NextAt, stopCode = resend.StopCode }
            : null,
        automaticSend = state.View.AutomaticSend is { } send ? new { state = send.State, blockedCode = send.BlockedCode, blockedKind = send.BlockedKind } : null,
        serverNow = state.DbNow,
        // 中途データの削除の後に送り直しが要るか（prescriptions.md 15.8 の4。削除が deleted のときだけ値。来院の送信の状態では null）。受付一覧と同じ値（GetStatusesAsync が決める）。
        resendRequired = state.View.ResendRequired,
        // 中途データの、送った後に取消した病名の版の数（diseases.md 15.7 の4。#470。中途データの状態だけ。来院の送信の状態では null）。
        cancelledDiseaseCount,
    };

    private static object AttemptJson(LastAttempt attempt, BillingSubmissionId? submission) => new
    {
        submissionId = submission?.Value,
        attemptNumber = attempt.Number,
        mode = attempt.Mode,
        startedAt = attempt.StartedAt,
        finishedAt = attempt.FinishedAt,
        outcome = attempt.Outcome,
        errorCode = attempt.ErrorCode,
        unknownCause = attempt.UnknownCause,
    };

    // ---- 患者の対応（6.5） ----

    public async Task<IResult> GetLinkAsync(PatientId patientId, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        if (!await patients.ExistsAsync(patientId, ct))
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        var link = await ledger.FindCurrentLinkAsync(patientId, ct);
        var json = link is null ? null : await LinkJsonAsync(link, ct);
        await unitOfWork.RollbackAsync(ct);
        return json is null ? Results.Text("null", "application/json") : Results.Ok(json);
    }

    public Task<IResult> LinkAsync(PatientId patientId, JsonElement body, CancellationToken ct) => LinkCoreAsync(patientId, body, retried: false, null, ct);

    /// <param name="asked">相手の患者の照会の答え（orca-adapter.md 4.1）。null なら、足す手前でトランザクションを取り消して照会し、もう一度はじめから判定する。</param>
    private async Task<IResult> LinkCoreAsync(PatientId patientId, JsonElement body, bool retried, PatientAsked? asked, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var banner = await patients.GetBannerAsync(patientId, ct);
        if (banner is null)
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        // 形に合わない番号は 400。値は本文に写さない。全角を半角に直すのは画面だけで、サーバーは直さずに拒む。
        var input = RequestBody.Read(body, "externalPatientNumber", "confirmedPatientNumber", "sexNotComparedConfirmed");
        var numberText = input.String("externalPatientNumber", "レセコンの患者番号の形が正しくありません");
        var confirmedText = input.String("confirmedPatientNumber", "患者番号の形が正しくありません");
        var sexConfirmed = input.Bool("sexNotComparedConfirmed", "性別を確かめた印の形が正しくありません");
        if (!ExternalPatientNumber.TryParse(numberText, out var number))
        {
            input.Errors["externalPatientNumber"] = ["レセコンの患者番号は英数字1〜20文字で入れてください"];
        }

        if (!PatientNumber.TryParse(confirmedText, out var confirmed))
        {
            input.Errors["confirmedPatientNumber"] = ["患者番号の形が正しくありません"];
        }

        if (input.ErrorResult() is { } invalid)
        {
            return await RollbackAsync(invalid, ct);
        }

        // 画面が表示していた患者番号が、パスの患者と違う（別の患者の画面のまま送った。HZ-106）。
        if (confirmed != banner.PatientNumber)
        {
            return await RollbackAsync(Problem(StatusCodes.Status409Conflict, "patient-number-mismatch", "開いている患者と対応づけの患者が違います。患者を開き直してください"), ct);
        }

        // 使われていないことを確かめてから足すまでを、ほかの対応づけと重ねない（書き方の違う同じ番号は、DB の一意の制約では止まらない。4.3）。
        if (asked is not null)
        {
            await ledger.LockPatientLinksAsync(ct);
        }

        if (await ledger.FindCurrentLinkAsync(patientId, ct) is not null)
        {
            return await RollbackAsync(LinkExists(), ct);
        }

        if (await ledger.NumberInUseAsync(number, ct))
        {
            return await RollbackAsync(NumberInUse(), ct);
        }

        // 相手の患者の照会（トランザクションの外。接続もロックも持たない）。その間に別の職員が足したもの・患者の訂正を見落とさないよう、はじめから判定し直す。
        if (asked is null)
        {
            await unitOfWork.RollbackAsync(ct);
            return await LinkCoreAsync(patientId, body, retried, await patientCheck.AskAsync(number), ct);
        }

        var (refusal, comparison) = await patientCheck.JudgeAsync(asked, patientId, encounter: null, ct);
        if (refusal is not null)
        {
            return refusal;
        }

        // 性別だけが比べられない（ZERO が「その他」「不明」、相手が返さない）ときは、職員が確かめた印のある要求だけを通す。男女の違いは印があっても上で止まる。
        var sexOnly = comparison is { OnlySexNotComparable: true };
        if (sexOnly && !sexConfirmed)
        {
            return await RollbackAsync(Problem(StatusCodes.Status409Conflict, "receipt-patient-sex-not-comparable",
                "性別だけが比べられません。レセコンの画面で、この患者であることを確かめてください"), ct);
        }

        // 足すのは相手が返した番号（照会の番号を写さない。123 と 0000123 が同じ文字になる。4.3）。ゆるい形が同じなので、上の「使われている番号」の確かめはこの番号にも効く。
        Guid linkId;
        try
        {
            linkId = await ledger.InsertLinkAsync(patientId, asked.Call.Patient?.Number ?? number, Staff, comparison is { AllMatch: true } ? "matched" : "not_verified", ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation && !retried)
        {
            // 同じ患者・同じ番号の対応づけが同時に来た。やり直して 409 にする（エラーのログに出さない。visit-flow.md 6.0）。
            await unitOfWork.RollbackAsync(ct);
            return await LinkCoreAsync(patientId, body, retried: true, asked, ct);
        }

        recorder.Record(new AuditEvent(AuditAction.BillingLinkPatientLinked, AuditOutcome.Succeeded)
        {
            Patient = patientId,
            Target = new AuditTarget(AuditTargetType.PatientLink, AuditTargetId.From(linkId)),
        });
        if (sexOnly)
        {
            recorder.Record(new AuditEvent(AuditAction.BillingLinkPatientLinkSexConfirmed, AuditOutcome.Succeeded)
            {
                Patient = patientId,
                Target = new AuditTarget(AuditTargetType.PatientLink, AuditTargetId.From(linkId)),
            });
        }

        var link = await ledger.FindCurrentLinkAsync(patientId, ct) ?? throw new InvalidOperationException("足した対応が見えません。");
        var json = await LinkJsonAsync(link, ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Json(json, statusCode: StatusCodes.Status201Created);
    }

    private static IResult LinkExists() =>
        Problem(StatusCodes.Status409Conflict, "patient-link-exists", "この患者には既にレセコンの患者番号が対応づけられています。誤りなら管理者に知らせてください");

    private static IResult NumberInUse() =>
        Problem(StatusCodes.Status409Conflict, "external-number-in-use", "このレセコンの患者番号は既に別の患者に対応づけられています。番号を確かめてください");

    /// <summary>対応の応答。対応づけた職員は、画面Bの「対応づけ：氏名 日時」のため表示名も返す（visit-flow.md 14.8。受付の担当医と同じ形。#289）。</summary>
    private async Task<object> LinkJsonAsync(CurrentLink link, CancellationToken ct)
    {
        var names = await staff.GetDisplayNamesAsync([link.LinkedBy], ct);
        return new
        {
            externalPatientNumber = link.Number.Value,
            linkedAt = link.LinkedAt,
            linkedBy = new { staffId = link.LinkedBy.Value, displayName = names.TryGetValue(link.LinkedBy, out var name) ? name : null },
            verification = link.Verification,
        };
    }

    // ---- 共通 ----

    private async Task<IResult> RollbackAsync(IResult result, CancellationToken ct)
    {
        await unitOfWork.RollbackAsync(ct);
        return result;
    }

    internal static IResult Problem(int status, string type, string title, LedgerState? state = null, Dictionary<string, object?>? extra = null)
    {
        var body = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "urn:zero:problem:" + type,
            ["title"] = title,
            ["status"] = status,
        };
        if (state is not null)
        {
            body["state"] = StateJson(state);
        }

        foreach (var (key, value) in extra ?? [])
        {
            body[key] = value;
        }

        return Results.Json(body, contentType: "application/problem+json", statusCode: status);
    }

    /// <summary>本文の患者・受付が、送信・受付の患者・受付と食い違う（古い画面・別のタブ）。本文に実際の患者・受付を入れない。</summary>
    internal static IResult ContextMismatch() =>
        Problem(StatusCodes.Status409Conflict, "record-context-mismatch", "開いている患者・受付と送信の患者・受付が違います。受付一覧から開き直してください");

    internal static Guid ReadKey(RequestBody input, string name)
    {
        if (Guid.TryParse(input.String(name, "操作の識別子が正しくありません"), out var key) && key != Guid.Empty)
        {
            return key;
        }

        input.Errors[name] = ["操作の識別子が正しくありません"];
        return Guid.Empty;
    }

    internal static PatientId? ReadPatientId(RequestBody input)
    {
        if (PatientId.TryParse(input.String("patientId", "患者の指定が正しくありません"), out var patient))
        {
            return patient;
        }

        input.Errors["patientId"] = ["患者の指定が正しくありません"];
        return null;
    }

    internal static EncounterId? ReadEncounterId(RequestBody input)
    {
        if (EncounterId.TryParse(input.String("encounterId", "受付の指定が正しくありません"), out var encounter))
        {
            return encounter;
        }

        input.Errors["encounterId"] = ["受付の指定が正しくありません"];
        return null;
    }
}
