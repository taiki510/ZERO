using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Zero.CareSupport.Fhir;
using Zero.Kernel;
using Zero.Kernel.Settings;
using Zero.Modules.Access;

namespace Zero.Modules.CareSupport;

/// <summary>
/// 診療支援層の宿主のモジュール（docs/specs/care-followup.md、ADR-0027）。継続管理の台帳・作業・割当と引継ぎ・連絡・抽出の実行を care スキーマに持ち、
/// API・認可・監査・設定を持つ。本体の診療のモジュールを参照せず、本体の診療の情報は FHIR R4 の読みの口（連携元）からだけ読む。
/// 本体への書き戻し（ADR-0007 の拡張）は作らない。
/// </summary>
public static class CareSupportModule
{
    /// <summary>このモジュールが所有するDBスキーマ。</summary>
    public const string Schema = "care";

    /// <summary>
    /// Kernel の作業の単位の接続を使う。AddZeroKernel と AddAuditModule・AddTenancyModule・AddAccessModule の後に呼ぶ。
    /// 連携元の構成（CareSupport:Sources）を読み、架空の連携元が Development・Testing 以外で構成されていれば、ここで起動を止める（4.3節）。
    /// </summary>
    public static IServiceCollection AddCareSupportModule(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var sources = CareSourceConfigurations.ReadAndValidate(configuration, environment);
        services.AddTenantScopedDbContext<CareSupportDbContext>(
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", Schema),
            options => options.UseSnakeCaseNamingConvention());
        services.AddSingleton(sources);
        services.AddSingleton<FixtureClinicalSourceStore>();
        services.AddScoped<CareDb>();
        services.AddScoped<CareSourceResolver>();
        services.AddScoped<CareSettingStore>();
        services.AddScoped<ITenantSettingWriter>(sp => sp.GetRequiredService<CareSettingStore>());
        services.AddScoped<ITenantSettingListing>(sp => sp.GetRequiredService<CareSettingStore>());
        services.AddScoped<ExtractionService>();
        return services;
    }

    /// <summary>継続管理の API を足す（/api の下の /care）。e2e 用の口（/dev/care-source）は Development・Testing のときだけ足す（9.4節）。</summary>
    public static IEndpointRouteBuilder MapCareSupportEndpoints(this IEndpointRouteBuilder api, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(environment);
        var care = api.MapGroup("/care");
        care.MapGet("/conditions", CareReadEndpoints.ConditionsAsync).RequireOperation(Operation.CareTaskRead);
        care.MapGet("/tasks", CareReadEndpoints.ListAsync).RequireOperation(Operation.CareTaskRead);
        care.MapGet("/metrics", CareMetricsEndpoints.MetricsAsync).RequireOperation(Operation.CareTaskRead);
        care.MapGet("/tasks/{taskId}", CareReadEndpoints.DetailAsync).RequireOperation(Operation.CareTaskRead);
        care.MapGet("/tasks/{taskId}/fhir", CareReadEndpoints.FhirAsync).RequireOperation(Operation.CareTaskRead);
        care.MapGet("/staff-candidates", CareReadEndpoints.StaffCandidatesAsync).RequireOperation(Operation.CareTaskHandle);
        care.MapGet("/extraction-runs/latest", CareReadEndpoints.LatestRunAsync).RequireOperation(Operation.CareTaskRead);
        care.MapPost("/extraction-runs", CareReadEndpoints.ExtractAsync).RequireOperation(Operation.CareExtractionRun);

        // 患者の鍵で引く読みの口は、読むだけでも POST にして条件を本文に入れる（患者番号を URL に出さない。8.1節の注）。
        care.MapPost("/enrollments/search", CareEnrollmentEndpoints.SearchAsync).RequireOperation(Operation.CareTaskRead);
        care.MapPost("/source-patients/lookup", CareEnrollmentEndpoints.LookupAsync).RequireOperation(Operation.CareEnrollmentManage);
        care.MapPost("/enrollments", CareEnrollmentEndpoints.CreateAsync).RequireOperation(Operation.CareEnrollmentManage);
        care.MapPost("/enrollments/{enrollmentId}/primary-staff", CareEnrollmentEndpoints.PrimaryStaffAsync).RequireOperation(Operation.CareEnrollmentManage);
        care.MapPost("/enrollments/{enrollmentId}/end", CareEnrollmentEndpoints.EndAsync).RequireOperation(Operation.CareEnrollmentManage);

        care.MapPost("/tasks/{taskId}/assignment", CareTaskEndpoints.AssignAsync).RequireOperation(Operation.CareTaskHandle);
        care.MapPost("/tasks/{taskId}/contacts", CareTaskEndpoints.ContactAsync).RequireOperation(Operation.CareTaskHandle);
        care.MapPost("/tasks/{taskId}/contacts/{attemptId}/retraction", CareTaskEndpoints.RetractAsync).RequireOperation(Operation.CareTaskHandle);
        care.MapPost("/tasks/{taskId}/close", CareTaskEndpoints.CloseAsync).RequireOperation(Operation.CareTaskHandle);
        care.MapPost("/tasks/{taskId}/cancel", CareTaskEndpoints.CancelAsync).RequireOperation(Operation.CareTaskHandle);

        if (CareSourceConfigurations.AllowsFixture(environment))
        {
            var dev = api.MapGroup("/dev/care-source");
            dev.MapPost("/bundles", CareDevEndpoints.LoadAsync).RequireOperation(Operation.CareEnrollmentManage)
                .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1024 * 1024));
            dev.MapPut("/availability", CareDevEndpoints.AvailabilityAsync).RequireOperation(Operation.CareEnrollmentManage);
        }

        return api;
    }

    /// <summary>このモジュールのDBスキーマを最新にする。移行用の接続（zero_owner）で動く。</summary>
    public static async Task MigrateAsync(string migrationConnectionString, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(migrationConnectionString);
        var options = new DbContextOptionsBuilder<CareSupportDbContext>();
        CareSupportDbContext.Configure(options, migrationConnectionString);
        await using var db = new CareSupportDbContext(options.Options);
        await db.Database.MigrateAsync(cancellationToken);
    }
}
