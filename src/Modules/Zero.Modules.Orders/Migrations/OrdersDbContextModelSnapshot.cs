using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Zero.Modules.Orders.Migrations;

/// <summary>EF のモデルの写し。表は移行の SQL だけで作り、EF のモデルには載せない（<see cref="OrdersDbContext"/>）ので、既定のスキーマだけを持つ。</summary>
[DbContext(typeof(OrdersDbContext))]
internal sealed class OrdersDbContextModelSnapshot : ModelSnapshot
{
    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder
            .HasDefaultSchema("orders")
            .HasAnnotation("ProductVersion", "10.0.15")
            .HasAnnotation("Relational:MaxIdentifierLength", 63);
        modelBuilder.UseIdentityByDefaultColumns();
    }
}
