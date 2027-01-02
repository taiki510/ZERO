using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.LabResultFiles;
using Zero.Modules.Access;
using Zero.Modules.Patients;
using Zero.Modules.Reception;

namespace Zero.Modules.Orders;

/// <summary>
/// 検査の指示・検査のセット・検査結果（tenant-export.md 20節、#733）。15の表を書き出し、検査マスタの行は書き出さずに、指示の行の版を出典と版の文字で書く（ADR-0039）。
/// 取り込みでは、20.5 の (V)(A)・時点の職種・(O)(R)(L) を 20.5 の確かめる順で確かめてから、20.2 の入れる順に入れる（DB のトリガーが元の操作の順にしか通さない）。
/// 拒む理由には、ファイル・行の番号・項目・規則の符号だけを出し、値（患者・氏名・検査の値・ファイル名・受付番号・ID）は出さない（20.8）。
/// </summary>
internal sealed partial class OrdersPortableSection
{
    private const int LabSince = OrdersPortability.LabSinceFormatVersion;

    internal static readonly PortableItemType LabSet = new("orders.lab_set", "orders/lab_set.ndjson",
        ["id", "name", "displayOrder", "active", "updatedAt", "updatedBy"], SinceFormatVersion: LabSince);

    internal static readonly PortableItemType LabSetItem = new("orders.lab_set_item", "orders/lab_set_item.ndjson",
        ["setId", "itemNo", "testCode"], SinceFormatVersion: LabSince);

    internal static readonly PortableItemType LabOrder = new("orders.lab_order", "orders/lab_order.ndjson",
        ["id", "patientId", "encounterId", "serviceDate", "author", "createdAt", "createRequestId"], SinceFormatVersion: LabSince);

    internal static readonly PortableItemType LabContent = new("orders.lab_order_content", "orders/lab_order_content.ndjson",
        ["id", "labOrderId", "patientId", "orderServiceDate", "timing", "scheduledOn", "destination", "complete", "createdAt", "createdBy"], SinceFormatVersion: LabSince);

    internal static readonly PortableItemType LabItem = new("orders.lab_order_item", "orders/lab_order_item.ndjson",
        ["contentId", "itemNo", "testMasterSource", "testMasterVersion", "testCode", "testName"], SinceFormatVersion: LabSince);

    internal static readonly PortableItemType LabDraft = new("orders.lab_order_draft", "orders/lab_order_draft.ndjson",
        ["labOrderId", "versionNumber", "patientId", "author", "contentId", "revision", "lastDraftedAt", "finalizedVersionId", "discardedAt", "discardedBy"],
        SinceFormatVersion: LabSince);

    internal static readonly PortableItemType LabVersion = new("orders.lab_order_version", "orders/lab_order_version.ndjson",
    [
        "id", "labOrderId", "patientId", "versionNumber", "supersedesVersionId", "correctionReason", "contentId", "author", "finalizedBy", "finalizedAt",
        "finalizedFromRevision", "finalizeRequestId", "patientDemographicsVersion",
    ], SinceFormatVersion: LabSince);

    internal static readonly PortableItemType LabNumber = new("orders.lab_order_number", "orders/lab_order_number.ndjson",
        ["labOrderId", "number", "issuedAt"], SinceFormatVersion: OrdersPortability.LabOrderNumberSinceFormatVersion);

    internal static readonly PortableItemType LabNumberCounter = new("orders.lab_order_number_counter", "orders/lab_order_number_counter.ndjson",
        ["lastBody"], SinceFormatVersion: OrdersPortability.LabOrderNumberSinceFormatVersion);

    internal static readonly PortableItemType LabCancellation = new("orders.lab_order_cancellation", "orders/lab_order_cancellation.ndjson",
    [
        "labOrderId", "patientId", "author", "cancelledVersionId", "cancelledVersionNumber", "cause", "reason", "cancelledBy", "cancelledAt", "cancelRequestId",
    ], SinceFormatVersion: LabSince);

    internal static readonly PortableItemType LabSource = new("orders.lab_result_source", "orders/lab_result_source.ndjson",
        ["id", "code", "name", "format", "active", "updatedAt", "updatedBy"], SinceFormatVersion: LabSince);

    internal static readonly PortableItemType LabImport = new("orders.lab_result_import", "orders/lab_result_import.ndjson",
    [
        "id", "sourceId", "fileSha256", "fileSize", "fileName", "senderBatchId", "fileCreatedAt", "resultRowCount", "reportCount", "newReportCount", "linkedCount",
        "unmatchedCount", "duplicateReportCount", "importedBy", "importedAt", "requestId", "correctedReportCount",
    ], SinceFormatVersion: LabSince, FieldsSinceFormatVersion: new Dictionary<string, int>(StringComparer.Ordinal) { ["correctedReportCount"] = LabReviewSince });

    internal static readonly PortableItemType LabReport = new("orders.lab_report", "orders/lab_report.ndjson",
    [
        "id", "sourceId", "accessionNo", "importId", "orderRefText", "patientNumberText", "subjectName", "subjectNameKana", "subjectBirthDate", "subjectSex",
        "collectedOn", "reportedOn", "contentSha256", "initialOutcome", "unmatchedReason",
    ], SinceFormatVersion: LabSince);

    internal static readonly PortableItemType LabResult = new("orders.lab_result", "orders/lab_result.ndjson",
    [
        "id", "reportId", "itemCode", "itemName", "versionNumber", "valueKind", "valueText", "unit", "referenceLow", "referenceHigh", "referenceText", "labFlag",
        "importId", "correctionId", "itemNo",
    ], SinceFormatVersion: LabSince, FieldsSinceFormatVersion: new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["correctionId"] = LabReviewSince,
        ["itemNo"] = LabReviewSince,
    });

    internal static readonly PortableItemType LabLink = new("orders.lab_result_link", "orders/lab_result_link.ndjson",
    [
        "id", "reportId", "linkNo", "patientId", "labOrderId", "reviewerStaffId", "method", "demographicsVersion", "identityDiffer", "reason", "linkedBy", "linkedAt",
        "requestId",
    ], SinceFormatVersion: LabSince);

    internal static readonly PortableItemType LabUnlink = new("orders.lab_result_unlink", "orders/lab_result_unlink.ndjson",
        ["linkId", "reportId", "patientId", "reason", "unlinkedBy", "unlinkedAt", "requestId"], SinceFormatVersion: LabSince);

    internal static readonly PortableItemType LabRejection = new("orders.lab_result_import_rejection", "orders/lab_result_import_rejection.ndjson",
        ["id", "code", "lineNo", "fieldName", "accessionNo", "fileSize", "fileSha256", "rejectedBy", "rejectedAt"], SinceFormatVersion: LabSince);

    // ---- 検査結果の訂正・医師の確認・既読・拒んだ訂正（lab-results-review.md 12節、tenant-export.md 20.12、#534。形の版18から） ----

    internal static readonly PortableItemType LabCorrection = new("orders.lab_report_correction", "orders/lab_report_correction.ndjson",
        ["id", "reportId", "revisionNo", "importId", "reportedOn", "contentSha256", "changedItemCount", "addedItemCount"], SinceFormatVersion: LabReviewSince);

    internal static readonly PortableItemType LabReview = new("orders.lab_result_review", "orders/lab_result_review.ndjson",
        ["id", "linkId", "patientId", "reportId", "reviewedBy", "reviewedAt", "itemCount", "requestId"], SinceFormatVersion: LabReviewSince);

    internal static readonly PortableItemType LabReviewItem = new("orders.lab_result_review_item", "orders/lab_result_review_item.ndjson",
        ["reviewId", "resultId", "reportId"], SinceFormatVersion: LabReviewSince);

    internal static readonly PortableItemType LabUnlinkAck = new("orders.lab_result_unlink_ack", "orders/lab_result_unlink_ack.ndjson",
        ["linkId", "staffId", "patientId", "ackedAt", "requestId"], SinceFormatVersion: LabReviewSince);

    internal static readonly PortableItemType LabRejectionReport = new("orders.lab_result_import_rejection_report", "orders/lab_result_import_rejection_report.ndjson",
        ["rejectionId", "reportId", "reason", "contentSha256"], SinceFormatVersion: LabReviewSince);

    internal static readonly PortableItemType LabBlockedAck = new("orders.lab_result_blocked_correction_ack", "orders/lab_result_blocked_correction_ack.ndjson",
        ["rejectionId", "reportId", "staffId", "linkId", "patientId", "ackedAt", "requestId"], SinceFormatVersion: LabReviewSince);

    private const int LabReviewSince = OrdersPortability.LabReviewSinceFormatVersion;

    private static readonly string[] RejectedCorrectionReasons = ["identity-changed", "item-missing", "date-regressed", "blocked-by-other"];

    /// <summary>訂正の番号が報告ごとに2から欠けずに続いていない（12節）。</summary>
    internal const string CorrectionSequenceBrokenRule = "orders.lab_report_correction_sequence_broken";

    /// <summary>訂正の件数（変わった項目・新しく現れた項目）が、その訂正を指す値の行と合わない（5.2）。</summary>
    internal const string CorrectionCountMismatchRule = "orders.lab_report_correction_count_mismatch";

    /// <summary>版2以降の値の項目の順（itemNo）が、同じ報告・同じ項目の版1と違う（5.3。訂正で項目の順を変えない）。</summary>
    internal const string ItemNoMismatchRule = "orders.lab_result_item_no_mismatch";

    /// <summary>確認・取り込めていない訂正の既読が指す結び付けが、その報告の結び付けでない（5.4・5.7）。</summary>
    internal const string ReviewLinkMismatchRule = "orders.lab_result_review_link_mismatch";

    /// <summary>確認の行の item_count が、確認の項目の行の数と違う（5.4）。</summary>
    internal const string ReviewItemCountMismatchRule = "orders.lab_result_review_item_count_mismatch";

    /// <summary>確認の項目が、確認の時刻にその項目の今の版でなかった（12節）。</summary>
    internal const string ReviewItemNotCurrentRule = "orders.lab_result_review_item_not_current";

    /// <summary>既読の職員が、その結び付けで確認した職員（取り込めていない訂正は、確認する医師も）でない（5.5・12節）。</summary>
    internal const string AckNotReviewerRule = "orders.lab_result_ack_not_reviewer";

    /// <summary>取り込み先の ZERO が読める結果のファイルの形式（DB の CHECK と同じ。20.2）。</summary>
    private const string KnownLabFormat = "zero-fictional-v1";

    private static readonly string[] LabFlags = ["", "H", "L", "HH", "LL", "A", "P"];

    private static readonly string[] UnmatchedReasons =
    [
        "no-order-ref", "order-ref-invalid", "patient-number-missing", "patient-number-invalid", "order-not-found", "patient-not-found", "patient-order-mismatch",
        "order-not-finalized", "order-cancelled", "demographics-mismatch", "collected-before-order", "previously-unlinked",
    ];

    // ---- 書き出し（20.4） ----

    private async Task ExportLabAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        await Write(writer, LabSet, """
            SELECT id, name, display_order, active, updated_at, updated_by FROM orders.lab_set WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, LabSetItem, """
            SELECT set_id, item_no, test_code FROM orders.lab_set_item WHERE tenant_id = @tenant ORDER BY set_id, item_no
            """, cancellationToken);
        await Write(writer, LabOrder, """
            SELECT id, patient_id, encounter_id, service_date, author, created_at, create_request_id FROM orders.lab_order WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        // 下書き・版から指されていない、途中の保存の中身も書き出す（20.4）。
        await Write(writer, LabContent, """
            SELECT id, lab_order_id, patient_id, order_service_date, timing, scheduled_on, destination, complete, created_at, created_by
            FROM orders.lab_order_content WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        // content_complete は中身の complete の写しなので書かない。検査の版は版の ID ではなく出典と版の文字で書く。
        await Write(writer, LabItem, """
            SELECT i.content_id, i.item_no, r.source, r.version, i.test_code, i.test_name
            FROM orders.lab_order_item i
            JOIN orders.master_release r ON r.tenant_id = i.tenant_id AND r.id = i.test_release_id
            WHERE i.tenant_id = @tenant ORDER BY i.content_id, i.item_no
            """, cancellationToken);
        await Write(writer, LabDraft, """
            SELECT lab_order_id, version_number, patient_id, author, content_id, revision, last_drafted_at, finalized_version_id, discarded_at, discarded_by
            FROM orders.lab_order_draft WHERE tenant_id = @tenant ORDER BY lab_order_id, version_number
            """, cancellationToken);
        // content_complete は CHECK で常に真なので書かない（取り込みで中身から入れる）。
        await Write(writer, LabVersion, """
            SELECT id, lab_order_id, patient_id, version_number, supersedes_version_id, correction_reason, content_id, author, finalized_by, finalized_at,
                   finalized_from_revision, finalize_request_id, patient_demographics_version
            FROM orders.lab_order_version WHERE tenant_id = @tenant ORDER BY lab_order_id, version_number
            """, cancellationToken);
        // 依頼番号と連番（形の版41。specimen-collection.md 8節）。番号は検査用の数字を含む値のまま書く。
        await Write(writer, LabNumber, """
            SELECT lab_order_id, number, issued_at FROM orders.lab_order_number WHERE tenant_id = @tenant ORDER BY number
            """, cancellationToken);
        await Write(writer, LabNumberCounter, """
            SELECT last_body FROM orders.lab_order_number_counter WHERE tenant_id = @tenant
            """, cancellationToken);
        await Write(writer, LabCancellation, """
            SELECT lab_order_id, patient_id, author, cancelled_version_id, cancelled_version_number, cause, reason, cancelled_by, cancelled_at, cancel_request_id
            FROM orders.lab_order_cancellation WHERE tenant_id = @tenant ORDER BY lab_order_id
            """, cancellationToken);
        await Write(writer, LabSource, """
            SELECT id, code, name, format, active, updated_at, updated_by FROM orders.lab_result_source WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, LabImport, """
            SELECT id, source_id, file_sha256, file_size, file_name, sender_batch_id, file_created_at, result_row_count, report_count, new_report_count, linked_count,
                   unmatched_count, duplicate_report_count, imported_by, imported_at, request_id, corrected_report_count
            FROM orders.lab_result_import WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, LabReport, """
            SELECT id, source_id, accession_no, import_id, order_ref_text, patient_number_text, subject_name, subject_name_kana, subject_birth_date, subject_sex,
                   collected_on, reported_on, content_sha256, initial_outcome, unmatched_reason
            FROM orders.lab_report WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        // value_numeric は届いた文字の写しなので書かない（取り込みで valueText から部品の変換で作る。HZ-529）。基準範囲は numeric(15,6) の文字（小数点以下6桁）。
        await Write(writer, LabResult, """
            SELECT id, report_id, item_code, item_name, version_number, value_kind, value_text, unit, reference_low::text, reference_high::text, reference_text, lab_flag,
                   import_id, correction_id, item_no
            FROM orders.lab_result WHERE tenant_id = @tenant ORDER BY report_id, item_code COLLATE "C", version_number
            """, cancellationToken);
        await Write(writer, LabLink, """
            SELECT id, report_id, link_no, patient_id, lab_order_id, reviewer_staff_id, method, demographics_version, identity_differ, reason, linked_by, linked_at,
                   request_id
            FROM orders.lab_result_link WHERE tenant_id = @tenant ORDER BY report_id, link_no
            """, cancellationToken);
        await Write(writer, LabUnlink, """
            SELECT link_id, report_id, patient_id, reason, unlinked_by, unlinked_at, request_id FROM orders.lab_result_unlink WHERE tenant_id = @tenant ORDER BY link_id
            """, cancellationToken);
        await Write(writer, LabRejection, """
            SELECT id, code, line_no, field_name, accession_no, file_size, file_sha256, rejected_by, rejected_at
            FROM orders.lab_result_import_rejection WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        // 訂正・確認・既読・拒んだ訂正（形の版18。lab-results-review.md 12節）。
        await Write(writer, LabCorrection, """
            SELECT id, report_id, revision_no, import_id, reported_on, content_sha256, changed_item_count, added_item_count
            FROM orders.lab_report_correction WHERE tenant_id = @tenant ORDER BY report_id, revision_no
            """, cancellationToken);
        await Write(writer, LabReview, """
            SELECT id, link_id, patient_id, report_id, reviewed_by, reviewed_at, item_count, request_id
            FROM orders.lab_result_review WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, LabReviewItem, """
            SELECT review_id, result_id, report_id FROM orders.lab_result_review_item WHERE tenant_id = @tenant ORDER BY review_id, result_id
            """, cancellationToken);
        await Write(writer, LabUnlinkAck, """
            SELECT link_id, staff_id, patient_id, acked_at, request_id FROM orders.lab_result_unlink_ack WHERE tenant_id = @tenant ORDER BY link_id, staff_id
            """, cancellationToken);
        await Write(writer, LabRejectionReport, """
            SELECT rejection_id, report_id, reason, content_sha256
            FROM orders.lab_result_import_rejection_report WHERE tenant_id = @tenant ORDER BY rejection_id, report_id
            """, cancellationToken);
        await Write(writer, LabBlockedAck, """
            SELECT rejection_id, report_id, staff_id, link_id, patient_id, acked_at, request_id
            FROM orders.lab_result_blocked_correction_ack WHERE tenant_id = @tenant ORDER BY rejection_id, report_id, staff_id
            """, cancellationToken);
    }

    // ---- 何かを書く前の確かめ：マスタの参照（20.5 の (M)） ----

    private static void ValidateLabReferences(IPortableReader reader, HashSet<(string Kind, string Source, string Version)> known)
    {
        foreach (var row in reader.Rows(LabItem))
        {
            if (!known.Contains(("lab", row.Text("testMasterSource"), row.Text("testMasterVersion"))))
            {
                throw row.Violation("testMasterVersion", "reference.missing");
            }
        }
    }

    // ---- 取り込み（20.5・20.7） ----

    private sealed record LbSetIn(PortableRow Row, Guid Id, string Name, short DisplayOrder, bool Active, DateTime UpdatedAt, StaffId UpdatedBy);

    private sealed record LbSetItemIn(PortableRow Row, Guid Set, short ItemNo, string TestCode);

    private sealed record LbOrderIn(PortableRow Row, LabOrderId Id, PatientId Patient, EncounterId Encounter, DateOnly ServiceDate, StaffId Author, DateTime CreatedAt,
        Guid RequestId);

    private sealed record LbContentIn(PortableRow Row, Guid Id, LabOrderId Order, string? Timing, DateOnly? ScheduledOn, string? Destination, bool Complete,
        DateTime CreatedAt, StaffId CreatedBy);

    private sealed record LbItemIn(PortableRow Row, Guid Content, short ItemNo, Guid Release, string TestCode, string TestName);

    private sealed record LbDraftIn(PortableRow Row, LabOrderId Order, int Number, StaffId Author, Guid Content, int Revision, DateTime LastDraftedAt,
        LabOrderVersionId? Finalized, DateTime? DiscardedAt, StaffId? DiscardedBy);

    private sealed record LbVersionIn(PortableRow Row, LabOrderVersionId Id, LabOrderId Order, int Number, Guid Content, StaffId Author, StaffId FinalizedBy,
        DateTime FinalizedAt, int FromRevision, Guid RequestId, int Demographics);

    /// <summary>依頼番号。IssuedAt が null のものは、古い版の書き出しに今付けた番号。</summary>
    private sealed record LbNumberIn(LabOrderId Order, LabOrderNumber Number, DateTime? IssuedAt);

    private sealed record LbCancellationIn(PortableRow Row, LabOrderId Order, StaffId Author, LabOrderVersionId Version, int VersionNumber, string Cause, string Reason,
        StaffId CancelledBy, DateTime CancelledAt, Guid RequestId);

    private sealed record LbSourceIn(PortableRow Row, Guid Id, string Code, string Name, string Format, bool Active, DateTime UpdatedAt, StaffId UpdatedBy);

    private sealed record LbImportIn(PortableRow Row, Guid Id, Guid Source, byte[] FileSha256, int FileSize, string FileName, string SenderBatchId, DateTime FileCreatedAt,
        int ResultRowCount, int ReportCount, int NewReportCount, int LinkedCount, int UnmatchedCount, int DuplicateReportCount, StaffId ImportedBy, DateTime ImportedAt,
        Guid RequestId, int CorrectedReportCount);

    private sealed record LbReportIn(PortableRow Row, Guid Id, Guid Source, string AccessionNo, Guid Import, string? OrderRefText, string? PatientNumberText,
        string? SubjectName, string SubjectNameKana, DateOnly BirthDate, string Sex, DateOnly CollectedOn, DateOnly ReportedOn, byte[] ContentSha256,
        string InitialOutcome, string? UnmatchedReason);

    private sealed record LbResultIn(PortableRow Row, Guid Id, Guid Report, string ItemCode, string ItemName, short VersionNumber, string ValueKind, string ValueText,
        decimal? ValueNumeric, string Unit, decimal? ReferenceLow, decimal? ReferenceHigh, string ReferenceText, string LabFlag, Guid Import,
        Guid? Correction, short ItemNo);

    private sealed record LbLinkIn(PortableRow Row, Guid Id, Guid Report, short LinkNo, PatientId Patient, LabOrderId? Order, StaffId Reviewer, string Method,
        int Demographics, bool IdentityDiffer, string? Reason, StaffId LinkedBy, DateTime LinkedAt, Guid? RequestId);

    private sealed record LbUnlinkIn(PortableRow Row, Guid Link, Guid Report, PatientId Patient, string Reason, StaffId UnlinkedBy, DateTime UnlinkedAt, Guid RequestId);

    private sealed record LbRejectionIn(PortableRow Row, Guid Id, StaffId RejectedBy, DateTime RejectedAt);

    private sealed record LbCorrectionIn(PortableRow Row, Guid Id, Guid Report, short RevisionNo, Guid Import, DateOnly ReportedOn, byte[] ContentSha256,
        short ChangedItemCount, short AddedItemCount);

    private sealed record LbReviewIn(PortableRow Row, Guid Id, Guid Link, PatientId Patient, Guid Report, StaffId ReviewedBy, DateTime ReviewedAt, short ItemCount,
        Guid RequestId);

    private sealed record LbReviewItemIn(PortableRow Row, Guid Review, Guid Result, Guid Report);

    private sealed record LbUnlinkAckIn(PortableRow Row, Guid Link, StaffId Staff, PatientId Patient, DateTime AckedAt, Guid RequestId);

    private sealed record LbRejectionReportIn(PortableRow Row, Guid Rejection, Guid Report, string Reason, byte[] ContentSha256);

    private sealed record LbBlockedAckIn(PortableRow Row, Guid Rejection, Guid Report, StaffId Staff, Guid Link, PatientId Patient, DateTime AckedAt, Guid RequestId);

    private async Task ImportLabAsync(IPortableReader reader, Dictionary<(string Kind, string Source, string Version), Guid> releases, CancellationToken cancellationToken)
    {
        // 古い版（版15以下）の書き出しには検査がない（0件として読む）。検査を持っていた医療機関でも黙って欠けないよう、いつも知らせる（20.6）。
        if (FormatVersionOf(reader) < LabSince)
        {
            _notices.Add(new PortableNotice(LabOrder.Name, null, OrdersPortability.LabNotInExportRule));
            return;
        }

        // 版16〜25の書き出しには、検査結果への対応（指示・連絡の記録）がない（0件として読む）。開いた指示が誰の一覧からも消えるので、いつも知らせる
        // （lab-result-followups.md 12節、HZ-574。元に対応があったかは古い目録から分からない）。
        var withFollowUps = FormatVersionOf(reader) >= FollowUpSince;
        if (!withFollowUps)
        {
            _notices.Add(new PortableNotice(FollowUp.Name, null, OrdersPortability.LabFollowUpNotInExportRule));
        }

        // ---- 行を型に読む（形の誤り、(V) 値の形、ファイルの中の参照。確かめる順の (V)） ----
        var sets = new Dictionary<Guid, LbSetIn>();
        foreach (var row in reader.Rows(LabSet))
        {
            var name = row.Text("name");
            if (!LabTextRules.IsValidSetName(name))
            {
                throw row.Violation("name", "value.invalid");
            }

            var displayOrder = row.Number16("displayOrder");
            if (displayOrder < 0)
            {
                throw row.Violation("displayOrder", "value.out_of_range");
            }

            var set = new LbSetIn(row, row.Uuid("id"), name, displayOrder, row.Bool("active"), row.Timestamp("updatedAt"), row.Id<StaffId>("updatedBy"));
            if (!sets.TryAdd(set.Id, set))
            {
                throw row.Violation("id", "value.duplicate");
            }

            // セットの名前は医療機関の中で一意（DB の ak_lab_set_name 任せにせず、行の番号つきで名前の重なりとして出す。PR #766 の推奨1）。
            if (sets.Values.Count(s => s.Name == name) > 1)
            {
                throw row.Violation("name", "value.duplicate");
            }
        }

        var setItems = new List<LbSetItemIn>();
        foreach (var row in reader.Rows(LabSetItem))
        {
            var setId = row.Uuid("setId");
            if (!sets.ContainsKey(setId))
            {
                throw row.Violation("setId", "reference.missing");
            }

            var itemNo = row.Number16("itemNo");
            if (itemNo is < 1 or > 50)
            {
                throw row.Violation("itemNo", "value.out_of_range");
            }

            var testCode = row.Text("testCode");
            if (setItems.Any(i => i.Set == setId && (i.ItemNo == itemNo || i.TestCode == testCode)))
            {
                throw row.Violation("itemNo", "value.duplicate");
            }

            setItems.Add(new LbSetItemIn(row, setId, itemNo, testCode));
        }

        var orders = new Dictionary<LabOrderId, LbOrderIn>();
        var orderList = new List<LbOrderIn>();
        foreach (var row in reader.Rows(LabOrder))
        {
            var order = new LbOrderIn(row, row.Id<LabOrderId>("id"), row.Id<PatientId>("patientId"), row.Id<EncounterId>("encounterId"), row.Date("serviceDate"),
                row.Id<StaffId>("author"), row.Timestamp("createdAt"), row.Uuid("createRequestId"));
            if (!orders.TryAdd(order.Id, order))
            {
                throw row.Violation("id", "value.duplicate");
            }

            orderList.Add(order);
        }

        LbOrderIn OrderOf(PortableRow row)
        {
            var id = row.Id<LabOrderId>("labOrderId");
            var order = orders.TryGetValue(id, out var found) ? found : throw row.Violation("labOrderId", "reference.missing");
            // 子の行の患者は指示の患者（DB の複合の外部キーも守る。行の番号つきで先に確かめる）。
            return row.Id<PatientId>("patientId") == order.Patient ? order : throw row.Violation("patientId", "reference.patient_mismatch");
        }

        var contents = new Dictionary<Guid, LbContentIn>();
        var contentList = new List<LbContentIn>();
        foreach (var row in reader.Rows(LabContent))
        {
            var order = OrderOf(row);
            if (row.Date("orderServiceDate") != order.ServiceDate)
            {
                throw row.Violation("orderServiceDate", "orders.lab_order_service_date_mismatch");
            }

            var timing = row.NullableText("timing");
            var destination = row.NullableText("destination");
            DateOnly? scheduledOn = row.IsNull("scheduledOn") ? null : row.Date("scheduledOn");
            if (timing is not (null or "same_day" or "next_visit" or "date"))
            {
                throw row.Violation("timing", "value.invalid");
            }

            if (destination is not (null or "outside" or "inside"))
            {
                throw row.Violation("destination", "value.invalid");
            }

            if ((timing == "date") != (scheduledOn is not null) || (scheduledOn is { } on && on <= order.ServiceDate))
            {
                throw row.Violation("scheduledOn", "value.invalid");
            }

            var content = new LbContentIn(row, row.Uuid("id"), order.Id, timing, scheduledOn, destination, row.Bool("complete"), row.Timestamp("createdAt"),
                row.Id<StaffId>("createdBy"));
            if (!contents.TryAdd(content.Id, content))
            {
                throw row.Violation("id", "value.duplicate");
            }

            contentList.Add(content);
        }

        LbContentIn ContentOf(PortableRow row, LabOrderId? order = null)
        {
            var id = row.Uuid("contentId");
            return contents.TryGetValue(id, out var content) && (order is null || content.Order == order)
                ? content
                : throw row.Violation("contentId", "reference.missing");
        }

        var items = new List<LbItemIn>();
        foreach (var row in reader.Rows(LabItem))
        {
            var content = ContentOf(row);
            var itemNo = row.Number16("itemNo");
            if (itemNo is < 1 or > 50)
            {
                throw row.Violation("itemNo", "value.out_of_range");
            }

            var release = releases.TryGetValue(("lab", row.Text("testMasterSource"), row.Text("testMasterVersion")), out var r)
                ? r
                : throw row.Violation("testMasterVersion", "reference.missing");
            var testCode = row.Text("testCode");
            if (items.Any(i => i.Content == content.Id && (i.ItemNo == itemNo || i.TestCode == testCode)))
            {
                throw row.Violation("itemNo", "value.duplicate");
            }

            items.Add(new LbItemIn(row, content.Id, itemNo, release, testCode, row.Text("testName")));
        }

        var versions = new Dictionary<LabOrderVersionId, LbVersionIn>();
        var versionList = new List<LbVersionIn>();
        foreach (var row in reader.Rows(LabVersion))
        {
            var order = OrderOf(row);
            var content = ContentOf(row, order.Id);
            // 検査の指示には訂正がない（DB の CHECK で版1だけ。20.5 の (O)）。
            if (row.Number32("versionNumber") != 1)
            {
                throw row.Violation("versionNumber", "value.out_of_range");
            }

            if (!row.IsNull("supersedesVersionId"))
            {
                throw row.Violation("supersedesVersionId", "value.invalid");
            }

            if (!row.IsNull("correctionReason"))
            {
                throw row.Violation("correctionReason", "value.invalid");
            }

            var version = new LbVersionIn(row, row.Id<LabOrderVersionId>("id"), order.Id, 1, content.Id, row.Id<StaffId>("author"), row.Id<StaffId>("finalizedBy"),
                row.Timestamp("finalizedAt"), row.Number32("finalizedFromRevision"), row.Uuid("finalizeRequestId"), row.Number32("patientDemographicsVersion"));
            if (!versions.TryAdd(version.Id, version))
            {
                throw row.Violation("id", "value.duplicate");
            }

            if (versionList.Any(v => v.Order == version.Order))
            {
                throw row.Violation("versionNumber", "value.duplicate");
            }

            versionList.Add(version);
        }

        // 依頼番号（specimen-collection.md 8節）。報告と結び付けより先に読む（番号で返った報告の照らしに使う）。
        var numbers = FormatVersionOf(reader) >= OrdersPortability.LabOrderNumberSinceFormatVersion
            ? ReadOrderNumbers(reader, orders, versionList)
            : AssignOrderNumbers(versionList);
        var orderByNumber = numbers.ToDictionary(n => n.Number, n => n.Order);
        LabFileOrderRef FileOrderOf(LbReportIn report) =>
            LabFileOrderRef.Read(report.OrderRefText, n => orderByNumber.TryGetValue(n, out var found) ? found : null);

        var drafts = new List<LbDraftIn>();
        foreach (var row in reader.Rows(LabDraft))
        {
            var order = OrderOf(row);
            var content = ContentOf(row, order.Id);
            if (row.Number32("versionNumber") != 1)
            {
                throw row.Violation("versionNumber", "value.out_of_range");
            }

            var finalized = row.NullableId<LabOrderVersionId>("finalizedVersionId");
            if (finalized is { } f && (!versions.TryGetValue(f, out var fv) || fv.Order != order.Id))
            {
                throw row.Violation("finalizedVersionId", "reference.missing");
            }

            var discardedAt = row.NullableTimestamp("discardedAt");
            var discardedBy = row.NullableId<StaffId>("discardedBy");
            if ((discardedAt is null) != (discardedBy is null) || (finalized is not null && discardedAt is not null))
            {
                throw row.Violation("discardedAt", "value.invalid");
            }

            var revision = row.Number32("revision");
            if (revision < 1)
            {
                throw row.Violation("revision", "value.out_of_range");
            }

            if (drafts.Any(d => d.Order == order.Id))
            {
                throw row.Violation("labOrderId", "value.duplicate");
            }

            drafts.Add(new LbDraftIn(row, order.Id, 1, row.Id<StaffId>("author"), content.Id, revision, row.Timestamp("lastDraftedAt"), finalized, discardedAt,
                discardedBy));
        }

        var cancellations = new Dictionary<LabOrderId, LbCancellationIn>();
        foreach (var row in reader.Rows(LabCancellation))
        {
            var order = OrderOf(row);
            var cancelledVersion = row.Id<LabOrderVersionId>("cancelledVersionId");
            if (!versions.TryGetValue(cancelledVersion, out var cv) || cv.Order != order.Id)
            {
                throw row.Violation("cancelledVersionId", "reference.missing");
            }

            var cause = row.Text("cause");
            if (cause is not ("mixup" or "other"))
            {
                throw row.Violation("cause", "value.invalid");
            }

            var reason = row.Text("reason");
            if (!LabTextRules.IsValidCancellationReason(reason))
            {
                throw row.Violation("reason", "value.invalid");
            }

            var cancellation = new LbCancellationIn(row, order.Id, row.Id<StaffId>("author"), cancelledVersion, row.Number32("cancelledVersionNumber"), cause, reason,
                row.Id<StaffId>("cancelledBy"), row.Timestamp("cancelledAt"), row.Uuid("cancelRequestId"));
            if (!cancellations.TryAdd(order.Id, cancellation))
            {
                throw row.Violation("labOrderId", "value.duplicate");
            }
        }

        var sources = new Dictionary<Guid, LbSourceIn>();
        foreach (var row in reader.Rows(LabSource))
        {
            var code = row.Text("code");
            if (!LabResultFieldRules.IsSourceCode(code))
            {
                throw row.Violation("code", "value.invalid");
            }

            var name = row.Text("name");
            if (!LabTextRules.IsValidSourceName(name))
            {
                throw row.Violation("name", "value.invalid");
            }

            // 読めない形式の検査会社を有効のまま入れない（取り込み先で同じ検査会社から取り込みを続けるため。20.2）。
            var format = row.Text("format");
            if (format != KnownLabFormat)
            {
                throw row.Violation("format", "value.invalid");
            }

            var source = new LbSourceIn(row, row.Uuid("id"), code, name, format, row.Bool("active"), row.Timestamp("updatedAt"), row.Id<StaffId>("updatedBy"));
            if (!sources.TryAdd(source.Id, source))
            {
                throw row.Violation("id", "value.duplicate");
            }

            // 検査会社の符号の重なりは、ID でなく符号の重なりとして出す（PR #766 の推奨1）。
            if (sources.Values.Count(s => s.Code == code) > 1)
            {
                throw row.Violation("code", "value.duplicate");
            }
        }

        var imports = new Dictionary<Guid, LbImportIn>();
        foreach (var row in reader.Rows(LabImport))
        {
            var sourceId = row.Uuid("sourceId");
            if (!sources.ContainsKey(sourceId))
            {
                throw row.Violation("sourceId", "reference.missing");
            }

            var sha = row.Hex("fileSha256");
            if (sha.Length != 32)
            {
                throw row.Violation("fileSha256", "value.invalid");
            }

            var fileName = row.Text("fileName");
            if (!LabTextRules.IsValidFileName(fileName))
            {
                throw row.Violation("fileName", "value.invalid");
            }

            var senderBatchId = row.Text("senderBatchId");
            if (!LabResultFieldRules.IsSenderBatchId(senderBatchId))
            {
                throw row.Violation("senderBatchId", "value.invalid");
            }

            var import = new LbImportIn(row, row.Uuid("id"), sourceId, sha, row.Number32("fileSize"), fileName, senderBatchId, row.Timestamp("fileCreatedAt"),
                row.Number32("resultRowCount"), row.Number32("reportCount"), row.Number32("newReportCount"), row.Number32("linkedCount"), row.Number32("unmatchedCount"),
                row.Number32("duplicateReportCount"), row.Id<StaffId>("importedBy"), row.Timestamp("importedAt"), row.Uuid("requestId"),
                row.IsNull("correctedReportCount") ? 0 : row.Number32("correctedReportCount")); // 版17以下には項目がない（0として読む。12節）
            if (import.CorrectedReportCount < 0)
            {
                throw row.Violation("correctedReportCount", "value.out_of_range");
            }

            if (!imports.TryAdd(import.Id, import))
            {
                throw row.Violation("id", "value.duplicate");
            }
        }

        var reports = new Dictionary<Guid, LbReportIn>();
        var reportList = new List<LbReportIn>();
        foreach (var row in reader.Rows(LabReport))
        {
            var report = ReadReport(row, sources, imports);
            if (!reports.TryAdd(report.Id, report))
            {
                throw row.Violation("id", "value.duplicate");
            }

            reportList.Add(report);
        }

        // 報告の訂正（改訂2以降。lab-results-review.md 5.2）。値の行が指すので、値より先に読む。
        var corrections = new Dictionary<Guid, LbCorrectionIn>();
        foreach (var row in reader.Rows(LabCorrection))
        {
            var reportId = row.Uuid("reportId");
            if (!reports.TryGetValue(reportId, out var report))
            {
                throw row.Violation("reportId", "reference.missing");
            }

            var importId = row.Uuid("importId");
            if (!imports.ContainsKey(importId))
            {
                throw row.Violation("importId", "reference.missing");
            }

            var revisionNo = row.Number16("revisionNo");
            if (revisionNo < 2)
            {
                throw row.Violation("revisionNo", "value.out_of_range");
            }

            var sha = row.Hex("contentSha256");
            if (sha.Length != 32)
            {
                throw row.Violation("contentSha256", "value.invalid");
            }

            var changed = row.Number16("changedItemCount");
            if (changed < 0)
            {
                throw row.Violation("changedItemCount", "value.out_of_range");
            }

            var added = row.Number16("addedItemCount");
            if (added < 0)
            {
                throw row.Violation("addedItemCount", "value.out_of_range");
            }

            var correction = new LbCorrectionIn(row, row.Uuid("id"), reportId, revisionNo, importId, row.Date("reportedOn"), sha, changed, added);
            if (!corrections.TryAdd(correction.Id, correction))
            {
                throw row.Violation("id", "value.duplicate");
            }

            // 同じ中身の改訂は1つだけ（改訂1の中身と同じ訂正はアプリが作らない。「既に取り込み済み」に数える。5.2）。
            if (sha.AsSpan().SequenceEqual(report.ContentSha256)
                || corrections.Values.Any(c => c.Id != correction.Id && c.Report == reportId && c.ContentSha256.AsSpan().SequenceEqual(sha)))
            {
                throw row.Violation("contentSha256", "value.duplicate");
            }

            if (corrections.Values.Any(c => c.Id != correction.Id && c.Report == reportId && c.RevisionNo == revisionNo))
            {
                throw row.Violation("revisionNo", "value.duplicate");
            }
        }

        var withItemNo = FormatVersionOf(reader) >= LabReviewSince;
        var results = new List<LbResultIn>();
        foreach (var row in reader.Rows(LabResult))
        {
            var result = ReadResult(row, reports, imports, corrections, withItemNo);
            if (results.Any(r => r.Id == result.Id))
            {
                throw row.Violation("id", "value.duplicate");
            }

            // 1つの訂正で同じ項目に2つの版を作らない（DB の部分の一意の索引と同じ。5.3）。同じ版の番号の重なりは DB の一意（行の番号つきで先に出す）。
            if (results.Any(r => r.Report == result.Report && r.ItemCode == result.ItemCode
                                 && (r.VersionNumber == result.VersionNumber || (result.Correction is not null && r.Correction == result.Correction))))
            {
                throw row.Violation("versionNumber", "value.duplicate");
            }

            // 項目の順は、同じ報告の版1の行どうしで重ならない（DB の部分の一意の索引と同じ。5.3）。
            if (withItemNo && result.VersionNumber == 1
                && results.Any(r => r.Report == result.Report && r.VersionNumber == 1 && r.ItemNo == result.ItemNo))
            {
                throw row.Violation("itemNo", "value.duplicate");
            }

            results.Add(result);
        }

        if (withItemNo)
        {
            // 版2以降の項目の順は、同じ報告・同じ項目の版1と同じ（DB のトリガーと同じ。訂正で順を変えない。5.3）。版1がない行は、版の続き方の規則が拒む。
            foreach (var result in results.Where(r => r.VersionNumber > 1))
            {
                var first = results.FirstOrDefault(r => r.Report == result.Report && r.VersionNumber == 1
                                                        && string.Equals(r.ItemCode, result.ItemCode, StringComparison.Ordinal));
                if (first is not null && first.ItemNo != result.ItemNo)
                {
                    throw result.Row.Violation("itemNo", ItemNoMismatchRule);
                }
            }
        }
        else
        {
            // 版17以下：届いた順は残っていないので、移行で埋めたのと同じ規則（報告ごとに符号の序数の順で 1..n、同じ項目の全部の版に同じ番号）で付ける。
            var numbered = results
                .GroupBy(r => r.Report)
                .SelectMany(g => g.Select(r => r.ItemCode).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                    .Select((code, i) => (Report: g.Key, Code: code, No: (short)(i + 1))))
                .ToDictionary(x => (x.Report, x.Code), x => x.No);
            results = results.Select(r => r with { ItemNo = numbered[(r.Report, r.ItemCode)] }).ToList();
        }

        var links = new Dictionary<Guid, LbLinkIn>();
        var linkList = new List<LbLinkIn>();
        foreach (var row in reader.Rows(LabLink))
        {
            var reportId = row.Uuid("reportId");
            if (!reports.ContainsKey(reportId))
            {
                throw row.Violation("reportId", "reference.missing");
            }

            var linkNo = row.Number16("linkNo");
            if (linkNo < 1)
            {
                throw row.Violation("linkNo", "value.out_of_range");
            }

            var order = row.NullableId<LabOrderId>("labOrderId");
            if (order is { } o && !orders.ContainsKey(o))
            {
                throw row.Violation("labOrderId", "reference.missing");
            }

            var method = row.Text("method");
            if (method is not ("auto" or "manual"))
            {
                throw row.Violation("method", "value.invalid");
            }

            var demographics = row.Number32("demographicsVersion");
            if (demographics < 1)
            {
                throw row.Violation("demographicsVersion", "value.out_of_range");
            }

            var reason = row.NullableText("reason");
            if (reason is not null && (!LabTextRules.IsValidReasonText(reason) || LabTextRules.IsBlankReason(reason)))
            {
                throw row.Violation("reason", "value.invalid");
            }

            var identityDiffer = row.Bool("identityDiffer");
            var requestId = row.NullableUuid("requestId");
            // 違いのある結び付けには理由がある。自動の結び付けは指示を指し、違い・理由・要求の ID を持たない。手の結び付けは要求の ID を持つ（DB の CHECK と同じ）。
            if (identityDiffer && reason is null)
            {
                throw row.Violation("reason", "value.required");
            }

            if (method == "auto" && (order is null || identityDiffer || reason is not null || requestId is not null))
            {
                throw row.Violation("method", "value.invalid");
            }

            if (method == "manual" && requestId is null)
            {
                throw row.Violation("requestId", "value.required");
            }

            var link = new LbLinkIn(row, row.Uuid("id"), reportId, linkNo, row.Id<PatientId>("patientId"), order, row.Id<StaffId>("reviewerStaffId"), method,
                demographics, identityDiffer, reason, row.Id<StaffId>("linkedBy"), row.Timestamp("linkedAt"), requestId);
            if (!links.TryAdd(link.Id, link))
            {
                throw row.Violation("id", "value.duplicate");
            }

            if (linkList.Any(l => l.Report == link.Report && l.LinkNo == link.LinkNo))
            {
                throw row.Violation("linkNo", "value.duplicate");
            }

            linkList.Add(link);
        }

        var unlinks = new Dictionary<Guid, LbUnlinkIn>();
        foreach (var row in reader.Rows(LabUnlink))
        {
            var linkId = row.Uuid("linkId");
            if (!links.ContainsKey(linkId))
            {
                throw row.Violation("linkId", "reference.missing");
            }

            var reason = row.Text("reason");
            if (!LabTextRules.IsValidReasonText(reason) || LabTextRules.IsBlankReason(reason))
            {
                throw row.Violation("reason", "value.invalid");
            }

            var unlink = new LbUnlinkIn(row, linkId, row.Uuid("reportId"), row.Id<PatientId>("patientId"), reason, row.Id<StaffId>("unlinkedBy"),
                row.Timestamp("unlinkedAt"), row.Uuid("requestId"));
            if (!unlinks.TryAdd(linkId, unlink))
            {
                throw row.Violation("linkId", "value.duplicate");
            }
        }

        var rejections = new List<LbRejectionIn>();
        foreach (var row in reader.Rows(LabRejection))
        {
            // 符号・欄の名前・受付番号の書式は DB の CHECK が ASCII で確かめる（20.5 の (V) の最後）。ここでは形と大きさの組だけを読む。
            _ = row.Text("code");
            _ = row.NullableText("fieldName");
            _ = row.NullableText("accessionNo");
            if (!row.IsNull("lineNo") && row.Number32("lineNo") < 1)
            {
                throw row.Violation("lineNo", "value.out_of_range");
            }

            if (row.IsNull("fileSize") != row.IsNull("fileSha256") || (!row.IsNull("fileSha256") && row.Hex("fileSha256").Length != 32))
            {
                throw row.Violation("fileSha256", "value.invalid");
            }

            var rejection = new LbRejectionIn(row, row.Uuid("id"), row.Id<StaffId>("rejectedBy"), row.Timestamp("rejectedAt"));
            if (rejections.Any(r => r.Id == rejection.Id))
            {
                throw row.Violation("id", "value.duplicate");
            }

            rejections.Add(rejection);
        }

        // 確認と確認の項目（lab-results-review.md 5.4）。確認の患者・報告は結び付けの患者・報告（DB の複合の外部キーも守る。行の番号つきで先に確かめる）。
        var reviews = new Dictionary<Guid, LbReviewIn>();
        foreach (var row in reader.Rows(LabReview))
        {
            var linkId = row.Uuid("linkId");
            if (!links.TryGetValue(linkId, out var link))
            {
                throw row.Violation("linkId", "reference.missing");
            }

            var patient = row.Id<PatientId>("patientId");
            if (patient != link.Patient)
            {
                throw row.Violation("patientId", "reference.patient_mismatch");
            }

            var reportId = row.Uuid("reportId");
            if (reportId != link.Report)
            {
                throw row.Violation("reportId", ReviewLinkMismatchRule);
            }

            var itemCount = row.Number16("itemCount");
            if (itemCount < 1)
            {
                throw row.Violation("itemCount", "value.out_of_range");
            }

            var review = new LbReviewIn(row, row.Uuid("id"), linkId, patient, reportId, row.Id<StaffId>("reviewedBy"), row.Timestamp("reviewedAt"), itemCount,
                row.Uuid("requestId"));
            if (!reviews.TryAdd(review.Id, review))
            {
                throw row.Violation("id", "value.duplicate");
            }
        }

        var resultsById = results.ToDictionary(r => r.Id);
        var reviewItems = new List<LbReviewItemIn>();
        foreach (var row in reader.Rows(LabReviewItem))
        {
            var reviewId = row.Uuid("reviewId");
            if (!reviews.TryGetValue(reviewId, out var review))
            {
                throw row.Violation("reviewId", "reference.missing");
            }

            var resultId = row.Uuid("resultId");
            var reportId = row.Uuid("reportId");
            // 確認した値は、その確認の報告の値に限る（DB の複合の外部キーと同じ）。
            if (!resultsById.TryGetValue(resultId, out var result) || result.Report != reportId || review.Report != reportId)
            {
                throw row.Violation("resultId", "reference.missing");
            }

            if (reviewItems.Any(i => i.Review == reviewId && i.Result == resultId))
            {
                throw row.Violation("resultId", "value.duplicate");
            }

            reviewItems.Add(new LbReviewItemIn(row, reviewId, resultId, reportId));
        }

        // 取消の知らせの既読（5.5）。取消の行を患者と組で指す。
        var unlinkAcks = new List<LbUnlinkAckIn>();
        foreach (var row in reader.Rows(LabUnlinkAck))
        {
            var linkId = row.Uuid("linkId");
            if (!unlinks.TryGetValue(linkId, out var unlink))
            {
                throw row.Violation("linkId", "reference.missing");
            }

            var patient = row.Id<PatientId>("patientId");
            if (patient != unlink.Patient)
            {
                throw row.Violation("patientId", "reference.patient_mismatch");
            }

            var ack = new LbUnlinkAckIn(row, linkId, row.Id<StaffId>("staffId"), patient, row.Timestamp("ackedAt"), row.Uuid("requestId"));
            if (unlinkAcks.Any(a => a.Link == ack.Link && a.Staff == ack.Staff))
            {
                throw row.Violation("staffId", "value.duplicate");
            }

            unlinkAcks.Add(ack);
        }

        // 拒んだ訂正の報告（5.7）。拒否の行と、同じ医療機関（書き出しの中）の報告を指す。
        var rejectionIds = rejections.Select(r => r.Id).ToHashSet();
        var rejectionReports = new List<LbRejectionReportIn>();
        foreach (var row in reader.Rows(LabRejectionReport))
        {
            var rejectionId = row.Uuid("rejectionId");
            if (!rejectionIds.Contains(rejectionId))
            {
                throw row.Violation("rejectionId", "reference.missing");
            }

            var reportId = row.Uuid("reportId");
            if (!reports.ContainsKey(reportId))
            {
                throw row.Violation("reportId", "reference.missing");
            }

            var reason = row.Text("reason");
            if (!RejectedCorrectionReasons.Contains(reason, StringComparer.Ordinal))
            {
                throw row.Violation("reason", "value.invalid");
            }

            var sha = row.Hex("contentSha256");
            if (sha.Length != 32)
            {
                throw row.Violation("contentSha256", "value.invalid");
            }

            if (rejectionReports.Any(r => r.Rejection == rejectionId && r.Report == reportId))
            {
                throw row.Violation("reportId", "value.duplicate");
            }

            rejectionReports.Add(new LbRejectionReportIn(row, rejectionId, reportId, reason, sha));
        }

        // 取り込めていない訂正の知らせの既読（5.7）。拒んだ訂正の報告の行と、その報告の結び付け（患者と組）を指す。
        var blockedAcks = new List<LbBlockedAckIn>();
        foreach (var row in reader.Rows(LabBlockedAck))
        {
            var rejectionId = row.Uuid("rejectionId");
            var reportId = row.Uuid("reportId");
            if (!rejectionReports.Any(r => r.Rejection == rejectionId && r.Report == reportId))
            {
                throw row.Violation("reportId", "reference.missing");
            }

            var linkId = row.Uuid("linkId");
            if (!links.TryGetValue(linkId, out var link))
            {
                throw row.Violation("linkId", "reference.missing");
            }

            var patient = row.Id<PatientId>("patientId");
            if (patient != link.Patient)
            {
                throw row.Violation("patientId", "reference.patient_mismatch");
            }

            if (link.Report != reportId)
            {
                throw row.Violation("linkId", ReviewLinkMismatchRule);
            }

            var ack = new LbBlockedAckIn(row, rejectionId, reportId, row.Id<StaffId>("staffId"), linkId, patient, row.Timestamp("ackedAt"), row.Uuid("requestId"));
            if (blockedAcks.Any(a => a.Rejection == ack.Rejection && a.Report == ack.Report && a.Staff == ack.Staff))
            {
                throw row.Violation("staffId", "value.duplicate");
            }

            blockedAcks.Add(ack);
        }

        // 検査結果への対応の7表（lab-result-followups.md 12節。OrdersPortability.FollowUps.cs）。
        var followUps = ReadFollowUps(reader, links, unlinks, reviews, corrections, rejections, rejectionReports);

        if (sets.Count == 0 && orderList.Count == 0 && sources.Count == 0 && rejections.Count == 0 && followUps.Kinds.Count == 0)
        {
            return;
        }

        // ---- 確かめに使う事実をまとめて引く（受付・患者・基本情報の版・職員・取り込み先に 4b で読み込んだ検査マスタの行） ----
        var encounters = await encounterCheck.GetAsync(orderList.Select(o => o.Encounter).Distinct().ToList(), cancellationToken);
        var demographicsChecks = await patientCheck.CheckDemographicsAsync(versionList
            .Select(v => (orders[v.Order].Patient, v.Demographics, new DateTimeOffset(v.FinalizedAt, TimeSpan.Zero))).ToList(), cancellationToken);
        var missingPatients = await patientCheck.FindMissingAsync(linkList.Select(l => l.Patient).Distinct().ToList(), cancellationToken);
        var identities = await patientCheck.GetMatchIdentitiesAsync(linkList.Select(l => (l.Patient, l.Demographics)).Distinct().ToList(), cancellationToken);
        var labTests = await LabTestRowsAsync(cancellationToken);

        var staffUses = new List<(PortableRow Row, string Field, PortableStaffUse Use)>();
        void Staff(PortableRow row, string field, StaffId staff, DateTime at, Operation? operation) =>
            staffUses.Add((row, field, new PortableStaffUse(staff, new DateTimeOffset(at, TimeSpan.Zero), operation)));

        // 確かめる順（20.5）のファイルの順：セット → 指示 → 中身 → 行 → 下書き → 版 → 取消 → 検査会社 → 取り込み → 報告 → 値 → 結び付け → 取消 → 拒否。
        foreach (var set in sets.Values)
        {
            Staff(set.Row, "updatedBy", set.UpdatedBy, set.UpdatedAt, Operation.SettingsUpdate);
        }

        foreach (var order in orderList)
        {
            Staff(order.Row, "author", order.Author, order.CreatedAt, Operation.OrderConfirm);
        }

        foreach (var content in contentList)
        {
            Staff(content.Row, "createdBy", content.CreatedBy, content.CreatedAt, Operation.OrderConfirm);
        }

        foreach (var draft in drafts)
        {
            Staff(draft.Row, "author", draft.Author, draft.LastDraftedAt, null);
            if (draft.DiscardedBy is { } by)
            {
                Staff(draft.Row, "discardedBy", by, draft.DiscardedAt!.Value, Operation.OrderConfirm);
            }
        }

        foreach (var version in versionList)
        {
            Staff(version.Row, "author", version.Author, version.FinalizedAt, null);
            Staff(version.Row, "finalizedBy", version.FinalizedBy, version.FinalizedAt, Operation.OrderConfirm);
        }

        foreach (var cancellation in cancellations.Values)
        {
            Staff(cancellation.Row, "author", cancellation.Author, cancellation.CancelledAt, null);
            Staff(cancellation.Row, "cancelledBy", cancellation.CancelledBy, cancellation.CancelledAt, Operation.OrderConfirm);
        }

        foreach (var source in sources.Values)
        {
            Staff(source.Row, "updatedBy", source.UpdatedBy, source.UpdatedAt, Operation.SettingsUpdate);
        }

        foreach (var import in imports.Values)
        {
            Staff(import.Row, "importedBy", import.ImportedBy, import.ImportedAt, Operation.LabResultImport);
        }

        foreach (var link in linkList)
        {
            // 自動の結び付けの書き手は取り込みの職員（取り込みの行で確かめる）。手の結び付けは、その時点で lab_result.import を持つ。
            Staff(link.Row, "linkedBy", link.LinkedBy, link.LinkedAt, link.Method == "manual" ? Operation.LabResultImport : null);
            // 指示のない結び付けの確認する医師は、その時点で order.confirm（医師）を持つ。指示のある結び付けは指示の作成者（(L) で確かめる）。
            Staff(link.Row, "reviewerStaffId", link.Reviewer, link.LinkedAt, link.Order is null ? Operation.OrderConfirm : null);
        }

        foreach (var unlink in unlinks.Values)
        {
            Staff(unlink.Row, "unlinkedBy", unlink.UnlinkedBy, unlink.UnlinkedAt, Operation.LabResultImport);
        }

        foreach (var rejection in rejections)
        {
            Staff(rejection.Row, "rejectedBy", rejection.RejectedBy, rejection.RejectedAt, Operation.LabResultImport);
        }

        // 確認した職員は、その時点で lab_result.confirm（医師）を持つ（12節）。既読の職員は実在だけ（確認した職員かは下の規則で確かめる）。
        foreach (var review in reviews.Values)
        {
            Staff(review.Row, "reviewedBy", review.ReviewedBy, review.ReviewedAt, Operation.LabResultConfirm);
        }

        // 取消の知らせの既読の職員（5.5）は、その結び付けで確認したか、対応の指示を出した職員（対応メモ 6.7 が相手を広げた）。
        // 版25以下には指示の行がなく、指示を出しただけの医師かどうかを照らせないので、確認した職員でなければ、口の操作（lab_result.confirm）を持つ職員だったことを確かめる。
        bool ReviewedOrInstructed(LbUnlinkAckIn ack) =>
            reviews.Values.Any(r => r.Link == ack.Link && r.ReviewedBy == ack.Staff) || followUps.FollowUps.Any(f => f.Link.Id == ack.Link && f.InstructedBy == ack.Staff);

        // 同じ検体かもしれない別の報告の側（#1145）と、同じ報告の同じ患者への前の結び付け（#1199）で確認・指示した職員も通す（取り込みメモ 6.4.1）。既読の口（7.6）と
        // 同じ関数で決め、口を通った既読が必ず取り込めるようにする。
        // 取り消し済みの結び付けも含め、時刻の前後・今生きているかは照らさない（既読の後に取り消した・結び付け直した書き出しも正しい）。
        // 記録の版を刷ったときに生きていた結び付けも数える（documents.md 7.4.4、#550 の D）。見つからない結び付けは、後の CheckRecordPrintsAsync が拒む。
        var printedLinks = (await recordPrints.GetLinksAsync(cancellationToken)).Where(p => links.ContainsKey(p.Link.Value)).ToLookup(p => p.PrintedBy, p => links[p.Link.Value]);
        LabResultMatching.LinkFacts FactsOf(LbLinkIn link) =>
            new(link.Id, link.Report, link.LinkNo, link.Patient.Value, link.Order?.Value, reports[link.Report].CollectedOn, FileOrderOf(reports[link.Report]).Order);
        bool ConcernsUnlink(LbUnlinkAckIn ack) =>
            LabResultMatching.ConcernsUnlink(FactsOf(links[ack.Link]), reviews.Values.Where(r => r.ReviewedBy == ack.Staff).Select(r => links[r.Link])
                .Concat(followUps.FollowUps.Where(f => f.InstructedBy == ack.Staff).Select(f => f.Link)).Concat(printedLinks[ack.Staff]).Select(FactsOf));

        foreach (var ack in unlinkAcks)
        {
            Staff(ack.Row, "staffId", ack.Staff, ack.AckedAt, withFollowUps || ReviewedOrInstructed(ack) ? null : Operation.LabResultConfirm);
        }

        foreach (var ack in blockedAcks)
        {
            Staff(ack.Row, "staffId", ack.Staff, ack.AckedAt, null);
        }

        var staffResults = await staffCheck.CheckRowsAsync(staffUses, PortableStaffChecks.RoleNotHeld, cancellationToken);
        var staffOf = new Dictionary<(PortableRow Row, string Field), PortableStaffCheckResult>();
        for (var i = 0; i < staffUses.Count; i++)
        {
            staffOf[(staffUses[i].Row, staffUses[i].Field)] = staffResults[i];
        }

        void StaffExists(PortableRow row, params string[] fields)
        {
            foreach (var field in fields)
            {
                if (staffOf.TryGetValue((row, field), out var result) && result == PortableStaffCheckResult.Missing)
                {
                    throw row.Violation(field, "reference.missing");
                }
            }
        }

        // ---- (A) モジュールをまたぐ参照の実在と組み合わせ（ファイルの順に、各ファイルの行の順で） ----
        foreach (var set in sets.Values)
        {
            StaffExists(set.Row, "updatedBy");
        }

        foreach (var order in orderList)
        {
            if (!encounters.TryGetValue(order.Encounter, out var facts))
            {
                throw order.Row.Violation("encounterId", "reference.missing");
            }

            if (facts.Patient != order.Patient)
            {
                throw order.Row.Violation("patientId", "reference.patient_mismatch");
            }

            if (facts.ServiceDate != order.ServiceDate)
            {
                throw order.Row.Violation("serviceDate", "orders.lab_order_service_date_mismatch");
            }

            StaffExists(order.Row, "author");
        }

        foreach (var content in contentList)
        {
            StaffExists(content.Row, "createdBy");
        }

        foreach (var item in items.Where(i => !labTests.ContainsKey((i.Release, i.TestCode))))
        {
            throw item.Row.Violation("testCode", "reference.missing");
        }

        foreach (var draft in drafts)
        {
            StaffExists(draft.Row, "author", "discardedBy");
        }

        for (var i = 0; i < versionList.Count; i++)
        {
            var version = versionList[i];
            if (demographicsChecks[i] != PortableDemographicsCheckResult.Ok)
            {
                throw version.Row.Violation("patientDemographicsVersion",
                    demographicsChecks[i] == PortableDemographicsCheckResult.Missing ? "reference.missing" : "orders.demographics_after_finalized");
            }

            StaffExists(version.Row, "author", "finalizedBy");
        }

        foreach (var cancellation in cancellations.Values)
        {
            StaffExists(cancellation.Row, "author", "cancelledBy");
        }

        foreach (var source in sources.Values)
        {
            StaffExists(source.Row, "updatedBy");
        }

        foreach (var import in imports.Values)
        {
            StaffExists(import.Row, "importedBy");
        }

        foreach (var link in linkList)
        {
            // 患者が実在し、基本情報の版がその患者の版として実在する。版の記録の時刻と linkedAt の前後は確かめない（20.5 の「確かめないもの」の4つ目）。
            if (missingPatients.Contains(link.Patient))
            {
                throw link.Row.Violation("patientId", "reference.missing");
            }

            if (!identities.ContainsKey((link.Patient, link.Demographics)))
            {
                throw link.Row.Violation("demographicsVersion", "reference.missing");
            }

            StaffExists(link.Row, "linkedBy", "reviewerStaffId");
        }

        foreach (var unlink in unlinks.Values)
        {
            StaffExists(unlink.Row, "unlinkedBy");
        }

        foreach (var rejection in rejections)
        {
            StaffExists(rejection.Row, "rejectedBy");
        }

        foreach (var review in reviews.Values)
        {
            StaffExists(review.Row, "reviewedBy");
        }

        foreach (var ack in unlinkAcks)
        {
            StaffExists(ack.Row, "staffId");
        }

        foreach (var ack in blockedAcks)
        {
            StaffExists(ack.Row, "staffId");
        }

        // ---- 時点の職種（同じ順。行の中では上で足した項目の順） ----
        foreach (var (row, field, _) in staffUses.Where(u => staffOf[(u.Row, u.Field)] != PortableStaffCheckResult.Ok))
        {
            throw row.Violation(field, "role.not_held_at_time");
        }

        // ---- (O) 検査の指示の下書き・版・取消 ----
        foreach (var content in contentList.Where(c => c.CreatedBy != orders[c.Order].Author))
        {
            throw content.Row.Violation("createdBy", "orders.writer_not_author");
        }

        foreach (var draft in drafts)
        {
            var author = orders[draft.Order].Author;
            if (draft.Author != author)
            {
                throw draft.Row.Violation("author", "orders.writer_not_author");
            }

            if (draft.DiscardedBy is { } by && by != author)
            {
                throw draft.Row.Violation("discardedBy", "orders.writer_not_author");
            }
        }

        foreach (var version in versionList)
        {
            var author = orders[version.Order].Author;
            if (version.Author != author)
            {
                throw version.Row.Violation("author", "orders.writer_not_author");
            }

            if (version.FinalizedBy != author)
            {
                throw version.Row.Violation("finalizedBy", "orders.writer_not_author");
            }
        }

        foreach (var cancellation in cancellations.Values)
        {
            var author = orders[cancellation.Order].Author;
            if (cancellation.Author != author)
            {
                throw cancellation.Row.Violation("author", "orders.writer_not_author");
            }

            if (cancellation.CancelledBy != author)
            {
                throw cancellation.Row.Violation("cancelledBy", "orders.writer_not_author");
            }
        }

        // 取り消した受付で指示を作れず、生きている指示のある受付は取り消せない：取消の受付の指示は、取消があるか、版がなく下書きを破棄した指示。
        foreach (var order in orderList.Where(o => encounters[o.Encounter].Cancelled))
        {
            var discardedOnly = !versionList.Any(v => v.Order == order.Id) && drafts.Any(d => d.Order == order.Id && d.DiscardedAt is not null);
            if (!cancellations.ContainsKey(order.Id) && !discardedOnly)
            {
                throw order.Row.Violation("encounterId", "orders.lab_order_on_cancelled_encounter");
            }
        }

        // 診察終了の後の受付に、開いた下書きはない（処方と同じ符号）。
        foreach (var draft in drafts.Where(d => d.Finalized is null && d.DiscardedAt is null))
        {
            if (FinishedStatuses.Contains(encounters[orders[draft.Order].Encounter].Status, StringComparer.Ordinal))
            {
                throw draft.Row.Violation("finalizedVersionId", "orders.open_draft_on_finished_encounter");
            }
        }

        // 版は下書きを確定して作る。版の中身・revision・版の番号は下書きのその時の値。
        foreach (var version in versionList)
        {
            var pointing = drafts.Where(d => d.Finalized == version.Id).ToList();
            if (pointing.Count != 1)
            {
                throw version.Row.Violation("id", "orders.version_without_draft");
            }

            var draft = pointing[0];
            if (draft.Content != version.Content || draft.Revision != version.FromRevision || draft.Number != version.Number)
            {
                throw version.Row.Violation("contentId", "orders.version_differs_from_draft");
            }
        }

        // 行の名前は、選んだときの検査マスタの名前の写し（版の行は書き換えられないので、同じ版の検査の名前と同じ）。
        foreach (var item in items.Where(i => labTests[(i.Release, i.TestCode)].Name != i.TestName))
        {
            throw item.Row.Violation("testName", "orders.lab_test_name_mismatch");
        }

        // 確定した版の行の検査は、その版の中で使える（時刻によらない部分だけ）。
        foreach (var version in versionList)
        {
            foreach (var item in items.Where(i => i.Content == version.Content && !labTests[(i.Release, i.TestCode)].Available))
            {
                throw item.Row.Violation("testCode", "orders.finalized_line_unavailable");
            }
        }

        // 取消は今の確定版を指す（検査の指示は版1だけなので、その版と番号）。
        foreach (var cancellation in cancellations.Values)
        {
            var latest = versionList.Where(v => v.Order == cancellation.Order).MaxBy(v => v.Number);
            if (latest is null || latest.Id != cancellation.Version || latest.Number != cancellation.VersionNumber)
            {
                throw cancellation.Row.Violation("cancelledVersionId", "orders.cancellation_not_latest");
            }
        }

        // 時刻の前後：中身・版・取消は指示の後。版は中身の後。下書きの破棄は最後の保存の後。
        foreach (var content in contentList.Where(c => c.CreatedAt < orders[c.Order].CreatedAt))
        {
            throw content.Row.Violation("createdAt", TimeOutOfOrderRule);
        }

        foreach (var version in versionList.Where(v => v.FinalizedAt < orders[v.Order].CreatedAt || v.FinalizedAt < contents[v.Content].CreatedAt))
        {
            throw version.Row.Violation("finalizedAt", TimeOutOfOrderRule);
        }

        foreach (var cancellation in cancellations.Values.Where(c => c.CancelledAt < orders[c.Order].CreatedAt))
        {
            throw cancellation.Row.Violation("cancelledAt", TimeOutOfOrderRule);
        }

        foreach (var draft in drafts.Where(d => d.DiscardedAt is { } at && at < d.LastDraftedAt))
        {
            throw draft.Row.Violation("discardedAt", TimeOutOfOrderRule);
        }

        // 中身の complete は「行が1つ以上、timing・destination がある」。
        foreach (var content in contentList)
        {
            var complete = content.Timing is not null && content.Destination is not null && items.Any(i => i.Content == content.Id);
            if (complete != content.Complete)
            {
                throw content.Row.Violation("complete", "orders.content_complete_mismatch");
            }
        }

        // ---- (R) 取り込みの記録・報告・値 ----
        foreach (var report in reportList.Where(r => imports[r.Import].Source != r.Source))
        {
            throw report.Row.Violation("sourceId", "orders.lab_report_source_mismatch");
        }

        // 改訂1の値の importId は報告の importId、訂正から来た値の importId は訂正の importId と同じ（lab-results-review.md 5.3・12節）。
        foreach (var result in results.Where(r => r.Import != (r.Correction is { } c ? corrections[c].Import : reports[r.Report].Import)))
        {
            throw result.Row.Violation("importId", "orders.lab_result_import_mismatch");
        }

        // 訂正の番号は、報告ごとに2から欠けずに続く（DB のトリガーでも止まる。12節）。
        foreach (var group in corrections.Values.GroupBy(c => c.Report))
        {
            var ordered = group.OrderBy(c => c.RevisionNo).ToList();
            for (var i = 0; i < ordered.Count; i++)
            {
                if (ordered[i].RevisionNo != i + 2)
                {
                    throw ordered[i].Row.Violation("revisionNo", CorrectionSequenceBrokenRule);
                }
            }
        }

        // 値の版は、同じ報告・同じ項目で1から欠けずに続く（今は DB の CHECK で版1だけ。#534 の後も書き直さずに済む形。20.2）。
        foreach (var group in results.GroupBy(r => (r.Report, r.ItemCode)))
        {
            var ordered = group.OrderBy(r => r.VersionNumber).ToList();
            for (var i = 0; i < ordered.Count; i++)
            {
                if (ordered[i].VersionNumber != i + 1)
                {
                    throw ordered[i].Row.Violation("versionNumber", "orders.lab_result_version_sequence_broken");
                }
            }
        }

        // 版2以降は必ず訂正から来る（DB の CHECK でも止まる。5.3）。
        foreach (var result in results.Where(r => r.VersionNumber > 1 && r.Correction is null))
        {
            throw result.Row.Violation("correctionId", "value.required");
        }

        // 訂正の件数（値の欄が変わった項目・新しく現れた項目の数）が、その訂正を指す値の行と合う（5.2）。
        foreach (var correction in corrections.Values)
        {
            var own = results.Where(r => r.Correction == correction.Id).ToList();
            if (own.Count(r => r.VersionNumber > 1) != correction.ChangedItemCount || own.Count(r => r.VersionNumber == 1) != correction.AddedItemCount)
            {
                throw correction.Row.Violation("changedItemCount", CorrectionCountMismatchRule);
            }
        }

        foreach (var import in imports.Values)
        {
            var own = reportList.Where(r => r.Import == import.Id).ToList();
            if (import.NewReportCount != own.Count)
            {
                throw import.Row.Violation("newReportCount", "orders.lab_result_import_count_mismatch");
            }

            if (import.LinkedCount != own.Count(r => r.InitialOutcome == "linked") || import.UnmatchedCount != own.Count(r => r.InitialOutcome == "unmatched"))
            {
                throw import.Row.Violation("linkedCount", "orders.lab_result_import_count_mismatch");
            }

            // 訂正として受けた報告の数 ＝ その取り込みを importId に持つ訂正の数（lab-results-review.md 5.6）。
            if (import.CorrectedReportCount != corrections.Values.Count(c => c.Import == import.Id))
            {
                throw import.Row.Violation("correctedReportCount", "orders.lab_result_import_count_mismatch");
            }
        }

        // ---- (L) 結び付けとその取消（HZ-308） ----
        // 1. 指示のある結び付けは、指示の患者が結び付けの患者と同じ（DB の複合の外部キーでも止まる）。
        foreach (var link in linkList.Where(l => l.Order is { } o && orders[o].Patient != l.Patient))
        {
            throw link.Row.Violation("labOrderId", "reference.patient_mismatch");
        }

        // 2. 番号は報告ごとに1から欠けずに続き、番号の最も大きいもの以外には取消がある（DB のトリガーでも止まる）。
        foreach (var group in linkList.GroupBy(l => l.Report))
        {
            var ordered = group.OrderBy(l => l.LinkNo).ToList();
            for (var i = 0; i < ordered.Count; i++)
            {
                if (ordered[i].LinkNo != i + 1 || (i < ordered.Count - 1 && !unlinks.ContainsKey(ordered[i].Id)))
                {
                    throw ordered[i].Row.Violation("linkNo", "orders.lab_result_link_sequence_broken");
                }
            }
        }

        // 3. 取消の患者・報告は、指す結び付けと同じ（DB の複合の外部キーでも止まる）。
        foreach (var unlink in unlinks.Values)
        {
            var link = links[unlink.Link];
            if (unlink.Patient != link.Patient)
            {
                throw unlink.Row.Violation("patientId", "reference.patient_mismatch");
            }

            if (unlink.Report != link.Report)
            {
                throw unlink.Row.Violation("reportId", "orders.lab_result_link_sequence_broken");
            }
        }

        // 4. 報告の最初の結果：linked なら番号1が自動の結び付けで、書き手と時刻が取り込みのもの。unmatched なら番号1があっても手。自動は番号1だけ。
        var linksOf = linkList.GroupBy(l => l.Report).ToDictionary(g => g.Key, g => g.OrderBy(l => l.LinkNo).ToList());
        foreach (var report in reportList)
        {
            var first = linksOf.TryGetValue(report.Id, out var list) ? list[0] : null;
            if (report.InitialOutcome == "linked")
            {
                var import = imports[report.Import];
                if (first is null)
                {
                    throw report.Row.Violation("initialOutcome", "orders.lab_result_initial_outcome_mismatch");
                }

                if (first.Method != "auto" || first.LinkedBy != import.ImportedBy || first.LinkedAt != import.ImportedAt)
                {
                    throw first.Row.Violation(first.Method != "auto" ? "method" : first.LinkedBy != import.ImportedBy ? "linkedBy" : "linkedAt",
                        "orders.lab_result_initial_outcome_mismatch");
                }
            }
        }

        foreach (var link in linkList.Where(l => l.Method == "auto" && (l.LinkNo != 1 || reports[l.Report].InitialOutcome != "linked")))
        {
            throw link.Row.Violation("method", "orders.lab_result_initial_outcome_mismatch");
        }

        // 5. 自動の結び付けは、報告の照合の材料と、識別の照らし（番号の照らし・本人と検体の照らし。状態の照らしは使わない）で合う。比べる患者は結び付けの版（20.5 の (L)）。
        //    前に取り消した検体の送り直し（6.2 の12）は照らさない：先に両方が自動で結び付き、後から片方を取り消した正しい書き出しを拒むため（20.5 の「確かめないもの」）。
        //    依頼番号で返った報告では、カナも照らす（specimen-collection.md 4.4.2。報告のカナも、結び付けの版のカナも、後から変わらない）。
        foreach (var link in linkList.Where(l => l.Method == "auto"))
        {
            var report = reports[link.Report];
            var order = orders[link.Order!.Value];
            var identity = identities[(link.Patient, link.Demographics)];
            var facts = new LabOrderMatchFacts(order.Id.Value, order.Patient.Value, order.Encounter.Value, order.ServiceDate, order.Author.Value, Cancelled: false);
            var fileOrder = FileOrderOf(report);
            var reason = LabResultMatching.NumberReason(fileOrder, report.PatientNumberText ?? string.Empty,
                    new Dictionary<Guid, LabOrderMatchFacts> { [facts.Id] = facts }, new Dictionary<PatientNumber, PatientMatchIdentity> { [identity.PatientNumber] = identity },
                    out var matchedOrder, out var matchedPatient)
                ?? LabResultMatching.IdentityReason(fileOrder, report.SubjectNameKana, report.BirthDate, report.Sex, report.CollectedOn, matchedOrder!, matchedPatient!);
            if (reason is not null)
            {
                throw link.Row.Violation("reportId", "orders.lab_result_auto_link_mismatch");
            }
        }

        // 6. 手の結び付けで、違いの判定（6.3 の6。採取日を含む6つの欄）を結び付けの版と指示に対して計算し直すと違いがあるのに、identityDiffer = false の行はない。
        foreach (var link in linkList.Where(l => l.Method == "manual" && !l.IdentityDiffer))
        {
            var report = reports[link.Report];
            var identity = identities[(link.Patient, link.Demographics)];
            LabResultMatching.ChosenOrder? chosen = link.Order is { } o ? new LabResultMatching.ChosenOrder(o, orders[o].ServiceDate) : null;
            var differences = LabResultMatching.Differences(FileOrderOf(report), report.PatientNumberText, report.SubjectNameKana, report.BirthDate, report.Sex,
                report.CollectedOn, identity, chosen);
            if (differences.Any)
            {
                throw link.Row.Violation("identityDiffer", "orders.lab_result_identity_differ_mismatch");
            }
        }

        // 7. 指示のある結び付けの確認する医師は、指示の作成者。
        foreach (var link in linkList.Where(l => l.Order is { } o && orders[o].Author != l.Reviewer))
        {
            throw link.Row.Violation("reviewerStaffId", "orders.lab_result_reviewer_mismatch");
        }

        // 8. 取消した指示に、生きている結び付けがない（DB のトリガーでも止まる）。
        foreach (var cancellation in cancellations.Values)
        {
            if (linkList.Any(l => l.Order == cancellation.Order && !unlinks.ContainsKey(l.Id)))
            {
                throw cancellation.Row.Violation("labOrderId", "orders.lab_order_cancelled_with_results");
            }
        }

        // ---- (C) 訂正の後の確認と既読（lab-results-review.md 12節） ----
        var importedAtOf = imports.Values.ToDictionary(i => i.Id, i => i.ImportedAt);
        foreach (var review in reviews.Values)
        {
            // 確認の時刻は結び付けの時刻以後で、取り消した結び付けなら取消の時刻以前。
            var link = links[review.Link];
            if (review.ReviewedAt < link.LinkedAt || (unlinks.TryGetValue(link.Id, out var unlink) && review.ReviewedAt > unlink.UnlinkedAt))
            {
                throw review.Row.Violation("reviewedAt", TimeOutOfOrderRule);
            }

            // 確認の行の item_count が、項目の行の数と同じ。
            var own = reviewItems.Where(i => i.Review == review.Id).ToList();
            if (own.Count != review.ItemCount)
            {
                throw review.Row.Violation("itemCount", ReviewItemCountMismatchRule);
            }

            // 確認の項目は、確認の時刻にその項目の今の版だった（確認の時刻より前に入った版のうち最大。版が入った時刻は、その版を入れた取り込みの時刻）。
            foreach (var item in own)
            {
                var result = resultsById[item.Result];
                var current = results
                    .Where(r => r.Report == result.Report && r.ItemCode == result.ItemCode && importedAtOf[r.Import] <= review.ReviewedAt)
                    .MaxBy(r => r.VersionNumber);
                if (current is null || current.Id != result.Id)
                {
                    throw item.Row.Violation("resultId", ReviewItemNotCurrentRule);
                }
            }
        }

        // 取消の知らせの既読の職員は、その結び付け・同じ報告の同じ患者への前の結び付け・同じ検体かもしれない別の報告の結び付けのどれかで、確認したか対応の指示を出したか、
        // その報告を引用した記録の版を刷った職員（5.5、対応メモ 6.7、取り込みメモ 6.4.1、文書メモ 7.4.4。版25以下は上の時点の職種だけを照らす）。
        foreach (var ack in unlinkAcks.Where(a => withFollowUps && !ConcernsUnlink(a)))
        {
            throw ack.Row.Violation("staffId", AckNotReviewerRule);
        }

        // 取り込めていない訂正の知らせの既読の職員は、既読の結び付けの確認する医師か、その結び付けで確認した職員（12節）。
        foreach (var ack in blockedAcks.Where(a => links[a.Link].Reviewer != a.Staff && !reviews.Values.Any(r => r.Link == a.Link && r.ReviewedBy == a.Staff)))
        {
            throw ack.Row.Violation("staffId", AckNotReviewerRule);
        }

        // ---- 検査結果への対応（受付・職員・状態の構造。lab-result-followups.md 12節） ----
        await CheckFollowUpsAsync(followUps, linkList, unlinks, imports, cancellationToken);

        // ---- 入れる（20.2 の入れる順） ----
        // 1. 対応の種類。セット → セットの項目。
        await InsertFollowUpKindsAsync(followUps, cancellationToken);
        foreach (var set in sets.Values)
        {
            await Exec("""
                INSERT INTO orders.lab_set (tenant_id, id, name, display_order, active, updated_at, updated_by)
                VALUES (@tenant, @id, @name, @order, @active, @at, @by)
                """, cancellationToken, ("id", set.Id), ("name", set.Name), ("order", set.DisplayOrder), ("active", set.Active), ("at", set.UpdatedAt),
                ("by", set.UpdatedBy.Value));
        }

        foreach (var item in setItems)
        {
            await Exec("""
                INSERT INTO orders.lab_set_item (tenant_id, set_id, item_no, test_code) VALUES (@tenant, @set, @no, @code)
                """, cancellationToken, ("set", item.Set), ("no", item.ItemNo), ("code", item.TestCode));
        }

        // 2. 指示ごとに、指示 → 中身 → 行 → 版 → 下書き（行は中身を下書き・版が指す前に入れる。下書きは最後の状態の行をそのまま入れる）。
        foreach (var order in orderList)
        {
            await Exec("""
                INSERT INTO orders.lab_order (id, tenant_id, patient_id, encounter_id, service_date, author, created_at, create_request_id)
                VALUES (@id, @tenant, @patient, @encounter, @date, @author, @at, @request)
                """, cancellationToken, ("id", order.Id.Value), ("patient", order.Patient.Value), ("encounter", order.Encounter.Value), ("date", order.ServiceDate),
                ("author", order.Author.Value), ("at", order.CreatedAt), ("request", order.RequestId));

            var orderContents = contentList.Where(c => c.Order == order.Id).OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).ToList();
            foreach (var content in orderContents)
            {
                await Exec("""
                    INSERT INTO orders.lab_order_content (id, tenant_id, lab_order_id, patient_id, order_service_date, timing, scheduled_on, destination, complete,
                        created_at, created_by)
                    VALUES (@id, @tenant, @order, @patient, @date, @timing, @scheduled, @destination, @complete, @at, @by)
                    """, cancellationToken, ("id", content.Id), ("order", order.Id.Value), ("patient", order.Patient.Value), ("date", order.ServiceDate),
                    ("timing", content.Timing), ("scheduled", content.ScheduledOn), ("destination", content.Destination), ("complete", content.Complete),
                    ("at", content.CreatedAt), ("by", content.CreatedBy.Value));
                foreach (var item in items.Where(i => i.Content == content.Id).OrderBy(i => i.ItemNo))
                {
                    await Exec("""
                        INSERT INTO orders.lab_order_item (tenant_id, content_id, content_complete, item_no, test_release_id, test_code, test_name)
                        VALUES (@tenant, @content, @complete, @no, @release, @code, @name)
                        """, cancellationToken, ("content", content.Id), ("complete", content.Complete), ("no", item.ItemNo), ("release", item.Release),
                        ("code", item.TestCode), ("name", item.TestName));
                }
            }

            foreach (var version in versionList.Where(v => v.Order == order.Id))
            {
                await Exec("""
                    INSERT INTO orders.lab_order_version (id, tenant_id, lab_order_id, patient_id, version_number, supersedes_version_id, correction_reason, content_id,
                        content_complete, author, finalized_by, finalized_at, finalized_from_revision, finalize_request_id, patient_demographics_version)
                    VALUES (@id, @tenant, @order, @patient, @number, NULL, NULL, @content, @complete, @author, @by, @at, @revision, @request, @demographics)
                    """, cancellationToken, ("id", version.Id.Value), ("order", order.Id.Value), ("patient", order.Patient.Value), ("number", version.Number),
                    ("content", version.Content), ("complete", contents[version.Content].Complete), ("author", version.Author.Value), ("by", version.FinalizedBy.Value),
                    ("at", version.FinalizedAt), ("revision", version.FromRevision), ("request", version.RequestId), ("demographics", version.Demographics));
            }

            foreach (var draft in drafts.Where(d => d.Order == order.Id))
            {
                await Exec("""
                    INSERT INTO orders.lab_order_draft (tenant_id, lab_order_id, version_number, patient_id, author, content_id, revision, last_drafted_at,
                        finalized_version_id, discarded_at, discarded_by)
                    VALUES (@tenant, @order, @number, @patient, @author, @content, @revision, @drafted, @finalized, @discardedAt, @discardedBy)
                    """, cancellationToken, ("order", order.Id.Value), ("number", draft.Number), ("patient", order.Patient.Value), ("author", draft.Author.Value),
                    ("content", draft.Content), ("revision", draft.Revision), ("drafted", draft.LastDraftedAt), ("finalized", draft.Finalized?.Value),
                    ("discardedAt", draft.DiscardedAt), ("discardedBy", draft.DiscardedBy?.Value));
            }
        }

        // 2の2. 依頼番号（小さい順）→ 連番（specimen-collection.md 8節。指示の取消より前）。古い版の書き出しで今付けた番号の日時は、取り込みの時刻（移行と同じ）。
        foreach (var number in numbers)
        {
            await Exec("""
                INSERT INTO orders.lab_order_number (tenant_id, lab_order_id, number, issued_at) VALUES (@tenant, @order, @number, coalesce(@at::timestamptz, now()))
                """, cancellationToken, ("order", number.Order.Value), ("number", number.Number.Value), ("at", number.IssuedAt));
        }

        if (numbers.Count > 0)
        {
            await Exec("INSERT INTO orders.lab_order_number_counter (tenant_id, last_body) VALUES (@tenant, @last)", cancellationToken, ("last", (long)numbers.Count));
        }

        // 3. 検査会社 → 取り込み → 報告 → 値 → 報告ごとに拒んだ取り込みと拒んだ訂正の報告 → 「結び付け n → 確認 → 対応 → 取消 → 結び付け n+1」。
        foreach (var source in sources.Values)
        {
            await Exec("""
                INSERT INTO orders.lab_result_source (tenant_id, id, code, name, format, active, updated_at, updated_by)
                VALUES (@tenant, @id, @code, @name, @format, @active, @at, @by)
                """, cancellationToken, ("id", source.Id), ("code", source.Code), ("name", source.Name), ("format", source.Format), ("active", source.Active),
                ("at", source.UpdatedAt), ("by", source.UpdatedBy.Value));
        }

        foreach (var import in imports.Values)
        {
            await Exec("""
                INSERT INTO orders.lab_result_import (tenant_id, id, source_id, file_sha256, file_size, file_name, sender_batch_id, file_created_at, result_row_count,
                    report_count, new_report_count, linked_count, unmatched_count, duplicate_report_count, imported_by, imported_at, request_id, corrected_report_count)
                VALUES (@tenant, @id, @source, @sha, @size, @name, @batch, @created, @rows, @reports, @new, @linked, @unmatched, @duplicate, @by, @at, @request, @corrected)
                """, cancellationToken, ("id", import.Id), ("source", import.Source), ("sha", import.FileSha256), ("size", import.FileSize), ("name", import.FileName),
                ("batch", import.SenderBatchId), ("created", import.FileCreatedAt), ("rows", import.ResultRowCount), ("reports", import.ReportCount),
                ("new", import.NewReportCount), ("linked", import.LinkedCount), ("unmatched", import.UnmatchedCount), ("duplicate", import.DuplicateReportCount),
                ("by", import.ImportedBy.Value), ("at", import.ImportedAt), ("request", import.RequestId), ("corrected", import.CorrectedReportCount));
        }

        foreach (var report in reportList)
        {
            await Exec("""
                INSERT INTO orders.lab_report (tenant_id, id, source_id, accession_no, import_id, order_ref_text, patient_number_text, subject_name, subject_name_kana,
                    subject_birth_date, subject_sex, collected_on, reported_on, content_sha256, initial_outcome, unmatched_reason)
                VALUES (@tenant, @id, @source, @accession, @import, @orderRef, @number, @name, @kana, @birth, @sex, @collected, @reported, @sha, @outcome, @reason)
                """, cancellationToken, ("id", report.Id), ("source", report.Source), ("accession", report.AccessionNo), ("import", report.Import),
                ("orderRef", report.OrderRefText), ("number", report.PatientNumberText), ("name", report.SubjectName), ("kana", report.SubjectNameKana),
                ("birth", report.BirthDate), ("sex", report.Sex), ("collected", report.CollectedOn), ("reported", report.ReportedOn), ("sha", report.ContentSha256),
                ("outcome", report.InitialOutcome), ("reason", report.UnmatchedReason));
        }

        // 訂正は報告ごとに番号の順（DB のトリガーが n-1 を求める）。値は版の順（版 n は n-1 の後。訂正から来た値は訂正の後）。
        foreach (var correction in corrections.Values.OrderBy(c => c.Report).ThenBy(c => c.RevisionNo))
        {
            await Exec("""
                INSERT INTO orders.lab_report_correction (tenant_id, id, report_id, revision_no, import_id, reported_on, content_sha256, changed_item_count, added_item_count)
                VALUES (@tenant, @id, @report, @revision, @import, @reported, @sha, @changed, @added)
                """, cancellationToken, ("id", correction.Id), ("report", correction.Report), ("revision", correction.RevisionNo), ("import", correction.Import),
                ("reported", correction.ReportedOn), ("sha", correction.ContentSha256), ("changed", correction.ChangedItemCount), ("added", correction.AddedItemCount));
        }

        foreach (var result in results.OrderBy(r => r.VersionNumber))
        {
            await Exec("""
                INSERT INTO orders.lab_result (tenant_id, id, report_id, item_code, item_name, version_number, value_kind, value_text, value_numeric, unit, reference_low,
                    reference_high, reference_text, lab_flag, import_id, correction_id, item_no)
                VALUES (@tenant, @id, @report, @code, @name, @version, @kind, @text, @numeric, @unit, @low, @high, @refText, @flag, @import, @correction, @itemNo)
                """, cancellationToken, ("id", result.Id), ("report", result.Report), ("code", result.ItemCode), ("name", result.ItemName),
                ("version", result.VersionNumber), ("kind", result.ValueKind), ("text", result.ValueText), ("numeric", result.ValueNumeric), ("unit", result.Unit),
                ("low", result.ReferenceLow), ("high", result.ReferenceHigh), ("refText", result.ReferenceText), ("flag", result.LabFlag), ("import", result.Import),
                ("correction", result.Correction), ("itemNo", result.ItemNo));
        }

        // 拒んだ取り込みと拒んだ訂正の報告は、結び付けより前に入れる（対応の「取り込めていない訂正の確かめ」が指し、その行は結び付けの取消の前にしか入らない）。
        foreach (var rejection in rejections)
        {
            var row = rejection.Row;
            await Exec("""
                INSERT INTO orders.lab_result_import_rejection (tenant_id, id, code, line_no, field_name, accession_no, file_size, file_sha256, rejected_by, rejected_at)
                VALUES (@tenant, @id, @code, @line, @field, @accession, @size, @sha, @by, @at)
                """, cancellationToken, ("id", rejection.Id), ("code", row.Text("code")), ("line", row.IsNull("lineNo") ? null : row.Number32("lineNo")),
                ("field", row.NullableText("fieldName")), ("accession", row.NullableText("accessionNo")), ("size", row.IsNull("fileSize") ? null : row.Number32("fileSize")),
                ("sha", row.IsNull("fileSha256") ? null : row.Hex("fileSha256")), ("by", rejection.RejectedBy.Value), ("at", rejection.RejectedAt));
        }

        // 拒んだ訂正の報告（拒否の行・報告の後）。
        foreach (var report in rejectionReports)
        {
            await Exec("""
                INSERT INTO orders.lab_result_import_rejection_report (tenant_id, rejection_id, report_id, reason, content_sha256)
                VALUES (@tenant, @rejection, @report, @reason, @sha)
                """, cancellationToken, ("rejection", report.Rejection), ("report", report.Report), ("reason", report.Reason), ("sha", report.ContentSha256));
        }

        foreach (var link in linkList.OrderBy(l => l.Report).ThenBy(l => l.LinkNo))
        {
            await Exec("""
                INSERT INTO orders.lab_result_link (tenant_id, id, report_id, link_no, patient_id, lab_order_id, reviewer_staff_id, method, demographics_version,
                    identity_differ, reason, linked_by, linked_at, request_id)
                VALUES (@tenant, @id, @report, @no, @patient, @order, @reviewer, @method, @demographics, @differ, @reason, @by, @at, @request)
                """, cancellationToken, ("id", link.Id), ("report", link.Report), ("no", link.LinkNo), ("patient", link.Patient.Value), ("order", link.Order?.Value),
                ("reviewer", link.Reviewer.Value), ("method", link.Method), ("demographics", link.Demographics), ("differ", link.IdentityDiffer), ("reason", link.Reason),
                ("by", link.LinkedBy.Value), ("at", link.LinkedAt), ("request", link.RequestId));
            // 確認は結び付けの取消より前に入れる（取り消した結び付けに確認を足すとトリガーが拒む。元の DB でこの順に起きている）。
            foreach (var review in reviews.Values.Where(r => r.Link == link.Id).OrderBy(r => r.ReviewedAt).ThenBy(r => r.Id))
            {
                await Exec("""
                    INSERT INTO orders.lab_result_review (tenant_id, id, link_id, patient_id, report_id, reviewed_by, reviewed_at, item_count, request_id)
                    VALUES (@tenant, @id, @link, @patient, @report, @by, @at, @count, @request)
                    """, cancellationToken, ("id", review.Id), ("link", link.Id), ("patient", review.Patient.Value), ("report", review.Report),
                    ("by", review.ReviewedBy.Value), ("at", review.ReviewedAt), ("count", review.ItemCount), ("request", review.RequestId));
                foreach (var item in reviewItems.Where(i => i.Review == review.Id))
                {
                    await Exec("""
                        INSERT INTO orders.lab_result_review_item (tenant_id, review_id, result_id, report_id) VALUES (@tenant, @review, @result, @report)
                        """, cancellationToken, ("review", review.Id), ("result", item.Result), ("report", item.Report));
                }
            }

            // 対応も結び付けの取消より前に入れる（取り消した結び付けへの指示・記録・確かめをトリガーが拒む）。取消の後の誤記の印と取消の確かめだけは取消の後。
            await InsertFollowUpsBeforeUnlinkAsync(link, followUps, cancellationToken);
            if (unlinks.TryGetValue(link.Id, out var unlink))
            {
                await Exec("""
                    INSERT INTO orders.lab_result_unlink (tenant_id, link_id, report_id, patient_id, reason, unlinked_by, unlinked_at, request_id)
                    VALUES (@tenant, @link, @report, @patient, @reason, @by, @at, @request)
                    """, cancellationToken, ("link", link.Id), ("report", unlink.Report), ("patient", unlink.Patient.Value), ("reason", unlink.Reason),
                    ("by", unlink.UnlinkedBy.Value), ("at", unlink.UnlinkedAt), ("request", unlink.RequestId));
                await InsertFollowUpsAfterUnlinkAsync(link, followUps, cancellationToken);
                foreach (var ack in unlinkAcks.Where(a => a.Link == link.Id))
                {
                    await Exec("""
                        INSERT INTO orders.lab_result_unlink_ack (tenant_id, link_id, staff_id, patient_id, acked_at, request_id)
                        VALUES (@tenant, @link, @staff, @patient, @at, @request)
                        """, cancellationToken, ("link", link.Id), ("staff", ack.Staff.Value), ("patient", ack.Patient.Value), ("at", ack.AckedAt),
                        ("request", ack.RequestId));
                }
            }
        }

        // 取り込めていない訂正の既読（拒んだ訂正の報告・結び付けの後）。
        foreach (var ack in blockedAcks)
        {
            await Exec("""
                INSERT INTO orders.lab_result_blocked_correction_ack (tenant_id, rejection_id, report_id, staff_id, link_id, patient_id, acked_at, request_id)
                VALUES (@tenant, @rejection, @report, @staff, @link, @patient, @at, @request)
                """, cancellationToken, ("rejection", ack.Rejection), ("report", ack.Report), ("staff", ack.Staff.Value), ("link", ack.Link),
                ("patient", ack.Patient.Value), ("at", ack.AckedAt), ("request", ack.RequestId));
        }

        // 4. 最後に指示の取消（結び付けは取消のない指示にだけ作れ、取消は生きている結び付けがあると拒まれる。元の DB でこの順に起きている）。
        foreach (var cancellation in cancellations.Values)
        {
            var order = orders[cancellation.Order];
            await Exec("""
                INSERT INTO orders.lab_order_cancellation (tenant_id, lab_order_id, patient_id, author, cancelled_version_id, cancelled_version_number, cause, reason,
                    cancelled_by, cancelled_at, cancel_request_id)
                VALUES (@tenant, @order, @patient, @author, @version, @number, @cause, @reason, @by, @at, @request)
                """, cancellationToken, ("order", order.Id.Value), ("patient", order.Patient.Value), ("author", cancellation.Author.Value),
                ("version", cancellation.Version.Value), ("number", cancellation.VersionNumber), ("cause", cancellation.Cause), ("reason", cancellation.Reason),
                ("by", cancellation.CancelledBy.Value), ("at", cancellation.CancelledAt), ("request", cancellation.RequestId));
        }
    }

    /// <summary>
    /// 依頼番号と連番の行を読み、8節の規則を確かめる：検査用の数字と範囲、医療機関の中で重ならない、指示があり確定した版がある、確定した指示に必ず番号がある、
    /// 本体が1から欠けずに続き、連番がその最大（行の数）と同じ。連番に上限を置く形は採らない（上限ちょうどを受けた後の確定が、次の取り込みで拒まれるため）。
    /// 番号の小さい順に返す。
    /// </summary>
    private static List<LbNumberIn> ReadOrderNumbers(IPortableReader reader, Dictionary<LabOrderId, LbOrderIn> orders, List<LbVersionIn> versions)
    {
        var finalized = versions.Select(v => v.Order).ToHashSet();
        var numbered = new HashSet<LabOrderId>();
        var seen = new HashSet<LabOrderNumber>();
        var rows = new List<(PortableRow Row, LbNumberIn Number)>();
        foreach (var row in reader.Rows(LabNumber))
        {
            var order = row.Id<LabOrderId>("labOrderId");
            if (!orders.ContainsKey(order))
            {
                throw row.Violation("labOrderId", "reference.missing");
            }

            if (!finalized.Contains(order))
            {
                throw row.Violation("labOrderId", OrdersPortability.LabOrderNumberNotFinalizedRule);
            }

            if (!numbered.Add(order))
            {
                throw row.Violation("labOrderId", "value.duplicate");
            }

            if (!LabOrderNumber.TryFromValue(row.Number("number"), out var number))
            {
                throw row.Violation("number", "value.invalid");
            }

            if (!seen.Add(number))
            {
                throw row.Violation("number", "value.duplicate");
            }

            rows.Add((row, new LbNumberIn(order, number, row.Timestamp("issuedAt"))));
        }

        if (versions.FirstOrDefault(v => !numbered.Contains(v.Order)) is { } missing)
        {
            throw missing.Row.Violation("labOrderId", OrdersPortability.LabOrderNumberMissingRule);
        }

        // 本体はどれも1以上で重ならないので、行の数を超えるものがなければ 1..n が欠けずにそろっている。
        foreach (var (row, number) in rows)
        {
            if (number.Number.Body > rows.Count)
            {
                throw row.Violation("number", OrdersPortability.LabOrderNumberSequenceBrokenRule);
            }
        }

        var counters = reader.Rows(LabNumberCounter).ToList();
        if (counters.Count > 1)
        {
            throw counters[1].Violation("lastBody", "value.duplicate");
        }

        if (counters.Count == 1 && (rows.Count == 0 || counters[0].Number("lastBody") != rows.Count))
        {
            throw counters[0].Violation("lastBody", OrdersPortability.LabOrderNumberCounterMismatchRule);
        }

        if (counters.Count == 0 && rows.Count > 0)
        {
            throw rows[^1].Row.Violation("number", OrdersPortability.LabOrderNumberCounterMismatchRule);
        }

        return rows.Select(r => r.Number).OrderBy(n => n.Number.Value).ToList();
    }

    /// <summary>
    /// 番号のない古い版（版40以下）の書き出しに、移行（20270102100000_LabOrderNumbers）と同じ決まりで番号を付ける：確定した版のある指示（取消したものを含む）に、
    /// 最初の確定の順、同じ時刻なら指示の ID の順（DB の uuid の順と同じ、16進の文字の順）。版は指示ごとに1つなので、その確定の時刻を使う。
    /// </summary>
    private static List<LbNumberIn> AssignOrderNumbers(List<LbVersionIn> versions) =>
        versions.OrderBy(v => v.FinalizedAt).ThenBy(v => v.Order.Value.ToString("D"), StringComparer.Ordinal)
            .Select((v, i) => new LbNumberIn(v.Order, LabOrderNumber.FromBody(i + 1), null)).ToList();

    /// <summary>報告の行を型に読み、(V) の値の形（結果のファイルの欄の決まりと同じ関数。「取り込む日以前」は当てない）と、ファイルの中の参照を確かめる。</summary>
    private static LbReportIn ReadReport(PortableRow row, Dictionary<Guid, LbSourceIn> sources, Dictionary<Guid, LbImportIn> imports)
    {
        var sourceId = row.Uuid("sourceId");
        if (!sources.ContainsKey(sourceId))
        {
            throw row.Violation("sourceId", "reference.missing");
        }

        var importId = row.Uuid("importId");
        if (!imports.ContainsKey(importId))
        {
            throw row.Violation("importId", "reference.missing");
        }

        var accession = row.Text("accessionNo");
        if (!LabResultFieldRules.IsAccessionNo(accession))
        {
            throw row.Violation("accessionNo", "value.invalid");
        }

        // ファイルで空の欄は null で持つので、空の文字は拒む（20.5 の (V)）。
        var orderRef = FieldText(row, "orderRefText", 64, nullable: true);
        var patientNumber = FieldText(row, "patientNumberText", 20, nullable: true);
        var name = FieldText(row, "subjectName", 100, nullable: true);
        var kana = FieldText(row, "subjectNameKana", 100, nullable: false)!;
        var birth = row.Date("subjectBirthDate");
        if (birth < LabResultFieldRules.MinBirthDate)
        {
            throw row.Violation("subjectBirthDate", "value.invalid");
        }

        var sex = row.Text("subjectSex");
        if (sex is not ("M" or "F" or "U"))
        {
            throw row.Violation("subjectSex", "value.invalid");
        }

        var collected = row.Date("collectedOn");
        var reported = row.Date("reportedOn");
        if (collected < birth || collected > reported)
        {
            throw row.Violation("collectedOn", "value.invalid");
        }

        var sha = row.Hex("contentSha256");
        if (sha.Length != 32)
        {
            throw row.Violation("contentSha256", "value.invalid");
        }

        var outcome = row.Text("initialOutcome");
        var reason = row.NullableText("unmatchedReason");
        if (outcome is not ("linked" or "unmatched"))
        {
            throw row.Violation("initialOutcome", "value.invalid");
        }

        if ((outcome == "unmatched") != (reason is not null) || (reason is not null && !UnmatchedReasons.Contains(reason, StringComparer.Ordinal)))
        {
            throw row.Violation("unmatchedReason", "value.invalid");
        }

        return new LbReportIn(row, row.Uuid("id"), sourceId, accession, importId, orderRef, patientNumber, name, kana, birth, sex, collected, reported, sha, outcome, reason);
    }

    /// <summary>値の行を型に読み、(V) の値の形を確かめ、値の数を届いた文字から部品の変換で作る（20.4。数は書き出さない。HZ-529）。</summary>
    private static LbResultIn ReadResult(PortableRow row, Dictionary<Guid, LbReportIn> reports, Dictionary<Guid, LbImportIn> imports,
        Dictionary<Guid, LbCorrectionIn> corrections, bool withItemNo)
    {
        var reportId = row.Uuid("reportId");
        if (!reports.ContainsKey(reportId))
        {
            throw row.Violation("reportId", "reference.missing");
        }

        var importId = row.Uuid("importId");
        if (!imports.ContainsKey(importId))
        {
            throw row.Violation("importId", "reference.missing");
        }

        var code = row.Text("itemCode");
        if (!LabResultFieldRules.IsItemCode(code))
        {
            throw row.Violation("itemCode", "value.invalid");
        }

        var name = FieldText(row, "itemName", 60, nullable: false)!;
        var version = row.Number16("versionNumber");
        if (version < 1)
        {
            throw row.Violation("versionNumber", "value.out_of_range");
        }

        var kind = row.Text("valueKind");
        var text = row.Text("valueText");
        decimal? numeric = null;
        switch (kind)
        {
            case "numeric":
                // 4.3 の14 の数の書式に通らない文字から数を作らない（読み取りと同じ1か所の変換）。
                if (!LabResultFieldRules.TryParseNumber(text, out var n))
                {
                    throw row.Violation("valueText", "value.invalid");
                }

                numeric = n;
                break;
            case "text":
                _ = FieldText(row, "valueText", 200, nullable: false);
                break;
            default:
                throw row.Violation("valueKind", "value.invalid");
        }

        var unit = FieldText(row, "unit", 20, nullable: false, allowEmpty: true)!;
        var low = ReferenceNumber(row, "referenceLow");
        var high = ReferenceNumber(row, "referenceHigh");
        if (low is { } lo && high is { } hi && lo > hi)
        {
            throw row.Violation("referenceHigh", "value.invalid");
        }

        var referenceText = FieldText(row, "referenceText", 60, nullable: false, allowEmpty: true)!;
        var flag = row.Text("labFlag");
        if (!LabFlags.Contains(flag, StringComparer.Ordinal))
        {
            throw row.Violation("labFlag", "value.invalid");
        }

        // 訂正から来た値は、同じ報告の訂正を指す（DB の複合の外部キーと同じ。版17以下には項目がなく、改訂1の値として読む）。
        var correction = row.NullableUuid("correctionId");
        if (correction is { } c && (!corrections.TryGetValue(c, out var found) || found.Report != reportId))
        {
            throw row.Violation("correctionId", "reference.missing");
        }

        // 項目の順（5.3）。版18から。版17以下には項目がなく、読み終えた後に報告ごとに符号の序数の順で付ける（0 は「まだ付けていない」）。
        short itemNo = 0;
        if (withItemNo)
        {
            itemNo = row.Number16("itemNo");
            if (itemNo < 1)
            {
                throw row.Violation("itemNo", "value.invalid");
            }
        }

        return new LbResultIn(row, row.Uuid("id"), reportId, code, name, version, kind, text, numeric, unit, low, high, referenceText, flag, importId, correction, itemNo);
    }

    /// <summary>結果のファイルの欄として届きうる文字（4.1 の文字の決まり）で、長さが上限以内。null は nullable のときだけ。空の文字は allowEmpty のときだけ。</summary>
    private static string? FieldText(PortableRow row, string field, int maxLength, bool nullable, bool allowEmpty = false)
    {
        string? value;
        try
        {
            value = row.NullableText(field);
        }
        catch (PortableImportException ex) when (ex.Rule == "value.not_text")
        {
            throw row.Violation(field, "value.invalid");
        }

        if (value is null)
        {
            return nullable ? null : throw row.Violation(field, "value.required");
        }

        var length = LabResultFieldRules.CharacterCount(value);
        if ((length == 0 && !allowEmpty) || length > maxLength || !LabResultFieldRules.IsFieldText(value))
        {
            throw row.Violation(field, "value.invalid");
        }

        return value;
    }

    /// <summary>
    /// 基準範囲（numeric(15,6)）。小数点以下6桁の10進の文字列で、整数の部分が 4.3 の14 の範囲（9桁まで）。JSON の数は受けない（値の桁がずれる誤りを書き出しの経路で起こさない。20.4）。
    /// </summary>
    private static decimal? ReferenceNumber(PortableRow row, string field)
    {
        string? text;
        try
        {
            text = row.NullableText(field);
        }
        catch (PortableImportException ex) when (ex.Rule == "value.not_text")
        {
            throw row.Violation(field, "value.invalid");
        }

        if (text is null)
        {
            return null;
        }

        var dot = text.IndexOf('.', StringComparison.Ordinal);
        if (dot < 0 || text.Length - dot - 1 != 6 || !LabResultFieldRules.TryParseNumber(text, out var value))
        {
            throw row.Violation(field, "value.invalid");
        }

        return value;
    }

    /// <summary>取り込み先に 4b で読み込んだ検査マスタの行（取り込む医療機関の中だけ）。</summary>
    private async Task<Dictionary<(Guid Release, string Code), (string Name, bool Available)>> LabTestRowsAsync(CancellationToken cancellationToken)
    {
        var tests = new Dictionary<(Guid, string), (string, bool)>();
        await using var command = PortableSql.Command(unitOfWork, tenantContext, "SELECT release_id, code, name, available FROM orders.lab_test WHERE tenant_id = @tenant");
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            tests[(reader.GetGuid(0), reader.GetString(1))] = (reader.GetString(2), reader.GetBoolean(3));
        }

        return tests;
    }
}
