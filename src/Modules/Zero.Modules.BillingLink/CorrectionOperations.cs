using System.Data.Common;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Orders;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Modules.BillingLink;

/// <summary>
/// 送った後の訂正（docs/specs/billing-link-m3.md 12.4〜12.6。#431）：中途データの削除、削除・受付の取消の照会と送り直し、「レセコンで直した」の記録、
/// zero のレセコンの受付の取消。確かめの順は来院・中途データの送信と同じ（送信の行と本文の患者・受付を照らす → 受付のロック → 二重送信 → 状態）。
/// 外への呼び出しはトランザクションの外（ADR-0023 決定6）。結果は受付の行をロックしたトランザクション2で書き、取消の結果が cancelled なら同じトランザクションで
/// Reception の公開メソッドで ZERO の受付を取り消す。ZERO の受付を取り消しうる入口（取消の口・取消の照会・取消の送り直し）は、どれもトランザクション1の前に
/// 取消の権限の印（<see cref="EncounterCancellationGrant"/>）を取る。応答・ログ・監査に、取消の理由・メモ・相手の識別子・患者番号を入れない。
/// </summary>
internal sealed class CorrectionOperations(
    SubmissionLedger ledger, MedicalDataLedger medical, EncounterLedgerReader snapshots, AdapterInvoker invoker, IEncounterProgress progress,
    IEncounterDirectory encounters, IEncounterCancellation cancellation, IEncounterRecordFacts recordFacts, IEncounterPrescriptionFacts prescriptionFacts,
    IEncounterDiseasesForBilling diseases, IUnitOfWork unitOfWork, IAuditRecorder recorder, ICurrentUser user, ITenantContext tenant, BillingLinkOptions options, ILogger<CorrectionOperations> logger,
    IEncounterLabOrdersForBilling labOrders, INutritionRecordFacts nutritionFacts)
{
    private StaffId Staff => user.StaffId ?? throw new InvalidOperationException("職員でない利用者が会計連携の操作を呼びました。");

    /// <summary>受付の当日の検査の指示と栄養指導の記録の版の集まり（billing-medical-data.md 12.7・12.8。印・削除の前提・「直した」の写しが同じ読みを使う）。</summary>
    private async Task<(EncounterLabOrderFacts Labs, EncounterNutritionRecordFacts Nutrition)> LabAndNutritionFactsAsync(EncounterId encounter, CancellationToken ct) =>
        ((await labOrders.GetFactsManyAsync([encounter], ct)).GetValueOrDefault(encounter) ?? EncounterLabOrderFacts.None,
         (await nutritionFacts.GetEncounterFactsManyAsync([encounter], ct)).GetValueOrDefault(encounter) ?? EncounterNutritionRecordFacts.None);

    private const int NoteMaxLength = 200;

    // ======================= 中途データの削除（12.4） =======================

    public async Task<IResult> DeleteAsync(BillingSubmissionId submissionId, JsonElement body, CancellationToken ct)
    {
        // 送信の行を種類を問わず読む（行単位のセキュリティの内側。見えなければ 404）。
        var kind = await ledger.KindOfAsync(submissionId, ct);
        if (kind is null)
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        var input = RequestBody.Read(body, "patientId", "encounterId", "idempotencyKey");
        var patient = BillingOperations.ReadPatientId(input);
        var encounter = BillingOperations.ReadEncounterId(input);
        var key = BillingOperations.ReadKey(input, "idempotencyKey");
        if (input.ErrorResult() is { } invalid || patient is null || encounter is null)
        {
            return await RollbackAsync(input.ErrorResult()!, ct);
        }

        if (kind != SubmissionKinds.MedicalData)
        {
            return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "not-medical-data", "消せるのは中途データの送信だけです"), ct);
        }

        var md = await medical.FindAsync(submissionId, ct) ?? throw new InvalidOperationException("中途データの送信の行が見えなくなりました。");
        if (md.Patient != patient.Value || md.Encounter != encounter.Value)
        {
            return await RollbackAsync(BillingOperations.ContextMismatch(), ct);
        }

        // トランザクション1：受付のロック → 二重送信 → 状態。
        var locked = await progress.LockAsync(md.Encounter, ct) ?? throw new InvalidOperationException("送信の受付が見えなくなりました。");
        if (locked.Status == EncounterStatus.Cancelled)
        {
            return await RollbackAsync(EncounterCancelled(), ct);
        }

        var snapshot = await snapshots.ReadAsync(md.Encounter, ct);
        if (snapshot.DeletionOf(md.Id.Value) is { } existing)
        {
            return existing.IdempotencyKey == key
                ? await StateAfterAttemptAsync(md.Encounter, BillingSubmissionId.From(existing.Id), key, ct)
                : await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "already-deleting", "この中途データの削除は既に送っています"), ct);
        }

        if (await KeyUsedAsync(key, ct))
        {
            return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "idempotency-key-reused", "この要求は既に別の送信で使われています"), ct);
        }

        if (snapshot.LatestMedicalData?.Id != md.Id.Value)
        {
            return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "not-latest-generation",
                "この中途データの送信は最新の世代ではありません。画面を開き直してください"), ct);
        }

        switch (snapshot.StateOf(snapshot.LatestMedicalData))
        {
            case Outcomes.Accepted or Outcomes.AcceptedWithWarning or Outcomes.Found or Outcomes.Partial:
                break;
            case Outcomes.Unknown:
                return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "inquiry-required",
                    "中途データが届いたかどうか分かりません。削除の前に照会してください"), ct);
            case "sending":
                return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "submission-in-progress",
                    "送信の結果を待っています。少し待ってから状態を読み直してください"), ct);
            default:
                return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "nothing-to-delete",
                    "レセコンにこの中途データはありません。削除は要りません"), ct);
        }

        // 削除の後に送り直す中身（処方・病名）が ZERO に1つもなければ、削除を送らない（tenant-export.md 14.2。#433。病名は BL-4b、#467 の PM の申し送り）。
        // Orders を書き出しの範囲に入れていない間の取り込み先では、処方・病名が見えないため送った後に変わった印が「変わった」に出るが、削除すると送り直しは
        // medical-data-empty で止まり、レセコンの中途データだけが消える。処方を全部やめ、病名もない受付も同じ扱いにし、レセコンで直接直して「レセコンで直した」を記録してもらう。
        // 符号は既存のまま no-prescriptions-to-resend（画面・試験が読む）。
        // ただし、処方をすべて取消した受付（送った処方の明細の版がすべて Orders の答える取消した処方の版で、送った病名の明細がない世代）は、
        // 「送り直すものなし」の削除として受ける（prescriptions.md 15.8 の3。#488）。
        // 検査・栄養指導まで前提を広げる（billing-medical-data.md 12.8）：当日の検査の指示の今の版も、生きている確定した栄養指導の記録もないときだけ止める。
        // 広げないと、検査か栄養指導だけの中途データの中身が変わった受付で、印が出るのに削除が 409 になり、正しい明細を送り直せない（#543 のコードレビュー M2）。
        var currentPrescriptions = await prescriptionFacts.GetAsync(md.Encounter, ct);
        var currentDiseaseCount = (await diseases.ListAsync(md.Encounter, ct)).Count;
        var (currentLabs, currentNutrition) = await LabAndNutritionFactsAsync(md.Encounter, ct);
        if (currentPrescriptions.CurrentVersions.Count == 0 && currentDiseaseCount == 0 && currentLabs.CurrentSameDayVersions.Count == 0
            && currentNutrition.CurrentVersions.Count == 0
            && !EncounterLedger.NothingToResend(snapshot.LatestMedicalData!, currentPrescriptions, currentDiseaseCount,
                await diseases.CancellationsAsync(md.Encounter, ct), currentLabs, currentNutrition))
        {
            return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "no-prescriptions-to-resend",
                "ZERO に送り直す処方・病名・検査・栄養指導がないため、削除を送れません。レセコンで直接直し、「レセコンで直した」を記録してください"), ct);
        }

        var dataRef = await AcceptedDataRefAsync(md.Id, ct) ?? throw new InvalidOperationException("受理した中途データの相手の識別子がありません。");
        var deletionId = BillingSubmissionId.New();
        var started = Stopwatch.GetTimestamp();
        await InsertDeletionAsync(deletionId, md.Id, key, ct);
        var attempt = await ledger.InsertAttemptAsync(deletionId, AttemptModes.Send, key, BillingActor.OfStaff(Staff), ct);
        recorder.Record(new AuditEvent(AuditAction.BillingLinkMedicalDataDeletionRequested, AuditOutcome.Succeeded)
        {
            Patient = md.Patient,
            Target = new AuditTarget(AuditTargetType.BillingSubmission, AuditTargetId.From(deletionId.Value)),
        });
        RecordAttemptStarted(md.Patient, attempt.Id);
        await unitOfWork.CommitAsync(ct);

        var outcome = await invoker.DeleteMedicalDataAsync(
            new ReceiptMedicalDataDeletion(tenant.Required, deletionId, attempt.Number, md.Number, md.ServiceDate, md.Department, dataRef), started, attempt.Id.Value);
        return await FinishAsync("delete", md.Encounter, md.Patient, deletionId, attempt.Id, AttemptModes.Send, outcome, null);
    }

    // ======================= 削除・受付の取消の照会と送り直し（12.4・12.6） =======================

    public async Task<IResult> RetryAsync(BillingSubmissionId submissionId, JsonElement body, string mode, CancellationToken ct)
    {
        var inquiry = mode == AttemptModes.Inquire;
        var row = await ReadFollowUpAsync(submissionId, ct);
        if (row is null)
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        var input = RequestBody.Read(body, "attemptKey", "patientId", "encounterId");
        var key = BillingOperations.ReadKey(input, "attemptKey");
        var patient = BillingOperations.ReadPatientId(input);
        var encounter = BillingOperations.ReadEncounterId(input);
        if (input.ErrorResult() is { } invalid || patient is null || encounter is null)
        {
            return await RollbackAsync(input.ErrorResult()!, ct);
        }

        // 本文の患者・受付を送信の行と照らす（部品を呼ぶ・印を取る・取消にするより前。何も書かない）。
        if (row.Patient != patient.Value || row.Encounter != encounter.Value)
        {
            return await RollbackAsync(BillingOperations.ContextMismatch(), ct);
        }

        // 取消の送信は、照会・送り直しで ZERO の受付を取り消しうる入口なので、トランザクション1の前に取消の権限の印を取る（12.6）。
        EncounterCancellationGrant? grant = null;
        var isCancellation = row.Kind == SubmissionKinds.VisitCancellation;
        if (isCancellation)
        {
            await unitOfWork.RollbackAsync(ct);
            grant = await cancellation.AuthorizeAsync(Staff, ct);
            if (grant is null)
            {
                return Forbidden();
            }
        }

        var locked = await progress.LockAsync(row.Encounter, ct) ?? throw new InvalidOperationException("送信の受付が見えなくなりました。");
        var keyed = await ledger.FindAttemptByKeyAsync(submissionId, key, ct);
        if (keyed is not null)
        {
            var sameOperation = inquiry ? keyed.Mode == AttemptModes.Inquire : keyed.Mode == AttemptModes.Send && keyed.Number > 1;
            return sameOperation
                ? await StateAfterAttemptAsync(row.Encounter, submissionId, key, ct)
                : await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "attempt-key-reused", "この操作の識別子は既に別の操作で使われています"), ct);
        }

        if (locked.Status == EncounterStatus.Cancelled)
        {
            return await RollbackAsync(EncounterCancelled(), ct);
        }

        var snapshot = await snapshots.ReadAsync(row.Encounter, ct);
        var current = snapshot.Submissions.Single(s => s.Id == submissionId.Value);
        var state = snapshot.StateOf(current);
        if (RetryRefusal(state, inquiry) is { } refusal)
        {
            return await RollbackAsync(refusal, ct);
        }

        // 削除・取消も、応答のなかった直後は照会しない（orca-adapter.md 5節。来院・中途データと同じ決まり）。何も書かず、部品も呼ばない。
        if (inquiry && state == Outcomes.Unknown)
        {
            var last = (await ledger.ReadAttemptsAsync(row.Encounter, row.Kind, ct)).Where(a => a.Submission == submissionId).Select(a => a.Attempt).LastOrDefault();
            if (InquiryWait.Of(last, snapshot.Now, options.InquiryHold) is { } wait)
            {
                return await RollbackAsync(BillingOperations.TooEarly(wait, null), ct);
            }
        }

        if (!isCancellation && snapshot.LatestMedicalData?.Id != row.TargetId)
        {
            return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "not-latest-generation",
                "この削除の中途データは最新の世代ではありません。画面を開き直してください"), ct);
        }

        // 取消の送り直しは、外へ送る前に ZERO の側で取り消せることを確かめる（12.6 の手順3・4。レセコンだけ取り消して ZERO が残る形を減らす）。
        if (isCancellation && !inquiry && await CancellationBlockerAsync(snapshot, grant!, row, ct) is { } blocker)
        {
            return await RollbackAsync(blocker, ct);
        }

        var started = Stopwatch.GetTimestamp();
        var attempt = await ledger.InsertAttemptAsync(submissionId, mode, key, BillingActor.OfStaff(Staff), ct);
        RecordAttemptStarted(row.Patient, attempt.Id);
        var dataRef = isCancellation ? null : await AcceptedDataRefAsync(BillingSubmissionId.From(row.TargetId!.Value), ct);
        var visitTime = isCancellation ? await VisitTimeAsync(row.Encounter, ct) : null;
        await unitOfWork.CommitAsync(ct);

        AttemptOutcome outcome;
        var current0 = tenant.Required;
        if (isCancellation)
        {
            var visitRef = row.VisitRef;
            if (inquiry)
            {
                var found = await invoker.FindAsync(
                    new ReceiptVisitQuery(current0, row.Number, row.ServiceDate, row.Department, BillingOperations.MinuteOf(visitTime ?? TimeOnly.MinValue), visitRef),
                    started, submissionId.Value, attempt.Id.Value);
                outcome = found.Outcome switch
                {
                    Outcomes.NotFound => new AttemptOutcome(Outcomes.Cancelled, null, null, null),
                    Outcomes.Found => new AttemptOutcome(Outcomes.StillPresent, null, null, null), // 別の受付を見つけた場合も、取り消せたと言い切れないので安全側
                    _ => found,
                };
            }
            else
            {
                outcome = await invoker.CancelVisitAsync(
                    new ReceiptVisitCancellation(current0, submissionId, attempt.Number, row.Number, row.ServiceDate, row.Department, visitRef), started, attempt.Id.Value);
            }
        }
        else
        {
            var reference = dataRef ?? throw new InvalidOperationException("受理した中途データの相手の識別子がありません。");
            if (inquiry)
            {
                var found = await invoker.FindMedicalDataAsync(new ReceiptMedicalDataQuery(current0, row.Number, row.ServiceDate, row.Department), started, submissionId.Value, attempt.Id.Value);
                outcome = found.Outcome == Outcomes.Found
                    ? new AttemptOutcome((found.MedicalDataEntries ?? []).Any(e => e.Reference.Value == reference.Value) ? Outcomes.StillPresent : Outcomes.Deleted, null, null, null)
                    : found;
            }
            else
            {
                outcome = await invoker.DeleteMedicalDataAsync(
                    new ReceiptMedicalDataDeletion(current0, submissionId, attempt.Number, row.Number, row.ServiceDate, row.Department, reference), started, attempt.Id.Value);
            }
        }

        return await FinishAsync(inquiry ? "inquire" : "resend", row.Encounter, row.Patient, submissionId, attempt.Id, mode, outcome,
            isCancellation ? (grant, row.Reason ?? throw new InvalidOperationException("取消の送信に理由がありません。")) : null);
    }

    private static IResult? RetryRefusal(string state, bool inquiry) => state switch
    {
        "sending" or "none" => BillingOperations.Problem(StatusCodes.Status409Conflict, "submission-in-progress", "送信の結果を待っています。少し待ってから状態を読み直してください"),
        Outcomes.Deleted or Outcomes.Cancelled => BillingOperations.Problem(StatusCodes.Status409Conflict, "already-completed", "相手で済んでいます。照会・送り直しは要りません"),
        Outcomes.Unknown when !inquiry => BillingOperations.Problem(StatusCodes.Status409Conflict, "inquiry-required", "届いたかどうか分かりません。送り直す前に照会してください"),
        _ => null,
    };

    // ======================= zero のレセコンの受付の取消（12.6） =======================

    public async Task<IResult> CancelReceiptVisitAsync(EncounterId encounterId, JsonElement body, CancellationToken ct)
    {
        // 取消の権限の印（appointment.manage）を、何も書かない段で取る。持たなければ拒否の記録だけを残して 403。
        var grant = await cancellation.AuthorizeAsync(Staff, ct);
        if (grant is null)
        {
            return Forbidden();
        }

        if (await encounters.GetAsync(encounterId, ct) is null)
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        var input = RequestBody.Read(body, "patientId", "reason", "idempotencyKey");
        var patient = BillingOperations.ReadPatientId(input);
        var key = BillingOperations.ReadKey(input, "idempotencyKey");
        if (!EncounterCancellationReasons.TryNormalize(input.String("reason", "理由は文字で入れてください"), out var reason))
        {
            input.Errors["reason"] = [$"理由を{EncounterCancellationReasons.MaxLength}文字以内で入れてください"];
        }

        if (input.ErrorResult() is { } invalid || patient is null || reason is null)
        {
            return await RollbackAsync(input.ErrorResult()!, ct);
        }

        // トランザクションの前（ロックなし）：結び付けが zero でなければ使わない（receipt_system は Reception の取消を使う）。
        if ((await ledger.FindVisitLinkOfEncounterAsync(encounterId, ct))?.Owner != Owners.Zero)
        {
            return await RollbackAsync(CancellationNotUsed(), ct);
        }

        // トランザクション1
        var locked = await progress.LockAsync(encounterId, ct) ?? throw new InvalidOperationException("受付が見えなくなりました。");
        if (locked.Status == EncounterStatus.Cancelled)
        {
            return await RollbackAsync(EncounterCancelled(), ct);
        }

        if (locked.PatientId != patient.Value)
        {
            return await RollbackAsync(BillingOperations.ContextMismatch(), ct);
        }

        // 会計済みは、記録をすべて取消していても、レセコンの受付も ZERO の受付も取り消さない（中途データ・送信中の確かめより先。billing-link-m3.md 14.3）。
        if (locked.Status == EncounterStatus.Settled)
        {
            return await RollbackAsync(EncounterSettled(false), ct);
        }

        var snapshot = await snapshots.ReadAsync(encounterId, ct);
        if (snapshot.Cancellation is { } existing)
        {
            return existing.IdempotencyKey == key
                ? await StateAfterAttemptAsync(encounterId, BillingSubmissionId.From(existing.Id), key, ct)
                : await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "already-cancelling", "この受付のレセコンの受付の取消は既に送っています"), ct);
        }

        if (await KeyUsedAsync(key, ct))
        {
            return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "idempotency-key-reused", "この要求は既に別の送信で使われています"), ct);
        }

        var link = await ledger.FindVisitLinkOfEncounterAsync(encounterId, ct);
        if (link?.Owner != Owners.Zero)
        {
            return await RollbackAsync(CancellationNotUsed(), ct);
        }

        var row = new FollowUpRow(Guid.Empty, SubmissionKinds.VisitCancellation, encounterId, locked.PatientId, null, link.Number, link.ServiceDate,
            ReceiptDepartmentCode.TryParse(link.ReceiptDepartmentCode, out var dc) ? dc : throw new InvalidOperationException("結び付けの診療科の形が誤っています。"),
            ExternalVisitRef.TryParse(link.ExternalVisitRef, out var vr) ? vr : throw new InvalidOperationException("結び付けの識別子の形が誤っています。"), reason);
        if (await CancellationBlockerAsync(snapshot, grant, row, ct) is { } blocker)
        {
            return await RollbackAsync(blocker, ct);
        }

        var id = BillingSubmissionId.New();
        var started = Stopwatch.GetTimestamp();
        await InsertCancellationAsync(id, encounterId, link.Id, key, reason, ct);
        var attempt = await ledger.InsertAttemptAsync(id, AttemptModes.Send, key, BillingActor.OfStaff(Staff), ct);
        recorder.Record(new AuditEvent(AuditAction.BillingLinkVisitCancellationRequested, AuditOutcome.Succeeded)
        {
            Patient = locked.PatientId,
            Target = new AuditTarget(AuditTargetType.BillingSubmission, AuditTargetId.From(id.Value)),
        });
        RecordAttemptStarted(locked.PatientId, attempt.Id);
        await unitOfWork.CommitAsync(ct);

        var outcome = await invoker.CancelVisitAsync(
            new ReceiptVisitCancellation(tenant.Required, id, attempt.Number, row.Number, row.ServiceDate, row.Department, row.VisitRef), started, attempt.Id.Value);
        return await FinishAsync("cancel", encounterId, locked.PatientId, id, attempt.Id, AttemptModes.Send, outcome, (grant, reason));
    }

    /// <summary>取消の送信の前の確かめ（12.6 の手順3・4）：中途データ・送信中・記録の有無。取り消せれば null。</summary>
    private async Task<IResult?> CancellationBlockerAsync(EncounterLedger snapshot, EncounterCancellationGrant grant, FollowUpRow row, CancellationToken ct)
    {
        if (snapshot.Visit is { } v && snapshot.StateOf(v) is Outcomes.Unknown or "sending")
        {
            return ReceptionProblem(EncounterReceiptCancellationAnswer.Unsettled);
        }

        if (snapshot.MedicalDataLive)
        {
            return ReceptionProblem(EncounterReceiptCancellationAnswer.MedicalDataLive);
        }

        return await cancellation.CanCancelLockedAsync(grant, row.Encounter, row.Patient, ct) switch
        {
            null => null,
            EncounterCancellationRefusal.HasRecords => EncounterHasRecords(false),
            EncounterCancellationRefusal.Settled => EncounterSettled(false),
            EncounterCancellationRefusal.AlreadyCancelled => EncounterCancelled(),
            EncounterCancellationRefusal.PatientMismatch => BillingOperations.ContextMismatch(),
            _ => NotFoundResults.NotFound(),
        };
    }

    private static IResult ReceptionProblem(EncounterReceiptCancellationAnswer answer) =>
        answer switch
        {
            EncounterReceiptCancellationAnswer.Unsettled => BillingOperations.Problem(StatusCodes.Status409Conflict, "billing-state-unsettled",
                "会計連携の送信の結果を待っているか、結果が分かりません。先に照会してください"),
            _ => BillingOperations.Problem(StatusCodes.Status409Conflict, "medical-data-deletion-required", "レセコンに中途データがあります。先に中途データを削除してください"),
        };

    // ======================= 「レセコンで直した」の記録（12.5） =======================

    /// <summary>職員が見た内容の印を受ける本文の項目の名前（12.5。#1327）。</summary>
    private const string ExpectedCorrectionContentsField = "expectedCorrectionContentsVersion";

    /// <summary>
    /// 確かめの順（12.5。#1327）：受付が見えない 404 → 本文の誤り 400 → 患者が違う → 同じ鍵なら今の状態（印は比べない） → 基準の送信でない → 削除済みで送り直しが要る →
    /// 職員が見た内容と違う（contents-changed） → 直すものがない。contents-changed を「直すものがない」の前に置くのは、見た後に内容が送ったときのものへ戻ると
    /// 「変わった」も消え、職員がレセコンに足した分が残ったことに気づけないため（HZ-111）。
    /// </summary>
    public async Task<IResult> ResolveAsync(EncounterId encounterId, JsonElement body, CancellationToken ct)
    {
        if (await encounters.GetAsync(encounterId, ct) is null)
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        var input = RequestBody.Read(body, "patientId", "kind", "submissionId", "note", "idempotencyKey", ExpectedCorrectionContentsField);
        var patient = BillingOperations.ReadPatientId(input);
        var key = BillingOperations.ReadKey(input, "idempotencyKey");
        var kind = input.String("kind", "種類の指定が正しくありません");
        if (kind is not (ManualResolutionKinds.FixedAtReceipt or ManualResolutionKinds.ReceiptVisitCancelledAtReceipt))
        {
            input.Errors["kind"] = ["種類の指定が正しくありません"];
        }

        BillingSubmissionId? submission = null;
        if (input.Has("submissionId"))
        {
            if (BillingSubmissionId.TryParse(input.String("submissionId", "送信の指定が正しくありません"), out var parsed) && kind == ManualResolutionKinds.FixedAtReceipt)
            {
                submission = parsed;
            }
            else
            {
                input.Errors["submissionId"] = ["送信の指定が正しくありません"];
            }
        }
        else if (kind == ManualResolutionKinds.FixedAtReceipt)
        {
            input.Errors["submissionId"] = ["送信を指定してください"];
        }

        // 見た内容の印：「レセコンで直した」では必須（省けると、照らしの効かない道が残る）。受付の取消の記録には要らず、付いていれば種類の取り違えとして断る。
        const string SeenMessage = "見た内容の印が正しくありません。状態を読み直してください";
        CorrectionContentsVersion? seen = CorrectionContentsVersion.TryParse(input.String(ExpectedCorrectionContentsField, SeenMessage), out var parsedSeen) ? parsedSeen : null;
        if (kind == ManualResolutionKinds.FixedAtReceipt ? seen is null : input.Has(ExpectedCorrectionContentsField))
        {
            input.Errors[ExpectedCorrectionContentsField] = [SeenMessage];
        }

        var note = input.Has("note") ? input.String("note", "メモは文字で入れてください") : null;
        if (string.IsNullOrEmpty(note))
        {
            note = null;
        }
        else if (note.Length > NoteMaxLength || note.Any(char.IsControl))
        {
            input.Errors["note"] = [$"メモは制御文字を含めず、{NoteMaxLength}文字以内で入れてください"];
        }

        if (input.ErrorResult() is { } invalid || patient is null)
        {
            return await RollbackAsync(input.ErrorResult()!, ct);
        }

        var locked = await progress.LockAsync(encounterId, ct) ?? throw new InvalidOperationException("受付が見えなくなりました。");
        if (locked.PatientId != patient.Value)
        {
            return await RollbackAsync(BillingOperations.ContextMismatch(), ct);
        }

        var snapshot = await snapshots.ReadAsync(encounterId, ct);
        if (snapshot.Resolutions.FirstOrDefault(r => r.IdempotencyKey == key) is { } same)
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(ResolutionJson(same.Id, same.Kind, same.SubmissionId));
        }

        var records = await recordFacts.GetAsync(encounterId, ct);
        var prescriptions = await prescriptionFacts.GetAsync(encounterId, ct);
        var diseaseVersions = (await diseases.ListAsync(encounterId, ct)).Select(d => d.VersionId.Value).ToArray();
        var (labFacts, nutritionNow) = await LabAndNutritionFactsAsync(encounterId, ct);
        // 照らした値を、そのまま下の行に書く（間で読み直さない）。別の受付からの病名の取消はこの受付をロックしないので、照らしの直後に取消されうるが、
        // 古い集まりが写るので「送った後に変わった」が付く。
        var contents = CorrectionContents.Of(records, prescriptions, diseaseVersions, labFacts, nutritionNow);
        if (kind == ManualResolutionKinds.FixedAtReceipt)
        {
            var basis = snapshot.RecordBasis;
            if (basis is null || basis.Id != submission!.Value.Value)
            {
                return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "not-latest-submission",
                    "指した送信は、この受付の今の基準の送信ではありません。画面を開き直してください"), ct);
            }

            var deletion = basis.Kind == SubmissionKinds.MedicalData ? snapshot.DeletionStatus(basis) : null;
            // 処方をすべて取消して「送り直すものなし」で削除した世代は、送り直す道がないので記録を受ける（prescriptions.md 15.8 の5）。
            var nothingToResend = deletion == Outcomes.Deleted
                && EncounterLedger.NothingToResend(basis, prescriptions, diseaseVersions.Length, await diseases.CancellationsAsync(encounterId, ct), labFacts, nutritionNow);
            if (deletion == Outcomes.Deleted && !nothingToResend)
            {
                // 削除済みの世代を指す記録は受けない（印が消えて新しい世代の送り忘れ・二重になりうる。#431 のPMの記録）。
                return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "resend-required",
                    "この中途データはレセコンから削除済みです。新しい世代で送り直してください"), ct);
            }

            // 職員が見た内容と違えば記録しない（見ていない後の訂正まで「直した」にしない）。応答に新しい印や内容を入れない（見直さずに記録し直す作りを作らせない）。
            if (CorrectionContentsVersion.Of(encounterId, locked.PatientId, basis, contents) != seen)
            {
                return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "contents-changed",
                    "見た後に、ZERO の内容が変わりました。内容を読み直して、もう一度確かめてください"), ct);
            }

            // 「送り直すものなし」で削除した世代は、送り直す道がないので記録を受ける（diseases.md 15.7 の3、15.12 の DZ-42 (a)(b)。prescriptions.md 15.8 の5）。
            // 削除で処方・病名の基準がなくなり、送った後に変わった印が出なくなっても、レセコンで直したことを記録できるようにする。
            if (!nothingToResend && snapshot.ChangedAfterSubmission(locked.Status, records, prescriptions, diseaseVersions, labFacts, nutritionNow) is null && deletion != Outcomes.Rejected)
            {
                return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "nothing-to-resolve",
                    "送った後の変更も、レセコンで訂正が要る削除もありません"), ct);
            }
        }
        else if (locked.Status != EncounterStatus.Cancelled || snapshot.LinkOwner != Owners.ReceiptSystem || snapshot.LinkId is null)
        {
            return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "receipt-visit-cancellation-not-needed",
                "この受付は、レセコンの側で受付を取り消す必要がありません"), ct);
        }

        var id = Guid.CreateVersion7();
        await using (var command = await CommandAsync("""
            INSERT INTO billing_link.manual_resolution (id, tenant_id, encounter_id, patient_id, kind, submission_id, visit_link_id, record_change_count,
              prescription_versions, disease_versions, note, idempotency_key, resolved_by, lab_order_versions, nutrition_record_versions)
            VALUES (@id, @t, @e, @p, @k, @s, @v, @rc, @rx, @dx, @note, @key, @by, @lab, @nut)
            """, ct))
        {
            var fixedAt = kind == ManualResolutionKinds.FixedAtReceipt;
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("e", encounterId.Value);
            command.Parameters.AddWithValue("p", locked.PatientId.Value);
            command.Parameters.AddWithValue("k", kind!);
            command.Parameters.Add(new NpgsqlParameter("s", NpgsqlDbType.Uuid) { Value = fixedAt ? submission!.Value.Value : DBNull.Value });
            command.Parameters.Add(new NpgsqlParameter("v", NpgsqlDbType.Uuid) { Value = fixedAt ? DBNull.Value : snapshot.LinkId!.Value });
            command.Parameters.Add(new NpgsqlParameter("rc", NpgsqlDbType.Integer) { Value = fixedAt ? contents.RecordChangeCount : DBNull.Value });
            command.Parameters.Add(new NpgsqlParameter("rx", NpgsqlDbType.Array | NpgsqlDbType.Uuid)
            {
                Value = fixedAt ? contents.Prescriptions : DBNull.Value,
            });
            // 病名の写し（12.5：病名は BL-4b の後に非NULL。その受付で確定した病名の版の集まり）。
            command.Parameters.Add(new NpgsqlParameter("dx", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = fixedAt ? contents.Diseases : DBNull.Value });
            // 検査・栄養指導の写し（billing-medical-data.md 12.8：その時点の当日の指示の今の版・栄養指導の記録の今の版）。
            command.Parameters.Add(new NpgsqlParameter("lab", NpgsqlDbType.Array | NpgsqlDbType.Uuid)
            {
                Value = fixedAt ? contents.LabOrders : DBNull.Value,
            });
            command.Parameters.Add(new NpgsqlParameter("nut", NpgsqlDbType.Array | NpgsqlDbType.Uuid)
            {
                Value = fixedAt ? contents.NutritionRecords : DBNull.Value,
            });
            command.Parameters.Add(new NpgsqlParameter("note", NpgsqlDbType.Text) { Value = (object?)note ?? DBNull.Value });
            command.Parameters.AddWithValue("key", key);
            command.Parameters.AddWithValue("by", Staff.Value);
            await command.ExecuteNonQueryAsync(ct);
        }

        recorder.Record(new AuditEvent(AuditAction.BillingLinkManualResolutionRecorded, AuditOutcome.Succeeded)
        {
            Patient = locked.PatientId,
            Target = new AuditTarget(AuditTargetType.ManualResolution, AuditTargetId.From(id)),
        });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(ResolutionJson(id, kind!, submission?.Value));
    }

    private static object ResolutionJson(Guid id, string kind, Guid? submission) => new { id, kind, submissionId = submission };

    // ======================= 結果の書き込み（トランザクション2） =======================

    /// <summary>
    /// 受付の行をロックしてから結果を書く。取消の送信の結果が cancelled なら、同じトランザクションで ZERO の受付を取り消す（Reception の公開メソッド）。
    /// Reception が取消を拒んだ（トランザクション1の後に記録ができた・会計済みになった）ときも、結果は捨てずに書き、409 encounter-has-records か encounter-settled（receiptVisitCancelled: true）。
    /// </summary>
    private async Task<IResult> FinishAsync(
        string operation, EncounterId encounter, PatientId patient, BillingSubmissionId submission, SubmissionAttemptId attempt, string mode, AttemptOutcome outcome,
        (EncounterCancellationGrant? Grant, string Reason)? cancel)
    {
        var none = CancellationToken.None;
        EncounterCancellationRefusal? encounterRefused = null;
        try
        {
            _ = await progress.LockAsync(encounter, none) ?? throw new InvalidOperationException("送信の受付が見えなくなりました。");
            await ledger.InsertResultAsync(attempt, mode, outcome, none);
            recorder.Record(new AuditEvent(AuditAction.BillingLinkAttemptFinished, AuditOutcome.Succeeded)
            {
                Patient = patient,
                Target = new AuditTarget(AuditTargetType.SubmissionAttempt, AuditTargetId.From(attempt.Value)),
            });
            if (cancel is { } c && outcome.Outcome == Outcomes.Cancelled)
            {
                var grant = c.Grant ?? throw new InvalidOperationException("取消の権限の印がありません。");
                var result = await cancellation.CancelLockedAsync(grant, encounter, patient, c.Reason, none);
                encounterRefused = (result as EncounterCancellationOutcome.Refused)?.Reason;
            }

            await unitOfWork.CommitAsync(none);
            BillingLinkLog.AttemptFinished(logger, operation, submission.Value, attempt.Value, outcome.Outcome, outcome.UnknownCause);
        }
        catch (Exception ex) when (ex is DbException or CommitOutcomeUnknownException or TimeoutException or IOException)
        {
            await RollbackQuietlyAsync();
            BillingLinkLog.ResultNotRecorded(logger, operation, submission.Value, attempt.Value, outcome.Outcome, ex.GetType().Name);
            return BillingOperations.Problem(StatusCodes.Status503ServiceUnavailable, "attempt-result-not-recorded",
                "結果を記録できませんでした。しばらくしてから状態を読み直してください");
        }

        if (encounterRefused is { } refused)
        {
            return refused == EncounterCancellationRefusal.Settled ? EncounterSettled(true) : EncounterHasRecords(true);
        }

        return await StateResultAsync(encounter, submission, none);
    }

    private async Task<IResult> StateResultAsync(EncounterId encounter, BillingSubmissionId submission, CancellationToken ct)
    {
        var snapshot = await snapshots.ReadAsync(encounter, ct);
        var summary = await encounters.GetAsync(encounter, ct);
        await unitOfWork.RollbackAsync(ct);
        var row = snapshot.Submissions.Single(s => s.Id == submission.Value);
        var status = row.Kind == SubmissionKinds.VisitCancellation ? snapshot.CancellationStatus
            : snapshot.Submissions.FirstOrDefault(s => s.Id == row.TargetId) is { } md ? snapshot.DeletionStatus(md) : null;
        return Results.Ok(new
        {
            submissionId = submission.Value,
            kind = row.Kind,
            status,
            encounterCancelled = summary?.Status == EncounterStatus.Cancelled,
            serverNow = snapshot.Now,
        });
    }

    /// <summary>同じ鍵の操作の今の状態（その試行が結果を持つまで、呼び出しの上限の中で待つ）。</summary>
    private async Task<IResult> StateAfterAttemptAsync(EncounterId encounter, BillingSubmissionId submission, Guid key, CancellationToken ct)
    {
        var attempt = await ledger.FindAttemptByKeyAsync(submission, key, ct);
        await unitOfWork.RollbackAsync(ct);
        if (attempt is not null)
        {
            var limit = options.AdapterTimeout + AdapterInvoker.GraceAfterSignal(options);
            while (true)
            {
                var (hasResult, startedAt, now) = await ledger.AttemptProgressAsync(attempt.Id, ct);
                await unitOfWork.RollbackAsync(ct);
                if (hasResult || now >= startedAt + limit)
                {
                    break;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
            }
        }

        return await StateResultAsync(encounter, submission, ct);
    }

    // ======================= 台帳の読み書き =======================

    /// <summary>削除・取消の送信の行（照会・送り直しで使う値）。</summary>
    private sealed record FollowUpRow(
        Guid Id, string Kind, EncounterId Encounter, PatientId Patient, Guid? TargetId, ExternalPatientNumber Number, DateOnly ServiceDate,
        ReceiptDepartmentCode Department, ExternalVisitRef VisitRef, string? Reason);

    private async Task<FollowUpRow?> ReadFollowUpAsync(BillingSubmissionId id, CancellationToken ct)
    {
        await using var command = await CommandAsync("""
            SELECT s.id, s.kind, s.encounter_id, s.patient_id, s.target_submission_id, s.external_patient_number, s.service_date, s.department_code,
                   v.external_visit_ref, s.cancellation_reason
            FROM billing_link.submission s JOIN billing_link.visit_link v ON v.tenant_id = s.tenant_id AND v.id = s.visit_link_id
            WHERE s.tenant_id = @t AND s.id = @id AND s.kind IN ('medical_data_deletion','visit_cancellation')
            """, ct);
        command.Parameters.AddWithValue("id", id.Value);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        if (!ExternalPatientNumber.TryParse(reader.GetString(5), out var number) || !ReceiptDepartmentCode.TryParse(reader.GetString(7), out var department)
            || !ExternalVisitRef.TryParse(reader.GetString(8), out var visit))
        {
            throw new InvalidOperationException("送信の行の値の形が誤っています。");
        }

        return new FollowUpRow(reader.GetGuid(0), reader.GetString(1), EncounterId.From(reader.GetGuid(2)), PatientId.From(reader.GetGuid(3)),
            reader.IsDBNull(4) ? null : reader.GetGuid(4), number, reader.GetFieldValue<DateOnly>(6), department, visit, reader.IsDBNull(9) ? null : reader.GetString(9));
    }

    private async Task InsertDeletionAsync(BillingSubmissionId id, BillingSubmissionId target, Guid key, CancellationToken ct)
    {
        // 受付・患者・鍵の列は消す中途データの行の値を写す（外部キーの encounter_id・generation で、同じ受付・同じ世代の中途データだけを指せる）。
        await using var command = await CommandAsync("""
            INSERT INTO billing_link.submission
              (id, tenant_id, encounter_id, patient_id, kind, generation, idempotency_key, requested_by, requested_by_kind, patient_link_id,
               external_patient_number, service_date, department_code, attending_physician, physician_code, visit_kind, finalized_record_count,
               visit_time, physician_link_id, department_link_id, department_id, owner, visit_link_id, target_submission_id, target_kind)
            SELECT @id, tenant_id, encounter_id, patient_id, 'medical_data_deletion', generation, @k, @by, 'staff', patient_link_id,
                   external_patient_number, service_date, department_code, attending_physician, physician_code, visit_kind, finalized_record_count,
                   visit_time, physician_link_id, department_link_id, department_id, owner, visit_link_id, id, 'medical_data'
            FROM billing_link.submission WHERE tenant_id = @t AND id = @target AND kind = 'medical_data'
            """, ct);
        command.Parameters.AddWithValue("id", id.Value);
        command.Parameters.AddWithValue("k", key);
        command.Parameters.AddWithValue("by", Staff.Value);
        command.Parameters.AddWithValue("target", target.Value);
        if (await command.ExecuteNonQueryAsync(ct) != 1)
        {
            throw new InvalidOperationException("削除の送信を足せませんでした。");
        }
    }

    private async Task InsertCancellationAsync(BillingSubmissionId id, EncounterId encounter, Guid visitLink, Guid key, string reason, CancellationToken ct)
    {
        // 受付・患者・鍵の列は来院の送信の行（結び付けを作った送信）の値を写す（visit_link への外部キーで結び付けの値と縛る）。
        await using var command = await CommandAsync("""
            INSERT INTO billing_link.submission
              (id, tenant_id, encounter_id, patient_id, kind, generation, idempotency_key, requested_by, requested_by_kind, patient_link_id,
               external_patient_number, service_date, department_code, attending_physician, physician_code, visit_kind, finalized_record_count,
               visit_time, physician_link_id, department_link_id, department_id, owner, visit_link_id, cancellation_reason)
            SELECT @id, tenant_id, encounter_id, patient_id, 'visit_cancellation', 1, @k, @by, 'staff', patient_link_id,
                   external_patient_number, service_date, department_code, attending_physician, physician_code, visit_kind, finalized_record_count,
                   visit_time, physician_link_id, department_link_id, department_id, owner, @v, @reason
            FROM billing_link.submission WHERE tenant_id = @t AND encounter_id = @e AND kind = 'visit_registration' AND generation = 1
            """, ct);
        command.Parameters.AddWithValue("id", id.Value);
        command.Parameters.AddWithValue("k", key);
        command.Parameters.AddWithValue("by", Staff.Value);
        command.Parameters.AddWithValue("v", visitLink);
        command.Parameters.AddWithValue("reason", reason);
        command.Parameters.AddWithValue("e", encounter.Value);
        if (await command.ExecuteNonQueryAsync(ct) != 1)
        {
            throw new InvalidOperationException("取消の送信を足せませんでした。");
        }
    }

    /// <summary>中途データの送信が受理された・一致した・一部だけ登録された相手の識別子（最後のもの）。</summary>
    private async Task<ExternalMedicalDataRef?> AcceptedDataRefAsync(BillingSubmissionId md, CancellationToken ct)
    {
        await using var command = await CommandAsync("""
            SELECT r.external_data_ref FROM billing_link.submission_attempt a
            JOIN billing_link.submission_attempt_result r ON r.tenant_id = a.tenant_id AND r.attempt_id = a.id
            WHERE a.tenant_id = @t AND a.submission_id = @s AND r.outcome IN ('accepted','accepted_with_warning','found','partial') AND r.external_data_ref IS NOT NULL
            ORDER BY a.attempt_number DESC LIMIT 1
            """, ct);
        command.Parameters.AddWithValue("s", md.Value);
        return await command.ExecuteScalarAsync(ct) is string text && ExternalMedicalDataRef.TryParse(text, out var reference) ? reference : null;
    }

    private async Task<TimeOnly?> VisitTimeAsync(EncounterId encounter, CancellationToken ct)
    {
        await using var command = await CommandAsync(
            "SELECT visit_time FROM billing_link.submission WHERE tenant_id = @t AND encounter_id = @e AND kind = 'visit_registration' AND generation = 1", ct);
        command.Parameters.AddWithValue("e", encounter.Value);
        return await command.ExecuteScalarAsync(ct) is TimeOnly time ? time : (TimeOnly?)null;
    }

    private async Task<bool> KeyUsedAsync(Guid key, CancellationToken ct)
    {
        await using var command = await CommandAsync(
            "SELECT EXISTS (SELECT 1 FROM billing_link.submission WHERE tenant_id = @t AND (idempotency_key = @k))", ct);
        command.Parameters.AddWithValue("k", key);
        return (bool)(await command.ExecuteScalarAsync(ct))!;
    }

    private async Task<NpgsqlCommand> CommandAsync(string sql, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        // CA2100 抑制の理由：sql はこのクラスの定数だけ。値はパラメータで渡す。
#pragma warning disable CA2100
        var command = new NpgsqlCommand(sql, (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
#pragma warning restore CA2100
        command.Parameters.AddWithValue("t", tenant.Required.Value);
        return command;
    }

    // ======================= 共通 =======================

    private void RecordAttemptStarted(PatientId patient, SubmissionAttemptId attempt) =>
        recorder.Record(new AuditEvent(AuditAction.BillingLinkAttemptStarted, AuditOutcome.Succeeded)
        {
            Patient = patient,
            Target = new AuditTarget(AuditTargetType.SubmissionAttempt, AuditTargetId.From(attempt.Value)),
        });

    private static IResult Forbidden() => Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "この操作の権限がありません");

    private static IResult EncounterCancelled() => BillingOperations.Problem(StatusCodes.Status409Conflict, "encounter-cancelled", "取り消された受付です");

    private static IResult CancellationNotUsed() =>
        BillingOperations.Problem(StatusCodes.Status409Conflict, "receipt-visit-cancellation-not-used",
            "この受付はレセコンの受付を ZERO から取り消しません。受付の取消を行い、レセコンの側で受付を取り消してください");

    private static IResult EncounterHasRecords(bool receiptVisitCancelled) =>
        BillingOperations.Problem(StatusCodes.Status409Conflict, "encounter-has-records",
            receiptVisitCancelled
                ? "レセコンの受付は取り消しましたが、この受付に記録があるので ZERO の受付は取り消していません。記録を片付けてから受付を取り消してください"
                : "記録がある受付は取り消せません",
            extra: receiptVisitCancelled ? new Dictionary<string, object?> { ["receiptVisitCancelled"] = true } : null);

    private static IResult EncounterSettled(bool receiptVisitCancelled) =>
        BillingOperations.Problem(StatusCodes.Status409Conflict, "encounter-settled",
            receiptVisitCancelled
                ? "レセコンの受付は取り消しましたが、この受付は会計済みなので ZERO の受付は取り消していません"
                : "会計済みの受付は取り消せません",
            extra: receiptVisitCancelled ? new Dictionary<string, object?> { ["receiptVisitCancelled"] = true } : null);

    private async Task<IResult> RollbackAsync(IResult result, CancellationToken ct)
    {
        await unitOfWork.RollbackAsync(ct);
        return result;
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
}
