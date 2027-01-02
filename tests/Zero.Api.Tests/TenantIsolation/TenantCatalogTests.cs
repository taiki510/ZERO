using Npgsql;
using static Zero.Api.Tests.TenantIsolation.IsolationDb;

namespace Zero.Api.Tests.TenantIsolation;

/// <summary>
/// 設計メモ 7.2節の目録の試験。PostgreSQL のカタログを読み、モジュールのスキーマにあるすべての表に、
/// 医療機関IDの列と行単位のセキュリティが付いていることを確かめる。表を足したチケットが付け忘れると落ちる。
/// </summary>
[TestClass(DisableParallelization = true)] // 1つのアプリ・DBをクラスの試験で共有するので、ほかの試験と重ねない（TestParallelization.cs、#380）
public sealed class TenantCatalogTests(ZeroApiFactory factory) : IClassFixture<ZeroApiFactory>
{
    /// <summary>医療機関で分けない表（schema.table）。足すPRはセキュリティのレビューで理由を確かめる（設計メモ 7.2節）。</summary>
    private static readonly Dictionary<string, string> ExemptTables = new(StringComparer.Ordinal)
    {
        ["platform.instance"] = "システム全体で1行（docs/specs/m2-modules.md 5節）",
        ["platform.environment_event"] = "この DB がどの環境のものかの記録。医療機関の ID も患者の情報も持たない（docs/specs/db-backup-restore.md 5.2、#1643）",
        ["tenancy.tenant"] = "医療機関の台帳そのもの（設計メモ 4.1節）",
        // #1634。所有者の接続の運用者の手順だけが読み書きし、zero_app には何の権限も与えない。失敗した取り込みの医療機関は台帳にない。医療機関のデータは入らない（ID と規則の符号だけ）。
        ["tenancy.import_event"] = "医療機関の取り込みの記録（docs/specs/tenant-import-retry.md 6.1節）",
        // 監査の「医療機関に結びつかない事象」の表は、#86 で名前を決めてここに足す（m2-modules.md 6節）。
    };

    /// <summary>先頭が tenant_id でなくてよい一意制約の列（サーバーが作る uuid の列1つだけのもの）。利用者が値を決める列を入れない。</summary>
    private static readonly HashSet<string> ServerGeneratedUniqueColumns = new(StringComparer.Ordinal) { "id", "entry_id" };

    /// <summary>SECURITY DEFINER にしてよい関数（破棄の関数。実行権限は zero_purge だけ）。M2 時点では空。</summary>
    private static readonly HashSet<string> AllowedSecurityDefiner = new(StringComparer.Ordinal);

    /// <summary>設計メモ 4.2節の式を、PostgreSQL 17 が pg_get_expr で返す形にしたもの（完全一致で比べる。部分一致にしない）。</summary>
    private const string PolicyExpression = "(tenant_id = (NULLIF(current_setting('zero.tenant_id'::text, true), ''::text))::uuid)";

    private const string ModuleTables = """
        SELECT n.nspname || '.' || c.relname
        FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE c.relkind IN ('r', 'p')
          AND n.nspname NOT LIKE 'pg\_%' AND n.nspname NOT IN ('information_schema')
          AND c.relname <> '__ef_migrations_history'
        ORDER BY 1
        """;

    /// <summary>
    /// このDBに効く zero.tenant_id の既定値（ALTER ROLE / DATABASE ... SET）。pg_db_role_setting はサーバー全体で1つの表なので、
    /// 絞らないと、ほかのテストが自分の使い捨てのDBに並行して付けた ALTER DATABASE ... SET まで見えて落ちる（CI の run 46744104791）。
    /// setdatabase が 0（すべてのDB）か、このDBの行だけを見る。ロールは絞らない。setdatabase = 0 のロールの設定を変えるテストは、
    /// 並行させない集まり（ServerWideChanges）に入れる。
    /// </summary>
    private const string TenantDefaultsForThisDatabase = """
        SELECT unnest(setconfig) FROM pg_db_role_setting
        WHERE setdatabase IN (0, (SELECT oid FROM pg_database WHERE datname = current_database()))
          AND EXISTS (SELECT 1 FROM unnest(setconfig) s WHERE s LIKE 'zero.tenant_id%')
        """;

    private static async Task<List<string>> ReadColumnAsync(NpgsqlConnection c, string sql)
    {
        var result = new List<string>();
#pragma warning disable CA2100 // 試験の中だけの補助。呼び出し元が渡すのは、試験のコードの定数か、試験用DBの目録から読んだ表の名前を埋め込んだSQLだけで、外からの入力は入らない
        await using var cmd = new NpgsqlCommand(sql, c);
#pragma warning restore CA2100
        await using var reader = await cmd.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken)) result.Add(reader.GetString(0));
        return result;
    }

    private async Task<(NpgsqlConnection Owner, List<string> Tenant)> OpenAsync()
    {
        var owner = await new IsolationDb(factory).OpenOwnerAsync();
        var all = await ReadColumnAsync(owner, ModuleTables);
        return (owner, all.Where(t => !ExemptTables.ContainsKey(t)).ToList());
    }

    [Fact]
    [Trait("Req", "NFR-015-3")]
    public async Task NFR015_3_tenancy_tenant_registry_has_the_specified_shape_and_is_not_tenant_scoped()
    {
        await using var owner = await new IsolationDb(factory).OpenOwnerAsync();

        var columns = await ReadColumnAsync(owner, """
            SELECT column_name || ':' || data_type || ':' || is_nullable
            FROM information_schema.columns WHERE table_schema = 'tenancy' AND table_name = 'tenant' ORDER BY column_name
            """);
        Assert.Equal(
            ["code:text:NO", "created_at:timestamp with time zone:NO", "display_name:text:NO", "id:uuid:NO", "status:text:NO"],
            columns);
        Assert.Equal(1L, await ScalarAsync(owner, "SELECT count(*) FROM pg_indexes WHERE schemaname='tenancy' AND tablename='tenant' AND indexdef ILIKE '%UNIQUE%(code)%'"));
        Assert.Equal(false, await ScalarAsync(owner, "SELECT relrowsecurity FROM pg_class WHERE oid = 'tenancy.tenant'::regclass"));
    }

    [Fact]
    [Trait("Req", "NFR-015-3")]
    public async Task NFR015_3_every_tenant_scoped_table_has_a_non_null_uuid_tenant_id()
    {
        var (owner, tables) = await OpenAsync();
        await using var _ = owner;

        var missing = new List<string>();
        foreach (var t in tables)
        {
            var ok = await ScalarAsync(owner, """
                SELECT count(*) FROM pg_attribute
                WHERE attrelid = @t::regclass AND attname = 'tenant_id' AND atttypid = 'uuid'::regtype AND attnotnull AND NOT attisdropped
                """, null, ("t", t));
            if ((long)ok! != 1) missing.Add(t);
        }

        Assert.True(missing.Count == 0, "tenant_id uuid NOT NULL がない表：" + string.Join(", ", missing));
    }

    /// <summary>ENABLE・FORCE・ポリシー（許可は1つで4.2節の定義と完全一致）の問題を返す。対象の表がなくても動くよう切り出してある。</summary>
    internal static async Task<List<string>> FindRowSecurityProblemsAsync(NpgsqlConnection owner, IEnumerable<string> tables)
    {
        var problems = new List<string>();
        foreach (var t in tables)
        {
            var flags = await ScalarAsync(owner, "SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = @t::regclass", null, ("t", t));
            if (flags is not true) problems.Add($"{t}: ENABLE と FORCE の両方がない");

            // 許可（PERMISSIVE）のポリシーは1つだけ。さらに絞る RESTRICTIVE は足してよい（設計メモ 4.2節）。
            var policies = await ReadColumnAsync(owner, $"""
                SELECT polname || '|' || polpermissive || '|' || polcmd::text || '|' || polroles::text || '|' ||
                       coalesce(pg_get_expr(polqual, polrelid), '') || '|' || coalesce(pg_get_expr(polwithcheck, polrelid), '')
                FROM pg_policy WHERE polrelid = '{t}'::regclass AND polpermissive
                """);
            if (policies.Count != 1)
            {
                problems.Add($"{t}: 許可のポリシーが {policies.Count} 個（1個だけのはず）");
                continue;
            }

            var expected = $"tenant_isolation|true|*|{{0}}|{PolicyExpression}|{PolicyExpression}";
            if (policies[0] != expected) problems.Add($"{t}: ポリシーが4.2節の定義（TO なし・FOR ALL・式が完全一致）でない：{policies[0]}");
        }

        return problems;
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_the_catalog_query_runs_and_accepts_a_correct_table_and_rejects_a_widened_policy()
    {
        // 医療機関で分ける表がまだ1つもない段階でも、目録の照会そのものが動くことを試験用の表で確かめる。
        // 試験用のスキーマ（isolation_probe）を作るので、他の目録の試験と共有しない、この試験専用の使い捨てのDBで行う。
        await using var ownFactory = new ZeroApiFactory();
        await ((IAsyncLifetime)ownFactory).InitializeAsync();
        await using var owner = await new IsolationDb(ownFactory).OpenOwnerAsync();
        await CreateProbeTableAsync(owner);
        await ExecAsync(owner, "CREATE TABLE isolation_probe.widened (tenant_id uuid NOT NULL)");
        await ExecAsync(owner, "ALTER TABLE isolation_probe.widened ENABLE ROW LEVEL SECURITY");
        await ExecAsync(owner, "ALTER TABLE isolation_probe.widened FORCE ROW LEVEL SECURITY");
        await ExecAsync(owner, "CREATE POLICY tenant_isolation ON isolation_probe.widened USING (tenant_id = NULLIF(current_setting('zero.tenant_id', true), '')::uuid OR true)");

        Assert.Empty(await FindRowSecurityProblemsAsync(owner, ["isolation_probe.record"]));
        var widened = await FindRowSecurityProblemsAsync(owner, ["isolation_probe.widened"]);
        var problem = Assert.Single(widened);
        Assert.Contains("isolation_probe.widened: ポリシーが4.2節の定義", problem); // 検知の理由まで照合する
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_every_tenant_scoped_table_has_enabled_and_forced_row_security_with_exactly_the_tenant_policy()
    {
        var (owner, tables) = await OpenAsync();
        await using var _ = owner;

        var problems = await FindRowSecurityProblemsAsync(owner, tables);

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_unique_indexes_start_with_tenant_id_unless_a_single_server_generated_uuid_column()
    {
        var (owner, tables) = await OpenAsync();
        await using var _ = owner;

        var problems = new List<string>();
        foreach (var t in tables)
        {
            var rows = await ReadColumnAsync(owner, $"""
                SELECT i.indexrelid::regclass::text || '|' || i.indnkeyatts || '|' ||
                       coalesce((SELECT a.attname FROM pg_attribute a WHERE a.attrelid = i.indrelid AND a.attnum = i.indkey[0]), '(式の索引)')
                FROM pg_index i WHERE i.indrelid = '{t}'::regclass AND i.indisunique
                """);
            foreach (var row in rows)
            {
                var p = row.Split('|');
                var single = p[1] == "1";
                if (p[2] == "tenant_id") continue;
                if (single && ServerGeneratedUniqueColumns.Contains(p[2])) continue;
                problems.Add($"{t}: 一意索引 {p[0]} の先頭の列が {p[2]}（tenant_id か、サーバーが作る uuid の列1つだけにする）");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_foreign_keys_between_tenant_tables_include_tenant_id_and_never_cross_schemas()
    {
        var (owner, _) = await OpenAsync();
        await using var _c = owner;

        var rows = await ReadColumnAsync(owner, """
            SELECT conname || '|' || cn.nspname || '|' || fn.nspname || '|' ||
                   (SELECT bool_or(a.attname = 'tenant_id') FROM pg_attribute a WHERE a.attrelid = c.conrelid AND a.attnum = ANY (c.conkey)) || '|' ||
                   (SELECT bool_or(a.attname = 'tenant_id') FROM pg_attribute a WHERE a.attrelid = c.confrelid AND a.attnum = ANY (c.confkey))
            FROM pg_constraint c
            JOIN pg_class cc ON cc.oid = c.conrelid JOIN pg_namespace cn ON cn.oid = cc.relnamespace
            JOIN pg_class fc ON fc.oid = c.confrelid JOIN pg_namespace fn ON fn.oid = fc.relnamespace
            WHERE c.contype = 'f' AND cn.nspname NOT LIKE 'pg\_%' AND cn.nspname <> 'information_schema'
            """);
        var problems = new List<string>();
        foreach (var row in rows)
        {
            var p = row.Split('|');
            if (p[1] != p[2]) problems.Add($"{p[0]}: スキーマをまたぐ外部キー（{p[1]} → {p[2]}。ADR-0016）");
            else if (p[3] != "true" || p[4] != "true") problems.Add($"{p[0]}: tenant_id を含まない外部キー（設計メモ 4.3節）");
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_views_are_security_invoker_and_no_materialized_views_exist()
    {
        await using var owner = await new IsolationDb(factory).OpenOwnerAsync();
        const string schemas = "n.nspname NOT LIKE 'pg\\_%' AND n.nspname NOT IN ('information_schema')";

        var views = await ReadColumnAsync(owner, $"""
            SELECT n.nspname || '.' || c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind = 'v' AND {schemas} AND NOT coalesce('security_invoker=true' = ANY (c.reloptions), false)
            """);
        Assert.True(views.Count == 0, "security_invoker のないビュー：" + string.Join(", ", views));

        var matviews = await ReadColumnAsync(owner, $"""
            SELECT n.nspname || '.' || c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind = 'm' AND {schemas}
            """);
        Assert.Empty(matviews);
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_no_security_definer_function_outside_the_allowed_list_and_no_default_for_the_tenant_setting()
    {
        await using var owner = await new IsolationDb(factory).OpenOwnerAsync();

        var definers = await ReadColumnAsync(owner, """
            SELECT n.nspname || '.' || p.proname FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
            WHERE p.prosecdef AND n.nspname NOT LIKE 'pg\_%' AND n.nspname NOT IN ('information_schema')
            """);
        var notAllowed = definers.Where(d => !AllowedSecurityDefiner.Contains(d)).ToList();
        Assert.True(notAllowed.Count == 0, "許可されていない SECURITY DEFINER の関数：" + string.Join(", ", notAllowed));

        // zero.tenant_id の既定値を与える設定（ALTER ROLE / DATABASE ... SET、関数の SET 句）がない。
        var defaults = await ReadColumnAsync(owner, TenantDefaultsForThisDatabase);
        Assert.Empty(defaults);
        var inFunctions = await ReadColumnAsync(owner, "SELECT p.proname FROM pg_proc p WHERE EXISTS (SELECT 1 FROM unnest(coalesce(p.proconfig, '{}')) s WHERE s LIKE 'zero.tenant_id%')");
        Assert.Empty(inFunctions);
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_the_tenant_default_check_still_sees_settings_on_this_database_and_on_all_databases()
    {
        // 上の試験の絞り込み（このDBとすべてのDB）が、このDBの設定まで落としていないことを確かめる。ALTER DATABASE/ROLE ... SET は
        // トランザクションの中で取り消せるので、ほかの接続には見えないまま戻す（クラスで共有するDBに残さない）。
        await using var admin = new NpgsqlConnection(factory.Database.AdminConnectionString);
        await admin.OpenAsync(TestContext.Current.CancellationToken);
        var name = (string)(await ScalarAsync(admin, "SELECT quote_ident(current_database())"))!;
        await using var tx = await admin.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await ExecAsync(admin, $"ALTER DATABASE {name} SET zero.tenant_id = '{TenantA}'", tx);
        await ExecAsync(admin, $"ALTER ROLE {AppLogin} IN DATABASE {name} SET zero.tenant_id = '{TenantB}'", tx);
        await ExecAsync(admin, $"ALTER ROLE {Owner} SET zero.tenant_id = '{TenantA}'", tx);

        var found = await ReadColumnAsync(admin, TenantDefaultsForThisDatabase);

        await tx.RollbackAsync(TestContext.Current.CancellationToken);
        Assert.Equal(3, found.Count);
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_every_tenant_scoped_table_returns_no_rows_to_the_app_login_when_the_tenant_is_unset()
    {
        // 設計メモ 7.1節：目録で見つけた表すべてについて、未設定・空文字の接続で1行も返らない。
        // 注意：試験のDBは移行直後で表が空なので、この試験だけでは行単位のセキュリティの有無は分からない（照会が通ることと、
        // 行が入った後の退行を見るもの）。空の表での保証は、ポリシーの完全一致を見る目録の試験が担う。
        var db = new IsolationDb(factory);
        var (owner, tables) = await OpenAsync();
        await using var _ = owner;
        await using var app = await db.OpenAppAsync();

        foreach (var t in tables)
        {
            foreach (var setting in new string?[] { null, "" })
            {
                await using var tx = await BeginForAsync(app, setting);
                Assert.True(0L == (long)(await ScalarAsync(app, $"SELECT count(*) FROM {t}", tx))!, $"{t}: 未設定（{setting ?? "null"}）で行が見える");
            }
        }
    }
}
