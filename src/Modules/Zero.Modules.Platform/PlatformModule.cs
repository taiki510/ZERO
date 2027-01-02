using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Zero.Modules.Platform;

/// <summary>
/// 基盤モジュール。システムの稼働状態と、DBインスタンスの識別情報を扱う。
/// 他のモジュールやホストは、このクラスの公開メソッドだけを通して使う。
/// </summary>
public static class PlatformModule
{
    /// <summary>このモジュールが所有するDBスキーマ。</summary>
    public const string Schema = "platform";

    /// <summary>追記だけの表（起動時の確かめ <c>DatabaseRoleGuard</c> が使う）。環境の記録（<see cref="EnvironmentRecords"/>、#1643）。アプリは読むだけで、INSERT も持たない。</summary>
    public static readonly IReadOnlyList<string> AppendOnlyTables = ["platform.environment_event"];

    /// <summary>状態確認の入口にかける上限の方針の名前（Kernel の <c>AnonymousEntranceLimits.SystemStatusPolicy</c> と同じ値。#147）。</summary>
    public const string SystemStatusRateLimitPolicy = "zero.anonymous.system-status";

    /// <summary>
    /// 要求の範囲の <see cref="PlatformDbContext"/> を登録する。接続は Kernel が登録する <see cref="NpgsqlDataSource"/>
    /// （アプリ全体で1つの接続プール）から取り、自分のプールを持たない（docs/specs/tenant-isolation.md 3.2節、#147）。
    /// 別のプールを持つと、2つのプールの上限の合計が PostgreSQL の max_connections を超えうる。
    /// Platform は Kernel を参照しないので、Npgsql の型で DI から受け取る（AddZeroKernel が登録していなければ、最初の要求で例外になる）。
    /// </summary>
    public static IServiceCollection AddPlatformModule(this IServiceCollection services)
    {
        services.AddDbContext<PlatformDbContext>((sp, options) => PlatformDbContext.Configure(options, sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }

    public static IEndpointRouteBuilder MapPlatformEndpoints(this IEndpointRouteBuilder api)
    {
        // 認証なしで応答してよい（NFR-001 の3）。システム全体の稼働状態だけで、医療機関で分けるデータ・患者情報を返さない。
        // 認証なしの入口なので、同時に処理する数に上限をかける（#147）。方針は Kernel の AnonymousEntranceLimits が、接続プールの大きさから
        // 決めて登録する。Platform は Kernel を参照しない（ADR-0016）ので名前を文字列で書く。一致は試験（AuthDesignTests）が確かめる。
        api.MapGet("/system/status", SystemStatusEndpoint.HandleAsync).AllowAnonymous().RequireRateLimiting(SystemStatusRateLimitPolicy);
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
