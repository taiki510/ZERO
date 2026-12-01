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
}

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
}
