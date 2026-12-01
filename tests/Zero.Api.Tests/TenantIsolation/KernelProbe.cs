using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Kernel;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using static Zero.Api.Tests.TenantIsolation.IsolationDb;

namespace Zero.Api.Tests.TenantIsolation;

/// <summary>
/// Kernel の分離の仕組み（作業の単位・共通フィルタ・照会の割り込み・保存の前の処理・移行の補助）を確かめるための、試験のプロジェクトの中だけの表と DbContext。
/// 表 kernel_probe.item は所有者が作り、行単位のセキュリティは Kernel の移行の補助 EnableTenantIsolation の出力そのもので付ける。
/// 架空の医療機関A・Bの行を1つずつ入れる。
/// </summary>
internal static class KernelProbe
{
    public const string Schema = "kernel_probe";
    public const string Table = "item";

    /// <summary>MigrationBuilder に積まれた SQL を取り出す（移行の補助の出力を、そのまま DB に当てるため）。</summary>
    public static List<string> SqlOf(Action<MigrationBuilder> build)
    {
        var builder = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");
        build(builder);
        return builder.Operations.Cast<SqlOperation>().Select(o => o.Sql).ToList();
    }

    public static async Task CreateAsync(NpgsqlConnection owner)
    {
        await ExecAsync(owner, "CREATE SCHEMA kernel_probe");
        await ExecAsync(owner, "CREATE TABLE kernel_probe.item (id uuid PRIMARY KEY DEFAULT gen_random_uuid(), tenant_id uuid NOT NULL, note text NOT NULL)");
        foreach (var sql in SqlOf(m => m.EnableTenantIsolation(Schema, Table)))
        {
            await ExecAsync(owner, sql);
        }

        await ExecAsync(owner, "GRANT USAGE ON SCHEMA kernel_probe TO zero_app");
        await ExecAsync(owner, "GRANT SELECT, INSERT, UPDATE, DELETE ON kernel_probe.item TO zero_app");

        foreach (var (tenant, note) in new[] { (TenantA, "架空A"), (TenantB, "架空B") })
        {
            await using var tx = await BeginForAsync(owner, tenant.ToString());
            await ExecAsync(owner, "INSERT INTO kernel_probe.item (tenant_id, note) VALUES (@t, @n)", tx, ("t", tenant), ("n", note));
            await tx.CommitAsync(TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Kernel と試験用の DbContext だけを登録したサービスの入れ物。接続文字列で、利用者とプールの大きさを選ぶ。</summary>
    public static ServiceProvider CreateServices(string connectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Zero"] = connectionString })
            .Build();
        var services = new ServiceCollection();
        services.AddZeroKernel(configuration);
        services.AddTenantScopedDbContext<ProbeDbContext>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }
}

/// <summary>試験用のエンティティ。kernel_probe.item には行単位のセキュリティがかかっている（KernelProbe.CreateAsync）。</summary>
internal sealed class ProbeItem : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public string Note { get; set; } = string.Empty;
}

internal sealed class ProbeDbContext(DbContextOptions<ProbeDbContext> options, TenantScope scope) : TenantScopedDbContext(options, scope)
{
    public DbSet<ProbeItem> Items => Set<ProbeItem>();

    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ProbeItem>(entity =>
        {
            entity.ToTable(KernelProbe.Table, KernelProbe.Schema);
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
            entity.Property(x => x.Note).HasColumnName("note");
        });
    }
}

/// <summary>医療機関で分けないエンティティを持つ、誤った DbContext（モデルの作成で例外になることを確かめる）。</summary>
internal sealed class MisconfiguredProbeDbContext(DbContextOptions<MisconfiguredProbeDbContext> options, TenantScope scope) : TenantScopedDbContext(options, scope)
{
    protected override void BuildModel(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<NotScoped>(entity => entity.ToTable("not_scoped", KernelProbe.Schema));

    internal sealed class NotScoped
    {
        public Guid Id { get; set; }
    }
}
