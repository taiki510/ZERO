using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Zero.Contracts.FhirRead;

namespace Zero.Modules.FhirApi;

/// <summary>
/// 本体の標準 API の読みの基本形のモジュール（docs/specs/fhir-read-api.md、ADR-0033）。表・スキーマを持たず、業務のモジュールの公開の読みの口から FHIR R4 を組み立てる。
/// ADR-0002 の入口3つを持つ。HTTP の口（/fhir/r4/...）は M6 の時点で足す（7.3節）。
/// </summary>
public static class FhirApiModule
{
    /// <summary>
    /// 読みの処理と、内蔵のクライアント zero-care-support に結び付けた <see cref="IFhirReadPort"/> を登録する。
    /// Kernel・Audit・Access・Patients・Reception の登録の後に呼ぶ。
    /// </summary>
    public static IServiceCollection AddFhirApiModule(this IServiceCollection services)
    {
        services.AddScoped<FhirReadService>();
        services.AddScoped<IFhirReadPort, ZeroCareSupportReadPort>();
        return services;
    }

    /// <summary>HTTP の口は、この設計では足さない（7.3節）。</summary>
    public static IEndpointRouteBuilder MapFhirApiEndpoints(this IEndpointRouteBuilder api) => api;

    /// <summary>表を持たないので何もしない。</summary>
    public static System.Threading.Tasks.Task MigrateAsync(string migrationConnectionString, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(migrationConnectionString);
        return System.Threading.Tasks.Task.CompletedTask;
    }
}
