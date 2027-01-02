using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Kernel;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Modules.Orders;

/// <summary>
/// 指示のモジュール（docs/specs/prescriptions.md、ADR-0036）。処方の下書き・中身・確定した版、写す、破棄と、医薬品・用法のマスタの版、量の型と変換の規則を持つ。
/// 医師が確定する病名（docs/specs/diseases.md 3.1節、#466）も持つ。病名の表は処方の表を参照しない（参照するのはマスタの表だけ）。
/// 後に検査・処置の指示（REQ-410〜414）を同じ形で足す。訂正・取消（REQ-405、#540。15節）と、処方箋の発行・交付・始末（REQ-511、docs/specs/prescription-slips.md、#541）も持つ。
/// </summary>
public static class OrdersModule
{
    /// <summary>このモジュールが所有するDBスキーマ。</summary>
    public const string Schema = "orders";

    /// <summary>prescription_draft の守る列の書き換えを拒むトリガーが出す SQLSTATE（記録と同じ意味なので同じ符号）。</summary>
    public const string GuardTriggerSqlState = "ZR001";

    /// <summary>読み込んだマスタの版の行の書き換え・削除を拒むトリガーが出す SQLSTATE（3.2節）。</summary>
    public const string MasterImmutableSqlState = "ZR002";

    /// <summary>下書きか確定した版が指している中身に、行・時点ごとの量を足すのを拒むトリガーが出す SQLSTATE（5.3節）。</summary>
    public const string ContentSealedSqlState = "ZR003";

    /// <summary>処方の訂正・取消の守り（取消の後の版・下書き、最新でない版・訂正の途中の取消）を拒む所有者のトリガーが出す SQLSTATE（15.5。#540）。</summary>
    public const string CorrectionGuardSqlState = "ZR004";

    /// <summary>検査結果の表の守り（追記だけ、結び付けの番号の続き方、取消した指示への結び付け、結果の付いた指示の取消、検査会社の符号）を拒むトリガーが出す SQLSTATE（lab-results-import.md 5節。#533）。</summary>
    public const string LabResultGuardSqlState = "ZR005";

    /// <summary>
    /// 検査結果への対応の表の守り（取消・取り下げ・閉じた指示への行、生きている完了の重なり、after_unlink の食い違い、種類の符号・扱い・担当の書き換え）を拒む
    /// トリガーが出す SQLSTATE（lab-result-followups.md 5節。#536）。
    /// </summary>
    public const string LabFollowUpGuardSqlState = "ZR007";

    /// <summary>始末した処方箋への交付の記録を拒むトリガーが出す SQLSTATE（prescription-slips.md 5.6。#541）。</summary>
    public const string SlipGuardSqlState = "ZR008";

    /// <summary>
    /// 報告ごとの勧告ロックの鍵の前置き（lab-results-import.md 6.3。hashtextextended に渡す文字列の頭）。アプリ（LabResultStore.LockReportAsync）と
    /// 対応の表のトリガー（lab-result-followups.md 5節）の両方がこの定数から式を組む。
    /// </summary>
    internal const string LabReportLockPrefix = "orders.lab-report:";

    /// <summary>報告ごとの勧告ロックの鍵の種（hashtextextended の第2引数）。</summary>
    internal const long LabReportLockSeed = 0;

    /// <summary>
    /// 処方ごとの勧告ロックの鍵の前置き（hashtextextended に渡す文字列の頭。6.4 の2・15.5）。アプリ（PrescriptionStore）と移行のトリガーの両方がこの定数から式を組む。
    /// </summary>
    internal const string PrescriptionLockPrefix = "orders.prescription:";

    /// <summary>処方ごとの勧告ロックの鍵の種（hashtextextended の第2引数。15.5）。</summary>
    internal const long PrescriptionLockSeed = 0;

    /// <summary>
    /// 病名の取消の守り（取消の後の版、最新でない版の取消）を拒む所有者のトリガーが出す SQLSTATE（diseases.md 15.3。#470）。
    /// </summary>
    public const string DiseaseCancellationGuardSqlState = "ZR006";

    /// <summary>
    /// 患者ごとの病名の勧告ロックの鍵の前置き（diseases.md 6.0・15.3）。アプリ（DiseaseStore.LockPatientDiseasesAsync）と移行のトリガーの両方がこの定数から式を組む。
    /// 値は #466 の鍵のまま（変えると、移す前後で版を足す操作と鍵が分かれる）。
    /// </summary>
    internal const string DiseaseLockPrefix = "orders.patient-diseases:";

    /// <summary>患者ごとの病名の勧告ロックの鍵の種（hashtextextended の第2引数。15.3）。</summary>
    internal const long DiseaseLockSeed = 0;

    /// <summary>
    /// 追記だけの表（zero_app に UPDATE・DELETE・TRUNCATE・TRIGGER を与えない）。起動時の確かめ（Zero.Api の DatabaseRoleGuard の条件7）が確かめる（5.1節）。
    /// </summary>
    public static readonly IReadOnlyList<string> AppendOnlyTables =
    [
        "orders.prescription", "orders.prescription_content", "orders.prescription_line", "orders.prescription_line_timing_dose", "orders.prescription_version",
        "orders.prescription_cancellation", // 処方の取消（#540、prescriptions.md 15.5）
        "orders.disease", "orders.disease_content", "orders.disease_content_modifier", "orders.disease_version", // 病名（#466、docs/specs/diseases.md 5.1節）
        "orders.disease_cancellation", // 病名の取消（#470、diseases.md 15.3）
        "orders.lab_order", "orders.lab_order_content", "orders.lab_order_item", "orders.lab_order_version", "orders.lab_order_cancellation", // 検査の指示（#532、5.1節）
        "orders.lab_result_import", "orders.lab_report", "orders.lab_result", "orders.lab_result_link", "orders.lab_result_unlink",
        "orders.lab_result_import_rejection", // 検査結果（#533、lab-results-import.md 5節）
        "orders.lab_report_correction", "orders.lab_result_review", "orders.lab_result_review_item", "orders.lab_result_unlink_ack",
        "orders.lab_result_import_rejection_report", "orders.lab_result_blocked_correction_ack", // 検査結果の確認（#534、lab-results-review.md 5節）
        "orders.nutrition_request", "orders.nutrition_request_version", "orders.nutrition_request_cancellation",
        "orders.nutrition_request_acceptance", // 栄養指導の依頼（#537、lab-orders-and-nutrition-requests.md 5.1節）
        "orders.nutrition_request_cancellation_ack", // 受け付けた後に取消した依頼の取消の確かめ（#538、nutrition-records.md 5.5）
        "orders.next_visit_guide", "orders.next_visit_guide_version", // 次回の目安（#539、next-visit-guide.md 5.1節）
        "orders.lab_followup", "orders.lab_followup_action", "orders.lab_followup_withdrawal", "orders.lab_followup_correction_ack",
        "orders.lab_followup_unlink_ack", "orders.lab_followup_blocked_ack", // 検査結果への対応（#536、lab-result-followups.md 5節）
        "orders.prescription_slip", "orders.prescription_slip_handover", "orders.prescription_slip_settlement",
        "orders.prescription_slip_waiver", // 処方箋の発行・交付・始末・出さないの記録（#541、prescription-slips.md 5.1）
        "orders.lab_order_number", // 検査の依頼番号（#1629、specimen-collection.md 3.1）
        "orders.setting_change", // Orders の設定の変更の記録（#534 の移行が作る。#539 の設定も使う。care.setting_change と同じ形）
    ];

    /// <summary>Kernel の作業の単位の接続を使う。AddRecordsModule の後に呼ぶ。受付の取消の口（処方がある）と、記録の確定の口（処方の下書きがある）も登録する。</summary>
    public static IServiceCollection AddOrdersModule(this IServiceCollection services)
    {
        services.AddTenantScopedDbContext<OrdersDbContext>(
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", Schema),
            options => options.UseSnakeCaseNamingConvention());
        services.AddScoped<PrescriptionStore>();
        services.AddScoped<IPrescriptionSlipState, PrescriptionSlipState>(); // 処方箋の印刷の後の知らせ（prescriptions.md 15.9、prescription-slips.md 4.3。#541）
        services.AddScoped<PrescriptionSlipStore>();
        services.AddScoped<PrescriptionSlipReader>();
        services.AddScoped<SlipDeps>();
        services.AddScoped<IEncounterRecordPresence>(sp => sp.GetRequiredService<PrescriptionStore>());
        // 記録の確定の口は1つだけ登録できるので、処方と検査の指示の下書きをまとめて返す（lab-orders-and-nutrition-requests.md 4.2節）。
        services.AddScoped<IEncounterOpenOrderDrafts, OrderDraftsOfEncounter>();
        services.AddScoped<IEncounterPrescriptionFacts>(sp => sp.GetRequiredService<PrescriptionStore>());
        services.AddScoped<IEncounterPrescriptionContents>(sp => sp.GetRequiredService<PrescriptionStore>());
        services.AddScoped<IPatientTimelineSource, PrescriptionTimelineSource>();
        services.AddScoped<IVisitPrescriptions, VisitPrescriptions>(); // 前の受診の処方（#1364、record-history.md 7.5）
        // 病名（#466、docs/specs/diseases.md）：受付の取消の口（その受付で確定した病名の版がある。6.5節）と、会計連携の公開の読み（4.3節）。
        services.AddScoped<DiseaseStore>();
        services.AddScoped<IEncounterRecordPresence>(sp => sp.GetRequiredService<DiseaseStore>());
        services.AddScoped<IEncounterDiseasesForBilling>(sp => sp.GetRequiredService<DiseaseStore>());
        // 検査の指示（#532、docs/specs/lab-orders-and-nutrition-requests.md）：受付の取消の口（生きている検査の指示がある。6.5節）、
        // 受付の指示の状態（「本日の検査あり」。6.6節）、時系列（4.2節）。
        services.AddScoped<LabOrderStore>();
        services.AddScoped<IEncounterRecordPresence>(sp => sp.GetRequiredService<LabOrderStore>());
        // 受付の指示の状態の口は1つだけ登録できるので、処方の印（#540、prescriptions.md 15.4）と「本日の検査あり」（6.6節）をまとめて返す。
        services.AddScoped<IEncounterOrderStateSource, OrderStatesOfEncounter>();
        services.AddScoped<IPatientTimelineSource, LabOrderTimelineSource>();
        // 会計連携が読む当日の検査・前の受付の検査・記録のない栄養指導の依頼の数（#543、billing-medical-data.md 12.5）。
        services.AddScoped<IEncounterLabOrdersForBilling, LabOrdersForBilling>();
        // 検査結果の取り込みと照合（#533、docs/specs/lab-results-import.md）。
        services.AddScoped<LabResultStore>();
        services.AddScoped<IStandardApiNextVisitGuideReads, StandardApiNextVisitGuideReads>(); // 標準 API の次回の目安の読み（#561、next-visit-follow-up.md 4.1。使うのは FhirApi だけ）
        services.AddScoped<IStandardApiLabReads, StandardApiLabReads>(); // 標準 API の検査の指示と結果の有無の読み（#562、missed-lab-follow-up.md 4.1。使うのは FhirApi だけ）
        services.AddScoped<IPatientTimelineSource, LabReportTimelineSource>(); // 検査結果（#534、lab-results-review.md 6.8）
        // Orders の設定（目立たせる日数。lab-results-review.md 5.6。次回の目安の「過ぎた」の日数。next-visit-guide.md 6.8 の4）。
        // Access の仮の置き場所 /api/settings が Kernel の口を通して使う。
        services.AddScoped<OrdersSettingStore>();
        services.AddScoped<Zero.Kernel.Settings.ITenantSettingWriter>(sp => sp.GetRequiredService<OrdersSettingStore>());
        services.AddScoped<Zero.Kernel.Settings.ITenantSettingListing>(sp => sp.GetRequiredService<OrdersSettingStore>());
        // 栄養指導の依頼と管理栄養士の一覧（#537、docs/specs/lab-orders-and-nutrition-requests.md）：受付の取消の口（生きている依頼がある。6.5節）。
        // 記録の確定の口は上の OrderDraftsOfEncounter がまとめて返す。
        services.AddScoped<NutritionRequestStore>();
        services.AddScoped<IEncounterRecordPresence>(sp => sp.GetRequiredService<NutritionRequestStore>());
        services.AddScoped<IPatientTimelineSource, NutritionRequestTimelineSource>(); // 時系列の依頼の行（#752、7.7節）
        services.AddScoped<IQuotableLabValues, QuotableLabValues>(); // O欄への引用（#535、record-quotations.md 4.2）
        services.AddScoped<IQuotableOrders, QuotableOrders>(); // 文書に写す病名・処方（#550、documents.md 4節）
        services.AddScoped<ILabItemCatalog, LabItemCatalog>(); // 文書の様式の欄の対応を作るための、検査会社ごとの項目（同上）
        services.AddScoped<IPortableLabValueCheck, PortableLabValueCheck>(); // 文書の差し込みの取り込みの照らし（documents.md 11節）
        services.AddScoped<INutritionRequestLinks, NutritionRequestLinks>(); // 栄養指導の記録の結び付け（#538、nutrition-records.md 4.2）
        services.AddScoped<IEncounterOpenWork, OrdersOpenWork>(); // 受付に残る指示の種類と件数（#545、reception-list-remaining.md 4.4・5.2）
        // 次回の目安（#539、docs/specs/next-visit-guide.md）：受付の取消の口（今の版が「記録」の目安がある。6.4節）。受付一覧の要約は上の OrderStatesOfEncounter がまとめて返す。
        services.AddScoped<NextVisitGuideStore>();
        services.AddScoped<IEncounterRecordPresence>(sp => sp.GetRequiredService<NextVisitGuideStore>());
        return services;
    }

    /// <summary>頼る公開の口が登録されているかを、起動のときに確かめる（登録がないと、知らせが黙って空になるため）。</summary>
    public static void EnsureDependenciesRegistered(IServiceProviderIsService services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!services.IsService(typeof(ILabResultDocumentUses)))
        {
            throw new InvalidOperationException($"オーダーのモジュールが頼る {nameof(ILabResultDocumentUses)} の実装が登録されていません（documents.md 4節）。");
        }

        // なければ、記録の版を刷った医師への知らせが黙って消える（documents.md 7.4.4）。
        if (!services.IsService(typeof(IRecordVersionLabUses)))
        {
            throw new InvalidOperationException($"オーダーのモジュールが頼る {nameof(IRecordVersionLabUses)} の実装が登録されていません（documents.md 7.4.4）。");
        }
    }

    /// <summary>処方とマスタの API を足す（/api の下に）。</summary>
    public static IEndpointRouteBuilder MapOrdersEndpoints(this IEndpointRouteBuilder api)
    {
        PrescriptionsEndpoints.Map(api);
        DiseasesEndpoints.Map(api);
        LabOrdersEndpoints.Map(api);
        LabResultsEndpoints.Map(api);
        NutritionRequestsEndpoints.Map(api); // 栄養指導の依頼と管理栄養士の一覧（#537）
        NextVisitGuidesEndpoints.Map(api); // 次回の目安と「目安はあるが予約がない」の一覧（#539）
        return api;
    }

    /// <summary>このモジュールのDBスキーマを最新にする。移行用の接続（zero_owner）で動く。記録のスキーマの後に呼ぶ。</summary>
    public static async Task MigrateAsync(string migrationConnectionString, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(migrationConnectionString);
        var options = new DbContextOptionsBuilder<OrdersDbContext>();
        OrdersDbContext.Configure(options, migrationConnectionString);
        await using var db = new OrdersDbContext(options.Options);
        await db.Database.MigrateAsync(cancellationToken);
    }

    // ---- 架空のマスタの読み込み（3.2節） ----

    /// <summary>リポジトリに置いた架空のマスタのファイル（埋め込みの資源）。</summary>
    /// <remarks>
    /// 2026.12.4（投与総量の単位を持つ版。prescription-slips.md 3.4 の R9）を同じ配布物に入れ、起動の種まきで読み込んで今の版にする。
    /// 読み込まれていない環境では注射・外用の処方を確定できない（確定の 400 が「マスタの更新が要る」と示す。3.4 の R9）。
    /// </remarks>
    internal const string DevelopmentMasterResource = "Zero.Modules.Orders.Masters.zero-fictional-master-2026.12.4.json";

    /// <summary>架空の病名・修飾語のマスタのファイル（diseases.md 5.2節。kind = 'disease'）。</summary>
    internal const string DevelopmentDiseaseMasterResource = "Zero.Modules.Orders.Masters.zero-fictional-disease-master-2026.12.1.json";

    /// <summary>架空の検査マスタのファイル（lab-orders-and-nutrition-requests.md 5.2節。kind = 'lab'）。</summary>
    /// <remarks>
    /// 2026.12.2（請求用コードを持つ版。billing-medical-data.md 12.4、#543）を種まきで読み込んで今の版にする。
    /// 2026.12.1（請求用コードなし）を今の版にしたままだと、開発のアプリで出した当日の検査の指示がすべて請求用コードのない版を指し、
    /// その受付の中途データが 409 lab-claim-code-missing で止まる（PR #939 のコードレビュー M1）。2026.12.1 は目録（OrderMasterCatalog）に残る。
    /// </remarks>
    internal const string DevelopmentLabMasterResource = "Zero.Modules.Orders.Masters.zero-fictional-lab-master-2026.12.2.json";

    /// <summary>
    /// 開発用の架空のマスタを、所有者の接続で医療機関に読み込み、今の版にする（開発の種まき。ReceptionModule.SeedDevelopmentDepartmentsAsync と同じ形）。
    /// 読み込んだ版の数（医薬品・用法・病名・検査の 0〜4）を返す。同じ出典・版で中身が同じなら何もしない。中身が違えば止める（master-version-content-changed。直すときは版を上げる）。
    /// </summary>
    internal static async Task<int> SeedDevelopmentMastersAsync(string ownerConnectionString, TenantId tenant, CancellationToken cancellationToken = default)
    {
        var loaded = 0;
        foreach (var resource in new[] { DevelopmentMasterResource, DevelopmentDiseaseMasterResource, DevelopmentLabMasterResource })
        {
            await using var stream = typeof(OrdersModule).Assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException("架空のマスタのファイルが見つかりません。");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            loaded += await LoadMasterAsync(ownerConnectionString, tenant, await reader.ReadToEndAsync(cancellationToken), cancellationToken);
        }

        return loaded;
    }

    /// <summary>
    /// 開発用の架空の対応の種類（lab-result-followups.md 5.1）を、所有者の接続で医療機関に入れる（開発の種まき）。同じ符号の種類がなければ入れ、入れた数を返す。
    /// 【推測】CASE-01・CASE-03 と REQ-605 に出る3つ。本番の医療機関の一覧は管理者が作る（既定の行をコードに持たない）。
    /// </summary>
    internal static async Task<int> SeedDevelopmentFollowUpKindsAsync(string ownerConnectionString, TenantId tenant, StaffId updatedBy, CancellationToken cancellationToken = default)
    {
        // 医療機関は Kernel の作業の単位で渡す（医療機関の設定を書くのは Kernel だけ。NFR-015 の2）。所有者の接続で動く（LoadMasterAsync と同じ形）。
        await using var provider = OwnerServices(ownerConnectionString);
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(cancellationToken);
        var connection = (NpgsqlConnection)unitOfWork.Connection;
        var tx = (NpgsqlTransaction)unitOfWork.Transaction;

        int added;
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO orders.lab_followup_kind (tenant_id, id, code, name, handling, assignee_role, active, display_order, updated_at, updated_by)
            SELECT @t, gen_random_uuid(), v.code, v.name, v.handling, v.role, true, v.ord, now(), @by
            FROM (VALUES ('explain_at_visit', '受診時に説明', 'explain_at_visit', 'physician', 1::smallint),
                         ('phone', '電話で連絡', 'contact', 'nurse', 2::smallint),
                         ('visit_guidance', '受診の案内', 'contact', 'nurse', 3::smallint)) AS v(code, name, handling, role, ord)
            WHERE NOT EXISTS (SELECT 1 FROM orders.lab_followup_kind k WHERE k.tenant_id = @t AND k.code = v.code)
            """, connection, tx))
        {
            insert.Parameters.AddWithValue("t", tenant.Value);
            insert.Parameters.AddWithValue("by", updatedBy.Value);
            added = await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        await unitOfWork.CommitAsync(cancellationToken);
        return added;
    }

    /// <summary>マスタのファイル（JSON）を読み込む。読み込んだ版の数を返す（同じ中身の読み込み直しは 0）。読み込んだ版をその種類の今の版にする。</summary>
    internal static Task<int> LoadMasterAsync(string ownerConnectionString, TenantId tenant, string json, CancellationToken cancellationToken) =>
        LoadMasterAsync(ownerConnectionString, tenant, json, onlyKind: null, makeCurrent: true, cancellationToken);

    /// <summary>
    /// マスタのファイルの中の版ごとの (種類, 出典, 版, 公開日, 要約値, 中身)。要約値は正規化した JSON の SHA-256（docs/specs/tenant-export.md 15.10 の4）。
    /// 医薬品・用法のファイルは種類 drug と usage の2つ、病名のファイル（diseases と modifiers を持つ）は種類 disease の1つ（diseases.md 5.2節）。
    /// 読み込み（<see cref="LoadMasterAsync(string, TenantId, string, CancellationToken)"/>）とマスタの目録（<see cref="OrderMasterCatalog"/>）が同じ計算を使う。
    /// </summary>
    internal static IReadOnlyList<(string Kind, string Source, string Version, DateOnly PublishedOn, string Sha256, JsonNode Items)> MasterReleasesOf(string json)
    {
        var root = JsonNode.Parse(json)?.AsObject() ?? throw new InvalidOperationException("マスタのファイルの形が正しくありません。");
        var source = (string?)root["source"] ?? throw new InvalidOperationException("マスタの出典がありません。");
        var version = (string?)root["version"] ?? throw new InvalidOperationException("マスタの版がありません。");
        var publishedOn = DateOnly.Parse((string?)root["publishedOn"] ?? "", CultureInfo.InvariantCulture);
        var drugs = root["drugs"]?.AsArray() ?? [];
        var usages = root["usages"]?.AsArray() ?? [];
        // 病名のマスタのファイル（diseases と modifiers を持つ）は、1つの版（kind = 'disease'）が病名と修飾語の両方を持つ（diseases.md 5.2節）。
        var diseaseFile = root["diseases"] is not null;
        var diseaseItems = new JsonObject { ["diseases"] = root["diseases"]?.DeepClone() ?? new JsonArray(), ["modifiers"] = root["modifiers"]?.DeepClone() ?? new JsonArray() };
        // 検査のマスタのファイル（labTests を持つ）は種類 lab の1つ（lab-orders-and-nutrition-requests.md 5.2節）。
        var labFile = root["labTests"] is not null;
        var kinds = diseaseFile ? new[] { ("disease", (JsonNode)diseaseItems) }
            : labFile ? new[] { ("lab", root["labTests"]!.DeepClone()) }
            : new[] { ("drug", (JsonNode)drugs), ("usage", (JsonNode)usages) };
        var result = new List<(string, string, string, DateOnly, string, JsonNode)>();
        foreach (var (kind, items) in kinds)
        {
            // 中身の要約値（正規化した JSON の SHA-256）。同じ出典・版で要約値が違えば止める。正規化を変えると、古い書き出しの取り込みが止まる（15.10 の4）。
            var canonical = JsonSerializer.Serialize(new { kind, source, version, publishedOn = publishedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), items });
            var sha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
            result.Add((kind, source, version, publishedOn, sha, items));
        }

        return result;
    }

    /// <summary>
    /// マスタのファイル（JSON）を読み込む。<paramref name="onlyKind"/> を渡すと、その種類の版だけを読み込む。<paramref name="makeCurrent"/> が false なら今の版を変えない
    /// （取り込みの手順4b。今の版は全部を読み込んだ後に書き出しのとおりに合わせる。tenant-export.md 15.7）。
    /// </summary>
    internal static async Task<int> LoadMasterAsync(
        string ownerConnectionString, TenantId tenant, string json, string? onlyKind, bool makeCurrent, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnectionString);
        var releases = MasterReleasesOf(json);
        RequireTotalUnits(releases);

        // 医療機関は Kernel の作業の単位で渡す（医療機関の設定を書くのは Kernel だけ。NFR-015 の2）。所有者の接続で動く。
        await using var provider = OwnerServices(ownerConnectionString);
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(cancellationToken);
        var connection = (NpgsqlConnection)unitOfWork.Connection;
        var tx = (NpgsqlTransaction)unitOfWork.Transaction;
        async Task<int> Exec(string sql, params (string Name, object? Value)[] parameters)
        {
            await using var batch = PrescriptionStore.Batch(connection, tx, sql, parameters);
            return await batch.ExecuteNonQueryAsync(cancellationToken);
        }

        async Task<object?> Scalar(string sql, params (string Name, object? Value)[] parameters)
        {
            await using var batch = PrescriptionStore.Batch(connection, tx, sql, parameters);
            return await batch.ExecuteScalarAsync(cancellationToken);
        }

        var loaded = 0;
        foreach (var (kind, source, version, publishedOn, sha, items) in releases.Where(r => onlyKind is null || r.Kind == onlyKind))
        {
            var existing = await Scalar("SELECT content_sha256 FROM orders.master_release WHERE kind = @k AND source = @s AND version = @v",
                ("k", kind), ("s", source), ("v", version)) as string;
            Guid releaseId;
            if (existing is not null)
            {
                if (existing != sha)
                {
                    throw new InvalidOperationException("master-version-content-changed：同じ出典・版のマスタを、中身を変えて読み込もうとしました。直すときは版を上げてください。");
                }

                releaseId = (Guid)(await Scalar("SELECT id FROM orders.master_release WHERE kind = @k AND source = @s AND version = @v", ("k", kind), ("s", source), ("v", version)))!;
            }
            else
            {
                releaseId = MasterReleaseIdOf(tenant, kind, source, version);
                await Exec("""
                    INSERT INTO orders.master_release (id, tenant_id, kind, source, version, published_on, content_sha256)
                    VALUES (@id, @t, @k, @s, @v, @p, @sha)
                    """, ("id", releaseId), ("t", tenant.Value), ("k", kind), ("s", source), ("v", version), ("p", publishedOn), ("sha", sha));
                if (kind == "disease")
                {
                    await LoadDiseaseItemsAsync(Exec, tenant, releaseId, items.AsObject());
                }

                if (kind == "lab")
                {
                    await LoadLabItemsAsync(Exec, tenant, releaseId, items.AsArray());
                }

                foreach (var item in kind is "disease" or "lab" ? new JsonArray() : items.AsArray())
                {
                    if (kind == "drug")
                    {
                        var code = (string)item!["code"]!;
                        var strength = item["strength"];
                        await Exec("""
                            INSERT INTO orders.drug (tenant_id, release_id, release_kind, code, name, name_kana, product_unit, strength_amount, strength_unit, route, available, claim_code)
                            VALUES (@t, @r, 'drug', @c, @n, @k, @pu, @sa, @su, @route, @av, @claim)
                            """, ("t", tenant.Value), ("r", releaseId), ("c", code), ("n", (string)item["name"]!), ("k", (string)item["nameKana"]!),
                            ("pu", (string)item["productUnit"]!), ("sa", strength is null ? null : decimal.Parse((string)strength["amount"]!, CultureInfo.InvariantCulture)),
                            ("su", strength is null ? null : (string)strength["unit"]!), ("route", (string)item["route"]!), ("av", (bool)item["available"]!),
                            ("claim", (string?)item["claimCode"])); // 請求用コード（billing-medical-data.md 4.5。ない版は NULL）
                        foreach (var unit in item["units"]!.AsArray())
                        {
                            await Exec("""
                                INSERT INTO orders.drug_unit (tenant_id, release_id, drug_code, unit_code, unit_label, substance, decimals)
                                VALUES (@t, @r, @c, @u, @l, @s, @d)
                                """, ("t", tenant.Value), ("r", releaseId), ("c", code), ("u", (string)unit!["code"]!), ("l", (string)unit["label"]!),
                                ("s", (string)unit["substance"]!), ("d", (short)(int)unit["decimals"]!));
                        }

                        // 投与総量に使える単位（prescription-slips.md 5.2。注射・外用の薬だけが持つ。要らない薬では書かない）
                        foreach (var unit in item["totalUnits"]?.AsArray() ?? [])
                        {
                            await Exec("""
                                INSERT INTO orders.drug_total_unit (tenant_id, release_id, drug_code, unit_code, unit_label, decimals)
                                VALUES (@t, @r, @c, @u, @l, @d)
                                """, ("t", tenant.Value), ("r", releaseId), ("c", code), ("u", (string)unit!["code"]!), ("l", (string)unit["label"]!),
                                ("d", (short)(int)unit["decimals"]!));
                        }
                    }
                    else
                    {
                        await Exec("""
                            INSERT INTO orders.usage (tenant_id, release_id, release_kind, code, name, timings, times_per_day, duration_kind, available)
                            VALUES (@t, @r, 'usage', @c, @n, @tm, @x, @k, @av)
                            """, ("t", tenant.Value), ("r", releaseId), ("c", (string)item!["code"]!), ("n", (string)item["name"]!),
                            ("tm", item["timings"]!.AsArray().Select(x => (string)x!).ToArray()), ("x", item["timesPerDay"] is null ? null : (short)(int)item["timesPerDay"]!),
                            ("k", (string)item["durationKind"]!), ("av", (bool)item["available"]!));
                    }
                }

                loaded++;
            }

            if (makeCurrent)
            {
                await Exec("""
                    INSERT INTO orders.master_current (tenant_id, kind, release_id) VALUES (@t, @k, @r)
                    ON CONFLICT (tenant_id, kind) DO UPDATE SET release_id = EXCLUDED.release_id WHERE orders.master_current.release_id IS DISTINCT FROM EXCLUDED.release_id
                    """, ("t", tenant.Value), ("k", kind), ("r", releaseId));
            }
        }

        await unitOfWork.CommitAsync(cancellationToken);
        return loaded;
    }

    /// <summary>
    /// 投与総量の単位を持たなくてよい、今の版のファイル（出典 ZERO架空マスタの 2026.12.1〜.3。prescription-slips.md 3.4 の R6）。
    /// これらのファイルは要約値を変えないため中身に手を入れない（5.2）ので、中の注射の薬は投与総量の単位を持たない。その薬を指す行は「要る」のに単位がなく、
    /// 確定で止まる（3.4）。一度埋め込んだ版は変えないので、この一覧に版を足さない（新しい版はどれも確かめる）。
    /// </summary>
    private static readonly (string Source, string Version)[] ReleasesWithoutTotalUnits =
        [("ZERO架空マスタ", "2026.12.1"), ("ZERO架空マスタ", "2026.12.2"), ("ZERO架空マスタ", "2026.12.3")];

    /// <summary>
    /// マスタの読み込みの確かめ（prescription-slips.md 3.4 の R6、PS-38）：医薬品の版で、投与経路が注射・外用なのに投与総量の単位（totalUnits）がない薬があれば、
    /// 読み込みを拒む（master-total-units-missing。抜けた薬の符号を出す）。版は何も入れない（DB に触る前に確かめる）。今の版のファイルは対象の外
    /// （<see cref="ReleasesWithoutTotalUnits"/>。版の文字が一致するものだけ。文字列の大小では比べない）。
    /// </summary>
    private static void RequireTotalUnits(IReadOnlyList<(string Kind, string Source, string Version, DateOnly PublishedOn, string Sha256, JsonNode Items)> releases)
    {
        foreach (var release in releases.Where(r => r.Kind == "drug" && !ReleasesWithoutTotalUnits.Contains((r.Source, r.Version))))
        {
            var missing = release.Items.AsArray()
                .Where(d => TotalQuantityRules.IsRequired((string?)d!["route"] ?? "") && (d!["totalUnits"] is not JsonArray totals || totals.Count == 0))
                .Select(d => (string?)d!["code"] ?? "")
                .ToList();
            if (missing.Count > 0)
            {
                throw new InvalidOperationException(
                    $"master-total-units-missing：注射・外用の薬に投与総量の単位（totalUnits）がありません（{string.Join("、", missing)}）。マスタのファイルを直してください。");
            }
        }
    }

    /// <summary>
    /// 版の ID（master_release.id）。医療機関・種類・出典・版から決まる UUID（RFC 9562 の版8。SHA-256 の先頭16バイト）にする。
    /// 版の ID は書き出さず、取り込み先で読み込んだときに振り直す（tenant-export.md 15.2）が、同じ医療機関に同じ版を読み込めば同じ ID になるので、
    /// 取り込み先でも行が指す版の ID と、画面・API が返す releaseId が元と変わらない（#447）。(tenant_id, kind, source, version) は一意なので ID も重ならない。
    /// </summary>
    internal static Guid MasterReleaseIdOf(TenantId tenant, string kind, string source, string version)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"zero.orders.master_release\n{tenant.Value:D}\n{kind}\n{source}\n{version}"));
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80); // 版8
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 9562 の変種
        return new Guid(bytes, bigEndian: true);
    }

    /// <summary>
    /// 種類ごとの今の版を、(種類, 出典, 版) で決めた版にする（所有者の接続。取り込みの手順4b の最後。tenant-export.md 15.7）。版はすでに読み込んであること。
    /// </summary>
    internal static async Task SetCurrentReleasesAsync(
        string ownerConnectionString, TenantId tenant, IReadOnlyCollection<(string Kind, string Source, string Version)> currents, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnectionString);
        ArgumentNullException.ThrowIfNull(currents);
        await using var provider = OwnerServices(ownerConnectionString);
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(cancellationToken);
        foreach (var (kind, source, version) in currents)
        {
            await using var batch = PrescriptionStore.Batch((NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction, """
                INSERT INTO orders.master_current (tenant_id, kind, release_id)
                SELECT r.tenant_id, r.kind, r.id FROM orders.master_release r WHERE r.tenant_id = @t AND r.kind = @k AND r.source = @s AND r.version = @v
                ON CONFLICT (tenant_id, kind) DO UPDATE SET release_id = EXCLUDED.release_id
                """, [("t", tenant.Value), ("k", kind), ("s", source), ("v", version)]);
            if (await batch.ExecuteNonQueryAsync(cancellationToken) != 1)
            {
                throw new InvalidOperationException("今の版にする版が読み込まれていません。");
            }
        }

        await unitOfWork.CommitAsync(cancellationToken);
    }

    private static ServiceProvider OwnerServices(string ownerConnectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Zero"] = ownerConnectionString })
            .Build();
        var services = new ServiceCollection();
        services.AddZeroKernel(configuration);
        services.AddLogging();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    /// <summary>検査のマスタの行を入れる（5.2節）。符号の書式（ZL と4桁）は値の型で確かめてから入れる（DB の CHECK も拒む）。</summary>
    private static async Task LoadLabItemsAsync(Func<string, (string Name, object? Value)[], Task<int>> exec, TenantId tenant, Guid releaseId, JsonArray items)
    {
        foreach (var item in items)
        {
            if (!LabTestCode.TryParse((string?)item!["code"], out var code))
            {
                throw new InvalidOperationException("検査のマスタの符号が ZL と4桁の数字ではありません。");
            }

            // 請求用コード（9桁。billing-medical-data.md 12.4、#543）。ない版（2026.12.1）は NULL。書式は値の型で確かめる（DB の CHECK も拒む）。
            var claimText = (string?)item["claimCode"];
            if (claimText is not null && !LabTestClaimCode.TryParse(claimText, out _))
            {
                throw new InvalidOperationException("検査のマスタの請求用コードが9桁の数字ではありません。");
            }

            await exec("""
                INSERT INTO orders.lab_test (tenant_id, release_id, release_kind, code, name, name_kana, specimen, available, claim_code)
                VALUES (@t, @r, 'lab', @c, @n, @k, @sp, @av, @claim)
                """, [("t", tenant.Value), ("r", releaseId), ("c", code.Value), ("n", (string)item["name"]!), ("k", (string)item["nameKana"]!),
                ("sp", (string)item["specimen"]!), ("av", (bool)item["available"]!), ("claim", claimText)]);
        }
    }

    /// <summary>
    /// 病名・修飾語のマスタの行を入れる（diseases.md 5.2節）。傷病名コード（7桁）・修飾語コード（4桁）の書式と、未コード化の符号 0000999 と重ならないことは、
    /// 値の型で確かめてから入れる（DB の CHECK も拒む）。
    /// </summary>
    private static async Task LoadDiseaseItemsAsync(Func<string, (string Name, object? Value)[], Task<int>> exec, TenantId tenant, Guid releaseId, JsonObject items)
    {
        foreach (var item in items["diseases"]!.AsArray())
        {
            var claim = (string?)item!["claimCode"];
            if (!DiseaseClaimCode.TryParse(claim, out var claimCode) || claimCode == DiseaseClaimCode.Uncoded)
            {
                throw new InvalidOperationException("病名のマスタの傷病名コードが7桁の数字でないか、未コード化の符号と重なっています。");
            }

            await exec("""
                INSERT INTO orders.disease_master (tenant_id, release_id, release_kind, code, name, name_kana, claim_code, available)
                VALUES (@t, @r, 'disease', @c, @n, @k, @cc, @av)
                """, [("t", tenant.Value), ("r", releaseId), ("c", (string)item["code"]!), ("n", (string)item["name"]!), ("k", (string)item["nameKana"]!),
                ("cc", claimCode.Value), ("av", (bool)item["available"]!)]);
        }

        foreach (var item in items["modifiers"]!.AsArray())
        {
            if (!DiseaseModifierClaimCode.TryParse((string?)item!["claimCode"], out var claimCode))
            {
                throw new InvalidOperationException("修飾語のマスタの修飾語コードが4桁の数字ではありません。");
            }

            await exec("""
                INSERT INTO orders.disease_modifier_master (tenant_id, release_id, release_kind, code, name, name_kana, position, claim_code, available)
                VALUES (@t, @r, 'disease', @c, @n, @k, @p, @cc, @av)
                """, [("t", tenant.Value), ("r", releaseId), ("c", (string)item["code"]!), ("n", (string)item["name"]!), ("k", (string)item["nameKana"]!),
                ("p", (string)item["position"]!), ("cc", claimCode.Value), ("av", (bool)item["available"]!)]);
        }
    }
}
