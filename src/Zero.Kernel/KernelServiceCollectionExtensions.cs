using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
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

        // 多重化・接続を返すときの後始末を止める設定・Options での医療機関の設定を拒む（3.2節「使い方を限る構成」）。
        TenantSessionDefaults.EnsureConnectionStringIsSafe(connectionString);

        // アプリ全体で1つの接続プール。医療機関で分けない表（Platform など）もここから取り、別のプールを持たない（#147）。
        services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));

        // 認証なしの入口（ログイン・状態確認）が、接続プールの半分より多くを使わないようにする（#147）。
        services.AddAnonymousEntranceLimits(connectionString);
        services.TryAddSingleton<TransactionCommitter>();
        services.AddScoped<TenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
        services.AddScoped<UnitOfWork>();
        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<UnitOfWork>());
        services.AddScoped(sp => new TenantScope(sp.GetRequiredService<TenantContext>(), sp.GetRequiredService<UnitOfWork>()));
        services.AddScoped(sp => new UnitOfWorkScope(sp.GetRequiredService<UnitOfWork>()));
        services.AddScoped<BackgroundExecution>();

        // DB の失敗を、一時的な障害（503）・結果が分からない（503 の別の種類）・不具合（500）に分けて応答する（audit-integrity-chain.md 7節）。
        services.AddExceptionHandler<DatabaseFailureExceptionHandler>();
        return services;
    }

    /// <summary>
    /// 医療機関の取り込みの組み立てにする（docs/specs/tenant-import-retry.md 5節、ADR-0069）。<see cref="AddZeroKernel"/> に所有者（zero_owner）の接続文字列を渡した後に呼ぶ。
    /// 各部分が受け取る <see cref="IUnitOfWork"/> は、コミット・別のトランザクション・始め直しを断るものに替わる。通常の起動では呼ばない。
    /// </summary>
    public static IServiceCollection AddImportUnitOfWork(this IServiceCollection services)
    {
        services.AddScoped<ImportUnitOfWork>();
        services.AddScoped<IImportUnitOfWork>(sp => sp.GetRequiredService<ImportUnitOfWork>());
        services.Replace(ServiceDescriptor.Scoped<IUnitOfWork>(sp => sp.GetRequiredService<ImportUnitOfWork>()));
        return services;
    }

    /// <summary>
    /// 医療機関で分けない表を持つ DbContext を登録する。<see cref="AddTenantScopedDbContext{TContext}"/> と同じく
    /// 作業の単位の接続とトランザクションを使い、トランザクションの外の照会と、DbContext が自分で接続を開くことを例外にする。
    /// 要求の中で2本目の接続を取らないため（docs/specs/tenant-isolation.md 3.2節）。
    /// </summary>
    public static IServiceCollection AddUnitOfWorkDbContext<TContext>(
        this IServiceCollection services,
        Action<NpgsqlDbContextOptionsBuilder>? npgsqlOptions = null,
        Action<DbContextOptionsBuilder>? options = null)
        where TContext : UnitOfWorkDbContext
    {
        services.AddDbContext<TContext>((sp, builder) =>
        {
            builder.UseNpgsql(sp.GetRequiredService<UnitOfWork>().UnderlyingConnection, npgsqlOptions);
            builder.AddInterceptors(UnitOfWorkGuardInterceptor.Instance);
            options?.Invoke(builder);
        });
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
