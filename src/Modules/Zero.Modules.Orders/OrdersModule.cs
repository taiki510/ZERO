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
/// 後に検査・処置の指示（REQ-410〜414）を同じ形で足す。訂正・取消（REQ-405）、処方箋（REQ-511）、会計連携への送信（BL-4）は後のチケット。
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

    /// <summary>
    /// 追記だけの表（zero_app に UPDATE・DELETE・TRUNCATE・TRIGGER を与えない）。起動時の確かめ（Zero.Api の DatabaseRoleGuard の条件7）が確かめる（5.1節）。
    /// </summary>
    public static readonly IReadOnlyList<string> AppendOnlyTables =
    [
        "orders.prescription", "orders.prescription_content", "orders.prescription_line", "orders.prescription_line_timing_dose", "orders.prescription_version",
        "orders.disease", "orders.disease_content", "orders.disease_content_modifier", "orders.disease_version", // 病名（#466、docs/specs/diseases.md 5.1節）
    ];

    /// <summary>Kernel の作業の単位の接続を使う。AddRecordsModule の後に呼ぶ。受付の取消の口（処方がある）と、記録の確定の口（処方の下書きがある）も登録する。</summary>
    public static IServiceCollection AddOrdersModule(this IServiceCollection services)
    {
        services.AddTenantScopedDbContext<OrdersDbContext>(
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", Schema),
            options => options.UseSnakeCaseNamingConvention());
        services.AddScoped<PrescriptionStore>();
        services.AddScoped<IEncounterRecordPresence>(sp => sp.GetRequiredService<PrescriptionStore>());
        services.AddScoped<IEncounterOpenOrderDrafts>(sp => sp.GetRequiredService<PrescriptionStore>());
        services.AddScoped<IEncounterPrescriptionFacts>(sp => sp.GetRequiredService<PrescriptionStore>());
        services.AddScoped<IEncounterPrescriptionContents>(sp => sp.GetRequiredService<PrescriptionStore>());
        services.AddScoped<IPatientTimelineSource, PrescriptionTimelineSource>();
        // 病名（#466、docs/specs/diseases.md）：受付の取消の口（その受付で確定した病名の版がある。6.5節）と、会計連携の公開の読み（4.3節）。
        services.AddScoped<DiseaseStore>();
        services.AddScoped<IEncounterRecordPresence>(sp => sp.GetRequiredService<DiseaseStore>());
        services.AddScoped<IEncounterDiseasesForBilling>(sp => sp.GetRequiredService<DiseaseStore>());
        return services;
    }

    /// <summary>処方とマスタの API を足す（/api の下に）。</summary>
    public static IEndpointRouteBuilder MapOrdersEndpoints(this IEndpointRouteBuilder api)
    {
        PrescriptionsEndpoints.Map(api);
        DiseasesEndpoints.Map(api);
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
    internal const string DevelopmentMasterResource = "Zero.Modules.Orders.Masters.zero-fictional-master-2026.12.2.json";

    /// <summary>架空の病名・修飾語のマスタのファイル（diseases.md 5.2節。kind = 'disease'）。</summary>
    internal const string DevelopmentDiseaseMasterResource = "Zero.Modules.Orders.Masters.zero-fictional-disease-master-2026.12.1.json";

    /// <summary>
    /// 開発用の架空のマスタを、所有者の接続で医療機関に読み込み、今の版にする（開発の種まき。ReceptionModule.SeedDevelopmentDepartmentsAsync と同じ形）。
    /// 読み込んだ版の数（医薬品・用法・病名の 0〜3）を返す。同じ出典・版で中身が同じなら何もしない。中身が違えば止める（master-version-content-changed。直すときは版を上げる）。
    /// </summary>
    internal static async Task<int> SeedDevelopmentMastersAsync(string ownerConnectionString, TenantId tenant, CancellationToken cancellationToken = default)
    {
        var loaded = 0;
        foreach (var resource in new[] { DevelopmentMasterResource, DevelopmentDiseaseMasterResource })
        {
            await using var stream = typeof(OrdersModule).Assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException("架空のマスタのファイルが見つかりません。");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            loaded += await LoadMasterAsync(ownerConnectionString, tenant, await reader.ReadToEndAsync(cancellationToken), cancellationToken);
        }

        return loaded;
    }

    /// <summary>マスタのファイル（JSON）を読み込む。読み込んだ版の数を返す（同じ中身の読み込み直しは 0）。</summary>
    internal static async Task<int> LoadMasterAsync(string ownerConnectionString, TenantId tenant, string json, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnectionString);
        var root = JsonNode.Parse(json)?.AsObject() ?? throw new InvalidOperationException("マスタのファイルの形が正しくありません。");
        var source = (string?)root["source"] ?? throw new InvalidOperationException("マスタの出典がありません。");
        var version = (string?)root["version"] ?? throw new InvalidOperationException("マスタの版がありません。");
        var publishedOn = DateOnly.Parse((string?)root["publishedOn"] ?? "", CultureInfo.InvariantCulture);
        var drugs = root["drugs"]?.AsArray() ?? [];
        var usages = root["usages"]?.AsArray() ?? [];
        // 病名のマスタのファイル（diseases と modifiers を持つ）は、1つの版（kind = 'disease'）が病名と修飾語の両方を持つ（diseases.md 5.2節）。
        var diseaseFile = root["diseases"] is not null;
        var diseaseItems = new JsonObject { ["diseases"] = root["diseases"]?.DeepClone() ?? new JsonArray(), ["modifiers"] = root["modifiers"]?.DeepClone() ?? new JsonArray() };

        // 医療機関は Kernel の作業の単位で渡す（医療機関の設定を書くのは Kernel だけ。NFR-015 の2）。所有者の接続で動く。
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
        var kinds = diseaseFile ? new[] { ("disease", (JsonNode)diseaseItems) } : new[] { ("drug", (JsonNode)drugs), ("usage", (JsonNode)usages) };
        foreach (var (kind, items) in kinds)
        {
            // 中身の要約値（正規化した JSON の SHA-256）。同じ出典・版で要約値が違えば止める。
            var canonical = JsonSerializer.Serialize(new { kind, source, version, publishedOn = publishedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), items });
            var sha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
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
                releaseId = Guid.NewGuid();
                await Exec("""
                    INSERT INTO orders.master_release (id, tenant_id, kind, source, version, published_on, content_sha256)
                    VALUES (@id, @t, @k, @s, @v, @p, @sha)
                    """, ("id", releaseId), ("t", tenant.Value), ("k", kind), ("s", source), ("v", version), ("p", publishedOn), ("sha", sha));
                if (kind == "disease")
                {
                    await LoadDiseaseItemsAsync(Exec, tenant, releaseId, diseaseItems);
                }

                foreach (var item in kind == "disease" ? new JsonArray() : items.AsArray())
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

            await Exec("""
                INSERT INTO orders.master_current (tenant_id, kind, release_id) VALUES (@t, @k, @r)
                ON CONFLICT (tenant_id, kind) DO UPDATE SET release_id = EXCLUDED.release_id WHERE orders.master_current.release_id IS DISTINCT FROM EXCLUDED.release_id
                """, ("t", tenant.Value), ("k", kind), ("r", releaseId));
        }

        await unitOfWork.CommitAsync(cancellationToken);
        return loaded;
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
