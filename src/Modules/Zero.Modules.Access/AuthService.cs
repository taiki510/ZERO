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
internal sealed record ValidatedSession(SessionState State, LoginId LoginId, string DisplayName, StaffId? Staff, IReadOnlySet<StaffRole> Roles, TimeSpan IdleLockAfter, EnvironmentNotice? Environment);

/// <summary>ログインの結果。失敗の理由は外に出さない（応答はどの失敗も同じ。tenant-isolation.md 3.3節の3）。</summary>
internal abstract record LoginOutcome
{
    public sealed record Failed : LoginOutcome;

    /// <summary>戻した環境の確かめが終わっていない医療機関（db-backup-restore.md 6.2）。この医療機関への失敗は、どれもこれになる（利用者の有無や、見直し役かどうかを見分けさせない）。</summary>
    public sealed record EnvironmentNotOpen : LoginOutcome;

    public sealed record Succeeded(TenantId Tenant, string TenantCode, UserId User, Guid Session, SessionKind Kind, LoginId LoginId, string DisplayName, StaffId? Staff, IReadOnlySet<StaffRole> Roles, TimeSpan IdleLockAfter, DateTimeOffset SucceededAt, EnvironmentNotice? Environment) : LoginOutcome;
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
    MissingLoginRecordLimiter missingLoginRecords,
    AdminOperationGuard guard,
    ILogger<AuthService> logger)
{
    /// <summary>利用停止・無効化で終えたセッションの理由（docs/specs/staff-administration.md 7.3）。</summary>
    internal const string UsageStoppedReason = "usage_stopped";

    // 利用者の行のロックは FOR NO KEY UPDATE（staff-administration.md 7.1）。キーの列は変えないので足り、ほかの処理の外部キーの照らし（FOR KEY SHARE）と
    // ぶつからない。ログイン・停止・再設定どうしは、これでも1つずつになる。
    private const string LockUserSql = "SELECT 1 FROM access.user_account WHERE id = @id FOR NO KEY UPDATE";

    // ログインの手順の読み取り（12.7節の2。3つの失敗で同じ文を送る）。どれも行単位のセキュリティの下で、いまの医療機関の行だけを見る。
    // ログインIDで利用者を引く照会は、医療機関を取り違えると別の医療機関の利用者として照合が進むので、アプリの側でも医療機関の条件を入れる
    // （tenant-isolation.md 2節の併用。#183）。医療機関が分からないときは NoTenant を渡し、同じ文で0行を受け取る。
    // 再発行を待つ利用者（取り込んだ利用者。tenant-export.md 6.3.1節）は、ログインの候補にしない。利用者がいないときと同じく、ダミーと照合して
    // 同じ 401 にする（応答の中身・時間で状態を探らせない）。失敗の回数とロックは数えない（数える対象のパスワードがない）。
    // 利用停止・無効の人（#84、staff-administration.md 7.3）と、未発行の人（登録したが資格情報がそろっていない。同 8.2）も同じ：候補にせず、
    // 記録も「利用者がいない」と同じになる。
    private const string FindLoginCandidateSql = "SELECT id, password_hash, must_change_password FROM access.user_account WHERE tenant_id = @tenant AND login_id = @login AND credential_status = 'active' AND usage_status = 'active'";
    private const string LockLoginCandidateSql = "SELECT id, password_hash, must_change_password FROM access.user_account WHERE id = @id AND credential_status = 'active' AND usage_status = 'active' FOR NO KEY UPDATE";
    private const string LockSourceRowSql = "SELECT consecutive_failures, locked_until, last_failure_at, last_success_at FROM access.login_source_state WHERE user_id = @user AND source = @source FOR UPDATE";
    private const string InsertSourceRowSql = "INSERT INTO access.login_source_state (tenant_id, user_id, source) VALUES (@tenant, @user, @source) ON CONFLICT DO NOTHING";
    private const string WriteSourceRowSql = "UPDATE access.login_source_state SET consecutive_failures = @failures, locked_until = @locked, last_failure_at = @failed, last_success_at = @succeeded WHERE user_id = @user AND source = @source";
    private const string FamiliarSourcesOfUserSql = "SELECT source, last_success_at FROM access.login_source_state WHERE user_id = @user AND last_success_at > @since";

    /// <summary>利用者がいないときに、同じ文を送るための存在しないID（0行になる）。</summary>
    private static readonly UserId MissingUser = new(Guid.Parse("00000000-0000-4000-8000-000000000146"));

    /// <summary>医療機関が分からないときに、医療機関の条件に渡す値（<see cref="TenantId"/> は空の GUID を受け付けないので、どの医療機関にも当たらない）。</summary>
    private static readonly Guid NoTenant = Guid.Empty;

    // ---- セッションの検証（要求ごと。認証の後のミドルウェアが、別の範囲で呼ぶ） ----

    /// <summary>
    /// Cookie が指すセッションを確かめる。失効・終了・医療機関の無効・利用者の不一致なら null。
    /// <paramref name="touch"/> が true（業務のAPIの要求）で、ロック中でなく業務画面に進めるセッションなら、無操作の時刻を進める。
    /// ただし、<paramref name="screenUser"/>（画面の申告。照合しない口では null）がセッションの利用者と一致しなければ進めない：断る要求が、
    /// 後の利用者の失効を遅らせないため（session-user-match.md 3.2節。断るのは呼ぶ側のミドルウェア）。
    /// </summary>
    public async Task<ValidatedSession?> ValidateAsync(TenantId tenant, Guid sessionId, UserId userId, bool touch, ScreenUserClaim? screenUser, string? clientAddress, CancellationToken cancellationToken)
    {
        await tenantContext.SetAsync(tenant, cancellationToken);
        await unitOfWork.BeginAsync(cancellationToken);

        var session = await db.Sessions.SingleOrDefaultAsync(s => s.Id == sessionId, cancellationToken);
        if (session is null || session.UserId != userId || session.EndedAt is not null)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return null;
        }

        // 戻した環境の、職員を入れる門（db-backup-restore.md 6.2）。手で戻した DB には、T に生きていたセッションの行が残っている。閉じている間は見直し役の
        // ほかを認証していない要求として扱う。行は終えない（何も書かない。--begin-recovery と --open-to-staff がまとめて終える）。
        var door = await StaffDoor.ReadAsync(unitOfWork, tenant, userId, cancellationToken);
        if (!door.Admits)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return null;
        }

        var now = clock.GetUtcNow();
        var policy = await AuthPolicy.ReadAsync(unitOfWork, tenantContext.Current, cancellationToken);
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == session.UserId, cancellationToken);
        string? endReason = null;
        if (!await tenantDirectory.IsActiveAsync(tenant, cancellationToken))
        {
            endReason = "tenant_inactive"; // tenant-isolation.md 3.1節の4
        }
        else if (user.UsageStatus != UsageStatuses.Active)
        {
            endReason = UsageStoppedReason; // 停止・無効化がセッションを終え損ねても使わせない、二重の守り（staff-administration.md 7.3）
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

        var state = session.LockedAt is not null ? SessionState.Locked
            : session.Kind == SessionKind.PasswordChange ? SessionState.PasswordChangeRequired
            : SessionState.Active;
        if (touch && state == SessionState.Active && screenUser?.Check(user.LoginId) is null or ScreenUserCheck.Matched)
        {
            session.LastActivityAt = now;
        }

        var (staff, roles) = await StaffOfAsync(user.Id, cancellationToken);
        await SaveAndCommitAsync(cancellationToken);
        return new ValidatedSession(state, user.LoginId, user.DisplayName, staff, roles, policy.IdleLockAfter, door.Notice);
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

    /// <summary>
    /// ログインの照合と記録（authentication.md 7.2節・12.3節の10〜13）。回数の制限（L1・L2）と照合の同時実行数の上限、最低応答時間は
    /// 呼ぶ側（ログインの入口のハンドラー）が掛ける。
    /// <para>
    /// 3つの失敗（医療機関コードがない・ログインIDがない・パスワードが違う）で、照合の前のトランザクション（tx1）の全体と、照合の後の
    /// トランザクション（tx2）の接続元の行のロックまでに、同じ文を同じ順に送る（12.7節の2）。そのため、この並びの読み取りは
    /// EF ではなく SQL で行う（EF の医療機関の共通フィルタは、いまの医療機関が未設定だと例外にする）。行単位のセキュリティで、
    /// 医療機関がないときは0行になる。
    /// </para>
    /// </summary>
    public async Task<LoginOutcome> LoginAsync(string? tenantCodeText, string? loginIdText, string? password, string? code, SourceKey source, string? clientAddress, CancellationToken cancellationToken)
    {
        if (!TenantCode.TryParse(tenantCodeText, out var tenantCode))
        {
            PasswordPolicy.VerifyAgainstDummy(password);
            LogLoginRejected(logger);
            return new LoginOutcome.Failed();
        }

        if (!LoginId.TryParse(loginIdText, out var loginId))
        {
            PasswordPolicy.VerifyAgainstDummy(password);
            LogLoginRejected(logger);
            return await FailureOfAsync(tenantCode, cancellationToken);
        }

        // tx1（読むだけ）：医療機関を引き、医療機関を設定し、利用者を引いて、取り消して接続を返す（#147）。
        // 医療機関がないときも、医療機関の設定（空）と利用者の照会を同じに送る（0行）。
        await unitOfWork.BeginAsync(cancellationToken);
        var tenant = await tenantDirectory.FindActiveByCodeAsync(tenantCode, cancellationToken);
        if (tenant is { } found)
        {
            await tenantContext.SetAsync(found, cancellationToken);
        }
        else
        {
            await unitOfWork.ApplyTenantAgainAsync(cancellationToken);
        }

        var candidate = await FindLoginCandidateAsync(loginId, cancellationToken);
        await unitOfWork.RollbackAsync(cancellationToken); // 読んだだけ。接続をプールに返す

        // 重い照合（PBKDF2）は、DBの接続を持っていない間に行う（#147、Claude Security F3）。利用者がいなければダミーと照合する。
        var verified = candidate is null ? VerifyDummyOutsideTransaction(password) : VerifyOutsideTransaction(candidate, password);

        // tx2：利用者の行を FOR NO KEY UPDATE でロックする。照合とロックの間にパスワードが変わっていたら、取り消して（ロックと接続を手放して）
        // 変わった後の値で接続の外で照合し直す（セキュリティレビュー R-4、#147）。利用者がいなければ、存在しないIDで同じ文を送る（0行）。
        var attempts = 0;
        while (true)
        {
            await unitOfWork.BeginAsync(cancellationToken);
            var locked = await LockLoginCandidateAsync(candidate?.Id ?? MissingUser, cancellationToken);
            if (candidate is null || locked is null || locked.PasswordHash == verified.StoredHash)
            {
                candidate = locked is null ? null : candidate;
                break;
            }

            await unitOfWork.RollbackAsync(cancellationToken);
            if (++attempts >= MaxPasswordChangeRetries)
            {
                // 照合している間に何度も変わり続けた（通常は起こらない）。照合できた値がないので通さない。失敗の回数には数えない
                // （本人の誤りとは限らない）が、試行は記録に残す。
                await unitOfWork.BeginAsync(cancellationToken);
                Record("login.failed", clock.GetUtcNow(), clientAddress, subject: candidate.Id);
                Audit(AuditAction.LoginFailed, candidate.Id, AuditOutcome.Failed);
                var closed = !(await StaffDoor.ReadAsync(unitOfWork, tenant, candidate.Id, cancellationToken)).IsOpen;
                await SaveAndCommitAsync(cancellationToken);
                LogLoginFailed(logger, tenant!.Value.Value);
                return closed ? new LoginOutcome.EnvironmentNotOpen() : new LoginOutcome.Failed();
            }

            candidate = locked;
            verified = VerifyOutsideTransaction(locked, password);
        }

        // 共通の並びの残り：設定の読み出し、接続元の行のロック、職員を入れる門（12.7節の2）。ここまでは3つの失敗で同じ文の並び。
        var policy = await AuthPolicy.ReadAsync(unitOfWork, tenantContext.Current, cancellationToken);
        var row = await LockSourceRowAsync(candidate?.Id ?? MissingUser, source, cancellationToken);
        var door = await StaffDoor.ReadAsync(unitOfWork, tenant, candidate?.Id ?? MissingUser, cancellationToken);
        var now = clock.GetUtcNow();
        // 門が閉じている医療機関では、どの失敗も同じ 403（db-backup-restore.md 6.2）。医療機関がないときは、今までどおり 401。
        LoginOutcome failure = tenant is not null && !door.IsOpen ? new LoginOutcome.EnvironmentNotOpen() : new LoginOutcome.Failed();

        if (candidate is null)
        {
            // 医療機関がない：どこにも書かない（#86 の医療機関に結びつかない記録の表を待つ）。医療機関はあるがログインIDがない：
            // （医療機関、接続元）ごとに10分に1件まで記録する（12.8節、F11）。打たれた利用者IDは残さない。
            if (tenant is { } tenantId && missingLoginRecords.ShouldRecord(tenantId, source))
            {
                Record("login.failed", now, clientAddress);
                Audit(AuditAction.LoginFailed, null, AuditOutcome.Failed);
                await SaveAndCommitAsync(cancellationToken);
            }
            else
            {
                await unitOfWork.RollbackAsync(cancellationToken);
            }

            if (tenant is { } known)
            {
                LogLoginFailed(logger, known.Value);
            }
            else
            {
                LogLoginRejected(logger);
            }

            return failure;
        }

        var userId = candidate.Id;
        if (!door.Admits)
        {
            // 門が閉じていて、見直し役でない人：正しい入力でも入れない。本人の状態（失敗の回数・ロック・使ったコード）は何も変えず、試みだけを残す。
            // 数えると、門が開いたときに、待たずに試した職員が全員ロックされている。
            Record("login.failed", now, clientAddress, subject: userId);
            Audit(AuditAction.LoginFailed, userId, AuditOutcome.Failed);
            await SaveAndCommitAsync(cancellationToken);
            LogLoginFailed(logger, tenant!.Value.Value);
            return failure;
        }

        var user = await db.Users.SingleAsync(u => u.Id == userId, cancellationToken);
        row ??= await CreateSourceRowUnlessLockedAsync(tenant!.Value, user, source, now, cancellationToken);
        var familiar = row.IsFamiliar(now);
        ReleaseExpiredLocks(user, row, now, clientAddress, AuditAction.AccountLockoutExpired);

        if (row.IsLocked(now) || (!familiar && user.UnfamiliarLockedUntil > now))
        {
            // ロック中：正しくても通さず、回数も期限も動かさない（期限を延ばし続けて本人を締め出させない。NFR-005 の2、12.5節）。
            Record("login.failed", now, clientAddress, subject: user.Id);
            Audit(AuditAction.LoginFailed, user.Id, AuditOutcome.Failed);
            if (row.Stored)
            {
                await WriteSourceRowAsync(row, cancellationToken);
            }

            await SaveAndCommitAsync(cancellationToken);
            LogLoginFailed(logger, tenant!.Value.Value);
            return failure;
        }

        var passwordMatches = verified.Matches;
        var temporaryExpired = user.MustChangePassword && user.TemporaryUntil is { } temporaryUntil && temporaryUntil <= now;
        var step = user.SecondFactorSecret is { } secret ? OneTimeCode.Verify(secret, code, now) : null;
        var codeMatches = step is { } s && (user.SecondFactorLastStep is not { } last || s > last);

        if (!passwordMatches || temporaryExpired || !codeMatches)
        {
            Record("login.failed", now, clientAddress, subject: user.Id);
            Audit(AuditAction.LoginFailed, user.Id, AuditOutcome.Failed);
            RegisterSourceFailure(user, row, policy, now, clientAddress, AuditAction.AccountLockout);
            if (!familiar)
            {
                RegisterUnfamiliarFailure(user, policy, now, clientAddress);
            }

            await WriteSourceRowAsync(row, cancellationToken);
            await SaveAndCommitAsync(cancellationToken);
            LogLoginFailed(logger, tenant!.Value.Value);
            return failure;
        }

        // 成功：その接続元の続けての失敗を0にし、なじみにする。なじみのない接続元の合計は戻さない（12.5節）。
        row.ConsecutiveFailures = 0;
        row.LastSuccessAt = now;
        user.SecondFactorLastStep = step;
        user.LastLoginAt = now;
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
        await WriteSourceRowAsync(row, cancellationToken);
        await SaveAndCommitAsync(cancellationToken);
        LogLoginSucceeded(logger, tenant!.Value.Value, user.Id.Value);
        return new LoginOutcome.Succeeded(tenant.Value, tenantCode.Value, user.Id, session.Id, kind, user.LoginId, user.DisplayName, staff, roles, policy.IdleLockAfter, now, door.Notice);
    }

    /// <summary>利用者IDの形が違うとき（照合に進まない）の失敗の種類。門が閉じている医療機関では、ほかの失敗と同じ 403 にする。</summary>
    private async Task<LoginOutcome> FailureOfAsync(TenantCode code, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var tenant = await tenantDirectory.FindActiveByCodeAsync(code, cancellationToken);
        if (tenant is { } found)
        {
            await tenantContext.SetAsync(found, cancellationToken);
        }

        var door = await StaffDoor.ReadAsync(unitOfWork, tenant, MissingUser, cancellationToken);
        await unitOfWork.RollbackAsync(cancellationToken);
        return tenant is not null && !door.IsOpen ? new LoginOutcome.EnvironmentNotOpen() : new LoginOutcome.Failed();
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

        /// <summary>待っている間に、利用を止められたか、この要求のセッションが終わっていた。何も変えていない。</summary>
        SessionEnded,
    }

    /// <summary>
    /// 本人のパスワードの変更。いまのパスワードの確認を先に行い（合わなければ失敗として数える）、通ってから新しいパスワードの条件を確かめる。
    /// 変えたら、この利用者のほかのセッションを終え、再設定の後のセッションは業務画面に進めるセッションにする。
    /// </summary>
    public async Task<(ChangePasswordResult Result, string? Reason)> ChangePasswordAsync(Guid sessionId, UserId userId, string? currentPassword, string? newPassword, SourceKey source, string? clientAddress, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var stored = await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId, cancellationToken);
        // パスワードのない利用者（再発行を待つ取り込んだ利用者。セッションを持てないので通常は来ない）は、合わないと扱う。
        var matches = stored.PasswordHash is { } storedHash && PasswordPolicy.Verify(storedHash, currentPassword, out _);
        await LockUserRowAsync(userId, cancellationToken);
        var user = await db.Users.SingleAsync(u => u.Id == userId, cancellationToken);
        var now = clock.GetUtcNow();
        if (user.PasswordHash != stored.PasswordHash)
        {
            matches = user.PasswordHash is { } changedHash && PasswordPolicy.Verify(changedHash, currentPassword, out _); // 照合とロックの間に変わった（R-4）
        }

        // 行のロックを待っている間に、管理者が利用を止めた・資格情報を替えた（どれも、同じ行をロックしてからセッションを終える）なら、
        // 終わったセッションの要求にパスワードを変えさせない（#84。乗っ取りを止めた直後に、進行中の要求で鍵を替え直されないように）。
        if (user.UsageStatus != UsageStatuses.Active || !await db.Sessions.AsNoTracking().AnyAsync(s => s.Id == sessionId && s.EndedAt == null, cancellationToken))
        {
            Record("password.change_failed", now, clientAddress, subject: user.Id);
            Audit(AuditAction.PasswordChangeFailed, user.Id, AuditOutcome.Failed);
            await SaveAndCommitAsync(cancellationToken);
            return (ChangePasswordResult.SessionEnded, null);
        }

        // 失敗のロックはその要求の接続元の行で確かめ、数える（authentication.md 12.5節。すでにログインしているので、
        // なじみのない接続元の合計には入れない）。ロックの確かめはログインと同じ。
        var row = await LockSourceRowAsync(userId, source, cancellationToken)
                  ?? await CreateSourceRowUnlessLockedAsync(tenantContext.Required, user, source, now, cancellationToken);

        ReleaseExpiredLocks(user, row, now, clientAddress, AuditAction.PasswordChangeLockoutExpired);
        if (row.IsLocked(now) || (!row.IsFamiliar(now) && user.UnfamiliarLockedUntil > now))
        {
            // ロック中：ログインと同じく、正しくても通さず、回数も期限も動かさない（authentication.md 7.3節。コードレビュー推奨3）。
            // 使用中のセッションは切らない。
            Record("password.change_failed", now, clientAddress, subject: user.Id);
            Audit(AuditAction.PasswordChangeFailed, user.Id, AuditOutcome.Failed);
            if (row.Stored)
            {
                await WriteSourceRowAsync(row, cancellationToken);
            }

            await SaveAndCommitAsync(cancellationToken);
            return (ChangePasswordResult.CurrentPasswordNotConfirmed, null);
        }

        if (!matches || (user.MustChangePassword && user.TemporaryUntil <= now))
        {
            Record("password.change_failed", now, clientAddress, subject: user.Id);
            Audit(AuditAction.PasswordChangeFailed, user.Id, AuditOutcome.Failed);
            RegisterSourceFailure(user, row, await AuthPolicy.ReadAsync(unitOfWork, tenantContext.Current, cancellationToken), now, clientAddress, AuditAction.PasswordChangeLockout);
            await WriteSourceRowAsync(row, cancellationToken);
            await SaveAndCommitAsync(cancellationToken);
            return (ChangePasswordResult.CurrentPasswordNotConfirmed, null);
        }

        if (PasswordPolicy.Validate(newPassword, user.LoginId, user.DisplayName) is { } reason)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return (ChangePasswordResult.Rejected, reason);
        }

        user.PasswordHash = PasswordPolicy.Hash(newPassword!);
        user.CredentialRevision++;
        user.MustChangePassword = false;
        user.TemporaryUntil = null;
        user.TemporaryIssuedBy = null;
        row.ConsecutiveFailures = 0;
        await WriteSourceRowAsync(row, cancellationToken);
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
        var (refusal, user) = await FindAndLockAsync(adminId, target, selfAllowed: false, cancellationToken);
        if (user is null)
        {
            return AdminCredentialResult<(string, DateTimeOffset)>.Refused(refusal);
        }

        var now = clock.GetUtcNow();
        if (SecondFactorWasEnrolledBy(user, adminId) && await guard.AnotherCountedAdminExistsAsync(adminId, cancellationToken))
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            LogImpersonationGuard(logger, adminId.Value, user.Id.Value);
            return AdminCredentialResult<(string, DateTimeOffset)>.Refused(AdminCredentialOutcome.NeedsAnotherAdmin);
        }

        var temporary = TemporaryCode.New();
        var expiresAt = now + AuthPolicy.TemporaryPasswordLifetime;
        user.PasswordHash = PasswordPolicy.Hash(temporary);
        user.CredentialRevision++;
        user.MustChangePassword = true;
        user.TemporaryUntil = expiresAt;
        user.TemporaryIssuedBy = adminId;
        CredentialStatuses.CompleteIfReady(user); // 取り込んだ・登録した利用者：鍵がすでにあれば、そろったので有効にする（6.3.1節、staff-administration.md 8.2）
        if (await LoginLocks.ClearAsync(unitOfWork, user, now, cancellationToken))
        {
            // 失敗のロックも解ける（すべての接続元と、なじみのない接続元の合計。12.5節）。誰が解いたかを追えるよう、操作した管理者を付けて残す
            // （臨床安全レビューの推奨）。
            Record("account.unlock", now, clientAddress, subject: user.Id, actor: adminId);
            Audit(AuditAction.AccountUnlock, adminId, target: user.Id);
        }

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
    /// 本人確認の方法は、再設定と同じく必須で、access.second_factor_change に残す（#84 の実装C、staff-administration.md 8.2）。
    /// </summary>
    public async Task<AdminCredentialResult<(byte[] Secret, LoginId LoginId)>> EnrolSecondFactorAsync(UserId adminId, LoginId target, string identityVerificationMethod, string? clientAddress, CancellationToken cancellationToken)
    {
        var (refusal, user) = await FindAndLockAsync(adminId, target, selfAllowed: false, cancellationToken);
        if (user is null)
        {
            return AdminCredentialResult<(byte[], LoginId)>.Refused(refusal);
        }

        var now = clock.GetUtcNow();
        if (TemporaryPasswordWasIssuedBy(user, adminId, now) && await guard.AnotherCountedAdminExistsAsync(adminId, cancellationToken))
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            LogImpersonationGuard(logger, adminId.Value, user.Id.Value);
            return AdminCredentialResult<(byte[], LoginId)>.Refused(AdminCredentialOutcome.NeedsAnotherAdmin);
        }

        var secret = OneTimeCode.NewSecret();
        var action = user.SecondFactorSecret is null ? "second_factor.enrol" : "second_factor.replace";
        user.SecondFactorSecret = secret;
        user.CredentialRevision++;
        user.SecondFactorEnrolledBy = adminId;
        user.SecondFactorLastStep = null;
        CredentialStatuses.CompleteIfReady(user); // 取り込んだ・登録した利用者：パスワードがすでにあれば、そろったので有効にする（6.3.1節、staff-administration.md 8.2）
        foreach (var session in await db.Sessions.Where(s => s.UserId == user.Id && s.EndedAt == null).ToListAsync(cancellationToken))
        {
            End(session, "replaced", now);
        }

        db.SecondFactorChanges.Add(new SecondFactorChange
        {
            Id = Guid.CreateVersion7(), UserId = user.Id, Kind = action == "second_factor.enrol" ? SecondFactorChange.Enrolled : SecondFactorChange.ReEnrolled,
            ChangedBy = adminId, IdentityVerificationMethod = identityVerificationMethod, ChangedAt = now,
        });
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
    public async Task<AdminCredentialOutcome> RemoveSecondFactorAsync(UserId adminId, LoginId target, string? clientAddress, CancellationToken cancellationToken)
    {
        var (refusal, user) = await FindAndLockAsync(adminId, target, selfAllowed: false, cancellationToken);
        if (user is null)
        {
            return refusal;
        }

        if (user.SecondFactorSecret is not null)
        {
            var now = clock.GetUtcNow();
            user.SecondFactorSecret = null;
            user.CredentialRevision++;
            user.SecondFactorEnrolledBy = null;
            user.SecondFactorLastStep = null;
            foreach (var session in await db.Sessions.Where(s => s.UserId == user.Id && s.EndedAt == null).ToListAsync(cancellationToken))
            {
                End(session, "replaced", now);
            }

            db.SecondFactorChanges.Add(new SecondFactorChange { Id = Guid.CreateVersion7(), UserId = user.Id, Kind = SecondFactorChange.Removed, ChangedBy = adminId, ChangedAt = now });
            Record("second_factor.remove", now, clientAddress, subject: user.Id, actor: adminId);
            Audit(AuditAction.SecondFactorRemove, adminId, target: user.Id);
        }

        await SaveAndCommitAsync(cancellationToken);
        return AdminCredentialOutcome.Done;
    }

    // ---- 部品 ----

    /// <summary>ログインで、照合とロックの間にパスワードが変わったときに照合し直す回数の上限（#147）。</summary>
    private const int MaxPasswordChangeRetries = 3;

    /// <summary>
    /// 作業の単位のトランザクションの外で照合する（呼ぶ側が、開いていないことを守る。#147）。照合した保存値と、
    /// 古い形式なら新しい形式で作り直した値（仮のパスワードの間は作らない）を返す。
    /// </summary>
    private PasswordCheck VerifyOutsideTransaction(LoginCandidate account, string? password)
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
    /// 管理者の資格情報の操作の始まり（staff-administration.md 6.4・7.1）。医療機関ごとの勧告ロックを取り、対象の利用者を見つけ、対象と操作した人の
    /// 行をロックしてから、操作した人と対象を読み直す。断るときは利用者を返さず、理由を返す（作業の単位は閉じてある）。順は、
    /// 対象が見えない → 操作した人がもう使える管理者でない（拒否を記録）→ 自分が対象（拒否を記録）→ 無効の人。
    /// <para>
    /// なりすましの防止は「もう一方をこの管理者が行ったか」を行から読んで決めるので、ロックの前に読んだ値で決めると、
    /// 同じ管理者が再設定と2つ目の要素の登録を同時に送ったときに、どちらも相手の書く前の行を見て通ってしまう
    /// （PR #125 のレビュー S-1）。ロックの後に読めば、後の要求は先の要求の確定した値を見る（READ COMMITTED でも、
    /// ロックを待った後の文は待った相手の確定を見る）。
    /// </para>
    /// </summary>
    private async Task<(AdminCredentialOutcome Refusal, UserAccount? User)> FindAndLockAsync(UserId adminId, LoginId target, bool selfAllowed, CancellationToken cancellationToken)
    {
        await guard.BeginAsync(cancellationToken);
        var ids = await db.Users.AsNoTracking().Where(u => u.LoginId == target).Select(u => u.Id).ToListAsync(cancellationToken);
        if (ids.Count == 0)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return (AdminCredentialOutcome.NotFound, null);
        }

        var userId = ids.Single();
        if (!await guard.LockUsersAsync(adminId, userId, cancellationToken))
        {
            await guard.DenyAsync(Operation.UserCredentialsUpdate, adminId);
            return (AdminCredentialOutcome.NotAllowed, null);
        }

        if (userId == adminId && !selfAllowed)
        {
            // 1人の管理者が自分の資格情報を付け替えられると、置いていったセッションだけで乗っ取りを固定できる（8.1、#85 の F2）。
            await guard.DenyAsync(Operation.UserCredentialsUpdate, adminId);
            return (AdminCredentialOutcome.SelfTarget, null);
        }

        var user = await db.Users.SingleAsync(u => u.Id == userId, cancellationToken);
        if (user.UsageStatus == UsageStatuses.Disabled)
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return (AdminCredentialOutcome.UserDisabled, null);
        }

        return (AdminCredentialOutcome.Done, user);
    }

    // 次の2つは、職員の一覧が押す前の予告（docs/specs/staff-administration.md 10.1 の credentialActions）を作るときにも使う。判定を2か所に書かない。

    /// <summary>いまの2つ目の要素の鍵を登録したのが、この管理者か。</summary>
    internal static bool SecondFactorWasEnrolledBy(UserAccount user, UserId adminId) =>
        user.SecondFactorSecret is not null && user.SecondFactorEnrolledBy == adminId;

    /// <summary>いま有効な仮のパスワードを発行したのが、この管理者か。</summary>
    internal static bool TemporaryPasswordWasIssuedBy(UserAccount user, UserId adminId, DateTimeOffset now) =>
        user.MustChangePassword && user.TemporaryUntil > now && user.TemporaryIssuedBy == adminId;

    /// <summary>
    /// その接続元の続けての失敗を1回数え、設定の回数に達したら、その接続元からのその利用者の試行を止める（NFR-005 の1・3、12.5節）。
    /// 失敗そのものの記録は呼ぶ側が残す。監査ログの種類は、ログインなら auth の連鎖、パスワードの変更（認証後）なら audit の連鎖
    /// （1つのトランザクションに両方の連鎖を積まない。audit-integrity-chain.md 4節）。
    /// </summary>
    private void RegisterSourceFailure(UserAccount user, SourceRow row, AuthPolicy policy, DateTimeOffset now, string? clientAddress, AuditAction lockout)
    {
        row.ConsecutiveFailures++;
        row.LastFailureAt = now;
        if (row.ConsecutiveFailures >= policy.LockoutFailureCount)
        {
            row.LockedUntil = now + policy.LockoutDuration;
            row.ConsecutiveFailures = 0;
            Record("account.lockout", now, clientAddress, subject: user.Id, scope: LockoutScope.Source);
            Audit(lockout, user.Id);
            LogLockedOut(logger, user.Id.Value);
        }
    }

    /// <summary>
    /// なじみのない接続元からの失敗の合計を1回数え、数え始めから設定の時間の間に設定の回数の2倍に達したら、なじみのない接続元からの
    /// その利用者のログインを止める（12.5節。窓は固定：過ぎた後の最初の失敗から数え直す）。ログインの失敗だけが呼ぶ。
    /// </summary>
    private void RegisterUnfamiliarFailure(UserAccount user, AuthPolicy policy, DateTimeOffset now, string? clientAddress)
    {
        if (user.UnfamiliarWindowStartedAt is not { } started || now - started >= policy.LockoutDuration)
        {
            user.UnfamiliarWindowStartedAt = now;
            user.UnfamiliarFailureCount = 0;
        }

        user.UnfamiliarFailureCount++;
        if (user.UnfamiliarFailureCount >= policy.LockoutFailureCount * LoginProtection.UnfamiliarMultiplier)
        {
            user.UnfamiliarLockedUntil = now + policy.LockoutDuration;
            user.UnfamiliarFailureCount = 0;
            user.UnfamiliarWindowStartedAt = null;
            Record("account.lockout", now, clientAddress, subject: user.Id, scope: LockoutScope.Unfamiliar);
            Audit(AuditAction.AccountLockout, user.Id);
            LogLockedOut(logger, user.Id.Value);
        }
    }

    /// <summary>
    /// 期限の過ぎたロックを外し、回数を0に戻して、範囲つきの解除を記録する（期限の後の最初の試行で。NFR-005 の3、12.5節）。
    /// </summary>
    private void ReleaseExpiredLocks(UserAccount user, SourceRow row, DateTimeOffset now, string? clientAddress, AuditAction expired)
    {
        if (row.LockedUntil is { } sourceUntil && sourceUntil <= now)
        {
            row.LockedUntil = null;
            row.ConsecutiveFailures = 0;
            Record("account.unlock", now, clientAddress, subject: user.Id, scope: LockoutScope.Source);
            Audit(expired, user.Id);
        }

        if (user.UnfamiliarLockedUntil is { } unfamiliarUntil && unfamiliarUntil <= now)
        {
            user.UnfamiliarLockedUntil = null;
            user.UnfamiliarFailureCount = 0;
            user.UnfamiliarWindowStartedAt = null;
            Record("account.unlock", now, clientAddress, subject: user.Id, scope: LockoutScope.Unfamiliar);
            Audit(expired, user.Id);
        }
    }

    /// <summary>
    /// 管理者のロック解除（12.6節）。パスワード・仮の値・2つ目の要素・セッションは変えない。何かが解けたときだけ記録する（二重送信で増えない）。
    /// 対象が見えない（存在しない・別の医療機関）なら NotFound で何も変えない。結果には、L2 のなじみの接続元の記憶に入れ直すための、
    /// 30日以内に成功した接続元を返す（記録の有無にかかわらず毎回）。
    /// </summary>
    public async Task<AdminCredentialResult<IReadOnlyList<(SourceKey Source, DateTimeOffset LastSuccessAt)>>> UnlockAsync(UserId adminId, LoginId target, string? clientAddress, CancellationToken cancellationToken)
    {
        // 利用者の行を、接続元の行より先にロックする（ログインと同じ順。7.5節）。自分のロックの解除は、資格情報を変えないので断らない。
        var (refusal, user) = await FindAndLockAsync(adminId, target, selfAllowed: true, cancellationToken);
        if (user is null)
        {
            return AdminCredentialResult<IReadOnlyList<(SourceKey, DateTimeOffset)>>.Refused(refusal);
        }

        var now = clock.GetUtcNow();
        if (await LoginLocks.ClearAsync(unitOfWork, user, now, cancellationToken))
        {
            Record("account.unlock", now, clientAddress, subject: user.Id, actor: adminId);
            Audit(AuditAction.AccountUnlock, adminId, target: user.Id);
            LogUnlocked(logger, adminId.Value, user.Id.Value);
        }

        var familiar = new List<(SourceKey, DateTimeOffset)>();
        await using (var command = Command(FamiliarSourcesOfUserSql))
        {
            command.Parameters.AddWithValue("user", user.Id.Value);
            command.Parameters.AddWithValue("since", now - LoginProtection.FamiliarFor);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                familiar.Add((SourceKey.FromStored(reader.GetFieldValue<System.Net.IPNetwork>(0)), reader.GetFieldValue<DateTimeOffset>(1)));
            }
        }

        await SaveAndCommitAsync(cancellationToken);
        return AdminCredentialResult<IReadOnlyList<(SourceKey, DateTimeOffset)>>.Done(familiar);
    }

    /// <summary>ログインの候補の利用者（照合に要る列だけ）。</summary>
    private sealed record LoginCandidate(UserId Id, string PasswordHash, bool MustChangePassword);

    /// <summary>tx1：ログインIDで利用者を引く（いまの医療機関の行だけ。未設定なら0行）。</summary>
    private Task<LoginCandidate?> FindLoginCandidateAsync(LoginId loginId, CancellationToken cancellationToken) =>
        ReadCandidateAsync(FindLoginCandidateSql, "login", loginId.Value, tenantContext.Current?.Value ?? NoTenant, cancellationToken);

    /// <summary>tx2：利用者の行をロックして読む（いなければ0行）。</summary>
    private Task<LoginCandidate?> LockLoginCandidateAsync(UserId id, CancellationToken cancellationToken) =>
        ReadCandidateAsync(LockLoginCandidateSql, "id", id.Value, tenant: null, cancellationToken);

    private async Task<LoginCandidate?> ReadCandidateAsync(string sql, string parameter, object value, Guid? tenant, CancellationToken cancellationToken)
    {
        await using var command = Command(sql);
        if (tenant is { } tenantValue)
        {
            command.Parameters.AddWithValue("tenant", tenantValue);
        }

        command.Parameters.AddWithValue(parameter, value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new LoginCandidate(new UserId(reader.GetGuid(0)), reader.GetString(1), reader.GetBoolean(2))
            : null;
    }

    /// <summary>（利用者、接続元の鍵）の行。読み取りとロックは SQL で行い、変えた値は <see cref="WriteSourceRowAsync"/> で書く。</summary>
    private sealed class SourceRow(UserId user, SourceKey source)
    {
        public UserId User { get; } = user;

        public SourceKey Source { get; } = source;

        public int ConsecutiveFailures { get; set; }

        public DateTimeOffset? LockedUntil { get; set; }

        public DateTimeOffset? LastFailureAt { get; set; }

        public DateTimeOffset? LastSuccessAt { get; set; }

        /// <summary>DB に行がある（false はメモリ上の空の行。なじみのない接続元のロックで断るときだけ使い、書かない）。</summary>
        public bool Stored { get; init; } = true;

        public bool IsLocked(DateTimeOffset now) => LockedUntil > now;

        /// <summary>その利用者がこの接続元からログインに成功したのが30日以内（12.5節）。</summary>
        public bool IsFamiliar(DateTimeOffset now) => LastSuccessAt is { } at && now - at < LoginProtection.FamiliarFor;
    }

    /// <summary>接続元の行を FOR UPDATE でロックして読む（12.7節の2の共通の並びの最後の文）。なければ null。</summary>
    private async Task<SourceRow?> LockSourceRowAsync(UserId user, SourceKey source, CancellationToken cancellationToken)
    {
        await using var command = Command(LockSourceRowSql);
        command.Parameters.AddWithValue("user", user.Value);
        command.Parameters.AddWithValue("source", source.Network);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new SourceRow(user, source)
        {
            ConsecutiveFailures = reader.GetInt32(0),
            LockedUntil = reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1),
            LastFailureAt = reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2),
            LastSuccessAt = reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3),
        };
    }

    private async Task InsertSourceRowAsync(TenantId tenant, UserId user, SourceKey source, CancellationToken cancellationToken)
    {
        await using var command = Command(InsertSourceRowSql);
        command.Parameters.AddWithValue("tenant", tenant.Value);
        command.Parameters.AddWithValue("user", user.Value);
        command.Parameters.AddWithValue("source", source.Network);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// 行のない接続元の行を作ってロックして引く（同時の最初の失敗で一意制約の違反にしないよう、作ってからもう一度ロックして引く）。
    /// ただし、その利用者になじみのない接続元のロックが効いているときは作らず、メモリ上の空の行（回数0、期限なし、時刻なし）を返す
    /// （#188、login-source-cleanup.md 6.2節、authentication.md 12.9節）。行のない接続元は必ずなじみでなく接続元のロックもないので、
    /// その試行はなじみのない接続元のロックで断られ、回数も期限も動かない。作っても空の行が残るだけで、接続元を変える攻撃で表が増え続ける。
    /// 期限の過ぎたロック（<c>unfamiliar_locked_until &lt;= now</c>）なら作る（解除の記録は呼ぶ側の <see cref="ReleaseExpiredLocks"/> が残す）。
    /// 利用者の行はロック済みであること（同じ利用者の試行は順に並ぶ）。
    /// </summary>
    private async Task<SourceRow> CreateSourceRowUnlessLockedAsync(TenantId tenant, UserAccount user, SourceKey source, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (user.UnfamiliarLockedUntil > now)
        {
            return new SourceRow(user.Id, source) { Stored = false };
        }

        await InsertSourceRowAsync(tenant, user.Id, source, cancellationToken);
        return await LockSourceRowAsync(user.Id, source, cancellationToken)
               ?? throw new InvalidOperationException("接続元の行を作れませんでした。");
    }

    private async Task WriteSourceRowAsync(SourceRow row, CancellationToken cancellationToken)
    {
        if (!row.Stored)
        {
            throw new InvalidOperationException("DB にない接続元の行は書けません。");
        }

        await using var command = Command(WriteSourceRowSql);
        command.Parameters.AddWithValue("failures", row.ConsecutiveFailures);
        command.Parameters.Add(new NpgsqlParameter("locked", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = (object?)row.LockedUntil ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("failed", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = (object?)row.LastFailureAt ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("succeeded", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = (object?)row.LastSuccessAt ?? DBNull.Value });
        command.Parameters.AddWithValue("user", row.User.Value);
        command.Parameters.AddWithValue("source", row.Source.Network);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    // CA2100 抑制の理由：sql の呼び出し元は、このクラスの定数の SQL だけ（Command( を grep で確認）。外からの入力は入らない。値はパラメータで渡す。
#pragma warning disable CA2100
    private NpgsqlCommand Command(string sql) =>
        new(sql, (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
#pragma warning restore CA2100

    /// <summary>利用者がいないときの照合（ダミーとの照合。同じ手間をかける）。</summary>
    private PasswordCheck VerifyDummyOutsideTransaction(string? password)
    {
        if (unitOfWork.IsActive)
        {
            throw new InvalidOperationException("パスワードの照合は、作業の単位のトランザクションの外で行います（#147）。");
        }

        PasswordPolicy.VerifyAgainstDummy(password);
        return new PasswordCheck(string.Empty, false, null);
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

    private void Record(string action, DateTimeOffset now, string? clientAddress, UserId? subject = null, UserId? actor = null, Guid? session = null, Guid? passwordReset = null, LockoutScope? scope = null) =>
        db.Events.Add(new AuthEvent
        {
            Id = Guid.CreateVersion7(), OccurredAt = now, Action = action, SubjectUserId = subject, ActorUserId = actor,
            SessionId = session, PasswordResetId = passwordReset, ClientAddress = clientAddress, LockoutScope = scope,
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

    [LoggerMessage(EventId = 8306, Level = LogLevel.Information, Message = "管理者 {AdminId} が利用者 {UserId} の失敗のロックを解きました。")]
    private static partial void LogUnlocked(ILogger logger, Guid adminId, Guid userId);

    [LoggerMessage(EventId = 8305, Level = LogLevel.Warning, Message = "管理者 {AdminId} が利用者 {UserId} のパスワードの再設定と2つ目の要素の登録を続けて行おうとしたため、拒みました（別の管理者が行う）。")]
    private static partial void LogImpersonationGuard(ILogger logger, Guid adminId, Guid userId);
}

/// <summary>管理者による資格情報の操作の結果。</summary>
internal sealed record AdminCredentialResult<T>(AdminCredentialOutcome Outcome, T Value)
{
    public static AdminCredentialResult<T> Refused(AdminCredentialOutcome outcome) => new(outcome, default!);

    public static AdminCredentialResult<T> Done(T value) => new(AdminCredentialOutcome.Done, value);
}

internal enum AdminCredentialOutcome
{
    Done,

    /// <summary>対象が見えない（存在しない・別の医療機関）。</summary>
    NotFound,

    /// <summary>同じ管理者が、同じ利用者の再設定と2つ目の要素の登録を続けて行おうとした。</summary>
    NeedsAnotherAdmin,

    /// <summary>ロックの後に見ると、操作した人がもう使える管理者でないか、要求のセッションが終わっていた（拒否の記録は残した）。</summary>
    NotAllowed,

    /// <summary>自分の資格情報を、管理者の操作で変えようとした（拒否の記録は残した。staff-administration.md 8.1）。</summary>
    SelfTarget,

    /// <summary>対象が無効の人（staff-administration.md 7.3）。</summary>
    UserDisabled,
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
