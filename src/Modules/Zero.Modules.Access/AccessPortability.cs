using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using NpgsqlTypes;
using Zero.Kernel;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Kernel.Tenancy;

namespace Zero.Modules.Access;

/// <summary>運用者の手順の利用者（だれもログインしていない）。</summary>
internal sealed class PortabilityUser : ICurrentUser
{
    public bool IsAuthenticated => false;

    public UserId? UserId => null;

    public StaffId? StaffId => null;

    public Guid? SessionId => null;
}

/// <summary>書き出し・取り込みの登録（運用者の手順が組み立てる。docs/specs/tenant-export.md 3節）。</summary>
public static class AccessPortability
{
    /// <summary>利用者・職員の部分と、職員の時点の職種の確かめの口を登録する。AddZeroKernel の後に呼ぶ。</summary>
    public static IServiceCollection AddAccessPortability(this IServiceCollection services)
    {
        services.AddScoped<ITenantPortableSection, AccessPortableSection>();
        services.TryAddSingleton(new ImportClockTolerance()); // 時計のずれの幅。取り込みの手順が、運用者の指定した幅で先に登録する（tenant-import-retry.md 7節）
        services.AddScoped<IPortableStaffCheck, PortableStaffCheck>();
        services.AddScoped<IPortableFacilityProfileCheck, PortableFacilityProfileCheck>();

        // 文書（documents）の取り込みが、出所の写しを各モジュールの公開の読みの口で照らすために要るもの（documents.md 11節、#550）。職員のいない利用者で、権限を要る操作は通らない。
        services.AddTenantScopedDbContext<AccessDbContext>(
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", AccessModule.Schema),
            options => options.UseSnakeCaseNamingConvention());
        services.TryAddSingleton(TimeProvider.System); // StaffDirectory の「今ログインできるか」の時刻
        services.AddScoped<IStaffDirectory, StaffDirectory>();
        services.AddScoped<ICurrentUser, PortabilityUser>();
        return services;
    }
}

/// <summary>
/// 取り込みの中で、他のモジュールの行が指す医療機関の情報の版を確かめる公開の口（docs/specs/prescription-slips.md 13節、ADR-0016、#541）。Access の取り込みの後に呼ぶ。
/// </summary>
public interface IPortableFacilityProfileCheck
{
    /// <summary>いまの医療機関にない版（行単位のセキュリティにより、別の医療機関の版も「ない」）。</summary>
    Task<IReadOnlySet<FacilityProfileVersionId>> FindMissingAsync(IReadOnlyCollection<FacilityProfileVersionId> versions, CancellationToken cancellationToken);
}

internal sealed class PortableFacilityProfileCheck(IUnitOfWork unitOfWork, ITenantContext tenantContext) : IPortableFacilityProfileCheck
{
    public async Task<IReadOnlySet<FacilityProfileVersionId>> FindMissingAsync(IReadOnlyCollection<FacilityProfileVersionId> versions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(versions);
        var missing = versions.ToHashSet();
        await using var command = PortableSql.Command(unitOfWork, tenantContext, "SELECT id FROM access.facility_profile_version WHERE tenant_id = @tenant AND id = ANY (@ids)");
        command.Parameters.AddWithValue("ids", versions.Select(v => v.Value).Distinct().ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            missing.Remove(FacilityProfileVersionId.From(reader.GetGuid(0)));
        }

        return missing;
    }
}

/// <summary>取り込みで確かめる、職員の使われ方（行の作成者・確定者など。tenant-export.md 3.3節）。</summary>
/// <param name="Staff">職員。</param>
/// <param name="At">その行の日時（職種はこの時点のもので確かめる）。</param>
/// <param name="Operation">その時点で許されているべき操作（REQ-701 の表。△は、設定が v1 の範囲外なので許す）。null なら実在だけを確かめる。</param>
/// <param name="Source">照らす行。時計のずれの幅で通ったことの知らせと、幅を広げる案内に使う（<see cref="PortableStaffChecks.RequireAllAsync"/> は自分で入れる）。</param>
public sealed record PortableStaffUse(StaffId Staff, DateTimeOffset At, Operation? Operation, PortableRowSource? Source = null);

/// <summary>ある時点に職員が持っていた職種の組（tenant-import-retry.md 7.2節。前後の組を1つに合わせたものではない）。</summary>
public sealed class PortableRoleSet
{
    private readonly IReadOnlySet<StaffRole> _roles;

    internal PortableRoleSet(IReadOnlySet<StaffRole> roles)
    {
        _roles = roles;
        Roles = roles.Select(StaffRoles.Name).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>職種の名前（physician・nurse・dietitian・clerk・admin。<see cref="IStaffDirectory"/> の一覧と同じ名前）。</summary>
    public IReadOnlySet<string> Roles { get; }

    /// <summary>この組が、その操作を許すか（REQ-701 の表）。</summary>
    public bool Allows(Operation operation) => StaffRoleTimeline.Allows(_roles, operation);
}

/// <summary>操作の権限だけで決まらない決まりを、職種の組ごとに照らす使われ方（検査結果への対応の「担当の職種か医師だけ」、予診・問診の「記録した職種」）。</summary>
/// <param name="Staff">職員。</param>
/// <param name="At">その行の日時。</param>
/// <param name="Source">照らす行（拒むときの項目と規則の符号つき）。</param>
/// <param name="Satisfies">1つの組がその決まりを満たすか。</param>
public sealed record PortableRoleSetUse(StaffId Staff, DateTimeOffset At, PortableRowSource Source, Func<PortableRoleSet, bool> Satisfies);

/// <summary>確かめた結果。</summary>
public enum PortableStaffCheckResult
{
    /// <summary>いまの医療機関の職員で、その時点に必要な職種を持っていた。</summary>
    Ok,

    /// <summary>いまの医療機関の職員にいない（別の医療機関の職員も、行単位のセキュリティで見えないのでここ）。</summary>
    Missing,

    /// <summary>職員はいるが、その時点にその操作を許す職種を持っていなかった。</summary>
    RoleNotHeld,
}

/// <summary>
/// 取り込みの中で、他のモジュールの行の職員を確かめる公開の口（tenant-export.md 3.3節の (A)(B)、ADR-0016）。
/// 医療機関は ITenantContext から決まる。作業の単位のトランザクションの中で、Access の取り込みの後に呼ぶ。
/// </summary>
public interface IPortableStaffCheck
{
    /// <summary>使われ方ごとの結果（同じ順）。</summary>
    Task<IReadOnlyList<PortableStaffCheckResult>> CheckAsync(IReadOnlyList<PortableStaffUse> uses, CancellationToken cancellationToken);

    /// <summary>
    /// 利用者の職員（利用者IDで書かれた行の書き手を、職員の時点の職種で確かめるため。例：会計連携の設定の変更の記録の changed_by。tenant-export.md 14.5節）。
    /// いまの医療機関に職員のいない利用者は結果に含めない。
    /// </summary>
    Task<IReadOnlyDictionary<UserId, StaffId>> StaffOfUsersAsync(IReadOnlyCollection<UserId> users, CancellationToken cancellationToken);

    /// <summary>
    /// 使われ方ごとに（同じ順）、行の日時の前後の幅の中で職員が持っていた職種の組の、どれか1つが決まりを満たすか（tenant-import-retry.md 7.2節。#949、#1634）。
    /// 組は1つずつ照らし、前後を合わせた実際にはなかった兼務では照らさない。いまの医療機関にいない職員は満たさない。
    /// </summary>
    Task<IReadOnlyList<bool>> AnyRoleSetAsync(IReadOnlyList<PortableRoleSetUse> uses, CancellationToken cancellationToken);
}

/// <summary>取り込みの各部分が使う、職員の確かめの補助。</summary>
public static class PortableStaffChecks
{
    /// <summary>その時点に、その操作を許す職種を持っていなかったときの規則の符号（3.3節の (B)）。</summary>
    public const string RoleNotHeld = "role.not_held_at_time";

    /// <summary>
    /// 行の出どころを付けて確かめる（<paramref name="roleNotHeldRule"/> は、呼ぶ側が <see cref="PortableStaffCheckResult.RoleNotHeld"/> の行を拒むときの規則の符号）。
    /// 時計のずれの幅で通った行の知らせと、幅を広げる案内のため、取り込みの部分はこれか <see cref="RequireAllAsync"/> を使う（tenant-import-retry.md 7.3節）。
    /// </summary>
    public static Task<IReadOnlyList<PortableStaffCheckResult>> CheckRowsAsync(this IPortableStaffCheck staffCheck,
        IReadOnlyList<(PortableRow Row, string Field, PortableStaffUse Use)> uses, string roleNotHeldRule, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(staffCheck);
        ArgumentNullException.ThrowIfNull(uses);
        return staffCheck.CheckAsync(uses.Select(u => u.Use with { Source = u.Row.Source(u.Field, roleNotHeldRule) }).ToList(), cancellationToken);
    }

    /// <summary>職員の実在と時点の職種をまとめて確かめ、反した最初の行を拒む（3.3節の (A)(B)。値は出さない）。</summary>
    public static async Task RequireAllAsync(this IPortableStaffCheck staffCheck, IReadOnlyList<(PortableRow Row, string Field, PortableStaffUse Use)> uses, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(uses);
        var results = await staffCheck.CheckRowsAsync(uses, RoleNotHeld, cancellationToken);
        for (var i = 0; i < uses.Count; i++)
        {
            if (results[i] != PortableStaffCheckResult.Ok)
            {
                throw uses[i].Row.Violation(uses[i].Field, results[i] == PortableStaffCheckResult.Missing ? "reference.missing" : RoleNotHeld);
            }
        }
    }
}

/// <summary>
/// 時点の職種：その職員の職種の変更の履歴（番号の順）で、その時点より後の最初の変更の「変更前」。なければいまの職種
/// （tenant-export.md 3.3節の (B)。いまの職種で確かめると、後で職種が変わった職員の過去の行を誤って拒むため）。
/// </summary>
internal sealed class StaffRoleTimeline
{
    private readonly Dictionary<StaffId, IReadOnlySet<StaffRole>> _current;
    private readonly Dictionary<StaffId, List<(DateTime At, long Id, IReadOnlySet<StaffRole> Before)>> _changes;

    public StaffRoleTimeline(IEnumerable<(StaffId Staff, IReadOnlySet<StaffRole> Roles)> staff, IEnumerable<(long Id, StaffId Staff, DateTime At, IReadOnlySet<StaffRole> Before)> changes)
    {
        _current = staff.ToDictionary(s => s.Staff, s => s.Roles);
        _changes = changes.GroupBy(c => c.Staff)
            .ToDictionary(g => g.Key, g => g.OrderBy(c => c.Id).Select(c => (c.At, c.Id, c.Before)).ToList());
    }

    public bool Exists(StaffId staff) => _current.ContainsKey(staff);

    /// <summary><paramref name="at"/> の時点の職種。同じ時刻の変更は、効いたものとして扱う。</summary>
    public IReadOnlySet<StaffRole>? RolesAt(StaffId staff, DateTime at) => Before(staff, c => c.At > at);

    /// <summary>
    /// <paramref name="at"/> の前後に持っていた職種の組のうち、どれか1つが決まりを満たすために要る、時計のずれの幅（取り込みだけが使う。tenant-import-retry.md 7.2節）。
    /// 幅がなくても満たせば0、<see cref="ImportClockTolerance.Maximum"/> まで広げても満たさない（職員がいない場合を含む）なら null。
    /// </summary>
    /// <remarks>
    /// 組は変更の番号の順に並べ、幅 w なら「at − w の時点の組」から「at + w の時点の組」までを、端を含めて見る。組ごとに見て、前後を1つに合わせない。
    /// 幅のない今までの規則で選ばれる組だけを0とし、同じ時刻の変更の前の組は、幅を使って通ったものとして数える。
    /// </remarks>
    public TimeSpan? NeededWidth(StaffId staff, DateTime at, Func<IReadOnlySet<StaffRole>, bool> satisfies)
    {
        if (!_current.TryGetValue(staff, out var current))
        {
            return null;
        }

        var changes = _changes.TryGetValue(staff, out var found) ? found : [];
        var effective = changes.FindIndex(c => c.At > at);
        effective = effective < 0 ? changes.Count : effective;
        TimeSpan? needed = null;
        var latestBefore = DateTime.MinValue; // この組より前の変更のうち、最も遅い日時
        for (var i = 0; i <= changes.Count; i++)
        {
            // この組が始まったのが at より後なら、その分だけ先まで見る。終わったのが at より前なら、その分だけ前まで見る。
            var ahead = latestBefore > at ? latestBefore - at : TimeSpan.Zero;
            var latest = i < changes.Count && changes[i].At > latestBefore ? changes[i].At : latestBefore;
            var behind = i < changes.Count && latest < at ? at - latest : TimeSpan.Zero;
            var width = i == effective ? TimeSpan.Zero : Max(Max(ahead, behind), TimeSpan.FromTicks(1));
            if (width <= ImportClockTolerance.Maximum && (needed is null || width < needed) && satisfies(i < changes.Count ? changes[i].Before : current))
            {
                needed = width;
            }

            latestBefore = latest;
        }

        return needed;
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    /// <summary>
    /// 番号 <paramref name="changeId"/> の変更の直前の職種（自分の変更も、まだ効いていない）。変更の行そのものを確かめるときに使う。
    /// 時刻でなく番号の順で見る：サーバーの時計が戻った正しい書き出しを拒まないため（staff-administration.md 14節）。
    /// </summary>
    public IReadOnlySet<StaffRole>? RolesBeforeChange(StaffId staff, long changeId) => Before(staff, c => c.Id >= changeId);

    private IReadOnlySet<StaffRole>? Before(StaffId staff, Func<(DateTime At, long Id, IReadOnlySet<StaffRole> Before), bool> later)
    {
        if (!_current.TryGetValue(staff, out var current))
        {
            return null;
        }

        foreach (var change in _changes.TryGetValue(staff, out var changes) ? changes : [])
        {
            if (later(change))
            {
                return change.Before;
            }
        }

        return current;
    }

    public static bool Allows(IReadOnlySet<StaffRole> roles, Operation operation)
    {
        if (PermissionTable.Find(operation) is not { } found)
        {
            return false;
        }

        // 見る操作の行は使わない（取り込みで確かめるのは書く操作）。△（医療機関の設定で許せる）は、設定の書き出しが v1 の範囲外なので許す。
        return !found.IsView && roles.Any(r => found.Row.For(r) is Cell.Yes or Cell.BySetting);
    }
}

internal sealed class PortableStaffCheck(IUnitOfWork unitOfWork, ImportClockTolerance tolerance) : IPortableStaffCheck
{
    public async Task<IReadOnlyList<PortableStaffCheckResult>> CheckAsync(IReadOnlyList<PortableStaffUse> uses, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(uses);
        var timeline = await LoadAsync(unitOfWork, cancellationToken);
        return uses.Select(u =>
        {
            if (!timeline.Exists(u.Staff))
            {
                // 実在は、幅と関係なく確かめる（幅を広げる案内も出さない）。
                tolerance.Accepts(u.Source, null);
                return PortableStaffCheckResult.Missing;
            }

            if (u.Operation is not { } operation)
            {
                return PortableStaffCheckResult.Ok;
            }

            var needed = timeline.NeededWidth(u.Staff, u.At.UtcDateTime, roles => StaffRoleTimeline.Allows(roles, operation));
            return tolerance.Accepts(u.Source, needed) ? PortableStaffCheckResult.Ok : PortableStaffCheckResult.RoleNotHeld;
        }).ToList();
    }

    public async Task<IReadOnlyDictionary<UserId, StaffId>> StaffOfUsersAsync(IReadOnlyCollection<UserId> users, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(users);
        var result = new Dictionary<UserId, StaffId>();
        await using var command = new NpgsqlCommand("SELECT user_id, id FROM access.staff WHERE user_id = ANY (@users)",
            (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
        command.Parameters.AddWithValue("users", users.Select(u => u.Value).Distinct().ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result[new UserId(reader.GetGuid(0))] = new StaffId(reader.GetGuid(1));
        }

        return result;
    }

    public async Task<IReadOnlyList<bool>> AnyRoleSetAsync(IReadOnlyList<PortableRoleSetUse> uses, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(uses);
        var timeline = await LoadAsync(unitOfWork, cancellationToken);
        return uses.Select(u => tolerance.Accepts(u.Source,
            timeline.NeededWidth(u.Staff, u.At.UtcDateTime, roles => u.Satisfies(new PortableRoleSet(roles))))).ToList();
    }

    /// <summary>いまの医療機関の職員と職種の変更の履歴を読む（行単位のセキュリティの内側。別の医療機関の職員は見えない）。</summary>
    internal static async Task<StaffRoleTimeline> LoadAsync(IUnitOfWork unitOfWork, CancellationToken cancellationToken)
    {
        var connection = (NpgsqlConnection)unitOfWork.Connection;
        var transaction = (NpgsqlTransaction)unitOfWork.Transaction;
        var staff = new List<(StaffId, IReadOnlySet<StaffRole>)>();
        await using (var command = new NpgsqlCommand("SELECT id, roles FROM access.staff", connection, transaction))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                staff.Add((new StaffId(reader.GetGuid(0)), StaffRoles.FromStored(reader.GetFieldValue<string[]>(1))));
            }
        }

        var changes = new List<(long, StaffId, DateTime, IReadOnlySet<StaffRole>)>();
        await using (var command = new NpgsqlCommand("SELECT id, staff_id, changed_at, roles_before FROM access.staff_role_change", connection, transaction))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                changes.Add((reader.GetInt64(0), new StaffId(reader.GetGuid(1)), reader.GetFieldValue<DateTime>(2), StaffRoles.FromStored(reader.GetFieldValue<string[]>(3))));
            }
        }

        return new StaffRoleTimeline(staff, changes);
    }
}

/// <summary>
/// 利用者の識別と利用状態・職員・申請と決定・職種の変更の履歴・利用状態の変更の履歴（tenant-export.md 4.2節・5.3節・32節・34節）。パスワードのハッシュ値・二要素認証の秘密などは書き出さず、
/// 取り込み先では再発行を待つ状態で作る（6.3節、ADR-0028 の決定5）。
/// </summary>
internal sealed partial class AccessPortableSection(IUnitOfWork unitOfWork, ITenantContext tenantContext, ImportClockTolerance tolerance) : ITenantPortableSection
{
    /// <summary>形の版で、利用状態と利用状態の変更の履歴を足した版（#84、docs/specs/staff-administration.md 14節。tenant-export.md 32節）。</summary>
    internal const int UsageSinceFormatVersion = 36;

    internal static readonly PortableItemType User = new("access.user", "access/user.ndjson",
        ["id", "loginId", "displayName", "createdAt", "usageStatus", "usageRevision", "credentialRevision", "lastLoginAt"],
        FieldsSinceFormatVersion: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["usageStatus"] = UsageSinceFormatVersion,
            ["usageRevision"] = UsageSinceFormatVersion,
            ["credentialRevision"] = UsageSinceFormatVersion,
            ["lastLoginAt"] = UsageSinceFormatVersion,
        });

    /// <summary>利用状態の変更の履歴（#84）。全列を書き出す。</summary>
    internal static readonly PortableItemType UsageChange = new("access.user_usage_change", "access/user_usage_change.ndjson",
        ["id", "userId", "revision", "statusBefore", "statusAfter", "actorKind", "changedBy", "approvalKind", "changeRequestId", "approvedBy", "reason", "changedAt"],
        SinceFormatVersion: UsageSinceFormatVersion);

    /// <summary>形の版で、登録した人を足した版（#84 の実装C、docs/specs/staff-administration.md 14節。tenant-export.md 35節）。</summary>
    internal const int RegistrationSinceFormatVersion = 39;

    /// <summary>職員。登録の要求の番号（register_request_id）は、送り直しの照らしにだけ使うので書き出さない。</summary>
    internal static readonly PortableItemType Staff = new("access.staff", "access/staff.ndjson", ["id", "userId", "roles", "createdAt", "rolesRevision", "registeredBy"],
        FieldsSinceFormatVersion: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["rolesRevision"] = ApprovalSinceFormatVersion,
            ["registeredBy"] = RegistrationSinceFormatVersion,
        });

    internal static readonly PortableItemType RoleChange = new("access.staff_role_change", "access/staff_role_change.ndjson",
        ["id", "staffId", "changedBy", "changedAt", "rolesBefore", "rolesAfter", "reason", "changeRequestId", "approvedBy", "approvalKind"],
        FieldsSinceFormatVersion: new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["changeRequestId"] = ApprovalSinceFormatVersion,
            ["approvedBy"] = ApprovalSinceFormatVersion,
            ["approvalKind"] = ApprovalSinceFormatVersion,
        });

    /// <summary>形の版で、医療機関の届け出た情報の版を足した版（#910、docs/specs/prescription-slips.md 13節。tenant-export.md 22節）。</summary>
    internal const int FacilityProfileSinceFormatVersion = 20;

    /// <summary>医療機関の届け出た情報の版（#910）。全列を書き出す（版の表が正本で、作り直す行はない）。</summary>
    internal static readonly PortableItemType FacilityProfile = new("access.facility_profile_version", "access/facility_profile_version.ndjson",
        ["id", "version", "prevVersion", "name", "address", "phone", "prefectureCode", "institutionCode", "recordedAt", "recordedBy", "requestId"],
        SinceFormatVersion: FacilityProfileSinceFormatVersion);

    public string Section => "access";

    public IReadOnlyList<PortableItemType> ItemTypes { get; } = [User, Staff, ChangeRequest, ChangeDecision, RoleChange, UsageChange, FacilityProfile];

    public async Task ExportAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        await WriteAsync(writer, User,
            """
            SELECT id, login_id, display_name, created_at, usage_status, usage_revision, credential_revision, last_login_at
            FROM access.user_account WHERE tenant_id = @tenant ORDER BY id
            """,
            cancellationToken);
        await WriteAsync(writer, Staff, "SELECT id, user_id, roles, created_at, roles_revision, registered_by FROM access.staff WHERE tenant_id = @tenant ORDER BY id", cancellationToken);
        await ExportChangesAsync(writer, cancellationToken);
        await WriteAsync(writer, RoleChange,
            """
            SELECT id, staff_id, changed_by, changed_at, roles_before, roles_after, reason, change_request_id, approved_by, approval_kind
            FROM access.staff_role_change WHERE tenant_id = @tenant ORDER BY id
            """,
            cancellationToken);
        await WriteAsync(writer, UsageChange,
            """
            SELECT id, user_id, revision, status_before, status_after, actor_kind, changed_by, approval_kind, change_request_id, approved_by, reason, changed_at
            FROM access.user_usage_change WHERE tenant_id = @tenant ORDER BY id
            """,
            cancellationToken);
        await WriteAsync(writer, FacilityProfile,
            """
            SELECT id, version, prev_version, name, address, phone, prefecture_code, institution_code, recorded_at, recorded_by, request_id
            FROM access.facility_profile_version WHERE tenant_id = @tenant ORDER BY version
            """,
            cancellationToken);
    }

    /// <summary>
    /// 何も書かずに拒む検証（tenant-export.md 6.2節の1〜3）。利用状態が有効で、いま管理者の職種を持つ職員（結びつく利用者がいる）が1人もいない書き出しは拒む
    /// （6.3.3節。戻せる人のいない医療機関を作らない）。加えて、利用者・職員・職種の変更の履歴の行を、取り込みと同じに読んで確かめる
    /// （職種の変更の番号の範囲と重なりを含む。#384）。
    /// </summary>
    public Task ValidateAsync(IPortableReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        // 利用停止・無効の管理者だけの書き出しも拒む：運用者の再発行は有効な管理者にだけ通るので、だれも入れない医療機関になる（#84、staff-administration.md 14節）。
        var hasUsage = FormatVersionOf(reader) >= UsageSinceFormatVersion;
        var users = reader.Rows(User).Where(u => !hasUsage || u.Text("usageStatus") == UsageStatuses.Active).Select(u => u.Uuid("id")).ToHashSet();
        var admin = StaffRoles.Name(StaffRole.Admin);
        if (!reader.Rows(Staff).Any(s => s.TextArray("roles").Contains(admin, StringComparer.Ordinal) && users.Contains(s.Uuid("userId"))))
        {
            throw new PortableImportException(Staff.Path, null, "roles", "access.no_admin");
        }

        _ = Parse(reader);
        return Task.CompletedTask;
    }

    public async Task ImportAsync(IPortableReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var (users, staff, requests, decisions, changes, usageChanges, profiles) = Parse(reader);

        var tenant = tenantContext.Required.Value;
        foreach (var (id, user) in users)
        {
            await ExecuteAsync(
                $"""
                INSERT INTO access.user_account
                    (id, tenant_id, login_id, display_name, password_hash, must_change_password, unfamiliar_failure_count, created_at, credential_status,
                     usage_status, usage_revision, credential_revision, last_login_at)
                VALUES (@id, @tenant, @login, @name, NULL, false, 0, @created, '{CredentialStatuses.AwaitingReissue}', @usage, @usageRevision, @credentialRevision, @lastLogin)
                """,
                cancellationToken, ("id", id.Value), ("tenant", tenant), ("login", user.LoginId.Value), ("name", user.DisplayName), ("created", user.CreatedAt),
                ("usage", user.Usage.Status), ("usageRevision", user.Usage.Revision),
                // 取り込みは資格情報を捨てて再発行を待つ状態にするので、版番号を1つ進める（staff-administration.md 14節）。
                ("credentialRevision", user.Usage.CredentialRevision + 1), ("lastLogin", (object?)user.Usage.LastLoginAt ?? DBNull.Value));
        }

        foreach (var (id, s) in staff)
        {
            await ExecuteAsync("INSERT INTO access.staff (id, tenant_id, user_id, roles, created_at, roles_revision, registered_by) VALUES (@id, @tenant, @user, @roles, @created, @revision, @registeredBy::uuid)",
                cancellationToken, ("id", id.Value), ("tenant", tenant), ("user", s.User.Value), ("roles", s.Roles), ("created", s.CreatedAt), ("revision", s.RolesRevision),
                ("registeredBy", OrNull(s.RegisteredBy?.Value)));
        }

        // 履歴が申請と決定を外部キーで指すので、先に入れる（#84）。承認待ちの申請は、上で資格情報の版番号を進めたので、初めから「申請した人が変わった」になる。
        await ImportChangesAsync([.. requests.Values], [.. decisions.Values], cancellationToken);

        // 職種の変更の番号（id）は、取り込み先の連番（IDENTITY）で振り直す（tenant-export.md 3.1節。#384）。書き出しの番号は並びを決めるのにだけ使い、
        // 書き出しの番号の順に入れる（同じ時点の変更の前後は番号の順で決まる：StaffRoleTimeline、StaffEndpoints の履歴）。番号を書き出したまま入れると、
        // 書き出した側が DB 全体で共有する連番の進み方を決められ、使い切らせる（細工した書き出しで上限まで進める）か、上限を置けば、
        // その後に取り込み先で振られた番号が次の取り込みで拒まれるようになる。振り直せば連番は入れた行の数だけしか進まない。
        // 職種の変更の番号を指す表はない（ほかの表の参照は職員・利用者の UUID だけ）。
        foreach (var c in changes.OrderBy(c => c.Id))
        {
            await ExecuteAsync(
                """
                INSERT INTO access.staff_role_change (tenant_id, staff_id, changed_by, changed_at, roles_before, roles_after, reason, change_request_id, approved_by, approval_kind)
                VALUES (@tenant, @staff, @by, @at, @before, @after, @reason, @request::uuid, @approvedBy::uuid, @approval)
                """,
                cancellationToken, ("tenant", tenant), ("staff", c.Staff.Value), ("by", c.ChangedBy.Value), ("at", c.At),
                ("before", c.Before), ("after", c.After), ("reason", c.Reason),
                ("request", OrNull(c.Approval.Request)), ("approvedBy", OrNull(c.Approval.ApprovedBy?.Value)), ("approval", c.Approval.Kind));
        }

        // 利用状態の変更の履歴（#84）。ID・版番号・時刻・理由は書き出しのまま入れる（番号の振り直しは要らない。版番号は利用者ごと）。
        foreach (var c in usageChanges)
        {
            await ExecuteAsync(
                """
                INSERT INTO access.user_usage_change
                    (id, tenant_id, user_id, revision, status_before, status_after, actor_kind, changed_by, approval_kind, change_request_id, approved_by, reason, changed_at)
                VALUES (@id, @tenant, @user, @revision, @before, @after, @actor, @by, @approval, @request::uuid, @approvedBy::uuid, @reason, @at)
                """,
                cancellationToken, ("id", c.Id), ("tenant", tenant), ("user", c.User.Value), ("revision", c.Revision), ("before", c.Before), ("after", c.After),
                ("actor", c.ActorKind), ("by", (object?)c.ChangedBy?.Value ?? DBNull.Value), ("approval", c.Approval.Kind),
                ("request", OrNull(c.Approval.Request)), ("approvedBy", OrNull(c.Approval.ApprovedBy?.Value)), ("reason", c.Reason), ("at", c.At));
        }

        // 医療機関の届け出た情報の版（#910）。版の番号の順に入れる（前の版への外部キーがあるため）。DB の CHECK・外部キーも取り込みで働く。
        foreach (var p in profiles)
        {
            await ExecuteAsync(
                """
                INSERT INTO access.facility_profile_version
                    (id, tenant_id, version, prev_version, name, address, phone, prefecture_code, institution_code, recorded_at, recorded_by, request_id)
                VALUES (@id, @tenant, @version, @prev, @name, @address, @phone, @prefecture, @institution, @at, @by, @request)
                """,
                cancellationToken, ("id", p.Id), ("tenant", tenant), ("version", p.Version), ("prev", (object?)p.PrevVersion ?? DBNull.Value),
                ("name", p.Name), ("address", p.Address), ("phone", (object?)p.Phone ?? DBNull.Value), ("prefecture", p.PrefectureCode),
                ("institution", p.InstitutionCode), ("at", p.RecordedAt), ("by", p.RecordedBy.Value), ("request", p.RequestId));
        }
    }

    private static int FormatVersionOf(IPortableReader reader) =>
        reader.ManifestEntry("formatVersion") is JsonValue v && v.TryGetValue<int>(out var version) ? version : PortableFolderReader.CurrentVersion;

    /// <summary>取り込む利用者の利用状態と版番号（値の形を確かめた後）。</summary>
    private sealed record UsageIn(string Status, int Revision, int CredentialRevision, DateTime? LastLoginAt);

    /// <summary>取り込む利用状態の変更の1件（値の形を確かめた後）。</summary>
    private sealed record UsageChangeIn(Guid Id, UserId User, int Revision, string Before, string After, string ActorKind, UserId? ChangedBy, ApprovalIn Approval, string Reason, DateTime At);

    /// <summary>利用者の行の利用状態と版番号。足す前の形の版の書き出しでは、全員が有効・版0として読む。</summary>
    private static UsageIn ParseUsage(PortableRow row, bool hasUsage)
    {
        if (!hasUsage)
        {
            return new UsageIn(UsageStatuses.Active, 0, 0, null);
        }

        var status = row.Text("usageStatus");
        if (!UsageStatuses.IsKnown(status))
        {
            throw row.Violation("usageStatus", "value.invalid");
        }

        var revision = row.Number32("usageRevision");
        if (revision < 0)
        {
            throw row.Violation("usageRevision", "value.out_of_range");
        }

        var credential = row.Number32("credentialRevision");
        return credential is >= 0 and <= MaxImportedCredentialRevision
            ? new UsageIn(status, revision, credential, row.NullableTimestamp("lastLoginAt"))
            : throw row.Violation("credentialRevision", "value.out_of_range");
    }

    /// <summary>
    /// 利用状態の変更の履歴を読み、書き出しの中だけで決まる決まりを確かめる（docs/specs/staff-administration.md 14節、tenant-export.md 32節）：
    /// ID と「利用者・版番号」は重ならない。移り変わりと行為者・承認の組は DB の CHECK と同じ。指す利用者は書き出しの中にいる。
    /// 版番号は1から飛ばずに続き、最初の「前」は有効、「後」は次の「前」とつながり、最後の「後」と版番号は利用者の行と同じ（履歴のない利用者は有効・版0）。
    /// 承認つきの変更は、承認された申請と、対象・申請者・承認した人まで1つずつ合うことを確かめる。申請の版番号は、承認の側の「前提が変わった」
    /// （<see cref="StaffChangeFacts"/> の IsStale）と同じ条件で照らす：申請の後に停止・解除を挟んだ承認は正しく、無効にした・無効から戻した行を挟んだものは拒む。
    /// どちらかの条件を変えるときは、両方を変える（食い違うと、正しい書き出しを取り込めない）。操作した人のその時点の職種と、変更の時刻の前後は確かめない
    /// （時計が戻った端末や同じ時刻の変更の正しい書き出しを拒まないため）。拒む理由には値を出さない。
    /// </summary>
    private static List<UsageChangeIn> ParseUsageChanges(IPortableReader reader, Dictionary<UserId, (PortableRow Row, UsageIn Usage)> users,
        Func<StaffId, UserId> userOf, Dictionary<Guid, RequestIn> requests, Dictionary<Guid, DecisionIn> decisions, HashSet<Guid> used)
    {
        var changes = new List<(PortableRow Row, UsageChangeIn Change)>();
        var ids = new HashSet<Guid>();
        var revisions = new HashSet<(UserId, int)>();
        foreach (var row in reader.Rows(UsageChange))
        {
            var id = row.Uuid("id");
            if (!ids.Add(id))
            {
                throw row.Violation("id", "value.duplicate");
            }

            var user = row.Id<UserId>("userId");
            if (!users.ContainsKey(user))
            {
                throw row.Violation("userId", "reference.missing");
            }

            var revision = row.Number32("revision");
            if (revision < 1)
            {
                throw row.Violation("revision", "value.out_of_range");
            }

            if (!revisions.Add((user, revision)))
            {
                throw row.Violation("revision", "value.duplicate");
            }

            var before = row.Text("statusBefore");
            var after = row.Text("statusAfter");
            if (!UsageStatuses.IsKnown(before))
            {
                throw row.Violation("statusBefore", "value.invalid");
            }

            if (!UsageStatuses.IsKnown(after))
            {
                throw row.Violation("statusAfter", "value.invalid");
            }

            var actor = row.Text("actorKind");
            var changedBy = row.NullableId<UserId>("changedBy");
            if (actor is not (UserUsageChange.ActorUser or UserUsageChange.ActorOperator) || (actor == UserUsageChange.ActorUser) != (changedBy is not null))
            {
                throw row.Violation("actorKind", "access.usage_actor_mismatch");
            }

            if (changedBy is { } by && !users.ContainsKey(by))
            {
                throw row.Violation("changedBy", "reference.missing");
            }

            var approval = new ApprovalIn(row.Text("approvalKind"), row.NullableUuid("changeRequestId"), row.NullableId<UserId>("approvedBy"));
            if (approval.Kind is UserUsageChange.ApprovalNotRequired or UserUsageChange.ApprovalOperator ? approval is not { Request: null, ApprovedBy: null } : !IsApproved(approval, changedBy))
            {
                throw row.Violation("approvalKind", "access.usage_approval_unknown");
            }

            if ((actor == UserUsageChange.ActorOperator) != (approval.Kind == UserUsageChange.ApprovalOperator))
            {
                throw row.Violation("approvalKind", "access.usage_actor_mismatch");
            }

            // 1人の管理者だけでできるのは、停止・停止の解除・停止を経た無効化まで。停止を経ない無効化と、無効からの戻しは、承認か運用者の操作の行だけを通す。
            var allowed = (before, after) switch
            {
                (UsageStatuses.Active, UsageStatuses.Suspended) or (UsageStatuses.Suspended, UsageStatuses.Active) or (UsageStatuses.Suspended, UsageStatuses.Disabled) => true,
                (UsageStatuses.Active, UsageStatuses.Disabled) or (UsageStatuses.Disabled, UsageStatuses.Active) => approval.Kind != UserUsageChange.ApprovalNotRequired,
                _ => false,
            };
            if (!allowed)
            {
                throw row.Violation("statusAfter", "access.usage_transition_not_allowed");
            }

            RequireApproved(row, approval, changedBy, requests, decisions, used, request =>
                request.Kind == (after == UsageStatuses.Disabled ? StaffChangeKinds.Disable : StaffChangeKinds.Reactivate)
                && after != UsageStatuses.Suspended && (after != UsageStatuses.Active || before == UsageStatuses.Disabled)
                && userOf(request.Staff!.Value) == user && request.BaseUsageRevision < revision); // 間の行は、下で版番号の順に照らす

            changes.Add((row, new UsageChangeIn(id, user, revision, before, after, actor, changedBy, approval, ReasonOf(row), row.Timestamp("changedAt"))));
        }

        var byUser = changes.GroupBy(c => c.Change.User).ToDictionary(g => g.Key, g => g.OrderBy(c => c.Change.Revision).ToList());
        foreach (var (user, (userRow, usage)) in users)
        {
            var status = UsageStatuses.Active;
            var revision = 0;
            var lastDisabling = 0; // 無効にした・無効から戻した最後の行の版番号（なければ 0）
            foreach (var (row, change) in byUser.TryGetValue(user, out var own) ? own : [])
            {
                if (change.Revision != revision + 1 || change.Before != status)
                {
                    throw row.Violation(change.Revision != revision + 1 ? "revision" : "statusBefore", "access.usage_history_inconsistent");
                }

                // 申請した後、この行より前に、無効にした・無効から戻した行があれば、承認のときに「前提が変わった」で断られているはず。
                if (change.Approval.Request is { } request && requests[request].BaseUsageRevision < lastDisabling)
                {
                    throw row.Violation("changeRequestId", "access.staff_change_history_mismatch");
                }

                if (change.Before == UsageStatuses.Disabled || change.After == UsageStatuses.Disabled)
                {
                    lastDisabling = change.Revision;
                }

                (status, revision) = (change.After, change.Revision);
            }

            if (usage.Status != status || usage.Revision != revision)
            {
                throw userRow.Violation(usage.Status != status ? "usageStatus" : "usageRevision", "access.usage_history_inconsistent");
            }
        }

        return [.. changes.Select(c => c.Change)];
    }

    /// <summary>取り込む医療機関の届け出た情報の版（値の形を確かめた後）。</summary>
    private sealed record ProfileIn(Guid Id, int Version, int? PrevVersion, string Name, string Address, string? Phone, string PrefectureCode, string InstitutionCode,
        DateTime RecordedAt, StaffId RecordedBy, Guid RequestId);

    /// <summary>
    /// 医療機関の届け出た情報の版を読み、確かめる（docs/specs/prescription-slips.md 13節）：値の形（5.7）と文字の共通の拒否は API の境界と同じ関数
    /// （<see cref="FacilityProfileRules"/>）でかけ、保存の形（前後の空白を除いた形）と違えば拒む。版の番号は 1 から飛ばずに続き、前の版は版−1。
    /// ID・頼みの ID は重ならない。記録した職員は書き出しの中の職員で、記録した時点に settings.update を持つ職種（管理者）だった。
    /// 拒む理由には、ファイル・行の番号・項目・規則の符号だけを出し、値は出さない。
    /// </summary>
    private static List<ProfileIn> ParseProfiles(IPortableReader reader, StaffRoleTimeline timeline, ImportClockTolerance tolerance)
    {
        var profiles = new List<(PortableRow Row, ProfileIn Profile)>();
        var ids = new HashSet<Guid>();
        var requests = new HashSet<Guid>();
        foreach (var row in reader.Rows(FacilityProfile))
        {
            var id = row.Uuid("id");
            if (id == Guid.Empty || !ids.Add(id))
            {
                throw row.Violation("id", "value.duplicate");
            }

            var version = row.Number32("version");
            if (version < 1)
            {
                throw row.Violation("version", "value.out_of_range");
            }

            var prev = row.NullableNumber("prevVersion");
            if ((version == 1) != (prev is null) || (prev is not null && prev != version - 1))
            {
                throw row.Violation("prevVersion", "access.facility_profile_chain_broken");
            }

            var errors = new Dictionary<string, string[]>();
            var nameText = row.Text("name");
            if (FacilityProfileRules.Name(nameText, errors) != nameText)
            {
                throw row.Violation("name", "value.invalid");
            }

            var addressText = row.Text("address");
            if (FacilityProfileRules.Address(addressText, errors) != addressText)
            {
                throw row.Violation("address", "value.invalid");
            }

            var phone = row.NullableText("phone");
            if (!FacilityProfileRules.Phone(phone, errors))
            {
                throw row.Violation("phone", "value.invalid");
            }

            var prefecture = row.Text("prefectureCode");
            if (FacilityProfileRules.Prefecture(prefecture, errors) is null)
            {
                throw row.Violation("prefectureCode", "value.invalid");
            }

            var institution = row.Text("institutionCode");
            if (FacilityProfileRules.Institution(institution, errors) is null)
            {
                throw row.Violation("institutionCode", "value.invalid");
            }

            var requestId = row.Uuid("requestId");
            if (!requests.Add(requestId))
            {
                throw row.Violation("requestId", "value.duplicate");
            }

            var recordedAt = row.Timestamp("recordedAt");
            var recordedBy = row.Id<StaffId>("recordedBy");
            if (!timeline.Exists(recordedBy))
            {
                throw row.Violation("recordedBy", "reference.missing");
            }

            if (!tolerance.Accepts(row.Source("recordedBy", PortableStaffChecks.RoleNotHeld),
                timeline.NeededWidth(recordedBy, recordedAt, roles => StaffRoleTimeline.Allows(roles, Operation.SettingsUpdate))))
            {
                throw row.Violation("recordedBy", PortableStaffChecks.RoleNotHeld);
            }

            profiles.Add((row, new ProfileIn(id, version, prev is null ? null : (int)prev, nameText, addressText, phone, prefecture, institution, recordedAt, recordedBy, requestId)));
        }

        // 版の番号は 1 から飛ばずに続く（前の版が書き出しの中にある。DB の一意と外部キーと同じ決まり）。
        var ordered = profiles.OrderBy(p => p.Profile.Version).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            if (ordered[i].Profile.Version != i + 1)
            {
                throw ordered[i].Row.Violation("version", "access.facility_profile_chain_broken");
            }
        }

        return [.. ordered.Select(p => p.Profile)];
    }

    /// <summary>
    /// 利用者・職員・職種の変更の履歴の行を読み、書き出しの中だけで決まる決まりをすべて確かめる（DB を読まない）。
    /// 検証（<see cref="ValidateAsync"/>）と取り込み（<see cref="ImportAsync"/>）の両方が呼ぶ。
    /// </summary>
    private ParsedAccess Parse(IPortableReader reader)
    {
        var hasUsage = FormatVersionOf(reader) >= UsageSinceFormatVersion;
        var hasApprovals = FormatVersionOf(reader) >= ApprovalSinceFormatVersion;
        var hasRegistrations = FormatVersionOf(reader) >= RegistrationSinceFormatVersion;
        var users = new Dictionary<UserId, (PortableRow Row, LoginId LoginId, string DisplayName, DateTime CreatedAt, UsageIn Usage)>();
        foreach (var row in reader.Rows(User))
        {
            var id = row.Id<UserId>("id");
            var loginId = LoginId.TryParse(row.Text("loginId"), out var parsed) ? parsed : throw row.Violation("loginId", "value.invalid");
            if (!users.TryAdd(id, (row, loginId, row.Text("displayName"), row.Timestamp("createdAt"), ParseUsage(row, hasUsage))))
            {
                throw row.Violation("id", "value.duplicate");
            }
        }

        var roleChangeCounts = reader.Rows(RoleChange).GroupBy(r => r.Id<StaffId>("staffId")).ToDictionary(g => g.Key, g => g.Count());
        var staff = new Dictionary<StaffId, (PortableRow Row, UserId User, string[] Roles, IReadOnlySet<StaffRole> RoleSet, DateTime CreatedAt, int RolesRevision, UserId? RegisteredBy)>();
        foreach (var row in reader.Rows(Staff))
        {
            var id = row.Id<StaffId>("id");
            var user = row.Id<UserId>("userId");
            if (!users.ContainsKey(user))
            {
                throw row.Violation("userId", "reference.missing");
            }

            var roles = row.TextArray("roles");
            var revision = hasApprovals ? row.Number32("rolesRevision") : roleChangeCounts.GetValueOrDefault(id); // 足す前の形の版では、履歴の行数（移行で埋める値と同じ）

            // だれが登録したか（#84 の実装C）。書き出しの中にいることだけを確かめる。登録した時点の職種は確かめない（staff-administration.md 14節）。
            // 運用者が作った人と、足す前の形の版の書き出しでは null。
            var registeredBy = hasRegistrations ? row.NullableId<UserId>("registeredBy") : null;
            if (registeredBy is { } by && !users.ContainsKey(by))
            {
                throw row.Violation("registeredBy", "reference.missing");
            }

            if (!staff.TryAdd(id, (row, user, roles, ParseRoles(row, "roles", roles), row.Timestamp("createdAt"), revision, registeredBy)))
            {
                throw row.Violation("id", "value.duplicate");
            }
        }

        // 職員のない利用者は、どの道でも作られない（NFR-007 の1）。DB もコミットのときに拒む（user_account のトリガー。5.7）が、行を指して先に断る。
        var usersWithStaff = staff.Values.Select(s => s.User).ToHashSet();
        foreach (var (id, user) in users)
        {
            if (!usersWithStaff.Contains(id))
            {
                throw user.Row.Violation("id", "access.user_without_staff");
            }
        }

        var staffOfUser = staff.GroupBy(s => s.Value.User).ToDictionary(g => g.Key, g => g.First().Key);
        var changes = new List<(PortableRow Row, long Id, StaffId Staff, UserId ChangedBy, DateTime At, string[] Before, string[] After, string Reason, ApprovalIn Approval)>();
        var changeIds = new HashSet<long>();
        foreach (var row in reader.Rows(RoleChange))
        {
            var target = row.Id<StaffId>("staffId");
            if (!staff.ContainsKey(target))
            {
                throw row.Violation("staffId", "reference.missing");
            }

            var changedBy = row.Id<UserId>("changedBy");
            if (!users.ContainsKey(changedBy))
            {
                throw row.Violation("changedBy", "reference.missing");
            }

            var before = row.TextArray("rolesBefore");
            var after = row.TextArray("rolesAfter");
            ParseRoles(row, "rolesBefore", before);
            ParseRoles(row, "rolesAfter", after);
            var id = RoleChangeId(row);
            if (!changeIds.Add(id))
            {
                // 番号は並びを決めるのに使うので、重なると同じ時点の変更の前後が決まらない（振り直す前は主キーが拒んでいた）。
                throw row.Violation("id", "value.duplicate");
            }

            changes.Add((row, id, target, changedBy, row.Timestamp("changedAt"), before, after, row.Text("reason"), RoleApprovalOf(row, hasApprovals, changedBy)));
        }

        // 職種の版番号は、変更のたびに1つ進む（履歴の行数と同じ）。食い違いを通すと、申請の版番号の比べが成り立たない（#84）。
        foreach (var (id, s) in staff)
        {
            if (s.RolesRevision != roleChangeCounts.GetValueOrDefault(id))
            {
                throw s.Row.Violation("rolesRevision", "access.roles_revision_mismatch");
            }
        }

        var usageOfUser = users.ToDictionary(u => u.Key, u => u.Value.Usage);
        var requests = ParseRequests(reader, usageOfUser, staff.ToDictionary(s => s.Key, s => new StaffFacts(s.Value.User, s.Value.RolesRevision)));
        var decisions = ParseDecisions(reader, usageOfUser, requests);
        var used = new HashSet<Guid>();

        // 職種の変更の履歴が、いまの職種とつながっていること（変更の後 ＝ 次の変更の前、最後の変更の後 ＝ いまの職種）。
        // 時点の職種は履歴から決めるので、食い違った履歴では時点の判断が成り立たない（3.3節の (B)）。
        foreach (var group in changes.GroupBy(c => c.Staff))
        {
            var ordered = group.OrderBy(c => c.Id).ToList();
            for (var i = 0; i < ordered.Count; i++)
            {
                var next = i + 1 < ordered.Count ? ParseRoles(ordered[i + 1].Row, "rolesBefore", ordered[i + 1].Before) : staff[group.Key].RoleSet;
                if (!ParseRoles(ordered[i].Row, "rolesAfter", ordered[i].After).SetEquals(next))
                {
                    throw ordered[i].Row.Violation("rolesAfter", "access.role_history_inconsistent");
                }

                var (change, index) = (ordered[i], i);
                RequireApproved(change.Row, change.Approval, change.ChangedBy, requests, decisions, used, request =>
                    request.Kind == StaffChangeKinds.Roles && request.Staff == group.Key && request.BaseRolesRevision == index
                    && SameRoles(change.Before, request.BaseRoles) && SameRoles(change.After, request.RequestedRoles));
            }
        }

        // 職種を変えた利用者は、その時点で管理者の職種を持っていた（通常の書き込みでは操作 staff.roles.update の認可。3.3節の (B)）。
        var timeline = new StaffRoleTimeline(
            staff.Select(s => (s.Key, s.Value.RoleSet)),
            changes.Select(c => (c.Id, c.Staff, c.At, (IReadOnlySet<StaffRole>)ParseRoles(c.Row, "rolesBefore", c.Before))));
        foreach (var change in changes)
        {
            // 変更の直前の職種（自分の降格もここでは「直前」なので通る）。承認した人も、承認したときに同じ職種を持っていた（ロックの下で確かめている。#84）。
            foreach (var (field, person) in new (string, UserId?)[] { ("changedBy", change.ChangedBy), ("approvedBy", change.Approval.ApprovedBy) })
            {
                if (person is { } user && (!staffOfUser.TryGetValue(user, out var changer) || timeline.RolesBeforeChange(changer, change.Id) is not { } roles
                    || !StaffRoleTimeline.Allows(roles, Operation.StaffRolesUpdate)))
                {
                    throw change.Row.Violation(field, "role.not_held_at_time");
                }
            }
        }

        var usageChanges = ParseUsageChanges(reader, users.ToDictionary(u => u.Key, u => (u.Value.Row, u.Value.Usage)), id => staff[id].User, requests, decisions, used);
        RequireHistories(requests, decisions, used);

        // 医療機関の届け出た情報の版（#910）。記録した職員の時点の職種は、上で確かめた職種の変更の履歴から決める。
        var profiles = ParseProfiles(reader, timeline, tolerance);

        return new ParsedAccess(users, staff, requests, decisions, changes, usageChanges, profiles);
    }

    /// <summary>
    /// 職種の変更の番号（書き出しの中の並びの順）。1 以上 <see cref="AccessModule.MaxImportedRoleChangeId"/> 以下に限る（#384）。
    /// 取り込み先では番号を振り直すので、この番号が取り込み先の連番を動かすことはない。範囲は、通常の書き込みでは出ない値
    /// （0 以下。連番は1から）と、ありえないほど大きな値を、入力の誤りとして拒むためのもの。
    /// </summary>
    private static long RoleChangeId(PortableRow row)
    {
        var id = row.Number("id");
        return id is >= 1 and <= AccessModule.MaxImportedRoleChangeId ? id : throw row.Violation("id", "value.out_of_range");
    }

    private sealed record ParsedAccess(
        Dictionary<UserId, (PortableRow Row, LoginId LoginId, string DisplayName, DateTime CreatedAt, UsageIn Usage)> Users,
        Dictionary<StaffId, (PortableRow Row, UserId User, string[] Roles, IReadOnlySet<StaffRole> RoleSet, DateTime CreatedAt, int RolesRevision, UserId? RegisteredBy)> Staff,
        Dictionary<Guid, RequestIn> Requests,
        Dictionary<Guid, DecisionIn> Decisions,
        List<(PortableRow Row, long Id, StaffId Staff, UserId ChangedBy, DateTime At, string[] Before, string[] After, string Reason, ApprovalIn Approval)> Changes,
        List<UsageChangeIn> UsageChanges,
        List<ProfileIn> Profiles);

    private static HashSet<StaffRole> ParseRoles(PortableRow row, string field, string[] names)
    {
        var roles = new HashSet<StaffRole>();
        foreach (var name in names)
        {
            if (!StaffRoles.TryParse(name, out var role) || !roles.Add(role))
            {
                throw row.Violation(field, "value.unknown_role");
            }
        }

        return roles;
    }

    private async Task WriteAsync(IPortableWriter writer, PortableItemType itemType, string sql, CancellationToken cancellationToken)
    {
// CA2100 抑制の理由：sql の呼び出し元は、この区画の固定の文字列（定数 CredentialStatuses だけを埋め込む）だけ。外からの入力は入らない。値はパラメータで渡す。
#pragma warning disable CA2100
        await using var command = new NpgsqlCommand(sql, (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
#pragma warning restore CA2100
        command.Parameters.AddWithValue("tenant", tenantContext.Required.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await writer.WriteAsync(itemType, reader, cancellationToken);
    }

    private async Task ExecuteAsync(string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        // CA2100 抑制の理由：sql の呼び出し元は、この区画の固定の文字列（定数 CredentialStatuses だけを埋め込む）だけ。外からの入力は入らない。値はパラメータで渡す。
#pragma warning disable CA2100
        await using var command = new NpgsqlCommand(sql, (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
#pragma warning restore CA2100
        foreach (var (name, value) in parameters)
        {
            command.Parameters.Add(value is string[] array
                ? new NpgsqlParameter(name, NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = array }
                : new NpgsqlParameter(name, value));
        }

        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
