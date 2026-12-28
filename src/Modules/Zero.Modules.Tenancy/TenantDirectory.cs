using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Tenancy;

/// <summary>医療機関の台帳を引く口（docs/specs/m2-modules.md 4節）。</summary>
public interface ITenantDirectory
{
    /// <summary>
    /// ログインの入口だけが使う。有効な医療機関のIDを返し、存在しない・無効のどちらも null（区別を返さない。3.3節の3）。
    /// tenancy.tenant は医療機関で分けない表なので、いまの医療機関が未設定のままで引ける。
    /// </summary>
    Task<TenantId?> FindActiveByCodeAsync(TenantCode code, CancellationToken cancellationToken);

    /// <summary>セッションの確かめ直しで使う（3.1節の4）。存在しない・無効なら false。</summary>
    Task<bool> IsActiveAsync(TenantId id, CancellationToken cancellationToken);

    /// <summary>
    /// 有効な医療機関のIDとコードの一覧（#146。ログインの入口の守りが、起動時に医療機関ごとの記憶を作り直すために使う。
    /// authentication.md 12.4節）。医療機関で分けない表なので、いまの医療機関が未設定のままで引ける。
    /// </summary>
    Task<IReadOnlyList<(TenantId Id, TenantCode Code)>> ListActiveAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 医療機関のコードと表示名（#84 の実装E。職員の一覧と CSV の見出しに、どの医療機関のものかを出す）。いまの医療機関のIDだけを渡す
    /// （医療機関で分けない表なので、行単位のセキュリティは効かない）。
    /// </summary>
    Task<TenantIdentity> GetIdentityAsync(TenantId id, CancellationToken cancellationToken);
}

/// <summary>医療機関のコードと表示名。</summary>
public sealed record TenantIdentity(TenantCode Code, string DisplayName);

internal sealed class TenantDirectory(TenancyDbContext db) : ITenantDirectory
{
    public async Task<TenantId?> FindActiveByCodeAsync(TenantCode code, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(code);
        var found = await db.Tenants.AsNoTracking()
            .Where(t => t.Code == code && t.Status == TenantStatus.Active)
            .Select(t => (TenantId?)t.Id)
            .SingleOrDefaultAsync(cancellationToken);
        return found;
    }

    public Task<bool> IsActiveAsync(TenantId id, CancellationToken cancellationToken) =>
        db.Tenants.AsNoTracking().AnyAsync(t => t.Id == id && t.Status == TenantStatus.Active, cancellationToken);

    public async Task<IReadOnlyList<(TenantId Id, TenantCode Code)>> ListActiveAsync(CancellationToken cancellationToken)
    {
        var rows = await db.Tenants.AsNoTracking()
            .Where(t => t.Status == TenantStatus.Active)
            .OrderBy(t => t.Code)
            .Select(t => new { t.Id, t.Code })
            .ToListAsync(cancellationToken);
        return rows.Select(r => (r.Id, r.Code)).ToList();
    }

    public async Task<TenantIdentity> GetIdentityAsync(TenantId id, CancellationToken cancellationToken)
    {
        var row = await db.Tenants.AsNoTracking().Where(t => t.Id == id).Select(t => new { t.Code, t.DisplayName }).SingleAsync(cancellationToken);
        return new TenantIdentity(row.Code, row.DisplayName);
    }
}
