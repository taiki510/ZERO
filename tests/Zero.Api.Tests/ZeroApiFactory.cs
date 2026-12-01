using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Zero.Api.Tests;

/// <summary>
/// 使い捨てのDBにつないだ状態でアプリ全体を起動する。アプリは実行用の利用者（zero_app_login）で動き、
/// 起動時の移行は所有者（zero_owner）で動く（docs/specs/db-roles.md 6.1節）。
/// </summary>
public sealed class ZeroApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly TestDatabase _database = new();

    /// <summary>この試験のDB。</summary>
    public TestDatabase Database => _database;

    public async ValueTask InitializeAsync() => await _database.CreateAsync();

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _database.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Zero", _database.ConnectionString);
        builder.UseSetting("ConnectionStrings:ZeroMigration", _database.OwnerConnectionString);
        builder.UseSetting("Database:MigrateOnStartup", "true");
    }
}
