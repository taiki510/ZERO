using System.Net;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 記録の表（records スキーマ。docs/specs/visit-flow.md 5.2・11.1 の #245、ADR-0024）の、DB での守りの受入試験（#245、リスクA）。実装より先に qa が書いた。
/// REQ-320 の3：アプリが接続に使う DB の役割（zero_app_login）から、確定した版・記録の行を UPDATE・DELETE・TRUNCATE しても DB が拒む。
/// 設計メモが決めていなくて推測した点：下書きの「守る列」のトリガーの SQLSTATE と関数名は決まっていない（受付は ZR001・reception.encounter_state_keep_identity()）。
/// ここでは「records スキーマの PL/pgSQL 関数が投げた」ことと、主キー・外部キー・行単位のセキュリティが止めたのではないことまで見る。
/// 起動時の確かめ（DatabaseRoleGuard の7）と関門のファイル（DatabasePrivilegeRules）に records.clinical_record・records.record_version を足すことは、
/// 既存の DatabasePrivilegeRulesGateTests の形が実装の PR で確かめる（関門のファイルなので、この PR では触らない）。
/// </summary>
public sealed class Issue245RecordsDatabaseTests : RecordsTestBase
{
    private static async Task<T> InTransactionAsync<T>(string connectionString, Guid? tenant, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> body)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        if (tenant is not null)
        {
            await using var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx);
            set.Parameters.AddWithValue("t", tenant.Value.ToString());
            await set.ExecuteScalarAsync(Ct);
        }

        try
        {
            return await body(connection, tx);
        }
        finally
        {
            await tx.RollbackAsync(Ct); // どの試験も行を残さない
        }
    }

    private static async Task<int> ExecAsync(NpgsqlConnection c, NpgsqlTransaction tx, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, c, tx);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection c, NpgsqlTransaction tx, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, c, tx);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        var result = await command.ExecuteScalarAsync(Ct);
        return result is DBNull ? null : result;
    }

    private Task<T> AsAppAsync<T>(Guid? tenant, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> body) =>
        InTransactionAsync(Root.Database.ConnectionString, tenant, body);

    private Task<T> AsOwnerAsync<T>(Guid? tenant, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> body) =>
        InTransactionAsync(Root.Database.OwnerConnectionString, tenant, body);

    /// <summary>確定した版1件まで用意する（API 経由）。</summary>
    private async Task<(Setup S, string PatientId, string EncounterId, Guid RecordId, Guid VersionId, int Revision)> FinalizedAsync()
    {
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync();
        var response = await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (s, patientId, encounterId, Guid.Parse(recordId), Guid.Parse((string)(await JsonOf(response))!["versionId"]!), revision);
    }

    // ---------- 表の権限（REQ-320 の3、ADR-0024） ----------

    [Theory]
    [Trait("Req", "REQ-320-3")]
    [Trait("Hazard", "HZ-103")]
    [InlineData("UPDATE records.record_version SET subjective = '書き換え'")]
    [InlineData("UPDATE records.record_version SET finalized_by = gen_random_uuid()")]
    [InlineData("UPDATE records.record_version SET finalized_at = now()")]
    [InlineData("DELETE FROM records.record_version")]
    [InlineData("TRUNCATE records.record_version")]
    [InlineData("UPDATE records.clinical_record SET patient_id = gen_random_uuid()")]
    [InlineData("UPDATE records.clinical_record SET author = gen_random_uuid()")]
    [InlineData("DELETE FROM records.clinical_record")]
    [InlineData("TRUNCATE records.clinical_record")]
    [InlineData("DELETE FROM records.record_draft")]
    [InlineData("TRUNCATE records.record_draft")]
    public async Task REQ320_3_app_connection_cannot_update_delete_or_truncate_the_finalized_version_or_the_record_and_cannot_delete_drafts(string sql)
    {
        var (s, _, _, _, versionId, _) = await FinalizedAsync();

        var ex = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, (c, tx) => ExecAsync(c, tx, sql)));

        Assert.Equal("42501", ex.SqlState);
        Assert.Equal(1, await CountVersionsAsync(s.Tenant));
        Assert.Equal("咳が続く", await ScalarAdminAsync("SELECT subjective FROM records.record_version WHERE id = @i", ("i", versionId)));
    }

    [Fact]
    [Trait("Req", "REQ-320-3")]
    public async Task REQ320_3_app_connection_may_insert_and_select_the_finalized_tables_and_may_not_do_more()
    {
        await FinalizedAsync();

        // 版・記録は SELECT と INSERT だけ、下書きは SELECT・INSERT・UPDATE だけ（5.2 の表）
        string[] expectations =
        [
            "records.record_version|SELECT,INSERT",
            "records.clinical_record|SELECT,INSERT",
            "records.record_draft|SELECT,INSERT,UPDATE",
        ];
        foreach (var line in expectations)
        {
            var parts = line.Split('|');
            var allowed = parts[1].Split(',');
            foreach (var privilege in new[] { "SELECT", "INSERT", "UPDATE", "DELETE", "TRUNCATE", "REFERENCES", "TRIGGER" })
            {
                var has = (bool)(await ScalarAdminAsync($"SELECT has_table_privilege('zero_app_login', '{parts[0]}', '{privilege}')"))!;
                Assert.Equal(allowed.Contains(privilege), has);
            }
        }

        // 列単位の付与がない（表単位の権限だけ）
        var columnOnly = await ScalarAdminAsync("""
            SELECT count(*) FROM information_schema.column_privileges c
            WHERE c.grantee = 'zero_app' AND c.table_schema = 'records'
              AND NOT EXISTS (SELECT 1 FROM information_schema.table_privileges t
                              WHERE t.grantee = c.grantee AND t.table_schema = c.table_schema AND t.table_name = c.table_name AND t.privilege_type = c.privilege_type)
            """);
        Assert.Equal(0L, columnOnly);
    }

    // ---------- 下書きの守る列のトリガー（5.2、11.1） ----------

    private static void AssertRaisedByGuardTrigger(PostgresException ex)
    {
        Assert.NotEqual("23505", ex.SqlState);
        Assert.NotEqual("23503", ex.SqlState);
        Assert.NotEqual("42501", ex.SqlState); // 主キー・外部キー・行単位のセキュリティが先に止めたのではない
        Assert.Contains("PL/pgSQL function records.", ex.Where ?? string.Empty, StringComparison.Ordinal); // records スキーマのトリガーの関数が投げた
    }

    [Theory]
    [Trait("Req", "NFR-012-3")]
    [Trait("Hazard", "HZ-101")]
    [Trait("Hazard", "HZ-102")]
    [InlineData("author", "gen_random_uuid()")]
    [InlineData("patient_id", "gen_random_uuid()")]
    [InlineData("record_id", "gen_random_uuid()")]
    [InlineData("version_number", "version_number + 1")]
    [InlineData("tenant_id", "gen_random_uuid()")]
    public async Task app_connection_cannot_rewrite_the_identifying_columns_of_a_draft_and_the_row_stays(string column, string newValue)
    {
        var (s, _, _, recordId, _) = await OneDraftAsync();
        var record = Guid.Parse(recordId);

        // 守る列は、トリガーが拒む（BEFORE UPDATE は主キー・外部キーの検査より先に動く）。外した実装は SqlState が 23503・42501 などになり、ここで落ちる
        var ex = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, (c, tx) =>
            ExecAsync(c, tx, $"UPDATE records.record_draft SET {column} = {newValue} WHERE record_id = @r", ("r", record))));
        AssertRaisedByGuardTrigger(ex);

        Assert.Equal(1L, await ScalarAdminAsync("SELECT count(*) FROM records.record_draft WHERE record_id = @r AND tenant_id = @t", ("r", record), ("t", s.Tenant.Id)));
        Assert.Equal(s.PhysicianStaff.StaffId, (Guid)(await ScalarAdminAsync("SELECT author FROM records.record_draft WHERE record_id = @r", ("r", record)))!);
    }

    [Fact]
    [Trait("Req", "NFR-012-3")]
    [Trait("Hazard", "HZ-101")]
    [Trait("Hazard", "HZ-102")]
    public async Task the_owner_connection_cannot_swap_the_draft_to_another_record_by_removing_the_other_row_first()
    {
        // 相手の下書きを消してから付け替える形。2つの下書きは別の患者なので外部キー（23503）でも止まりうるが、AssertRaisedByGuardTrigger が 23503 を落とすのでトリガーが止めたことまで確かめられる
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s));
        var (a, _) = await CreateDraftOkAsync(s.Physician, e1, p1.Id);
        var (b, _) = await CreateDraftOkAsync(s.Physician, e2, p2.Id);

        var ex = await Assert.ThrowsAsync<PostgresException>(() => AsOwnerAsync(s.Tenant.Id, async (c, tx) =>
        {
            var deleted = await ExecAsync(c, tx, "DELETE FROM records.record_draft WHERE tenant_id = @t AND record_id = @b", ("t", s.Tenant.Id), ("b", Guid.Parse(b)));
            if (deleted != 1) throw new InvalidOperationException($"相手の下書きを消せなかった：{deleted}"); // 例外の外で確かめる（DELETE の失敗と取り違えない）
            return await ExecAsync(c, tx, "UPDATE records.record_draft SET record_id = @b WHERE tenant_id = @t AND record_id = @a", ("a", Guid.Parse(a)), ("b", Guid.Parse(b)), ("t", s.Tenant.Id));
        }));
        AssertRaisedByGuardTrigger(ex);
        Assert.Equal(1L, await ScalarAdminAsync("SELECT count(*) FROM records.record_draft WHERE record_id = @a", ("a", Guid.Parse(a))));
        Assert.Equal(1L, await ScalarAdminAsync("SELECT count(*) FROM records.record_draft WHERE record_id = @b", ("b", Guid.Parse(b))));
    }

    [Fact]
    [Trait("Req", "REQ-303-2")]
    public async Task the_app_connection_may_update_the_four_fields_and_the_working_columns_and_writing_the_same_identity_value_is_not_refused()
    {
        var (s, _, _, recordId, revision) = await OneDraftAsync();
        var record = Guid.Parse(recordId);

        var changed = await AsAppAsync(s.Tenant.Id, (c, tx) => ExecAsync(c, tx,
            "UPDATE records.record_draft SET subjective = '更新', objective = '更新', assessment = '更新', plan = '更新', clinical_at = clinical_at, " +
            "revision = revision + 1, last_drafted_at = now() WHERE record_id = @r", ("r", record)));
        Assert.Equal(1, changed);

        var same = await AsAppAsync(s.Tenant.Id, (c, tx) => ExecAsync(c, tx,
            "UPDATE records.record_draft SET tenant_id = tenant_id, record_id = record_id, patient_id = patient_id, author = author, version_number = version_number, " +
            "subjective = subjective WHERE record_id = @r", ("r", record)));
        Assert.Equal(1, same);
        Assert.Equal(revision, Convert.ToInt32(await ScalarAdminAsync("SELECT revision FROM records.record_draft WHERE record_id = @r", ("r", record)), System.Globalization.CultureInfo.InvariantCulture)); // 試験の更新は巻き戻っている
    }

    [Fact]
    [Trait("Req", "REQ-320-3")]
    [Trait("Hazard", "HZ-101")]
    [Trait("Hazard", "HZ-102")]
    public async Task app_connection_cannot_disable_the_trigger_cannot_turn_off_triggers_by_session_setting_and_the_trigger_is_enabled()
    {
        var (s, _, _, _, _) = await OneDraftAsync();

        var disable = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, (c, tx) =>
            ExecAsync(c, tx, "ALTER TABLE records.record_draft DISABLE TRIGGER ALL")));
        Assert.Equal("42501", disable.SqlState);
        var replica = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, (c, tx) =>
            ExecAsync(c, tx, "SET session_replication_role = replica")));
        Assert.Equal("42501", replica.SqlState);

        Assert.Equal(false, await ScalarAdminAsync("SELECT has_parameter_privilege('zero_app', 'session_replication_role', 'SET')"));
        Assert.True(Convert.ToInt64(await ScalarAdminAsync(
            "SELECT count(*) FROM pg_trigger t JOIN pg_proc p ON p.oid = t.tgfoid JOIN pg_namespace n ON n.oid = p.pronamespace " +
            "WHERE t.tgrelid = 'records.record_draft'::regclass AND NOT t.tgisinternal AND t.tgenabled = 'O' AND n.nspname = 'records' " +
            "AND (t.tgtype & 1) = 1 AND (t.tgtype & 2) = 2 AND (t.tgtype & 16) = 16"),
            System.Globalization.CultureInfo.InvariantCulture) >= 1);
    }

    // ---------- 値の制約（5.2 の表） ----------

    private const string InsertVersionSql =
        "INSERT INTO records.record_version (id, tenant_id, record_id, patient_id, version_number, subjective, objective, assessment, plan, clinical_at, last_drafted_at, " +
        "author, finalized_by, patient_demographics_version, finalized_from_revision, finalize_request_id) " +
        "SELECT gen_random_uuid(), tenant_id, record_id, patient_id, @n, @s, @o, @a, @p, clinical_at, last_drafted_at, author, @fb, 1, 1, @req FROM records.record_draft WHERE record_id = @r";

    private async Task<string?> TryInsertVersionAsync(Setup s, Guid recordId, int number, string subjective, string objective, string assessment, string plan, Guid finalizedBy, Guid? requestId = null)
    {
        try
        {
            await AsOwnerAsync(s.Tenant.Id, (c, tx) => ExecAsync(c, tx, InsertVersionSql,
                ("n", number), ("s", subjective), ("o", objective), ("a", assessment), ("p", plan), ("fb", finalizedBy), ("req", requestId ?? Guid.NewGuid()), ("r", recordId)));
            return null;
        }
        catch (PostgresException ex)
        {
            return ex.SqlState;
        }
    }

    [Theory]
    [Trait("Req", "REQ-303-1")]
    [InlineData("", "", "", "")]
    [InlineData("  ", "\n", "　", "\t")]
    public async Task all_empty_or_blank_fields_are_refused_by_the_database_check_even_for_the_owner(string subjective, string objective, string assessment, string plan)
    {
        var (s, _, _, recordId, _) = await OneDraftAsync();

        Assert.Equal("23514", await TryInsertVersionAsync(s, Guid.Parse(recordId), 1, subjective, objective, assessment, plan, s.PhysicianStaff.StaffId));
        Assert.Null(await TryInsertVersionAsync(s, Guid.Parse(recordId), 1, "", "", "", "一欄だけ", s.PhysicianStaff.StaffId)); // 1欄あれば通る（試験の終わりに戻る）
    }

    [Fact]
    [Trait("Req", "REQ-320-1")]
    public async Task a_version_finalized_by_someone_other_than_the_author_is_refused_by_the_database_in_this_stage()
    {
        var (s, _, _, recordId, _) = await OneDraftAsync();
        var (_, other) = await LoginStaffAsync(s.Tenant, "test-user-15", "架空 医師二", Role.Physician);

        Assert.Equal("23514", await TryInsertVersionAsync(s, Guid.Parse(recordId), 1, "x", "", "", "", other.StaffId)); // CHECK (finalized_by = author)。代行入力（M3）で置き換える
    }

    [Fact]
    [Trait("Req", "REQ-320-5")]
    [Trait("Hazard", "HZ-104")]
    public async Task a_second_version_1_and_a_reused_finalize_request_id_are_refused_by_unique_constraints()
    {
        var (s, _, _, recordId, versionId, _) = await FinalizedAsync();
        var requestId = (Guid)(await ScalarAdminAsync("SELECT finalize_request_id FROM records.record_version WHERE record_id = @r", ("r", recordId)))!;

        // 版1をもう一度：他の CHECK は満たす形（前の版・理由なし）。(記録, 版の番号) の一意で 23505
        Assert.Equal("23505", await TryInsertVersionAsync(s, recordId, 1, "x", "", "", "", s.PhysicianStaff.StaffId));

        // 版2：前の版と理由を正しく付ける（CHECK は先に評価されるので、これを満たさないと一意の検査まで届かない）。
        // 対照：新しい requestId なら通る（試験の終わりに戻る）。同じ確定の requestId だけが違いのとき、(確定した職員, requestId) の一意で 23505
        Assert.Null(await TryInsertVersion2Async(s, versionId, Guid.NewGuid()));
        Assert.Equal("23505", await TryInsertVersion2Async(s, versionId, requestId));
        Assert.Equal(1, await CountVersionsAsync(s.Tenant));
    }

    private const string InsertVersion2Sql =
        // #422 で置き換えた版の番号の列を足した（版の番号の組の CHECK。record-corrections.md 5.2）
        "INSERT INTO records.record_version (id, tenant_id, record_id, patient_id, version_number, supersedes_version_id, supersedes_version_number, correction_reason, subjective, objective, assessment, plan, " +
        "clinical_at, last_drafted_at, author, finalized_by, patient_demographics_version, finalized_from_revision, finalize_request_id) " +
        "SELECT gen_random_uuid(), tenant_id, record_id, patient_id, 2, id, 1, '架空の理由：誤記の訂正', subjective, objective, assessment, plan, clinical_at, last_drafted_at, author, finalized_by, " +
        "patient_demographics_version, 1, @req FROM records.record_version WHERE id = @v1";

    private async Task<string?> TryInsertVersion2Async(Setup s, Guid version1, Guid requestId)
    {
        try
        {
            await AsOwnerAsync(s.Tenant.Id, (c, tx) => ExecAsync(c, tx, InsertVersion2Sql, ("req", requestId), ("v1", version1)));
            return null;
        }
        catch (PostgresException ex)
        {
            return ex.SqlState;
        }
    }

    [Theory]
    [Trait("Req", "REQ-303-1")]
    [InlineData("INSERT INTO records.clinical_record (id, tenant_id, patient_id, record_context, encounter_id, record_type, author, create_request_id) VALUES (gen_random_uuid(), @t, @p, 'no_encounter', NULL, 'physician_soap', @a, gen_random_uuid())")]
    [InlineData("INSERT INTO records.clinical_record (id, tenant_id, patient_id, record_context, encounter_id, record_type, author, create_request_id) VALUES (gen_random_uuid(), @t, @p, 'encounter', NULL, 'physician_soap', @a, gen_random_uuid())")]
    [InlineData("INSERT INTO records.clinical_record (id, tenant_id, patient_id, record_context, encounter_id, record_type, author, create_request_id) VALUES (gen_random_uuid(), @t, @p, 'encounter', gen_random_uuid(), 'nursing', @a, gen_random_uuid())")]
    public async Task a_record_with_a_context_or_type_outside_this_stage_is_refused_by_the_database(string sql)
    {
        var (s, patientId, _, _, _) = await OneDraftAsync();

        var ex = await Assert.ThrowsAsync<PostgresException>(() => AsOwnerAsync(s.Tenant.Id, (c, tx) =>
            ExecAsync(c, tx, sql, ("t", s.Tenant.Id), ("p", Guid.Parse(patientId)), ("a", s.PhysicianStaff.StaffId))));
        Assert.Equal("23514", ex.SqlState);
    }

    [Fact]
    [Trait("Req", "REQ-303-1")]
    public async Task a_draft_over_20000_characters_is_refused_by_the_database()
    {
        var (s, _, _, recordId, _) = await OneDraftAsync();

        var ex = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, (c, tx) =>
            ExecAsync(c, tx, "UPDATE records.record_draft SET subjective = repeat('あ', 20001) WHERE record_id = @r", ("r", Guid.Parse(recordId)))));
        Assert.Equal("23514", ex.SqlState);
    }

    [Fact]
    [Trait("Req", "REQ-303-1")]
    [Trait("Hazard", "HZ-104")]
    public async Task two_drafts_cannot_share_the_same_create_request_id_of_the_same_author()
    {
        var (s, _, _, _, _) = await OneDraftAsync();
        var requestId = (Guid)(await ScalarAdminAsync("SELECT create_request_id FROM records.clinical_record WHERE tenant_id = @t", ("t", s.Tenant.Id)))!;

        var ex = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, (c, tx) => ExecAsync(c, tx,
            "INSERT INTO records.clinical_record (id, tenant_id, patient_id, record_context, encounter_id, record_type, author, create_request_id) " +
            "SELECT gen_random_uuid(), tenant_id, patient_id, record_context, encounter_id, record_type, author, @req FROM records.clinical_record WHERE tenant_id = @t",
            ("t", s.Tenant.Id), ("req", requestId))));
        Assert.Equal("23505", ex.SqlState);
    }

    // ---------- 医療機関の分離（行単位のセキュリティ。REQ-703） ----------

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    public async Task row_level_security_hides_records_rows_without_a_tenant_and_from_another_tenant_and_refuses_foreign_writes()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var pa = await RegisterOkAsync(a.Clerk, Person(1));
        var ea = await CreateOkAsync(a.Clerk, CreateBody(pa.Id, a));
        var (recordA, revisionA) = await CreateDraftOkAsync(a.Physician, ea, pa.Id);
        revisionA = await SaveOkAsync(a.Physician, recordA, pa.Id, ea, revisionA, "Aの訴え", "", "", ""); // 全部空の確定は 400（REQ-303 の1）。1欄は書いてから確定する
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(a.Physician, recordA, pa.Id, ea, revisionA)).StatusCode);
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        string[] tables = ["clinical_record", "record_draft", "record_version"];

        foreach (var table in tables)
        {
            Assert.Equal(0L, await AsAppAsync(null, (c, tx) => ScalarAsync(c, tx, $"SELECT count(*) FROM records.{table}")));
            Assert.Equal(0L, await AsAppAsync(b.Tenant.Id, (c, tx) => ScalarAsync(c, tx, $"SELECT count(*) FROM records.{table} WHERE tenant_id = @t", ("t", a.Tenant.Id))));
        }

        // B の接続で、A の医療機関の行を書く
        var insert = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(b.Tenant.Id, (c, tx) => ExecAsync(c, tx,
            "INSERT INTO records.clinical_record (id, tenant_id, patient_id, record_context, encounter_id, record_type, author, create_request_id) " +
            "VALUES (gen_random_uuid(), @t, @p, 'encounter', @e, 'physician_soap', @a, gen_random_uuid())",
            ("t", a.Tenant.Id), ("p", Guid.Parse(pa.Id)), ("e", Guid.Parse(ea)), ("a", a.PhysicianStaff.StaffId))));
        Assert.Equal("42501", insert.SqlState); // 行単位のセキュリティの WITH CHECK
        Assert.Equal(0, await AsAppAsync(b.Tenant.Id, (c, tx) => ExecAsync(c, tx, "UPDATE records.record_draft SET revision = revision WHERE record_id = @r", ("r", Guid.Parse(recordA)))));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    [Trait("Hazard", "HZ-101")]
    public async Task a_version_or_draft_cannot_point_at_a_record_of_another_patient_or_another_record()
    {
        // 版・下書きは (tenant, record, patient) の組で記録を指す。別の患者・別の記録の版を指す誤りを DB が止める（5.2）
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s));
        var (r1, rev1) = await CreateDraftOkAsync(s.Physician, e1, p1.Id);
        rev1 = await SaveOkAsync(s.Physician, r1, p1.Id, e1, rev1, "一人目の訴え", "", "", ""); // 全部空の確定は 400。1欄は書いてから確定する
        var (r2, rev2) = await CreateDraftOkAsync(s.Physician, e2, p2.Id);
        await SaveOkAsync(s.Physician, r2, p2.Id, e2, rev2, "二人目の訴え", "", "", ""); // 下で版を足す行が、4欄の CHECK で先に止まらないように
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(s.Physician, r1, p1.Id, e1, rev1)).StatusCode);

        // 記録 r2 の下書きに、記録 r1 の版を結び付ける
        var version1 = (Guid)(await ScalarAdminAsync("SELECT id FROM records.record_version WHERE record_id = @r", ("r", Guid.Parse(r1))))!;
        var bind = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, (c, tx) => ExecAsync(c, tx,
            "UPDATE records.record_draft SET finalized_version_id = @v WHERE record_id = @r", ("v", version1), ("r", Guid.Parse(r2)))));
        Assert.Equal("23503", bind.SqlState);

        // 記録 r2（患者 p2）の版1を、患者 p1 の組で足す。他の CHECK は満たす形にして、患者の組の食い違いだけを残す
        // （CHECK は外部キーより先に評価されるので、版の番号・前の版・4欄が正しくないと 23514 で先に止まり、外部キーまで届かない）
        const string insertVersion1 =
            "INSERT INTO records.record_version (id, tenant_id, record_id, patient_id, version_number, subjective, objective, assessment, plan, clinical_at, last_drafted_at, author, finalized_by, " +
            "patient_demographics_version, finalized_from_revision, finalize_request_id) " +
            "SELECT gen_random_uuid(), tenant_id, record_id, @pid, 1, subjective, objective, assessment, plan, clinical_at, last_drafted_at, author, author, 1, 1, gen_random_uuid() " +
            "FROM records.record_draft WHERE record_id = @r2";
        var wrongPatient = await Assert.ThrowsAsync<PostgresException>(() => AsOwnerAsync(s.Tenant.Id, (c, tx) => ExecAsync(c, tx, insertVersion1,
            ("pid", Guid.Parse(p1.Id)), ("r2", Guid.Parse(r2)))));
        Assert.Equal("23503", wrongPatient.SqlState);

        // 対照：同じ文で患者の組が正しければ通る（試験の終わりに戻る）。違いが患者の組だけであることを示す
        Assert.Equal(1, await AsOwnerAsync(s.Tenant.Id, (c, tx) => ExecAsync(c, tx, insertVersion1, ("pid", Guid.Parse(p2.Id)), ("r2", Guid.Parse(r2)))));
    }
}
