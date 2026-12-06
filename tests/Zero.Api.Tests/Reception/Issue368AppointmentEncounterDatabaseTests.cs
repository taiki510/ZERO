using Npgsql;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 予約と受付の結び付けの、DB での守りの受入試験（#368。#306 の T-2、リスクA）。実装より先に qa が書いた。
/// 設計メモ docs/specs/appointments.md の 5.2（受付に足す列と外部キー）・6.2・10.1・11.1 の T-2 の2・3つ目。
/// 実行用の接続（zero_app_login。表の所有者ではない）で、アプリの確かめを通らない書き込みも DB が拒むことを確かめる。
/// どの試験も行を残さない（巻き戻す）。拒む理由の SQLSTATE：外部キーは 23503、権限は 42501。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Issue", "368")]
[Trait("Status", "Pending")]
public sealed class Issue368AppointmentEncounterDatabaseTests : Issue368Base
{
    private static async Task<T> InTransactionAsync<T>(string connectionString, Guid tenant, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> body)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
        {
            set.Parameters.AddWithValue("t", tenant.ToString());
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

    private Task<T> AsAppAsync<T>(Guid tenant, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> body) => InTransactionAsync(Root.Database.ConnectionString, tenant, body);

    private Task<T> AsOwnerAsync<T>(Guid tenant, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> body) => InTransactionAsync(Root.Database.OwnerConnectionString, tenant, body);

    private static async Task<int> ExecAsync(NpgsqlConnection c, NpgsqlTransaction tx, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, c, tx);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return await command.ExecuteNonQueryAsync(Ct);
    }

    private const string InsertEncounterSql =
        "INSERT INTO reception.encounter (id, tenant_id, patient_id, service_date, accepted_by, department_id, attending_physician, visit_kind, identity_link_acknowledged, create_request_id, appointment_id) " +
        "VALUES (@i, @t, @p, current_date, @m, @d, @m, 'first', false, gen_random_uuid(), @a)";

    private static Task<int> InsertEncounterAsync(NpgsqlConnection c, NpgsqlTransaction tx, Setup s, string patientId, string? appointmentId) =>
        ExecAsync(c, tx, InsertEncounterSql, ("i", Guid.NewGuid()), ("t", s.Tenant.Id), ("p", Guid.Parse(patientId)), ("m", s.ClerkStaffId), ("d", s.Internal),
            ("a", appointmentId is null ? null : Guid.Parse(appointmentId)));

    /// <summary>出来事「来院」（2件目。受付を指す）を、渡した受付で入れる。</summary>
    private static Task<int> InsertArrivedEventAsync(NpgsqlConnection c, NpgsqlTransaction tx, Setup s, string appointmentId, Guid? encounterId) =>
        ExecAsync(c, tx,
            "INSERT INTO reception.appointment_event (id, tenant_id, appointment_id, sequence, previous_sequence, from_status, to_status, cause, service_date, start_time, " +
            "duration_minutes, department_id, attending_physician, kind, memo, encounter_id, changed_by) " +
            "SELECT gen_random_uuid(), tenant_id, appointment_id, 2, 1, 'booked', 'arrived', 'arrived', service_date, start_time, duration_minutes, department_id, attending_physician, kind, memo, @e, @by " +
            "FROM reception.appointment_event WHERE appointment_id = @a AND sequence = 1",
            ("e", encounterId), ("by", s.ClerkStaffId), ("a", Guid.Parse(appointmentId)));

    private async Task<(Setup S, DateOnly Today, Registered P1, Registered P2)> SetUpPatientsAsync()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2), Decision(p1.Id));
        return (s, await ServerTodayAsync(s.Clerk), p1, p2);
    }

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task an_encounter_for_another_patients_appointment_is_refused_by_the_foreign_key_even_without_the_application_check()
    {
        var (s, today, p1, p2) = await SetUpPatientsAsync();
        var appointmentOfP1 = await SeedBookedAsync(s, p1.Id, today);

        // 規則に合う書き込みは通る（下の拒みが、権限の不足などで空振りしていないことの確かめ）
        Assert.Equal(1, await AsAppAsync(s.Tenant.Id, (c, tx) => InsertEncounterAsync(c, tx, s, p1.Id, appointmentOfP1)));
        Assert.Equal(1, await AsAppAsync(s.Tenant.Id, (c, tx) => InsertEncounterAsync(c, tx, s, p2.Id, null)));

        var ex = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, (c, tx) => InsertEncounterAsync(c, tx, s, p2.Id, appointmentOfP1)));
        Assert.Equal("23503", ex.SqlState);
        Assert.Equal(0, await CountEncountersAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task an_encounter_cannot_point_to_another_tenants_appointment()
    {
        var (s, today, p1, _) = await SetUpPatientsAsync();
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var otherPatient = await RegisterOkAsync(other.Clerk, Person(1));
        var otherAppointment = await SeedBookedAsync(other, otherPatient.Id, today);

        var ex = await Assert.ThrowsAnyAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, (c, tx) => InsertEncounterAsync(c, tx, s, p1.Id, otherAppointment)));
        Assert.True(ex.SqlState is "23503" or "42501", $"SQLSTATE {ex.SqlState}");
        Assert.Equal(0, await CountEncountersAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task an_appointment_event_cannot_point_to_an_encounter_that_was_not_made_from_that_appointment()
    {
        var (s, today, p1, _) = await SetUpPatientsAsync();
        var appointmentA = await SeedBookedAsync(s, p1.Id, today);
        var appointmentB = await SeedBookedAsync(s, p1.Id, today, "01:00");
        var fromB = await ArriveOkAsync(s.Clerk, p1.Id, s, appointmentB);
        var withoutAppointment = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s, department: s.Diabetes, sameDayReason: "架空の理由"));

        // 同じ患者・同じ日の、別の予約から作った受付と、予約のない受付：どちらも A の「来院」にできない
        foreach (var encounter in (string[])[fromB, withoutAppointment])
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, (c, tx) => InsertArrivedEventAsync(c, tx, s, appointmentA, Guid.Parse(encounter))));
            Assert.Equal("23503", ex.SqlState);
        }

        Assert.Equal(1, await CountEventsAsync(appointmentA));
        Assert.Equal("booked", await StatusInDbAsync(appointmentA));
    }

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task a_linked_encounter_cannot_be_moved_to_another_appointment_and_an_appointments_patient_cannot_be_changed_even_by_the_owner()
    {
        var (s, today, p1, p2) = await SetUpPatientsAsync();
        var appointment = await SeedBookedAsync(s, p1.Id, today);
        var other = await SeedBookedAsync(s, p1.Id, today, "01:00");
        var encounterId = await ArriveOkAsync(s.Clerk, p1.Id, s, appointment);

        var moved = await Assert.ThrowsAsync<PostgresException>(() => AsOwnerAsync(s.Tenant.Id, (c, tx) =>
            ExecAsync(c, tx, "UPDATE reception.encounter SET appointment_id = @o WHERE id = @e", ("o", Guid.Parse(other)), ("e", Guid.Parse(encounterId)))));
        Assert.Equal("23503", moved.SqlState);

        var patient = await Assert.ThrowsAsync<PostgresException>(() => AsOwnerAsync(s.Tenant.Id, (c, tx) =>
            ExecAsync(c, tx, "UPDATE reception.appointment SET patient_id = @p WHERE id = @a", ("p", Guid.Parse(p2.Id)), ("a", Guid.Parse(appointment)))));
        Assert.Equal("23503", patient.SqlState);

        Assert.Equal(appointment, await EncounterAppointmentInDbAsync(encounterId));
    }

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task the_application_user_cannot_update_or_delete_encounters_so_the_link_cannot_be_rewritten()
    {
        var (s, today, p1, _) = await SetUpPatientsAsync();
        var appointment = await SeedBookedAsync(s, p1.Id, today);
        var encounterId = await ArriveOkAsync(s.Clerk, p1.Id, s, appointment);
        var plain = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s, department: s.Diabetes, sameDayReason: "架空の理由"));

        var update = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, (c, tx) =>
            ExecAsync(c, tx, "UPDATE reception.encounter SET appointment_id = NULL WHERE id = @e", ("e", Guid.Parse(encounterId)))));
        Assert.Equal("42501", update.SqlState);
        var attach = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, (c, tx) =>
            ExecAsync(c, tx, "UPDATE reception.encounter SET appointment_id = @a WHERE id = @e", ("a", Guid.Parse(appointment)), ("e", Guid.Parse(plain)))));
        Assert.Equal("42501", attach.SqlState);
        var delete = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(s.Tenant.Id, (c, tx) =>
            ExecAsync(c, tx, "DELETE FROM reception.encounter WHERE id = @e", ("e", Guid.Parse(encounterId)))));
        Assert.Equal("42501", delete.SqlState);
        Assert.Equal(appointment, await EncounterAppointmentInDbAsync(encounterId));
        Assert.Null(await EncounterAppointmentInDbAsync(plain));
    }

    [Fact]
    [Trait("Req", "REQ-101-8")]
    public async Task the_new_column_is_a_nullable_uuid_and_existing_style_encounters_keep_it_null()
    {
        var (s, _, p1, _) = await SetUpPatientsAsync();
        var plain = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));

        Assert.Equal("uuid", await ScalarAdminAsync("SELECT data_type FROM information_schema.columns WHERE table_schema = 'reception' AND table_name = 'encounter' AND column_name = 'appointment_id'"));
        Assert.Equal("YES", await ScalarAdminAsync("SELECT is_nullable FROM information_schema.columns WHERE table_schema = 'reception' AND table_name = 'encounter' AND column_name = 'appointment_id'"));
        Assert.Null(await EncounterAppointmentInDbAsync(plain));
        // 予約の表の「予約と患者の組」の一意と、受付から予約への外部キーが、患者の列を含む
        Assert.True(await CountAsync("""
            SELECT count(*) FROM pg_constraint c
             WHERE c.conrelid = 'reception.encounter'::regclass AND c.contype = 'f' AND c.confrelid = 'reception.appointment'::regclass
               AND array_length(c.conkey, 1) = 3
            """) >= 1, "受付 → 予約の外部キーは (tenant_id, appointment_id, patient_id) の3列で組む（5.2）");
    }
}
