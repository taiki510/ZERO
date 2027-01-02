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
using Zero.Modules.Orders;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Modules.BillingLink;

/// <summary>中途データを送る主体の種類（billing-medical-data.md 6.1a）。職員の送信だけが、窓で見た内容の印を必須にする。サーバーの中の呼び出し元だけが決める。</summary>
internal enum MedicalDataSender
{
    /// <summary>職員の操作（送信の口）。</summary>
    Staff,

    /// <summary>医師の確定と同時の自動の送信（BL-8）。人が下見を見ていないので、比べる印がない。</summary>
    Automatic,
}

/// <summary>
/// 中途データ（処方と病名。病名は BL-4b、#467）の送信・下見・照会・送り直し・「会計待ち」の印（docs/specs/billing-medical-data.md 6節）。確かめの順は来院の送信（BillingOperations）と同じ：
/// 患者の照らし合わせ・取消・二重送信の確かめを、相手への照会より前に置く。外への呼び出しはトランザクションの外で行い、結果は別のトランザクションで書く。
/// どの応答・ログにも、レセコンの患者番号・明細の中身・相手の識別子を入れない（MD-15）。
/// </summary>
internal sealed class MedicalDataOperations(
    SubmissionLedger ledger, MedicalDataLedger medical, AdapterInvoker invoker, IEncounterProgress progress, IEncounterDirectory encounters,
    IEncounterRecordFacts facts, IEncounterOpenOrderDrafts orderDrafts, IEncounterPrescriptionContents prescriptions, IUnitOfWork unitOfWork,
    IAuditRecorder recorder, ICurrentUser user, ITenantContext tenant, BillingLinkOptions options, EncounterLedgerReader snapshots,
    IEncounterPrescriptionFacts prescriptionFacts, IEncounterDiseasesForBilling diseases, BillingActorContext actors, ILogger<MedicalDataOperations> logger,
    IEncounterLabOrdersForBilling labOrders, INutritionRecordFacts nutritionFacts, IStaffDirectory staffDirectory, IPatientAccessAudit access, ReceiptPatientCheck patientCheck)
{
    /// <summary>台帳の行の主体（職員の要求では職員、背景の処理では自動の種類。ADR-0038 決定4）。</summary>
    private BillingActor Actor => actors.Current;

    /// <summary>照会の窓に足す時計のずれの余裕（6.4。11節の6：定数で始め、WebORCA で確かめてから見直す）。</summary>
    internal static readonly TimeSpan ClockSkewAllowance = TimeSpan.FromMinutes(2);

    private StaffId Staff => user.StaffId ?? throw new InvalidOperationException("職員でない利用者が会計連携の操作を呼びました。");

    // ---- 送信（6.1） ----

    /// <summary>
    /// 送信（6.1）。<paramref name="sender"/> が職員なら、窓で見た内容の印（<c>expectedContentsVersion</c>）を必須にし、受付のロックの後に比べる（6.1a。UI-5-2、HZ-111）。
    /// 自動の送信（BL-8）は人が見ていないので対象外で、見分けはこの引数だけで行う（本文の値や、印がないことでは見分けない。#1020 のセキュリティの R2）。
    /// </summary>
    public async Task<IResult> SubmitAsync(EncounterId encounterId, JsonElement body, MedicalDataSender sender, CancellationToken ct)
    {
        // トランザクションの前の素早い確かめ（ロックなしの読み）。受付が見えなければ 404（別の医療機関の受付も同じ応答）、結び付けがなければ 409。相手には照会しない。
        if (await encounters.GetAsync(encounterId, ct) is null)
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        var input = RequestBody.ReadIgnoringUnknown(body, "idempotencyKey", "patientId", "replacesSubmissionId", ExpectedContentsVersionField);
        _ = BillingOperations.ReadKey(input, "idempotencyKey");
        var patient = BillingOperations.ReadPatientId(input);
        _ = ReadReplaces(input);
        _ = ReadExpectedContents(input, sender);
        if (input.ErrorResult() is { } invalid || patient is null)
        {
            return await RollbackAsync(input.ErrorResult()!, ct);
        }

        if (await ledger.FindVisitLinkOfEncounterAsync(encounterId, ct) is null)
        {
            return await RollbackAsync(VisitLinkMissing(), ct);
        }

        await unitOfWork.RollbackAsync(ct);
        return await SubmitCoreAsync(encounterId, body, sender, retried: false, null, ct);
    }

    /// <summary>送る前の確かめ（6.1 の手順7a）で読んだ相手の中途データ。</summary>
    internal sealed record PreSendList(ExternalPatientNumber Number, DateOnly ServiceDate, ReceiptDepartmentCode Department, IReadOnlyList<ReceiptMedicalDataEntry> Entries, PatientAsked Patient);

    private async Task<IResult> SubmitCoreAsync(EncounterId encounterId, JsonElement body, MedicalDataSender sender, bool retried, PreSendList? preList, CancellationToken ct)
    {
        // 1. 受付をロックする。取消・患者の照らし合わせ（相手への照会より前）。
        var locked = await progress.LockAsync(encounterId, ct);
        if (locked is null)
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        var input = RequestBody.ReadIgnoringUnknown(body, "idempotencyKey", "patientId", "replacesSubmissionId", ExpectedContentsVersionField);
        var key = BillingOperations.ReadKey(input, "idempotencyKey");
        var patient = BillingOperations.ReadPatientId(input);
        var replaces = ReadReplaces(input);
        var expected = ReadExpectedContents(input, sender);
        if (input.ErrorResult() is { } invalid || patient is null)
        {
            return await RollbackAsync(input.ErrorResult()!, ct);
        }

        if (locked.Status == EncounterStatus.Cancelled)
        {
            return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "encounter-cancelled", "取り消された受付です"), ct);
        }

        if (locked.PatientId != patient.Value)
        {
            return await RollbackAsync(BillingOperations.ContextMismatch(), ct);
        }

        var summary = await encounters.GetAsync(encounterId, ct) ?? throw new InvalidOperationException("ロックの下で受付が見えなくなりました。");

        // 1a. レセコンの受付を取り消した受付には送らない。取消の送信の結果を待つ間・結果が分からない間も送らない（billing-link-m3.md 12.6。#431 の臨床安全の推奨4）。
        var snapshot = await snapshots.ReadAsync(encounterId, ct);
        if (snapshot.ReceiptVisitCancelled)
        {
            return await RollbackAsync(BillingOperations.ReceiptVisitCancelled(), ct);
        }

        if (snapshot.CancellationUnsettled)
        {
            return await RollbackAsync(VisitCancellationUnsettled(), ct);
        }

        // 2. 同じ受付の中途データの送信：同じ鍵なら今の状態（不明のままの送り直しでも、相手に照会しない）、違う鍵なら 409。
        // 新しい世代（replacesSubmissionId。12.4）は、指した送信が最大の世代で、削除が deleted か、レセコンにない世代の中身が変わったときだけ。
        if (await medical.FindByKeyAsync(encounterId, key, ct) is { } sameKey)
        {
            var first = await ledger.FindAttemptByKeyAsync(sameKey.Id, key, ct);
            return await StateAfterAttemptAsync(summary, first?.Id, ct);
        }

        var existing = await medical.FindLatestByEncounterAsync(encounterId, ct);
        var generation = 1;
        BillingSubmissionId? previous = null;
        if (replaces is { } target)
        {
            if (existing is null || existing.Id != target)
            {
                return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "not-latest-generation",
                    "指した中途データの送信は、この受付の最新の世代ではありません。画面を開き直してください"), ct);
            }

            if (!await ReplaceAllowedAsync(snapshot, existing, encounterId, ct))
            {
                return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "replace-not-allowed",
                    "レセコンに今の中途データが残っているか、結果が分かりません。先に削除するか照会してください（中身が変わっていなければ、同じ世代を送り直してください）",
                    await ReadStateAsync(summary, ct)), ct);
            }

            generation = existing.Generation + 1;
            previous = existing.Id;
        }
        else if (existing is not null)
        {
            var current = await ReadStateAsync(summary, ct);
            return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "already-submitted",
                "この受付の中途データは既に送っています。送り直しは送信の画面から行ってください", current), ct);
        }

        if (await medical.KeyUsedElsewhereAsync(key, encounterId, ct))
        {
            return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "idempotency-key-reused", "この要求は既に別の送信で使われています"), ct);
        }

        // 2b. 会計済みの受付には、確定と同時の送信をしない（職員の知らないうちに、済んだ会計に明細を足さない。billing-automation.md 8.3。#1061、HZ-107）。
        // 職員の送信は止めない。受付のロックの後に確かめるので、見つけた後・一覧を読む間に会計済みになった受付も止まる。
        if (Actor.Kind == BillingActorKinds.AutoOnFinalize && locked.Status == EncounterStatus.Settled)
        {
            return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "encounter-settled",
                "会計済みの受付なので、中途データを自動では送りません。会計を確かめてから、送信の画面から送ってください"), ct);
        }

        // 3〜9. 結び付け・記録・処方・対応・同じ鍵の確かめと、送る明細（読みだけ。下見と同じ）。
        var plan = await PlanAsync(locked.PatientId, summary, encounterId, ct);
        if (plan.Problem is { } stop)
        {
            return await RollbackAsync(stop, ct);
        }

        var link = plan.Link!;

        // 6.1a. 職員が窓で見た内容と、ロックの後に読んだ内容を比べる。違えば何も書かず、レセコンにも照会しない。手順7a の後の入り直しでも必ず通る
        // （一覧を読んでいる間の変更も止める。preList の有無で分けない）。応答に新しい印や内容を入れない（見直さずに送り直す作りを作らせない）。
        if (sender == MedicalDataSender.Staff && ContentsOf(encounterId, locked.PatientId, plan) != expected)
        {
            return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "contents-changed",
                "確かめた後に、送る内容が変わりました。内容を読み直して、もう一度確かめてください"), ct);
        }

        // 7a. 送る前の確かめ（3節の7）。外への呼び出しはトランザクションの外なので、まだ読んでいなければ取り消して読み、はじめから判定し直す。
        if (preList is null)
        {
            await unitOfWork.RollbackAsync(ct);
            var query = new ReceiptMedicalDataQuery(tenant.Required, link.Number, link.ServiceDate, plan.Department);
            var listed = await invoker.ListMedicalDataAsync(query);
            if (listed is null)
            {
                return ListUnavailable();
            }

            return await SubmitCoreAsync(encounterId, body, sender, retried, new PreSendList(link.Number, link.ServiceDate, plan.Department, listed, await patientCheck.AskAsync(link.Number)), ct);
        }

        // 入り直しの後の結び付けの鍵が、抜けている間に読んだ一覧の鍵と違えば（付け替えなど）送らない（PR #465 の security の推奨）。
        if (!SameKey(preList, link.Number, link.ServiceDate, plan.Department))
        {
            return await RollbackAsync(VisitLinkChanged(), ct);
        }

        // 7b. 送る番号の患者が、この受付の患者か（orca-adapter.md 4.2、HZ-106）。番号は上の鍵の確かめで、照会した番号と同じ。
        if (await patientCheck.PreSendRefusalAsync(preList.Patient, locked.PatientId, encounterId, ct) is { } otherPatient)
        {
            return otherPatient;
        }

        if (await ForeignCountAsync(preList, link.Number, link.ServiceDate, plan.Department, null, ct) is int foreign and > 0)
        {
            BillingLinkLog.ReceiptVisitExistsElsewhere(logger, encounterId.Value, foreign);
            return await RollbackAsync(MedicalDataExists(foreign), ct);
        }

        // 10. 送信の行・明細・試行1を足す。受付が「診察終了」なら「会計待ち」へ（receipt_system の受付はここで初めて進む）。
        var id = BillingSubmissionId.New();
        var started = Stopwatch.GetTimestamp();
        TenantId rowTenant;
        (SubmissionAttemptId Id, int Number) attempt;
        try
        {
            rowTenant = await medical.InsertAsync(
                id, encounterId, locked.PatientId, key, Actor, link, summary.AttendingPhysician, plan.Physician, plan.PhysicianLinkId, plan.DepartmentLinkId,
                summary.DepartmentId, summary.VisitKind == VisitKind.First ? "first" : "return", plan.FinalizedRecordCount, plan.Drugs, plan.Diseases, plan.Labs, plan.Nutrition, generation, previous,
                plan.RecordChangeCount, ct);
            attempt = await ledger.InsertAttemptAsync(id, AttemptModes.Send, key, Actor, ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation && !retried)
        {
            // 同じ受付・同じ鍵の中途データを同時に送った（鍵の一意の索引）。やり直して手順2・7の結果を返す（エラーのログに出さない）。
            await unitOfWork.RollbackAsync(ct);
            return await SubmitCoreAsync(encounterId, body, sender, retried: true, preList, ct);
        }

        if (locked.Status == EncounterStatus.ExaminationFinished
            && await progress.BillingSubmittedAsync(locked, id.Value, Actor.Transition, ct) == EncounterTransitionResult.Cancelled)
        {
            return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "encounter-cancelled", "取り消された受付です"), ct);
        }

        recorder.Record(new AuditEvent(AuditAction.BillingLinkMedicalDataSubmitted, AuditOutcome.Succeeded)
        {
            Patient = locked.PatientId,
            Target = new AuditTarget(AuditTargetType.BillingSubmission, AuditTargetId.From(id.Value)),
        });
        RecordAttemptStarted(locked.PatientId, attempt.Id);
        await unitOfWork.CommitAsync(ct);

        var submission = new MedicalSubmission(id, encounterId, locked.PatientId, key, link.Number, link.ServiceDate, plan.Department, plan.Physician, link.Id,
            plan.VisitRef, link.Owner) { Generation = generation };
        AttemptOutcome outcome;
        if (rowTenant != tenant.Required)
        {
            BillingLinkLog.TenantMismatch(logger, id.Value, attempt.Id.Value);
            outcome = AttemptOutcome.Unknown(UnknownCause.AdapterFault);
        }
        else
        {
            outcome = await invoker.SubmitMedicalDataAsync(
                ToSubmission(submission, rowTenant, attempt.Number, [.. plan.Drugs.Select(d => d.Item)], [.. plan.Diseases.Select(d => d.Item)], plan.Labs, plan.Nutrition),
                started, attempt.Id.Value);
        }

        return await FinishAsync("send", summary, submission, attempt.Id, AttemptModes.Send, outcome);
    }

    /// <summary>印を受ける本文の項目の名前（6.1a）。</summary>
    private const string ExpectedContentsVersionField = "expectedContentsVersion";

    /// <summary>窓で見た内容の印を読む。職員の送信では必須（ない・null・形が違えば 400）。自動の送信では読まない。</summary>
    private static MedicalDataContentsVersion? ReadExpectedContents(RequestBody input, MedicalDataSender sender)
    {
        if (sender == MedicalDataSender.Automatic)
        {
            return null;
        }

        const string Message = "確かめた内容の印が正しくありません。内容を読み直してください";
        if (MedicalDataContentsVersion.TryParse(input.String(ExpectedContentsVersionField, Message), out var version))
        {
            return version;
        }

        input.Errors[ExpectedContentsVersionField] = [Message];
        return null;
    }

    /// <summary>送る内容の印（6.1a）。止まる理由があれば null（送れる印を渡さない）。下見と送信の両方がこの1か所から作る。</summary>
    private static MedicalDataContentsVersion? ContentsOf(EncounterId encounter, PatientId patient, Plan plan) =>
        plan.Problem is null && plan.Link is { } link
            ? MedicalDataContentsVersion.Of(encounter, patient, link, plan.Drugs, plan.Diseases, plan.Labs, plan.Nutrition)
            : null;

    /// <summary>送る前の確かめ・下見の結果（止まる理由か、送る明細）。</summary>
    private sealed record Plan(IResult? Problem, IReadOnlyList<object> Blockers)
    {
        public VisitLink? Link { get; init; }
        public ReceiptDepartmentCode Department { get; init; }
        public ExternalVisitRef VisitRef { get; init; }
        public ReceiptPhysicianCode Physician { get; init; }
        public Guid PhysicianLinkId { get; init; }
        public Guid DepartmentLinkId { get; init; }
        public int FinalizedRecordCount { get; init; }
        public int RecordChangeCount { get; init; }
        public IReadOnlyList<MedicalDrugRow> Drugs { get; init; } = [];
        public IReadOnlyList<MedicalDiseaseRow> Diseases { get; init; } = [];

        /// <summary>下見に示す病名（送る明細と、名前・版の変わり方）。</summary>
        public IReadOnlyList<FinalizedDiseaseForBilling> DiseaseSources { get; init; } = [];

        /// <summary>送る当日の検査の明細（12.6 の手順8）。</summary>
        public IReadOnlyList<MedicalDataLabItem> Labs { get; init; } = [];

        /// <summary>送る栄養指導の明細（12.6 の手順8）。</summary>
        public IReadOnlyList<MedicalDataNutritionItem> Nutrition { get; init; } = [];

        /// <summary>下見に示す、前の受付で出てこの受付に当たる送らない検査（12.6 の labsNotSent）。</summary>
        public IReadOnlyList<LabOrderDueForBilling> LabsNotSent { get; init; } = [];

        public int NutritionRequestsAwaitingRecord { get; init; }

        /// <summary>下見に示す職員の表示名（栄養指導の書き手・前の受付の指示の医師）。</summary>
        public IReadOnlyDictionary<StaffId, string> StaffNames { get; init; } = new Dictionary<StaffId, string>();
    }

    /// <summary>送信の中の病名の上限（submission_disease_item.item_no の CHECK と同じ）。</summary>
    internal const int MaxDiseaseItems = 50;

    /// <summary>送信の中の検査の上限（submission_lab_item.item_no の CHECK と同じ。12.6）。</summary>
    internal const int MaxLabItems = 200;

    /// <summary>送信の中の栄養指導の上限（submission_nutrition_item.item_no の CHECK と同じ。12.6）。</summary>
    internal const int MaxNutritionItems = 20;

    /// <summary>
    /// 6.1 の手順3〜9（読みだけ）。最初に当たった理由を Problem に、下見のために当たった理由をすべて Blockers に入れる。
    /// 対応・患者番号・送る中身は、本文でなく受付の行と結び付けから取る（HZ-106）。
    /// </summary>
    private async Task<Plan> PlanAsync(PatientId encounterPatient, EncounterSummary summary, EncounterId encounterId, CancellationToken ct)
    {
        var blockers = new List<object>();
        IResult? first = null;
        void Stop(IResult problem, string code, object? extra = null)
        {
            first ??= problem;
            blockers.Add(extra is null ? new { code } : new { code, lines = extra });
        }

        // 3. 結び付け（ロックの後の2回目の確かめ）。
        var link = await ledger.FindVisitLinkOfEncounterAsync(encounterId, ct);
        if (link is null)
        {
            Stop(VisitLinkMissing(), "visit-link-missing");
            return new Plan(first, blockers);
        }

        // 4. 確定した医師の記録と、処方の下書きが残っていないこと（REQ-501 の1）。
        var recordFacts = await facts.GetAsync(encounterId, ct);
        if (recordFacts.FinalizedPhysicianRecordCount < 1)
        {
            Stop(BillingOperations.Problem(StatusCodes.Status409Conflict, "no-finalized-record", "確定した記録がない受付は送れません"), "no-finalized-record");
        }

        // 訂正の下書き（版2以降）も送信を止める（prescriptions.md 15.8 の0、ADR-0041）。訂正の前の、誤りと分かった版を送らない。背景の処理も同じ手順を通り blocked になる。
        var openDrafts = await orderDrafts.ListAsync(encounterId, ct);
        if (openDrafts.Any(d => d.IsCorrection))
        {
            Stop(BillingOperations.Problem(StatusCodes.Status409Conflict, "open-prescription-correction",
                "処方の訂正が確定していません。医師に訂正の確定か破棄を頼んでください", extra: new()
                {
                    ["authors"] = openDrafts.Where(d => d.IsCorrection).Select(d => d.Author.Value).Distinct().ToList(),
                }), "open-prescription-correction");
        }
        else if (openDrafts.Count > 0)
        {
            Stop(BillingOperations.Problem(StatusCodes.Status409Conflict, "open-order-drafts", "確定していない処方があります。医師に確定を頼んでください"), "open-order-drafts");
        }

        // 4b. 栄養指導の記録の下書き（版1・訂正の下書き）が残っていれば送らない（12.6 の手順4）。本文は件数と書き手だけ（中身・記録の ID は返さない。REQ-701）。
        var nutritionSources = await nutritionFacts.ListForBillingAsync(encounterId, ct);
        var labSources = await labOrders.ListAsync(encounterId, ct);
        var names = await staffDirectory.GetDisplayNamesAsync(
            [.. nutritionSources.OpenDraftAuthors, .. nutritionSources.Finalized.Select(n => n.Author), .. labSources.DueFromEarlier.Select(d => d.OrderedBy)], ct);
        if (nutritionSources.OpenDraftCount > 0)
        {
            var authors = nutritionSources.OpenDraftAuthors.Distinct()
                .Select(a => new { staffId = a.Value, displayName = names.TryGetValue(a, out var name) ? name : null }).ToList();
            Stop(BillingOperations.Problem(StatusCodes.Status409Conflict, "open-nutrition-record-drafts",
                "確定していない栄養指導の記録があります。管理栄養士に確定か破棄を頼んでください", extra: new()
                {
                    ["count"] = nutritionSources.OpenDraftCount,
                    ["authors"] = authors,
                }), "open-nutrition-record-drafts", new { count = nutritionSources.OpenDraftCount, authors });
        }

        // 5. 受付が「診察終了」か「会計待ち」。
        if (summary.Status is not (EncounterStatus.ExaminationFinished or EncounterStatus.AwaitingBilling or EncounterStatus.Settled))
        {
            Stop(BillingOperations.Problem(StatusCodes.Status409Conflict, "encounter-not-finished", "診察が終わっていない受付は送れません"), "encounter-not-finished");
        }

        // 6. 患者の対応が結び付けの番号のまま（付け替えの後は送らない。HZ-106）。担当医・診療科の対応。
        var current = await ledger.FindCurrentLinkAsync(encounterPatient, ct);
        if (current is null || current.Number.Value != link.Number.Value || link.Patient != encounterPatient)
        {
            Stop(BillingOperations.Problem(StatusCodes.Status409Conflict, "patient-link-changed",
                "結び付けの後に患者番号の対応が変わりました。レセコンの受付の結び付けを確かめ直してください"), "patient-link-changed");
        }

        var physicianLink = await ledger.FindPhysicianLinkAsync(summary.AttendingPhysician, forUpdate: false, ct);
        if (physicianLink is null)
        {
            Stop(BillingOperations.Problem(StatusCodes.Status409Conflict, "physician-link-missing",
                "担当医にレセコンの医師コードが対応づけられていません。管理者に対応づけを頼んでください"), "physician-link-missing");
        }

        var departmentLink = await ledger.FindDepartmentLinkAsync(summary.DepartmentId, forUpdate: false, ct);
        if (departmentLink is null || departmentLink.ReceiptCode != link.ReceiptDepartmentCode)
        {
            Stop(BillingOperations.Problem(StatusCodes.Status409Conflict, "department-link-missing",
                "受付の診療科にレセコンの診療科コードが対応づけられていないか、結び付けの診療科と違います。管理者に対応づけを頼んでください"), "department-link-missing");
        }

        var department = ReceiptDepartmentCode.TryParse(link.ReceiptDepartmentCode, out var dc) ? dc : throw new InvalidOperationException("結び付けの診療科の符号の形が誤っています。");
        var visitRef = ExternalVisitRef.TryParse(link.ExternalVisitRef, out var vr) ? vr : throw new InvalidOperationException("結び付けの識別子の形が誤っています。");

        // 7. 同じ鍵の中途データの送信が別の受付にある（M3 ではレセコンで直接入れる）。
        if (await medical.SameKeyElsewhereAsync(link.Number, link.ServiceDate, department, encounterId, ct) is { } same)
        {
            var extra = same.Patient == encounterPatient ? new Dictionary<string, object?> { ["encounterId"] = same.Encounter.Value } : null;
            Stop(BillingOperations.Problem(StatusCodes.Status409Conflict, "same-day-medical-data-submitted",
                "同じ日・同じ診療科の別の受付で中途データを既に送っています。この受付はレセコンで直接入れてください", extra: extra), "same-day-medical-data-submitted");
        }

        // 8. 確定した処方を読み、行ごとに送る量を決める（4.4）。請求用コードのない行・変換できない行は、当たった行をすべて返す。
        var contents = await prescriptions.ListCurrentFinalizedAsync(encounterId, ct);
        var drugs = new List<MedicalDrugRow>();
        var missingClaim = new List<object>();
        var notConvertible = new List<object>();
        foreach (var rx in contents)
        {
            foreach (var line in rx.Lines)
            {
                if (!DrugClaimCode.TryParse(line.ClaimCode, out var claim))
                {
                    missingClaim.Add(new { prescriptionId = rx.Prescription.Value, versionId = rx.Version.Value, lineNo = line.LineNo, drugName = line.DrugName });
                    continue;
                }

                var basis = MedicalDataDoseBasis.Decide(line);
                if (basis.Dose is null)
                {
                    notConvertible.Add(new { prescriptionId = rx.Prescription.Value, versionId = rx.Version.Value, lineNo = line.LineNo, drugName = line.DrugName, reason = basis.Reason });
                    continue;
                }

                var item = new MedicalDataDrugItem(drugs.Count + 1, line.Drug, line.DrugName, claim, line.Route, basis.Dose, line.Usage, line.TimesPerDay, line.DurationKind,
                    line.DurationValue);
                drugs.Add(new MedicalDrugRow(item, rx.Prescription, rx.Version, line.LineNo, rx.Dispensing, basis.Conversions)
                {
                    UnitLabel = DoseUnitOf(basis.Dose) is { } unit && line.UnitLabels.TryGetValue(unit, out var label) ? label : null,
                    UsageName = line.UsageName,
                });
            }
        }

        if (missingClaim.Count > 0)
        {
            Stop(BillingOperations.Problem(StatusCodes.Status409Conflict, "drug-claim-code-missing",
                "請求用コードのない薬があります。レセコンで直接入れてください", extra: new Dictionary<string, object?> { ["lines"] = missingClaim }), "drug-claim-code-missing", missingClaim);
        }

        if (notConvertible.Count > 0)
        {
            Stop(BillingOperations.Problem(StatusCodes.Status409Conflict, "dose-not-convertible",
                "レセコンへ送る量に変換できない行があります。医師に処方の書き方を直してもらうか、レセコンで直接入れてください",
                extra: new Dictionary<string, object?> { ["lines"] = notConvertible }), "dose-not-convertible", notConvertible);
        }

        // 8b. その受付で確定した病名の版を読む（BL-4b。diseases.md 4.3）。病名ごとにその受付で確定した最新の版だけで、下書き・代行入力の未確定・前の受付の版は返らない
        // （REQ-501 の1）。IsCurrent（後の受付で変えられたか）では送る・送らないを決めない：その受付の記録と合う版を送り、送り直しでは明細の行をそのまま送る
        // （diseases.md 12節の未決3 を BL-4b で決めた。送った後に送る内容が変わらない）。
        var sources = await diseases.ListAsync(encounterId, ct);
        if (sources.Any(d => d.PatientId != encounterPatient))
        {
            // 版を書くときに受付の患者と照らしているので起きないはずの食い違い。送らずに止める（diseases.md 4.3 の患者の確かめ。HZ-106）。値はログに出さない。
            throw new InvalidOperationException("病名の公開の読みが、受付の患者と違う患者の版を返しました。");
        }

        var diseaseRows = sources.Select((d, i) => new MedicalDiseaseRow(
            new MedicalDataDiseaseItem(i + 1, d.Name.ClaimCodeOrUncoded, d.Name is UncodedDiseaseName uncoded ? uncoded.Name : null,
                [.. d.Modifiers.Select(m => m.ClaimCode)], d.StartedOn, d.Suspected, d.Primary, d.Outcome),
            d.DiseaseId, d.VersionId)).ToList();

        // 8c. その受付で出した「当日」の検査の指示の今の版を、確定の順・行番号の順に明細にする（12.6。ADR-0058 の決定1）。「次回の受診時」「日付」の指示は送らない。
        // 返った指示の患者・受付が送る受付と違えば、送らずに止める（起きないはずの不整合。12.5・HZ-106）。値はログにも文言にも入れない。
        if (labSources.SameDay.Any(o => o.PatientId != encounterPatient || o.EncounterId != encounterId))
        {
            throw new InvalidOperationException("検査の指示の公開の読みが、送る受付と違う患者・受付の指示を返しました。");
        }

        if (labSources.DueFromEarlier.Any(o => o.PatientId != encounterPatient || o.OrderEncounterId == encounterId))
        {
            throw new InvalidOperationException("前の受付の検査の指示の読みが、送る受付の患者と違う指示か、この受付の指示を返しました。");
        }

        var labs = new List<MedicalDataLabItem>();
        var missingLabClaim = new List<object>();
        foreach (var order in labSources.SameDay)
        {
            if (!LabDestinationCodes.TryParse(order.Destination, out var destination))
            {
                throw new InvalidOperationException("検査の指示の外注か院内かの値の形が誤っています。");
            }

            foreach (var line in order.Items)
            {
                if (!LabTestClaimCode.TryParse(line.ClaimCode, out var labClaim))
                {
                    missingLabClaim.Add(new { labOrderId = order.LabOrderId.Value, versionId = order.LabOrderVersionId.Value, orderItemNo = line.OrderItemNo, testName = line.TestName });
                    continue;
                }

                labs.Add(new MedicalDataLabItem(labs.Count + 1, order.LabOrderId, order.LabOrderVersionId, line.OrderItemNo, line.LabTestCode, line.TestName, labClaim, destination));
            }
        }

        if (missingLabClaim.Count > 0)
        {
            Stop(BillingOperations.Problem(StatusCodes.Status409Conflict, "lab-claim-code-missing",
                "請求用コードのない検査があります。レセコンで直接入れてください", extra: new Dictionary<string, object?> { ["lines"] = missingLabClaim }),
                "lab-claim-code-missing", missingLabClaim);
        }

        // 8d. 確定して取消していない栄養指導の記録の今の版を、指導の日時の順に明細にする（12.6）。中身（4欄）は読まない・持たない（REQ-701、HZ-519）。
        if (nutritionSources.Finalized.Any(n => n.PatientId != encounterPatient || n.EncounterId != encounterId))
        {
            throw new InvalidOperationException("栄養指導の記録の公開の読みが、送る受付と違う患者・受付の記録を返しました。");
        }

        var nutrition = nutritionSources.Finalized.Select((n, i) => new MedicalDataNutritionItem(
            i + 1, n.RecordId, n.RecordVersionId, n.VersionNumber, n.ClinicalAt, n.GuidanceMinutes, n.Form, n.Request, n.Author)).ToList();

        // 9. 送るものがない（処方・病名・検査・栄養指導のどれもない）。
        if (drugs.Count == 0 && missingClaim.Count == 0 && notConvertible.Count == 0 && diseaseRows.Count == 0 && labs.Count == 0 && missingLabClaim.Count == 0
            && nutrition.Count == 0)
        {
            Stop(BillingOperations.Problem(StatusCodes.Status409Conflict, "medical-data-empty", "送る処方・病名・検査・栄養指導がありません。必要ならレセコンで直接入れてください"),
                "medical-data-empty");
        }

        if (drugs.Count > 200 || diseaseRows.Count > MaxDiseaseItems || labs.Count + missingLabClaim.Count > MaxLabItems || nutrition.Count > MaxNutritionItems)
        {
            Stop(BillingOperations.Problem(StatusCodes.Status409Conflict, "medical-data-too-large", "明細が多すぎて送れません。レセコンで直接入れてください"), "medical-data-too-large");
        }

        return new Plan(first, blockers)
        {
            Link = link,
            Department = department,
            VisitRef = visitRef,
            Physician = physicianLink is not null && ReceiptPhysicianCode.TryParse(physicianLink.ReceiptCode, out var pc) ? pc : default,
            PhysicianLinkId = physicianLink?.LinkId ?? Guid.Empty,
            DepartmentLinkId = departmentLink?.LinkId ?? Guid.Empty,
            FinalizedRecordCount = recordFacts.FinalizedPhysicianRecordCount,
            RecordChangeCount = recordFacts.ChangeCount,
            Drugs = drugs,
            Diseases = diseaseRows,
            DiseaseSources = sources,
            Labs = labs,
            Nutrition = nutrition,
            LabsNotSent = labSources.DueFromEarlier,
            NutritionRequestsAwaitingRecord = labSources.NutritionRequestsAwaitingRecord,
            StaffNames = names,
        };
    }

    /// <summary>
    /// 相手の鍵の中途データのうち、この医療機関の中途データの送信の受理・一致に載っていないものの数（6.1 の手順7a。手で入れた・会計済みのものを数える）。
    /// </summary>
    private async Task<int> ForeignCountAsync(
        PreSendList list, ExternalPatientNumber number, DateOnly serviceDate, ReceiptDepartmentCode department, BillingSubmissionId? except, CancellationToken ct)
    {
        if (!SameKey(list, number, serviceDate, department))
        {
            throw new InvalidOperationException("送る前の確かめの一覧の鍵が、送る中途データの鍵と違います。");
        }

        if (list.Entries.Count == 0)
        {
            return 0;
        }

        var known = await medical.ZeroDataRefsAsync(except, ct);
        return list.Entries.Count(e => !known.Contains(e.Reference.Value));
    }

    private static bool SameKey(PreSendList list, ExternalPatientNumber number, DateOnly serviceDate, ReceiptDepartmentCode department) =>
        list.Number.Value == number.Value && list.ServiceDate == serviceDate && list.Department.Value == department.Value;

    /// <summary>
    /// 受付のロックの後に読んだ結び付けが、送信の行の結び付けと同じか（照会・送り直しの鍵は送信の行の値。結び付けが付け替わっていたら照会しない。PR #465 の security の推奨）。
    /// </summary>
    private async Task<bool> VisitLinkStillMatchesAsync(MedicalSubmission submission, CancellationToken ct) =>
        await ledger.FindVisitLinkOfEncounterAsync(submission.Encounter, ct) is { } link
        && link.Id == submission.VisitLinkId && link.Number.Value == submission.Number.Value && link.ServiceDate == submission.ServiceDate
        && link.ReceiptDepartmentCode == submission.Department.Value && link.ExternalVisitRef == submission.Visit.Value;

    /// <summary>新しい世代の送り直しの <c>replacesSubmissionId</c>（なければ null。形が誤っていれば 400）。</summary>
    private static BillingSubmissionId? ReadReplaces(RequestBody input)
    {
        if (!input.Has("replacesSubmissionId"))
        {
            return null;
        }

        var text = input.String("replacesSubmissionId", "置き換える送信の指定が正しくありません");
        if (text is null)
        {
            return null;
        }

        if (BillingSubmissionId.TryParse(text, out var id))
        {
            return id;
        }

        input.Errors["replacesSubmissionId"] = ["置き換える送信の指定が正しくありません"];
        return null;
    }

    /// <summary>
    /// 新しい世代を作れるか（12.4）：(a) 最大の世代の削除が deleted。(b) 最大の世代がレセコンにない（拒否・届かない・相手にない・相違）で、その写しの後に中身が変わった。
    /// </summary>
    private async Task<bool> ReplaceAllowedAsync(EncounterLedger snapshot, MedicalSubmission latest, EncounterId encounter, CancellationToken ct)
    {
        var row = snapshot.LatestMedicalData ?? throw new InvalidOperationException("中途データの送信が写しにありません。");
        if (row.Id != latest.Id.Value)
        {
            return false;
        }

        if (snapshot.DeletionStatus(row) is { } deletion)
        {
            return deletion == Outcomes.Deleted;
        }

        return snapshot.StateOf(row) is Outcomes.Rejected or Outcomes.AuthFailure or Outcomes.OtherTerminalInUse or Outcomes.NotDelivered or Outcomes.NotFound
                or Outcomes.FoundDifferent
            && await ContentsChangedAsync(row, encounter, ct);
    }

    /// <summary>送信の写し（記録の数・送った明細の処方と病名の版の集まり）と今の中身が違うか（12.3 の3 と同じ比べ。写しのない古い行は変わったと読まない）。</summary>
    private async Task<bool> ContentsChangedAsync(SnapSubmission? sent, EncounterId encounter, CancellationToken ct)
    {
        if (sent is null)
        {
            return false;
        }

        var records = await facts.GetAsync(encounter, ct);
        var prescriptions = await prescriptionFacts.GetAsync(encounter, ct);
        if ((sent.RecordChangeCount is int count && count != records.ChangeCount)
            || !sent.DrugVersions.ToHashSet().SetEquals(prescriptions.CurrentVersions.Select(v => v.Value)))
        {
            return true;
        }

        // 病名はその受付で確定した版の集まり（ListAsync）と比べる。IsCurrent は比べない（billing-link-m3.md 12.8）。
        if (!sent.DiseaseVersions.ToHashSet().SetEquals((await diseases.ListAsync(encounter, ct)).Select(d => d.VersionId.Value)))
        {
            return true;
        }

        // 検査・栄養指導は送った明細の版の集まりと今の集まりを比べる（billing-medical-data.md 12.7。件数 NULL の古い行は比べない）。
        if (sent.LabVersions is { } sentLabs)
        {
            var labs = (await labOrders.GetFactsManyAsync([encounter], ct)).GetValueOrDefault(encounter) ?? EncounterLabOrderFacts.None;
            if (!sentLabs.ToHashSet().SetEquals(labs.CurrentSameDayVersions.Select(v => v.Value)))
            {
                return true;
            }
        }

        if (sent.NutritionVersions is { } sentNutrition)
        {
            var nutrition = (await nutritionFacts.GetEncounterFactsManyAsync([encounter], ct)).GetValueOrDefault(encounter) ?? EncounterNutritionRecordFacts.None;
            if (!sentNutrition.ToHashSet().SetEquals(nutrition.CurrentVersions.Select(v => v.Value)))
            {
                return true;
            }
        }

        return false;
    }

    private static IResult VisitCancellationUnsettled() =>
        BillingOperations.Problem(StatusCodes.Status409Conflict, "visit-cancellation-unsettled",
            "レセコンの受付の取消の結果を待っているか、結果が分かりません。先に取消の照会をしてください");

    // ---- 下見（6.1 の GET） ----

    /// <summary>
    /// 下見（6.1）。処方・病名・検査・栄養指導の事実を返すので、ほかの患者の読みと同じ共通の確かめ（受付が今日か・<paramref name="accessReason"/>）を通し、
    /// 閲覧の記録を残してから返す（REQ-702 の1〜3。#1039）。記録を書けなければ中身も返さない。
    /// </summary>
    public async Task<IResult> PreviewAsync(EncounterId encounterId, string? accessReason, CancellationToken ct)
    {
        var summary = await encounters.GetAsync(encounterId, ct);
        if (summary is null)
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        var hasVisitToday = summary.ServiceDate == await ledger.TodayAsync(ct) && summary.Status != EncounterStatus.Cancelled;
        switch (await access.OpenAsync(summary.PatientId, hasVisitToday, accessReason, new AuditTarget(AuditTargetType.Encounter, AuditTargetId.From(encounterId.Value)), ct))
        {
            case PatientOpenDecision.ReasonRequired: // 拒否の記録は書かれ、トランザクションは取り消されている
                return BillingOperations.Problem(StatusCodes.Status403Forbidden, "access-reason-required", "開く理由を選んでください");
            case PatientOpenDecision.InvalidReason:
                await unitOfWork.RollbackAsync(ct);
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["accessReason"] = ["開く理由の指定が正しくありません"] });
            default:
                break;
        }

        var plan = await PlanAsync(summary.PatientId, summary, encounterId, ct);
        await unitOfWork.CommitAsync(ct); // 書くのは閲覧の記録だけ
        return Results.Ok(new
        {
            patientId = summary.PatientId.Value,
            encounterId = encounterId.Value,
            externalPatientNumber = plan.Link?.Number.Value,
            serviceDate = plan.Link?.ServiceDate,
            departmentCode = plan.Link?.ReceiptDepartmentCode,
            owner = plan.Link?.Owner,
            contentsVersion = ContentsOf(encounterId, summary.PatientId, plan)?.Value, // 窓で見た内容の印（6.1a。止まる理由があれば null）
            drugs = plan.Drugs.Select(d => DrugJson(d)).ToList(),
            diseases = plan.Diseases.Zip(plan.DiseaseSources, DiseaseJson).ToList(),
            labs = plan.Labs.Select(l => new
            {
                itemNo = l.ItemNo,
                labOrderId = l.LabOrderId.Value,
                versionId = l.LabOrderVersionId.Value,
                orderItemNo = l.OrderItemNo,
                testCode = l.LabTestCode.Value,
                testName = l.TestName,
                claimCode = l.LabTestClaimCode.Value,
                destination = LabDestinationCodes.Of(l.Destination),
            }).ToList(),

            // 栄養指導は実施の事実だけ（REQ-701。中身・記録の ID は返さない）。
            nutrition = plan.Nutrition.Select(n => new
            {
                itemNo = n.ItemNo,
                guidedAt = n.GuidedAt,
                guidanceMinutes = n.GuidanceMinutes,
                guidanceForm = GuidanceFormCodes.Of(n.Form),
                requested = n.Request is not null,
                recordedBy = n.RecordedBy.Value,
                recordedByName = plan.StaffNames.TryGetValue(n.RecordedBy, out var name) ? name : null,
                versionNumber = n.VersionNumber,
            }).ToList(),

            // 前の受付で出て、この受付に当たる検査（送らない。採ったならレセコンで入れる。ADR-0058 の決定1）。
            labsNotSent = plan.LabsNotSent.Select(d => new
            {
                labOrderId = d.LabOrderId.Value,
                orderedOn = d.OrderedOn,
                orderedBy = d.OrderedBy.Value,
                orderedByName = plan.StaffNames.TryGetValue(d.OrderedBy, out var name) ? name : null,
                testNames = d.TestNames,
            }).ToList(),
            nutritionRequestsAwaitingRecord = plan.NutritionRequestsAwaitingRecord,
            blockers = plan.Blockers,
        });
    }

    private static string? DoseUnitOf(LineDose dose) => dose switch { UniformDose u => u.Quantity.Unit.Value, TimedDoses t => t.Unit.Value, _ => null };

    private static object DrugJson(MedicalDrugRow row)
    {
        var item = row.Item;
        return new
        {
            itemNo = item.ItemNo,
            prescriptionId = row.Prescription.Value,
            versionId = row.Version.Value,
            lineNo = row.LineNo,
            drugCode = item.Drug.Value,
            drugName = item.DrugName,
            claimCode = item.ClaimCode.Value,
            mode = item.Dose is TimedDoses ? "per_timing" : "uniform",
            amount = item.Dose is UniformDose u ? u.Quantity.Amount.ToString() : null,
            unit = DoseUnitOf(item.Dose),
            unitLabel = row.UnitLabel, // 画面に出す名前（符号は画面に出さない）
            per = item.Dose is UniformDose u3 ? DoseCodes.Of(u3.Quantity.Per) : "once",
            timings = item.Dose is TimedDoses t2 ? t2.Doses.Select(d => new { timing = DoseCodes.Of(d.Timing), amount = d.Amount.ToString() }).ToList() : null,
            usageCode = item.Usage.Value,
            usageName = row.UsageName,
            timesPerDay = item.TimesPerDay,
            durationKind = item.DurationKind,
            durationValue = item.DurationValue,
            conversions = row.Conversions,
        };
    }

    /// <summary>
    /// 下見の病名の1行（BL-4b）。送る値（傷病名コード・修飾語コード・開始日・疑い・主病・転帰）に、確かめるための名前と、未コード化かどうか（<c>coded</c>。
    /// diseases.md 7.2：マスタにない病名を知らせる）、版の変わり方（<c>changeKind</c>。訂正の版は、前に送った病名がレセコンに残りうることを示すため。diseases.md 12節の未決7）を添える。
    /// </summary>
    private static object DiseaseJson(MedicalDiseaseRow row, FinalizedDiseaseForBilling source)
    {
        var item = row.Item;
        return new
        {
            itemNo = item.ItemNo,
            diseaseId = row.Disease.Value,
            versionId = row.Version.Value,
            versionNumber = source.VersionNumber,
            changeKind = source.ChangeKind switch
            {
                DiseaseChangeKind.Added => "added",
                DiseaseChangeKind.Outcome => "outcome",
                DiseaseChangeKind.Updated => "updated",
                _ => "corrected",
            },
            claimCode = item.ClaimCode.Value,
            coded = source.Name is CodedDiseaseName,
            name = source.Name switch
            {
                CodedDiseaseName coded => coded.Name,
                UncodedDiseaseName uncoded => uncoded.Name,
                _ => null,
            },
            modifiers = source.Modifiers.Select(m => new { claimCode = m.ClaimCode.Value, name = m.Name, position = m.Position == ModifierPosition.Prefix ? "prefix" : "suffix" }).ToList(),
            startedOn = item.StartedOn,
            suspected = item.Suspected,
            primary = item.Primary,
            outcome = DiseaseOutcomeCodes.Of(item.Outcome.Outcome),
            outcomeOn = item.Outcome.On,
        };
    }

    // ---- 照会と送り直し（6.2・6.4） ----

    internal async Task<IResult> RetryAsync(BillingSubmissionId submissionId, JsonElement body, string mode, PreSendList? preList, CancellationToken ct)
    {
        var inquiry = mode == AttemptModes.Inquire;

        // 1. 送信の行を読む。本文の患者・受付が送信と違えば 409（何も書かず、相手に照会しない）。
        var submission = await medical.FindAsync(submissionId, ct);
        if (submission is null)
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

        if (submission.Patient != patient.Value || submission.Encounter != encounter.Value)
        {
            return await RollbackAsync(BillingOperations.ContextMismatch(), ct);
        }

        // 2. 受付の行をロックする。
        var locked = await progress.LockAsync(submission.Encounter, ct) ?? throw new InvalidOperationException("送信の受付が見えなくなりました。");
        var summary = await encounters.GetAsync(submission.Encounter, ct) ?? throw new InvalidOperationException("送信の受付が見えなくなりました。");

        // 受付の患者が送信の行の患者と違えば 409（何も書かない。billing-automation.md 6.1 の表・BL8-19。職員の操作にも同じ確かめを掛ける）。
        if (summary.PatientId != submission.Patient)
        {
            return await RollbackAsync(BillingOperations.ContextMismatch(), ct);
        }

        // 2b. 背景の処理の自動の送り直しは、前提をロックの後に確かめ直し、変わっていれば何も書かずに手を引く（billing-automation.md 6.3・7.2）。
        if (await BillingOperations.PreconditionChangedAsync(ledger, actors, submissionId, SubmissionKinds.MedicalData, submission.Encounter, ct))
        {
            return await RollbackAsync(BillingOperations.PreconditionChanged(), ct);
        }

        // 3. 同じ鍵の試行：同じ種類の操作なら今の状態、違えば 409。
        var keyed = await ledger.FindAttemptByKeyAsync(submissionId, key, ct);
        if (keyed is not null)
        {
            var sameOperation = inquiry ? keyed.Mode == AttemptModes.Inquire : keyed.Mode == AttemptModes.Send && keyed.Number > 1;
            return sameOperation
                ? await StateAfterAttemptAsync(summary, keyed.Id, ct)
                : await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "attempt-key-reused", "この操作の識別子は既に別の操作で使われています"), ct);
        }

        // 3a. 入り直しの後の結び付けの鍵を、送信の行の鍵と比べる（照会・送り直しの鍵は送信の行の値）。
        if (!await VisitLinkStillMatchesAsync(submission, ct))
        {
            return await RollbackAsync(VisitLinkChanged(), ct);
        }

        // 3b. レセコンの受付を取り消した受付には送らない（12.6）。最大の世代でない送信は照会・送り直しをしない（12.4。前の世代を送り直すと二重になる）。
        var snapshot = await snapshots.ReadAsync(submission.Encounter, ct);
        if (snapshot.ReceiptVisitCancelled)
        {
            return await RollbackAsync(BillingOperations.ReceiptVisitCancelled(), ct);
        }

        if (snapshot.LatestMedicalData?.Id != submissionId.Value)
        {
            return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "not-latest-generation",
                "この中途データの送信は最新の世代ではありません。画面を開き直してください"), ct);
        }

        // 4. 今の状態で、進めるかを決める。
        var state = await ReadStateAsync(summary, ct);
        // 中途データの照会は、相手にない・届かなかった後も止めない（送り直しの前に、相手にあるかを確かめるだけで中身を送らない。billing-link-m3.md 12.4）。
        var refusal = inquiry
            ? (state.View.Status == BillingLinkStatus.NotSubmitted && state.View.PreviousAttemptNotDelivered ? null : BillingOperations.InquiryRefusal(state.View))
            : BillingOperations.ResendRefusal(state.View);
        if (refusal is { } problem)
        {
            return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, problem.Code, problem.Title, state), ct);
        }

        // 4e. 時間切れの送信の直後は照会しない（orca-adapter.md 5節、HZ-107）。何も書かず、部品も呼ばない。
        if (inquiry && state.Wait is { } wait)
        {
            return await RollbackAsync(BillingOperations.TooEarly(wait, state), ct);
        }

        // 4d. レセコンの受付の取消の結果を待つ間・結果が分からない間は、送り直しもしない（最初の送信の手順1a と同じ。12.6・12.13 の8。#1382、HZ-107）。
        // 4b より先に答える（4b の案内する新しい世代も、手順1a で断られる）。手順4 より後に置く（ほかの職員が送って受理・不明・送信中なら、そちらを答える。
        // 画面が「1つも送っていません」と書かないため）。4a の後の入り直しでも必ず通る。照会は中身を送らないので止めない。
        if (!inquiry && snapshot.CancellationUnsettled)
        {
            return await RollbackAsync(VisitCancellationUnsettled(), ct);
        }

        // 4b. 同じ世代の送り直しは明細をそのまま送るので、送った後に中身（記録の数・処方の版の集まり）が変わっていれば送らない（12.4。HZ-111）。照会は止めない。
        if (!inquiry && await ContentsChangedAsync(snapshot.LatestMedicalData, submission.Encounter, ct))
        {
            return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "source-changed-since-submission",
                "送った後に記録・処方が変わりました。同じ中身では送り直せません。新しい世代で送り直してください", state), ct);
        }

        // 4c. 送り直しも、最初の送信と同じ止まる理由（訂正の下書き・患者番号の対応の変更など）で止める（#1039 の2）。下書きは今の確定版を変えないので 4b では止まらず、
        // 誤りと分かった訂正前の処方がレセコンに届く（prescriptions.md 15.8 の0、HZ-111）。4a の後の入り直しでも必ず通る。照会は中身を送らないので止めない（6.2）。
        if (!inquiry)
        {
            if (locked.Status == EncounterStatus.Cancelled)
            {
                return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "encounter-cancelled", "取り消された受付です"), ct);
            }

            if ((await PlanAsync(submission.Patient, summary, submission.Encounter, ct)).Problem is { } stop)
            {
                return await RollbackAsync(stop, ct);
            }
        }

        // 4a. 送り直しの送る前の確かめ（6.1 の手順7a と同じ）。
        if (!inquiry)
        {
            if (preList is null)
            {
                await unitOfWork.RollbackAsync(ct);
                var listed = await invoker.ListMedicalDataAsync(new ReceiptMedicalDataQuery(tenant.Required, submission.Number, submission.ServiceDate, submission.Department));
                return listed is null
                    ? ListUnavailable()
                    : await RetryAsync(submissionId, body, mode,
                        new PreSendList(submission.Number, submission.ServiceDate, submission.Department, listed, await patientCheck.AskAsync(submission.Number)), ct);
            }

            if (!SameKey(preList, submission.Number, submission.ServiceDate, submission.Department))
            {
                return await RollbackAsync(VisitLinkChanged(), ct);
            }

            // 送る番号の患者が、この受付の患者か（orca-adapter.md 4.2、HZ-106）。
            if (await patientCheck.PreSendRefusalAsync(preList.Patient, submission.Patient, submission.Encounter, ct) is { } otherPatient)
            {
                return otherPatient;
            }

            if (await ForeignCountAsync(preList, submission.Number, submission.ServiceDate, submission.Department, null, ct) is int foreign and > 0)
            {
                BillingLinkLog.ReceiptVisitExistsElsewhere(logger, submission.Encounter.Value, foreign);
                return await RollbackAsync(MedicalDataExists(foreign), ct);
            }
        }

        // 5. 試行を足し、監査を積んでコミットする。
        var items = inquiry ? [] : await medical.ReadItemsAsync(submissionId, ct);
        var diseaseItems = inquiry ? [] : await medical.ReadDiseaseItemsAsync(submissionId, ct);
        var labItems = inquiry ? [] : await medical.ReadLabItemsAsync(submissionId, ct);
        var nutritionItems = inquiry ? [] : await medical.ReadNutritionItemsAsync(submissionId, ct);
        var started = Stopwatch.GetTimestamp();
        var attempt = await ledger.InsertAttemptAsync(submissionId, mode, key, Actor, ct);
        RecordAttemptStarted(submission.Patient, attempt.Id);
        await unitOfWork.CommitAsync(ct);

        // 6. トランザクションの外で呼ぶ。送り直しは明細の行をそのまま送る（処方を読み直さない）。
        AttemptOutcome outcome;
        if (inquiry)
        {
            var found = await invoker.FindMedicalDataAsync(
                new ReceiptMedicalDataQuery(tenant.Required, submission.Number, submission.ServiceDate, submission.Department), started, submissionId.Value, attempt.Id.Value);
            outcome = found.Outcome == Outcomes.Found ? await CompareAsync(submission, attempt.Id, found.MedicalDataEntries ?? []) : found;
        }
        else
        {
            outcome = await invoker.SubmitMedicalDataAsync(ToSubmission(submission, tenant.Required, attempt.Number, items, diseaseItems, labItems, nutritionItems),
                started, attempt.Id.Value);
        }

        return await FinishAsync(inquiry ? "inquire" : "resend", summary, submission, attempt.Id, mode, outcome);
    }

    /// <summary>
    /// 照会で返った中途データを読む（6.4 の手順2〜4）。ほかの ZERO の送信のものを除き、0件なら not_found、2件以上なら unknown（ambiguous_match）、
    /// 1件なら医師・診療科・登録の時刻を比べる。時刻の窓は「届いたかもしれない試行」の開始から期限と余裕まで。
    /// </summary>
    private async Task<AttemptOutcome> CompareAsync(MedicalSubmission submission, SubmissionAttemptId current, IReadOnlyList<ReceiptMedicalDataEntry> entries)
    {
        // 照会の鍵は送信の行の値（結び付けの付け替えに関わらない。入り直しても変わらない）。返った行の診療科が鍵と違えば比べられない。
        var none = CancellationToken.None;
        var others = await medical.ZeroDataRefsAsync(submission.Id, none);
        var attempts = await medical.SendAttemptsAsync(submission.Id, none);
        await unitOfWork.RollbackAsync(none);
        var remaining = entries.Where(e => !others.Contains(e.Reference.Value)).ToList();
        if (remaining.Count == 0)
        {
            return new AttemptOutcome(Outcomes.NotFound, null, null, null);
        }

        if (remaining.Count > 1)
        {
            return AttemptOutcome.Unknown(UnknownCause.AmbiguousMatch);
        }

        var entry = remaining[0];
        var different = new List<string>();
        if (entry.Physician is not { } physician || physician.Value != submission.Physician.Value)
        {
            different.Add("physician");
        }

        if (entry.Department.Value != submission.Department.Value)
        {
            different.Add("department");
        }

        // 届いたかもしれない試行：結果がない（書く前に止まった）か、unknown で原因が時間切れ・通信・部品の故障・確かめていない警告のもの（6.4）。
        var windows = attempts
            .Where(a => a.Outcome is null || (a.Outcome == Outcomes.Unknown && a.UnknownCause is "timeout" or "transport" or "adapter_fault" or "unrecognized_warning"))
            .Select(a => (Start: a.StartedAt, End: a.StartedAt + options.AttemptDeadline + ClockSkewAllowance))
            .ToList();
        if (entry.RegisteredAt is not { } registeredAt || !windows.Any(w => registeredAt >= w.Start && registeredAt <= w.End))
        {
            different.Add("registered_at");
        }

        _ = current;
        return different.Count == 0
            ? new AttemptOutcome(Outcomes.Found, null, null, null) { ExternalDataRef = entry.Reference.Value }
            : new AttemptOutcome(Outcomes.FoundDifferent, null, null, null) { ExternalDataRef = entry.Reference.Value, DifferentItems = different };
    }

    // ---- 結果の書き込みと「会計待ち」の印（6.6） ----

    private async Task<IResult> FinishAsync(string operation, EncounterSummary summary, MedicalSubmission submission, SubmissionAttemptId attempt, string mode, AttemptOutcome outcome)
    {
        var none = CancellationToken.None;
        try
        {
            _ = await progress.LockAsync(summary.EncounterId, none) ?? throw new InvalidOperationException("送信の受付が見えなくなりました。");
            await ledger.InsertResultAsync(attempt, mode, outcome, none);
            recorder.Record(new AuditEvent(AuditAction.BillingLinkAttemptFinished, AuditOutcome.Succeeded)
            {
                Patient = submission.Patient,
                Target = new AuditTarget(AuditTargetType.SubmissionAttempt, AuditTargetId.From(attempt.Value)),
            });
            await unitOfWork.CommitAsync(none);
            BillingLinkLog.AttemptFinished(logger, operation, submission.Id.Value, attempt.Value, outcome.Outcome, outcome.UnknownCause);
        }
        catch (Exception ex) when (ex is DbException or CommitOutcomeUnknownException or TimeoutException or IOException)
        {
            await RollbackQuietlyAsync();
            BillingLinkLog.ResultNotRecorded(logger, operation, submission.Id.Value, attempt.Value, outcome.Outcome, ex.GetType().Name);
            return BillingOperations.Problem(StatusCodes.Status503ServiceUnavailable, "attempt-result-not-recorded", "結果を記録できませんでした。しばらくしてから状態を読み直してください");
        }

        // 受理（警告つき・照会の一致を含む）で、持ち主が receipt_system なら、結び付けたレセコンの受付に「会計待ち」の印を付ける（別のトランザクション）。
        if (submission.Owner == Owners.ReceiptSystem && outcome.Outcome is Outcomes.Accepted or Outcomes.AcceptedWithWarning or Outcomes.Found)
        {
            await MarkCoreAsync(submission);
        }

        var state = await ReadStateAsync(summary, none);
        await unitOfWork.RollbackAsync(none);
        return Results.Ok(BillingOperations.StateJson(state));
    }

    /// <summary>印を付けて、試みを1行と監査を書く。印が付かなくても中途データの状態は変えない。</summary>
    private async Task MarkCoreAsync(MedicalSubmission submission)
    {
        var none = CancellationToken.None;
        var (outcome, code) = await invoker.MarkAwaitingBillingAsync(new ReceiptVisitMark(tenant.Required, submission.Number, submission.ServiceDate, submission.Visit), submission.Id.Value);
        try
        {
            var markId = await medical.InsertMarkAsync(submission.Id, submission.VisitLinkId, outcome, ReceiptErrorCode.TryParse(code, out _) ? code : null, Actor, none);
            recorder.Record(new AuditEvent(AuditAction.BillingLinkAwaitingBillingMarkTried, AuditOutcome.Succeeded)
            {
                Patient = submission.Patient,
                Target = new AuditTarget(AuditTargetType.AwaitingBillingMark, AuditTargetId.From(markId)),
            });
            await unitOfWork.CommitAsync(none);
        }
        catch (Exception ex) when (ex is DbException or CommitOutcomeUnknownException or TimeoutException or IOException)
        {
            await RollbackQuietlyAsync();
            BillingLinkLog.ResultNotRecorded(logger, "mark", submission.Id.Value, Guid.Empty, outcome, ex.GetType().Name);
        }
    }

    /// <summary>「会計待ち」の印の付け直し（6.6）。</summary>
    public async Task<IResult> RetryMarkAsync(BillingSubmissionId submissionId, JsonElement body, CancellationToken ct)
    {
        // 送信の行を種類を問わず読む（来院の送信の ID なら 409 not-applicable。見えなければ 404）。
        var kind = await ledger.KindOfAsync(submissionId, ct);
        if (kind is null)
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        var input = RequestBody.Read(body, "patientId", "encounterId");
        var patient = BillingOperations.ReadPatientId(input);
        var encounter = BillingOperations.ReadEncounterId(input);
        if (input.ErrorResult() is { } invalid || patient is null || encounter is null)
        {
            return await RollbackAsync(input.ErrorResult()!, ct);
        }

        var submission = kind == SubmissionKinds.MedicalData ? await medical.FindAsync(submissionId, ct) : null;
        var visit = submission is null ? await ledger.FindAsync(submissionId, ct) : null;
        var (rowPatient, rowEncounter) = submission is not null ? (submission.Patient, submission.Encounter)
            : visit is not null ? (visit.Patient, visit.Encounter)
            : throw new InvalidOperationException("送信の行を読めません。");
        if (rowPatient != patient.Value || rowEncounter != encounter.Value)
        {
            return await RollbackAsync(BillingOperations.ContextMismatch(), ct);
        }

        if (submission is null || submission.Owner != Owners.ReceiptSystem)
        {
            return await RollbackAsync(MarkNotApplicable(), ct);
        }

        _ = await progress.LockAsync(submission.Encounter, ct) ?? throw new InvalidOperationException("送信の受付が見えなくなりました。");
        var summary = await encounters.GetAsync(submission.Encounter, ct) ?? throw new InvalidOperationException("送信の受付が見えなくなりました。");
        var state = await ReadStateAsync(summary, ct);
        if (state.View.Status is not (BillingLinkStatus.Accepted or BillingLinkStatus.AcceptedWithWarning))
        {
            return await RollbackAsync(MarkNotApplicable(), ct);
        }

        await unitOfWork.RollbackAsync(ct); // 外への呼び出しの間はロックを持たない
        await MarkCoreAsync(submission);
        var after = await ReadStateAsync(summary, CancellationToken.None);
        await unitOfWork.RollbackAsync(CancellationToken.None);
        return Results.Ok(BillingOperations.StateJson(after));
    }

    // ---- 共通 ----

    private async Task<LedgerState> ReadStateAsync(EncounterSummary summary, CancellationToken ct)
    {
        var state = (await ledger.ReadStatesAsync([summary], SubmissionKinds.MedicalData, ct)).Single();
        return state with { AwaitingBillingMark = state.AwaitingBillingMark ?? "not_tried" };
    }

    private async Task<IResult> StateAfterAttemptAsync(EncounterSummary summary, SubmissionAttemptId? attempt, CancellationToken ct)
    {
        await unitOfWork.RollbackAsync(ct);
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

        var state = await ReadStateAsync(summary, ct);
        await unitOfWork.RollbackAsync(ct);
        return Results.Ok(BillingOperations.StateJson(state));
    }

    private static ReceiptMedicalDataSubmission ToSubmission(
        MedicalSubmission submission, TenantId tenantId, int attemptNumber, IReadOnlyList<MedicalDataDrugItem> drugs, IReadOnlyList<MedicalDataDiseaseItem> diseaseItems,
        IReadOnlyList<MedicalDataLabItem> labs, IReadOnlyList<MedicalDataNutritionItem> nutrition) =>
        new(tenantId, submission.Id, attemptNumber, submission.Encounter, submission.Number, submission.ServiceDate, submission.Department, submission.Physician,
            submission.Visit, drugs, diseaseItems, labs, nutrition);

    private void RecordAttemptStarted(PatientId patient, SubmissionAttemptId attempt) =>
        recorder.Record(new AuditEvent(AuditAction.BillingLinkAttemptStarted, AuditOutcome.Succeeded)
        {
            Patient = patient,
            Target = new AuditTarget(AuditTargetType.SubmissionAttempt, AuditTargetId.From(attempt.Value)),
        });

    private static IResult VisitLinkMissing() =>
        BillingOperations.Problem(StatusCodes.Status409Conflict, "visit-link-missing",
            "この受付はレセコンの受付に結び付いていません。来院の送信を受理まで進めるか、レセコンの受付を結び付けてから送ってください");

    private static IResult VisitLinkChanged() =>
        BillingOperations.Problem(StatusCodes.Status409Conflict, "visit-link-changed",
            "レセコンの受付の結び付けが変わりました。受付一覧から開き直し、結び付けを確かめてください");

    private static IResult ListUnavailable() =>
        BillingOperations.Problem(StatusCodes.Status503ServiceUnavailable, "receipt-medical-data-list-unavailable",
            "レセコンの中途データの一覧を取得できませんでした。しばらくしてからやり直してください");

    /// <summary>409 receipt-medical-data-exists（件数だけを返す。相手の識別子・患者の情報は返さない）。</summary>
    private static IResult MedicalDataExists(int count) =>
        BillingOperations.Problem(StatusCodes.Status409Conflict, "receipt-medical-data-exists",
            "レセコンの側に、この受付と同じ患者・日・診療科の中途データが既にあります。レセコンで確かめ、要らなければ削除してから送ってください",
            extra: new Dictionary<string, object?> { ["count"] = count });

    private static IResult MarkNotApplicable() =>
        BillingOperations.Problem(StatusCodes.Status409Conflict, "awaiting-billing-mark-not-applicable",
            "この送信には「会計待ち」の印を付けません（レセコンの受付に結び付けた受付の、受理した中途データだけに付けます）");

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
