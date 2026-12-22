using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Hosting;

namespace Zero.Api.Tests;

/// <summary>
/// 使い捨てのDBにつないだ状態でアプリ全体を起動する。アプリは実行用の利用者（zero_app_login）で動く（docs/specs/db-roles.md 6.1節）。
/// DBは移行を当て終えたひな形の複製なので（#357。<see cref="TestDatabase.FromMigratedTemplate"/>）、起動時の移行は動かさない。
/// 当て済みを確かめるだけでも1件あたり1〜2秒かかり、試験の準備のなかでいちばん長かった（#1031）。
/// 起動時の移行は <see cref="StartupMigrationTests"/> と、空のDBから起動する試験（Acceptance/StartupGuardHarness.cs など）が確かめる。
/// </summary>
public sealed class ZeroApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly TestDatabase _database = TestDatabase.FromMigratedTemplate();

    /// <summary>このファクトリー（と WithWebHostBuilder で派生したもの）が起動したアプリの入口。止めた後に回数の制限器を破棄するため（#357）。</summary>
    private readonly System.Collections.Concurrent.ConcurrentBag<object> _servers = [];

    /// <summary>この試験のDB。</summary>
    public TestDatabase Database => _database;

    public async ValueTask InitializeAsync() => await _database.CreateAsync();

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        foreach (var server in _servers)
        {
            await RateLimiterTimerRelease.ReleaseAsync(server);
        }

        _servers.Clear();
        await _database.DisposeAsync();
    }

    /// <summary>
    /// アプリを起動する。WithWebHostBuilder で派生したファクトリーも、ここを通って起動する。起動できたアプリの入口を覚えておき、
    /// <see cref="DisposeAsync"/> でアプリを止めた後に、回数の制限器のタイマーを止める（<see cref="RateLimiterTimerRelease"/>、#357）。
    /// </summary>
    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);
        if (RateLimiterTimerRelease.CaptureServer(host) is { } server)
        {
            _servers.Add(server);
        }

        return host;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Zero", _database.ConnectionString);
        builder.UseSetting("ConnectionStrings:ZeroMigration", _database.OwnerConnectionString);
        builder.UseSetting("Database:MigrateOnStartup", "false");
        // ログインの接続元の記録の片付け（#188）を背後で動かさない。試験の止まった時計と DB の now() が食い違うため（#188 のコメントの推奨3）。
        // 片付けを確かめる試験は、片付けの口を直接呼ぶ。
        builder.UseSetting("Zero:LoginSourceCleanup:Enabled", "false");
        // 会計連携の背景の処理（#434）も背後で動かさない（同じ理由。billing-automation.md 3節）。確かめる試験は医療機関ごとの一回りを直接呼ぶ。
        builder.UseSetting("BillingLink:Automation:Enabled", "false");
        // 会計連携の部品は模擬の相手（visit-flow.md 7.4。設定がなければ起動を止める）。
        builder.UseSetting("BillingLink:Adapter", "mock");
    }
}
