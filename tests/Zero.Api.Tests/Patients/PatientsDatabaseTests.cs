using Npgsql;
using Zero.Kernel.Identifiers;
using Zero.Modules.Patients;

namespace Zero.Api.Tests.Patients;

/// <summary>
/// 患者の表の DB の守り（docs/specs/patients.md 9.3節）。アプリを通さない書き込み（管理用の接続と、実行用の利用者 zero_app に切り替えた接続）で、
/// 制約と権限が不変条件を守ることを確かめる。実装の PR（#87）で足した。追記だけの表の UPDATE・DELETE の権限がないことは、
/// 関門のファイルの DatabasePrivilegeRulesDatabaseGateTests（性格「確定版」の表として）と、ここの実際の文の実行の両方で確かめる。
/// </summary>
[TestClass(DisableParallelization = true)] // 1つのアプリ・DBをクラスの試験で共有するので、ほかの試験と重ねない（TestParallelization.cs、#380）
public sealed class PatientsDatabaseTests(ZeroApiFactory factory) : IClassFixture<ZeroApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid Tenant = Guid.Parse("8f000000-0000-4000-8000-000000000087");

    private async Task<NpgsqlConnection> AdminAsync()
    {
        using var client = factory.CreateClient(); // アプリを起動する（移行は当て済み）
        var connection = new NpgsqlConnection(factory.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        return connection;
    }

    private static async Task ExecAsync(NpgsqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<string> SqlStateOfAsync(NpgsqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        await using var tx = await connection.BeginTransactionAsync(Ct);
        try
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
            await command.ExecuteNonQueryAsync(Ct);
            return "ok";
        }
        catch (PostgresException ex)
        {
            return ex.SqlState;
        }
        finally
        {
            await tx.RollbackAsync(Ct);
        }
    }

    /// <summary>架空の患者と版1を、管理用の接続で入れる。</summary>
    private static async Task<(Guid Patient, Guid Version)> InsertPatientAsync(NpgsqlConnection connection, long body)
    {
        var patient = Guid.NewGuid();
        var version = Guid.NewGuid();
        await ExecAsync(connection,
            "INSERT INTO patients.patient (id, tenant_id, patient_number, registration_request_id, duplicate_check, registered_by) VALUES (@id, @t, @n, @r, 'no_candidates', @s)",
            ("id", patient), ("t", Tenant), ("n", PatientNumber.FromBody(body).Value), ("r", Guid.NewGuid()), ("s", Guid.NewGuid()));
        await ExecAsync(connection, VersionSql("registration", "NULL"), ("id", version), ("t", Tenant), ("p", patient), ("v", 1), ("s", Guid.NewGuid()));
        return (patient, version);
    }

    private static string VersionSql(string kind, string reason) =>
        "INSERT INTO patients.demographics_version (id, tenant_id, patient_id, version, change_kind, name, name_kana, name_kana_key, birth_date, sex, reason, recorded_by) " +
        $"VALUES (@id, @t, @p, @v, '{kind}', '架空　太郎', 'カクウ　タロウ', 'カクウタロウ', DATE '1980-04-02', 'male', {reason}, @s)";

    [Fact]
    [Trait("Req", "REQ-201-1")]
    public async Task REQ201_1_the_database_rejects_a_second_patient_with_the_same_number_and_a_number_failing_the_check_digit()
    {
        await using var admin = await AdminAsync();
        await InsertPatientAsync(admin, 4100);
        var sql = "INSERT INTO patients.patient (id, tenant_id, patient_number, registration_request_id, duplicate_check, registered_by) VALUES (@id, @t, @n, @r, 'no_candidates', @s)";
        Assert.Equal(PostgresErrorCodes.UniqueViolation, await SqlStateOfAsync(admin, sql,
            ("id", Guid.NewGuid()), ("t", Tenant), ("n", PatientNumber.FromBody(4100).Value), ("r", Guid.NewGuid()), ("s", Guid.NewGuid())));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await SqlStateOfAsync(admin, sql,
            ("id", Guid.NewGuid()), ("t", Tenant), ("n", WrongCheckDigit(41001)), ("r", Guid.NewGuid()), ("s", Guid.NewGuid())));
    }

    /// <summary>本体の正しい患者番号の検査用の数字だけを変えた値（1桁の誤りなので必ず検査に通らない）。</summary>
    private static long WrongCheckDigit(long body)
    {
        var valid = PatientNumber.FromBody(body).Value;
        return valid % 10 == 9 ? valid - 1 : valid + 1;
    }

    [Fact]
    [Trait("Req", "REQ-208-2")]
    public async Task REQ208_2_the_database_rejects_an_identity_correction_without_a_reason_even_without_the_app()
    {
        await using var admin = await AdminAsync();
        var (patient, _) = await InsertPatientAsync(admin, 4200);
        Assert.Equal(PostgresErrorCodes.CheckViolation, await SqlStateOfAsync(admin, VersionSql("identity_correction", "NULL"),
            ("id", Guid.NewGuid()), ("t", Tenant), ("p", patient), ("v", 2), ("s", Guid.NewGuid())));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await SqlStateOfAsync(admin, VersionSql("identity_correction", "'   '"),
            ("id", Guid.NewGuid()), ("t", Tenant), ("p", patient), ("v", 2), ("s", Guid.NewGuid())));
        Assert.Equal("ok", await SqlStateOfAsync(admin, VersionSql("contact_update", "NULL"),
            ("id", Guid.NewGuid()), ("t", Tenant), ("p", patient), ("v", 2), ("s", Guid.NewGuid())));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, await SqlStateOfAsync(admin, VersionSql("registration", "NULL"),
            ("id", Guid.NewGuid()), ("t", Tenant), ("p", patient), ("v", 1), ("s", Guid.NewGuid())));
    }

    [Theory]
    [Trait("Req", "REQ-208-1")]
    [InlineData("UPDATE patients.patient SET duplicate_check = 'registered_as_distinct'")]
    [InlineData("DELETE FROM patients.patient")]
    [InlineData("UPDATE patients.demographics_version SET name = '架空　次郎'")]
    [InlineData("DELETE FROM patients.demographics_version")]
    [InlineData("UPDATE patients.registration_dismissed_candidate SET candidate_patient_id = patient_id")]
    [InlineData("DELETE FROM patients.correction_review_acknowledgement")]
    [InlineData("UPDATE patients.identity_link SET reason = '書き換え'")]
    [InlineData("DELETE FROM patients.identity_link")]
    [InlineData("UPDATE patients.identity_link_removal SET reason = '書き換え'")]
    [InlineData("DELETE FROM patients.identity_link_removal")]
    [InlineData("TRUNCATE patients.demographics_version")]
    [InlineData("DELETE FROM patients.patient_number_counter")]
    public async Task REQ208_1_REQ209_6_the_app_role_cannot_update_or_delete_append_only_patient_rows(string sql)
    {
        await using var admin = await AdminAsync();
        await using var tx = await admin.BeginTransactionAsync(Ct);
        await using (var role = new NpgsqlCommand("SET LOCAL ROLE zero_app", admin, tx))
        {
            await role.ExecuteNonQueryAsync(Ct);
        }

        await using var command = new NpgsqlCommand(sql, admin, tx);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
    }

    [Fact]
    [Trait("Req", "REQ-209-6")]
    public async Task REQ209_6_a_removal_must_name_the_same_two_patients_as_the_link_and_the_pair_order_is_checked()
    {
        await using var admin = await AdminAsync();
        var a = await InsertPatientAsync(admin, 4300);
        var b = await InsertPatientAsync(admin, 4301);
        var c = await InsertPatientAsync(admin, 4302);
        var (low, high) = PatientPair.Order(new PatientId(a.Patient), new PatientId(b.Patient));
        var link = Guid.NewGuid();
        const string linkSql = "INSERT INTO patients.identity_link (id, tenant_id, patient_low, patient_high, generation, reason, created_by) VALUES (@id, @t, @l, @h, 1, '試験の印', @s)";
        Assert.Equal(PostgresErrorCodes.CheckViolation, await SqlStateOfAsync(admin, linkSql, ("id", Guid.NewGuid()), ("t", Tenant), ("l", high.Value), ("h", low.Value), ("s", Guid.NewGuid())));
        await ExecAsync(admin, linkSql, ("id", link), ("t", Tenant), ("l", low.Value), ("h", high.Value), ("s", Guid.NewGuid()));

        const string removalSql = "INSERT INTO patients.identity_link_removal (tenant_id, link_id, patient_low, patient_high, reason, removed_by) VALUES (@t, @k, @l, @h, '試験の取り外し', @s)";
        var (otherLow, otherHigh) = PatientPair.Order(low, new PatientId(c.Patient));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await SqlStateOfAsync(admin, removalSql, ("t", Tenant), ("k", link), ("l", otherLow.Value), ("h", otherHigh.Value), ("s", Guid.NewGuid())));
        Assert.Equal("ok", await SqlStateOfAsync(admin, removalSql, ("t", Tenant), ("k", link), ("l", low.Value), ("h", high.Value), ("s", Guid.NewGuid())));
    }

    [Fact]
    [Trait("Req", "REQ-208-5")]
    public async Task REQ208_5_a_review_acknowledgement_can_only_point_at_an_identity_correction_version()
    {
        await using var admin = await AdminAsync();
        var (patient, _) = await InsertPatientAsync(admin, 4400);
        const string ackSql = "INSERT INTO patients.correction_review_acknowledgement (id, tenant_id, patient_id, version, change_kind, acknowledged_by) VALUES (@id, @t, @p, @v, 'identity_correction', @s)";
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await SqlStateOfAsync(admin, ackSql, ("id", Guid.NewGuid()), ("t", Tenant), ("p", patient), ("v", 1), ("s", Guid.NewGuid())));
        await ExecAsync(admin, VersionSql("identity_correction", "'試験の理由'"), ("id", Guid.NewGuid()), ("t", Tenant), ("p", patient), ("v", 2), ("s", Guid.NewGuid()));
        Assert.Equal("ok", await SqlStateOfAsync(admin, ackSql, ("id", Guid.NewGuid()), ("t", Tenant), ("p", patient), ("v", 2), ("s", Guid.NewGuid())));
    }

    [Fact]
    [Trait("Req", "NFR-014-1")]
    public async Task NFR014_1_every_patients_table_reaches_the_patient_table_through_composite_foreign_keys()
    {
        await using var admin = await AdminAsync();
        // 外部キー（子の表 → 親の表）の一覧。患者を指す列を含む複合の外部キーで、tenant_id を先頭に含むものだけ。
        var edges = new List<(string Child, string Parent)>();
        await using (var command = new NpgsqlCommand("""
            SELECT c.conrelid::regclass::text, c.confrelid::regclass::text
            FROM pg_constraint c
            WHERE c.contype = 'f' AND c.connamespace = 'patients'::regnamespace
              AND (SELECT attname FROM pg_attribute WHERE attrelid = c.conrelid AND attnum = c.conkey[1]) = 'tenant_id'
              AND cardinality(c.conkey) >= 2
            """, admin))
        await using (var reader = await command.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct)) edges.Add((reader.GetString(0), reader.GetString(1)));
        }

        var tables = new List<string>();
        await using (var command = new NpgsqlCommand("SELECT 'patients.' || tablename FROM pg_tables WHERE schemaname = 'patients' AND tablename <> '__ef_migrations_history'", admin))
        await using (var reader = await command.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct)) tables.Add(reader.GetString(0));
        }

        // 連番の表は患者の情報でなく、医療機関ごとの1行（患者を指す列を持たない）なので除く。
        // 患者番号を確かめた記録（#1643、db-backup-restore.md 6.3）も、医療機関と回ごとの1行で、患者を指す列を持たない。
        string[] withoutPatient = ["patients.patient_number_counter", "patients.patient_number_recovery"];
        Assert.Superset(withoutPatient.ToHashSet(), tables.ToHashSet());
        // 除いてよい理由（患者を指す列がない）が、列を足した後も成り立つこと。
        await using (var command = new NpgsqlCommand("SELECT count(*) FROM information_schema.columns WHERE table_schema = 'patients' AND 'patients.' || table_name = ANY (@tables) AND column_name LIKE '%patient%'", admin))
        {
            command.Parameters.AddWithValue("tables", withoutPatient);
            Assert.Equal(0L, await command.ExecuteScalarAsync(Ct));
        }

        var unreachable = tables.Where(t => !withoutPatient.Contains(t) && t != "patients.patient" && !Reaches(t, [])).ToList();
        Assert.Equal(17, tables.Count); // #87 の7表と、#89 の5表（patient-background.md 4節）と、#90 の4表（insurance.md 4節）と、#1643 の1表
        Assert.Empty(unreachable);

        bool Reaches(string table, HashSet<string> seen) =>
            seen.Add(table) && edges.Where(e => e.Child == table).Any(e => e.Parent == "patients.patient" || Reaches(e.Parent, seen));
    }

    [Fact]
    [Trait("Req", "NFR-015-1")]
    public async Task NFR015_1_the_check_digit_function_is_not_security_definer_and_matches_the_app()
    {
        await using var admin = await AdminAsync();
        await using var command = new NpgsqlCommand(
            "SELECT p.prosecdef, patients.damm_is_valid(5724), patients.damm_is_valid(5723) FROM pg_proc p WHERE p.oid = 'patients.damm_is_valid(bigint)'::regprocedure", admin);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        Assert.False(reader.GetBoolean(0));
        Assert.True(reader.GetBoolean(1));
        Assert.False(reader.GetBoolean(2));
    }
}
