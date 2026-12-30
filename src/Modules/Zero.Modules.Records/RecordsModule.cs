using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel;
using Zero.Kernel.Data;
using Zero.Modules.Reception;

namespace Zero.Modules.Records;

/// <summary>
/// 診療録のモジュール（docs/specs/visit-flow.md 4.1節、ADR-0023・ADR-0024）。記録・下書き・確定した版を持つ。M2.5 は医師の SOAP だけ。
/// 訂正・取消・下書きの破棄・書き直し・版の閲覧は #422（docs/specs/record-corrections.md、ADR-0037）。追記・テンプレート・値の引用・要約値は持たない（M3）。
/// </summary>
public static class RecordsModule
{
    /// <summary>このモジュールが所有するDBスキーマ。</summary>
    public const string Schema = "records";

    /// <summary>
    /// record_draft の守る列（tenant_id・record_id・version_number・patient_id・author）の書き換えを拒むトリガーが出す SQLSTATE
    /// （visit-flow.md 5節の共通の決まり）。受付の同じ形のトリガー（<see cref="ReceptionModule.GuardTriggerSqlState"/>）と同じ意味なので同じ符号にする。
    /// 主キー・外部キー・行単位のセキュリティの誤り（23505・23503・42501）と見分けるため、独自の符号にする。
    /// </summary>
    public const string GuardTriggerSqlState = "ZR001";

    /// <summary>
    /// 追記だけの表（zero_app に UPDATE・DELETE・TRUNCATE・TRIGGER を与えない）。起動時の確かめ（Zero.Api の DatabaseRoleGuard の条件7）が、
    /// 監査ログの表と合わせて確かめる（visit-flow.md 5.2節、docs/specs/db-roles.md 7節への答え）。関門のファイルの性格の一覧と同じであることを試験が確かめる。
    /// </summary>
    public static readonly IReadOnlyList<string> AppendOnlyTables =
    [
        "records.clinical_record", "records.record_version", "records.record_voiding", "records.record_draft_discard",
        // 予診と測定の項目の変更の履歴（#531、preinterview.md 5.1節）
        "records.preinterview", "records.preinterview_version", "records.preinterview_measurement", "records.preinterview_voiding", "records.measurement_item_change",
        // 栄養指導の記録の既読と取消の確かめ（#538、nutrition-records.md 5.1・5.4）
        "records.nutrition_record_read", "records.nutrition_record_void_ack",
        // 確定した版の引用（#535、record-quotations.md 5.1）
        "records.record_version_quotation",
        // 記録の版を刷った事実（#550、documents.md 7.4.4）
        "records.record_version_print", "records.record_version_print_lab_link",
    ];

    /// <summary>
    /// 所有者のトリガー（取消・版・下書き・書き直しの守り。docs/specs/record-corrections.md 5.4）が出す SQLSTATE。
    /// </summary>
    public const string CorrectionGuardSqlState = "ZR002";

    /// <summary>
    /// 確定した版の引用の封（既にある版に引用を足す・確定した版の引用を書き換える・消す）を拒む所有者のトリガーが出す SQLSTATE
    /// （docs/specs/record-quotations.md 5.1。処方の中身の封と同じ意味なので同じ符号）。
    /// </summary>
    public const string QuotationSealedSqlState = "ZR003";

    /// <summary>記録ごとの勧告ロックの鍵の種（hashtextextended の第2引数。移行のトリガーと同じ値。record-corrections.md 5.4）。</summary>
    internal const long RecordLockSeed = 422;

    /// <summary>Kernel の作業の単位の接続を使う。AddReceptionModule の後に呼ぶ。</summary>
    public static IServiceCollection AddRecordsModule(this IServiceCollection services)
    {
        services.AddTenantScopedDbContext<RecordsDbContext>(
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", Schema),
            options => options.UseSnakeCaseNamingConvention());
        services.AddScoped<RecordStore>();
        services.AddScoped<IEncounterRecordPresence>(sp => sp.GetRequiredService<RecordStore>());
        services.AddScoped<IEncounterRecordFacts>(sp => sp.GetRequiredService<RecordStore>());
        services.AddScoped<IEncounterRecordStateSource>(sp => sp.GetRequiredService<RecordStore>());

        // 予診（#531、docs/specs/preinterview.md）。受付の取消を止める口は医師の記録と別の実装（種類 preinterview。6.7）。時系列の口を足す（6.8）。
        services.AddScoped<PreinterviewStore>();
        services.AddScoped<IEncounterRecordPresence>(sp => sp.GetRequiredService<PreinterviewStore>());
        services.AddScoped<IPatientTimelineSource, PreinterviewTimelineSource>();

        // O欄への引用（#535、docs/specs/record-quotations.md）。検査結果の側はオーダーが IQuotableLabValues を実装する。
        services.AddScoped<QuotationStore>();

        // 結び付けの取消の知らせに、引用した記録の版と刷った事実を添える口（#550 の D、documents.md 7.4.4）。オーダーが読む。
        services.AddScoped<IRecordVersionLabUses, RecordVersionLabUses>();

        // 文書（#550、docs/specs/documents.md 4節）が使う、予診の測定値と測定の項目の読み。
        services.AddScoped<IQuotablePreinterviewValues, QuotablePreinterviewValues>();
        services.AddScoped<IMeasurementItemCatalog, MeasurementItemCatalog>();
        services.AddScoped<Zero.Kernel.Settings.ISecurityReviewContributor, MeasurementItemReview>(); // 安全設定の差の一覧（#84 の実装F）

        // 栄養指導の記録（#538、docs/specs/nutrition-records.md 4.2）。依頼の側（オーダー）が読む口。
        services.AddScoped<NutritionRecordStore>();
        services.AddScoped<INutritionRecordFacts>(sp => sp.GetRequiredService<NutritionRecordStore>());
        services.AddScoped<IEncounterRecordPresence>(sp => sp.GetRequiredService<NutritionRecordStore>()); // 受付の取消を止める口（種類 nutrition_record。7.7 の A5）

        // 記録のひな形（#547、docs/specs/record-templates.md）。
        services.AddScoped<RecordTemplateStore>();

        // 受付に残る記録・予診の種類と件数（#545、reception-list-remaining.md 4.4・5.2。表示のための口）。
        services.AddScoped<IEncounterOpenWork, RecordOpenWork>();
        return services;
    }

    /// <summary>
    /// 記録のモジュールが頼る口（処方の下書きの有無。<see cref="IEncounterOpenOrderDrafts"/>）の実装が登録されているかを確かめる。なければ起動を止める
    /// （docs/specs/prescriptions.md 4.2節。なければ「下書きなし」と読んで記録を確定させてしまうため）。
    /// </summary>
    public static void EnsureDependenciesRegistered(IServiceProviderIsService services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!services.IsService(typeof(IEncounterOpenOrderDrafts)))
        {
            throw new InvalidOperationException($"記録のモジュールが頼る {nameof(IEncounterOpenOrderDrafts)} の実装が登録されていません（prescriptions.md 4.2節）。");
        }

        // 栄養指導の記録を依頼に結び付けるときの患者の照合に要る（nutrition-records.md 4.2）。なければ照合できないので止める。
        if (!services.IsService(typeof(INutritionRequestLinks)))
        {
            throw new InvalidOperationException($"記録のモジュールが頼る {nameof(INutritionRequestLinks)} の実装が登録されていません（nutrition-records.md 4.2節）。");
        }

        // 検査結果の引用の照らしに要る（record-quotations.md 4.2）。なければ候補が黙って空になるので止める。
        if (!services.IsService(typeof(IQuotableLabValues)))
        {
            throw new InvalidOperationException($"記録のモジュールが頼る {nameof(IQuotableLabValues)} の実装が登録されていません（record-quotations.md 4.2節）。");
        }

        // 前の受診の処方の読みに要る（record-history.md 7.5）。なければ処方が黙って出ず「処方なし」と読まれるので止める。
        if (!services.IsService(typeof(IVisitPrescriptions)))
        {
            throw new InvalidOperationException($"記録のモジュールが頼る {nameof(IVisitPrescriptions)} の実装が登録されていません（record-history.md 7.5節）。");
        }
    }

    /// <summary>記録のAPIを足す（/api の下に）。</summary>
    public static IEndpointRouteBuilder MapRecordsEndpoints(this IEndpointRouteBuilder api)
    {
        RecordsEndpoints.Map(api);
        return api;
    }

    /// <summary>
    /// 開発用の架空の医療機関に、7つの標準の測定の項目を範囲なしで入れる（足りない種類だけ。preinterview.md 5.2、#531）。所有者の接続で動く。
    /// 本物の医療機関では管理者が POST /api/admin/measurement-items/standard で入れる。
    /// </summary>
    internal static Task<int> SeedDevelopmentMeasurementItemsAsync(string ownerConnectionString, TenantId tenant, CancellationToken cancellationToken = default) =>
        SeedAsync(ownerConnectionString, tenant, async db =>
        {
            await RecordStore.LockMeasurementItemsAsync(db, tenant, cancellationToken);
            return (await RecordsEndpoints.AddStandardItemsAsync(db, cancellationToken)).Count;
        }, cancellationToken);

    /// <summary>開発用の架空の医療機関に、架空の記録のひな形を足りないものだけ入れる（record-templates.md 16節の A、#547）。所有者の接続で動く。</summary>
    internal static Task<int> SeedDevelopmentRecordTemplatesAsync(
        string ownerConnectionString, TenantId tenant, StaffId admin, CancellationToken cancellationToken = default) =>
        SeedAsync(ownerConnectionString, tenant, db => RecordTemplateDevelopmentSeed.AddAsync(db, admin, cancellationToken), cancellationToken);

    private static async Task<int> SeedAsync(
        string ownerConnectionString, TenantId tenant, Func<RecordsDbContext, Task<int>> add, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnectionString);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Zero"] = ownerConnectionString })
            .Build();
        var services = new ServiceCollection();
        services.AddZeroKernel(configuration);
        services.AddTenantScopedDbContext<RecordsDbContext>(
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", Schema),
            options => options.UseSnakeCaseNamingConvention());
        services.AddLogging();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(cancellationToken);
        var added = await add(scope.ServiceProvider.GetRequiredService<RecordsDbContext>());
        await unitOfWork.CommitAsync(cancellationToken);
        return added;
    }

    /// <summary>このモジュールのDBスキーマを最新にする。移行用の接続（zero_owner）で動く。受付のスキーマの後に呼ぶ。</summary>
    public static async Task MigrateAsync(string migrationConnectionString, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(migrationConnectionString);
        var options = new DbContextOptionsBuilder<RecordsDbContext>();
        RecordsDbContext.Configure(options, migrationConnectionString);
        await using var db = new RecordsDbContext(options.Options);
        await db.Database.MigrateAsync(cancellationToken);
    }
}
