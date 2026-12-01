using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Zero.Modules.Platform;

/// <summary>
/// 基盤モジュール。システムの稼働状態と、DBインスタンスの識別情報を扱う。
/// 他のモジュールやホストは、このクラスの公開メソッドだけを通して使う。
/// </summary>
public static class PlatformModule
{
    /// <summary>このモジュールが所有するDBスキーマ。</summary>
    public const string Schema = "platform";

    public static IServiceCollection AddPlatformModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = configuration.GetConnectionString("Zero");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("接続文字列 ConnectionStrings:Zero が設定されていません。");
        }

        services.AddDbContext<PlatformDbContext>(options => PlatformDbContext.Configure(options, connectionString));
        return services;
    }

    public static IEndpointRouteBuilder MapPlatformEndpoints(this IEndpointRouteBuilder api)
    {
        // 認証なしで応答してよい（NFR-001 の3）。システム全体の稼働状態だけで、医療機関で分けるデータ・患者情報を返さない。
        api.MapGet("/system/status", SystemStatusEndpoint.HandleAsync).AllowAnonymous();
        return api;
    }

    /// <summary>このモジュールのDBスキーマを最新にする。移行用の接続（zero_owner。ADR-0013）で動く。</summary>
    public static async Task MigrateAsync(string migrationConnectionString, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(migrationConnectionString);
        var options = new DbContextOptionsBuilder<PlatformDbContext>();
        PlatformDbContext.Configure(options, migrationConnectionString);
        await using var db = new PlatformDbContext(options.Options);
        await db.Database.MigrateAsync(cancellationToken);
    }
}
