using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Access;

/// <summary>
/// 職員の表示名を引く読み取りだけの公開の口（docs/specs/m2-modules.md 4節、docs/specs/patients.md 5.4節。#87 で足した）。
/// 医療機関は ITenantContext（行単位のセキュリティと共通フィルタ）から決まり、引数では受け取らない。
/// 作業の単位のトランザクションの中で呼ぶ。
/// </summary>
public interface IStaffDirectory
{
    /// <summary>職員IDの集まりから表示名を返す。いまの医療機関にない職員は結果に含めない。</summary>
    Task<IReadOnlyDictionary<StaffId, string>> GetDisplayNamesAsync(IReadOnlyCollection<StaffId> staff, CancellationToken cancellationToken);

    /// <summary>
    /// 担当医の候補：医師の職種を持つ、いまの医療機関の職員（docs/specs/visit-flow.md 4.2節。#244 で足した）。表示名の順。
    /// 利用者の無効化（#84）はまだないので、医師の職種を持つ職員をすべて「有効」として返す。#84 で無効の職員を除く。
    /// </summary>
    Task<IReadOnlyList<StaffSummary>> ListActivePhysiciansAsync(CancellationToken cancellationToken);

    /// <summary>いまの医療機関の、医師の職種を持つ職員か（受付を作るときの担当医の確かめ。visit-flow.md 4.2節）。別の医療機関の職員は false。</summary>
    Task<bool> IsActivePhysicianAsync(StaffId staff, CancellationToken cancellationToken);
}

/// <summary>職員IDと表示名。</summary>
public sealed record StaffSummary(StaffId StaffId, string DisplayName);

internal sealed class StaffDirectory(AccessDbContext db, IUnitOfWork unitOfWork) : IStaffDirectory
{
    private static readonly string PhysicianRole = StaffRoles.Name(StaffRole.Physician);

    public async Task<IReadOnlyList<StaffSummary>> ListActivePhysiciansAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var rows = await db.Staff.AsNoTracking()
            .Where(s => s.Roles.Contains(PhysicianRole))
            .Join(db.Users.AsNoTracking(), s => s.UserId, u => u.Id, (s, u) => new { s.Id, u.DisplayName })
            .ToListAsync(cancellationToken);
        return rows.OrderBy(r => r.DisplayName, StringComparer.Ordinal).ThenBy(r => r.Id.Value)
            .Select(r => new StaffSummary(r.Id, r.DisplayName)).ToList();
    }

    public async Task<bool> IsActivePhysicianAsync(StaffId staff, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        return await db.Staff.AsNoTracking().AnyAsync(s => s.Id == staff && s.Roles.Contains(PhysicianRole), cancellationToken);
    }

    public async Task<IReadOnlyDictionary<StaffId, string>> GetDisplayNamesAsync(IReadOnlyCollection<StaffId> staff, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(staff);
        if (staff.Count == 0)
        {
            return new Dictionary<StaffId, string>();
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var ids = staff.Distinct().ToList();
        var rows = await db.Staff.AsNoTracking()
            .Where(s => ids.Contains(s.Id))
            .Join(db.Users.AsNoTracking(), s => s.UserId, u => u.Id, (s, u) => new { s.Id, u.DisplayName })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(r => r.Id, r => r.DisplayName);
    }
}
