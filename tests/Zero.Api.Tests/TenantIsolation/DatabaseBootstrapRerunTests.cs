using Npgsql;
using Zero.Api;
using static Zero.Api.Tests.TenantIsolation.DatabasePrivilegeAudit;
using static Zero.Api.Tests.TenantIsolation.IsolationDb;

namespace Zero.Api.Tests.TenantIsolation;

/// <summary>
/// 初期化（--bootstrap-db）の再実行と、DBの所有者の確かめ（docs/specs/db-roles.md 6.2節の「初期化の再実行」「初期化でのDBの所有者」、#113）。
/// ロールの属性・所属・パスワードはサーバー全体に効くので、並行させない集まり（ServerWideChanges）に入れ、崩した後は必ず元に戻す。
/// </summary>
[Collection(nameof(ServerWideChanges))]
public sealed class DatabaseBootstrapRerunTests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DatabaseBootstrapper.Passwords DevPasswords => new(TestDatabase.OwnerPassword, TestDatabase.AppPassword);

    public async ValueTask InitializeAsync() => await _db.CreateAsync();

    public async ValueTask DisposeAsync() => await _db.DisposeAsync();

    /// <summary>初期化が決めるもの全部：属性・ログインの可否・所属と選択肢・DB単位の権限・public スキーマの権限・DBの所有者。</summary>
    private async Task<string> SnapshotAsync()
    {
        await using var c = new NpgsqlConnection(_db.AdminConnectionString);
        await c.OpenAsync(Ct);
        var parts = new List<string>();
        foreach (var query in new[]
                 {
                     """
                     SELECT rolname || ' super=' || rolsuper || ' bypassrls=' || rolbypassrls || ' createrole=' || rolcreaterole || ' createdb=' || rolcreatedb
                       || ' repl=' || rolreplication || ' inherit=' || rolinherit || ' login=' || rolcanlogin
                     FROM pg_roles WHERE rolname IN ('zero_owner', 'zero_app', 'zero_app_login') ORDER BY 1
                     """,
                     """
                     SELECT g.rolname || '>' || m.rolname || ' admin=' || a.admin_option || ' inherit=' || a.inherit_option || ' set=' || a.set_option
                     FROM pg_auth_members a JOIN pg_roles g ON g.oid = a.roleid JOIN pg_roles m ON m.oid = a.member
                     WHERE m.rolname IN ('zero_owner', 'zero_app', 'zero_app_login') ORDER BY 1
                     """,
                     "SELECT 'datacl=' || coalesce(datacl::text, 'NULL') || ' owner=' || pg_get_userbyid(datdba) FROM pg_database WHERE datname = current_database()",
                     "SELECT 'public.nspacl=' || coalesce(nspacl::text, 'NULL') FROM pg_namespace WHERE nspname = 'public'",
                 })
            parts.AddRange((await RowsAsync(c, query)).Select(r => (string)r[0]!));
        return string.Join('\n', parts);
    }

    /// <summary>崩した後に、初期化と同じ処理でロールを元に戻す。</summary>
    private async Task RestoreAsync() =>
        await DatabaseBootstrapper.RunAsync(_db.AdminConnectionString, DevPasswords, CancellationToken.None);

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_bootstrap_run_twice_does_not_fail_and_leaves_attributes_memberships_and_database_privileges_unchanged()
    {
        await DatabaseBootstrapper.RunAsync(_db.AdminConnectionString, DevPasswords, Ct);
        var first = await SnapshotAsync();

        await DatabaseBootstrapper.RunAsync(_db.AdminConnectionString, DevPasswords, Ct);
        var second = await SnapshotAsync();

        Assert.Equal(first, second);
        // 決めた姿そのものにもなっている（同じ間違いが2回続いただけではない）。
        await using var c = new NpgsqlConnection(_db.AdminConnectionString);
        await c.OpenAsync(Ct);
        Assert.Empty(await RoleViolationsAsync(c));
        Assert.Contains("zero_app>zero_app_login admin=false inherit=true set=false", first, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [InlineData("pg_read_all_data")]
    [InlineData("pg_write_all_data")]
    public async Task NFR015_2_bootstrap_removes_an_extra_membership_of_the_app_login(string predefinedRole)
    {
        var baseline = await SnapshotAsync();
        try
        {
            await using (var c = new NpgsqlConnection(_db.AdminConnectionString))
            {
                await c.OpenAsync(Ct);
                await ExecAsync(c, $"GRANT {predefinedRole} TO zero_app_login");
                Assert.NotEqual(baseline, await SnapshotAsync());
            }

            await DatabaseBootstrapper.RunAsync(_db.AdminConnectionString, DevPasswords, Ct);

            Assert.Equal(baseline, await SnapshotAsync());
        }
        finally
        {
            await RestoreAsync();
        }
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_bootstrap_resets_changed_attributes_and_database_privileges()
    {
        var baseline = await SnapshotAsync();
        try
        {
            await using (var c = new NpgsqlConnection(_db.AdminConnectionString))
            {
                await c.OpenAsync(Ct);
                await ExecAsync(c, "ALTER ROLE zero_app CREATEDB REPLICATION");
                await ExecAsync(c, $"GRANT TEMPORARY ON DATABASE \"{c.Database}\" TO PUBLIC; GRANT USAGE ON SCHEMA public TO PUBLIC");
            }

            await DatabaseBootstrapper.RunAsync(_db.AdminConnectionString, DevPasswords, Ct);

            Assert.Equal(baseline, await SnapshotAsync());
        }
        finally
        {
            await RestoreAsync();
        }
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_bootstrap_without_passwords_makes_the_login_roles_nologin()
    {
        try
        {
            await DatabaseBootstrapper.RunAsync(_db.AdminConnectionString, new DatabaseBootstrapper.Passwords(null, null), Ct);

            await using var c = new NpgsqlConnection(_db.AdminConnectionString);
            await c.OpenAsync(Ct);
            Assert.Equal(false, await ScalarAsync(c, "SELECT rolcanlogin FROM pg_roles WHERE rolname = 'zero_owner'"));
            Assert.Equal(false, await ScalarAsync(c, "SELECT rolcanlogin FROM pg_roles WHERE rolname = 'zero_app_login'"));
            Assert.Equal(false, await ScalarAsync(c, "SELECT rolcanlogin FROM pg_roles WHERE rolname = 'zero_app'"));
        }
        finally
        {
            await RestoreAsync();
        }

        await using var again = new NpgsqlConnection(_db.AdminConnectionString);
        await again.OpenAsync(Ct);
        Assert.Equal(true, await ScalarAsync(again, "SELECT rolcanlogin FROM pg_roles WHERE rolname = 'zero_app_login'"));
    }

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [InlineData("zero_app_login")]
    [InlineData("zero_owner")]
    public async Task NFR015_2_bootstrap_stops_without_changing_anything_when_the_database_owner_is_an_app_role(string owner)
    {
        string originalOwner;
        await using (var c = new NpgsqlConnection(_db.AdminConnectionString))
        {
            await c.OpenAsync(Ct);
            originalOwner = (string)(await ScalarAsync(c, "SELECT pg_get_userbyid(datdba) FROM pg_database WHERE datname = current_database()"))!;
        }

        try
        {
            // 初期化が走れば直すはずのずれ（余分な所属・属性・DB単位の権限）を先に作っておく。
            // 所有者を移しただけの状態は初期化が作る姿と同じなので、それだけでは「何も変えない」を確かめられない。
            await using (var c = new NpgsqlConnection(_db.AdminConnectionString))
            {
                await c.OpenAsync(Ct);
                await ExecAsync(c, "GRANT pg_read_all_data TO zero_app_login");
                await ExecAsync(c, "ALTER ROLE zero_app CREATEDB");
                await ExecAsync(c, $"GRANT TEMPORARY ON DATABASE \"{c.Database}\" TO PUBLIC");
                await ExecAsync(c, $"ALTER DATABASE \"{c.Database}\" OWNER TO {owner}");
            }

            var before = await SnapshotAsync();
            Assert.Contains("pg_read_all_data>zero_app_login", before, StringComparison.Ordinal);
            Assert.Contains("zero_app super=false bypassrls=false createrole=false createdb=true", before, StringComparison.Ordinal);
            Assert.Contains("=T/", before, StringComparison.Ordinal);

            // 管理用の接続（スーパーユーザー）でも、DBの所有者が実行用の役割なら、何も変えずに止める。
            await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseBootstrapper.RunAsync(_db.AdminConnectionString, DevPasswords, Ct));
            Assert.Equal(before, await SnapshotAsync());
        }
        finally
        {
            await using (var c = new NpgsqlConnection(_db.AdminConnectionString))
            {
                await c.OpenAsync(CancellationToken.None);
                await ExecAsync(c, $"ALTER DATABASE \"{c.Database}\" OWNER TO \"{originalOwner}\"");
            }

            await RestoreAsync();
        }
    }
}
