using System.Net;
using System.Reflection;
using Npgsql;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 受付の表（reception スキーマ。docs/specs/visit-flow.md 5節の共通の決まり・5.1、11.1 の #244 の最後の項目）の、DB での守りと、
/// 受付の公開の口の形（4.2）の受入試験（#244、リスクA）。実装より先に qa が書いた。実装の PR（#244）で Status=Pending を外した。
/// 実行用の接続（zero_app_login。表の所有者ではない）と所有者の接続を、医療機関を設定したトランザクションで使う。
/// 設計メモが決めていなくて推測した点：5.1 の表のうち、守る列のトリガーの対象は encounter_state だけ（5節の表）。
/// patient_day・department のトリガーは「入れるか決める」（#253）なので、ここでは試験しない（決まったら足す）。
/// </summary>
public sealed class Issue244ReceptionDatabaseTests : ReceptionTestBase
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

    private async Task<(Setup S, string EncounterId, string PatientId)> OneEncounterAsync()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var id = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        return (s, id, patient.Id);
    }

    // ---------- 状態と遷移の整合（5.1） ----------

    [Fact]
    [Trait("Req", "REQ-105-2")]
    public async Task state_row_always_equals_the_last_transition_and_sequence_is_contiguous_after_create_start_and_cancel_through_the_api()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var started = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        var cancelled = await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s));
        Assert.Equal(HttpStatusCode.OK, (await StartAsync(s.Physician, started, p1.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, cancelled, p2.Id, "架空の理由")).StatusCode);

        foreach (var (id, expected, count) in new[] { (started, "in_examination", 2L), (cancelled, "cancelled", 2L) })
        {
            var e = Guid.Parse(id);
            Assert.Equal(expected, await ScalarAdminAsync("SELECT status FROM reception.encounter_state WHERE encounter_id = @i", ("i", e)));
            // last_sequence は設計メモ 5.1 のとおり integer（遷移の行の sequence と複合の外部キーで組むため同じ型）。値で比べる
            Assert.Equal(count, Convert.ToInt64(await ScalarAdminAsync("SELECT last_sequence FROM reception.encounter_state WHERE encounter_id = @i", ("i", e)), System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(expected, await ScalarAdminAsync(
                "SELECT to_status FROM reception.encounter_status_change WHERE encounter_id = @i ORDER BY sequence DESC LIMIT 1", ("i", e)));
            Assert.Equal(count, await ScalarAdminAsync("SELECT count(*) FROM reception.encounter_status_change WHERE encounter_id = @i", ("i", e)));
            Assert.Equal(1L, await ScalarAdminAsync("SELECT count(*) FROM reception.encounter_status_change WHERE encounter_id = @i AND sequence = 1 AND from_status IS NULL AND to_status = 'accepted' AND cause = 'accepted'", ("i", e)));
        }
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-109")]
    public async Task owner_connection_cannot_change_state_without_a_transition_row_foreign_key_refuses()
    {
        var (s, id, _) = await OneEncounterAsync();

        var ex = await Assert.ThrowsAsync<PostgresException>(() => AsOwnerAsync(s.Tenant.Id, (c, tx) =>
            ExecAsync(c, tx, "UPDATE reception.encounter_state SET status = 'in_examination' WHERE encounter_id = @i", ("i", Guid.Parse(id)))));
        Assert.Equal("23503", ex.SqlState);
        Assert.Equal("accepted", await ScalarAdminAsync("SELECT status FROM reception.encounter_state WHERE encounter_id = @i", ("i", Guid.Parse(id))));
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    public async Task app_connection_may_add_a_transition_and_move_the_state_in_the_same_transaction()
    {
        var (s, id, _) = await OneEncounterAsync();
        var e = Guid.Parse(id);

        var changed = await AsAppAsync(s.Tenant.Id, async (c, tx) =>
        {
            await ExecAsync(c, tx,
                "INSERT INTO reception.encounter_status_change (id, tenant_id, encounter_id, sequence, from_status, to_status, cause, changed_by) " +
                "VALUES (gen_random_uuid(), @t, @e, 2, 'accepted', 'in_examination', 'examination_started', @by)",
                ("t", s.Tenant.Id), ("e", e), ("by", s.PhysicianStaff.StaffId));
            return await ExecAsync(c, tx,
                "UPDATE reception.encounter_state SET status = 'in_examination', last_sequence = 2, updated_at = now() WHERE tenant_id = @t AND encounter_id = @e",
                ("t", s.Tenant.Id), ("e", e));
        });
        Assert.Equal(1, changed);
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-109")]
    public async Task app_connection_cannot_move_the_state_to_a_transition_that_does_not_match()
    {
        var (s, id, _) = await OneEncounterAsync();
        var e = Guid.Parse(id);

        var ex = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, async (c, tx) =>
        {
            await ExecAsync(c, tx,
                "INSERT INTO reception.encounter_status_change (id, tenant_id, encounter_id, sequence, from_status, to_status, cause, changed_by) " +
                "VALUES (gen_random_uuid(), @t, @e, 2, 'accepted', 'in_examination', 'examination_started', @by)",
                ("t", s.Tenant.Id), ("e", e), ("by", s.PhysicianStaff.StaffId));
            // 遷移の行は in_examination なのに、状態を awaiting_billing にする
            return await ExecAsync(c, tx,
                "UPDATE reception.encounter_state SET status = 'awaiting_billing', last_sequence = 2 WHERE tenant_id = @t AND encounter_id = @e",
                ("t", s.Tenant.Id), ("e", e));
        }));
        Assert.Equal("23503", ex.SqlState);
    }

    // ---------- 守る列のトリガー（5節の共通の決まり。#253 の申し送り） ----------

    private static void AssertRaisedByGuardTrigger(PostgresException ex)
    {
        Assert.NotEqual("23505", ex.SqlState);
        Assert.NotEqual("23503", ex.SqlState);
        Assert.NotEqual("42501", ex.SqlState); // 主キー・外部キー・行単位のセキュリティが先に止めたのではない
        Assert.Contains("PL/pgSQL function reception.", ex.Where ?? string.Empty, StringComparison.Ordinal); // reception スキーマのトリガーの関数が投げた
        // 実装で決めた符号と関数（#257 のレビューの推奨：SQLSTATE か文言で照らす）。別の reception のトリガー（DELETE を拒むものなど）が先に止めても通さない
        Assert.Equal("ZR001", ex.SqlState);
        Assert.Contains("reception.encounter_state_keep_identity()", ex.Where ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-301-1")]
    [Trait("Hazard", "HZ-101")]
    [Trait("Hazard", "HZ-109")]
    public async Task app_connection_cannot_rewrite_the_identifying_columns_of_the_state_row_and_the_row_stays()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var a = Guid.Parse(await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s)));
        var b = Guid.Parse(await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s)));

        // 主キー・外部キー・行単位のセキュリティも別の理由で止めうるので、例外が「守る列のトリガー」から出たことまで見る
        // （BEFORE UPDATE のトリガーは、主キーの検査・行単位の WITH CHECK より先に動く）。
        // トリガーを作らない・列を比べ漏らす実装は、ここで SqlState が 23505・42501 などになり、Where にトリガーの関数が出ないので落ちる。
        var byEncounter = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, (c, tx) =>
            ExecAsync(c, tx, "UPDATE reception.encounter_state SET encounter_id = @b WHERE tenant_id = @t AND encounter_id = @a", ("a", a), ("b", b), ("t", s.Tenant.Id))));
        AssertRaisedByGuardTrigger(byEncounter);
        var byTenant = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, (c, tx) =>
            ExecAsync(c, tx, "UPDATE reception.encounter_state SET tenant_id = gen_random_uuid() WHERE encounter_id = @a", ("a", a))));
        AssertRaisedByGuardTrigger(byTenant);

        // 制約では止まらない形（b の状態の行を消し、b にも番号1・accepted の遷移があるので外部キーは通る）でも、所有者の接続でもトリガーだけが止める
        var ownerAttempt = await Assert.ThrowsAsync<PostgresException>(() => AsOwnerAsync(s.Tenant.Id, async (c, tx) =>
        {
            // DELETE は例外の外で1行を消したことを確かめる（DELETE の時点の例外で「トリガーが止めた」と取り違えない。#257 の臨床安全・セキュリティの推奨1）
            var deleted = await ExecAsync(c, tx, "DELETE FROM reception.encounter_state WHERE tenant_id = @t AND encounter_id = @b", ("t", s.Tenant.Id), ("b", b));
            if (deleted != 1) throw new InvalidOperationException($"相手の状態の行を消せなかった：{deleted}");
            return await ExecAsync(c, tx, "UPDATE reception.encounter_state SET encounter_id = @b WHERE tenant_id = @t AND encounter_id = @a", ("a", a), ("b", b), ("t", s.Tenant.Id));
        }));
        AssertRaisedByGuardTrigger(ownerAttempt);

        Assert.Equal(1L, await ScalarAdminAsync("SELECT count(*) FROM reception.encounter_state WHERE encounter_id = @a AND tenant_id = @t", ("a", a), ("t", s.Tenant.Id)));
        Assert.Equal(1L, await ScalarAdminAsync("SELECT count(*) FROM reception.encounter_state WHERE encounter_id = @b AND tenant_id = @t", ("b", b), ("t", s.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "REQ-301-1")]
    public async Task writing_the_same_value_to_the_identifying_columns_is_not_refused()
    {
        var (s, id, _) = await OneEncounterAsync();

        var changed = await AsAppAsync(s.Tenant.Id, (c, tx) =>
            ExecAsync(c, tx, "UPDATE reception.encounter_state SET tenant_id = tenant_id, encounter_id = encounter_id, updated_at = now() WHERE encounter_id = @i", ("i", Guid.Parse(id))));
        Assert.Equal(1, changed);
    }

    [Fact]
    [Trait("Req", "REQ-301-1")]
    [Trait("Hazard", "HZ-109")]
    [Trait("Hazard", "HZ-101")]
    public async Task app_connection_cannot_disable_the_trigger_cannot_turn_off_triggers_by_session_setting_and_the_trigger_is_enabled()
    {
        var (s, _, _) = await OneEncounterAsync();

        var disable = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, (c, tx) =>
            ExecAsync(c, tx, "ALTER TABLE reception.encounter_state DISABLE TRIGGER ALL")));
        Assert.Equal("42501", disable.SqlState);
        var replica = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, (c, tx) =>
            ExecAsync(c, tx, "SET session_replication_role = replica")));
        Assert.Equal("42501", replica.SqlState);

        Assert.Equal(false, await ScalarAdminAsync("SELECT has_parameter_privilege('zero_app', 'session_replication_role', 'SET')")); // #253：SET の権限がない
        // 守る列のトリガーが有効：reception スキーマの関数で、BEFORE・行ごと・UPDATE のものが有効（移行で落とす・別の契機にすると当たる）
        Assert.True(Convert.ToInt64(await ScalarAdminAsync(
            "SELECT count(*) FROM pg_trigger t JOIN pg_proc p ON p.oid = t.tgfoid JOIN pg_namespace n ON n.oid = p.pronamespace " +
            "WHERE t.tgrelid = 'reception.encounter_state'::regclass AND NOT t.tgisinternal AND t.tgenabled = 'O' AND n.nspname = 'reception' " +
            "AND (t.tgtype & 1) = 1 AND (t.tgtype & 2) = 2 AND (t.tgtype & 16) = 16"),
            System.Globalization.CultureInfo.InvariantCulture) >= 1);
    }

    // ---------- 表の権限（5.1 の表） ----------

    [Theory]
    [Trait("Req", "REQ-103-5")]
    [InlineData("UPDATE reception.encounter SET same_day_reason = 'x'")]
    [InlineData("DELETE FROM reception.encounter")]
    [InlineData("UPDATE reception.encounter_status_change SET reason = 'x'")]
    [InlineData("DELETE FROM reception.encounter_status_change")]
    [InlineData("DELETE FROM reception.encounter_state")]
    [InlineData("DELETE FROM reception.patient_day")]
    [InlineData("DELETE FROM reception.department")]
    [InlineData("TRUNCATE reception.encounter")]
    [InlineData("TRUNCATE reception.encounter_status_change")]
    [InlineData("TRUNCATE reception.encounter_state")]
    [InlineData("TRUNCATE reception.patient_day")]
    [InlineData("TRUNCATE reception.department")]
    public async Task app_connection_cannot_update_or_delete_the_append_only_tables_and_cannot_delete_the_others(string sql)
    {
        var (s, _, _) = await OneEncounterAsync();

        var ex = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, (c, tx) => ExecAsync(c, tx, sql)));
        Assert.Equal("42501", ex.SqlState);
        Assert.Equal(1, await CountEncountersAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task reception_tables_have_no_column_level_grants_for_the_app_role()
    {
        await OneEncounterAsync();

        var count = await ScalarAdminAsync("""
            SELECT count(*) FROM information_schema.column_privileges c
            WHERE c.grantee = 'zero_app' AND c.table_schema = 'reception'
              AND NOT EXISTS (SELECT 1 FROM information_schema.table_privileges t
                              WHERE t.grantee = c.grantee AND t.table_schema = c.table_schema AND t.table_name = c.table_name AND t.privilege_type = c.privilege_type)
            """);
        Assert.Equal(0L, count);
    }

    // ---------- 医療機関の分離（行単位のセキュリティ） ----------

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    public async Task row_level_security_hides_reception_rows_without_a_tenant_and_from_another_tenant_and_refuses_foreign_writes()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var pa = await RegisterOkAsync(a.Clerk, Person(1));
        var idA = Guid.Parse(await CreateOkAsync(a.Clerk, CreateBody(pa.Id, a)));
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        string[] tables = ["department", "encounter", "encounter_status_change", "encounter_state", "patient_day"];

        foreach (var table in tables)
        {
            Assert.Equal(0L, await AsAppAsync(null, (c, tx) => ScalarAsync(c, tx, $"SELECT count(*) FROM reception.{table}")));
            Assert.Equal(0L, await AsAppAsync(b.Tenant.Id, (c, tx) => ScalarAsync(c, tx, $"SELECT count(*) FROM reception.{table} WHERE tenant_id = @t", ("t", a.Tenant.Id))));
        }

        // Bの接続で、Aの医療機関の行を書く・Aの受付の状態を動かす
        var insert = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(b.Tenant.Id, (c, tx) => ExecAsync(c, tx,
            "INSERT INTO reception.encounter_status_change (id, tenant_id, encounter_id, sequence, from_status, to_status, cause, changed_by) " +
            "VALUES (gen_random_uuid(), @t, @e, 2, 'accepted', 'in_examination', 'examination_started', @by)",
            ("t", a.Tenant.Id), ("e", idA), ("by", a.PhysicianStaff.StaffId))));
        Assert.Equal("42501", insert.SqlState); // 行単位のセキュリティの WITH CHECK
        Assert.Equal(0, await AsAppAsync(b.Tenant.Id, (c, tx) => ExecAsync(c, tx, "UPDATE reception.encounter_state SET updated_at = now() WHERE encounter_id = @e", ("e", idA))));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    public async Task an_encounter_cannot_point_at_a_department_of_another_tenant()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var pb = await RegisterOkAsync(b.Clerk, Person(1));

        var ex = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(b.Tenant.Id, (c, tx) => ExecAsync(c, tx, InsertEncounterSql,
            ("i", Guid.NewGuid()), ("t", b.Tenant.Id), ("p", Guid.Parse(pb.Id)), ("d", a.Internal), ("m", b.PhysicianStaff.StaffId),
            ("k", "first"), ("r", Guid.NewGuid()))));
        Assert.Equal("23503", ex.SqlState);
    }

    // ---------- 値の制約 ----------

    private const string InsertEncounterSql =
        "INSERT INTO reception.encounter (id, tenant_id, patient_id, service_date, accepted_by, department_id, attending_physician, visit_kind, identity_link_acknowledged, create_request_id) " +
        "VALUES (@i, @t, @p, current_date, @m, @d, @m, @k, false, @r)";

    [Fact]
    [Trait("Req", "REQ-103-3")]
    public async Task visit_kind_other_than_first_or_return_is_refused_by_the_database()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));

        var ex = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, (c, tx) => ExecAsync(c, tx, InsertEncounterSql,
            ("i", Guid.NewGuid()), ("t", s.Tenant.Id), ("p", Guid.Parse(patient.Id)), ("d", s.Internal), ("m", s.PhysicianStaff.StaffId),
            ("k", "other"), ("r", Guid.NewGuid()))));
        Assert.Equal("23514", ex.SqlState);
    }

    [Fact]
    [Trait("Req", "REQ-103-6")]
    public async Task the_same_create_request_id_of_the_same_staff_cannot_make_two_encounters()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var requestId = Guid.NewGuid();

        var ex = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, async (c, tx) =>
        {
            await ExecAsync(c, tx, InsertEncounterSql, ("i", Guid.NewGuid()), ("t", s.Tenant.Id), ("p", Guid.Parse(patient.Id)), ("d", s.Internal),
                ("m", s.PhysicianStaff.StaffId), ("k", "first"), ("r", requestId));
            return await ExecAsync(c, tx, InsertEncounterSql, ("i", Guid.NewGuid()), ("t", s.Tenant.Id), ("p", Guid.Parse(patient.Id)), ("d", s.Diabetes),
                ("m", s.PhysicianStaff.StaffId), ("k", "first"), ("r", requestId));
        }));
        Assert.Equal("23505", ex.SqlState);
    }

    [Theory]
    [Trait("Req", "REQ-103-5")]
    [InlineData("seq1-with-from-status", "VALUES (gen_random_uuid(), @t, @e, 1, 'accepted', 'accepted', 'accepted', NULL, @by)", "23514")] // 番号 1 は from_status が NULL でなければならない
    [InlineData("seq2-without-from-status", "VALUES (gen_random_uuid(), @t, @e, 2, NULL, 'in_examination', 'examination_started', NULL, @by)", "23514")]
    [InlineData("cancel-without-reason", "VALUES (gen_random_uuid(), @t, @e, 2, 'accepted', 'cancelled', 'cancelled', NULL, @by)", "23514")]
    [InlineData("reason-on-a-non-cancel", "VALUES (gen_random_uuid(), @t, @e, 2, 'accepted', 'in_examination', 'examination_started', '理由', @by)", "23514")]
    [InlineData("reason-over-200", "VALUES (gen_random_uuid(), @t, @e, 2, 'accepted', 'cancelled', 'cancelled', repeat('あ', 201), @by)", "23514")]
    [InlineData("unknown-status", "VALUES (gen_random_uuid(), @t, @e, 2, 'accepted', 'finished', 'examination_started', NULL, @by)", "23514")]
    [InlineData("sequence-zero", "VALUES (gen_random_uuid(), @t, @e, 0, 'accepted', 'in_examination', 'examination_started', NULL, @by)", "23514")]
    public async Task transition_rows_that_break_the_rules_are_refused_by_the_database(string name, string values, string sqlState)
    {
        var (s, id, _) = await OneEncounterAsync();

        var ex = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, (c, tx) => ExecAsync(c, tx,
            "INSERT INTO reception.encounter_status_change (id, tenant_id, encounter_id, sequence, from_status, to_status, cause, reason, changed_by) " + values,
            ("t", s.Tenant.Id), ("e", Guid.Parse(id)), ("by", s.PhysicianStaff.StaffId))));
        Assert.True(ex.SqlState == sqlState, $"{name}: {ex.SqlState}");
    }

    // ---------- 公開の口の形（4.2。#253 の申し送り） ----------

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-109")]
    public void LockedEncounter_cannot_be_constructed_outside_the_reception_module_and_public_ids_are_not_plain_strings_or_guids()
    {
        var assembly = Assembly.Load("Zero.Modules.Reception");

        var locked = assembly.GetTypes().Single(t => t.Name == "LockedEncounter");
        Assert.Empty(locked.GetConstructors(BindingFlags.Public | BindingFlags.Instance)); // コンストラクターは internal 以下
        Assert.DoesNotContain(locked.GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance), c => c.IsPublic || c.IsFamily || c.IsFamilyOrAssembly);

        // 公開の型の公開メンバーは、受付ID・診療科ID・患者ID・職員IDを素の Guid・string で受け渡さない（4.2）。
        // Guid recordVersionId・Guid submissionId は設計メモ 4.2 が #244・#246 で決めるとしている例外なので、名前で許す。
        // Guid confirmationId（会計済みの記録の ID）も同じ例外（Reception は BillingLink の型を参照できない。billing-link-m3.md 14.6、#542）。
        var allowedGuidNames = new HashSet<string> { "recordVersionId", "submissionId", "confirmationId" };
        var offenders = new List<string>();
        foreach (var type in assembly.GetExportedTypes().Where(t => t.IsInterface || t.IsPublic))
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                foreach (var parameter in method.GetParameters())
                    if ((parameter.ParameterType == typeof(Guid) || parameter.ParameterType == typeof(string))
                        && !allowedGuidNames.Contains(parameter.Name ?? string.Empty)
                        && (parameter.Name ?? string.Empty).Contains("Id", StringComparison.OrdinalIgnoreCase))
                        offenders.Add($"{type.Name}.{method.Name}({parameter.Name})");
        // 公開の型の公開のプロパティ（戻り値の形）も、識別子を素の Guid・string で持たない（#257 のコードレビューの推奨7）。
        // 識別子の型そのものの中身（EncounterId.Value など、名前が Value のもの）は対象にしない。
        foreach (var type in assembly.GetExportedTypes())
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                if ((property.PropertyType == typeof(Guid) || property.PropertyType == typeof(string) || property.PropertyType == typeof(Guid?))
                    && property.Name.EndsWith("Id", StringComparison.Ordinal))
                    offenders.Add($"{type.Name}.{property.Name}");
        Assert.Empty(offenders);

        // 来院の種類は列挙（算定に関わる。#251 の code の推奨4）
        var visitKind = assembly.GetExportedTypes().SingleOrDefault(t => t.Name == "VisitKind");
        Assert.NotNull(visitKind);
        Assert.True(visitKind.IsEnum);
        Assert.Equal(2, Enum.GetNames(visitKind).Length); // 初診・再診
    }
}
