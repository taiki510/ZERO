namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 会計連携の項目の種類ごとの項目（JSON の名前）と、表の割り当て（#433、docs/specs/tenant-export.md 14.4）。設計メモの表を試験のデータとして書き写したもの
/// （実装の定数は読まない。形の版5の項目は billing-automation.md 15.3 から。visit_link・awaiting_billing_mark の主体の種類は #434 の実装で足した列）。書き出しの形の試験（TenantExportRoundTripTests）と、会計連携の往復の試験（Issue433BillingLinkExportTests）が使う。
/// </summary>
internal static class BillingLinkExportCatalog
{
    public static readonly IReadOnlyDictionary<string, string[]> Keys = new Dictionary<string, string[]>
    {
        ["billing_link/patient_link.ndjson"] = ["id", "patientId", "externalPatientNumber", "linkedAt", "linkedBy", "verification", "replacesLinkId", "reason"],
        ["billing_link/physician_link.ndjson"] = ["id", "staffId", "receiptPhysicianCode", "linkedAt", "linkedBy", "replacesLinkId", "reason"],
        ["billing_link/department_link.ndjson"] = ["id", "departmentId", "receiptDepartmentCode", "linkedAt", "linkedBy", "replacesLinkId", "reason"],
        ["billing_link/submission.ndjson"] =
        [
            "id", "encounterId", "patientId", "kind", "generation", "idempotencyKey", "requestedAt", "requestedBy", "patientLinkId", "externalPatientNumber", "serviceDate",
            "departmentCode", "departmentId", "departmentLinkId", "attendingPhysician", "physicianCode", "physicianLinkId", "visitKind", "visitTime", "owner",
            "finalizedRecordCount", "recordChangeCount", "visitLinkId", "drugItemCount", "diseaseItemCount", "targetSubmissionId", "targetKind", "previousGenerationId",
            "cancellationReason", "requestedByKind", "labItemCount", "nutritionItemCount",
        ],
        ["billing_link/submission_attempt.ndjson"] = ["id", "submissionId", "submissionKind", "attemptNumber", "mode", "attemptKey", "startedAt", "startedBy", "startedByKind"],
        ["billing_link/submission_attempt_result.ndjson"] =
            ["attemptId", "submissionKind", "mode", "outcome", "externalVisitRef", "externalDataRef", "errorCode", "unknownCause", "differentItems", "partialRegistered", "finishedAt"],
        ["billing_link/submission_drug_item.ndjson"] =
        [
            "submissionId", "submissionKind", "itemNo", "prescriptionId", "prescriptionVersionId", "lineNo", "drugCode", "drugClaimCode", "drugName", "dispensing", "route",
            "doseMode", "doseAmount", "doseUnit", "doseSubstance", "dosePer", "usageCode", "timesPerDay", "durationKind", "durationValue", "conversions",
        ],
        ["billing_link/submission_drug_item_timing.ndjson"] = ["submissionId", "itemNo", "itemDoseMode", "timing", "amount"],
        ["billing_link/submission_disease_item.ndjson"] =
        [
            "submissionId", "submissionKind", "itemNo", "diseaseId", "diseaseVersionId", "diseaseClaimCode", "diseaseName", "modifierCodes", "startedOn", "suspected",
            "isPrimary", "outcome", "outcomeOn",
        ],
        ["billing_link/submission_lab_item.ndjson"] =
        [
            "submissionId", "submissionKind", "itemNo", "labOrderId", "labOrderVersionId", "orderItemNo", "sendTrigger", "testCode", "testClaimCode", "testName",
            "destination",
        ],
        ["billing_link/submission_nutrition_item.ndjson"] =
        [
            "submissionId", "submissionKind", "itemNo", "recordId", "recordVersionId", "recordVersionNumber", "guidedAt", "guidanceMinutes", "guidanceForm",
            "nutritionRequestId", "recordedBy",
        ],
        ["billing_link/visit_link.ndjson"] =
        [
            "id", "encounterId", "patientId", "patientLinkId", "externalPatientNumber", "serviceDate", "receiptDepartmentCode", "externalVisitRef", "owner",
            "sourceAttemptId", "sourceAttemptKind", "linkedAt", "linkedBy", "linkedByKind",
        ],
        ["billing_link/awaiting_billing_mark.ndjson"] = ["id", "submissionId", "submissionKind", "visitLinkId", "outcome", "errorCode", "triedAt", "triedBy", "triedByKind"],
        ["billing_link/manual_resolution.ndjson"] =
        [
            "id", "seq", "encounterId", "patientId", "kind", "submissionId", "visitLinkId", "recordChangeCount", "prescriptionVersions", "diseaseVersions", "note",
            "idempotencyKey", "resolvedAt", "resolvedBy", "labOrderVersions", "nutritionRecordVersions",
        ],
        ["billing_link/setting_change.ndjson"] = ["id", "key", "revision", "oldValue", "value", "reason", "changedBy", "changedAt"],
        ["billing_link/reconciliation_run.ndjson"] = ["id", "serviceDate", "owner", "outcome", "unknownCause", "itemCount", "reconciledAt", "reconciledBy", "initiator"],
        ["billing_link/reconciliation_item.ndjson"] =
        [
            "id", "runId", "seq", "kind", "encounterId", "patientId", "submissionId", "visitLinkId", "externalVisitRef", "zeroVisitState", "zeroEncounterCancelled",
            "reasons", "ownerSplitSign", "encounterAlreadyLinkedUnknown", "receiptPatientNumber", "receiptDepartmentCode", "receiptPhysicianCode", "receiptVisitTime",
            "relatedEncounterId",
        ],
        ["billing_link/receipt_visit_list_view.ndjson"] = ["id", "serviceDate", "patientFilterId", "shownPatientCount", "unmatchedRowCount", "viewedAt", "viewedBy"],

        // 形の版5（#434、billing-automation.md 15.3）。主体の種類の項目は上の各行の末尾に足した。
        ["billing_link/auto_send_request.ndjson"] =
            ["id", "encounterId", "patientId", "serviceDate", "owner", "visitIdempotencyKey", "medicalDataIdempotencyKey", "detectedAt"],
        ["billing_link/auto_send_outcome.ndjson"] = ["requestId", "outcome", "blockedCode", "blockedKind", "decidedAt"],
        ["billing_link/auto_resend_stop.ndjson"] = ["submissionId", "afterAttemptNumber", "stopCode", "stoppedAt"],

        // 形の版8（#542、billing-link-m3.md 14.5・14.11）。
        ["billing_link/settlement_inquiry.ndjson"] =
        [
            "id", "seq", "encounterId", "patientId", "visitLinkId", "externalPatientNumber", "serviceDate", "receiptDepartmentCode", "outcome", "cause",
            "candidateCount", "inquiredAt", "inquiredBy",
        ],
        ["billing_link/settlement_invoice.ndjson"] = ["inquiryId", "seq", "invoiceNumber", "groupInvoiceNumber", "billedAmount", "paidAmount", "unpaidAmount"],
        ["billing_link/settlement_confirmation.ndjson"] = ["id", "encounterId", "patientId", "inquiryId", "mode", "idempotencyKey", "confirmedAt", "confirmedBy"],
        ["billing_link/settlement_confirmed_invoice.ndjson"] = ["confirmationId", "invoiceNumber"],
        // 保険の組合せ番号の対応（#611）。#612 で範囲に足した。項目の名前は列の名前を camelCase にしたもの（設計メモに16節がまだないので推測）
        ["billing_link/insurance_combination_link.ndjson"] = ["id", "patientId", "patientLinkId", "combinationNumber", "verification", "replacesLinkId", "recordedAt", "recordedBy"],
        ["billing_link/insurance_combination_member.ndjson"] = ["linkId", "patientId", "position", "insuranceId", "insuranceVersionId"],
        ["billing_link/insurance_combination_link_removal.ndjson"] = ["linkId", "patientId", "reason", "removedAt", "removedBy"],
    };

    /// <summary>
    /// billing_link の表と、書き出しの扱い（14.4）。File が空なら作り直す表。NotExported は書き出さない列（作り直す列）。
    /// RankedSeq が true の表は、取り込み先で seq を振り直す（値でなく、医療機関の中の順位で比べる）。
    /// </summary>
    public static readonly (string Table, string File, string[] NotExported, bool RankedSeq)[] Tables =
    [
        ("billing_link.patient_link", "billing_link/patient_link.ndjson", [], false),
        ("billing_link.patient_link_current", "", [], false),
        ("billing_link.physician_link", "billing_link/physician_link.ndjson", [], false),
        ("billing_link.physician_link_current", "", [], false),
        ("billing_link.department_link", "billing_link/department_link.ndjson", [], false),
        ("billing_link.department_link_current", "", [], false),
        ("billing_link.submission", "billing_link/submission.ndjson", ["previous_generation"], false),
        ("billing_link.submission_attempt", "billing_link/submission_attempt.ndjson", [], false),
        ("billing_link.submission_attempt_result", "billing_link/submission_attempt_result.ndjson", [], false),
        ("billing_link.submission_drug_item", "billing_link/submission_drug_item.ndjson", [], false),
        ("billing_link.submission_drug_item_timing", "billing_link/submission_drug_item_timing.ndjson", [], false),
        ("billing_link.submission_disease_item", "billing_link/submission_disease_item.ndjson", [], false),
        ("billing_link.submission_lab_item", "billing_link/submission_lab_item.ndjson", [], false),
        ("billing_link.submission_nutrition_item", "billing_link/submission_nutrition_item.ndjson", [], false),
        ("billing_link.visit_link", "billing_link/visit_link.ndjson", [], false),
        ("billing_link.awaiting_billing_mark", "billing_link/awaiting_billing_mark.ndjson", [], false),
        ("billing_link.manual_resolution", "billing_link/manual_resolution.ndjson", [], true),
        ("billing_link.setting_change", "billing_link/setting_change.ndjson", [], false),
        ("billing_link.reconciliation_run", "billing_link/reconciliation_run.ndjson", [], false),
        ("billing_link.reconciliation_item", "billing_link/reconciliation_item.ndjson", [], false),
        ("billing_link.receipt_visit_list_view", "billing_link/receipt_visit_list_view.ndjson", [], false),
        ("billing_link.auto_send_request", "billing_link/auto_send_request.ndjson", [], false),
        ("billing_link.auto_send_outcome", "billing_link/auto_send_outcome.ndjson", [], false),
        ("billing_link.auto_resend_stop", "billing_link/auto_resend_stop.ndjson", [], false),
        ("billing_link.settlement_inquiry", "billing_link/settlement_inquiry.ndjson", [], true),
        ("billing_link.settlement_invoice", "billing_link/settlement_invoice.ndjson", [], false),
        ("billing_link.settlement_confirmation", "billing_link/settlement_confirmation.ndjson", [], false),
        ("billing_link.settlement_confirmed_invoice", "billing_link/settlement_confirmed_invoice.ndjson", [], false),
        ("billing_link.insurance_combination_link", "billing_link/insurance_combination_link.ndjson", [], false), // #612
        ("billing_link.insurance_combination_member", "billing_link/insurance_combination_member.ndjson", [], false),
        ("billing_link.insurance_combination_link_removal", "billing_link/insurance_combination_link_removal.ndjson", [], false),
    ];

    /// <summary>
    /// billing_link の表のうち、書き出しの範囲の外に置くもの（目録の scope.excluded に載る。tenant-export.md 4.2節）。
    /// 保険の組合せ番号の対応の3表は、#612 で保険の4表と一緒に範囲に入ったので、今は空。
    /// </summary>
    public static readonly string[] ExcludedTables = [];
}
