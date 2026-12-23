using Microsoft.Extensions.Configuration;
using Npgsql;
using Zero.Api;
using static Zero.Api.Tests.TenantIsolation.DatabasePrivilegeAudit;
using static Zero.Api.Tests.TenantIsolation.IsolationDb;

namespace Zero.Api.Tests.TenantIsolation;

/// <summary>
/// 権限の一覧の完全一致などの試験（#113、docs/specs/db-roles.md 6.2節・8節 T-02c）の、移行を当てた今のDBに対する部分。
/// 実装（DatabasePrivilegeRules）がなくても動く：一覧 <see cref="DatabasePrivilegeManifest"/> はテストのコードにある。
/// 調べ方は <see cref="DatabasePrivilegeAudit"/>。正しい状態で空になることと、わざと崩した状態で当たることの両方を確かめる。
/// </summary>
[TestClass(DisableParallelization = true)] // 1つのアプリ・DBをクラスの試験で共有するので、ほかの試験と重ねない（TestParallelization.cs、#380）
public sealed class DatabasePrivilegeTests(ZeroApiFactory factory) : IClassFixture<ZeroApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>管理用の接続でカタログを読む（アプリを起動して移行を当ててから）。</summary>
    private async Task<NpgsqlConnection> OpenCatalogAsync()
    {
        using var client = factory.CreateClient(); // アプリを起動する（移行は当て済み）
        var connection = new NpgsqlConnection(factory.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        return connection;
    }

    // ---- 今の状態が一覧に適合する ------------------------------------------------------------------

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_app_roles_have_no_dangerous_attribute_and_only_the_decided_membership()
    {
        await using var c = await OpenCatalogAsync();
        Assert.Empty(await RoleViolationsAsync(c));
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_schemas_and_objects_are_owned_by_zero_owner_and_app_roles_own_nothing()
    {
        await using var c = await OpenCatalogAsync();
        Assert.Empty(await OwnershipViolationsAsync(c));
    }

    [Fact]
    [Trait("Req", "NFR-017-1")]
    [Trait("Req2", "NFR-023-1")]
    [Trait("Req3", "NFR-034-2")]
    public async Task NFR017_1_table_privileges_match_the_manifest_exactly_for_app_login_and_public()
    {
        await using var c = await OpenCatalogAsync();
        Assert.Empty(await TablePrivilegeViolationsAsync(c, DatabasePrivilegeManifest.Tables));
    }

    [Fact]
    [Trait("Req", "NFR-017-1")]
    [Trait("Req2", "NFR-023-1")]
    public async Task NFR017_1_no_column_level_privilege_exists_and_column_results_agree_with_table_results()
    {
        await using var c = await OpenCatalogAsync();
        Assert.Empty(await ColumnPrivilegeViolationsAsync(c));
    }

    [Fact]
    [Trait("Req", "NFR-017-1")]
    public async Task NFR017_1_sequences_schemas_and_function_execute_match_the_manifest()
    {
        await using var c = await OpenCatalogAsync();
        Assert.Empty(await SequenceSchemaFunctionViolationsAsync(c));
    }

    [Fact]
    [Trait("Req", "NFR-017-1")]
    [Trait("Req2", "NFR-023-1")]
    public async Task NFR017_1_views_use_security_invoker_and_have_no_write_privilege()
    {
        await using var c = await OpenCatalogAsync();
        Assert.Empty(await ViewViolationsAsync(c));
    }

    [Fact]
    [Trait("Req", "NFR-063-2")]
    public async Task NFR063_2_security_definer_functions_are_only_the_listed_ones_with_pg_temp_last_and_zero_app_cannot_run_them()
    {
        await using var c = await OpenCatalogAsync();
        Assert.Empty(await SecurityDefinerViolationsAsync(c));
    }

    [Fact]
    [Trait("Req", "NFR-017-1")]
    public async Task NFR017_1_the_manifest_characters_satisfy_the_rules_and_foreign_keys_on_the_real_schema()
    {
        await using var c = await OpenCatalogAsync();
        var characters = CharactersOf(DatabasePrivilegeManifest.Tables);
        Assert.Empty(await RuleViolationsAsync(c, characters));
        Assert.Empty(await ForeignKeyViolationsAsync(c, characters));
    }

    // ---- 調べ方が空振りしていない（わざと崩すと当たる）--------------------------------------------------

    /// <summary>使い捨てのDBを作って移行し、管理用の接続を返す。崩す操作はこのDBの中だけ（ロールの属性・所属には触らない）。</summary>
    private static async Task<(TestDatabase Db, NpgsqlConnection Admin)> BrokenDatabaseAsync(string breakIt)
    {
        var db = new TestDatabase();
        await db.CreateAsync();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:ZeroMigration"] = db.OwnerConnectionString })
            .Build();
        await DatabaseMigrator.MigrateAllAsync(configuration, Ct);
        var admin = new NpgsqlConnection(db.AdminConnectionString);
        await admin.OpenAsync(Ct);
        await ExecAsync(admin, breakIt);
        return (db, admin);
    }

    [Theory]
    [Trait("Req", "NFR-017-1")]
    [InlineData("CREATE TABLE platform.unlisted_probe (id int); ALTER TABLE platform.unlisted_probe OWNER TO zero_owner", "platform.unlisted_probe：権限の一覧にない表")]
    [InlineData("GRANT DELETE ON platform.instance TO zero_app", "platform.instance：zero_app の DELETE が ある（与えすぎ）")]
    [InlineData("GRANT TRUNCATE ON tenancy.tenant TO zero_app", "tenancy.tenant：zero_app の TRUNCATE が ある（与えすぎ）")]
    [InlineData("REVOKE SELECT ON platform.instance FROM zero_app", "platform.instance：zero_app の SELECT が ない（足りない）")]
    [InlineData("GRANT SELECT ON tenancy.tenant TO PUBLIC", "tenancy.tenant：public の SELECT が ある（与えすぎ）")]
    [InlineData("GRANT UPDATE ON platform.instance TO zero_app_login", "platform.instance：zero_app_login の UPDATE が ある（与えすぎ）")]
    [InlineData("GRANT SELECT ON platform.__ef_migrations_history TO zero_app", "platform.__ef_migrations_history：zero_app の SELECT が ある（与えすぎ）")]
    public async Task NFR017_1_table_privilege_check_catches_an_unlisted_table_a_surplus_or_a_missing_privilege(string breakIt, string expected)
    {
        var (db, admin) = await BrokenDatabaseAsync(breakIt);
        await using (db)
        await using (admin)
        {
            Assert.Contains(expected, await TablePrivilegeViolationsAsync(admin, DatabasePrivilegeManifest.Tables));
        }
    }

    [Fact]
    [Trait("Req", "NFR-017-1")]
    public async Task NFR017_1_table_privilege_check_catches_a_table_in_the_manifest_that_does_not_exist()
    {
        var (db, admin) = await BrokenDatabaseAsync("DROP TABLE platform.instance");
        await using (db)
        await using (admin)
        {
            Assert.Contains("platform.instance：一覧にあるが、DBにない表", await TablePrivilegeViolationsAsync(admin, DatabasePrivilegeManifest.Tables));
        }
    }

    [Theory]
    [Trait("Req", "NFR-017-1")]
    [InlineData("GRANT UPDATE (id) ON platform.instance TO zero_app", "列単位の付与（UPDATE）が zero_app にある")]
    [InlineData("GRANT SELECT (id) ON platform.instance TO PUBLIC", "列単位の付与（SELECT）が PUBLIC にある")]
    [InlineData("GRANT INSERT (action) ON access.auth_event TO zero_app_login", "列単位の付与（INSERT）が zero_app_login にある")]
    public async Task NFR017_1_column_privilege_check_catches_a_column_level_grant(string breakIt, string expected)
    {
        var (db, admin) = await BrokenDatabaseAsync(breakIt);
        await using (db)
        await using (admin)
        {
            Assert.Contains(await ColumnPrivilegeViolationsAsync(admin), x => x.Contains(expected, StringComparison.Ordinal));
        }
    }

    [Theory]
    [Trait("Req", "NFR-017-1")]
    [InlineData("CREATE SEQUENCE platform.seq_probe; ALTER SEQUENCE platform.seq_probe OWNER TO zero_owner; GRANT USAGE ON SEQUENCE platform.seq_probe TO zero_app", "順序 platform.seq_probe：zero_app に USAGE がある")]
    [InlineData("CREATE SEQUENCE platform.seq_probe; ALTER SEQUENCE platform.seq_probe OWNER TO zero_owner; GRANT UPDATE ON SEQUENCE platform.seq_probe TO PUBLIC", "順序 platform.seq_probe：public に UPDATE がある")]
    [InlineData("GRANT CREATE ON SCHEMA platform TO zero_app", "スキーマ platform：zero_app に CREATE がある")]
    [InlineData("GRANT USAGE ON SCHEMA public TO zero_app", "スキーマ public：zero_app の USAGE が ある（期待は ない）")]
    [InlineData("REVOKE USAGE ON SCHEMA tenancy FROM zero_app", "スキーマ tenancy：zero_app の USAGE が ない（期待は ある）")]
    [InlineData("GRANT USAGE ON SCHEMA access TO PUBLIC", "スキーマ access：public の USAGE が ある（期待は ない）")]
    [InlineData("CREATE FUNCTION platform.fn_probe() RETURNS int LANGUAGE sql AS 'SELECT 1'; ALTER FUNCTION platform.fn_probe() OWNER TO zero_owner", "関数 platform.fn_probe()：public の EXECUTE が ある（与えすぎ）")]
    public async Task NFR017_1_sequence_schema_and_function_check_catches_a_surplus_or_a_missing_privilege(string breakIt, string expected)
    {
        var (db, admin) = await BrokenDatabaseAsync(breakIt);
        await using (db)
        await using (admin)
        {
            Assert.Contains(await SequenceSchemaFunctionViolationsAsync(admin), x => x.Contains(expected, StringComparison.Ordinal));
        }
    }

    [Theory]
    [Trait("Req", "NFR-017-1")]
    [Trait("Req2", "NFR-023-1")]
    [InlineData("CREATE VIEW platform.view_probe AS SELECT id FROM platform.instance; ALTER VIEW platform.view_probe OWNER TO zero_owner", "view platform.view_probe：security_invoker = true がない")]
    [InlineData("CREATE VIEW platform.view_probe WITH (security_invoker = true) AS SELECT id FROM platform.instance; ALTER VIEW platform.view_probe OWNER TO zero_owner; GRANT INSERT ON platform.view_probe TO zero_app", "view platform.view_probe：zero_app に INSERT がある")]
    [InlineData("CREATE VIEW platform.view_probe WITH (security_invoker = true) AS SELECT id FROM platform.instance; ALTER VIEW platform.view_probe OWNER TO zero_owner; GRANT DELETE ON platform.view_probe TO PUBLIC", "view platform.view_probe：public に DELETE がある")]
    public async Task NFR017_1_view_check_catches_a_view_without_security_invoker_or_with_a_write_privilege(string breakIt, string expected)
    {
        var (db, admin) = await BrokenDatabaseAsync(breakIt);
        await using (db)
        await using (admin)
        {
            Assert.Contains(expected, await ViewViolationsAsync(admin));
        }
    }

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [InlineData("ALTER TABLE tenancy.tenant OWNER TO zero_app", "relation tenancy.tenant の所有者が zero_app")]
    [InlineData("ALTER SCHEMA access OWNER TO zero_app_login", "schema access の所有者が zero_app_login")]
    [InlineData("CREATE FUNCTION platform.fn_probe() RETURNS int LANGUAGE sql AS 'SELECT 1'", "function platform.fn_probe の所有者が")]
    [InlineData("CREATE TYPE platform.type_probe AS ENUM ('a'); ALTER TYPE platform.type_probe OWNER TO zero_app", "type platform.type_probe の所有者が zero_app")]
    public async Task NFR015_2_ownership_check_catches_an_object_not_owned_by_zero_owner(string breakIt, string expected)
    {
        var (db, admin) = await BrokenDatabaseAsync(breakIt);
        await using (db)
        await using (admin)
        {
            Assert.Contains(await OwnershipViolationsAsync(admin), x => x.Contains(expected, StringComparison.Ordinal));
        }
    }

    [Theory]
    [Trait("Req", "NFR-063-2")]
    [InlineData("CREATE FUNCTION platform.purge_probe() RETURNS int LANGUAGE sql SECURITY DEFINER AS 'SELECT 1'", "関数 platform.purge_probe：一覧にない SECURITY DEFINER")]
    [InlineData("CREATE FUNCTION platform.purge_probe() RETURNS int LANGUAGE sql SECURITY DEFINER AS 'SELECT 1'", "関数 platform.purge_probe：search_path の最後が pg_temp でない")]
    [InlineData("CREATE FUNCTION platform.purge_probe() RETURNS int LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, platform AS 'SELECT 1'", "関数 platform.purge_probe：search_path の最後が pg_temp でない")]
    [InlineData("CREATE FUNCTION platform.purge_probe() RETURNS int LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, platform, pg_temp AS 'SELECT 1'; GRANT EXECUTE ON FUNCTION platform.purge_probe() TO zero_app", "zero_app が SECURITY DEFINER の関数を実行できる")]
    public async Task NFR063_2_security_definer_check_catches_an_unlisted_function_a_bad_search_path_or_an_app_grant(string breakIt, string expected)
    {
        var (db, admin) = await BrokenDatabaseAsync(breakIt);
        await using (db)
        await using (admin)
        {
            Assert.Contains(await SecurityDefinerViolationsAsync(admin), x => x.Contains(expected, StringComparison.Ordinal));
        }
    }

    [Theory]
    [Trait("Req", "NFR-017-1")]
    [Trait("Req2", "NFR-023-1")]
    [Trait("Req3", "NFR-034-2")]
    [InlineData("GRANT UPDATE ON platform.instance TO zero_app", "audit", "platform.instance：zero_app に、監査ログ・確定版の表に与えない権限 UPDATE がある")]
    [InlineData("GRANT DELETE ON platform.instance TO zero_app", "finalized", "platform.instance：zero_app に、監査ログ・確定版の表に与えない権限 DELETE がある")]
    [InlineData("GRANT DELETE ON tenancy.tenant TO zero_app", "retention", "tenancy.tenant：zero_app に、保存期間のある表に与えない権限 DELETE がある")]
    [InlineData("GRANT TRUNCATE ON tenancy.tenant TO zero_app", "retention", "tenancy.tenant：zero_app に、どの表にも与えない権限 TRUNCATE がある")]
    [InlineData("GRANT SELECT ON access.__ef_migrations_history TO zero_app", "audit", "access.__ef_migrations_history：zero_app に SELECT がある（移行の履歴表には何も与えない）")]
    // 列単位の付与（#152）。表単位の has_table_privilege だけでは見落とす。
    [InlineData("GRANT UPDATE (action) ON audit.audit_entry TO zero_app", "audit", "audit.audit_entry：zero_app に、監査ログ・確定版の表に与えない権限 UPDATE がある")]
    [InlineData("GRANT UPDATE (entry_hash) ON audit.chain_checkpoint TO zero_app_login", "audit", "audit.chain_checkpoint：zero_app_login に、監査ログ・確定版の表に与えない権限 UPDATE がある")]
    [InlineData("GRANT UPDATE (action) ON audit.audit_entry TO PUBLIC", "audit", "audit.audit_entry：public に、監査ログ・確定版の表に与えない権限 UPDATE がある")]
    [InlineData("GRANT REFERENCES (id) ON platform.instance TO zero_app", "audit", "platform.instance：zero_app に、どの表にも与えない権限 REFERENCES がある")]
    [InlineData("GRANT INSERT (migration_id) ON access.__ef_migrations_history TO zero_app", "audit", "access.__ef_migrations_history：zero_app に INSERT がある（移行の履歴表には何も与えない）")]
    [InlineData("GRANT SELECT (migration_id) ON access.__ef_migrations_history TO PUBLIC", "audit", "access.__ef_migrations_history：public に SELECT がある（移行の履歴表には何も与えない）")]
    public async Task NFR017_1_rule_check_catches_a_forbidden_privilege_for_each_character(string breakIt, string character, string expected)
    {
        var table = expected[..expected.IndexOf('：', StringComparison.Ordinal)];
        var (db, admin) = await BrokenDatabaseAsync(breakIt);
        await using (db)
        await using (admin)
        {
            var characters = new Dictionary<string, string[]> { [table] = [character] };
            Assert.Contains(expected, await RuleViolationsAsync(admin, characters));
        }
    }

    [Fact]
    [Trait("Req", "NFR-017-1")]
    public async Task NFR017_1_rule_check_reports_a_character_name_the_rules_do_not_know()
    {
        // 崩さない正しいDB。性格の名前を書き損じると（audt）、与えない権限が分からないので違反にする（閉じた側に倒す）。
        var (db, admin) = await BrokenDatabaseAsync("SELECT 1");
        await using (db)
        await using (admin)
        {
            var characters = new Dictionary<string, string[]> { ["access.session"] = ["audt"] };
            var found = await RuleViolationsAsync(admin, characters);
            Assert.Equal(["access.session：規則にない性格 audt"], found);
        }
    }

    [Fact]
    [Trait("Req", "NFR-017-1")]
    public async Task NFR017_1_rule_check_stacks_the_prohibitions_of_every_character_of_one_table()
    {
        var (db, admin) = await BrokenDatabaseAsync("GRANT DELETE ON access.session TO zero_app");
        await using (db)
        await using (admin)
        {
            // access.session は UPDATE を持つ。監査ログと保存期間ありを重ねると、UPDATE と DELETE の両方が当たる。
            var characters = new Dictionary<string, string[]> { ["access.session"] = [DatabasePrivilegeManifest.Audit, DatabasePrivilegeManifest.Retention] };
            var found = await RuleViolationsAsync(admin, characters);
            Assert.Contains("access.session：zero_app に、監査ログ・確定版の表に与えない権限 UPDATE がある", found);
            Assert.Contains("access.session：zero_app に、保存期間のある表に与えない権限 DELETE がある", found);
        }
    }

    [Theory]
    [Trait("Req", "NFR-017-1")]
    [Trait("Req2", "NFR-023-1")]
    [Trait("Req3", "NFR-034-2")]
    [InlineData("CASCADE", "c")]
    [InlineData("SET NULL", "n")]
    [InlineData("SET DEFAULT", "d")]
    public async Task NFR023_1_foreign_key_check_catches_cascade_set_null_and_set_default_on_a_table_with_a_character(string action, string code)
    {
        var sql = $"""
            CREATE TABLE platform.fk_parent (id int PRIMARY KEY DEFAULT 1);
            CREATE TABLE platform.fk_child (id int PRIMARY KEY, parent_id int DEFAULT 1 REFERENCES platform.fk_parent (id) ON DELETE {action});
            """;
        var (db, admin) = await BrokenDatabaseAsync(sql);
        await using (db)
        await using (admin)
        {
            // 子が確定版：その表から出る参照。
            var asChild = await ForeignKeyViolationsAsync(admin, new Dictionary<string, string[]> { ["platform.fk_child"] = [DatabasePrivilegeManifest.Finalized] });
            Assert.Contains(asChild, x => x.Contains($"ON DELETE が {code}", StringComparison.Ordinal));
            // 親が保存期間あり：その表を指す参照。
            var asParent = await ForeignKeyViolationsAsync(admin, new Dictionary<string, string[]> { ["platform.fk_parent"] = [DatabasePrivilegeManifest.Retention] });
            Assert.Contains(asParent, x => x.Contains($"ON DELETE が {code}", StringComparison.Ordinal));
            // 性格のない表どうしなら、連鎖でもよい（その他の表の外部キーは縛らない）。
            Assert.Empty(await ForeignKeyViolationsAsync(admin, new Dictionary<string, string[]>()));
        }
    }

    [Theory]
    [Trait("Req", "NFR-023-1")]
    [InlineData("NO ACTION")]
    [InlineData("RESTRICT")]
    public async Task NFR023_1_foreign_key_check_accepts_no_action_and_restrict(string action)
    {
        var sql = $"""
            CREATE TABLE platform.fk_parent (id int PRIMARY KEY);
            CREATE TABLE platform.fk_child (id int PRIMARY KEY, parent_id int REFERENCES platform.fk_parent (id) ON DELETE {action} ON UPDATE {action});
            """;
        var (db, admin) = await BrokenDatabaseAsync(sql);
        await using (db)
        await using (admin)
        {
            var characters = new Dictionary<string, string[]> { ["platform.fk_child"] = [DatabasePrivilegeManifest.Audit] };
            Assert.Empty(await ForeignKeyViolationsAsync(admin, characters));
        }
    }

    [Fact]
    [Trait("Req", "NFR-023-1")]
    public async Task NFR023_1_foreign_key_check_catches_cascade_on_update()
    {
        var sql = """
            CREATE TABLE platform.fk_parent (id int PRIMARY KEY);
            CREATE TABLE platform.fk_child (id int PRIMARY KEY, parent_id int REFERENCES platform.fk_parent (id) ON UPDATE CASCADE);
            """;
        var (db, admin) = await BrokenDatabaseAsync(sql);
        await using (db)
        await using (admin)
        {
            var characters = new Dictionary<string, string[]> { ["platform.fk_child"] = [DatabasePrivilegeManifest.Finalized] };
            Assert.Contains(await ForeignKeyViolationsAsync(admin, characters), x => x.Contains("ON UPDATE が c", StringComparison.Ordinal));
        }
    }

    // ---- 実際の拒否（実行用の接続）----------------------------------------------------------------------

    [Theory]
    [Trait("Req", "NFR-017-1")]
    [Trait("Req2", "NFR-015-2")]
    [InlineData("UPDATE platform.instance SET id = id")]
    [InlineData("DELETE FROM platform.instance")]
    [InlineData("DELETE FROM tenancy.tenant")]
    [InlineData("TRUNCATE platform.instance")]
    [InlineData("DROP TABLE platform.instance")]
    [InlineData("SELECT * FROM platform.__ef_migrations_history")]
    [InlineData("CREATE TABLE platform.deny_probe (id int)")]
    [InlineData("CREATE TEMPORARY TABLE deny_probe (id int)")]
    [InlineData("CREATE SCHEMA deny_probe")]
    [InlineData("ALTER TABLE platform.instance DISABLE TRIGGER ALL")]
    [InlineData("SET ROLE zero_owner")]
    [InlineData("SET ROLE zero_app")]
    [InlineData("SET session_replication_role = replica")]
    [InlineData("GRANT SELECT ON platform.__ef_migrations_history TO PUBLIC")]
    [InlineData("GRANT USAGE ON SCHEMA public TO PUBLIC")]
    public async Task NFR017_1_app_login_is_refused_with_insufficient_privilege(string sql)
    {
        await using var app = await new IsolationDb(factory).OpenAppAsync();

        var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(app, sql));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
    }

    [Fact]
    [Trait("Req", "NFR-017-1")]
    public async Task NFR017_1_a_grant_by_app_login_on_a_table_it_can_read_changes_nothing()
    {
        var db = new IsolationDb(factory);
        await using (var app = await db.OpenAppAsync())
        {
            // 付与の権限（GRANT OPTION）がなければ、実装によって誤りか警告になる。誤りなら 42501。どちらでも権限は増えない。
            var ex = await Record.ExceptionAsync(() => ExecAsync(app, "GRANT SELECT ON platform.instance TO PUBLIC"));
            if (ex is not null) Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, Assert.IsType<PostgresException>(ex).SqlState);
        }

        await using var owner = await db.OpenOwnerAsync();
        Assert.Equal(false, await ScalarAsync(owner, "SELECT has_table_privilege('public', 'platform.instance', 'SELECT')"));
    }
}
