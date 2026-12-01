using Npgsql;
using static Zero.Api.Tests.TenantIsolation.IsolationDb;

namespace Zero.Api.Tests.TenantIsolation;

/// <summary>設計メモ 7.3節（#79 と共同）。実行用のDB利用者に行単位のセキュリティが効く前提を確かめる。</summary>
public sealed class DatabaseRoleTests(ZeroApiFactory factory) : IClassFixture<ZeroApiFactory>
{
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_app_login_is_neither_superuser_nor_bypassrls()
    {
        await using var app = await new IsolationDb(factory).OpenAppAsync();

        Assert.Equal(AppLogin, await ScalarAsync(app, "SELECT current_user"));
        Assert.Equal(false, await ScalarAsync(app, "SELECT rolsuper FROM pg_roles WHERE rolname = current_user"));
        Assert.Equal(false, await ScalarAsync(app, "SELECT rolbypassrls FROM pg_roles WHERE rolname = current_user"));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_app_login_owns_no_table_in_any_module_schema()
    {
        await using var app = await new IsolationDb(factory).OpenAppAsync();

        var owned = await ScalarAsync(app, """
            SELECT count(*) FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname NOT LIKE 'pg\_%' AND n.nspname <> 'information_schema'
              AND c.relowner = (SELECT oid FROM pg_roles WHERE rolname = current_user)
            """);
        Assert.Equal(0L, owned);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_app_login_cannot_disable_row_security_or_drop_the_policy()
    {
        var db = new IsolationDb(factory);
        await using (var owner = await db.OpenOwnerAsync()) await CreateProbeTableAsync(owner);
        await using var app = await db.OpenAppAsync();

        foreach (var sql in new[]
                 {
                     "ALTER TABLE isolation_probe.record DISABLE ROW LEVEL SECURITY",
                     "ALTER TABLE isolation_probe.record NO FORCE ROW LEVEL SECURITY",
                     "DROP POLICY tenant_isolation ON isolation_probe.record",
                 })
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(app, sql));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
        }
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_app_login_cannot_switch_to_the_owner_role()
    {
        await using var app = await new IsolationDb(factory).OpenAppAsync();

        var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(app, "SET ROLE zero_owner"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
    }
}
