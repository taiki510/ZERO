using Npgsql;

namespace Zero.Api.Tests;

/// <summary>
/// テストごとに使い捨てのDBを作る。接続先のPostgreSQLサーバーは環境変数 ZERO_TEST_DB で受け取り、
/// 未設定なら deploy/compose.yaml の開発用DBを使う。DBの作成・削除ができる権限が必要。
/// </summary>
public sealed class TestDatabase : IAsyncDisposable
{
    private const string DefaultServer = "Host=localhost;Port=55432;Username=zero;Password=zero_dev";

    private readonly string _serverConnectionString =
        Environment.GetEnvironmentVariable("ZERO_TEST_DB") is { Length: > 0 } fromEnvironment ? fromEnvironment : DefaultServer;

    private readonly string _databaseName = $"zero_test_{Guid.NewGuid():N}";

    public string ConnectionString { get; private set; } = string.Empty;

    public async ValueTask CreateAsync()
    {
        await ExecuteOnMaintenanceDatabaseAsync($"CREATE DATABASE \"{_databaseName}\"");
        ConnectionString = new NpgsqlConnectionStringBuilder(_serverConnectionString) { Database = _databaseName }.ConnectionString;
    }

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await ExecuteOnMaintenanceDatabaseAsync($"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)");
    }

    private async Task ExecuteOnMaintenanceDatabaseAsync(string sql)
    {
        var builder = new NpgsqlConnectionStringBuilder(_serverConnectionString) { Database = "postgres" };
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
#pragma warning disable CA2100 // DB名はこのクラスが生成したGUIDだけから作るので、外部入力は入らない
        await using var command = new NpgsqlCommand(sql, connection);
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync();
    }
}
