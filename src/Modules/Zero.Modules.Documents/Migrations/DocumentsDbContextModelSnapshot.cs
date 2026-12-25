using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Zero.Modules.Documents.Migrations;

/// <summary>EF のモデルの写し。表は移行の SQL だけで作り、EF のモデルには載せない（<see cref="DocumentsDbContext"/>）ので、既定のスキーマだけを持つ。</summary>
[DbContext(typeof(DocumentsDbContext))]
internal sealed class DocumentsDbContextModelSnapshot : ModelSnapshot
{
    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder
            .HasDefaultSchema("documents")
            .HasAnnotation("ProductVersion", "10.0.15")
            .HasAnnotation("Relational:MaxIdentifierLength", 63);
        modelBuilder.UseIdentityByDefaultColumns();
    }
}
