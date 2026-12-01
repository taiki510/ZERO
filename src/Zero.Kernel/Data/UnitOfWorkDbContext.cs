using Microsoft.EntityFrameworkCore;

namespace Zero.Kernel.Data;

/// <summary>
/// 要求の範囲の作業の単位。医療機関で分けない表を持つ DbContext（<see cref="UnitOfWorkDbContext"/>）が受け取る。
/// </summary>
public sealed class UnitOfWorkScope
{
    internal UnitOfWorkScope(UnitOfWork unitOfWork) => UnitOfWork = unitOfWork;

    internal UnitOfWork UnitOfWork { get; }
}

/// <summary>
/// 医療機関で分けない表（医療機関の台帳など）を持つモジュールの DbContext の土台（#104 のコードレビュー推奨1）。
/// 要求の範囲では、作業の単位の接続とトランザクションを使い、自分では接続を開かない（
/// <see cref="KernelServiceCollectionExtensions.AddUnitOfWorkDbContext{TContext}"/>）。
/// 1つの要求が DB の接続を2本同時に持たないため、同時に来た要求の数がプールの上限を超えても、
/// 全員が2本目を待って止まることがない（docs/specs/tenant-isolation.md 3.2・3.3節）。
/// 照会は作業の単位のトランザクションの中でだけ出せる（外なら例外）。医療機関の共通フィルタは付けない。
/// </summary>
public abstract class UnitOfWorkDbContext : DbContext
{
    private readonly UnitOfWorkScope? _scope;

    /// <summary>要求の範囲で使う構築子。作業の単位のトランザクションにつながる。</summary>
    protected UnitOfWorkDbContext(DbContextOptions options, UnitOfWorkScope scope)
        : base(options)
    {
        ArgumentNullException.ThrowIfNull(scope);
        _scope = scope;
        scope.UnitOfWork.Attach(this);
    }

    /// <summary>移行・運用者のコマンド（所有者の接続）と、移行ファイルを作るときに使う構築子。作業の単位にはつながらない。</summary>
    protected UnitOfWorkDbContext(DbContextOptions options)
        : base(options)
    {
    }

    internal UnitOfWork? UnitOfWork => _scope?.UnitOfWork;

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
}
