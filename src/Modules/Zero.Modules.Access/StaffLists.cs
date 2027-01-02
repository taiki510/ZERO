using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;
using Zero.Modules.Tenancy;

namespace Zero.Modules.Access;

/// <summary>
/// 職員の一覧・管理者権限の一覧と、その CSV の口（#84 の実装E、docs/specs/staff-administration.md 10節。NFR-007 の3、NFR-010 の2・3）。管理者だけが読める。
/// 読むたびに監査に残る。監査に書けなければ、中身を返さない（ADR-0012）。
/// </summary>
internal static class StaffListEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/admin/staff", ListAsync).RequireOperation(Operation.StaffRead).AllowWhileReviewing();
        api.MapGet("/admin/staff/export", ExportAsync).RequireOperation(Operation.StaffRead).AllowWhileReviewing();
        api.MapGet("/admin/privileges", PrivilegesAsync).RequireOperation(Operation.StaffRead).AllowWhileReviewing();
        api.MapGet("/admin/privileges/export", ExportPrivilegesAsync).RequireOperation(Operation.StaffRead).AllowWhileReviewing();
    }

    private static UserId Me(HttpContext context) => SessionClaims.Read(context.User)!.Value.User;

    private static async Task<IResult> ListAsync(HttpContext context, StaffListService service, CancellationToken cancellationToken) =>
        Results.Ok(await service.ListAsync(Me(context), cancellationToken));

    private static async Task<IResult> ExportAsync(HttpContext context, StaffListService service, CancellationToken cancellationToken) =>
        Csv(await service.ExportAsync(Me(context), cancellationToken), "staff");

    private static async Task<IResult> PrivilegesAsync(HttpContext context, StaffListService service, CancellationToken cancellationToken) =>
        Results.Ok(await service.PrivilegesAsync(Me(context), cancellationToken));

    private static async Task<IResult> ExportPrivilegesAsync(HttpContext context, StaffListService service, CancellationToken cancellationToken) =>
        Csv(await service.ExportPrivilegesAsync(Me(context), cancellationToken), "privileges");

    private static IResult Csv(StaffListService.CsvFile file, string name) =>
        Results.File(file.Content, "text/csv; charset=utf-8", $"zero-{name}-{file.TenantCode}-{ClinicClock.ToLocal(file.AsOf):yyyyMMdd-HHmm}.csv");
}

/// <summary>紙や CSV に出す時刻（日本時間）。</summary>
internal static class ClinicClock
{
    private static readonly TimeSpan JapanOffset = TimeSpan.FromHours(9); // 夏時間がないので、固定のずれでよい（時間帯の表のないコンテナでも同じ値になる）

    public static DateTimeOffset ToLocal(DateTimeOffset at) => at.ToOffset(JapanOffset);

    public static string Text(DateTimeOffset? at) => at is { } value ? ToLocal(value).ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture) : "";
}

/// <summary>
/// 職員の管理の CSV の書き方（10.2）。UTF-8（BOM つき）、すべての値を引用符で囲み、引用符は2つ重ねる。氏名は職員が決める値なので、表計算ソフトが式として読む文字で
/// 始まる値の前に <c>'</c> を付ける。見出しの前の行（医療機関・出力した人）も同じ関数を通す。
/// </summary>
internal static class StaffCsv
{
    /// <summary>式の始まりとして読まれる文字。全角の形は、日本語の表計算ソフトが半角と同じに読むことがある。</summary>
    private const string FormulaStarts = "=+-@\t\r\n＝＋－＠";

    public static byte[] Write(IEnumerable<IReadOnlyList<string>> records)
    {
        var text = new StringBuilder();
        foreach (var record in records)
        {
            text.AppendJoin(',', record.Select(Quote)).Append("\r\n");
        }

        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())];
    }

    internal static string Quote(string value)
    {
        var harmless = value.Length > 0 && FormulaStarts.Contains(value[0], StringComparison.Ordinal) ? "'" + value : value;
        return $"\"{harmless.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }
}

/// <summary>
/// 職員・管理者権限の一覧を作る（要求の範囲ごとに1つ）。予告（すぐ変わるか、だれの番か）は、操作のときに使う判定の関数をそのまま呼んで作り、
/// 別に書かない（SA-53）。何も変えない（残すのは監査だけ）。
/// </summary>
internal sealed class StaffListService(
    AccessDbContext db, IUnitOfWork unitOfWork, ITenantContext tenantContext, ITenantDirectory tenants, StaffChangeService changes, TimeProvider clock, IAuditRecorder audit)
{
    public sealed record CsvFile(string TenantCode, DateTimeOffset AsOf, byte[] Content);

    /// <summary>行った時刻と人。運用者が行ったものは、人が null（前に行った管理者の名前を残さない）。</summary>
    public sealed record IssuedView(DateTimeOffset At, StaffChangeService.PersonView? By);

    /// <summary>今ログイン中か（<c>none</c>・<c>active</c>・<c>locked</c>）と、最後の操作の時刻。</summary>
    public sealed record SessionView(string State, DateTimeOffset? LastActivityAt);

    public sealed record CredentialsView(
        string Status, DateTimeOffset? TemporaryUntil, bool HasSecondFactor, DateTimeOffset? LockedUntil, IssuedView? PasswordIssued, IssuedView? SecondFactorIssued);

    public sealed record CredentialActionsView(string ResetPassword, string EnrolSecondFactor);

    public sealed record PendingChangeView(
        Guid Id, string Kind, StaffChangeService.ValuesView Before, StaffChangeService.ValuesView After, StaffChangeService.PersonView Requester, DateTimeOffset RequestedAt, DateTimeOffset ExpiresAt);

    public sealed record RolesRequestView(
        Guid Id, string Status, StaffChangeService.ValuesView Before, StaffChangeService.ValuesView After, StaffChangeService.PersonView Requester, DateTimeOffset RequestedAt, DateTimeOffset ExpiresAt,
        StaffChangeService.DecisionView? Decision);

    public sealed record StaffView(
        StaffId StaffId, string UserId, string DisplayName, bool IsMe, IReadOnlyList<string> Roles, int RolesRevision, IReadOnlyList<string> Permissions, string UsageStatus, int UsageRevision,
        DateTimeOffset? LastLoginAt, DateTimeOffset RegisteredAt, StaffChangeService.PersonView? RegisteredBy, bool SharedUserIdSuspected, bool UsableAdmin, bool CountedAdmin,
        SessionView Session, CredentialsView Credentials, CredentialActionsView CredentialActions, IReadOnlyList<PendingChangeView> PendingChanges, RolesRequestView? LastRolesRequest,
        int OwnPendingRequests);

    /// <summary>この人が今申請したとき、自分で承認できるか（<c>self</c>）、別の管理者の承認が要るか（<c>other_admin</c>）。4.4 の守る変更と、そのほかで分ける。</summary>
    public sealed record ApprovalView(string Guarded, string Normal);

    public sealed record ListView(
        DateTimeOffset AsOf, string TenantCode, string TenantName, bool SelfApproval, int ApproversAvailable, ApprovalView Approval, IReadOnlyList<StaffView> Staff);

    public sealed record HolderView(StaffId StaffId, string UserId, string DisplayName, string UsageStatus);

    public sealed record PrivilegeView(string Operation, string OperationName, IReadOnlyList<HolderView> Holders);

    /// <param name="OperatorsNotIncluded">いつも true。サーバーを扱う運用者のコマンドは利用者が持つ権限ではないので、この一覧の外（10.3）。</param>
    public sealed record PrivilegesView(DateTimeOffset AsOf, bool OperatorsNotIncluded, IReadOnlyList<PrivilegeView> Privileges);

    public async Task<ListView> ListAsync(UserId me, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var list = await ReadAsync(me, cancellationToken);
        await CommitWithAuditAsync(me, AuditAction.StaffListed, cancellationToken);
        return list;
    }

    public async Task<CsvFile> ExportAsync(UserId me, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var list = await ReadAsync(me, cancellationToken);
        var rows = list.Staff.Select(IReadOnlyList<string> (s) =>
        [
            list.TenantName, s.UserId, s.DisplayName, string.Join('・', s.Roles.Select(RoleName)),
            string.Join(OperationWording.Separator, s.Permissions.Select(Operation.Find).OfType<Operation>().Select(OperationWording.WithCode)), // 画面の出し分けの印（access.admin）は操作でない
            UsageName(s.UsageStatus), ClinicClock.Text(s.LastLoginAt),
        ]);
        var by = list.Staff.Single(s => s.IsMe);
        var file = Csv(list.TenantCode, list.TenantName, list.AsOf, (by.UserId, by.DisplayName), ["医療機関", "利用者ID", "氏名", "職種", "できる操作", "利用", "最終ログイン"], rows);
        await CommitWithAuditAsync(me, AuditAction.StaffExported, cancellationToken);
        return file;
    }

    public async Task<PrivilegesView> PrivilegesAsync(UserId me, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var view = await ReadPrivilegesAsync(cancellationToken);
        await CommitWithAuditAsync(me, AuditAction.StaffListed, cancellationToken);
        return view;
    }

    public async Task<CsvFile> ExportPrivilegesAsync(UserId me, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var view = await ReadPrivilegesAsync(cancellationToken);
        var tenant = await tenants.GetIdentityAsync(tenantContext.Required, cancellationToken);
        var by = await db.Users.AsNoTracking().Where(u => u.Id == me).Select(u => new { u.LoginId, u.DisplayName }).SingleAsync(cancellationToken);
        var rows = view.Privileges.SelectMany(p => p.Holders.Select(IReadOnlyList<string> (h) =>
            [OperationWording.WithCode(Operation.Find(p.Operation)!), h.UserId, h.DisplayName, UsageName(h.UsageStatus)]));
        var file = Csv(tenant.Code.Value, tenant.DisplayName, view.AsOf, (by.LoginId.Value, by.DisplayName), ["できること", "利用者ID", "氏名", "利用"], rows);
        await CommitWithAuditAsync(me, AuditAction.StaffExported, cancellationToken);
        return file;
    }

    /// <summary>監査を積んでコミットする。書けなければ例外になり、呼ぶ側は中身を返さない。氏名・利用者ID・人数は監査に入れない。</summary>
    private async Task CommitWithAuditAsync(UserId me, AuditAction action, CancellationToken cancellationToken)
    {
        audit.Record(new AuditEvent(action, AuditOutcome.Succeeded) { Actor = me, Target = AuditTarget.OfTenant(tenantContext.Required) });
        await unitOfWork.CommitAsync(cancellationToken);
    }

    private static CsvFile Csv(string tenantCode, string tenantName, DateTimeOffset asOf, (string UserId, string DisplayName) by, string[] header, IEnumerable<IReadOnlyList<string>> rows) =>
        new(tenantCode, asOf, StaffCsv.Write([["医療機関", tenantCode, tenantName], ["出力した日時", ClinicClock.Text(asOf)], ["出力した人", by.UserId, by.DisplayName], header, .. rows]));

    // ---- 職員の一覧（10.1） ----

    private async Task<ListView> ReadAsync(UserId me, CancellationToken cancellationToken)
    {
        // 履歴と申請を先に、職員と利用者を後に読む。間に登録・申請があっても、先に読んだ行が指す人は、後に読んだ中に必ずいる。
        var now = clock.GetUtcNow();
        var issued = await ReadIssuedAsync(cancellationToken);
        var requests = await db.StaffChangeRequests.AsNoTracking().OrderBy(r => r.RequestedAt).ThenBy(r => r.Id).ToListAsync(cancellationToken);
        var facts = await changes.LoadFactsAsync(requests, cancellationToken);
        var users = await db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, cancellationToken);
        var locks = await LoginLocks.ReadSourceLocksAsync(unitOfWork, tenantContext.Required, now, cancellationToken);
        var sessions = await ReadSessionsAsync(now, cancellationToken);
        var permissions = await PermissionReader.LoadAsync(db, cancellationToken);
        var tenant = await tenants.GetIdentityAsync(tenantContext.Required, cancellationToken);

        var pending = requests.Where(r => facts.StateOf(r) == StaffChangeStates.Pending).ToList();
        var anotherCounted = facts.CountedAdmins.Any(u => u != me);
        var staff = new List<StaffView>();
        foreach (var member in facts.Staff.Values.OrderBy(s => facts.People[s.UserId].LoginId, StringComparer.Ordinal))
        {
            var user = users[member.UserId];
            var usage = facts.UsageChanges[user.Id].ToList();
            var last = requests.LastOrDefault(r => r.StaffId == member.Id && r.Kind == StaffChangeKinds.Roles);
            staff.Add(new StaffView(
                member.Id, user.LoginId.Value, user.DisplayName, user.Id == me, Names(member.Roles), member.RolesRevision, await permissions.OfAsync(member.Roles, cancellationToken),
                user.UsageStatus, user.UsageRevision, user.LastLoginAt, member.CreatedAt, member.RegisteredBy is { } by ? StaffChangeService.Person(by, facts) : null, user.LoginId.SuggestsSharing,
                facts.UsableAdmins.Contains(user.Id), facts.CountedAdmins.Contains(user.Id),
                user.UsageStatus == UsageStatuses.Active && sessions.TryGetValue(user.Id, out var session) ? session : new SessionView("none", null),
                Credentials(user, now, locks, issued, facts), CredentialActions(user, me, now, anotherCounted),
                [.. pending.Where(r => r.StaffId == member.Id).Select(r => new PendingChangeView(
                    r.Id, r.Kind, StaffChangeService.Before(r, usage), StaffChangeService.After(r), StaffChangeService.Person(r.RequestedBy, facts), r.RequestedAt, r.ExpiresAt))],
                last is null
                    ? null
                    : new RolesRequestView(
                        last.Id, facts.StateOf(last), StaffChangeService.Before(last, usage), StaffChangeService.After(last), StaffChangeService.Person(last.RequestedBy, facts), last.RequestedAt,
                        last.ExpiresAt, facts.Decisions.TryGetValue(last.Id, out var decision) ? StaffChangeService.DecisionOf(decision, facts) : null),
                pending.Count(r => r.RequestedBy == user.Id)));
        }

        return new ListView(
            now, tenant.Code.Value, tenant.DisplayName, facts.SelfApproval, StaffChangeService.ApproversAvailable(facts, me),
            new ApprovalView(Approval(facts.CanApproveOwn(guarded: true, me)), Approval(facts.CanApproveOwn(guarded: false, me))), staff);
    }

    private static string Approval(bool own) => own ? ApprovalKinds.Self : ApprovalKinds.OtherAdmin;

    private static List<string> Names(string[] stored) => [.. StaffRoles.FromStored(stored).Order().Select(StaffRoles.Name)];

    private static CredentialsView Credentials(
        UserAccount user, DateTimeOffset now, Dictionary<UserId, DateTimeOffset> locks, IssuedCredentials issued, StaffChangeFacts facts)
    {
        IssuedView? View((DateTimeOffset At, UserId? By)? row) => row is { } found ? new IssuedView(found.At, found.By is { } by ? StaffChangeService.Person(by, facts) : null) : null;
        var unfamiliar = user.UnfamiliarLockedUntil > now ? user.UnfamiliarLockedUntil : null;
        DateTimeOffset? source = locks.TryGetValue(user.Id, out var until) ? until : null;
        return new CredentialsView(
            user.CredentialStatus, user.TemporaryUntil, user.SecondFactorSecret is not null, unfamiliar is null || source > unfamiliar ? source : unfamiliar,
            View(issued.Password(user.Id)), user.SecondFactorSecret is null ? null : View(issued.SecondFactor(user.Id)));
    }

    /// <summary>
    /// 今この人が、相手のパスワードの再設定・2つ目の要素の登録をしたらどうなるか（予告。許すかどうかは、操作のときに <see cref="AuthService"/> がロックの後に決め直す）。
    /// 判定の順と条件は <see cref="AuthService"/> と同じ関数。
    /// </summary>
    private static CredentialActionsView CredentialActions(UserAccount user, UserId me, DateTimeOffset now, bool anotherCountedAdmin)
    {
        if (user.Id == me)
        {
            return new CredentialActionsView("self_target", "self_target");
        }

        if (user.UsageStatus == UsageStatuses.Disabled)
        {
            return new CredentialActionsView("user_disabled", "user_disabled");
        }

        string Result(bool otherHalfIsMine) => otherHalfIsMine && anotherCountedAdmin ? "needs_another_admin" : "ok";
        return new CredentialActionsView(Result(AuthService.SecondFactorWasEnrolledBy(user, me)), Result(AuthService.TemporaryPasswordWasIssuedBy(user, me, now)));
    }

    /// <summary>
    /// 今も使える業務のセッションのある人と、最後の操作の時刻。セッションの終わりは次の要求のときに書かれるので、「終わりの時刻がない」だけで決めず、
    /// 無操作の時間と長さの上限も見る（10.1）。ロックされていないものがあれば「ログイン中」。
    /// </summary>
    private async Task<Dictionary<UserId, SessionView>> ReadSessionsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var idle = now - (await AuthPolicy.ReadAsync(unitOfWork, tenantContext.Required, cancellationToken)).IdleLockAfter;
        var oldest = now - AuthPolicy.AbsoluteSessionLifetime;
        var open = await db.Sessions.AsNoTracking()
            .Where(s => s.EndedAt == null && s.Kind == SessionKind.Full && s.LastActivityAt > idle && s.CreatedAt > oldest)
            .Select(s => new { s.UserId, s.LockedAt, s.LastActivityAt }).ToListAsync(cancellationToken);
        return open.GroupBy(s => s.UserId).ToDictionary(g => g.Key, g =>
        {
            var last = g.OrderBy(s => s.LockedAt is null ? 0 : 1).ThenByDescending(s => s.LastActivityAt).First();
            return new SessionView(last.LockedAt is null ? "active" : "locked", last.LastActivityAt);
        });
    }

    /// <summary>仮のパスワード・2つ目の要素の鍵を、最後に出した時刻と人（運用者なら null）。</summary>
    private sealed class IssuedCredentials(IEnumerable<(UserId User, DateTimeOffset At, UserId? By)> passwords, IEnumerable<(UserId User, DateTimeOffset At, UserId? By)> factors)
    {
        private readonly Dictionary<UserId, (DateTimeOffset At, UserId? By)> _passwords = Latest(passwords);
        private readonly Dictionary<UserId, (DateTimeOffset At, UserId? By)> _factors = Latest(factors);

        public (DateTimeOffset At, UserId? By)? Password(UserId user) => _passwords.TryGetValue(user, out var found) ? found : null;

        public (DateTimeOffset At, UserId? By)? SecondFactor(UserId user) => _factors.TryGetValue(user, out var found) ? found : null;

        private static Dictionary<UserId, (DateTimeOffset At, UserId? By)> Latest(IEnumerable<(UserId User, DateTimeOffset At, UserId? By)> rows) =>
            rows.GroupBy(r => r.User).ToDictionary(g => g.Key, g => g.OrderBy(r => r.At).Select(r => (r.At, r.By)).Last());
    }

    /// <summary>
    /// 管理者が出したものは再設定・2つ目の要素の記録から、運用者が出したものは復旧の記録と、初期の管理者の作成・取り込んだ管理者の再発行の出来事から読む。
    /// 運用者の分を落とすと、前に出した管理者の名前が「出した人」に残る。
    /// </summary>
    private async Task<IssuedCredentials> ReadIssuedAsync(CancellationToken cancellationToken)
    {
        var resets = await db.PasswordResets.AsNoTracking().Select(r => new { r.UserId, r.ResetAt, r.ResetBy }).ToListAsync(cancellationToken);
        var factors = await db.SecondFactorChanges.AsNoTracking().Where(c => c.Kind != SecondFactorChange.Removed)
            .Select(c => new { c.UserId, c.ChangedAt, c.ChangedBy }).ToListAsync(cancellationToken);
        var recovered = await db.OperatorAccountActions.AsNoTracking().Where(a => a.Kind == OperatorAccountAction.Recovered)
            .Select(a => new { a.UserId, a.PerformedAt }).ToListAsync(cancellationToken);
        var created = (await db.Events.AsNoTracking().Where(e => e.SubjectUserId != null && (e.Action == "initial_admin.created" || e.Action == AuthEvent.ImportedAdminReissued))
            .Select(e => new { e.SubjectUserId, e.OccurredAt }).ToListAsync(cancellationToken)).ConvertAll(e => (User: e.SubjectUserId!.Value, At: e.OccurredAt, By: (UserId?)null));
        return new IssuedCredentials(
            resets.Select(r => (r.UserId, r.ResetAt, (UserId?)r.ResetBy)).Concat(recovered.Select(r => (r.UserId, r.PerformedAt, (UserId?)null))).Concat(created),
            factors.Select(f => (f.UserId, f.ChangedAt, f.ChangedBy)).Concat(created));
    }

    // ---- 管理者権限の一覧（10.3） ----

    private async Task<PrivilegesView> ReadPrivilegesAsync(CancellationToken cancellationToken)
    {
        var admin = StaffRoles.Name(StaffRole.Admin);
        var holders = (await db.Staff.AsNoTracking().Where(s => s.Roles.Contains(admin))
                .Join(db.Users.AsNoTracking(), s => s.UserId, u => u.Id, (s, u) => new { s.Id, u.LoginId, u.DisplayName, u.UsageStatus }).ToListAsync(cancellationToken))
            .Select(r => new HolderView(r.Id, r.LoginId.Value, r.DisplayName, r.UsageStatus)).OrderBy(h => h.UserId, StringComparer.Ordinal).ToList();
        return new PrivilegesView(clock.GetUtcNow(), OperatorsNotIncluded: true, [.. AdminOnlyOperations.Select(o => new PrivilegeView(o.Id, OperationWording.Of(o), holders))]);
    }

    /// <summary>管理者だけに許す操作。職種と操作の表から取り出すので、表に行を足せば必ず入る（設定で広げられる行は、管理者だけの操作でない）。</summary>
    internal static readonly IReadOnlyList<Operation> AdminOnlyOperations =
    [
        .. PermissionTable.Rows.Where(row => row.Admin == Cell.Yes && StaffRoles.All.All(r => r == StaffRole.Admin || row.For(r) == Cell.No)).SelectMany(row => new[] { row.Write, row.View }).OfType<Operation>(),
    ];

    // ---- 言葉（20.3節。画面の職種・利用の表と同じ） ----

    private static string RoleName(string role) => StaffRoles.TryParse(role, out var known)
        ? known switch
        {
            StaffRole.Physician => "医師",
            StaffRole.Nurse => "看護師",
            StaffRole.Dietitian => "管理栄養士",
            StaffRole.Clerk => "医事職員",
            StaffRole.Admin => "管理者",
            _ => throw new ArgumentOutOfRangeException(nameof(role), known, null),
        }
        : throw new ArgumentException("知らない職種です。", nameof(role));

    private static string UsageName(string status) => status switch
    {
        UsageStatuses.Active => "有効",
        UsageStatuses.Suspended => "利用停止中",
        UsageStatuses.Disabled => "無効",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };
}

/// <summary>
/// 職員ごとの「できる操作」（医療機関の設定を含む）。認可の判断（<see cref="OperationPolicy.IsAllowedAsync"/>）をそのまま使うので、一覧と実際にできることが食い違わない。
/// 設定は1度だけ読む。符号は、セッションの応答の <c>permissions</c> と同じ（管理者には、画面の出し分けの印も付く）。
/// </summary>
internal sealed class PermissionReader(IReadOnlyDictionary<string, string?> settings)
{
    public static async Task<PermissionReader> LoadAsync(AccessDbContext db, CancellationToken cancellationToken) =>
        new((await db.PermissionSettingValues.AsNoTracking().Select(s => new { s.Key, s.Value }).ToListAsync(cancellationToken)).ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal));

    public async Task<IReadOnlyList<string>> OfAsync(IEnumerable<string> storedRoles, CancellationToken cancellationToken)
    {
        var roles = StaffRoles.FromStored(storedRoles);
        var names = new List<string>();
        foreach (var operation in PermissionTable.Rows.SelectMany(row => new[] { row.Write, row.View }).OfType<Operation>())
        {
            if (await IsAllowedAsync(roles, operation, cancellationToken))
            {
                names.Add(operation.Id);
            }
        }

        if (roles.Contains(StaffRole.Admin))
        {
            names.Add(AccessModule.AdminPermission);
        }

        return names;
    }

    public ValueTask<bool> IsAllowedAsync(IReadOnlySet<StaffRole> roles, Operation operation, CancellationToken cancellationToken) =>
        OperationPolicy.IsAllowedAsync(
            operation, roles, (definition, _) => ValueTask.FromResult(PermissionSettings.ReadStored(definition, settings.GetValueOrDefault(definition.Key)) ?? new HashSet<StaffRole>()), cancellationToken);
}
