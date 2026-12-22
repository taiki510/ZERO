using System.Data.Common;
using System.Globalization;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Orders;

/// <summary>処方ごとの処方箋の知らせ（docs/specs/prescription-slips.md 4.3）。</summary>
/// <param name="SettlementRequired">古い版の紙（outdated）が残っている。回収か薬局への連絡を記録するまで消えない（交付の記録の有無によらない）。</param>
/// <param name="NewVersionPending">訂正の後の版の紙をまだ刷っていない（出さないとも記録していない）。</param>
internal sealed record PrescriptionSlipFlags(bool SettlementRequired, bool NewVersionPending)
{
    public bool Any => SettlementRequired || NewVersionPending;
}

/// <summary>
/// 処方箋の印刷の後の知らせの判定（prescriptions.md 15.9、prescription-slips.md 4.2・4.3）。受付一覧の印と、訂正の確定・取消の応答が使う。
/// <see cref="PrescriptionStore"/> がこの口に頼るので、実装は PrescriptionStore に頼らない。
/// </summary>
internal interface IPrescriptionSlipState
{
    /// <summary>処方ごとの知らせ。発行のない処方は結果に含めない。</summary>
    Task<IReadOnlyDictionary<Guid, PrescriptionSlipFlags>> ReadAsync(IReadOnlyCollection<Guid> prescriptions, CancellationToken cancellationToken);

    /// <summary>
    /// 版 <paramref name="endedVersion"/> を今の確定版でなくした操作（訂正の確定・取消）で、新しく古い版の紙（outdated）になった発行があるか（printedSlipAffected）。
    /// それより前の版の紙は、その操作の前から outdated か settled なので数えない。<paramref name="endedAt"/> は送り直しのときの元の操作の時刻
    /// （その後に始末した紙も、元の操作の時点の答えとして数える）。null なら今の始末の記録で数える（操作の中で、処方の勧告ロックの下で呼ぶ）。
    /// </summary>
    Task<bool> AffectedAsync(Guid prescription, int endedVersion, DateTimeOffset? endedAt, CancellationToken cancellationToken);
}

internal sealed class PrescriptionSlipState(IUnitOfWork unitOfWork) : IPrescriptionSlipState
{
    /// <summary>
    /// 発行のある処方の知らせ（4.3）。前の版は訂正の版に、処方は取消に置き換わるので、今の確定版は最も大きい番号の版で、発行の版の番号は発行の番号の順に下がらない
    /// （5.4 の CHECK）。そのため、最後の発行の版は版の番号の最大で読める。
    /// </summary>
    internal const string FlagsSql = """
        SELECT s.prescription_id,
               bool_or(t.slip_id IS NULL AND (x.cancelled OR s.version_number < x.latest)) AS settlement_required,
               (NOT x.cancelled AND x.dispensing = 'outside' AND max(s.version_number) < x.latest AND NOT x.waived) AS new_version_pending
        FROM orders.prescription_slip s
        LEFT JOIN orders.prescription_slip_settlement t ON t.tenant_id = s.tenant_id AND t.slip_id = s.id
        JOIN LATERAL (
            SELECT v.version_number AS latest, c.dispensing,
                   EXISTS (SELECT 1 FROM orders.prescription_cancellation k WHERE k.tenant_id = v.tenant_id AND k.prescription_id = v.prescription_id) AS cancelled,
                   EXISTS (SELECT 1 FROM orders.prescription_slip_waiver w WHERE w.tenant_id = v.tenant_id AND w.version_id = v.id) AS waived
            FROM orders.prescription_version v
            JOIN orders.prescription_content c ON c.tenant_id = v.tenant_id AND c.id = v.content_id
            WHERE v.tenant_id = s.tenant_id AND v.prescription_id = s.prescription_id
            ORDER BY v.version_number DESC LIMIT 1
        ) x ON true
        """;

    private const string FlagsGroup = " GROUP BY s.prescription_id, x.latest, x.dispensing, x.cancelled, x.waived";

    /// <summary>知らせのある処方のすべて（8.3。受付の日によらない）。訂正か取消のある処方だけを見る（ほかの処方に知らせは立たない）。</summary>
    internal const string AttentionSql = $"""
        SELECT f.prescription_id, f.settlement_required, f.new_version_pending FROM (
            {FlagsSql}
            WHERE s.prescription_id IN (
                SELECT k.prescription_id FROM orders.prescription_cancellation k
                UNION SELECT v.prescription_id FROM orders.prescription_version v WHERE v.version_number > 1)
            {FlagsGroup}
        ) f WHERE f.settlement_required OR f.new_version_pending
        """;

    public async Task<IReadOnlyDictionary<Guid, PrescriptionSlipFlags>> ReadAsync(IReadOnlyCollection<Guid> prescriptions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prescriptions);
        var result = new Dictionary<Guid, PrescriptionSlipFlags>();
        if (prescriptions.Count == 0)
        {
            return result;
        }

        await using var batch = await BatchAsync(FlagsSql + " WHERE s.prescription_id = ANY(@p)" + FlagsGroup, cancellationToken, ("p", prescriptions.Distinct().ToArray()));
        await using var reader = await batch.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result[reader.GetGuid(0)] = new PrescriptionSlipFlags(reader.GetBoolean(1), reader.GetBoolean(2));
        }

        return result;
    }

    public async Task<bool> AffectedAsync(Guid prescription, int endedVersion, DateTimeOffset? endedAt, CancellationToken cancellationToken)
    {
        await using var batch = await BatchAsync("""
            SELECT EXISTS (
                SELECT 1 FROM orders.prescription_slip s
                WHERE s.prescription_id = @p AND s.version_number = @v
                  AND NOT EXISTS (SELECT 1 FROM orders.prescription_slip_settlement t WHERE t.tenant_id = s.tenant_id AND t.slip_id = s.id
                                    AND (@at::timestamptz IS NULL OR t.settled_at <= @at)))
            """, cancellationToken, ("p", prescription), ("v", endedVersion), ("at", endedAt?.UtcDateTime));
        return (bool)(await batch.ExecuteScalarAsync(cancellationToken))!;
    }

    private async Task<NpgsqlBatch> BatchAsync(string sql, CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        await unitOfWork.BeginAsync(ct);
        return PrescriptionStore.Batch((NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction, sql, parameters);
    }
}

/// <summary>発行の行（orders.prescription_slip）と、その交付・始末の記録。</summary>
internal sealed record SlipRow(
    Guid Id, Guid PrescriptionId, Guid PatientId, Guid VersionId, int VersionNumber, int IssueNumber, string? ReissueCause, string? ReissueReason, DateOnly SlipDate,
    Guid? MainInsuranceVersionId, Guid? PublicExpense1VersionId, Guid? PublicExpense2VersionId, DateTimeOffset IssuedAt, Guid IssuedBy, Guid IssueRequestId)
{
    public SlipHandoverRow? Handover { get; init; }

    public SlipSettlementRow? Settlement { get; init; }
}

internal sealed record SlipHandoverRow(DateTimeOffset HandedAt, Guid HandedBy, Guid RequestId);

internal sealed record SlipSettlementRow(string Outcome, string? Note, DateTimeOffset SettledAt, Guid SettledBy, Guid RequestId);

internal sealed record SlipWaiverRow(Guid VersionId, Guid PrescriptionId, string Reason, string? Note, DateTimeOffset RecordedAt, Guid RecordedBy, Guid RequestId);

/// <summary>新しい発行の行の値（発行の時刻は DB の now()）。</summary>
internal sealed record NewSlip(
    Guid Id, VersionRow Version, int IssueNumber, SlipRow? Previous, string? ReissueCause, string? ReissueReason, DateOnly SlipDate, string SignatureMode,
    int DemographicsVersion, Guid FacilityProfileVersionId, int InsuranceSelectionSequence, Guid? MainInsurance, Guid? PublicExpense1, Guid? PublicExpense2,
    int PageCount, string Content, Guid RequestId);

/// <summary>発行の状態（4.3）。読むときに決め、行に持たない。</summary>
internal static class SlipStatus
{
    public const string Settled = "settled";
    public const string Outdated = "outdated";
    public const string Replaced = "replaced";
    public const string Current = "current";

    /// <summary>上から順に当てる。outdated を replaced より先にするのは、置き換わった紙も訂正の後は始末の判断の対象にするため。</summary>
    /// <param name="currentVersion">今の確定版。取消した処方・確定した版のない処方は null。</param>
    public static string Of(SlipRow slip, Guid? currentVersion, IEnumerable<SlipRow> slipsOfPrescription) =>
        slip.Settlement is not null ? Settled
        : slip.VersionId != currentVersion ? Outdated
        : slipsOfPrescription.Any(o => o.PrescriptionId == slip.PrescriptionId && o.IssueNumber > slip.IssueNumber) ? Replaced
        : Current;
}

/// <summary>処方箋の発行・交付・始末・出さないの記録の読み書き（docs/specs/prescription-slips.md 5節）。どの表も追記だけ。</summary>
internal sealed class PrescriptionSlipStore(PrescriptionStore db)
{
    private const string SlipSelect = """
        SELECT s.id, s.prescription_id, s.patient_id, s.version_id, s.version_number, s.issue_number, s.reissue_cause, s.reissue_reason, s.slip_date,
               s.main_insurance_version_id, s.public_expense1_version_id, s.public_expense2_version_id, s.issued_at, s.issued_by, s.issue_request_id,
               h.handed_at, h.handed_by, h.request_id, t.outcome, t.note, t.settled_at, t.settled_by, t.request_id
        FROM orders.prescription_slip s
        LEFT JOIN orders.prescription_slip_handover h ON h.tenant_id = s.tenant_id AND h.slip_id = s.id
        LEFT JOIN orders.prescription_slip_settlement t ON t.tenant_id = s.tenant_id AND t.slip_id = s.id
        """;

    private static SlipRow MapSlip(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetGuid(3), r.GetInt32(4), r.GetInt16(5), Text(r, 6), Text(r, 7), r.GetFieldValue<DateOnly>(8),
            Id(r, 9), Id(r, 10), Id(r, 11), r.GetFieldValue<DateTimeOffset>(12), r.GetGuid(13), r.GetGuid(14))
        {
            Handover = r.IsDBNull(15) ? null : new SlipHandoverRow(r.GetFieldValue<DateTimeOffset>(15), r.GetGuid(16), r.GetGuid(17)),
            Settlement = r.IsDBNull(18) ? null : new SlipSettlementRow(r.GetString(18), Text(r, 19), r.GetFieldValue<DateTimeOffset>(20), r.GetGuid(21), r.GetGuid(22)),
        };

    private static string? Text(DbDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    private static Guid? Id(DbDataReader r, int i) => r.IsDBNull(i) ? null : r.GetGuid(i);

    /// <summary>処方の発行（発行の番号の順）。</summary>
    public Task<List<SlipRow>> OfPrescriptionsAsync(IReadOnlyCollection<Guid> prescriptions, CancellationToken ct) =>
        db.QueryAsync($"{SlipSelect} WHERE s.prescription_id = ANY(@p) ORDER BY s.prescription_id, s.issue_number", MapSlip, ct, ("p", prescriptions.Distinct().ToArray()));

    public async Task<SlipRow?> SlipAsync(Guid id, CancellationToken ct) =>
        (await db.QueryAsync($"{SlipSelect} WHERE s.id = @id", MapSlip, ct, ("id", id))).SingleOrDefault();

    public async Task<SlipRow?> SlipByRequestAsync(Guid issuedBy, Guid requestId, CancellationToken ct) =>
        (await db.QueryAsync($"{SlipSelect} WHERE s.issued_by = @b AND s.issue_request_id = @q", MapSlip, ct, ("b", issuedBy), ("q", requestId))).SingleOrDefault();

    /// <summary>写しの文字列（発行のときに入れたもののまま）。</summary>
    public async Task<string> ContentAsync(Guid slip, CancellationToken ct) =>
        (await db.QueryAsync("SELECT content FROM orders.prescription_slip WHERE id = @id", r => r.GetString(0), ct, ("id", slip))).Single();

    public Task InsertSlipAsync(NewSlip slip, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO orders.prescription_slip (id, tenant_id, prescription_id, patient_id, version_id, version_number, prescriber, issue_number,
                prev_issue_number, prev_version_number, prev_slip_date, reissue_cause, reissue_reason, slip_date, form_edition, signature_mode,
                patient_demographics_version, facility_profile_version_id, insurance_selection_sequence, main_insurance_version_id, public_expense1_version_id,
                public_expense2_version_id, page_count, content, content_schema, content_sha256, issued_at, issued_by, issue_request_id)
            VALUES (@id, @t, @rx, @p, @v, @vn, @doc, @n::smallint, @pn::smallint, @pv::integer, @pd::date, @cause::text, @reason::text, @d, @form, @sig,
                @dv, @fv, @seq, @i0::uuid, @i1::uuid, @i2::uuid, @pages::smallint, @content, @schema::smallint, @sha, now(), @by, @q)
            """, ct,
            ("id", slip.Id), ("t", db.TenantId), ("rx", slip.Version.PrescriptionId), ("p", slip.Version.PatientId), ("v", slip.Version.Id), ("vn", slip.Version.VersionNumber),
            ("doc", slip.Version.FinalizedBy), ("n", slip.IssueNumber), ("pn", slip.Previous?.IssueNumber), ("pv", slip.Previous?.VersionNumber), ("pd", slip.Previous?.SlipDate),
            ("cause", slip.ReissueCause), ("reason", slip.ReissueReason), ("d", slip.SlipDate), ("form", PrescriptionSlipComposer.FormEdition), ("sig", slip.SignatureMode),
            ("dv", slip.DemographicsVersion), ("fv", slip.FacilityProfileVersionId), ("seq", slip.InsuranceSelectionSequence), ("i0", slip.MainInsurance),
            ("i1", slip.PublicExpense1), ("i2", slip.PublicExpense2), ("pages", slip.PageCount), ("content", slip.Content), ("schema", PrescriptionSlipComposer.Schema),
            ("sha", SlipDocumentJson.Digest(slip.Content)), ("by", db.CurrentStaff.Value), ("q", slip.RequestId));

    public async Task<Guid?> HandoverSlipByRequestAsync(Guid handedBy, Guid requestId, CancellationToken ct) =>
        (await db.QueryAsync("SELECT slip_id FROM orders.prescription_slip_handover WHERE handed_by = @b AND request_id = @q", r => (Guid?)r.GetGuid(0), ct,
            ("b", handedBy), ("q", requestId))).SingleOrDefault();

    public Task InsertHandoverAsync(SlipRow slip, Guid requestId, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO orders.prescription_slip_handover (tenant_id, slip_id, patient_id, handed_at, handed_by, request_id) VALUES (@t, @s, @p, now(), @by, @q)
            """, ct, ("t", db.TenantId), ("s", slip.Id), ("p", slip.PatientId), ("by", db.CurrentStaff.Value), ("q", requestId));

    public async Task<Guid?> SettlementSlipByRequestAsync(Guid settledBy, Guid requestId, CancellationToken ct) =>
        (await db.QueryAsync("SELECT slip_id FROM orders.prescription_slip_settlement WHERE settled_by = @b AND request_id = @q", r => (Guid?)r.GetGuid(0), ct,
            ("b", settledBy), ("q", requestId))).SingleOrDefault();

    public Task InsertSettlementAsync(SlipRow slip, string outcome, string? note, Guid requestId, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO orders.prescription_slip_settlement (tenant_id, slip_id, patient_id, outcome, note, settled_at, settled_by, request_id)
            VALUES (@t, @s, @p, @o, @n::text, now(), @by, @q)
            """, ct, ("t", db.TenantId), ("s", slip.Id), ("p", slip.PatientId), ("o", outcome), ("n", note), ("by", db.CurrentStaff.Value), ("q", requestId));

    private const string WaiverColumns = "version_id, prescription_id, reason, note, recorded_at, recorded_by, request_id";

    private static SlipWaiverRow MapWaiver(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetString(2), Text(r, 3), r.GetFieldValue<DateTimeOffset>(4), r.GetGuid(5), r.GetGuid(6));

    /// <summary>版ごとの出さないの記録（5.8）。</summary>
    public async Task<Dictionary<Guid, SlipWaiverRow>> WaiversAsync(IReadOnlyCollection<Guid> versions, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {WaiverColumns} FROM orders.prescription_slip_waiver WHERE version_id = ANY(@v)", MapWaiver, ct, ("v", versions.Distinct().ToArray())))
        .ToDictionary(w => w.VersionId);

    public async Task<SlipWaiverRow?> WaiverByRequestAsync(Guid recordedBy, Guid requestId, CancellationToken ct) =>
        (await db.QueryAsync($"SELECT {WaiverColumns} FROM orders.prescription_slip_waiver WHERE recorded_by = @b AND request_id = @q", MapWaiver, ct,
            ("b", recordedBy), ("q", requestId))).SingleOrDefault();

    public Task InsertWaiverAsync(VersionRow version, string reason, string? note, Guid requestId, CancellationToken ct) =>
        db.ExecAsync("""
            INSERT INTO orders.prescription_slip_waiver (tenant_id, version_id, prescription_id, patient_id, version_number, reason, note, recorded_at, recorded_by, request_id)
            VALUES (@t, @v, @rx, @p, @vn, @r, @n::text, now(), @by, @q)
            """, ct, ("t", db.TenantId), ("v", version.Id), ("rx", version.PrescriptionId), ("p", version.PatientId), ("vn", version.VersionNumber), ("r", reason), ("n", note),
            ("by", db.CurrentStaff.Value), ("q", requestId));

    /// <summary>知らせのある処方（8.3。受付の日によらず、医療機関全体）。</summary>
    public async Task<Dictionary<Guid, PrescriptionSlipFlags>> AttentionAsync(CancellationToken ct) =>
        (await db.QueryAsync(PrescriptionSlipState.AttentionSql, r => (Rx: r.GetGuid(0), Flags: new PrescriptionSlipFlags(r.GetBoolean(1), r.GetBoolean(2))), ct))
        .ToDictionary(x => x.Rx, x => x.Flags);

    /// <summary>処方の行（ID の集まり）。</summary>
    public async Task<Dictionary<Guid, PrescriptionRow>> PrescriptionsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        (await db.QueryAsync("SELECT id, patient_id, encounter_id, author, copied_from_version_id, created_at, create_request_id FROM orders.prescription WHERE id = ANY(@p)",
            r => new PrescriptionRow(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetGuid(3), Id(r, 4), r.GetFieldValue<DateTimeOffset>(5), r.GetGuid(6)), ct,
            ("p", ids.Distinct().ToArray()))).ToDictionary(p => p.Id);

    /// <summary>交付年月日に使う今日（医療機関の地域の日付。DB の時刻から決める。3.7）。</summary>
    public async Task<DateOnly> TodayAsync(CancellationToken ct) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(await db.NowAsync(ct), TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo")).DateTime);
}
