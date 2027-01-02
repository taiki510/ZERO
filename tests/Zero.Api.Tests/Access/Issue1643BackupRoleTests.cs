using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Access;

/// <summary>
/// バックアップを取る役割 zero_backup（BR-15。docs/specs/db-backup-restore.md 3.2、#1643）。役割はサーバー全体のものなので、並行させない集まりに入れ、
/// 終わったらログインできない状態に戻す。パスワードは環境変数で --bootstrap-db に渡す（架空の値）。
/// </summary>
[Collection(nameof(ServerWideChanges))]
public sealed class Issue1643BackupRoleTests : RecoveryTestBase
{
    private const string Variable = "ZERO_DB_BACKUP_PASSWORD";
    private const string BackupSecret = "Kakuu-Pass-backup43";

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task BR15_bootstrap_creates_a_read_only_role_that_can_log_in_only_when_its_password_is_given_and_running_twice_changes_nothing()
    {
        var site = await InitialSiteAsync();
        try
        {
            await BootstrapAsync(site, null);
            Assert.Equal(false, await site.ScalarAsync("SELECT rolcanlogin FROM pg_roles WHERE rolname = 'zero_backup'"));

            await BootstrapAsync(site, BackupSecret);
            var first = await RoleAsync(site);
            await BootstrapAsync(site, BackupSecret);

            Assert.Equal(first, await RoleAsync(site));
            // 決めた姿そのもの（同じ間違いが2回続いただけではない）
            Assert.Equal(
                "login=true bypassrls=true super=false createrole=false createdb=false replication=false"
                + " config=default_transaction_read_only=on member=pg_read_all_data/admin=false/set=false connect=true", first);

            // 余分な所属を足されても、次の初期化で取り除く
            await site.ScalarAsync("GRANT pg_write_all_data TO zero_backup");
            await BootstrapAsync(site, BackupSecret);
            Assert.Equal(first, await RoleAsync(site));
        }
        finally
        {
            await DisarmAsync(site);
        }
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task BR15_the_backup_role_reads_every_clinic_but_cannot_write_any_table_or_run_a_definer_function()
    {
        var site = await InitialSiteAsync();
        var (first, second) = (await site.CreateClinicAsync(), await site.CreateClinicAsync("kakuu-44", "架空四四医院"));
        foreach (var clinic in new[] { first, second }) await RecoveryDoors.RegisterOkAsync(await site.LoginOkAsync(clinic.Clerk.User), 1);
        await site.StopAppAsync();
        try
        {
            await BootstrapAsync(site, BackupSecret);
            await using var backup = await OpenBackupAsync(site);

            // 医療機関を選ばなくても、両方の行が読める（行単位のセキュリティを越える。写しに行が欠けない）
            Assert.Equal(2L, await IsolationDb.ScalarAsync(backup, "SELECT count(DISTINCT tenant_id) FROM patients.patient"));
            const string OurTables = "FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname NOT LIKE 'pg\\_%' AND n.nspname <> 'information_schema'";
            Assert.Equal(0L, await IsolationDb.ScalarAsync(backup, $"SELECT count(*) {OurTables} AND c.relkind IN ('r', 'p', 'S') AND NOT CASE WHEN c.relkind = 'S' THEN has_sequence_privilege(c.oid, 'SELECT') ELSE has_table_privilege(c.oid, 'SELECT') END"));

            // 権限：どの表・列・順序にも書けず、どのスキーマにも作れない
            Assert.Equal(DBNull.Value, await IsolationDb.ScalarAsync(backup,
                $"SELECT string_agg(c.oid::regclass::text, ', ') {OurTables} AND c.relkind IN ('r', 'p') AND (has_table_privilege(c.oid, 'INSERT, UPDATE, DELETE, TRUNCATE, TRIGGER, REFERENCES') OR has_any_column_privilege(c.oid, 'INSERT, UPDATE, REFERENCES'))"));
            Assert.Equal(DBNull.Value, await IsolationDb.ScalarAsync(backup, $"SELECT string_agg(c.oid::regclass::text, ', ') {OurTables} AND c.relkind = 'S' AND has_sequence_privilege(c.oid, 'USAGE, UPDATE')"));
            Assert.Equal(DBNull.Value, await IsolationDb.ScalarAsync(backup, "SELECT string_agg(nspname, ', ') FROM pg_namespace WHERE nspname NOT LIKE 'pg\\_%' AND nspname <> 'information_schema' AND has_schema_privilege(oid, 'CREATE')"));
            Assert.Equal(DBNull.Value, await IsolationDb.ScalarAsync(backup,
                "SELECT string_agg(p.oid::regprocedure::text, ', ') FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace WHERE p.prosecdef AND n.nspname NOT LIKE 'pg\\_%' AND n.nspname <> 'information_schema' AND has_function_privilege(p.oid, 'EXECUTE')"));

            // 読むだけの既定は利用者が外せるので、外しても書けないことを実際に試す
            await IsolationDb.ExecAsync(backup, "SET default_transaction_read_only = off");
            foreach (var sql in new[]
                     {
                         "UPDATE patients.patient_number_counter SET last_body = last_body", "DELETE FROM access.session", "TRUNCATE audit.audit_entry",
                         "INSERT INTO platform.environment_event (id) VALUES (gen_random_uuid())", "UPDATE access.user_account SET display_name = display_name",
                     })
            {
                var refused = await Assert.ThrowsAsync<PostgresException>(() => IsolationDb.ExecAsync(backup, sql));
                Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
            }
        }
        finally
        {
            await DisarmAsync(site);
        }
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public void BR15_the_application_refuses_to_start_when_it_is_given_the_backup_connection_or_a_development_password_for_it()
    {
        static IConfiguration With(string value) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:ZeroBackup"] = value }).Build();
        var production = new HostingEnvironment { EnvironmentName = Environments.Production };

        var refused = Assert.Throws<InvalidOperationException>(() => DatabaseRoleGuard.EnsureNoExtraCredentials(With("Host=localhost"), production));
        Assert.Contains("ZeroBackup", refused.Message, StringComparison.Ordinal);
        DatabaseRoleGuard.EnsureNoExtraCredentials(With("Host=localhost"), new HostingEnvironment { EnvironmentName = "Testing" });
        Assert.Throws<InvalidOperationException>(() => DevelopmentCredentialGuard.EnsureNotUsed(With($"Host=localhost;Username=zero_backup;Password={DevelopmentCredentialGuard.OwnerDevelopmentPassword}"), production));
    }

    private static async Task BootstrapAsync(RecoverySite site, string? password)
    {
        // 所有者と実行用のパスワードも必ず渡す。渡さないと、初期化がその2つの役割をログインできなくし、同じサーバーを使うほかの試験が止まる。
        (string Name, string? Value)[] values = [(Variable, password), ("ZERO_DB_OWNER_PASSWORD", TestDatabase.OwnerPassword), ("ZERO_DB_APP_PASSWORD", TestDatabase.AppPassword)];
        var before = values.Select(v => Environment.GetEnvironmentVariable(v.Name)).ToArray();
        try
        {
            foreach (var (name, value) in values) Environment.SetEnvironmentVariable(name, value);
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:ZeroAdmin"] = site.Database.AdminConnectionString }).Build();
            var output = new StringWriter();
            var exit = await OperatorCommands.TryRunAsync(["--bootstrap-db"], configuration, TestHostEnvironment.Testing, TextReader.Null, output, Ct);
            Assert.True(exit == 0, output.ToString());
            if (password is not null) Assert.DoesNotContain(password, output.ToString(), StringComparison.Ordinal);
            Assert.Equal(1L, await site.ScalarAsync("SELECT count(*) FROM pg_roles WHERE rolname = 'zero_backup'"));
        }
        finally
        {
            for (var i = 0; i < values.Length; i++) Environment.SetEnvironmentVariable(values[i].Name, before[i]);
        }
    }

    private static Task<object?> RoleAsync(RecoverySite site) => site.ScalarAsync(
        """
        SELECT 'login=' || r.rolcanlogin || ' bypassrls=' || r.rolbypassrls || ' super=' || r.rolsuper || ' createrole=' || r.rolcreaterole || ' createdb=' || r.rolcreatedb
               || ' replication=' || r.rolreplication || ' config=' || coalesce(array_to_string(r.rolconfig, ','), '-')
               || ' member=' || (SELECT coalesce(string_agg(g.rolname || '/admin=' || a.admin_option || '/set=' || a.set_option, ',' ORDER BY g.rolname), '-')
                                 FROM pg_auth_members a JOIN pg_roles g ON g.oid = a.roleid WHERE a.member = r.oid)
               || ' connect=' || has_database_privilege(r.oid, current_database(), 'CONNECT')
        FROM pg_roles r WHERE r.rolname = 'zero_backup'
        """);

    private static async Task<NpgsqlConnection> OpenBackupAsync(RecoverySite site)
    {
        var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(site.Database.AdminConnectionString) { Username = "zero_backup", Password = BackupSecret, Pooling = false }.ConnectionString);
        await connection.OpenAsync(Ct);
        Assert.Equal("on", await IsolationDb.ScalarAsync(connection, "SHOW default_transaction_read_only"));
        return connection;
    }

    /// <summary>試験のパスワードで入れる役割を、サーバーに残さない。</summary>
    private static Task DisarmAsync(RecoverySite site) => site.ForceAsync(
        "DO $$ BEGIN IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'zero_backup') THEN ALTER ROLE zero_backup NOLOGIN PASSWORD NULL; END IF; END $$");
}
