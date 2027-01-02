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
    /// 利用停止・無効の職員（#84、docs/specs/staff-administration.md 15節）は含めない。
    /// 同じ氏名の医師を見分けるための利用者ID を添える（同 21.8。#1451）。
    /// </summary>
    Task<IReadOnlyList<PhysicianCandidate>> ListActivePhysiciansAsync(CancellationToken cancellationToken);

    /// <summary>
    /// いまの医療機関の、医師の職種を持つ職員か（受付を作るときの担当医の確かめ。visit-flow.md 4.2節）。別の医療機関の職員と、利用停止・無効の職員は false。
    /// </summary>
    Task<bool> IsActivePhysicianAsync(StaffId staff, CancellationToken cancellationToken);

    /// <summary>
    /// いまの医療機関の、医師の職種を持つ職員か。利用状態は見ない（docs/specs/staff-administration.md 15節。#84 で足した）。
    /// 会計連携の医師コードの対応づけだけが使う：診療を行った医師の符号を送るためのもので、その人が今ログインできるかとは関係がない。
    /// 新しい担当・確認者を決めるときは <see cref="IsActivePhysicianAsync"/> を使う。
    /// </summary>
    Task<bool> HasPhysicianRoleAsync(StaffId staff, CancellationToken cancellationToken);

    /// <summary>
    /// 会計連携の医師コードの対応づけの画面（#1641）の一覧：いまの医療機関の、医師の職種を持つ職員の全部（利用停止・無効も含む。対応づけが通すのと同じ範囲）と、
    /// <paramref name="alsoInclude"/> のうち医師の職種を持たない職員。表示名、利用者ID の順。
    /// </summary>
    Task<IReadOnlyList<PhysicianRoleStaff>> ListPhysicianRoleStaffAsync(IReadOnlyCollection<StaffId> alsoInclude, CancellationToken cancellationToken);

    /// <summary>
    /// 職員IDの集まりから、利用者ID（ログインに使う名前）と利用状態（active・suspended・disabled）を返す。いまの医療機関にない職員は結果に含めない
    /// （#84 で足した。会計連携の医師の対応の一覧が、同じ氏名の職員を取り違えないために管理者と医事職員に見せる。患者の画面には出さない）。
    /// </summary>
    Task<IReadOnlyDictionary<StaffId, StaffAccount>> GetAccountsAsync(IReadOnlyCollection<StaffId> staff, CancellationToken cancellationToken);

    /// <summary>
    /// いまの医療機関の職員で、その操作を持つか（docs/specs/care-followup.md 6.8節。#273 で足した）。別の医療機関の職員・存在しない職員は false。
    /// 「△」の欄は医療機関の設定を読み、読めなければ広げない（tenant-settings.md 4.4）。利用停止・無効の職員は false（#84）。
    /// </summary>
    Task<bool> CanStaffPerformAsync(StaffId staff, Operation operation, CancellationToken cancellationToken);

    /// <summary>
    /// いまの医療機関の、その操作を持つ職員の一覧（担当の候補。care-followup.md 6.8節・12.11 の4）。表示名の順。
    /// 職種の名前（physician・nurse・dietitian・clerk・admin）を添える。ログインに使う利用者IDは返さない。利用停止・無効の職員は含めない（#84）。
    /// </summary>
    Task<IReadOnlyList<StaffWithRoles>> ListStaffWithOperationAsync(Operation operation, CancellationToken cancellationToken);

    /// <summary>職員ごとに、いまの医療機関の職員でその操作を持つか（一覧の「担当が無効」の印。まとめて引く。care-followup.md 6.8節）。</summary>
    Task<IReadOnlyDictionary<StaffId, bool>> GetStaffOperationStatesAsync(IReadOnlyCollection<StaffId> staff, Operation operation, CancellationToken cancellationToken);

    /// <summary>
    /// 職員ごとに、今ログインできるか：利用状態が有効で、パスワードと2つ目の要素がそろい、仮のパスワードの期限が切れていない
    /// （docs/specs/staff-administration.md 15節。#84 の実装E で足した）。いまの医療機関にいない職員は false。職種と操作の権限は見ない。
    /// 検査結果の確認者を決めるとき・確かめるときに、医師・操作の確かめと合わせて使う：登録しただけの医師に結果が割り当たると、だれも見ないまま残る。
    /// 失敗によるロックの間と、期限の内の仮のパスワードは「できる」。担当医の候補と受付の担当医には使わない（同15節）。
    /// </summary>
    Task<IReadOnlyDictionary<StaffId, bool>> GetLoginStatesAsync(IReadOnlyCollection<StaffId> staff, CancellationToken cancellationToken);

    /// <summary>
    /// 職員のその時点の職種の名前（physician・nurse・dietitian・clerk・admin）を、同じ順で返す（docs/specs/lab-result-followups.md 7.1。#950 で足した）。
    /// 記録に「誰が」を出すときに使う：職種を変えた後も、記録した時点の職種を出す（職種の変更の履歴から決める）。いまの医療機関にいない職員は空。
    /// 表示のための読みで、認可の判断には使わない（認可は今の職種で確かめる）。
    /// </summary>
    Task<IReadOnlyList<IReadOnlyList<string>>> GetRolesAtAsync(IReadOnlyList<(StaffId Staff, DateTimeOffset At)> uses, CancellationToken cancellationToken);
}

/// <summary>担当医の候補：職員IDと表示名と利用者ID（ログインに使う名前）。</summary>
public sealed record PhysicianCandidate(StaffId StaffId, string DisplayName, string UserId);

/// <summary>医師の対応の一覧の1人（#1641）。<see cref="IsPhysician"/> が false は、対応があるが医師の職種を外れた職員。</summary>
public sealed record PhysicianRoleStaff(StaffId StaffId, string DisplayName, string UserId, string UsageStatus, bool IsPhysician);

/// <summary>職員の利用者IDと利用状態（staff-administration.md 4.1）。</summary>
public sealed record StaffAccount(string UserId, string UsageStatus);

/// <summary>職員IDと表示名と職種の名前（担当の候補。care-followup.md 12.11 の4）。</summary>
public sealed record StaffWithRoles(StaffId StaffId, string DisplayName, IReadOnlyList<string> Roles);

internal sealed class StaffDirectory(AccessDbContext db, IUnitOfWork unitOfWork, TimeProvider clock) : IStaffDirectory
{
    private static readonly string PhysicianRole = StaffRoles.Name(StaffRole.Physician);

    public async Task<IReadOnlyList<PhysicianCandidate>> ListActivePhysiciansAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var rows = await db.Staff.AsNoTracking()
            .Where(s => s.Roles.Contains(PhysicianRole))
            .Join(ActiveUsers(), s => s.UserId, u => u.Id, (s, u) => new { s.Id, u.DisplayName, u.LoginId })
            .ToListAsync(cancellationToken);
        return rows.OrderBy(r => r.DisplayName, StringComparer.Ordinal).ThenBy(r => r.Id.Value)
            .Select(r => new PhysicianCandidate(r.Id, r.DisplayName, r.LoginId.Value)).ToList();
    }

    public async Task<bool> IsActivePhysicianAsync(StaffId staff, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        return await db.Staff.AsNoTracking().Where(s => s.Id == staff && s.Roles.Contains(PhysicianRole))
            .Join(ActiveUsers(), s => s.UserId, u => u.Id, (s, u) => s.Id).AnyAsync(cancellationToken);
    }

    public async Task<bool> HasPhysicianRoleAsync(StaffId staff, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        return await db.Staff.AsNoTracking().AnyAsync(s => s.Id == staff && s.Roles.Contains(PhysicianRole), cancellationToken);
    }

    public async Task<IReadOnlyList<PhysicianRoleStaff>> ListPhysicianRoleStaffAsync(IReadOnlyCollection<StaffId> alsoInclude, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(alsoInclude);
        await unitOfWork.BeginAsync(cancellationToken);
        var ids = alsoInclude.Distinct().ToList();
        var rows = await db.Staff.AsNoTracking()
            .Where(s => s.Roles.Contains(PhysicianRole) || ids.Contains(s.Id))
            .Join(db.Users.AsNoTracking(), s => s.UserId, u => u.Id, (s, u) => new { s.Id, u.DisplayName, u.LoginId, u.UsageStatus, IsPhysician = s.Roles.Contains(PhysicianRole) })
            .ToListAsync(cancellationToken);
        return rows.OrderBy(r => r.DisplayName, StringComparer.Ordinal).ThenBy(r => r.LoginId.Value, StringComparer.Ordinal)
            .Select(r => new PhysicianRoleStaff(r.Id, r.DisplayName, r.LoginId.Value, r.UsageStatus, r.IsPhysician)).ToList();
    }

    public async Task<IReadOnlyDictionary<StaffId, StaffAccount>> GetAccountsAsync(IReadOnlyCollection<StaffId> staff, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(staff);
        if (staff.Count == 0)
        {
            return new Dictionary<StaffId, StaffAccount>();
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var ids = staff.Distinct().ToList();
        var rows = await db.Staff.AsNoTracking().Where(s => ids.Contains(s.Id))
            .Join(db.Users.AsNoTracking(), s => s.UserId, u => u.Id, (s, u) => new { s.Id, u.LoginId, u.UsageStatus })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(r => r.Id, r => new StaffAccount(r.LoginId.Value, r.UsageStatus));
    }

    /// <summary>利用状態が有効な利用者。</summary>
    private IQueryable<UserAccount> ActiveUsers() => db.Users.AsNoTracking().Where(u => u.UsageStatus == UsageStatuses.Active);

    public async Task<bool> CanStaffPerformAsync(StaffId staff, Operation operation, CancellationToken cancellationToken)
    {
        var states = await GetStaffOperationStatesAsync([staff], operation, cancellationToken);
        return states.TryGetValue(staff, out var allowed) && allowed;
    }

    public async Task<IReadOnlyList<StaffWithRoles>> ListStaffWithOperationAsync(Operation operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        await unitOfWork.BeginAsync(cancellationToken);
        var rows = await db.Staff.AsNoTracking()
            .Join(ActiveUsers(), s => s.UserId, u => u.Id, (s, u) => new { s.Id, s.Roles, u.DisplayName })
            .ToListAsync(cancellationToken);
        var result = new List<StaffWithRoles>();
        foreach (var row in rows.OrderBy(r => r.DisplayName, StringComparer.Ordinal).ThenBy(r => r.Id.Value))
        {
            if (await IsAllowedAsync(row.Roles, operation, cancellationToken))
            {
                result.Add(new StaffWithRoles(row.Id, row.DisplayName, StaffRoles.FromStored(row.Roles).Select(StaffRoles.Name).ToList()));
            }
        }

        return result;
    }

    public async Task<IReadOnlyDictionary<StaffId, bool>> GetStaffOperationStatesAsync(IReadOnlyCollection<StaffId> staff, Operation operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(staff);
        ArgumentNullException.ThrowIfNull(operation);
        var result = new Dictionary<StaffId, bool>();
        if (staff.Count == 0)
        {
            return result;
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var ids = staff.Distinct().ToList();
        var rows = await db.Staff.AsNoTracking().Where(s => ids.Contains(s.Id))
            .Join(ActiveUsers(), s => s.UserId, u => u.Id, (s, u) => new { s.Id, s.Roles }).ToListAsync(cancellationToken);
        foreach (var id in ids)
        {
            var row = rows.FirstOrDefault(r => r.Id == id);
            result[id] = row is not null && await IsAllowedAsync(row.Roles, operation, cancellationToken);
        }

        return result;
    }

    public async Task<IReadOnlyDictionary<StaffId, bool>> GetLoginStatesAsync(IReadOnlyCollection<StaffId> staff, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(staff);
        if (staff.Count == 0)
        {
            return new Dictionary<StaffId, bool>();
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var ids = staff.Distinct().ToList();
        var able = (await db.Staff.AsNoTracking().Where(s => ids.Contains(s.Id))
            .Join(db.Users.AsNoTracking().Where(AdminOperationGuard.CanLogIn(clock.GetUtcNow())), s => s.UserId, u => u.Id, (s, u) => s.Id)
            .ToListAsync(cancellationToken)).ToHashSet();
        return ids.ToDictionary(id => id, able.Contains);
    }

    public async Task<IReadOnlyList<IReadOnlyList<string>>> GetRolesAtAsync(IReadOnlyList<(StaffId Staff, DateTimeOffset At)> uses, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(uses);
        if (uses.Count == 0)
        {
            return [];
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var timeline = await PortableStaffCheck.LoadAsync(unitOfWork, cancellationToken);
        return uses.Select(IReadOnlyList<string> (u) => (timeline.RolesAt(u.Staff, u.At.UtcDateTime) ?? new HashSet<StaffRole>()).Order().Select(StaffRoles.Name).ToList()).ToList();
    }

    /// <summary>職種と操作の表（REQ-701）で判断する。「△」の欄は、同じ作業の単位で医療機関の設定を読む。読めない値は広げない。</summary>
    private async Task<bool> IsAllowedAsync(IEnumerable<string> storedRoles, Operation operation, CancellationToken cancellationToken) =>
        await OperationPolicy.IsAllowedAsync(operation, StaffRoles.FromStored(storedRoles), ReadSettingAsync, cancellationToken);

    private async ValueTask<IReadOnlySet<StaffRole>> ReadSettingAsync(PermissionSettingDefinition definition, CancellationToken cancellationToken)
    {
        var row = await db.PermissionSettingValues.AsNoTracking().SingleOrDefaultAsync(s => s.Key == definition.Key, cancellationToken);
        return PermissionSettings.ReadStored(definition, row?.Value) ?? new HashSet<StaffRole>();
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
