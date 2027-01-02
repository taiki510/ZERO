using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel;
using Zero.Kernel.Chain;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Settings;
using Zero.Kernel.Tenancy;

namespace Zero.Modules.Audit;

/// <summary>
/// 監査のモジュール（docs/specs/m2-modules.md 2節、docs/specs/audit-integrity-chain.md）。業務の操作の記録と監査ログ（追記だけ）、
/// ハッシュ値の連鎖による改ざんの検出、検索・出力・条件による抽出を持つ。Kernel 以外のモジュールに依存しない。
/// </summary>
public static class AuditModule
{
    /// <summary>このモジュールが所有するDBスキーマ。</summary>
    public const string Schema = "audit";

    /// <summary>監査ログの検索・出力・抽出の認可の方針の名前（Access が操作 audit.read として登録する。NFR-017 の2）。</summary>
    public const string ReadPolicy = "audit.read";

    /// <summary>連鎖の検証の認可の方針の名前（Access が操作 audit.verify として登録する）。</summary>
    public const string VerifyPolicy = "audit.verify";

    /// <summary>
    /// 実行用のDB利用者に INSERT と SELECT だけを与える表（NFR-017 の1）。起動時の確かめ（Zero.Api の DatabaseRoleGuard）が、
    /// この表に zero_app が UPDATE・DELETE などを持っていれば起動を止める（#105 の申し送りの見直し。12節）。
    /// </summary>
    public static readonly IReadOnlyList<string> AppendOnlyTables = ["audit.audit_entry", "audit.chain_checkpoint", "audit.setting_change"];

    /// <summary>Kernel の作業の単位の接続を使う。AddZeroKernel の後に呼ぶ。</summary>
    public static IServiceCollection AddAuditModule(this IServiceCollection services)
    {
        services.AddTenantScopedDbContext<AuditDbContext>(
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", Schema),
            options => options.UseSnakeCaseNamingConvention());
        services.AddHttpContextAccessor();
        services.AddScoped<AuditRequestContext>();
        services.AddScoped<AuditRecorder>();
        services.AddScoped<IAuditRecorder>(sp => sp.GetRequiredService<AuditRecorder>());
        services.AddScoped<IChainCheckpointSink, TableCheckpointSink>();
        services.AddScoped<AuditChainVerifier>();
        services.AddScoped<AuditSettingStore>();
        services.AddScoped<ITenantSettingWriter>(sp => sp.GetRequiredService<AuditSettingStore>());
        services.AddScoped<ITenantSettingListing>(sp => sp.GetRequiredService<AuditSettingStore>());
        services.AddScoped<IAuditTrailLookup, AuditTrailLookup>();
        services.AddScoped<IPatientAccessAudit, PatientAccessAudit>();
        return services;
    }

    /// <summary>
    /// 1つの医療機関の監査の連鎖（audit・auth）を、読むだけで確かめ、異常の数を返す（運用者の <c>--verify-audit-chains</c>。db-backup-restore.md 4節）。
    /// 画面からの検証と違い、要約値も検証の記録も書かない：戻した直後の DB を、確かめただけで変えないため。返すのは件数だけで、記録の中身は返さない。
    /// </summary>
    public static async Task<IReadOnlyList<(string Chain, long VerifiedThrough, int Anomalies)>> CheckChainsReadOnlyAsync(
        string ownerConnectionString, TenantId tenant, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnectionString);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Zero"] = ownerConnectionString })
            .Build();
        var registrations = new ServiceCollection();
        registrations.AddZeroKernel(configuration);
        registrations.AddAuditModule();
        registrations.AddLogging();
        await using var services = registrations.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginReadOnlySnapshotAsync(cancellationToken);
        var verifier = scope.ServiceProvider.GetRequiredService<AuditChainVerifier>();
        var checks = new List<(string, long, int)>();
        foreach (var kind in new[] { ChainKind.Audit, ChainKind.Auth })
        {
            var (result, _) = await verifier.CheckAsync(kind, cancellationToken);
            checks.Add((kind.Code, result.VerifiedThrough, result.Anomalies.Count));
        }

        await unitOfWork.RollbackAsync(cancellationToken);
        return checks;
    }

    /// <summary>検索・出力・抽出・検証のAPIを足す（/api の下に）。</summary>
    public static IEndpointRouteBuilder MapAuditEndpoints(this IEndpointRouteBuilder api)
    {
        AuditEndpoints.Map(api);
        return api;
    }

    /// <summary>このモジュールのDBスキーマを最新にする。移行用の接続（zero_owner）で動く。</summary>
    public static async Task MigrateAsync(string migrationConnectionString, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(migrationConnectionString);
        var options = new DbContextOptionsBuilder<AuditDbContext>();
        AuditDbContext.Configure(options, migrationConnectionString);
        await using var db = new AuditDbContext(options.Options);
        await db.Database.MigrateAsync(cancellationToken);
    }
}
