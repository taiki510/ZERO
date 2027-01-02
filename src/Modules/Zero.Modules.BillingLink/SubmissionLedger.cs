using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Reception;

namespace Zero.Modules.BillingLink;

/// <summary>送信の種類（DB の kind・submission_kind の符号。billing-medical-data.md 4.1・4.2）。</summary>
internal static class SubmissionKinds
{
    public const string VisitRegistration = "visit_registration";
    public const string MedicalData = "medical_data";
    public const string MedicalDataDeletion = "medical_data_deletion";
    public const string VisitCancellation = "visit_cancellation";
}

/// <summary>最後の試行（とその結果）。</summary>
internal sealed record LastAttempt(
    SubmissionAttemptId Id, int Number, string Mode, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt,
    string? Outcome, string? UnknownCause, string? ErrorCode, string? ExternalVisitRef)
{
    /// <summary>相違のときの違う項目（billing-link-m3.md 4.2）。</summary>
    public IReadOnlyList<string>? DifferentItems { get; init; }

    /// <summary>中途データの相手の識別子（billing-medical-data.md 4.2）。</summary>
    public string? ExternalDataRef { get; init; }

    /// <summary>一部だけ登録のとき、相手に残った部分。</summary>
    public IReadOnlyList<string>? PartialRegistered { get; init; }
}

/// <summary>受付の結び付けの行（billing-link-m3.md 4.1）。</summary>
internal sealed record VisitLink(
    Guid Id, EncounterId Encounter, PatientId Patient, ExternalPatientNumber Number, DateOnly ServiceDate, string ReceiptDepartmentCode, string ExternalVisitRef, string Owner);

/// <summary>受付の連携の今の状態（visit-flow.md 7.3 の state）。view は <see cref="BillingStatusRules.Decide"/> の値。</summary>
internal sealed record LedgerState(EncounterId Encounter, BillingSubmissionId? SubmissionId, LastAttempt? Last, DateTimeOffset DbNow, BillingLinkStatusView View)
{
    /// <summary>この受付の結び付けの持ち主（zero・receipt_system）。結び付けがなければ null。</summary>
    public string? LinkOwner { get; init; }

    /// <summary>中途データの状態のときだけ：「会計待ち」の印（marked・failed・not_tried。billing-medical-data.md 6.6）。</summary>
    public string? AwaitingBillingMark { get; init; }

    /// <summary>送信が時間切れになった後、照会を待たせている間だけ（orca-adapter.md 5節）。待ちがなければ null。</summary>
    public InquiryWait? Wait { get; init; }
}

/// <summary>
/// 早すぎる照会を待たせる時間（orca-adapter.md 5節。#1636、HZ-107）：照会できる時刻と、応答を作った時点の残りの秒（端数は切り上げ）。
/// 相手がまだ処理しているかもしれない間の照会は「ない」と答えうるので、その後に登録されると「届いていない」と示したままになる。
/// </summary>
internal sealed record InquiryWait(DateTimeOffset InquirableAt, int Seconds)
{
    /// <summary>応答が返らなかった原因だけ（応答が返っている malformed_response・duplicate_suspected などは待たせない）。</summary>
    private static readonly string[] Unanswered =
    [
        BillingStatusRules.CauseCode(UnknownCause.Timeout), BillingStatusRules.CauseCode(UnknownCause.Transport), BillingStatusRules.CauseCode(UnknownCause.AdapterFault),
    ];

    /// <summary>最後の試行が相手に書く操作（mode = send）で、応答のない「不明」なら、試行の開始 + 待ち時間まで待たせる。DB の時計で比べる。過ぎていれば null。</summary>
    public static InquiryWait? Of(LastAttempt? last, DateTimeOffset dbNow, TimeSpan hold)
    {
        if (last is not { Mode: AttemptModes.Send, Outcome: Outcomes.Unknown, UnknownCause: { } cause } || !Unanswered.Contains(cause))
        {
            return null;
        }

        var at = last.StartedAt + hold;
        return at > dbNow ? new InquiryWait(at, (int)Math.Ceiling((at - dbNow).TotalSeconds)) : null;
    }
}

/// <summary>
/// 送信の行（送った内容）。<paramref name="Links"/> は M3 の行の受付時刻・医師コード・対応の記録（billing-link-m3.md 4.2）。
/// M2.5 の行（physician_link_id が NULL）は null で、照会・送り直しをしない（409 legacy-submission。6.2）。
/// </summary>
internal sealed record SubmissionContent(
    BillingSubmissionId Id, EncounterId Encounter, PatientId Patient, Guid IdempotencyKey, ExternalPatientNumber Number, DateOnly ServiceDate,
    ReceiptDepartmentCode Department, StaffId AttendingPhysician, ReceiptVisitKind VisitKind, int FinalizedRecordCount, SubmissionLinks? Links);

/// <summary>M3 の来院の送信が持つ、受付時刻・医師コード・対応の記録・診療科・持ち主（billing-link-m3.md 4.2）。</summary>
internal sealed record SubmissionLinks(
    TimeOnly VisitTime, ReceiptPhysicianCode Physician, Guid PhysicianLinkId, Guid DepartmentLinkId, DepartmentId DepartmentId, string Owner);

/// <summary>医師・診療科のいまの対応（billing-link-m3.md 4.1）。<paramref name="Key"/> は職員IDか診療科IDの中身。</summary>
internal sealed record CurrentMapping(Guid Key, Guid LinkId, string ReceiptCode, DateTimeOffset LinkedAt, StaffId LinkedBy);

/// <summary>同じ鍵の試行。</summary>
internal sealed record KeyedAttempt(SubmissionAttemptId Id, int Number, string Mode);

/// <summary>同じ来院の鍵の、別の受付の送信。</summary>
internal sealed record SameVisitSubmission(EncounterId Encounter, PatientId Patient);

/// <summary>患者のいまの対応。</summary>
internal sealed record CurrentLink(Guid LinkId, ExternalPatientNumber Number, DateTimeOffset LinkedAt, StaffId LinkedBy, string Verification);

/// <summary>
/// 台帳（docs/specs/visit-flow.md 5.3、billing-link.md 5・6節）の読み書き。どれも作業の単位のトランザクションの中で動き、行単位のセキュリティに加えて
/// 医療機関の条件を明示する。行は SQL で足す（時刻を DB の既定値に任せる。EF のコマンドの誤りのログに SQL と値が出ないようにする）。
/// 受付一覧が頼る口（<see cref="IEncounterBillingStatusSource"/>）を実装する：台帳を読むだけで部品を呼ばない（REQ-501 の7）。
/// </summary>
internal sealed class SubmissionLedger(
    IUnitOfWork unitOfWork, ITenantContext tenant, BillingLinkOptions options, BillingLinkSettingStore settings, EncounterLedgerReader snapshots,
    Zero.Modules.Records.IEncounterRecordFacts recordFacts, Zero.Modules.Orders.IEncounterPrescriptionFacts prescriptionFacts,
    Zero.Modules.Orders.IEncounterDiseasesForBilling diseases, BillingAutomationStore automation,
    Zero.Modules.Orders.IEncounterLabOrdersForBilling labOrders, Zero.Modules.Records.INutritionRecordFacts nutritionFacts)
    : IEncounterBillingStatusSource
{
    private const string StatesSql = """
        WITH enc AS (
          SELECT * FROM unnest(@ids, @patients, @dates, @departments, @departmentIds) AS e(encounter_id, patient_id, service_date, department_code, department_id)
        )
        SELECT e.encounter_id, s.id, a.id, a.attempt_number, a.mode, a.started_at, r.finished_at, r.outcome, r.unknown_cause, r.error_code,
               r.external_visit_ref, now(),
               @kind = 'visit_registration' AND EXISTS (SELECT 1 FROM billing_link.submission o
                       WHERE o.tenant_id = @t AND o.patient_id = e.patient_id AND o.service_date = e.service_date
                         AND (o.department_id = e.department_id OR o.department_code = coalesce(dl.receipt_department_code, e.department_code))
                         AND o.kind = 'visit_registration' AND o.generation = 1
                         AND o.encounter_id <> e.encounter_id),
               r.different_items,
               (SELECT v.owner FROM billing_link.visit_link v WHERE v.tenant_id = @t AND v.encounter_id = e.encounter_id),
               r.external_data_ref, r.partial_registered,
               (SELECT CASE WHEN count(*) = 0 THEN 'not_tried' WHEN bool_or(m.outcome = 'marked') THEN 'marked' ELSE 'failed' END
                FROM billing_link.awaiting_billing_mark m WHERE m.tenant_id = @t AND m.submission_id = s.id)
        FROM enc e
        LEFT JOIN billing_link.department_link_current dl ON dl.tenant_id = @t AND dl.department_id = e.department_id
        LEFT JOIN LATERAL (SELECT s.id FROM billing_link.submission s
                           WHERE s.tenant_id = @t AND s.encounter_id = e.encounter_id AND s.kind = @kind ORDER BY s.generation DESC LIMIT 1) s ON true
        LEFT JOIN LATERAL (SELECT a.id, a.attempt_number, a.mode, a.started_at FROM billing_link.submission_attempt a
                           WHERE a.tenant_id = @t AND a.submission_id = s.id ORDER BY a.attempt_number DESC LIMIT 1) a ON true
        LEFT JOIN billing_link.submission_attempt_result r ON r.tenant_id = @t AND r.attempt_id = a.id
        """;

    private const string SubmissionColumns = """
        id, encounter_id, patient_id, idempotency_key, external_patient_number, service_date, department_code, attending_physician, physician_code,
        visit_kind, finalized_record_count, visit_time, physician_link_id, department_link_id, department_id, owner
        """;

    private TenantId Tenant => tenant.Required;

    public TimeSpan Deadline => options.AttemptDeadline;

    private async Task<NpgsqlCommand> CommandAsync(string sql, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        // CA2100 抑制の理由：sql の呼び出し元は、このクラスの定数・固定の文字列だけ（CommandAsync( を grep で確認）。外からの入力は入らない。値は @t などのパラメータで渡す。
#pragma warning disable CA2100
        var command = new NpgsqlCommand(sql, (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
#pragma warning restore CA2100
        command.Parameters.AddWithValue("t", Tenant.Value);
        return command;
    }

    // ---- 状態（6.4） ----

    public Task<IReadOnlyDictionary<EncounterId, BillingLinkStatusView>> GetStatusesAsync(IReadOnlyCollection<EncounterSummary> encounters, CancellationToken cancellationToken) =>
        GetStatusesAsync(encounters, null, cancellationToken);

    /// <summary>
    /// 受付1つの状態と、「レセコンで直した」の前に職員が見る内容の印（billing-link-m3.md 12.5。#1327）。印は「送った後に変わった」を決めたのと同じ読みの値から作る
    /// （もう一度読んで作ると、画面の表と「変わった」が古いまま、印だけが新しくなりうる。HZ-111）。記録の基準の送信がなければ null。
    /// </summary>
    public async Task<(BillingLinkStatusView View, CorrectionContentsVersion? CorrectionContents)> GetStatusWithCorrectionContentsAsync(EncounterSummary encounter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(encounter);
        var versions = new Dictionary<EncounterId, CorrectionContentsVersion>();
        var view = (await GetStatusesAsync([encounter], versions, ct))[encounter.EncounterId];
        return (view, versions.TryGetValue(encounter.EncounterId, out var version) ? version : null);
    }

    /// <param name="correctionContents">受付ごとの「見た内容の印」を入れる先（画面B だけ）。null なら作らない（受付一覧では、来院だけを送った受付の病名を読まずに済ませる）。</param>
    private async Task<IReadOnlyDictionary<EncounterId, BillingLinkStatusView>> GetStatusesAsync(
        IReadOnlyCollection<EncounterSummary> encounters, Dictionary<EncounterId, CorrectionContentsVersion>? correctionContents, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(encounters);
        var states = await ReadStatesAsync(encounters, cancellationToken);
        if (states.Count == 0)
        {
            return new Dictionary<EncounterId, BillingLinkStatusView>();
        }

        // 中途データの状態は来院の送信の状態と別に決め、別の項目で返す（billing-medical-data.md 6.3。まとめない）。
        var medical = (await ReadStatesAsync(encounters, SubmissionKinds.MedicalData, cancellationToken)).ToDictionary(m => m.Encounter, MedicalView);

        // 形（billing-link-m3-ui.md 10節の2）：送信の行があれば送信の形、なければ結び付けの持ち主、どちらもなければ今の設定で決める（6.1 の順）。
        var owner = await settings.ReadOwnerAsync(cancellationToken);

        // 送った後に変わった印・削除の状態・レセコンの側の受付の取消の示し（billing-link-m3.md 12.3〜12.6。#431）。台帳の写しと、記録・処方の今の事実をまとめて読む。
        var ids = states.Select(s => s.Encounter).ToList();
        var ledgers = await snapshots.ReadAsync(ids, cancellationToken);
        var records = await recordFacts.GetManyAsync(ids, cancellationToken);
        var prescriptions = await prescriptionFacts.GetManyAsync(ids, cancellationToken);
        var diseaseVersions = await DiseaseVersionsAsync(diseases, ledgers.Values, cancellationToken, visitOnly: correctionContents is not null);
        var diseaseCancelledAt = await DiseaseCancelledAtAsync(diseases, ledgers.Values, cancellationToken);

        // 検査・栄養指導の部分（billing-medical-data.md 12.7）。受付ごとに呼ばず、まとめて読む（12.7 の8）。
        var labFacts = await labOrders.GetFactsManyAsync(ids, cancellationToken);
        var nutritionOf = await nutritionFacts.GetEncounterFactsManyAsync(ids, cancellationToken);

        // 削除の後に送り直すものがあるか（prescriptions.md 15.8 の4、billing-medical-data.md 12.8）。画面Bと受付一覧が、削除の確かめ・「直した」の確かめと同じ1つの判定を使う。
        // 値は読むときに決め、台帳に持たない。病名を読むのは、削除が deleted の受付だけ。
        var resendRequired = new Dictionary<EncounterId, bool>();
        foreach (var ledger in ledgers.Values)
        {
            if (ledger.LatestMedicalData is { } deleted && ledger.DeletionStatus(deleted) == Outcomes.Deleted)
            {
                resendRequired[ledger.Encounter] = !EncounterLedger.NothingToResend(
                    deleted, prescriptions[ledger.Encounter], (await diseases.ListAsync(ledger.Encounter, cancellationToken)).Count,
                    await diseases.CancellationsAsync(ledger.Encounter, cancellationToken), labFacts.GetValueOrDefault(ledger.Encounter), nutritionOf.GetValueOrDefault(ledger.Encounter));
            }
        }

        if (correctionContents is not null)
        {
            foreach (var e in encounters.DistinctBy(e => e.EncounterId))
            {
                if (ledgers[e.EncounterId].RecordBasis is { } basis)
                {
                    correctionContents[e.EncounterId] = CorrectionContentsVersion.Of(e.EncounterId, e.PatientId, basis, CorrectionContents.Of(
                        records[e.EncounterId], prescriptions[e.EncounterId], diseaseVersions[e.EncounterId],
                        labFacts.GetValueOrDefault(e.EncounterId) ?? Zero.Modules.Orders.EncounterLabOrderFacts.None,
                        nutritionOf.GetValueOrDefault(e.EncounterId) ?? Zero.Modules.Records.EncounterNutritionRecordFacts.None));
                }
            }
        }

        var statuses = encounters.DistinctBy(e => e.EncounterId).ToDictionary(e => e.EncounterId, e => e.Status);

        // 自動の送り直し・確定と同時の送信の状態（billing-automation.md 9節）。台帳から決め、部品を呼ばない。
        var automationSettings = await settings.ReadAutomationAsync(cancellationToken);
        var busy = (await automation.BusyOfEncountersAsync(ids, cancellationToken)).ToDictionary(b => (b.Encounter, b.Kind));
        var jobs = (await automation.JobsOfEncountersAsync(ids, cancellationToken)).ToDictionary(j => j.Encounter);
        var settlementsOf = await LatestSettlementsAsync(ids, cancellationToken);
        var dbNow = states[0].DbNow;
        BillingAutomaticResend? ResendOf(EncounterId encounter, string kind) =>
            busy.TryGetValue((encounter, kind), out var b) ? AutomaticResendOf(b, automationSettings, dbNow) : null;
        return states.ToDictionary(s => s.Encounter, s =>
        {
            var mode = s.SubmissionId is not null ? BillingLinkMode.Submission
                : s.LinkOwner is not null ? (s.LinkOwner == Owners.ReceiptSystem ? BillingLinkMode.ReceiptVisitLink : BillingLinkMode.Submission)
                : owner == Owners.ReceiptSystem ? BillingLinkMode.ReceiptVisitLink : BillingLinkMode.Submission;
            var ledger = ledgers[s.Encounter];
            var status = statuses[s.Encounter];
            var md = medical[s.Encounter].WithDeletion(ledger.LatestMedicalData is { } latest ? ledger.DeletionStatus(latest) : null,
                    resendRequired.TryGetValue(s.Encounter, out var resend) ? resend : null)
                .WithAutomaticResend(ResendOf(s.Encounter, SubmissionKinds.MedicalData));
            return s.View.WithLink(mode, s.LinkOwner is not null).WithMedicalData(md)
                .WithAutomaticResend(ResendOf(s.Encounter, SubmissionKinds.VisitRegistration))
                .WithAutomaticSend(jobs.TryGetValue(s.Encounter, out var job) ? AutomaticSendOf(job) : null)
                .WithChangedAfterSubmission(ledger.ChangedAfterSubmission(status, records[s.Encounter], prescriptions[s.Encounter], diseaseVersions.GetValueOrDefault(s.Encounter),
                    labFacts.GetValueOrDefault(s.Encounter) ?? Zero.Modules.Orders.EncounterLabOrderFacts.None,
                    nutritionOf.GetValueOrDefault(s.Encounter) ?? Zero.Modules.Records.EncounterNutritionRecordFacts.None, diseaseCancelledAt.GetValueOrDefault(s.Encounter)))
                .WithReceiptVisitCancellation(ledger.ReceiptVisitCancellationNotice(status))
                .WithVisitCancellation(ledger.CancellationStatus)
                .WithSettlement(settlementsOf.GetValueOrDefault(s.Encounter));
        });
    }

    /// <summary>
    /// 受付ごとの最新の会計の結果の照会（billing-link-m3.md 14.9。seq が最大の行）。状態と照会日時だけを読み、金額・伝票番号は読まない（受付一覧に出さない）。
    /// 「会計確定済み」（REQ-502 の3）は、この状態が found であることで、状態として持たない（14.2 の4）。
    /// </summary>
    private async Task<IReadOnlyDictionary<EncounterId, BillingSettlementSummary>> LatestSettlementsAsync(IReadOnlyCollection<EncounterId> ids, CancellationToken ct)
    {
        await using var command = await CommandAsync("""
            SELECT DISTINCT ON (encounter_id) encounter_id, outcome, inquired_at FROM billing_link.settlement_inquiry
            WHERE tenant_id = @t AND encounter_id = ANY(@ids) ORDER BY encounter_id, seq DESC
            """, ct);
        command.Parameters.AddWithValue("ids", ids.Select(i => i.Value).ToArray());
        await using var reader = await command.ExecuteReaderAsync(ct);
        var result = new Dictionary<EncounterId, BillingSettlementSummary>();
        while (await reader.ReadAsync(ct))
        {
            result[EncounterId.From(reader.GetGuid(0))] = new BillingSettlementSummary(reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2));
        }

        return result;
    }

    /// <summary>
    /// 病名の印（12.3）に使う、受付で確定した病名の版の集まり（ListAsync。IsCurrent は比べない。12.8）。処方・病名の基準 M がある受付（中途データがレセコンにある・ありうる）
    /// だけを読む（一覧の受付ごとに読まない。M がなければ病名の部分は比べない）。
    /// </summary>
    /// <param name="visitOnly">M のない受付でも、記録の基準の送信 R があれば読む（「レセコンで直した」の行は、来院だけを送った受付でも病名を写すため。#1327）。</param>
    internal static async Task<IReadOnlyDictionary<EncounterId, IReadOnlyCollection<Guid>>> DiseaseVersionsAsync(
        Zero.Modules.Orders.IEncounterDiseasesForBilling diseases, IEnumerable<EncounterLedger> ledgers, CancellationToken ct, bool visitOnly = false)
    {
        var result = new Dictionary<EncounterId, IReadOnlyCollection<Guid>>();
        foreach (var ledger in ledgers.Where(l => (visitOnly ? l.RecordBasis : l.PrescriptionBasis) is not null))
        {
            result[ledger.Encounter] = (await diseases.ListAsync(ledger.Encounter, ct)).Select(d => d.VersionId.Value).ToList();
        }

        return result;
    }

    /// <summary>
    /// 処方・病名の基準 M がある受付ごとの、その受付で確定した版の病名の取消の時刻の最大（diseases.md 15.7 の1。印の lastChangedAt の候補に足すだけ）。
    /// 取消がなければ載せない。
    /// </summary>
    internal static async Task<IReadOnlyDictionary<EncounterId, DateTimeOffset?>> DiseaseCancelledAtAsync(
        Zero.Modules.Orders.IEncounterDiseasesForBilling diseases, IEnumerable<EncounterLedger> ledgers, CancellationToken ct)
    {
        var result = new Dictionary<EncounterId, DateTimeOffset?>();
        foreach (var ledger in ledgers.Where(l => l.PrescriptionBasis is not null))
        {
            if ((await diseases.CancellationsAsync(ledger.Encounter, ct)).LastCancelledAt is { } at)
            {
                result[ledger.Encounter] = at;
            }
        }

        return result;
    }

    /// <summary>
    /// 自動の送り直しの状態（9節）：止まった記録があれば stopped、回数が0なら off、使い切ったら exhausted、ほかは waiting（次の時機）。
    /// 最後の試行が24時間より前なら、背景の処理は送り直さない（7.1）ので、待っているように見せず stopped（符号 busy-result-too-old）にする。
    /// </summary>
    internal static BillingAutomaticResend AutomaticResendOf(BusySubmission busy, AutomationSettings settings, DateTimeOffset dbNow) =>
        busy.StopCode is { } code ? new("stopped", busy.Used, settings.ResendMax, null, code)
        : settings.ResendMax == 0 ? new("off", busy.Used, 0, null, null)
        : busy.Used >= settings.ResendMax ? new("exhausted", busy.Used, settings.ResendMax, null, null)
        : busy.LastFinishedAt < dbNow - BillingAutomation.BusyResultLifetime ? new("stopped", busy.Used, settings.ResendMax, null, BillingAutomation.BusyResultTooOldCode)
        : new("waiting", busy.Used, settings.ResendMax, busy.LastFinishedAt.AddSeconds(settings.ResendIntervalSeconds), null);

    /// <summary>確定と同時の送信の状態（9節）：終わりがなければ pending。</summary>
    internal static BillingAutomaticSend AutomaticSendOf(AutoSendJob job) => new(job.Outcome ?? "pending", job.BlockedCode, job.BlockedKind);

    /// <summary>中途データの状態の表示（「会計待ち」の印を足す）。</summary>
    internal static BillingLinkStatusView MedicalView(LedgerState state) => state.View.WithAwaitingBillingMark(state.AwaitingBillingMark ?? "not_tried");

    /// <summary>受付の集まりの連携の今の状態を、1回の照会で読む（受付の数だけ往復しない）。</summary>
    public Task<IReadOnlyList<LedgerState>> ReadStatesAsync(IReadOnlyCollection<EncounterSummary> encounters, CancellationToken ct) =>
        ReadStatesAsync(encounters, SubmissionKinds.VisitRegistration, ct);

    /// <summary>送信の種類ごとの今の状態（来院の登録・中途データ。billing-medical-data.md 6.3 の「種類ごとに別に決める」）。</summary>
    public async Task<IReadOnlyList<LedgerState>> ReadStatesAsync(IReadOnlyCollection<EncounterSummary> encounters, string kind, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(encounters);
        var distinct = encounters.DistinctBy(e => e.EncounterId).ToList();
        if (distinct.Count == 0)
        {
            return [];
        }

        await using var command = await CommandAsync(StatesSql, ct);
        command.Parameters.AddWithValue("kind", kind);
        command.Parameters.AddWithValue("ids", distinct.Select(e => e.EncounterId.Value).ToArray());
        command.Parameters.AddWithValue("patients", distinct.Select(e => e.PatientId.Value).ToArray());
        command.Parameters.AddWithValue("dates", distinct.Select(e => e.ServiceDate).ToArray());
        command.Parameters.AddWithValue("departments", distinct.Select(e => e.DepartmentCode).ToArray());
        // 同じ日・同じ診療科の印は、M3 の行では診療科のID（送る符号は対応表の値で ZERO の符号と違う）、M2.5 の行では ZERO の符号で照らす。
        command.Parameters.AddWithValue("departmentIds", distinct.Select(e => e.DepartmentId.Value).ToArray());
        var states = new List<LedgerState>(distinct.Count);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var encounter = EncounterId.From(reader.GetGuid(0));
            BillingSubmissionId? submission = reader.IsDBNull(1) ? null : BillingSubmissionId.From(reader.GetGuid(1));
            LastAttempt? last = reader.IsDBNull(2)
                ? null
                : new LastAttempt(
                    SubmissionAttemptId.From(reader.GetGuid(2)), reader.GetInt32(3), reader.GetString(4), reader.GetFieldValue<DateTimeOffset>(5),
                    reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6), NullableString(reader, 7), NullableString(reader, 8),
                    NullableString(reader, 9), NullableString(reader, 10))
                {
                    DifferentItems = reader.IsDBNull(13) ? null : reader.GetFieldValue<string[]>(13),
                    ExternalDataRef = NullableString(reader, 15),
                    PartialRegistered = reader.IsDBNull(16) ? null : reader.GetFieldValue<string[]>(16),
                };
            var now = reader.GetFieldValue<DateTimeOffset>(11);
            var elsewhere = reader.GetBoolean(12);
            var view = BillingStatusRules.Decide(last?.Mode, last?.Outcome, last?.StartedAt, now, options.AttemptDeadline, submission is null && elsewhere, last?.DifferentItems,
                last?.UnknownCause, last?.ErrorCode, last?.PartialRegistered);
            states.Add(new LedgerState(encounter, submission, last, now, view) 
            {
                LinkOwner = NullableString(reader, 14),
                AwaitingBillingMark = NullableString(reader, 17),
                Wait = InquiryWait.Of(last, now, options.InquiryHold),
            });
        }

        return states;
    }

    public async Task<LedgerState> ReadStateAsync(EncounterSummary encounter, CancellationToken ct) =>
        (await ReadStatesAsync([encounter], ct)).Single();

    /// <summary>受付の試行の一覧（台帳。古い順）。送った内容（患者番号）は読まない。</summary>
    public Task<IReadOnlyList<(BillingSubmissionId Submission, LastAttempt Attempt)>> ReadAttemptsAsync(EncounterId encounter, CancellationToken ct) =>
        ReadAttemptsAsync(encounter, SubmissionKinds.VisitRegistration, ct);

    /// <summary>受付の、ある種類の送信の試行の一覧（古い順。取消・削除の送信の最後の試行を画面Bに返すためにも使う）。</summary>
    public async Task<IReadOnlyList<(BillingSubmissionId Submission, LastAttempt Attempt)>> ReadAttemptsAsync(EncounterId encounter, string kind, CancellationToken ct)
    {
        const string Sql = """
            SELECT s.id, a.id, a.attempt_number, a.mode, a.started_at, r.finished_at, r.outcome, r.unknown_cause, r.error_code, r.external_visit_ref
            FROM billing_link.submission s
            JOIN billing_link.submission_attempt a ON a.tenant_id = s.tenant_id AND a.submission_id = s.id
            LEFT JOIN billing_link.submission_attempt_result r ON r.tenant_id = a.tenant_id AND r.attempt_id = a.id
            WHERE s.tenant_id = @t AND s.encounter_id = @e AND s.kind = @kind
            ORDER BY s.generation, a.attempt_number
            """;
        await using var command = await CommandAsync(Sql, ct);
        command.Parameters.AddWithValue("e", encounter.Value);
        command.Parameters.AddWithValue("kind", kind);
        var rows = new List<(BillingSubmissionId, LastAttempt)>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            rows.Add((BillingSubmissionId.From(reader.GetGuid(0)), new LastAttempt(
                SubmissionAttemptId.From(reader.GetGuid(1)), reader.GetInt32(2), reader.GetString(3), reader.GetFieldValue<DateTimeOffset>(4),
                reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5), NullableString(reader, 6), NullableString(reader, 7),
                NullableString(reader, 8), NullableString(reader, 9))));
        }

        return rows;
    }

    private static string? NullableString(NpgsqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    // ---- 送信の行 ----

    /// <summary>受付の来院の登録の送信（generation 1）。</summary>
    public Task<SubmissionContent?> FindByEncounterAsync(EncounterId encounter, CancellationToken ct) =>
        ReadSubmissionAsync($"SELECT {SubmissionColumns} FROM billing_link.submission WHERE tenant_id = @t AND encounter_id = @x AND kind = 'visit_registration' AND generation = 1", encounter.Value, ct);

    /// <summary>来院の登録の送信の行（中途データの行は <see cref="MedicalDataLedger"/> で読む。種類は先に <see cref="KindOfAsync"/> で分ける）。</summary>
    public Task<SubmissionContent?> FindAsync(BillingSubmissionId id, CancellationToken ct) =>
        ReadSubmissionAsync($"SELECT {SubmissionColumns} FROM billing_link.submission WHERE tenant_id = @t AND id = @x AND kind = 'visit_registration'", id.Value, ct);

    /// <summary>送信の行の種類（行単位のセキュリティの内側。見えなければ null）。</summary>
    public async Task<string?> KindOfAsync(BillingSubmissionId id, CancellationToken ct)
    {
        await using var command = await CommandAsync("SELECT kind FROM billing_link.submission WHERE tenant_id = @t AND id = @x", ct);
        command.Parameters.AddWithValue("x", id.Value);
        return await command.ExecuteScalarAsync(ct) as string;
    }

    private async Task<SubmissionContent?> ReadSubmissionAsync(string sql, Guid key, CancellationToken ct)
    {
        await using var command = await CommandAsync(sql, ct);
        command.Parameters.AddWithValue("x", key);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        // 値は DB の CHECK が形を守っている。読めなければ不具合として止める（値を文言に入れない）。
        var number = ExternalPatientNumber.TryParse(reader.GetString(4), out var n) ? n : throw new InvalidOperationException("送信の行の患者番号の形が誤っています。");
        var department = ReceiptDepartmentCode.TryParse(reader.GetString(6), out var d) ? d : throw new InvalidOperationException("送信の行の診療科の符号の形が誤っています。");
        var visitKind = reader.GetString(9) switch
        {
            "first" => ReceiptVisitKind.First,
            "return" => ReceiptVisitKind.Return,
            _ => throw new InvalidOperationException("送信の行の来院の種類が誤っています。"),
        };
        SubmissionLinks? links = null;
        if (!reader.IsDBNull(12))
        {
            // M3 の行は NOT VALID の CHECK（4.2）が必須の列を守っている。欠けていれば不具合として止める。
            var physician = ReceiptPhysicianCode.TryParse(NullableString(reader, 8), out var p) ? p : throw new InvalidOperationException("送信の行の医師コードの形が誤っています。");
            if (reader.IsDBNull(11) || reader.IsDBNull(13) || reader.IsDBNull(14) || reader.IsDBNull(15))
            {
                throw new InvalidOperationException("M3 の送信の行に必須の列が欠けています。");
            }

            links = new SubmissionLinks(
                reader.GetFieldValue<TimeOnly>(11), physician, reader.GetGuid(12), reader.GetGuid(13), DepartmentId.From(reader.GetGuid(14)), reader.GetString(15));
        }

        return new SubmissionContent(
            BillingSubmissionId.From(reader.GetGuid(0)), EncounterId.From(reader.GetGuid(1)), PatientId.From(reader.GetGuid(2)), reader.GetGuid(3),
            number, reader.GetFieldValue<DateOnly>(5), department, StaffId.From(reader.GetGuid(7)), visitKind, reader.GetInt32(10), links);
    }

    /// <summary>同じ冪等キーの送信が別の受付にあるか。</summary>
    public async Task<bool> KeyUsedElsewhereAsync(Guid idempotencyKey, EncounterId encounter, CancellationToken ct)
    {
        await using var command = await CommandAsync(
            "SELECT EXISTS (SELECT 1 FROM billing_link.submission WHERE tenant_id = @t AND idempotency_key = @k AND encounter_id <> @e)", ct);
        command.Parameters.AddWithValue("k", idempotencyKey);
        command.Parameters.AddWithValue("e", encounter.Value);
        return (bool)(await command.ExecuteScalarAsync(ct))!;
    }

    /// <summary>
    /// 同じ来院の鍵の来院の登録の送信が、別の受付にあるか（visit-flow.md 6.5 の手順5、billing-link-m3.md 6.6 の最後の行）。同じ患者番号・同じ診療日で、
    /// 送る診療科コード（レセコンの鍵）が同じか、ZERO の診療科が同じなら当たる（付け替えの日にどちらか一方だけが当たる形をなくす。受付一覧の印と同じ述語）。
    /// M2.5 の行（department_id が NULL）は診療科コードだけで当たる。
    /// </summary>
    public async Task<SameVisitSubmission?> FindSameVisitElsewhereAsync(
        ExternalPatientNumber number, DateOnly serviceDate, string departmentCode, DepartmentId departmentId, EncounterId encounter, CancellationToken ct)
    {
        await using var command = await CommandAsync("""
            SELECT encounter_id, patient_id FROM billing_link.submission
            WHERE tenant_id = @t AND external_patient_number = @n AND service_date = @d AND (department_code = @c OR department_id = @di)
              AND kind = 'visit_registration' AND generation = 1 AND encounter_id <> @e
            LIMIT 1
            """, ct);
        command.Parameters.AddWithValue("n", number.Value);
        command.Parameters.AddWithValue("d", serviceDate);
        command.Parameters.AddWithValue("c", departmentCode);
        command.Parameters.AddWithValue("di", departmentId.Value);
        command.Parameters.AddWithValue("e", encounter.Value);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? new SameVisitSubmission(EncounterId.From(reader.GetGuid(0)), PatientId.From(reader.GetGuid(1))) : null;
    }

    /// <summary>送信の行を足し、足した行の医療機関（行単位のセキュリティの内側で入った値）を返す。</summary>
    public async Task<TenantId> InsertSubmissionAsync(SubmissionContent content, Guid patientLinkId, BillingActor requestedBy, int recordChangeCount, CancellationToken ct)
    {
        var links = content.Links ?? throw new InvalidOperationException("M3 の来院の送信は受付時刻・医師コード・対応の記録を持ちます。");
        await using var command = await CommandAsync("""
            INSERT INTO billing_link.submission
              (id, tenant_id, encounter_id, patient_id, kind, generation, idempotency_key, requested_by, requested_by_kind, patient_link_id,
               external_patient_number, service_date, department_code, attending_physician, physician_code, visit_kind, finalized_record_count,
               visit_time, physician_link_id, department_link_id, department_id, owner, record_change_count)
            VALUES (@id, @t, @e, @p, 'visit_registration', 1, @k, @by, @byKind, @link, @n, @d, @c, @phys, @pcode, @vk, @count,
                    @vt, @plink, @dlink, @dept, @owner, @changes)
            RETURNING tenant_id
            """, ct);
        command.Parameters.AddWithValue("pcode", links.Physician.Value);
        command.Parameters.AddWithValue("vt", links.VisitTime);
        command.Parameters.AddWithValue("plink", links.PhysicianLinkId);
        command.Parameters.AddWithValue("dlink", links.DepartmentLinkId);
        command.Parameters.AddWithValue("dept", links.DepartmentId.Value);
        command.Parameters.AddWithValue("owner", links.Owner);
        command.Parameters.AddWithValue("id", content.Id.Value);
        command.Parameters.AddWithValue("e", content.Encounter.Value);
        command.Parameters.AddWithValue("p", content.Patient.Value);
        command.Parameters.AddWithValue("k", content.IdempotencyKey);
        command.Parameters.Add(new NpgsqlParameter("by", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = requestedBy.DbStaff });
        command.Parameters.AddWithValue("byKind", requestedBy.Kind);
        command.Parameters.AddWithValue("link", patientLinkId);
        command.Parameters.AddWithValue("n", content.Number.Value);
        command.Parameters.AddWithValue("d", content.ServiceDate);
        command.Parameters.AddWithValue("c", content.Department.Value);
        command.Parameters.AddWithValue("phys", content.AttendingPhysician.Value);
        command.Parameters.AddWithValue("vk", content.VisitKind == ReceiptVisitKind.First ? "first" : "return");
        command.Parameters.AddWithValue("count", content.FinalizedRecordCount);
        command.Parameters.AddWithValue("changes", recordChangeCount); // 送った時点の記録の数の写し（受付のロックの後に読んだ値。12.3）
        return TenantId.From((Guid)(await command.ExecuteScalarAsync(ct))!);
    }

    // ---- 試行と結果 ----

    /// <summary>同じ送信の、同じ操作の鍵の試行。</summary>
    public async Task<KeyedAttempt?> FindAttemptByKeyAsync(BillingSubmissionId submission, Guid attemptKey, CancellationToken ct)
    {
        await using var command = await CommandAsync(
            "SELECT id, attempt_number, mode FROM billing_link.submission_attempt WHERE tenant_id = @t AND submission_id = @s AND attempt_key = @k", ct);
        command.Parameters.AddWithValue("s", submission.Value);
        command.Parameters.AddWithValue("k", attemptKey);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? new KeyedAttempt(SubmissionAttemptId.From(reader.GetGuid(0)), reader.GetInt32(1), reader.GetString(2)) : null;
    }

    /// <summary>
    /// その受付のその種類の最大の世代の送信と、その最後の試行の番号・結果（自動の送り直しの前提の確かめ直し。billing-automation.md 7.2）。送信がなければ null。
    /// </summary>
    public async Task<(BillingSubmissionId Submission, int AttemptNumber, string? Outcome)?> LatestOfKindAsync(EncounterId encounter, string kind, CancellationToken ct)
    {
        await using var command = await CommandAsync("""
            SELECT s.id, a.attempt_number, r.outcome
            FROM billing_link.submission s
            LEFT JOIN LATERAL (SELECT a.id, a.attempt_number FROM billing_link.submission_attempt a
                               WHERE a.tenant_id = @t AND a.submission_id = s.id ORDER BY a.attempt_number DESC LIMIT 1) a ON true
            LEFT JOIN billing_link.submission_attempt_result r ON r.tenant_id = @t AND r.attempt_id = a.id
            WHERE s.tenant_id = @t AND s.encounter_id = @e AND s.kind = @k
            ORDER BY s.generation DESC LIMIT 1
            """, ct);
        command.Parameters.AddWithValue("e", encounter.Value);
        command.Parameters.AddWithValue("k", kind);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? (BillingSubmissionId.From(reader.GetGuid(0)), reader.IsDBNull(1) ? 0 : reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetString(2))
            : null;
    }

    /// <summary>試行を足す（番号は最大 + 1。受付の行のロックの下で呼ぶ）。開始の時刻は DB の clock_timestamp()（billing-link.md 3.4）。</summary>
    public async Task<(SubmissionAttemptId Id, int Number)> InsertAttemptAsync(BillingSubmissionId submission, string mode, Guid attemptKey, BillingActor startedBy, CancellationToken ct)
    {
        var id = SubmissionAttemptId.New();
        await using var command = await CommandAsync("""
            INSERT INTO billing_link.submission_attempt (id, tenant_id, submission_id, attempt_number, mode, attempt_key, started_by, started_by_kind, submission_kind)
            SELECT @id, @t, @s, coalesce(max(attempt_number), 0) + 1, @m, @k, @by, @byKind,
                   (SELECT kind FROM billing_link.submission WHERE tenant_id = @t AND id = @s)
            FROM billing_link.submission_attempt WHERE tenant_id = @t AND submission_id = @s
            RETURNING attempt_number
            """, ct);
        command.Parameters.AddWithValue("id", id.Value);
        command.Parameters.AddWithValue("s", submission.Value);
        command.Parameters.AddWithValue("m", mode);
        command.Parameters.AddWithValue("k", attemptKey);
        command.Parameters.Add(new NpgsqlParameter("by", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = startedBy.DbStaff });
        command.Parameters.AddWithValue("byKind", startedBy.Kind);
        var number = (int)(await command.ExecuteScalarAsync(ct))!;
        return (id, number);
    }

    /// <summary>試行の結果を足す（1つの試行に一つ）。終わりの時刻は DB の now()。</summary>
    public async Task InsertResultAsync(SubmissionAttemptId attempt, string mode, AttemptOutcome outcome, CancellationToken ct)
    {
        await using var command = await CommandAsync("""
            INSERT INTO billing_link.submission_attempt_result
              (attempt_id, tenant_id, mode, outcome, external_visit_ref, error_code, unknown_cause, different_items, submission_kind, external_data_ref, partial_registered)
            VALUES (@a, @t, @m, @o, @r, @c, @u, @items,
                    (SELECT submission_kind FROM billing_link.submission_attempt WHERE tenant_id = @t AND id = @a), @dr, @parts)
            """, ct);
        command.Parameters.Add(new NpgsqlParameter<string?>("dr", outcome.ExternalDataRef) { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        command.Parameters.Add(new NpgsqlParameter<string[]?>("parts", outcome.PartialRegistered?.ToArray()) { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text });
        command.Parameters.Add(new NpgsqlParameter<string[]?>("items", outcome.DifferentItems?.ToArray()) { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text });
        command.Parameters.AddWithValue("a", attempt.Value);
        command.Parameters.AddWithValue("m", mode);
        command.Parameters.AddWithValue("o", outcome.Outcome);
        command.Parameters.Add(new NpgsqlParameter<string?>("r", outcome.ExternalVisitRef) { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        command.Parameters.Add(new NpgsqlParameter<string?>("c", outcome.ErrorCode) { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        command.Parameters.Add(new NpgsqlParameter<string?>("u", outcome.UnknownCause) { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>試行に結果があるか、と DB の今の時刻・試行の開始。</summary>
    public async Task<(bool HasResult, DateTimeOffset StartedAt, DateTimeOffset Now)> AttemptProgressAsync(SubmissionAttemptId attempt, CancellationToken ct)
    {
        await using var command = await CommandAsync("""
            SELECT EXISTS (SELECT 1 FROM billing_link.submission_attempt_result r WHERE r.tenant_id = @t AND r.attempt_id = a.id), a.started_at, now()
            FROM billing_link.submission_attempt a WHERE a.tenant_id = @t AND a.id = @a
            """, ct);
        command.Parameters.AddWithValue("a", attempt.Value);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            throw new InvalidOperationException("試行が見えなくなりました。");
        }

        return (reader.GetBoolean(0), reader.GetFieldValue<DateTimeOffset>(1), reader.GetFieldValue<DateTimeOffset>(2));
    }

    // ---- 受付の結び付け（billing-link-m3.md 4.1・6.1・6.2・6.4。#429） ----

    /// <summary>DB の今日（Asia/Tokyo。受付の診療日と同じ決まり）。</summary>
    public async Task<DateOnly> TodayAsync(CancellationToken ct)
    {
        await using var command = await CommandAsync("SELECT (now() AT TIME ZONE 'Asia/Tokyo')::date", ct);
        await using var reader = await command.ExecuteReaderAsync(ct);
        _ = await reader.ReadAsync(ct);
        return reader.GetFieldValue<DateOnly>(0);
    }

    private const string VisitLinkColumns =
        "id, encounter_id, patient_id, external_patient_number, service_date, receipt_department_code, external_visit_ref, owner";

    /// <summary>その受付に結び付けがあるか（owner で絞らない。6.1 の「その受付に visit_link の行が1つでもあれば止める」）。</summary>
    public async Task<bool> HasVisitLinkAsync(EncounterId encounter, CancellationToken ct)
    {
        await using var command = await CommandAsync("SELECT EXISTS (SELECT 1 FROM billing_link.visit_link WHERE tenant_id = @t AND encounter_id = @e)", ct);
        command.Parameters.AddWithValue("e", encounter.Value);
        return (bool)(await command.ExecuteScalarAsync(ct))!;
    }

    /// <summary>
    /// その受付に、この送信の受理・一致した照会で足したもの以外の結び付けがあるか（送り直し・照会の止める条件。billing-link-m3.md 6.1）。
    /// owner では絞らない。この送信自身の結び付け（受理の後）は数えず、受理の後の照会・送り直しは今のとおり状態で断る（already-accepted など）。
    /// </summary>
    public async Task<bool> HasOtherVisitLinkAsync(EncounterId encounter, BillingSubmissionId submission, CancellationToken ct)
    {
        await using var command = await CommandAsync("""
            SELECT EXISTS (
              SELECT 1 FROM billing_link.visit_link v
              WHERE v.tenant_id = @t AND v.encounter_id = @e
                AND (v.source_attempt_id IS NULL OR NOT EXISTS (
                  SELECT 1 FROM billing_link.submission_attempt a WHERE a.tenant_id = @t AND a.id = v.source_attempt_id AND a.submission_id = @s)))
            """, ct);
        command.Parameters.AddWithValue("e", encounter.Value);
        command.Parameters.AddWithValue("s", submission.Value);
        return (bool)(await command.ExecuteScalarAsync(ct))!;
    }

    /// <summary>その受付の結び付け（なければ null）。</summary>
    public Task<VisitLink?> FindVisitLinkOfEncounterAsync(EncounterId encounter, CancellationToken ct) =>
        ReadVisitLinkAsync($"SELECT {VisitLinkColumns} FROM billing_link.visit_link WHERE tenant_id = @t AND encounter_id = @x", encounter.Value, null, ct);

    /// <summary>そのレセコンの受付（診療日と識別子）の結び付け（なければ null）。</summary>
    public Task<VisitLink?> FindVisitLinkOfReceiptVisitAsync(DateOnly serviceDate, ExternalVisitRef visitRef, CancellationToken ct) =>
        ReadVisitLinkAsync($"SELECT {VisitLinkColumns} FROM billing_link.visit_link WHERE tenant_id = @t AND service_date = @x AND external_visit_ref = @r", serviceDate, visitRef.Value, ct);

    private async Task<VisitLink?> ReadVisitLinkAsync(string sql, object key, string? visitRef, CancellationToken ct)
    {
        await using var command = await CommandAsync(sql, ct);
        command.Parameters.AddWithValue("x", key);
        if (visitRef is not null)
        {
            command.Parameters.AddWithValue("r", visitRef);
        }

        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        var number = ExternalPatientNumber.TryParse(reader.GetString(3), out var n) ? n : throw new InvalidOperationException("結び付けの行の患者番号の形が誤っています。");
        return new VisitLink(reader.GetGuid(0), EncounterId.From(reader.GetGuid(1)), PatientId.From(reader.GetGuid(2)), number, reader.GetFieldValue<DateOnly>(4),
            reader.GetString(5), reader.GetString(6), reader.GetString(7));
    }

    /// <summary>その日の結び付けの識別子と持ち主（一覧の「結び付いた受付」と、送る前の確かめの「数えない受付」のため）。</summary>
    public async Task<IReadOnlyDictionary<string, (EncounterId Encounter, PatientId Patient, string Owner)>> VisitLinksOfDayAsync(DateOnly serviceDate, CancellationToken ct)
    {
        await using var command = await CommandAsync(
            "SELECT external_visit_ref, encounter_id, patient_id, owner FROM billing_link.visit_link WHERE tenant_id = @t AND service_date = @d", ct);
        command.Parameters.AddWithValue("d", serviceDate);
        var result = new Dictionary<string, (EncounterId, PatientId, string)>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result[reader.GetString(0)] = (EncounterId.From(reader.GetGuid(1)), PatientId.From(reader.GetGuid(2)), reader.GetString(3));
        }

        return result;
    }

    /// <summary>その受付に来院の登録の送信の行があるか（どの状態でも、owner が何でも、M2.5 の行も。6.4 の手順3）。</summary>
    public async Task<bool> HasVisitRegistrationAsync(EncounterId encounter, CancellationToken ct)
    {
        await using var command = await CommandAsync(
            "SELECT EXISTS (SELECT 1 FROM billing_link.submission WHERE tenant_id = @t AND encounter_id = @e AND kind = 'visit_registration')", ct);
        command.Parameters.AddWithValue("e", encounter.Value);
        return (bool)(await command.ExecuteScalarAsync(ct))!;
    }

    /// <summary>受付の集まりのうち、来院の登録の送信の行（どの状態でも）か結び付けがある受付（一覧の結び付けの候補から外す。billing-link-m3-ui.md 10節の1）。</summary>
    public async Task<(IReadOnlySet<EncounterId> Submitted, IReadOnlySet<EncounterId> Linked)> SubmittedOrLinkedAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken ct)
    {
        var submitted = new HashSet<EncounterId>();
        var linked = new HashSet<EncounterId>();
        if (encounters.Count == 0)
        {
            return (submitted, linked);
        }

        await using var command = await CommandAsync("""
            SELECT encounter_id, 's' FROM billing_link.submission WHERE tenant_id = @t AND encounter_id = ANY(@e) AND kind = 'visit_registration'
            UNION
            SELECT encounter_id, 'l' FROM billing_link.visit_link WHERE tenant_id = @t AND encounter_id = ANY(@e)
            """, ct);
        command.Parameters.AddWithValue("e", encounters.Select(e => e.Value).ToArray());
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            (reader.GetString(1) == "s" ? submitted : linked).Add(EncounterId.From(reader.GetGuid(0)));
        }

        return (submitted, linked);
    }

    /// <summary>レセコンの診療科コード・医師コードのいまの対応（一覧の表示のため。billing-link-m3-ui.md 3節の列）。</summary>
    public async Task<(IReadOnlyDictionary<string, DepartmentId> Departments, IReadOnlyDictionary<string, StaffId> Physicians)> CurrentCodeLinksAsync(CancellationToken ct)
    {
        var departments = new Dictionary<string, DepartmentId>(StringComparer.Ordinal);
        var physicians = new Dictionary<string, StaffId>(StringComparer.Ordinal);
        await using var command = await CommandAsync("""
            SELECT 'd', receipt_department_code, department_id FROM billing_link.department_link_current WHERE tenant_id = @t
            UNION ALL
            SELECT 'p', receipt_physician_code, staff_id FROM billing_link.physician_link_current WHERE tenant_id = @t
            """, ct);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (reader.GetString(0) == "d")
            {
                departments[reader.GetString(1)] = DepartmentId.From(reader.GetGuid(2));
            }
            else
            {
                physicians[reader.GetString(1)] = StaffId.From(reader.GetGuid(2));
            }
        }

        return (departments, physicians);
    }

    /// <summary>同じ送信の前の試行で、相違として見つかった相手の受付の識別子（最も新しいもの。照会の KnownRef。6.6）。</summary>
    public async Task<string?> LatestDifferentRefAsync(BillingSubmissionId submission, CancellationToken ct)
    {
        await using var command = await CommandAsync("""
            SELECT r.external_visit_ref FROM billing_link.submission_attempt a
            JOIN billing_link.submission_attempt_result r ON r.tenant_id = a.tenant_id AND r.attempt_id = a.id
            WHERE a.tenant_id = @t AND a.submission_id = @s AND r.outcome = 'found_different'
            ORDER BY a.attempt_number DESC LIMIT 1
            """, ct);
        command.Parameters.AddWithValue("s", submission.Value);
        return await command.ExecuteScalarAsync(ct) as string;
    }

    /// <summary>
    /// owner = zero の結び付けを足す（受理か一致した照会の結果と同じトランザクション。billing-link-m3.md 4.1）。患者・患者の対応・診療日・診療科は送信の行の値。
    /// </summary>
    public async Task InsertZeroVisitLinkAsync(BillingSubmissionId submission, SubmissionAttemptId attempt, string externalVisitRef, BillingActor linkedBy, CancellationToken ct)
    {
        await using var command = await CommandAsync("""
            INSERT INTO billing_link.visit_link (id, tenant_id, encounter_id, patient_id, patient_link_id, external_patient_number, service_date,
              receipt_department_code, external_visit_ref, owner, source_attempt_id, source_attempt_kind, linked_by, linked_by_kind)
            SELECT @id, s.tenant_id, s.encounter_id, s.patient_id, s.patient_link_id, s.external_patient_number, s.service_date, s.department_code, @r, 'zero', @a,
                   'visit_registration', @by, @byKind
            FROM billing_link.submission s WHERE s.tenant_id = @t AND s.id = @s AND s.kind = 'visit_registration'
            """, ct);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("r", externalVisitRef);
        command.Parameters.AddWithValue("a", attempt.Value);
        command.Parameters.Add(new NpgsqlParameter("by", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = linkedBy.DbStaff });
        command.Parameters.AddWithValue("byKind", linkedBy.Kind);
        command.Parameters.AddWithValue("s", submission.Value);
        if (await command.ExecuteNonQueryAsync(ct) != 1)
        {
            throw new InvalidOperationException("結び付けを足せませんでした。");
        }
    }

    /// <summary>owner = receipt_system の結び付けを足す（6.4 の結び付け・作る）。返すのは足した行のID。</summary>
    public async Task<Guid> InsertReceiptSystemVisitLinkAsync(
        EncounterId encounter, PatientId patient, Guid patientLinkId, ExternalPatientNumber number, DateOnly serviceDate, ReceiptDepartmentCode department,
        ExternalVisitRef visitRef, StaffId linkedBy, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        await using var command = await CommandAsync("""
            INSERT INTO billing_link.visit_link (id, tenant_id, encounter_id, patient_id, patient_link_id, external_patient_number, service_date,
              receipt_department_code, external_visit_ref, owner, source_attempt_id, linked_by, linked_by_kind)
            VALUES (@id, @t, @e, @p, @l, @n, @d, @c, @r, 'receipt_system', NULL, @by, 'staff')
            """, ct);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("e", encounter.Value);
        command.Parameters.AddWithValue("p", patient.Value);
        command.Parameters.AddWithValue("l", patientLinkId);
        command.Parameters.AddWithValue("n", number.Value);
        command.Parameters.AddWithValue("d", serviceDate);
        command.Parameters.AddWithValue("c", department.Value);
        command.Parameters.AddWithValue("r", visitRef.Value);
        command.Parameters.AddWithValue("by", linkedBy.Value);
        await command.ExecuteNonQueryAsync(ct);
        return id;
    }

    /// <summary>受付の結び付け（画面B に出す中身。billing-link-m3-ui.md 6.2・10節の2）。なければ null。</summary>
    public async Task<(string ExternalVisitRef, string Owner, DateTimeOffset LinkedAt, StaffId? LinkedBy, string LinkedByKind)?> FindVisitLinkAsync(EncounterId encounter, CancellationToken ct)
    {
        await using var command = await CommandAsync(
            "SELECT external_visit_ref, owner, linked_at, linked_by, linked_by_kind FROM billing_link.visit_link WHERE tenant_id = @t AND encounter_id = @e", ct);
        command.Parameters.AddWithValue("e", encounter.Value);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? (reader.GetString(0), reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2), reader.IsDBNull(3) ? null : StaffId.From(reader.GetGuid(3)), reader.GetString(4))
            : null;
    }

    /// <summary>
    /// レセコンの受付の一覧を見た記録を1行足す（billing-link-m3.md 4.1・6.4）。見た時刻は DB の時計。返すのは足した行のID（監査の対象）。
    /// </summary>
    public async Task<Guid> InsertReceiptVisitListViewAsync(
        DateOnly serviceDate, PatientId? patientFilter, int shownPatientCount, int unmatchedRowCount, StaffId viewedBy, CancellationToken ct)
    {
        var id = Guid.CreateVersion7();
        await using var command = await CommandAsync("""
            INSERT INTO billing_link.receipt_visit_list_view (id, tenant_id, service_date, patient_filter_id, shown_patient_count, unmatched_row_count, viewed_by)
            VALUES (@id, @t, @d, @f, @s, @u, @by)
            """, ct);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("d", serviceDate);
        command.Parameters.Add(new NpgsqlParameter("f", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = patientFilter is { } f ? f.Value : DBNull.Value });
        command.Parameters.AddWithValue("s", shownPatientCount);
        command.Parameters.AddWithValue("u", unmatchedRowCount);
        command.Parameters.AddWithValue("by", viewedBy.Value);
        await command.ExecuteNonQueryAsync(ct);
        return id;
    }

    /// <summary>患者番号のいまの対応（患者と対応の記録）。なければ null。</summary>
    public async Task<(PatientId Patient, Guid LinkId)?> FindPatientByNumberAsync(ExternalPatientNumber number, CancellationToken ct)
    {
        await using var command = await CommandAsync("SELECT patient_id, link_id FROM billing_link.patient_link_current WHERE tenant_id = @t AND external_patient_number = @n", ct);
        command.Parameters.AddWithValue("n", number.Value);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? (PatientId.From(reader.GetGuid(0)), reader.GetGuid(1)) : null;
    }

    /// <summary>患者番号の集まりのいまの対応（一覧のため）。</summary>
    public async Task<IReadOnlyDictionary<string, PatientId>> FindPatientsByNumbersAsync(IReadOnlyCollection<string> numbers, CancellationToken ct)
    {
        await using var command = await CommandAsync("SELECT external_patient_number, patient_id FROM billing_link.patient_link_current WHERE tenant_id = @t AND external_patient_number = ANY(@n)", ct);
        command.Parameters.AddWithValue("n", numbers.ToArray());
        var result = new Dictionary<string, PatientId>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result[reader.GetString(0)] = PatientId.From(reader.GetGuid(1));
        }

        return result;
    }

    /// <summary>レセコンの診療科コードのいまの対応（ZERO の診療科）。なければ null。</summary>
    public async Task<DepartmentId?> FindDepartmentByCodeAsync(ReceiptDepartmentCode code, CancellationToken ct)
    {
        await using var command = await CommandAsync("SELECT department_id FROM billing_link.department_link_current WHERE tenant_id = @t AND receipt_department_code = @c", ct);
        command.Parameters.AddWithValue("c", code.Value);
        return await command.ExecuteScalarAsync(ct) is Guid id ? DepartmentId.From(id) : null;
    }

    /// <summary>レセコンの医師コードのいまの対応（ZERO の職員）。なければ null。</summary>
    public async Task<StaffId?> FindPhysicianByCodeAsync(ReceiptPhysicianCode code, CancellationToken ct)
    {
        await using var command = await CommandAsync("SELECT staff_id FROM billing_link.physician_link_current WHERE tenant_id = @t AND receipt_physician_code = @c", ct);
        command.Parameters.AddWithValue("c", code.Value);
        return await command.ExecuteScalarAsync(ct) is Guid id ? StaffId.From(id) : null;
    }

    // ---- 患者の対応（6.5） ----

    public async Task<CurrentLink?> FindCurrentLinkAsync(PatientId patient, CancellationToken ct)
    {
        await using var command = await CommandAsync("""
            SELECT c.link_id, c.external_patient_number, l.linked_at, l.linked_by, l.verification
            FROM billing_link.patient_link_current c
            JOIN billing_link.patient_link l ON l.tenant_id = c.tenant_id AND l.id = c.link_id
            WHERE c.tenant_id = @t AND c.patient_id = @p
            """, ct);
        command.Parameters.AddWithValue("p", patient.Value);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        var number = ExternalPatientNumber.TryParse(reader.GetString(1), out var n) ? n : throw new InvalidOperationException("対応の行の患者番号の形が誤っています。");
        return new CurrentLink(reader.GetGuid(0), number, reader.GetFieldValue<DateTimeOffset>(2), StaffId.From(reader.GetGuid(3)), reader.GetString(4));
    }

    /// <summary>
    /// 番号のゆるい形（orca-adapter.md 4.3。<see cref="ExternalPatientNumber.LooseForm"/> と同じ決まり）。列の名前は呼ぶ側が固定の文字列で置く（c.external_patient_number）。
    /// </summary>
    internal const string LooseNumberSql = "CASE WHEN c.external_patient_number ~ '^[0-9]+$' THEN coalesce(nullif(ltrim(c.external_patient_number, '0'), ''), '0') ELSE lower(c.external_patient_number) END";

    /// <summary>
    /// その番号が、いまの対応のどれかで使われているか。文字が違っても同じ番号なら使われているとみなす（123 と 0000123。orca-adapter.md 4.3、HZ-106）。
    /// </summary>
    public async Task<bool> NumberInUseAsync(ExternalPatientNumber number, CancellationToken ct)
    {
        await using var command = await CommandAsync(
            "SELECT EXISTS (SELECT 1 FROM billing_link.patient_link_current c WHERE c.tenant_id = @t AND " + LooseNumberSql + " = @n)", ct);
        command.Parameters.AddWithValue("n", ExternalPatientNumber.LooseForm(number.Value));
        return (bool)(await command.ExecuteScalarAsync(ct))!;
    }

    /// <summary>
    /// 医療機関の患者番号の対応づけを1件ずつにする勧告ロック。書き方の違う同じ番号（123 と 0000123）は DB の一意の制約では止まらないので、
    /// 使われていないことを確かめてから足すまでを、ほかの対応づけと重ねない（orca-adapter.md 4.3、OR-07）。トランザクションの終わりに外れる。
    /// </summary>
    public async Task LockPatientLinksAsync(CancellationToken ct)
    {
        await using var command = await CommandAsync("SELECT pg_advisory_xact_lock(hashtextextended('billing_link.patient_link:' || @t::text, 0))", ct);
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// 書き方の違う同じ番号に2人以上が対応づいている、いまの対応のすべて（orca-adapter.md 4.4）。組の鍵（ゆるい形）は並べるためだけに使い、応答に出さない。
    /// </summary>
    public async Task<IReadOnlyList<OverlappingLink>> ListOverlappingLinksAsync(CancellationToken ct)
    {
        await using var command = await CommandAsync("""
            SELECT n, link_id, patient_id, linked_at FROM (
              SELECT x.*, count(*) OVER (PARTITION BY x.n) AS members FROM (
                SELECT
            """ + " " + LooseNumberSql + " AS n, " + """
                       c.link_id, c.patient_id, l.linked_at
                FROM billing_link.patient_link_current c
                JOIN billing_link.patient_link l ON l.tenant_id = c.tenant_id AND l.id = c.link_id
                WHERE c.tenant_id = @t) x) y
            WHERE members > 1
            """, ct);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<OverlappingLink>();
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new OverlappingLink(reader.GetString(0), reader.GetGuid(1), PatientId.From(reader.GetGuid(2)), reader.GetFieldValue<DateTimeOffset>(3)));
        }

        return rows;
    }

    /// <summary>
    /// 対応の記録といまの対応を足す（付け替えなし）。<paramref name="verification"/> は対応づけたときに相手の患者と照らしたか（orca-adapter.md 4.1・4.6）。返すのは対応の記録のID。
    /// </summary>
    public async Task<Guid> InsertLinkAsync(PatientId patient, ExternalPatientNumber number, StaffId linkedBy, string verification, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        await using var command = await CommandAsync("""
            WITH link AS (
              INSERT INTO billing_link.patient_link (id, tenant_id, patient_id, external_patient_number, linked_by, verification)
              VALUES (@id, @t, @p, @n, @by, @v) RETURNING id, tenant_id, patient_id, external_patient_number)
            INSERT INTO billing_link.patient_link_current (tenant_id, patient_id, link_id, external_patient_number)
            SELECT tenant_id, patient_id, id, external_patient_number FROM link
            """, ct);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("p", patient.Value);
        command.Parameters.AddWithValue("n", number.Value);
        command.Parameters.AddWithValue("by", linkedBy.Value);
        command.Parameters.AddWithValue("v", verification);
        await command.ExecuteNonQueryAsync(ct);
        return id;
    }

    // ---- 医師・診療科の対応表（billing-link-m3.md 4.1・6.1。#427） ----

    private const string PhysicianCurrentSql = """
        SELECT c.staff_id, c.link_id, c.receipt_physician_code, l.linked_at, l.linked_by
        FROM billing_link.physician_link_current c
        JOIN billing_link.physician_link l ON l.tenant_id = c.tenant_id AND l.id = c.link_id
        WHERE c.tenant_id = @t
        """;

    private const string DepartmentCurrentSql = """
        SELECT c.department_id, c.link_id, c.receipt_department_code, l.linked_at, l.linked_by
        FROM billing_link.department_link_current c
        JOIN billing_link.department_link l ON l.tenant_id = c.tenant_id AND l.id = c.link_id
        WHERE c.tenant_id = @t
        """;

    /// <summary>医師のいまの対応の一覧（医師コードの順）。</summary>
    public Task<IReadOnlyList<CurrentMapping>> ListPhysicianLinksAsync(CancellationToken ct) =>
        ReadMappingsAsync(PhysicianCurrentSql + " ORDER BY c.receipt_physician_code", null, ct);

    /// <summary>診療科のいまの対応の一覧（診療科コードの順）。</summary>
    public Task<IReadOnlyList<CurrentMapping>> ListDepartmentLinksAsync(CancellationToken ct) =>
        ReadMappingsAsync(DepartmentCurrentSql + " ORDER BY c.receipt_department_code", null, ct);

    /// <summary>職員のいまの医師の対応。<paramref name="forUpdate"/> なら行をロックする（付け替えを1件ずつにする）。</summary>
    public async Task<CurrentMapping?> FindPhysicianLinkAsync(StaffId staff, bool forUpdate, CancellationToken ct) =>
        (await ReadMappingsAsync(PhysicianCurrentSql + " AND c.staff_id = @k" + (forUpdate ? " FOR UPDATE OF c" : ""), staff.Value, ct)).SingleOrDefault();

    /// <summary>診療科のいまの対応。</summary>
    public async Task<CurrentMapping?> FindDepartmentLinkAsync(DepartmentId department, bool forUpdate, CancellationToken ct) =>
        (await ReadMappingsAsync(DepartmentCurrentSql + " AND c.department_id = @k" + (forUpdate ? " FOR UPDATE OF c" : ""), department.Value, ct)).SingleOrDefault();

    private async Task<IReadOnlyList<CurrentMapping>> ReadMappingsAsync(string sql, Guid? key, CancellationToken ct)
    {
        await using var command = await CommandAsync(sql, ct);
        if (key is { } k)
        {
            command.Parameters.AddWithValue("k", k);
        }

        var rows = new List<CurrentMapping>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new CurrentMapping(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetFieldValue<DateTimeOffset>(3), StaffId.From(reader.GetGuid(4))));
        }

        return rows;
    }

    /// <summary>その医師コードを、いまほかの職員が使っているか。</summary>
    public async Task<bool> PhysicianCodeInUseElsewhereAsync(ReceiptPhysicianCode code, StaffId staff, CancellationToken ct)
    {
        await using var command = await CommandAsync(
            "SELECT EXISTS (SELECT 1 FROM billing_link.physician_link_current WHERE tenant_id = @t AND receipt_physician_code = @c AND staff_id <> @s)", ct);
        command.Parameters.AddWithValue("c", code.Value);
        command.Parameters.AddWithValue("s", staff.Value);
        return (bool)(await command.ExecuteScalarAsync(ct))!;
    }

    /// <summary>その診療科コードを、いまほかの診療科が使っているか。</summary>
    public async Task<bool> DepartmentCodeInUseElsewhereAsync(ReceiptDepartmentCode code, DepartmentId department, CancellationToken ct)
    {
        await using var command = await CommandAsync(
            "SELECT EXISTS (SELECT 1 FROM billing_link.department_link_current WHERE tenant_id = @t AND receipt_department_code = @c AND department_id <> @d)", ct);
        command.Parameters.AddWithValue("c", code.Value);
        command.Parameters.AddWithValue("d", department.Value);
        return (bool)(await command.ExecuteScalarAsync(ct))!;
    }

    /// <summary>
    /// 医師の対応の記録を足し、いまの対応を作る（<paramref name="replaces"/> が null）か付け替える。返すのは足した記録のID。
    /// 付け替えは、呼ぶ側がいまの対応の行をロックしてから呼ぶ。
    /// </summary>
    public async Task<Guid> InsertPhysicianLinkAsync(StaffId staff, ReceiptPhysicianCode code, StaffId linkedBy, Guid? replaces, string? reason, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        await using var command = await CommandAsync(replaces is null ? """
            WITH link AS (
              INSERT INTO billing_link.physician_link (id, tenant_id, staff_id, receipt_physician_code, linked_by)
              VALUES (@id, @t, @s, @c, @by) RETURNING id, tenant_id, staff_id, receipt_physician_code)
            INSERT INTO billing_link.physician_link_current (tenant_id, staff_id, link_id, receipt_physician_code)
            SELECT tenant_id, staff_id, id, receipt_physician_code FROM link
            """ : """
            WITH link AS (
              INSERT INTO billing_link.physician_link (id, tenant_id, staff_id, receipt_physician_code, linked_by, replaces_link_id, reason)
              VALUES (@id, @t, @s, @c, @by, @r, @why) RETURNING id, tenant_id, staff_id, receipt_physician_code)
            UPDATE billing_link.physician_link_current c SET link_id = link.id, receipt_physician_code = link.receipt_physician_code
            FROM link WHERE c.tenant_id = link.tenant_id AND c.staff_id = link.staff_id AND c.link_id = @r
            """, ct);
        AddLinkParameters(command, id, staff.Value, code.Value, linkedBy, replaces, reason);
        if (await command.ExecuteNonQueryAsync(ct) != 1)
        {
            throw new InvalidOperationException("いまの医師の対応を書けませんでした。");
        }

        return id;
    }

    /// <summary>診療科の対応の記録を足し、いまの対応を作るか付け替える（<see cref="InsertPhysicianLinkAsync"/> と同じ形）。</summary>
    public async Task<Guid> InsertDepartmentLinkAsync(DepartmentId department, ReceiptDepartmentCode code, StaffId linkedBy, Guid? replaces, string? reason, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        await using var command = await CommandAsync(replaces is null ? """
            WITH link AS (
              INSERT INTO billing_link.department_link (id, tenant_id, department_id, receipt_department_code, linked_by)
              VALUES (@id, @t, @s, @c, @by) RETURNING id, tenant_id, department_id, receipt_department_code)
            INSERT INTO billing_link.department_link_current (tenant_id, department_id, link_id, receipt_department_code)
            SELECT tenant_id, department_id, id, receipt_department_code FROM link
            """ : """
            WITH link AS (
              INSERT INTO billing_link.department_link (id, tenant_id, department_id, receipt_department_code, linked_by, replaces_link_id, reason)
              VALUES (@id, @t, @s, @c, @by, @r, @why) RETURNING id, tenant_id, department_id, receipt_department_code)
            UPDATE billing_link.department_link_current c SET link_id = link.id, receipt_department_code = link.receipt_department_code
            FROM link WHERE c.tenant_id = link.tenant_id AND c.department_id = link.department_id AND c.link_id = @r
            """, ct);
        AddLinkParameters(command, id, department.Value, code.Value, linkedBy, replaces, reason);
        if (await command.ExecuteNonQueryAsync(ct) != 1)
        {
            throw new InvalidOperationException("いまの診療科の対応を書けませんでした。");
        }

        return id;
    }

    private static void AddLinkParameters(NpgsqlCommand command, Guid id, Guid key, string code, StaffId linkedBy, Guid? replaces, string? reason)
    {
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("s", key);
        command.Parameters.AddWithValue("c", code);
        command.Parameters.AddWithValue("by", linkedBy.Value);
        if (replaces is { } r)
        {
            command.Parameters.AddWithValue("r", r);
            command.Parameters.AddWithValue("why", reason ?? throw new InvalidOperationException("付け替えには理由が要ります。"));
        }
    }
}
