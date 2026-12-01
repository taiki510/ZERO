using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Tenancy;

/// <summary>
/// 医療機関の台帳（tenancy スキーマ）。tenancy.tenant は医療機関で分けない表なので、TenantScopedDbContext にしない
/// （分離の目録の試験の対象外の一覧に理由と一緒に載っている）。
/// zero_app に与える権限（スキーマの USAGE、tenant の SELECT だけ）は移行で与えている。作成・無効化は運用者のコマンドで、所有者の接続で行う。
/// 要求の範囲では作業の単位の接続とトランザクションを使う（UnitOfWorkDbContext。ログインの入口が2本目の接続を取らないため。#104）。
/// </summary>
internal sealed class TenancyDbContext : UnitOfWorkDbContext
{
    /// <summary>要求の範囲（DI）で使う。作業の単位につながる。</summary>
    public TenancyDbContext(DbContextOptions<TenancyDbContext> options, UnitOfWorkScope scope)
        : base(options, scope)
    {
    }

    /// <summary>移行・運用者のコマンド（所有者の接続）と、移行ファイルを作るときだけに使う。</summary>
    internal TenancyDbContext(DbContextOptions<TenancyDbContext> options)
        : base(options)
    {
    }

    public DbSet<TenantRecord> Tenants => Set<TenantRecord>();

    internal static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", TenancyModule.Schema))
            .UseSnakeCaseNamingConvention();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(TenancyModule.Schema);

        modelBuilder.Entity<TenantRecord>(entity =>
        {
            entity.ToTable("tenant", t =>
            {
                t.HasCheckConstraint("ck_tenant_code_format", $"code ~ '{TenantCode.Pattern}'");
                t.HasCheckConstraint("ck_tenant_status", "status IN ('active', 'inactive')");
                t.HasCheckConstraint("ck_tenant_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
                t.HasCheckConstraint("ck_tenant_display_name_not_blank", "btrim(display_name) <> ''");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasConversion(new GuidIdentifierValueConverter<TenantId>()).ValueGeneratedNever();
            entity.Property(x => x.Code).HasConversion(code => code.Value, value => TenantCode.Parse(value)).IsRequired();
            entity.HasIndex(x => x.Code).IsUnique();
            entity.Property(x => x.DisplayName).IsRequired();
            entity.Property(x => x.Status)
                .HasConversion(status => status == TenantStatus.Active ? "active" : "inactive", value => ParseStatus(value))
                .IsRequired();
            entity.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
        });
    }

    private static TenantStatus ParseStatus(string value) => value switch
    {
        "active" => TenantStatus.Active,
        "inactive" => TenantStatus.Inactive,
        _ => throw new InvalidOperationException("tenancy.tenant.status の値が不正です。"),
    };
}

/// <summary>医療機関の台帳の1行。削除しない（無効にするだけ。docs/specs/tenant-isolation.md 4.1節）。</summary>
internal sealed class TenantRecord
{
    public TenantId Id { get; set; }

    public required TenantCode Code { get; set; }

    public required string DisplayName { get; set; }

    public TenantStatus Status { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>dotnet ef で移行ファイルを作るときだけ使う。実際のDBには接続しない。</summary>
internal sealed class TenancyDbContextDesignTimeFactory : IDesignTimeDbContextFactory<TenancyDbContext>
{
    public TenancyDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<TenancyDbContext>();
        TenancyDbContext.Configure(options, "Host=localhost;Database=design_time_only");
        return new TenancyDbContext(options.Options);
    }
}
