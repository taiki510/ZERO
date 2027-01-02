using System.Data.Common;
using Npgsql;
using NpgsqlTypes;

namespace Zero.Modules.Orders;

// 検査結果の訂正・確認・知らせの表の読み書き（docs/specs/lab-results-review.md 5・6節、#534、ADR-0050）。確認の状態（5.4 の LabReportReviewState）と
// 取り込めていない訂正の印（6.10 の LabReportBlockedCorrections）は、この1か所の SQL の式で決め、表・一覧・時系列がこれを通る。

/// <summary>既にある報告の、訂正を比べるための今の状態（6.4 の2・3）。</summary>
internal sealed record ExistingReportState(LabReportRow Report, IReadOnlyList<byte[]> RevisionShas, short LastRevisionNo, DateOnly CurrentReportedOn,
    IReadOnlyDictionary<string, LabResultCurrentValue> CurrentValues, Guid? LivePatientId);

/// <summary>項目の今の値（版のいちばん大きいもの）。ItemNo は報告の中の項目の順（5.3。訂正で変えない）。</summary>
internal sealed record LabResultCurrentValue(Guid Id, short VersionNumber, string ItemCode, string ItemName, string ValueKind, LabResultValue Value, LabResultUnit Unit,
    decimal? ReferenceLow, decimal? ReferenceHigh, string ReferenceText, string LabFlag, short ItemNo);

/// <summary>取り込めていない訂正の印（6.10 の1）。値・氏名・届いた識別の欄は持たない。</summary>
internal sealed record LabBlockedMark(DateTimeOffset LatestAt, string LatestReason, int Count, Guid LatestRejectionId);

/// <summary>拒んだ訂正の子の行に書く1件（5.7）。</summary>
internal sealed record NewRejectionReport(Guid ReportId, string Reason, byte[] ContentSha256);

/// <summary>生きている結び付けのある報告の要約（7.1 の reports[]・7.3 の行・時系列の行が使う）。</summary>
internal sealed record LiveReportSummary(
    Guid ReportId, string AccessionNo, Guid LinkId, short LinkNo, Guid PatientId, Guid? LabOrderId, Guid ReviewerStaffId, string Method, bool IdentityDiffer,
    int DemographicsVersion, DateTimeOffset LinkedAt, DateOnly CollectedOn, DateOnly ReportedOn, Guid SourceId, string SourceCode, string SourceName, string ItemNames,
    bool HasUrgentFlag, bool HasAbnormalFlag, bool HasOutOfReference, bool Corrected, string ReviewState, DateTimeOffset PendingSince, LabBlockedMark? Blocked,
    Guid? LastReviewedBy, DateTimeOffset? LastReviewedAt, bool ReviewedByMe, LabBlockedMark? UnackedBlockedForMe, LabOrderId? FileOrder)
{
    /// <summary>「別の報告で結び付けの取消あり」の印（取り込みメモ 6.4.1 の API の3。#1145）。読む職員の全員に返す。</summary>
    public bool SameSpecimenUnlinked { get; init; }

    /// <summary>
    /// 同じ検体かもしれない別の報告の、この患者への結び付けの取消が1つでもあるか（documents.md 7.4.2 の (b)）。<see cref="SameSpecimenUnlinked"/> と違い、別の報告が
    /// 結び付け直されていても真のまま（結び付け直しだけでは疑いは解けない）。画面の印には使わない。
    /// </summary>
    public bool SameSpecimenUnlinkExists { get; init; }

    /// <summary>同じ検体と見なす条件（6.2.1）の材料。</summary>
    public LabResultMatching.LinkFacts LinkFacts => new(LinkId, ReportId, LinkNo, PatientId, LabOrderId, CollectedOn, FileOrder);
}

/// <summary>患者の今の値の1点（6.3 の CurrentPatientLabValues）。</summary>
internal sealed record PatientLabValue(
    Guid ResultId, short VersionNumber, bool FromCorrection, Guid ReportId, Guid LinkId, short LinkNo, DateOnly CollectedOn, DateOnly ReportedOn, Guid SourceId,
    string SourceCode, string SourceName, string ItemCode, string ItemName, string ValueKind, string ValueText, decimal? ValueNumeric, string Unit, decimal? ReferenceLow,
    decimal? ReferenceHigh, string ReferenceText, string LabFlag, string AccessionNo, short ItemNo);

/// <summary>引用した値の報告・項目と、その患者への結び付け（取り消したものを含む。番号の順）。record-quotations.md 4.2。</summary>
internal sealed record QuotedResultRow(Guid ResultId, Guid ReportId, string ItemCode, string SourceName, Guid[] LinkIds, short[] LinkNumbers, bool Blocked,
    Guid? BlockedRejectionId, DateTimeOffset? LastUnlinkedAt)
{
    /// <summary>この値の版が、確認の項目に入っている結び付け（documents.md 6.8 の表の7）。</summary>
    public IReadOnlyCollection<Guid> ReviewedOnLinks { get; init; } = [];

    /// <summary>確認が1つでもある結び付け（どの版を確認したかは問わない）。</summary>
    public IReadOnlyCollection<Guid> LinksWithReview { get; init; } = [];
}

/// <summary>検査結果の値の版と、その報告・その患者への結び付け（文書の差し込みの取り込みの照らし。documents.md 11節の X2）。</summary>
internal sealed record LabValueFactRow(Guid ResultId, Guid ReportId, short VersionNumber, Guid SourceId, string ItemCode, string ItemName, string ValueText, string Unit,
    DateOnly CollectedOn, Guid[] LinkIds);

/// <summary>検査会社の項目の符号に届いたことのある名前・単位の1組（患者の情報を持たない。documents.md 4節の ILabItemCatalog）。</summary>
internal sealed record LabItemSeenRow(Guid SourceId, string ItemCode, string ItemName, string Unit);

/// <summary>確認の行（5.4）と、その確認の項目の値の ID。</summary>
internal sealed record LabReviewRow(Guid Id, Guid LinkId, Guid PatientId, Guid ReportId, Guid ReviewedBy, DateTimeOffset ReviewedAt, IReadOnlyList<Guid> ResultIds);

/// <summary>値の版の1行（7.2 の版の履歴）。</summary>
internal sealed record LabResultVersionRow(Guid Id, string ItemCode, string ItemName, short VersionNumber, Guid? CorrectionId, string ValueKind, string ValueText,
    decimal? ValueNumeric, string Unit, decimal? ReferenceLow, decimal? ReferenceHigh, string ReferenceText, string LabFlag);

/// <summary>報告の改訂（改訂1は報告の行、2以降は訂正の行）。</summary>
internal sealed record LabReportRevisionRow(short RevisionNo, Guid? CorrectionId, DateOnly ReportedOn, DateTimeOffset ImportedAt, short ChangedItemCount, short AddedItemCount);

/// <summary>
/// 取消の知らせ（6.7）。患者は取り消した結び付けの患者。Remaining は、同じ検体かもしれないのに同じ患者に残っている報告（取り込みメモ 6.4.1。#1145）。
/// ByThisReport は、取り消した結び付けか、同じ報告の同じ患者への前の結び付けに、自分が関わったか（偽なら、残っている報告の側だけ。#1199）。
/// ReviewedOrInstructed・Printed は、なぜ自分に出ているか（確認・指示した、記録の版を刷った。documents.md 7.4.4、#550）。どちらかは必ず真。
/// ReviewedAt は、取り消した結び付けそのものでの自分の確認。前の結び付けだけに関わった医師では null。
/// </summary>
internal sealed record UnlinkNoticeRow(LabResultMatching.LinkFacts Link, string ItemNames, DateTimeOffset? ReviewedAt, DateTimeOffset UnlinkedAt, Guid UnlinkedBy, string Reason)
{
    public bool ByThisReport { get; init; }

    public bool ReviewedOrInstructed { get; init; }

    public bool Printed { get; init; }

    public short LinkNo => Link.LinkNo;

    public Guid ReportId => Link.ReportId;

    public Guid LinkId => Link.LinkId;

    public Guid PatientId => Link.PatientId;

    public DateOnly CollectedOn => Link.CollectedOn;

    public IReadOnlyList<RemainingReport> Remaining { get; init; } = [];

    /// <summary>取り消した報告が、今また同じ患者に結び付いているか（別の患者に結び付いているかは区別しない）。</summary>
    public bool NowLinkedToThisPatient { get; init; }
}

internal sealed partial class LabResultStore
{
    private static string? Text(DbDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    private static T? Opt<T>(DbDataReader r, int i)
        where T : struct => r.IsDBNull(i) ? null : r.GetFieldValue<T>(i);

    /// <summary>報告 r の項目ごとの今の値（版のいちばん大きいもの。5.1）。r は orders.lab_report の別名。</summary>
    internal const string CurrentValuesOfReport = """
        (SELECT DISTINCT ON (x.item_code) x.* FROM orders.lab_result x WHERE x.tenant_id = r.tenant_id AND x.report_id = r.id ORDER BY x.item_code, x.version_number DESC)
        """;

    /// <summary>
    /// 確認の状態（5.4 の LabReportReviewState）。l は生きている結び付け。確認がなければ未確認、今の値のうち確認の項目にないものがあれば未確認（訂正あり）、
    /// なければ確認済み。取り消した結び付けの確認は l が違うので数えない。
    /// </summary>
    internal const string ReviewStateOfLink = """
        CASE
          WHEN NOT EXISTS (SELECT 1 FROM orders.lab_result_review w0 WHERE w0.tenant_id = l.tenant_id AND w0.link_id = l.id) THEN 'pending'
          WHEN EXISTS (SELECT 1 FROM (SELECT DISTINCT ON (x.item_code) x.id FROM orders.lab_result x WHERE x.tenant_id = l.tenant_id AND x.report_id = l.report_id
                                      ORDER BY x.item_code, x.version_number DESC) cur
                       WHERE NOT EXISTS (SELECT 1 FROM orders.lab_result_review_item i JOIN orders.lab_result_review w ON w.tenant_id = i.tenant_id AND w.id = i.review_id
                                         WHERE w.tenant_id = l.tenant_id AND w.link_id = l.id AND i.result_id = cur.id)) THEN 'pending-corrected'
          ELSE 'reviewed'
        END
        """;

    /// <summary>
    /// 取り込めていない訂正の印（6.10 の1 の LabReportBlockedCorrections）を求める横の照会。r は orders.lab_report。当てはまる子の行は、中身がどの改訂とも違い、
    /// 拒否の後に報告の改訂が取り込まれていないもの。<paramref name="extra"/> は b（子の行）・j（拒否の行）に足す条件（知らせの既読を除くときに使う）。
    /// </summary>
    internal static string BlockedOfReport(string extra = "") => $"""
        (SELECT max(j.rejected_at) AS at, count(*)::int AS n,
                (array_agg(b.reason ORDER BY j.rejected_at DESC, j.id DESC))[1] AS reason,
                (array_agg(b.rejection_id ORDER BY j.rejected_at DESC, j.id DESC))[1] AS rejection_id
         FROM orders.lab_result_import_rejection_report b
         JOIN orders.lab_result_import_rejection j ON j.tenant_id = b.tenant_id AND j.id = b.rejection_id
         WHERE b.tenant_id = r.tenant_id AND b.report_id = r.id
           AND b.content_sha256 <> r.content_sha256
           AND NOT EXISTS (SELECT 1 FROM orders.lab_report_correction c WHERE c.tenant_id = b.tenant_id AND c.report_id = b.report_id AND c.content_sha256 = b.content_sha256)
           AND NOT EXISTS (SELECT 1 FROM orders.lab_report_correction c JOIN orders.lab_result_import ci ON ci.tenant_id = c.tenant_id AND ci.id = c.import_id
                           WHERE c.tenant_id = b.tenant_id AND c.report_id = b.report_id AND ci.imported_at > j.rejected_at)
           {extra})
        """;

    /// <summary>知らせの既読を除く条件（同じ報告で同じ中身の子の行のどれかを @me が既読にしていれば除く。5.7）。</summary>
    private const string NotAckedByMe = """
        AND NOT EXISTS (SELECT 1 FROM orders.lab_result_blocked_correction_ack a
                        JOIN orders.lab_result_import_rejection_report ab ON ab.tenant_id = a.tenant_id AND ab.rejection_id = a.rejection_id AND ab.report_id = a.report_id
                        WHERE a.tenant_id = b.tenant_id AND a.report_id = b.report_id AND a.staff_id = @me AND ab.content_sha256 = b.content_sha256)
        """;

    /// <summary>報告 r の今の改訂の報告日。</summary>
    private const string CurrentReportedOn = """
        COALESCE((SELECT c.reported_on FROM orders.lab_report_correction c WHERE c.tenant_id = r.tenant_id AND c.report_id = r.id ORDER BY c.revision_no DESC LIMIT 1),
                 r.reported_on)
        """;

    private static LabBlockedMark? MapBlocked(DbDataReader r, int o) =>
        r.IsDBNull(o) ? null : new LabBlockedMark(r.GetFieldValue<DateTimeOffset>(o), r.GetString(o + 2), r.GetInt32(o + 1), r.GetGuid(o + 3));

    // ---- 訂正の取り込み（6.4） ----

    /// <summary>同じ検査会社・受付番号の、既に入っている報告の今の状態（改訂の要約値、今の改訂の番号と報告日、今の値、生きている結び付けの患者）。</summary>
    public async Task<Dictionary<string, ExistingReportState>> ExistingReportStatesAsync(Guid source, IReadOnlyCollection<string> accessions, CancellationToken ct)
    {
        var result = new Dictionary<string, ExistingReportState>(StringComparer.Ordinal);
        var reports = await Db.QueryAsync($"SELECT {ReportColumns}, r.content_sha256 FROM orders.lab_report r WHERE r.source_id = @s AND r.accession_no = ANY(@a)",
            r => (Report: MapReport(r), Sha: r.GetFieldValue<byte[]>(15)), ct, ("s", source), ("a", accessions.ToArray()));
        if (reports.Count == 0)
        {
            return result;
        }

        var ids = reports.Select(r => r.Report.Id).ToArray();
        var corrections = await Db.QueryAsync("""
            SELECT c.report_id, c.revision_no, c.reported_on, c.content_sha256 FROM orders.lab_report_correction c WHERE c.report_id = ANY(@ids) ORDER BY c.revision_no
            """, r => (ReportId: r.GetGuid(0), No: r.GetInt16(1), ReportedOn: r.GetFieldValue<DateOnly>(2), Sha: r.GetFieldValue<byte[]>(3)), ct, ("ids", ids));
        var values = await Db.QueryAsync("""
            SELECT DISTINCT ON (x.report_id, x.item_code) x.report_id, x.id, x.version_number, x.item_code, x.item_name, x.value_kind, x.value_text, x.value_numeric, x.unit,
                x.reference_low, x.reference_high, x.reference_text, x.lab_flag, x.item_no
            FROM orders.lab_result x WHERE x.report_id = ANY(@ids) ORDER BY x.report_id, x.item_code, x.version_number DESC
            """, r => (ReportId: r.GetGuid(0), Value: new LabResultCurrentValue(r.GetGuid(1), r.GetInt16(2), r.GetString(3), r.GetString(4), r.GetString(5),
                new LabResultValue(r.GetString(6), Opt<decimal>(r, 7)), new LabResultUnit(r.GetString(8)), Opt<decimal>(r, 9), Opt<decimal>(r, 10), r.GetString(11),
                r.GetString(12), r.GetInt16(13))), ct, ("ids", ids));
        var live = await Db.QueryAsync($"SELECT l.report_id, l.patient_id FROM orders.lab_result_link l WHERE l.report_id = ANY(@ids) AND {LiveLinkCondition}",
            r => (ReportId: r.GetGuid(0), PatientId: r.GetGuid(1)), ct, ("ids", ids));
        foreach (var (report, sha) in reports)
        {
            var own = corrections.Where(c => c.ReportId == report.Id).ToList();
            var shas = new List<byte[]> { sha };
            shas.AddRange(own.Select(c => c.Sha));
            result[report.AccessionNo] = new ExistingReportState(report, shas, own.Count == 0 ? (short)1 : own[^1].No,
                own.Count == 0 ? report.ReportedOn : own[^1].ReportedOn,
                values.Where(v => v.ReportId == report.Id).ToDictionary(v => v.Value.ItemCode, v => v.Value, StringComparer.Ordinal),
                live.Where(l => l.ReportId == report.Id).Select(l => (Guid?)l.PatientId).FirstOrDefault());
        }

        return result;
    }

    public Task InsertCorrectionAsync(Guid id, Guid report, short revisionNo, Guid import, DateOnly reportedOn, byte[] sha, short changed, short added, CancellationToken ct) =>
        Db.ExecAsync("""
            INSERT INTO orders.lab_report_correction (tenant_id, id, report_id, revision_no, import_id, reported_on, content_sha256, changed_item_count, added_item_count)
            VALUES (@t, @i, @r, @n, @imp, @on, @sha, @changed, @added)
            """, ct, ("t", TenantId), ("i", id), ("r", report), ("n", revisionNo), ("imp", import), ("on", reportedOn), ("sha", sha), ("changed", changed), ("added", added));

    /// <summary>拒んだ訂正の子の行（5.7）。拒否の行と同じ新しいトランザクションで呼ぶ。</summary>
    public async Task InsertRejectionReportsAsync(Guid rejection, IReadOnlyList<NewRejectionReport> rows, CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return;
        }

        await ExecAsync("""
            INSERT INTO orders.lab_result_import_rejection_report (tenant_id, rejection_id, report_id, reason, content_sha256)
            SELECT @t, @rej, x.rep, x.reason, x.sha FROM unnest(@rep, @reason, @sha) AS x(rep, reason, sha)
            """, ct, new NpgsqlParameter("t", TenantId), new NpgsqlParameter("rej", rejection),
            Array("rep", NpgsqlDbType.Uuid, rows.Select(r => r.ReportId).ToArray()),
            Array("reason", NpgsqlDbType.Text, rows.Select(r => r.Reason).ToArray()),
            Array("sha", NpgsqlDbType.Bytea, rows.Select(r => r.ContentSha256).ToArray()));
    }

    // ---- 生きている結び付けの報告の要約 ----

    /// <summary>
    /// 生きている結び付けのある報告の要約。<paramref name="patient"/> を渡せばその患者だけ。<paramref name="report"/> を渡せばその報告だけ。
    /// 確認の状態・いつから残っているか・取り込めていない訂正の印（全体と、@me が既読にしていないもの）を同じ照会で決める。
    /// 別の報告の取消の印（#1145）は、続けて引いた患者の取消と、照合の規則（C#）で決める。
    /// </summary>
    public async Task<List<LiveReportSummary>> LiveReportSummariesAsync(Guid? patient, Guid? report, CancellationToken ct)
    {
        var rows = await LiveReportRowsAsync(patient, report, ct);
        var undone = (await UndoneLinksOfPatientsAsync(rows.Select(r => r.PatientId).Distinct().ToList(), ct)).ToLookup(u => u.Link.PatientId);
        return rows.Select(r => r with
        {
            SameSpecimenUnlinked = SameSpecimenUnlinked(r.LinkFacts, undone[r.PatientId]),
            SameSpecimenUnlinkExists = RemovedOfSameSpecimen(r.LinkFacts, undone[r.PatientId]).Any(),
        }).ToList();
    }

    private Task<List<LiveReportSummary>> LiveReportRowsAsync(Guid? patient, Guid? report, CancellationToken ct) =>
        Db.QueryAsync($"""
            SELECT r.id, r.accession_no, l.id, l.link_no, l.patient_id, l.lab_order_id, l.reviewer_staff_id, l.method, l.identity_differ, l.demographics_version, l.linked_at,
                r.collected_on, {CurrentReportedOn}, s.id, s.code, s.name,
                coalesce(cv.item_names, ''), coalesce(cv.urgent, false), coalesce(cv.abnormal, false), coalesce(cv.out_of_reference, false), coalesce(cv.corrected, false),
                {ReviewStateOfLink},
                GREATEST(l.linked_at, (SELECT max(ci.imported_at) FROM orders.lab_report_correction c
                                        JOIN orders.lab_result_import ci ON ci.tenant_id = c.tenant_id AND ci.id = c.import_id
                                        WHERE c.tenant_id = r.tenant_id AND c.report_id = r.id AND (c.changed_item_count > 0 OR c.added_item_count > 0))),
                bc.at, bc.n, bc.reason, bc.rejection_id,
                lr.reviewed_by, lr.reviewed_at,
                EXISTS (SELECT 1 FROM orders.lab_result_review w WHERE w.tenant_id = l.tenant_id AND w.link_id = l.id AND w.reviewed_by = @me),
                bm.at, bm.n, bm.reason, bm.rejection_id, r.order_ref_text, {LabFileOrderRef.NumberedOrderSql("r")}
            FROM orders.lab_result_link l
            JOIN orders.lab_report r ON r.tenant_id = l.tenant_id AND r.id = l.report_id
            JOIN orders.lab_result_source s ON s.tenant_id = r.tenant_id AND s.id = r.source_id
            CROSS JOIN LATERAL (
                SELECT string_agg(cur.item_name, '・' ORDER BY cur.item_no) AS item_names,
                    bool_or(cur.lab_flag IN ('P','HH','LL')) AS urgent,
                    bool_or(cur.lab_flag IN ('H','L','A')) AS abnormal,
                    bool_or(cur.value_kind = 'numeric' AND ((cur.reference_low IS NOT NULL AND cur.value_numeric < cur.reference_low)
                                                         OR (cur.reference_high IS NOT NULL AND cur.value_numeric > cur.reference_high))) AS out_of_reference,
                    bool_or(cur.correction_id IS NOT NULL) AS corrected
                FROM {CurrentValuesOfReport} cur) cv
            CROSS JOIN LATERAL {BlockedOfReport()} bc
            CROSS JOIN LATERAL {BlockedOfReport(NotAckedByMe)} bm
            LEFT JOIN LATERAL (SELECT w.reviewed_by, w.reviewed_at FROM orders.lab_result_review w WHERE w.tenant_id = l.tenant_id AND w.link_id = l.id
                               ORDER BY w.reviewed_at DESC, w.id DESC LIMIT 1) lr ON true
            WHERE {LiveLinkCondition} AND (@p::uuid IS NULL OR l.patient_id = @p::uuid) AND (@rep::uuid IS NULL OR l.report_id = @rep::uuid)
            ORDER BY r.collected_on DESC, r.accession_no, r.id
            """, r => new LiveReportSummary(r.GetGuid(0), r.GetString(1), r.GetGuid(2), r.GetInt16(3), r.GetGuid(4), Opt<Guid>(r, 5), r.GetGuid(6), r.GetString(7),
            r.GetBoolean(8), r.GetInt32(9), r.GetFieldValue<DateTimeOffset>(10), r.GetFieldValue<DateOnly>(11), r.GetFieldValue<DateOnly>(12), r.GetGuid(13), r.GetString(14),
            r.GetString(15), r.GetString(16), r.GetBoolean(17), r.GetBoolean(18), r.GetBoolean(19), r.GetBoolean(20), r.GetString(21), r.GetFieldValue<DateTimeOffset>(22),
            MapBlocked(r, 23), Opt<Guid>(r, 27), Opt<DateTimeOffset>(r, 28), r.GetBoolean(29), MapBlocked(r, 30), ReadFileOrder(r, 34, 35).Order), ct,
            ("me", CurrentStaff.Value), ("p", patient), ("rep", report));

    /// <summary>報告の取り込めていない訂正の印（結び付けによらない。照合できなかった報告にも付く。6.10 の2）。</summary>
    public async Task<LabBlockedMark?> BlockedOfReportAsync(Guid report, CancellationToken ct) =>
        (await Db.QueryAsync($"SELECT bc.at, bc.n, bc.reason, bc.rejection_id FROM orders.lab_report r CROSS JOIN LATERAL {BlockedOfReport()} bc WHERE r.id = @r",
            r => MapBlocked(r, 0), ct, ("r", report))).SingleOrDefault();

    /// <summary>患者の今の値（6.3 の CurrentPatientLabValues）。生きている結び付けの報告の、項目ごとの今の値だけ。期間は採取日。</summary>
    public Task<List<PatientLabValue>> CurrentPatientLabValuesAsync(Guid patient, DateOnly? from, DateOnly? before, CancellationToken ct) =>
        Db.QueryAsync($"""
            SELECT cur.id, cur.version_number, cur.correction_id IS NOT NULL, r.id, l.id, l.link_no, r.collected_on, {CurrentReportedOn}, s.id, s.code, s.name,
                cur.item_code, cur.item_name, cur.value_kind, cur.value_text, cur.value_numeric, cur.unit, cur.reference_low, cur.reference_high, cur.reference_text,
                cur.lab_flag, r.accession_no, cur.item_no
            FROM orders.lab_result_link l
            JOIN orders.lab_report r ON r.tenant_id = l.tenant_id AND r.id = l.report_id
            JOIN orders.lab_result_source s ON s.tenant_id = r.tenant_id AND s.id = r.source_id
            CROSS JOIN LATERAL {CurrentValuesOfReport} cur
            WHERE {LiveLinkCondition} AND l.patient_id = @p
              AND (@from::date IS NULL OR r.collected_on >= @from::date) AND (@before::date IS NULL OR r.collected_on < @before::date)
            ORDER BY r.collected_on DESC, 8 DESC, r.accession_no, r.id, cur.item_no
            """, r => new PatientLabValue(r.GetGuid(0), r.GetInt16(1), r.GetBoolean(2), r.GetGuid(3), r.GetGuid(4), r.GetInt16(5), r.GetFieldValue<DateOnly>(6),
            r.GetFieldValue<DateOnly>(7), r.GetGuid(8), r.GetString(9), r.GetString(10), r.GetString(11), r.GetString(12), r.GetString(13), r.GetString(14),
            Opt<decimal>(r, 15), r.GetString(16), Opt<decimal>(r, 17), Opt<decimal>(r, 18), r.GetString(19), r.GetString(20), r.GetString(21), r.GetInt16(22)), ct,
            ("p", patient), ("from", from), ("before", before));

    /// <summary>
    /// 引用した値のうち、その患者に結び付いている・結び付いていたことのある報告の値（record-quotations.md 4.2）。結び付いたことのない値・見つからない ID は返さない。
    /// 今の値かは決めない（<see cref="CurrentPatientLabValuesAsync"/> だけが決める）。
    /// </summary>
    public Task<List<QuotedResultRow>> QuotedResultsAsync(Guid patient, Guid[] results, CancellationToken ct) =>
        Db.QueryAsync($"""
            SELECT x.id, x.report_id, x.item_code, s.name, links.ids, links.numbers, bc.n > 0,
                -- 最も新しい拒否と同じ中身の、いちばん古い拒否（同じ中身の送り直しでは変わらず、別の中身なら変わる。documents.md 5.7）
                (SELECT f.rejection_id FROM orders.lab_result_import_rejection_report latest
                 JOIN orders.lab_result_import_rejection_report f ON f.tenant_id = latest.tenant_id AND f.report_id = latest.report_id AND f.content_sha256 = latest.content_sha256
                 JOIN orders.lab_result_import_rejection fj ON fj.tenant_id = f.tenant_id AND fj.id = f.rejection_id
                 WHERE latest.tenant_id = r.tenant_id AND latest.report_id = r.id AND latest.rejection_id = bc.rejection_id
                 ORDER BY fj.rejected_at, fj.id LIMIT 1),
                (SELECT max(u.unlinked_at) FROM orders.lab_result_unlink u WHERE u.tenant_id = r.tenant_id AND u.report_id = r.id AND u.patient_id = @p),
                ARRAY(SELECT DISTINCT w.link_id FROM orders.lab_result_review_item i JOIN orders.lab_result_review w ON w.tenant_id = i.tenant_id AND w.id = i.review_id
                      WHERE i.tenant_id = x.tenant_id AND i.result_id = x.id),
                ARRAY(SELECT DISTINCT w.link_id FROM orders.lab_result_review w WHERE w.tenant_id = r.tenant_id AND w.report_id = r.id)
            FROM orders.lab_result x
            JOIN orders.lab_report r ON r.tenant_id = x.tenant_id AND r.id = x.report_id
            JOIN orders.lab_result_source s ON s.tenant_id = r.tenant_id AND s.id = r.source_id
            CROSS JOIN LATERAL (SELECT array_agg(l.id ORDER BY l.link_no) AS ids, array_agg(l.link_no ORDER BY l.link_no) AS numbers
                                FROM orders.lab_result_link l WHERE l.tenant_id = r.tenant_id AND l.report_id = r.id AND l.patient_id = @p) links
            CROSS JOIN LATERAL {BlockedOfReport()} bc
            WHERE x.id = ANY(@ids) AND links.ids IS NOT NULL
            """, r => new QuotedResultRow(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetFieldValue<Guid[]>(4), r.GetFieldValue<short[]>(5), r.GetBoolean(6),
            Opt<Guid>(r, 7), Opt<DateTimeOffset>(r, 8)) { ReviewedOnLinks = r.GetFieldValue<Guid[]>(9), LinksWithReview = r.GetFieldValue<Guid[]>(10) }, ct,
            ("p", patient), ("ids", results));

    /// <summary>値の版の事実。その患者に結び付いたことのない値・見つからない ID は返さない。訂正で置き換わった版・取り消した結び付けも引ける。</summary>
    public Task<List<LabValueFactRow>> LabValueFactsAsync(Guid patient, Guid[] results, CancellationToken ct) =>
        Db.QueryAsync("""
            SELECT x.id, x.report_id, x.version_number, r.source_id, x.item_code, x.item_name, x.value_text, x.unit, r.collected_on, links.ids
            FROM orders.lab_result x
            JOIN orders.lab_report r ON r.tenant_id = x.tenant_id AND r.id = x.report_id
            CROSS JOIN LATERAL (SELECT array_agg(l.id) AS ids FROM orders.lab_result_link l WHERE l.tenant_id = r.tenant_id AND l.report_id = r.id AND l.patient_id = @p) links
            WHERE x.id = ANY(@ids) AND links.ids IS NOT NULL
            """, r => new LabValueFactRow(r.GetGuid(0), r.GetGuid(1), r.GetInt16(2), r.GetGuid(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7),
            r.GetFieldValue<DateOnly>(8), r.GetFieldValue<Guid[]>(9)), ct, ("p", patient), ("ids", results));

    /// <summary>その患者のどれかの報告に、取り込めなかった訂正として結び付く拒否の ID（渡したもののうち。documents.md 11節の X7）。</summary>
    public Task<List<(Guid Rejection, Guid Report)>> RejectionsOfReportsAsync(Guid[] rejections, CancellationToken ct) =>
        Db.QueryAsync("SELECT b.rejection_id, b.report_id FROM orders.lab_result_import_rejection_report b WHERE b.rejection_id = ANY(@ids)",
            r => (r.GetGuid(0), r.GetGuid(1)), ct, ("ids", rejections));

    /// <summary>届いたことのある項目の符号・名前・単位（値も患者も読まない）。</summary>
    public Task<List<LabItemSeenRow>> ItemsSeenAsync(CancellationToken ct) =>
        Db.QueryAsync("""
            SELECT DISTINCT r.source_id, x.item_code, x.item_name, x.unit
            FROM orders.lab_result x JOIN orders.lab_report r ON r.tenant_id = x.tenant_id AND r.id = x.report_id
            ORDER BY 1, 2, 3, 4
            """, r => new LabItemSeenRow(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3)), ct);

    // ---- 確認（5.4・6.5） ----

    private async Task<List<LabReviewRow>> ReviewsWhereAsync(string where, CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        var rows = await Db.QueryAsync($"""
            SELECT w.id, w.link_id, w.patient_id, w.report_id, w.reviewed_by, w.reviewed_at,
                (SELECT array_agg(i.result_id ORDER BY i.result_id) FROM orders.lab_result_review_item i WHERE i.tenant_id = w.tenant_id AND i.review_id = w.id)
            FROM orders.lab_result_review w WHERE {where} ORDER BY w.reviewed_at, w.id
            """, r => new LabReviewRow(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetGuid(3), r.GetGuid(4), r.GetFieldValue<DateTimeOffset>(5),
            r.IsDBNull(6) ? [] : r.GetFieldValue<Guid[]>(6)), ct, parameters);
        return rows;
    }

    public Task<List<LabReviewRow>> ReviewsOfReportAsync(Guid report, CancellationToken ct) => ReviewsWhereAsync("w.report_id = @r", ct, ("r", report));

    public async Task<LabReviewRow?> ReviewByRequestAsync(Guid reviewedBy, Guid requestId, CancellationToken ct) =>
        (await ReviewsWhereAsync("w.reviewed_by = @by AND w.request_id = @q", ct, ("by", reviewedBy), ("q", requestId))).SingleOrDefault();

    public async Task<(Guid Id, DateTimeOffset At)> InsertReviewAsync(LabResultLinkRow link, IReadOnlyList<Guid> resultIds, Guid requestId, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        var at = (await Db.QueryAsync("""
            INSERT INTO orders.lab_result_review (tenant_id, id, link_id, patient_id, report_id, reviewed_by, reviewed_at, item_count, request_id)
            VALUES (@t, @i, @l, @p, @r, @by, now(), @n, @q) RETURNING reviewed_at
            """, r => r.GetFieldValue<DateTimeOffset>(0), ct, ("t", TenantId), ("i", id), ("l", link.Id), ("p", link.PatientId), ("r", link.ReportId),
            ("by", CurrentStaff.Value), ("n", (short)resultIds.Count), ("q", requestId))).Single();
        await ExecAsync("""
            INSERT INTO orders.lab_result_review_item (tenant_id, review_id, result_id, report_id) SELECT @t, @i, x, @r FROM unnest(@ids) AS x
            """, ct, new NpgsqlParameter("t", TenantId), new NpgsqlParameter("i", id), new NpgsqlParameter("r", link.ReportId),
            Array("ids", NpgsqlDbType.Uuid, resultIds.ToArray()));
        return (id, at);
    }

    /// <summary>報告の今の値の ID（5.1）。</summary>
    public Task<List<Guid>> CurrentResultIdsAsync(Guid report, CancellationToken ct) =>
        Db.QueryAsync("""
            SELECT DISTINCT ON (x.item_code) x.id FROM orders.lab_result x WHERE x.report_id = @r ORDER BY x.item_code, x.version_number DESC
            """, r => r.GetGuid(0), ct, ("r", report));

    // ---- 報告の詳細（7.2） ----

    public Task<List<LabResultVersionRow>> ResultVersionsOfReportAsync(Guid report, CancellationToken ct) =>
        Db.QueryAsync("""
            SELECT x.id, x.item_code, x.item_name, x.version_number, x.correction_id, x.value_kind, x.value_text, x.value_numeric, x.unit, x.reference_low,
                x.reference_high, x.reference_text, x.lab_flag
            FROM orders.lab_result x WHERE x.report_id = @r ORDER BY x.item_no, x.version_number
            """, r => new LabResultVersionRow(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetInt16(3), Opt<Guid>(r, 4), r.GetString(5), r.GetString(6),
            Opt<decimal>(r, 7), r.GetString(8), Opt<decimal>(r, 9), Opt<decimal>(r, 10), r.GetString(11), r.GetString(12)), ct, ("r", report));

    public Task<List<LabReportRevisionRow>> RevisionsOfReportAsync(Guid report, CancellationToken ct) =>
        Db.QueryAsync("""
            SELECT 1::smallint, NULL::uuid, r.reported_on, i.imported_at, 0::smallint, 0::smallint FROM orders.lab_report r
            JOIN orders.lab_result_import i ON i.tenant_id = r.tenant_id AND i.id = r.import_id WHERE r.id = @r
            UNION ALL
            SELECT c.revision_no, c.id, c.reported_on, i.imported_at, c.changed_item_count, c.added_item_count FROM orders.lab_report_correction c
            JOIN orders.lab_result_import i ON i.tenant_id = c.tenant_id AND i.id = c.import_id WHERE c.report_id = @r
            ORDER BY 1
            """, r => new LabReportRevisionRow(r.GetInt16(0), Opt<Guid>(r, 1), r.GetFieldValue<DateOnly>(2), r.GetFieldValue<DateTimeOffset>(3), r.GetInt16(4),
            r.GetInt16(5)), ct, ("r", report));

    /// <summary>報告に当たる拒んだ訂正（7.2 の blockedCorrections。印の条件に当たるものだけ）。</summary>
    public Task<List<(Guid RejectionId, DateTimeOffset RejectedAt, string Reason)>> BlockedCorrectionsOfReportAsync(Guid report, CancellationToken ct) =>
        Db.QueryAsync("""
            SELECT b.rejection_id, j.rejected_at, b.reason
            FROM orders.lab_report r
            JOIN orders.lab_result_import_rejection_report b ON b.tenant_id = r.tenant_id AND b.report_id = r.id
            JOIN orders.lab_result_import_rejection j ON j.tenant_id = b.tenant_id AND j.id = b.rejection_id
            WHERE r.id = @r AND b.content_sha256 <> r.content_sha256
              AND NOT EXISTS (SELECT 1 FROM orders.lab_report_correction c WHERE c.tenant_id = b.tenant_id AND c.report_id = b.report_id AND c.content_sha256 = b.content_sha256)
              AND NOT EXISTS (SELECT 1 FROM orders.lab_report_correction c JOIN orders.lab_result_import ci ON ci.tenant_id = c.tenant_id AND ci.id = c.import_id
                              WHERE c.tenant_id = b.tenant_id AND c.report_id = b.report_id AND ci.imported_at > j.rejected_at)
            ORDER BY j.rejected_at DESC, j.id DESC
            """, r => (r.GetGuid(0), r.GetFieldValue<DateTimeOffset>(1), r.GetString(2)), ct, ("r", report));

    /// <summary>結び付けの指示の検査の名前（7.2 の orderedTests。指示の今の確定版の項目）。</summary>
    public Task<List<string>> OrderedTestsAsync(Guid labOrder, CancellationToken ct) =>
        Db.QueryAsync("""
            SELECT i.test_name FROM orders.lab_order_version v JOIN orders.lab_order_item i ON i.tenant_id = v.tenant_id AND i.content_id = v.content_id
            WHERE v.lab_order_id = @o AND NOT EXISTS (SELECT 1 FROM orders.lab_order_version n WHERE n.tenant_id = v.tenant_id AND n.supersedes_version_id = v.id)
            ORDER BY i.item_no
            """, r => r.GetString(0), ct, ("o", labOrder));

    // ---- 取消の知らせ（5.5・6.7） ----

    /// <summary>
    /// @me が確認したか、対応を指示したか（#536。結果への対応の設計メモ 6.7）、生きているときにその報告を引用した記録の版を刷った（documents.md 7.4.4、#550）、
    /// 取り消した結び付けで、@me がまだ既読にしていないもの。確認していない医師の行では、確認の日時は null。
    /// 加えて、同じ検体かもしれない別の報告が同じ患者に結び付いて生きていて、@me がその報告に同じように関わったもの（取り込みメモ 6.4.1。#1145）。
    /// どちらの側も、その結び付けだけでなく、同じ報告の同じ患者への前の結び付けに関わった場合を含む（#1199。LabResultMatching.InvolvedUpTo）。
    /// 取り消した報告が同じ患者に結び付け直されていても、結び付けや確認が取消より後でも出す（知らせを漏らさない側に倒す）。
    /// </summary>
    public async Task<List<UnlinkNoticeRow>> UnlinkNoticesForMeAsync(CancellationToken ct)
    {
        // 候補：まだ既読にしていない取消で、同じ患者のどれかの結び付けに @me が関わっているもの。相手に当たるかは、下で照合の規則を使って決める。
        var printed = await PrintedLinksOfMeAsync(ct);
        var candidates = await Db.QueryAsync($"""
            WITH mine AS (SELECT m.patient_id FROM orders.lab_result_link m WHERE {InvolvesMe("m")} OR m.id = ANY(@printed))
            SELECT l.id, r.id, l.link_no, u.patient_id, l.lab_order_id, r.collected_on, r.order_ref_text, {LabFileOrderRef.NumberedOrderSql("r")},
                coalesce((SELECT string_agg(cur.item_name, '・' ORDER BY cur.item_no) FROM {CurrentValuesOfReport} cur), ''),
                (SELECT max(w.reviewed_at) FROM orders.lab_result_review w WHERE w.tenant_id = l.tenant_id AND w.link_id = l.id AND w.reviewed_by = @me),
                u.unlinked_at, u.unlinked_by, u.reason
            FROM orders.lab_result_unlink u
            JOIN orders.lab_result_link l ON l.tenant_id = u.tenant_id AND l.id = u.link_id
            JOIN orders.lab_report r ON r.tenant_id = l.tenant_id AND r.id = l.report_id
            WHERE EXISTS (SELECT 1 FROM mine WHERE mine.patient_id = u.patient_id)
              AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink_ack a WHERE a.tenant_id = u.tenant_id AND a.link_id = u.link_id AND a.staff_id = @me)
            ORDER BY u.unlinked_at, r.id
            """, r => new UnlinkNoticeRow(MapLinkFacts(r, 0), r.GetString(8), Opt<DateTimeOffset>(r, 9), r.GetFieldValue<DateTimeOffset>(10), r.GetGuid(11), r.GetString(12)),
            ct, ("me", CurrentStaff.Value), ("printed", printed));

        var patients = candidates.Select(c => c.PatientId).Distinct().ToList();
        var involved = (patients.Count == 0 ? [] : await LinksInvolvingMeAsync(patients, printed, ct)).ToLookup(l => l.Link.PatientId);
        var live = (await LiveLinksOfPatientsAsync(patients, ct)).ToLookup(l => l.Link.PatientId);
        var result = new List<UnlinkNoticeRow>();
        foreach (var candidate in candidates)
        {
            var remaining = RemainingAfter(candidate.Link, live[candidate.PatientId]);
            (bool This, bool Remaining) By(Func<MyLinkRow, bool> how)
            {
                var mine = involved[candidate.PatientId].Where(how).Select(l => l.Link).ToList();
                return (LabResultMatching.InvolvedUpTo(candidate.Link, mine), remaining.Any(x => LabResultMatching.InvolvedUpTo(x.Row.Link, mine)));
            }

            var (reviewed, printing) = (By(l => l.ReviewedOrInstructed), By(l => l.Printed));
            if (reviewed.This || reviewed.Remaining || printing.This || printing.Remaining)
            {
                result.Add(candidate with
                {
                    ByThisReport = reviewed.This || printing.This,
                    ReviewedOrInstructed = reviewed.This || reviewed.Remaining,
                    Printed = printing.This || printing.Remaining,
                    Remaining = remaining,
                    NowLinkedToThisPatient = live[candidate.PatientId].Any(l => l.Link.ReportId == candidate.ReportId),
                });
            }
        }

        return result;
    }

    public async Task<(Guid LinkId, Guid PatientId, DateTimeOffset AckedAt)?> UnlinkAckByRequestAsync(Guid requestId, CancellationToken ct) =>
        (await Db.QueryAsync("SELECT a.link_id, a.patient_id, a.acked_at FROM orders.lab_result_unlink_ack a WHERE a.staff_id = @me AND a.request_id = @q",
            r => ((Guid, Guid, DateTimeOffset)?)(r.GetGuid(0), r.GetGuid(1), r.GetFieldValue<DateTimeOffset>(2)), ct, ("me", CurrentStaff.Value), ("q", requestId)))
        .SingleOrDefault();

    public async Task<DateTimeOffset?> UnlinkAckedAtAsync(Guid link, CancellationToken ct) =>
        (await Db.QueryAsync("SELECT a.acked_at FROM orders.lab_result_unlink_ack a WHERE a.link_id = @l AND a.staff_id = @me",
            r => (DateTimeOffset?)r.GetFieldValue<DateTimeOffset>(0), ct, ("l", link), ("me", CurrentStaff.Value))).SingleOrDefault();

    public async Task<bool> ReviewedLinkAsync(Guid link, CancellationToken ct) =>
        (await Db.QueryAsync("SELECT EXISTS (SELECT 1 FROM orders.lab_result_review w WHERE w.link_id = @l AND w.reviewed_by = @me)", r => r.GetBoolean(0), ct,
            ("l", link), ("me", CurrentStaff.Value))).Single();

    public async Task<DateTimeOffset> InsertUnlinkAckAsync(Guid link, Guid patient, Guid requestId, CancellationToken ct) =>
        (await Db.QueryAsync("""
            INSERT INTO orders.lab_result_unlink_ack (tenant_id, link_id, staff_id, patient_id, acked_at, request_id) VALUES (@t, @l, @me, @p, now(), @q) RETURNING acked_at
            """, r => r.GetFieldValue<DateTimeOffset>(0), ct, ("t", TenantId), ("l", link), ("me", CurrentStaff.Value), ("p", patient), ("q", requestId))).Single();

    // ---- 取り込めていない訂正の知らせの既読（5.7・6.10 の4） ----

    public async Task<byte[]?> RejectionReportShaAsync(Guid rejection, Guid report, CancellationToken ct) =>
        (await Db.QueryAsync("SELECT b.content_sha256 FROM orders.lab_result_import_rejection_report b WHERE b.rejection_id = @j AND b.report_id = @r",
            r => r.GetFieldValue<byte[]>(0), ct, ("j", rejection), ("r", report))).SingleOrDefault();

    public async Task<(Guid RejectionId, Guid ReportId, DateTimeOffset AckedAt)?> BlockedAckByRequestAsync(Guid requestId, CancellationToken ct) =>
        (await Db.QueryAsync("SELECT a.rejection_id, a.report_id, a.acked_at FROM orders.lab_result_blocked_correction_ack a WHERE a.staff_id = @me AND a.request_id = @q",
            r => ((Guid, Guid, DateTimeOffset)?)(r.GetGuid(0), r.GetGuid(1), r.GetFieldValue<DateTimeOffset>(2)), ct, ("me", CurrentStaff.Value), ("q", requestId)))
        .SingleOrDefault();

    /// <summary>同じ報告で同じ中身の子の行のどれかを、@me が既読にしているか（5.7）。</summary>
    public async Task<DateTimeOffset?> BlockedAckedAtAsync(Guid report, byte[] sha, CancellationToken ct) =>
        (await Db.QueryAsync("""
            SELECT min(a.acked_at) FROM orders.lab_result_blocked_correction_ack a
            JOIN orders.lab_result_import_rejection_report b ON b.tenant_id = a.tenant_id AND b.rejection_id = a.rejection_id AND b.report_id = a.report_id
            WHERE a.report_id = @r AND a.staff_id = @me AND b.content_sha256 = @sha
            """, r => r.IsDBNull(0) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(0), ct, ("r", report), ("me", CurrentStaff.Value), ("sha", sha))).Single();

    public async Task<DateTimeOffset> InsertBlockedAckAsync(Guid rejection, Guid report, LabResultLinkRow link, Guid requestId, CancellationToken ct) =>
        (await Db.QueryAsync("""
            INSERT INTO orders.lab_result_blocked_correction_ack (tenant_id, rejection_id, report_id, staff_id, link_id, patient_id, acked_at, request_id)
            VALUES (@t, @j, @r, @me, @l, @p, now(), @q) RETURNING acked_at
            """, r => r.GetFieldValue<DateTimeOffset>(0), ct, ("t", TenantId), ("j", rejection), ("r", report), ("me", CurrentStaff.Value), ("l", link.Id),
            ("p", link.PatientId), ("q", requestId))).Single();
}
