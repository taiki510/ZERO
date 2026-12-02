using Microsoft.Extensions.Configuration;
using Npgsql;
using Zero.Api;
using static Zero.Api.Tests.TenantIsolation.IsolationDb;

namespace Zero.Api.Tests.TenantIsolation;

/// <summary>
/// 起動時の確かめ（ADR-0013「アプリの起動時の確かめ」）の5（所有）・6（直接の付与）と、医療機関の設定の既定値の確かめ（#105）。
/// 試験ごとに使い捨てのDBを作って移行し、正しい状態で通ることを確かめてから1か所だけ崩し、起動が止まることを確かめる。
/// 崩すのはそのDBの中だけ（DB単位の設定・権限）なので、ほかの試験と並行に動かしてよい。
/// </summary>
public sealed class DatabaseRoleGuardConditionTests
{
    private const string FictionalTenant = "a0000000-0000-4000-8000-00000000000a"; // 架空第一医療機関

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>使い捨てのDBを作って移行し、正しい状態では確かめが通ることを確かめてから返す。</summary>
    private static async Task<TestDatabase> MigratedDatabaseAsync()
    {
        var db = new TestDatabase();
        await db.CreateAsync();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:ZeroMigration"] = db.OwnerConnectionString })
            .Build();
        await DatabaseMigrator.MigrateAllAsync(configuration, Ct);
        await DatabaseRoleGuard.EnsureSafeAsync(db.ConnectionString, Ct);
        return db;
    }

    private static async Task AsAdminAsync(TestDatabase db, string sql)
    {
        await using var admin = new NpgsqlConnection(db.AdminConnectionString);
        await admin.OpenAsync(Ct);
        await ExecAsync(admin, sql);
    }

    /// <summary>崩した後に起動が止まり、当たった条件の番号が文言に出ることを確かめる。</summary>
    private static async Task<string> AssertStopsAsync(string connectionString, string condition)
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseRoleGuard.EnsureSafeAsync(connectionString, Ct));
        Assert.Contains(condition, ex.Message, StringComparison.Ordinal);
        return ex.Message;
    }

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [InlineData("CREATE TABLE platform.owned_probe (id int); ALTER TABLE platform.owned_probe OWNER TO zero_app", "table platform.owned_probe")]
    [InlineData("CREATE TABLE platform.owned_probe (id int); ALTER TABLE platform.owned_probe OWNER TO zero_app_login", "table platform.owned_probe")]
    [InlineData("CREATE SCHEMA owned_probe AUTHORIZATION zero_app_login", "schema owned_probe")]
    [InlineData("CREATE TYPE platform.owned_probe AS ENUM ('a'); ALTER TYPE platform.owned_probe OWNER TO zero_app", "type platform.owned_probe")]
    [InlineData("CREATE FUNCTION public.owned_probe() RETURNS int LANGUAGE sql AS 'SELECT 1'; ALTER FUNCTION public.owned_probe() OWNER TO zero_app_login", "owned_probe()")]
    [InlineData("CREATE SEQUENCE platform.owned_probe; ALTER SEQUENCE platform.owned_probe OWNER TO zero_app", "sequence platform.owned_probe")]
    public async Task NFR015_2_startup_stops_when_the_app_login_or_zero_app_owns_something_condition5(string breakIt, string named)
    {
        await using var db = await MigratedDatabaseAsync();

        await AsAdminAsync(db, breakIt);

        var message = await AssertStopsAsync(db.ConnectionString, "5：");
        Assert.Contains(named, message, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [InlineData("GRANT UPDATE ON platform.instance TO zero_app_login", "table platform.instance：zero_app_login に UPDATE")] // 実行用の利用者への直接の付与（表）
    [InlineData("GRANT SELECT ON platform.instance TO PUBLIC", "table platform.instance：PUBLIC に SELECT")] // PUBLIC への付与（表）
    [InlineData("GRANT UPDATE (id) ON platform.instance TO zero_app_login", "column platform.instance.id：zero_app_login に UPDATE")] // 列単位の付与（P8）
    [InlineData("GRANT SELECT (id) ON platform.instance TO PUBLIC", "column platform.instance.id：PUBLIC に SELECT")]
    [InlineData("GRANT USAGE ON SCHEMA platform TO zero_app_login", "schema platform：zero_app_login に USAGE")] // スキーマ
    [InlineData("GRANT USAGE ON SCHEMA public TO PUBLIC", "schema public：PUBLIC に USAGE")]
    [InlineData("CREATE SEQUENCE platform.grant_probe; GRANT USAGE ON SEQUENCE platform.grant_probe TO zero_app_login", "sequence platform.grant_probe：zero_app_login に USAGE")] // 順序
    [InlineData("CREATE FUNCTION platform.grant_probe() RETURNS int LANGUAGE sql AS 'SELECT 1'", "grant_probe()：PUBLIC に EXECUTE")] // 権限の配列が NULL の関数は PUBLIC が EXECUTE を持つ（P3・P18）
    [InlineData("CREATE TYPE public.grant_probe AS ENUM ('a'); GRANT USAGE ON TYPE public.grant_probe TO zero_app_login", "grant_probe：zero_app_login が権限の配列に現れる")] // スキーマの外の種類も、権限の配列に現れれば当たる
    public async Task NFR015_2_startup_stops_on_a_direct_grant_to_the_app_login_or_public_condition6(string breakIt, string named)
    {
        await using var db = await MigratedDatabaseAsync();

        await AsAdminAsync(db, breakIt);

        // 崩した対象と受け手が文言に出ること（準備の副作用など、別の対象で6に当たっても通らないように）。
        var message = await AssertStopsAsync(db.ConnectionString, "6：");
        Assert.Contains(named, message, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "NFR-017-1")]
    [InlineData("GRANT UPDATE ON audit.audit_entry TO zero_app", "table audit.audit_entry：zero_app に UPDATE")]
    [InlineData("GRANT DELETE ON audit.audit_entry TO zero_app", "table audit.audit_entry：zero_app に DELETE")]
    [InlineData("GRANT UPDATE (action) ON audit.audit_entry TO zero_app", "table audit.audit_entry：zero_app に UPDATE")] // 列単位の付与も
    [InlineData("GRANT DELETE ON audit.chain_checkpoint TO zero_app", "table audit.chain_checkpoint：zero_app に DELETE")]
    [InlineData("GRANT UPDATE ON audit.setting_change TO zero_app", "table audit.setting_change：zero_app に UPDATE")]
    [InlineData("GRANT TRUNCATE ON audit.audit_entry TO zero_app", "table audit.audit_entry：zero_app に TRUNCATE")] // 丸ごと消せる（コードレビュー 推奨1）
    [InlineData("GRANT TRIGGER ON audit.audit_entry TO zero_app", "table audit.audit_entry：zero_app に TRIGGER")]
    public async Task Nfr017_1_startup_stops_when_zero_app_can_update_or_delete_an_append_only_audit_table_condition7(string breakIt, string named)
    {
        // #105 の申し送り（db-roles.md 7節）を #86 で見直した：監査ログの表は、起動時の確かめでも UPDATE・DELETE を止める。
        await using var db = await MigratedDatabaseAsync();

        await AsAdminAsync(db, breakIt);

        var message = await AssertStopsAsync(db.ConnectionString, "7：");
        Assert.Contains(named, message, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [InlineData("CREATE")]
    [InlineData("TEMPORARY")]
    public async Task NFR015_2_startup_stops_when_the_app_login_can_create_in_the_database_condition6(string privilege)
    {
        await using var db = await MigratedDatabaseAsync();
        var name = new NpgsqlConnectionStringBuilder(db.AdminConnectionString).Database;

        await AsAdminAsync(db, $"GRANT {privilege} ON DATABASE \"{name}\" TO zero_app");

        var message = await AssertStopsAsync(db.ConnectionString, "6：");
        Assert.Contains(privilege, message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 権限の一覧（テストのコード）がなくても決まる、zero_app にどの表にも与えない権限（ADR-0013「表ごとの権限は…」、
    /// docs/specs/db-roles.md 7節で起動時に確かめると決めたもの）。
    /// </summary>
    [Theory]
    [Trait("Req", "NFR-015-2")]
    [InlineData("GRANT TRUNCATE ON platform.instance TO zero_app", "table platform.instance：zero_app に TRUNCATE")]
    [InlineData("GRANT REFERENCES ON platform.instance TO zero_app", "table platform.instance：zero_app に REFERENCES")]
    [InlineData("GRANT TRIGGER ON platform.instance TO zero_app", "table platform.instance：zero_app に TRIGGER")]
    [InlineData("GRANT MAINTAIN ON platform.instance TO zero_app", "table platform.instance：zero_app に MAINTAIN")]
    [InlineData("GRANT UPDATE (id) ON platform.instance TO zero_app", "column platform.instance.id：zero_app に UPDATE")]
    [InlineData("CREATE SEQUENCE platform.grant_probe; GRANT UPDATE ON SEQUENCE platform.grant_probe TO zero_app", "sequence platform.grant_probe：zero_app に UPDATE")]
    [InlineData("GRANT CREATE ON SCHEMA platform TO zero_app", "schema platform：zero_app に CREATE")]
    [InlineData("CREATE VIEW platform.view_probe WITH (security_invoker = true) AS SELECT id FROM platform.instance; GRANT INSERT ON platform.view_probe TO zero_app", "view platform.view_probe：zero_app に INSERT")] // ビューの書き込み
    [InlineData("CREATE VIEW platform.view_probe WITH (security_invoker = true) AS SELECT id FROM platform.instance; GRANT UPDATE ON platform.view_probe TO zero_app", "view platform.view_probe：zero_app に UPDATE")]
    [InlineData("CREATE VIEW platform.view_probe WITH (security_invoker = true) AS SELECT id FROM platform.instance; GRANT DELETE ON platform.view_probe TO zero_app", "view platform.view_probe：zero_app に DELETE")]
    [InlineData("GRANT USAGE ON SCHEMA public TO zero_app", "schema public：zero_app に USAGE")] // public には何も与えない
    public async Task NFR015_2_startup_stops_when_zero_app_has_a_privilege_no_table_may_have_condition6(string breakIt, string named)
    {
        await using var db = await MigratedDatabaseAsync();

        await AsAdminAsync(db, breakIt);

        var message = await AssertStopsAsync(db.ConnectionString, "6：");
        Assert.Contains(named, message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_startup_does_not_stop_on_select_on_a_view_for_zero_app_condition6()
    {
        await using var db = await MigratedDatabaseAsync();

        // ビューの読み取りは、表の SELECT と同じく権限の一覧と試験で守る（起動時には止めない。docs/specs/db-roles.md 7節）。
        await AsAdminAsync(db, "CREATE VIEW platform.view_probe WITH (security_invoker = true) AS SELECT id FROM platform.instance; ALTER VIEW platform.view_probe OWNER TO zero_owner; GRANT SELECT ON platform.view_probe TO zero_app");

        await DatabaseRoleGuard.EnsureSafeAsync(db.ConnectionString, Ct);
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_startup_stops_when_the_database_is_moved_to_the_app_login_condition4()
    {
        await using var db = await MigratedDatabaseAsync();
        var name = new NpgsqlConnectionStringBuilder(db.AdminConnectionString).Database;

        // 初期化・移行の後に所有者を移す（6.2節の(4)）。pg_auth_members に行が出ない暗黙の所属（P15）も2で当たる。
        await AsAdminAsync(db, $"ALTER DATABASE \"{name}\" OWNER TO zero_app_login");

        var message = await AssertStopsAsync(db.ConnectionString, "4：");
        Assert.Contains("2：", message, StringComparison.Ordinal);
        Assert.Contains("pg_database_owner", message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_startup_does_not_stop_on_a_function_the_owner_creates_after_the_default_revoke()
    {
        await using var db = await MigratedDatabaseAsync();

        // 移行（zero_owner）が作る関数は、Platform の移行の既定の取り消しで PUBLIC の EXECUTE を持たない。
        await using (var owner = new NpgsqlConnection(db.OwnerConnectionString))
        {
            await owner.OpenAsync(Ct);
            await ExecAsync(owner, "CREATE FUNCTION platform.owner_probe() RETURNS int LANGUAGE sql AS 'SELECT 1'");
        }

        await DatabaseRoleGuard.EnsureSafeAsync(db.ConnectionString, Ct);
    }

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [InlineData("ALTER DATABASE \"{0}\" SET zero.tenant_id = '" + FictionalTenant + "'")]
    [InlineData("ALTER ROLE zero_app_login IN DATABASE \"{0}\" SET zero.tenant_id = '" + FictionalTenant + "'")]
    [InlineData("ALTER ROLE ALL IN DATABASE \"{0}\" SET ZERO.TENANT_ID = '" + FictionalTenant + "'")]
    public async Task NFR015_2_startup_stops_when_the_tenant_setting_has_a_default_from_role_or_database(string breakIt)
    {
        await using var db = await MigratedDatabaseAsync();
        var name = new NpgsqlConnectionStringBuilder(db.AdminConnectionString).Database;

        await AsAdminAsync(db, string.Format(System.Globalization.CultureInfo.InvariantCulture, breakIt, name));

        var message = await AssertStopsAsync(db.ConnectionString, "医療機関の設定：");
        Assert.DoesNotContain(FictionalTenant, message, StringComparison.Ordinal); // 値は記録に出さない
    }

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [InlineData("-c zero.tenant_id={0}")]
    [InlineData("-c zero.tenant-id={0}")] // 設定の名前のハイフンは下線に読み替えられる
    public async Task NFR015_2_startup_stops_when_the_tenant_setting_has_a_default_from_the_connection_options(string options)
    {
        await using var db = await MigratedDatabaseAsync();
        var withOptions = new NpgsqlConnectionStringBuilder(db.ConnectionString)
        {
            Options = string.Format(System.Globalization.CultureInfo.InvariantCulture, options, FictionalTenant),
        }.ConnectionString;

        var message = await AssertStopsAsync(withOptions, "医療機関の設定：");
        Assert.DoesNotContain(FictionalTenant, message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_startup_accepts_an_empty_tenant_setting_default()
    {
        await using var db = await MigratedDatabaseAsync();
        var name = new NpgsqlConnectionStringBuilder(db.AdminConnectionString).Database;

        // 空は「医療機関の指定なし」と同じ（ポリシーの NULLIF）。
        await AsAdminAsync(db, $"ALTER DATABASE \"{name}\" SET zero.tenant_id = ''");

        await DatabaseRoleGuard.EnsureSafeAsync(db.ConnectionString, Ct);
    }
}
