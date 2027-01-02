using System.Text;
using System.Text.Json;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Modules.Access;
using Zero.Modules.Patients;

namespace Zero.Modules.Orders;

/// <summary>
/// 処方箋の発行・交付・始末・出さないの記録の4表（docs/specs/prescription-slips.md 13節、tenant-export.md 27節、#541）。
/// 取り込みでは、元の入口（API）が確かめる決まりを同じ関数で当てる：発行の患者・版・医師が処方の版と同じこと、発行の鎖（番号・区分・交付年月日）、写しの要約値・形・文字、
/// 写しと行の重なる項目（患者番号を含む。要約値は誰でも作り直せるので、要約値だけでは別の患者の写しを止められない）、職員の時点の職種、医療機関の情報の版があること。
/// 拒む理由には、ファイル・行の番号・項目・規則の符号だけを出し、値（写し・氏名・理由・ID）は出さない。
/// 訂正された版・取消した処方の発行は正しい行なので拒まない。時刻の前後は比べない（別々のトランザクションの now() は逆順になりうる）。
/// </summary>
internal sealed partial class OrdersPortableSection
{
    private const int SlipSince = OrdersPortability.PrescriptionSlipSinceFormatVersion;

    internal static readonly PortableItemType Slip = new("orders.prescription_slip", "orders/prescription_slip.ndjson",
    [
        "id", "prescriptionId", "patientId", "versionId", "versionNumber", "prescriber", "issueNumber", "prevIssueNumber", "prevVersionNumber", "prevSlipDate",
        "reissueCause", "reissueReason", "slipDate", "formEdition", "signatureMode", "patientDemographicsVersion", "facilityProfileVersionId", "insuranceSelectionSequence",
        "mainInsuranceVersionId", "publicExpense1VersionId", "publicExpense2VersionId", "pageCount", "content", "contentSchema", "contentSha256", "issuedAt", "issuedBy",
        "issueRequestId",
    ], SinceFormatVersion: SlipSince);

    internal static readonly PortableItemType SlipHandover = new("orders.prescription_slip_handover", "orders/prescription_slip_handover.ndjson",
        ["slipId", "patientId", "handedAt", "handedBy", "requestId"], SinceFormatVersion: SlipSince);

    internal static readonly PortableItemType SlipSettlement = new("orders.prescription_slip_settlement", "orders/prescription_slip_settlement.ndjson",
        ["slipId", "patientId", "outcome", "note", "settledAt", "settledBy", "requestId"], SinceFormatVersion: SlipSince);

    internal static readonly PortableItemType SlipWaiver = new("orders.prescription_slip_waiver", "orders/prescription_slip_waiver.ndjson",
        ["versionId", "prescriptionId", "patientId", "versionNumber", "reason", "note", "recordedAt", "recordedBy", "requestId"], SinceFormatVersion: SlipSince);

    // ---- 書き出し ----

    /// <summary>写し（content）は、DB の文字列をそのまま JSON の文字列の値として書く（埋め込むと文字列が変わり、要約値が合わなくなる。3.3）。</summary>
    private async Task ExportSlipsAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        await Write(writer, Slip, """
            SELECT id, prescription_id, patient_id, version_id, version_number, prescriber, issue_number, prev_issue_number, prev_version_number, prev_slip_date,
                   reissue_cause, reissue_reason, slip_date, form_edition, signature_mode, patient_demographics_version, facility_profile_version_id, insurance_selection_sequence,
                   main_insurance_version_id, public_expense1_version_id, public_expense2_version_id, page_count, content, content_schema, content_sha256, issued_at, issued_by,
                   issue_request_id
            FROM orders.prescription_slip WHERE tenant_id = @tenant ORDER BY prescription_id, issue_number
            """, cancellationToken);
        await Write(writer, SlipHandover, """
            SELECT slip_id, patient_id, handed_at, handed_by, request_id FROM orders.prescription_slip_handover WHERE tenant_id = @tenant ORDER BY slip_id
            """, cancellationToken);
        await Write(writer, SlipSettlement, """
            SELECT slip_id, patient_id, outcome, note, settled_at, settled_by, request_id FROM orders.prescription_slip_settlement WHERE tenant_id = @tenant ORDER BY slip_id
            """, cancellationToken);
        await Write(writer, SlipWaiver, """
            SELECT version_id, prescription_id, patient_id, version_number, reason, note, recorded_at, recorded_by, request_id
            FROM orders.prescription_slip_waiver WHERE tenant_id = @tenant ORDER BY version_id
            """, cancellationToken);
    }

    // ---- 取り込み ----

    private sealed record SlipIn(
        PortableRow Row, Guid Id, PatientId Patient, VersionIn Version, short Number, string? Cause, string? Reason, DateOnly Date, string SignatureMode, int DemographicsVersion,
        Guid FacilityVersion, short PageCount, string Content, string Sha256, SlipDocument Document, DateTime IssuedAt, StaffId IssuedBy, Guid RequestId);

    private async Task ImportSlipsAsync(
        IPortableReader reader, Dictionary<PrescriptionId, Rx> prescriptions, Dictionary<PrescriptionVersionId, VersionIn> versions, CancellationToken cancellationToken)
    {
        // 古い版の書き出しには処方箋の発行がない（発行はこの版と同時に作ったので、古い版の医療機関に発行はない。知らせは出さない）。
        if (FormatVersionOf(reader) < SlipSince)
        {
            return;
        }

        var slips = new Dictionary<Guid, SlipIn>();
        var list = new List<SlipIn>();
        var requests = new HashSet<(StaffId, Guid)>();
        foreach (var row in reader.Rows(Slip))
        {
            var slip = ReadSlip(row, prescriptions, versions);
            if (!slips.TryAdd(slip.Id, slip))
            {
                throw row.Violation("id", "value.duplicate");
            }

            if (!requests.Add((slip.IssuedBy, slip.RequestId)))
            {
                throw row.Violation("issueRequestId", "value.duplicate");
            }

            list.Add(slip);
        }

        // 発行の鎖（5.4 の CHECK・外部キーと同じ）。
        foreach (var group in list.GroupBy(s => s.Version.Prescription))
        {
            SlipIn? previous = null;
            foreach (var slip in group.OrderBy(s => s.Number))
            {
                RequireChain(slip, previous);
                previous = slip;
            }
        }

        var uses = list.Select(s => (s.Row, "issuedBy", Use(s.IssuedBy, s.IssuedAt, Operation.PrescriptionPrint))).ToList();
        var handovers = new Dictionary<Guid, PortableRow>();
        var settlements = new Dictionary<Guid, PortableRow>();
        void ReadPaperRecord(PortableItemType type, Dictionary<Guid, PortableRow> into, string by, string at)
        {
            var seen = new HashSet<(StaffId, Guid)>();
            foreach (var row in reader.Rows(type))
            {
                if (!slips.TryGetValue(row.Uuid("slipId"), out var slip))
                {
                    throw row.Violation("slipId", "reference.missing");
                }

                if (row.Id<PatientId>("patientId") != slip.Patient)
                {
                    throw row.Violation("patientId", OrdersPortability.SlipMismatchRule);
                }

                if (!into.TryAdd(slip.Id, row))
                {
                    throw row.Violation("slipId", "value.duplicate");
                }

                if (!seen.Add((row.Id<StaffId>(by), row.Uuid("requestId"))))
                {
                    throw row.Violation("requestId", "value.duplicate");
                }

                uses.Add((row, by, Use(row.Id<StaffId>(by), row.Timestamp(at), Operation.PrescriptionPrint)));
            }
        }

        ReadPaperRecord(SlipHandover, handovers, "handedBy", "handedAt");
        ReadPaperRecord(SlipSettlement, settlements, "settledBy", "settledAt");
        foreach (var row in settlements.Values)
        {
            RequireCode(row, "outcome", PrescriptionsEndpoints.SettlementOutcomes);
            _ = SlipNote(row, "note");
        }

        // 出さないの記録（5.8）。医師だけが書くので、職種の違いは専用の符号で拒む（13節）。
        var waivers = new List<(PortableRow Row, VersionIn Version)>();
        var waived = new HashSet<PrescriptionVersionId>();
        var waiverRequests = new HashSet<(StaffId, Guid)>();
        foreach (var row in reader.Rows(SlipWaiver))
        {
            if (!versions.TryGetValue(row.Id<PrescriptionVersionId>("versionId"), out var version))
            {
                throw row.Violation("versionId", "reference.missing");
            }

            if (row.Id<PrescriptionId>("prescriptionId") != version.Prescription || row.Number32("versionNumber") != version.Number)
            {
                throw row.Violation("versionId", OrdersPortability.SlipWaiverMismatchRule);
            }

            if (row.Id<PatientId>("patientId") != prescriptions[version.Prescription].Patient)
            {
                throw row.Violation("patientId", OrdersPortability.SlipWaiverMismatchRule);
            }

            if (!waived.Add(version.Id))
            {
                throw row.Violation("versionId", "value.duplicate");
            }

            if (!waiverRequests.Add((row.Id<StaffId>("recordedBy"), row.Uuid("requestId"))))
            {
                throw row.Violation("requestId", "value.duplicate");
            }

            RequireCode(row, "reason", PrescriptionsEndpoints.WaiverReasons);
            if (SlipNote(row, "note") is null && row.Text("reason") == "other")
            {
                throw row.Violation("note", "value.required");
            }

            waivers.Add((row, version));
        }

        await staffCheck.RequireAllAsync(uses, cancellationToken);
        var waiverStaff = await staffCheck.CheckRowsAsync(
            [.. waivers.Select(w => (w.Row, "recordedBy", Use(w.Row.Id<StaffId>("recordedBy"), w.Row.Timestamp("recordedAt"), Operation.OrderConfirm)))],
            OrdersPortability.SlipWaiverMismatchRule, cancellationToken);
        for (var i = 0; i < waivers.Count; i++)
        {
            if (waiverStaff[i] != PortableStaffCheckResult.Ok)
            {
                throw waivers[i].Row.Violation("recordedBy", waiverStaff[i] == PortableStaffCheckResult.Missing ? "reference.missing" : OrdersPortability.SlipWaiverMismatchRule);
            }
        }

        // 患者の基本情報の版があることと、写しの患者番号が行の患者のものであること（別の患者の写しを付けた行を拒む）。氏名・保険の番号は刷った時点の値なので照らさない。
        var identities = await patientCheck.GetMatchIdentitiesAsync(list.Select(s => (s.Patient, s.DemographicsVersion)).Distinct().ToList(), cancellationToken);
        var missingProfiles = await facilityCheck.FindMissingAsync(list.Select(s => FacilityProfileVersionId.From(s.FacilityVersion)).Distinct().ToList(), cancellationToken);
        foreach (var slip in list)
        {
            if (!identities.TryGetValue((slip.Patient, slip.DemographicsVersion), out var identity))
            {
                throw slip.Row.Violation("patientDemographicsVersion", "reference.missing");
            }

            if (identity.PatientNumber.ToString() != slip.Document.Patient.PatientNumber)
            {
                throw slip.Row.Violation("content", OrdersPortability.SlipContentMismatchRule);
            }

            if (missingProfiles.Contains(FacilityProfileVersionId.From(slip.FacilityVersion)))
            {
                throw slip.Row.Violation("facilityProfileVersionId", "reference.missing");
            }
        }

        // ---- 入れる：発行（処方ごとに番号の順）→ 交付 → 始末 → 出さないの記録（交付のトリガーは、始末の行の後の交付を拒む。5.6） ----
        foreach (var slip in list.OrderBy(s => s.Version.Prescription.Value).ThenBy(s => s.Number))
        {
            var row = slip.Row;
            await Exec("""
                INSERT INTO orders.prescription_slip (id, tenant_id, prescription_id, patient_id, version_id, version_number, prescriber, issue_number, prev_issue_number,
                    prev_version_number, prev_slip_date, reissue_cause, reissue_reason, slip_date, form_edition, signature_mode, patient_demographics_version,
                    facility_profile_version_id, insurance_selection_sequence, main_insurance_version_id, public_expense1_version_id, public_expense2_version_id, page_count,
                    content, content_schema, content_sha256, issued_at, issued_by, issue_request_id)
                VALUES (@id, @tenant, @rx, @patient, @version, @number, @prescriber, @issue, @prevIssue, @prevVersion, @prevDate, @cause, @reason, @date, @form, @signature,
                    @demographics, @facility, @sequence, @main, @public1, @public2, @pages, @content, @schema, @sha, @at, @by, @request)
                """, cancellationToken, ("id", slip.Id), ("rx", slip.Version.Prescription.Value), ("patient", slip.Patient.Value), ("version", slip.Version.Id.Value),
                ("number", slip.Version.Number), ("prescriber", slip.Version.FinalizedBy.Value), ("issue", slip.Number), ("prevIssue", NullableNumber16(row, "prevIssueNumber")),
                ("prevVersion", row.IsNull("prevVersionNumber") ? null : row.Number32("prevVersionNumber")), ("prevDate", row.IsNull("prevSlipDate") ? null : row.Date("prevSlipDate")),
                ("cause", slip.Cause), ("reason", slip.Reason), ("date", slip.Date), ("form", row.Text("formEdition")), ("signature", slip.SignatureMode),
                ("demographics", slip.DemographicsVersion), ("facility", slip.FacilityVersion), ("sequence", row.Number32("insuranceSelectionSequence")),
                ("main", row.NullableUuid("mainInsuranceVersionId")), ("public1", row.NullableUuid("publicExpense1VersionId")), ("public2", row.NullableUuid("publicExpense2VersionId")),
                ("pages", slip.PageCount), ("content", slip.Content), ("schema", row.Number16("contentSchema")), ("sha", slip.Sha256), ("at", slip.IssuedAt),
                ("by", slip.IssuedBy.Value), ("request", slip.RequestId));
        }

        foreach (var (id, row) in handovers)
        {
            await Exec("""
                INSERT INTO orders.prescription_slip_handover (tenant_id, slip_id, patient_id, handed_at, handed_by, request_id) VALUES (@tenant, @slip, @patient, @at, @by, @request)
                """, cancellationToken, ("slip", id), ("patient", slips[id].Patient.Value), ("at", row.Timestamp("handedAt")), ("by", row.Id<StaffId>("handedBy").Value),
                ("request", row.Uuid("requestId")));
        }

        foreach (var (id, row) in settlements)
        {
            await Exec("""
                INSERT INTO orders.prescription_slip_settlement (tenant_id, slip_id, patient_id, outcome, note, settled_at, settled_by, request_id)
                VALUES (@tenant, @slip, @patient, @outcome, @note, @at, @by, @request)
                """, cancellationToken, ("slip", id), ("patient", slips[id].Patient.Value), ("outcome", row.Text("outcome")), ("note", row.NullableText("note")),
                ("at", row.Timestamp("settledAt")), ("by", row.Id<StaffId>("settledBy").Value), ("request", row.Uuid("requestId")));
        }

        foreach (var (row, version) in waivers)
        {
            await Exec("""
                INSERT INTO orders.prescription_slip_waiver (tenant_id, version_id, prescription_id, patient_id, version_number, reason, note, recorded_at, recorded_by, request_id)
                VALUES (@tenant, @version, @rx, @patient, @number, @reason, @note, @at, @by, @request)
                """, cancellationToken, ("version", version.Id.Value), ("rx", version.Prescription.Value), ("patient", prescriptions[version.Prescription].Patient.Value),
                ("number", version.Number), ("reason", row.Text("reason")), ("note", row.NullableText("note")), ("at", row.Timestamp("recordedAt")),
                ("by", row.Id<StaffId>("recordedBy").Value), ("request", row.Uuid("requestId")));
        }
    }

    private static PortableStaffUse Use(StaffId staff, DateTime at, Operation operation) => new(staff, new DateTimeOffset(at, TimeSpan.Zero), operation);

    /// <summary>発行の1行を読み、処方の版・写しと照らす（鎖は <see cref="RequireChain"/>）。</summary>
    private static SlipIn ReadSlip(PortableRow row, Dictionary<PrescriptionId, Rx> prescriptions, Dictionary<PrescriptionVersionId, VersionIn> versions)
    {
        if (!prescriptions.TryGetValue(row.Id<PrescriptionId>("prescriptionId"), out var rx))
        {
            throw row.Violation("prescriptionId", "reference.missing");
        }

        if (!versions.TryGetValue(row.Id<PrescriptionVersionId>("versionId"), out var version))
        {
            throw row.Violation("versionId", "reference.missing");
        }

        // 発行の患者・版・医師は、処方の版の行のとおり（DB の複合の外部キー。行の番号つきで先に確かめる）。
        var patient = row.Id<PatientId>("patientId");
        if (patient != rx.Patient)
        {
            throw row.Violation("patientId", OrdersPortability.SlipMismatchRule);
        }

        if (version.Prescription != rx.Id || row.Number32("versionNumber") != version.Number)
        {
            throw row.Violation("versionId", OrdersPortability.SlipMismatchRule);
        }

        if (row.Id<StaffId>("prescriber") != version.FinalizedBy)
        {
            throw row.Violation("prescriber", OrdersPortability.SlipMismatchRule);
        }

        var number = row.Number16("issueNumber");
        if (number is < 1 or > SlipDocumentRules.MaxIssueNumber)
        {
            throw row.Violation("issueNumber", "value.out_of_range");
        }

        if (!row.IsNull("reissueCause"))
        {
            RequireCode(row, "reissueCause", ReissueCauses.All);
        }

        RequireCode(row, "signatureMode", SignatureModes.All);
        RequireCode(row, "formEdition", [PrescriptionSlipComposer.FormEdition]);
        if (row.Number16("contentSchema") != PrescriptionSlipComposer.Schema)
        {
            throw row.Violation("contentSchema", "value.invalid");
        }

        if (row.Number32("insuranceSelectionSequence") < 1)
        {
            throw row.Violation("insuranceSelectionSequence", "value.out_of_range");
        }

        if (row.NullableUuid("publicExpense1VersionId") is null && row.NullableUuid("publicExpense2VersionId") is not null)
        {
            throw row.Violation("publicExpense2VersionId", "value.invalid");
        }

        // 写し：要約値 → 形と文字 → 行と重なる項目（13節のセキュリティの R1）。
        var content = row.Text("content");
        var sha256 = row.Text("contentSha256");
        if (!string.Equals(SlipDocumentJson.Digest(content), sha256, StringComparison.Ordinal))
        {
            throw row.Violation("contentSha256", OrdersPortability.SlipContentDigestMismatchRule);
        }

        var pageCount = row.Number16("pageCount");
        if (SlipDocumentRules.TryRead(content) is not { } document || document.Pages.Count != pageCount)
        {
            throw row.Violation("content", OrdersPortability.SlipContentInvalidRule);
        }

        var id = row.Uuid("id");
        var date = row.Date("slipDate");
        var signature = row.Text("signatureMode");
        // 第1回なのに再発行の区分がある写し（またはその逆）は、番号か区分のどちらかが行と食い違うのでここで拒む（行の番号と区分の組は上と DB の CHECK が確かめる）。
        if (document.IssueNumber != number || document.SlipDate != PrescriptionSlipComposer.IsoDate(date) || document.FormEdition != row.Text("formEdition")
            || document.SlipLabel != PrescriptionSlipComposer.LabelOf(id, number) || document.Prescriber.SignatureMode != signature
            || document.Reissue?.Cause != row.NullableText("reissueCause"))
        {
            throw row.Violation("content", OrdersPortability.SlipContentMismatchRule);
        }

        return new SlipIn(row, id, patient, version, number, row.NullableText("reissueCause"), SlipNote(row, "reissueReason"), date, signature,
            row.Number32("patientDemographicsVersion"), row.Uuid("facilityProfileVersionId"), pageCount, content, sha256, document, row.Timestamp("issuedAt"),
            row.Id<StaffId>("issuedBy"), row.Uuid("issueRequestId"));
    }

    /// <summary>前の発行とのつながり（5.4）：番号は1から欠けずに続き、訂正の後の版は区分 correction で交付年月日が前より前でなく、同じ版は correction でなく同じ交付年月日。</summary>
    private static void RequireChain(SlipIn slip, SlipIn? previous)
    {
        var row = slip.Row;
        if (slip.Number != (previous?.Number ?? 0) + 1)
        {
            throw row.Violation("issueNumber", "orders.version_chain_broken");
        }

        if (NullableNumber16(row, "prevIssueNumber") != previous?.Number
            || (row.IsNull("prevVersionNumber") ? (int?)null : row.Number32("prevVersionNumber")) != previous?.Version.Number
            || (row.IsNull("prevSlipDate") ? (DateOnly?)null : row.Date("prevSlipDate")) != previous?.Date)
        {
            throw row.Violation("prevIssueNumber", "orders.version_chain_broken");
        }

        if (previous is null ? slip.Cause is not null : slip.Cause is null)
        {
            throw row.Violation("reissueCause", "value.invalid");
        }

        if (slip.Reason is not null && slip.Cause is null)
        {
            throw row.Violation("reissueReason", "value.invalid");
        }

        if (slip.Cause == ReissueCauses.Other && slip.Reason is null)
        {
            throw row.Violation("reissueReason", "value.required");
        }

        if (previous is null)
        {
            return;
        }

        var newVersion = slip.Version.Number > previous.Version.Number;
        if (slip.Version.Number < previous.Version.Number)
        {
            throw row.Violation("versionNumber", "orders.version_chain_broken");
        }

        if (newVersion != (slip.Cause == ReissueCauses.Correction))
        {
            throw row.Violation("reissueCause", "value.invalid");
        }

        if (newVersion ? slip.Date < previous.Date : slip.Date != previous.Date)
        {
            throw row.Violation("slipDate", "value.invalid");
        }
    }

    private static void RequireCode(PortableRow row, string field, IReadOnlyList<string> codes)
    {
        if (!codes.Contains(row.Text(field), StringComparer.Ordinal))
        {
            throw row.Violation(field, "value.invalid");
        }
    }

    /// <summary>任意の理由・補足：null か、入口と同じ判定を通る文（前後の空白は入口が除いた形）。</summary>
    private static string? SlipNote(PortableRow row, string field)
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

        return text is null || (SlipText.IsValid(text) && SlipText.Trim(text) == text) ? text : throw row.Violation(field, "value.invalid");
    }
}

/// <summary>写し（6.8）の形・値・文字の決まり。発行の前の確かめ（刷れない文字を止める）と、書き出しの取り込みが同じ関数を使う。</summary>
internal static class SlipDocumentRules
{
    public const int MaxIssueNumber = 999;

    /// <summary>写しの文字列の長さの上限（UTF-8 のバイト数。DB の CHECK と同じ）。</summary>
    private const int MaxContentBytes = 262_144;

    /// <summary>短い欄（番号・符号・区分）の長さの上限。</summary>
    private const int ShortText = 100;

    /// <summary>氏名・薬名・所在地・補足の長さの上限。</summary>
    private const int LongText = 200;

    /// <summary>分量・用法及び用量の欄の長さの上限（紙に入る量は段の数で別に止まる）。</summary>
    private const int DoseText = 1000;

    /// <summary>写しの文字列を読む。形・値・文字のどれかが決まりに合わなければ null（理由の値は出さない）。</summary>
    public static SlipDocument? TryRead(string content)
    {
        if (Encoding.UTF8.GetByteCount(content) > MaxContentBytes)
        {
            return null;
        }

        SlipDocument document;
        try
        {
            document = SlipDocumentJson.Deserialize(content);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null; // 対になっていないサロゲートの \u の書き方は InvalidOperationException になる
        }

        return HasValidShape(document) && TextsOf(document).All(t => IsPrintable(t.Text, t.MaxLength)) ? document : null;
    }

    /// <summary>紙に刷ってよい文字だけか（制御文字・書式の文字・対になっていないサロゲートを含まない）。</summary>
    public static bool IsPrintable(string? text, int maxLength = DoseText) =>
        text is null || (!SlipText.HasForbiddenCharacters(text) && text.EnumerateRunes().Count() <= maxLength);

    private static bool HasValidShape(SlipDocument d) =>
        d.Schema == PrescriptionSlipComposer.Schema
        && d.FormEdition == PrescriptionSlipComposer.FormEdition
        && d.IssueNumber is >= 1 and <= MaxIssueNumber
        && (d.Reissue is null || (d.Reissue.Cause is { } cause && ReissueCauses.All.Contains(cause, StringComparer.Ordinal)))
        && DateOnly.TryParseExact(d.SlipDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _)
        && d.Patient.Sex is "male" or "female" or "other" or "unknown"
        && d.Patient.Relationship is null or "insured" or "dependent"
        && SignatureModes.All.Contains(d.Prescriber.SignatureMode, StringComparer.Ordinal)
        && (d.Insurance is null || (d.Insurance.PublicExpenses.Count <= 2 && d.Insurance.PublicExpenses.All(e => e is not null)))
        && d.Remarks.Count <= PrescriptionSlipComposer.MaxRemarks && d.Remarks.All(r => r is not null)
        && d.Pages.Count is >= 1 and <= PrescriptionSlipComposer.MaxPages
        && d.Pages.Select((p, i) => p is not null && p.PageNumber == i + 1 && p.PageCount == d.Pages.Count && p.Lines.Count > 0
            && p.Lines.All(l => l is { LineNo: >= 1 and <= PrescriptionInput.MaxLines })).All(ok => ok);

    private static IEnumerable<(string? Text, int MaxLength)> TextsOf(SlipDocument d)
    {
        (string? Text, int MaxLength)[] head =
        [
            (d.SlipLabel, ShortText), (d.SlipDateText, ShortText), (d.Reissue?.Headline, ShortText), (d.Reissue?.Remark, ShortText),
            (d.Patient.PatientNumber, ShortText), (d.Patient.Name, LongText), (d.Patient.BirthDateText, ShortText), (d.Patient.AgeText, ShortText),
            (d.Insurance?.Main?.InsurerNumber, ShortText), (d.Insurance?.Main?.Symbol, LongText), (d.Insurance?.Main?.Number, LongText), (d.Insurance?.Main?.Branch, ShortText),
            (d.Facility.Name, LongText), (d.Facility.Address, LongText), (d.Facility.Phone, ShortText), (d.Facility.PrefectureCode, ShortText),
            (d.Facility.ScoreTableCode, ShortText), (d.Facility.InstitutionCode, ShortText), (d.Prescriber.Name, LongText),
        ];
        return head
            .Concat((d.Insurance?.PublicExpenses ?? []).SelectMany(e => new (string?, int)[] { (e.PayerNumber, ShortText), (e.RecipientNumber, ShortText) }))
            .Concat(d.Remarks.Select(r => ((string?)r, PrescriptionSlipComposer.MaxRemarkLength)))
            .Concat(d.Pages.SelectMany(p => p.Lines).SelectMany(l => new (string?, int)[]
            {
                (l.DrugName, LongText), (l.QuantityLabel, ShortText), (l.QuantityText, DoseText), (l.DirectionsText, DoseText), (l.NoteText, LongText),
            }));
    }
}
