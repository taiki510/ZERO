using System.Data.Common;
using Npgsql;
using NpgsqlTypes;
using Zero.Kernel.Identifiers;
using Zero.Modules.Records;

namespace Zero.Modules.Orders;

// 検査結果の取り込みと照合の表の読み書き（docs/specs/lab-results-import.md 5・6節、#533）。処方・検査の指示と同じく、作業の単位の接続とトランザクションで
// SQL を直に流す（OrdersDbContext の注釈）。時刻は DB の now()。職員の列は ICurrentUser から入れる。医療機関の列は ITenantContext から入れ、行単位のセキュリティが照らす。

internal sealed record LabResultSourceRow(Guid Id, string Code, string Name, string Format, bool Active, DateTimeOffset UpdatedAt);

internal sealed record LabResultImportRow(Guid Id, Guid SourceId, byte[] FileSha256, int FileSize, string FileName, int ResultRowCount, int ReportCount, int NewReportCount,
    int LinkedCount, int UnmatchedCount, int DuplicateReportCount, Guid ImportedBy, DateTimeOffset ImportedAt, Guid RequestId, int CorrectedReportCount);

/// <summary>
/// 報告の行。OrderRefText は届いた文字のまま（訂正の識別の欄の比べと、画面に出す文字だけが使う）。指す指示は FileOrder（<see cref="LabFileOrderRef.Read"/> で解いたもの）を使う。
/// </summary>
internal sealed record LabReportRow(Guid Id, Guid SourceId, string AccessionNo, Guid ImportId, string? OrderRefText, string? PatientNumberText, string? SubjectName,
    string SubjectNameKana, DateOnly SubjectBirthDate, string SubjectSex, DateOnly CollectedOn, DateOnly ReportedOn, string InitialOutcome, string? UnmatchedReason, LabFileOrderRef FileOrder);

internal sealed record LabResultValueRow(Guid Id, string ItemCode, string ItemName, string ValueKind, LabResultValue Value, LabResultUnit Unit, decimal? ReferenceLow,
    decimal? ReferenceHigh, string ReferenceText, string LabFlag);

internal sealed record LabResultLinkRow(Guid Id, Guid ReportId, short LinkNo, Guid PatientId, Guid? LabOrderId, Guid ReviewerStaffId, string Method, int DemographicsVersion,
    bool IdentityDiffer, string? Reason, Guid LinkedBy, DateTimeOffset LinkedAt, Guid? RequestId);

/// <summary>患者の、取り消した結び付け（同じ検体の送り直しの照らし 6.2.1 と、その知らせ 7.4・7.7 に出す中身）。</summary>
internal sealed record PatientUndoneLinkRow(LabResultMatching.LinkFacts Link, string SourceName, string AccessionNo, DateTimeOffset UnlinkedAt, Guid UnlinkedBy, string Reason,
    bool NowLinkedToThisPatient);

internal sealed record LabResultUnlinkRow(Guid LinkId, Guid ReportId, Guid PatientId, string Reason, Guid UnlinkedBy, DateTimeOffset UnlinkedAt, Guid RequestId);

/// <summary>照合に使う検査の指示の事実（今の確定版の書き手、取消の有無）。</summary>
internal sealed record LabOrderMatchFacts(Guid Id, Guid PatientId, Guid EncounterId, DateOnly ServiceDate, Guid? CurrentAuthor, bool Cancelled)
{
    public bool Finalized => CurrentAuthor is not null || Cancelled;
}

/// <summary>拒んだ取り込みの1行（5.5・7.1）。</summary>
internal sealed record LabImportRejectionRow(Guid Id, string Code, int? Line, string? Field, string? AccessionNo, Guid RejectedBy, DateTimeOffset RejectedAt);

/// <summary>結び付けが指す検査の指示の、診療日・今の版の書き手・検査の名前（7.7）。</summary>
internal sealed record LinkedLabOrder(DateOnly ServiceDate, Guid Author, IReadOnlyList<string> TestNames);

/// <summary>照合できなかった一覧の1行（7.3）。</summary>
internal sealed record UnmatchedReportRow(LabReportRow Report, string SourceName, DateTimeOffset ImportedAt, string ItemNames, bool HasUrgentFlag, bool HasAbnormalFlag,
    DateTimeOffset? UnlinkedAt, LabBlockedMark? Blocked);

/// <summary>新しく入れる報告（取り込みの7）。</summary>
internal sealed record NewLabReport(Guid Id, string AccessionNo, string? OrderRefText, string? PatientNumberText, string? SubjectName, string SubjectNameKana,
    DateOnly SubjectBirthDate, string SubjectSex, DateOnly CollectedOn, DateOnly ReportedOn, byte[] ContentSha256, string InitialOutcome, string? UnmatchedReason);

/// <summary>新しく入れる結果の値。</summary>
internal sealed record NewLabResult(Guid ReportId, string ItemCode, string ItemName, string ValueKind, LabResultValue Value, LabResultUnit Unit, decimal? ReferenceLow,
    decimal? ReferenceHigh, string ReferenceText, string LabFlag, short ItemNo, short VersionNumber = 1, Guid? CorrectionId = null);

/// <summary>新しく入れる結び付け。</summary>
internal sealed record NewLabResultLink(Guid ReportId, short LinkNo, Guid PatientId, Guid? LabOrderId, Guid ReviewerStaffId, string Method, int DemographicsVersion,
    bool IdentityDiffer, string? Reason, Guid? RequestId);

internal sealed partial class LabResultStore(PrescriptionStore db, IRecordVersionLabUses recordUses)
{
    private PrescriptionStore Db => db;

    public StaffId CurrentStaff => db.CurrentStaff;

    public Guid TenantId => db.TenantId;

    private static string? NullableString(DbDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    private static T? Nullable<T>(DbDataReader r, int i)
        where T : struct => r.IsDBNull(i) ? null : r.GetFieldValue<T>(i);

    private async Task<NpgsqlBatch> BatchAsync(string sql, CancellationToken ct, params NpgsqlParameter[] parameters)
    {
        var unitOfWork = db.UnitOfWork;
        await unitOfWork.BeginAsync(ct);
        var command = new NpgsqlBatchCommand(sql);
        command.Parameters.AddRange(parameters);
        return new NpgsqlBatch((NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction) { BatchCommands = { command } };
    }

    private async Task<int> ExecAsync(string sql, CancellationToken ct, params NpgsqlParameter[] parameters)
    {
        await using var batch = await BatchAsync(sql, ct, parameters);
        return await batch.ExecuteNonQueryAsync(ct);
    }

    private static NpgsqlParameter Array(string name, NpgsqlDbType type, object values) => new(name, NpgsqlDbType.Array | type) { Value = values };

    /// <summary>取り込む日（DB の now() の日本の日付。3.2）。トランザクションの開始の時刻から決める。</summary>
    public async Task<DateOnly> ImportDateAsync(CancellationToken ct) =>
        (await db.QueryAsync("SELECT (now() AT TIME ZONE 'Asia/Tokyo')::date", r => r.GetFieldValue<DateOnly>(0), ct)).Single();

    /// <summary>医療機関の取り込みの勧告ロック（同じ医療機関の取り込みを1件ずつにする。6.1 の3）。</summary>
    public Task LockImportsAsync(CancellationToken ct) =>
        db.QueryAsync("SELECT pg_advisory_xact_lock(hashtextextended('orders.lab-result-import:' || @t, 0))", _ => 0, ct, ("t", TenantId.ToString()));

    /// <summary>報告の勧告ロック（同じ報告の結び付け・取消を1件ずつにする。6.3・6.4）。</summary>
    public Task LockReportAsync(Guid report, CancellationToken ct) =>
        db.QueryAsync("SELECT pg_advisory_xact_lock(hashtextextended(@prefix || @t || ':' || @r, @seed))", _ => 0, ct,
            ("prefix", OrdersModule.LabReportLockPrefix), ("t", TenantId.ToString()), ("r", report.ToString()), ("seed", OrdersModule.LabReportLockSeed));

    // ---- 検査会社（5.1） ----

    private const string SourceColumns = "s.id, s.code, s.name, s.format, s.active, s.updated_at";

    private static LabResultSourceRow MapSource(DbDataReader r) =>
        new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetBoolean(4), r.GetFieldValue<DateTimeOffset>(5));

    public Task<List<LabResultSourceRow>> SourcesAsync(CancellationToken ct) =>
        db.QueryAsync($"SELECT {SourceColumns} FROM orders.lab_result_source s ORDER BY s.code", MapSource, ct);

    public async Task<LabResultSourceRow?> SourceByCodeAsync(string code, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {SourceColumns} FROM orders.lab_result_source s WHERE s.code = @c", MapSource, ct, ("c", code))).SingleOrDefault();

    public async Task<LabResultSourceRow?> SourceAsync(Guid id, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {SourceColumns} FROM orders.lab_result_source s WHERE s.id = @i FOR UPDATE", MapSource, ct, ("i", id))).SingleOrDefault();

    public Task InsertSourceAsync(Guid id, string code, string name, string format, bool active, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO orders.lab_result_source (tenant_id, id, code, name, format, active, updated_at, updated_by)
            VALUES (@t, @i, @c, @n, @f, @a, now(), @by)
            """, ct, ("t", TenantId), ("i", id), ("c", code), ("n", name), ("f", format), ("a", active), ("by", CurrentStaff.Value));

    public Task UpdateSourceAsync(Guid id, string name, bool active, CancellationToken ct) =>
        db.ExecAsync("UPDATE orders.lab_result_source SET name = @n, active = @a, updated_at = now(), updated_by = @by WHERE id = @i", ct,
            ("i", id), ("n", name), ("a", active), ("by", CurrentStaff.Value));

    // ---- 取り込み（5.2） ----

    private const string ImportColumns = """
        i.id, i.source_id, i.file_sha256, i.file_size, i.file_name, i.result_row_count, i.report_count, i.new_report_count, i.linked_count, i.unmatched_count,
        i.duplicate_report_count, i.imported_by, i.imported_at, i.request_id, i.corrected_report_count
        """;

    private static LabResultImportRow MapImport(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetFieldValue<byte[]>(2), r.GetInt32(3), r.GetString(4), r.GetInt32(5), r.GetInt32(6), r.GetInt32(7), r.GetInt32(8),
            r.GetInt32(9), r.GetInt32(10), r.GetGuid(11), r.GetFieldValue<DateTimeOffset>(12), r.GetGuid(13), r.GetInt32(14));

    public async Task<LabResultImportRow?> ImportByRequestAsync(Guid importedBy, Guid requestId, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {ImportColumns} FROM orders.lab_result_import i WHERE i.imported_by = @by AND i.request_id = @q", MapImport, ct,
            ("by", importedBy), ("q", requestId))).SingleOrDefault();

    public async Task<LabResultImportRow?> ImportByShaAsync(byte[] sha, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {ImportColumns} FROM orders.lab_result_import i WHERE i.file_sha256 = @s", MapImport, ct, ("s", sha))).SingleOrDefault();

    public Task<List<(LabResultImportRow Import, string SourceCode, string SourceName)>> ImportsAsync(int limit, CancellationToken ct) =>
        db.QueryAsync($"""
            SELECT {ImportColumns}, s.code, s.name FROM orders.lab_result_import i
            JOIN orders.lab_result_source s ON s.tenant_id = i.tenant_id AND s.id = i.source_id
            ORDER BY i.imported_at DESC, i.id LIMIT @l
            """, r => (MapImport(r), r.GetString(15), r.GetString(16)), ct, ("l", limit));

    public Task InsertImportAsync(Guid id, Guid source, byte[] sha, int size, string fileName, string batchId, DateTimeOffset fileCreatedAt, int resultRows,
        int reports, int newReports, int linked, int unmatched, int duplicates, int corrected, Guid requestId, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO orders.lab_result_import (tenant_id, id, source_id, file_sha256, file_size, file_name, sender_batch_id, file_created_at, result_row_count,
                report_count, new_report_count, linked_count, unmatched_count, duplicate_report_count, corrected_report_count, imported_by, imported_at, request_id)
            VALUES (@t, @i, @s, @sha, @size, @name, @batch, @created, @rows, @reports, @new, @linked, @unmatched, @dup, @corr, @by, now(), @q)
            """, ct, ("t", TenantId), ("i", id), ("s", source), ("sha", sha), ("size", size), ("name", fileName), ("batch", batchId), ("created", fileCreatedAt.ToUniversalTime()),
            ("rows", resultRows), ("reports", reports), ("new", newReports), ("linked", linked), ("unmatched", unmatched), ("dup", duplicates), ("corr", corrected), ("by", CurrentStaff.Value),
            ("q", requestId));

    /// <summary>
    /// 拒んだ取り込みを残す（5.5、8節）。符号・行・欄・受付番号と、ファイルが読めたときはその大きさと要約値。ファイルの名前・氏名・値は持たない。
    /// 取り込みのトランザクションを取り消した後の、新しいトランザクションで呼ぶ。
    /// </summary>
    public Task InsertImportRejectionAsync(Guid id, string code, int? line, string? field, string? accessionNo, int? fileSize, byte[]? fileSha256,
        CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO orders.lab_result_import_rejection (tenant_id, id, code, line_no, field_name, accession_no, file_size, file_sha256, rejected_by, rejected_at)
            VALUES (@t, @i, @c, @l::integer, @f::text, @a::text, @size::integer, @sha::bytea, @by, now())
            """, ct, ("t", TenantId), ("i", id), ("c", code), ("l", line), ("f", field), ("a", accessionNo), ("size", fileSize), ("sha", fileSha256),
            ("by", CurrentStaff.Value));

    /// <summary>拒んだ取り込みの行（新しい順。7.1）。ファイルの大きさ・要約値は出さない（調べるときに DB で見る）。</summary>
    public Task<List<LabImportRejectionRow>> ImportRejectionsAsync(int limit, CancellationToken ct) =>
        db.QueryAsync("""
            SELECT j.id, j.code, j.line_no, j.field_name, j.accession_no, j.rejected_by, j.rejected_at FROM orders.lab_result_import_rejection j
            ORDER BY j.rejected_at DESC, j.id LIMIT @l
            """, r => new LabImportRejectionRow(r.GetGuid(0), r.GetString(1), Nullable<int>(r, 2), NullableString(r, 3), NullableString(r, 4), r.GetGuid(5),
            r.GetFieldValue<DateTimeOffset>(6)), ct, ("l", limit));

    // ---- 報告と値（5.3） ----

    private static readonly string ReportColumns = $"""
        r.id, r.source_id, r.accession_no, r.import_id, r.order_ref_text, r.patient_number_text, r.subject_name, r.subject_name_kana, r.subject_birth_date,
        r.subject_sex, r.collected_on, r.reported_on, r.initial_outcome, r.unmatched_reason, {LabFileOrderRef.NumberedOrderSql("r")}
        """;

    private static LabReportRow MapReport(DbDataReader r, int o = 0) =>
        new(r.GetGuid(o), r.GetGuid(o + 1), r.GetString(o + 2), r.GetGuid(o + 3), NullableString(r, o + 4), NullableString(r, o + 5), NullableString(r, o + 6),
            r.GetString(o + 7), r.GetFieldValue<DateOnly>(o + 8), r.GetString(o + 9), r.GetFieldValue<DateOnly>(o + 10), r.GetFieldValue<DateOnly>(o + 11),
            r.GetString(o + 12), NullableString(r, o + 13), ReadFileOrder(r, o + 4, o + 14));

    /// <summary>届いた指示の識別子の文字（<paramref name="text"/> 列目）と、番号として引いた指示（<paramref name="numbered"/> 列目。<see cref="LabFileOrderRef.NumberedOrderSql"/>）から読む。</summary>
    private static LabFileOrderRef ReadFileOrder(DbDataReader r, int text, int numbered) =>
        LabFileOrderRef.Read(NullableString(r, text), _ => Nullable<Guid>(r, numbered) is { } id ? LabOrderId.From(id) : null);

    /// <summary>
    /// 依頼番号の指示（この医療機関で付けた番号だけ。取消した指示を含む）。番号の行は追記だけで後から変わらないので、ロックの前に引いてよい
    /// （取り込みが、ロックする受付を決めるのに使う。引いた後に付いた番号は「ない」と読む：その番号の紙はまだ検査会社に渡っていない）。
    /// </summary>
    public async Task<Dictionary<LabOrderNumber, LabOrderId>> OrdersByNumberAsync(IReadOnlyCollection<LabOrderNumber> numbers, CancellationToken ct)
    {
        var result = new Dictionary<LabOrderNumber, LabOrderId>();
        if (numbers.Count == 0)
        {
            return result;
        }

        await using var batch = await BatchAsync("SELECT n.number, n.lab_order_id FROM orders.lab_order_number n WHERE n.number = ANY(@n)", ct,
            Array("n", NpgsqlDbType.Bigint, numbers.Select(n => n.Value).Distinct().ToArray()));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result[LabOrderNumber.FromValue(reader.GetInt64(0))] = LabOrderId.From(reader.GetGuid(1));
        }

        return result;
    }

    public async Task<LabReportRow?> ReportAsync(Guid id, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {ReportColumns} FROM orders.lab_report r WHERE r.id = @i", r => MapReport(r), ct, ("i", id))).SingleOrDefault();

    public async Task InsertReportsAsync(Guid source, Guid import, IReadOnlyList<NewLabReport> reports, CancellationToken ct)
    {
        if (reports.Count == 0)
        {
            return;
        }

        await ExecAsync("""
            INSERT INTO orders.lab_report (tenant_id, id, source_id, accession_no, import_id, order_ref_text, patient_number_text, subject_name, subject_name_kana,
                subject_birth_date, subject_sex, collected_on, reported_on, content_sha256, initial_outcome, unmatched_reason)
            SELECT @t, x.id, @s, x.acc, @imp, x.ord, x.pn, x.name, x.kana, x.birth, x.sex, x.col, x.rep, x.sha, x.outcome, x.reason
            FROM unnest(@id, @acc, @ord, @pn, @name, @kana, @birth, @sex, @col, @rep, @sha, @outcome, @reason)
                AS x(id, acc, ord, pn, name, kana, birth, sex, col, rep, sha, outcome, reason)
            """, ct,
            new NpgsqlParameter("t", TenantId), new NpgsqlParameter("s", source), new NpgsqlParameter("imp", import),
            Array("id", NpgsqlDbType.Uuid, reports.Select(r => r.Id).ToArray()),
            Array("acc", NpgsqlDbType.Text, reports.Select(r => r.AccessionNo).ToArray()),
            Array("ord", NpgsqlDbType.Text, reports.Select(r => r.OrderRefText).ToArray()),
            Array("pn", NpgsqlDbType.Text, reports.Select(r => r.PatientNumberText).ToArray()),
            Array("name", NpgsqlDbType.Text, reports.Select(r => r.SubjectName).ToArray()),
            Array("kana", NpgsqlDbType.Text, reports.Select(r => r.SubjectNameKana).ToArray()),
            Array("birth", NpgsqlDbType.Date, reports.Select(r => r.SubjectBirthDate).ToArray()),
            Array("sex", NpgsqlDbType.Text, reports.Select(r => r.SubjectSex).ToArray()),
            Array("col", NpgsqlDbType.Date, reports.Select(r => r.CollectedOn).ToArray()),
            Array("rep", NpgsqlDbType.Date, reports.Select(r => r.ReportedOn).ToArray()),
            Array("sha", NpgsqlDbType.Bytea, reports.Select(r => r.ContentSha256).ToArray()),
            Array("outcome", NpgsqlDbType.Text, reports.Select(r => r.InitialOutcome).ToArray()),
            Array("reason", NpgsqlDbType.Text, reports.Select(r => r.UnmatchedReason).ToArray()));
    }

    public async Task InsertResultsAsync(Guid import, IReadOnlyList<NewLabResult> results, CancellationToken ct)
    {
        if (results.Count == 0)
        {
            return;
        }

        await ExecAsync("""
            INSERT INTO orders.lab_result (tenant_id, id, report_id, item_code, item_name, version_number, value_kind, value_text, value_numeric, unit,
                reference_low, reference_high, reference_text, lab_flag, import_id, correction_id, item_no)
            SELECT @t, gen_random_uuid(), x.rep, x.code, x.name, x.ver, x.kind, x.vt, x.vn, x.unit, x.lo, x.hi, x.rt, x.flag, @imp, x.corr, x.no
            FROM unnest(@rep, @code, @name, @kind, @vt, @vn, @unit, @lo, @hi, @rt, @flag, @ver, @corr, @no)
                AS x(rep, code, name, kind, vt, vn, unit, lo, hi, rt, flag, ver, corr, no)
            """, ct,
            new NpgsqlParameter("t", TenantId), new NpgsqlParameter("imp", import),
            Array("rep", NpgsqlDbType.Uuid, results.Select(r => r.ReportId).ToArray()),
            Array("code", NpgsqlDbType.Text, results.Select(r => r.ItemCode).ToArray()),
            Array("name", NpgsqlDbType.Text, results.Select(r => r.ItemName).ToArray()),
            Array("kind", NpgsqlDbType.Text, results.Select(r => r.ValueKind).ToArray()),
            Array("vt", NpgsqlDbType.Text, results.Select(r => r.Value.Text).ToArray()),
            Array("vn", NpgsqlDbType.Numeric, results.Select(r => r.Value.Numeric).ToArray()),
            Array("unit", NpgsqlDbType.Text, results.Select(r => r.Unit.Text).ToArray()),
            Array("lo", NpgsqlDbType.Numeric, results.Select(r => r.ReferenceLow).ToArray()),
            Array("hi", NpgsqlDbType.Numeric, results.Select(r => r.ReferenceHigh).ToArray()),
            Array("rt", NpgsqlDbType.Text, results.Select(r => r.ReferenceText).ToArray()),
            Array("flag", NpgsqlDbType.Text, results.Select(r => r.LabFlag).ToArray()),
            Array("ver", NpgsqlDbType.Smallint, results.Select(r => r.VersionNumber).ToArray()),
            Array("corr", NpgsqlDbType.Uuid, results.Select(r => r.CorrectionId).ToArray()),
            Array("no", NpgsqlDbType.Smallint, results.Select(r => r.ItemNo).ToArray()));
    }

    public Task<List<LabResultValueRow>> ResultsOfReportAsync(Guid report, CancellationToken ct) =>
        db.QueryAsync("""
            SELECT x.id, x.item_code, x.item_name, x.value_kind, x.value_text, x.value_numeric, x.unit, x.reference_low, x.reference_high, x.reference_text, x.lab_flag
            FROM orders.lab_result x WHERE x.report_id = @r ORDER BY x.item_no, x.version_number
            """, r => new LabResultValueRow(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), new LabResultValue(r.GetString(4), Nullable<decimal>(r, 5)),
            new LabResultUnit(r.GetString(6)), Nullable<decimal>(r, 7), Nullable<decimal>(r, 8), r.GetString(9), r.GetString(10)), ct, ("r", report));

    // ---- 結び付けと取消（5.4） ----

    private const string LinkColumns = """
        l.id, l.report_id, l.link_no, l.patient_id, l.lab_order_id, l.reviewer_staff_id, l.method, l.demographics_version, l.identity_differ, l.reason,
        l.linked_by, l.linked_at, l.request_id
        """;

    private static LabResultLinkRow MapLink(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetInt16(2), r.GetGuid(3), Nullable<Guid>(r, 4), r.GetGuid(5), r.GetString(6), r.GetInt32(7), r.GetBoolean(8),
            NullableString(r, 9), r.GetGuid(10), r.GetFieldValue<DateTimeOffset>(11), Nullable<Guid>(r, 12));

    private const string UnlinkColumns = "u.link_id, u.report_id, u.patient_id, u.reason, u.unlinked_by, u.unlinked_at, u.request_id";

    private static LabResultUnlinkRow MapUnlink(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetString(3), r.GetGuid(4), r.GetFieldValue<DateTimeOffset>(5), r.GetGuid(6));

    public Task<List<LabResultLinkRow>> LinksOfReportAsync(Guid report, CancellationToken ct) =>
        db.QueryAsync($"SELECT {LinkColumns} FROM orders.lab_result_link l WHERE l.report_id = @r ORDER BY l.link_no", MapLink, ct, ("r", report));

    public Task<List<LabResultUnlinkRow>> UnlinksOfReportAsync(Guid report, CancellationToken ct) =>
        db.QueryAsync($"SELECT {UnlinkColumns} FROM orders.lab_result_unlink u WHERE u.report_id = @r", MapUnlink, ct, ("r", report));

    public async Task<LabResultLinkRow?> LinkByRequestAsync(Guid linkedBy, Guid requestId, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {LinkColumns} FROM orders.lab_result_link l WHERE l.linked_by = @by AND l.request_id = @q", MapLink, ct,
            ("by", linkedBy), ("q", requestId))).SingleOrDefault();

    public async Task<LabResultUnlinkRow?> UnlinkByRequestAsync(Guid unlinkedBy, Guid requestId, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {UnlinkColumns} FROM orders.lab_result_unlink u WHERE u.unlinked_by = @by AND u.request_id = @q", MapUnlink, ct,
            ("by", unlinkedBy), ("q", requestId))).SingleOrDefault();

    public async Task InsertLinksAsync(IReadOnlyList<NewLabResultLink> links, CancellationToken ct)
    {
        if (links.Count == 0)
        {
            return;
        }

        await ExecAsync("""
            INSERT INTO orders.lab_result_link (tenant_id, id, report_id, link_no, patient_id, lab_order_id, reviewer_staff_id, method, demographics_version,
                identity_differ, reason, linked_by, linked_at, request_id)
            SELECT @t, gen_random_uuid(), x.rep, x.no, x.pat, x.ord, x.rev, x.method, x.dv, x.differ, x.reason, @by, now(), x.req
            FROM unnest(@rep, @no, @pat, @ord, @rev, @method, @dv, @differ, @reason, @req) AS x(rep, no, pat, ord, rev, method, dv, differ, reason, req)
            """, ct,
            new NpgsqlParameter("t", TenantId), new NpgsqlParameter("by", CurrentStaff.Value),
            Array("rep", NpgsqlDbType.Uuid, links.Select(l => l.ReportId).ToArray()),
            Array("no", NpgsqlDbType.Smallint, links.Select(l => l.LinkNo).ToArray()),
            Array("pat", NpgsqlDbType.Uuid, links.Select(l => l.PatientId).ToArray()),
            Array("ord", NpgsqlDbType.Uuid, links.Select(l => l.LabOrderId).ToArray()),
            Array("rev", NpgsqlDbType.Uuid, links.Select(l => l.ReviewerStaffId).ToArray()),
            Array("method", NpgsqlDbType.Text, links.Select(l => l.Method).ToArray()),
            Array("dv", NpgsqlDbType.Integer, links.Select(l => l.DemographicsVersion).ToArray()),
            Array("differ", NpgsqlDbType.Boolean, links.Select(l => l.IdentityDiffer).ToArray()),
            Array("reason", NpgsqlDbType.Text, links.Select(l => l.Reason).ToArray()),
            Array("req", NpgsqlDbType.Uuid, links.Select(l => l.RequestId).ToArray()));
    }

    public Task InsertUnlinkAsync(LabResultLinkRow link, string reason, Guid requestId, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO orders.lab_result_unlink (tenant_id, link_id, report_id, patient_id, reason, unlinked_by, unlinked_at, request_id)
            VALUES (@t, @l, @r, @p, @reason, @by, now(), @q)
            """, ct, ("t", TenantId), ("l", link.Id), ("r", link.ReportId), ("p", link.PatientId), ("reason", reason), ("by", CurrentStaff.Value), ("q", requestId));

    // ---- 照合の材料 ----

    /// <summary>
    /// 検査の指示の照合の事実（6.2 の5・7〜9・11）。見えない指示（別の医療機関）は入らない。今の確定版の書き手は、取消していない最新の版の書き手。
    /// </summary>
    public async Task<Dictionary<Guid, LabOrderMatchFacts>> OrderFactsAsync(IReadOnlyCollection<Guid> orders, CancellationToken ct)
    {
        var result = new Dictionary<Guid, LabOrderMatchFacts>();
        if (orders.Count == 0)
        {
            return result;
        }

        await using var batch = await BatchAsync("""
            SELECT o.id, o.patient_id, o.encounter_id, o.service_date,
                (SELECT v.author FROM orders.lab_order_version v WHERE v.tenant_id = o.tenant_id AND v.lab_order_id = o.id
                   AND NOT EXISTS (SELECT 1 FROM orders.lab_order_version n WHERE n.tenant_id = v.tenant_id AND n.supersedes_version_id = v.id)
                   AND NOT EXISTS (SELECT 1 FROM orders.lab_order_cancellation x WHERE x.tenant_id = v.tenant_id AND x.lab_order_id = v.lab_order_id)
                 ORDER BY v.version_number DESC LIMIT 1),
                EXISTS (SELECT 1 FROM orders.lab_order_cancellation x WHERE x.tenant_id = o.tenant_id AND x.lab_order_id = o.id)
            FROM orders.lab_order o WHERE o.id = ANY(@o)
            """, ct, Array("o", NpgsqlDbType.Uuid, orders.ToArray()));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var facts = new LabOrderMatchFacts(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetFieldValue<DateOnly>(3), Nullable<Guid>(reader, 4),
                reader.GetBoolean(5));
            result[facts.Id] = facts;
        }

        return result;
    }

    /// <summary>
    /// 患者の取り消した結び付けのすべて（取消の新しい順。6.2.1）。NowLinkedToThisPatient は、その報告が今、同じ患者に結び付いているか
    /// （別の患者に結び付いているかは返さない）。患者をまとめて1回で引く（ix_lab_result_link_tenant_id_patient_id）。
    /// 取消は後から増えるので、照らすときは決まったロック（取り込みは受付の行、手の結び付けは報告の勧告ロック）の後に読む。
    /// </summary>
    public async Task<List<PatientUndoneLinkRow>> UndoneLinksOfPatientsAsync(IReadOnlyCollection<Guid> patients, CancellationToken ct)
    {
        var result = new List<PatientUndoneLinkRow>();
        if (patients.Count == 0)
        {
            return result;
        }

        await using var batch = await BatchAsync($"""
            SELECT x.id, x.report_id, x.link_no, x.patient_id, x.lab_order_id, r.collected_on, r.order_ref_text, {LabFileOrderRef.NumberedOrderSql("r")},
                s.name, r.accession_no, y.unlinked_at, y.unlinked_by, y.reason,
                EXISTS (SELECT 1 FROM orders.lab_result_link l
                        WHERE l.tenant_id = x.tenant_id AND l.report_id = x.report_id AND l.patient_id = x.patient_id AND {LiveLinkCondition})
            FROM orders.lab_result_link x
            JOIN orders.lab_result_unlink y ON y.tenant_id = x.tenant_id AND y.link_id = x.id
            JOIN orders.lab_report r ON r.tenant_id = x.tenant_id AND r.id = x.report_id
            JOIN orders.lab_result_source s ON s.tenant_id = r.tenant_id AND s.id = r.source_id
            WHERE x.patient_id = ANY(@p)
            ORDER BY y.unlinked_at DESC, x.linked_at DESC, x.link_no DESC, x.id
            """, ct, Array("p", NpgsqlDbType.Uuid, patients.ToArray()));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(new PatientUndoneLinkRow(MapLinkFacts(reader, 0), reader.GetString(8), reader.GetString(9), reader.GetFieldValue<DateTimeOffset>(10), reader.GetGuid(11),
                reader.GetString(12), reader.GetBoolean(13)));
        }

        return result;
    }

    /// <summary>患者の、結び付けられる検査の指示（確定して取消していない。7.4）：指示 ID・診療日・書き手・検査の名前。</summary>
    public Task<List<(Guid LabOrderId, DateOnly ServiceDate, Guid Author, string TestNames)>> LinkableOrdersAsync(Guid patient, CancellationToken ct) =>
        db.QueryAsync("""
            SELECT o.id, o.service_date, v.author,
                (SELECT coalesce(string_agg(i.test_name, '・' ORDER BY i.item_no), '') FROM orders.lab_order_item i WHERE i.tenant_id = v.tenant_id AND i.content_id = v.content_id)
            FROM orders.lab_order o JOIN orders.lab_order_version v ON v.tenant_id = o.tenant_id AND v.lab_order_id = o.id
            WHERE o.patient_id = @p
              AND NOT EXISTS (SELECT 1 FROM orders.lab_order_version n WHERE n.tenant_id = v.tenant_id AND n.supersedes_version_id = v.id)
              AND NOT EXISTS (SELECT 1 FROM orders.lab_order_cancellation x WHERE x.tenant_id = v.tenant_id AND x.lab_order_id = v.lab_order_id)
            ORDER BY o.service_date DESC, o.id
            LIMIT 50
            """, r => (r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetGuid(2), r.GetString(3)), ct, ("p", patient));

    /// <summary>
    /// 結び付けが指す検査の指示（7.7 の links[].order）：診療日と、今の版の書き手・検査の名前。取り消した指示も、取り消す前の最後の版で返す
    /// （結び付けを取り消した後に指示が取り消されても、前の結び付けが何を指していたかを読めるように）。
    /// </summary>
    public async Task<Dictionary<Guid, LinkedLabOrder>> LinkedOrdersAsync(IReadOnlyCollection<Guid> orders, CancellationToken ct)
    {
        var result = new Dictionary<Guid, LinkedLabOrder>();
        if (orders.Count == 0)
        {
            return result;
        }

        await using var batch = await BatchAsync("""
            SELECT o.id, o.service_date, v.author,
                ARRAY(SELECT i.test_name FROM orders.lab_order_item i WHERE i.tenant_id = v.tenant_id AND i.content_id = v.content_id ORDER BY i.item_no)
            FROM orders.lab_order o JOIN orders.lab_order_version v ON v.tenant_id = o.tenant_id AND v.lab_order_id = o.id
            WHERE o.id = ANY(@o)
              AND NOT EXISTS (SELECT 1 FROM orders.lab_order_version n WHERE n.tenant_id = v.tenant_id AND n.supersedes_version_id = v.id)
            """, ct, Array("o", NpgsqlDbType.Uuid, orders.ToArray()));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result[reader.GetGuid(0)] = new LinkedLabOrder(reader.GetFieldValue<DateOnly>(1), reader.GetGuid(2), reader.GetFieldValue<string[]>(3));
        }

        return result;
    }

    /// <summary>生きている結び付けが1つ以上ある指示（6.5 の「結果あり」）。</summary>
    public async Task<HashSet<Guid>> OrdersWithLiveResultsAsync(IReadOnlyCollection<Guid> orders, CancellationToken ct)
    {
        if (orders.Count == 0)
        {
            return [];
        }

        await using var batch = await BatchAsync($"""
            SELECT DISTINCT l.lab_order_id FROM orders.lab_result_link l
            WHERE l.lab_order_id = ANY(@o) AND {LiveLinkCondition}
            """, ct, Array("o", NpgsqlDbType.Uuid, orders.ToArray()));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        var result = new HashSet<Guid>();
        while (await reader.ReadAsync(ct))
        {
            result.Add(reader.GetGuid(0));
        }

        return result;
    }

    /// <summary>取消のない結び付け（今の結び付け。5.4 の CurrentLabReportLinks の条件）。l は orders.lab_result_link。</summary>
    internal const string LiveLinkCondition = "NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)";

    /// <summary>生きている結び付けがある報告。r は orders.lab_report。</summary>
    private const string HasLiveLink =
        $"EXISTS (SELECT 1 FROM orders.lab_result_link l WHERE l.tenant_id = r.tenant_id AND l.report_id = r.id AND {LiveLinkCondition})";

    // ---- 照合できなかった一覧（7.3）と件数（7.9） ----

    /// <summary>照合できなかった報告（生きている結び付けのない報告）と、緊急の印の有無。一覧（7.3）と件数だけの口（7.9）が、同じ数え方になるように通る。</summary>
    private const string OpenReport = $"""
        SELECT r.*, EXISTS (SELECT 1 FROM {CurrentValuesOfReport} x WHERE x.lab_flag IN ('P','HH','LL')) AS urgent
        FROM orders.lab_report r
        WHERE NOT {HasLiveLink}
        """;

    /// <summary>照合できなかった報告の数と、そのうち緊急の印を含む数だけ（7.9）。</summary>
    public async Task<(long Total, long Urgent)> UnmatchedCountAsync(CancellationToken ct) =>
        (await db.QueryAsync($"SELECT count(*), count(*) FILTER (WHERE o.urgent) FROM ({OpenReport}) o", r => (r.GetInt64(0), r.GetInt64(1)), ct)).Single();

    /// <summary>受付番号が完全に一致する報告（7.10）：報告 ID・検査会社の名前・採取日・今結び付いているか。同じ番号が検査会社ごとにありうる。</summary>
    public Task<List<(Guid ReportId, string SourceName, DateOnly CollectedOn, bool Linked)>> ReportsByAccessionAsync(string accessionNo, CancellationToken ct) =>
        db.QueryAsync($"""
            SELECT r.id, s.name, r.collected_on, {HasLiveLink}
            FROM orders.lab_result_source s JOIN orders.lab_report r ON r.tenant_id = s.tenant_id AND r.source_id = s.id
            WHERE r.accession_no = @a
            ORDER BY r.collected_on DESC, s.name, r.id
            """, r => (r.GetGuid(0), r.GetString(1), r.GetFieldValue<DateOnly>(2), r.GetBoolean(3)), ct, ("a", accessionNo));

    public async Task<(long Total, long Urgent, List<UnmatchedReportRow> Items)> UnmatchedAsync(int limit, CancellationToken ct)
    {
        var rows = await db.QueryAsync($"""
            WITH open_report AS (
                SELECT r.*,
                    EXISTS (SELECT 1 FROM {CurrentValuesOfReport} x WHERE x.lab_flag IN ('H','L','A')) AS abnormal
                FROM ({OpenReport}) r
            )
            SELECT {ReportColumns}, s.name, i.imported_at,
                (SELECT string_agg(x.item_name, '・' ORDER BY x.item_no) FROM {CurrentValuesOfReport} x),
                r.urgent, r.abnormal,
                (SELECT max(u.unlinked_at) FROM orders.lab_result_unlink u WHERE u.tenant_id = r.tenant_id AND u.report_id = r.id),
                count(*) OVER (), count(*) FILTER (WHERE r.urgent) OVER (),
                bc.at, bc.n, bc.reason, bc.rejection_id
            FROM open_report r
            JOIN orders.lab_result_source s ON s.tenant_id = r.tenant_id AND s.id = r.source_id
            JOIN orders.lab_result_import i ON i.tenant_id = r.tenant_id AND i.id = r.import_id
            CROSS JOIN LATERAL {BlockedOfReport()} bc
            ORDER BY r.urgent DESC, i.imported_at, r.accession_no, r.id
            LIMIT @l
            """, r => (new UnmatchedReportRow(MapReport(r), r.GetString(15), r.GetFieldValue<DateTimeOffset>(16), NullableString(r, 17) ?? "", r.GetBoolean(18),
                r.GetBoolean(19), Nullable<DateTimeOffset>(r, 20), MapBlocked(r, 23)), r.GetInt64(21), r.GetInt64(22)), ct, ("l", limit));
        if (rows.Count > 0)
        {
            return (rows[0].Item2, rows[0].Item3, rows.Select(x => x.Item1).ToList());
        }

        // 上限で切った後も全体の数を返す（行が1つもないときは 0）。
        return (0, 0, []);
    }
}
