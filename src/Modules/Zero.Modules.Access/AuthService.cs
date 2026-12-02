using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;
using Zero.Modules.Tenancy;

namespace Zero.Modules.Access;

/// <summary>セッションの状態（業務画面に進めるか）。Cookie の認証情報に、検証のたびに足す。</summary>
internal enum SessionState
{
    Active,
    Locked,
    PasswordChangeRequired,
}

/// <summary>検証を通ったセッション。職種（<paramref name="Roles"/>）は要求ごとに DB から読む（変更が次の要求から効く。REQ-701 の3）。</summary>
internal sealed record ValidatedSession(SessionState State, LoginId LoginId, string DisplayName, StaffId? Staff, IReadOnlySet<StaffRole> Roles, TimeSpan IdleLockAfter);

/// <summary>ログインの結果。失敗の理由は外に出さない（応答はどの失敗も同じ。tenant-isolation.md 3.3節の3）。</summary>
internal abstract record LoginOutcome
{
    public sealed record Failed : LoginOutcome;

    public sealed record Succeeded(TenantId Tenant, string TenantCode, UserId User, Guid Session, SessionKind Kind, LoginId LoginId, string DisplayName, StaffId? Staff, IReadOnlySet<StaffRole> Roles, TimeSpan IdleLockAfter) : LoginOutcome;
}

/// <summary>
/// 認証の処理（docs/specs/authentication.md）。要求の範囲ごとに1つ。DB は作業の単位（Kernel）の1本の接続とトランザクションだけを使う。
/// ログに出すのは出来事の種類と医療機関ID・利用者の内部IDだけで、パスワード・コード・打たれた利用者IDを出さない（NFR-004 の2）。
/// </summary>
internal sealed partial class AuthService(
    AccessDbContext db,
    IUnitOfWork unitOfWork,
    ITenantContext tenantContext,
    ITenantDirectory tenantDirectory,
    TimeProvider clock,
    IAuditRecorder audit,
    ILogger<AuthService> logger)
{
    private const string LockUserSql = "SELECT 1 FROM access.user_account WHERE id = @id FOR UPDATE";

    // ---- セッションの検証（要求ごと。認証の後のミドルウェアが、別の範囲で呼ぶ） ----

    /// <summary>
    /// Cookie が指すセッションを確かめる。失効・終了・医療機関の無効・利用者の不一致なら null。
    /// <paramref name="touch"/> が true（業務のAPIの要求）で、ロック中でなく業務画面に進めるセッションなら、無操作の時刻を進める。
    /// </summary>
    public async Task<ValidatedSession?> ValidateAsync(TenantId tenant, Guid sessionId, UserId userId, bool touch, string? clientAddress, CancellationToken cancellationToken)
    {
        await tenantContext.SetAsync(tenant, cancellationToken);
        await unitOfWork.BeginAsync(cancellationToken);

        var session = await db.Sessions.SingleOrDefaultAsync(s => s.Id == sessionId, cancellationToken);
        if (session is null || session.UserId != userId || session.EndedAt is not null)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return null;
        }

        var now = clock.GetUtcNow();
        var policy = await AuthPolicy.ReadAsync(db, cancellationToken);
        string? endReason = null;
        if (!await tenantDirectory.IsActiveAsync(tenant, cancellationToken))
        {
            endReason = "tenant_inactive"; // tenant-isolation.md 3.1節の4
        }
        else if (now - session.LastActivityAt >= policy.IdleLockAfter)
        {
            endReason = "idle"; // NFR-012 の2：画面の時計がなくてもサーバーが失効させる
        }
        else if (now - session.CreatedAt >= AuthPolicy.AbsoluteSessionLifetime)
        {
            endReason = "absolute";
        }

        if (endReason is not null)
        {
            End(session, endReason, now);
            Record("session.expired", now, clientAddress, subject: session.UserId, session: session.Id);
            Audit(AuditAction.SessionExpired, session.UserId);
            await SaveAndCommitAsync(cancellationToken);
            return null;
        }

        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == session.UserId, cancellationToken);
        var state = session.LockedAt is not null ? SessionState.Locked
            : session.Kind == SessionKind.PasswordChange ? SessionState.PasswordChangeRequired
            : SessionState.Active;
        if (touch && state == SessionState.Active)
        {
            session.LastActivityAt = now;
        }

        var (staff, roles) = await StaffOfAsync(user.Id, cancellationToken);
        await SaveAndCommitAsync(cancellationToken);
        return new ValidatedSession(state, user.LoginId, user.DisplayName, staff, roles, policy.IdleLockAfter);
    }

    /// <summary>セッションを終える（ログインの入口で置き換える前のもの）。すでに終わっていれば何もしない。</summary>
    public async Task EndAsync(TenantId tenant, Guid sessionId, string reason, string? clientAddress, CancellationToken cancellationToken)
    {
        await tenantContext.SetAsync(tenant, cancellationToken);
        await EndCurrentTenantSessionAsync(sessionId, reason, clientAddress, cancellationToken);
    }

    /// <summary>いまの医療機関（設定済み）のセッションを終える（ログアウト）。すでに終わっていれば何もしない。</summary>
    public async Task EndCurrentTenantSessionAsync(Guid sessionId, string reason, string? clientAddress, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var session = await db.Sessions.SingleOrDefaultAsync(s => s.Id == sessionId && s.EndedAt == null, cancellationToken);
        if (session is not null)
        {
            var now = clock.GetUtcNow();
            End(session, reason, now);
            Record(reason == "logout" ? "logout" : "session.expired", now, clientAddress, subject: session.UserId, session: session.Id);
            Audit(reason == "logout" ? AuditAction.Logout : AuditAction.SessionExpired, session.UserId);
        }

        await SaveAndCommitAsync(cancellationToken);
    }

    // ---- ログイン（ログインの入口。いまの医療機関はこの処理が自分で決める。tenant-isolation.md 3.3節） ----

    public async Task<LoginOutcome> LoginAsync(string? tenantCodeText, string? loginIdText, string? password, string? code, string? clientAddress, CancellationToken cancellationToken)
    {
        if (!TenantCode.TryParse(tenantCodeText, out var tenantCode) || !LoginId.TryParse(loginIdText, out var loginId))
        {
            PasswordPolicy.VerifyAgainstDummy(password);
            LogLoginRejected(logger);
            return new LoginOutcome.Failed();
        }

        // 重い照合（PBKDF2）は、DBの接続を持っていない間に行う（#147、Claude Security F3）。照合の間も接続を持つと、
        // 同時に大量のログインを送られたときに共有の接続プールが埋まり、すべての医療機関でセッションの確認が止まる。
        // そのため、(1) 医療機関と利用者を読むトランザクション、(2) 接続を返してから照合、(3) 行をロックして記録するトランザクション、
        // の3段に分ける（作業の単位はトランザクションを終えると接続をプールに返す）。
        await unitOfWork.BeginAsync(cancellationToken);
        var tenant = await tenantDirectory.FindActiveByCodeAsync(tenantCode, cancellationToken);
        if (tenant is not { } tenantId)
        {
            // どの医療機関の記録にも書かない（m2-modules.md 6節。医療機関に結びつかない記録の表は #86）。
            await unitOfWork.RollbackAsync(cancellationToken);
            PasswordPolicy.VerifyAgainstDummy(password);
            LogLoginRejected(logger);
            return new LoginOutcome.Failed();
        }

        await tenantContext.SetAsync(tenantId, cancellationToken);
        var found = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.LoginId == loginId, cancellationToken);
        await unitOfWork.RollbackAsync(cancellationToken); // 読んだだけ。接続をプールに返す

        if (found is null)
        {
            PasswordPolicy.VerifyAgainstDummy(password);
            await unitOfWork.BeginAsync(cancellationToken); // いまの医療機関は設定済みなので、新しいトランザクションにも設定される
            Record("login.failed", clock.GetUtcNow(), clientAddress);
            Audit(AuditAction.LoginFailed, null, AuditOutcome.Failed); // 打たれた利用者IDは残さない（設計メモ 4節）
            await SaveAndCommitAsync(cancellationToken);
            LogLoginFailed(logger, tenantId.Value);
            return new LoginOutcome.Failed();
        }

        // 重い照合は行のロックの外（接続の外）で行い、回数とワンタイムコードの記録はロックの中で行う（同時の試行を数え落とさない。NFR-005 の1）。
        // 保存し直す値（古い形式の保存値のとき）も、ロックの外で作っておく。
        var verified = VerifyOutsideTransaction(found, password);
        UserAccount user;
        var attempts = 0;
        while (true)
        {
            await unitOfWork.BeginAsync(cancellationToken);
            await LockUserRowAsync(found.Id, cancellationToken);
            user = await db.Users.SingleAsync(u => u.Id == found.Id, cancellationToken);
            if (user.PasswordHash == verified.StoredHash)
            {
                break;
            }

            // 照合とロックの間に、本人の変更か管理者の再設定でパスワードが変わった。変わった後の値で照合し直す
            // （古いパスワードで、変更の後にセッションを作らせない。セキュリティレビュー R-4）。照合し直すのもロックと接続の外で行う。
            await unitOfWork.RollbackAsync(cancellationToken);
            if (++attempts >= MaxPasswordChangeRetries)
            {
                // 照合している間に何度も変わり続けた（通常は起こらない）。照合できた値がないので通さない。失敗の回数には数えない
                // （本人の誤りとは限らない）が、試行は記録に残す。
                await unitOfWork.BeginAsync(cancellationToken);
                Record("login.failed", clock.GetUtcNow(), clientAddress, subject: found.Id);
                Audit(AuditAction.LoginFailed, found.Id, AuditOutcome.Failed);
                await SaveAndCommitAsync(cancellationToken);
                LogLoginFailed(logger, tenantId.Value);
                return new LoginOutcome.Failed();
            }

            verified = VerifyOutsideTransaction(user, password);
        }

        var now = clock.GetUtcNow();
        var passwordMatches = verified.Matches;
        var policy = await AuthPolicy.ReadAsync(db, cancellationToken);

        if (user.LockoutUntil is { } until)
        {
            if (until > now)
            {
                // ロック中：正しくても通さず、回数も期限も動かさない（期限を延ばし続けて本人を締め出させない。NFR-005 の2）。
                Record("login.failed", now, clientAddress, subject: user.Id);
                Audit(AuditAction.LoginFailed, user.Id, AuditOutcome.Failed);
                await SaveAndCommitAsync(cancellationToken);
                LogLoginFailed(logger, tenantId.Value);
                return new LoginOutcome.Failed();
            }

            user.LockoutUntil = null;
            user.FailedCount = 0;
            Record("account.unlock", now, clientAddress, subject: user.Id); // NFR-005 の3
            Audit(AuditAction.AccountLockoutExpired, user.Id);
        }

        var temporaryExpired = user.MustChangePassword && user.TemporaryUntil is { } temporaryUntil && temporaryUntil <= now;
        var step = user.SecondFactorSecret is { } secret ? OneTimeCode.Verify(secret, code, now) : null;
        var codeMatches = step is { } s && (user.SecondFactorLastStep is not { } last || s > last);

        if (!passwordMatches || temporaryExpired || !codeMatches)
        {
            RegisterFailure(user, policy, now, clientAddress, "login.failed", AuditAction.LoginFailed, AuditAction.AccountLockout);
            await SaveAndCommitAsync(cancellationToken);
            LogLoginFailed(logger, tenantId.Value);
            return new LoginOutcome.Failed();
        }

        user.FailedCount = 0;
        user.SecondFactorLastStep = step;
        if (verified.Rehashed is { } rehashed && !user.MustChangePassword)
        {
            user.PasswordHash = rehashed;
        }

        var kind = user.MustChangePassword ? SessionKind.PasswordChange : SessionKind.Full;
        var session = new SessionRecord { Id = Guid.CreateVersion7(), UserId = user.Id, Kind = kind, CreatedAt = now, LastActivityAt = now };
        db.Sessions.Add(session);
        Record("login.succeeded", now, clientAddress, subject: user.Id, session: session.Id);
        Audit(AuditAction.LoginSucceeded, user.Id);
        var (staff, roles) = await StaffOfAsync(user.Id, cancellationToken);
        await SaveAndCommitAsync(cancellationToken);
        LogLoginSucceeded(logger, tenantId.Value, user.Id.Value);
        return new LoginOutcome.Succeeded(tenantId, tenantCode.Value, user.Id, session.Id, kind, user.LoginId, user.DisplayName, staff, roles, policy.IdleLockAfter);
    }

    // ---- ログイン後の操作（いまの医療機関はミドルウェアが Cookie から設定済み） ----

    /// <summary>ロックする（web-shell.md 3節の必須事項1）。何度呼んでも同じ。無操作の時刻は進めない（必須事項3）。</summary>
    public async Task LockAsync(Guid sessionId, string? clientAddress, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var session = await db.Sessions.SingleOrDefaultAsync(s => s.Id == sessionId && s.EndedAt == null, cancellationToken);
        if (session is { LockedAt: null })
        {
            var now = clock.GetUtcNow();
            session.LockedAt = now;
            Record("session.locked", now, clientAddress, subject: session.UserId, session: session.Id);
            Audit(AuditAction.SessionLocked, session.UserId);
        }

        await SaveAndCommitAsync(cancellationToken);
    }

    public enum ChangePasswordResult
    {
        Changed,
        CurrentPasswordNotConfirmed,
        Rejected,
    }

    /// <summary>
    /// 本人のパスワードの変更。いまのパスワードの確認を先に行い（合わなければ失敗として数える）、通ってから新しいパスワードの条件を確かめる。
    /// 変えたら、この利用者のほかのセッションを終え、再設定の後のセッションは業務画面に進めるセッションにする。
    /// </summary>
    public async Task<(ChangePasswordResult Result, string? Reason)> ChangePasswordAsync(Guid sessionId, UserId userId, string? currentPassword, string? newPassword, string? clientAddress, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var stored = await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId, cancellationToken);
        var matches = PasswordPolicy.Verify(stored.PasswordHash, currentPassword, out _);
        await LockUserRowAsync(userId, cancellationToken);
        var user = await db.Users.SingleAsync(u => u.Id == userId, cancellationToken);
        var now = clock.GetUtcNow();
        if (user.PasswordHash != stored.PasswordHash)
        {
            matches = PasswordPolicy.Verify(user.PasswordHash, currentPassword, out _); // 照合とロックの間に変わった（R-4）
        }

        if (user.LockoutUntil is { } until)
        {
            if (until > now)
            {
                // ロック中：ログインと同じく、正しくても通さず、回数も期限も動かさない（authentication.md 7.3節。コードレビュー推奨3）。
                // 使用中のセッションは切らない。
                Record("password.change_failed", now, clientAddress, subject: user.Id);
                Audit(AuditAction.PasswordChangeFailed, user.Id, AuditOutcome.Failed);
                await SaveAndCommitAsync(cancellationToken);
                return (ChangePasswordResult.CurrentPasswordNotConfirmed, null);
            }

            user.LockoutUntil = null;
            user.FailedCount = 0;
            Record("account.unlock", now, clientAddress, subject: user.Id);
            Audit(AuditAction.PasswordChangeLockoutExpired, user.Id);
        }

        if (!matches || (user.MustChangePassword && user.TemporaryUntil <= now))
        {
            RegisterFailure(user, await AuthPolicy.ReadAsync(db, cancellationToken), now, clientAddress, "password.change_failed", AuditAction.PasswordChangeFailed, AuditAction.PasswordChangeLockout);
            await SaveAndCommitAsync(cancellationToken);
            return (ChangePasswordResult.CurrentPasswordNotConfirmed, null);
        }

        if (PasswordPolicy.Validate(newPassword, user.LoginId, user.DisplayName) is { } reason)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return (ChangePasswordResult.Rejected, reason);
        }

        user.PasswordHash = PasswordPolicy.Hash(newPassword!);
        user.MustChangePassword = false;
        user.TemporaryUntil = null;
        user.TemporaryIssuedBy = null;
        user.FailedCount = 0;
        foreach (var other in await db.Sessions.Where(s => s.UserId == userId && s.EndedAt == null && s.Id != sessionId).ToListAsync(cancellationToken))
        {
            End(other, "password_changed", now);
        }

        var current = await db.Sessions.SingleAsync(s => s.Id == sessionId, cancellationToken);
        current.Kind = SessionKind.Full;
        current.LastActivityAt = now;
        Record("password.changed", now, clientAddress, subject: userId, session: sessionId);
        Audit(AuditAction.PasswordChanged, userId);
        await SaveAndCommitAsync(cancellationToken);
        return (ChangePasswordResult.Changed, null);
    }

    /// <summary>
    /// 管理者による再設定（NFR-006）。本人確認の方法を記録し、仮の値を返す。仮の値は、本人の2つ目の要素と合わせたときだけ、
    /// 新しいパスワードを決めるためだけのセッションになる（業務画面には進めない）。管理者は本人が決める新しいパスワードを知らない。
    /// 対象が見えない（存在しない・別の医療機関）なら null。
    /// </summary>
    public async Task<AdminCredentialResult<(string Code, DateTimeOffset ExpiresAt)>> ResetPasswordAsync(UserId adminId, LoginId target, string identityVerificationMethod, string? clientAddress, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var user = await FindAndLockAsync(target, cancellationToken);
        if (user is null)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return AdminCredentialResult<(string, DateTimeOffset)>.NotFound;
        }

        var now = clock.GetUtcNow();
        if (user.Id != adminId && SecondFactorWasEnrolledBy(user, adminId) && await AnotherAdminExistsAsync(adminId, cancellationToken))
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            LogImpersonationGuard(logger, adminId.Value, user.Id.Value);
            return AdminCredentialResult<(string, DateTimeOffset)>.NeedsAnotherAdmin;
        }

        var temporary = TemporaryCode.New();
        var expiresAt = now + AuthPolicy.TemporaryPasswordLifetime;
        user.PasswordHash = PasswordPolicy.Hash(temporary);
        user.MustChangePassword = true;
        user.TemporaryUntil = expiresAt;
        user.TemporaryIssuedBy = adminId;
        user.FailedCount = 0;
        if (user.LockoutUntil is { } until && until > now)
        {
            // 失敗のロックも解ける。誰が解いたかを追えるよう、操作した管理者を付けて残す（臨床安全レビューの推奨）。
            Record("account.unlock", now, clientAddress, subject: user.Id, actor: adminId);
            Audit(AuditAction.AccountUnlock, adminId, target: user.Id);
        }

        user.LockoutUntil = null;
        foreach (var session in await db.Sessions.Where(s => s.UserId == user.Id && s.EndedAt == null).ToListAsync(cancellationToken))
        {
            End(session, "password_reset", now);
        }

        var reset = new PasswordResetRecord
        {
            Id = Guid.CreateVersion7(), UserId = user.Id, ResetBy = adminId,
            IdentityVerificationMethod = identityVerificationMethod, ResetAt = now, ExpiresAt = expiresAt,
        };
        db.PasswordResets.Add(reset);
        await db.SaveChangesAsync(cancellationToken); // 記録の行を先に入れてから、出来事がそれを指す（外部キー）
        Record("password.reset", now, clientAddress, subject: user.Id, actor: adminId, passwordReset: reset.Id);
        Audit(AuditAction.PasswordReset, adminId, target: user.Id); // 本人確認の方法（自由記述）は access.password_reset にだけ残す
        await SaveAndCommitAsync(cancellationToken);
        return AdminCredentialResult<(string, DateTimeOffset)>.Done((temporary, expiresAt));
    }

    /// <summary>
    /// 2つ目の要素の登録・再登録（NFR-002 の2）。新しい秘密の鍵を返す。対象が見えなければ null。
    /// その利用者のセッションはすべて終える（端末をなくした・乗っ取りを疑ったときの再登録で、入っている者を残さない。セキュリティレビュー R-2）。
    /// </summary>
    public async Task<AdminCredentialResult<(byte[] Secret, LoginId LoginId)>> EnrolSecondFactorAsync(UserId adminId, LoginId target, string? clientAddress, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var user = await FindAndLockAsync(target, cancellationToken);
        if (user is null)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return AdminCredentialResult<(byte[], LoginId)>.NotFound;
        }

        var now = clock.GetUtcNow();
        if (user.Id != adminId && TemporaryPasswordWasIssuedBy(user, adminId, now) && await AnotherAdminExistsAsync(adminId, cancellationToken))
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            LogImpersonationGuard(logger, adminId.Value, user.Id.Value);
            return AdminCredentialResult<(byte[], LoginId)>.NeedsAnotherAdmin;
        }

        var secret = OneTimeCode.NewSecret();
        var action = user.SecondFactorSecret is null ? "second_factor.enrol" : "second_factor.replace";
        user.SecondFactorSecret = secret;
        user.SecondFactorEnrolledBy = adminId;
        user.SecondFactorLastStep = null;
        foreach (var session in await db.Sessions.Where(s => s.UserId == user.Id && s.EndedAt == null).ToListAsync(cancellationToken))
        {
            End(session, "replaced", now);
        }

        Record(action, now, clientAddress, subject: user.Id, actor: adminId);
        Audit(action == "second_factor.enrol" ? AuditAction.SecondFactorEnrol : AuditAction.SecondFactorReplace, adminId, target: user.Id);
        await SaveAndCommitAsync(cancellationToken);
        return AdminCredentialResult<(byte[], LoginId)>.Done((secret, user.LoginId));
    }

    /// <summary>
    /// 2つ目の要素の解除（NFR-002 の2）。解除した利用者は、登録し直すまでログインできない（NFR-003 の2）。
    /// セッションを一覧する前に利用者の行をロックする（#148、Claude Security F7）。ログインも同じ行をロックしてからセッションを作るので、
    /// 進行中のログインがあればその確定を待ち、確定したセッションも終える。解除が先に確定すれば、後のログインは2つ目の要素がなく失敗する。
    /// </summary>
    public async Task<bool> RemoveSecondFactorAsync(UserId adminId, LoginId target, string? clientAddress, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var user = await FindAndLockAsync(target, cancellationToken);
        if (user is null)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return false;
        }

        if (user.SecondFactorSecret is not null)
        {
            var now = clock.GetUtcNow();
            user.SecondFactorSecret = null;
            user.SecondFactorEnrolledBy = null;
            user.SecondFactorLastStep = null;
            foreach (var session in await db.Sessions.Where(s => s.UserId == user.Id && s.EndedAt == null).ToListAsync(cancellationToken))
            {
                End(session, "replaced", now);
            }

            Record("second_factor.remove", now, clientAddress, subject: user.Id, actor: adminId);
            Audit(AuditAction.SecondFactorRemove, adminId, target: user.Id);
        }

        await SaveAndCommitAsync(cancellationToken);
        return true;
    }

    // ---- 部品 ----

    /// <summary>ログインで、照合とロックの間にパスワードが変わったときに照合し直す回数の上限（#147）。</summary>
    private const int MaxPasswordChangeRetries = 3;

    /// <summary>
    /// 作業の単位のトランザクションの外で照合する（呼ぶ側が、開いていないことを守る。#147）。照合した保存値と、
    /// 古い形式なら新しい形式で作り直した値（仮のパスワードの間は作らない）を返す。
    /// </summary>
    private PasswordCheck VerifyOutsideTransaction(UserAccount account, string? password)
    {
        if (unitOfWork.IsActive)
        {
            throw new InvalidOperationException("パスワードの照合は、作業の単位のトランザクションの外で行います（#147）。");
        }

        var matches = PasswordPolicy.Verify(account.PasswordHash, password, out var rehash);
        var rehashed = matches && rehash && !account.MustChangePassword ? PasswordPolicy.Hash(password!) : null;
        return new PasswordCheck(account.PasswordHash, matches, rehashed);
    }

    private readonly record struct PasswordCheck(string StoredHash, bool Matches, string? Rehashed);

    /// <summary>利用者に結びつく職員と、いまの職種。職員がいなければ職種なし（どの操作も行えない。NFR-008 の3）。</summary>
    private async Task<(StaffId? Staff, IReadOnlySet<StaffRole> Roles)> StaffOfAsync(UserId userId, CancellationToken cancellationToken)
    {
        var staff = await db.Staff.AsNoTracking().SingleOrDefaultAsync(s => s.UserId == userId, cancellationToken);
        return staff is null ? (null, new HashSet<StaffRole>()) : (staff.Id, StaffRoles.FromStored(staff.Roles));
    }

    // 管理者1人でのなりすましを防ぐ（authentication.md 9節、#85 の申し送り、#121）。管理者は、再設定で仮の値を、2つ目の要素の登録で
    // 新しい鍵を受け取る。同じ管理者が同じ利用者の両方を持つ状態を作らせない。もう一方は別の管理者が行う。
    // 管理者が1人しかいない医療機関では別の管理者がいないので、#121 の仮の方針（記録を条件に受け入れる）に従い、止めずに記録だけを残す。

    /// <summary>
    /// 管理者の操作の対象の利用者を見つけ、行をロックしてから読み直す。見えなければ null。
    /// なりすましの防止は「もう一方をこの管理者が行ったか」を行から読んで決めるので、ロックの前に読んだ値で決めると、
    /// 同じ管理者が再設定と2つ目の要素の登録を同時に送ったときに、どちらも相手の書く前の行を見て通ってしまう
    /// （PR #125 のレビュー S-1）。ロックの後に読めば、後の要求は先の要求の確定した値を見る（READ COMMITTED でも、
    /// ロックを待った後の文は待った相手の確定を見る）。
    /// </summary>
    private async Task<UserAccount?> FindAndLockAsync(LoginId target, CancellationToken cancellationToken)
    {
        var ids = await db.Users.AsNoTracking().Where(u => u.LoginId == target).Select(u => u.Id).ToListAsync(cancellationToken);
        if (ids.Count == 0)
        {
            return null;
        }

        var userId = ids.Single();
        await LockUserRowAsync(userId, cancellationToken);
        return await db.Users.SingleAsync(u => u.Id == userId, cancellationToken);
    }

    /// <summary>この管理者のほかに、管理者の職種を持つ職員がいるか。</summary>
    private async Task<bool> AnotherAdminExistsAsync(UserId adminId, CancellationToken cancellationToken)
    {
        var admin = StaffRoles.Name(StaffRole.Admin);
        return await db.Staff.AsNoTracking().AnyAsync(s => s.UserId != adminId && s.Roles.Contains(admin), cancellationToken);
    }

    /// <summary>いまの2つ目の要素の鍵を登録したのが、この管理者か。</summary>
    private static bool SecondFactorWasEnrolledBy(UserAccount user, UserId adminId) =>
        user.SecondFactorSecret is not null && user.SecondFactorEnrolledBy == adminId;

    /// <summary>いま有効な仮のパスワードを発行したのが、この管理者か。</summary>
    private static bool TemporaryPasswordWasIssuedBy(UserAccount user, UserId adminId, DateTimeOffset now) =>
        user.MustChangePassword && user.TemporaryUntil > now && user.TemporaryIssuedBy == adminId;

    /// <summary>
    /// 失敗を1回数え、設定の回数に達したらロックする（NFR-005 の1・3）。監査ログには、ログインなら auth の連鎖、パスワードの変更（認証後）なら
    /// audit の連鎖の種類で残す（1つのトランザクションに両方の連鎖を積まない。audit-integrity-chain.md 4節）。
    /// </summary>
    private void RegisterFailure(UserAccount user, AuthPolicy policy, DateTimeOffset now, string? clientAddress, string action, AuditAction failure, AuditAction lockout)
    {
        user.FailedCount++;
        Record(action, now, clientAddress, subject: user.Id);
        Audit(failure, user.Id, AuditOutcome.Failed);
        if (user.FailedCount >= policy.LockoutFailureCount)
        {
            user.LockoutUntil = now + policy.LockoutDuration;
            user.FailedCount = 0;
            Record("account.lockout", now, clientAddress, subject: user.Id);
            Audit(lockout, user.Id);
            LogLockedOut(logger, user.Id.Value);
        }
    }

    /// <summary>
    /// 監査ログ（#86）に積む。<paramref name="actor"/> は操作した利用者（本人の出来事なら本人、管理者の操作なら管理者）。
    /// 認証の前後で業務画面に進めるセッションがないことがあるので、Access が入れる（いまの利用者がいれば同じ値でなければ監査の側が拒む）。
    /// 中身（本人確認の方法・秘密の鍵・パスワード・打たれた利用者ID）は入れない。access.auth_event には、これまでどおり詳しい記録を残す。
    /// </summary>
    private void Audit(AuditAction action, UserId? actor, AuditOutcome outcome = AuditOutcome.Succeeded, UserId? target = null) =>
        audit.Record(new AuditEvent(action, outcome) { Actor = actor, Target = target is { } t ? AuditTarget.OfUser(t) : null });

    private static void End(SessionRecord session, string reason, DateTimeOffset now)
    {
        session.EndedAt = now;
        session.EndReason = reason;
    }

    private void Record(string action, DateTimeOffset now, string? clientAddress, UserId? subject = null, UserId? actor = null, Guid? session = null, Guid? passwordReset = null) =>
        db.Events.Add(new AuthEvent
        {
            Id = Guid.CreateVersion7(), OccurredAt = now, Action = action, SubjectUserId = subject, ActorUserId = actor,
            SessionId = session, PasswordResetId = passwordReset, ClientAddress = clientAddress,
        });

    private async Task LockUserRowAsync(UserId id, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(LockUserSql, (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
        command.Parameters.AddWithValue("id", id.Value);
        await command.ExecuteScalarAsync(cancellationToken);
    }

    private async Task SaveAndCommitAsync(CancellationToken cancellationToken)
    {
        await db.SaveChangesAsync(cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
    }

    [LoggerMessage(EventId = 8301, Level = LogLevel.Information, Message = "ログインを拒否しました（入力の形・医療機関コードの不一致）。")]
    private static partial void LogLoginRejected(ILogger logger);

    [LoggerMessage(EventId = 8302, Level = LogLevel.Information, Message = "ログインに失敗しました（医療機関 {TenantId}）。")]
    private static partial void LogLoginFailed(ILogger logger, Guid tenantId);

    [LoggerMessage(EventId = 8303, Level = LogLevel.Information, Message = "ログインしました（医療機関 {TenantId}、利用者 {UserId}）。")]
    private static partial void LogLoginSucceeded(ILogger logger, Guid tenantId, Guid userId);

    [LoggerMessage(EventId = 8304, Level = LogLevel.Warning, Message = "認証の失敗が続いたため、利用者 {UserId} のログインを止めました。")]
    private static partial void LogLockedOut(ILogger logger, Guid userId);

    [LoggerMessage(EventId = 8305, Level = LogLevel.Warning, Message = "管理者 {AdminId} が利用者 {UserId} のパスワードの再設定と2つ目の要素の登録を続けて行おうとしたため、拒みました（別の管理者が行う）。")]
    private static partial void LogImpersonationGuard(ILogger logger, Guid adminId, Guid userId);
}

/// <summary>管理者による資格情報の操作の結果。</summary>
internal sealed record AdminCredentialResult<T>(AdminCredentialOutcome Outcome, T Value)
{
    public static AdminCredentialResult<T> NotFound => new(AdminCredentialOutcome.NotFound, default!);

    public static AdminCredentialResult<T> NeedsAnotherAdmin => new(AdminCredentialOutcome.NeedsAnotherAdmin, default!);

    public static AdminCredentialResult<T> Done(T value) => new(AdminCredentialOutcome.Done, value);
}

internal enum AdminCredentialOutcome
{
    Done,

    /// <summary>対象が見えない（存在しない・別の医療機関）。</summary>
    NotFound,

    /// <summary>同じ管理者が、同じ利用者の再設定と2つ目の要素の登録を続けて行おうとした。</summary>
    NeedsAnotherAdmin,
}

/// <summary>管理者の再設定で渡す仮の値。読み違えにくい英数字12文字（英字と数字を必ず含む）。</summary>
internal static class TemporaryCode
{
    private const string Letters = "abcdefghjkmnpqrstuvwxyz";
    private const string Digits = "23456789";

    public static string New()
    {
        var all = Letters + Digits;
        var chars = new char[12];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = all[System.Security.Cryptography.RandomNumberGenerator.GetInt32(all.Length)];
        }

        chars[System.Security.Cryptography.RandomNumberGenerator.GetInt32(6)] = Letters[System.Security.Cryptography.RandomNumberGenerator.GetInt32(Letters.Length)];
        chars[6 + System.Security.Cryptography.RandomNumberGenerator.GetInt32(6)] = Digits[System.Security.Cryptography.RandomNumberGenerator.GetInt32(Digits.Length)];
        return new string(chars);
    }
}
