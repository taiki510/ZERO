using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Modules.Audit;

namespace Zero.Modules.Access;

/// <summary>
/// 職員の利用状態の API（#84、docs/specs/staff-administration.md 4.1・6.2〜6.4）。利用停止・解除・（管理者でない人の）無効化は即時、
/// 管理者の職種がある人の無効化と、無効からの戻しは申請になる（<see cref="StaffChangeService"/>）。
/// </summary>
internal static class StaffUsageEndpoints
{
    public static async Task<IResult> ChangeAsync(string staffId, JsonElement body, HttpContext context, StaffUsageService service, CancellationToken cancellationToken)
    {
        if (!StaffId.TryParse(staffId, out var id))
        {
            return InvalidStaffId();
        }

        if (!TryReadBody(body, out var status, out var reason, out var revision, out var errors))
        {
            return Results.ValidationProblem(errors);
        }

        return await service.ChangeAsync(SessionClaims.Read(context.User)!.Value.User, id, status, reason, revision, cancellationToken);
    }

    public static async Task<IResult> HistoryAsync(string staffId, StaffUsageService service, CancellationToken cancellationToken)
    {
        if (!StaffId.TryParse(staffId, out var id))
        {
            return InvalidStaffId();
        }

        var history = await service.HistoryAsync(id, cancellationToken);
        return history is null ? NotFoundResults.NotFound() : Results.Ok(new { changes = history });
    }

    private static IResult InvalidStaffId() =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["staffId"] = ["職員IDの形式が正しくありません。"] });

    /// <summary>本文 <c>{ "status": "suspended", "reason": "…", "usageRevision": 0 }</c>。3つとも必須。理由は1〜500文字。</summary>
    private static bool TryReadBody(JsonElement body, out string status, out string reason, out int revision, out Dictionary<string, string[]> errors)
    {
        status = string.Empty;
        reason = string.Empty;
        revision = 0;
        errors = RequestBody.Check(body, "{ status, reason, usageRevision }", "status", "reason", "usageRevision");
        if (RequestBody.Property(body, "status") is { } s && RequestBody.TextOf(s) is { } name && UsageStatuses.IsKnown(name))
        {
            status = name;
        }
        else
        {
            errors["status"] = [$"利用状態は {UsageStatuses.Active}・{UsageStatuses.Suspended}・{UsageStatuses.Disabled} のどれかで指定してください。"];
        }

        if (!StaffEndpoints.TryReadReason(body, out reason))
        {
            errors["reason"] = [StaffEndpoints.ReasonError];
        }

        if (!RequestBody.TryReadRevision(body, "usageRevision", out revision))
        {
            errors["usageRevision"] = ["いま見えている利用状態の版番号を、0以上の整数で指定してください。"];
        }

        return errors.Count == 0;
    }
}

/// <summary>利用状態の変更と履歴（要求の範囲ごとに1つ。作業の単位の1本の接続とトランザクションを使う）。</summary>
internal sealed class StaffUsageService(AccessDbContext db, IUnitOfWork unitOfWork, AdminOperationGuard guard, StaffChangeService changes, TimeProvider clock, IAuditRecorder audit)
{
    /// <summary>
    /// 履歴の1行。行為者は、管理者なら氏名と利用者ID、運用者のコマンドなら null（<see cref="ActorKind"/> が operator）。承認者は、承認を経た変更だけ。
    /// </summary>
    public sealed record HistoryEntry(
        int UsageRevision, string StatusBefore, string StatusAfter, DateTimeOffset ChangedAt, string Reason,
        string ActorKind, HistoryPerson? ChangedBy, string ApprovalKind, HistoryPerson? ApprovedBy);

    public sealed record HistoryPerson(string UserId, string DisplayName);

    /// <summary>
    /// 利用状態を変える。判定の順は 6.4：形（口で済み）→ 見えない職員 404 → 操作した人の読み直し 403 → 自分 → 版番号 → 移り変わり → 管理者の数え方。
    /// 変更・履歴の行・その人のセッションの終わり・監査は、1つのトランザクションで残す（16節）。
    /// </summary>
    public async Task<IResult> ChangeAsync(UserId admin, StaffId target, string status, string reason, int revision, CancellationToken cancellationToken)
    {
        await guard.BeginAsync(cancellationToken);
        var staff = await db.Staff.AsNoTracking().SingleOrDefaultAsync(s => s.Id == target, cancellationToken);
        if (staff is null)
        {
            return await RefuseAsync(NotFoundResults.NotFound(), cancellationToken);
        }

        if (!await guard.LockUsersAsync(admin, staff.UserId, cancellationToken))
        {
            await guard.DenyAsync(Operation.StaffManage, admin);
            return StaffProblems.NotAllowed();
        }

        var user = await db.Users.SingleAsync(u => u.Id == staff.UserId, cancellationToken);
        var isAdmin = staff.Roles.Contains(StaffRoles.Name(StaffRole.Admin), StringComparer.Ordinal);
        if (user.Id == admin && status == UsageStatuses.Suspended)
        {
            return await RefuseAsync(StaffProblems.SelfTarget("自分を利用停止にはできません。別の管理者が行ってください。"), cancellationToken);
        }

        if (user.UsageRevision != revision)
        {
            // 応答が届かずに送り直したとき（6.3）：今の状態が求めた状態で、最後に変えたのが自分なら、前の操作が通っている。記録は足さない。
            var resent = user.UsageStatus == status
                         && await db.UserUsageChanges.AsNoTracking().AnyAsync(c => c.UserId == user.Id && c.Revision == user.UsageRevision && c.ChangedBy == admin, cancellationToken);
            return await RefuseAsync(resent ? Current(user) : StaffProblems.RevisionMismatch(user.UsageStatus, user.UsageRevision), cancellationToken);
        }

        if (user.UsageStatus == status)
        {
            return await RefuseAsync(Current(user), cancellationToken); // 今の版で同じ状態を求めた：変えることがない。記録も足さない
        }

        if (user.UsageStatus == UsageStatuses.Disabled)
        {
            // 無効からは、有効に戻すことだけができる（申請と承認。無効→停止は作らない。4.1）。
            return status == UsageStatuses.Active
                ? await SubmitAsync(StaffChangeKinds.Reactivate)
                : await RefuseAsync(StaffProblems.UserDisabled(), cancellationToken);
        }

        if (status == UsageStatuses.Disabled && !isAdmin && user.UsageStatus == UsageStatuses.Active)
        {
            return await RefuseAsync(StaffProblems.SuspendFirst(), cancellationToken);
        }

        if (status != UsageStatuses.Active && !await guard.AnotherUsableAdminExistsAsync(user.Id, cancellationToken))
        {
            return await RefuseAsync(StaffProblems.LastAdmin("使える管理者がいなくなるため、この人を止めることはできません。"), cancellationToken);
        }

        if (status == UsageStatuses.Disabled && isAdmin)
        {
            return await SubmitAsync(StaffChangeKinds.Disable); // 守る変更（4.4 の3）。急ぐときは利用停止にする
        }

        await ApplyAsync(db, audit, user, status, admin, reason, clock.GetUtcNow(), approver: null, UserUsageChange.ApprovalNotRequired, requestId: null, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
        return Current(user);

        Task<IResult> SubmitAsync(string kind) => changes.SubmitAsync(
            admin,
            new StaffChangeRequest
            {
                Kind = kind, StaffId = staff.Id, BaseRoles = StaffRoles.ToStored(StaffRoles.FromStored(staff.Roles)), BaseRolesRevision = staff.RolesRevision,
                BaseUsageRevision = user.UsageRevision, Reason = reason,
            },
            selfApproval => Results.Ok(new { usageStatus = user.UsageStatus, usageRevision = user.UsageRevision, selfApproval }),
            cancellationToken);
    }

    /// <summary>
    /// 利用状態を変え、履歴・セッションの終わり・監査を積む（保存とコミットは呼ぶ側）。1人で行う変更と、承認された申請（<see cref="StaffChangeService"/>）と、
    /// 運用者のコマンド（<see cref="StaffAccountOperator"/>。<paramref name="changedBy"/> は null）のすべてがここを通る。<paramref name="now"/> はロックの後に読んだ時刻（履歴の順と時刻の順をそろえる。7.1）。
    /// </summary>
    internal static async Task ApplyAsync(
        AccessDbContext db, IAuditRecorder audit, UserAccount user, string status, UserId? changedBy, string reason, DateTimeOffset now, UserId? approver, string approvalKind, Guid? requestId,
        CancellationToken cancellationToken)
    {
        var change = new UserUsageChange
        {
            Id = Guid.CreateVersion7(), UserId = user.Id, Revision = user.UsageRevision + 1, StatusBefore = user.UsageStatus, StatusAfter = status,
            ActorKind = changedBy is null ? UserUsageChange.ActorOperator : UserUsageChange.ActorUser, ChangedBy = changedBy, ApprovalKind = approvalKind, ChangeRequestId = requestId, ApprovedBy = approver, Reason = reason, ChangedAt = now,
        };
        db.UserUsageChanges.Add(change);
        user.UsageStatus = status;
        user.UsageRevision = change.Revision;
        if (status != UsageStatuses.Active)
        {
            // 利用者の行をロックした後に一覧する（ログインも同じ行をロックしてからセッションを作る。7.3、#148 と同じ形）。
            foreach (var session in await db.Sessions.Where(s => s.UserId == user.Id && s.EndedAt == null).ToListAsync(cancellationToken))
            {
                session.EndedAt = now;
                session.EndReason = AuthService.UsageStoppedReason;
            }
        }

        // 監査ログには変更の行だけを残す。前後の状態と理由（自由記述）は access.user_usage_change に置く（13節）。書けなければ変更も残らない。
        audit.Record(new AuditEvent(ActionOf(change), AuditOutcome.Succeeded)
        {
            Actor = approver ?? changedBy, Target = new AuditTarget(AuditTargetType.UserUsageChange, AuditTargetId.From(change.Id)), // 行為者は適用した人
        });
    }

    /// <summary>利用状態の変更の履歴（新しい順）。職員が見えなければ null。</summary>
    public async Task<IReadOnlyList<HistoryEntry>?> HistoryAsync(StaffId target, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var staff = await db.Staff.AsNoTracking().SingleOrDefaultAsync(s => s.Id == target, cancellationToken);
        if (staff is null)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return null;
        }

        var rows = await db.UserUsageChanges.AsNoTracking().Where(c => c.UserId == staff.UserId).OrderByDescending(c => c.Revision).ToListAsync(cancellationToken);
        var ids = rows.SelectMany(r => new[] { r.ChangedBy, r.ApprovedBy }).OfType<UserId>().Distinct().ToList();
        var people = (await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).Select(u => new { u.Id, u.LoginId, u.DisplayName }).ToListAsync(cancellationToken))
            .ToDictionary(u => u.Id, u => new HistoryPerson(u.LoginId.Value, u.DisplayName));
        await unitOfWork.RollbackAsync(cancellationToken);
        HistoryPerson? Person(UserId? id) => id is { } value ? people[value] : null;
        return rows.Select(r => new HistoryEntry(
            r.Revision, r.StatusBefore, r.StatusAfter, r.ChangedAt, r.Reason, r.ActorKind, Person(r.ChangedBy), r.ApprovalKind, Person(r.ApprovedBy))).ToList();
    }

    private static IResult Current(UserAccount user) => Results.Ok(new { usageStatus = user.UsageStatus, usageRevision = user.UsageRevision });

    internal static AuditAction ActionOf(UserUsageChange change) => change.StatusAfter switch
    {
        UsageStatuses.Suspended => AuditAction.StaffSuspended,
        UsageStatuses.Disabled => AuditAction.StaffDisabled,
        _ => change.StatusBefore == UsageStatuses.Disabled ? AuditAction.StaffReactivated : AuditAction.StaffResumed,
    };

    private async Task<IResult> RefuseAsync(IResult reply, CancellationToken cancellationToken)
    {
        await unitOfWork.RollbackAsync(cancellationToken);
        return reply;
    }
}
