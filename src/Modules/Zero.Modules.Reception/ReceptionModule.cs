using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Zero.Kernel.Tenancy;
using Zero.Kernel;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Modules.Patients;

namespace Zero.Modules.Reception;

/// <summary>
/// 受付のモジュール（docs/specs/visit-flow.md 4.1節、ADR-0023）。受付（来院の単位）、診療科の一覧、受付の状態と遷移の規則、受付一覧を持つ。
/// 予約（docs/specs/appointments.md。#345 で表と API。受付との結び付けは T-2）も持つ。手での状態の戻し・絞り込み・自動の反映は持たない（M3。visit-flow.md 10節）。
/// </summary>
public static class ReceptionModule
{
    /// <summary>このモジュールが所有するDBスキーマ。</summary>
    public const string Schema = "reception";

    /// <summary>
    /// 起動時の確かめ（DatabaseRoleGuard の条件7）で、実行用の利用者が UPDATE・DELETE・TRUNCATE・TRIGGER を持たないことを確かめる追記だけの表。
    /// 診療科の変更の記録（#1635）と、問診の確定版の表（docs/specs/questionnaire-intake.md 5.1〜5.6。#546）。questionnaire_item・questionnaire_state は UPDATE を持つので載せない。
    /// </summary>
    public static readonly IReadOnlyList<string> AppendOnlyTables =
    [
        "reception.department_change",
        "reception.questionnaire",
        "reception.questionnaire_change",
        "reception.questionnaire_item_change",
        "reception.questionnaire_link",
        "reception.questionnaire_unlink",
        "reception.questionnaire_entry_version",
        "reception.questionnaire_answer",
        "reception.questionnaire_image",
        "reception.questionnaire_image_content",
        "reception.questionnaire_image_removal",
        "reception.questionnaire_confirmation",
    ];

    /// <summary>
    /// encounter_state の守る列（tenant_id・encounter_id）の書き換えを拒むトリガーが出す SQLSTATE（visit-flow.md 5節の共通の決まり）。
    /// 主キー・外部キー・行単位のセキュリティの誤り（23505・23503・42501）と見分けるため、独自の符号にする。
    /// </summary>
    public const string GuardTriggerSqlState = "ZR001";

    /// <summary>Kernel の作業の単位の接続を使う。AddZeroKernel と AddAuditModule・AddAccessModule・AddPatientsModule の後に呼ぶ。</summary>
    public static IServiceCollection AddReceptionModule(this IServiceCollection services)
    {
        // 診療日は Asia/Tokyo の固定（visit-flow.md 13節の1）。引けなければ起動しない（今日の判定を誤るより止める）。
        _ = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");
        services.AddTenantScopedDbContext<ReceptionDbContext>(
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", Schema),
            options => options.UseSnakeCaseNamingConvention());
        services.AddScoped<EncounterStore>();
        services.AddScoped<AppointmentStore>(sp => sp.GetRequiredService<EncounterStore>().Appointments);
        services.AddScoped<IEncounterProgress>(sp => sp.GetRequiredService<EncounterStore>());
        services.AddScoped<IEncounterCreation, EncounterCreation>();
        services.AddScoped<IEncounterCancellation, EncounterCancellation>();
        services.AddScoped<IEncounterDirectory>(sp => sp.GetRequiredService<EncounterStore>());
        services.AddScoped<IDepartmentDirectory>(sp => sp.GetRequiredService<EncounterStore>());
        services.AddScoped<IPatientVisitInfo>(sp => sp.GetRequiredService<EncounterStore>());
        services.AddScoped<IAppointmentSchedule>(sp => sp.GetRequiredService<EncounterStore>()); // 管理栄養士の一覧（#537、lab-orders-and-nutrition-requests.md 4.2節）
        // 受付一覧の残り（#545、docs/specs/reception-list-remaining.md）：一覧の組み立て（一覧と読み直しの口が共有）と、状態の表示名の設定。
        services.AddScoped<ReceptionListBuilder>();
        services.AddScoped<IEncounterInsuranceSelectionReader, EncounterInsuranceSelectionReader>(); // 処方箋に刷る保険（#541、prescription-slips.md 4.2）
        services.AddScoped<ReceptionSettingStore>();
        services.AddScoped<Zero.Kernel.Settings.ITenantSettingWriter>(sp => sp.GetRequiredService<ReceptionSettingStore>());
        services.AddScoped<Zero.Kernel.Settings.ITenantSettingListing>(sp => sp.GetRequiredService<ReceptionSettingStore>());
        // 次回の目安の判定のための予約・受付の事実の読み（#539、next-visit-guide.md 4.2）。受付一覧の「次の予約」も同じ定義で読む。
        services.AddScoped<NextVisitFactsStore>();
        services.AddScoped<INextVisitFacts>(sp => sp.GetRequiredService<NextVisitFactsStore>());
        // 問診の取り込みと確認（#546、docs/specs/questionnaire-intake.md）。生きている問診のある受付は取り消せない（6.8）。
        services.AddScoped<Questionnaires.QuestionnaireStore>();
        services.AddScoped<Questionnaires.QuestionnaireViews>();
        services.AddScoped<Questionnaires.QuestionnaireOpenToken>();
        services.AddScoped<Questionnaires.QuestionnaireDeps>();
        services.AddScoped<IEncounterRecordPresence, Questionnaires.QuestionnairePresence>();
        services.AddScoped<StandardApiReceptionReads>();
        services.AddScoped<IStandardApiAppointmentReads>(sp => sp.GetRequiredService<StandardApiReceptionReads>());
        services.AddScoped<IStandardApiEncounterReads>(sp => sp.GetRequiredService<StandardApiReceptionReads>());
        return services;
    }

    /// <summary>
    /// 受付が頼る口（記録の有無・会計連携の状態）が DI に登録されているかを確かめる。足りなければ起動を止める（visit-flow.md 4.1節）。
    /// 記録の有無が分からないまま受付を取り消させないため。
    /// </summary>
    public static void EnsureDependenciesRegistered(IServiceProviderIsService services)
    {
        ArgumentNullException.ThrowIfNull(services);
        // 手での戻しの止め（会計連携）と、受付に残るもの（記録・指示）の口も、なければ起動を止める（#545、reception-list-remaining.md 5.2）。
        foreach (var type in new[]
                 {
                     typeof(IEncounterRecordPresence), typeof(IEncounterBillingStatusSource), typeof(IEncounterRecordStateSource), typeof(IEncounterReceiptCancellationCheck),
                     typeof(IEncounterOrderStateSource), typeof(IEncounterRevertBlockers), typeof(IEncounterOpenWork),
                 })
        {
            if (!services.IsService(type))
            {
                throw new InvalidOperationException($"受付のモジュールが頼る {type.Name} の実装が登録されていません（visit-flow.md 4.1節）。");
            }
        }
    }

    /// <summary>受付のAPIを足す（/api の下に）。</summary>
    public static IEndpointRouteBuilder MapReceptionEndpoints(this IEndpointRouteBuilder api)
    {
        ReceptionEndpoints.Map(api);
        DepartmentEndpoints.Map(api);
        EncounterRevertEndpoints.Map(api);
        ReceptionListEndpoints.Map(api);
        EncounterInsuranceEndpoints.Map(api);
        AppointmentEndpoints.Map(api);
        Questionnaires.QuestionnaireEndpoints.Map(api);
        return api;
    }

    /// <summary>このモジュールのDBスキーマを最新にする。移行用の接続（zero_owner）で動く。</summary>
    public static async Task MigrateAsync(string migrationConnectionString, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(migrationConnectionString);
        var options = new DbContextOptionsBuilder<ReceptionDbContext>();
        ReceptionDbContext.Configure(options, migrationConnectionString);
        await using var db = new ReceptionDbContext(options.Options);
        await db.Database.MigrateAsync(cancellationToken);
    }

    /// <summary>開発用の架空の診療科（--seed-dev-data。visit-flow.md 5.1節）。符号・名前・並び順。</summary>
    internal static readonly IReadOnlyList<(string Code, string Name, int Order)> DevelopmentDepartments =
    [
        ("01", "内科", 1),
        ("03", "糖尿病内科", 2),
    ];

    /// <summary>
    /// 開発・試験の構成でだけ使う：医療機関に架空の診療科を入れる。既にある符号は入れ直さない（何度実行しても同じ）。
    /// 所有者の接続で動き、Kernel の作業の単位と ITenantContext をそのまま使って、行単位のセキュリティの下で1つの医療機関だけを扱う
    /// （Access の運用者の手順と同じ形。tenant-isolation.md 3.4節）。internal（Zero.Api にだけ見せる）。
    /// </summary>
    internal static async Task<int> SeedDevelopmentDepartmentsAsync(string ownerConnectionString, TenantId tenant, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnectionString);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Zero"] = ownerConnectionString })
            .Build();
        var services = new ServiceCollection();
        services.AddZeroKernel(configuration);
        services.AddTenantScopedDbContext<ReceptionDbContext>(
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", Schema),
            options => options.UseSnakeCaseNamingConvention());
        services.AddLogging();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(cancellationToken);
        var db = scope.ServiceProvider.GetRequiredService<ReceptionDbContext>();
        var existing = await db.Departments.AsNoTracking().Select(d => d.Code).ToListAsync(cancellationToken);
        var added = 0;
        foreach (var (code, name, order) in DevelopmentDepartments.Where(d => !existing.Contains(d.Code)))
        {
            db.Departments.Add(new DepartmentRow { Id = DepartmentId.New(), Code = code, Name = name, DisplayOrder = order, Active = true });
            added++;
        }

        await db.SaveChangesAsync(cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
        return added;
    }

    /// <summary>
    /// 開発・試験の構成でだけ使う：医療機関の有効な診療科のIDと符号（開発用データの投入が、会計連携の診療科の対応を入れるため。#427）。
    /// 所有者の接続で、行単位のセキュリティの下で1つの医療機関だけを読む。internal（Zero.Api にだけ見せる）。
    /// </summary>
    internal static async Task<IReadOnlyList<(DepartmentId Id, string Code)>> ListActiveDepartmentsAsync(string ownerConnectionString, TenantId tenant, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnectionString);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Zero"] = ownerConnectionString })
            .Build();
        var services = new ServiceCollection();
        services.AddZeroKernel(configuration);
        services.AddTenantScopedDbContext<ReceptionDbContext>(
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", Schema),
            options => options.UseSnakeCaseNamingConvention());
        services.AddLogging();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(cancellationToken);
        var db = scope.ServiceProvider.GetRequiredService<ReceptionDbContext>();
        var rows = await db.Departments.AsNoTracking().Where(d => d.Active).OrderBy(d => d.DisplayOrder).Select(d => new { d.Id, d.Code }).ToListAsync(cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
        return rows.Select(r => (r.Id, r.Code)).ToList();
    }
}
