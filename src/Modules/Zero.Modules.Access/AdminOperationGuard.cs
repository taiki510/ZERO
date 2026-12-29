using System.Linq.Expressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;

namespace Zero.Modules.Access;

/// <summary>
/// 管理者が職員・利用者を変える操作（職種、利用状態、資格情報）の入り口の決まり（docs/specs/staff-administration.md 7.1）。
/// どの操作も同じ順でロックを取り、ロックの後に「操作した人が今も使える管理者で、その要求のセッションが終わっていないか」を読み直す。
/// <list type="number">
/// <item><see cref="BeginAsync"/>：医療機関ごとの勧告ロック（<see cref="LockTenantSql"/>）。2人以上の利用者の行に触るのは、これを取った処理だけ。</item>
/// <item><see cref="LockUsersAsync"/>：対象と操作した人の利用者の行を ID の順に FOR NO KEY UPDATE。続けて操作した人を読み直す。</item>
/// <item>セッション → 監査の連鎖（コミットの直前）。</item>
/// </list>
/// ログインと本人のパスワードの変更は、本人の1行だけに触るので、2から入ってよい。
/// </summary>
internal sealed class AdminOperationGuard(
    AccessDbContext db, IUnitOfWork unitOfWork, ITenantContext tenantContext, ICurrentUser currentUser, IAuthorizationDenialLog denials, IAuditRecorder audit,
    TimeProvider clock)
{
    /// <summary>医療機関ごとの勧告ロック（職種の変更が前から使っている鍵）。運用者の処理（<see cref="AccessOperator"/>）も同じ文で取る。</summary>
    internal const string LockTenantSql = "SELECT pg_advisory_xact_lock(hashtextextended('access.staff.roles:' || @tenant, 0))";

    private const string LockUsersSql = "SELECT id FROM access.user_account WHERE id = ANY(@ids) ORDER BY id FOR NO KEY UPDATE";

    /// <summary>
    /// 拒否の記録は要求の取り消し（接続の切断）と切り離す（<see cref="OperationDenialRecorder"/> と同じ。切断で記録を避けられないように）。
    /// </summary>
    private static readonly TimeSpan DenialTimeout = TimeSpan.FromSeconds(10);

    /// <summary>作業の単位を始め、医療機関ごとの勧告ロックを取る（7.1 の1）。</summary>
    public async Task BeginAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        await LockTenantAsync(unitOfWork, tenantContext.Required, cancellationToken);
    }

    internal static async Task LockTenantAsync(IUnitOfWork unitOfWork, TenantId tenant, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(LockTenantSql, (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
        command.Parameters.AddWithValue("tenant", tenant.Value.ToString());
        await command.ExecuteScalarAsync(cancellationToken);
    }

    /// <summary>
    /// 利用者を作る・再発行するときだけの勧告ロック（7.1 の2）。<see cref="LockTenantAsync"/> の後に取る。登録の口と、運用者の処理
    /// （<see cref="AccessOperator"/>）が同じ関数で取るので、同じ利用者IDの確かめと作成は1つずつになる。
    /// </summary>
    internal static async Task LockNewUsersAsync(IUnitOfWork unitOfWork, TenantId tenant, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended('access.user_account:' || @tenant, 0))", (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
        command.Parameters.AddWithValue("tenant", tenant.Value.ToString());
        await command.ExecuteScalarAsync(cancellationToken);
    }

    /// <summary>
    /// 対象と操作した人の利用者の行をロックし（7.1 の3）、操作した人が今も使える管理者で、この要求のセッションが終わっていなければ true。
    /// false なら、呼ぶ側は <see cref="DenyAsync"/> で拒否を記録して 403 を返す。待っている間に自分が止められた・職種や鍵を失った・
    /// セッションを終えられた要求を、ここで止める（2人の管理者が互いを同時に操作しても、使える管理者が1人は残る）。
    /// </summary>
    public Task<bool> LockUsersAsync(UserId actor, UserId target, CancellationToken cancellationToken) => LockUsersAsync(actor, [target], cancellationToken);

    /// <summary>操作した人のほかに2人以上（対象と申請者）をロックするとき。ロックはまとめて、ID の順に取る。</summary>
    public async Task<bool> LockUsersAsync(UserId actor, IReadOnlyCollection<UserId> others, CancellationToken cancellationToken)
    {
        await LockUserRowsAsync(unitOfWork, [.. others, actor], cancellationToken);
        return currentUser.UserId == actor && currentUser.SessionId is { } session
            && await db.Sessions.AsNoTracking().AnyAsync(s => s.Id == session && s.UserId == actor && s.EndedAt == null, cancellationToken)
            && await UsableAdmins().AnyAsync(u => u.Id == actor, cancellationToken);
    }

    /// <summary>利用者の行を ID の順にロックする（7.1 の3）。<see cref="LockTenantAsync"/> の後に呼ぶ。運用者のコマンド（<see cref="StaffAccountOperator"/>）も同じ関数で取る。</summary>
    internal static async Task LockUserRowsAsync(IUnitOfWork unitOfWork, IReadOnlyCollection<UserId> users, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(LockUsersSql, (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
        command.Parameters.AddWithValue("ids", users.Select(u => u.Value).Distinct().ToArray());
        await command.ExecuteScalarAsync(cancellationToken);
    }

    /// <summary>
    /// 「使える管理者」（4.2）：管理者の職種があり、利用状態が有効で、資格情報がそろっている利用者。仮のパスワードの期限が切れた人は、
    /// ログインできず、ほかの管理者の再設定なしには戻れないので数えない（HZ-804）。
    /// </summary>
    public IQueryable<UserAccount> UsableAdmins() => UsableAdmins(db, clock.GetUtcNow());

    /// <inheritdoc cref="UsableAdmins()"/>
    internal static IQueryable<UserAccount> UsableAdmins(AccessDbContext db, DateTimeOffset now) =>
        CountedAdmins(db).Where(CanLogIn(now));

    /// <summary>
    /// 今ログインできる利用者：利用状態が有効で、資格情報がそろい、仮のパスワードの期限が切れていない。使える管理者（4.2）と、検査結果の確認者
    /// （15節。<see cref="StaffDirectory"/>）が同じ条件を使う。失敗によるロックの間の人は「できる」に数える（時間がたてば戻る。だれかの打ち間違いで、
    /// 管理者の数や確認者が変わらないように）。
    /// </summary>
    internal static Expression<Func<UserAccount, bool>> CanLogIn(DateTimeOffset now) => u =>
        u.UsageStatus == UsageStatuses.Active && u.CredentialStatus == CredentialStatuses.Active && u.PasswordHash != null && u.SecondFactorSecret != null
        && (u.TemporaryUntil == null || u.TemporaryUntil > now);

    /// <summary>
    /// 「数える管理者」（4.2）：管理者の職種があり、無効でも未発行でもない利用者。停止した人、仮のパスワードの期限が切れた人、再発行を待つ人（取り込んだ人）も数える：
    /// 数えないと、1人の管理者がほかの管理者を止める・再設定するだけで「自分しかいない」ことにできてしまう。未発行の人（登録したが、まだ一度も
    /// 資格情報がそろっていない）は数えない：数えると、唯一の管理者が、2人目自身を「別の管理者」とされて、2人目に資格情報を渡せない。未発行に戻る道はない。
    /// </summary>
    public IQueryable<UserAccount> CountedAdmins() => CountedAdmins(db);

    /// <inheritdoc cref="CountedAdmins()"/>
    internal static IQueryable<UserAccount> CountedAdmins(AccessDbContext db)
    {
        var admin = StaffRoles.Name(StaffRole.Admin);
        return db.Users.AsNoTracking().Where(u => u.UsageStatus != UsageStatuses.Disabled && u.CredentialStatus != CredentialStatuses.NotIssued && db.Staff.Any(s => s.UserId == u.Id && s.Roles.Contains(admin)));
    }

    /// <summary>この人のほかに、使える管理者がいるか（不変条件1：止める・無効にする・管理者の職種を外す前に確かめる）。</summary>
    public Task<bool> AnotherUsableAdminExistsAsync(UserId user, CancellationToken cancellationToken) =>
        UsableAdmins().AnyAsync(u => u.Id != user, cancellationToken);

    /// <summary>
    /// この人のほかに、「数える管理者」がいるか（再設定と2つ目の要素の登録の両方を、1人の管理者が行うのを止める。8節）。
    /// </summary>
    public Task<bool> AnotherCountedAdminExistsAsync(UserId user, CancellationToken cancellationToken) =>
        CountedAdmins().AnyAsync(u => u.Id != user, cancellationToken);

    /// <summary>
    /// ここまでの作業を取り消し、拒否を記録する（口の認可の外で断るとき。REQ-701 の5）。access.authorization_denial の行と監査ログの行を、
    /// 口の認可の拒否（<see cref="OperationDenialRecorder"/>）と同じ形で、1つのトランザクションで書く。書けなければ例外になり、操作は残らない。
    /// </summary>
    public async Task DenyAsync(Operation operation, UserId actor)
    {
        using var timeout = new CancellationTokenSource(DenialTimeout);
        await unitOfWork.RollbackAsync(timeout.Token);
        db.ChangeTracker.Clear();
        await denials.RecordAsync(operation.Id, timeout.Token);
        audit.Record(new AuditEvent(AuditAction.AuthorizationDenied, AuditOutcome.Denied) { Actor = actor });
        await unitOfWork.CommitAsync(timeout.Token);
    }
}

/// <summary>職員の管理の失敗の応答（docs/specs/staff-administration.md 6.4）。画面が場合を分けられるよう、type の末尾に符号を付ける。</summary>
internal static class StaffProblems
{
    /// <summary>ロックの後に見ると、操作した人がもう使える管理者でないか、その要求のセッションが終わっていた。</summary>
    public static IResult NotAllowed() => Problem(StatusCodes.Status403Forbidden, "not-allowed", "この操作はできません。ほかの管理者があなたの権限かログインを変えた可能性があります。ログインし直して確かめてください。");

    public static IResult SelfTarget(string title) => Problem(StatusCodes.Status409Conflict, "self-target", title);

    public static IResult UserDisabled() => Problem(StatusCodes.Status409Conflict, "user-disabled", "この利用者は無効です。この操作はできません。");

    public static IResult SuspendFirst() => Problem(StatusCodes.Status409Conflict, "suspend-first", "有効な利用者をそのまま無効にはできません。先に利用停止にしてください。");

    public static IResult LastAdmin(string title) => Problem(StatusCodes.Status409Conflict, "last-admin", title);

    public static IResult NeedsAnotherAdmin(string title) => Problem(StatusCodes.Status409Conflict, "needs-another-admin", title);

    public static IResult RevisionMismatch(string usageStatus, int usageRevision) => Problem(
        StatusCodes.Status409Conflict, "revision-mismatch", "ほかの操作で利用状態が変わっています。今の状態を確かめてから、やり直してください。",
        ("usageStatus", usageStatus), ("usageRevision", usageRevision));

    public static IResult RolesRevisionMismatch(IReadOnlyList<string> roles, int rolesRevision) => Problem(
        StatusCodes.Status409Conflict, "revision-mismatch", "ほかの操作で職種が変わっています。今の職種を確かめてから、やり直してください。",
        ("roles", roles), ("rolesRevision", rolesRevision));

    public static IResult PolicyRevisionMismatch(bool selfApproval, int revision) => Problem(
        StatusCodes.Status409Conflict, "revision-mismatch", "ほかの操作でこの設定が変わっています。今の値を確かめてから、やり直してください。",
        ("selfApproval", selfApproval), ("revision", revision));

    public static IResult StaffDisabled() => Problem(StatusCodes.Status409Conflict, "staff-disabled", "この職員は無効です。先に有効に戻してから、職種を変えてください。");

    public static IResult ChangePending(Guid changeId) => Problem(
        StatusCodes.Status409Conflict, "change-pending", "同じ対象への別の申請が、承認を待っています。その申請を確かめてください。", ("changeId", changeId));

    /// <summary>登録：同じ要求の番号が、違う中身か違う人の登録で使われている（6.3）。</summary>
    public static IResult RequestIdReused() => Problem(
        StatusCodes.Status409Conflict, "request-id-reused", "この送信の番号は、別の内容の登録で使われています。職員の一覧で登録の結果を確かめてから、入力し直してください。");

    public static IResult LoginIdTaken() => Problem(
        StatusCodes.Status409Conflict, "login-id-taken", "この利用者IDは、すでに使われています（無効にした職員の利用者IDも使えません）。別の利用者IDを入力してください。");

    public static IResult NotRequester() => Problem(StatusCodes.Status403Forbidden, "not-requester", "申請を取り下げられるのは、申請した人だけです。");

    public static IResult AlreadyDecided(StaffChangeService.DecisionView decision) => Problem(
        StatusCodes.Status409Conflict, "already-decided", "この申請は、すでに決まっています。", ("decision", decision));

    /// <summary>安全設定の差の一覧：画面が見た写しと、今の値が違う（11.2）。</summary>
    public static IResult SnapshotChanged() => Problem(
        StatusCodes.Status409Conflict, "snapshot-changed", "一覧を開いた後に、設定か職種が変わっています。読み直して、差を確かめてください。");

    /// <summary>申請を承認できない理由（<see cref="StaffChangeBlocks"/>）の応答。申請の状態は、状態の名前をそのまま符号にする（6.4）。</summary>
    public static IResult Blocked(string block) => block switch
    {
        StaffChangeBlocks.OwnRequest => NeedsAnotherAdmin("自分の申請です。別の管理者の承認が要ります。"),
        StaffChangeBlocks.LastAdmin => LastAdmin("適用すると、使える管理者がいなくなるため、承認できません。"),
        StaffChangeBlocks.StaffDisabled => StaffDisabled(),
        StaffChangeBlocks.Expired => Problem(StatusCodes.Status409Conflict, block, "申請から7日が過ぎています。要るなら、申請し直してください。"),
        StaffChangeBlocks.Stale => Problem(StatusCodes.Status409Conflict, block, "申請の後に、対象の職種・利用状態・設定のどれかが変わっています。取り下げるか却下して、要るなら申請し直してください。"),
        StaffChangeBlocks.RequesterChanged => Problem(
            StatusCodes.Status409Conflict, block, "申請の後に、申請した人の職種・利用状態・ログインに使うものが変わっています。取り下げるか却下して、要るなら申請し直してください。"),
        _ => throw new ArgumentOutOfRangeException(nameof(block), block, null),
    };

    private static IResult Problem(int status, string code, string title, params (string Name, object Value)[] extensions)
    {
        var body = new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "urn:zero:problem:" + code, ["title"] = title, ["status"] = status };
        foreach (var (name, value) in extensions)
        {
            body[name] = value;
        }

        return Results.Json(body, contentType: "application/problem+json", statusCode: status);
    }
}
