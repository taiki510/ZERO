using Npgsql;
using Zero.Api;

namespace Zero.Api.Tests;

/// <summary>
/// テストごとに使い捨てのDBを作る。接続先のPostgreSQLサーバーは環境変数 ZERO_TEST_DB で受け取り、
/// 未設定なら deploy/compose.yaml の開発用DBを使う。DBとロールの作成ができる権限（管理用）が必要。
/// DBを作った後に --bootstrap-db と同じ処理を動かす（docs/specs/db-roles.md 6.1節）。ロールの部分はサーバー全体に効くので、
/// テストの処理全体で1回だけ動かす。パスワードは開発用と同じ値（ロールはサーバー全体で共有されるため）。
/// </summary>
public sealed class TestDatabase : IAsyncDisposable
{
    public const string OwnerPassword = "zero_owner_dev";
    public const string AppPassword = "zero_app_dev";

    private const string DefaultServer = "Host=localhost;Port=55432;Username=zero;Password=zero_dev";

    private static readonly Lazy<Task> RolesReady = new(() =>
        DatabaseBootstrapper.EnsureRolesAsync(
            new NpgsqlConnectionStringBuilder(ServerConnectionString) { Database = "postgres" }.ConnectionString,
            new DatabaseBootstrapper.Passwords(OwnerPassword, AppPassword),
            CancellationToken.None));

    private static string ServerConnectionString =>
        Environment.GetEnvironmentVariable("ZERO_TEST_DB") is { Length: > 0 } fromEnvironment ? fromEnvironment : DefaultServer;

    private readonly string _databaseName = $"zero_test_{Guid.NewGuid():N}";

    /// <summary>管理用（DBの所有者。スーパーユーザー）の接続文字列。</summary>
    public string AdminConnectionString { get; private set; } = string.Empty;

    /// <summary>所有者（移行用、zero_owner）の接続文字列。</summary>
    public string OwnerConnectionString { get; private set; } = string.Empty;

    /// <summary>実行用（zero_app_login）の接続文字列。</summary>
    public string ConnectionString { get; private set; } = string.Empty;

    public async ValueTask CreateAsync()
    {
        await ExecuteOnMaintenanceDatabaseAsync($"CREATE DATABASE \"{_databaseName}\"");
        AdminConnectionString = new NpgsqlConnectionStringBuilder(ServerConnectionString) { Database = _databaseName }.ConnectionString;
        OwnerConnectionString = With(DatabaseRoleGuard.Owner, OwnerPassword);
        ConnectionString = With("zero_app_login", AppPassword);

        await RolesReady.Value;
        await DatabaseBootstrapper.EnsureDatabaseOwnerIsNotManagedAsync(AdminConnectionString, CancellationToken.None);
        await DatabaseBootstrapper.ConfigureDatabaseAsync(AdminConnectionString, CancellationToken.None);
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
        var builder = new NpgsqlConnectionStringBuilder(ServerConnectionString) { Database = "postgres" };
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
#pragma warning disable CA2100 // DB名はこのクラスが生成したGUIDだけから作るので、外部入力は入らない
        await using var command = new NpgsqlCommand(sql, connection);
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync();
    }
}
