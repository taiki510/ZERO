using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;

namespace Zero.Api.Tests.Acceptance;

/// <summary>
/// Issue #105 の独立した受入試験の道具。起動時の確かめには内部の型を使わず、アプリを実際に起動して、起動できるか止まるかだけを見る。
/// </summary>
internal sealed class StartupFactory(string appConnectionString, string? ownerConnectionString) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Zero", appConnectionString);
        builder.UseSetting("BillingLink:Adapter", "mock"); // 会計連携の部品（設定がなければ起動を止める。visit-flow.md 7.4）
        if (ownerConnectionString is not null)
        {
            builder.UseSetting("ConnectionStrings:ZeroMigration", ownerConnectionString);
            builder.UseSetting("Database:MigrateOnStartup", "true");
        }
        else
        {
            builder.UseSetting("Database:MigrateOnStartup", "false");
        }
    }

    /// <summary>起動する。止まれば例外を返し、起動できれば null を返す。</summary>
    public Exception? TryStart()
    {
        try
        {
            using var client = CreateClient();
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }
}

/// <summary>移行済みの使い捨てDBを用意し（試験ごとに1つ作る）、管理用の接続で状態を崩して、起動の可否を確かめる。</summary>
public sealed class MigratedDatabase : IAsyncLifetime
{
    public TestDatabase Db { get; } = new();

    public async ValueTask InitializeAsync()
    {
        await Db.CreateAsync();
        using var first = new StartupFactory(Db.ConnectionString, Db.OwnerConnectionString);
        var failure = first.TryStart();
        Assert.True(failure is null, "正しく初期化・移行したDBでは起動できるはず：" + failure?.Message);
    }

    public async ValueTask DisposeAsync() => await Db.DisposeAsync();

    public Task AsAdminAsync(string sql) => RunAsync(Db.AdminConnectionString, sql);

    public Task AsOwnerAsync(string sql) => RunAsync(Db.OwnerConnectionString, sql);

    private static async Task RunAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>移行を再実行せずに、いまのDBの状態のまま通常の起動をする。</summary>
    public Exception? StartAsApp(string? connectionString = null)
    {
        NpgsqlConnection.ClearAllPools();
        using var factory = new StartupFactory(connectionString ?? Db.ConnectionString, null);
        return factory.TryStart();
    }
}
