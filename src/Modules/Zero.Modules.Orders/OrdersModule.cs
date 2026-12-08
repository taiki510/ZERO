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
        ["orders.prescription", "orders.prescription_content", "orders.prescription_line", "orders.prescription_line_timing_dose", "orders.prescription_version"];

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
        return services;
    }

    /// <summary>処方とマスタの API を足す（/api の下に）。</summary>
    public static IEndpointRouteBuilder MapOrdersEndpoints(this IEndpointRouteBuilder api)
    {
        PrescriptionsEndpoints.Map(api);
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

    /// <summary>
    /// 開発用の架空のマスタを、所有者の接続で医療機関に読み込み、今の版にする（開発の種まき。ReceptionModule.SeedDevelopmentDepartmentsAsync と同じ形）。
    /// 読み込んだ版の数（0 か 2）を返す。同じ出典・版で中身が同じなら何もしない。中身が違えば止める（master-version-content-changed。直すときは版を上げる）。
    /// </summary>
    internal static async Task<int> SeedDevelopmentMastersAsync(string ownerConnectionString, TenantId tenant, CancellationToken cancellationToken = default)
    {
        await using var stream = typeof(OrdersModule).Assembly.GetManifestResourceStream(DevelopmentMasterResource)
            ?? throw new InvalidOperationException("架空のマスタのファイルが見つかりません。");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await LoadMasterAsync(ownerConnectionString, tenant, await reader.ReadToEndAsync(cancellationToken), cancellationToken);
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
        foreach (var (kind, items) in new[] { ("drug", drugs), ("usage", usages) })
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
                foreach (var item in items)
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
}
