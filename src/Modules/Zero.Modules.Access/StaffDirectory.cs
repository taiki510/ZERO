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
}

internal sealed class StaffDirectory(AccessDbContext db, IUnitOfWork unitOfWork) : IStaffDirectory
{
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
