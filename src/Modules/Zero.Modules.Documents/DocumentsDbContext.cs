using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;

namespace Zero.Modules.Documents;

/// <summary>
/// 文書のモジュールの表（documents スキーマ。docs/specs/documents.md 5節、ADR-0063）。
/// 表は移行の SQL（<c>Migrations/20261225010000_InitialDocuments</c>）だけで作り、EF のモデルには載せない（指示のモジュールと同じ形）。読み書きは
/// <see cref="DocumentsDb"/> が作業の単位の接続とトランザクションで SQL を直に流して行う（複合の外部キー・遅らせる外部キー・種類の組の CHECK を、SQL の形のまま扱うため）。
/// この DbContext は、移行の履歴の表（documents.__ef_migrations_history）と、作業の単位への結び付けのためだけにある。
/// </summary>
internal sealed class DocumentsDbContext : TenantScopedDbContext
{
    public DocumentsDbContext(DbContextOptions<DocumentsDbContext> options, TenantScope scope)
        : base(options, scope)
    {
    }

    /// <summary>移行だけに使う。</summary>
    internal DocumentsDbContext(DbContextOptions<DocumentsDbContext> options)
        : base(options)
    {
    }

    internal static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", DocumentsModule.Schema))
            .UseSnakeCaseNamingConvention();

    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(DocumentsModule.Schema);
    }
}
