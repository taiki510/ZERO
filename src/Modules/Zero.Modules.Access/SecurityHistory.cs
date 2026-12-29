using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Settings;
using Zero.Modules.Audit;

namespace Zero.Modules.Access;

/// <summary>「変更の記録がない差」の理由の符号（docs/specs/staff-administration.md 11.2 の1〜4）。</summary>
internal static class UnrecordedReasons
{
    /// <summary>1：履歴の最後の「後」・版番号と、今の値・版番号が違う。</summary>
    public const string CurrentMismatch = "current_mismatch";

    /// <summary>2：履歴の行と、監査の記録が合わない（<see cref="AuditDetails"/>）。</summary>
    public const string AuditMismatch = "audit_mismatch";

    /// <summary>3：監査に記録があるのに、それが指す行がない。</summary>
    public const string MissingRow = "missing_row";

    /// <summary>4：履歴の行が指す承認された申請と、行の中身（種類・対象・「後」の値・申請した人）が合わない。別の申請の承認を使い回した行など。</summary>
    public const string RequestMismatch = "request_mismatch";
}

/// <summary><see cref="UnrecordedReasons.AuditMismatch"/> の細目。画面が「記録がない」と「別の人の記録になっている」を言い分けられるように返す。</summary>
internal static class AuditDetails
{
    /// <summary>成功した監査の記録がない。</summary>
    public const string NoRecord = "no_record";

    /// <summary>監査の記録の操作した人が、履歴と違う。</summary>
    public const string ActorMismatch = "actor_mismatch";

    /// <summary>履歴にないことの監査の記録がある（接続元を認めていない解除の行に、認めた記録がある）。</summary>
    public const string UnexpectedRecord = "unexpected_record";
}

/// <summary>
/// Access の変更の履歴の全部の行と、それを指す監査の記録（11.2）。件数でなく1行ずつ、操作した人も含めて照らす：件数だけでは、
/// 「履歴では B が承認、監査では A が操作」という偽の履歴を見つけられない。期間で切らない（職員の変更は年に数十件）。
/// 所有者の権限で履歴と監査の両方を書き換えた場合は、ここでは見つからない（監査の連鎖の検証の範囲。ADR-0012）。
/// </summary>
internal sealed class SecurityHistory
{
    private const string System = "system";

    private static readonly IReadOnlyCollection<AuditTargetType> Targets =
    [
        AuditTargetType.StaffChangeRequest, AuditTargetType.UserUsageChange, AuditTargetType.ApprovalPolicyChange, AuditTargetType.OperatorAccountAction, AuditTargetType.AuthSettingChange,
        AuditTargetType.SecurityReview,
    ];

    private readonly Dictionary<UserId, StaffChangeService.PersonView> _people;
    private readonly Dictionary<StaffId, StaffRecord> _staff;
    private readonly Dictionary<UserId, StaffId> _staffOf;
    private readonly ILookup<StaffId, StaffRoleChange> _roles;
    private readonly ILookup<UserId, UserUsageChange> _usage;
    private readonly List<ApprovalPolicyChange> _policy;
    private readonly ILookup<string, PermissionSettingChange> _permissions;
    private readonly ILookup<string, AuthSettingChange> _auth;
    private readonly List<PermissionSettingRecord> _permissionValues;
    private readonly AuthSettingRecord? _authValues;
    private readonly List<StaffChangeRequest> _requests;
    private readonly Dictionary<Guid, StaffChangeDecision> _decisions;
    private readonly List<(Guid Id, UserId ReviewedBy, DateTimeOffset ReviewedAt)> _reviews;
    private readonly List<OperatorAccountAction> _operatorActions;
    private readonly ILookup<(string Type, Guid Id, string Action), AuditTrailRecord> _trail;
    private readonly List<AuditTrailRecord> _succeeded;
    private readonly DateTimeOffset? _importedAt;

    private SecurityHistory(
        Dictionary<UserId, StaffChangeService.PersonView> people, List<StaffRecord> staff, List<StaffRoleChange> roles, List<UserUsageChange> usage, List<ApprovalPolicyChange> policy,
        List<PermissionSettingChange> permissions, List<AuthSettingChange> auth, List<PermissionSettingRecord> permissionValues, AuthSettingRecord? authValues, List<StaffChangeRequest> requests,
        List<StaffChangeDecision> decisions, List<(Guid, UserId, DateTimeOffset)> reviews, List<OperatorAccountAction> operatorActions, IReadOnlyList<AuditTrailRecord> trail, DateTimeOffset? importedAt)
    {
        _people = people;
        _staff = staff.ToDictionary(s => s.Id);
        _staffOf = staff.ToDictionary(s => s.UserId, s => s.Id);
        _roles = roles.ToLookup(c => c.StaffId);
        _usage = usage.ToLookup(c => c.UserId);
        _policy = policy;
        _permissions = permissions.ToLookup(c => c.Key, StringComparer.Ordinal);
        _auth = auth.ToLookup(c => c.Key, StringComparer.Ordinal);
        _permissionValues = permissionValues;
        _authValues = authValues;
        _requests = requests;
        _decisions = decisions.ToDictionary(d => d.ChangeRequestId);
        _reviews = reviews;
        _operatorActions = operatorActions;
        _succeeded = [.. trail.Where(r => r.Succeeded)]; // 断られた・失敗した記録は、変わった記録ではない
        _trail = _succeeded.ToLookup(r => (r.TargetType, r.TargetId, r.Action));
        _importedAt = importedAt;
    }

    /// <summary>読む（勧告ロックの後に呼ぶ）。</summary>
    public static async Task<SecurityHistory> LoadAsync(AccessDbContext db, IAuditTrailLookup trail, CancellationToken cancellationToken) => new(
        (await db.Users.AsNoTracking().Select(u => new { u.Id, u.LoginId, u.DisplayName }).ToListAsync(cancellationToken)).ToDictionary(u => u.Id, u => new StaffChangeService.PersonView(u.LoginId.Value, u.DisplayName)),
        await db.Staff.AsNoTracking().ToListAsync(cancellationToken),
        await db.StaffRoleChanges.AsNoTracking().OrderBy(c => c.Id).ToListAsync(cancellationToken),
        await db.UserUsageChanges.AsNoTracking().OrderBy(c => c.Revision).ToListAsync(cancellationToken),
        await db.ApprovalPolicyChanges.AsNoTracking().OrderBy(c => c.Revision).ToListAsync(cancellationToken),
        await db.PermissionSettingChanges.AsNoTracking().OrderBy(c => c.Revision).ToListAsync(cancellationToken),
        await db.AuthSettingChanges.AsNoTracking().OrderBy(c => c.Revision).ToListAsync(cancellationToken),
        await db.PermissionSettingValues.AsNoTracking().ToListAsync(cancellationToken),
        await db.Settings.AsNoTracking().SingleOrDefaultAsync(cancellationToken),
        await db.StaffChangeRequests.AsNoTracking().OrderBy(r => r.RequestedAt).ToListAsync(cancellationToken),
        await db.StaffChangeDecisions.AsNoTracking().ToListAsync(cancellationToken),
        [.. (await db.SecurityReviews.AsNoTracking().OrderBy(r => r.ReviewedAt).Select(r => new { r.Id, r.ReviewedBy, r.ReviewedAt }).ToListAsync(cancellationToken)).Select(r => (r.Id, r.ReviewedBy, r.ReviewedAt))],
        await db.OperatorAccountActions.AsNoTracking().OrderBy(a => a.PerformedAt).ToListAsync(cancellationToken),
        await trail.FindByTargetTypesAsync(Targets, cancellationToken), await trail.ImportedAtAsync(cancellationToken));

    // ---- 人と、その間の変更 ----

    /// <summary>人。外部キーで必ずいるが、DB が直接書き換えられていても一覧は開けるように、いなければ null。</summary>
    public StaffChangeService.PersonView? Person(UserId? id) => id is { } value ? _people.GetValueOrDefault(value) : null;

    public StaffChangeService.PersonView? PersonOf(StaffId id) => _staff.TryGetValue(id, out var staff) ? Person(staff.UserId) : null;

    /// <summary>職種の変更には版番号の列がない。版番号は変更の行の数なので、残した順に飛ばす（5.2）。</summary>
    public IEnumerable<StaffRoleChange> RoleChangesAfter(StaffId staff, int revision) => _roles[staff].Skip(revision);

    public IEnumerable<UserUsageChange> UsageChangesAfter(StaffId staff, int revision) =>
        _staff.TryGetValue(staff, out var record) ? _usage[record.UserId].Where(c => c.Revision > revision) : [];

    public IEnumerable<SecurityDifference.Change> StaffChangesAfter(StaffId staff, int rolesRevision, int usageRevision) =>
        RoleChangesAfter(staff, rolesRevision).Select(ChangeOf).Concat(UsageChangesAfter(staff, usageRevision).Select(ChangeOf)).OrderBy(c => c.At);

    public IEnumerable<SecurityDifference.Change> PolicyChangesAfter(int revision) => _policy.Where(c => c.Revision > revision).Select(ChangeOf);

    /// <summary>その間の設定の変更。履歴を読めるのは Access の設定だけ（ほかのモジュールの設定は、値と版番号の差だけを出す。22節の10）。</summary>
    public IEnumerable<SecurityDifference.Change> SettingChangesAfter(string key, long revision) =>
        _permissions[key].Where(c => c.Revision > revision).Select(ChangeOf).Concat(_auth[key].Where(c => c.Revision > revision).Select(ChangeOf));

    public SecurityDifference.Change ChangeOf(ReviewItemChange change) => new(PersonOf(change.ChangedBy), null, change.ChangedAt, null);

    private SecurityDifference.Change ChangeOf(StaffRoleChange c) => new(Person(c.ChangedBy), Person(c.ApprovedBy), c.ChangedAt, c.Reason);

    private SecurityDifference.Change ChangeOf(UserUsageChange c) => new(Person(c.ChangedBy), Person(c.ApprovedBy), c.ChangedAt, c.Reason);

    private SecurityDifference.Change ChangeOf(ApprovalPolicyChange c) => new(Person(c.ChangedBy), Person(c.ApprovedBy), c.ChangedAt, c.Reason);

    private SecurityDifference.Change ChangeOf(PermissionSettingChange c) => new(Person(c.ChangedBy), Person(c.ApprovedBy), c.ChangedAt, c.Reason);

    private SecurityDifference.Change ChangeOf(AuthSettingChange c) => new(Person(c.ChangedBy), null, c.ChangedAt, c.Reason);

    // ---- 変更の記録がない差 ----

    /// <summary>差に出す項目：どの設定か・だれか・前後の値・いつの変更か。</summary>
    private sealed record Subject(string? Key, UserId? User, StaffChangeService.ValuesView? Before, StaffChangeService.ValuesView? After, SecurityDifference.Change? Change)
    {
        public static readonly Subject Unknown = new(null, null, null, null, null);
    }

    private SecurityDifference Unrecorded(string reason, Subject subject, string? detail = null) => new(
        DifferenceCategories.Unrecorded, subject.Key, Person(subject.User), subject.Before, subject.After, reason, detail, subject.Change is { } change ? [change] : []);

    public IReadOnlyList<SecurityDifference> FindUnrecorded(SecuritySnapshot current) => [.. FindCurrentMismatches(current), .. FindRequestMismatches(), .. FindRowMismatches(), .. FindOrphans()];

    // ---- 1：今の値 ----

    private IEnumerable<SecurityDifference> FindCurrentMismatches(SecuritySnapshot current)
    {
        SecurityDifference Setting(string key, string? before, string? after) =>
            Unrecorded(UnrecordedReasons.CurrentMismatch, new Subject(key, null, SettingValue(before), SettingValue(after), null));

        foreach (var setting in AuthSettings.All)
        {
            var (recorded, now) = (_auth[setting.Key].LastOrDefault()?.NewValue, _authValues is null ? null : AuthSettings.ToJson(setting.Read(_authValues)));
            if (!SameJson(recorded, now))
            {
                yield return Setting(setting.Key, recorded ?? AuthSettings.ToJson(setting.Default), now ?? AuthSettings.ToJson(setting.Default));
            }
        }

        // 今の表と履歴の両方のキー（定義から消えた設定も）を見る。
        foreach (var key in _permissionValues.Select(v => v.Key).Concat(_permissions.Select(g => g.Key)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var (last, value) = (_permissions[key].LastOrDefault(), _permissionValues.Find(v => v.Key == key));
            if ((last?.Revision ?? 0) != (value?.Revision ?? 0) || !SameJson(last?.NewValue, value?.Value))
            {
                yield return Setting(key, last?.NewValue, value?.Value);
            }
        }

        var (lastPolicy, policy) = (_policy.LastOrDefault(), current.SelfApproval);
        if ((lastPolicy?.SelfApprovalAfter ?? false) != policy.Value || (lastPolicy?.Revision ?? 0) != policy.Revision)
        {
            yield return Unrecorded(UnrecordedReasons.CurrentMismatch, new Subject(null, null, new(null, null, lastPolicy?.SelfApprovalAfter ?? false, null), new(null, null, policy.Value, null), null));
        }

        foreach (var staff in current.Staff.Select(s => (Now: s, Record: _staff[new StaffId(s.Id)])))
        {
            var (roleChanges, lastUsage) = (_roles[staff.Record.Id].ToList(), _usage[staff.Record.UserId].LastOrDefault());
            // 履歴のない人：運用者が作った人は、作ったときの職種を持つ（履歴に残らない）。API で登録した人は、最初の職種も申請を通るので、職種がないはず。
            var recordedRoles = roleChanges.Count > 0 ? roleChanges[^1].RolesAfter : staff.Record.RegisteredBy is null ? staff.Now.Roles : [];
            var recordedStatus = lastUsage?.StatusAfter ?? UsageStatuses.Active;
            if (staff.Now.RolesRevision != roleChanges.Count || !recordedRoles.ToHashSet(StringComparer.Ordinal).SetEquals(staff.Now.Roles)
                || staff.Now.UsageRevision != (lastUsage?.Revision ?? 0) || staff.Now.UsageStatus != recordedStatus)
            {
                yield return Unrecorded(UnrecordedReasons.CurrentMismatch, new Subject(null, staff.Record.UserId,
                    new([.. recordedRoles.Order(StringComparer.Ordinal)], recordedStatus, null, null), new(staff.Now.Roles, staff.Now.UsageStatus, null, null), null));
            }
        }
    }

    // ---- 2〜4：申請を経た変更 ----

    /// <summary>承認された申請を指す履歴の1行。<paramref name="Fits"/> は、対象と中身がその申請のとおりか。</summary>
    private sealed record Applied(Guid Request, UserId? RequestedBy, UserId? Approver, DateTimeOffset At, Subject Subject, Func<StaffChangeRequest, bool> Fits);

    // DB は、行が承認された申請を指すことまでしか守らない（どの申請かは守らない）。種類・対象・「後」の値が申請のとおりかを、ここで照らす。

    private static bool Fits(StaffChangeRequest request, StaffRoleChange row) =>
        request.Kind == StaffChangeKinds.Roles && request.StaffId == row.StaffId && request.RequestedRoles is { } roles && roles.ToHashSet(StringComparer.Ordinal).SetEquals(row.RolesAfter);

    private bool Fits(StaffChangeRequest request, UserUsageChange row) =>
        request.StaffId is { } id && _staff.TryGetValue(id, out var staff) && staff.UserId == row.UserId
        && request.Kind == row.StatusAfter switch { UsageStatuses.Disabled => StaffChangeKinds.Disable, UsageStatuses.Active => StaffChangeKinds.Reactivate, _ => null };

    private static bool Fits(StaffChangeRequest request, ApprovalPolicyChange row) => request.Kind == StaffChangeKinds.SelfApproval && row.SelfApprovalAfter;

    private static bool Fits(StaffChangeRequest request, PermissionSettingChange row) =>
        request.Kind == StaffChangeKinds.PermissionSetting && request.SettingKey == row.Key && request.RequestedSettingValue is { } value && SameJson(PermissionSettings.FromRequested(value), row.NewValue);

    /// <summary>申請ごとに、申請・決定・履歴の行と、監査の申請・承認の記録がそろい、行の中身が申請のとおりかを見る。</summary>
    private IEnumerable<SecurityDifference> FindRequestMismatches()
    {
        var applied = _roles.SelectMany(g => g).Where(c => c.ChangeRequestId is not null).Select(c => new Applied(c.ChangeRequestId!.Value, c.ChangedBy, c.ApprovedBy, c.ChangedAt, SubjectOf(c), r => Fits(r, c)))
            .Concat(_usage.SelectMany(g => g).Where(c => c.ChangeRequestId is not null).Select(c => new Applied(c.ChangeRequestId!.Value, c.ChangedBy, c.ApprovedBy, c.ChangedAt, SubjectOf(c), r => Fits(r, c))))
            .Concat(_policy.Where(c => c.ChangeRequestId is not null).Select(c => new Applied(c.ChangeRequestId!.Value, c.ChangedBy, c.ApprovedBy, c.ChangedAt, SubjectOf(c), r => Fits(r, c))))
            .Concat(_permissions.SelectMany(g => g).Where(c => c.ChangeRequestId is not null).Select(c => new Applied(c.ChangeRequestId!.Value, c.ChangedBy, c.ApprovedBy, c.ChangedAt, SubjectOf(c), r => Fits(r, c))))
            .ToLookup(c => c.Request);
        foreach (var request in _requests)
        {
            var subject = SubjectOf(request);
            if (Mismatch(AuditTargetType.StaffChangeRequest, request.Id, AuditAction.StaffChangeRequested, request.RequestedBy, request.RequestedAt) is { } requested)
            {
                yield return Unrecorded(UnrecordedReasons.AuditMismatch, subject, requested);
            }

            var decision = _decisions.GetValueOrDefault(request.Id);
            var approved = decision?.Outcome == StaffChangeOutcomes.Approved;
            var rows = applied[request.Id].ToList();
            var approvals = Records(AuditTargetType.StaffChangeRequest, request.Id, AuditAction.StaffChangeApproved);
            // 権限の設定・兼務と、その変更の履歴は書き出さない（14節、tenant-export.md）。取り込みより前に承認された申請だけが残り、履歴の行がないのが正しい。
            var leftBehind = request.Kind is StaffChangeKinds.PermissionSetting or StaffChangeKinds.SelfApproval && approved && rows.Count == 0 && approvals.Count == 0 && decision!.DecidedAt < _importedAt;
            // 決定だけ・履歴だけが残っている形も、監査の有無によらず「行がない」。
            if (!leftBehind && (approved || rows.Count > 0 || approvals.Count > 0) && (!approved || rows.Count == 0))
            {
                yield return Unrecorded(UnrecordedReasons.MissingRow, rows.Count > 0 ? rows[0].Subject : subject);
            }
            else if (approved && rows.Where(r => r.RequestedBy != request.RequestedBy || !r.Fits(request)).ToList() is { Count: > 0 } misfits)
            {
                foreach (var row in misfits)
                {
                    yield return Unrecorded(UnrecordedReasons.RequestMismatch, row.Subject);
                }
            }
            else if (approved && rows.Select(r => Mismatch(AuditTargetType.StaffChangeRequest, request.Id, AuditAction.StaffChangeApproved, r.Approver, r.At)).FirstOrDefault(m => m is not null) is { } mismatch)
            {
                yield return Unrecorded(UnrecordedReasons.AuditMismatch, rows[0].Subject, mismatch);
            }

            // 却下・取り下げの決定が消えると、決まったはずの申請をもう一度承認できてしまう。
            foreach (var (action, outcome) in new[] { (AuditAction.StaffChangeRejected, StaffChangeOutcomes.Rejected), (AuditAction.StaffChangeWithdrawn, StaffChangeOutcomes.Withdrawn) })
            {
                if (Records(AuditTargetType.StaffChangeRequest, request.Id, action).Count > 0 && decision?.Outcome != outcome)
                {
                    yield return Unrecorded(UnrecordedReasons.MissingRow, subject);
                }
            }
        }
    }

    // ---- 2：申請を経ない変更・確かめた記録・運用者の操作 ----

    private IEnumerable<SecurityDifference> FindRowMismatches()
    {
        foreach (var c in _usage.SelectMany(g => g).Where(c => c.ChangeRequestId is null))
        {
            if (Mismatch(AuditTargetType.UserUsageChange, c.Id, StaffUsageService.ActionOf(c), c.ChangedBy, c.ChangedAt) is { } mismatch)
            {
                yield return Unrecorded(UnrecordedReasons.AuditMismatch, SubjectOf(c), mismatch);
            }
        }

        foreach (var c in _policy.Where(c => c.ChangeRequestId is null))
        {
            if (Mismatch(AuditTargetType.ApprovalPolicyChange, c.Id, AuditAction.ApprovalPolicyChanged, c.ChangedBy, c.ChangedAt) is { } mismatch)
            {
                yield return Unrecorded(UnrecordedReasons.AuditMismatch, SubjectOf(c), mismatch);
            }
        }

        foreach (var c in _auth.SelectMany(g => g))
        {
            if (Mismatch(AuditTargetType.AuthSettingChange, c.Id, AuditAction.SettingsChanged, c.ChangedBy, c.ChangedAt) is { } mismatch)
            {
                yield return Unrecorded(UnrecordedReasons.AuditMismatch, new Subject(c.Key, null, AuthSettings.ValuesOf(c.Key, c.OldValue), AuthSettings.ValuesOf(c.Key, c.NewValue), ChangeOf(c)), mismatch);
            }
        }

        foreach (var (id, by, at) in _reviews)
        {
            if (Mismatch(AuditTargetType.SecurityReview, id, AuditAction.SecurityReviewed, by, at) is { } mismatch)
            {
                yield return Unrecorded(UnrecordedReasons.AuditMismatch, Subject.Unknown with { Change = new(Person(by), null, at, null) }, mismatch);
            }
        }

        foreach (var a in _operatorActions)
        {
            var trusted = Records(AuditTargetType.OperatorAccountAction, a.Id, AuditAction.UserSourceTrustedByOperator);
            var mismatch = Mismatch(AuditTargetType.OperatorAccountAction, a.Id, a.Kind == OperatorAccountAction.Recovered ? AuditAction.AdminRecovered : AuditAction.UserUnlockedByOperator, null, a.PerformedAt)
                ?? (a.TrustedSource is not null ? Mismatch(AuditTargetType.OperatorAccountAction, a.Id, AuditAction.UserSourceTrustedByOperator, null, a.PerformedAt)
                    : trusted.Count > 0 ? AuditDetails.UnexpectedRecord : null);
            if (mismatch is not null)
            {
                yield return Unrecorded(UnrecordedReasons.AuditMismatch, new Subject(null, a.UserId, null, null, new(null, null, a.PerformedAt, a.Reason)), mismatch);
            }
        }
    }

    // ---- 3：監査が指す行がない ----

    /// <summary>監査が指す行がないもの。同じ行を指す記録が何件あっても1件にまとめる。だれの・どの設定の行だったかは、行がないので分からない。</summary>
    private IEnumerable<SecurityDifference> FindOrphans()
    {
        var rows = new HashSet<(string, Guid)>();
        void Keep(AuditTargetType type, IEnumerable<Guid> ids) => rows.UnionWith(ids.Select(id => (type.Code, id)));
        Keep(AuditTargetType.StaffChangeRequest, _requests.Select(r => r.Id));
        Keep(AuditTargetType.UserUsageChange, _usage.SelectMany(g => g).Select(c => c.Id));
        Keep(AuditTargetType.ApprovalPolicyChange, _policy.Select(c => c.Id));
        Keep(AuditTargetType.AuthSettingChange, _auth.SelectMany(g => g).Select(c => c.Id));
        Keep(AuditTargetType.SecurityReview, _reviews.Select(r => r.Id));
        Keep(AuditTargetType.OperatorAccountAction, _operatorActions.Select(a => a.Id));
        return _succeeded.Where(r => !rows.Contains((r.TargetType, r.TargetId))).DistinctBy(r => (r.TargetType, r.TargetId))
            .Select(r => Unrecorded(UnrecordedReasons.MissingRow, Subject.Unknown with { Change = new(Person(r.Actor), null, r.OccurredAt, null) }));
    }

    // ---- 照らす ----

    private List<AuditTrailRecord> Records(AuditTargetType type, Guid id, AuditAction action) => [.. _trail[(type.Code, id, action.Code)]];

    /// <summary>
    /// その行に成功した監査の記録があり、どれも操作した人が合えば null。合わなければ細目。<paramref name="actor"/> が null なら運用者のコマンド（行為者の種類 <c>system</c>）。
    /// 取り込んだ医療機関では、取り込みより前の行に監査の記録がないのが正しいので、「ない」だけは差にしない（元の監査は記録庫にある）。
    /// </summary>
    private string? Mismatch(AuditTargetType type, Guid id, AuditAction action, UserId? actor, DateTimeOffset at)
    {
        var records = Records(type, id, action);
        if (records.Count == 0)
        {
            return at < _importedAt ? null : AuditDetails.NoRecord;
        }

        return records.All(r => actor is null ? r.ActorKind == System : r.ActorKind == "staff" && r.Actor == actor) ? null : AuditDetails.ActorMismatch;
    }

    private Subject SubjectOf(StaffRoleChange c) => new(null, _staff.GetValueOrDefault(c.StaffId)?.UserId, new(c.RolesBefore, null, null, null), new(c.RolesAfter, null, null, null), ChangeOf(c));

    private Subject SubjectOf(UserUsageChange c) => new(null, c.UserId, new(null, c.StatusBefore, null, null), new(null, c.StatusAfter, null, null), ChangeOf(c));

    private Subject SubjectOf(ApprovalPolicyChange c) => new(null, null, new(null, null, c.SelfApprovalBefore, null), new(null, null, c.SelfApprovalAfter, null), ChangeOf(c));

    private Subject SubjectOf(PermissionSettingChange c) => new(c.Key, null, SettingValue(c.OldValue), SettingValue(c.NewValue), ChangeOf(c));

    private Subject SubjectOf(StaffChangeRequest r)
    {
        var user = r.StaffId is { } id ? _staff.GetValueOrDefault(id)?.UserId : null;
        return new(r.SettingKey, user, StaffChangeService.Before(r, user is { } u ? [.. _usage[u]] : []), StaffChangeService.After(r), new(Person(r.RequestedBy), null, r.RequestedAt, r.Reason));
    }

    private static StaffChangeService.ValuesView SettingValue(string? json) => new(null, null, null, StaffChangeService.Json(json));

    private static bool SameJson(string? left, string? right) => StaffChangeService.SameJson(left, right);
}
