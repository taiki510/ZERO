using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;

namespace Zero.Api.Tests;

/// <summary>
/// 起動時の移行（Database:MigrateOnStartup）を、アプリを起動して確かめる。ほかの試験は移行済みのひな形の複製を使い、
/// 起動時の移行を動かさない（<see cref="ZeroApiFactory"/>、#1031）。
/// </summary>
public sealed class StartupMigrationTests
{
    /// <summary>platform.instance を1行だけにする索引を足した移行（<see cref="InstanceSingleRowTests"/> と同じ）。</summary>
    private const string MissingMigration = "20261201041352_EnforceSingleInstanceRow";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Issue1031_startup_migration_applies_only_the_missing_migration_and_the_app_starts()
    {
        await using var factory = new ZeroApiFactory();
        await factory.InitializeAsync();
        await using var connection = new NpgsqlConnection(factory.Database.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        var applied = await AppliedMigrationsAsync(connection);

        // 移行を1つだけ当てる前の状態に戻す
        await ReadAsync(connection, "DROP INDEX platform.ux_instance_single_row");
        await ReadAsync(connection, $"DELETE FROM platform.__ef_migrations_history WHERE migration_id = '{MissingMigration}'");
        Assert.Equal(applied.Count - 1, (await AppliedMigrationsAsync(connection)).Count);

        await using var app = factory.WithWebHostBuilder(b => b.UseSetting("Database:MigrateOnStartup", "true"));
        using var client = app.CreateClient();
        using var response = await client.GetAsync(new Uri("/healthz", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(applied, await AppliedMigrationsAsync(connection));
        Assert.Single(await ReadAsync(connection, "SELECT indexname::text FROM pg_indexes WHERE schemaname = 'platform' AND indexname = 'ux_instance_single_row'"));
    }

    /// <summary>全モジュールの、当てた移行の一覧（履歴の表と移行の名前）。</summary>
    private static async Task<List<string>> AppliedMigrationsAsync(NpgsqlConnection connection)
    {
        var applied = new List<string>();
        foreach (var table in await ReadAsync(connection, "SELECT format('%I.%I', schemaname, tablename) FROM pg_tables WHERE tablename = '__ef_migrations_history' ORDER BY 1"))
        {
            applied.AddRange((await ReadAsync(connection, $"SELECT migration_id FROM {table} ORDER BY 1")).Select(id => $"{table} {id}"));
        }

        return applied;
    }

    private static async Task<List<string>> ReadAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var values = new List<string>();
        while (await reader.ReadAsync(Ct)) values.Add(reader.GetString(0));
        return values;
    }
}
