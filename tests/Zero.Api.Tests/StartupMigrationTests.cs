using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;

namespace Zero.Api.Tests;

/// <summary>
/// 起動時の移行（Database:MigrateOnStartup）を、アプリを起動して確かめる。ほかの試験は移行済みのひな形の複製を使い、
/// 起動時の移行を動かさない（<see cref="ZeroApiFactory"/>、#1031）。
/// </summary>
public sealed class StartupMigrationTests(ZeroApiFactory factory) : IClassFixture<ZeroApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Issue1031_startup_migration_on_an_already_migrated_database_changes_nothing_and_the_app_starts()
    {
        var before = await AppliedMigrationsAsync();
        Assert.NotEmpty(before);

        await using var app = factory.WithWebHostBuilder(b => b.UseSetting("Database:MigrateOnStartup", "true"));
        using var client = app.CreateClient();
        using var response = await client.GetAsync(new Uri("/healthz", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(before, await AppliedMigrationsAsync());
    }

    /// <summary>モジュールごとの移行の履歴（スキーマと移行の名前）。</summary>
    private async Task<List<string>> AppliedMigrationsAsync()
    {
        await using var connection = new NpgsqlConnection(factory.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        var tables = await ReadAsync(connection,
            "SELECT format('%I.%I', schemaname, tablename) FROM pg_tables WHERE tablename = '__ef_migrations_history' ORDER BY 1");
        var applied = new List<string>();
        foreach (var table in tables)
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
