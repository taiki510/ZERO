using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Modules.Access;
using Zero.Modules.Reception;

namespace Zero.Modules.Orders;

/// <summary>
/// 検査結果への対応の7表（docs/specs/lab-result-followups.md 12節、tenant-export.md 26節、#949）。書き出しと、取り込みの読み・確かめ・入れる処理。
/// 取り込みは検査の取り込み（<see cref="ImportLabAsync"/>）の中で呼ぶ：対応の表のトリガー（5節）は、取り消した結び付けへの指示・記録・確かめと、生きている完了の
/// 重なりを拒むので、結び付けごとに「結び付け → 確認 → 対応 → 取消 → 取消の後の印と確かめ」の順でしか入らない。
/// 確かめは、行を読むときの形・ファイルの中の参照（<see cref="ReadFollowUps"/>）と、受付・職員・状態の構造（<see cref="CheckFollowUpsAsync"/>）に分ける。どれも書く前に行う。
/// 拒む理由には、ファイル・行の番号・項目・規則の符号だけを出し、値（患者・メモ・理由・ID）は出さない（tenant-export.md 20.8）。
/// </summary>
internal sealed partial class OrdersPortableSection
{
    private const int FollowUpSince = OrdersPortability.LabFollowUpSinceFormatVersion;

    internal static readonly PortableItemType FollowUpKind = new("orders.lab_followup_kind", "orders/lab_followup_kind.ndjson",
        ["id", "code", "name", "handling", "assigneeRole", "active", "displayOrder", "updatedAt", "updatedBy"], SinceFormatVersion: FollowUpSince);

    internal static readonly PortableItemType FollowUp = new("orders.lab_followup", "orders/lab_followup.ndjson",
        ["id", "reportId", "linkId", "patientId", "reviewId", "kindId", "memo", "instructedBy", "instructedAt", "requestId"], SinceFormatVersion: FollowUpSince);

    internal static readonly PortableItemType FollowUpAction = new("orders.lab_followup_action", "orders/lab_followup_action.ndjson",
    [
        "id", "followupId", "patientId", "entryKind", "occurredAt", "method", "result", "encounterId", "note", "retractsActionId", "afterUnlink", "recordedBy", "recordedAt",
        "requestId",
    ], SinceFormatVersion: FollowUpSince);

    internal static readonly PortableItemType FollowUpWithdrawal = new("orders.lab_followup_withdrawal", "orders/lab_followup_withdrawal.ndjson",
        ["followupId", "patientId", "reason", "withdrawnBy", "withdrawnAt", "requestId"], SinceFormatVersion: FollowUpSince);

    internal static readonly PortableItemType FollowUpCorrectionAck = new("orders.lab_followup_correction_ack", "orders/lab_followup_correction_ack.ndjson",
        ["followupId", "correctionId", "reportId", "patientId", "ackedBy", "ackedAt", "requestId"], SinceFormatVersion: FollowUpSince);

    internal static readonly PortableItemType FollowUpUnlinkAck = new("orders.lab_followup_unlink_ack", "orders/lab_followup_unlink_ack.ndjson",
        ["followupId", "linkId", "patientId", "note", "ackedBy", "ackedAt", "requestId"], SinceFormatVersion: FollowUpSince);

    internal static readonly PortableItemType FollowUpBlockedAck = new("orders.lab_followup_blocked_ack", "orders/lab_followup_blocked_ack.ndjson",
        ["followupId", "rejectionId", "reportId", "patientId", "ackedBy", "ackedAt", "requestId"], SinceFormatVersion: FollowUpSince);

    /// <summary>指示・確かめの報告か結び付けが、指す結び付け・指示のものと違う。</summary>
    internal const string FollowUpLinkMismatchRule = "orders.lab_followup_link_mismatch";

    /// <summary>根拠の確認が、指示の結び付けの確認でない。</summary>
    internal const string FollowUpReviewLinkMismatchRule = "orders.lab_followup_review_link_mismatch";

    /// <summary>誤記の印が、誤記の印を指す。</summary>
    internal const string FollowUpRetractionOfRetractionRule = "orders.lab_followup_retraction_of_retraction";

    /// <summary>1つの指示に、生きている完了が2つ以上ある（取消の後の誤記の印が付いた完了は、取消の時点では生きていたので数える）。</summary>
    internal const string FollowUpMultipleLiveCompletionsRule = "orders.lab_followup_multiple_live_completions";

    /// <summary>取り下げた指示に、生きている完了がある（数え方は上と同じ）。</summary>
    internal const string FollowUpWithdrawnWithLiveCompletionRule = "orders.lab_followup_withdrawn_with_live_completion";

    /// <summary>取消の後の誤記の印なのに、指示の結び付けに取消がない。</summary>
    internal const string FollowUpAfterUnlinkMismatchRule = "orders.lab_followup_after_unlink_mismatch";

    /// <summary>訂正・取り込めていない訂正の確かめが、その訂正が届く前に取り消された結び付けの指示を指す。</summary>
    internal const string FollowUpAckOnUnlinkedRule = "orders.lab_followup_ack_on_unlinked";

    /// <summary>同じ結び付け・同じ種類に、一度も閉じていない（完了も取り下げもない）指示が2つ以上ある。</summary>
    internal const string FollowUpMultipleOpenRule = "orders.lab_followup_multiple_open";

    /// <summary>受診時に説明した日（日本の日付）が、受付の診療日と違う。</summary>
    internal const string FollowUpNotOnVisitDayRule = "orders.lab_followup_not_on_visit_day";

    // ---- 書き出し ----

    private async Task ExportFollowUpsAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        await Write(writer, FollowUpKind, """
            SELECT id, code, name, handling, assignee_role, active, display_order, updated_at, updated_by
            FROM orders.lab_followup_kind WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, FollowUp, """
            SELECT id, report_id, link_id, patient_id, review_id, kind_id, memo, instructed_by, instructed_at, request_id
            FROM orders.lab_followup WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, FollowUpAction, """
            SELECT id, followup_id, patient_id, entry_kind, occurred_at, method, result, encounter_id, note, retracts_action_id, after_unlink, recorded_by, recorded_at,
                   request_id
            FROM orders.lab_followup_action WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, FollowUpWithdrawal, """
            SELECT followup_id, patient_id, reason, withdrawn_by, withdrawn_at, request_id
            FROM orders.lab_followup_withdrawal WHERE tenant_id = @tenant ORDER BY followup_id
            """, cancellationToken);
        await Write(writer, FollowUpCorrectionAck, """
            SELECT followup_id, correction_id, report_id, patient_id, acked_by, acked_at, request_id
            FROM orders.lab_followup_correction_ack WHERE tenant_id = @tenant ORDER BY followup_id, correction_id
            """, cancellationToken);
        await Write(writer, FollowUpUnlinkAck, """
            SELECT followup_id, link_id, patient_id, note, acked_by, acked_at, request_id
            FROM orders.lab_followup_unlink_ack WHERE tenant_id = @tenant ORDER BY followup_id
            """, cancellationToken);
        await Write(writer, FollowUpBlockedAck, """
            SELECT followup_id, rejection_id, report_id, patient_id, acked_by, acked_at, request_id
            FROM orders.lab_followup_blocked_ack WHERE tenant_id = @tenant ORDER BY followup_id, rejection_id
            """, cancellationToken);
    }

    // ---- 取り込み：行を型に読む（形の誤り、値の形、ファイルの中の参照） ----

    private sealed record FuKindIn(PortableRow Row, Guid Id, string Code, string Name, string Handling, string AssigneeRole, bool Active, short DisplayOrder, DateTime UpdatedAt,
        StaffId UpdatedBy);

    private sealed record FuIn(PortableRow Row, Guid Id, LbLinkIn Link, Guid Review, FuKindIn Kind, string? Memo, StaffId InstructedBy, DateTime InstructedAt, Guid RequestId)
    {
        public PatientId Patient => Link.Patient; // 行の患者・報告は、読むときに結び付けと同じと確かめてある

        public Guid Report => Link.Report;
    }

    private sealed record FuActionIn(PortableRow Row, Guid Id, FuIn FollowUp, string EntryKind, DateTime? OccurredAt, string? Method, string? Result, EncounterId? Encounter,
        string? Note, Guid? Retracts, bool? AfterUnlink, StaffId RecordedBy, DateTime RecordedAt, Guid RequestId)
    {
        public bool ExplainedAtVisit => EntryKind == "completion" && Method == LabFollowUpRules.ExplainedAtVisitMethod;
    }

    private sealed record FuWithdrawalIn(PortableRow Row, FuIn FollowUp, string Reason, StaffId WithdrawnBy, DateTime WithdrawnAt, Guid RequestId);

    private sealed record FuCorrectionAckIn(PortableRow Row, FuIn FollowUp, LbCorrectionIn Correction, StaffId AckedBy, DateTime AckedAt, Guid RequestId);

    private sealed record FuUnlinkAckIn(PortableRow Row, FuIn FollowUp, string? Note, StaffId AckedBy, DateTime AckedAt, Guid RequestId);

    private sealed record FuBlockedAckIn(PortableRow Row, FuIn FollowUp, LbRejectionIn Rejection, StaffId AckedBy, DateTime AckedAt, Guid RequestId);

    private sealed class FollowUpRows
    {
        public List<FuKindIn> Kinds { get; } = [];

        public List<FuIn> FollowUps { get; } = [];

        public List<FuActionIn> Actions { get; } = [];

        public List<FuWithdrawalIn> Withdrawals { get; } = [];

        public List<FuCorrectionAckIn> CorrectionAcks { get; } = [];

        public List<FuUnlinkAckIn> UnlinkAcks { get; } = [];

        public List<FuBlockedAckIn> BlockedAcks { get; } = [];

        /// <summary>記録の ID ごとの、その記録を打ち消した誤記の印。</summary>
        public Dictionary<Guid, FuActionIn> RetractionOf { get; } = [];

        /// <summary>取消の時点（取消がなければ今）で生きていた完了か：取消の前の誤記の印がない完了。</summary>
        public bool WasLive(FuActionIn action) =>
            action.EntryKind == "completion" && !(RetractionOf.TryGetValue(action.Id, out var retraction) && retraction.AfterUnlink == false);
    }

    private static FollowUpRows ReadFollowUps(IPortableReader reader, Dictionary<Guid, LbLinkIn> links, Dictionary<Guid, LbUnlinkIn> unlinks, Dictionary<Guid, LbReviewIn> reviews,
        Dictionary<Guid, LbCorrectionIn> corrections, List<LbRejectionIn> rejections, List<LbRejectionReportIn> rejectionReports)
    {
        var rows = new FollowUpRows();
        ReadFollowUpKinds(reader, rows);
        var kinds = rows.Kinds.ToDictionary(k => k.Id);

        // 指示（5.2）。患者・報告は結び付けのもの、根拠の確認は同じ結び付けのもの（DB の複合の外部キーでも止まる。行の番号つきで先に確かめる）。
        var followUps = new Dictionary<Guid, FuIn>();
        var requests = new HashSet<(StaffId, Guid)>();
        foreach (var row in reader.Rows(FollowUp))
        {
            if (!links.TryGetValue(row.Uuid("linkId"), out var link))
            {
                throw row.Violation("linkId", "reference.missing");
            }

            if (row.Id<PatientId>("patientId") != link.Patient)
            {
                throw row.Violation("patientId", "reference.patient_mismatch");
            }

            if (row.Uuid("reportId") != link.Report)
            {
                throw row.Violation("reportId", FollowUpLinkMismatchRule);
            }

            var reviewId = row.Uuid("reviewId");
            if (!reviews.TryGetValue(reviewId, out var review))
            {
                throw row.Violation("reviewId", "reference.missing");
            }

            if (review.Link != link.Id)
            {
                throw row.Violation("reviewId", FollowUpReviewLinkMismatchRule);
            }

            if (!kinds.TryGetValue(row.Uuid("kindId"), out var kind))
            {
                throw row.Violation("kindId", "reference.missing");
            }

            var followUp = new FuIn(row, row.Uuid("id"), link, reviewId, kind, FollowUpText(row, "memo"), row.Id<StaffId>("instructedBy"), row.Timestamp("instructedAt"),
                row.Uuid("requestId"));
            if (!followUps.TryAdd(followUp.Id, followUp))
            {
                throw row.Violation("id", "value.duplicate");
            }

            UniqueRequest(requests, row, followUp.InstructedBy, followUp.RequestId);
            rows.FollowUps.Add(followUp);
        }

        // 子の行の指示（書き出しの中の指示で、患者が指示の患者と同じ）。
        FuIn FollowUpOf(PortableRow row)
        {
            if (!followUps.TryGetValue(row.Uuid("followupId"), out var followUp))
            {
                throw row.Violation("followupId", "reference.missing");
            }

            return row.Id<PatientId>("patientId") == followUp.Patient ? followUp : throw row.Violation("patientId", "reference.patient_mismatch");
        }

        ReadFollowUpActions(reader, rows, FollowUpOf);

        // 取り下げ（5.4）。指示ごとに1行。
        requests.Clear();
        var withdrawn = new HashSet<Guid>();
        foreach (var row in reader.Rows(FollowUpWithdrawal))
        {
            var withdrawal = new FuWithdrawalIn(row, FollowUpOf(row), FollowUpText(row, "reason") ?? throw row.Violation("reason", "value.required"),
                row.Id<StaffId>("withdrawnBy"), row.Timestamp("withdrawnAt"), row.Uuid("requestId"));
            if (!withdrawn.Add(withdrawal.FollowUp.Id))
            {
                throw row.Violation("followupId", "value.duplicate");
            }

            UniqueRequest(requests, row, withdrawal.WithdrawnBy, withdrawal.RequestId);
            rows.Withdrawals.Add(withdrawal);
        }

        // 訂正の印の確かめ（5.5）。指示の報告の訂正を指す。
        requests.Clear();
        var acked = new HashSet<(Guid, Guid)>();
        foreach (var row in reader.Rows(FollowUpCorrectionAck))
        {
            var followUp = FollowUpOf(row);
            if (row.Uuid("reportId") != followUp.Report)
            {
                throw row.Violation("reportId", FollowUpLinkMismatchRule);
            }

            if (!corrections.TryGetValue(row.Uuid("correctionId"), out var correction) || correction.Report != followUp.Report)
            {
                throw row.Violation("correctionId", "reference.missing");
            }

            var ack = new FuCorrectionAckIn(row, followUp, correction, row.Id<StaffId>("ackedBy"), row.Timestamp("ackedAt"), row.Uuid("requestId"));
            if (!acked.Add((followUp.Id, correction.Id)))
            {
                throw row.Violation("correctionId", "value.duplicate");
            }

            UniqueRequest(requests, row, ack.AckedBy, ack.RequestId);
            rows.CorrectionAcks.Add(ack);
        }

        // 取消の知らせの確かめ（5.6）。指示の結び付けの取消を指す。指示ごとに1行。
        requests.Clear();
        var unlinkAcked = new HashSet<Guid>();
        foreach (var row in reader.Rows(FollowUpUnlinkAck))
        {
            var followUp = FollowUpOf(row);
            if (row.Uuid("linkId") != followUp.Link.Id)
            {
                throw row.Violation("linkId", FollowUpLinkMismatchRule);
            }

            if (!unlinks.ContainsKey(followUp.Link.Id))
            {
                throw row.Violation("linkId", "reference.missing");
            }

            var ack = new FuUnlinkAckIn(row, followUp, FollowUpText(row, "note"), row.Id<StaffId>("ackedBy"), row.Timestamp("ackedAt"), row.Uuid("requestId"));
            if (!unlinkAcked.Add(followUp.Id))
            {
                throw row.Violation("followupId", "value.duplicate");
            }

            UniqueRequest(requests, row, ack.AckedBy, ack.RequestId);
            rows.UnlinkAcks.Add(ack);
        }

        // 取り込めていない訂正の確かめ（5.7）。指示の報告の、拒んだ訂正の子の行を指す。
        requests.Clear();
        acked.Clear();
        var rejectionsById = rejections.ToDictionary(r => r.Id);
        var rejectionReportKeys = rejectionReports.Select(r => (r.Rejection, r.Report)).ToHashSet();
        foreach (var row in reader.Rows(FollowUpBlockedAck))
        {
            var followUp = FollowUpOf(row);
            if (row.Uuid("reportId") != followUp.Report)
            {
                throw row.Violation("reportId", FollowUpLinkMismatchRule);
            }

            var rejectionId = row.Uuid("rejectionId");
            if (!rejectionReportKeys.Contains((rejectionId, followUp.Report)))
            {
                throw row.Violation("rejectionId", "reference.missing");
            }

            var ack = new FuBlockedAckIn(row, followUp, rejectionsById[rejectionId], row.Id<StaffId>("ackedBy"), row.Timestamp("ackedAt"), row.Uuid("requestId"));
            if (!acked.Add((followUp.Id, rejectionId)))
            {
                throw row.Violation("rejectionId", "value.duplicate");
            }

            UniqueRequest(requests, row, ack.AckedBy, ack.RequestId);
            rows.BlockedAcks.Add(ack);
        }

        return rows;
    }

    /// <summary>種類（5.1）。書式は API の入口と同じ決まり（<see cref="LabFollowUpRules"/>）。符号は医療機関の中で一意。</summary>
    private static void ReadFollowUpKinds(IPortableReader reader, FollowUpRows rows)
    {
        var ids = new HashSet<Guid>();
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in reader.Rows(FollowUpKind))
        {
            var code = row.Text("code");
            if (!LabFollowUpRules.IsValidKindCode(code))
            {
                throw row.Violation("code", "value.invalid");
            }

            var name = PlainText(row, "name") ?? throw row.Violation("name", "value.required");
            if (!LabFollowUpRules.IsValidKindName(name))
            {
                throw row.Violation("name", "value.invalid");
            }

            var handling = row.Text("handling");
            if (handling is not (LabFollowUpRules.ContactHandling or LabFollowUpRules.ExplainAtVisitHandling))
            {
                throw row.Violation("handling", "value.invalid");
            }

            var role = row.Text("assigneeRole");
            if (!LabFollowUpRules.IsValidAssigneeRole(role, handling))
            {
                throw row.Violation("assigneeRole", "value.invalid");
            }

            var displayOrder = row.Number16("displayOrder");
            if (displayOrder < 1)
            {
                throw row.Violation("displayOrder", "value.out_of_range");
            }

            var kind = new FuKindIn(row, row.Uuid("id"), code, name, handling, role, row.Bool("active"), displayOrder, row.Timestamp("updatedAt"), row.Id<StaffId>("updatedBy"));
            if (!ids.Add(kind.Id))
            {
                throw row.Violation("id", "value.duplicate");
            }

            if (!codes.Add(code))
            {
                throw row.Violation("code", "value.duplicate");
            }

            rows.Kinds.Add(kind);
        }
    }

    /// <summary>対応の記録（5.3）。種類ごとの列の組（DB の CHECK と同じ。NULL を当てた行も止める）と、誤記の印が指す行。</summary>
    private static void ReadFollowUpActions(IPortableReader reader, FollowUpRows rows, Func<PortableRow, FuIn> followUpOf)
    {
        var requests = new HashSet<(StaffId, Guid)>();
        var actions = new Dictionary<Guid, FuActionIn>();
        foreach (var row in reader.Rows(FollowUpAction))
        {
            var followUp = followUpOf(row);
            var entryKind = row.Text("entryKind");
            var action = new FuActionIn(row, row.Uuid("id"), followUp, entryKind, row.NullableTimestamp("occurredAt"), row.NullableText("method"), row.NullableText("result"),
                row.NullableId<EncounterId>("encounterId"), FollowUpText(row, "note"), row.NullableUuid("retractsActionId"),
                row.IsNull("afterUnlink") ? null : row.Bool("afterUnlink"), row.Id<StaffId>("recordedBy"), row.Timestamp("recordedAt"), row.Uuid("requestId"));
            if (FollowUpActionShape(action) is var (field, rule))
            {
                throw row.Violation(field, rule);
            }

            // 1行の中の2つの時刻（同じトランザクションで決まる）だけを比べる。別々のトランザクションの記録の時刻どうしは比べない。
            if (action.OccurredAt > action.RecordedAt)
            {
                throw row.Violation("occurredAt", TimeOutOfOrderRule);
            }

            if (!actions.TryAdd(action.Id, action))
            {
                throw row.Violation("id", "value.duplicate");
            }

            UniqueRequest(requests, row, action.RecordedBy, action.RequestId);
            rows.Actions.Add(action);
        }

        // 誤記の印：同じ指示の、誤記の印でない行を指し、1つの行に多くて1つ。
        foreach (var retraction in rows.Actions.Where(a => a.EntryKind == "retraction"))
        {
            if (!actions.TryGetValue(retraction.Retracts!.Value, out var target) || target.FollowUp.Id != retraction.FollowUp.Id)
            {
                throw retraction.Row.Violation("retractsActionId", "reference.missing");
            }

            if (target.EntryKind == "retraction")
            {
                throw retraction.Row.Violation("retractsActionId", FollowUpRetractionOfRetractionRule);
            }

            if (!rows.RetractionOf.TryAdd(target.Id, retraction))
            {
                throw retraction.Row.Violation("retractsActionId", "value.duplicate");
            }
        }
    }

    /// <summary>記録の種類ごとの列の組に反する最初の項目と規則。反していなければ null。</summary>
    private static (string Field, string Rule)? FollowUpActionShape(FuActionIn a)
    {
        const string invalid = "value.invalid";
        const string required = "value.required";
        if (a.EntryKind is not ("attempt" or "completion" or "retraction"))
        {
            return ("entryKind", invalid);
        }

        if (a.EntryKind == "retraction")
        {
            return a.Retracts is null ? ("retractsActionId", required)
                : a.Note is null ? ("note", required)
                : a.AfterUnlink is null ? ("afterUnlink", required)
                : a.OccurredAt is not null ? ("occurredAt", invalid)
                : a.Method is not null ? ("method", invalid)
                : a.Result is not null ? ("result", invalid)
                : a.Encounter is not null ? ("encounterId", invalid)
                : null;
        }

        if (a.OccurredAt is null)
        {
            return ("occurredAt", required);
        }

        if (a.Method is null)
        {
            return ("method", required);
        }

        if (!LabFollowUpRules.Methods.Contains(a.Method) || (a.EntryKind == "attempt" && a.Method == LabFollowUpRules.ExplainedAtVisitMethod))
        {
            return ("method", invalid);
        }

        if (a.EntryKind == "attempt" ? a.Result is null : a.Result is not null)
        {
            return ("result", a.Result is null ? required : invalid);
        }

        if (a.Result is not null && !LabFollowUpRules.Results.Contains(a.Result))
        {
            return ("result", invalid);
        }

        if (a.ExplainedAtVisit != (a.Encounter is not null))
        {
            return ("encounterId", a.Encounter is null ? required : invalid);
        }

        return a.Retracts is not null ? ("retractsActionId", invalid)
            : a.AfterUnlink is not null ? ("afterUnlink", invalid)
            : (a.Method == "other" || a.Result == "other") && a.Note is null ? ("note", required)
            : null;
    }

    /// <summary>二重送信の鍵は、表ごと・職員ごとに1つ（DB の UNIQUE (tenant_id, 職員, request_id)）。</summary>
    private static void UniqueRequest(HashSet<(StaffId, Guid)> seen, PortableRow row, StaffId staff, Guid requestId)
    {
        if (!seen.Add((staff, requestId)))
        {
            throw row.Violation("requestId", "value.duplicate");
        }
    }

    /// <summary>職員が手で入れた任意の文字：null か、入口と同じ判定（<see cref="LabFollowUpRules.IsValidText"/>）を通る文字。</summary>
    private static string? FollowUpText(PortableRow row, string field)
    {
        var text = PlainText(row, field);
        return text is null || LabFollowUpRules.IsValidText(text) ? text : throw row.Violation(field, "value.invalid");
    }

    private static string? PlainText(PortableRow row, string field)
    {
        try
        {
            return row.NullableText(field);
        }
        catch (PortableImportException ex) when (ex.Rule == "value.not_text")
        {
            throw row.Violation(field, "value.invalid");
        }
    }

    // ---- 取り込み：受付・職員・状態の構造の確かめ（何かを書く前） ----

    private async Task CheckFollowUpsAsync(FollowUpRows rows, IReadOnlyCollection<LbLinkIn> links, Dictionary<Guid, LbUnlinkIn> unlinks, Dictionary<Guid, LbImportIn> imports,
        CancellationToken cancellationToken)
    {
        // 受診時に説明の受付：実在し、患者が指示の患者と同じ（HZ-578）。
        var explained = rows.Actions.Where(a => a.ExplainedAtVisit).ToList();
        var encounters = await encounterCheck.GetAsync(explained.Select(a => a.Encounter!.Value).Distinct().ToList(), cancellationToken);
        foreach (var action in explained)
        {
            if (!encounters.TryGetValue(action.Encounter!.Value, out var facts))
            {
                throw action.Row.Violation("encounterId", "reference.missing");
            }

            if (facts.Patient != action.FollowUp.Patient)
            {
                throw action.Row.Violation("encounterId", "reference.patient_mismatch");
            }
        }

        await CheckFollowUpStaffAsync(rows, cancellationToken);

        foreach (var action in rows.Actions.Where(a => a.OccurredAt is not null))
        {
            var occurredAt = new DateTimeOffset(action.OccurredAt!.Value, TimeSpan.Zero);

            // 説明した日は受付の診療日（口が必ず守る。取り消した受付かどうかは見ない：説明を記録した後の受付の取消は、正しい操作でも起きる）。
            if (action.ExplainedAtVisit && !LabFollowUpRules.IsOnVisitDay(occurredAt, encounters[action.Encounter!.Value].ServiceDate))
            {
                throw action.Row.Violation("occurredAt", FollowUpNotOnVisitDayRule);
            }

            // 日時は指示の1日前まで（口は、記録済みの指示の時刻と職員の入れた日時を同じ式で比べているので、正しい書き出しは反しない）。
            if (LabFollowUpRules.IsBeforeInstruction(occurredAt, new DateTimeOffset(action.FollowUp.InstructedAt, TimeSpan.Zero)))
            {
                throw action.Row.Violation("occurredAt", TimeOutOfOrderRule);
            }
        }

        // 取消の後の誤記の印は、取り消した結び付けの指示だけ（構造だけを照らす。false の印が取り消した結び付けにあるのは、取消の前に付けた印）。
        foreach (var retraction in rows.Actions.Where(a => a.AfterUnlink == true && !unlinks.ContainsKey(a.FollowUp.Link.Id)))
        {
            throw retraction.Row.Violation("afterUnlink", FollowUpAfterUnlinkMismatchRule);
        }

        // 生きている完了は指示ごとに多くて1つ。取り下げた指示にはない。
        var live = new HashSet<Guid>();
        foreach (var completion in rows.Actions.Where(rows.WasLive))
        {
            if (!live.Add(completion.FollowUp.Id))
            {
                throw completion.Row.Violation("entryKind", FollowUpMultipleLiveCompletionsRule);
            }
        }

        foreach (var withdrawal in rows.Withdrawals.Where(w => live.Contains(w.FollowUp.Id)))
        {
            throw withdrawal.Row.Violation("followupId", FollowUpWithdrawnWithLiveCompletionRule);
        }

        // 訂正・取り込めていない訂正の確かめは、結び付けが生きている間だけ足せる。確かめた後に結び付けを取り消すのは正しい操作なので、取消の行があることだけでは拒まない。
        // 「次の結び付け」より後に届いた訂正・拒否を確かめた行だけを拒む：正しい操作では 訂正が届く → それを見て確かめる → 取消 → 取消を見て結び付け直す、と、
        // どの間にも前のコミットの結果を読む操作が挟まるので、時刻が逆になることはない（重なりうる別々のトランザクションの時刻の比べではない）。
        var next = links.Where(l => l.LinkNo > 1).ToDictionary(l => (l.Report, l.LinkNo - 1), l => l.LinkedAt);
        void ArrivedWhileLinked(PortableRow row, FuIn followUp, DateTime arrivedAt)
        {
            if (next.TryGetValue((followUp.Report, followUp.Link.LinkNo), out var relinkedAt) && arrivedAt > relinkedAt)
            {
                throw row.Violation("followupId", FollowUpAckOnUnlinkedRule);
            }
        }

        foreach (var ack in rows.CorrectionAcks)
        {
            ArrivedWhileLinked(ack.Row, ack.FollowUp, imports[ack.Correction.Import].ImportedAt);
        }

        foreach (var ack in rows.BlockedAcks)
        {
            ArrivedWhileLinked(ack.Row, ack.FollowUp, ack.Rejection.RejectedAt);
        }

        // 同じ結び付け・同じ種類の新しい指示は、前の指示が閉じて（完了か取り下げの行ができて）からしか出せない。一度も閉じていない指示が2つある並びは、
        // どの順で入れてもトリガー（5.2）に当たるので、先に止める。
        var everClosed = EverClosed(rows);
        var open = new HashSet<(Guid, Guid)>();
        foreach (var followUp in rows.FollowUps.Where(f => !everClosed.Contains(f.Id)))
        {
            if (!open.Add((followUp.Link.Id, followUp.Kind.Id)))
            {
                throw followUp.Row.Violation("kindId", FollowUpMultipleOpenRule);
            }
        }
    }

    /// <summary>一度でも閉じた指示（完了か取り下げの行がある。完了に誤記の印が付いて開き直したものを含む）。</summary>
    private static HashSet<Guid> EverClosed(FollowUpRows rows) =>
        rows.Actions.Where(a => a.EntryKind == "completion").Select(a => a.FollowUp.Id).Concat(rows.Withdrawals.Select(w => w.FollowUp.Id)).ToHashSet();

    /// <summary>職員の実在と時点の職種（7.0 の操作と、確かめの「担当の職種か医師」。6.6 の4・8、6.6a の5、6.7）。</summary>
    private async Task CheckFollowUpStaffAsync(FollowUpRows rows, CancellationToken cancellationToken)
    {
        var uses = new List<(PortableRow Row, string Field, PortableStaffUse Use)>();
        void Staff(PortableRow row, string field, StaffId staff, DateTime at, Operation operation) =>
            uses.Add((row, field, new PortableStaffUse(staff, new DateTimeOffset(at, TimeSpan.Zero), operation)));

        foreach (var kind in rows.Kinds)
        {
            Staff(kind.Row, "updatedBy", kind.UpdatedBy, kind.UpdatedAt, Operation.SettingsUpdate);
        }

        foreach (var followUp in rows.FollowUps)
        {
            Staff(followUp.Row, "instructedBy", followUp.InstructedBy, followUp.InstructedAt, Operation.LabResultConfirm);
        }

        // 受診時に説明の完了と、その誤記の印は医師だけ。ほかの記録は対応の記録の操作（医師・看護師・管理栄養士・医事職員）。
        var explained = rows.Actions.Where(a => a.ExplainedAtVisit).Select(a => a.Id).ToHashSet();
        foreach (var action in rows.Actions)
        {
            var physicianOnly = action.ExplainedAtVisit || (action.Retracts is { } target && explained.Contains(target));
            Staff(action.Row, "recordedBy", action.RecordedBy, action.RecordedAt, physicianOnly ? Operation.LabResultConfirm : Operation.LabResultRespond);
        }

        foreach (var withdrawal in rows.Withdrawals)
        {
            Staff(withdrawal.Row, "withdrawnBy", withdrawal.WithdrawnBy, withdrawal.WithdrawnAt, Operation.LabResultConfirm);
        }

        // 訂正後の値を見たという記録は、値を読める職種だけ（6.6 の8）。
        foreach (var ack in rows.CorrectionAcks)
        {
            Staff(ack.Row, "ackedBy", ack.AckedBy, ack.AckedAt, Operation.LabResultRespond);
            Staff(ack.Row, "ackedBy", ack.AckedBy, ack.AckedAt, Operation.RecordHistoryRead);
        }

        foreach (var ack in rows.UnlinkAcks)
        {
            Staff(ack.Row, "ackedBy", ack.AckedBy, ack.AckedAt, Operation.LabResultRespond);
        }

        foreach (var ack in rows.BlockedAcks)
        {
            Staff(ack.Row, "ackedBy", ack.AckedBy, ack.AckedAt, Operation.LabResultRespond);
        }

        await staffCheck.RequireAllAsync(uses, cancellationToken);

        // 担当の職種（種類の assignee_role）か医師か。種類の担当の職種は変えられない（5.1）ので、書き出しの種類の行で決まる。
        var assignees = rows.CorrectionAcks.Select(a => (a.Row, a.FollowUp, a.AckedBy, a.AckedAt, Correction: true))
            .Concat(rows.UnlinkAcks.Select(a => (a.Row, a.FollowUp, a.AckedBy, a.AckedAt, Correction: false)))
            .Concat(rows.BlockedAcks.Select(a => (a.Row, a.FollowUp, a.AckedBy, a.AckedAt, Correction: false))).ToList();
        var roles = await staffCheck.RolesAtAsync(assignees.Select(a => (a.AckedBy, new DateTimeOffset(a.AckedAt, TimeSpan.Zero))).ToList(), cancellationToken);
        for (var i = 0; i < assignees.Count; i++)
        {
            var assignee = assignees[i].FollowUp.Kind.AssigneeRole;
            if (!(assignees[i].Correction ? LabFollowUpRules.MayAckCorrection(roles[i], assignee) : LabFollowUpRules.IsAssigneeOrPhysician(roles[i], assignee)))
            {
                throw assignees[i].Row.Violation("ackedBy", "role.not_held_at_time");
            }
        }
    }

    // ---- 取り込み：入れる ----

    private async Task InsertFollowUpKindsAsync(FollowUpRows rows, CancellationToken cancellationToken)
    {
        foreach (var kind in rows.Kinds)
        {
            await Exec("""
                INSERT INTO orders.lab_followup_kind (tenant_id, id, code, name, handling, assignee_role, active, display_order, updated_at, updated_by)
                VALUES (@tenant, @id, @code, @name, @handling, @role, @active, @order, @at, @by)
                """, cancellationToken, ("id", kind.Id), ("code", kind.Code), ("name", kind.Name), ("handling", kind.Handling), ("role", kind.AssigneeRole),
                ("active", kind.Active), ("order", kind.DisplayOrder), ("at", kind.UpdatedAt), ("by", kind.UpdatedBy.Value));
        }
    }

    /// <summary>
    /// 1つの結び付けの対応を、結び付けの確認の後・取消の前に入れる。トリガーは、同じ種類の開いた指示があるときの指示、閉じた指示への記録を拒むので、
    /// 指示を1つずつ「閉じた形」にしながら入れ、開いて残る指示を後にする。並べる根拠は行の種類とつながり（構造）だけで、記録の時刻は使わない
    /// （同時に送られた正しい操作で、時刻が逆になりうる。時刻は同じ段の中の並びを決めるのにだけ使う）。
    /// </summary>
    private async Task InsertFollowUpsBeforeUnlinkAsync(LbLinkIn link, FollowUpRows rows, CancellationToken cancellationToken)
    {
        var everClosed = EverClosed(rows);
        var withdrawals = rows.Withdrawals.ToDictionary(w => w.FollowUp.Id);
        var reopening = new List<FuActionIn>();
        // 一度も閉じていない指示（種類ごとに多くて1つ）は、同じ種類のほかの指示が全部閉じた形で入った後に入れる。
        foreach (var followUp in rows.FollowUps.Where(f => f.Link.Id == link.Id).OrderBy(f => everClosed.Contains(f.Id) ? 0 : 1).ThenBy(f => f.InstructedAt).ThenBy(f => f.Id))
        {
            await Exec("""
                INSERT INTO orders.lab_followup (tenant_id, id, report_id, link_id, patient_id, review_id, kind_id, memo, instructed_by, instructed_at, request_id)
                VALUES (@tenant, @id, @report, @link, @patient, @review, @kind, @memo, @by, @at, @request)
                """, cancellationToken, ("id", followUp.Id), ("report", followUp.Report), ("link", link.Id), ("patient", followUp.Patient.Value), ("review", followUp.Review),
                ("kind", followUp.Kind.Id), ("memo", followUp.Memo), ("by", followUp.InstructedBy.Value), ("at", followUp.InstructedAt), ("request", followUp.RequestId));

            var own = rows.Actions.Where(a => a.FollowUp.Id == followUp.Id).OrderBy(a => a.RecordedAt).ThenBy(a => a.Id).ToList();
            FuActionIn? MarkBeforeUnlink(FuActionIn a) => rows.RetractionOf.TryGetValue(a.Id, out var mark) && mark.AfterUnlink == false ? mark : null;

            // 試み（開いている間にしか足せない）→ 試みへの取消の前の誤記の印（いつでも足せる）。
            foreach (var attempt in own.Where(a => a.EntryKind == "attempt"))
            {
                await InsertFollowUpActionAsync(attempt, cancellationToken);
                if (MarkBeforeUnlink(attempt) is { } mark)
                {
                    await InsertFollowUpActionAsync(mark, cancellationToken);
                }
            }

            // 取消の前に打ち消された完了と、その印を1組ずつ。最後に、生きていた完了か取り下げ。どちらもなく開いて残る指示は、最後の組の印を、
            // 同じ結び付けの指示を全部入れた後に回す（先に開くと、同じ種類の次の指示をトリガーが拒む）。
            var retracted = own.Where(a => a.EntryKind == "completion" && MarkBeforeUnlink(a) is not null).ToList();
            var live = own.SingleOrDefault(rows.WasLive);
            var withdrawal = withdrawals.GetValueOrDefault(followUp.Id);
            for (var i = 0; i < retracted.Count; i++)
            {
                await InsertFollowUpActionAsync(retracted[i], cancellationToken);
                if (i == retracted.Count - 1 && live is null && withdrawal is null)
                {
                    reopening.Add(MarkBeforeUnlink(retracted[i])!);
                }
                else
                {
                    await InsertFollowUpActionAsync(MarkBeforeUnlink(retracted[i])!, cancellationToken);
                }
            }

            if (live is not null)
            {
                await InsertFollowUpActionAsync(live, cancellationToken);
            }

            if (withdrawal is not null)
            {
                await Exec("""
                    INSERT INTO orders.lab_followup_withdrawal (tenant_id, followup_id, patient_id, reason, withdrawn_by, withdrawn_at, request_id)
                    VALUES (@tenant, @followup, @patient, @reason, @by, @at, @request)
                    """, cancellationToken, ("followup", followUp.Id), ("patient", followUp.Patient.Value), ("reason", withdrawal.Reason),
                    ("by", withdrawal.WithdrawnBy.Value), ("at", withdrawal.WithdrawnAt), ("request", withdrawal.RequestId));
            }
        }

        foreach (var mark in reopening)
        {
            await InsertFollowUpActionAsync(mark, cancellationToken);
        }

        foreach (var ack in rows.CorrectionAcks.Where(a => a.FollowUp.Link.Id == link.Id))
        {
            await Exec("""
                INSERT INTO orders.lab_followup_correction_ack (tenant_id, followup_id, correction_id, report_id, patient_id, acked_by, acked_at, request_id)
                VALUES (@tenant, @followup, @correction, @report, @patient, @by, @at, @request)
                """, cancellationToken, ("followup", ack.FollowUp.Id), ("correction", ack.Correction.Id), ("report", ack.FollowUp.Report),
                ("patient", ack.FollowUp.Patient.Value), ("by", ack.AckedBy.Value), ("at", ack.AckedAt), ("request", ack.RequestId));
        }

        foreach (var ack in rows.BlockedAcks.Where(a => a.FollowUp.Link.Id == link.Id))
        {
            await Exec("""
                INSERT INTO orders.lab_followup_blocked_ack (tenant_id, followup_id, rejection_id, report_id, patient_id, acked_by, acked_at, request_id)
                VALUES (@tenant, @followup, @rejection, @report, @patient, @by, @at, @request)
                """, cancellationToken, ("followup", ack.FollowUp.Id), ("rejection", ack.Rejection.Id), ("report", ack.FollowUp.Report),
                ("patient", ack.FollowUp.Patient.Value), ("by", ack.AckedBy.Value), ("at", ack.AckedAt), ("request", ack.RequestId));
        }
    }

    /// <summary>結び付けの取消の後にしか足せない行：取消の後の誤記の印 → 取消の知らせの確かめ。</summary>
    private async Task InsertFollowUpsAfterUnlinkAsync(LbLinkIn link, FollowUpRows rows, CancellationToken cancellationToken)
    {
        foreach (var mark in rows.Actions.Where(a => a.AfterUnlink == true && a.FollowUp.Link.Id == link.Id))
        {
            await InsertFollowUpActionAsync(mark, cancellationToken);
        }

        foreach (var ack in rows.UnlinkAcks.Where(a => a.FollowUp.Link.Id == link.Id))
        {
            await Exec("""
                INSERT INTO orders.lab_followup_unlink_ack (tenant_id, followup_id, link_id, patient_id, note, acked_by, acked_at, request_id)
                VALUES (@tenant, @followup, @link, @patient, @note, @by, @at, @request)
                """, cancellationToken, ("followup", ack.FollowUp.Id), ("link", link.Id), ("patient", ack.FollowUp.Patient.Value), ("note", ack.Note),
                ("by", ack.AckedBy.Value), ("at", ack.AckedAt), ("request", ack.RequestId));
        }
    }

    private Task InsertFollowUpActionAsync(FuActionIn action, CancellationToken cancellationToken) =>
        Exec("""
            INSERT INTO orders.lab_followup_action (tenant_id, id, followup_id, patient_id, entry_kind, occurred_at, method, result, encounter_id, note, retracts_action_id,
                after_unlink, recorded_by, recorded_at, request_id)
            VALUES (@tenant, @id, @followup, @patient, @kind, @occurred, @method, @result, @encounter, @note, @retracts, @after, @by, @at, @request)
            """, cancellationToken, ("id", action.Id), ("followup", action.FollowUp.Id), ("patient", action.FollowUp.Patient.Value), ("kind", action.EntryKind),
            ("occurred", action.OccurredAt), ("method", action.Method), ("result", action.Result), ("encounter", action.Encounter?.Value), ("note", action.Note),
            ("retracts", action.Retracts), ("after", action.AfterUnlink), ("by", action.RecordedBy.Value), ("at", action.RecordedAt), ("request", action.RequestId));
}
