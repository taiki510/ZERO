using System.Data.Common;
using Npgsql;
using NpgsqlTypes;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Modules.Orders;

// 処方の表の読み書き（docs/specs/prescriptions.md 5・6節）。作業の単位の接続とトランザクションで SQL を直に流す（OrdersDbContext の注釈）。
// 時刻は DB の now()（トランザクションの開始の時刻）。職員の列は ICurrentUser から入れる。医療機関の列は ITenantContext から入れ、行単位のセキュリティが照らす。

internal sealed record DrugUnitRow(string UnitCode, string Label, string Substance, short Decimals);

/// <summary>薬の投与総量に使える単位（orders.drug_total_unit の行。prescription-slips.md 5.2）。</summary>
internal sealed record DrugTotalUnitRow(string UnitCode, string Label, short Decimals);

internal sealed record DrugRow(Guid ReleaseId, string Code, string Name, string NameKana, string ProductUnit, decimal? StrengthAmount, string? StrengthUnit,
    string Route, bool Available, IReadOnlyList<DrugUnitRow> Units)
{
    /// <summary>投与総量に使える単位（版ごと。注射・外用の薬だけが持つ。内服の薬と、2026.12.4 より前の版の薬は空。5.2）。</summary>
    public IReadOnlyList<DrugTotalUnitRow> TotalUnits { get; init; } = [];

    public DrugUnitRow? Unit(string? code) => code is null ? null : Units.FirstOrDefault(u => u.UnitCode == code);

    public DrugTotalUnitRow? TotalUnit(string? code) => code is null ? null : TotalUnits.FirstOrDefault(u => u.UnitCode == code);

    /// <summary>投与総量の要る薬か（投与経路で決める。3.4）。</summary>
    public bool TotalRequired => TotalQuantityRules.IsRequired(Route);

    public DrugStrength? Strength => StrengthAmount is decimal a && DoseUnitCode.TryParse(StrengthUnit, out var unit) ? new DrugStrength(a, unit) : null;
}

internal sealed record UsageRow(Guid ReleaseId, string Code, string Name, string[] Timings, short? TimesPerDay, string DurationKind, bool Available);

internal sealed record ReleaseRow(Guid Id, string Kind, string Source, string Version);

internal sealed record TimedRow(string Timing, decimal Amount);

/// <summary>中身の1行（orders.prescription_line と時点ごとの量）。</summary>
internal sealed record LineRow(
    short LineNo, Guid DrugReleaseId, string DrugCode, string DrugName,
    string? DoseMode, decimal? DoseAmount, string? DoseUnit, string? DoseSubstance, short? DoseUnitDecimals, string? DosePer,
    Guid? UsageReleaseId, string? UsageCode, string? DurationKind, int? DurationValue, string Note, IReadOnlyList<TimedRow> Timed)
{
    /// <summary>投与総量の数（prescription-slips.md 5.3。3つの列は揃っているか、すべて null）。</summary>
    public decimal? TotalAmount { get; init; }

    /// <summary>投与総量の単位の符号（drug_total_unit.unit_code）。</summary>
    public string? TotalUnit { get; init; }

    /// <summary>投与総量の単位の小数の桁（外部キーで薬のマスタの桁と照らす）。</summary>
    public short? TotalUnitDecimals { get; init; }
}

internal sealed record PrescriptionRow(Guid Id, Guid PatientId, Guid EncounterId, Guid Author, Guid? CopiedFromVersionId, DateTimeOffset CreatedAt, Guid CreateRequestId);

internal sealed record ContentRow(Guid Id, Guid PrescriptionId, string Dispensing, bool Complete);

internal sealed record DraftRow(Guid PrescriptionId, int VersionNumber, Guid PatientId, Guid Author, Guid ContentId, int Revision, DateTimeOffset LastDraftedAt,
    Guid? FinalizedVersionId, DateTimeOffset? DiscardedAt)
{
    /// <summary>同じ版の試みの番号（訂正の下書きを破棄してやり直すと増える。15.5）。版1は常に1。</summary>
    public int AttemptNumber { get; init; } = 1;

    /// <summary>訂正の元の版（版1の下書きは null。15.5）。</summary>
    public Guid? BaseVersionId { get; init; }

    public string? CorrectionReason { get; init; }

    /// <summary>訂正の下書きの作成の冪等キー（版1は null。15.5）。</summary>
    public Guid? CreateRequestId { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>訂正の下書き（版2以降）か。</summary>
    public bool IsCorrection => VersionNumber > 1;
}

internal sealed record VersionRow(Guid Id, Guid PrescriptionId, Guid PatientId, int VersionNumber, Guid ContentId, Guid Author, Guid FinalizedBy,
    DateTimeOffset FinalizedAt, int FinalizedFromRevision, Guid FinalizeRequestId, short[] AcknowledgedNoteLines)
{
    /// <summary>置き換えた一つ前の版（版1は null。15.5）。</summary>
    public Guid? SupersedesVersionId { get; init; }

    public string? CorrectionReason { get; init; }
}

/// <summary>処方の取消の行（orders.prescription_cancellation。15.5）。</summary>
internal sealed record CancellationRow(Guid PrescriptionId, Guid PatientId, Guid Author, Guid CancelledVersionId, int CancelledVersionNumber, string Cause, string Reason,
    Guid CancelledBy, DateTimeOffset CancelledAt, Guid CancelRequestId);

/// <summary>書き手の、確定も破棄もしていない訂正の下書き（open-corrections の1件。中身は持たない。15.7）。</summary>
internal sealed record OpenCorrectionRow(Guid PrescriptionId, Guid PatientId, Guid EncounterId, int VersionNumber, int AttemptNumber, DateTimeOffset CreatedAt);

/// <summary>受付の集まりの、確定も破棄もしていない下書きの1件（中身は持たない。record-history.md 7.5）。</summary>
internal sealed record VisitDraftHead(Guid Encounter, Guid Prescription, int VersionNumber, Guid Author);

/// <summary>今の版（種類ごと）。どちらかがなければマスタが読み込まれていない。</summary>
internal sealed record CurrentReleases(ReleaseRow? Drug, ReleaseRow? Usage);

internal sealed class PrescriptionStore(IUnitOfWork unitOfWork, ITenantContext tenant, ICurrentUser user, IPrescriptionSlipState slips)
    : IEncounterRecordPresence, IEncounterOpenOrderDrafts, IEncounterPrescriptionFacts, IEncounterPrescriptionContents
{
    /// <summary>処方箋の印刷の後の知らせの判定（15.9）。</summary>
    public IPrescriptionSlipState Slips => slips;

    public StaffId CurrentStaff => user.StaffId ?? throw new InvalidOperationException("職員でない利用者が処方の操作を呼びました。");

    public Guid TenantId => tenant.Required.Value;

    /// <summary>作業の単位（検査の指示の表の読み書きが、型つきの配列の引数を渡すときに使う。<see cref="LabOrderStore"/>）。</summary>
    internal IUnitOfWork UnitOfWork => unitOfWork;

    // ---- SQL の補助 ----

    /// <summary>
    /// SQL の文は、このモジュールのコードに書いた定数（と定数の組み合わせ）だけで、値はすべて引数で渡す（利用者の入力を文に入れない）。
    /// 1つの文を1件のバッチで流す（NpgsqlBatch。名前つきの引数 @name を使う）。
    /// </summary>
    internal static NpgsqlBatch Batch(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, (string Name, object? Value)[] parameters)
    {
        var command = new NpgsqlBatchCommand(sql);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.Add(value switch
            {
                short[] array => new NpgsqlParameter(name, NpgsqlDbType.Array | NpgsqlDbType.Smallint) { Value = array },
                Guid[] array => new NpgsqlParameter(name, NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = array },
                string[] array => new NpgsqlParameter(name, NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = array },
                short?[] array => new NpgsqlParameter(name, NpgsqlDbType.Array | NpgsqlDbType.Smallint) { Value = array },
                decimal?[] array => new NpgsqlParameter(name, NpgsqlDbType.Array | NpgsqlDbType.Numeric) { Value = array },
                bool[] array => new NpgsqlParameter(name, NpgsqlDbType.Array | NpgsqlDbType.Boolean) { Value = array },
                _ => new NpgsqlParameter(name, value ?? DBNull.Value),
            });
        }

        return new NpgsqlBatch(connection, transaction) { BatchCommands = { command } };
    }

    private async Task<NpgsqlBatch> CommandAsync(string sql, (string Name, object? Value)[] parameters, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        return Batch((NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction, sql, parameters);
    }

    public async Task<int> ExecAsync(string sql, CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        await using var batch = await CommandAsync(sql, parameters, ct);
        return await batch.ExecuteNonQueryAsync(ct);
    }

    public async Task<List<T>> QueryAsync<T>(string sql, Func<DbDataReader, T> map, CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        await using var batch = await CommandAsync(sql, parameters, ct);
        await using var reader = await batch.ExecuteReaderAsync(ct);
        var list = new List<T>();
        while (await reader.ReadAsync(ct))
        {
            list.Add(map(reader));
        }

        return list;
    }

    private static T? Nullable<T>(DbDataReader r, int i)
        where T : struct => r.IsDBNull(i) ? null : r.GetFieldValue<T>(i);

    private static string? NullableString(DbDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    /// <summary>DB の今の時刻（トランザクションの開始の時刻）。</summary>
    public async Task<DateTimeOffset> NowAsync(CancellationToken ct) =>
        (await QueryAsync("SELECT now()", r => r.GetFieldValue<DateTimeOffset>(0), ct)).Single();

    // ---- マスタ ----

    public async Task<CurrentReleases> CurrentReleasesAsync(CancellationToken ct)
    {
        var rows = await QueryAsync("""
            SELECT r.id, r.kind, r.source, r.version FROM orders.master_current c
            JOIN orders.master_release r ON r.tenant_id = c.tenant_id AND r.id = c.release_id AND r.kind = c.kind
            """, r => new ReleaseRow(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3)), ct);
        return new CurrentReleases(rows.FirstOrDefault(r => r.Kind == "drug"), rows.FirstOrDefault(r => r.Kind == "usage"));
    }

    public Task<List<ReleaseRow>> ReleasesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        QueryAsync("SELECT id, kind, source, version FROM orders.master_release WHERE id = ANY(@ids)",
            r => new ReleaseRow(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3)), ct, ("ids", ids.Distinct().ToArray()));

    private const string DrugColumns = "d.release_id, d.code, d.name, d.name_kana, d.product_unit, d.strength_amount, d.strength_unit, d.route, d.available";

    private async Task<List<DrugRow>> DrugsWhereAsync(string where, CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        var drugs = await QueryAsync($"SELECT {DrugColumns} FROM orders.drug d WHERE {where}", r => (
            Release: r.GetGuid(0), Code: r.GetString(1), Name: r.GetString(2), Kana: r.GetString(3), ProductUnit: r.GetString(4),
            StrengthAmount: Nullable<decimal>(r, 5), StrengthUnit: NullableString(r, 6), Route: r.GetString(7), Available: r.GetBoolean(8)), ct, parameters);
        if (drugs.Count == 0)
        {
            return [];
        }

        var units = await QueryAsync("""
            SELECT release_id, drug_code, unit_code, unit_label, substance, decimals FROM orders.drug_unit
            WHERE release_id = ANY(@r) AND drug_code = ANY(@c) ORDER BY unit_code
            """, r => (Release: r.GetGuid(0), Drug: r.GetString(1), Unit: new DrugUnitRow(r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt16(5))), ct,
            ("r", drugs.Select(d => d.Release).Distinct().ToArray()), ("c", drugs.Select(d => d.Code).Distinct().ToArray()));
        var totals = await QueryAsync("""
            SELECT release_id, drug_code, unit_code, unit_label, decimals FROM orders.drug_total_unit
            WHERE release_id = ANY(@r) AND drug_code = ANY(@c) ORDER BY unit_code
            """, r => (Release: r.GetGuid(0), Drug: r.GetString(1), Unit: new DrugTotalUnitRow(r.GetString(2), r.GetString(3), r.GetInt16(4))), ct,
            ("r", drugs.Select(d => d.Release).Distinct().ToArray()), ("c", drugs.Select(d => d.Code).Distinct().ToArray()));
        return drugs.Select(d => new DrugRow(d.Release, d.Code, d.Name, d.Kana, d.ProductUnit, d.StrengthAmount, d.StrengthUnit, d.Route, d.Available,
            units.Where(u => u.Release == d.Release && u.Drug == d.Code).Select(u => u.Unit).ToList())
        {
            TotalUnits = totals.Where(u => u.Release == d.Release && u.Drug == d.Code).Select(u => u.Unit).ToList(),
        }).ToList();
    }

    /// <summary>版と符号の組の薬（行の読みと保存の確かめ）。</summary>
    public Task<List<DrugRow>> DrugsAsync(IReadOnlyCollection<Guid> releases, IReadOnlyCollection<string> codes, CancellationToken ct) =>
        DrugsWhereAsync("d.release_id = ANY(@r) AND d.code = ANY(@c)", ct, ("r", releases.Distinct().ToArray()), ("c", codes.Distinct().ToArray()));

    /// <summary>今の版の使える薬を、名前・かな・符号の前方一致で探す（7.1節）。</summary>
    public Task<List<DrugRow>> SearchDrugsAsync(Guid release, string query, int limit, CancellationToken ct) =>
        DrugsWhereAsync($"""
            d.release_id = @r AND d.available
              AND (@q = '' OR starts_with(d.name, @q) OR starts_with(d.name_kana, @q) OR starts_with(lower(d.code), lower(@q)))
            ORDER BY d.name_kana, d.code LIMIT {limit}
            """, ct, ("r", release), ("q", query));

    private const string UsageColumns = "release_id, code, name, timings, times_per_day, duration_kind, available";

    private static UsageRow MapUsage(DbDataReader r) =>
        new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetFieldValue<string[]>(3), Nullable<short>(r, 4), r.GetString(5), r.GetBoolean(6));

    public Task<List<UsageRow>> UsagesAsync(IReadOnlyCollection<Guid> releases, IReadOnlyCollection<string> codes, CancellationToken ct) =>
        QueryAsync($"SELECT {UsageColumns} FROM orders.usage WHERE release_id = ANY(@r) AND code = ANY(@c)", MapUsage, ct,
            ("r", releases.Distinct().ToArray()), ("c", codes.Distinct().ToArray()));

    public Task<List<UsageRow>> AvailableUsagesAsync(Guid release, CancellationToken ct) =>
        QueryAsync($"SELECT {UsageColumns} FROM orders.usage WHERE release_id = @r AND available ORDER BY code", MapUsage, ct, ("r", release));

    /// <summary>今の版の単位の表示名（補足の量の検出に使う。4.5節の3）。</summary>
    public Task<List<string>> CurrentUnitLabelsAsync(Guid? release, CancellationToken ct) =>
        release is null
            ? Task.FromResult(new List<string>())
            : QueryAsync("SELECT DISTINCT unit_label FROM orders.drug_unit WHERE release_id = @r", r => r.GetString(0), ct, ("r", release.Value));

    // ---- 処方 ----

    private const string PrescriptionColumns = "id, patient_id, encounter_id, author, copied_from_version_id, created_at, create_request_id";

    private static PrescriptionRow MapPrescription(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetGuid(3), Nullable<Guid>(r, 4), r.GetFieldValue<DateTimeOffset>(5), r.GetGuid(6));

    public async Task<PrescriptionRow?> PrescriptionAsync(Guid id, CancellationToken ct) =>
        (await QueryAsync($"SELECT {PrescriptionColumns} FROM orders.prescription WHERE id = @id", MapPrescription, ct, ("id", id))).SingleOrDefault();

    public async Task<PrescriptionRow?> PrescriptionByRequestAsync(Guid author, Guid requestId, CancellationToken ct) =>
        (await QueryAsync($"SELECT {PrescriptionColumns} FROM orders.prescription WHERE author = @a AND create_request_id = @q", MapPrescription, ct,
            ("a", author), ("q", requestId))).SingleOrDefault();

    public Task<List<PrescriptionRow>> PrescriptionsOfEncounterAsync(Guid encounter, CancellationToken ct) =>
        QueryAsync($"SELECT {PrescriptionColumns} FROM orders.prescription WHERE encounter_id = @e ORDER BY created_at, id", MapPrescription, ct, ("e", encounter));

    /// <summary>患者の処方のすべて（受付によらない。受付の中の並びは <see cref="PrescriptionsOfEncounterAsync"/> と同じ）。</summary>
    public Task<List<PrescriptionRow>> PrescriptionsOfPatientAsync(Guid patient, CancellationToken ct) =>
        QueryAsync($"SELECT {PrescriptionColumns} FROM orders.prescription WHERE patient_id = @p ORDER BY created_at, id", MapPrescription, ct, ("p", patient));

    private const string DraftColumns = """
        prescription_id, version_number, patient_id, author, content_id, revision, last_drafted_at, finalized_version_id, discarded_at,
        attempt_number, base_version_id, correction_reason, create_request_id, created_at
        """;

    private static DraftRow MapDraft(DbDataReader r) =>
        new(r.GetGuid(0), r.GetInt32(1), r.GetGuid(2), r.GetGuid(3), r.GetGuid(4), r.GetInt32(5), r.GetFieldValue<DateTimeOffset>(6), Nullable<Guid>(r, 7),
            Nullable<DateTimeOffset>(r, 8))
        {
            AttemptNumber = r.GetInt16(9),
            BaseVersionId = Nullable<Guid>(r, 10),
            CorrectionReason = NullableString(r, 11),
            CreateRequestId = Nullable<Guid>(r, 12),
            CreatedAt = r.GetFieldValue<DateTimeOffset>(13),
        };

    /// <summary>処方の最新の下書き（版・試みの最大）を FOR UPDATE で読む（同じ下書きへの保存・確定・破棄を1件ずつにする。6.3・6.6・6.7節）。</summary>
    public async Task<DraftRow?> LockLatestDraftAsync(Guid prescription, CancellationToken ct) =>
        (await QueryAsync($"SELECT {DraftColumns} FROM orders.prescription_draft WHERE prescription_id = @p ORDER BY version_number DESC, attempt_number DESC LIMIT 1 FOR UPDATE",
            MapDraft, ct, ("p", prescription))).SingleOrDefault();

    public async Task<DraftRow?> LatestDraftAsync(Guid prescription, CancellationToken ct) =>
        (await QueryAsync($"SELECT {DraftColumns} FROM orders.prescription_draft WHERE prescription_id = @p ORDER BY version_number DESC, attempt_number DESC LIMIT 1",
            MapDraft, ct, ("p", prescription))).SingleOrDefault();

    /// <summary>版と試みで指した下書きを FOR UPDATE で読む（破棄は本文で指した試みを対象にする。15.6.4）。</summary>
    public async Task<DraftRow?> LockDraftAsync(Guid prescription, int versionNumber, int attemptNumber, CancellationToken ct) =>
        (await QueryAsync($"SELECT {DraftColumns} FROM orders.prescription_draft WHERE prescription_id = @p AND version_number = @v AND attempt_number = @a FOR UPDATE",
            MapDraft, ct, ("p", prescription), ("v", versionNumber), ("a", (short)attemptNumber))).SingleOrDefault();

    /// <summary>同じ職員の同じ要求の訂正の下書き（訂正の作成の冪等。15.6.1 の3）。</summary>
    public async Task<DraftRow?> CorrectionDraftByRequestAsync(Guid author, Guid requestId, CancellationToken ct) =>
        (await QueryAsync($"SELECT {DraftColumns} FROM orders.prescription_draft WHERE author = @a AND create_request_id = @q", MapDraft, ct,
            ("a", author), ("q", requestId))).SingleOrDefault();

    /// <summary>同じ版の最後の試みの番号（なければ 0）。</summary>
    public async Task<int> LastAttemptAsync(Guid prescription, int versionNumber, CancellationToken ct) =>
        (await QueryAsync("SELECT coalesce(max(attempt_number), 0) FROM orders.prescription_draft WHERE prescription_id = @p AND version_number = @v",
            r => (int)r.GetInt16(0), ct, ("p", prescription), ("v", versionNumber))).Single();

    /// <summary>書き手の、確定も破棄もしていない訂正の下書き（受付・日をまたぐ。15.7 の open-corrections）。</summary>
    public Task<List<OpenCorrectionRow>> OpenCorrectionsOfAuthorAsync(Guid author, CancellationToken ct) =>
        QueryAsync("""
            SELECT d.prescription_id, d.patient_id, p.encounter_id, d.version_number, d.attempt_number, d.created_at
            FROM orders.prescription_draft d JOIN orders.prescription p ON p.tenant_id = d.tenant_id AND p.id = d.prescription_id
            WHERE d.author = @a AND d.version_number > 1 AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL
            ORDER BY d.created_at, d.prescription_id
            """, r => new OpenCorrectionRow(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetInt32(3), r.GetInt16(4), r.GetFieldValue<DateTimeOffset>(5)), ct, ("a", author));

    public Task<List<DraftRow>> OpenDraftsAsync(IReadOnlyCollection<Guid> prescriptions, CancellationToken ct) =>
        QueryAsync($"""
            SELECT {DraftColumns} FROM orders.prescription_draft
            WHERE prescription_id = ANY(@p) AND finalized_version_id IS NULL AND discarded_at IS NULL ORDER BY prescription_id, version_number
            """, MapDraft, ct, ("p", prescriptions.ToArray()));

    public async Task<ContentRow> ContentAsync(Guid id, CancellationToken ct) =>
        (await QueryAsync("SELECT id, prescription_id, dispensing, complete FROM orders.prescription_content WHERE id = @id",
            r => new ContentRow(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetBoolean(3)), ct, ("id", id))).Single();

    public Task<List<ContentRow>> ContentsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        QueryAsync("SELECT id, prescription_id, dispensing, complete FROM orders.prescription_content WHERE id = ANY(@ids)",
            r => new ContentRow(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetBoolean(3)), ct, ("ids", ids.Distinct().ToArray()));

    /// <summary>中身の行（時点ごとの量を含む）を、中身ごとに行の番号の順で。</summary>
    public async Task<Dictionary<Guid, List<LineRow>>> LinesAsync(IReadOnlyCollection<Guid> contents, CancellationToken ct)
    {
        var ids = contents.Distinct().ToArray();
        var timed = await QueryAsync("""
            SELECT content_id, line_no, timing, amount FROM orders.prescription_line_timing_dose WHERE content_id = ANY(@c)
            ORDER BY content_id, line_no, array_position(ARRAY['morning','noon','evening','bedtime'], timing)
            """, r => (Content: r.GetGuid(0), Line: r.GetInt16(1), Row: new TimedRow(r.GetString(2), r.GetDecimal(3))), ct, ("c", ids));
        var lines = await QueryAsync("""
            SELECT content_id, line_no, drug_release_id, drug_code, drug_name, dose_mode, dose_amount, dose_unit, dose_substance, dose_unit_decimals, dose_per,
                   usage_release_id, usage_code, duration_kind, duration_value, note, total_amount, total_unit, total_unit_decimals
            FROM orders.prescription_line WHERE content_id = ANY(@c) ORDER BY content_id, line_no
            """, r => (Content: r.GetGuid(0), Row: new LineRow(r.GetInt16(1), r.GetGuid(2), r.GetString(3), r.GetString(4), NullableString(r, 5), Nullable<decimal>(r, 6),
                NullableString(r, 7), NullableString(r, 8), Nullable<short>(r, 9), NullableString(r, 10), Nullable<Guid>(r, 11), NullableString(r, 12),
                NullableString(r, 13), Nullable<int>(r, 14), r.GetString(15), [])
            {
                TotalAmount = Nullable<decimal>(r, 16),
                TotalUnit = NullableString(r, 17),
                TotalUnitDecimals = Nullable<short>(r, 18),
            }), ct, ("c", ids));
        var result = ids.ToDictionary(id => id, _ => new List<LineRow>());
        foreach (var (content, row) in lines)
        {
            result[content].Add(row with { Timed = timed.Where(t => t.Content == content && t.Line == row.LineNo).Select(t => t.Row).ToList() });
        }

        return result;
    }

    private const string VersionColumns = """
        v.id, v.prescription_id, v.patient_id, v.version_number, v.content_id, v.author, v.finalized_by, v.finalized_at, v.finalized_from_revision, v.finalize_request_id,
        v.acknowledged_note_lines, v.supersedes_version_id, v.correction_reason
        """;

    private static VersionRow MapVersion(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetInt32(3), r.GetGuid(4), r.GetGuid(5), r.GetGuid(6), r.GetFieldValue<DateTimeOffset>(7), r.GetInt32(8),
            r.GetGuid(9), r.GetFieldValue<short[]>(10))
        {
            SupersedesVersionId = Nullable<Guid>(r, 11),
            CorrectionReason = NullableString(r, 12),
        };

    public async Task<VersionRow?> VersionAsync(Guid id, CancellationToken ct) =>
        (await QueryAsync($"SELECT {VersionColumns} FROM orders.prescription_version v WHERE v.id = @id", MapVersion, ct, ("id", id))).SingleOrDefault();

    public Task<List<VersionRow>> VersionsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        QueryAsync($"SELECT {VersionColumns} FROM orders.prescription_version v WHERE v.id = ANY(@ids)", MapVersion, ct, ("ids", ids.Distinct().ToArray()));

    public async Task<VersionRow?> VersionByRequestAsync(Guid finalizedBy, Guid requestId, CancellationToken ct) =>
        (await QueryAsync($"SELECT {VersionColumns} FROM orders.prescription_version v WHERE v.finalized_by = @b AND v.finalize_request_id = @q", MapVersion, ct,
            ("b", finalizedBy), ("q", requestId))).SingleOrDefault();

    /// <summary>訂正の版に指されていない版（取消を問わない）。</summary>
    private const string LatestVersionCondition =
        "NOT EXISTS (SELECT 1 FROM orders.prescription_version n WHERE n.tenant_id = v.tenant_id AND n.supersedes_version_id = v.id)";

    /// <summary>処方を最初に確定した順（版1の確定の時刻）。訂正の確定で、処方の順と番号が入れ替わらない（HZ-136）。</summary>
    private const string FirstFinalizedOrder = """
        (SELECT f.finalized_at FROM orders.prescription_version f
         WHERE f.tenant_id = v.tenant_id AND f.prescription_id = v.prescription_id AND f.version_number = 1), v.prescription_id
        """;

    /// <summary>
    /// 今の確定版（訂正の版に指されていない版で、その処方に取消の行がないもの。15.5）。写す元の候補・一覧・時系列・BL-4・IEncounterPrescriptionFacts のすべてが
    /// この照会を使う（5.3節の CurrentFinalizedVersions。別に書かない）。
    /// </summary>
    private const string CurrentVersionCondition = LatestVersionCondition + """

        AND NOT EXISTS (SELECT 1 FROM orders.prescription_cancellation c WHERE c.tenant_id = v.tenant_id AND c.prescription_id = v.prescription_id)
        """;

    /// <summary>処方の確定した版のすべて（版の番号の順。15.7 の版の一覧）。</summary>
    public Task<List<VersionRow>> VersionsOfPrescriptionAsync(Guid prescription, CancellationToken ct) =>
        QueryAsync($"SELECT {VersionColumns} FROM orders.prescription_version v WHERE v.prescription_id = @p ORDER BY v.version_number", MapVersion, ct, ("p", prescription));

    /// <summary>処方の最新の確定版（取消を問わない）。確定した版がなければ null。</summary>
    public async Task<VersionRow?> LatestVersionAsync(Guid prescription, CancellationToken ct) =>
        (await QueryAsync($"SELECT {VersionColumns} FROM orders.prescription_version v WHERE v.prescription_id = @p ORDER BY v.version_number DESC LIMIT 1", MapVersion, ct,
            ("p", prescription))).SingleOrDefault();

    /// <summary>処方ごとの最新の確定版（取消を問わない。確定した版のない処方は含めない）。</summary>
    public Task<List<VersionRow>> LatestVersionsOfPrescriptionsAsync(IReadOnlyCollection<Guid> prescriptions, CancellationToken ct) =>
        QueryAsync($"SELECT DISTINCT ON (v.prescription_id) {VersionColumns} FROM orders.prescription_version v WHERE v.prescription_id = ANY(@p) ORDER BY v.prescription_id, v.version_number DESC",
            MapVersion, ct, ("p", prescriptions.Distinct().ToArray()));

    /// <summary>取消した処方の、取消した版（受付の一覧の cancelled。15.7）。</summary>
    public Task<List<VersionRow>> CancelledVersionsOfPrescriptionsAsync(IReadOnlyCollection<Guid> prescriptions, CancellationToken ct) =>
        QueryAsync($"""
            SELECT {VersionColumns} FROM orders.prescription_version v
            JOIN orders.prescription_cancellation c ON c.tenant_id = v.tenant_id AND c.prescription_id = v.prescription_id AND c.cancelled_version_id = v.id
            WHERE v.prescription_id = ANY(@p) ORDER BY c.cancelled_at, v.id
            """, MapVersion, ct, ("p", prescriptions.ToArray()));

    private const string CancellationColumns = """
        prescription_id, patient_id, author, cancelled_version_id, cancelled_version_number, cause, reason, cancelled_by, cancelled_at, cancel_request_id
        """;

    private static CancellationRow MapCancellation(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetGuid(3), r.GetInt32(4), r.GetString(5), r.GetString(6), r.GetGuid(7), r.GetFieldValue<DateTimeOffset>(8), r.GetGuid(9));

    public Task<List<CancellationRow>> CancellationsAsync(IReadOnlyCollection<Guid> prescriptions, CancellationToken ct) =>
        QueryAsync($"SELECT {CancellationColumns} FROM orders.prescription_cancellation WHERE prescription_id = ANY(@p)", MapCancellation, ct,
            ("p", prescriptions.Distinct().ToArray()));

    public async Task<CancellationRow?> CancellationAsync(Guid prescription, CancellationToken ct) =>
        (await CancellationsAsync([prescription], ct)).SingleOrDefault();

    /// <summary>
    /// 処方ごとの、確定も破棄もしていない訂正の下書き（書き手と版の番号だけ。受付の一覧・写す元の候補・時系列の correctionInProgress。15.7）。
    /// </summary>
    public async Task<Dictionary<Guid, (Guid Author, int VersionNumber)>> CorrectionsInProgressAsync(IReadOnlyCollection<Guid> prescriptions, CancellationToken ct) =>
        (await QueryAsync("""
            SELECT prescription_id, author, version_number FROM orders.prescription_draft
            WHERE prescription_id = ANY(@p) AND version_number > 1 AND finalized_version_id IS NULL AND discarded_at IS NULL
            """, r => (Rx: r.GetGuid(0), Author: r.GetGuid(1), Version: r.GetInt32(2)), ct, ("p", prescriptions.Distinct().ToArray())))
        .ToDictionary(x => x.Rx, x => (x.Author, x.Version));

    /// <summary>
    /// 処方ごとの今の確定版。並びは処方を最初に確定した順（版1の確定の時刻）：訂正の確定で処方の順と番号が入れ替わると、
    /// 別の処方を取消す取り違えになる（prescriptions-ui.md 14.15 の3。HZ-136）。
    /// </summary>
    public Task<List<VersionRow>> CurrentVersionsOfPrescriptionsAsync(IReadOnlyCollection<Guid> prescriptions, CancellationToken ct) =>
        QueryAsync($"""
            SELECT {VersionColumns} FROM orders.prescription_version v
            WHERE v.prescription_id = ANY(@p) AND {CurrentVersionCondition}
            ORDER BY {FirstFinalizedOrder}
            """, MapVersion, ct, ("p", prescriptions.ToArray()));

    /// <summary>
    /// 患者の今の確定版のすべて（処方を最初に確定した順）。<paramref name="includeCancelled"/> なら、取消した処方の取消した版も（時系列の includeVoided。15.7）。
    /// 受診の順に並べる・期間で絞る・件数で切るのは <see cref="OrderVisits.NewestVisitFirstAsync"/>（ここで確定の時刻で切ると、前回の受診の処方が落ちる。#1397）。
    /// </summary>
    public Task<List<VersionRow>> VersionsOfPatientAsync(Guid patient, bool includeCancelled, CancellationToken ct) =>
        QueryAsync($"""
            SELECT {VersionColumns} FROM orders.prescription_version v
            WHERE v.patient_id = @p AND (({CurrentVersionCondition}) OR (@inc AND {LatestVersionCondition}))
            ORDER BY {FirstFinalizedOrder}
            """, MapVersion, ct, ("p", patient), ("inc", includeCancelled));

    // ---- 前の受診の処方（受付の集まり。record-history.md 7.5、#1364）。どの照会も患者で絞る ----

    /// <summary>受付の集まりの、確定も破棄もしていない下書き（版1も訂正も。書き手と版の番号だけ）。下書きを作った順。</summary>
    public Task<List<VisitDraftHead>> OpenDraftHeadsOfVisitsAsync(Guid patient, Guid[] encounters, CancellationToken ct) =>
        QueryAsync("""
            SELECT p.encounter_id, d.prescription_id, d.version_number, d.author
            FROM orders.prescription_draft d JOIN orders.prescription p ON p.tenant_id = d.tenant_id AND p.id = d.prescription_id
            WHERE p.patient_id = @p AND p.encounter_id = ANY(@e) AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL
            ORDER BY p.created_at, p.id
            """, r => new VisitDraftHead(r.GetGuid(0), r.GetGuid(1), r.GetInt32(2), r.GetGuid(3)), ct, ("p", patient), ("e", encounters));

    /// <summary>受付の集まりの今の確定版（中身なし）。処方を最初に確定した順（HZ-136）。</summary>
    public Task<List<(Guid Encounter, Guid Prescription, Guid Version, int VersionNumber)>> CurrentVersionHeadsOfVisitsAsync(Guid patient, Guid[] encounters, CancellationToken ct) =>
        QueryAsync($"""
            SELECT p.encounter_id, v.prescription_id, v.id, v.version_number
            FROM orders.prescription_version v JOIN orders.prescription p ON p.tenant_id = v.tenant_id AND p.id = v.prescription_id
            WHERE p.patient_id = @p AND p.encounter_id = ANY(@e) AND {CurrentVersionCondition}
            ORDER BY {FirstFinalizedOrder}
            """, r => (r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetInt32(3)), ct, ("p", patient), ("e", encounters));

    /// <summary>受付の集まりの取消した処方。</summary>
    public Task<List<(Guid Encounter, Guid Prescription)>> CancelledOfVisitsAsync(Guid patient, Guid[] encounters, CancellationToken ct) =>
        QueryAsync("""
            SELECT p.encounter_id, p.id
            FROM orders.prescription_cancellation c JOIN orders.prescription p ON p.tenant_id = c.tenant_id AND p.id = c.prescription_id
            WHERE p.patient_id = @p AND p.encounter_id = ANY(@e)
            """, r => (r.GetGuid(0), r.GetGuid(1)), ct, ("p", patient), ("e", encounters));

    /// <summary>その患者の、指した版と受付（別の患者の版は返さない）。</summary>
    public Task<List<(VersionRow Version, Guid Encounter)>> VersionsOfPatientByIdAsync(Guid patient, IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        QueryAsync($"""
            SELECT {VersionColumns}, p.encounter_id FROM orders.prescription_version v
            JOIN orders.prescription p ON p.tenant_id = v.tenant_id AND p.id = v.prescription_id
            WHERE v.patient_id = @p AND v.id = ANY(@ids)
            """, r => (MapVersion(r), r.GetGuid(13)), ct, ("p", patient), ("ids", ids.Distinct().ToArray()));

    public async Task<bool> IsCurrentVersionAsync(Guid version, CancellationToken ct) =>
        (await QueryAsync($"SELECT count(*) FROM orders.prescription_version v WHERE v.id = @v AND {CurrentVersionCondition}", r => r.GetInt64(0), ct, ("v", version)))
        .Single() == 1;

    /// <summary>
    /// 処方ごとの勧告ロック（6.4節の2・15.5。行のロックは表の UPDATE の権限が要るので使わない）。トランザクションの終わりで外れる。
    /// 鍵は移行のトリガー（PrescriptionCorrections）と同じ定数から組む（写す・訂正・取消と、DB のトリガーが同じ鍵で1件ずつになる）。
    /// </summary>
    public Task LockPrescriptionAdvisoryAsync(Guid prescription, CancellationToken ct) =>
        QueryAsync("SELECT pg_advisory_xact_lock(hashtextextended(@prefix || @t || ':' || @p, @seed))", _ => 0, ct,
            ("prefix", OrdersModule.PrescriptionLockPrefix), ("t", TenantId.ToString()), ("p", prescription.ToString()), ("seed", OrdersModule.PrescriptionLockSeed));

    // ---- 書き込み ----

    public Task InsertPrescriptionAsync(PrescriptionRow row, CancellationToken ct) =>
        ExecAsync("""
            INSERT INTO orders.prescription (id, tenant_id, patient_id, encounter_id, author, copied_from_version_id, created_at, create_request_id)
            VALUES (@id, @t, @p, @e, @a, @src, now(), @q)
            """, ct, ("id", row.Id), ("t", TenantId), ("p", row.PatientId), ("e", row.EncounterId), ("a", row.Author), ("src", row.CopiedFromVersionId),
            ("q", row.CreateRequestId));

    /// <summary>中身と行と時点ごとの量を足す（追記だけ）。</summary>
    public async Task InsertContentAsync(Guid contentId, Guid prescription, Guid patient, string dispensing, bool complete, IReadOnlyList<LineRow> lines, CancellationToken ct)
    {
        await ExecAsync("""
            INSERT INTO orders.prescription_content (id, tenant_id, prescription_id, patient_id, dispensing, complete, created_at, created_by)
            VALUES (@id, @t, @rx, @p, @d, @c, now(), @by)
            """, ct, ("id", contentId), ("t", TenantId), ("rx", prescription), ("p", patient), ("d", dispensing), ("c", complete), ("by", CurrentStaff.Value));
        foreach (var line in lines)
        {
            await ExecAsync("""
                INSERT INTO orders.prescription_line (tenant_id, content_id, content_complete, line_no, drug_release_id, drug_code, drug_name,
                    dose_mode, dose_amount, dose_unit, dose_substance, dose_unit_decimals, dose_per, usage_release_id, usage_code, duration_kind, duration_value, note,
                    total_amount, total_unit, total_unit_decimals)
                VALUES (@t, @c, @cc, @n, @dr, @dc, @dn, @dm, @da, @du, @ds, @dd, @dp, @ur, @uc, @dk, @dv, @note, @ta, @tu, @td)
                """, ct, ("t", TenantId), ("c", contentId), ("cc", complete), ("n", line.LineNo), ("dr", line.DrugReleaseId), ("dc", line.DrugCode), ("dn", line.DrugName),
                ("dm", line.DoseMode), ("da", line.DoseAmount), ("du", line.DoseUnit), ("ds", line.DoseSubstance), ("dd", line.DoseUnitDecimals), ("dp", line.DosePer),
                ("ur", line.UsageReleaseId), ("uc", line.UsageCode), ("dk", line.DurationKind), ("dv", line.DurationValue), ("note", line.Note),
                ("ta", line.TotalAmount), ("tu", line.TotalUnit), ("td", line.TotalUnitDecimals));
            foreach (var timed in line.Timed)
            {
                await ExecAsync("""
                    INSERT INTO orders.prescription_line_timing_dose (tenant_id, content_id, line_no, line_dose_mode, unit_decimals, timing, amount)
                    VALUES (@t, @c, @n, 'per_timing', @d, @tm, @a)
                    """, ct, ("t", TenantId), ("c", contentId), ("n", line.LineNo), ("d", line.DoseUnitDecimals), ("tm", timed.Timing), ("a", timed.Amount));
            }
        }
    }

    public Task InsertDraftAsync(Guid prescription, Guid patient, Guid contentId, CancellationToken ct) =>
        ExecAsync("""
            INSERT INTO orders.prescription_draft (tenant_id, prescription_id, version_number, patient_id, author, content_id, revision, last_drafted_at)
            VALUES (@t, @rx, 1, @p, @a, @c, 1, now())
            """, ct, ("t", TenantId), ("rx", prescription), ("p", patient), ("a", CurrentStaff.Value), ("c", contentId));

    /// <summary>訂正の下書き（版2以降）を足す（15.6.1 の9）。理由は空のまま。</summary>
    public Task InsertCorrectionDraftAsync(Guid prescription, Guid patient, Guid contentId, VersionRow baseVersion, int attemptNumber, Guid requestId, CancellationToken ct) =>
        ExecAsync("""
            INSERT INTO orders.prescription_draft (tenant_id, prescription_id, version_number, attempt_number, patient_id, author, content_id, revision, last_drafted_at,
                base_version_id, base_version_number, correction_reason, create_request_id, created_at)
            VALUES (@t, @rx, @n, @a, @p, @by, @c, 1, now(), @base, @bn, NULL, @q, now())
            """, ct, ("t", TenantId), ("rx", prescription), ("n", baseVersion.VersionNumber + 1), ("a", (short)attemptNumber), ("p", patient), ("by", CurrentStaff.Value),
            ("c", contentId), ("base", baseVersion.Id), ("bn", baseVersion.VersionNumber), ("q", requestId));

    /// <summary>取消の行を足す（15.6.3 の8。追記だけ）。</summary>
    public Task InsertCancellationAsync(PrescriptionRow rx, VersionRow version, string cause, string reason, Guid requestId, CancellationToken ct) =>
        ExecAsync("""
            INSERT INTO orders.prescription_cancellation (tenant_id, prescription_id, patient_id, author, cancelled_version_id, cancelled_version_number, cause, reason,
                cancelled_by, cancelled_at, cancel_request_id)
            VALUES (@t, @rx, @p, @a, @v, @vn, @cause, @reason, @by, now(), @q)
            """, ct, ("t", TenantId), ("rx", rx.Id), ("p", rx.PatientId), ("a", rx.Author), ("v", version.Id), ("vn", version.VersionNumber), ("cause", cause),
            ("reason", reason), ("by", CurrentStaff.Value), ("q", requestId));

    /// <summary>下書きの中身（と訂正の理由）を差し替え、revision を1つ増やす。読んだ revision と「確定も破棄もしていない」を条件に入れ、1行も変わらなければ不具合として例外。</summary>
    public async Task ReplaceDraftContentAsync(DraftRow draft, Guid contentId, string? correctionReason, CancellationToken ct)
    {
        var updated = await ExecAsync("""
            UPDATE orders.prescription_draft SET content_id = @c, revision = revision + 1, last_drafted_at = now(), correction_reason = @reason
            WHERE prescription_id = @rx AND version_number = @v AND attempt_number = @at AND revision = @r AND finalized_version_id IS NULL AND discarded_at IS NULL
            """, ct, ("c", contentId), ("reason", correctionReason), ("rx", draft.PrescriptionId), ("v", draft.VersionNumber), ("at", (short)draft.AttemptNumber),
            ("r", draft.Revision));
        if (updated != 1)
        {
            throw new InvalidOperationException("処方の下書きを保存できませんでした（ロックの下で起きないはずの食い違い）。");
        }
    }

    public async Task MarkFinalizedAsync(DraftRow draft, Guid version, CancellationToken ct)
    {
        var updated = await ExecAsync("""
            UPDATE orders.prescription_draft SET finalized_version_id = @fv
            WHERE prescription_id = @rx AND version_number = @v AND attempt_number = @at AND revision = @r AND finalized_version_id IS NULL AND discarded_at IS NULL
            """, ct, ("fv", version), ("rx", draft.PrescriptionId), ("v", draft.VersionNumber), ("at", (short)draft.AttemptNumber), ("r", draft.Revision));
        if (updated != 1)
        {
            throw new InvalidOperationException("処方の下書きを確定済みにできませんでした（ロックの下で起きないはずの食い違い）。");
        }
    }

    public async Task MarkDiscardedAsync(DraftRow draft, CancellationToken ct)
    {
        var updated = await ExecAsync("""
            UPDATE orders.prescription_draft SET discarded_at = now(), discarded_by = @by
            WHERE prescription_id = @rx AND version_number = @v AND attempt_number = @at AND finalized_version_id IS NULL AND discarded_at IS NULL
            """, ct, ("by", CurrentStaff.Value), ("rx", draft.PrescriptionId), ("v", draft.VersionNumber), ("at", (short)draft.AttemptNumber));
        if (updated != 1)
        {
            throw new InvalidOperationException("処方の下書きを破棄できませんでした（ロックの下で起きないはずの食い違い）。");
        }
    }

    /// <summary>確定した版を足す。訂正の版は、確定した下書きの元の版・理由を写す（15.5 の最後の点）。</summary>
    public Task InsertVersionAsync(VersionRow row, int demographicsVersion, CancellationToken ct) =>
        ExecAsync("""
            INSERT INTO orders.prescription_version (id, tenant_id, prescription_id, patient_id, version_number, supersedes_version_id, supersedes_version_number, correction_reason,
                content_id, content_complete, author, finalized_by, finalized_at, finalized_from_revision, finalize_request_id, patient_demographics_version, acknowledged_note_lines)
            VALUES (@id, @t, @rx, @p, @n, @sv, CASE WHEN @sv::uuid IS NULL THEN NULL ELSE @n - 1 END, @reason, @c, true, @a, @by, now(), @r, @q, @dv, @ack)
            """, ct, ("id", row.Id), ("t", TenantId), ("rx", row.PrescriptionId), ("p", row.PatientId), ("n", row.VersionNumber), ("sv", row.SupersedesVersionId),
            ("reason", row.CorrectionReason), ("c", row.ContentId),
            ("a", row.Author), ("by", row.FinalizedBy), ("r", row.FinalizedFromRevision), ("q", row.FinalizeRequestId), ("dv", demographicsVersion),
            ("ack", row.AcknowledgedNoteLines));

    // ---- 他のモジュールが頼る口 ----

    /// <summary>受付の取消の 409 で残っている種類として示す符号（#531、preinterview.md 6.7）。</summary>
    public string RecordKind => "prescription";

    /// <summary>
    /// 生きている処方の条件（15.4 の IEncounterRecordPresence）：確定も破棄もしていない版1の下書きがある、または確定した版があり取消していない。
    /// 破棄だけの処方・取消した処方は数えない（13節の10 を 15.4 で閉じた。record-corrections.md 10節の3）。p は orders.prescription の別名。
    /// </summary>
    private const string LivePrescriptionCondition = """
        (EXISTS (SELECT 1 FROM orders.prescription_draft d WHERE d.tenant_id = p.tenant_id AND d.prescription_id = p.id AND d.version_number = 1
                   AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL)
         OR (EXISTS (SELECT 1 FROM orders.prescription_version v WHERE v.tenant_id = p.tenant_id AND v.prescription_id = p.id)
             AND NOT EXISTS (SELECT 1 FROM orders.prescription_cancellation c WHERE c.tenant_id = p.tenant_id AND c.prescription_id = p.id)))
        """;

    /// <summary>受付に生きている処方が1件でもあるか（受付の取消の確かめ。<see cref="LivePrescriptionCondition"/>）。</summary>
    public async Task<bool> HasAnyRecordAsync(EncounterId encounter, CancellationToken cancellationToken) =>
        (await QueryAsync($"SELECT count(*) FROM orders.prescription p WHERE p.encounter_id = @e AND {LivePrescriptionCondition}", r => r.GetInt64(0), cancellationToken,
            ("e", encounter.Value))).Single() > 0;

    /// <summary>受付の、確定も破棄もしていない処方の下書き（6.5節）。版1も訂正（版2以降）もすべて返し、訂正の行に印を付ける（呼ぶ側で絞る。15.4）。</summary>
    public async Task<IReadOnlyList<OpenOrderDraft>> ListAsync(EncounterId encounter, CancellationToken cancellationToken) =>
        (await QueryAsync("""
            SELECT d.author, d.version_number FROM orders.prescription_draft d JOIN orders.prescription p ON p.tenant_id = d.tenant_id AND p.id = d.prescription_id
            WHERE p.encounter_id = @e AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL
            """, r => (Author: r.GetGuid(0), Version: r.GetInt32(1)), cancellationToken, ("e", encounter.Value)))
        .Select(a => new OpenOrderDraft("prescription", StaffId.From(a.Author), a.Version > 1)).ToList();

    public async Task<EncounterPrescriptionFacts> GetAsync(EncounterId encounter, CancellationToken cancellationToken) =>
        (await GetManyAsync([encounter], cancellationToken))[encounter];

    /// <summary>受付の集まりの今の確定版と、取消した処方の版（<see cref="GetAsync(EncounterId, CancellationToken)"/> と同じ決まり。2回の照会で読む）。</summary>
    public async Task<IReadOnlyDictionary<EncounterId, EncounterPrescriptionFacts>> GetManyAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(encounters);
        var ids = encounters.Distinct().ToList();
        var rows = await QueryAsync($"""
            SELECT p.encounter_id, v.id, v.finalized_at FROM orders.prescription_version v
            JOIN orders.prescription p ON p.tenant_id = v.tenant_id AND p.id = v.prescription_id
            WHERE p.encounter_id = ANY(@e) AND {CurrentVersionCondition}
            """, r => (Encounter: r.GetGuid(0), Version: r.GetGuid(1), FinalizedAt: r.GetFieldValue<DateTimeOffset>(2)), cancellationToken,
            ("e", ids.Select(e => e.Value).ToArray()));
        var cancelled = await QueryAsync("""
            SELECT p.encounter_id, v.id, c.cancelled_at FROM orders.prescription_version v
            JOIN orders.prescription p ON p.tenant_id = v.tenant_id AND p.id = v.prescription_id
            JOIN orders.prescription_cancellation c ON c.tenant_id = v.tenant_id AND c.prescription_id = v.prescription_id
            WHERE p.encounter_id = ANY(@e)
            """, r => (Encounter: r.GetGuid(0), Version: r.GetGuid(1), CancelledAt: r.GetFieldValue<DateTimeOffset>(2)), cancellationToken,
            ("e", ids.Select(e => e.Value).ToArray()));
        return ids.ToDictionary(e => e, e =>
        {
            var mine = rows.Where(x => x.Encounter == e.Value).ToList();
            var gone = cancelled.Where(x => x.Encounter == e.Value).ToList();
            return new EncounterPrescriptionFacts(mine.Select(x => PrescriptionVersionId.From(x.Version)).ToList(), mine.Count == 0 ? null : mine.Max(x => x.FinalizedAt))
            {
                CancelledVersions = gone.Select(x => PrescriptionVersionId.From(x.Version)).ToList(),
                LastCancelledAt = gone.Count == 0 ? null : gone.Max(x => x.CancelledAt),
            };
        });
    }

    /// <summary>
    /// 受付の集まりの処方の状態（受付一覧の印。15.4 の IEncounterOrderStateSource の処方の側。検査の側と <see cref="OrderStatesOfEncounter"/> でまとめる）。
    /// 処方のない受付は含めない。
    /// </summary>
    internal async Task<IReadOnlyDictionary<EncounterId, PrescriptionMarks>> PrescriptionMarksAsync(
        IReadOnlyCollection<EncounterId> encounters, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(encounters);
        var rows = await QueryAsync($"""
            SELECT p.encounter_id, p.id,
                   {LivePrescriptionCondition},
                   EXISTS (SELECT 1 FROM orders.prescription_cancellation c WHERE c.tenant_id = p.tenant_id AND c.prescription_id = p.id),
                   EXISTS (SELECT 1 FROM orders.prescription_draft d WHERE d.tenant_id = p.tenant_id AND d.prescription_id = p.id AND d.version_number > 1
                             AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL)
            FROM orders.prescription p WHERE p.encounter_id = ANY(@e)
            """, r => (Encounter: r.GetGuid(0), Rx: r.GetGuid(1), Live: r.GetBoolean(2), Cancelled: r.GetBoolean(3), Correcting: r.GetBoolean(4)), cancellationToken,
            ("e", encounters.Distinct().Select(e => e.Value).ToArray()));
        var slipFlags = await slips.ReadAsync(rows.Select(r => r.Rx).ToList(), cancellationToken);
        return rows.GroupBy(r => r.Encounter).ToDictionary(
            g => EncounterId.From(g.Key),
            g => new PrescriptionMarks(g.Any(r => r.Live), g.Any(r => r.Cancelled), g.Any(r => r.Correcting), g.Any(r => slipFlags.TryGetValue(r.Rx, out var f) && f.Any),
                g.Any(r => slipFlags.TryGetValue(r.Rx, out var f) && f.SettlementRequired)));
    }

    /// <summary>
    /// 今の確定版の処方の中身（billing-medical-data.md 4.5）。版ごとに、行が指すマスタの版の薬（請求用コード・含量・製剤の単位・単位の桁）と用法（1日の回数）を添える。
    /// 量の型は行の値から <see cref="MasterIndex.DoseOf"/> で戻す（量を持たない行は確定できないので、戻せなければ不具合として止める）。
    /// </summary>
    public async Task<IReadOnlyList<FinalizedPrescriptionForBilling>> ListCurrentFinalizedAsync(EncounterId encounter, CancellationToken cancellationToken)
    {
        var prescriptions = (await PrescriptionsOfEncounterAsync(encounter.Value, cancellationToken)).Select(p => p.Id).ToList();
        if (prescriptions.Count == 0)
        {
            return [];
        }

        var versions = await CurrentVersionsOfPrescriptionsAsync(prescriptions, cancellationToken);
        if (versions.Count == 0)
        {
            return [];
        }

        var contents = (await ContentsAsync(versions.Select(v => v.ContentId).ToList(), cancellationToken)).ToDictionary(c => c.Id);
        var lines = await LinesAsync(versions.Select(v => v.ContentId).ToList(), cancellationToken);
        var allLines = lines.Values.SelectMany(l => l).ToList();
        var drugs = await DrugsAsync(allLines.Select(l => l.DrugReleaseId).ToList(), allLines.Select(l => l.DrugCode).ToList(), cancellationToken);
        var usages = await UsagesAsync(
            allLines.Where(l => l.UsageReleaseId is not null).Select(l => l.UsageReleaseId!.Value).ToList(),
            allLines.Where(l => l.UsageCode is not null).Select(l => l.UsageCode!).ToList(), cancellationToken);
        var claims = (await QueryAsync(
            "SELECT release_id, code, claim_code FROM orders.drug WHERE release_id = ANY(@r) AND code = ANY(@c)",
            r => (Release: r.GetGuid(0), Code: r.GetString(1), Claim: NullableString(r, 2)), cancellationToken,
            ("r", allLines.Select(l => l.DrugReleaseId).Distinct().ToArray()), ("c", allLines.Select(l => l.DrugCode).Distinct().ToArray())))
            .ToDictionary(x => (x.Release, x.Code), x => x.Claim);

        var result = new List<FinalizedPrescriptionForBilling>(versions.Count);
        foreach (var version in versions)
        {
            var items = new List<FinalizedPrescriptionLineForBilling>();
            foreach (var line in lines[version.ContentId])
            {
                var drug = drugs.FirstOrDefault(d => d.ReleaseId == line.DrugReleaseId && d.Code == line.DrugCode)
                    ?? throw new InvalidOperationException("確定版の行の薬がマスタにありません。");
                var usage = usages.FirstOrDefault(u => u.ReleaseId == line.UsageReleaseId && u.Code == line.UsageCode)
                    ?? throw new InvalidOperationException("確定版の行の用法がマスタにありません。");
                var dose = MasterIndex.DoseOf(line) ?? throw new InvalidOperationException("確定版の行に量がありません。");
                if (!DrugCode.TryParse(line.DrugCode, out var drugCode) || !UsageCode.TryParse(usage.Code, out var usageCode)
                    || !DoseUnitCode.TryParse(drug.ProductUnit, out var productUnit) || line.DurationKind is null || line.DurationValue is not int durationValue)
                {
                    throw new InvalidOperationException("確定版の行の値を読めません。");
                }

                items.Add(new FinalizedPrescriptionLineForBilling(
                    line.LineNo, drugCode, line.DrugName, claims.GetValueOrDefault((line.DrugReleaseId, line.DrugCode)), drug.Route, dose, drug.Strength, productUnit,
                    drug.Units.ToDictionary(u => u.UnitCode, u => (int)u.Decimals, StringComparer.Ordinal), usageCode, usage.TimesPerDay, line.DurationKind, durationValue)
                {
                    UnitLabels = drug.Units.ToDictionary(u => u.UnitCode, u => u.Label, StringComparer.Ordinal),
                    UsageName = usage.Name,
                });
            }

            result.Add(new FinalizedPrescriptionForBilling(
                PrescriptionId.From(version.PrescriptionId), PrescriptionVersionId.From(version.Id), contents[version.ContentId].Dispensing, items));
        }

        return result;
    }
}
