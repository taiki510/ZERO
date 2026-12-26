using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Orders;
using Zero.Modules.Patients;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Modules.BillingLink;

/// <summary>書き出し・取り込みの登録（運用者の手順が組み立てる。docs/specs/tenant-export.md 3節・14節）。</summary>
public static class BillingLinkPortability
{
    /// <summary>会計連携の部分を登録する。AddZeroKernel と、Access・Patients・Reception の書き出し・取り込みの登録の後に呼ぶ。</summary>
    public static IServiceCollection AddBillingLinkPortability(this IServiceCollection services)
    {
        services.AddScoped<ITenantPortableSection, BillingLinkPortableSection>();
        return services;
    }
}

/// <summary>
/// 会計連携の台帳（tenant-export.md 14節、#433、HZ-306）。全部の表を書き出し、いまの対応の表（*_current）だけを作り直す（14.4）。
/// 取り込み先で同じ受付を二重に送らないことは、送信・試行・結果・結び付けをそろえて1つのトランザクションで入れ、元と同じ一意の索引と
/// 送信のある受付への 409 をそのまま効かせることで守る（14.2）。M2.5 の形の送信の行は、書き出しでも取り込みでも拒む（14.2）。
/// 取り込みでは、DB の制約が確かめないモジュールをまたぐ参照と、通常の書き込みがアプリで確かめている判断を確かめる（14.5）。値は出さない。
/// </summary>
internal sealed partial class BillingLinkPortableSection(
    IUnitOfWork unitOfWork, ITenantContext tenantContext, IPortableStaffCheck staffCheck, IPortablePatientCheck patientCheck,
    IPortableEncounterCheck encounterCheck, IPortableDepartmentCheck departmentCheck, IPortablePrescriptionCheck prescriptionCheck,
    IPortableDiseaseCheck diseaseCheck, IPortableInsuranceCheck insuranceCheck, IPortableLabOrderCheck labOrderCheck, IPortableRecordVersionCheck recordVersionCheck)
    : ITenantPortableSection
{
    /// <summary>送った検査・栄養指導の明細と、件数・「直した」の写しを足した形の版（billing-medical-data.md 12.10。#543。はじめ版23で作ったが、#911 が版23、#546 が版24を先に使ったので、その次）。</summary>
    internal const int LabNutritionSinceVersion = 25;

    /// <summary>検査の明細・「直した」の写しが指す指示の版が、送信・記録の患者・受付・当日・送った値と合わない（12.10）。</summary>
    internal const string LabItemMismatchRule = "billing_link.lab_item_mismatch";

    /// <summary>栄養指導の明細・「直した」の写しが指す記録の版が、送信・記録の患者・受付・種類・送った値と合わない（12.10）。</summary>
    internal const string NutritionItemMismatchRule = "billing_link.nutrition_item_mismatch";

    /// <summary>栄養指導の記録の種類（records.clinical_record.record_type。Records の口の値と同じ。種類で分けて照らす。HZ-519）。</summary>
    private const string NutritionGuidanceRecordType = "nutrition_guidance";

    /// <summary>会計連携の項目の種類を足した形の版（tenant-export.md 14.6、5.4節）。</summary>
    internal const int SinceVersion = 4;

    internal const string LegacySubmissionRule = "billing_link.legacy_submission_present";
    internal const string SubmittedWithoutLedgerRule = "billing_link.submitted_without_ledger";

    /// <summary>自動の処理の行と主体の種類を足した形の版（billing-automation.md 15.3）。</summary>
    internal const int AutomationSinceVersion = 5;

    /// <summary>送った病名の明細（submission_disease_item）を足した形の版（BL-4b、#467。tenant-export.md 5.4・14.4）。</summary>
    internal const int DiseaseItemSinceVersion = 6;

    /// <summary>会計の結果の照会と会計済みの4つの表を足した形の版（billing-link-m3.md 14.11、#542）。</summary>
    internal const int SettlementSinceVersion = 8;

    /// <summary>会計済みの記録と受付の遷移 settlement_confirmed が1対1に対応しない（遷移の sourceId・主体が記録と合わない。14.11）。</summary>
    internal const string SettlementTransitionMismatchRule = "billing_link.settlement_transition_mismatch";

    /// <summary>主体の種類が範囲の外か、種類と職員の列の組が合わない（staff だけが職員を持つ。billing-automation.md 8.2・15.3）。</summary>
    internal const string ActorKindRule = "billing_link.actor_kind_invalid";

    /// <summary>受付の遷移 billing_submitted の主体が、sourceId の送信の主体と対応しない（15.3 の版5の規則）。</summary>
    internal const string StatusChangedByMismatchRule = "billing_link.status_changed_by_mismatch";

    /// <summary>確定と同時の送信の仕事の終わりと、書き出しの中の送信の組が合わない（15.3）。</summary>
    internal const string AutoSendOutcomeMismatchRule = "billing_link.auto_send_outcome_mismatch";

    /// <summary>確定と同時の送信（auto_on_finalize）の送信に、同じ受付の仕事と、仕事の冪等キーが対応しない（15.3、#434 の PM の記録の推奨2）。</summary>
    internal const string AutoSubmissionWithoutRequestRule = "billing_link.auto_submission_without_request";

    /// <summary>明細・「直した」の記録が指す処方の版が、送信・記録の患者・受付や行・薬のコードと合わない（tenant-export.md 15.5 の (C)、#447）。</summary>
    internal const string DrugItemPrescriptionMismatchRule = "billing_link.drug_item_prescription_mismatch";

    /// <summary>形の版6以下の書き出しで、明細・「直した」の記録が処方を指している（処方は書き出しにない。15.5 の最後）。件数だけを知らせる。</summary>
    internal const string PrescriptionNotInExportRule = "billing_link.prescription_not_in_export";

    /// <summary>明細・「直した」の記録が指す病名の版が、送信・記録の患者・受付や送った値と合わない（tenant-export.md 16.5 の (C)、#554）。</summary>
    internal const string DiseaseItemMismatchRule = "billing_link.disease_item_mismatch";

    /// <summary>形の版8以下の書き出しで、明細・「直した」の記録が病名を指している（病名は書き出しにない。16.6）。件数だけを知らせる。</summary>
    internal const string DiseaseNotInExportRule = "billing_link.disease_not_in_export";

    /// <summary>取り込みが足す、止まった送り直しの記録の符号（15.3）。</summary>
    internal const string TenantImportedStopCode = "tenant-imported";

    private const string VisitRegistration = "visit_registration";
    private const string MedicalData = "medical_data";
    private const string MedicalDataDeletion = "medical_data_deletion";
    private const string VisitCancellation = "visit_cancellation";

    /// <summary>zero の結び付けを作る結果（billing-link-m3.md 4.1。受理・警告つきの受理・一致した照会）。</summary>
    private static readonly HashSet<string> LinkingOutcomes = ["accepted", "accepted_with_warning", "found"];

    internal static readonly PortableItemType PatientLink = Type("patient_link",
        ["id", "patientId", "externalPatientNumber", "linkedAt", "linkedBy", "verification", "replacesLinkId", "reason"]);

    internal static readonly PortableItemType PhysicianLink = Type("physician_link",
        ["id", "staffId", "receiptPhysicianCode", "linkedAt", "linkedBy", "replacesLinkId", "reason"]);

    internal static readonly PortableItemType DepartmentLink = Type("department_link",
        ["id", "departmentId", "receiptDepartmentCode", "linkedAt", "linkedBy", "replacesLinkId", "reason"]);

    /// <summary>送信（版25で検査・栄養指導の件数を足した。前の版の行は NULL として読む。billing-medical-data.md 12.10）。</summary>
    internal static readonly PortableItemType Submission = new("billing_link.submission", "billing_link/submission.ndjson",
    [
        "id", "encounterId", "patientId", "kind", "generation", "idempotencyKey", "requestedAt", "requestedBy", "patientLinkId", "externalPatientNumber",
        "serviceDate", "departmentCode", "departmentId", "departmentLinkId", "attendingPhysician", "physicianCode", "physicianLinkId", "visitKind", "visitTime",
        "owner", "finalizedRecordCount", "recordChangeCount", "visitLinkId", "drugItemCount", "diseaseItemCount", "targetSubmissionId", "targetKind",
        "previousGenerationId", "cancellationReason", "requestedByKind", "labItemCount", "nutritionItemCount",
    ], SinceFormatVersion: SinceVersion, FieldsSinceFormatVersion: new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["requestedByKind"] = AutomationSinceVersion, ["labItemCount"] = LabNutritionSinceVersion, ["nutritionItemCount"] = LabNutritionSinceVersion,
    });

    internal static readonly PortableItemType Attempt = Type("submission_attempt",
        ["id", "submissionId", "submissionKind", "attemptNumber", "mode", "attemptKey", "startedAt", "startedBy", "startedByKind"], "startedByKind");

    internal static readonly PortableItemType AttemptResult = Type("submission_attempt_result",
    [
        "attemptId", "submissionKind", "mode", "outcome", "externalVisitRef", "externalDataRef", "errorCode", "unknownCause", "differentItems",
        "partialRegistered", "finishedAt",
    ]);

    internal static readonly PortableItemType DrugItem = Type("submission_drug_item",
    [
        "submissionId", "submissionKind", "itemNo", "prescriptionId", "prescriptionVersionId", "lineNo", "drugCode", "drugClaimCode", "drugName", "dispensing",
        "route", "doseMode", "doseAmount", "doseUnit", "doseSubstance", "dosePer", "usageCode", "timesPerDay", "durationKind", "durationValue", "conversions",
    ]);

    internal static readonly PortableItemType DrugItemTiming = Type("submission_drug_item_timing",
        ["submissionId", "itemNo", "itemDoseMode", "timing", "amount"]);

    /// <summary>送った病名の明細（形の版6。billing-medical-data.md 4.3）。版5以下の書き出しにはなく、0件として読む（その版の病名の件数はいつも0）。</summary>
    internal static readonly PortableItemType DiseaseItem = new("billing_link.submission_disease_item", "billing_link/submission_disease_item.ndjson",
    [
        "submissionId", "submissionKind", "itemNo", "diseaseId", "diseaseVersionId", "diseaseClaimCode", "diseaseName", "modifierCodes", "startedOn", "suspected",
        "isPrimary", "outcome", "outcomeOn",
    ], SinceFormatVersion: DiseaseItemSinceVersion);

    /// <summary>送った検査の明細（形の版25。billing-medical-data.md 12.10）。前の版の書き出しにはなく、0件として読む。</summary>
    internal static readonly PortableItemType LabItem = new("billing_link.submission_lab_item", "billing_link/submission_lab_item.ndjson",
    [
        "submissionId", "submissionKind", "itemNo", "labOrderId", "labOrderVersionId", "orderItemNo", "sendTrigger", "testCode", "testClaimCode", "testName",
        "destination",
    ], SinceFormatVersion: LabNutritionSinceVersion);

    /// <summary>送った栄養指導の明細（形の版25。12.10）。記録の中身・算定の項目は持たない。</summary>
    internal static readonly PortableItemType NutritionItem = new("billing_link.submission_nutrition_item", "billing_link/submission_nutrition_item.ndjson",
    [
        "submissionId", "submissionKind", "itemNo", "recordId", "recordVersionId", "recordVersionNumber", "guidedAt", "guidanceMinutes", "guidanceForm",
        "nutritionRequestId", "recordedBy",
    ], SinceFormatVersion: LabNutritionSinceVersion);

    internal static readonly PortableItemType VisitLink = Type("visit_link",
    [
        "id", "encounterId", "patientId", "patientLinkId", "externalPatientNumber", "serviceDate", "receiptDepartmentCode", "externalVisitRef", "owner",
        "sourceAttemptId", "sourceAttemptKind", "linkedAt", "linkedBy", "linkedByKind",
    ], "linkedByKind");

    internal static readonly PortableItemType AwaitingBillingMark = Type("awaiting_billing_mark",
        ["id", "submissionId", "submissionKind", "visitLinkId", "outcome", "errorCode", "triedAt", "triedBy", "triedByKind"], "triedByKind");

    /// <summary>「直した」の記録（版25で検査・栄養指導の写しを足した。前の版の行は NULL として読む。12.10）。</summary>
    internal static readonly PortableItemType ManualResolution = new("billing_link.manual_resolution", "billing_link/manual_resolution.ndjson",
    [
        "id", "seq", "encounterId", "patientId", "kind", "submissionId", "visitLinkId", "recordChangeCount", "prescriptionVersions", "diseaseVersions",
        "note", "idempotencyKey", "resolvedAt", "resolvedBy", "labOrderVersions", "nutritionRecordVersions",
    ], SinceFormatVersion: SinceVersion, FieldsSinceFormatVersion: new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["labOrderVersions"] = LabNutritionSinceVersion, ["nutritionRecordVersions"] = LabNutritionSinceVersion,
    });

    internal static readonly PortableItemType SettingChange = Type("setting_change",
        ["id", "key", "revision", "oldValue", "value", "reason", "changedBy", "changedAt"]);

    internal static readonly PortableItemType ReconciliationRun = Type("reconciliation_run",
        ["id", "serviceDate", "owner", "outcome", "unknownCause", "itemCount", "reconciledAt", "reconciledBy", "initiator"], "initiator");

    internal static readonly PortableItemType ReconciliationItem = Type("reconciliation_item",
    [
        "id", "runId", "seq", "kind", "encounterId", "patientId", "submissionId", "visitLinkId", "externalVisitRef", "zeroVisitState",
        "zeroEncounterCancelled", "reasons", "ownerSplitSign", "encounterAlreadyLinkedUnknown", "receiptPatientNumber", "receiptDepartmentCode",
        "receiptPhysicianCode", "receiptVisitTime", "relatedEncounterId",
    ]);

    internal static readonly PortableItemType ReceiptVisitListView = Type("receipt_visit_list_view",
        ["id", "serviceDate", "patientFilterId", "shownPatientCount", "unmatchedRowCount", "viewedAt", "viewedBy"]);

    /// <summary>確定と同時の送信の仕事（形の版5。billing-automation.md 8.2・15.3）。</summary>
    internal static readonly PortableItemType AutoSendRequest = new("billing_link.auto_send_request", "billing_link/auto_send_request.ndjson",
        ["id", "encounterId", "patientId", "serviceDate", "owner", "visitIdempotencyKey", "medicalDataIdempotencyKey", "detectedAt"],
        SinceFormatVersion: AutomationSinceVersion);

    /// <summary>仕事の終わり（形の版5）。</summary>
    internal static readonly PortableItemType AutoSendOutcome = new("billing_link.auto_send_outcome", "billing_link/auto_send_outcome.ndjson",
        ["requestId", "outcome", "blockedCode", "blockedKind", "decidedAt"], SinceFormatVersion: AutomationSinceVersion);

    /// <summary>自動の送り直しが止まった記録（形の版5）。</summary>
    internal static readonly PortableItemType AutoResendStop = new("billing_link.auto_resend_stop", "billing_link/auto_resend_stop.ndjson",
        ["submissionId", "afterAttemptNumber", "stopCode", "stoppedAt"], SinceFormatVersion: AutomationSinceVersion);

    /// <summary>会計の結果の照会（形の版8。14.5）。seq は書き出しの順を表し、取り込み先では seq の順に入れて振り直す（manual_resolution と同じ）。</summary>
    internal static readonly PortableItemType SettlementInquiry = new("billing_link.settlement_inquiry", "billing_link/settlement_inquiry.ndjson",
    [
        "id", "seq", "encounterId", "patientId", "visitLinkId", "externalPatientNumber", "serviceDate", "receiptDepartmentCode", "outcome", "cause",
        "candidateCount", "inquiredAt", "inquiredBy",
    ], SinceFormatVersion: SettlementSinceVersion);

    /// <summary>照会で読んだ伝票（形の版8）。</summary>
    internal static readonly PortableItemType SettlementInvoice = new("billing_link.settlement_invoice", "billing_link/settlement_invoice.ndjson",
        ["inquiryId", "seq", "invoiceNumber", "groupInvoiceNumber", "billedAmount", "paidAmount", "unpaidAmount"], SinceFormatVersion: SettlementSinceVersion);

    /// <summary>会計済みの記録（形の版8）。受付の遷移 settlement_confirmed の sourceId が指す。</summary>
    internal static readonly PortableItemType SettlementConfirmation = new("billing_link.settlement_confirmation", "billing_link/settlement_confirmation.ndjson",
        ["id", "encounterId", "patientId", "inquiryId", "mode", "idempotencyKey", "confirmedAt", "confirmedBy"], SinceFormatVersion: SettlementSinceVersion);

    /// <summary>会計済みに使った伝票（形の版8）。</summary>
    internal static readonly PortableItemType SettlementConfirmedInvoice = new("billing_link.settlement_confirmed_invoice",
        "billing_link/settlement_confirmed_invoice.ndjson", ["confirmationId", "invoiceNumber"], SinceFormatVersion: SettlementSinceVersion);

    /// <summary>manual_resolution.seq の範囲（access.staff_role_change.id と同じ。JSON の数を2進の浮動小数で読む読み手でも丸まらない範囲。3.1節、#384）。</summary>
    private const long MaxImportedSeq = (1L << 53) - 1;

    private readonly List<PortableNotice> _notices = [];

    public string Section => "billing_link";

    public IReadOnlyList<PortableItemType> ItemTypes { get; } =
    [
        PatientLink, PhysicianLink, DepartmentLink, Submission, Attempt, AttemptResult, DrugItem, DrugItemTiming, DiseaseItem, LabItem, NutritionItem, VisitLink,
        AwaitingBillingMark,
        ManualResolution, SettingChange, ReconciliationRun, ReconciliationItem, ReceiptVisitListView, AutoSendRequest, AutoSendOutcome, AutoResendStop,
        SettlementInquiry, SettlementInvoice, SettlementConfirmation, SettlementConfirmedInvoice, CombinationLink, CombinationMember, CombinationRemoval,
    ];

    public IReadOnlyList<PortableNotice> Notices => _notices;

    /// <param name="actorKindField">形の版5で足した主体の種類の項目（版4の行にはない。15.3）。</param>
    private static PortableItemType Type(string table, IReadOnlyList<string> fields, string? actorKindField = null) =>
        new($"billing_link.{table}", $"billing_link/{table}.ndjson", fields, SinceFormatVersion: SinceVersion,
            FieldsSinceFormatVersion: actorKindField is null ? null : new Dictionary<string, int>(StringComparer.Ordinal) { [actorKindField] = AutomationSinceVersion });

    // ---- 書き出し ----

    public async Task ExportAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        // M2.5 の形の行（NOT VALID の CHECK を満たさない行）があれば、何も書き出さずに失敗する（14.2 の A）。式は DB のカタログから読む（手で写さない）。
        var legacy = await CountLegacySubmissionsAsync(cancellationToken);
        if (legacy > 0)
        {
            throw new PortableExportRefusedException(LegacySubmissionRule, legacy);
        }

        await Write(writer, PatientLink, """
            SELECT id, patient_id, external_patient_number, linked_at, linked_by, verification, replaces_link_id, reason
            FROM billing_link.patient_link WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, PhysicianLink, """
            SELECT id, staff_id, receipt_physician_code, linked_at, linked_by, replaces_link_id, reason
            FROM billing_link.physician_link WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, DepartmentLink, """
            SELECT id, department_id, receipt_department_code, linked_at, linked_by, replaces_link_id, reason
            FROM billing_link.department_link WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, Submission, """
            SELECT id, encounter_id, patient_id, kind, generation, idempotency_key, requested_at, requested_by, patient_link_id, external_patient_number,
                   service_date, department_code, department_id, department_link_id, attending_physician, physician_code, physician_link_id, visit_kind,
                   visit_time::text, owner, finalized_record_count, record_change_count, visit_link_id, drug_item_count, disease_item_count,
                   target_submission_id, target_kind, previous_generation_id, cancellation_reason, requested_by_kind, lab_item_count, nutrition_item_count
            FROM billing_link.submission WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, Attempt, """
            SELECT id, submission_id, submission_kind, attempt_number, mode, attempt_key, started_at, started_by, started_by_kind
            FROM billing_link.submission_attempt WHERE tenant_id = @tenant ORDER BY submission_id, attempt_number
            """, cancellationToken);
        await Write(writer, AttemptResult, """
            SELECT attempt_id, submission_kind, mode, outcome, external_visit_ref, external_data_ref, error_code, unknown_cause, different_items,
                   partial_registered, finished_at
            FROM billing_link.submission_attempt_result WHERE tenant_id = @tenant ORDER BY attempt_id
            """, cancellationToken);
        await Write(writer, DrugItem, """
            SELECT submission_id, submission_kind, item_no, prescription_id, prescription_version_id, line_no, drug_code, drug_claim_code, drug_name, dispensing,
                   route, dose_mode, dose_amount::text, dose_unit, dose_substance, dose_per, usage_code, times_per_day, duration_kind, duration_value, conversions
            FROM billing_link.submission_drug_item WHERE tenant_id = @tenant ORDER BY submission_id, item_no
            """, cancellationToken);
        await Write(writer, DrugItemTiming, """
            SELECT submission_id, item_no, item_dose_mode, timing, amount::text
            FROM billing_link.submission_drug_item_timing WHERE tenant_id = @tenant ORDER BY submission_id, item_no, timing
            """, cancellationToken);
        await Write(writer, DiseaseItem, """
            SELECT submission_id, submission_kind, item_no, disease_id, disease_version_id, disease_claim_code, disease_name, modifier_codes, started_on, suspected,
                   is_primary, outcome, outcome_on
            FROM billing_link.submission_disease_item WHERE tenant_id = @tenant ORDER BY submission_id, item_no
            """, cancellationToken);
        await Write(writer, LabItem, """
            SELECT submission_id, submission_kind, item_no, lab_order_id, lab_order_version_id, order_item_no, send_trigger, test_code, test_claim_code, test_name,
                   destination
            FROM billing_link.submission_lab_item WHERE tenant_id = @tenant ORDER BY submission_id, item_no
            """, cancellationToken);
        await Write(writer, NutritionItem, """
            SELECT submission_id, submission_kind, item_no, record_id, record_version_id, record_version_number, guided_at, guidance_minutes, guidance_form,
                   nutrition_request_id, recorded_by
            FROM billing_link.submission_nutrition_item WHERE tenant_id = @tenant ORDER BY submission_id, item_no
            """, cancellationToken);
        await Write(writer, VisitLink, """
            SELECT id, encounter_id, patient_id, patient_link_id, external_patient_number, service_date, receipt_department_code, external_visit_ref, owner,
                   source_attempt_id, source_attempt_kind, linked_at, linked_by, linked_by_kind
            FROM billing_link.visit_link WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, AwaitingBillingMark, """
            SELECT id, submission_id, submission_kind, visit_link_id, outcome, error_code, tried_at, tried_by, tried_by_kind
            FROM billing_link.awaiting_billing_mark WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, ManualResolution, """
            SELECT id, seq, encounter_id, patient_id, kind, submission_id, visit_link_id, record_change_count, prescription_versions::text[],
                   disease_versions::text[], note, idempotency_key, resolved_at, resolved_by, lab_order_versions::text[], nutrition_record_versions::text[]
            FROM billing_link.manual_resolution WHERE tenant_id = @tenant ORDER BY seq
            """, cancellationToken);
        await Write(writer, SettingChange, """
            SELECT id, key, revision, old_value, value, reason, changed_by, changed_at
            FROM billing_link.setting_change WHERE tenant_id = @tenant ORDER BY key, revision
            """, cancellationToken);
        await Write(writer, ReconciliationRun, """
            SELECT id, service_date, owner, outcome, unknown_cause, item_count, reconciled_at, reconciled_by, initiator
            FROM billing_link.reconciliation_run WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, ReconciliationItem, """
            SELECT id, run_id, seq, kind, encounter_id, patient_id, submission_id, visit_link_id, external_visit_ref, zero_visit_state, zero_encounter_cancelled,
                   reasons, owner_split_sign, encounter_already_linked_unknown, receipt_patient_number, receipt_department_code, receipt_physician_code,
                   receipt_visit_time::text, related_encounter_id
            FROM billing_link.reconciliation_item WHERE tenant_id = @tenant ORDER BY run_id, seq
            """, cancellationToken);
        await Write(writer, ReceiptVisitListView, """
            SELECT id, service_date, patient_filter_id, shown_patient_count, unmatched_row_count, viewed_at, viewed_by
            FROM billing_link.receipt_visit_list_view WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, AutoSendRequest, """
            SELECT id, encounter_id, patient_id, service_date, owner, visit_idempotency_key, medical_data_idempotency_key, detected_at
            FROM billing_link.auto_send_request WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, AutoSendOutcome, """
            SELECT request_id, outcome, blocked_code, blocked_kind, decided_at
            FROM billing_link.auto_send_outcome WHERE tenant_id = @tenant ORDER BY request_id
            """, cancellationToken);
        await Write(writer, AutoResendStop, """
            SELECT submission_id, after_attempt_number, stop_code, stopped_at
            FROM billing_link.auto_resend_stop WHERE tenant_id = @tenant ORDER BY submission_id, after_attempt_number
            """, cancellationToken);
        await Write(writer, SettlementInquiry, """
            SELECT id, seq, encounter_id, patient_id, visit_link_id, external_patient_number, service_date, receipt_department_code, outcome, cause,
                   candidate_count, inquired_at, inquired_by
            FROM billing_link.settlement_inquiry WHERE tenant_id = @tenant ORDER BY seq
            """, cancellationToken);
        await Write(writer, SettlementInvoice, """
            SELECT inquiry_id, seq, invoice_number, group_invoice_number, billed_amount, paid_amount, unpaid_amount
            FROM billing_link.settlement_invoice WHERE tenant_id = @tenant ORDER BY inquiry_id, seq
            """, cancellationToken);
        await Write(writer, SettlementConfirmation, """
            SELECT id, encounter_id, patient_id, inquiry_id, mode, idempotency_key, confirmed_at, confirmed_by
            FROM billing_link.settlement_confirmation WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, SettlementConfirmedInvoice, """
            SELECT confirmation_id, invoice_number FROM billing_link.settlement_confirmed_invoice WHERE tenant_id = @tenant ORDER BY confirmation_id, invoice_number
            """, cancellationToken);
        await ExportInsuranceCombinationsAsync(writer, cancellationToken);
    }

    /// <summary>
    /// <c>ck_submission_new_visit_registration_required</c>（NOT VALID）を満たさない、いまの医療機関の送信の行の数（14.2）。
    /// 式は DB のカタログ（pg_get_constraintdef）から読む。手で写した式は移行で CHECK が変わったときに食い違うため（#483 のレビュー）。
    /// CHECK は式が偽のときだけ拒むので、式が偽（IS FALSE）の行を数える（NULL は通る）。
    /// </summary>
    private async Task<long> CountLegacySubmissionsAsync(CancellationToken cancellationToken)
    {
        string definition;
        await using (var command = PortableSql.Command(unitOfWork, tenantContext, """
            SELECT pg_get_constraintdef(c.oid) FROM pg_constraint c
            JOIN pg_class t ON t.oid = c.conrelid JOIN pg_namespace n ON n.oid = t.relnamespace
            WHERE n.nspname = 'billing_link' AND t.relname = 'submission' AND c.conname = @name AND c.contype = 'c'
            """))
        {
            command.Parameters.AddWithValue("name", BillingLinkDbContext.NewVisitRegistrationRequiredCheck);
            definition = await command.ExecuteScalarAsync(cancellationToken) as string
                ?? throw new InvalidOperationException($"制約 {BillingLinkDbContext.NewVisitRegistrationRequiredCheck} が見つかりません（移行を確かめてください）。");
        }

        var match = CheckDefinition().Match(definition);
        if (!match.Success)
        {
            throw new InvalidOperationException($"制約 {BillingLinkDbContext.NewVisitRegistrationRequiredCheck} の定義を読めません。");
        }

        // 式は DB の所有者が移行で付けたカタログの文字列で、外からの入力ではない（PortableSql.Command の注記）。
        await using var count = PortableSql.Command(unitOfWork, tenantContext,
            $"SELECT count(*) FROM billing_link.submission WHERE tenant_id = @tenant AND ({match.Groups["expr"].Value}) IS FALSE");
        return (long)(await count.ExecuteScalarAsync(cancellationToken) ?? 0L);
    }

    [GeneratedRegex(@"^CHECK \((?<expr>.*)\)( NOT VALID)?$", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex CheckDefinition();

    private Task Write(IPortableWriter writer, PortableItemType itemType, string sql, CancellationToken cancellationToken) =>
        PortableSql.WriteAsync(unitOfWork, tenantContext, writer, itemType, sql, cancellationToken);

    // ---- 取り込みの前の確かめ（6.2節の1〜3。DB に触れない） ----

    public Task ValidateAsync(IPortableReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);

        // M2.5 の形の送信の行（14.2 の A）。DB の NOT VALID の CHECK も新しい行を拒むが、何かを書く前に、規則の符号で拒む。
        foreach (var row in reader.Rows(Submission))
        {
            var kind = row.Text("kind");
            var legacy = kind switch
            {
                VisitRegistration => row.IsNull("visitTime") || row.IsNull("physicianCode") || row.IsNull("physicianLinkId") || row.IsNull("departmentLinkId")
                                     || row.IsNull("departmentId") || row.NullableText("owner") != Owners.Zero,
                MedicalData => row.IsNull("recordChangeCount"),
                _ => false,
            };
            if (legacy)
            {
                throw row.Violation("kind", LegacySubmissionRule);
            }
        }

        return Task.CompletedTask;
    }

    // ---- 取り込み ----

    public async Task ImportAsync(IPortableReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);

        // 会計連携の前の版の書き出し（14.6）：会計連携の項目は0件として読む。会計連携へ送った遷移のある受付は、拒まずに知らせる（取り込み先で「未送信」に見えるため）。
        if (FormatVersionOf(reader) < SinceVersion)
        {
            foreach (var encounter in (await encounterCheck.GetBillingSubmittedTransitionsAsync(cancellationToken)).Select(t => t.Encounter).Distinct())
            {
                _notices.Add(new PortableNotice("reception.encounter", encounter.Value, SubmittedWithoutLedgerRule));
            }

            return;
        }

        var formatVersion = FormatVersionOf(reader);
        var staffUses = new List<(PortableRow Row, string Field, PortableStaffUse Use)>();
        void Staff(PortableRow row, string field, string atField, Operation? operation) =>
            staffUses.Add((row, field, new PortableStaffUse(row.Id<StaffId>(field), new DateTimeOffset(row.Timestamp(atField), TimeSpan.Zero), operation)));

        // 主体の種類（版4以下は staff。15.3）。staff の行だけ職員を持ち、職員の実在と時点の権限を確かめる。自動の種類の行は職員の列が null。
        string Actor(PortableRow row, string kindField, string byField, string atField, Operation? operation, params string[] allowed)
        {
            var kind = formatVersion >= AutomationSinceVersion ? row.Text(kindField) : BillingActorKinds.Staff;
            if (!allowed.Contains(kind, StringComparer.Ordinal))
            {
                throw row.Violation(kindField, ActorKindRule);
            }

            var staff = kind == BillingActorKinds.Staff;
            if (staff == row.IsNull(byField))
            {
                throw row.Violation(byField, ActorKindRule);
            }

            if (staff)
            {
                Staff(row, byField, atField, operation);
            }

            return kind;
        }

        string[] linkKinds = [BillingActorKinds.Staff, BillingActorKinds.AutoOnFinalize, BillingActorKinds.AutoTerminalBusyResend];

        // 1. 患者の対応（患者ごとに1行。付け替えは CHECK で常に NULL）。
        var patientLinks = reader.Rows(PatientLink);
        var linkedPatients = new Dictionary<PatientId, PortableRow>();
        foreach (var row in patientLinks)
        {
            if (!linkedPatients.TryAdd(row.Id<PatientId>("patientId"), row))
            {
                throw row.Violation("patientId", "billing_link.patient_link_duplicate");
            }

            Staff(row, "linkedBy", "linkedAt", Operation.BillingOperate); // POST /patients/{id}/receipt-system-link
        }

        var missingPatients = await patientCheck.FindMissingAsync(linkedPatients.Keys.ToList(), cancellationToken);
        if (linkedPatients.FirstOrDefault(p => missingPatients.Contains(p.Key)).Value is { } orphan)
        {
            throw orphan.Violation("patientId", "reference.missing");
        }

        // 2. 医師・診療科の対応（付け替えの鎖。14.5 の (B)）。
        var physicianChains = Chains(reader.Rows(PhysicianLink), "staffId");
        foreach (var row in physicianChains.SelectMany(c => c.Value))
        {
            Staff(row, "linkedBy", "linkedAt", Operation.BillingMappingManage);
            Staff(row, "staffId", "linkedAt", Operation.PhysicianRecordWrite); // 対応づけた時点で医師（HasPhysicianRoleAsync。利用停止・無効の医師も対応づけられる：staff-administration.md 15節）
        }

        var departmentChains = Chains(reader.Rows(DepartmentLink), "departmentId");
        foreach (var row in departmentChains.SelectMany(c => c.Value))
        {
            Staff(row, "linkedBy", "linkedAt", Operation.BillingMappingManage);
        }

        var missingDepartments = await departmentCheck.FindMissingAsync(departmentChains.Keys.Select(DepartmentId.From).ToList(), cancellationToken);
        if (departmentChains.FirstOrDefault(c => missingDepartments.Contains(DepartmentId.From(c.Key))).Value is { } orphanChain)
        {
            throw orphanChain[0].Violation("departmentId", "reference.missing");
        }

        // 3. 送信・試行・結果・結び付け。
        var submissions = new Dictionary<Guid, PortableRow>();
        foreach (var row in reader.Rows(Submission))
        {
            if (!submissions.TryAdd(row.Uuid("id"), row))
            {
                throw row.Violation("id", "value.duplicate");
            }

            _ = Actor(row, "requestedByKind", "requestedBy", "requestedAt", Operation.BillingOperate, BillingActorKinds.Staff, BillingActorKinds.AutoOnFinalize);
        }

        var attempts = new Dictionary<Guid, PortableRow>();
        foreach (var group in reader.Rows(Attempt).GroupBy(r => r.Uuid("submissionId")))
        {
            if (!submissions.ContainsKey(group.Key))
            {
                throw group.First().Violation("submissionId", "reference.missing");
            }

            var expected = 1;
            foreach (var row in group.OrderBy(r => r.Number32("attemptNumber")))
            {
                if (row.Number32("attemptNumber") != expected++)
                {
                    throw row.Violation("attemptNumber", "billing_link.attempt_sequence_broken");
                }

                if (!attempts.TryAdd(row.Uuid("id"), row))
                {
                    throw row.Violation("id", "value.duplicate");
                }

                // 自動の送り直しは2回目以後の送る試行だけ（DB の CHECK と同じ。8.2）。
                if (Actor(row, "startedByKind", "startedBy", "startedAt", Operation.BillingOperate, linkKinds) == BillingActorKinds.AutoTerminalBusyResend
                    && (row.Text("mode") != "send" || row.Number32("attemptNumber") < 2))
                {
                    throw row.Violation("startedByKind", ActorKindRule);
                }
            }
        }

        var results = new Dictionary<Guid, PortableRow>();
        foreach (var row in reader.Rows(AttemptResult))
        {
            var attempt = row.Uuid("attemptId");
            if (!attempts.ContainsKey(attempt))
            {
                throw row.Violation("attemptId", "reference.missing");
            }

            if (!results.TryAdd(attempt, row))
            {
                throw row.Violation("attemptId", "value.duplicate");
            }
        }

        var visitLinks = reader.Rows(VisitLink);
        foreach (var row in visitLinks)
        {
            // 自動の主体の結び付けは zero の来院の受理でだけできる（DB の CHECK と同じ）。
            if (Actor(row, "linkedByKind", "linkedBy", "linkedAt", Operation.BillingOperate, linkKinds) != BillingActorKinds.Staff && row.Text("owner") != Owners.Zero)
            {
                throw row.Violation("linkedByKind", ActorKindRule);
            }
        }

        // 受付の事実（14.5 の (A)）。会計連携の行が指す受付を、まとめて1回で読む。
        var transitions = await encounterCheck.GetBillingSubmittedTransitionsAsync(cancellationToken);
        var encounterIds = submissions.Values.Select(r => r.Id<EncounterId>("encounterId"))
            .Concat(visitLinks.Select(r => r.Id<EncounterId>("encounterId")))
            .Concat(reader.Rows(ManualResolution).Select(r => r.Id<EncounterId>("encounterId")))
            .Concat(reader.Rows(ReconciliationItem).SelectMany(r => new[] { r.NullableId<EncounterId>("encounterId"), r.NullableId<EncounterId>("relatedEncounterId") })
                .Where(e => e is not null).Select(e => e!.Value))
            .Concat(transitions.Select(t => t.Encounter))
            .Concat(reader.Rows(AutoSendRequest).Select(r => r.Id<EncounterId>("encounterId")))
            .Concat(reader.Rows(SettlementInquiry).Select(r => r.Id<EncounterId>("encounterId")))
            .Concat(reader.Rows(SettlementConfirmation).Select(r => r.Id<EncounterId>("encounterId")))
            .ToHashSet();
        var encounters = await encounterCheck.GetAsync(encounterIds, cancellationToken);
        await CheckRevertsAsync(reader, submissions.Values, cancellationToken);

        PortableEncounterFacts Encounter(PortableRow row, string field = "encounterId") =>
            encounters.TryGetValue(row.Id<EncounterId>(field), out var facts) ? facts : throw row.Violation(field, "reference.missing");

        void SamePatient(PortableRow row, PortableEncounterFacts facts)
        {
            if (row.Id<PatientId>("patientId") != facts.Patient)
            {
                throw row.Violation("patientId", "billing_link.encounter_mismatch");
            }
        }

        foreach (var row in submissions.Values)
        {
            // 通常の書き込みは、患者・診療日・担当医・診療科を受付から写す（14.5 の (A)）。
            var facts = Encounter(row);
            SamePatient(row, facts);
            if (row.Date("serviceDate") != facts.ServiceDate)
            {
                throw row.Violation("serviceDate", "billing_link.encounter_mismatch");
            }

            if (row.Id<StaffId>("attendingPhysician") != facts.AttendingPhysician)
            {
                throw row.Violation("attendingPhysician", "billing_link.encounter_mismatch");
            }

            if (row.NullableId<DepartmentId>("departmentId") is { } department && department != facts.Department)
            {
                throw row.Violation("departmentId", "billing_link.encounter_mismatch");
            }
        }

        var linkedEncounters = new HashSet<EncounterId>();
        foreach (var row in visitLinks)
        {
            var facts = Encounter(row);
            SamePatient(row, facts);

            // 中途データの送信と「会計待ち」の印は結び付けの診療日を使うので、受付の診療日と違う結び付けは、別の日のレセコンの受付に送る道になる（14.5 の (A)）。
            if (row.Date("serviceDate") != facts.ServiceDate)
            {
                throw row.Violation("serviceDate", "billing_link.encounter_mismatch");
            }

            var code = row.Text("receiptDepartmentCode");
            if (row.Text("owner") == Owners.Zero)
            {
                // zero の結び付けは、同じ受付の来院の送信の、受理か一致した照会の結果と同じトランザクションで作る（14.5 の (B)）。
                var source = row.Uuid("sourceAttemptId");
                if (!attempts.TryGetValue(source, out var attempt) || !submissions.TryGetValue(attempt.Uuid("submissionId"), out var submission)
                    || submission.Text("kind") != VisitRegistration || submission.Id<EncounterId>("encounterId") != row.Id<EncounterId>("encounterId")
                    || !results.TryGetValue(source, out var result) || !LinkingOutcomes.Contains(result.Text("outcome"))
                    || result.NullableText("externalVisitRef") != row.Text("externalVisitRef"))
                {
                    throw row.Violation("sourceAttemptId", "billing_link.visit_link_source_mismatch");
                }

                if (submission.Text("departmentCode") != code)
                {
                    throw row.Violation("receiptDepartmentCode", "billing_link.visit_link_department_mismatch");
                }
            }
            else if (!departmentChains.TryGetValue(facts.Department.Value, out var chain) || chain.All(d => d.Text("receiptDepartmentCode") != code))
            {
                // receipt_system の結び付けは、受付の診療科の対応の符号と同じときだけ作る。どの時点の対応かまでは決めない（14.5 の (B)）。
                throw row.Violation("receiptDepartmentCode", "billing_link.visit_link_department_mismatch");
            }

            if (row.Text("owner") == Owners.Zero)
            {
                linkedEncounters.Add(row.Id<EncounterId>("encounterId"));
            }
        }

        // 送信の台帳と受付の結び付けがそろって入る（受入条件2）：zero の来院の送信に受理・一致した照会の結果があれば、その受付に zero の結び付けがある。
        foreach (var (attemptId, result) in results)
        {
            var submission = submissions[attempts[attemptId].Uuid("submissionId")];
            if (submission.Text("kind") == VisitRegistration && submission.NullableText("owner") == Owners.Zero && LinkingOutcomes.Contains(result.Text("outcome"))
                && !linkedEncounters.Contains(submission.Id<EncounterId>("encounterId")))
            {
                throw submission.Violation("encounterId", "billing_link.visit_link_missing");
            }
        }

        // 受付の遷移 billing_submitted の sourceId は、書き出しの中の、同じ受付の来院か中途データの送信（14.5 の (A)）。
        foreach (var transition in transitions)
        {
            if (transition.Submission is not { } source || !submissions.TryGetValue(source, out var submission)
                || submission.Id<EncounterId>("encounterId") != transition.Encounter || submission.Text("kind") is not (VisitRegistration or MedicalData))
            {
                throw new PortableImportException(ReceptionStatusChangePath, null, "sourceId", "billing_link.status_source_mismatch");
            }
        }

        // 逆向き：zero の来院の送信がある受付には、会計待ちへの遷移がある（送信と遷移は1つのトランザクションで書く。visit-flow.md 6.5）。
        // 来院を送れるのは診察終了の受付だけで、会計待ちからほかの状態へ戻る遷移はないので、通常の書き込みではこの組が必ずそろう。
        var transitioned = transitions.Select(t => t.Encounter).ToHashSet();
        foreach (var submission in submissions.Values)
        {
            if (submission.Text("kind") == VisitRegistration && submission.NullableText("owner") == Owners.Zero
                && !transitioned.Contains(submission.Id<EncounterId>("encounterId")))
            {
                throw submission.Violation("encounterId", "billing_link.status_transition_missing");
            }
        }

        // 4. 印・「直した」・設定・照合・閲覧の記録。
        foreach (var row in reader.Rows(AwaitingBillingMark))
        {
            _ = Actor(row, "triedByKind", "triedBy", "triedAt", Operation.BillingOperate, linkKinds);
        }

        var resolutions = new SortedDictionary<long, PortableRow>();
        foreach (var row in reader.Rows(ManualResolution))
        {
            var seq = row.Number("seq");
            if (seq is < 1 or > MaxImportedSeq)
            {
                throw row.Violation("seq", "value.out_of_range");
            }

            if (!resolutions.TryAdd(seq, row))
            {
                throw row.Violation("seq", "value.duplicate");
            }

            SamePatient(row, Encounter(row));
            Staff(row, "resolvedBy", "resolvedAt", Operation.BillingOperate);
        }

        await ValidatePrescriptionReferencesAsync(reader, submissions, resolutions.Values, formatVersion, cancellationToken);
        await ValidateDiseaseReferencesAsync(reader, submissions, resolutions.Values, formatVersion, cancellationToken);
        await ValidateLabReferencesAsync(reader, submissions, resolutions.Values, cancellationToken);
        await ValidateNutritionReferencesAsync(reader, submissions, resolutions.Values, cancellationToken);

        var settings = await ValidateSettingsAsync(reader, staffUses, cancellationToken);

        var itemsByRun = reader.Rows(ReconciliationItem).GroupBy(r => r.Uuid("runId")).ToDictionary(g => g.Key, g => g.ToList());
        var runs = new HashSet<Guid>();
        foreach (var row in reader.Rows(ReconciliationRun))
        {
            var id = row.Uuid("id");
            runs.Add(id);
            var items = itemsByRun.TryGetValue(id, out var list) ? list : [];
            if (row.Number("itemCount") != items.Count || !items.Select(i => i.Number("seq")).Order().SequenceEqual(Enumerable.Range(1, items.Count).Select(i => (long)i)))
            {
                throw row.Violation("itemCount", "billing_link.reconciliation_count_mismatch");
            }

            _ = Actor(row, "initiator", "reconciledBy", "reconciledAt", Operation.BillingOperate, BillingActorKinds.Staff, BillingActorKinds.Scheduled);
        }

        foreach (var row in reader.Rows(ReconciliationItem))
        {
            if (!runs.Contains(row.Uuid("runId")))
            {
                throw row.Violation("runId", "reference.missing");
            }

            if (row.NullableId<EncounterId>("encounterId") is not null)
            {
                var facts = Encounter(row);
                if (row.NullableId<PatientId>("patientId") is { } patient && patient != facts.Patient)
                {
                    throw row.Violation("patientId", "billing_link.encounter_mismatch");
                }
            }

            if (row.NullableId<EncounterId>("relatedEncounterId") is not null)
            {
                _ = Encounter(row, "relatedEncounterId");
            }
        }

        var views = reader.Rows(ReceiptVisitListView);
        var filtered = views.Where(v => !v.IsNull("patientFilterId")).ToList();
        var missingFiltered = await patientCheck.FindMissingAsync(filtered.Select(v => v.Id<PatientId>("patientFilterId")).ToList(), cancellationToken);
        if (filtered.FirstOrDefault(v => missingFiltered.Contains(v.Id<PatientId>("patientFilterId"))) is { } orphanView)
        {
            throw orphanView.Violation("patientFilterId", "reference.missing");
        }

        foreach (var row in views)
        {
            Staff(row, "viewedBy", "viewedAt", Operation.BillingOperate);
        }

        var settlement = await ValidateSettlementAsync(reader, visitLinks, Encounter, SamePatient, Staff, cancellationToken);

        var combinationLinks = await ValidateInsuranceCombinationsAsync(reader, formatVersion, patientLinks, Staff, cancellationToken);

        await staffCheck.RequireAllAsync(staffUses, cancellationToken);

        // 受付の遷移 billing_submitted を行った職員は、sourceId の送信を依頼した職員（通常の書き込みでは、送信と遷移を同じトランザクションで同じ職員が書く。
        // visit-flow.md 6.5）。送信の requestedBy はすぐ上で時点の billing.operate を確かめたので、これで遷移の書き手の権限も確かめたことになる（3.3節・14.5 の (B)）。
        // 送信の職員の確かめ（role.not_held_at_time）を先に出すため、職員の確かめの後に置く。sourceId は上で送信を指すことを確かめてある。
        // 版5の規則（billing-automation.md 15.3）：送信の主体の種類で先に分ける。送信が staff なら遷移も staff で、changedBy が送信の requestedBy と同じ。
        // 送信が自動の種類（auto_on_finalize）なら遷移は system（changedBy は null）。食い違えば拒む（自動の送信の遷移を「職員なし同士」で黙って通さない）。
        foreach (var transition in transitions)
        {
            var submission = submissions[transition.Submission!.Value];
            var staffSubmission = (formatVersion >= AutomationSinceVersion ? submission.Text("requestedByKind") : BillingActorKinds.Staff) == BillingActorKinds.Staff;
            var matches = staffSubmission
                ? transition.ChangedByKind == "staff" && transition.ChangedBy is { } by && by == submission.Id<StaffId>("requestedBy")
                : transition.ChangedByKind == "system" && transition.ChangedBy is null;
            if (!matches)
            {
                throw new PortableImportException(ReceptionStatusChangePath, null, "changedBy", StatusChangedByMismatchRule);
            }
        }

        var automation = ValidateAutomation(reader, formatVersion, submissions, attempts, row => Encounter(row));

        // ---- 入れる（親から子へ。14.5 の冒頭の順） ----

        foreach (var row in patientLinks)
        {
            await Exec("""
                INSERT INTO billing_link.patient_link (id, tenant_id, patient_id, external_patient_number, linked_at, linked_by, verification, replaces_link_id, reason)
                VALUES (@id, @tenant, @patient, @number, @at, @by, @verification, @replaces, @reason)
                """, cancellationToken, ("id", row.Uuid("id")), ("patient", row.Uuid("patientId")), ("number", row.Text("externalPatientNumber")),
                ("at", row.Timestamp("linkedAt")), ("by", row.Uuid("linkedBy")), ("verification", row.Text("verification")),
                ("replaces", row.NullableUuid("replacesLinkId")), ("reason", row.NullableText("reason")));
        }

        // 作り直す：患者ごとのいまの対応 ＝ その患者の対応の行（14.4）。
        foreach (var row in patientLinks)
        {
            await Exec("""
                INSERT INTO billing_link.patient_link_current (tenant_id, patient_id, link_id, external_patient_number) VALUES (@tenant, @patient, @link, @number)
                """, cancellationToken, ("patient", row.Uuid("patientId")), ("link", row.Uuid("id")), ("number", row.Text("externalPatientNumber")));
        }

        foreach (var chain in physicianChains.Values)
        {
            foreach (var row in chain)
            {
                await Exec("""
                    INSERT INTO billing_link.physician_link (id, tenant_id, staff_id, receipt_physician_code, linked_at, linked_by, replaces_link_id, reason)
                    VALUES (@id, @tenant, @staff, @code, @at, @by, @replaces, @reason)
                    """, cancellationToken, ("id", row.Uuid("id")), ("staff", row.Uuid("staffId")), ("code", row.Text("receiptPhysicianCode")),
                    ("at", row.Timestamp("linkedAt")), ("by", row.Uuid("linkedBy")), ("replaces", row.NullableUuid("replacesLinkId")), ("reason", row.NullableText("reason")));
            }

            // 作り直す：鎖の先頭（ほかの行から置き換えられていない行）がいまの対応（14.4）。
            var head = chain[^1];
            await Exec("""
                INSERT INTO billing_link.physician_link_current (tenant_id, staff_id, link_id, receipt_physician_code) VALUES (@tenant, @staff, @link, @code)
                """, cancellationToken, ("staff", head.Uuid("staffId")), ("link", head.Uuid("id")), ("code", head.Text("receiptPhysicianCode")));
        }

        foreach (var chain in departmentChains.Values)
        {
            foreach (var row in chain)
            {
                await Exec("""
                    INSERT INTO billing_link.department_link (id, tenant_id, department_id, receipt_department_code, linked_at, linked_by, replaces_link_id, reason)
                    VALUES (@id, @tenant, @department, @code, @at, @by, @replaces, @reason)
                    """, cancellationToken, ("id", row.Uuid("id")), ("department", row.Uuid("departmentId")), ("code", row.Text("receiptDepartmentCode")),
                    ("at", row.Timestamp("linkedAt")), ("by", row.Uuid("linkedBy")), ("replaces", row.NullableUuid("replacesLinkId")), ("reason", row.NullableText("reason")));
            }

            var head = chain[^1];
            await Exec("""
                INSERT INTO billing_link.department_link_current (tenant_id, department_id, link_id, receipt_department_code) VALUES (@tenant, @department, @link, @code)
                """, cancellationToken, ("department", head.Uuid("departmentId")), ("link", head.Uuid("id")), ("code", head.Text("receiptDepartmentCode")));
        }

        // 来院の送信 → その試行 → 結果 → 結び付け → 中途データ・削除・取消の送信（種類と世代の順）→ その試行・結果。
        var visitSubmissions = submissions.Values.Where(r => r.Text("kind") == VisitRegistration).ToList();
        var otherSubmissions = submissions.Values.Where(r => r.Text("kind") != VisitRegistration)
            .OrderBy(r => KindOrder(r.Text("kind"))).ThenBy(r => r.Number32("generation")).ToList();
        await InsertSubmissionsAsync(visitSubmissions, attempts, results, formatVersion, cancellationToken);
        foreach (var row in visitLinks)
        {
            await Exec("""
                INSERT INTO billing_link.visit_link
                  (id, tenant_id, encounter_id, patient_id, patient_link_id, external_patient_number, service_date, receipt_department_code, external_visit_ref, owner,
                   source_attempt_id, source_attempt_kind, linked_at, linked_by, linked_by_kind)
                VALUES (@id, @tenant, @encounter, @patient, @link, @number, @date, @code, @ref, @owner, @source, @sourceKind, @at, @by, @byKind)
                """, cancellationToken, ("id", row.Uuid("id")), ("encounter", row.Uuid("encounterId")), ("patient", row.Uuid("patientId")),
                ("link", row.Uuid("patientLinkId")), ("number", row.Text("externalPatientNumber")), ("date", row.Date("serviceDate")),
                ("code", row.Text("receiptDepartmentCode")), ("ref", row.Text("externalVisitRef")), ("owner", row.Text("owner")),
                ("source", row.NullableUuid("sourceAttemptId")), ("sourceKind", row.NullableText("sourceAttemptKind")), ("at", row.Timestamp("linkedAt")),
                ("by", row.NullableUuid("linkedBy")), ("byKind", KindOf(row, "linkedByKind", formatVersion)));
        }

        await InsertSubmissionsAsync(otherSubmissions, attempts, results, formatVersion, cancellationToken);

        foreach (var row in reader.Rows(DrugItem))
        {
            await Exec("""
                INSERT INTO billing_link.submission_drug_item
                  (tenant_id, submission_id, submission_kind, item_no, prescription_id, prescription_version_id, line_no, drug_code, drug_claim_code, drug_name,
                   dispensing, route, dose_mode, dose_amount, dose_unit, dose_substance, dose_per, usage_code, times_per_day, duration_kind, duration_value, conversions)
                VALUES (@tenant, @submission, @kind, @item, @rx, @rxVersion, @line, @drug, @claim, @name, @dispensing, @route, @mode, @amount, @unit, @substance,
                        @per, @usage, @times, @durationKind, @durationValue, @conversions)
                """, cancellationToken, ("submission", row.Uuid("submissionId")), ("kind", row.Text("submissionKind")), ("item", row.Number16("itemNo")),
                ("rx", row.Uuid("prescriptionId")), ("rxVersion", row.Uuid("prescriptionVersionId")), ("line", row.Number16("lineNo")),
                ("drug", row.Text("drugCode")), ("claim", row.Text("drugClaimCode")), ("name", row.Text("drugName")), ("dispensing", row.Text("dispensing")),
                ("route", row.Text("route")), ("mode", row.Text("doseMode")), ("amount", Amount(row, "doseAmount")), ("unit", row.Text("doseUnit")),
                ("substance", row.Text("doseSubstance")), ("per", row.Text("dosePer")), ("usage", row.Text("usageCode")),
                ("times", row.IsNull("timesPerDay") ? null : row.Number16("timesPerDay")), ("durationKind", row.Text("durationKind")),
                ("durationValue", row.Number32("durationValue")), ("conversions", row.TextArray("conversions")));
        }

        foreach (var row in reader.Rows(DrugItemTiming))
        {
            await Exec("""
                INSERT INTO billing_link.submission_drug_item_timing (tenant_id, submission_id, item_no, item_dose_mode, timing, amount)
                VALUES (@tenant, @submission, @item, @mode, @timing, @amount)
                """, cancellationToken, ("submission", row.Uuid("submissionId")), ("item", row.Number16("itemNo")), ("mode", row.Text("itemDoseMode")),
                ("timing", row.Text("timing")), ("amount", Amount(row, "amount") ?? throw row.Violation("amount", "value.required")));
        }

        foreach (var row in reader.Rows(DiseaseItem))
        {
            await Exec("""
                INSERT INTO billing_link.submission_disease_item
                  (tenant_id, submission_id, submission_kind, item_no, disease_id, disease_version_id, disease_claim_code, disease_name, modifier_codes,
                   started_on, suspected, is_primary, outcome, outcome_on)
                VALUES (@tenant, @submission, @kind, @item, @disease, @version, @claim, @name, @modifiers, @started, @suspected, @primary, @outcome, @outcomeOn)
                """, cancellationToken, ("submission", row.Uuid("submissionId")), ("kind", row.Text("submissionKind")), ("item", row.Number16("itemNo")),
                ("disease", row.Uuid("diseaseId")), ("version", row.Uuid("diseaseVersionId")), ("claim", row.Text("diseaseClaimCode")),
                ("name", row.NullableText("diseaseName")), ("modifiers", row.TextArray("modifierCodes")), ("started", row.Date("startedOn")),
                ("suspected", row.Bool("suspected")), ("primary", row.Bool("isPrimary")), ("outcome", row.Text("outcome")),
                ("outcomeOn", row.IsNull("outcomeOn") ? null : row.Date("outcomeOn")));
        }

        foreach (var row in reader.Rows(LabItem))
        {
            await Exec("""
                INSERT INTO billing_link.submission_lab_item
                  (tenant_id, submission_id, submission_kind, item_no, lab_order_id, lab_order_version_id, order_item_no, send_trigger, test_code, test_claim_code,
                   test_name, destination)
                VALUES (@tenant, @submission, @kind, @item, @order, @version, @line, @trigger, @code, @claim, @name, @destination)
                """, cancellationToken, ("submission", row.Uuid("submissionId")), ("kind", row.Text("submissionKind")), ("item", row.Number16("itemNo")),
                ("order", row.Uuid("labOrderId")), ("version", row.Uuid("labOrderVersionId")), ("line", row.Number16("orderItemNo")),
                ("trigger", row.Text("sendTrigger")), ("code", row.Text("testCode")), ("claim", row.Text("testClaimCode")), ("name", row.Text("testName")),
                ("destination", row.Text("destination")));
        }

        foreach (var row in reader.Rows(NutritionItem))
        {
            await Exec("""
                INSERT INTO billing_link.submission_nutrition_item
                  (tenant_id, submission_id, submission_kind, item_no, record_id, record_version_id, record_version_number, guided_at, guidance_minutes, guidance_form,
                   nutrition_request_id, recorded_by)
                VALUES (@tenant, @submission, @kind, @item, @record, @version, @number, @at, @minutes, @form, @request, @by)
                """, cancellationToken, ("submission", row.Uuid("submissionId")), ("kind", row.Text("submissionKind")), ("item", row.Number16("itemNo")),
                ("record", row.Uuid("recordId")), ("version", row.Uuid("recordVersionId")), ("number", row.Number32("recordVersionNumber")),
                ("at", row.Timestamp("guidedAt")), ("minutes", row.Number16("guidanceMinutes")), ("form", row.Text("guidanceForm")),
                ("request", row.NullableUuid("nutritionRequestId")), ("by", row.Uuid("recordedBy")));
        }

        foreach (var row in reader.Rows(AwaitingBillingMark))
        {
            await Exec("""
                INSERT INTO billing_link.awaiting_billing_mark
                  (id, tenant_id, submission_id, submission_kind, visit_link_id, outcome, error_code, tried_at, tried_by, tried_by_kind)
                VALUES (@id, @tenant, @submission, @kind, @link, @outcome, @code, @at, @by, @byKind)
                """, cancellationToken, ("id", row.Uuid("id")), ("submission", row.Uuid("submissionId")), ("kind", row.Text("submissionKind")),
                ("link", row.Uuid("visitLinkId")), ("outcome", row.Text("outcome")), ("code", row.NullableText("errorCode")), ("at", row.Timestamp("triedAt")),
                ("by", row.NullableUuid("triedBy")), ("byKind", KindOf(row, "triedByKind", formatVersion)));
        }

        // 「直した」の記録は、書き出しの seq の順に入れ、取り込み先の連番で振り直す（14.4。access.staff_role_change と同じ。#384）。
        foreach (var row in resolutions.Values)
        {
            await Exec("""
                INSERT INTO billing_link.manual_resolution
                  (id, tenant_id, encounter_id, patient_id, kind, submission_id, visit_link_id, record_change_count, prescription_versions, disease_versions, note,
                   idempotency_key, resolved_at, resolved_by, lab_order_versions, nutrition_record_versions)
                VALUES (@id, @tenant, @encounter, @patient, @kind, @submission, @link, @count, @rx, @disease, @note, @key, @at, @by, @labs, @nutrition)
                """, cancellationToken, ("id", row.Uuid("id")), ("encounter", row.Uuid("encounterId")), ("patient", row.Uuid("patientId")),
                ("kind", row.Text("kind")), ("submission", row.NullableUuid("submissionId")), ("link", row.NullableUuid("visitLinkId")),
                ("count", row.IsNull("recordChangeCount") ? null : row.Number32("recordChangeCount")), ("rx", row.NullableUuidArray("prescriptionVersions")),
                ("disease", row.NullableUuidArray("diseaseVersions")), ("note", row.NullableText("note")), ("key", row.Uuid("idempotencyKey")),
                ("at", row.Timestamp("resolvedAt")), ("by", row.Uuid("resolvedBy")), ("labs", row.NullableUuidArray("labOrderVersions")),
                ("nutrition", row.NullableUuidArray("nutritionRecordVersions")));
        }

        foreach (var row in settings)
        {
            await Exec("""
                INSERT INTO billing_link.setting_change (id, tenant_id, key, revision, old_value, value, reason, changed_by, changed_at)
                VALUES (@id, @tenant, @key, @revision, @old, @value, @reason, @by, @at)
                """, cancellationToken, ("id", row.Uuid("id")), ("key", row.Text("key")), ("revision", row.Number("revision")), ("old", row.NullableText("oldValue")),
                ("value", row.NullableText("value")), ("reason", row.Text("reason")), ("by", row.Uuid("changedBy")), ("at", row.Timestamp("changedAt")));
        }

        foreach (var row in reader.Rows(ReconciliationRun))
        {
            await Exec("""
                INSERT INTO billing_link.reconciliation_run
                  (id, tenant_id, service_date, owner, outcome, unknown_cause, item_count, reconciled_at, reconciled_by, initiator)
                VALUES (@id, @tenant, @date, @owner, @outcome, @cause, @count, @at, @by, @initiator)
                """, cancellationToken, ("id", row.Uuid("id")), ("date", row.Date("serviceDate")), ("owner", row.Text("owner")), ("outcome", row.Text("outcome")),
                ("cause", row.NullableText("unknownCause")), ("count", row.Number32("itemCount")), ("at", row.Timestamp("reconciledAt")), ("by", row.NullableUuid("reconciledBy")),
                ("initiator", KindOf(row, "initiator", formatVersion)));
        }

        foreach (var row in reader.Rows(ReconciliationItem))
        {
            await Exec("""
                INSERT INTO billing_link.reconciliation_item
                  (id, tenant_id, run_id, seq, kind, encounter_id, patient_id, submission_id, visit_link_id, external_visit_ref, zero_visit_state,
                   zero_encounter_cancelled, reasons, owner_split_sign, encounter_already_linked_unknown, receipt_patient_number, receipt_department_code,
                   receipt_physician_code, receipt_visit_time, related_encounter_id)
                VALUES (@id, @tenant, @run, @seq, @kind, @encounter, @patient, @submission, @link, @ref, @state, @cancelled, @reasons, @split, @alreadyLinked,
                        @number, @department, @physician, @time, @related)
                """, cancellationToken, ("id", row.Uuid("id")), ("run", row.Uuid("runId")), ("seq", row.Number32("seq")), ("kind", row.Text("kind")),
                ("encounter", row.NullableUuid("encounterId")), ("patient", row.NullableUuid("patientId")), ("submission", row.NullableUuid("submissionId")),
                ("link", row.NullableUuid("visitLinkId")), ("ref", row.NullableText("externalVisitRef")), ("state", row.NullableText("zeroVisitState")),
                ("cancelled", row.Bool("zeroEncounterCancelled")), ("reasons", row.TextArray("reasons")), ("split", row.Bool("ownerSplitSign")),
                ("alreadyLinked", row.Bool("encounterAlreadyLinkedUnknown")), ("number", row.NullableText("receiptPatientNumber")),
                ("department", row.NullableText("receiptDepartmentCode")), ("physician", row.NullableText("receiptPhysicianCode")),
                ("time", row.NullableTime("receiptVisitTime")), ("related", row.NullableUuid("relatedEncounterId")));
        }

        foreach (var row in views)
        {
            await Exec("""
                INSERT INTO billing_link.receipt_visit_list_view (id, tenant_id, service_date, patient_filter_id, shown_patient_count, unmatched_row_count, viewed_at, viewed_by)
                VALUES (@id, @tenant, @date, @patient, @shown, @unmatched, @at, @by)
                """, cancellationToken, ("id", row.Uuid("id")), ("date", row.Date("serviceDate")), ("patient", row.NullableUuid("patientFilterId")),
                ("shown", row.Number32("shownPatientCount")), ("unmatched", row.Number32("unmatchedRowCount")), ("at", row.Timestamp("viewedAt")),
                ("by", row.Uuid("viewedBy")));
        }

        await InsertAutomationAsync(automation, settings, submissions, attempts, results, cancellationToken);
        await InsertSettlementAsync(reader, settlement, cancellationToken);
        await InsertInsuranceCombinationsAsync(reader, combinationLinks, cancellationToken);
    }

    /// <summary>
    /// 会計の結果の照会と会計済みの行の確かめ（billing-link-m3.md 14.11、#542）。照会・会計済みの患者は受付の患者、照会の結び付けは書き出しの中の同じ受付の結び付け、
    /// 伝票・会計済みに使った伝票は書き出しの中の照会・記録を指す。会計済みの記録と受付の遷移 settlement_confirmed は1対1に対応し、遷移の主体は記録の職員
    /// （通常の書き込みでは同じトランザクションで同じ職員が書く。14.6）。同じ受付の二重の会計済み・別の受付で使った伝票は DB の一意の制約が止める。
    /// </summary>
    private async Task<List<PortableRow>> ValidateSettlementAsync(
        IPortableReader reader, IReadOnlyList<PortableRow> visitLinks, Func<PortableRow, string, PortableEncounterFacts> encounter,
        Action<PortableRow, PortableEncounterFacts> samePatient, Action<PortableRow, string, string, Operation?> staff, CancellationToken cancellationToken)
    {
        var linkEncounters = visitLinks.ToDictionary(r => r.Uuid("id"), r => r.Id<EncounterId>("encounterId"));
        var inquiries = new Dictionary<Guid, PortableRow>();
        var bySeq = new SortedDictionary<long, PortableRow>();
        foreach (var row in reader.Rows(SettlementInquiry))
        {
            var seq = row.Number("seq");
            if (seq is < 1 or > MaxImportedSeq)
            {
                throw row.Violation("seq", "value.out_of_range");
            }

            if (!inquiries.TryAdd(row.Uuid("id"), row))
            {
                throw row.Violation("id", "value.duplicate");
            }

            if (!bySeq.TryAdd(seq, row))
            {
                throw row.Violation("seq", "value.duplicate");
            }

            samePatient(row, encounter(row, "encounterId"));
            if (!linkEncounters.TryGetValue(row.Uuid("visitLinkId"), out var linked) || linked != row.Id<EncounterId>("encounterId"))
            {
                throw row.Violation("visitLinkId", "billing_link.encounter_mismatch");
            }

            staff(row, "inquiredBy", "inquiredAt", Operation.BillingOperate);
        }

        foreach (var row in reader.Rows(SettlementInvoice))
        {
            if (!inquiries.ContainsKey(row.Uuid("inquiryId")))
            {
                throw row.Violation("inquiryId", "reference.missing");
            }
        }

        var confirmations = new Dictionary<Guid, PortableRow>();
        foreach (var row in reader.Rows(SettlementConfirmation))
        {
            if (!confirmations.TryAdd(row.Uuid("id"), row))
            {
                throw row.Violation("id", "value.duplicate");
            }

            samePatient(row, encounter(row, "encounterId"));
            if (!inquiries.TryGetValue(row.Uuid("inquiryId"), out var inquiry) || inquiry.Id<EncounterId>("encounterId") != row.Id<EncounterId>("encounterId"))
            {
                throw row.Violation("inquiryId", "billing_link.encounter_mismatch");
            }

            staff(row, "confirmedBy", "confirmedAt", Operation.BillingOperate);
        }

        foreach (var row in reader.Rows(SettlementConfirmedInvoice))
        {
            if (!confirmations.ContainsKey(row.Uuid("confirmationId")))
            {
                throw row.Violation("confirmationId", "reference.missing");
            }
        }

        // 受付の遷移 settlement_confirmed と会計済みの記録の1対1（どちらかだけがあると、取り込み先で会計済みの根拠がない受付か、会計済みでない受付の記録になる）。
        var transitions = await encounterCheck.GetSettlementConfirmedTransitionsAsync(cancellationToken);
        var matched = new HashSet<Guid>();
        foreach (var transition in transitions)
        {
            if (transition.Confirmation is not { } id || !confirmations.TryGetValue(id, out var confirmation)
                || confirmation.Id<EncounterId>("encounterId") != transition.Encounter || transition.ChangedBy != confirmation.Id<StaffId>("confirmedBy")
                || !matched.Add(id))
            {
                throw new PortableImportException(ReceptionStatusChangePath, null, "sourceId", SettlementTransitionMismatchRule);
            }
        }

        if (confirmations.Values.FirstOrDefault(c => !matched.Contains(c.Uuid("id"))) is { } orphan)
        {
            throw orphan.Violation("id", SettlementTransitionMismatchRule);
        }

        return [.. bySeq.Values];
    }

    /// <summary>照会は書き出しの seq の順に入れて振り直す。伝票・会計済みの記録・使った伝票はその後に入れる（親から子へ）。</summary>
    private async Task InsertSettlementAsync(IPortableReader reader, List<PortableRow> inquiries, CancellationToken cancellationToken)
    {
        foreach (var row in inquiries)
        {
            await Exec("""
                INSERT INTO billing_link.settlement_inquiry
                  (id, tenant_id, encounter_id, patient_id, visit_link_id, external_patient_number, service_date, receipt_department_code, outcome, cause,
                   candidate_count, inquired_at, inquired_by)
                VALUES (@id, @tenant, @encounter, @patient, @link, @number, @date, @department, @outcome, @cause, @count, @at, @by)
                """, cancellationToken, ("id", row.Uuid("id")), ("encounter", row.Uuid("encounterId")), ("patient", row.Uuid("patientId")),
                ("link", row.Uuid("visitLinkId")), ("number", row.Text("externalPatientNumber")), ("date", row.Date("serviceDate")),
                ("department", row.Text("receiptDepartmentCode")), ("outcome", row.Text("outcome")), ("cause", row.NullableText("cause")),
                ("count", row.IsNull("candidateCount") ? null : row.Number32("candidateCount")), ("at", row.Timestamp("inquiredAt")), ("by", row.Uuid("inquiredBy")));
        }

        foreach (var row in reader.Rows(SettlementInvoice))
        {
            await Exec("""
                INSERT INTO billing_link.settlement_invoice
                  (tenant_id, inquiry_id, seq, invoice_number, group_invoice_number, billed_amount, paid_amount, unpaid_amount)
                VALUES (@tenant, @inquiry, @seq, @number, @group, @billed, @paid, @unpaid)
                """, cancellationToken, ("inquiry", row.Uuid("inquiryId")), ("seq", row.Number32("seq")), ("number", row.Text("invoiceNumber")),
                ("group", row.NullableText("groupInvoiceNumber")), ("billed", row.NullableNumber("billedAmount")), ("paid", row.NullableNumber("paidAmount")),
                ("unpaid", row.NullableNumber("unpaidAmount")));
        }

        foreach (var row in reader.Rows(SettlementConfirmation))
        {
            await Exec("""
                INSERT INTO billing_link.settlement_confirmation (id, tenant_id, encounter_id, patient_id, inquiry_id, mode, idempotency_key, confirmed_at, confirmed_by)
                VALUES (@id, @tenant, @encounter, @patient, @inquiry, @mode, @key, @at, @by)
                """, cancellationToken, ("id", row.Uuid("id")), ("encounter", row.Uuid("encounterId")), ("patient", row.Uuid("patientId")),
                ("inquiry", row.Uuid("inquiryId")), ("mode", row.Text("mode")), ("key", row.NullableUuid("idempotencyKey")), ("at", row.Timestamp("confirmedAt")),
                ("by", row.Uuid("confirmedBy")));
        }

        foreach (var row in reader.Rows(SettlementConfirmedInvoice))
        {
            await Exec("""
                INSERT INTO billing_link.settlement_confirmed_invoice (tenant_id, confirmation_id, invoice_number) VALUES (@tenant, @confirmation, @number)
                """, cancellationToken, ("confirmation", row.Uuid("confirmationId")), ("number", row.Text("invoiceNumber")));
        }
    }

    /// <summary>Reception の遷移のファイル（拒んだ理由の出力に使う。値は出さない）。</summary>
    private const string ReceptionStatusChangePath = "reception/encounter_status_change.ndjson";

    /// <summary>
    /// 明細と「直した」の記録が指す処方の版（tenant-export.md 15.5 の (C)、#447。HZ-308・HZ-306）。版が取り込む医療機関の中に見えない（書き出しにない版、
    /// 別の医療機関の版）なら reference.missing、見えるが処方・患者・受付・行・薬のコードのどれかが違えば billing_link.drug_item_prescription_mismatch。
    /// 符号を分けるのは、Orders の口が医療機関の分離を守っていることを細工の試験の符号で確かめるため。形の版6以下の書き出し（処方がない）は確かめず、
    /// 処方を指す行の件数だけを知らせる（明細の処方は範囲の外の参照のまま入る）。
    /// </summary>
    private async Task ValidatePrescriptionReferencesAsync(
        IPortableReader reader, Dictionary<Guid, PortableRow> submissions, IEnumerable<PortableRow> resolutions, int formatVersion, CancellationToken cancellationToken)
    {
        var drugItems = reader.Rows(DrugItem);
        var resolutionRows = resolutions.Where(r => r.NullableUuidArray("prescriptionVersions") is { Length: > 0 }).ToList();
        if (formatVersion < OrdersPortability.SinceFormatVersion)
        {
            var count = drugItems.Count + resolutionRows.Count;
            if (count > 0)
            {
                _notices.Add(new PortableNotice(DrugItem.Name, null, PrescriptionNotInExportRule, count));
            }

            return;
        }

        var versionIds = drugItems.Select(r => r.Id<PrescriptionVersionId>("prescriptionVersionId"))
            .Concat(resolutionRows.SelectMany(r => r.NullableUuidArray("prescriptionVersions")!.Select(PrescriptionVersionId.From)))
            .ToHashSet();
        var facts = await prescriptionCheck.GetVersionsAsync(versionIds, cancellationToken);
        foreach (var row in drugItems)
        {
            if (!facts.TryGetValue(row.Id<PrescriptionVersionId>("prescriptionVersionId"), out var version))
            {
                throw row.Violation("prescriptionVersionId", "reference.missing");
            }

            if (!submissions.TryGetValue(row.Uuid("submissionId"), out var submission))
            {
                throw row.Violation("submissionId", "reference.missing");
            }

            if (version.Prescription != row.Id<PrescriptionId>("prescriptionId") || version.Patient != submission.Id<PatientId>("patientId")
                || version.Encounter != submission.Id<EncounterId>("encounterId")
                || !version.LineDrugCodes.TryGetValue(row.Number16("lineNo"), out var drugCode) || drugCode != row.Text("drugCode"))
            {
                throw row.Violation("prescriptionVersionId", DrugItemPrescriptionMismatchRule);
            }
        }

        foreach (var row in resolutionRows)
        {
            foreach (var id in row.NullableUuidArray("prescriptionVersions")!)
            {
                if (!facts.TryGetValue(PrescriptionVersionId.From(id), out var version))
                {
                    throw row.Violation("prescriptionVersions", "reference.missing");
                }

                if (version.Patient != row.Id<PatientId>("patientId") || version.Encounter != row.Id<EncounterId>("encounterId"))
                {
                    throw row.Violation("prescriptionVersions", DrugItemPrescriptionMismatchRule);
                }
            }
        }
    }

    /// <summary>
    /// 明細と「直した」の記録が指す病名の版（tenant-export.md 16.5 の (C)、#554。HZ-308・HZ-306）。版が取り込む医療機関の中に見えない（書き出しにない版、
    /// 別の医療機関の版）なら reference.missing、見えるが病名・患者・受付・送った値のどれかが違えば billing_link.disease_item_mismatch、同じ送信の中の同じ版の
    /// 2行目は value.duplicate。符号を分けるのは、Orders の口が医療機関の分離を守っていることを細工の試験の符号で確かめるため。
    /// 形の版8以下の書き出し（病名がない）は確かめず、病名を指す行の件数だけを知らせる（明細の病名は範囲の外の参照のまま入る。16.6）。
    /// </summary>
    private async Task ValidateDiseaseReferencesAsync(
        IPortableReader reader, Dictionary<Guid, PortableRow> submissions, IEnumerable<PortableRow> resolutions, int formatVersion, CancellationToken cancellationToken)
    {
        var diseaseItems = reader.Rows(DiseaseItem);
        var resolutionRows = resolutions.Where(r => r.NullableUuidArray("diseaseVersions") is { Length: > 0 }).ToList();
        if (formatVersion < OrdersPortability.DiseaseSinceFormatVersion)
        {
            var count = diseaseItems.Count + resolutionRows.Count;
            if (count > 0)
            {
                _notices.Add(new PortableNotice(DiseaseItem.Name, null, DiseaseNotInExportRule, count));
            }

            return;
        }

        var versionIds = diseaseItems.Select(r => r.Id<DiseaseVersionId>("diseaseVersionId"))
            .Concat(resolutionRows.SelectMany(r => r.NullableUuidArray("diseaseVersions")!.Select(DiseaseVersionId.From)))
            .ToHashSet();
        var facts = await diseaseCheck.GetVersionsAsync(versionIds, cancellationToken);
        var seen = new HashSet<(Guid Submission, DiseaseVersionId Version)>();
        foreach (var row in diseaseItems)
        {
            var versionId = row.Id<DiseaseVersionId>("diseaseVersionId");
            if (!facts.TryGetValue(versionId, out var version))
            {
                throw row.Violation("diseaseVersionId", "reference.missing");
            }

            if (!submissions.TryGetValue(row.Uuid("submissionId"), out var submission))
            {
                throw row.Violation("submissionId", "reference.missing");
            }

            // 送った値は版の値の写し（換算がない。16.5 の (C)）。未コード化の名前は未コード化のときだけ。修飾語コードは順も比べる。
            DateOnly? outcomeOn = row.IsNull("outcomeOn") ? null : row.Date("outcomeOn");
            if (version.Disease != row.Id<DiseaseId>("diseaseId") || version.Patient != submission.Id<PatientId>("patientId")
                || version.Encounter != submission.Id<EncounterId>("encounterId")
                || version.ClaimCode.Value != row.Text("diseaseClaimCode") || version.UncodedName != row.NullableText("diseaseName")
                || !version.ModifierClaimCodes.Select(m => m.Value).SequenceEqual(row.TextArray("modifierCodes"), StringComparer.Ordinal)
                || version.StartedOn != row.Date("startedOn") || version.Suspected != row.Bool("suspected") || version.Primary != row.Bool("isPrimary")
                || DiseaseOutcomeCodes.Of(version.Outcome.Outcome) != row.Text("outcome") || version.Outcome.On != outcomeOn)
            {
                throw row.Violation("diseaseVersionId", DiseaseItemMismatchRule);
            }

            if (!seen.Add((row.Uuid("submissionId"), versionId)))
            {
                throw row.Violation("diseaseVersionId", "value.duplicate");
            }
        }

        // 「直した」の記録は、その受付の ListAsync の版を写す（CorrectionOperations）。版の患者・受付が行の患者・受付と同じ。
        foreach (var row in resolutionRows)
        {
            foreach (var id in row.NullableUuidArray("diseaseVersions")!)
            {
                if (!facts.TryGetValue(DiseaseVersionId.From(id), out var version))
                {
                    throw row.Violation("diseaseVersions", "reference.missing");
                }

                if (version.Patient != row.Id<PatientId>("patientId") || version.Encounter != row.Id<EncounterId>("encounterId"))
                {
                    throw row.Violation("diseaseVersions", DiseaseItemMismatchRule);
                }
            }
        }
    }

    /// <summary>
    /// 送った検査の明細と「直した」の写しが指す指示の版を確かめる（billing-medical-data.md 12.10）。見えない版（別の医療機関の版を含む）は reference.missing、
    /// 見えるが指示・患者・受付・当日・行・送った値（検査の符号・名前・請求用コード・外注か院内か）のどれかが違えば billing_link.lab_item_mismatch。
    /// 件数が NULL の送信（#543 より前の行）を指す明細も lab_item_mismatch（古い行には明細がない）。件数と行の数、同じ送信の中の同じ行の2行目も確かめる。
    /// 版25より前の書き出しには明細も写しもない（0件・NULL として読む）。
    /// </summary>
    private async Task ValidateLabReferencesAsync(
        IPortableReader reader, Dictionary<Guid, PortableRow> submissions, IEnumerable<PortableRow> resolutions, CancellationToken cancellationToken)
    {
        var items = reader.Rows(LabItem);
        var resolutionRows = resolutions.Where(r => r.NullableUuidArray("labOrderVersions") is { Length: > 0 }).ToList();
        var versionIds = items.Select(r => r.Id<LabOrderVersionId>("labOrderVersionId"))
            .Concat(resolutionRows.SelectMany(r => r.NullableUuidArray("labOrderVersions")!.Select(LabOrderVersionId.From)))
            .ToHashSet();
        var facts = await labOrderCheck.GetVersionsAsync(versionIds, cancellationToken);
        var seenLines = new HashSet<(Guid Submission, Guid Version, int Line)>();
        var seenItemNos = new HashSet<(Guid Submission, int ItemNo)>();
        var counts = new Dictionary<Guid, int>();
        foreach (var row in items)
        {
            if (!submissions.TryGetValue(row.Uuid("submissionId"), out var submission))
            {
                throw row.Violation("submissionId", "reference.missing");
            }

            if (submission.IsNull("labItemCount"))
            {
                throw row.Violation("submissionId", LabItemMismatchRule); // 件数 NULL の古い行に明細はない（12.10）
            }

            var versionId = row.Id<LabOrderVersionId>("labOrderVersionId");
            if (!facts.TryGetValue(versionId, out var version))
            {
                throw row.Violation("labOrderVersionId", "reference.missing");
            }

            var line = row.Number16("orderItemNo");
            var item = version.Items.FirstOrDefault(i => i.OrderItemNo == line);
            if (version.LabOrder != row.Id<LabOrderId>("labOrderId") || version.Patient != submission.Id<PatientId>("patientId")
                || version.Encounter != submission.Id<EncounterId>("encounterId") || version.Timing != "same_day" || item is null
                || item.TestCode != row.Text("testCode") || item.TestName != row.Text("testName") || item.ClaimCode != row.Text("testClaimCode")
                || version.Destination != row.Text("destination"))
            {
                throw row.Violation("labOrderVersionId", LabItemMismatchRule);
            }

            if (!seenLines.Add((row.Uuid("submissionId"), versionId.Value, line)) || !seenItemNos.Add((row.Uuid("submissionId"), row.Number16("itemNo"))))
            {
                throw row.Violation("labOrderVersionId", "value.duplicate");
            }

            counts[row.Uuid("submissionId")] = counts.GetValueOrDefault(row.Uuid("submissionId")) + 1;
        }

        foreach (var submission in submissions.Values.Where(s => !s.IsNull("labItemCount")))
        {
            if (submission.Number32("labItemCount") != counts.GetValueOrDefault(submission.Uuid("id")))
            {
                throw submission.Violation("labItemCount", LabItemMismatchRule);
            }
        }

        // 「直した」の写しは、その受付の当日の指示の今の版（CorrectionOperations）。版の患者・受付が行の患者・受付と同じで、当日の指示の版。
        foreach (var row in resolutionRows)
        {
            var seen = new HashSet<Guid>();
            foreach (var id in row.NullableUuidArray("labOrderVersions")!)
            {
                if (!facts.TryGetValue(LabOrderVersionId.From(id), out var version))
                {
                    throw row.Violation("labOrderVersions", "reference.missing");
                }

                if (version.Patient != row.Id<PatientId>("patientId") || version.Encounter != row.Id<EncounterId>("encounterId") || version.Timing != "same_day")
                {
                    throw row.Violation("labOrderVersions", LabItemMismatchRule);
                }

                if (!seen.Add(id))
                {
                    throw row.Violation("labOrderVersions", "value.duplicate");
                }
            }
        }
    }

    /// <summary>
    /// 送った栄養指導の明細と「直した」の写しが指す記録の版を確かめる（billing-medical-data.md 12.10）。見えない版（別の医療機関の版を含む）は reference.missing、
    /// 見えるが記録・種類（nutrition_guidance）・患者・受付・版の番号・指導の日時・時間・形・依頼・書き手のどれかが違えば billing_link.nutrition_item_mismatch。
    /// </summary>
    private async Task ValidateNutritionReferencesAsync(
        IPortableReader reader, Dictionary<Guid, PortableRow> submissions, IEnumerable<PortableRow> resolutions, CancellationToken cancellationToken)
    {
        var items = reader.Rows(NutritionItem);
        var resolutionRows = resolutions.Where(r => r.NullableUuidArray("nutritionRecordVersions") is { Length: > 0 }).ToList();
        var versionIds = items.Select(r => r.Id<RecordVersionId>("recordVersionId"))
            .Concat(resolutionRows.SelectMany(r => r.NullableUuidArray("nutritionRecordVersions")!.Select(RecordVersionId.From)))
            .ToHashSet();
        var facts = await recordVersionCheck.GetVersionsAsync(versionIds, cancellationToken);
        var seenRecords = new HashSet<(Guid Submission, Guid Record)>();
        var seenItemNos = new HashSet<(Guid Submission, int ItemNo)>();
        var counts = new Dictionary<Guid, int>();
        foreach (var row in items)
        {
            if (!submissions.TryGetValue(row.Uuid("submissionId"), out var submission))
            {
                throw row.Violation("submissionId", "reference.missing");
            }

            if (submission.IsNull("nutritionItemCount"))
            {
                throw row.Violation("submissionId", NutritionItemMismatchRule);
            }

            if (!facts.TryGetValue(row.Id<RecordVersionId>("recordVersionId"), out var version))
            {
                throw row.Violation("recordVersionId", "reference.missing");
            }

            var guidedAt = new DateTimeOffset(DateTime.SpecifyKind(row.Timestamp("guidedAt"), DateTimeKind.Utc));
            if (version.Record != row.Id<RecordId>("recordId") || version.RecordType != NutritionGuidanceRecordType
                || version.Patient != submission.Id<PatientId>("patientId") || version.Encounter != submission.Id<EncounterId>("encounterId")
                || version.VersionNumber != row.Number32("recordVersionNumber") || version.ClinicalAt.UtcTicks != guidedAt.UtcTicks
                || version.GuidanceMinutes != row.Number16("guidanceMinutes") || version.GuidanceForm != row.Text("guidanceForm")
                || version.Request?.Value != row.NullableUuid("nutritionRequestId") || version.Author.Value != row.Uuid("recordedBy"))
            {
                throw row.Violation("recordVersionId", NutritionItemMismatchRule);
            }

            if (!seenRecords.Add((row.Uuid("submissionId"), version.Record.Value)) || !seenItemNos.Add((row.Uuid("submissionId"), row.Number16("itemNo"))))
            {
                throw row.Violation("recordId", "value.duplicate");
            }

            counts[row.Uuid("submissionId")] = counts.GetValueOrDefault(row.Uuid("submissionId")) + 1;
        }

        foreach (var submission in submissions.Values.Where(s => !s.IsNull("nutritionItemCount")))
        {
            if (submission.Number32("nutritionItemCount") != counts.GetValueOrDefault(submission.Uuid("id")))
            {
                throw submission.Violation("nutritionItemCount", NutritionItemMismatchRule);
            }
        }

        foreach (var row in resolutionRows)
        {
            var seen = new HashSet<Guid>();
            foreach (var id in row.NullableUuidArray("nutritionRecordVersions")!)
            {
                if (!facts.TryGetValue(RecordVersionId.From(id), out var version))
                {
                    throw row.Violation("nutritionRecordVersions", "reference.missing");
                }

                if (version.RecordType != NutritionGuidanceRecordType || version.Patient != row.Id<PatientId>("patientId")
                    || version.Encounter != row.Id<EncounterId>("encounterId"))
                {
                    throw row.Violation("nutritionRecordVersions", NutritionItemMismatchRule);
                }

                if (!seen.Add(id))
                {
                    throw row.Violation("nutritionRecordVersions", "value.duplicate");
                }
            }
        }
    }

    private static int FormatVersionOf(IPortableReader reader) =>
        reader.ManifestEntry("formatVersion") is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<int>(out var version) ? version : PortableFolderReader.CurrentVersion;

    private static int KindOrder(string kind) => kind switch
    {
        MedicalData => 1,
        MedicalDataDeletion => 2,
        VisitCancellation => 3,
        _ => 4, // 知らない種類は DB の CHECK が拒む
    };

    /// <summary>
    /// 付け替えの鎖（職員・診療科ごと）。根（replacesLinkId が null）がちょうど1つで、すべての行が根からたどれ、1つの行が置き換えられるのは1回だけ
    /// （14.5 の (B)、14.7）。返す一覧は根から先頭への順（入れる順。先頭がいまの対応）。
    /// </summary>
    private static Dictionary<Guid, List<PortableRow>> Chains(IReadOnlyList<PortableRow> rows, string ownerField)
    {
        var result = new Dictionary<Guid, List<PortableRow>>();
        foreach (var group in rows.GroupBy(r => r.Uuid(ownerField)))
        {
            var roots = group.Where(r => r.IsNull("replacesLinkId")).ToList();
            if (roots.Count != 1)
            {
                throw (roots.Count == 0 ? group.First() : roots[1]).Violation("replacesLinkId", "billing_link.link_chain_broken");
            }

            var next = new Dictionary<Guid, PortableRow>();
            foreach (var row in group.Where(r => !r.IsNull("replacesLinkId")))
            {
                if (!next.TryAdd(row.Uuid("replacesLinkId"), row))
                {
                    throw row.Violation("replacesLinkId", "billing_link.link_chain_broken");
                }
            }

            var chain = new List<PortableRow> { roots[0] };
            while (next.TryGetValue(chain[^1].Uuid("id"), out var successor) && chain.Count <= group.Count())
            {
                chain.Add(successor);
            }

            if (chain.Count != group.Count())
            {
                // 別の職員（診療科）の行・書き出しにない行を指す、輪になっている
                throw group.First(r => !chain.Contains(r)).Violation("replacesLinkId", "billing_link.link_chain_broken");
            }

            result[group.Key] = chain;
        }

        return result;
    }

    /// <summary>手での戻しの時点で、戻しを止める会計連携の行があった（#545、reception-list-remaining.md 10節。業務の道の 7.2 の手順8を写す）。</summary>
    internal const string RevertBlockedByBillingRule = "billing_link.revert_blocked_by_billing";

    /// <summary>
    /// 「診察終了」からの手での戻しの時点で、その受付に送信・照会・会計済みの行がなく、終わっていない確定と同時の送信の仕事もなかった
    /// （RevertBlockers の取り込みの側。業務の道は今の行を見るが、取り込みは戻しの時刻より前の行を数える）。仕事は、戻しより前に見つけ、
    /// 戻しの時点で終わっていなかった（終わりがないか、終わりの時刻が戻しより後）ものを止めとして数える。
    /// </summary>
    private async Task CheckRevertsAsync(IPortableReader reader, IEnumerable<PortableRow> submissions, CancellationToken cancellationToken)
    {
        var reverts = await encounterCheck.GetExaminationFinishedRevertsAsync(cancellationToken);
        if (reverts.Count == 0)
        {
            return;
        }

        var blockers = new List<(EncounterId Encounter, DateTime From, DateTime? Until, PortableRow Row, string Field)>();
        blockers.AddRange(submissions.Select(r => (r.Id<EncounterId>("encounterId"), r.Timestamp("requestedAt"), (DateTime?)null, r, "requestedAt")));
        blockers.AddRange(reader.Rows(SettlementInquiry).Select(r => (r.Id<EncounterId>("encounterId"), r.Timestamp("inquiredAt"), (DateTime?)null, r, "inquiredAt")));
        blockers.AddRange(reader.Rows(SettlementConfirmation).Select(r => (r.Id<EncounterId>("encounterId"), r.Timestamp("confirmedAt"), (DateTime?)null, r, "confirmedAt")));
        var outcomes = reader.Rows(AutoSendOutcome).GroupBy(r => r.Uuid("requestId")).ToDictionary(g => g.Key, g => g.First().Timestamp("decidedAt"));
        blockers.AddRange(reader.Rows(AutoSendRequest).Select(r => (r.Id<EncounterId>("encounterId"), r.Timestamp("detectedAt"),
            outcomes.TryGetValue(r.Uuid("id"), out var decided) ? decided : (DateTime?)null, r, "detectedAt")));

        foreach (var revert in reverts)
        {
            foreach (var blocker in blockers.Where(b => b.Encounter == revert.Encounter))
            {
                if (blocker.From < revert.ChangedAt && (blocker.Until is null || blocker.Until > revert.ChangedAt))
                {
                    throw blocker.Row.Violation(blocker.Field, RevertBlockedByBillingRule);
                }
            }
        }
    }

    /// <summary>
    /// 設定の変更の記録（14.5 の (B)）。キーは定義のあるものだけ、値（と1つ前の値）は定義の型に読める（null は既定に戻した記録で正しい）、
    /// revision はキーごとに1から欠けずに続き、oldValue は1つ前の value、変えた職員はその時点で settings.update を持つ。入れる順（キー・revision の順）で返す。
    /// </summary>
    private async Task<List<PortableRow>> ValidateSettingsAsync(IPortableReader reader, List<(PortableRow Row, string Field, PortableStaffUse Use)> staffUses, CancellationToken cancellationToken)
    {
        var rows = reader.Rows(SettingChange);
        foreach (var row in rows)
        {
            if (!BillingLinkSettingKeys.IsKnown(row.Text("key")))
            {
                throw row.Violation("key", "value.unknown_setting_key");
            }

            // 値はキーごとに、PUT の口と同じ検証（BillingLinkSettingRules。二重に書かない。billing-automation.md 15.3、HZ-307）で確かめる。
            foreach (var field in new[] { "value", "oldValue" })
            {
                if (row.NullableText(field) is { } stored && !BillingLinkSettingRules.TryParseStored(row.Text("key"), stored, out _))
                {
                    throw row.Violation(field, "value.invalid");
                }
            }
        }

        var ordered = new List<PortableRow>();
        foreach (var group in rows.GroupBy(r => r.Text("key")).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            string? previous = null;
            var expected = 1L;
            foreach (var row in group.OrderBy(r => r.Number("revision")))
            {
                if (row.Number("revision") != expected++)
                {
                    throw row.Violation("revision", "billing_link.setting_revision_broken");
                }

                if (row.NullableText("oldValue") != previous)
                {
                    throw row.Violation("oldValue", "billing_link.setting_revision_broken");
                }

                previous = row.NullableText("value");
                ordered.Add(row);
            }
        }

        // changedBy は利用者ID（TenantSettingWrite.ChangedBy）。その利用者の職員の、その時点の職種で確かめる。
        var staffOf = await staffCheck.StaffOfUsersAsync(rows.Select(r => r.Id<UserId>("changedBy")).ToList(), cancellationToken);
        foreach (var row in rows)
        {
            if (!staffOf.TryGetValue(row.Id<UserId>("changedBy"), out var staff))
            {
                throw row.Violation("changedBy", "reference.missing");
            }

            staffUses.Add((row, "changedBy", new PortableStaffUse(staff, new DateTimeOffset(row.Timestamp("changedAt"), TimeSpan.Zero), Operation.SettingsUpdate)));
        }

        return ordered;
    }

    private async Task InsertSubmissionsAsync(
        List<PortableRow> rows, Dictionary<Guid, PortableRow> attempts, Dictionary<Guid, PortableRow> results, int formatVersion, CancellationToken cancellationToken)
    {
        foreach (var row in rows)
        {
            // previous_generation は書かない（挿入の前のトリガー submission_previous_generation が generation - 1 から入れる。14.4）。
            await Exec("""
                INSERT INTO billing_link.submission
                  (id, tenant_id, encounter_id, patient_id, kind, generation, idempotency_key, requested_at, requested_by, patient_link_id, external_patient_number,
                   service_date, department_code, department_id, department_link_id, attending_physician, physician_code, physician_link_id, visit_kind, visit_time,
                   owner, finalized_record_count, record_change_count, visit_link_id, drug_item_count, disease_item_count, target_submission_id, target_kind,
                   previous_generation_id, cancellation_reason, requested_by_kind, lab_item_count, nutrition_item_count)
                VALUES (@id, @tenant, @encounter, @patient, @kind, @generation, @key, @at, @by, @link, @number, @date, @code, @department, @departmentLink,
                        @physician, @physicianCode, @physicianLink, @visitKind, @time, @owner, @records, @changes, @visitLink, @drugs, @diseases, @target,
                        @targetKind, @previous, @reason, @byKind, @labs, @nutrition)
                """, cancellationToken, ("id", row.Uuid("id")), ("encounter", row.Uuid("encounterId")), ("patient", row.Uuid("patientId")),
                ("kind", row.Text("kind")), ("generation", row.Number32("generation")), ("key", row.Uuid("idempotencyKey")), ("at", row.Timestamp("requestedAt")),
                ("by", row.NullableUuid("requestedBy")), ("link", row.Uuid("patientLinkId")), ("number", row.Text("externalPatientNumber")), ("date", row.Date("serviceDate")),
                ("code", row.Text("departmentCode")), ("department", row.NullableUuid("departmentId")), ("departmentLink", row.NullableUuid("departmentLinkId")),
                ("physician", row.Uuid("attendingPhysician")), ("physicianCode", row.NullableText("physicianCode")), ("physicianLink", row.NullableUuid("physicianLinkId")),
                ("visitKind", row.Text("visitKind")), ("time", row.NullableTime("visitTime")), ("owner", row.NullableText("owner")),
                ("records", row.Number32("finalizedRecordCount")), ("changes", NullableInt(row, "recordChangeCount")), ("visitLink", row.NullableUuid("visitLinkId")),
                ("drugs", NullableInt(row, "drugItemCount")), ("diseases", NullableInt(row, "diseaseItemCount")), ("target", row.NullableUuid("targetSubmissionId")),
                ("targetKind", row.NullableText("targetKind")), ("previous", row.NullableUuid("previousGenerationId")), ("reason", row.NullableText("cancellationReason")),
                ("byKind", KindOf(row, "requestedByKind", formatVersion)), ("labs", NullableInt(row, "labItemCount")),
                ("nutrition", NullableInt(row, "nutritionItemCount")));
        }

        var ids = rows.Select(r => r.Uuid("id")).ToHashSet();
        foreach (var attempt in attempts.Values.Where(a => ids.Contains(a.Uuid("submissionId"))).OrderBy(a => a.Uuid("submissionId")).ThenBy(a => a.Number32("attemptNumber")))
        {
            await Exec("""
                INSERT INTO billing_link.submission_attempt
                  (id, tenant_id, submission_id, submission_kind, attempt_number, mode, attempt_key, started_at, started_by, started_by_kind)
                VALUES (@id, @tenant, @submission, @kind, @number, @mode, @key, @at, @by, @byKind)
                """, cancellationToken, ("id", attempt.Uuid("id")), ("submission", attempt.Uuid("submissionId")), ("kind", attempt.Text("submissionKind")),
                ("number", attempt.Number32("attemptNumber")), ("mode", attempt.Text("mode")), ("key", attempt.Uuid("attemptKey")),
                ("at", attempt.Timestamp("startedAt")), ("by", attempt.NullableUuid("startedBy")), ("byKind", KindOf(attempt, "startedByKind", formatVersion)));
            if (results.TryGetValue(attempt.Uuid("id"), out var result))
            {
                await Exec("""
                    INSERT INTO billing_link.submission_attempt_result
                      (attempt_id, tenant_id, submission_kind, mode, outcome, external_visit_ref, external_data_ref, error_code, unknown_cause, different_items,
                       partial_registered, finished_at)
                    VALUES (@attempt, @tenant, @kind, @mode, @outcome, @visitRef, @dataRef, @code, @cause, @different, @partial, @at)
                    """, cancellationToken, ("attempt", result.Uuid("attemptId")), ("kind", result.Text("submissionKind")), ("mode", result.Text("mode")),
                    ("outcome", result.Text("outcome")), ("visitRef", result.NullableText("externalVisitRef")), ("dataRef", result.NullableText("externalDataRef")),
                    ("code", result.NullableText("errorCode")), ("cause", result.NullableText("unknownCause")), ("different", result.NullableTextArray("differentItems")),
                    ("partial", result.NullableTextArray("partialRegistered")), ("at", result.Timestamp("finishedAt")));
            }
        }
    }

    private static int? NullableInt(PortableRow row, string field) => row.IsNull(field) ? null : row.Number32(field);

    /// <summary>確かめた自動の処理の行（入れる順）。</summary>
    private sealed record AutomationRows(IReadOnlyList<PortableRow> Requests, IReadOnlyList<PortableRow> Outcomes, IReadOnlyList<PortableRow> Stops);

    /// <summary>
    /// 自動の処理の行の確かめ（billing-automation.md 15.3。DB に触れない）。仕事は受付が書き出しにあり、患者と診療日が受付と同じで、受付ごとに1つ。
    /// 終わりは仕事を指し、submitted・superseded は送信の組と合う。止まった記録は送信とその試行の番号を指す。確定と同時の送信（auto_on_finalize）の
    /// 送信は、同じ受付の仕事の冪等キーで送ったもの。
    /// </summary>
    private static AutomationRows ValidateAutomation(
        IPortableReader reader, int formatVersion, Dictionary<Guid, PortableRow> submissions, Dictionary<Guid, PortableRow> attempts,
        Func<PortableRow, PortableEncounterFacts> encounterOf)
    {
        var requests = new Dictionary<Guid, PortableRow>();
        var requestOfEncounter = new Dictionary<EncounterId, PortableRow>();
        foreach (var row in reader.Rows(AutoSendRequest))
        {
            var facts = encounterOf(row);
            if (row.Id<PatientId>("patientId") != facts.Patient)
            {
                throw row.Violation("patientId", "billing_link.encounter_mismatch");
            }

            if (row.Date("serviceDate") != facts.ServiceDate)
            {
                throw row.Violation("serviceDate", "billing_link.encounter_mismatch");
            }

            if (row.Text("owner") is not (Owners.Zero or Owners.ReceiptSystem))
            {
                throw row.Violation("owner", "value.invalid");
            }

            if (!requests.TryAdd(row.Uuid("id"), row))
            {
                throw row.Violation("id", "value.duplicate");
            }

            if (!requestOfEncounter.TryAdd(row.Id<EncounterId>("encounterId"), row))
            {
                throw row.Violation("encounterId", "value.duplicate");
            }
        }

        // 中途データの送信（世代1）の冪等キー、受付ごと。
        var firstMedicalData = submissions.Values
            .Where(r => r.Text("kind") == MedicalData && r.Number32("generation") == 1)
            .ToDictionary(r => r.Id<EncounterId>("encounterId"), r => r.Uuid("idempotencyKey"));

        var outcomes = new List<PortableRow>();
        var decided = new HashSet<Guid>();
        foreach (var row in reader.Rows(AutoSendOutcome))
        {
            if (!requests.TryGetValue(row.Uuid("requestId"), out var request))
            {
                throw row.Violation("requestId", "reference.missing");
            }

            if (!decided.Add(row.Uuid("requestId")))
            {
                throw row.Violation("requestId", "value.duplicate");
            }

            var outcome = row.Text("outcome");
            if (outcome is not (AutoSendOutcomes.Submitted or AutoSendOutcomes.Superseded or AutoSendOutcomes.Blocked or AutoSendOutcomes.Expired
                or AutoSendOutcomes.Withdrawn or AutoSendOutcomes.Imported))
            {
                throw row.Violation("outcome", "value.invalid");
            }

            var blocked = outcome == AutoSendOutcomes.Blocked;
            if (blocked == row.IsNull("blockedCode") || blocked == row.IsNull("blockedKind")
                || (blocked && (row.Text("blockedKind") is not (VisitRegistration or MedicalData) || !StopCodePattern().IsMatch(row.Text("blockedCode")))))
            {
                throw row.Violation("blockedCode", "value.invalid");
            }

            // 終わりと送信の組（送っていない受付が「自動で送った」と出ると、職員が手で送らない。HZ-306・HZ-107）。
            var sent = firstMedicalData.TryGetValue(request.Id<EncounterId>("encounterId"), out var key) ? key : (Guid?)null;
            var matches = outcome switch
            {
                AutoSendOutcomes.Submitted => sent == request.Uuid("medicalDataIdempotencyKey"),
                AutoSendOutcomes.Superseded => sent is { } other && other != request.Uuid("medicalDataIdempotencyKey"),
                _ => true,
            };
            if (!matches)
            {
                throw row.Violation("outcome", AutoSendOutcomeMismatchRule);
            }

            outcomes.Add(row);
        }

        // 確定と同時の送信の送信は、同じ受付の仕事の、その種類の冪等キーで送ったもの（#434 の PM の記録の推奨2）。
        if (formatVersion >= AutomationSinceVersion)
        {
            foreach (var submission in submissions.Values.Where(r => r.Text("requestedByKind") == BillingActorKinds.AutoOnFinalize))
            {
                var expected = !requestOfEncounter.TryGetValue(submission.Id<EncounterId>("encounterId"), out var request) ? (Guid?)null
                    : submission.Text("kind") switch
                    {
                        VisitRegistration => request.Uuid("visitIdempotencyKey"),
                        MedicalData => request.Uuid("medicalDataIdempotencyKey"),
                        _ => null,
                    };
                if (expected != submission.Uuid("idempotencyKey"))
                {
                    throw submission.Violation("requestedByKind", AutoSubmissionWithoutRequestRule);
                }
            }
        }

        var attemptNumbers = attempts.Values.Select(a => (a.Uuid("submissionId"), a.Number32("attemptNumber"))).ToHashSet();
        var stops = new List<PortableRow>();
        var stopped = new HashSet<(Guid, int)>();
        foreach (var row in reader.Rows(AutoResendStop))
        {
            var key = (row.Uuid("submissionId"), row.Number32("afterAttemptNumber"));
            if (!submissions.ContainsKey(key.Item1))
            {
                throw row.Violation("submissionId", "reference.missing");
            }

            if (!attemptNumbers.Contains(key))
            {
                throw row.Violation("afterAttemptNumber", "reference.missing");
            }

            if (!StopCodePattern().IsMatch(row.Text("stopCode")))
            {
                throw row.Violation("stopCode", "value.invalid");
            }

            if (!stopped.Add(key))
            {
                throw row.Violation("afterAttemptNumber", "value.duplicate");
            }

            stops.Add(row);
        }

        return new AutomationRows([.. requests.Values], outcomes, stops);
    }

    [GeneratedRegex("^[a-z0-9-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex StopCodePattern();

    /// <summary>
    /// 自動の処理の行を入れ、取り込み先で自動の処理が二重に動かないための行を足す（billing-automation.md 15.3 の「取り込みが足す行」。
    /// 監査は取り込みの記録に含め、行ごとには書かない）。
    /// </summary>
    private async Task InsertAutomationAsync(
        AutomationRows automation, List<PortableRow> settings, Dictionary<Guid, PortableRow> submissions,
        Dictionary<Guid, PortableRow> attempts, Dictionary<Guid, PortableRow> results, CancellationToken cancellationToken)
    {
        foreach (var row in automation.Requests)
        {
            await Exec("""
                INSERT INTO billing_link.auto_send_request
                  (tenant_id, id, encounter_id, patient_id, service_date, owner, visit_idempotency_key, medical_data_idempotency_key, detected_at)
                VALUES (@tenant, @id, @encounter, @patient, @date, @owner, @visitKey, @dataKey, @at)
                """, cancellationToken, ("id", row.Uuid("id")), ("encounter", row.Uuid("encounterId")), ("patient", row.Uuid("patientId")),
                ("date", row.Date("serviceDate")), ("owner", row.Text("owner")), ("visitKey", row.Uuid("visitIdempotencyKey")),
                ("dataKey", row.Uuid("medicalDataIdempotencyKey")), ("at", row.Timestamp("detectedAt")));
        }

        foreach (var row in automation.Outcomes)
        {
            await Exec("""
                INSERT INTO billing_link.auto_send_outcome (tenant_id, request_id, outcome, blocked_code, blocked_kind, decided_at)
                VALUES (@tenant, @request, @outcome, @code, @kind, @at)
                """, cancellationToken, ("request", row.Uuid("requestId")), ("outcome", row.Text("outcome")), ("code", row.NullableText("blockedCode")),
                ("kind", row.NullableText("blockedKind")), ("at", row.Timestamp("decidedAt")));
        }

        foreach (var row in automation.Stops)
        {
            await Exec("""
                INSERT INTO billing_link.auto_resend_stop (tenant_id, submission_id, after_attempt_number, stop_code, stopped_at)
                VALUES (@tenant, @submission, @number, @code, @at)
                """, cancellationToken, ("submission", row.Uuid("submissionId")), ("number", row.Number32("afterAttemptNumber")),
                ("code", row.Text("stopCode")), ("at", row.Timestamp("stoppedAt")));
        }

        // 1. 終わりのない仕事すべてに imported の終わり（decided_at は取り込みの DB の時刻＝列の既定値）。
        var decided = automation.Outcomes.Select(o => o.Uuid("requestId")).ToHashSet();
        foreach (var row in automation.Requests.Where(r => !decided.Contains(r.Uuid("id"))))
        {
            await Exec("INSERT INTO billing_link.auto_send_outcome (tenant_id, request_id, outcome) VALUES (@tenant, @request, 'imported')",
                cancellationToken, ("request", row.Uuid("id")));
        }

        // 2. 取り込む設定の送信のきっかけが on_physician_finalize なら、仕事のない受付に、仕事と imported の終わり
        //    （取り込み先の見つける段が、書き出しの直前に確定した受付を拾って送らないため）。範囲は見つける段（8.1）と合わせる（#1061、HZ-306）：
        //    「診察終了」はすべて。「会計待ち」「会計済み」は、確定が設定を変えた時刻以後で、中途データをまだ送っていないものだけ
        //    （送ってある受付は、取り込み先の見つける段が superseded で終える。送っていない意味の imported を出さない）。
        if (LatestSetting(settings, BillingLinkSettingKeys.SendTrigger) == SendTriggers.OnPhysicianFinalize)
        {
            var switchedAt = OnFinalizeSince(settings);
            var withMedicalData = submissions.Values.Where(r => r.Text("kind") == SubmissionKinds.MedicalData)
                .Select(r => r.Id<EncounterId>("encounterId")).ToHashSet();
            var owner = LatestSetting(settings, BillingLinkSettingKeys.ReceiptVisitOwner) ?? Owners.Zero;
            var withJob = automation.Requests.Select(r => r.Id<EncounterId>("encounterId")).ToHashSet();
            foreach (var encounter in await encounterCheck.GetFinishedAsync(cancellationToken))
            {
                if (withJob.Contains(encounter.Encounter)
                    || (!encounter.ExaminationFinished
                        && (withMedicalData.Contains(encounter.Encounter) || encounter.RecordFinalizedAt is not { } finalizedAt || finalizedAt < switchedAt)))
                {
                    continue;
                }

                var id = Guid.CreateVersion7();
                await Exec("""
                    INSERT INTO billing_link.auto_send_request
                      (tenant_id, id, encounter_id, patient_id, service_date, owner, visit_idempotency_key, medical_data_idempotency_key)
                    VALUES (@tenant, @id, @encounter, @patient, @date, @owner, @visitKey, @dataKey)
                    """, cancellationToken, ("id", id), ("encounter", encounter.Encounter.Value), ("patient", encounter.Patient.Value),
                    ("date", encounter.ServiceDate), ("owner", owner), ("visitKey", Guid.NewGuid()), ("dataKey", Guid.NewGuid()));
                await Exec("INSERT INTO billing_link.auto_send_outcome (tenant_id, request_id, outcome) VALUES (@tenant, @request, 'imported')",
                    cancellationToken, ("request", id));
            }
        }

        // 3. 自動の送り直しの対象になりうる送信（その受付のその種類の最大の世代で、最後の試行の結果が「他端末使用中」、最後の試行の後に止まった記録がない）
        //    すべてに、止まった記録 tenant-imported（24時間の条件は見ない）。
        var stopped = automation.Stops.Select(r => (r.Uuid("submissionId"), r.Number32("afterAttemptNumber"))).ToHashSet();
        var latest = submissions.Values
            .GroupBy(r => (r.Id<EncounterId>("encounterId"), r.Text("kind")))
            .Select(g => g.MaxBy(r => r.Number32("generation"))!);
        foreach (var submission in latest)
        {
            var id = submission.Uuid("id");
            var last = attempts.Values.Where(a => a.Uuid("submissionId") == id).MaxBy(a => a.Number32("attemptNumber"));
            if (last is null || !results.TryGetValue(last.Uuid("id"), out var result) || result.Text("outcome") != "other_terminal_in_use"
                || stopped.Contains((id, last.Number32("attemptNumber"))))
            {
                continue;
            }

            await Exec("""
                INSERT INTO billing_link.auto_resend_stop (tenant_id, submission_id, after_attempt_number, stop_code) VALUES (@tenant, @submission, @number, @code)
                """, cancellationToken, ("submission", id), ("number", last.Number32("attemptNumber")), ("code", TenantImportedStopCode));
        }
    }

    /// <summary>取り込む設定のそのキーの最新の値（既定値に戻した記録・記録なしは null。値は ValidateSettingsAsync で確かめてある）。</summary>
    private static string? LatestSetting(List<PortableRow> settings, string key) =>
        settings.LastOrDefault(r => r.Text("key") == key)?.NullableText("value") is { } stored
        && BillingLinkSettingRules.TryParseStored(key, stored, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>
    /// 取り込む設定で、送信のきっかけを on_physician_finalize に変えた時刻（続けて on_physician_finalize の記録が並ぶときは、その最初の記録の時刻。
    /// <see cref="AutomationSettings.OnFinalizeSince"/> と同じ決め方。値はすべて読めることを ValidateSettingsAsync で確かめてある）。最新の値がそうでなければ null。
    /// </summary>
    private static DateTime? OnFinalizeSince(List<PortableRow> settings)
    {
        DateTime? since = null;
        foreach (var row in settings.Where(r => r.Text("key") == BillingLinkSettingKeys.SendTrigger).OrderByDescending(r => r.Number("revision")))
        {
            if (row.NullableText("value") is not { } stored || !BillingLinkSettingRules.TryParseStored(BillingLinkSettingKeys.SendTrigger, stored, out var value)
                || value.GetString() != SendTriggers.OnPhysicianFinalize)
            {
                break;
            }

            since = row.Timestamp("changedAt");
        }

        return since;
    }

    /// <summary>主体の種類（版4以下は staff。版5の値は取り込みの確かめ（Actor）で範囲を確かめてある）。</summary>
    private static string KindOf(PortableRow row, string field, int formatVersion) =>
        formatVersion >= AutomationSinceVersion ? row.Text(field) : BillingActorKinds.Staff;


    /// <summary>量（numeric(14,4)）。4桁の10進の文字列を、量の専用の型（Orders の DoseAmount と同じ範囲・桁）に読んでから入れる（14.4）。</summary>
    private static decimal? Amount(PortableRow row, string field)
    {
        if (row.NullableDecimal4(field) is not { } value)
        {
            return null;
        }

        return DoseAmount.TryCreate(value, 4, out var amount) ? amount.Value : throw row.Violation(field, "value.out_of_range");
    }

    private Task Exec(string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters) =>
        PortableSql.ExecuteAsync(unitOfWork, tenantContext, sql, cancellationToken, parameters);
}
