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
        api.MapGet("/system/status", SystemStatusEndpoint.HandleAsync);
        return api;
    }

    /// <summary>このモジュールのDBスキーマを最新にする。</summary>
    public static async Task MigrateAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        await db.Database.MigrateAsync(cancellationToken);
    }
}
