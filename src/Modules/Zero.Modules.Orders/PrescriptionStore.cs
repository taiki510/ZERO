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

internal sealed record DrugRow(Guid ReleaseId, string Code, string Name, string NameKana, string ProductUnit, decimal? StrengthAmount, string? StrengthUnit,
    string Route, bool Available, IReadOnlyList<DrugUnitRow> Units)
{
    public DrugUnitRow? Unit(string? code) => code is null ? null : Units.FirstOrDefault(u => u.UnitCode == code);

    public DrugStrength? Strength => StrengthAmount is decimal a && DoseUnitCode.TryParse(StrengthUnit, out var unit) ? new DrugStrength(a, unit) : null;
}

internal sealed record UsageRow(Guid ReleaseId, string Code, string Name, string[] Timings, short? TimesPerDay, string DurationKind, bool Available);

internal sealed record ReleaseRow(Guid Id, string Kind, string Source, string Version);

internal sealed record TimedRow(string Timing, decimal Amount);

/// <summary>中身の1行（orders.prescription_line と時点ごとの量）。</summary>
internal sealed record LineRow(
    short LineNo, Guid DrugReleaseId, string DrugCode, string DrugName,
    string? DoseMode, decimal? DoseAmount, string? DoseUnit, string? DoseSubstance, short? DoseUnitDecimals, string? DosePer,
    Guid? UsageReleaseId, string? UsageCode, string? DurationKind, int? DurationValue, string Note, IReadOnlyList<TimedRow> Timed);

internal sealed record PrescriptionRow(Guid Id, Guid PatientId, Guid EncounterId, Guid Author, Guid? CopiedFromVersionId, DateTimeOffset CreatedAt, Guid CreateRequestId);

internal sealed record ContentRow(Guid Id, Guid PrescriptionId, string Dispensing, bool Complete);

internal sealed record DraftRow(Guid PrescriptionId, int VersionNumber, Guid PatientId, Guid Author, Guid ContentId, int Revision, DateTimeOffset LastDraftedAt,
    Guid? FinalizedVersionId, DateTimeOffset? DiscardedAt);

internal sealed record VersionRow(Guid Id, Guid PrescriptionId, Guid PatientId, int VersionNumber, Guid ContentId, Guid Author, Guid FinalizedBy,
    DateTimeOffset FinalizedAt, int FinalizedFromRevision, Guid FinalizeRequestId, short[] AcknowledgedNoteLines);

/// <summary>今の版（種類ごと）。どちらかがなければマスタが読み込まれていない。</summary>
internal sealed record CurrentReleases(ReleaseRow? Drug, ReleaseRow? Usage);

internal sealed class PrescriptionStore(IUnitOfWork unitOfWork, ITenantContext tenant, ICurrentUser user)
    : IEncounterRecordPresence, IEncounterOpenOrderDrafts, IEncounterPrescriptionFacts, IEncounterPrescriptionContents
{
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
        return drugs.Select(d => new DrugRow(d.Release, d.Code, d.Name, d.Kana, d.ProductUnit, d.StrengthAmount, d.StrengthUnit, d.Route, d.Available,
            units.Where(u => u.Release == d.Release && u.Drug == d.Code).Select(u => u.Unit).ToList())).ToList();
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

    private const string DraftColumns = "prescription_id, version_number, patient_id, author, content_id, revision, last_drafted_at, finalized_version_id, discarded_at";

    private static DraftRow MapDraft(DbDataReader r) =>
        new(r.GetGuid(0), r.GetInt32(1), r.GetGuid(2), r.GetGuid(3), r.GetGuid(4), r.GetInt32(5), r.GetFieldValue<DateTimeOffset>(6), Nullable<Guid>(r, 7),
            Nullable<DateTimeOffset>(r, 8));

    /// <summary>処方の最新の下書きを FOR UPDATE で読む（同じ下書きへの保存・確定・破棄を1件ずつにする。6.3・6.6・6.7節）。</summary>
    public async Task<DraftRow?> LockLatestDraftAsync(Guid prescription, CancellationToken ct) =>
        (await QueryAsync($"SELECT {DraftColumns} FROM orders.prescription_draft WHERE prescription_id = @p ORDER BY version_number DESC LIMIT 1 FOR UPDATE",
            MapDraft, ct, ("p", prescription))).SingleOrDefault();

    public async Task<DraftRow?> LatestDraftAsync(Guid prescription, CancellationToken ct) =>
        (await QueryAsync($"SELECT {DraftColumns} FROM orders.prescription_draft WHERE prescription_id = @p ORDER BY version_number DESC LIMIT 1",
            MapDraft, ct, ("p", prescription))).SingleOrDefault();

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
                   usage_release_id, usage_code, duration_kind, duration_value, note
            FROM orders.prescription_line WHERE content_id = ANY(@c) ORDER BY content_id, line_no
            """, r => (Content: r.GetGuid(0), Row: new LineRow(r.GetInt16(1), r.GetGuid(2), r.GetString(3), r.GetString(4), NullableString(r, 5), Nullable<decimal>(r, 6),
                NullableString(r, 7), NullableString(r, 8), Nullable<short>(r, 9), NullableString(r, 10), Nullable<Guid>(r, 11), NullableString(r, 12),
                NullableString(r, 13), Nullable<int>(r, 14), r.GetString(15), [])), ct, ("c", ids));
        var result = ids.ToDictionary(id => id, _ => new List<LineRow>());
        foreach (var (content, row) in lines)
        {
            result[content].Add(row with { Timed = timed.Where(t => t.Content == content && t.Line == row.LineNo).Select(t => t.Row).ToList() });
        }

        return result;
    }

    private const string VersionColumns = """
        id, prescription_id, patient_id, version_number, content_id, author, finalized_by, finalized_at, finalized_from_revision, finalize_request_id, acknowledged_note_lines
        """;

    private static VersionRow MapVersion(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetInt32(3), r.GetGuid(4), r.GetGuid(5), r.GetGuid(6), r.GetFieldValue<DateTimeOffset>(7), r.GetInt32(8),
            r.GetGuid(9), r.GetFieldValue<short[]>(10));

    public async Task<VersionRow?> VersionAsync(Guid id, CancellationToken ct) =>
        (await QueryAsync($"SELECT {VersionColumns} FROM orders.prescription_version WHERE id = @id", MapVersion, ct, ("id", id))).SingleOrDefault();

    public Task<List<VersionRow>> VersionsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        QueryAsync($"SELECT {VersionColumns} FROM orders.prescription_version WHERE id = ANY(@ids)", MapVersion, ct, ("ids", ids.Distinct().ToArray()));

    public async Task<VersionRow?> VersionByRequestAsync(Guid finalizedBy, Guid requestId, CancellationToken ct) =>
        (await QueryAsync($"SELECT {VersionColumns} FROM orders.prescription_version WHERE finalized_by = @b AND finalize_request_id = @q", MapVersion, ct,
            ("b", finalizedBy), ("q", requestId))).SingleOrDefault();

    /// <summary>
    /// 今の確定版（訂正の版に指されていない版。取消は REQ-405 で足す）。写す元の候補・一覧・BL-4 のすべてがこの照会を使う（5.3節の CurrentFinalizedVersions）。
    /// </summary>
    private const string CurrentVersionCondition = "NOT EXISTS (SELECT 1 FROM orders.prescription_version n WHERE n.tenant_id = v.tenant_id AND n.supersedes_version_id = v.id)";

    public Task<List<VersionRow>> CurrentVersionsOfPrescriptionsAsync(IReadOnlyCollection<Guid> prescriptions, CancellationToken ct) =>
        QueryAsync($"SELECT {VersionColumns} FROM orders.prescription_version v WHERE v.prescription_id = ANY(@p) AND {CurrentVersionCondition} ORDER BY v.finalized_at, v.id",
            MapVersion, ct, ("p", prescriptions.ToArray()));

    public Task<List<VersionRow>> CurrentVersionsOfPatientAsync(Guid patient, int limit, CancellationToken ct) =>
        CurrentVersionsOfPatientAsync(patient, null, null, limit, ct);

    /// <summary>今の確定版（患者の）。確定の時刻が <paramref name="from"/> 以上・<paramref name="before"/> 未満のものだけ（null なら絞らない）。新しい順。</summary>
    public Task<List<VersionRow>> CurrentVersionsOfPatientAsync(Guid patient, DateTimeOffset? from, DateTimeOffset? before, int limit, CancellationToken ct) =>
        QueryAsync($"""
            SELECT {VersionColumns} FROM orders.prescription_version v
            WHERE v.patient_id = @p AND {CurrentVersionCondition}
              AND (@from::timestamptz IS NULL OR v.finalized_at >= @from) AND (@before::timestamptz IS NULL OR v.finalized_at < @before)
            ORDER BY v.finalized_at DESC, v.id LIMIT {limit}
            """, MapVersion, ct, ("p", patient), ("from", from?.UtcDateTime), ("before", before?.UtcDateTime));

    public async Task<bool> IsCurrentVersionAsync(Guid version, CancellationToken ct) =>
        (await QueryAsync($"SELECT count(*) FROM orders.prescription_version v WHERE v.id = @v AND {CurrentVersionCondition}", r => r.GetInt64(0), ct, ("v", version)))
        .Single() == 1;

    /// <summary>元の処方ごとの勧告ロック（6.4節の2。行のロックは表の UPDATE の権限が要るので使わない）。トランザクションの終わりで外れる。</summary>
    public Task LockPrescriptionAdvisoryAsync(Guid prescription, CancellationToken ct) =>
        QueryAsync("SELECT pg_advisory_xact_lock(hashtextextended('orders.prescription:' || @t || ':' || @p, 0))", _ => 0, ct,
            ("t", TenantId.ToString()), ("p", prescription.ToString()));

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
                    dose_mode, dose_amount, dose_unit, dose_substance, dose_unit_decimals, dose_per, usage_release_id, usage_code, duration_kind, duration_value, note)
                VALUES (@t, @c, @cc, @n, @dr, @dc, @dn, @dm, @da, @du, @ds, @dd, @dp, @ur, @uc, @dk, @dv, @note)
                """, ct, ("t", TenantId), ("c", contentId), ("cc", complete), ("n", line.LineNo), ("dr", line.DrugReleaseId), ("dc", line.DrugCode), ("dn", line.DrugName),
                ("dm", line.DoseMode), ("da", line.DoseAmount), ("du", line.DoseUnit), ("ds", line.DoseSubstance), ("dd", line.DoseUnitDecimals), ("dp", line.DosePer),
                ("ur", line.UsageReleaseId), ("uc", line.UsageCode), ("dk", line.DurationKind), ("dv", line.DurationValue), ("note", line.Note));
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

    /// <summary>下書きの中身を差し替え、revision を1つ増やす。読んだ revision と「確定も破棄もしていない」を条件に入れ、1行も変わらなければ不具合として例外。</summary>
    public async Task ReplaceDraftContentAsync(DraftRow draft, Guid contentId, CancellationToken ct)
    {
        var updated = await ExecAsync("""
            UPDATE orders.prescription_draft SET content_id = @c, revision = revision + 1, last_drafted_at = now()
            WHERE prescription_id = @rx AND version_number = @v AND revision = @r AND finalized_version_id IS NULL AND discarded_at IS NULL
            """, ct, ("c", contentId), ("rx", draft.PrescriptionId), ("v", draft.VersionNumber), ("r", draft.Revision));
        if (updated != 1)
        {
            throw new InvalidOperationException("処方の下書きを保存できませんでした（ロックの下で起きないはずの食い違い）。");
        }
    }

    public async Task MarkFinalizedAsync(DraftRow draft, Guid version, CancellationToken ct)
    {
        var updated = await ExecAsync("""
            UPDATE orders.prescription_draft SET finalized_version_id = @fv
            WHERE prescription_id = @rx AND version_number = @v AND revision = @r AND finalized_version_id IS NULL AND discarded_at IS NULL
            """, ct, ("fv", version), ("rx", draft.PrescriptionId), ("v", draft.VersionNumber), ("r", draft.Revision));
        if (updated != 1)
        {
            throw new InvalidOperationException("処方の下書きを確定済みにできませんでした（ロックの下で起きないはずの食い違い）。");
        }
    }

    public async Task MarkDiscardedAsync(DraftRow draft, CancellationToken ct)
    {
        var updated = await ExecAsync("""
            UPDATE orders.prescription_draft SET discarded_at = now(), discarded_by = @by
            WHERE prescription_id = @rx AND version_number = @v AND finalized_version_id IS NULL AND discarded_at IS NULL
            """, ct, ("by", CurrentStaff.Value), ("rx", draft.PrescriptionId), ("v", draft.VersionNumber));
        if (updated != 1)
        {
            throw new InvalidOperationException("処方の下書きを破棄できませんでした（ロックの下で起きないはずの食い違い）。");
        }
    }

    public Task InsertVersionAsync(VersionRow row, int demographicsVersion, CancellationToken ct) =>
        ExecAsync("""
            INSERT INTO orders.prescription_version (id, tenant_id, prescription_id, patient_id, version_number, supersedes_version_id, correction_reason,
                content_id, content_complete, author, finalized_by, finalized_at, finalized_from_revision, finalize_request_id, patient_demographics_version, acknowledged_note_lines)
            VALUES (@id, @t, @rx, @p, @n, NULL, NULL, @c, true, @a, @by, now(), @r, @q, @dv, @ack)
            """, ct, ("id", row.Id), ("t", TenantId), ("rx", row.PrescriptionId), ("p", row.PatientId), ("n", row.VersionNumber), ("c", row.ContentId),
            ("a", row.Author), ("by", row.FinalizedBy), ("r", row.FinalizedFromRevision), ("q", row.FinalizeRequestId), ("dv", demographicsVersion),
            ("ack", row.AcknowledgedNoteLines));

    // ---- 他のモジュールが頼る口 ----

    /// <summary>受付の取消の 409 で残っている種類として示す符号（#531、preinterview.md 6.7）。</summary>
    public string RecordKind => "prescription";

    /// <summary>下書き・破棄したものを含め、受付に処方が1件でもあるか（受付の取消の確かめ。13節の10：破棄しただけの処方も数える）。</summary>
    public async Task<bool> HasAnyRecordAsync(EncounterId encounter, CancellationToken cancellationToken) =>
        (await QueryAsync("SELECT count(*) FROM orders.prescription WHERE encounter_id = @e", r => r.GetInt64(0), cancellationToken, ("e", encounter.Value))).Single() > 0;

    /// <summary>受付の、確定も破棄もしていない処方の下書き（6.5節）。</summary>
    public async Task<IReadOnlyList<OpenOrderDraft>> ListAsync(EncounterId encounter, CancellationToken cancellationToken) =>
        (await QueryAsync("""
            SELECT d.author FROM orders.prescription_draft d JOIN orders.prescription p ON p.tenant_id = d.tenant_id AND p.id = d.prescription_id
            WHERE p.encounter_id = @e AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL
            """, r => r.GetGuid(0), cancellationToken, ("e", encounter.Value)))
        .Select(a => new OpenOrderDraft("prescription", StaffId.From(a))).ToList();

    public async Task<EncounterPrescriptionFacts> GetAsync(EncounterId encounter, CancellationToken cancellationToken)
    {
        var prescriptions = (await PrescriptionsOfEncounterAsync(encounter.Value, cancellationToken)).Select(p => p.Id).ToList();
        var versions = await CurrentVersionsOfPrescriptionsAsync(prescriptions, cancellationToken);
        return new EncounterPrescriptionFacts(
            versions.Select(v => PrescriptionVersionId.From(v.Id)).ToList(),
            versions.Count == 0 ? null : versions.Max(v => v.FinalizedAt));
    }

    /// <summary>受付の集まりの今の確定版（<see cref="GetAsync(EncounterId, CancellationToken)"/> と同じ決まり。1回の照会で読む）。</summary>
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
        return ids.ToDictionary(e => e, e =>
        {
            var mine = rows.Where(x => x.Encounter == e.Value).ToList();
            return new EncounterPrescriptionFacts(mine.Select(x => PrescriptionVersionId.From(x.Version)).ToList(), mine.Count == 0 ? null : mine.Max(x => x.FinalizedAt));
        });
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
                    drug.Units.ToDictionary(u => u.UnitCode, u => (int)u.Decimals, StringComparer.Ordinal), usageCode, usage.TimesPerDay, line.DurationKind, durationValue));
            }

            result.Add(new FinalizedPrescriptionForBilling(
                PrescriptionId.From(version.PrescriptionId), PrescriptionVersionId.From(version.Id), contents[version.ContentId].Dispensing, items));
        }

        return result;
    }
}
