using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;

namespace Zero.Kernel.Data;

/// <summary>
/// 医療機関で分ける表のエンティティ。DB では <c>tenant_id uuid NOT NULL</c> に行単位のセキュリティがかかる
/// （移行で <see cref="TenantIsolationMigrations.EnableTenantIsolation"/> を呼ぶ。EF のモデルには出ない）。
/// 値は保存の前に <see cref="TenantScopedDbContext"/> がいまの医療機関から入れる。
/// </summary>
public interface ITenantScoped
{
    TenantId TenantId { get; }
}

/// <summary>要求の範囲の、いまの医療機関と作業の単位。医療機関で分ける表を持つ DbContext が受け取る。</summary>
public sealed class TenantScope
{
    internal TenantScope(ITenantContext tenant, UnitOfWork unitOfWork)
    {
        Tenant = tenant;
        UnitOfWork = unitOfWork;
    }

    internal ITenantContext Tenant { get; }

    internal UnitOfWork UnitOfWork { get; }
}

/// <summary>
/// 医療機関で分ける表を持つモジュールの DbContext の土台（docs/specs/tenant-isolation.md 2・3.2・4.2節）。
/// <list type="bullet">
/// <item>すべてのエンティティは <see cref="ITenantScoped"/> を実装し、医療機関の共通フィルタを持つ（実装していなければモデルの作成で例外）。</item>
/// <item>いまの医療機関が未設定のまま照会すると、共通フィルタの値を作るところで例外になる。</item>
/// <item>追加する行の医療機関IDは、いまの医療機関から入れる。既存の行の医療機関IDを変えようとしたら例外。</item>
/// <item>作業の単位の接続とトランザクションを使い、自分では接続を開かない（<see cref="KernelServiceCollectionExtensions.AddTenantScopedDbContext{TContext}"/>）。</item>
/// </list>
/// </summary>
public abstract class TenantScopedDbContext : DbContext
{
    private readonly TenantScope? _scope;

    /// <summary>要求の範囲で使う構築子。作業の単位のトランザクションにつながる。</summary>
    protected TenantScopedDbContext(DbContextOptions options, TenantScope scope)
        : base(options)
    {
        ArgumentNullException.ThrowIfNull(scope);
        _scope = scope;
        scope.UnitOfWork.Attach(this);
    }

    /// <summary>移行と、移行ファイルを作るときだけに使う構築子。照会と保存はできない。</summary>
    protected TenantScopedDbContext(DbContextOptions options)
        : base(options)
    {
    }

    internal UnitOfWork? UnitOfWork => _scope?.UnitOfWork;

    /// <summary>共通フィルタが比べる値。未設定なら例外（0行のまま気づかずに進まないため）。</summary>
    internal TenantId FilterTenant => RequiredTenant;

    private TenantId RequiredTenant =>
        (_scope ?? throw new InvalidOperationException("移行用の DbContext では照会と保存はできません。")).Tenant.Required;

    /// <summary>モジュールのモデルを作る。作った後に、すべてのエンティティへ医療機関の共通フィルタを付ける。</summary>
    protected abstract void BuildModel(ModelBuilder modelBuilder);

    protected sealed override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        BuildModel(modelBuilder);

        var apply = typeof(TenantScopedDbContext).GetMethod(nameof(ApplyTenantIsolation), BindingFlags.NonPublic | BindingFlags.Instance)!;
        foreach (var entityType in modelBuilder.Model.GetEntityTypes().ToList())
        {
            if (!typeof(ITenantScoped).IsAssignableFrom(entityType.ClrType))
            {
                throw new InvalidOperationException(
                    $"{GetType().Name} のエンティティ {entityType.ClrType.Name} が ITenantScoped を実装していません。医療機関で分けない表は別の DbContext に置きます。");
            }

            apply.MakeGenericMethod(entityType.ClrType).Invoke(this, [modelBuilder]);
        }
    }

    private void ApplyTenantIsolation<TEntity>(ModelBuilder modelBuilder)
        where TEntity : class, ITenantScoped
    {
        var entity = modelBuilder.Entity<TEntity>();
        entity.Property(e => e.TenantId)
            .HasColumnName("tenant_id")
            .HasConversion(new GuidIdentifierValueConverter<TenantId>())
            .IsRequired();
        entity.HasQueryFilter(e => e.TenantId == FilterTenant);
    }

    public override void Dispose()
    {
        _scope?.UnitOfWork.Detach(this);
        base.Dispose();
        GC.SuppressFinalize(this);
    }

    public override ValueTask DisposeAsync()
    {
        _scope?.UnitOfWork.Detach(this);
        GC.SuppressFinalize(this);
        return base.DisposeAsync();
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampTenant();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampTenant();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>追加する行に、いまの医療機関を入れる。既存の行の医療機関IDの変更と、別の医療機関の行の追加は拒む（4.2節）。</summary>
    private void StampTenant()
    {
        foreach (var entry in ChangeTracker.Entries<ITenantScoped>())
        {
            var property = entry.Property(e => e.TenantId);
            switch (entry.State)
            {
                case EntityState.Added:
                    var current = RequiredTenant;
                    if (property.CurrentValue.Value != Guid.Empty && property.CurrentValue != current)
                    {
                        throw new InvalidOperationException("いまの医療機関と違う医療機関の行は追加できません。");
                    }

                    property.CurrentValue = current;
                    break;
                case EntityState.Modified or EntityState.Deleted:
                    if (property.IsModified || ChangedFromOriginal(property))
                    {
                        throw new InvalidOperationException("既存の行の医療機関IDは変えられません。");
                    }

                    break;
            }
        }
    }

    private static bool ChangedFromOriginal(PropertyEntry<ITenantScoped, TenantId> property) =>
        property.OriginalValue != property.CurrentValue;
}
