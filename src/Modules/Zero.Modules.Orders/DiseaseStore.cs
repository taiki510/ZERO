using System.Data.Common;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Reception;

namespace Zero.Modules.Orders;

// 病名の表の読み書き（docs/specs/diseases.md 5・6節）。作業の単位の接続とトランザクションで SQL を直に流す（OrdersDbContext の注釈）。
// 時刻は DB の now()。職員の列は ICurrentUser から入れる。医療機関の列は ITenantContext から入れ、行単位のセキュリティが照らす。

internal sealed record DiseaseRow(Guid Id, Guid PatientId, Guid CreatedEncounterId, Guid CreatedBy, Guid CreateRequestId);

/// <summary>取消の行（diseases.md 15.3）。</summary>
internal sealed record DiseaseCancellationRow(
    Guid DiseaseId, Guid PatientId, Guid CancelledVersionId, int CancelledVersionNumber, Guid EncounterId, string Cause, string Reason, Guid CancelledBy,
    DateTimeOffset CancelledAt, Guid CancelRequestId);

internal sealed record DiseaseVersionRow(
    Guid Id, Guid DiseaseId, Guid PatientId, int VersionNumber, Guid? SupersedesVersionId, string ChangeKind, string? CorrectionReason, Guid ContentId,
    Guid EncounterId, Guid FinalizedBy, DateTimeOffset FinalizedAt, Guid FinalizeRequestId);

/// <summary>修飾語の1行（並びの番号は配列の順）。</summary>
internal sealed record DiseaseModifierRef(Guid ReleaseId, string Code);

/// <summary>
/// 病名の中身（版を作るたびに1行）。コード化なら ReleaseId・Code があり Name はマスタの名前の写し、未コード化なら両方 null で Name は医師が書いた名前。
/// </summary>
internal sealed record DiseaseContentRow(
    Guid? ReleaseId, string? Code, string Name, IReadOnlyList<DiseaseModifierRef> Modifiers, DateOnly StartedOn, bool Suspected, bool Primary, string Outcome, DateOnly? OutcomeOn)
{
    public bool Coded => Code is not null;

    /// <summary>病名そのもの（コード化は版と符号、未コード化は名前）が同じか。</summary>
    public bool SameName(DiseaseContentRow other) =>
        Coded ? other.ReleaseId == ReleaseId && other.Code == Code : !other.Coded && other.Name == Name;

    public bool SameModifiers(DiseaseContentRow other) => Modifiers.SequenceEqual(other.Modifiers);

    public bool SameNameModifiersStart(DiseaseContentRow other) => SameName(other) && SameModifiers(other) && StartedOn == other.StartedOn;

    public bool SameFlags(DiseaseContentRow other) => Suspected == other.Suspected && Primary == other.Primary;

    public bool SameOutcome(DiseaseContentRow other) => Outcome == other.Outcome && OutcomeOn == other.OutcomeOn;

    public bool SameAs(DiseaseContentRow other) => SameNameModifiersStart(other) && SameFlags(other) && SameOutcome(other);
}

internal sealed record DiseaseMasterRow(Guid ReleaseId, string Code, string Name, string NameKana, string ClaimCode, bool Available);

internal sealed record ModifierMasterRow(Guid ReleaseId, string Code, string Name, string NameKana, string Position, string ClaimCode, bool Available);

internal sealed class DiseaseStore(IUnitOfWork unitOfWork, ITenantContext tenant, ICurrentUser user) : IEncounterRecordPresence, IEncounterDiseasesForBilling
{
    public StaffId CurrentStaff => user.StaffId ?? throw new InvalidOperationException("職員でない利用者が病名の操作を呼びました。");

    public Guid TenantId => tenant.Required.Value;

    // ---- SQL の補助（SQL の文はこのファイルの定数だけ。値はすべて引数で渡す。PrescriptionStore.Batch と同じ） ----

    private async Task<NpgsqlBatch> CommandAsync(string sql, (string Name, object? Value)[] parameters, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        return PrescriptionStore.Batch((NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction, sql, parameters);
    }

    private async Task<int> ExecAsync(string sql, CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        await using var batch = await CommandAsync(sql, parameters, ct);
        return await batch.ExecuteNonQueryAsync(ct);
    }

    private async Task<List<T>> QueryAsync<T>(string sql, Func<DbDataReader, T> map, CancellationToken ct, params (string Name, object? Value)[] parameters)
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

    public async Task<DateTimeOffset> NowAsync(CancellationToken ct) =>
        (await QueryAsync("SELECT now()", r => r.GetFieldValue<DateTimeOffset>(0), ct)).Single();

    // ---- マスタ（5.2節、7.1節） ----

    /// <summary>今の病名のマスタの版（kind = 'disease'）。読み込まれていなければ null。</summary>
    public async Task<ReleaseRow?> CurrentReleaseAsync(CancellationToken ct) =>
        (await QueryAsync("""
            SELECT r.id, r.kind, r.source, r.version FROM orders.master_current c
            JOIN orders.master_release r ON r.tenant_id = c.tenant_id AND r.id = c.release_id AND r.kind = c.kind
            WHERE c.kind = 'disease'
            """, r => new ReleaseRow(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3)), ct)).SingleOrDefault();

    public Task<List<ReleaseRow>> ReleasesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        QueryAsync("SELECT id, kind, source, version FROM orders.master_release WHERE id = ANY(@ids)",
            r => new ReleaseRow(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3)), ct, ("ids", ids.Distinct().ToArray()));

    private static DiseaseMasterRow MapDiseaseMaster(DbDataReader r) =>
        new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetBoolean(5));

    private static ModifierMasterRow MapModifierMaster(DbDataReader r) =>
        new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetBoolean(6));

    public Task<List<DiseaseMasterRow>> DiseaseMastersAsync(IReadOnlyCollection<Guid> releases, IReadOnlyCollection<string> codes, CancellationToken ct) =>
        QueryAsync("SELECT release_id, code, name, name_kana, claim_code, available FROM orders.disease_master WHERE release_id = ANY(@r) AND code = ANY(@c)",
            MapDiseaseMaster, ct, ("r", releases.Distinct().ToArray()), ("c", codes.Distinct().ToArray()));

    public Task<List<ModifierMasterRow>> ModifierMastersAsync(IReadOnlyCollection<Guid> releases, IReadOnlyCollection<string> codes, CancellationToken ct) =>
        QueryAsync("SELECT release_id, code, name, name_kana, position, claim_code, available FROM orders.disease_modifier_master WHERE release_id = ANY(@r) AND code = ANY(@c)",
            MapModifierMaster, ct, ("r", releases.Distinct().ToArray()), ("c", codes.Distinct().ToArray()));

    /// <summary>今の版の使える病名を、名前・かな・符号の前方一致と部分一致で探す（7.1節。文字の一致だけ）。limit は呼び出し側で 1〜50 に確かめた整数。</summary>
    public Task<List<DiseaseMasterRow>> SearchDiseasesAsync(Guid release, string query, int limit, CancellationToken ct) =>
        QueryAsync("""
            SELECT release_id, code, name, name_kana, claim_code, available FROM orders.disease_master
            WHERE release_id = @r AND available
              AND (@q = '' OR strpos(name, @q) > 0 OR strpos(name_kana, @q) > 0 OR starts_with(lower(code), lower(@q)))
            ORDER BY (starts_with(name, @q) OR starts_with(name_kana, @q)) DESC, name_kana, code LIMIT @limit
            """, MapDiseaseMaster, ct, ("r", release), ("q", query), ("limit", limit));

    public Task<List<ModifierMasterRow>> SearchModifiersAsync(Guid release, string query, int limit, CancellationToken ct) =>
        QueryAsync("""
            SELECT release_id, code, name, name_kana, position, claim_code, available FROM orders.disease_modifier_master
            WHERE release_id = @r AND available
              AND (@q = '' OR strpos(name, @q) > 0 OR strpos(name_kana, @q) > 0 OR starts_with(lower(code), lower(@q)))
            ORDER BY (starts_with(name, @q) OR starts_with(name_kana, @q)) DESC, name_kana, code LIMIT @limit
            """, MapModifierMaster, ct, ("r", release), ("q", query), ("limit", limit));

    // ---- 病名と版 ----

    private const string DiseaseColumns = "id, patient_id, created_encounter_id, created_by, create_request_id";

    private static DiseaseRow MapDisease(DbDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetGuid(3), r.GetGuid(4));

    public async Task<DiseaseRow?> DiseaseAsync(Guid id, CancellationToken ct) =>
        (await QueryAsync($"SELECT {DiseaseColumns} FROM orders.disease WHERE id = @id", MapDisease, ct, ("id", id))).SingleOrDefault();

    public async Task<DiseaseRow?> DiseaseByRequestAsync(Guid createdBy, Guid requestId, CancellationToken ct) =>
        (await QueryAsync($"SELECT {DiseaseColumns} FROM orders.disease WHERE created_by = @b AND create_request_id = @q", MapDisease, ct,
            ("b", createdBy), ("q", requestId))).SingleOrDefault();

    private const string VersionColumns = """
        v.id, v.disease_id, v.patient_id, v.version_number, v.supersedes_version_id, v.change_kind, v.correction_reason, v.content_id, v.encounter_id,
        v.finalized_by, v.finalized_at, v.finalize_request_id
        """;

    private static DiseaseVersionRow MapVersion(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetInt32(3), Nullable<Guid>(r, 4), r.GetString(5), NullableString(r, 6), r.GetGuid(7), r.GetGuid(8),
            r.GetGuid(9), r.GetFieldValue<DateTimeOffset>(10), r.GetGuid(11));

    /// <summary>
    /// 最新の版（後の版に指されていない版。病名ごとにちょうど1つで、取消しても変わらない。diseases.md 15.2）。取消の版の照合・変える操作の前提の版の照合が使う。
    /// </summary>
    private const string LatestVersionCondition = "NOT EXISTS (SELECT 1 FROM orders.disease_version n WHERE n.tenant_id = v.tenant_id AND n.supersedes_version_id = v.id)";

    /// <summary>
    /// 取消していない病名の版（diseases.md 15.2 の NotCancelledCondition。REQ-406 の9）。取消を外す条件はこの1つの定数だけに置き、今の版の一覧・重複の知らせ・
    /// 看護師と管理栄養士の読み・会計連携の公開の読み（ListAsync）・受付の取消の口（HasAnyRecordAsync）のすべてがこれを使う。
    /// </summary>
    internal const string NotCancelledCondition =
        "NOT EXISTS (SELECT 1 FROM orders.disease_cancellation c WHERE c.tenant_id = v.tenant_id AND c.disease_id = v.disease_id)";

    /// <summary>今の版（最新の版で、その病名に取消の行がないもの。diseases.md 4.1・15.2 の CurrentDiseaseVersions）。</summary>
    private const string CurrentVersionCondition = LatestVersionCondition + " AND " + NotCancelledCondition;

    public async Task<DiseaseVersionRow?> VersionAsync(Guid id, CancellationToken ct) =>
        (await QueryAsync($"SELECT {VersionColumns} FROM orders.disease_version v WHERE v.id = @id", MapVersion, ct, ("id", id))).SingleOrDefault();

    public async Task<DiseaseVersionRow?> VersionByRequestAsync(Guid finalizedBy, Guid requestId, CancellationToken ct) =>
        (await QueryAsync($"SELECT {VersionColumns} FROM orders.disease_version v WHERE v.finalized_by = @b AND v.finalize_request_id = @q", MapVersion, ct,
            ("b", finalizedBy), ("q", requestId))).SingleOrDefault();

    public Task<List<DiseaseVersionRow>> VersionsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        QueryAsync($"SELECT {VersionColumns} FROM orders.disease_version v WHERE v.id = ANY(@ids)", MapVersion, ct, ("ids", ids.Distinct().ToArray()));

    public Task<List<DiseaseVersionRow>> VersionsOfDiseasesAsync(IReadOnlyCollection<Guid> diseases, CancellationToken ct) =>
        QueryAsync($"SELECT {VersionColumns} FROM orders.disease_version v WHERE v.disease_id = ANY(@d) ORDER BY v.disease_id, v.version_number", MapVersion, ct,
            ("d", diseases.Distinct().ToArray()));

    public Task<List<DiseaseVersionRow>> VersionsOfDiseaseAsync(Guid disease, CancellationToken ct) =>
        QueryAsync($"SELECT {VersionColumns} FROM orders.disease_version v WHERE v.disease_id = @d ORDER BY v.version_number", MapVersion, ct, ("d", disease));

    /// <summary>病名の最新の版（取消していても返す。取消の有無は <see cref="CancellationAsync"/> で先に確かめる）。</summary>
    public async Task<DiseaseVersionRow> LatestVersionOfDiseaseAsync(Guid disease, CancellationToken ct) =>
        (await QueryAsync($"SELECT {VersionColumns} FROM orders.disease_version v WHERE v.disease_id = @d AND {LatestVersionCondition}", MapVersion, ct, ("d", disease)))
        .SingleOrDefault() ?? throw new InvalidOperationException("病名に最新の版がありません。");

    /// <summary>病名ごとの最新の版（一覧の取消した病名の行。15.5.4）。</summary>
    public Task<List<DiseaseVersionRow>> LatestVersionsOfDiseasesAsync(IReadOnlyCollection<Guid> diseases, CancellationToken ct) =>
        QueryAsync($"SELECT {VersionColumns} FROM orders.disease_version v WHERE v.disease_id = ANY(@d) AND {LatestVersionCondition}", MapVersion, ct,
            ("d", diseases.Distinct().ToArray()));

    /// <summary>患者の今の版すべて（転帰済みを含む）を、病名の版1の確定の時刻・病名の ID の順で。</summary>
    public Task<List<DiseaseVersionRow>> CurrentVersionsOfPatientAsync(Guid patient, CancellationToken ct) =>
        QueryAsync($"""
            SELECT {VersionColumns} FROM orders.disease_version v
            JOIN orders.disease_version first ON first.tenant_id = v.tenant_id AND first.disease_id = v.disease_id AND first.version_number = 1
            WHERE v.patient_id = @p AND {CurrentVersionCondition}
            ORDER BY first.finalized_at, v.disease_id
            """, MapVersion, ct, ("p", patient));

    /// <summary>その受付で確定した版のある病名の ID（一覧の changedInThisEncounter）。</summary>
    public async Task<HashSet<Guid>> DiseasesChangedOnEncounterAsync(Guid encounter, CancellationToken ct) =>
        (await QueryAsync("SELECT DISTINCT disease_id FROM orders.disease_version WHERE encounter_id = @e", r => r.GetGuid(0), ct, ("e", encounter))).ToHashSet();

    /// <summary>
    /// 患者の病名ごとの、版の連なりで訂正（corrected）した版のうち最大の番号（一覧の lastCorrectedVersionNumber。diseases-ui.md 11.1 の2）。
    /// 訂正の版のない病名は入らない。
    /// </summary>
    public async Task<Dictionary<Guid, int>> LastCorrectedVersionNumbersAsync(Guid patient, CancellationToken ct) =>
        (await QueryAsync("""
            SELECT disease_id, max(version_number) FROM orders.disease_version
            WHERE patient_id = @p AND change_kind = 'corrected' GROUP BY disease_id
            """, r => (Disease: r.GetGuid(0), Number: r.GetInt32(1)), ct, ("p", patient))).ToDictionary(x => x.Disease, x => x.Number);

    /// <summary>今の版（current）の、指した符号の病名・修飾語のマスタの行（一覧の availability の判定。diseases-ui.md 11.1 の3）。</summary>
    public async Task<DiseaseMasterIndex> CurrentMasterRowsAsync(Guid current, IEnumerable<DiseaseContentRow> contents, CancellationToken ct)
    {
        var list = contents.ToList();
        var codes = list.Where(c => c.Coded).Select(c => c.Code!).ToList();
        var modifierCodes = list.SelectMany(c => c.Modifiers).Select(m => m.Code).ToList();
        var diseases = codes.Count == 0 ? [] : await DiseaseMastersAsync([current], codes, ct);
        var modifiers = modifierCodes.Count == 0 ? [] : await ModifierMastersAsync([current], modifierCodes, ct);
        return new DiseaseMasterIndex(diseases, modifiers);
    }

    /// <summary>中身を、中身の ID ごとに（修飾語は並びの番号の順）。</summary>
    public async Task<Dictionary<Guid, DiseaseContentRow>> ContentsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var array = ids.Distinct().ToArray();
        var modifiers = await QueryAsync("""
            SELECT content_id, modifier_release_id, modifier_code FROM orders.disease_content_modifier WHERE content_id = ANY(@c) ORDER BY content_id, seq
            """, r => (Content: r.GetGuid(0), Ref: new DiseaseModifierRef(r.GetGuid(1), r.GetString(2))), ct, ("c", array));
        var rows = await QueryAsync("""
            SELECT id, disease_release_id, disease_code, disease_name, started_on, suspected, is_primary, outcome, outcome_on, modifier_count
            FROM orders.disease_content WHERE id = ANY(@c)
            """, r => (Id: r.GetGuid(0), Count: r.GetInt16(9), Row: new DiseaseContentRow(Nullable<Guid>(r, 1), NullableString(r, 2), r.GetString(3), [],
                r.GetFieldValue<DateOnly>(4), r.GetBoolean(5), r.GetBoolean(6), r.GetString(7), Nullable<DateOnly>(r, 8))), ct, ("c", array));
        var result = new Dictionary<Guid, DiseaseContentRow>();
        foreach (var (id, count, row) in rows)
        {
            var mine = modifiers.Where(m => m.Content == id).Select(m => m.Ref).ToList();
            if (mine.Count != count)
            {
                throw new InvalidOperationException("病名の中身の修飾語の数が合いません。");
            }

            result[id] = row with { Modifiers = mine };
        }

        return result;
    }

    /// <summary>
    /// 患者の病名の勧告ロック（6.0節。行のロックは表の UPDATE の権限が要るので使わない）。付ける操作の重複の確かめと、変える操作の版の確かめを、患者ごとに1件ずつにする。
    /// ロックの順は「受付の行 → この勧告ロック → 監査」。トランザクションの終わりで外れる。
    /// </summary>
    public Task LockPatientDiseasesAsync(Guid patient, CancellationToken ct) =>
        QueryAsync("SELECT pg_advisory_xact_lock(hashtextextended(@prefix || @t || ':' || @p, @seed))", _ => 0, ct,
            ("prefix", OrdersModule.DiseaseLockPrefix), ("t", TenantId.ToString()), ("p", patient.ToString()), ("seed", OrdersModule.DiseaseLockSeed));

    // ---- 取消（15.3・15.5） ----

    private const string CancellationColumns = """
        c.disease_id, c.patient_id, c.cancelled_version_id, c.cancelled_version_number, c.encounter_id, c.cause, c.reason, c.cancelled_by, c.cancelled_at,
        c.cancel_request_id
        """;

    private static DiseaseCancellationRow MapCancellation(DbDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetInt32(3), r.GetGuid(4), r.GetString(5), r.GetString(6), r.GetGuid(7), r.GetFieldValue<DateTimeOffset>(8),
            r.GetGuid(9));

    public async Task<DiseaseCancellationRow?> CancellationAsync(Guid disease, CancellationToken ct) =>
        (await QueryAsync($"SELECT {CancellationColumns} FROM orders.disease_cancellation c WHERE c.disease_id = @d", MapCancellation, ct, ("d", disease)))
        .SingleOrDefault();

    public async Task<DiseaseCancellationRow?> CancellationByRequestAsync(Guid cancelledBy, Guid requestId, CancellationToken ct) =>
        (await QueryAsync($"SELECT {CancellationColumns} FROM orders.disease_cancellation c WHERE c.cancelled_by = @b AND c.cancel_request_id = @q", MapCancellation, ct,
            ("b", cancelledBy), ("q", requestId))).SingleOrDefault();

    /// <summary>患者の取消した病名の取消の行（取消の日時の新しい順。一覧の cancelled。15.5.4）。</summary>
    public Task<List<DiseaseCancellationRow>> CancellationsOfPatientAsync(Guid patient, CancellationToken ct) =>
        QueryAsync($"SELECT {CancellationColumns} FROM orders.disease_cancellation c WHERE c.patient_id = @p ORDER BY c.cancelled_at DESC, c.disease_id", MapCancellation, ct,
            ("p", patient));

    /// <summary>取消の行を足す（版・中身・修飾語は変えない。時刻は DB の now()）。</summary>
    public Task InsertCancellationAsync(
        Guid disease, Guid patient, DiseaseVersionRow version, Guid encounter, string cause, string reason, Guid requestId, CancellationToken ct) =>
        ExecAsync("""
            INSERT INTO orders.disease_cancellation (tenant_id, disease_id, patient_id, cancelled_version_id, cancelled_version_number, encounter_id, cause, reason,
                cancelled_by, cancelled_at, cancel_request_id)
            VALUES (@t, @d, @p, @v, @n, @e, @cause, @reason, @by, now(), @q)
            """, ct, ("t", TenantId), ("d", disease), ("p", patient), ("v", version.Id), ("n", version.VersionNumber), ("e", encounter), ("cause", cause),
            ("reason", reason), ("by", CurrentStaff.Value), ("q", requestId));

    // ---- 書き込み（追記だけ） ----

    public Task InsertDiseaseAsync(Guid id, Guid patient, Guid encounter, Guid requestId, CancellationToken ct) =>
        ExecAsync("""
            INSERT INTO orders.disease (id, tenant_id, patient_id, created_encounter_id, created_by, created_at, create_request_id)
            VALUES (@id, @t, @p, @e, @by, now(), @q)
            """, ct, ("id", id), ("t", TenantId), ("p", patient), ("e", encounter), ("by", CurrentStaff.Value), ("q", requestId));

    /// <summary>中身と修飾語を足す（中身 → 修飾語 の順。版はこの後に足す。封のトリガーに当たらない順）。</summary>
    public async Task InsertContentAsync(Guid contentId, Guid disease, Guid patient, DiseaseContentRow content, CancellationToken ct)
    {
        await ExecAsync("""
            INSERT INTO orders.disease_content (id, tenant_id, disease_id, patient_id, disease_release_id, disease_release_kind, disease_code, disease_name,
                started_on, suspected, is_primary, outcome, outcome_on, modifier_count, created_at, created_by)
            VALUES (@id, @t, @d, @p, @r, 'disease', @c, @n, @s, @sus, @pri, @o, @oo, @mc, now(), @by)
            """, ct, ("id", contentId), ("t", TenantId), ("d", disease), ("p", patient), ("r", content.ReleaseId), ("c", content.Code), ("n", content.Name),
            ("s", content.StartedOn), ("sus", content.Suspected), ("pri", content.Primary), ("o", content.Outcome), ("oo", content.OutcomeOn),
            ("mc", (short)content.Modifiers.Count), ("by", CurrentStaff.Value));
        for (var i = 0; i < content.Modifiers.Count; i++)
        {
            await ExecAsync("""
                INSERT INTO orders.disease_content_modifier (tenant_id, content_id, seq, modifier_release_id, modifier_release_kind, modifier_code)
                VALUES (@t, @c, @seq, @r, 'disease', @code)
                """, ct, ("t", TenantId), ("c", contentId), ("seq", (short)(i + 1)), ("r", content.Modifiers[i].ReleaseId), ("code", content.Modifiers[i].Code));
        }

        // 版が指す前に、修飾語の行の数と modifier_count を照らす（5.3節。DB の CHECK は他の行を数えられない）。
        var stored = (await QueryAsync("SELECT count(*), coalesce(min(seq), 1), coalesce(max(seq), 0) FROM orders.disease_content_modifier WHERE content_id = @c",
            r => (Count: r.GetInt64(0), Min: r.GetInt32(1), Max: r.GetInt32(2)), ct, ("c", contentId))).Single();
        if (stored.Count != content.Modifiers.Count || stored.Min != 1 || stored.Max != content.Modifiers.Count)
        {
            throw new InvalidOperationException("病名の中身の修飾語の行が、数・並びの番号と合いません。");
        }
    }

    public Task InsertVersionAsync(DiseaseVersionRow row, int demographicsVersion, CancellationToken ct) =>
        ExecAsync("""
            INSERT INTO orders.disease_version (id, tenant_id, disease_id, patient_id, version_number, supersedes_version_id, supersedes_version_number, change_kind,
                correction_reason, content_id, encounter_id, finalized_by, finalized_at, finalize_request_id, patient_demographics_version)
            VALUES (@id, @t, @d, @p, @n, @prev, @prevn, @k, @reason, @c, @e, @by, now(), @q, @dv)
            """, ct, ("id", row.Id), ("t", TenantId), ("d", row.DiseaseId), ("p", row.PatientId), ("n", row.VersionNumber), ("prev", row.SupersedesVersionId),
            ("prevn", row.SupersedesVersionId is null ? null : row.VersionNumber - 1), ("k", row.ChangeKind), ("reason", row.CorrectionReason), ("c", row.ContentId),
            ("e", row.EncounterId), ("by", row.FinalizedBy), ("q", row.FinalizeRequestId), ("dv", demographicsVersion));

    // ---- 他のモジュールが頼る口 ----

    /// <summary>受付の取消の 409 で残っている種類として示す符号（#531、preinterview.md 6.7）。</summary>
    public string RecordKind => "disease";

    /// <summary>その受付で確定した病名の版が1つでもあるか（受付の取消の確かめ。6.5節）。</summary>
    public async Task<bool> HasAnyRecordAsync(EncounterId encounter, CancellationToken cancellationToken) =>
        (await QueryAsync($"SELECT count(*) FROM orders.disease_version v WHERE v.encounter_id = @e AND {NotCancelledCondition}", r => r.GetInt64(0), cancellationToken,
            ("e", encounter.Value))).Single() > 0;

    /// <summary>
    /// その受付で確定した版のうち、病名に取消の行がある版のすべてと、それらの取消の時刻の最大（diseases.md 15.4。会計連携の「送り直すものなし」と
    /// 送った後に取消した病名の数に使う）。
    /// </summary>
    public async Task<EncounterDiseaseCancellations> CancellationsAsync(EncounterId encounter, CancellationToken cancellationToken)
    {
        var rows = await QueryAsync("""
            SELECT v.id, c.cancelled_at FROM orders.disease_version v
            JOIN orders.disease_cancellation c ON c.tenant_id = v.tenant_id AND c.disease_id = v.disease_id
            WHERE v.encounter_id = @e
            """, r => (Version: r.GetGuid(0), At: r.GetFieldValue<DateTimeOffset>(1)), cancellationToken, ("e", encounter.Value));
        return new EncounterDiseaseCancellations(rows.Select(r => DiseaseVersionId.From(r.Version)).ToHashSet(), rows.Count == 0 ? null : rows.Max(r => r.At));
    }

    /// <summary>
    /// 受付で確定した病名の版（4.3節）。病名ごとに、その受付で確定した版のうち番号がいちばん大きいもの1つ。並びは病名の版1の確定の時刻・病名の ID の順。
    /// 傷病名コード・修飾語コードは版が指すマスタの行の値（今の版で引き直さない）。IsCurrent は読んだ時点の値。
    /// </summary>
    public async Task<IReadOnlyList<FinalizedDiseaseForBilling>> ListAsync(EncounterId encounter, CancellationToken cancellationToken)
    {
        var versions = await QueryAsync($"""
            SELECT {VersionColumns}, NOT EXISTS (SELECT 1 FROM orders.disease_version n WHERE n.tenant_id = v.tenant_id AND n.supersedes_version_id = v.id)
            FROM orders.disease_version v
            JOIN orders.disease_version first ON first.tenant_id = v.tenant_id AND first.disease_id = v.disease_id AND first.version_number = 1
            WHERE v.encounter_id = @e AND {NotCancelledCondition}
              AND NOT EXISTS (SELECT 1 FROM orders.disease_version later
                              WHERE later.tenant_id = v.tenant_id AND later.disease_id = v.disease_id AND later.encounter_id = v.encounter_id
                                AND later.version_number > v.version_number)
            ORDER BY first.finalized_at, v.disease_id
            """, r => (Version: MapVersion(r), IsCurrent: r.GetBoolean(12)), cancellationToken, ("e", encounter.Value));
        if (versions.Count == 0)
        {
            return [];
        }

        var contents = await ContentsAsync(versions.Select(v => v.Version.ContentId).ToList(), cancellationToken);
        var names = await MasterNamesAsync(contents.Values, cancellationToken);
        return versions.Select(x =>
        {
            var content = contents[x.Version.ContentId];
            var view = names.View(content);
            return new FinalizedDiseaseForBilling(
                DiseaseId.From(x.Version.DiseaseId), DiseaseVersionId.From(x.Version.Id), x.Version.VersionNumber, PatientId.From(x.Version.PatientId),
                DiseaseCodes.ChangeKind(x.Version.ChangeKind), view.Name, view.Modifiers, content.StartedOn, content.Suspected, content.Primary,
                DiseaseCodes.OutcomeOf(content.Outcome, content.OutcomeOn), x.IsCurrent, x.Version.FinalizedAt);
        }).ToList();
    }

    /// <summary>中身が指すマスタの行（病名・修飾語）をまとめて読む。</summary>
    public async Task<DiseaseMasterIndex> MasterNamesAsync(IEnumerable<DiseaseContentRow> contents, CancellationToken ct)
    {
        var list = contents.ToList();
        var coded = list.Where(c => c.Coded).ToList();
        var diseases = coded.Count == 0 ? [] : await DiseaseMastersAsync(coded.Select(c => c.ReleaseId!.Value).ToList(), coded.Select(c => c.Code!).ToList(), ct);
        var refs = list.SelectMany(c => c.Modifiers).ToList();
        var modifiers = refs.Count == 0 ? [] : await ModifierMastersAsync(refs.Select(m => m.ReleaseId).ToList(), refs.Select(m => m.Code).ToList(), ct);
        return new DiseaseMasterIndex(diseases, modifiers);
    }
}

/// <summary>読んだマスタの行から、公開の型（DiseaseName・DiseaseModifier）を作る。</summary>
internal sealed class DiseaseMasterIndex(IReadOnlyList<DiseaseMasterRow> diseases, IReadOnlyList<ModifierMasterRow> modifiers)
{
    public DiseaseMasterRow? Disease(Guid release, string code) => diseases.FirstOrDefault(d => d.ReleaseId == release && d.Code == code);

    public ModifierMasterRow? Modifier(Guid release, string code) => modifiers.FirstOrDefault(m => m.ReleaseId == release && m.Code == code);

    public (DiseaseName Name, IReadOnlyList<DiseaseModifier> Modifiers) View(DiseaseContentRow content)
    {
        DiseaseName name;
        if (content.Coded)
        {
            var master = Disease(content.ReleaseId!.Value, content.Code!) ?? throw new InvalidOperationException("確定した病名の版がマスタの行を指していません。");
            if (!DiseaseCode.TryParse(master.Code, out var code) || !DiseaseClaimCode.TryParse(master.ClaimCode, out var claim))
            {
                throw new InvalidOperationException("病名のマスタの値を読めません。");
            }

            name = new CodedDiseaseName(MasterReleaseId.From(master.ReleaseId), code, content.Name, claim);
        }
        else
        {
            name = new UncodedDiseaseName(content.Name);
        }

        var list = content.Modifiers.Select(m =>
        {
            var master = Modifier(m.ReleaseId, m.Code) ?? throw new InvalidOperationException("確定した病名の版の修飾語がマスタの行を指していません。");
            if (!DiseaseModifierCode.TryParse(master.Code, out var code) || !DiseaseModifierClaimCode.TryParse(master.ClaimCode, out var claim))
            {
                throw new InvalidOperationException("修飾語のマスタの値を読めません。");
            }

            return new DiseaseModifier(MasterReleaseId.From(master.ReleaseId), code, master.Name, claim, DiseaseCodes.Position(master.Position));
        }).ToList();
        return (name, list);
    }

    /// <summary>表示名（接頭語＋病名＋接尾語。サーバーの1か所で作る。diseases.md 6.4）。</summary>
    public string DisplayName(DiseaseContentRow content)
    {
        var (name, list) = View(content);
        var text = name is CodedDiseaseName c ? c.Name : ((UncodedDiseaseName)name).Name;
        return string.Concat(list.Where(m => m.Position == ModifierPosition.Prefix).Select(m => m.Name)) + text
            + string.Concat(list.Where(m => m.Position == ModifierPosition.Suffix).Select(m => m.Name));
    }
}

/// <summary>DB の文字の値と公開の列挙の対応（1か所に置く）。</summary>
internal static class DiseaseCodes
{
    public static DiseaseChangeKind ChangeKind(string code) => code switch
    {
        "added" => DiseaseChangeKind.Added,
        "outcome" => DiseaseChangeKind.Outcome,
        "updated" => DiseaseChangeKind.Updated,
        "corrected" => DiseaseChangeKind.Corrected,
        _ => throw new InvalidOperationException("知らない版の変わり方です。"),
    };

    public static DiseaseOutcome Outcome(string code) => code switch
    {
        "none" => DiseaseOutcome.None,
        "cured" => DiseaseOutcome.Cured,
        "died" => DiseaseOutcome.Died,
        "discontinued" => DiseaseOutcome.Discontinued,
        "transferred" => DiseaseOutcome.Transferred,
        _ => throw new InvalidOperationException("知らない転帰です。"),
    };

    public static DiseaseOutcomeOn OutcomeOf(string code, DateOnly? on) =>
        DiseaseOutcomeOn.TryCreate(Outcome(code), on, out var result) ? result : throw new InvalidOperationException("転帰と転帰日の組が正しくありません。");

    public static ModifierPosition Position(string code) => code switch
    {
        "prefix" => ModifierPosition.Prefix,
        "suffix" => ModifierPosition.Suffix,
        _ => throw new InvalidOperationException("知らない修飾語の位置です。"),
    };

    public static readonly string[] OutcomeCodes = ["none", "cured", "died", "discontinued", "transferred"];
}
