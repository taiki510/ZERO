using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;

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

    public DbSet<ImportEventRecord> ImportEvents => Set<ImportEventRecord>();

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

        modelBuilder.Entity<ImportEventRecord>(entity =>
        {
            entity.ToTable("import_event", t =>
            {
                t.HasCheckConstraint("ck_import_event_event", "event IN ('started', 'failed', 'succeeded')");
                t.HasCheckConstraint("ck_import_event_rule_only_when_failed", "(event = 'failed') = (rule IS NOT NULL)");
                t.HasCheckConstraint("ck_import_event_rule_format", "rule IS NULL OR (length(rule) <= 200 AND rule ~ '^[a-z0-9_]+(\\.[a-z0-9_]+)*$')");
                t.HasCheckConstraint("ck_import_event_manifest_sha256", "manifest_sha256 ~ '^[0-9a-f]{64}$'");
                t.HasCheckConstraint("ck_import_event_clock_tolerance", $"clock_tolerance_minutes BETWEEN {ImportClockTolerance.DefaultMinutes} AND {ImportClockTolerance.MaximumMinutes}");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.Event).IsRequired();
            entity.Property(x => x.ManifestSha256).HasColumnName("manifest_sha256").IsRequired();
            entity.Property(x => x.TargetTenantId).HasConversion(new GuidIdentifierValueConverter<TenantId>());
            entity.Property(x => x.OccurredAt).HasDefaultValueSql("clock_timestamp()");
            entity.HasIndex(x => new { x.ImportId, x.Event }).IsUnique();
            entity.HasIndex(x => x.ImportId).IsUnique().HasFilter("event <> 'started'").HasDatabaseName("ux_import_event_import_id_finished");
            entity.HasIndex(x => x.TargetTenantId);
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

/// <summary>
/// 医療機関の取り込みの記録の1行（docs/specs/tenant-import-retry.md 6.1節、ADR-0069）。1回の取り込みで started と、終わりの1行（failed か succeeded）を書く。
/// 追記だけ：書き換え・削除・TRUNCATE は、所有者でもトリガー（import_event_append_only。移行の SQL）が拒む。zero_app には何の権限も与えない。
/// 医療機関で分けない表で、失敗した取り込みの医療機関は台帳にないので、target_tenant_id に外部キーを張らない。コード・表示名・行の値は入れない。
/// </summary>
internal sealed class ImportEventRecord
{
    public Guid Id { get; set; }

    public Guid ImportId { get; set; }

    public required string Event { get; set; }

    public Guid ExportId { get; set; }

    public required string ManifestSha256 { get; set; }

    public TenantId TargetTenantId { get; set; }

    public int ClockToleranceMinutes { get; set; }

    public string? Rule { get; set; }

    public DateTimeOffset OccurredAt { get; set; }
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
