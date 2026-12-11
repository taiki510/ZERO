using Npgsql;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 継続管理の DB の制約（設計メモ 5.2・9.1）。アプリの口を通らずに表へ書こうとしても、DB が守ること。
/// 実装より先に qa が書いた受入試験。実装の PR で Status=Pending を外す。
/// 準備は API の通し（CASE-02 の作業を作る）で行い、不正な書き込みは管理用の接続（行単位のセキュリティは越えるが、
/// 制約・トリガーは越えられない）または実行用の役割 zero_app で試す。
/// </summary>
[Trait("Issue", "273")]
public sealed class CareDatabaseTests : CareTestBase
{
    private Task<string?> AppStateAsync(string sql) => RunStateAsync(sql, true, []);

    private Task<string?> SqlStateAsync(string sql, params (string Name, object? Value)[] parameters) => RunStateAsync(sql, false, parameters);

    private async Task<string?> RunStateAsync(string sql, bool asApp, (string Name, object? Value)[] parameters)
    {
        await using var connection = asApp
            ? await new IsolationDb(Root).OpenAppAsync()
            : new NpgsqlConnection(Root.Database.AdminConnectionString);
        if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        try
        {
            await command.ExecuteNonQueryAsync(Ct);
            return null;
        }
        catch (PostgresException e)
        {
            return e.SqlState;
        }
    }

    private const string Unique = "23505";
    private const string ForeignKey = "23503";
    private const string Check = "23514";
    private const string Privilege = "42501";

    [Fact]
    public async Task HZ203_db_allows_only_one_open_task_per_patient_and_kind()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var state = await SqlStateAsync("""
            INSERT INTO care.task (tenant_id, id, kind, enrollment_id, patient_key_system, patient_key_value, status, created_at, created_by_run_id, fact_fingerprint, version)
            SELECT tenant_id, gen_random_uuid(), kind, enrollment_id, patient_key_system, patient_key_value, 'open', created_at, created_by_run_id, fact_fingerprint, 1
            FROM care.task WHERE id = @i
            """, ("i", taskId));
        Assert.Equal(Unique, state);
    }

    [Fact]
    public async Task HZ203_db_allows_a_new_open_task_after_the_previous_one_is_cancelled()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        Assert.Equal(System.Net.HttpStatusCode.OK, (await CancelTaskAsync(c, taskId, "P-0002", c.NurseA)).StatusCode);
        var state = await SqlStateAsync("""
            INSERT INTO care.task (tenant_id, id, kind, enrollment_id, patient_key_system, patient_key_value, status, created_at, created_by_run_id, fact_fingerprint, version)
            SELECT tenant_id, gen_random_uuid(), kind, enrollment_id, patient_key_system, patient_key_value, 'open', created_at, created_by_run_id, fact_fingerprint, 1
            FROM care.task WHERE id = @i
            """, ("i", taskId));
        Assert.Null(state); // 予定ごとに1つの鍵（E2）にしていない
    }

    [Fact]
    public async Task STATE_db_refuses_to_reopen_or_edit_a_closed_task()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        Assert.Equal(System.Net.HttpStatusCode.OK, (await CloseAsync(c, taskId, "P-0002", c.NurseA)).StatusCode);
        Assert.NotNull(await SqlStateAsync("UPDATE care.task SET status = 'open', closed_at = NULL, closed_by = NULL WHERE id = @i", ("i", taskId)));
        Assert.NotNull(await SqlStateAsync("UPDATE care.task SET close_note = '書き換え' WHERE id = @i", ("i", taskId)));
        Assert.NotNull(await SqlStateAsync("UPDATE care.task SET assignee_staff_id = @s WHERE id = @i", ("i", taskId), ("s", c.NurseB.StaffId)));
        Assert.Equal("done", await TaskStatusAsync(c, taskId));
    }

    [Fact]
    public async Task STATE_db_checks_columns_per_status_and_outcome()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        // done で outcome がない
        Assert.Equal(Check, await SqlStateAsync("UPDATE care.task SET status='done', closed_at=now(), closed_by=@s WHERE id=@i", ("i", taskId), ("s", c.NurseA.StaffId)));
        // appointment_booked で予定の参照がない
        Assert.Equal(Check, await SqlStateAsync("UPDATE care.task SET status='done', outcome='appointment_booked', closed_at=now(), closed_by=@s WHERE id=@i", ("i", taskId), ("s", c.NurseA.StaffId)));
        // cancelled で理由がない
        Assert.Equal(Check, await SqlStateAsync("UPDATE care.task SET status='cancelled', closed_at=now(), closed_by=@s WHERE id=@i", ("i", taskId), ("s", c.NurseA.StaffId)));
        // open なのに closed_at がある
        Assert.Equal(Check, await SqlStateAsync("UPDATE care.task SET closed_at=now() WHERE id=@i", ("i", taskId)));
        Assert.Equal("open", await TaskStatusAsync(c, taskId));
    }

    [Fact]
    public async Task HZ001_db_refuses_a_task_whose_patient_key_differs_from_its_enrollment()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        await EnrollOkAsync(c, "P-0003");
        var state = await SqlStateAsync("""
            INSERT INTO care.task (tenant_id, id, kind, enrollment_id, patient_key_system, patient_key_value, status, created_at, created_by_run_id, fact_fingerprint, version)
            SELECT tenant_id, gen_random_uuid(), kind, enrollment_id, patient_key_system, 'P-0003', 'cancelled', created_at, created_by_run_id, fact_fingerprint, 1
            FROM care.task WHERE id = @i
            """, ("i", taskId));
        Assert.NotNull(state); // 台帳の鍵（P-0002）と違う。cancelled は他の CHECK にも当たりうるので、どれかで拒まれればよい
        Assert.Equal(1, await TaskCountAsync(c, "P-0002"));
        Assert.Equal(0, await TaskCountAsync(c, "P-0003"));
    }

    [Fact]
    public async Task STATE_append_only_tables_refuse_update_and_delete_for_the_app_role()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c, c.NurseA.StaffId);
        Assert.Equal(System.Net.HttpStatusCode.Created, (await ContactAsync(c, taskId, "P-0002", c.NurseA)).StatusCode);
        foreach (var table in new[] { "care.task_assignment", "care.contact_attempt", "care.extraction_run", "care.task_trigger" })
        {
            Assert.Equal(Privilege, await AppStateAsync($"UPDATE {table} SET tenant_id = tenant_id"));
            Assert.Equal(Privilege, await AppStateAsync($"DELETE FROM {table}"));
        }
        Assert.Equal(Privilege, await AppStateAsync("DELETE FROM care.task"));
        Assert.Equal(Privilege, await AppStateAsync("DELETE FROM care.enrollment"));
    }

    [Fact]
    public async Task HZ_contact_retraction_cannot_point_to_another_task_itself_or_a_retraction()
    {
        var c = await SetUpCareAsync();
        var taskP2 = await OpenCase02TaskAsync(c);
        await PutSourceAsync(c, PatientResource("pt-3", "P-0003"), EncounterResource("enc-3-0", "pt-3", "finished", Today().AddDays(-50)));
        await EnrollOkAsync(c, "P-0003");
        await ExtractOkAsync(c);
        var taskP3 = await OpenTaskIdAsync(c, "P-0003");
        Assert.Equal(System.Net.HttpStatusCode.Created, (await ContactAsync(c, taskP2, "P-0002", c.NurseA)).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Created, (await ContactAsync(c, taskP3, "P-0003", c.NurseA)).StatusCode);
        var attemptP3 = (Guid)(await Db("SELECT id FROM care.contact_attempt WHERE task_id=@i", ("i", taskP3)))!;
        const string InsertRetraction = """
            INSERT INTO care.contact_attempt (tenant_id, id, task_id, entry_kind, client_request_id, entered_in_error_of, note, recorded_at, recorded_by)
            VALUES (@t, @id, @task, 'retraction', gen_random_uuid(), @target, '誤記', now(), @by)
            """;
        // 別の作業の試みを指す（複合の外部キー）
        Assert.Equal(ForeignKey, await SqlStateAsync(InsertRetraction, [("t", c.Tenant.Id), ("id", Guid.NewGuid()), ("task", taskP2), ("target", attemptP3), ("by", c.NurseA.StaffId)]));
        // 自分を指す
        var self = Guid.NewGuid();
        Assert.NotNull(await SqlStateAsync(InsertRetraction, [("t", c.Tenant.Id), ("id", self), ("task", taskP2), ("target", self), ("by", c.NurseA.StaffId)]));
        // 印の行を指す（トリガー）
        var attemptP2 = (Guid)(await Db("SELECT id FROM care.contact_attempt WHERE task_id=@i AND entry_kind='attempt'", ("i", taskP2)))!;
        var retraction = Guid.NewGuid();
        Assert.Null(await SqlStateAsync(InsertRetraction, [("t", c.Tenant.Id), ("id", retraction), ("task", taskP2), ("target", attemptP2), ("by", c.NurseA.StaffId)]));
        Assert.NotNull(await SqlStateAsync(InsertRetraction, [("t", c.Tenant.Id), ("id", Guid.NewGuid()), ("task", taskP2), ("target", retraction), ("by", c.NurseA.StaffId)]));
        // 同じ試みに2度目の印
        Assert.Equal(Unique, await SqlStateAsync(InsertRetraction, [("t", c.Tenant.Id), ("id", Guid.NewGuid()), ("task", taskP2), ("target", attemptP2), ("by", c.NurseA.StaffId)]));
        // 理由のない印
        Assert.Equal(Check, await SqlStateAsync(InsertRetraction.Replace("'誤記'", "NULL", StringComparison.Ordinal), [("t", c.Tenant.Id), ("id", Guid.NewGuid()), ("task", taskP3), ("target", attemptP3), ("by", c.NurseA.StaffId)]));
    }

    [Fact]
    public async Task STATE_db_refuses_an_attempt_on_a_closed_task_but_accepts_a_retraction()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        Assert.Equal(System.Net.HttpStatusCode.Created, (await ContactAsync(c, taskId, "P-0002", c.NurseA, "reached")).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.OK, (await CloseAsync(c, taskId, "P-0002", c.NurseA)).StatusCode);
        var attempt = (Guid)(await Db("SELECT id FROM care.contact_attempt WHERE task_id=@i", ("i", taskId)))!;
        Assert.NotNull(await SqlStateAsync("""
            INSERT INTO care.contact_attempt (tenant_id, id, task_id, entry_kind, client_request_id, attempted_at, method, result, recorded_at, recorded_by)
            VALUES (@t, gen_random_uuid(), @task, 'attempt', gen_random_uuid(), now(), 'phone', 'reached', now(), @by)
            """, [("t", c.Tenant.Id), ("task", taskId), ("by", c.NurseA.StaffId)]));
        Assert.Null(await SqlStateAsync("""
            INSERT INTO care.contact_attempt (tenant_id, id, task_id, entry_kind, client_request_id, entered_in_error_of, note, recorded_at, recorded_by)
            VALUES (@t, gen_random_uuid(), @task, 'retraction', gen_random_uuid(), @target, '誤記', now(), @by)
            """, [("t", c.Tenant.Id), ("task", taskId), ("target", attempt), ("by", c.NurseA.StaffId)]));
    }

    [Fact]
    public async Task AC_db_foreign_keys_to_extraction_run_are_deferrable_and_a_task_without_a_run_cannot_commit()
    {
        var c = await SetUpCareAsync();
        await OpenCase02TaskAsync(c);
        var deferred = await Count("""
            SELECT count(*) FROM pg_constraint con JOIN pg_class rel ON rel.oid = con.conrelid JOIN pg_namespace ns ON ns.oid = rel.relnamespace
            WHERE ns.nspname='care' AND con.contype='f' AND con.confrelid = 'care.extraction_run'::regclass AND con.condeferrable AND con.condeferred
            """);
        Assert.True(deferred >= 4, $"遅らせて照らす外部キーが {deferred} 個（task.created_by_run_id・task.last_run_id・enrollment.last_run_id・enrollment.source_state_since_run_id の4つが要る）");
        // 実行の行のない作業は、コミットできない。開いた作業の一意（患者・種類ごとに1つ）に当たらないよう取り消した作業として入れ、
        // 状態ごとの列の組の CHECK（5.2。cancelled なら cancel_reason・closed_at・closed_by が要る）は満たす。CHECK は行を入れたときに、
        // 遅らせた外部キーはコミットのときに照らすので、CHECK を満たさないと外部キーの違反まで届かない
        // （理由が「その他」だとメモ必須の CHECK（#556）に先に当たるので、メモの要らない created_in_error にする）
        Assert.Equal(ForeignKey, await SqlStateAsync("""
            INSERT INTO care.task (tenant_id, id, kind, enrollment_id, patient_key_system, patient_key_value, status, created_at, created_by_run_id, fact_fingerprint, version, cancel_reason, closed_at, closed_by)
            SELECT tenant_id, gen_random_uuid(), kind, enrollment_id, patient_key_system, patient_key_value, 'cancelled', created_at, gen_random_uuid(), fact_fingerprint, 1, 'created_in_error', now(), @s
            FROM care.task LIMIT 1
            """, ("s", c.NurseA.StaffId)));
    }

    [Fact]
    public async Task TENANT_every_care_table_has_tenant_id_and_row_level_security()
    {
        var c = await SetUpCareAsync();
        await OpenCase02TaskAsync(c);
        var tables = new[] { "enrollment", "extraction_run", "task", "task_trigger", "task_assignment", "contact_attempt" };
        foreach (var table in tables)
        {
            Assert.Equal(1, await Count("SELECT count(*) FROM information_schema.columns WHERE table_schema='care' AND table_name=@n AND column_name='tenant_id' AND is_nullable='NO'", ("n", table)));
            Assert.Equal(true, await Db("SELECT relrowsecurity FROM pg_class WHERE oid = ('care.' || @n)::regclass", ("n", table)));
        }
        // 目録にない表が足されていないこと（表を足したら、この一覧と分離の試験に足す）
        Assert.True(await Count("SELECT count(*) FROM information_schema.tables WHERE table_schema='care' AND table_type='BASE TABLE' AND table_name <> '__EFMigrationsHistory'") >= tables.Length);
    }

    [Fact]
    public async Task HZ001_enrollment_allows_only_one_active_registration_per_patient_and_program()
    {
        var c = await SetUpCareAsync();
        await SetUpCase02Async(c);
        Assert.Equal(Unique, await SqlStateAsync("""
            INSERT INTO care.enrollment (tenant_id, id, patient_key_system, patient_key_value, program, status, started_at, started_by, version)
            SELECT tenant_id, gen_random_uuid(), patient_key_system, patient_key_value, program, 'active', started_at, started_by, 1
            FROM care.enrollment LIMIT 1
            """));
    }
}
