using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Modules.Audit;

namespace Zero.Modules.Access;

/// <summary>申請の、読むときに導く状態の符号（docs/specs/staff-administration.md 4.3）。409 の符号にも同じ名前を使う。</summary>
internal static class StaffChangeStates
{
    public const string Pending = "pending";
    public const string Expired = "expired";

    /// <summary>「前」の版番号が今と違う（前提が変わった）。</summary>
    public const string Stale = "stale";

    /// <summary>申請の後に、申請者の利用状態・職種・資格情報のどれかが一度でも変わった。</summary>
    public const string RequesterChanged = "requester_changed";

    public static bool IsKnown(string? value) => value is Pending or Expired or Stale or RequesterChanged || StaffChangeOutcomes.IsKnown(value);
}

/// <summary>申請を承認できない理由の符号（6.5 の <c>approveBlockedBy</c>）。並びは判定の順。</summary>
internal static class StaffChangeBlocks
{
    public const string Decided = "decided";
    public const string Expired = StaffChangeStates.Expired;
    public const string Stale = StaffChangeStates.Stale;
    public const string RequesterChanged = StaffChangeStates.RequesterChanged;

    /// <summary>自分の申請で、別の管理者の承認が要る（4.4）。</summary>
    public const string OwnRequest = "own_request";

    /// <summary>適用すると、使える管理者がいなくなる（4.2 の1）。</summary>
    public const string LastAdmin = "last_admin";

    /// <summary>対象の職員が無効になっている（職種の申請だけ。先に戻す）。</summary>
    public const string StaffDisabled = "staff_disabled";
}

/// <summary>ある時点の、申請の判定に使う値（申請・決定のほか、職員・利用者・兼務・設定の今の値）。ロックの後に読む。</summary>
internal sealed class StaffChangeFacts
{
    public sealed record Person(UserId Id, string LoginId, string DisplayName, string UsageStatus, int UsageRevision, int CredentialRevision);

    public required DateTimeOffset Now { get; init; }

    public required IReadOnlyDictionary<Guid, StaffChangeDecision> Decisions { get; init; }

    public required IReadOnlyDictionary<StaffId, StaffRecord> Staff { get; init; }

    public required IReadOnlyDictionary<UserId, StaffRecord> StaffOfUser { get; init; }

    public required IReadOnlyDictionary<UserId, Person> People { get; init; }

    /// <summary>対象の人の利用状態の履歴（版番号の順）。</summary>
    public required ILookup<UserId, UserUsageChange> UsageChanges { get; init; }

    public required bool SelfApproval { get; init; }

    public required int PolicyRevision { get; init; }

    public required IReadOnlyDictionary<string, long> SettingRevisions { get; init; }

    /// <summary>使える管理者（4.2）。</summary>
    public required IReadOnlySet<UserId> UsableAdmins { get; init; }

    /// <summary>数える管理者（4.2。停止した人・仮のパスワードの期限が切れた人も含む）。</summary>
    public required IReadOnlySet<UserId> CountedAdmins { get; init; }

    private static readonly string AdminName = StaffRoles.Name(StaffRole.Admin);

    private static readonly string PhysicianName = StaffRoles.Name(StaffRole.Physician);

    /// <summary>申請の状態（4.3 の表の順）。</summary>
    public string StateOf(StaffChangeRequest request)
    {
        if (Decisions.TryGetValue(request.Id, out var decision))
        {
            return decision.Outcome;
        }

        if (Now >= request.ExpiresAt)
        {
            return StaffChangeStates.Expired;
        }

        if (IsStale(request))
        {
            return StaffChangeStates.Stale;
        }

        var requester = People[request.RequestedBy];
        return requester.UsageRevision == request.RequesterUsageRevision && requester.CredentialRevision == request.RequesterCredentialRevision
               && StaffOfUser[request.RequestedBy].RolesRevision == request.RequesterRolesRevision
            ? StaffChangeStates.Pending
            : StaffChangeStates.RequesterChanged;
    }

    private bool IsStale(StaffChangeRequest request)
    {
        switch (request.Kind)
        {
            case StaffChangeKinds.Roles:
                return Staff[request.StaffId!.Value].RolesRevision != request.BaseRolesRevision;
            case StaffChangeKinds.Disable or StaffChangeKinds.Reactivate:
                // 停止と解除だけなら「変わった」にしない。無効化を申請した後に急いで止めても、申請を出し直さずに済ませる（4.3）。
                // 書き出しの取り込み（AccessPortability の ParseUsageChanges）も同じ条件で照らすので、変えるときは両方を変える。
                var staff = Staff[request.StaffId!.Value];
                return staff.RolesRevision != request.BaseRolesRevision
                       || UsageChanges[staff.UserId].Any(c => c.Revision > request.BaseUsageRevision && (c.StatusBefore == UsageStatuses.Disabled || c.StatusAfter == UsageStatuses.Disabled));
            case StaffChangeKinds.SelfApproval:
                return PolicyRevision != request.BasePolicyRevision;
            case StaffChangeKinds.PermissionSetting:
                return SettingRevisions.GetValueOrDefault(request.SettingKey!) != request.BaseSettingRevision;
            default:
                throw new InvalidOperationException("知らない種類の申請です。");
        }
    }

    /// <summary>この人が承認できない理由。承認できるなら null（4.3 の順、続けて 4.4、最後に適用した後の状態）。画面への予告と、承認の操作の両方で使う。</summary>
    public string? ApproveBlockedBy(StaffChangeRequest request, UserId viewer)
    {
        switch (StateOf(request))
        {
            case StaffChangeStates.Pending:
                break;
            case var state when StaffChangeOutcomes.IsKnown(state):
                return StaffChangeBlocks.Decided;
            case var state:
                return state;
        }

        if (request.RequestedBy == viewer && !CanApproveOwn(request))
        {
            return StaffChangeBlocks.OwnRequest;
        }

        if (RemovesAdmin(request) && !UsableAdmins.Any(u => u != Staff[request.StaffId!.Value].UserId))
        {
            return StaffChangeBlocks.LastAdmin;
        }

        if (request.Kind == StaffChangeKinds.Roles && People[Staff[request.StaffId!.Value].UserId].UsageStatus == UsageStatuses.Disabled)
        {
            return StaffChangeBlocks.StaffDisabled;
        }

        return null;
    }

    /// <summary>
    /// 申請した人が自分で承認してよいか（4.4 の表。兼務と管理者の数は今の値で見る）。守る変更は、自分のほかに「数える管理者」がいれば別の管理者だけ。
    /// 「使える管理者」で数えない：1人の管理者が、もう1人を止めたり2つ目の要素を外したりして、承認を要らなくできてしまう。
    /// </summary>
    public bool CanApproveOwn(StaffChangeRequest request) =>
        request.Kind != StaffChangeKinds.SelfApproval && CanApproveOwn(IsGuarded(request), request.RequestedBy);

    /// <summary>
    /// この人が出す変更を、自分で承認できるか（守る変更か、そうでないかの2つに分けたもの）。職員の一覧の予告（10.1 の <c>approval</c>）と、
    /// 申請の判定が同じ条件を使う。兼務を認める変更だけは、どちらでも自分では承認できない（<see cref="CanApproveOwn(StaffChangeRequest)"/>）。
    /// </summary>
    public bool CanApproveOwn(bool guarded, UserId requester) => SelfApproval && (!guarded || !CountedAdmins.Any(u => u != requester));

    /// <summary>守る変更（4.4 の1〜5）。</summary>
    private bool IsGuarded(StaffChangeRequest request)
    {
        switch (request.Kind)
        {
            case StaffChangeKinds.Roles:
                var staff = Staff[request.StaffId!.Value];
                var (before, after) = (staff.Roles, request.RequestedRoles!);
                return before.Contains(AdminName, StringComparer.Ordinal) != after.Contains(AdminName, StringComparer.Ordinal)
                       || (staff.UserId == request.RequestedBy && after.Contains(PhysicianName, StringComparer.Ordinal) && !before.Contains(PhysicianName, StringComparer.Ordinal));
            case StaffChangeKinds.Disable or StaffChangeKinds.Reactivate:
                return Staff[request.StaffId!.Value].Roles.Contains(AdminName, StringComparer.Ordinal);
            case StaffChangeKinds.SelfApproval:
                return true;
            default:
                return false;
        }
    }

    private bool RemovesAdmin(StaffChangeRequest request) => request.Kind switch
    {
        StaffChangeKinds.Roles => Staff[request.StaffId!.Value].Roles.Contains(AdminName, StringComparer.Ordinal) && !request.RequestedRoles!.Contains(AdminName, StringComparer.Ordinal),
        StaffChangeKinds.Disable => true,
        _ => false,
    };
}

/// <summary>
/// 権限の変更の申請・承認・却下・取り下げと、承認された変更の適用（#84 の実装B、docs/specs/staff-administration.md 4.3・4.4・7.2）。
/// 要求の範囲ごとに1つ。どの操作も <see cref="AdminOperationGuard"/> の順でロックを取り、ロックの後に読んだ値だけで決める。
/// 職種・無効化・無効からの戻し・兼務を認めることを適用するのは <see cref="DecideApprovalAsync"/> だけで、自分で承認できる操作もここを通す。
/// </summary>
internal sealed class StaffChangeService(AccessDbContext db, IUnitOfWork unitOfWork, AdminOperationGuard guard, TimeProvider clock, IAuditRecorder audit)
{
    public sealed record PersonView(string UserId, string DisplayName);

    /// <summary>対象・申請者。取り違えないよう、氏名・利用者ID・今の職種・今の利用状態を1つの組で返す（6.2）。</summary>
    public sealed record SubjectView(StaffId StaffId, string UserId, string DisplayName, IReadOnlyList<string> Roles, string UsageStatus);

    /// <summary>前か後の値。種類に関わる項目だけに値があり、ほかは null。</summary>
    public sealed record ValuesView(IReadOnlyList<string>? Roles, string? UsageStatus, bool? SelfApproval, JsonElement? SettingValue);

    public sealed record DecisionView(string Outcome, PersonView DecidedBy, DateTimeOffset DecidedAt, string? ApprovalKind, string? Reason);

    public sealed record UsageChangeView(string StatusAfter, DateTimeOffset ChangedAt, string ActorKind, PersonView? ChangedBy, string Reason);

    public sealed record ChangeView(
        Guid Id, string Kind, string Status, string Reason, DateTimeOffset RequestedAt, DateTimeOffset ExpiresAt, SubjectView Requester, SubjectView? Target, bool TargetIsMe,
        string? SettingKey, ValuesView Before, ValuesView After, DecisionView? Decision, UsageChangeView? TargetLastUsageChange,
        string? ApproveBlockedBy, bool CanApprove, bool CanReject, bool CanWithdraw, bool SelfApproval);

    // ---- 読む ----

    /// <summary>申請の一覧（新しい順）。<paramref name="status"/> があれば、導いた状態で絞る。</summary>
    public async Task<IResult> ListAsync(UserId viewer, string? status, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var requests = await db.StaffChangeRequests.AsNoTracking().OrderByDescending(r => r.RequestedAt).ThenByDescending(r => r.Id).ToListAsync(cancellationToken);
        var facts = await LoadFactsAsync(requests, cancellationToken);
        await unitOfWork.RollbackAsync(cancellationToken);
        var changes = requests.Where(r => status is null || facts.StateOf(r) == status).Select(r => View(r, facts, viewer)).ToList();
        return Results.Ok(new { changes, selfApproval = facts.SelfApproval });
    }

    public async Task<IResult> GetAsync(UserId viewer, Guid id, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        if (await FindAsync(id, cancellationToken) is not { } request)
        {
            return await RefuseAsync(NotFoundResults.NotFound(), cancellationToken);
        }

        var facts = await LoadFactsAsync([request], cancellationToken);
        return await RefuseAsync(Results.Ok(View(request, facts, viewer)), cancellationToken);
    }

    // ---- 申請する ----

    /// <summary>
    /// 申請を足す。自分で承認できる変更なら、同じトランザクションで承認・適用まで行う（7.2。判定と適用は、ほかの人の承認と同じ関数）。
    /// 呼ぶ側は、<see cref="AdminOperationGuard.BeginAsync"/> と <see cref="AdminOperationGuard.LockUsersAsync(UserId, UserId, CancellationToken)"/> の後に、
    /// 版番号・移り変わりの確かめを終えてから呼ぶ。<paramref name="applied"/> は、適用した後の 200 の本文を作る。
    /// </summary>
    public async Task<IResult> SubmitAsync(UserId admin, StaffChangeRequest request, Func<bool, IResult> applied, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow(); // ロックの後に読む
        var (kind, staff, setting) = (request.Kind, request.StaffId, request.SettingKey);
        var open = await db.StaffChangeRequests.AsNoTracking()
            .Where(r => r.Kind == kind && r.StaffId == staff && r.SettingKey == setting && r.ExpiresAt > now && !db.StaffChangeDecisions.Any(d => d.ChangeRequestId == r.Id))
            .ToListAsync(cancellationToken);
        var facts = await LoadFactsAsync([.. open, request], cancellationToken);
        if (open.FirstOrDefault(r => facts.StateOf(r) == StaffChangeStates.Pending) is { } pending)
        {
            // 送り直し（6.3）：同じ人の同じ中身なら前の申請を返す。理由は中身に数えない（返す申請に、残っている理由が入る）。
            var same = pending.RequestedBy == admin
                       && (pending.RequestedRoles ?? []).ToHashSet(StringComparer.Ordinal).SetEquals(request.RequestedRoles ?? [])
                       && SameJson(pending.RequestedSettingValue, request.RequestedSettingValue);
            return await RefuseAsync(same ? Accepted(pending, facts, admin) : StaffProblems.ChangePending(pending.Id), cancellationToken);
        }

        await AddAsync(admin, request, facts, now, cancellationToken);
        if (!facts.CanApproveOwn(request))
        {
            var reply = Accepted(request, facts, admin);
            await unitOfWork.CommitAsync(cancellationToken);
            return reply;
        }

        if (await DecideApprovalAsync(request, facts, admin, cancellationToken) is { } blocked)
        {
            return await RefuseAsync(StaffProblems.Blocked(blocked), cancellationToken); // 申請も残さない（呼ぶ側の確かめの後なので、通常は来ない）
        }

        var result = applied(facts.SelfApproval);
        await unitOfWork.CommitAsync(cancellationToken);
        return result;
    }

    /// <summary>申請の行を足し、監査に積む（コミットはしない）。申請した時の、申請者の3つの版番号を写す（4.3 の順4）。</summary>
    private async Task AddAsync(UserId admin, StaffChangeRequest request, StaffChangeFacts facts, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var requester = facts.People[admin];
        request.Id = Guid.CreateVersion7();
        request.RequestedBy = admin;
        request.RequestedAt = now;
        request.ExpiresAt = now + StaffChangeRequest.Lifetime;
        request.RequesterUsageRevision = requester.UsageRevision;
        request.RequesterCredentialRevision = requester.CredentialRevision;
        request.RequesterRolesRevision = facts.StaffOfUser[admin].RolesRevision;
        db.StaffChangeRequests.Add(request);
        await db.SaveChangesAsync(cancellationToken);
        Audit(AuditAction.StaffChangeRequested, admin, AuditTargetType.StaffChangeRequest, request.Id);
    }

    // ---- 登録（#84 の実装C） ----

    /// <summary>登録に添える、最初の職種の申請。承認待ちのときだけ、承認できる人（自分以外の使える管理者）の数を入れる（0 なら、承認できる人がいない）。</summary>
    public sealed record FirstRoles(ChangeView Change, int? ApproversAvailable);

    /// <summary>
    /// 登録したばかりの職員（職種なし）の、最初の職種の申請を足す。自分で承認できるなら、承認・適用まで行う（コミットは呼ぶ側）。
    /// 職員の行を保存した後に、登録と同じ時刻 <paramref name="now"/> で呼ぶ（<see cref="ReadFirstRolesAsync"/> が、その時刻で登録の申請を見分ける）。
    /// </summary>
    public async Task<FirstRoles> SubmitFirstRolesAsync(UserId admin, StaffRecord staff, string[] roles, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var request = new StaffChangeRequest { Kind = StaffChangeKinds.Roles, StaffId = staff.Id, BaseRoles = [], BaseRolesRevision = staff.RolesRevision, RequestedRoles = roles, Reason = reason };
        var facts = await LoadFactsAsync([request], cancellationToken);
        await AddAsync(admin, request, facts, now, cancellationToken);
        if (facts.CanApproveOwn(request) && await DecideApprovalAsync(request, facts, admin, cancellationToken) is { } blocked)
        {
            throw new InvalidOperationException($"登録したばかりの職員の職種を適用できません（{blocked}）。");
        }

        return await FirstRolesAsync(request, admin, cancellationToken);
    }

    /// <summary>
    /// 登録のときの申請と、その中身（送り直しの照らしと、今の状態の応答に使う）。登録と同じ時刻・同じ人の、版0からの申請で見分ける。
    /// 却下・取り下げの後に同じ時刻で出し直した申請があっても（時計が戻ったとき）、先に作ったほう（番号が作った時刻の順の UUID v7 で小さいほう）を選ぶ。
    /// </summary>
    public async Task<(StaffChangeRequest Request, FirstRoles View)> ReadFirstRolesAsync(UserId admin, StaffRecord staff, CancellationToken cancellationToken)
    {
        var request = await db.StaffChangeRequests.AsNoTracking()
            .Where(r => r.StaffId == staff.Id && r.Kind == StaffChangeKinds.Roles && r.BaseRolesRevision == 0 && r.RequestedAt == staff.CreatedAt && r.RequestedBy == staff.RegisteredBy)
            .OrderBy(r => r.Id).FirstAsync(cancellationToken);
        return (request, await FirstRolesAsync(request, admin, cancellationToken));
    }

    private async Task<FirstRoles> FirstRolesAsync(StaffChangeRequest request, UserId admin, CancellationToken cancellationToken)
    {
        var facts = await LoadFactsAsync([request], cancellationToken);
        var view = View(request, facts, admin);
        return new FirstRoles(view, view.Status == StaffChangeStates.Pending ? ApproversAvailable(facts, admin) : null);
    }

    /// <summary>この人の申請を承認できる人（自分以外の使える管理者）の数。</summary>
    internal static int ApproversAvailable(StaffChangeFacts facts, UserId admin) => facts.UsableAdmins.Count(u => u != admin);

    // ---- 決める ----

    public async Task<IResult> ApproveAsync(UserId admin, Guid id, CancellationToken cancellationToken)
    {
        var (refusal, request, facts) = await LockForDecisionAsync(admin, id, Operation.StaffApprove, StaffChangeOutcomes.Approved, cancellationToken);
        if (refusal is not null)
        {
            return refusal;
        }

        switch (await DecideApprovalAsync(request!, facts!, admin, cancellationToken))
        {
            case null:
                return await CommitViewAsync(request!, admin, cancellationToken);
            case StaffChangeBlocks.OwnRequest:
                await guard.DenyAsync(Operation.StaffApprove, admin);
                return StaffProblems.Blocked(StaffChangeBlocks.OwnRequest);
            case var blocked:
                return await RefuseAsync(StaffProblems.Blocked(blocked), cancellationToken);
        }
    }

    public async Task<IResult> RejectAsync(UserId admin, Guid id, string reason, CancellationToken cancellationToken)
    {
        var (refusal, request, facts) = await LockForDecisionAsync(admin, id, Operation.StaffApprove, StaffChangeOutcomes.Rejected, cancellationToken);
        return refusal ?? await CloseAsync(request!, facts!, admin, StaffChangeOutcomes.Rejected, reason, AuditAction.StaffChangeRejected, cancellationToken);
    }

    public async Task<IResult> WithdrawAsync(UserId admin, Guid id, CancellationToken cancellationToken)
    {
        var (refusal, request, facts) = await LockForDecisionAsync(admin, id, Operation.StaffManage, StaffChangeOutcomes.Withdrawn, cancellationToken);
        if (refusal is not null)
        {
            return refusal;
        }

        if (request!.RequestedBy != admin)
        {
            await guard.DenyAsync(Operation.StaffManage, admin);
            return StaffProblems.NotRequester();
        }

        return await CloseAsync(request, facts!, admin, StaffChangeOutcomes.Withdrawn, null, AuditAction.StaffChangeWithdrawn, cancellationToken);
    }

    /// <summary>
    /// 決定の共通の前半（7.2 の1・2）：ロック → 見えない申請 404 → 操作した人の読み直し 403 → すでに決まっているか。
    /// 同じ人の同じ決定が済んでいれば 200（送り直し。適用は1回だけ）、別の決定なら 409。
    /// </summary>
    private async Task<(IResult? Refusal, StaffChangeRequest? Request, StaffChangeFacts? Facts)> LockForDecisionAsync(
        UserId admin, Guid id, Operation operation, string outcome, CancellationToken cancellationToken)
    {
        await guard.BeginAsync(cancellationToken);
        if (await FindAsync(id, cancellationToken) is not { } request)
        {
            return (await RefuseAsync(NotFoundResults.NotFound(), cancellationToken), null, null);
        }

        var people = new List<UserId> { request.RequestedBy };
        if (request.StaffId is { } staffId)
        {
            people.Add(await db.Staff.AsNoTracking().Where(s => s.Id == staffId).Select(s => s.UserId).SingleAsync(cancellationToken));
        }

        if (!await guard.LockUsersAsync(admin, people, cancellationToken))
        {
            await guard.DenyAsync(operation, admin);
            return (StaffProblems.NotAllowed(), null, null);
        }

        var facts = await LoadFactsAsync([request], cancellationToken);
        if (facts.Decisions.TryGetValue(id, out var decided))
        {
            var reply = decided.DecidedBy == admin && decided.Outcome == outcome
                ? Results.Ok(View(request, facts, admin))
                : StaffProblems.AlreadyDecided(DecisionOf(decided, facts));
            return (await RefuseAsync(reply, cancellationToken), null, null);
        }

        return (null, request, facts);
    }

    /// <summary>却下・取り下げ。期限切れの申請には、何もできない（4.3 の順2）。</summary>
    private async Task<IResult> CloseAsync(
        StaffChangeRequest request, StaffChangeFacts facts, UserId admin, string outcome, string? reason, AuditAction action, CancellationToken cancellationToken)
    {
        if (facts.StateOf(request) == StaffChangeStates.Expired)
        {
            return await RefuseAsync(StaffProblems.Blocked(StaffChangeBlocks.Expired), cancellationToken);
        }

        db.StaffChangeDecisions.Add(new StaffChangeDecision
        {
            ChangeRequestId = request.Id, Outcome = outcome, RequestedBy = request.RequestedBy, DecidedBy = admin, DecidedAt = facts.Now, Reason = reason,
        });
        await db.SaveChangesAsync(cancellationToken);
        Audit(action, admin, AuditTargetType.StaffChangeRequest, request.Id);
        return await CommitViewAsync(request, admin, cancellationToken);
    }

    /// <summary>
    /// 承認と適用（7.2 の3〜6。コミットはしない）。承認できなければ、その理由の符号を返し、何も書かない。職種・無効化・無効からの戻し・兼務を認めることは、
    /// ここでしか適用しない：申請の種類・対象・求めた値と履歴の行が同じことを、1つの関数で守る（5.4）。
    /// </summary>
    private async Task<string?> DecideApprovalAsync(StaffChangeRequest request, StaffChangeFacts facts, UserId approver, CancellationToken cancellationToken)
    {
        if (facts.ApproveBlockedBy(request, approver) is { } blocked)
        {
            return blocked;
        }

        var approvalKind = request.RequestedBy == approver ? ApprovalKinds.Self : ApprovalKinds.OtherAdmin;
        db.StaffChangeDecisions.Add(new StaffChangeDecision
        {
            ChangeRequestId = request.Id, Outcome = StaffChangeOutcomes.Approved, RequestedBy = request.RequestedBy, DecidedBy = approver, DecidedAt = facts.Now, ApprovalKind = approvalKind,
        });
        await db.SaveChangesAsync(cancellationToken); // 履歴から決定への外部キーは EF のモデルにないので、決定を先に入れる
        Audit(AuditAction.StaffChangeApproved, approver, AuditTargetType.StaffChangeRequest, request.Id);
        switch (request.Kind)
        {
            case StaffChangeKinds.Roles:
                await ApplyRolesAsync(request, approver, approvalKind, facts.Now, cancellationToken);
                break;
            case StaffChangeKinds.Disable or StaffChangeKinds.Reactivate:
                var staff = facts.Staff[request.StaffId!.Value];
                var user = await db.Users.SingleAsync(u => u.Id == staff.UserId, cancellationToken);
                await StaffUsageService.ApplyAsync(
                    db, audit, user, request.Kind == StaffChangeKinds.Disable ? UsageStatuses.Disabled : UsageStatuses.Active, request.RequestedBy, request.Reason, facts.Now, approver,
                    approvalKind, request.Id, cancellationToken);
                break;
            case StaffChangeKinds.SelfApproval:
                await ApplyPolicyAsync(db, audit, true, request.RequestedBy, request.Reason, facts.Now, approver, approvalKind, request.Id, cancellationToken);
                break;
            case StaffChangeKinds.PermissionSetting:
                await ApplyPermissionSettingAsync(request, approver, approvalKind, facts.Now, cancellationToken);
                break;
            default:
                throw new InvalidOperationException("この種類の申請は適用できません。");
        }

        await db.SaveChangesAsync(cancellationToken);
        return null;
    }

    private async Task ApplyRolesAsync(StaffChangeRequest request, UserId approver, string approvalKind, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var staff = await db.Staff.SingleAsync(s => s.Id == request.StaffId, cancellationToken);
        db.StaffRoleChanges.Add(new StaffRoleChange
        {
            StaffId = staff.Id, ChangedBy = request.RequestedBy, ChangedAt = now, RolesBefore = StaffRoles.ToStored(StaffRoles.FromStored(staff.Roles)), RolesAfter = request.RequestedRoles!, Reason = request.Reason,
            ChangeRequestId = request.Id, ApprovedBy = approver, ApprovalKind = approvalKind,
        });
        staff.Roles = request.RequestedRoles!;
        staff.RolesRevision++;
        // 監査ログには対象の職員だけを残す。前後の職種と理由（自由記述）は access.staff_role_change に置く（NFR-016 の2、#86）。行為者は適用した人（13節）。
        audit.Record(new AuditEvent(AuditAction.StaffRolesChanged, AuditOutcome.Succeeded) { Actor = approver, Target = AuditTarget.OfStaff(staff.Id) });
    }

    /// <summary>
    /// 権限の設定の値を変える（5.9）。前の版が申請のときと同じことは、呼ぶ前の判定（<see cref="StaffChangeFacts.StateOf"/>）と、
    /// 勧告ロック（設定を変える道はすべてこのロックの後）で保たれている。監査の対象は申請（キー・値・理由は監査に入れない）。
    /// </summary>
    private async Task ApplyPermissionSettingAsync(StaffChangeRequest request, UserId approver, string approvalKind, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var key = request.SettingKey!;
        var row = await db.PermissionSettingValues.SingleOrDefaultAsync(s => s.Key == key, cancellationToken);
        var value = PermissionSettings.FromRequested(request.RequestedSettingValue!);
        var change = new PermissionSettingChange
        {
            Key = key, OldValue = row?.Value, NewValue = value, Reason = request.Reason, Revision = (row?.Revision ?? 0) + 1, ChangedBy = request.RequestedBy, ChangedAt = now,
            ChangeRequestId = request.Id, ApprovedBy = approver, ApprovalKind = approvalKind,
        };
        if (row is null)
        {
            row = new PermissionSettingRecord { Key = key };
            db.PermissionSettingValues.Add(row);
        }

        row.Value = value;
        row.Revision = change.Revision;
        row.UpdatedAt = now;
        row.UpdatedBy = request.RequestedBy;
        db.PermissionSettingChanges.Add(change);
        Audit(AuditAction.SettingsChanged, approver, AuditTargetType.StaffChangeRequest, request.Id);
    }

    /// <summary>兼務の値を変え、履歴と監査を積む（保存とコミットは呼ぶ側）。今の値と同じなら呼ばない。運用者のコマンドも同じ関数を使う。</summary>
    internal static async Task ApplyPolicyAsync(
        AccessDbContext db, IAuditRecorder audit, bool selfApproval, UserId? changedBy, string reason, DateTimeOffset now, UserId? approver, string approvalKind, Guid? requestId,
        CancellationToken cancellationToken)
    {
        var policy = await db.ApprovalPolicies.SingleOrDefaultAsync(cancellationToken);
        if (policy is null)
        {
            policy = new ApprovalPolicyRecord();
            db.ApprovalPolicies.Add(policy);
        }

        var change = new ApprovalPolicyChange
        {
            Id = Guid.CreateVersion7(), SelfApprovalBefore = policy.SelfApproval, SelfApprovalAfter = selfApproval, Revision = policy.Revision + 1,
            ActorKind = changedBy is null ? UserUsageChange.ActorOperator : UserUsageChange.ActorUser, ChangedBy = changedBy, ChangeRequestId = requestId, ApprovedBy = approver,
            ApprovalKind = approvalKind, Reason = reason, ChangedAt = now,
        };
        db.ApprovalPolicyChanges.Add(change);
        policy.SelfApproval = selfApproval;
        policy.Revision = change.Revision;
        audit.Record(new AuditEvent(AuditAction.ApprovalPolicyChanged, AuditOutcome.Succeeded)
        {
            Actor = approver ?? changedBy, Target = new AuditTarget(AuditTargetType.ApprovalPolicyChange, AuditTargetId.From(change.Id)),
        });
    }

    // ---- 値と応答 ----

    private Task<StaffChangeRequest?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.StaffChangeRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, cancellationToken);

    /// <summary>判定に使う値を読む。職員・利用者は医療機関の全員を読む（診療所の人数なので小さい）。書き込みの前は、必ずロックの後に呼ぶ。</summary>
    internal async Task<StaffChangeFacts> LoadFactsAsync(IReadOnlyCollection<StaffChangeRequest> requests, CancellationToken cancellationToken)
    {
        var ids = requests.Select(r => r.Id).Where(id => id != Guid.Empty).ToList();
        var decisions = await db.StaffChangeDecisions.AsNoTracking().Where(d => ids.Contains(d.ChangeRequestId)).ToListAsync(cancellationToken);
        var staff = await db.Staff.AsNoTracking().ToListAsync(cancellationToken);
        var people = await db.Users.AsNoTracking()
            .Select(u => new { u.Id, u.LoginId, u.DisplayName, u.UsageStatus, u.UsageRevision, u.CredentialRevision }).ToListAsync(cancellationToken);
        var targets = requests.Where(r => r.StaffId is not null).Select(r => r.StaffId!.Value).ToHashSet();
        var targetUsers = staff.Where(s => targets.Contains(s.Id)).Select(s => s.UserId).ToList();
        var usage = await db.UserUsageChanges.AsNoTracking().Where(c => targetUsers.Contains(c.UserId)).OrderBy(c => c.Revision).ToListAsync(cancellationToken);
        var policy = await db.ApprovalPolicies.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var settings = await db.PermissionSettingValues.AsNoTracking().Select(s => new { s.Key, s.Revision }).ToListAsync(cancellationToken);
        return new StaffChangeFacts
        {
            Now = clock.GetUtcNow(),
            Decisions = decisions.ToDictionary(d => d.ChangeRequestId),
            Staff = staff.ToDictionary(s => s.Id),
            StaffOfUser = staff.ToDictionary(s => s.UserId),
            People = people.ToDictionary(p => p.Id, p => new StaffChangeFacts.Person(p.Id, p.LoginId.Value, p.DisplayName, p.UsageStatus, p.UsageRevision, p.CredentialRevision)),
            UsageChanges = usage.ToLookup(c => c.UserId),
            SelfApproval = policy?.SelfApproval ?? false,
            PolicyRevision = policy?.Revision ?? 0,
            SettingRevisions = settings.ToDictionary(s => s.Key, s => s.Revision, StringComparer.Ordinal),
            UsableAdmins = await guard.UsableAdmins().Select(u => u.Id).ToHashSetAsync(cancellationToken),
            CountedAdmins = await guard.CountedAdmins().Select(u => u.Id).ToHashSetAsync(cancellationToken),
        };
    }

    private async Task<IResult> CommitViewAsync(StaffChangeRequest request, UserId admin, CancellationToken cancellationToken)
    {
        var view = View(request, await LoadFactsAsync([request], cancellationToken), admin);
        await unitOfWork.CommitAsync(cancellationToken);
        return Results.Ok(view);
    }

    private static IResult Accepted(StaffChangeRequest request, StaffChangeFacts facts, UserId admin) => Results.Json(
        new { change = View(request, facts, admin), approversAvailable = ApproversAvailable(facts, admin), selfApproval = facts.SelfApproval }, statusCode: StatusCodes.Status202Accepted);

    private static ChangeView View(StaffChangeRequest request, StaffChangeFacts facts, UserId viewer)
    {
        var state = facts.StateOf(request);
        var blocked = facts.ApproveBlockedBy(request, viewer);
        var open = state is StaffChangeStates.Pending or StaffChangeStates.Stale or StaffChangeStates.RequesterChanged;
        var target = request.StaffId is { } id ? facts.Staff[id] : null;
        var usage = target is null ? [] : facts.UsageChanges[target.UserId].ToList();
        var last = usage.LastOrDefault();
        return new ChangeView(
            request.Id, request.Kind, state, request.Reason, request.RequestedAt, request.ExpiresAt, Subject(facts.StaffOfUser[request.RequestedBy], facts),
            target is null ? null : Subject(target, facts), target?.UserId == viewer, request.SettingKey, Before(request, usage), After(request),
            facts.Decisions.TryGetValue(request.Id, out var decision) ? DecisionOf(decision, facts) : null,
            last is null ? null : new UsageChangeView(last.StatusAfter, last.ChangedAt, last.ActorKind, last.ChangedBy is { } by ? Person(by, facts) : null, last.Reason),
            blocked, blocked is null, open, open && request.RequestedBy == viewer, facts.SelfApproval);
    }

    internal static ValuesView Before(StaffChangeRequest request, IReadOnlyList<UserUsageChange> usage) => request.Kind switch
    {
        StaffChangeKinds.Roles => new ValuesView(request.BaseRoles, null, null, null),
        // 申請したときの利用状態は、版番号の指す履歴の「後」（版0は、初めの「有効」）。
        StaffChangeKinds.Disable or StaffChangeKinds.Reactivate =>
            new ValuesView(request.BaseRoles, usage.FirstOrDefault(c => c.Revision == request.BaseUsageRevision)?.StatusAfter ?? UsageStatuses.Active, null, null),
        StaffChangeKinds.SelfApproval => new ValuesView(null, null, false, null),
        _ => new ValuesView(null, null, null, Json(request.BaseSettingValue)),
    };

    internal static ValuesView After(StaffChangeRequest request) => request.Kind switch
    {
        StaffChangeKinds.Roles => new ValuesView(request.RequestedRoles, null, null, null),
        StaffChangeKinds.Disable => new ValuesView(request.BaseRoles, UsageStatuses.Disabled, null, null),
        StaffChangeKinds.Reactivate => new ValuesView(request.BaseRoles, UsageStatuses.Active, null, null),
        StaffChangeKinds.SelfApproval => new ValuesView(null, null, true, null),
        _ => new ValuesView(null, null, null, Json(request.RequestedSettingValue)),
    };

    /// <summary>同じ値か。DB の jsonb は空白などをそろえて返すので、文字でなく値で比べる。</summary>
    internal static bool SameJson(string? left, string? right) =>
        left is null || right is null ? left == right : JsonElement.DeepEquals(Json(left)!.Value, Json(right)!.Value);

    internal static JsonElement? Json(string? value)
    {
        if (value is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(value);
        return document.RootElement.Clone();
    }

    private static SubjectView Subject(StaffRecord staff, StaffChangeFacts facts)
    {
        var person = facts.People[staff.UserId];
        return new SubjectView(staff.Id, person.LoginId, person.DisplayName, staff.Roles, person.UsageStatus);
    }

    internal static PersonView Person(UserId id, StaffChangeFacts facts) => new(facts.People[id].LoginId, facts.People[id].DisplayName);

    internal static DecisionView DecisionOf(StaffChangeDecision decision, StaffChangeFacts facts) =>
        new(decision.Outcome, Person(decision.DecidedBy, facts), decision.DecidedAt, decision.ApprovalKind, decision.Reason);

    private void Audit(AuditAction action, UserId actor, AuditTargetType type, Guid id) =>
        audit.Record(new AuditEvent(action, AuditOutcome.Succeeded) { Actor = actor, Target = new AuditTarget(type, AuditTargetId.From(id)) });

    private async Task<IResult> RefuseAsync(IResult reply, CancellationToken cancellationToken)
    {
        await unitOfWork.RollbackAsync(cancellationToken);
        return reply;
    }
}
