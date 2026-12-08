using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;

namespace Zero.Modules.Orders;

/// <summary>
/// 指示のモジュールの表（orders スキーマ。docs/specs/prescriptions.md 5節、ADR-0036）。
/// 表は移行の SQL（<c>Migrations/20261208040000_InitialOrders</c>）だけで作り、EF のモデルには載せない。読み書きは <see cref="PrescriptionStore"/> が
/// 作業の単位の接続とトランザクションで SQL を直に流して行う（複合の外部キー・量の組の CHECK・配列の列を、SQL の形のまま読み書きするため）。
/// この DbContext は、移行の履歴の表（orders.__ef_migrations_history）と、作業の単位への結び付け（他のモジュールと同じ流れ）のためだけにある。
/// </summary>
internal sealed class OrdersDbContext : TenantScopedDbContext
{
    public OrdersDbContext(DbContextOptions<OrdersDbContext> options, TenantScope scope)
        : base(options, scope)
    {
    }

    /// <summary>移行だけに使う。</summary>
    internal OrdersDbContext(DbContextOptions<OrdersDbContext> options)
        : base(options)
    {
    }

    internal static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", OrdersModule.Schema))
            .UseSnakeCaseNamingConvention();

    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(OrdersModule.Schema);
    }
}
