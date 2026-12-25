using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel;
using Zero.Kernel.Data;
using Zero.Kernel.Settings;
using Zero.Modules.Orders;
using Zero.Modules.Reception;

namespace Zero.Modules.Documents;

/// <summary>
/// 文書のモジュール（docs/specs/documents.md、ADR-0063、#550）。様式（療養計画書・紹介状など）、文書の下書きと確定した版、出所からの差し込み、訂正・取消・破棄、
/// 出所が変わった知らせ、印刷と交付の記録を持つ。確定したものは記録と同じく上書きできない。
/// </summary>
public static partial class DocumentsModule
{
    /// <summary>このモジュールが所有するDBスキーマ。</summary>
    public const string Schema = "documents";

    /// <summary>守る列の書き換え・削除を拒むトリガーが出す SQLSTATE（5.2・5.3節）。</summary>
    public const string GuardTriggerSqlState = "ZR001";

    /// <summary>確定・破棄した下書きへの書き込みを拒むトリガーが出す SQLSTATE（5.3節）。</summary>
    public const string ClosedDraftSqlState = "ZR002";

    /// <summary>版ができた後の中身の追加と、追記だけの表の書き換え・削除を拒むトリガーが出す SQLSTATE（5.2・5.5節）。</summary>
    public const string SealedSqlState = "ZR003";

    /// <summary>取消・破棄の守り（取消した文書への版、訂正中の取消など）を拒むトリガーが出す SQLSTATE（5.5節）。</summary>
    public const string CancellationGuardSqlState = "ZR004";

    /// <summary>
    /// 行の追加だけを許す表（スキーマの名前つき）。本番の起動時の確かめ（DatabaseRoleGuard）が、アプリのロールの権限がこれより広くないことを照らす。
    /// </summary>
    public static readonly IReadOnlyList<string> AppendOnlyTables =
    [
        "documents.template_version", "documents.template_field", "documents.template_choice", "documents.template_field_lab_item", "documents.document",
        "documents.document_version", "documents.version_field", "documents.version_choice", "documents.version_source", "documents.draft_discard",
        "documents.document_cancellation", "documents.document_notice_ack", "documents.document_print", "documents.document_handover", "documents.setting_change",
    ];

    public static IServiceCollection AddDocumentsModule(this IServiceCollection services)
    {
        services.AddTenantScopedDbContext<DocumentsDbContext>(
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", Schema),
            options => options.UseSnakeCaseNamingConvention());
        services.AddScoped<DocumentsDb>();
        services.AddScoped<DocumentStore>();
        services.AddScoped<SourceReader>();
        services.AddScoped<TemplateService>();
        services.AddScoped<DocumentReader>();
        services.AddScoped<DocumentService>();
        services.AddScoped<HandoverMethodService>();
        // 見直しの月数（6.10）。設定の口が、持ち主のモジュールの置き場所に書く（ADR-0014）。
        services.AddScoped<DocumentsSettingStore>();
        services.AddScoped<ITenantSettingWriter>(sp => sp.GetRequiredService<DocumentsSettingStore>());
        services.AddScoped<ITenantSettingListing>(sp => sp.GetRequiredService<DocumentsSettingStore>());
        // 受付の取消の口（生きている文書があれば止める。documents.md 6.6）と、受付に残るものの一覧（reception-list-remaining.md 5.2）。
        services.AddScoped<DocumentEncounterWork>();
        services.AddScoped<IEncounterRecordPresence>(sp => sp.GetRequiredService<DocumentEncounterWork>());
        services.AddScoped<IEncounterOpenWork>(sp => sp.GetRequiredService<DocumentEncounterWork>());
        // 結び付けの取消の知らせが挙げる、文書の版（6.7。lab-results-review.md 6.7）。
        services.AddScoped<ILabResultDocumentUses, LabResultDocumentUses>();
        return services;
    }

    public static IEndpointRouteBuilder MapDocumentsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        TemplateEndpoints.Map(endpoints);
        HandoverMethodEndpoints.Map(endpoints);
        DocumentEndpoints.Map(endpoints);
        return endpoints;
    }

    /// <summary>移行を当てる（所有者の接続で、別プロセスのコマンドだけが呼ぶ）。</summary>
    public static async Task MigrateAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        var options = new DbContextOptionsBuilder<DocumentsDbContext>();
        DocumentsDbContext.Configure(options, connectionString);
        await using var db = new DocumentsDbContext(options.Options);
        await db.Database.MigrateAsync(cancellationToken);
    }
}
