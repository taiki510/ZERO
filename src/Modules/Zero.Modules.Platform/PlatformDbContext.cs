using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Zero.Modules.Platform;

internal sealed class PlatformDbContext(DbContextOptions<PlatformDbContext> options) : DbContext(options)
{
    public DbSet<InstanceRecord> Instance => Set<InstanceRecord>();

    internal static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", PlatformModule.Schema))
            .UseSnakeCaseNamingConvention();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(PlatformModule.Schema);

        modelBuilder.Entity<InstanceRecord>(entity =>
        {
            entity.ToTable("instance");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasDefaultValueSql("gen_random_uuid()");
            entity.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
        });
    }
}

/// <summary>
/// DBインスタンスを識別する1行だけの記録。復元演習で「復元したDBが元と同じものか」を確かめるのに使う。
/// 医療機関で分けない表（システム全体で1行）。zero_app には SELECT だけを移行で与えている（ADR-0013）。
/// </summary>
internal sealed class InstanceRecord
{
    public Guid Id { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>dotnet ef で移行ファイルを作るときだけ使う。実際のDBには接続しない。</summary>
internal sealed class PlatformDbContextDesignTimeFactory : IDesignTimeDbContextFactory<PlatformDbContext>
{
    public PlatformDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<PlatformDbContext>();
        PlatformDbContext.Configure(options, "Host=localhost;Database=design_time_only");
        return new PlatformDbContext(options.Options);
    }
}
