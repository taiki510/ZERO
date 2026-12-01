using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Modules.Platform;

namespace Zero.Api.Tests;

/// <summary>チケット #13：platform.instance が1行だけであることをDBの制約で守る。</summary>
public sealed class InstanceSingleRowTests(ZeroApiFactory factory) : IClassFixture<ZeroApiFactory>
{
    private const string MigrationId = "20261201041352_EnforceSingleInstanceRow";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "ISSUE-13-AC1")]
    public async Task Inserting_a_second_instance_row_is_rejected_by_the_database()
    {
        using var client = factory.CreateClient(); // アプリを起動して移行を当てる

        var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync("INSERT INTO platform.instance DEFAULT VALUES"));

        Assert.Equal(PostgresErrorCodes.UniqueViolation, ex.SqlState);
        Assert.Equal(1L, await ScalarAsync("SELECT count(*) FROM platform.instance"));
    }

    [Fact]
    [Trait("Req", "ISSUE-13-AC2")]
    public async Task Migration_applies_to_an_existing_database_that_already_has_one_row()
    {
        using var client = factory.CreateClient();
        var before = await ScalarAsync("SELECT id FROM platform.instance");

        // 制約を入れる前の状態（1行だけ入っている）に戻して、もう一度移行を当てる。
        await ExecuteAsync("DROP INDEX platform.ux_instance_single_row");
        await ExecuteAsync($"DELETE FROM platform.__ef_migrations_history WHERE migration_id = '{MigrationId}'");

        await PlatformModule.MigrateAsync(factory.Services, Ct);

        Assert.Equal(before, await ScalarAsync("SELECT id FROM platform.instance"));
        await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync("INSERT INTO platform.instance DEFAULT VALUES"));
    }

    private string ConnectionString => factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("Zero")!;

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(Ct);
#pragma warning disable CA2100 // テスト内の固定のSQLだけを渡す
        await using var command = new NpgsqlCommand(sql, connection);
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync(Ct);
    }

    private async Task<object?> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(Ct);
#pragma warning disable CA2100
        await using var command = new NpgsqlCommand(sql, connection);
#pragma warning restore CA2100
        return await command.ExecuteScalarAsync(Ct);
    }
}
