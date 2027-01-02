using Microsoft.Extensions.Configuration;
using Npgsql;
using Zero.Api;

namespace Zero.Api.Tests;

/// <summary>
/// テストごとに使い捨てのDBを作る。接続先のPostgreSQLサーバーは環境変数 ZERO_TEST_DB で受け取り、
/// 未設定なら deploy/compose.yaml の開発用DBを使う。DBとロールの作成ができる権限（管理用）が必要。
/// DBを作った後に --bootstrap-db と同じ処理を動かす（docs/specs/db-roles.md 6.1節）。ロールの部分はサーバー全体に効くので、
/// テストの処理全体で1回だけ動かす。パスワードは開発用と同じ値（ロールはサーバー全体で共有されるため）。
/// </summary>
/// <remarks>
/// <para>
/// 既定（<c>new TestDatabase()</c>）は空のDBを作る。移行を当てるのは、使う側（起動時の移行、DatabaseMigrator の直接の呼び出し）。
/// </para>
/// <para>
/// <see cref="FromMigratedTemplate"/> は、移行を当て終えたDB（ひな形）の複製を作る（#357）。ひな形はテストの処理全体で1回だけ、
/// 空のDBに DatabaseMigrator.MigrateAllAsync を当てて作る（製品の移行と同じ経路）。それまでは試験1件ごとに9モジュールの移行を
/// 当て直していて、CI の試験の段が20分の上限を超えた。複製は CREATE DATABASE … TEMPLATE で、表・行単位のセキュリティ・
/// 移行の履歴をそのまま写す。DB単位の権限（datacl）は写らないので、複製のたびに ConfigureDatabaseAsync を当てる（空のDBと同じ）。
/// 空のDBからの移行は、ひな形を作るときと、<c>new TestDatabase()</c> を使う試験（起動の関門・権限の検査など）が毎回確かめる。
/// </para>
/// </remarks>
public sealed class TestDatabase : IAsyncDisposable
{
    public const string OwnerPassword = "zero_owner_dev";
    public const string AppPassword = "zero_app_dev";

    /// <summary>
    /// 試験の接続の1文の待ち（秒）。Npgsql の既定は30秒で、CI のランナーが混む（16件の同時実行に、ほかの CI の同時実行が重なる）と、
    /// 試験の後片付けの DROP DATABASE ... WITH (FORCE)（保守用DB postgres への接続、DisposeAsync の中）が30秒で時間切れになった
    /// （AuditStorageTests の3件。CI のログのスタックで確認、#706）。試験本体の読み取りではない。
    /// 待ちを延ばすだけで、確かめる中身（期待値）は変えない。With() は管理者の接続文字列から作るので、試験の中で動くアプリの接続も
    /// 同じ待ちになる（本番の既定は30秒）。サーバー側の lock_timeout（UnitOfWork、5秒）は別で、これでは変わらない。
    /// </summary>
    internal const int LoadedRunnerCommandTimeoutSeconds = 120;

    private const string DefaultServer = "Host=localhost;Port=55432;Username=zero;Password=zero_dev";

    /// <summary>接続先が開発用・CI用でないときに、ロールの書き換えを明示して許す環境変数。値が "1" のときだけ許す。</summary>
    public const string AllowRoleChangesVariable = "ZERO_TEST_DB_ALLOW_ROLE_CHANGES";

    /// <summary>ロールを書き換えてよい接続先：開発用DB（deploy/compose.yaml）と CI（.github/workflows/ci.yml）のサービス。</summary>
    private static readonly string[] DisposableHosts = ["localhost", "127.0.0.1", "postgres"];

    private static readonly Lazy<Task> RolesReady = new(() =>
    {
        EnsureServerMayHaveItsRolesChanged(ServerConnectionString, Environment.GetEnvironmentVariable(AllowRoleChangesVariable));
        return DatabaseBootstrapper.EnsureRolesAsync(
            new NpgsqlConnectionStringBuilder(ServerConnectionString) { Database = "postgres" }.ConnectionString,
            new DatabaseBootstrapper.Passwords(OwnerPassword, AppPassword),
            CancellationToken.None);
    });

    private static string ServerConnectionString =>
        Environment.GetEnvironmentVariable("ZERO_TEST_DB") is { Length: > 0 } fromEnvironment ? fromEnvironment : DefaultServer;

    /// <summary>移行を当て終えたひな形のDB名。テストの処理全体で1回だけ作る（<see cref="FromMigratedTemplate"/>）。</summary>
    private static readonly Lazy<Task<string>> MigratedTemplate = new(CreateMigratedTemplateAsync);

    private readonly string _databaseName = $"zero_test_{Guid.NewGuid():N}";
    private readonly bool _fromMigratedTemplate;
    private readonly bool _asInitialEnvironment;

    /// <summary>空のDBを作る。</summary>
    public TestDatabase()
        : this(fromMigratedTemplate: false, asInitialEnvironment: false)
    {
    }

    private TestDatabase(bool fromMigratedTemplate, bool asInitialEnvironment) =>
        (_fromMigratedTemplate, _asInitialEnvironment) = (fromMigratedTemplate, asInitialEnvironment);

    /// <summary>移行を当て終えたひな形の複製を作る（#357）。移行は当て済みなので、起動時に当て直さなくてよい。</summary>
    /// <param name="asInitialEnvironment">
    /// 複製を「何もないところから作った環境」として扱う（既定）。複製すると DB の番号（<c>database_oid</c>）が変わり、そのままでは戻した環境と
    /// 同じく門が閉じるので、環境の記録を1行足す（docs/specs/db-backup-restore.md 5.2、#1643）。false なら足さない（写しのまま）。
    /// </param>
    public static TestDatabase FromMigratedTemplate(bool asInitialEnvironment = true) => new(fromMigratedTemplate: true, asInitialEnvironment);

    /// <summary>管理用（DBの所有者。スーパーユーザー）の接続文字列。</summary>
    public string AdminConnectionString { get; private set; } = string.Empty;

    /// <summary>所有者（移行用、zero_owner）の接続文字列。</summary>
    public string OwnerConnectionString { get; private set; } = string.Empty;

    /// <summary>実行用（zero_app_login）の接続文字列。</summary>
    public string ConnectionString { get; private set; } = string.Empty;

    public async ValueTask CreateAsync()
    {
        if (_fromMigratedTemplate)
        {
            var template = await MigratedTemplate.Value;
            await ExecuteOnMaintenanceDatabaseAsync($"CREATE DATABASE \"{_databaseName}\" TEMPLATE \"{template}\"");
        }
        else
        {
            await RolesReady.Value;
            await ExecuteOnMaintenanceDatabaseAsync($"CREATE DATABASE \"{_databaseName}\"");
        }

        AdminConnectionString = AdminConnectionStringFor(_databaseName);
        OwnerConnectionString = With(DatabaseRoleGuard.Owner, OwnerPassword);
        ConnectionString = With("zero_app_login", AppPassword);

        await DatabaseBootstrapper.EnsureDatabaseOwnerIsNotManagedAsync(AdminConnectionString, CancellationToken.None);
        await DatabaseBootstrapper.ConfigureDatabaseAsync(AdminConnectionString, CancellationToken.None);
        if (_fromMigratedTemplate && _asInitialEnvironment)
        {
            await RecordInitialEnvironmentAsync(AdminConnectionString);
        }
    }

    /// <summary>
    /// 今の環境の組（クラスタの識別子と DB の番号）で、環境の記録 <c>initial</c> を1行足す。表がまだなければ何もしない（#1643 の実装の前）。
    /// 列の形は docs/specs/db-backup-restore.md 5.2。<c>written_xid</c> は行の <c>xmin</c> と同じでなければならないので、例外の受け止め（セーブポイント）を使わない。
    /// </summary>
    private static async Task RecordInitialEnvironmentAsync(string adminConnectionString)
    {
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            DO $$
            BEGIN
              IF to_regclass('platform.environment_event') IS NOT NULL THEN
                INSERT INTO platform.environment_event (id, seq, system_identifier, database_oid, written_xid, kind, recorded_at)
                SELECT gen_random_uuid(), 1, c.system_identifier, d.oid, pg_current_xact_id()::xid, 'initial', now()
                FROM pg_control_system() c, pg_database d WHERE d.datname = current_database();
              END IF;
            END
            $$
            """, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// ひな形を作る：空のDBを作り、DB単位の権限を当て、製品と同じ DatabaseMigrator.MigrateAllAsync で移行を当てる。
    /// 複製の元には、ほかの接続があってはならない（CREATE DATABASE … TEMPLATE が断る）。ひな形への接続は接続の使い回し（プール）を
    /// 切って開き、閉じたら残らないようにし、最後に ALLOW_CONNECTIONS false で以後の接続を断る（誤って開いて複製を止めないため）。
    /// </summary>
    private static async Task<string> CreateMigratedTemplateAsync()
    {
        await RolesReady.Value;
        var name = $"zero_test_template_{Guid.NewGuid():N}";
        await ExecuteOnMaintenanceDatabaseAsync($"CREATE DATABASE \"{name}\"");
        TemplateCleanup.Created(name);

        var admin = new NpgsqlConnectionStringBuilder(AdminConnectionStringFor(name)) { Pooling = false };
        var owner = new NpgsqlConnectionStringBuilder(admin.ConnectionString) { Username = DatabaseRoleGuard.Owner, Password = OwnerPassword };
        await DatabaseBootstrapper.EnsureDatabaseOwnerIsNotManagedAsync(admin.ConnectionString, CancellationToken.None);
        await DatabaseBootstrapper.ConfigureDatabaseAsync(admin.ConnectionString, CancellationToken.None);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:ZeroMigration"] = owner.ConnectionString })
            .Build();
        await DatabaseMigrator.MigrateAllAsync(configuration, CancellationToken.None);

        await ExecuteOnMaintenanceDatabaseAsync($"ALTER DATABASE \"{name}\" WITH ALLOW_CONNECTIONS false");
        return name;
    }

    /// <summary>ひな形を片付ける。テストの処理の終わりに <see cref="TemplateCleanup"/> が呼ぶ。作っていなければ何もしない。</summary>
    internal static async Task DropTemplateAsync(string name) =>
        await ExecuteOnMaintenanceDatabaseAsync($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");

    private static string AdminConnectionStringFor(string databaseName) =>
        new NpgsqlConnectionStringBuilder(ServerConnectionString) { Database = databaseName, CommandTimeout = LoadedRunnerCommandTimeoutSeconds }.ConnectionString;

    /// <summary>
    /// テストの準備はサーバー全体のロール（zero_owner・zero_app_login）のパスワードと所属を書き換える。接続先が開発用・CI用
    /// （<see cref="DisposableHosts"/>）でなく、<see cref="AllowRoleChangesVariable"/> が "1" でもなければ、何も変えずに止める
    /// （PR #104 のセキュリティレビュー推奨2、#105）。複数のホストを書いたときは、すべてが許したものであることを求める。
    /// 限界：ホストの名前しか見ないので、localhost へのSSHトンネルや、DNS の検索ドメインで postgres が別のサーバーに解決される場合、
    /// アプリとDBが同じ機械にある本番相当の環境（院内サーバーなど）では防げない。うっかり遠くのサーバーに向けることを防ぐためのもので、
    /// 本番の機械やその近くでテストを動かさないことは運用の決まりで守る。
    /// </summary>
    internal static void EnsureServerMayHaveItsRolesChanged(string serverConnectionString, string? allowRoleChanges)
    {
        if (allowRoleChanges == "1")
        {
            return;
        }

        var host = new NpgsqlConnectionStringBuilder(serverConnectionString).Host;
        // 複数のホストは「ホスト:ポート」をカンマでつなげて書ける。ポートを外して名前だけを比べる。
        var hosts = (host ?? string.Empty).Split(',', StringSplitOptions.TrimEntries)
            .Select(h => h.LastIndexOf(':') is var colon and > 0 && h[(colon + 1)..].All(char.IsAsciiDigit) ? h[..colon] : h);
        if (host is null || hosts.Any(h => !DisposableHosts.Contains(h, StringComparer.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                $"ZERO_TEST_DB の接続先（{host}）が開発用・CI用のDB（{string.Join("・", DisposableHosts)}）ではありません。" +
                $"テストの準備はサーバー全体のロールのパスワードを書き換えるので、使い捨てのサーバーであることを確かめたうえで {AllowRoleChangesVariable}=1 を設定してください。");
        }
    }

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await ExecuteOnMaintenanceDatabaseAsync($"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)");
    }

    private string With(string user, string password) =>
        new NpgsqlConnectionStringBuilder(AdminConnectionString) { Username = user, Password = password }.ConnectionString;

    private static async Task ExecuteOnMaintenanceDatabaseAsync(string sql)
    {
        var builder = new NpgsqlConnectionStringBuilder(ServerConnectionString) { Database = "postgres", CommandTimeout = LoadedRunnerCommandTimeoutSeconds };
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
#pragma warning disable CA2100 // DB名はこのクラスが生成したGUIDだけから作るので、外部入力は入らない
        await using var command = new NpgsqlCommand(sql, connection);
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync();
    }
}
