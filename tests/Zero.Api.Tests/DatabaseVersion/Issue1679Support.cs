using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Zero.Api.Tests.DatabaseVersion;

// アプリの起動と運用者のコマンドで、DB の版（移行の履歴）を照らして合わなければ止める（#1679、docs/specs/upgrade-and-rollback.md 3.3・10.1 の UP-04）の受入テストの共通部分。
// 実装より先に、実装者とは別に qa が書いた。まだない型は使わず、アプリの起動・運用者のコマンドの入口（OperatorCommands.TryRunAsync）・DB だけを通して確かめる。
// 設計メモになくてここで置いた前提：(1) 食い違いが2つ以上あるときは、全部のモジュールと移行の名前を出す（「出た名前を見て」直し方を決めるため。3.3）。
// (2) 断った運用者のコマンドは終了コード1で終わり、理由は標準エラーか標準出力に出す（今あるほかの断りと同じ）。
// 架空のデータだけを使う。

/// <summary>DB の版の食い違い1つ。<paramref name="Names"/> は理由に出るはずの名前（スキーマと、分かるなら移行）。</summary>
internal sealed record Mismatch(string Title, string[] Names, string Break, string Repair)
{
    /// <summary>新しい版のアプリが当てたはずの、この版が知らない移行（架空の名前）。</summary>
    public const string FutureMigration = "20991231010000_KakuuFutureChange";

    /// <summary>この版が知らないモジュールのスキーマ（架空の名前）。</summary>
    public const string FutureSchema = "kakuu_future";

    /// <summary>自分の移行が履歴に足りない。</summary>
    public static Mismatch Missing(AppliedMigration applied) => new(
        $"{applied.Schema} の移行 {applied.Id} が足りない", [applied.Schema, applied.Id],
        $"DELETE FROM {applied.Schema}.__ef_migrations_history WHERE migration_id = '{applied.Id}'",
        $"INSERT INTO {applied.Schema}.__ef_migrations_history (migration_id, product_version) VALUES ('{applied.Id}', '{applied.ProductVersion}')");

    /// <summary>知っているモジュールの履歴に、知らない移行がある。</summary>
    public static Mismatch Unknown(string schema, string migration = FutureMigration) => new(
        $"{schema} に知らない移行 {migration} がある", [schema, migration],
        $"INSERT INTO {schema}.__ef_migrations_history (migration_id, product_version) VALUES ('{migration}', '10.0.0')",
        $"DELETE FROM {schema}.__ef_migrations_history WHERE migration_id = '{migration}'");

    /// <summary>知らないモジュールのスキーマと履歴の表だけが増えた。実行用の利用者には何の権限もない（今のアプリからは、カタログでしか見えない）。</summary>
    public static Mismatch UnknownModule(string schema = FutureSchema) => new(
        $"知らないスキーマ {schema} に履歴の表がある", [schema],
        $"""
         CREATE SCHEMA {schema} AUTHORIZATION zero_owner;
         CREATE TABLE {schema}.__ef_migrations_history (migration_id character varying(150) PRIMARY KEY, product_version character varying(32) NOT NULL);
         ALTER TABLE {schema}.__ef_migrations_history OWNER TO zero_owner;
         INSERT INTO {schema}.__ef_migrations_history VALUES ('{FutureMigration}', '10.0.0');
         """,
        $"DROP SCHEMA {schema} CASCADE");

    /// <summary>履歴の表がない。</summary>
    public static Mismatch NoTable(string schema) => new(
        $"{schema} の履歴の表がない", [schema],
        $"ALTER TABLE {schema}.__ef_migrations_history RENAME TO zz_test_history",
        $"ALTER TABLE {schema}.zz_test_history RENAME TO __ef_migrations_history");

    /// <summary>
    /// 履歴の表が読めない（42501）。運用者のコマンドがどの接続で照らしても読めないよう、実行用の役割と所有者の両方から外す
    /// （起動だけを見る試験は、実行用の役割からだけ外す <see cref="UnreadableByApp"/> を使う）。
    /// </summary>
    public static Mismatch Unreadable(string schema) => new(
        $"{schema} の履歴の表が読めない", [schema],
        $"REVOKE SELECT ON {schema}.__ef_migrations_history FROM zero_app, zero_owner",
        $"GRANT SELECT ON {schema}.__ef_migrations_history TO zero_app, zero_owner");

    public static Mismatch UnreadableByApp(string schema) => new(
        $"{schema} の履歴の表を実行用の利用者が読めない", [schema],
        $"REVOKE SELECT ON {schema}.__ef_migrations_history FROM zero_app",
        $"GRANT SELECT ON {schema}.__ef_migrations_history TO zero_app");
}

/// <summary>当たっている移行の1行。</summary>
internal sealed record AppliedMigration(string Schema, string Id, string ProductVersion);

/// <summary>移行を当て終えた使い捨ての DB と、それにつないだアプリ・運用者のコマンド。</summary>
internal sealed class VersionedSite : IAsyncDisposable
{
    /// <summary>移行で作るモジュールのスキーマ。DB にある履歴の表と同じであることを <see cref="Issue1679CoverageTests"/> が確かめる。</summary>
    public static readonly string[] Modules =
        ["platform", "audit", "tenancy", "access", "patients", "reception", "records", "orders", "documents", "billing_link", "care"];

    private VersionedSite(ZeroApiFactory root) => Root = root;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ZeroApiFactory Root { get; }

    public TestDatabase Database => Root.Database;

    public static async Task<VersionedSite> CreateAsync()
    {
        var root = new ZeroApiFactory();
        await root.InitializeAsync();
        return new VersionedSite(root);
    }

    public ValueTask DisposeAsync() => Root.DisposeAsync();

    // ---- アプリの起動 ----

    /// <summary>今の DB のまま、アプリを新しく起動する。止まればその例外、起動して応答すれば null。</summary>
    public async Task<Exception?> StartAsync(bool migrateOnStartup = false, string environment = "Testing")
    {
        NpgsqlConnection.ClearPool(new NpgsqlConnection(Database.ConnectionString));
        await using var app = Root.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("Database:MigrateOnStartup", migrateOnStartup ? "true" : "false");
            // 手元の compose と本番では、実行用の起動に移行用・管理用の接続文字列を渡さない（渡すと別の確かめで止まる）
            if (environment == "LocalCompose") builder.UseSetting("ConnectionStrings:ZeroMigration", "");
        });
        try
        {
            using var client = app.CreateClient();
            using var response = await client.GetAsync(new Uri("/healthz", UriKind.Relative), Ct);
            response.EnsureSuccessStatusCode();
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ex;
        }
    }

    public async Task AssertStartsAsync(string because)
    {
        var failure = await StartAsync();
        Assert.True(failure is null, $"{because}：起動できるはずが止まった。{(failure is null ? "" : MessagesOf(failure))}");
    }

    public async Task AssertRefusesToStartAsync(params Mismatch[] mismatches) => AssertRefusal(await StartAsync(), mismatches);

    /// <summary>起動が止まり、その理由が版の食い違いで、食い違ったモジュールと移行の名前だけが出ていること。</summary>
    public static void AssertRefusal(Exception? failure, params Mismatch[] mismatches)
    {
        var titles = string.Join("、", mismatches.Select(m => m.Title));
        Assert.True(failure is not null, $"{titles}：止まるはずが、起動して応答した");
        var message = MessagesOf(failure);
        Assert.DoesNotContain("実行用のDB利用者（ConnectionStrings:Zero）が ADR-0013 の条件に合わない", message, StringComparison.Ordinal); // 別の確かめで止まったのではない
        AssertNames(message, mismatches);
    }

    /// <summary>食い違いの名前が全部出て、接続の資格情報が出ないこと。</summary>
    public static void AssertNames(string message, params Mismatch[] mismatches)
    {
        foreach (var mismatch in mismatches)
        {
            foreach (var name in mismatch.Names)
                Assert.True(Regex.IsMatch(message, $"(?<![A-Za-z0-9_]){Regex.Escape(name)}(?![A-Za-z0-9])"), $"{mismatch.Title}：理由に {name} がない：{message}");
        }

        foreach (var secret in new[] { TestDatabase.AppPassword, TestDatabase.OwnerPassword, "Password=" })
            Assert.DoesNotContain(secret, message, StringComparison.OrdinalIgnoreCase);
    }

    public static string MessagesOf(Exception ex)
    {
        var messages = new List<string>();
        for (Exception? e = ex; e is not null; e = e.InnerException) messages.Add(e.Message);
        return string.Join("\n", messages);
    }

    // ---- 運用者のコマンド ----

    /// <summary>運用者のコマンドを呼ぶ。コマンドとして認識されなければ（通常の起動に回れば）落とす。</summary>
    public async Task<(int Exit, string Output)> RunAsync(string input, params string[] args)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Zero"] = Database.ConnectionString, ["ConnectionStrings:ZeroMigration"] = Database.OwnerConnectionString,
        }).Build();
        var output = new StringWriter();
        var exit = await OperatorCommands.TryRunAsync(args, configuration, TestHostEnvironment.Testing, new StringReader(input), output, Ct);
        Assert.True(exit.HasValue, $"運用者のコマンド {args[0]} が認識されない（通常の起動に回った）");
        return (exit.Value, output.ToString());
    }

    public async Task RunOkAsync(string input, params string[] args)
    {
        var (exit, output) = await RunAsync(input, args);
        Assert.True(exit == 0, $"{args[0]} が {exit} で終わった：{output}");
    }

    // ---- DB（管理用の接続。権限と行単位のセキュリティを越える） ----

    public async Task ExecAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>崩す・直すの1つの文が、狙った1行か1つの表に当たったこと（空振りしないこと）も確かめる。</summary>
    public async Task BreakAsync(Mismatch mismatch)
    {
        var before = await HistoryStateAsync();
        await ExecAsync(mismatch.Break);
        Assert.True(before != await HistoryStateAsync(), $"{mismatch.Title}：崩したつもりで何も変わっていない");
    }

    public Task RepairAsync(Mismatch mismatch) => ExecAsync(mismatch.Repair);

    public async Task<List<string>> TextsAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var values = new List<string>();
        while (await reader.ReadAsync(Ct)) values.Add(reader.GetString(0));
        return values;
    }

    /// <summary>履歴の表のあるスキーマ（カタログから拾う）。</summary>
    public Task<List<string>> HistorySchemasAsync() => TextsAsync(
        "SELECT n.nspname::text FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE c.relname = '__ef_migrations_history' ORDER BY 1");

    /// <summary>当たっている移行。モジュールごとに、当てた順（名前の順）に並ぶ。</summary>
    public async Task<List<AppliedMigration>> AppliedAsync()
    {
        var applied = new List<AppliedMigration>();
        foreach (var schema in await HistorySchemasAsync())
        {
            applied.AddRange((await TextsAsync($"SELECT migration_id || '|' || product_version FROM {schema}.__ef_migrations_history ORDER BY migration_id"))
                .Select(row => row.Split('|')).Select(columns => new AppliedMigration(schema, columns[0], columns[1])));
        }

        return applied;
    }

    private async Task<string> HistoryStateAsync() => string.Join("\n", (await AppliedAsync()).Select(a => a.ToString()).Concat(await TextsAsync(
        "SELECT n.nspname || ' ' || coalesce(c.relacl::text, '-') FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE c.relname = '__ef_migrations_history' ORDER BY 1")));

    /// <summary>全部の表の中身と、全部の連番の位置をまとめた値。「何も書かない」の確かめ用（値は出さない）。</summary>
    public async Task<string> SnapshotAsync()
    {
        var parts = await TextsAsync(
            """
            SELECT format('SELECT %L || count(*) || '' '' || md5(coalesce(string_agg(t::text, ''|'' ORDER BY t::text), '''')) FROM %I.%I t', n.nspname || '.' || c.relname || ' ', n.nspname, c.relname)
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind = 'r' AND n.nspname NOT LIKE 'pg\_%' AND n.nspname <> 'information_schema' ORDER BY n.nspname, c.relname
            """);
        Assert.True(parts.Count > 100, "写し取る表が少なすぎる（写しが空振りしている）");
        var rows = await TextsAsync(string.Join(" UNION ALL ", parts) + " ORDER BY 1");
        var sequences = await TextsAsync("SELECT schemaname || '.' || sequencename || ' ' || coalesce(last_value::text, '-') FROM pg_sequences ORDER BY 1");
        return string.Join("\n", rows.Concat(sequences));
    }
}
