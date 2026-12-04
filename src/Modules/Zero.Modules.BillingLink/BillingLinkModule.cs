using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Reception;

namespace Zero.Modules.BillingLink;

/// <summary>
/// 会計連携のモジュール（docs/specs/visit-flow.md 4.1節、billing-link.md、ADR-0006・ADR-0023）。患者の対応、送信の台帳（操作・試行・結果）、
/// 連携の状態、差し替えられる部品の口（<see cref="IReceiptSystemAdapter"/>）を持つ。部品の実装は持たない（Zero.Api が設定で選んで登録する）。
/// 送信は職員の操作だけで、自動で送る仕組みは作らない（REQ-501 の2。M2.5）。
/// </summary>
public static class BillingLinkModule
{
    /// <summary>このモジュールが所有するDBスキーマ。</summary>
    public const string Schema = "billing_link";

    /// <summary>
    /// 追記だけの表（zero_app に UPDATE・DELETE・TRUNCATE・TRIGGER を与えない。visit-flow.md 5.3）。起動時の確かめ（Zero.Api の DatabaseRoleGuard の条件7）が、
    /// 監査ログ・診療録の表と合わせて確かめる。関門のファイルの性格の一覧（確定版・保存期間あり）と合わせることは試験が確かめる。
    /// </summary>
    public static readonly IReadOnlyList<string> AppendOnlyTables =
    [
        "billing_link.patient_link", "billing_link.patient_link_current", "billing_link.submission", "billing_link.submission_attempt",
        "billing_link.submission_attempt_result",
    ];

    /// <summary>
    /// Kernel の作業の単位の接続を使う。AddRecordsModule の後に呼ぶ。部品の上限（BillingLink:AdapterTimeout）などが範囲の外なら起動を止める。
    /// 部品（<see cref="IReceiptSystemAdapter"/>）は別に登録する（登録がなければ <see cref="EnsureAdapterRegistered"/> が起動を止める）。
    /// </summary>
    public static IServiceCollection AddBillingLinkModule(this IServiceCollection services, IConfiguration configuration)
    {
        var options = BillingLinkOptions.Read(configuration);
        services.AddSingleton(options);
        services.AddTenantScopedDbContext<BillingLinkDbContext>(
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", Schema),
            o => o.UseSnakeCaseNamingConvention());
        services.AddScoped<SubmissionLedger>();
        services.AddScoped<IEncounterBillingStatusSource>(sp => sp.GetRequiredService<SubmissionLedger>());
        services.AddScoped<AdapterInvoker>();
        services.AddScoped<BillingOperations>();
        return services;
    }

    /// <summary>部品の登録がなければ起動を止める（visit-flow.md 4.1・7.4）。起動時に相手へはつながない（相手が止まっていても起動する。billing-link.md 8節）。</summary>
    public static void EnsureAdapterRegistered(IServiceProviderIsService services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!services.IsService(typeof(IReceiptSystemAdapter)))
        {
            throw new InvalidOperationException("会計連携の部品（IReceiptSystemAdapter）が登録されていません。設定 BillingLink:Adapter を確かめてください（visit-flow.md 7.4）。");
        }
    }

    /// <summary>会計連携のAPIを足す（/api の下に。visit-flow.md 7.3）。</summary>
    public static IEndpointRouteBuilder MapBillingLinkEndpoints(this IEndpointRouteBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/patients/{patientId}/receipt-system-link", (PatientId patientId, BillingOperations ops, CancellationToken ct) => ops.GetLinkAsync(patientId, ct))
            .RequireOperation(Operation.BillingOperateView);
        api.MapPost("/patients/{patientId}/receipt-system-link", (PatientId patientId, JsonElement body, BillingOperations ops, CancellationToken ct) => ops.LinkAsync(patientId, body, ct))
            .RequireOperation(Operation.BillingOperate);
        api.MapPost("/encounters/{encounterId}/billing-submissions", (EncounterId encounterId, JsonElement body, BillingOperations ops, CancellationToken ct) => ops.SubmitAsync(encounterId, body, ct))
            .RequireOperation(Operation.BillingOperate);
        api.MapGet("/encounters/{encounterId}/billing-submissions", (EncounterId encounterId, BillingOperations ops, CancellationToken ct) => ops.GetLedgerAsync(encounterId, ct))
            .RequireOperation(Operation.BillingOperateView);
        api.MapPost("/billing-submissions/{submissionId}/inquiries", (BillingSubmissionId submissionId, JsonElement body, BillingOperations ops, CancellationToken ct) => ops.InquireAsync(submissionId, body, ct))
            .RequireOperation(Operation.BillingOperate);
        api.MapPost("/billing-submissions/{submissionId}/resends", (BillingSubmissionId submissionId, JsonElement body, BillingOperations ops, CancellationToken ct) => ops.ResendAsync(submissionId, body, ct))
            .RequireOperation(Operation.BillingOperate);
        return api;
    }

    /// <summary>このモジュールのDBスキーマを最新にする。移行用の接続（zero_owner）で動く。記録のスキーマの後に呼ぶ。</summary>
    public static async Task MigrateAsync(string migrationConnectionString, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(migrationConnectionString);
        var options = new DbContextOptionsBuilder<BillingLinkDbContext>();
        BillingLinkDbContext.Configure(options, migrationConnectionString);
        await using var db = new BillingLinkDbContext(options.Options);
        await db.Database.MigrateAsync(cancellationToken);
    }
}
