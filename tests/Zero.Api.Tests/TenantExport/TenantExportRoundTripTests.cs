using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Modules.Tenancy;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 書き出しの形（5節）、書き出し（6.1節）、取り込み（6.2節）、元と比べる項目（7節）の受入試験（#274、リスクA）。実装より先に qa が書いた。
/// 設計メモ 13.1節の試験の名前（Export_ContainsNoRowOfOtherTenant など）に合わせている。実装前なので、すべて Status=Pending を付けている（外すのは実装の PR）。
/// </summary>
public sealed partial class TenantExportRoundTripTests : TenantExportTestBase
{
    /// <summary>診療支援層の項目の種類の項目（tenant-export.md 17.4 の表の写し。care.setting は作り直すのでファイルがない）。</summary>
    private static readonly Dictionary<string, string[]> CareKeys = new()
    {
        // 文書と様式（#550、31節。版33）
        ["documents/template.ndjson"] =
        [
            "id", "kind", "name", "active", "displayOrder", "revision", "createdAt", "createdBy", "updatedAt", "updatedBy",
        ],
        ["documents/template_version.ndjson"] =
        [
            "id", "templateId", "versionNumber", "previousVersionNumber", "title", "identityFieldNo", "identityKind", "createdAt", "createdBy",
            "requestId",
        ],
        ["documents/template_field.ndjson"] =
        [
            "versionId", "fieldNo", "fieldKey", "kind", "label", "role", "required", "unitText", "valueOrigin", "measurementItemId",
        ],
        ["documents/template_choice.ndjson"] =
        [
            "versionId", "fieldNo", "kind", "choiceNo", "choiceKey", "label",
        ],
        ["documents/template_field_lab_item.ndjson"] =
        [
            "versionId", "fieldNo", "kind", "sourceId", "itemCode",
        ],
        ["documents/document.ndjson"] =
        [
            "id", "patientId", "encounterId", "kind", "templateId", "createdAt", "createdBy", "requestId",
        ],
        ["documents/document_draft.ndjson"] =
        [
            "documentId", "versionNumber", "attemptNumber", "patientId", "templateVersionId", "previousAttemptNumber", "author", "baseVersionId",
            "baseVersionNumber", "correctionReason", "correctionRequestId", "revision", "entryDate", "planRoundKind", "planRoundNumber", "createdAt",
            "lastSavedAt", "finalizedVersionId",
        ],
        ["documents/draft_field.ndjson"] =
        [
            "documentId", "versionNumber", "attemptNumber", "patientId", "templateVersionId", "fieldNo", "kind", "text", "valueText", "value2Text",
            "valueDate", "checked", "copiedFromVersionId", "copiedFromFieldNo",
        ],
        ["documents/draft_choice.ndjson"] =
        [
            "documentId", "versionNumber", "attemptNumber", "patientId", "templateVersionId", "fieldNo", "kind", "choiceNo", "selected",
        ],
        ["documents/draft_source.ndjson"] =
        [
            "id", "documentId", "versionNumber", "attemptNumber", "patientId", "templateVersionId", "fieldNo", "fieldKind", "position", "sourceKind",
            "sourceId", "source2Id", "preinterviewVersionId", "labReportId", "labLinkId", "labResultVersion", "labSourceId", "itemCode", "itemName",
            "valueText", "value2Text", "unit", "measuredAt", "recordedBy", "collectedOn", "sourceVersionNumber", "sourceFinalizedAt", "text",
            "textSchema", "insertedAt", "insertedBy", "addedRevision", "removedRevision",
        ],
        ["documents/document_version.ndjson"] =
        [
            "id", "documentId", "patientId", "versionNumber", "templateVersionId", "draftAttemptNumber", "finalizedBy", "finalizedAt",
            "finalizedFromRevision", "finalizeRequestId", "correctionReason", "entryDate", "planRoundKind", "planRoundNumber",
            "patientDemographicsVersion", "facilityProfileVersionId", "physicianName", "contentSchema", "contentSha256",
        ],
        ["documents/version_field.ndjson"] =
        [
            "versionId", "documentId", "patientId", "templateVersionId", "fieldNo", "kind", "text", "valueText", "value2Text", "valueDate", "checked",
            "copiedFromVersionId", "copiedFromFieldNo",
        ],
        ["documents/version_choice.ndjson"] =
        [
            "versionId", "documentId", "patientId", "templateVersionId", "fieldNo", "kind", "choiceNo", "selected",
        ],
        ["documents/version_source.ndjson"] =
        [
            "id", "versionId", "documentId", "patientId", "templateVersionId", "fieldNo", "fieldKind", "position", "sourceKind", "sourceId",
            "source2Id", "preinterviewVersionId", "labReportId", "labLinkId", "labResultVersion", "labSourceId", "itemCode", "itemName", "valueText",
            "value2Text", "unit", "measuredAt", "recordedBy", "collectedOn", "sourceVersionNumber", "sourceFinalizedAt", "text", "textSchema",
            "insertedAt", "insertedBy",
        ],
        ["documents/draft_discard.ndjson"] =
        [
            "documentId", "versionNumber", "attemptNumber", "reason", "discardedBy", "discardedAt", "requestId",
        ],
        ["documents/document_cancellation.ndjson"] =
        [
            "documentId", "cancelledVersionId", "cancelledVersionNumber", "reason", "cancelledBy", "cancelledAt", "requestId",
        ],
        ["documents/document_notice_ack.ndjson"] =
        [
            "id", "versionId", "documentId", "patientId", "fieldNo", "kind", "observedId", "acknowledgedBy", "acknowledgedAt", "requestId",
        ],
        // 印刷・交付・渡し方・設定の変更の記録（#550 の C。形の版35）
        ["documents/document_print.ndjson"] =
        [
            "id", "versionId", "documentId", "patientId", "printNumber", "printKind", "purpose", "layoutVersion", "pageCount", "composedSha256", "printedAt",
            "printedBy", "requestId", "acknowledgedDemographicsVersion", "unlinkedSourcesAcknowledged",
        ],
        ["documents/document_handover.ndjson"] =
        [
            "id", "versionId", "documentId", "patientId", "encounterId", "methodId", "handedAt", "handedBy", "requestId", "acknowledgedDemographicsVersion",
            "notPrintedAcknowledged",
        ],
        ["documents/handover_method.ndjson"] =
        [
            "id", "code", "label", "active", "displayOrder", "requestId", "createdAt", "createdBy", "updatedAt", "updatedBy",
        ],
        ["documents/setting_change.ndjson"] = ["id", "key", "revision", "oldValue", "value", "reason", "changedBy", "changedAt"],
        ["care/setting_change.ndjson"] = ["id", "key", "revision", "oldValue", "value", "reason", "changedAt", "changedBy"],
        ["care/extraction_run.ndjson"] =
        [
            "id", "runAt", "asOfDate", "runBy", "overdueDays", "sinceLastVisitDays", "earlyWindowDays", "repickAfterCloseDays", "failsafeSettingKeys", "visitClasses",
            "outcome", "enrolledCount", "createdCount", "alreadyOpenCount", "suppressedCount", "unreadableCount", "outOfScopeCount", "notMatchingCount",
        ],
        ["care/enrollment.ndjson"] =
        [
            "id", "patientKeySystem", "patientKeyValue", "program", "status", "primaryStaffId", "startedAt", "startedBy", "endedAt", "endedBy", "endReason", "endNote",
            "lastRunId", "lastSourceState", "sourceStateSinceRunId", "stillMatchingClosedTaskId", "identityBirthDate", "version",
        ],
        ["care/enrollment_primary_staff_change.ndjson"] = ["id", "enrollmentId", "enrollmentVersion", "fromStaffId", "toStaffId", "changedAt", "changedBy"], // 版32（#557。17.14）
        ["care/task.ndjson"] =
        [
            "id", "kind", "enrollmentId", "patientKeySystem", "patientKeyValue", "status", "assigneeStaffId", "createdAt", "createdByRunId", "factFingerprint", "outcome",
            "outcomeAppointmentRef", "cancelReason", "closedAt", "closedBy", "closeNote", "lastRunId", "lastMatchState", "version",
        ],
        ["care/task_trigger.ndjson"] = ["taskId", "seq", "conditionKind", "referenceBasis", "referenceRef", "referenceDate", "thresholdDays", "elapsedDays", "asOfDate"],
        ["care/task_assignment.ndjson"] = ["id", "taskId", "fromStaffId", "toStaffId", "kind", "memo", "changedAt", "changedBy"],
        ["care/contact_attempt.ndjson"] =
            ["id", "taskId", "entryKind", "clientRequestId", "attemptedAt", "method", "result", "note", "enteredInErrorOf", "recordedAt", "recordedBy"],
        ["care/source_patient_lookup.ndjson"] = ["id", "patientKeySystem", "patientKeyValue", "lookedUpBy", "lookedUpAt", "result"],
    };

    // 5.3節の「項目の種類」ごとの項目（JSON の名前）。設計メモの表を試験のデータとして書き写したもの（実装の定数は読まない）。
    private static readonly Dictionary<string, string[]> ExpectedKeys = WithBillingLink(new()
    {
        // 利用状態・2つの版番号・最後のログイン（#84、staff-administration.md 14節。形の版36）
        ["access/user.ndjson"] = ["id", "loginId", "displayName", "createdAt", "usageStatus", "usageRevision", "credentialRevision", "lastLoginAt"],
        ["access/staff.ndjson"] = ["id", "userId", "roles", "createdAt", "rolesRevision", "registeredBy"], // 登録した人は形の版39（#84 の実装C）
        ["access/staff_role_change.ndjson"] = ["id", "staffId", "changedBy", "changedAt", "rolesBefore", "rolesAfter", "reason", "changeRequestId", "approvedBy", "approvalKind"],
        // 申請と決定（#84 の実装B。形の版38）
        ["access/staff_change_request.ndjson"] =
            ["id", "kind", "staffId", "baseRoles", "baseRolesRevision", "baseUsageRevision", "requestedRoles", "settingKey", "baseSettingRevision", "baseSettingValue", "requestedSettingValue",
             "basePolicyRevision", "reason", "requesterUsageRevision", "requesterRolesRevision", "requesterCredentialRevision", "requestedBy", "requestedAt", "expiresAt"],
        ["access/staff_change_decision.ndjson"] = ["changeRequestId", "outcome", "requestedBy", "decidedBy", "decidedAt", "approvalKind", "reason"],
        // 利用状態の変更の履歴（#84。形の版36）
        ["access/user_usage_change.ndjson"] =
            ["id", "userId", "revision", "statusBefore", "statusAfter", "actorKind", "changedBy", "approvalKind", "changeRequestId", "approvedBy", "reason", "changedAt"],
        // 医療機関の届け出た情報の版（#910、prescription-slips.md 13節。形の版20）。項目の名前は列の名前を camelCase にしたもの
        ["access/facility_profile_version.ndjson"] =
            ["id", "version", "prevVersion", "name", "address", "phone", "prefectureCode", "institutionCode", "recordedAt", "recordedBy", "requestId"],
        ["patients/patient.ndjson"] = ["id", "patientNumber", "registrationRequestId", "duplicateCheck", "registeredAt", "registeredBy"],
        ["patients/patient_number_counter.ndjson"] = ["lastBody"],
        ["patients/demographics_version.ndjson"] = ["id", "patientId", "version", "changeKind", "name", "nameKana", "birthDate", "sex", "postalCode", "address", "phone", "reason", "recordedAt", "recordedBy"],
        ["patients/registration_dismissed_candidate.ndjson"] = ["patientId", "candidatePatientId"],
        ["patients/correction_review_acknowledgement.ndjson"] = ["id", "patientId", "version", "acknowledgedAt", "acknowledgedBy"],
        ["patients/identity_link.ndjson"] = ["id", "patientLow", "patientHigh", "generation", "reason", "createdAt", "createdBy"],
        ["patients/identity_link_removal.ndjson"] = ["linkId", "reason", "removedAt", "removedBy"],
        // 保険の記録（#612。insurance.md 8節）。項目の名前は列の名前を camelCase にしたもの（設計メモに16節がまだないので推測）
        ["patients/insurance.ndjson"] = ["id", "patientId", "kind", "requestId", "createdAt", "createdBy"],
        ["patients/insurance_version.ndjson"] =
        [
            "id", "patientId", "insuranceId", "kind", "version", "changeKind", "status", "prevVersion", "prevStatus", "insurerNumber", "insuredSymbol", "insuredNumber",
            "insuredBranch", "insuredRelationship", "payerNumber", "recipientNumber", "validFrom", "validTo", "reason", "recordedAt", "recordedBy",
        ],
        ["patients/insurance_verification.ndjson"] = ["id", "patientId", "insuranceId", "verifiedOn", "method", "requestId", "recordedAt", "recordedBy"],
        ["patients/insurance_review_acknowledgement.ndjson"] = ["id", "patientId", "insuranceVersionId", "changeKind", "acknowledgedAt", "acknowledgedBy"],
        // 患者の背景（#609。tenant-export.md 30.3。形の版31）
        ["patients/background_entry.ndjson"] = ["id", "patientId", "section", "requestId", "createdAt", "createdBy"],
        ["patients/allergy_entry_version.ndjson"] =
        [
            "id", "patientId", "entryId", "section", "version", "changeKind", "status", "prevVersion", "prevStatus", "retractionReason", "recordedAt", "recordedBy",
            "cause", "causeCodeSystem", "causeCode", "symptom",
        ],
        ["patients/medical_history_entry_version.ndjson"] =
        [
            "id", "patientId", "entryId", "section", "version", "changeKind", "status", "prevVersion", "prevStatus", "retractionReason", "recordedAt", "recordedBy",
            "conditionName", "period", "note", "codeSystem", "code", "source",
        ],
        ["patients/outside_medication_entry_version.ndjson"] =
        [
            "id", "patientId", "entryId", "section", "version", "changeKind", "status", "prevVersion", "prevStatus", "retractionReason", "recordedAt", "recordedBy",
            "drugName", "dosage", "prescriberKind", "prescriberName", "codeSystem", "code", "source", "endedPeriod",
        ],
        ["patients/background_section_event.ndjson"] =
        [
            "id", "patientId", "section", "stateVersion", "eventKind", "entryId", "prevStateVersion", "prevEventKind", "activeEntriesBefore", "activeEntriesAfter",
            "source", "recordedAt", "recordedBy",
        ],
        ["reception/department.ndjson"] = ["id", "code", "name", "displayOrder", "active", "revision"],
        ["reception/department_change.ndjson"] = ["id", "departmentId", "kind", "name", "previousName", "displayOrder", "active", "revision", "changedAt", "changedBy"],
        ["reception/encounter.ndjson"] = ["id", "patientId", "serviceDate", "acceptedAt", "acceptedBy", "departmentId", "attendingPhysician", "visitKind", "sameDayReason", "identityLinkAcknowledged", "createRequestId", "appointmentId"],
        ["reception/encounter_status_change.ndjson"] = ["id", "encounterId", "sequence", "fromStatus", "toStatus", "cause", "reason", "sourceId", "changedAt", "changedBy", "changedByKind", "requestId"], // requestId は #545（手での戻し。版21）
        // 受付の設定（状態の表示名）の変更の記録（#545。reception-list-remaining.md 10節。版21）
        ["reception/setting_change.ndjson"] = ["id", "key", "revision", "oldValue", "value", "reason", "changedBy", "changedAt"],
        // 受付の保険の選択と資格確認（#530。reception-insurance.md 9節。版14）
        ["reception/encounter_insurance_selection.ndjson"] = ["id", "encounterId", "patientId", "sequence", "prevSequence", "requestId", "selectedAt", "selectedBy"],
        ["reception/encounter_insurance_selection_member.ndjson"] = ["selectionId", "patientId", "position", "kind", "insuranceId", "insuranceVersionId"],
        ["reception/encounter_eligibility_check.ndjson"] = ["id", "encounterId", "patientId", "sequence", "outcome", "method", "insuranceId", "targetKind", "patientVerificationId", "requestId", "checkedAt", "checkedBy"],
        // 予約（#345。appointments.md 5.3 で「書き出す」と決めた2つの表。項目の名前は、ほかの表と同じく列の名前を camelCase にしたもの（推測））
        ["reception/appointment.ndjson"] = ["id", "patientId", "createdAt", "createdBy", "identityLinkAcknowledged", "createRequestId"],
        ["reception/appointment_event.ndjson"] = ["id", "appointmentId", "sequence", "previousSequence", "fromStatus", "toStatus", "cause", "serviceDate", "startTime", "durationMinutes", "departmentId", "attendingPhysician", "kind", "memo", "encounterId", "cancelReasonKind", "reason", "changedAt", "changedBy"],
        // #546（questionnaire-intake.md 11節。形の版24）の問診の11の表。画像のバイト列は reception/questionnaire_image_content/ に1枚1ファイルで置き、画像がなければファイルもない
        ["reception/questionnaire_item.ndjson"] = ["id", "code", "kind", "standardKind", "name", "displayOrder", "active", "revision"],
        ["reception/questionnaire_item_change.ndjson"] = ["id", "itemId", "kind", "name", "displayOrder", "active", "revision", "changedBy", "changedAt"],
        ["reception/questionnaire.ndjson"] = ["id", "createdBy", "createdAt", "createRequestId"],
        ["reception/questionnaire_change.ndjson"] = ["questionnaireId", "changeNumber", "previousChangeNumber", "kind", "changedBy", "changedAt"],
        ["reception/questionnaire_link.ndjson"] = ["id", "questionnaireId", "linkNumber", "changeNumber", "encounterId", "patientId", "linkedBy", "linkedAt", "requestId"],
        ["reception/questionnaire_unlink.ndjson"] = ["id", "linkId", "questionnaireId", "encounterId", "patientId", "changeNumber", "reason", "disposition", "unlinkedBy", "unlinkedAt", "requestId"],
        ["reception/questionnaire_entry_version.ndjson"] = ["id", "questionnaireId", "versionNumber", "previousVersionNumber", "changeNumber", "freeText", "correctionReason", "enteredBy", "enteredAt", "requestId"],
        ["reception/questionnaire_answer.ndjson"] = ["id", "entryVersionId", "itemId", "itemKind", "itemName", "presence", "text"],
        ["reception/questionnaire_image.ndjson"] = ["id", "questionnaireId", "changeNumber", "kind", "mediaType", "byteSize", "width", "height", "orientation", "sha256", "originalSha256", "transferredFromImageId", "transferredFromReason", "attachedBy", "attachedAt", "requestId"],
        ["reception/questionnaire_image_removal.ndjson"] = ["id", "imageId", "questionnaireId", "imageSha256", "changeNumber", "reasonKind", "reason", "disposition", "removedBy", "removedAt", "requestId"],
        ["reception/questionnaire_confirmation.ndjson"] = ["id", "questionnaireId", "linkId", "encounterId", "patientId", "confirmedThroughChangeNumber", "confirmedProfession", "confirmedBy", "confirmedAt", "requestId"],
        // #422（record-corrections.md 5.2・5.3・13節）で足した列と表。項目の名前は列の名前を camelCase にしたもの（推測）
        // #548（record-addenda.md 10節。形の版15）で追記の3列を足した
        ["records/clinical_record.ndjson"] = ["id", "patientId", "recordContext", "encounterId", "recordType", "author", "createdAt", "createRequestId", "rewriteOfRecordId", "rewriteOfPatientId", "addendumOfRecordId", "addendumOfVersionId", "addendumOfVersionNumber", "nutritionRequestId", "nutritionRequestedBy"],
        ["records/record_draft.ndjson"] = ["recordId", "versionNumber", "attemptNumber", "previousAttemptNumber", "patientId", "author", "subjective", "objective", "assessment", "plan", "clinicalAt", "revision", "lastDraftedAt", "finalizedVersionId", "baseVersionId", "baseVersionNumber", "correctionReason", "createRequestId", "guidanceMinutes", "guidanceForm"],
        ["records/record_version.ndjson"] = ["id", "recordId", "patientId", "versionNumber", "supersedesVersionId", "supersedesVersionNumber", "correctionReason", "subjective", "objective", "assessment", "plan", "clinicalAt", "lastDraftedAt", "author", "finalizedAt", "finalizedBy", "patientDemographicsVersion", "finalizedFromRevision", "finalizeRequestId", "guidanceMinutes", "guidanceForm"],
        // #538（nutrition-records.md 10節。形の版22）：栄養指導の記録の既読・取消の確かめ
        ["records/nutrition_record_read.ndjson"] = ["recordId", "versionId", "versionNumber", "patientId", "readBy", "readAt", "readRequestId"],
        ["records/nutrition_record_void_ack.ndjson"] = ["recordId", "patientId", "ackedBy", "ackedAt", "ackRequestId"],
        ["records/record_voiding.ndjson"] = ["recordId", "patientId", "author", "voidedVersionId", "voidedVersionNumber", "reason", "voidedBy", "voidedAt", "voidRequestId"],
        ["records/record_draft_discard.ndjson"] = ["recordId", "versionNumber", "attemptNumber", "patientId", "author", "reason", "discardedBy", "discardedAt"],
        // #531（preinterview.md 14節、tenant-export.md 18節）：予診と測定の項目。項目の名前は列の名前を camelCase にしたもの
        ["records/measurement_item.ndjson"] = ["id", "code", "standardKind", "name", "unit", "decimalPlaces", "rangeLow", "rangeHigh", "displayOrder", "active", "revision"],
        ["records/measurement_item_change.ndjson"] = ["id", "itemId", "kind", "name", "rangeLow", "rangeHigh", "displayOrder", "active", "revision", "changedAt", "changedBy"],
        ["records/preinterview.ndjson"] = ["id", "patientId", "encounterId", "createdBy", "createdAt", "createRequestId"],
        ["records/preinterview_version.ndjson"] =
        [
            "id", "preinterviewId", "patientId", "encounterId", "versionNumber", "previousVersionNumber", "measuredAt", "interview", "correctionReason",
            "recordedAt", "recordedBy", "recordedProfession", "requestId",
        ],
        ["records/preinterview_measurement.ndjson"] = ["id", "versionId", "patientId", "itemId", "unit", "decimalPlaces", "value", "rangeLow", "rangeHigh", "outOfRangeConfirmed"],
        ["records/preinterview_voiding.ndjson"] = ["id", "preinterviewId", "patientId", "encounterId", "reason", "voidedAt", "voidedBy", "requestId"],
        // #547（record-templates.md 9節。形の版28）：記録のひな形
        ["records/record_template.ndjson"] = ["id", "ownerStaffId", "target", "name", "displayOrder", "active", "revision", "createdAt", "createdBy", "updatedAt", "updatedBy", "createRequestId"],
        ["records/record_template_item.ndjson"] = ["templateId", "itemNo", "target", "section", "kind", "body", "label", "selection", "unit", "decimalPlaces"],
        ["records/record_template_choice.ndjson"] = ["templateId", "itemNo", "choiceNo", "kind", "label"],
        // #535（record-quotations.md 9.1、tenant-export.md 29節。形の版29）：O欄への引用
        ["records/record_draft_quotation.ndjson"] = ["recordId", "versionNumber", "attemptNumber", "addedRevision", "removedRevision", "id", "patientId", "section", "position", "sourceKind", "sourceId", "preinterviewVersionId", "labReportId", "labLinkId", "labResultVersion", "itemName", "valueText", "unit", "measuredAt", "collectedOn", "recordedBy", "quotedAt", "quotedBy"],
        ["records/record_version_quotation.ndjson"] = ["versionId", "recordId", "id", "patientId", "section", "position", "sourceKind", "sourceId", "preinterviewVersionId", "labReportId", "labLinkId", "labResultVersion", "itemName", "valueText", "unit", "measuredAt", "collectedOn", "recordedBy", "quotedAt", "quotedBy"],
        // #550 の D（documents.md 7.4.4、tenant-export.md 33節。形の版37）：記録の版の印刷
        ["records/record_version_print.ndjson"] = ["id", "versionId", "recordId", "patientId", "purpose", "layoutVersion", "pageCount", "printedAt", "printedBy"],
        ["records/record_version_print_lab_link.ndjson"] = ["printId", "patientId", "labReportId", "labLinkId"],
        ["audit/audit_entry.ndjson"] = ["chainKind", "chainSeq", "entryId", "occurredAt", "actorKind", "actorUserId", "action", "outcome", "patientId", "targetType", "targetId", "purpose", "accessReason", "clientAddress", "correlationId", "formatVersion", "prevHash", "entryHash"],
        ["audit/chain_checkpoint.ndjson"] = ["chainKind", "chainSeq", "entryHash", "createdAt", "formatVersion"],
    });

    /// <summary>会計連携の項目の種類（#433、tenant-export.md 14.4）と処方の項目の種類（#447、15.4）を足す。表は <see cref="BillingLinkExportCatalog"/>・<see cref="OrdersExportCatalog"/> に1つだけ置く。</summary>
    private static Dictionary<string, string[]> WithBillingLink(Dictionary<string, string[]> keys)
    {
        foreach (var (path, fields) in BillingLinkExportCatalog.Keys) keys.Add(path, fields);
        foreach (var (path, fields) in OrdersExportCatalog.Keys) keys.Add(path, fields); // 処方とマスタの版の参照（#447、tenant-export.md 15.4）
        foreach (var (path, fields) in CareKeys) keys.Add(path, fields); // 診療支援層の保存先（#560、tenant-export.md 17.4）
        return keys;
    }


    // ---- 場面（7.3節） ----

    [Fact]
    [Trait("Req", "#274-7.3")]
    public async Task Scenario_CoversEveryItemTypeAndEveryCodeOfTheDatabaseChecks()
    {
        // 場面の作り方の誤りは、ここで先に落とす（符号の一覧の値が全部出ていなければ、元と比べる試験が見逃す）
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var db = Root.Database;
        var counts = await CountsAsync(db, s.Tenant.Id);
        foreach (var (table, count) in counts) Assert.True(count > 0, $"場面に {table} の行がない");

        var statuses = await TextsAsync(db, "SELECT DISTINCT to_status FROM reception.encounter_status_change WHERE tenant_id = @t", ("t", s.Tenant.Id));
        Assert.Equal(EveryStatus.Order(), statuses.Order());
        var causes = await TextsAsync(db, "SELECT DISTINCT cause FROM reception.encounter_status_change WHERE tenant_id = @t", ("t", s.Tenant.Id));
        Assert.Equal(["accepted", "billing_submitted", "cancelled", "examination_started", "record_finalized"], causes.Order());
        var kinds = await TextsAsync(db, "SELECT DISTINCT change_kind FROM patients.demographics_version WHERE tenant_id = @t", ("t", s.Tenant.Id));
        Assert.Equal(["contact_update", "identity_correction", "registration"], kinds.Order());
        Assert.Equal(["first", "return"], (await TextsAsync(db, "SELECT DISTINCT visit_kind FROM reception.encounter WHERE tenant_id = @t", ("t", s.Tenant.Id))).Order());
        // 予約（#345）：T-1 の API で作れる出来事の種類がそろっている（来院・受診済み・受付の取消による戻しは T-2 で足す）
        Assert.Equal(["cancelled", "changed", "created", "marked_noshow", "noshow_reverted"], (await TextsAsync(db, "SELECT DISTINCT cause FROM reception.appointment_event WHERE tenant_id = @t", ("t", s.Tenant.Id))).Order());
        Assert.True(await CountAsync(db, "SELECT count(*) FROM records.record_draft WHERE tenant_id = @t AND finalized_version_id IS NULL", ("t", s.Tenant.Id)) > 0, "確定前の下書きがない");
        Assert.True(await CountAsync(db, "SELECT count(*) FROM records.record_draft WHERE tenant_id = @t AND finalized_version_id IS NOT NULL", ("t", s.Tenant.Id)) > 0, "確定した後の下書きの行がない");
        Assert.True(await CountAsync(db, "SELECT count(*) FROM patients.patient WHERE tenant_id = @t AND jsonb_typeof(to_jsonb(duplicate_check)) IS NOT NULL", ("t", s.Tenant.Id)) > 0);
        Assert.True(await CountAsync(db, "SELECT count(*) FROM patients.demographics_version WHERE tenant_id = @t AND name LIKE '%　%'", ("t", s.Tenant.Id)) > 0, "氏名に全角空白がない");
        Assert.True(await CountAsync(db, "SELECT count(*) FROM records.record_version WHERE tenant_id = @t AND char_length(objective || assessment || plan) >= 19000", ("t", s.Tenant.Id)) > 0, "長い欄がない");
    }

    // ---- 書き出しの形（5節） ----

    [Fact]
    [Trait("Req", "#274-5.1")]
    public async Task Export_WritesTheManifestAndOneFilePerItemTypeInTheCurrentFormatVersion()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(s.Tenant);

        var manifest = ManifestOf(folder);
        Assert.Equal("zero.tenant-export", (string?)manifest["format"]);
        Assert.Equal(41, (int?)manifest["formatVersion"]); // #1629（検査の依頼番号）で版41、#1635（診療科の版番号と変更の記録）で版40、#84 の実装C（職員を登録した人）で版39、#84 の実装B（申請と決定、承認）で版38、#550 の D（記録の版の印刷）で版37、#84（利用状態と変更の履歴）で版36、#550 の C（文書の印刷・交付・渡し方・設定）で版35、#550（文書と様式）で版34、#561（次回の目安による抽出の列）で版33、#557（台帳の登録の確かめと主担当の履歴）で版32、#609（患者の背景）で版31、#562 の検査漏れの列で版30。#535 のO欄への引用で版29。#547 の記録のひな形で版28。#541 の処方箋の発行・交付・始末・出さないの記録で版27。#949 の検査結果への対応で版26。#543 の会計連携の検査・栄養指導の明細で版25。#546 の問診で版24。#911 の処方の行の投与総量で版23。#538 の栄養指導の記録で版22。#545 の手での戻しと受付の設定で版21。#910 の医療機関の届け出た情報で版20。#539 の次回の目安で版19。#534 の検査結果の訂正・確認で版18。#470 の病名の取消で版17。#733 の検査で版16。#548 の追記で版15。#530 の受付の保険の選択と資格確認で版14。#612 の保険で版13（#609 が先に版を上げたらその次）。 // 予約の表（#345）・受付の appointmentId（#368）・会計連携の台帳（#433）・自動の処理の行と主体の種類（#434）・送った病名の明細（#467）・処方とマスタの版の参照（#447）・会計の結果と会計済み（#542）・病名（#554）・予診（#531）・継続管理（#560）・処方の取消（#540）を足して版を上げた（tenant-export.md 5.4・14.6・15.6、billing-automation.md 15.3）
        Assert.True(Guid.TryParse((string?)manifest["exportId"], out _));
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{6}Z$", (string?)manifest["createdAt"] ?? "");
        Assert.Equal(s.Tenant.Id.ToString(), (string?)manifest["tenant"]!["id"]);
        Assert.Equal(s.Tenant.Code, (string?)manifest["tenant"]!["code"]);
        Assert.Equal(s.Tenant.DisplayName, (string?)manifest["tenant"]!["displayName"]);
        Assert.NotNull(manifest["producer"]);
        var included = manifest["scope"]!["included"]!.AsArray().Select(x => (string?)x).Order().ToArray();
        Assert.Equal(["access", "audit", "billing_link", "care", "documents", "orders", "patients", "reception", "records"], included); // 文書は #550 で足した（31節）。 会計連携は #433 で、処方（orders）は #447 で、継続管理（care）は #560 で範囲に足した（14.6・15.6・17.6）
        var excluded = manifest["scope"]!["excluded"]!.AsArray().Select(x => (string?)x!["area"]).Order().ToArray();
        Assert.Equal(["auth_history", "settings"], excluded); // 検査の指示・セット・結果は #733 で範囲に入った（20.6）。病名（Orders の病名の表）は #554 で（16.6）、care は #560 で、保険の記録（#90）は #612 で範囲に入った（17.6・4.2）。検査の指示（#532）は後続のチケットで範囲に足すまで外に置く
        Assert.NotNull(manifest["externalReferences"]); // 範囲の外の参照がなくても、項目は空の配列で置く（3.2節・16.6）

        // 全部の項目の種類が、1つのファイルになっている。件数が0でも空のファイルを置く
        var listed = manifest["files"]!.AsArray().Select(f => (string)f!["path"]!).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(ExpectedKeys.Keys.Order(StringComparer.Ordinal), listed);
        Assert.Equal(ExpectedKeys.Keys.Append("manifest.json").Order(StringComparer.Ordinal), FilesOf(folder));
        foreach (var file in manifest["files"]!.AsArray())
        {
            var path = (string)file!["path"]!;
            Assert.Equal(LinesOf(folder, path).Length, (int)file["count"]!);
            Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(folder, path)))), (string)file["sha256"]!);
        }

        // 項目の名前は、設計メモの表のとおり（足りない項目も、余分な項目もない。E1 の項目を含む）
        foreach (var (path, keys) in ExpectedKeys)
        {
            foreach (var row in RowsOf(folder, path))
            {
                Assert.Equal(keys.Order(StringComparer.Ordinal), row.Select(p => p.Key).Order(StringComparer.Ordinal));
            }
        }
    }

    [Fact]
    [Trait("Req", "#274-5.3")]
    public async Task Export_CarriesEveryItemThatE1AssignsToTheFullExport()
    {
        // E1 6節の2：登録の要求ID、重複の確かめの結果、別人として登録のときの候補、訂正後の確かめ終わり、SOAP の欄の区別、確定日時
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(s.Tenant);

        Assert.All(RowsOf(folder, "patients/patient.ndjson"), r => Assert.NotNull(r["registrationRequestId"]));
        Assert.Contains(RowsOf(folder, "patients/patient.ndjson"), r => r["duplicateCheck"] is not null);
        Assert.NotEmpty(RowsOf(folder, "patients/registration_dismissed_candidate.ndjson"));
        Assert.NotEmpty(RowsOf(folder, "patients/correction_review_acknowledgement.ndjson"));
        var versions = RowsOf(folder, "records/record_version.ndjson");
        Assert.NotEmpty(versions);
        Assert.All(versions, v =>
        {
            Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{6}Z$", (string)v["finalizedAt"]!);
            Assert.False(string.IsNullOrEmpty((string?)v["subjective"]) && string.IsNullOrEmpty((string?)v["plan"]) && string.IsNullOrEmpty((string?)v["assessment"]) && string.IsNullOrEmpty((string?)v["objective"]));
        });
        // 欄ごとに別の項目として入っている（欄の取り違えがない：subjective に書いた文が objective に出ない）
        Assert.Contains(versions, v => ((string)v["subjective"]!).Contains("夜に悪化", StringComparison.Ordinal) && !((string)v["objective"]!).Contains("夜に悪化", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "#274-3.2")]
    public async Task Export_WritesJapaneseAsIsInUtf8WithoutBomAndLfLinesWithRfc3339Microseconds()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(s.Tenant);

        foreach (var path in ExpectedKeys.Keys.Append("manifest.json"))
        {
            var bytes = File.ReadAllBytes(Path.Combine(folder, path));
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, $"{path} に BOM がある");
            Assert.DoesNotContain((byte)'\r', bytes);
            var text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
            Assert.DoesNotContain("\\u", text, StringComparison.Ordinal); // 日本語を \uXXXX に書き換えない
            if (text.Length > 0 && path != "manifest.json") Assert.EndsWith("\n", text, StringComparison.Ordinal);
        }

        var raw = RawOf(folder);
        Assert.Contains("架空　太郎", raw, StringComparison.Ordinal); // 全角空白のまま（形をそろえない）
        Assert.Contains("1000001", raw, StringComparison.Ordinal); // 7桁の郵便番号のまま
        foreach (Match m in Regex.Matches(raw, @"""(?:registeredAt|recordedAt|acceptedAt|changedAt|finalizedAt|lastDraftedAt|clinicalAt)"":""([^""]+)"""))
        {
            Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{6}Z$", m.Groups[1].Value);
        }
    }

    [Fact]
    [Trait("Req", "#274-5.3")]
    public async Task Export_OrdersRowsByTheDocumentedKeys()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(s.Tenant);

        AssertSorted(RowsOf(folder, "patients/patient.ndjson"), "id");
        AssertSorted(RowsOf(folder, "patients/demographics_version.ndjson"), "patientId", "version");
        AssertSorted(RowsOf(folder, "reception/encounter_status_change.ndjson"), "encounterId", "sequence");
        AssertSorted(RowsOf(folder, "records/record_version.ndjson"), "recordId", "versionNumber");
        AssertSorted(RowsOf(folder, "records/clinical_record.ndjson"), "id");
        AssertSorted(RowsOf(folder, "audit/audit_entry.ndjson"), "chainKind", "chainSeq");
    }

    private static void AssertSorted(List<JsonObject> rows, params string[] keys)
    {
        string Key(JsonObject r) => string.Join("|", keys.Select(k => r[k] is JsonValue v && v.TryGetValue<long>(out var n) ? n.ToString("D12", System.Globalization.CultureInfo.InvariantCulture) : (string?)r[k]));
        var actual = rows.Select(Key).ToList();
        Assert.Equal(actual.Order(StringComparer.Ordinal), actual);
    }

    // ---- 7.1 (2) 目録の網羅 ----

    [Fact]
    [Trait("Req", "#274-7.1-2")]
    public async Task ExportCatalog_AssignsEveryColumnOfEveryTableInTheV1Scope()
    {
        // 表に列が足されたのに書き出しに入れ忘れたことを見つける。DB のカタログの全部の列が、「書き出す」「書き出さない列」「tenant_id」のどれかに割り当てられている
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(s.Tenant);

        foreach (var (table, _, file, notExported) in InScope)
        {
            var parts = table.Split('.');
            var columns = await TextsAsync(Root.Database, "SELECT column_name FROM information_schema.columns WHERE table_schema = @s AND table_name = @n", ("s", parts[0]), ("n", parts[1]));
            var exported = file.Length == 0
                ? []
                : RowsOf(folder, file).FirstOrDefault()?.Select(p => Snake(p.Key)).ToList() ?? [];
            if (file.Length == 0) continue; // 作り直す表（encounter_state・patient_day）は、7.1節の (1) で元の値と比べる
            var unassigned = columns.Where(c => c != "tenant_id" && !notExported.Contains(c) && !exported.Contains(c)).ToList();
            Assert.True(unassigned.Count == 0, $"{table} の列 {string.Join(",", unassigned)} が書き出しにも「書き出さない列」にも割り当てられていない");
            Assert.True(!exported.Contains("tenant_id"), $"{table} の各行に医療機関ID（tenantId）が書かれている（目録に1つだけ書く。2.2節）");
        }
    }

    private static string Snake(string camel) => Regex.Replace(camel, "([A-Z])", m => "_" + m.Value.ToLowerInvariant());

    // ---- 8.1・8.2 書き出しに他の医療機関が混ざらない・参照が閉じている ----

    [Fact]
    [Trait("Req", "#274-8.1")]
    public async Task Export_ContainsNoRowOfOtherTenant()
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var b = await SeedScenarioAsync("kakuu-02", "架空第二クリニック", MarkerB, 20);

        var folder = await ExportOkAsync(a.Tenant);

        await AssertNoRowOfAsync(folder, b.Tenant);
    }

    private async Task AssertNoRowOfAsync(string folder, TestTenant other)
    {
        var raw = RawOf(folder);
        Assert.DoesNotContain(other.Id.ToString(), raw, StringComparison.Ordinal);
        Assert.DoesNotContain(MarkerB, raw, StringComparison.Ordinal);
        Assert.DoesNotContain(MarkerC, raw, StringComparison.Ordinal);
        var ids = new List<string>();
        var serialChecked = 0;
        foreach (var (table, _, file, _) in InScope.Where(t => t.Table is not "patients.patient_number_counter"))
        {
            var key = table is "records.record_draft" or "records.record_voiding" or "records.record_draft_discard" ? "record_id" : table is "patients.identity_link_removal" ? "link_id" : table is "patients.registration_dismissed_candidate" ? "patient_id"
                : table is "orders.prescription_line" or "orders.prescription_line_timing_dose" or "orders.disease_content_modifier" ? "content_id" : table is "orders.prescription_draft" or "orders.prescription_cancellation" ? "prescription_id" : table is "orders.disease_cancellation" ? "disease_id" : table is "records.record_template_item" or "records.record_template_choice" ? "template_id" : table is "access.staff_change_decision" ? "change_request_id" : "id"; // 処方・病名・ひな形の id の列のない表（#447・#554・#540・#470・#547）
            if (table is "reception.encounter_state" or "reception.patient_day" or "reception.appointment_state") continue;
            var otherKeys = await TextsAsync(Root.Database, $"SELECT {key}::text FROM {table} WHERE tenant_id = @t", ("t", other.Id));
            var (uuids, serials) = (otherKeys.Where(k => Guid.TryParse(k, out _)).ToList(), otherKeys.Where(k => !Guid.TryParse(k, out _)).ToList());
            ids.AddRange(uuids);

            // DB 全体の連番の番号（access.staff_role_change.id など。取り込み先では振り直すが、書き出しには元の番号が出る。設計メモ 3.1節）は、"3" のような短い数字なので、
            // 生のバイト列での部分一致では、他の値に含まれるだけで落ちる。その表のファイルの、番号の欄の値として比べる
            if (serials.Count > 0)
            {
                var field = Camel(key);
                var exportedKeys = RowsOf(folder, file).Select(r => r[field]?.ToString()).ToHashSet();
                foreach (var serial in serials)
                    Assert.True(!exportedKeys.Contains(serial), $"{file} に他の医療機関の行（{field}）がある");
                serialChecked += serials.Count;
            }
        }

        Assert.True(serialChecked > 0, "他の医療機関の連番の行（職種の変更の履歴）がなく、番号の比べ方を確かめられていない");

        ids.AddRange(await TextsAsync(Root.Database, "SELECT entry_id::text FROM audit.audit_entry WHERE tenant_id = @t", ("t", other.Id)));
        Assert.NotEmpty(ids);
        foreach (var id in ids.Distinct()) Assert.DoesNotContain(id, raw, StringComparison.Ordinal);
    }

    private static string Camel(string snake) => Regex.Replace(snake, "_([a-z])", m => m.Groups[1].Value.ToUpperInvariant());

    [Fact]
    [Trait("Req", "#274-8.2")]
    public async Task Export_ReferencesAreClosedWithinTheExport()
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);

        Assert.Contains(RowsOf(folder, "reception/encounter_status_change.ndjson"), r => (string?)r["cause"] == "billing_submitted"); // 下の sourceId の確かめが空振りしない
        AssertReferencesClosed(folder);
    }

    internal static void AssertReferencesClosed(string folder)
    {
        HashSet<string> Ids(string file, string field = "id") => [.. RowsOf(folder, file).Select(r => (string)r[field]!)];
        var patients = Ids("patients/patient.ndjson");
        var staff = Ids("access/staff.ndjson");
        var users = Ids("access/user.ndjson");
        var encounters = Ids("reception/encounter.ndjson");
        var departments = Ids("reception/department.ndjson");
        var records = Ids("records/clinical_record.ndjson");
        var versions = Ids("records/record_version.ndjson");
        var links = Ids("patients/identity_link.ndjson");
        var demographics = RowsOf(folder, "patients/demographics_version.ndjson").Select(r => $"{(string)r["patientId"]!}/{(long)r["version"]!}").ToHashSet();

        void Check(string file, string field, HashSet<string> target, Func<JsonObject, bool>? when = null)
        {
            foreach (var row in RowsOf(folder, file))
            {
                if (when is not null && !when(row)) continue;
                if (row[field] is null) continue;
                Assert.True(target.Contains((string)row[field]!), $"{file} の {field} が、書き出しの中の行を指していない");
            }
        }

        Check("access/staff.ndjson", "userId", users);
        Check("access/staff.ndjson", "registeredBy", users);
        Check("access/staff_role_change.ndjson", "staffId", staff);
        Check("access/staff_role_change.ndjson", "changedBy", users);
        Check("access/staff_role_change.ndjson", "approvedBy", users);
        Check("access/staff_change_request.ndjson", "staffId", staff);
        Check("access/staff_change_request.ndjson", "requestedBy", users);
        Check("access/staff_change_decision.ndjson", "requestedBy", users);
        Check("access/staff_change_decision.ndjson", "decidedBy", users);
        Check("access/user_usage_change.ndjson", "userId", users);
        Check("access/user_usage_change.ndjson", "changedBy", users);
        Check("patients/patient.ndjson", "registeredBy", staff);
        Check("patients/demographics_version.ndjson", "patientId", patients);
        Check("patients/demographics_version.ndjson", "recordedBy", staff);
        Check("patients/registration_dismissed_candidate.ndjson", "patientId", patients);
        Check("patients/registration_dismissed_candidate.ndjson", "candidatePatientId", patients);
        Check("patients/correction_review_acknowledgement.ndjson", "patientId", patients);
        Check("patients/correction_review_acknowledgement.ndjson", "acknowledgedBy", staff);
        Check("patients/identity_link.ndjson", "patientLow", patients);
        Check("patients/identity_link.ndjson", "patientHigh", patients);
        Check("patients/identity_link.ndjson", "createdBy", staff);
        Check("patients/identity_link_removal.ndjson", "linkId", links);
        Check("patients/identity_link_removal.ndjson", "removedBy", staff);
        var backgroundEntries = Ids("patients/background_entry.ndjson"); // 患者の背景（#609）
        Check("patients/background_entry.ndjson", "patientId", patients);
        Check("patients/background_entry.ndjson", "createdBy", staff);
        foreach (var file in new[]
                 {
                     "patients/allergy_entry_version.ndjson", "patients/medical_history_entry_version.ndjson", "patients/outside_medication_entry_version.ndjson",
                     "patients/background_section_event.ndjson",
                 })
        {
            Check(file, "patientId", patients);
            Check(file, "entryId", backgroundEntries);
            Check(file, "recordedBy", staff);
        }

        Check("reception/encounter.ndjson", "patientId", patients);
        Check("reception/encounter.ndjson", "departmentId", departments);
        Check("reception/encounter.ndjson", "acceptedBy", staff);
        Check("reception/encounter.ndjson", "attendingPhysician", staff);
        Check("reception/encounter_status_change.ndjson", "encounterId", encounters);
        Check("reception/encounter_status_change.ndjson", "changedBy", staff);
        Check("records/clinical_record.ndjson", "encounterId", encounters);
        Check("records/clinical_record.ndjson", "patientId", patients);
        Check("records/clinical_record.ndjson", "author", staff);
        Check("records/record_draft.ndjson", "recordId", records);
        Check("records/record_draft.ndjson", "patientId", patients);
        Check("records/record_draft.ndjson", "author", staff);
        Check("records/record_draft.ndjson", "finalizedVersionId", versions);
        Check("records/record_version.ndjson", "recordId", records);
        Check("records/record_version.ndjson", "patientId", patients);
        Check("records/record_version.ndjson", "supersedesVersionId", versions);
        Check("records/record_version.ndjson", "author", staff);
        Check("records/record_version.ndjson", "finalizedBy", staff);
        foreach (var v in RowsOf(folder, "records/record_version.ndjson"))
        {
            Assert.Contains($"{(string)v["patientId"]!}/{(long)v["patientDemographicsVersion"]!}", demographics); // 別の患者の版でない
        }

        // 会計連携へ送った遷移の sourceId は、#433 で範囲の中の参照になった（tenant-export.md 14.6）：書き出しの中の、同じ受付の送信を指す
        var submissions = RowsOf(folder, "billing_link/submission.ndjson").ToDictionary(r => (string)r["id"]!, r => (string)r["encounterId"]!);
        // （送った受付のない書き出しもある。分離の試験の乱数の操作列など。往復の試験は、送った遷移があることを呼ぶ側で確かめる）
        var sent = RowsOf(folder, "reception/encounter_status_change.ndjson").Where(r => (string?)r["cause"] == "billing_submitted").ToList();
        foreach (var row in sent)
        {
            Assert.True(submissions.TryGetValue((string)row["sourceId"]!, out var encounter) && encounter == (string)row["encounterId"]!, "billing_submitted の sourceId が、書き出しの中の同じ受付の送信を指していない");
        }

        // 遷移の sourceId はもう挙げない。処方の版は #447 で、病名の版は #554 で範囲の中の参照になった（取り込みで確かめる。
        // tenant-export.md 15.5・16.5 の (C)、15.6・16.6）ので、挙げない。ほかに範囲の外の参照はないので空の配列
        var manifest = ManifestOf(folder);
        var external = manifest["externalReferences"]!.AsArray();
        Assert.DoesNotContain(external, r => (string?)r!["itemType"] == "reception.encounter_status_change");
        Assert.DoesNotContain(external, r => (string?)r!["itemType"] == "billing_link.submission_drug_item" && (string?)r["field"] is "prescriptionVersionId" or "prescriptionId");
        Assert.DoesNotContain(external, r => (string?)r!["itemType"] == "billing_link.manual_resolution" && (string?)r["field"] == "prescriptionVersions");
        Assert.DoesNotContain(external, r => (string?)r!["itemType"] == "billing_link.submission_disease_item" && (string?)r["field"] is "diseaseVersionId" or "diseaseId");
        Assert.DoesNotContain(external, r => (string?)r!["itemType"] == "billing_link.manual_resolution" && (string?)r["field"] == "diseaseVersions");
        Assert.Empty(external);
    }

    // ---- 書き出さないもの（4節。13.1節） ----

    [Fact]
    [Trait("Req", "#274-4.1")]
    public async Task Export_DoesNotContainCredentialsSecondFactorSecretsOrSessions()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(s.Tenant);
        var raw = RawOf(folder);

        // パスワードのハッシュ値（元の DB の値そのもの）
        var hashes = await TextsAsync(Root.Database, "SELECT password_hash FROM access.user_account WHERE tenant_id = @t AND password_hash IS NOT NULL", ("t", s.Tenant.Id));
        Assert.NotEmpty(hashes);
        foreach (var hash in hashes) Assert.DoesNotContain(hash, raw, StringComparison.Ordinal);
        Assert.DoesNotContain("$argon2", raw, StringComparison.Ordinal);

        // 二要素認証の秘密（Base32 と16進）
        foreach (var userId in new[] { "test-user-01", "test-user-11", "test-admin-01", "test-admin-02" })
        {
            var secret = SecretFor(userId);
            Assert.DoesNotContain(Base32Encode(secret), raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Convert.ToHexStringLower(secret), raw, StringComparison.OrdinalIgnoreCase);
        }

        // セッションID（ログインしている職員の Cookie の値）、パスワード、仮のパスワード
        foreach (var browser in new[] { s.Setup.Clerk, s.Setup.Physician, s.Admin1, s.Admin2 })
        {
            Assert.DoesNotContain(browser.Cookies[AuthApi.SessionCookie], raw, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(Password, raw, StringComparison.Ordinal);
        foreach (var column in new[] { "passwordHash", "secondFactor", "second_factor", "temporaryUntil", "mustChangePassword", "credentialStatus", "unfamiliar" })
        {
            Assert.DoesNotContain(column, raw, StringComparison.OrdinalIgnoreCase);
        }

        // 一時的な状態の表の中身も出ない（セッション・同じ患者・同じ日のロックは書き出さない。ロックは作り直す）
        Assert.DoesNotContain("encounterCount", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("lastSequence", raw, StringComparison.Ordinal);
    }

    // ---- 書き出し（6.1節・3.1節・10節） ----

    [Fact]
    [Trait("Req", "#274-3.2")]
    public async Task Export_SameDataGivesTheSameBytesExceptTheExportIdentityAndTheAuditArchive()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var first = await ExportOkAsync(s.Tenant);
        var second = await ExportOkAsync(s.Tenant);

        foreach (var path in ExpectedKeys.Keys.Where(p => !p.StartsWith("audit/", StringComparison.Ordinal)))
        {
            Assert.True(File.ReadAllBytes(Path.Combine(first, path)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(second, path))), $"{path} が書き出し直しで変わった");
        }

        Assert.NotEqual((string?)ManifestOf(first)["exportId"], (string?)ManifestOf(second)["exportId"]);
    }

    [Fact]
    [Trait("Req", "#274-6.1")]
    public async Task Export_RecordsTheExportInTheAuditChainWithAnActorKindOfSystemButNotInsideTheArchive()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var before = await CountAsync(Root.Database, "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t", ("t", s.Tenant.Id));
        var folder = await ExportOkAsync(s.Tenant);

        var exportId = (string)ManifestOf(folder)["exportId"]!;
        var rows = await TextsAsync(Root.Database, "SELECT actor_kind || '|' || outcome || '|' || chain_kind FROM audit.audit_entry WHERE tenant_id = @t AND action = 'tenant_export' AND target_id = @x",
            ("t", s.Tenant.Id), ("x", Guid.Parse(exportId)));
        Assert.Equal(["system|succeeded|audit"], rows);
        Assert.Equal(before + 1, await CountAsync(Root.Database, "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t", ("t", s.Tenant.Id)));
        Assert.DoesNotContain("tenant_export", File.ReadAllText(Path.Combine(folder, "audit/audit_entry.ndjson")), StringComparison.Ordinal); // 書き出しの時点より後なので入らない
    }

    [Fact]
    [Trait("Req", "#274-3.1")]
    public async Task Export_PrintsOnlyCountsAndIdentifiersAndNoPatientInformation()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var destination = Path.Combine(NewTemporaryParent().FullName, "out");

        var (exit, output) = await RunAsync(Root.Database, "", "--export-tenant", s.Tenant.Code, destination);

        Assert.Equal(0, exit);
        foreach (var fragment in new[] { "太郎", "太朗", "カクウ", "架空県", "000-0000-", "咳が続く", "夜に悪化", "血糖の相談" })
            Assert.DoesNotContain(fragment, output, StringComparison.Ordinal);
        Assert.Contains("patients.patient", output, StringComparison.Ordinal); // 項目の種類ごとの件数
    }

    [Fact]
    [Trait("Req", "#274-10")]
    public async Task Export_RefusesANonEmptyDestinationAndLeavesItUntouched()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var destination = Path.Combine(NewTemporaryParent().FullName, "out");
        Directory.CreateDirectory(destination);
        await File.WriteAllTextAsync(Path.Combine(destination, "memo.txt"), "既にあるファイル", Ct);

        var (exit, _) = await RunAsync(Root.Database, "", "--export-tenant", s.Tenant.Code, destination);

        Assert.NotEqual(0, exit);
        Assert.Equal(["memo.txt"], FilesOf(destination));
        Assert.Equal("既にあるファイル", await File.ReadAllTextAsync(Path.Combine(destination, "memo.txt"), Ct));
        Assert.Equal(0, await CountAsync(Root.Database, "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'tenant_export'", ("t", s.Tenant.Id))); // 書き出していないので監査にも残らない
    }

    [Fact]
    [Trait("Req", "#274-10")]
    public async Task Export_RefusesAnUnknownOrDeactivatedTenantCodeAndWritesNothing()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var unknown = Path.Combine(NewTemporaryParent().FullName, "out");
        var (exitUnknown, _) = await RunAsync(Root.Database, "", "--export-tenant", "kakuu-99", unknown);
        Assert.NotEqual(0, exitUnknown);
        Assert.False(Directory.Exists(unknown));

        Assert.True(await TenancyModule.DeactivateTenantAsync(Root.Database.OwnerConnectionString, TenantCode.Parse(s.Tenant.Code), Ct));
        var inactive = Path.Combine(NewTemporaryParent().FullName, "out");
        var (exitInactive, _) = await RunAsync(Root.Database, "", "--export-tenant", s.Tenant.Code, inactive);
        Assert.NotEqual(0, exitInactive);
        Assert.False(Directory.Exists(inactive));
    }

    [Fact]
    [Trait("Req", "#274-3.1")]
    public async Task Export_CreatesTheFolderReadableOnlyByTheOwner()
    {
        if (OperatingSystem.IsWindows()) return;
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(s.Tenant);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
    }

    [Fact]
    [Trait("Req", "#274-6.1")]
    public async Task Export_DoesNotChangeAnyRowOfTheSource()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var before = await SnapshotAsync(Root.Database, s.Tenant.Id);

        await ExportOkAsync(s.Tenant);

        AssertSnapshotsEqual(before, await SnapshotAsync(Root.Database, s.Tenant.Id), "書き出しの後");
    }

    // ---- 取り込み（7.1節の (1)、7.2節の項目） ----

    [Fact]
    [Trait("Req", "#274-7.1-1")]
    public async Task Import_RestoresEveryRowOfEveryTableOfTheV1ScopeColumnForColumn()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var original = await SnapshotAsync(Root.Database, s.Tenant.Id);

        var (target, _) = await RoundTripAsync(s.Tenant);

        AssertSnapshotsEqual(original, await SnapshotAsync(target.Database, s.Tenant.Id));
        Assert.Equal([s.Tenant.Id.ToString()], await TenantsOfAsync(target.Database)); // 医療機関IDも元のまま
    }

    [Fact]
    [Trait("Req", "#274-7.2-値")]
    public async Task Import_PreservesTheValuesOfPatientsEncountersAndRecordsIncludingFullWidthSpacesNewlinesAndLongFields()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var (target, _) = await RoundTripAsync(s.Tenant);

        foreach (var sql in new[]
        {
            "SELECT name || '|' || name_kana || '|' || birth_date || '|' || sex || '|' || coalesce(postal_code,'-') || '|' || coalesce(address,'-') || '|' || coalesce(phone,'-') || '|' || coalesce(reason,'-') FROM patients.demographics_version WHERE tenant_id = @t ORDER BY patient_id, version",
            "SELECT subjective || '|' || objective || '|' || assessment || '|' || plan FROM records.record_version WHERE tenant_id = @t ORDER BY record_id, version_number",
            "SELECT subjective || '|' || objective || '|' || assessment || '|' || plan FROM records.record_draft WHERE tenant_id = @t ORDER BY record_id, version_number",
            "SELECT visit_kind || '|' || coalesce(same_day_reason,'-') || '|' || identity_link_acknowledged FROM reception.encounter WHERE tenant_id = @t ORDER BY id",
            "SELECT coalesce(reason,'-') FROM reception.encounter_status_change WHERE tenant_id = @t ORDER BY encounter_id, sequence",
            "SELECT reason FROM patients.identity_link WHERE tenant_id = @t ORDER BY id",
        })
        {
            Assert.Equal(await TextsAsync(Root.Database, sql, ("t", s.Tenant.Id)), await TextsAsync(target.Database, sql, ("t", s.Tenant.Id)));
        }
    }

    [Fact]
    [Trait("Req", "#274-7.2-版")]
    public async Task Import_PreservesTheVersionHistoryOfPatientsRecordsEncountersRolesAndIdentityLinks()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var (target, _) = await RoundTripAsync(s.Tenant);

        foreach (var sql in new[]
        {
            "SELECT patient_id || '|' || version || '|' || change_kind || '|' || id FROM patients.demographics_version WHERE tenant_id = @t ORDER BY patient_id, version",
            "SELECT record_id || '|' || version_number || '|' || id || '|' || coalesce(supersedes_version_id::text,'-') || '|' || coalesce(correction_reason,'-') || '|' || finalized_from_revision || '|' || patient_demographics_version FROM records.record_version WHERE tenant_id = @t ORDER BY record_id, version_number",
            "SELECT record_id || '|' || version_number || '|' || revision || '|' || coalesce(finalized_version_id::text,'-') FROM records.record_draft WHERE tenant_id = @t ORDER BY record_id, version_number",
            "SELECT encounter_id || '|' || sequence || '|' || coalesce(from_status,'-') || '|' || to_status || '|' || cause FROM reception.encounter_status_change WHERE tenant_id = @t ORDER BY encounter_id, sequence",
            "SELECT staff_id || '|' || array_to_string(roles_before, ',') || '|' || array_to_string(roles_after, ',') || '|' || reason FROM access.staff_role_change WHERE tenant_id = @t ORDER BY id",
            "SELECT id || '|' || generation FROM patients.identity_link WHERE tenant_id = @t ORDER BY id",
            "SELECT link_id || '|' || reason FROM patients.identity_link_removal WHERE tenant_id = @t ORDER BY link_id",
            "SELECT patient_id || '|' || version FROM patients.correction_review_acknowledgement WHERE tenant_id = @t ORDER BY patient_id, version",
        })
        {
            var expected = await TextsAsync(Root.Database, sql, ("t", s.Tenant.Id));
            Assert.NotEmpty(expected);
            Assert.Equal(expected, await TextsAsync(target.Database, sql, ("t", s.Tenant.Id)));
        }
    }

    [Fact]
    [Trait("Req", "#274-7.2-作成者・確定者")]
    public async Task Import_PreservesCreatorsAndFinalizersAndTheirStaffExistInTheTarget()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var (target, _) = await RoundTripAsync(s.Tenant);

        string[] sqls =
        [
            "SELECT registered_by::text FROM patients.patient WHERE tenant_id = @t ORDER BY id",
            "SELECT recorded_by::text FROM patients.demographics_version WHERE tenant_id = @t ORDER BY patient_id, version",
            "SELECT accepted_by || '|' || attending_physician FROM reception.encounter WHERE tenant_id = @t ORDER BY id",
            "SELECT changed_by::text FROM reception.encounter_status_change WHERE tenant_id = @t ORDER BY encounter_id, sequence",
            "SELECT author::text FROM records.clinical_record WHERE tenant_id = @t ORDER BY id",
            "SELECT author || '|' || finalized_by FROM records.record_version WHERE tenant_id = @t ORDER BY record_id, version_number",
            "SELECT created_by::text FROM patients.identity_link WHERE tenant_id = @t ORDER BY id",
            "SELECT removed_by::text FROM patients.identity_link_removal WHERE tenant_id = @t ORDER BY link_id",
            "SELECT acknowledged_by::text FROM patients.correction_review_acknowledgement WHERE tenant_id = @t ORDER BY patient_id, version",
        ];
        foreach (var sql in sqls)
        {
            var expected = await TextsAsync(Root.Database, sql, ("t", s.Tenant.Id));
            Assert.NotEmpty(expected);
            Assert.Equal(expected, await TextsAsync(target.Database, sql, ("t", s.Tenant.Id)));
        }

        Assert.Equal(0, await CountAsync(target.Database,
            "SELECT count(*) FROM records.record_version v WHERE v.tenant_id = @t AND (NOT EXISTS (SELECT 1 FROM access.staff s WHERE s.tenant_id = v.tenant_id AND s.id = v.finalized_by) OR NOT EXISTS (SELECT 1 FROM access.staff s WHERE s.tenant_id = v.tenant_id AND s.id = v.author))",
            ("t", s.Tenant.Id)));
        Assert.Equal(0, await CountAsync(target.Database,
            "SELECT count(*) FROM reception.encounter e WHERE e.tenant_id = @t AND NOT EXISTS (SELECT 1 FROM access.staff s WHERE s.tenant_id = e.tenant_id AND s.id = e.attending_physician)", ("t", s.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "#274-7.2-日時")]
    public async Task Import_PreservesEveryTimestampToTheMicrosecondInsteadOfUsingTheImportTime()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var original = await SnapshotAsync(Root.Database, s.Tenant.Id);
        var (target, _) = await RoundTripAsync(s.Tenant);
        var restored = await SnapshotAsync(target.Database, s.Tenant.Id);

        var timestamp = TimestampRegex();
        foreach (var (table, rows) in original)
        {
            if (table is "reception.encounter_state" or "reception.appointment_state") continue; // 作り直す（最後の遷移・出来事の日時）。(1) と 7.2 の作り直しの試験で比べる
            var expected = rows.SelectMany(r => timestamp.Matches(r).Select(m => m.Value)).ToList();
            var actual = restored[table].SelectMany(r => timestamp.Matches(r).Select(m => m.Value)).ToList();
            Assert.Equal(expected, actual);
        }

        Assert.Contains(original.SelectMany(t => t.Value), r => timestamp.IsMatch(r));
    }

    [GeneratedRegex(@"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?(\+00:00|Z)?")]
    private static partial Regex TimestampRegex();

    [Fact]
    [Trait("Req", "#274-7.2-参照")]
    public async Task Import_PreservesReferencesBetweenDataWithoutRenumberingAnyId()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var (target, _) = await RoundTripAsync(s.Tenant);
        var db = target.Database;

        Assert.Equal(s.PatientIds.Order(), (await TextsAsync(db, "SELECT id::text FROM patients.patient WHERE tenant_id = @t", ("t", s.Tenant.Id))).Order()); // 内部のIDが同じ（2.2節）
        Assert.Equal(s.EncounterIds.Order(), (await TextsAsync(db, "SELECT id::text FROM reception.encounter WHERE tenant_id = @t", ("t", s.Tenant.Id))).Order());
        Assert.Equal(s.RecordIds.Order(), (await TextsAsync(db, "SELECT id::text FROM records.clinical_record WHERE tenant_id = @t", ("t", s.Tenant.Id))).Order());

        Assert.Equal(0, await CountAsync(db, "SELECT count(*) FROM reception.encounter e WHERE e.tenant_id = @t AND NOT EXISTS (SELECT 1 FROM patients.patient p WHERE p.tenant_id = e.tenant_id AND p.id = e.patient_id)", ("t", s.Tenant.Id)));
        Assert.Equal(0, await CountAsync(db, "SELECT count(*) FROM reception.encounter e WHERE e.tenant_id = @t AND NOT EXISTS (SELECT 1 FROM reception.department d WHERE d.tenant_id = e.tenant_id AND d.id = e.department_id)", ("t", s.Tenant.Id)));
        // 記録→受付・患者：記録の患者は、受付の患者と同じ
        Assert.Equal(0, await CountAsync(db, "SELECT count(*) FROM records.clinical_record r JOIN reception.encounter e ON e.tenant_id = r.tenant_id AND e.id = r.encounter_id WHERE r.tenant_id = @t AND e.patient_id <> r.patient_id", ("t", s.Tenant.Id)));
        // 記録の版→確定した時点の患者の基本情報の版（別の患者の版でなく、確定の時点以前に記録された版）
        Assert.Equal(0, await CountAsync(db,
            "SELECT count(*) FROM records.record_version v WHERE v.tenant_id = @t AND NOT EXISTS (SELECT 1 FROM patients.demographics_version d WHERE d.tenant_id = v.tenant_id AND d.patient_id = v.patient_id AND d.version = v.patient_demographics_version AND d.recorded_at <= v.finalized_at)", ("t", s.Tenant.Id)));
        Assert.Equal(await CountAsync(Root.Database, "SELECT count(*) FROM records.record_draft WHERE tenant_id = @t AND finalized_version_id IS NOT NULL", ("t", s.Tenant.Id)),
            await CountAsync(db, "SELECT count(*) FROM records.record_draft d JOIN records.record_version v ON v.tenant_id = d.tenant_id AND v.id = d.finalized_version_id WHERE d.tenant_id = @t", ("t", s.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "#274-7.2-確定した状態")]
    public async Task Import_PreservesTheFinalizedStateAndTheAppCannotUpdateOrDeleteFinalizedVersionsInTheTarget()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var original = await SnapshotAsync(Root.Database, s.Tenant.Id);
        var (target, _) = await RoundTripAsync(s.Tenant);
        var restored = await SnapshotAsync(target.Database, s.Tenant.Id);

        Assert.Equal(original["records.record_version"], restored["records.record_version"]);
        Assert.Equal(original["reception.encounter_state"], restored["reception.encounter_state"]);
        Assert.Equal(EveryStatus.Order(), (await TextsAsync(target.Database, "SELECT DISTINCT status FROM reception.encounter_state WHERE tenant_id = @t", ("t", s.Tenant.Id))).Order());

        // 実行用の利用者（アプリ）は、確定した版を書き換えも消しもできない（ADR-0024）
        foreach (var sql in new[]
        {
            "UPDATE records.record_version SET plan = '書き換え'",
            "DELETE FROM records.record_version",
            "UPDATE reception.encounter_status_change SET reason = '書き換え'",
            "DELETE FROM reception.encounter_status_change",
        })
        {
            await using var connection = new NpgsqlConnection(target.Database.ConnectionString);
            await connection.OpenAsync(Ct);
            await using var tx = await TenantIsolation.IsolationDb.BeginForAsync(connection, s.Tenant.Id.ToString());
            await using var command = new NpgsqlCommand(sql, connection, tx);
            var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
            Assert.Equal("42501", error.SqlState);
        }
    }

    [Fact]
    [Trait("Req", "#274-4.2-作り直す")]
    public async Task Import_RebuildsTheEncounterStateAndPatientDayRowsByTheDocumentedRules()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var original = await SnapshotAsync(Root.Database, s.Tenant.Id);
        var (target, _) = await RoundTripAsync(s.Tenant);
        var db = target.Database;
        var restored = await SnapshotAsync(db, s.Tenant.Id);

        Assert.Equal(original["reception.encounter_state"], restored["reception.encounter_state"]);
        Assert.Equal(original["reception.patient_day"], restored["reception.patient_day"]);
        // 規則：受付ごとに、遷移の番号が最大の行から。取り消した受付も同じ日の件数に数える
        Assert.Equal(0, await CountAsync(db, """
            SELECT count(*) FROM reception.encounter_state s
            JOIN LATERAL (SELECT * FROM reception.encounter_status_change c WHERE c.tenant_id = s.tenant_id AND c.encounter_id = s.encounter_id ORDER BY sequence DESC LIMIT 1) last ON true
            WHERE s.tenant_id = @t AND (s.status <> last.to_status OR s.last_sequence <> last.sequence OR s.updated_at <> last.changed_at)
            """, ("t", s.Tenant.Id)));
        Assert.Equal(0, await CountAsync(db, """
            SELECT count(*) FROM reception.patient_day d
            WHERE d.tenant_id = @t AND d.encounter_count <> (SELECT count(*) FROM reception.encounter e WHERE e.tenant_id = d.tenant_id AND e.patient_id = d.patient_id AND e.service_date = d.service_date)
            """, ("t", s.Tenant.Id)));
        Assert.Equal(2, await CountAsync(db, "SELECT max(encounter_count) FROM reception.patient_day WHERE tenant_id = @t", ("t", s.Tenant.Id))); // 取り消した受付も数える
        // 検索用の鍵（name_kana_key）も作り直して元と同じ
        Assert.Equal(await TextsAsync(Root.Database, "SELECT name_kana_key FROM patients.demographics_version WHERE tenant_id = @t ORDER BY patient_id, version", ("t", s.Tenant.Id)),
            await TextsAsync(db, "SELECT name_kana_key FROM patients.demographics_version WHERE tenant_id = @t ORDER BY patient_id, version", ("t", s.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "#274-4.2-患者番号")]
    public async Task Import_KeepsThePatientNumberCounterAtOrAboveTheLargestPatientNumber()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        // 将来の破棄の手順で患者が消えても、番号を振り直さないための値：元の値を、最大より大きくしておく
        var original = await CountAsync(Root.Database, "SELECT last_body FROM patients.patient_number_counter WHERE tenant_id = @t", ("t", s.Tenant.Id));
        Assert.True(await ExecAsync(Root.Database, "UPDATE patients.patient_number_counter SET last_body = last_body + 50 WHERE tenant_id = @t", ("t", s.Tenant.Id)) == 1);

        var (target, _) = await RoundTripAsync(s.Tenant);

        Assert.Equal(original + 50, await CountAsync(target.Database, "SELECT last_body FROM patients.patient_number_counter WHERE tenant_id = @t", ("t", s.Tenant.Id)));
    }

    // ---- 7.1 (3) 書き出し直し ----

    [Fact]
    [Trait("Req", "#274-7.1-3")]
    public async Task Import_ThenExportAgainGivesTheSameBytesExceptTheExportIdentityAndTheAuditArchive()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var (target, original) = await RoundTripAsync(s.Tenant);

        var again = await ExportOkAsync(s.Tenant, target.Database); // 取り込みが終わったら有効になっているので、書き出せる

        foreach (var path in ExpectedKeys.Keys.Where(p => !p.StartsWith("audit/", StringComparison.Ordinal)))
        {
            Assert.True(ExpectedAfterImport(original, path).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(again, path))), $"往復で {path} が変わった");
        }

        var a = ManifestOf(original);
        var b = ManifestOf(again);
        Assert.Equal(a["tenant"]!.ToJsonString(), b["tenant"]!.ToJsonString());
        Assert.Equal(a["scope"]!.ToJsonString(), b["scope"]!.ToJsonString());
    }

    // ---- 7.1 (4) 使う形での確かめ ----

    [Fact]
    [Trait("Req", "#274-7.1-4")]
    public async Task ImportedTenant_GivesTheSameApiResponsesAsTheOriginalAfterTheAdminsRestoreAPhysician()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var (target, _) = await RoundTripAsync(s.Tenant);

        // 6.3節の手順：運用者が管理者を全員戻し、管理者が医師を再設定と登録（別々の管理者）で再発行し、医師が仮のパスワードから新しいパスワードを決める
        var (admin1, _) = await ReissueAndLoginAsync(target, s.Tenant, s.AdminStaff1.User.UserId, s.AdminStaff1.User.DisplayName);
        var (admin2, _) = await ReissueAndLoginAsync(target, s.Tenant, s.AdminStaff2.User.UserId, s.AdminStaff2.User.DisplayName);
        var physicianId = s.Setup.PhysicianStaff.User.UserId;
        using var reset = await admin1.PostAsync(AuthApi.AdminResetPassword(physicianId), new { identityVerificationMethod = "窓口で確認（試験）" });
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        var resetCode = (await JsonOf(reset))!["resetCode"]!.GetValue<string>();
        using var enrol = await admin2.SendAsync(HttpMethod.Put, AuthApi.EnrollSecondFactor + "/" + physicianId, AuthApi.EnrollSecondFactorBody);
        Assert.Equal(HttpStatusCode.OK, enrol.StatusCode);
        var secret = Base32Decode((string)(await JsonOf(enrol))!["secret"]!);
        var physician = target.NewBrowser();
        var user = s.Setup.PhysicianStaff.User with { SecondFactorSecret = secret };
        using (var first = await physician.LoginAsync(user, Clock.GetUtcNow(), password: resetCode))
        {
            Assert.Equal(HttpStatusCode.Forbidden, first.StatusCode);
            Assert.Equal(true, (await JsonOf(first))?["passwordChangeRequired"]?.GetValue<bool>());
        }

        using (var choose = await physician.PostAsync(AuthApi.ChangePassword, new { currentPassword = resetCode, newPassword = NewOne }))
            Assert.Equal(HttpStatusCode.NoContent, choose.StatusCode);

        // 同じ API の本文が、元の DB と取り込み先で（トレースIDを除いて）一致する
        foreach (var patientId in s.PatientIds)
        {
            Assert.Equal(await BodyOkAsync(s.Setup.Physician, $"/api/patients/{patientId}"), await BodyOkAsync(physician, $"/api/patients/{patientId}"));
        }

        Assert.Equal(await BodyOkAsync(s.Setup.Physician, "/api/encounters"), await BodyOkAsync(physician, "/api/encounters"));
        foreach (var encounterId in s.EncounterIds)
        {
            Assert.Equal(await BodyOkAsync(s.Setup.Physician, $"/api/encounters/{encounterId}"), await BodyOkAsync(physician, $"/api/encounters/{encounterId}"));
            Assert.Equal(await BodyOkAsync(s.Setup.Physician, $"/api/encounters/{encounterId}/records"), await BodyOkAsync(physician, $"/api/encounters/{encounterId}/records"));
        }
    }

    // ---- 7.1 (5) 記録庫 と 6.2節の6・7 ----

    [Fact]
    [Trait("Req", "#274-7.1-5")]
    public async Task Import_KeepsTheAuditArchiveAsAVerifiableChainAndStartsANewChainWithTheImportAsEntryNumber1()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var (target, folder) = await RoundTripAsync(s.Tenant);

        // 書き出した記録庫：番号が1から連続し、各記録の前のハッシュ値が前の記録のハッシュ値で、末尾が目録と一致する（連鎖の検証の部品と同じ約束）
        var manifest = ManifestOf(folder);
        foreach (var chain in manifest["auditArchive"]!["chains"]!.AsArray())
        {
            var kind = (string)chain!["chainKind"]!;
            var entries = RowsOf(folder, "audit/audit_entry.ndjson").Where(e => (string)e["chainKind"]! == kind).ToList();
            Assert.NotEmpty(entries);
            string previous = new('0', 64);
            for (var i = 0; i < entries.Count; i++)
            {
                Assert.Equal(i + 1, (long)entries[i]["chainSeq"]!);
                Assert.Equal(previous, (string)entries[i]["prevHash"]!);
                previous = (string)entries[i]["entryHash"]!;
            }

            Assert.Equal(entries.Count, (long)chain["lastSeq"]!);
            Assert.Equal(previous, (string)chain["lastHash"]!);
        }

        // 取り込み先：稼働中の連鎖は新しく始まり、番号1が「取り込んだ」。書き出した記録庫は取り込み先の連鎖の表に入らない
        var exportId = (string)manifest["exportId"]!;
        var first = await TextsAsync(target.Database,
            "SELECT action || '|' || actor_kind || '|' || outcome || '|' || target_id FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND chain_seq = 1", ("t", s.Tenant.Id));
        Assert.Equal([$"tenant_import|system|succeeded|{exportId}"], first);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'auth'", ("t", s.Tenant.Id)));
        Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t", ("t", s.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "#274-6.2")]
    public async Task Import_ActivatesTheTenantOnlyAfterTheCommitAndPrintsCountsAndTheReissueGuidance()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(s.Tenant);
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, folder);

        Assert.Equal(0, exit);
        Assert.NotNull(await TenancyModule.FindActiveTenantAsync(target.Database.OwnerConnectionString, TenantCode.Parse(s.Tenant.Code), Ct));
        Assert.Contains("patients.patient", output, StringComparison.Ordinal);
        Assert.Contains("--reissue-imported-admin", output, StringComparison.Ordinal);
        foreach (var fragment in new[] { "太郎", "太朗", "カクウ", "架空県", "000-0000-", "咳が続く" })
            Assert.DoesNotContain(fragment, output, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "#274-10")]
    public async Task ActivateTenant_ReactivatesADeactivatedTenantAndRefusesAnUnknownCode()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var (target, _) = await RoundTripAsync(s.Tenant);
        var owner = target.Database.OwnerConnectionString;
        Assert.True(await TenancyModule.DeactivateTenantAsync(owner, TenantCode.Parse(s.Tenant.Code), Ct));
        Assert.Null(await TenancyModule.FindActiveTenantAsync(owner, TenantCode.Parse(s.Tenant.Code), Ct));

        var (exit, _) = await RunAsync(target.Database, "", "--activate-tenant", s.Tenant.Code);
        var (unknown, _) = await RunAsync(target.Database, "", "--activate-tenant", "kakuu-99");

        Assert.Equal(0, exit);
        Assert.NotNull(await TenancyModule.FindActiveTenantAsync(owner, TenantCode.Parse(s.Tenant.Code), Ct));
        Assert.NotEqual(0, unknown);
    }

    // ---- 実演の入口：HTTP の口がないこと ----

    [Theory]
    [Trait("Req", "#274-1.2")]
    [InlineData("/api/admin/export")]
    [InlineData("/api/admin/tenant-export")]
    [InlineData("/api/tenant-export")]
    [InlineData("/api/export")]
    [InlineData("/api/import")]
    [InlineData("/api/admin/tenant-import")]
    public async Task ExportAndImportHaveNoHttpEntrance(string path)
    {
        var (tenant, admin, _, physician, clerk) = await SeedLightAsync();
        var browsers = new List<Browser>();
        foreach (var staff in new[] { admin, physician, clerk })
        {
            var browser = NewBrowser();
            Assert.Equal(HttpStatusCode.OK, (await browser.LoginAsync(staff.User, Clock.GetUtcNow())).StatusCode);
            browsers.Add(browser);
        }

        foreach (var browser in browsers)
        {
            using var post = await browser.PostAsync(path, new { tenantCode = tenant.Code });
            using var get = await browser.GetAsync(path);
            Assert.True(post.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"POST {path}：{(int)post.StatusCode}");
            Assert.True(get.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"GET {path}：{(int)get.StatusCode}");
        }
    }
}
