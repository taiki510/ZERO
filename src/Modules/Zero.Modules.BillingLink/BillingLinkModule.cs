using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Reception;

namespace Zero.Modules.BillingLink;

/// <summary>
/// 会計連携のモジュール（docs/specs/visit-flow.md 4.1節、billing-link.md、ADR-0006・ADR-0023）。患者の対応、送信の台帳（操作・試行・結果）、
/// 連携の状態、差し替えられる部品の口（<see cref="IReceiptSystemAdapter"/>）を持つ。部品の実装は持たない（Zero.Api が設定で選んで登録する）。
/// 送信は職員の操作のほか、BL-8（#434）から背景の処理（「他端末使用中」の自動の送り直し・医師の確定と同時の送信・照合の定時実行）が同じ手順の中心を呼ぶ（ADR-0038）。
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
        "billing_link.submission_attempt_result", "billing_link.physician_link", "billing_link.department_link", "billing_link.visit_link", "billing_link.setting_change",
        "billing_link.receipt_visit_list_view", "billing_link.submission_drug_item", "billing_link.submission_drug_item_timing", "billing_link.submission_disease_item",
        "billing_link.awaiting_billing_mark",
        "billing_link.manual_resolution", "billing_link.reconciliation_run", "billing_link.reconciliation_item",
        "billing_link.auto_send_request", "billing_link.auto_send_outcome", "billing_link.auto_resend_stop",
        "billing_link.settlement_inquiry", "billing_link.settlement_invoice", "billing_link.settlement_confirmation", "billing_link.settlement_confirmed_invoice",
        "billing_link.insurance_combination_link", "billing_link.insurance_combination_member", "billing_link.insurance_combination_link_removal",
        "billing_link.submission_lab_item", "billing_link.submission_nutrition_item",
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
        services.AddScoped<EncounterLedgerReader>();
        services.AddScoped<IEncounterReceiptCancellationCheck, ReceiptCancellationCheck>();
        services.AddScoped<IEncounterRevertBlockers, RevertBlockers>(); // 受付の手での戻しを会計連携の台帳で止める（#545、reception-list-remaining.md 5.2）
        services.AddScoped<Zero.Modules.Orders.IDiseaseSubmissionFacts, DiseaseSubmissionFacts>(); // 病名の版を送った受付（diseases.md 15.4。#470）
        services.AddScoped<CorrectionOperations>();
        services.AddScoped<IEncounterBillingStatusSource>(sp => sp.GetRequiredService<SubmissionLedger>());
        services.AddScoped<AdapterInvoker>();
        services.AddScoped<ReceiptPatientCheck>();
        services.AddScoped<PatientLinkReviewOperations>();
        services.AddScoped<BillingOperations>();
        services.AddScoped<MedicalDataLedger>();
        services.AddScoped<MedicalDataOperations>();
        services.AddScoped<MappingOperations>();
        services.AddScoped<SettlementOperations>();
        services.AddScoped<ReceiptVisitOperations>();
        services.AddScoped<InsuranceCombinationStore>();
        services.AddScoped<InsuranceCombinationOperations>();
        services.AddScoped<ReconciliationStore>();
        services.AddScoped<ReconciliationOperations>();
        services.AddScoped<BillingLinkSettingStore>();
        services.AddScoped<Zero.Kernel.Settings.ITenantSettingWriter>(sp => sp.GetRequiredService<BillingLinkSettingStore>());
        services.AddScoped<Zero.Kernel.Settings.ITenantSettingListing>(sp => sp.GetRequiredService<BillingLinkSettingStore>());

        // 背景の処理（#434、ADR-0038、billing-automation.md 3節）。構成 BillingLink:Automation:Enabled が false でも DI に実体は置く（起動時に警告のログを出す）。
        services.AddSingleton(BillingAutomationOptions.Read(configuration));
        services.AddScoped<BillingActorContext>();
        services.AddScoped<BillingAutomationStore>();
        services.AddHostedService<BillingAutomationWorker>();
        services.AddHostedService<ScheduledReconciliationWorker>();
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

    /// <summary>
    /// 起動時の確かめ（orca-adapter.md 4.5・5節。#1636）：模擬でない部品が、患者の照会などを省けると名乗る（照らしを黙って省く）か、照会の待ち時間が試行の期限より短い
    /// （時間切れの直後に「ない」と読んで二重に登録する）なら、起動を止める。相手にはつながない。
    /// </summary>
    public static void EnsureAdapterTraits(IServiceProvider services, bool mock)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (mock)
        {
            return; // 模擬の相手は省いてよい。部品を作らない
        }

        EnsureAdapterTraits(services.GetRequiredService<IReceiptSystemAdapter>().DescribeTraits(), services.GetRequiredService<BillingLinkOptions>(), mock);
    }

    internal static void EnsureAdapterTraits(ReceiptSystemTraits traits, BillingLinkOptions options, bool mock)
    {
        if (mock)
        {
            return;
        }

        if (traits.AnyOptional)
        {
            throw new InvalidOperationException("会計連携の部品が、患者などの照会を省けるとしています。省けるのは模擬の相手だけです（orca-adapter.md 4.5）。");
        }

        if (options.InquiryHold < options.AttemptDeadline)
        {
            throw new InvalidOperationException($"{BillingLinkOptions.InquiryHoldKey} は試行の期限（{options.AttemptDeadline.TotalSeconds:0} 秒）以上にしてください。短い値は模擬の相手だけで使えます（orca-adapter.md 5節）。");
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
        api.MapPost("/billing-submissions/{submissionId}/inquiries", (BillingSubmissionId submissionId, JsonElement body, BillingOperations ops, MedicalDataOperations medical, CorrectionOperations corrections, CancellationToken ct) => ops.InquireAsync(submissionId, body, medical, corrections, ct))
            .RequireOperation(Operation.BillingOperate);
        api.MapPost("/billing-submissions/{submissionId}/resends", (BillingSubmissionId submissionId, JsonElement body, BillingOperations ops, MedicalDataOperations medical, CorrectionOperations corrections, CancellationToken ct) => ops.ResendAsync(submissionId, body, medical, corrections, ct))
            .RequireOperation(Operation.BillingOperate);
        // 中途データ（billing-medical-data.md 6.1・6.6。#430）。権限は来院の送信と同じ（新しい操作を足さない）。
        api.MapPost("/encounters/{encounterId}/medical-data-submissions", (EncounterId encounterId, JsonElement body, MedicalDataOperations ops, CancellationToken ct) => ops.SubmitAsync(encounterId, body, MedicalDataSender.Staff, ct))
            .RequireOperation(Operation.BillingOperate);
        // 送った後の訂正（billing-link-m3.md 12.4〜12.6。#431）。レセコンの受付の取消の appointment.manage は、口の中で取消の権限の印として確かめる。
        api.MapPost("/billing-submissions/{submissionId}/deletions", (BillingSubmissionId submissionId, JsonElement body, CorrectionOperations ops, CancellationToken ct) => ops.DeleteAsync(submissionId, body, ct))
            .RequireOperation(Operation.BillingOperate);
        api.MapPost("/encounters/{encounterId}/billing-manual-resolutions", (EncounterId encounterId, JsonElement body, CorrectionOperations ops, CancellationToken ct) => ops.ResolveAsync(encounterId, body, ct))
            .RequireOperation(Operation.BillingOperate);
        api.MapPost("/encounters/{encounterId}/receipt-visit-cancellations", (EncounterId encounterId, JsonElement body, CorrectionOperations ops, CancellationToken ct) => ops.CancelReceiptVisitAsync(encounterId, body, ct))
            .RequireOperation(Operation.BillingOperate);
        api.MapGet("/encounters/{encounterId}/medical-data-preview", (EncounterId encounterId, string? accessReason, MedicalDataOperations ops, CancellationToken ct) => ops.PreviewAsync(encounterId, accessReason, ct))
            .RequireOperation(Operation.BillingOperateView);
        api.MapPost("/billing-submissions/{submissionId}/awaiting-billing-marks", (BillingSubmissionId submissionId, JsonElement body, MedicalDataOperations ops, CancellationToken ct) => ops.RetryMarkAsync(submissionId, body, ct))
            .RequireOperation(Operation.BillingOperate);
        // 医師・診療科の対応表（billing-link-m3.md 6.1。#427）。作る・付け替えるのは管理者の操作、読むのは会計連携を見られる職種。
        api.MapGet("/billing/physician-links", (MappingOperations ops, CancellationToken ct) => ops.ListPhysiciansAsync(ct))
            .RequireOperation(Operation.BillingOperateView);
        api.MapPost("/billing/physician-links", (JsonElement body, MappingOperations ops, CancellationToken ct) => ops.LinkPhysicianAsync(body, ct))
            .RequireOperation(Operation.BillingMappingManage);
        api.MapGet("/billing/department-links", (MappingOperations ops, CancellationToken ct) => ops.ListDepartmentsAsync(ct))
            .RequireOperation(Operation.BillingOperateView);
        api.MapPost("/billing/department-links", (JsonElement body, MappingOperations ops, CancellationToken ct) => ops.LinkDepartmentAsync(body, ct))
            .RequireOperation(Operation.BillingMappingManage);
        // 対応づける管理者の画面の一覧（対応のない診療科・医師も返す。#1641）。管理者は billing.operate.view を持たないので、対応づけと同じ権限の口を置く。
        api.MapGet("/billing/mappings", (MappingOperations ops, CancellationToken ct) => ops.ListMappingsAsync(ct))
            .RequireOperation(Operation.BillingMappingManage);
        // 持ち主が receipt_system の医療機関の、レセコンの受付の一覧・結び付け・作る（billing-link-m3.md 6.4。#429）。一覧はその日の全患者の識別情報を返すので、
        // 見る操作（billing.operate.view）には広げない。作る口の appointment.manage は Reception の口の中で確かめる（6.4.1）。
        // 会計連携の設定の今の値（画面の表示の補助。billing-link-m3-ui.md 10節の6）。会計連携を見られる職種（行き先の列）と、
        // 設定を読める管理者（設定の画面の案内。受入条件1）が読む。変えるのは PUT /api/settings/{key}（settings.update）。
        api.MapGet("/billing/settings", (BillingLinkSettingStore settings, CancellationToken ct) => settings.GetForScreenAsync(ct))
            .RequireAnyOperation(Operation.BillingOperateView, Operation.SettingsRead);
        api.MapGet("/billing/receipt-visits", (string? date, string? patientId, ReceiptVisitOperations ops, CancellationToken ct) => ops.ListAsync(date, patientId, ct))
            .RequireOperation(Operation.BillingOperate);
        api.MapPost("/encounters/{encounterId}/receipt-visit-link", (EncounterId encounterId, JsonElement body, ReceiptVisitOperations ops, CancellationToken ct) => ops.LinkAsync(encounterId, body, ct))
            .RequireOperation(Operation.BillingOperate);
        api.MapPost("/billing/receipt-visits/encounters", (JsonElement body, ReceiptVisitOperations ops, CancellationToken ct) => ops.CreateAsync(body, ct))
            .RequireOperation(Operation.BillingOperate);
        // 台帳とレセコンの照合（billing-link-m3.md 13節。#432）。結果は日ごとの全受付の患者に結び付くので、来院の送信と同じ billing.operate に限る
        // （見る操作 billing.operate.view には広げない。13.5）。照合は読むだけで、台帳にも相手にも書かない。
        api.MapPost("/billing/reconciliations", (JsonElement body, ReconciliationOperations ops, CancellationToken ct) => ops.RunAsync(body, ct))
            .RequireOperation(Operation.BillingOperate);
        api.MapGet("/billing/reconciliations/{runId}", (string runId, ReconciliationOperations ops, CancellationToken ct) => ops.GetAsync(runId, ct))
            .RequireOperation(Operation.BillingOperate);
        // 会計の結果の照会と「会計済み」（billing-link-m3.md 14節。#542）。照会・会計済みは来院の送信と同じ billing.operate、読みは billing.operate.view（14.10）。
        api.MapPost("/encounters/{encounterId}/settlement-inquiries", (EncounterId encounterId, JsonElement body, SettlementOperations ops, CancellationToken ct) => ops.InquireAsync(encounterId, body, ct))
            .RequireOperation(Operation.BillingOperate);
        api.MapPost("/encounters/{encounterId}/settlement-confirmations", (EncounterId encounterId, JsonElement body, SettlementOperations ops, CancellationToken ct) => ops.ConfirmAsync(encounterId, body, ct))
            .RequireOperation(Operation.BillingOperate);
        api.MapGet("/encounters/{encounterId}/settlement", (EncounterId encounterId, SettlementOperations ops, CancellationToken ct) => ops.ViewAsync(encounterId, ct))
            .RequireOperation(Operation.BillingOperateView);
        // 保険の組合せ番号の対応（insurance.md 9節。#611）。権限は患者番号の対応と同じ：書くのは billing.operate（医事職員）、読むのは billing.operate.view。
        // 確かめ待ちの一覧は患者ID・件の ID・理由だけを返す（番号・氏名を返さない）。
        api.MapGet("/patients/{patientId}/insurance-combination-links", (PatientId patientId, InsuranceCombinationOperations ops, CancellationToken ct) => ops.ListAsync(patientId, ct))
            .RequireOperation(Operation.BillingOperateView);
        api.MapPost("/patients/{patientId}/insurance-combination-links", (PatientId patientId, JsonElement body, InsuranceCombinationOperations ops, CancellationToken ct) => ops.LinkAsync(patientId, body, ct))
            .RequireOperation(Operation.BillingOperate);
        api.MapPost("/patients/{patientId}/insurance-combination-links/{linkId}/removal", (PatientId patientId, string linkId, JsonElement body, InsuranceCombinationOperations ops, CancellationToken ct) => ops.RemoveAsync(patientId, linkId, body, ct))
            .RequireOperation(Operation.BillingOperate);
        // レセコンの患者番号の重なりの一覧（orca-adapter.md 4.4。#1636）。患者の識別情報を返すが、レセコンの番号は返さない。この操作のままにしてよい理由は patients.md 5節の表。
        api.MapGet("/billing/patient-link-reviews", (PatientLinkReviewOperations ops, CancellationToken ct) => ops.ListAsync(ct))
            .RequireOperation(Operation.BillingOperateView);
        api.MapGet("/billing/insurance-link-reviews", (InsuranceCombinationOperations ops, CancellationToken ct) => ops.ReviewsAsync(ct))
            .RequireOperation(Operation.BillingOperateView);
        return api;
    }

    /// <summary>
    /// 開発・試験の構成でだけ使う：医師・診療科の対応を、まだない職員・診療科だけ入れる（--seed-dev-data。billing-link-m3.md 6.1、#427）。
    /// 来院の送信は対応がないと 409 になるので、開発のアプリと通し試験（#247）で送れるようにする。所有者の接続で、行単位のセキュリティの下で
    /// 1つの医療機関だけを扱う。符号の重なりは入れない（すでに別の職員・診療科が使っている符号は飛ばす）。足した数を返す。internal（Zero.Api にだけ見せる）。
    /// </summary>
    internal static async Task<int> SeedDevelopmentLinksAsync(
        string ownerConnectionString, TenantId tenant, StaffId linkedBy, IReadOnlyList<(StaffId Staff, string Code)> physicians,
        IReadOnlyList<(DepartmentId Department, string Code)> departments, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnectionString);
        ArgumentNullException.ThrowIfNull(physicians);
        ArgumentNullException.ThrowIfNull(departments);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Zero"] = ownerConnectionString })
            .Build();
        var services = new ServiceCollection();
        services.AddZeroKernel(configuration);
        services.AddLogging();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(cancellationToken);
        var connection = (Npgsql.NpgsqlConnection)unitOfWork.Connection;
        var tx = (Npgsql.NpgsqlTransaction)unitOfWork.Transaction;

        const string PhysicianSql = """
            WITH link AS (
              INSERT INTO billing_link.physician_link (id, tenant_id, staff_id, receipt_physician_code, linked_by)
              SELECT gen_random_uuid(), @t, @k, @c, @by
              WHERE NOT EXISTS (SELECT 1 FROM billing_link.physician_link_current WHERE tenant_id = @t AND (staff_id = @k OR receipt_physician_code = @c))
              RETURNING id, tenant_id, staff_id, receipt_physician_code)
            INSERT INTO billing_link.physician_link_current (tenant_id, staff_id, link_id, receipt_physician_code)
            SELECT tenant_id, staff_id, id, receipt_physician_code FROM link
            """;
        const string DepartmentSql = """
            WITH link AS (
              INSERT INTO billing_link.department_link (id, tenant_id, department_id, receipt_department_code, linked_by)
              SELECT gen_random_uuid(), @t, @k, @c, @by
              WHERE NOT EXISTS (SELECT 1 FROM billing_link.department_link_current WHERE tenant_id = @t AND (department_id = @k OR receipt_department_code = @c))
              RETURNING id, tenant_id, department_id, receipt_department_code)
            INSERT INTO billing_link.department_link_current (tenant_id, department_id, link_id, receipt_department_code)
            SELECT tenant_id, department_id, id, receipt_department_code FROM link
            """;
        var added = 0;
        foreach (var (staff, code) in physicians)
        {
            await using var command = new Npgsql.NpgsqlCommand(PhysicianSql, connection, tx);
            AddSeedParameters(command, tenant, staff.Value, code, linkedBy);
            added += await command.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var (department, code) in departments)
        {
            await using var command = new Npgsql.NpgsqlCommand(DepartmentSql, connection, tx);
            AddSeedParameters(command, tenant, department.Value, code, linkedBy);
            added += await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await unitOfWork.CommitAsync(cancellationToken);
        return added;
    }

    private static void AddSeedParameters(Npgsql.NpgsqlCommand command, TenantId tenant, Guid key, string code, StaffId linkedBy)
    {
        command.Parameters.AddWithValue("t", tenant.Value);
        command.Parameters.AddWithValue("k", key);
        command.Parameters.AddWithValue("c", code);
        command.Parameters.AddWithValue("by", linkedBy.Value);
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
