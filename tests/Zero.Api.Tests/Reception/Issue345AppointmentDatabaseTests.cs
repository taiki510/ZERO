using System.Net;
using Npgsql;
using NpgsqlTypes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 予約の表（docs/specs/appointments.md v0.5 の 5.1・5.2・6.1・6.2 の4、11.1 の T-1 の2・3つ目）の、DB での守りの受入試験（#345、リスクA）。
/// 実装より先に qa が書いた。実行用の接続（zero_app_login。表の所有者ではない）で、医療機関を設定したトランザクションの中で直接書き、
/// アプリの確かめを通らない書き込みも DB が拒むことを確かめる。どの試験も行を残さない（巻き戻す）。
/// 拒む理由の SQLSTATE：CHECK は 23514、外部キーは 23503、一意は 23505、権限・行単位のセキュリティは 42501（PostgreSQL は NOT NULL・CHECK → 一意 → 外部キーの順に確かめる）。
/// 設計メモが決めていなくて推測した点：appointment_state の守る列のトリガーが投げる SQLSTATE（encounter_state は ZR001）は決まっていないので、
/// 「主キー・外部キー・行単位のセキュリティで止まったのではなく、reception のトリガーの関数が止めた」ことだけを見る。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Issue", "345")]
[Trait("Status", "Pending")]
public sealed class Issue345AppointmentDatabaseTests : AppointmentTestBase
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
            await tx.RollbackAsync(Ct);
        }
    }

    private Task<T> AsAppAsync<T>(Guid? tenant, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> body) =>
        InTransactionAsync(Root.Database.ConnectionString, tenant, body);

    private Task<T> AsOwnerAsync<T>(Guid? tenant, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> body) =>
        InTransactionAsync(Root.Database.OwnerConnectionString, tenant, body);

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

    /// <summary>出来事の行を、渡した列の値で入れる（列は 5.2 のまま。値が null の列は NULL を入れる）。</summary>
    private static async Task<int> InsertEventAsync(NpgsqlConnection c, NpgsqlTransaction tx, IReadOnlyDictionary<string, object?> values)
    {
        var columns = values.Keys.ToList();
        await using var command = new NpgsqlCommand(
            $"INSERT INTO reception.appointment_event ({string.Join(", ", columns)}) VALUES ({string.Join(", ", columns.Select(k => "@" + k))})", c, tx);
        foreach (var column in columns)
        {
            var parameter = values[column] switch
            {
                null => new NpgsqlParameter(column, DBNull.Value),
                TimeSpan t => new NpgsqlParameter(column, NpgsqlDbType.Time) { Value = t },
                DateOnly d => new NpgsqlParameter(column, NpgsqlDbType.Date) { Value = d },
                var v => new NpgsqlParameter(column, v),
            };
            command.Parameters.Add(parameter);
        }

        return await command.ExecuteNonQueryAsync(Ct);
    }

    private sealed record Booked(Setup S, string PatientId, string AppointmentId, DateOnly Day);

    /// <summary>先の日付の予約済みの予約（出来事は1件目だけ）を API で作る。</summary>
    private async Task<Booked> OneBookedAsync()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var created = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, day, "10:00"));
        return new Booked(s, patient.Id, created.Id, day);
    }

    /// <summary>予約済みの予約の2件目（変更）の、規則に合う値。試験ごとに一部を差し替えて規則を破る。</summary>
    private static Dictionary<string, object?> SecondEvent(Booked b) => new()
    {
        ["id"] = Guid.NewGuid(),
        ["tenant_id"] = b.S.Tenant.Id,
        ["appointment_id"] = Guid.Parse(b.AppointmentId),
        ["sequence"] = 2,
        ["previous_sequence"] = 2 - 1,
        ["from_status"] = "booked",
        ["to_status"] = "booked",
        ["cause"] = "changed",
        ["service_date"] = b.Day,
        ["start_time"] = new TimeSpan(10, 0, 0),
        ["duration_minutes"] = 15,
        ["department_id"] = b.S.Internal,
        ["attending_physician"] = null,
        ["kind"] = "consultation",
        ["memo"] = null,
        ["encounter_id"] = null,
        ["cancel_reason_kind"] = null,
        ["reason"] = null,
        ["changed_by"] = b.S.ClerkStaffId,
    };

    // ---------- 規則に合う書き込みは通る（下の拒む試験が、権限の不足で空振りしていないことの確かめ） ----------

    [Fact]
    [Trait("Req", "REQ-101-4")]
    public async Task app_connection_may_add_a_valid_event_and_move_the_state_in_the_same_transaction()
    {
        var b = await OneBookedAsync();

        var changed = await AsAppAsync(b.S.Tenant.Id, async (c, tx) =>
        {
            Assert.Equal(1, await InsertEventAsync(c, tx, SecondEvent(b)));
            return await ExecAsync(c, tx, "UPDATE reception.appointment_state SET status = 'booked', last_sequence = 2, updated_at = now() WHERE tenant_id = @t AND appointment_id = @a",
                ("t", b.S.Tenant.Id), ("a", Guid.Parse(b.AppointmentId)));
        });
        Assert.Equal(1, changed);

        // 新しい予約の1件目（created・booked）も通る
        var inserted = await AsAppAsync(b.S.Tenant.Id, async (c, tx) =>
        {
            var id = Guid.NewGuid();
            await ExecAsync(c, tx, "INSERT INTO reception.appointment (id, tenant_id, patient_id, created_by, identity_link_acknowledged, create_request_id) VALUES (@i, @t, @p, @by, false, gen_random_uuid())",
                ("i", id), ("t", b.S.Tenant.Id), ("p", Guid.Parse(b.PatientId)), ("by", b.S.ClerkStaffId));
            var first = SecondEvent(b);
            first["appointment_id"] = id;
            first["sequence"] = 1;
            first["previous_sequence"] = null;
            first["from_status"] = null;
            first["cause"] = "created";
            return await InsertEventAsync(c, tx, first);
        });
        Assert.Equal(1, inserted);
    }

    // ---------- 6.1 の表にない組・番号・つながり（11.1 の T-1 の2つ目） ----------

    [Theory]
    [Trait("Req", "REQ-101-4")]
    [Trait("Hazard", "HZ-201")]
    [InlineData("not-in-table-noshow-to-cancelled", "23514")]
    [InlineData("not-in-table-cancelled-to-booked", "23514")]
    [InlineData("from-fulfilled", "23514")]
    [InlineData("from-cancelled", "23514")]
    [InlineData("second-event-created", "23514")]
    [InlineData("sequence-zero", "23514")]
    [InlineData("previous-skips-one", "23514")]
    [InlineData("sequence-gap", "23503")]
    [InlineData("from-is-not-the-previous-to", "23503")]
    [InlineData("unknown-status", "23514")]
    [InlineData("cancelled-without-reason-kind", "23514")]
    [InlineData("reason-kind-on-a-change", "23514")]
    [InlineData("unknown-reason-kind", "23514")]
    [InlineData("other-without-reason", "23514")]
    [InlineData("reason-on-noshow", "23514")]
    [InlineData("reason-over-200", "23514")]
    [InlineData("empty-memo", "23514")]
    [InlineData("memo-over-500", "23514")]
    [InlineData("arrived-without-encounter", "23514")]
    [InlineData("encounter-on-a-change", "23514")]
    [InlineData("duration-4", "23514")]
    [InlineData("duration-481", "23514")]
    [InlineData("start-with-seconds", "23514")]
    [InlineData("unknown-kind", "23514")]
    public async Task REQ101_4_events_outside_the_transition_table_or_breaking_the_chain_are_refused_by_the_database(string name, string sqlState)
    {
        var b = await OneBookedAsync();
        var row = SecondEvent(b);
        switch (name)
        {
            case "not-in-table-noshow-to-cancelled": row["cause"] = "marked_noshow"; row["to_status"] = "cancelled"; break;
            case "not-in-table-cancelled-to-booked": row["from_status"] = "booked"; row["to_status"] = "booked"; row["cause"] = "noshow_reverted"; break; // noshow_reverted は noshow からだけ
            case "from-fulfilled": row["from_status"] = "fulfilled"; row["to_status"] = "booked"; row["cause"] = "changed"; break;
            case "from-cancelled": row["from_status"] = "cancelled"; row["to_status"] = "booked"; row["cause"] = "noshow_reverted"; break;
            case "second-event-created": row["cause"] = "created"; break;
            case "sequence-zero": row["sequence"] = 0; row["previous_sequence"] = null; row["from_status"] = null; row["cause"] = "created"; break;
            case "previous-skips-one": row["sequence"] = 3; row["previous_sequence"] = 1; break;
            case "sequence-gap": row["sequence"] = 3; row["previous_sequence"] = 2; break; // 2件目がない
            case "from-is-not-the-previous-to": row["from_status"] = "noshow"; row["to_status"] = "booked"; row["cause"] = "noshow_reverted"; break; // 1件目の次は booked
            case "unknown-status": row["to_status"] = "finished"; break;
            case "cancelled-without-reason-kind": row["to_status"] = "cancelled"; row["cause"] = "cancelled"; break;
            case "reason-kind-on-a-change": row["cancel_reason_kind"] = "clinic"; break;
            case "unknown-reason-kind": row["to_status"] = "cancelled"; row["cause"] = "cancelled"; row["cancel_reason_kind"] = "noshow"; break;
            case "other-without-reason": row["to_status"] = "cancelled"; row["cause"] = "cancelled"; row["cancel_reason_kind"] = "other"; break;
            case "reason-on-noshow": row["to_status"] = "noshow"; row["cause"] = "marked_noshow"; row["reason"] = "架空の理由"; break;
            case "reason-over-200": row["reason"] = new string('あ', 201); break;
            case "empty-memo": row["memo"] = ""; break;
            case "memo-over-500": row["memo"] = new string('あ', 501); break;
            case "arrived-without-encounter": row["to_status"] = "arrived"; row["cause"] = "arrived"; break;
            case "encounter-on-a-change": row["encounter_id"] = Guid.NewGuid(); break; // CHECK が外部キーより先に拒む
            case "duration-4": row["duration_minutes"] = 4; break;
            case "duration-481": row["duration_minutes"] = 481; break;
            case "start-with-seconds": row["start_time"] = new TimeSpan(10, 0, 30); break;
            default: row["kind"] = "surgery"; break;
        }

        var ex = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(b.S.Tenant.Id, (c, tx) => InsertEventAsync(c, tx, row)));
        Assert.True(ex.SqlState == sqlState, $"{name}: {ex.SqlState} {ex.ConstraintName}");
        Assert.Equal(1, await CountEventsAsync(b.AppointmentId));
    }

    [Theory]
    [Trait("Req", "REQ-101-7")]
    [Trait("Hazard", "HZ-201")]
    [InlineData("cancelled", "cancelled", "patient_request")]
    [InlineData("marked_noshow", "noshow", null)]
    [InlineData("created", "cancelled", null)]
    [InlineData("created", "noshow", null)]
    [InlineData("created", "arrived", null)]
    [InlineData("created", "fulfilled", null)]
    [InlineData("noshow_reverted", "booked", null)]
    public async Task REQ101_7_HZ201_a_first_event_other_than_created_booked_is_refused_by_the_check(string cause, string toStatus, string? cancelReasonKind)
    {
        // 5.2 の cause の CHECK の注：IN に NULL を含む組を書くと、from_status が NULL の1件目が素通りする所
        var b = await OneBookedAsync();

        var ex = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(b.S.Tenant.Id, async (c, tx) =>
        {
            var id = Guid.NewGuid();
            await ExecAsync(c, tx, "INSERT INTO reception.appointment (id, tenant_id, patient_id, created_by, identity_link_acknowledged, create_request_id) VALUES (@i, @t, @p, @by, false, gen_random_uuid())",
                ("i", id), ("t", b.S.Tenant.Id), ("p", Guid.Parse(b.PatientId)), ("by", b.S.ClerkStaffId));
            var first = SecondEvent(b);
            first["appointment_id"] = id;
            first["sequence"] = 1;
            first["previous_sequence"] = null;
            first["from_status"] = null;
            first["cause"] = cause;
            first["to_status"] = toStatus;
            first["cancel_reason_kind"] = cancelReasonKind;
            return await InsertEventAsync(c, tx, first);
        }));
        Assert.Equal("23514", ex.SqlState);
    }

    [Theory]
    [Trait("Req", "REQ-101-7")]
    [Trait("Hazard", "HZ-201")]
    [InlineData("from-status-null")]
    [InlineData("from-status-booked")]
    public async Task REQ101_7_HZ201_a_noshow_appointment_cannot_return_to_booked_through_a_later_event_without_previous_sequence(string variant)
    {
        // 5.2 の previous_sequence の注：来院せずの予約に sequence = 3・previous_sequence = NULL・created・booked を足して、理由つきの戻しを通らずに予約済みに戻す道
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var yesterday = (await ServerTodayAsync(s.Clerk)).AddDays(-1);
        var id = await SeedBookedAsync(s, patient.Id, yesterday);
        Assert.Equal(HttpStatusCode.OK, (await NoShowAsync(s.Clerk, id, patient.Id, 1)).StatusCode);
        var b = new Booked(s, patient.Id, id, yesterday);

        var row = SecondEvent(b);
        row["sequence"] = 3;
        row["previous_sequence"] = null;
        row["from_status"] = variant == "from-status-null" ? null : "booked";
        row["cause"] = variant == "from-status-null" ? "created" : "changed";
        var ex = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, async (c, tx) =>
        {
            await InsertEventAsync(c, tx, row);
            return await ExecAsync(c, tx, "UPDATE reception.appointment_state SET status = 'booked', last_sequence = 3 WHERE tenant_id = @t AND appointment_id = @a",
                ("t", s.Tenant.Id), ("a", Guid.Parse(id)));
        }));
        Assert.Equal("23514", ex.SqlState);
        Assert.Equal("noshow", await StatusInDbAsync(id));
        Assert.Equal(2, await CountEventsAsync(id));
    }

    [Fact]
    [Trait("Req", "REQ-101-4")]
    public async Task REQ101_4_two_events_with_the_same_sequence_are_refused()
    {
        var b = await OneBookedAsync();
        var row = SecondEvent(b);
        row["sequence"] = 1;
        row["previous_sequence"] = null;
        row["from_status"] = null;
        row["cause"] = "created";

        var ex = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(b.S.Tenant.Id, (c, tx) => InsertEventAsync(c, tx, row)));
        Assert.Equal("23505", ex.SqlState);
    }

    // ---------- いまの状態の行（5.2） ----------

    [Theory]
    [Trait("Req", "REQ-101-7")]
    [Trait("Hazard", "HZ-201")]
    [InlineData("UPDATE reception.appointment_state SET status = 'noshow' WHERE appointment_id = @a")]
    [InlineData("UPDATE reception.appointment_state SET status = 'cancelled' WHERE appointment_id = @a")]
    [InlineData("UPDATE reception.appointment_state SET last_sequence = 2 WHERE appointment_id = @a")]
    [InlineData("UPDATE reception.appointment_state SET service_date = service_date + 1 WHERE appointment_id = @a")]
    public async Task REQ101_7_the_state_row_cannot_differ_from_the_last_event_even_for_the_owner(string sql)
    {
        var b = await OneBookedAsync();

        foreach (var asOwner in new[] { false, true })
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(() => (asOwner ? AsOwnerAsync<int>(b.S.Tenant.Id, Run) : AsAppAsync<int>(b.S.Tenant.Id, Run)));
            Assert.Equal("23503", ex.SqlState);
        }

        Assert.Equal("booked", await StatusInDbAsync(b.AppointmentId));
        return;

        Task<int> Run(NpgsqlConnection c, NpgsqlTransaction tx) => ExecAsync(c, tx, sql, ("a", Guid.Parse(b.AppointmentId)));
    }

    [Fact]
    [Trait("Req", "REQ-101-4")]
    [Trait("Hazard", "HZ-201")]
    public async Task REQ101_4_app_connection_cannot_rewrite_the_identifying_columns_of_the_state_row()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2), Decision(p1.Id));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var a = Guid.Parse((await CreateApptOkAsync(s.Clerk, ApptBody(p1.Id, s, day))).Id);
        var b = Guid.Parse((await CreateApptOkAsync(s.Clerk, ApptBody(p2.Id, s, day))).Id);

        static void AssertRaisedByGuardTrigger(PostgresException ex)
        {
            Assert.NotEqual("23505", ex.SqlState);
            Assert.NotEqual("23503", ex.SqlState);
            Assert.NotEqual("42501", ex.SqlState);
            Assert.Contains("PL/pgSQL function reception.", ex.Where ?? string.Empty, StringComparison.Ordinal);
        }

        var byAppointment = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, (c, tx) =>
            ExecAsync(c, tx, "UPDATE reception.appointment_state SET appointment_id = @b WHERE tenant_id = @t AND appointment_id = @a", ("a", a), ("b", b), ("t", s.Tenant.Id))));
        AssertRaisedByGuardTrigger(byAppointment);
        var byTenant = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, (c, tx) =>
            ExecAsync(c, tx, "UPDATE reception.appointment_state SET tenant_id = gen_random_uuid() WHERE appointment_id = @a", ("a", a))));
        AssertRaisedByGuardTrigger(byTenant);

        // 制約では止まらない形（b の状態の行を消し、b にも番号1・booked・同じ日の出来事があるので外部キーは通る）でも、所有者の接続でもトリガーが止める
        var ownerAttempt = await Assert.ThrowsAsync<PostgresException>(() => AsOwnerAsync(s.Tenant.Id, async (c, tx) =>
        {
            var deleted = await ExecAsync(c, tx, "DELETE FROM reception.appointment_state WHERE tenant_id = @t AND appointment_id = @b", ("t", s.Tenant.Id), ("b", b));
            if (deleted != 1) throw new InvalidOperationException($"相手の状態の行を消せなかった：{deleted}");
            return await ExecAsync(c, tx, "UPDATE reception.appointment_state SET appointment_id = @b WHERE tenant_id = @t AND appointment_id = @a", ("a", a), ("b", b), ("t", s.Tenant.Id));
        }));
        AssertRaisedByGuardTrigger(ownerAttempt);
    }

    // ---------- 表の権限（5.1） ----------

    [Theory]
    [Trait("Req", "REQ-101-4")]
    [InlineData("UPDATE reception.appointment SET patient_id = gen_random_uuid()")]
    [InlineData("UPDATE reception.appointment SET created_by = gen_random_uuid()")]
    [InlineData("DELETE FROM reception.appointment")]
    [InlineData("UPDATE reception.appointment_event SET memo = 'x'")]
    [InlineData("UPDATE reception.appointment_event SET to_status = 'booked'")]
    [InlineData("DELETE FROM reception.appointment_event")]
    [InlineData("DELETE FROM reception.appointment_state")]
    [InlineData("TRUNCATE reception.appointment")]
    [InlineData("TRUNCATE reception.appointment_event")]
    [InlineData("TRUNCATE reception.appointment_state")]
    public async Task REQ101_4_app_connection_cannot_update_or_delete_the_appointment_records_and_cannot_delete_the_state(string sql)
    {
        var b = await OneBookedAsync();

        var ex = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(b.S.Tenant.Id, (c, tx) => ExecAsync(c, tx, sql)));
        Assert.Equal("42501", ex.SqlState);
        Assert.Equal(1, await CountEventsAsync(b.AppointmentId));
    }

    [Fact]
    [Trait("Req", "REQ-101-4")]
    public async Task REQ101_4_app_role_privileges_on_the_appointment_tables_are_exactly_those_of_5_1()
    {
        await OneBookedAsync();

        foreach (var (table, allowed) in new[]
                 {
                     ("reception.appointment", new[] { "SELECT", "INSERT" }),
                     ("reception.appointment_event", new[] { "SELECT", "INSERT" }),
                     ("reception.appointment_state", new[] { "SELECT", "INSERT", "UPDATE" }),
                 })
        {
            foreach (var privilege in new[] { "SELECT", "INSERT", "UPDATE", "DELETE", "TRUNCATE", "REFERENCES", "TRIGGER" })
            {
                var has = (bool)(await ScalarAdminAsync($"SELECT has_table_privilege('zero_app', '{table}', '{privilege}')"))!;
                Assert.True(has == allowed.Contains(privilege), $"{table} {privilege}: {has}");
            }

            // 列ごとの付与で UPDATE を足していない（追記だけの表）
            if (!allowed.Contains("UPDATE"))
                Assert.Equal(false, await ScalarAdminAsync($"SELECT has_any_column_privilege('zero_app', '{table}', 'UPDATE')"));
        }
    }

    [Fact]
    [Trait("Req", "REQ-101-1")]
    public async Task REQ101_1_the_same_create_request_id_of_the_same_staff_cannot_make_two_appointments()
    {
        var b = await OneBookedAsync();
        var requestId = (Guid)(await ScalarAdminAsync("SELECT create_request_id FROM reception.appointment WHERE id = @i", ("i", Guid.Parse(b.AppointmentId))))!;

        var ex = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(b.S.Tenant.Id, (c, tx) =>
            ExecAsync(c, tx, "INSERT INTO reception.appointment (id, tenant_id, patient_id, created_by, identity_link_acknowledged, create_request_id) VALUES (gen_random_uuid(), @t, @p, @by, false, @r)",
                ("t", b.S.Tenant.Id), ("p", Guid.Parse(b.PatientId)), ("by", b.S.ClerkStaffId), ("r", requestId))));
        Assert.Equal("23505", ex.SqlState);
    }

    // ---------- 医療機関の分離（行単位のセキュリティ、外部キーに tenant_id） ----------

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    public async Task row_level_security_hides_appointment_rows_without_a_tenant_and_from_another_tenant_and_refuses_foreign_writes()
    {
        var a = await OneBookedAsync();
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");

        foreach (var table in new[] { "appointment", "appointment_event", "appointment_state" })
        {
            Assert.Equal(0L, await AsAppAsync(null, (c, tx) => ScalarAsync(c, tx, $"SELECT count(*) FROM reception.{table}")));
            Assert.Equal(0L, await AsAppAsync(other.Tenant.Id, (c, tx) => ScalarAsync(c, tx, $"SELECT count(*) FROM reception.{table} WHERE tenant_id = @t", ("t", a.S.Tenant.Id))));
        }

        var insert = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(other.Tenant.Id, (c, tx) => InsertEventAsync(c, tx, SecondEvent(a))));
        Assert.Equal("42501", insert.SqlState);
        Assert.Equal(0, await AsAppAsync(other.Tenant.Id, (c, tx) => ExecAsync(c, tx,
            "UPDATE reception.appointment_state SET updated_at = now() WHERE appointment_id = @a", ("a", Guid.Parse(a.AppointmentId)))));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    public async Task an_appointment_event_cannot_point_at_a_department_of_another_tenant()
    {
        var a = await OneBookedAsync();
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var row = SecondEvent(a);
        row["department_id"] = other.Internal;

        var ex = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(a.S.Tenant.Id, (c, tx) => InsertEventAsync(c, tx, row)));
        Assert.Equal("23503", ex.SqlState);
    }
}
