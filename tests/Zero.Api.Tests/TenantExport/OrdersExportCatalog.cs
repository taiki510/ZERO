namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 処方の項目の種類ごとの項目（JSON の名前）と、表の割り当て（#447、docs/specs/tenant-export.md 15.4）。設計メモの表を試験のデータとして書き写したもの
/// （実装の定数は読まない）。書き出しの形の試験（<see cref="TenantExportRoundTripTests"/>）・範囲の表（<see cref="TenantExportTestBase"/> の InScope）・
/// 処方の書き出し・取り込みの受入試験（Issue447 の試験）が使う。実装より先に qa が書いた。
/// </summary>
internal static class OrdersExportCatalog
{
    public const string MasterReferenceFile = "orders/master_reference.ndjson";
    public const string PrescriptionFile = "orders/prescription.ndjson";
    public const string ContentFile = "orders/prescription_content.ndjson";
    public const string LineFile = "orders/prescription_line.ndjson";
    public const string TimingFile = "orders/prescription_line_timing_dose.ndjson";
    public const string DraftFile = "orders/prescription_draft.ndjson";
    public const string VersionFile = "orders/prescription_version.ndjson";
    public const string CancellationFile = "orders/prescription_cancellation.ndjson";

    // 病名の4つの項目の種類（#554、tenant-export.md 16.4）。実装の PR で足した（Issue554 の受入試験と同じ名前）。
    public const string DiseaseFile = "orders/disease.ndjson";
    public const string DiseaseContentFile = "orders/disease_content.ndjson";
    public const string DiseaseModifierFile = "orders/disease_content_modifier.ndjson";
    public const string DiseaseVersionFile = "orders/disease_version.ndjson";
    public const string DiseaseCancellationFile = "orders/disease_cancellation.ndjson";

    /// <summary>15.4 の「項目の種類」の表（ファイルは orders/&lt;名前&gt;.ndjson）。</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Keys = new Dictionary<string, string[]>
    {
        [MasterReferenceFile] = ["kind", "source", "version", "publishedOn", "contentSha256", "current"],
        [PrescriptionFile] = ["id", "patientId", "encounterId", "author", "copiedFromVersionId", "createdAt", "createRequestId"],
        [ContentFile] = ["id", "prescriptionId", "patientId", "dispensing", "complete", "createdAt", "createdBy"],
        [LineFile] =
        [
            "contentId", "lineNo", "drugMasterSource", "drugMasterVersion", "drugCode", "drugName", "doseMode", "doseAmount", "doseUnit", "doseSubstance",
            "doseUnitDecimals", "dosePer", "usageMasterSource", "usageMasterVersion", "usageCode", "durationKind", "durationValue", "note",
            "totalAmount", "totalUnit", "totalUnitDecimals", // 投与総量（#911、prescription-slips.md 13節。形の版23）
        ],
        [TimingFile] = ["contentId", "lineNo", "timing", "amount"],
        [DraftFile] =
        [
            "prescriptionId", "versionNumber", "patientId", "author", "contentId", "revision", "lastDraftedAt", "finalizedVersionId", "discardedAt", "discardedBy",
            "attemptNumber", "baseVersionId", "baseVersionNumber", "correctionReason", "createRequestId", "createdAt", // #540（版12）
        ],
        [VersionFile] =
        [
            "id", "prescriptionId", "patientId", "versionNumber", "supersedesVersionId", "correctionReason", "contentId", "author", "finalizedBy", "finalizedAt",
            "finalizedFromRevision", "finalizeRequestId", "patientDemographicsVersion", "acknowledgedNoteLines", "supersedesVersionNumber", // #540（版12）
        ],
        [CancellationFile] =
        [
            "prescriptionId", "patientId", "author", "cancelledVersionId", "cancelledVersionNumber", "cause", "reason", "cancelledBy", "cancelledAt", "cancelRequestId",
        ],
        [DiseaseFile] = ["id", "patientId", "createdEncounterId", "createdBy", "createdAt", "createRequestId"],
        [DiseaseContentFile] =
        [
            "id", "diseaseId", "patientId", "diseaseMasterSource", "diseaseMasterVersion", "diseaseCode", "diseaseName", "startedOn", "suspected", "isPrimary",
            "outcome", "outcomeOn", "modifierCount", "createdAt", "createdBy",
        ],
        [DiseaseModifierFile] = ["contentId", "seq", "modifierMasterSource", "modifierMasterVersion", "modifierCode"],
        [DiseaseVersionFile] =
        [
            "id", "diseaseId", "patientId", "versionNumber", "supersedesVersionId", "changeKind", "correctionReason", "contentId", "encounterId", "finalizedBy",
            "finalizedAt", "finalizeRequestId", "patientDemographicsVersion",
        ],
        [DiseaseCancellationFile] = // #470（版17。diseases.md 15.9）
        [
            "diseaseId", "patientId", "cancelledVersionId", "cancelledVersionNumber", "encounterId", "cause", "reason", "cancelledBy", "cancelledAt", "cancelRequestId",
        ],
        // 検査の指示・検査のセット・検査結果の15の項目の種類（#733、tenant-export.md 20.4）。項目の名前は列の名前の lowerCamelCase
        ["orders/lab_set.ndjson"] = ["id", "name", "displayOrder", "active", "updatedAt", "updatedBy"],
        ["orders/lab_set_item.ndjson"] = ["setId", "itemNo", "testCode"],
        ["orders/lab_order.ndjson"] = ["id", "patientId", "encounterId", "serviceDate", "author", "createdAt", "createRequestId"],
        ["orders/lab_order_content.ndjson"] = ["id", "labOrderId", "patientId", "orderServiceDate", "timing", "scheduledOn", "destination", "complete", "createdAt", "createdBy"],
        ["orders/lab_order_item.ndjson"] = ["contentId", "itemNo", "testMasterSource", "testMasterVersion", "testCode", "testName"],
        ["orders/lab_order_draft.ndjson"] =
        [
            "labOrderId", "versionNumber", "patientId", "author", "contentId", "revision", "lastDraftedAt", "finalizedVersionId", "discardedAt", "discardedBy",
        ],
        ["orders/lab_order_version.ndjson"] =
        [
            "id", "labOrderId", "patientId", "versionNumber", "supersedesVersionId", "correctionReason", "contentId", "author", "finalizedBy", "finalizedAt",
            "finalizedFromRevision", "finalizeRequestId", "patientDemographicsVersion",
        ],
        ["orders/lab_order_number.ndjson"] = ["labOrderId", "number", "issuedAt"], // #1629（版41。specimen-collection.md 8節）
        ["orders/lab_order_number_counter.ndjson"] = ["lastBody"],
        ["orders/lab_order_cancellation.ndjson"] =
        [
            "labOrderId", "patientId", "author", "cancelledVersionId", "cancelledVersionNumber", "cause", "reason", "cancelledBy", "cancelledAt", "cancelRequestId",
        ],
        ["orders/lab_result_source.ndjson"] = ["id", "code", "name", "format", "active", "updatedAt", "updatedBy"],
        ["orders/lab_result_import.ndjson"] =
        [
            "id", "sourceId", "fileSha256", "fileSize", "fileName", "senderBatchId", "fileCreatedAt", "resultRowCount", "reportCount", "newReportCount", "linkedCount",
            "unmatchedCount", "duplicateReportCount", "importedBy", "importedAt", "requestId", "correctedReportCount", // correctedReportCount は #534（版18）
        ],
        ["orders/lab_report.ndjson"] =
        [
            "id", "sourceId", "accessionNo", "importId", "orderRefText", "patientNumberText", "subjectName", "subjectNameKana", "subjectBirthDate", "subjectSex",
            "collectedOn", "reportedOn", "contentSha256", "initialOutcome", "unmatchedReason",
        ],
        ["orders/lab_result.ndjson"] =
        [
            "id", "reportId", "itemCode", "itemName", "versionNumber", "valueKind", "valueText", "unit", "referenceLow", "referenceHigh", "referenceText", "labFlag",
            "importId", "correctionId", // correctionId は #534（版18）
        ],
        ["orders/lab_result_link.ndjson"] =
        [
            "id", "reportId", "linkNo", "patientId", "labOrderId", "reviewerStaffId", "method", "demographicsVersion", "identityDiffer", "reason", "linkedBy", "linkedAt",
            "requestId",
        ],
        ["orders/lab_result_unlink.ndjson"] = ["linkId", "reportId", "patientId", "reason", "unlinkedBy", "unlinkedAt", "requestId"],
        ["orders/lab_result_import_rejection.ndjson"] = ["id", "code", "lineNo", "fieldName", "accessionNo", "fileSize", "fileSha256", "rejectedBy", "rejectedAt"],
        // 検査結果の訂正・医師の確認・既読・拒んだ訂正の6つの項目の種類（#534、版18。lab-results-review.md 12節）。項目の名前は列の名前の lowerCamelCase
        ["orders/lab_report_correction.ndjson"] = ["id", "reportId", "revisionNo", "importId", "reportedOn", "contentSha256", "changedItemCount", "addedItemCount"],
        ["orders/lab_result_review.ndjson"] = ["id", "linkId", "patientId", "reportId", "reviewedBy", "reviewedAt", "itemCount", "requestId"],
        ["orders/lab_result_review_item.ndjson"] = ["reviewId", "resultId", "reportId"],
        ["orders/lab_result_unlink_ack.ndjson"] = ["linkId", "staffId", "patientId", "ackedAt", "requestId"],
        ["orders/lab_result_import_rejection_report.ndjson"] = ["rejectionId", "reportId", "reason", "contentSha256"],
        ["orders/lab_result_blocked_correction_ack.ndjson"] = ["rejectionId", "reportId", "staffId", "linkId", "patientId", "ackedAt", "requestId"],
        // 検査結果への対応の7つの項目の種類（#949、版26。lab-result-followups.md 12節、tenant-export.md 26節）。項目の名前は列の名前の lowerCamelCase
        ["orders/lab_followup_kind.ndjson"] = ["id", "code", "name", "handling", "assigneeRole", "active", "displayOrder", "updatedAt", "updatedBy"],
        ["orders/lab_followup.ndjson"] = ["id", "reportId", "linkId", "patientId", "reviewId", "kindId", "memo", "instructedBy", "instructedAt", "requestId"],
        ["orders/lab_followup_action.ndjson"] =
        [
            "id", "followupId", "patientId", "entryKind", "occurredAt", "method", "result", "encounterId", "note", "retractsActionId", "afterUnlink", "recordedBy",
            "recordedAt", "requestId",
        ],
        ["orders/lab_followup_withdrawal.ndjson"] = ["followupId", "patientId", "reason", "withdrawnBy", "withdrawnAt", "requestId"],
        ["orders/lab_followup_correction_ack.ndjson"] = ["followupId", "correctionId", "reportId", "patientId", "ackedBy", "ackedAt", "requestId"],
        ["orders/lab_followup_unlink_ack.ndjson"] = ["followupId", "linkId", "patientId", "note", "ackedBy", "ackedAt", "requestId"],
        ["orders/lab_followup_blocked_ack.ndjson"] = ["followupId", "rejectionId", "reportId", "patientId", "ackedBy", "ackedAt", "requestId"],
        // Orders の設定の変更の記録（#534、版18。lab-results-review.md 5.6・12節。care.setting_change と同じ形。orders.setting は作り直す）
        ["orders/setting_change.ndjson"] = ["id", "key", "revision", "oldValue", "value", "reason", "changedAt", "changedBy"],
        // 栄養指導の依頼の5つの項目の種類（#733、tenant-export.md 20.11。#537 の表を検査と同じ版で入れた）。項目の名前は列の名前の lowerCamelCase
        ["orders/nutrition_request.ndjson"] = ["id", "patientId", "encounterId", "author", "createdAt", "createRequestId"],
        ["orders/nutrition_request_draft.ndjson"] =
        [
            "nutritionRequestId", "versionNumber", "patientId", "author", "purpose", "requestedGuidance", "cautions", "revision", "lastDraftedAt", "finalizedVersionId",
            "discardedAt", "discardedBy",
        ],
        ["orders/nutrition_request_version.ndjson"] =
        [
            "id", "nutritionRequestId", "patientId", "versionNumber", "supersedesVersionId", "correctionReason", "purpose", "requestedGuidance", "cautions", "author",
            "finalizedBy", "finalizedAt", "finalizedFromRevision", "finalizeRequestId", "patientDemographicsVersion",
        ],
        ["orders/nutrition_request_cancellation.ndjson"] =
        [
            "nutritionRequestId", "patientId", "author", "cancelledVersionId", "cancelledVersionNumber", "cause", "reason", "cancelledBy", "cancelledAt", "cancelRequestId",
        ],
        ["orders/nutrition_request_acceptance.ndjson"] = ["nutritionRequestId", "patientId", "acceptedVersionId", "acceptedBy", "acceptedAt", "acceptRequestId"],
        // 依頼の取消の確かめ（#538、nutrition-records.md 5.5・10節。形の版22）
        ["orders/nutrition_request_cancellation_ack.ndjson"] = ["nutritionRequestId", "patientId", "ackedBy", "ackedAt", "ackRequestId"],
        // 次回の目安と版（#539、next-visit-guide.md 5.5。形の版19）。項目の名前は列の名前の lowerCamelCase（Issue539NextVisitGuideExportTests の N1）
        ["orders/next_visit_guide.ndjson"] = ["id", "encounterId", "patientId", "serviceDate", "createdAt", "createdBy"],
        ["orders/next_visit_guide_version.ndjson"] =
        [
            "id", "guideId", "patientId", "baseDate", "versionNumber", "previousVersionNumber", "previousKind", "kind", "basis", "intervalCount", "targetDate", "memo",
            "removalCause", "removalReason", "requestId", "recordedAt", "recordedBy",
        ],
        // 処方箋の発行・交付・始末・出さないの記録（#541、prescription-slips.md 13節。形の版27）。項目の名前は列の名前の lowerCamelCase
        ["orders/prescription_slip.ndjson"] =
        [
            "id", "prescriptionId", "patientId", "versionId", "versionNumber", "prescriber", "issueNumber", "prevIssueNumber", "prevVersionNumber", "prevSlipDate",
            "reissueCause", "reissueReason", "slipDate", "formEdition", "signatureMode", "patientDemographicsVersion", "facilityProfileVersionId",
            "insuranceSelectionSequence", "mainInsuranceVersionId", "publicExpense1VersionId", "publicExpense2VersionId", "pageCount", "content", "contentSchema",
            "contentSha256", "issuedAt", "issuedBy", "issueRequestId",
        ],
        ["orders/prescription_slip_handover.ndjson"] = ["slipId", "patientId", "handedAt", "handedBy", "requestId"],
        ["orders/prescription_slip_settlement.ndjson"] = ["slipId", "patientId", "outcome", "note", "settledAt", "settledBy", "requestId"],
        ["orders/prescription_slip_waiver.ndjson"] =
            ["versionId", "prescriptionId", "patientId", "versionNumber", "reason", "note", "recordedAt", "recordedBy", "requestId"],
    };

    /// <summary>15.4 の項目の種類ごとの並べ方。</summary>
    public static readonly IReadOnlyDictionary<string, string[]> SortKeys = new Dictionary<string, string[]>
    {
        [MasterReferenceFile] = ["kind", "source", "version"],
        [PrescriptionFile] = ["id"],
        [ContentFile] = ["id"],
        [LineFile] = ["contentId", "lineNo"],
        [TimingFile] = ["contentId", "lineNo", "timing"],
        [DraftFile] = ["prescriptionId", "versionNumber", "attemptNumber"],
        [VersionFile] = ["prescriptionId", "versionNumber"],
        [CancellationFile] = ["prescriptionId"],
        [DiseaseFile] = ["id"],
        [DiseaseContentFile] = ["id"],
        [DiseaseModifierFile] = ["contentId", "seq"],
        [DiseaseVersionFile] = ["diseaseId", "versionNumber"],
        [DiseaseCancellationFile] = ["diseaseId"],
        ["orders/lab_set.ndjson"] = ["id"], // #733（20.4）
        ["orders/lab_set_item.ndjson"] = ["setId", "itemNo"],
        ["orders/lab_order.ndjson"] = ["id"],
        ["orders/lab_order_content.ndjson"] = ["id"],
        ["orders/lab_order_item.ndjson"] = ["contentId", "itemNo"],
        ["orders/lab_order_draft.ndjson"] = ["labOrderId", "versionNumber"],
        ["orders/lab_order_version.ndjson"] = ["labOrderId", "versionNumber"],
        ["orders/lab_order_number.ndjson"] = ["labOrderId"],
        ["orders/lab_order_number_counter.ndjson"] = [], // 医療機関に1行
        ["orders/lab_order_cancellation.ndjson"] = ["labOrderId"],
        ["orders/lab_result_source.ndjson"] = ["id"],
        ["orders/lab_result_import.ndjson"] = ["id"],
        ["orders/lab_report.ndjson"] = ["id"],
        ["orders/lab_result.ndjson"] = ["reportId", "itemCode", "versionNumber"],
        ["orders/lab_result_link.ndjson"] = ["reportId", "linkNo"],
        ["orders/lab_result_unlink.ndjson"] = ["linkId"],
        ["orders/lab_result_import_rejection.ndjson"] = ["id"],
        ["orders/lab_report_correction.ndjson"] = ["reportId", "revisionNo"], // #534（版18。lab-results-review.md 12節）
        ["orders/lab_result_review.ndjson"] = ["id"],
        ["orders/lab_result_review_item.ndjson"] = ["reviewId", "resultId"],
        ["orders/lab_result_unlink_ack.ndjson"] = ["linkId", "staffId"],
        ["orders/lab_result_import_rejection_report.ndjson"] = ["rejectionId", "reportId"],
        ["orders/lab_result_blocked_correction_ack.ndjson"] = ["rejectionId", "reportId", "staffId"],
        ["orders/lab_followup_kind.ndjson"] = ["id"], // #949（版26）
        ["orders/lab_followup.ndjson"] = ["id"],
        ["orders/lab_followup_action.ndjson"] = ["id"],
        ["orders/lab_followup_withdrawal.ndjson"] = ["followupId"],
        ["orders/lab_followup_correction_ack.ndjson"] = ["followupId", "correctionId"],
        ["orders/lab_followup_unlink_ack.ndjson"] = ["followupId"],
        ["orders/lab_followup_blocked_ack.ndjson"] = ["followupId", "rejectionId"],
        ["orders/setting_change.ndjson"] = ["key", "revision"],
        ["orders/nutrition_request.ndjson"] = ["id"], // #733（20.11）
        ["orders/nutrition_request_draft.ndjson"] = ["nutritionRequestId", "versionNumber"],
        ["orders/nutrition_request_version.ndjson"] = ["nutritionRequestId", "versionNumber"],
        ["orders/nutrition_request_cancellation.ndjson"] = ["nutritionRequestId"],
        ["orders/nutrition_request_acceptance.ndjson"] = ["nutritionRequestId"],
        ["orders/nutrition_request_cancellation_ack.ndjson"] = ["nutritionRequestId"], // #538
        ["orders/next_visit_guide.ndjson"] = ["id"], // #539（next-visit-guide.md 5.5）
        ["orders/next_visit_guide_version.ndjson"] = ["guideId", "versionNumber"],
        ["orders/prescription_slip.ndjson"] = ["prescriptionId", "issueNumber"], // #541（prescription-slips.md 13節）
        ["orders/prescription_slip_handover.ndjson"] = ["slipId"],
        ["orders/prescription_slip_settlement.ndjson"] = ["slipId"],
        ["orders/prescription_slip_waiver.ndjson"] = ["versionId"],
    };

    /// <summary>
    /// 処方の6つの表と、書き出さない列（15.4）。版の ID（drug_release_id・usage_release_id）は書き出さず、出典と版の文字で書く（取り込み先で引き直す。
    /// 行の比較では (種類, 出典, 版) に置き換えて比べる）。content_complete・line_dose_mode・unit_decimals は、取り込みで中身・行から入れ直す列（<see cref="RebuiltColumns"/>）。
    /// </summary>
    public static readonly (string Table, string ItemType, string File, string[] NotExported)[] Tables =
    [
        ("orders.prescription", "orders.prescription", PrescriptionFile, []),
        ("orders.prescription_content", "orders.prescription_content", ContentFile, []),
        ("orders.prescription_line", "orders.prescription_line", LineFile, ["content_complete", "drug_release_id", "usage_release_id"]),
        ("orders.prescription_line_timing_dose", "orders.prescription_line_timing_dose", TimingFile, ["line_dose_mode", "unit_decimals"]),
        ("orders.prescription_draft", "orders.prescription_draft", DraftFile, []),
        ("orders.prescription_version", "orders.prescription_version", VersionFile, ["content_complete"]),
        ("orders.prescription_cancellation", "orders.prescription_cancellation", CancellationFile, []), // 処方の取消（#540、prescriptions.md 15.10）
        // 病名（#554、16.4）：版の ID は出典と版の文字で書き、種類（常に 'disease'）と置き換える版の番号の写しは書かずに取り込みで入れ直す
        ("orders.disease", "orders.disease", DiseaseFile, []),
        ("orders.disease_content", "orders.disease_content", DiseaseContentFile, ["disease_release_id", "disease_release_kind"]),
        ("orders.disease_content_modifier", "orders.disease_content_modifier", DiseaseModifierFile, ["modifier_release_id", "modifier_release_kind"]),
        ("orders.disease_version", "orders.disease_version", DiseaseVersionFile, ["supersedes_version_number"]),
        ("orders.disease_cancellation", "orders.disease_cancellation", DiseaseCancellationFile, []), // 病名の取消（#470、diseases.md 15.9）
    ];

    /// <summary>書き出さないが、取り込みで同じ値に入れ直す列（行の比較では元と同じ値であることも見る）。</summary>
    public static readonly IReadOnlySet<string> RebuiltColumns = new HashSet<string>(StringComparer.Ordinal) { "content_complete", "line_dose_mode", "unit_decimals", "disease_release_kind", "modifier_release_kind", "supersedes_version_number" };

    /// <summary>版の ID の列（行の比較では落とし、Issue447 の往復の試験が (種類, 出典, 版) に置き換えて比べる）。</summary>
    public static readonly IReadOnlySet<string> ReleaseIdColumns = new HashSet<string>(StringComparer.Ordinal) { "drug_release_id", "usage_release_id", "disease_release_id", "modifier_release_id" };

    /// <summary>書き出さないマスタの表（15.4。行の比較では、版の ID を (種類, 出典, 版) に置き換えて元と同じことを確かめる）。</summary>
    public static readonly string[] MasterTables = ["orders.master_release", "orders.master_current", "orders.drug", "orders.drug_unit", "orders.drug_total_unit", "orders.usage"];
}
