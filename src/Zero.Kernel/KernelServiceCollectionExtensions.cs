using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;
using Zero.Kernel.Data;
using Zero.Kernel.Tenancy;

namespace Zero.Kernel;

/// <summary>Kernel の部品を DI に登録する。</summary>
public static class KernelServiceCollectionExtensions
{
    /// <summary>
    /// アプリが DB に接続する唯一の口（<see cref="NpgsqlDataSource"/>。接続文字列 ConnectionStrings:Zero、実行用の利用者）と、
    /// 要求ごとの <see cref="ITenantContext"/>・<see cref="IUnitOfWork"/> を登録する（docs/specs/tenant-isolation.md 3.2節）。
    /// </summary>
    public static IServiceCollection AddZeroKernel(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = configuration.GetConnectionString("Zero");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("接続文字列 ConnectionStrings:Zero が設定されていません。");
        }

        // 多重化（Multiplexing）は M2 では使わない（3.2節「使い方を限る構成」）。
        if (new NpgsqlConnectionStringBuilder(connectionString).Multiplexing)
        {
            throw new InvalidOperationException("ConnectionStrings:Zero で Multiplexing は使えません（docs/specs/tenant-isolation.md 3.2節）。");
        }

        services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
        services.AddScoped<TenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
        services.AddScoped<UnitOfWork>();
        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<UnitOfWork>());
        services.AddScoped(sp => new TenantScope(sp.GetRequiredService<TenantContext>(), sp.GetRequiredService<UnitOfWork>()));
        return services;
    }

    /// <summary>
    /// 医療機関で分ける表を持つ DbContext を登録する。作業の単位の接続とトランザクションを使い、
    /// トランザクションの外の照会と、DbContext が自分で接続を開くことを例外にする（3.2節）。
    /// </summary>
    public static IServiceCollection AddTenantScopedDbContext<TContext>(
        this IServiceCollection services,
        Action<NpgsqlDbContextOptionsBuilder>? npgsqlOptions = null,
        Action<DbContextOptionsBuilder>? options = null)
        where TContext : TenantScopedDbContext
    {
        services.AddDbContext<TContext>((sp, builder) =>
        {
            builder.UseNpgsql(sp.GetRequiredService<UnitOfWork>().UnderlyingConnection, npgsqlOptions);
            builder.AddInterceptors(UnitOfWorkGuardInterceptor.Instance);
            options?.Invoke(builder);
        });
        return services;
    }
}
