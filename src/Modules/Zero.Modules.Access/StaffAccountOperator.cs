using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;
using Zero.Modules.Tenancy;

namespace Zero.Modules.Access;

/// <summary>
/// 運用者のコマンド <c>--unlock-user</c>・<c>--recover-admin</c>・<c>--disable-user</c>・<c>--reactivate-user</c> の処理
/// （#84 の実装D、docs/specs/staff-administration.md 12節）。所有者の接続で動き、監査の行為者は system。HTTP の口にしない。
/// <list type="bullet">
/// <item>どの変更も、職員の管理と同じ勧告ロック（7.1 の1）を取ってから条件を読み直し、1つのトランザクションで、変更・理由の行・監査を残す。</item>
/// <item>断るときは <see cref="InvalidOperationException"/>（引数の形の誤りは <see cref="ArgumentException"/>）で、何も変えない。
/// 断る文には、渡された値（パスワード・利用者ID・理由・アドレス）を入れない：打つ場所を間違えたパスワードが、標準エラーや端末の記録に残らないように。</item>
/// <item>internal にして Zero.Api にだけ見せる。</item>
/// </list>
/// </summary>
internal static class StaffAccountOperator
{
    /// <summary>
    /// 勧告ロックなどを待つ上限。画面の操作の5秒では、乗っ取った側が要求を送り続けて列を伸ばすだけで、復旧のコマンドが時間切れになりうる。
    /// </summary>
    private const string LockTimeout = "60s";

    private const string TrustSourceSql = """
        INSERT INTO access.login_source_state (tenant_id, user_id, source, last_success_at) VALUES (@tenant, @user, @source, @now)
        ON CONFLICT (tenant_id, user_id, source) DO UPDATE SET last_success_at = EXCLUDED.last_success_at
        """;

    /// <summary>
    /// 職員1人の今の状態と、最後の利用状態の変更。運用者が、だれのことか・だれがいつ止めたかを見るための値（秘密は含まない）。
    /// 氏名と理由は職員が決めた文字なので、端末に出すときは無害にする。
    /// </summary>
    public sealed record Person(
        Guid UserId, string LoginId, string DisplayName, IReadOnlyList<string> Roles, int RolesRevision, string UsageStatus, int UsageRevision, string CredentialStatus,
        SelfApprovalOperator.UsageChange? LastUsageChange)
    {
        public bool IsAdmin => Roles.Contains(StaffRoles.Name(StaffRole.Admin), StringComparer.Ordinal);
    }

    /// <summary>残した監査の記録1件（連鎖 audit の番号と日時）。</summary>
    public sealed record AuditReceipt(string Action, long Sequence, DateTimeOffset OccurredAt);

    /// <summary>無効にする・戻すコマンドの結果。</summary>
    public sealed record UsageResult(Person Before, IReadOnlyList<AuditReceipt> Audit);

    /// <summary>ロックの解除の結果。<paramref name="Released"/> は、効いていたロックが解けたか。</summary>
    public sealed record UnlockResult(Person Target, bool Released, string? TrustedSource, IReadOnlyList<AuditReceipt> Audit);

    /// <summary>復旧の結果。<paramref name="Suspended"/> は止めた人、<paramref name="AlreadyStopped"/> は初めから止まっていて何も変えなかった人。</summary>
    public sealed record RecoverResult(
        Person Before, string OtpAuthUri, DateTimeOffset TemporaryUntil, IReadOnlyList<Person> Suspended, IReadOnlyList<Person> AlreadyStopped, IReadOnlyList<AuditReceipt> Audit);

    // ---- 変える前に見せる・確かめる（ロックを持たない） ----

    /// <summary>対象の人を読む。いなければ（別の医療機関の人も）断る。</summary>
    public static Task<Person> FindAsync(string ownerConnectionString, TenantId tenant, string loginId, CancellationToken cancellationToken) =>
        RunAsync(ownerConnectionString, tenant, locked: false, async work => (await work.LoadAsync([(loginId, "対象の利用者")], cancellationToken))[0].Person, cancellationToken);

    /// <summary>無効にしてよいかを先に確かめる（打ち直しを求める前に断るため。書く直前に、ロックの後でもう一度確かめる）。</summary>
    public static Task EnsureCanDisableAsync(string ownerConnectionString, TenantId tenant, Person person, CancellationToken cancellationToken) =>
        RunAsync(ownerConnectionString, tenant, locked: false, async work =>
        {
            await work.EnsureUsableAdminRemainsAsync(new UserId(person.UserId), cancellationToken);
            return true;
        }, cancellationToken);

    /// <summary>復旧してよいかを、パスワードを求める前に確かめ、戻す人と止める人を返す（書く直前に、ロックの後でもう一度確かめる）。</summary>
    public static Task<(Person Target, IReadOnlyList<Person> Suspend)> PreviewRecoveryAsync(
        string ownerConnectionString, TenantId tenant, string loginId, IReadOnlyList<string> suspend, CancellationToken cancellationToken) =>
        RunAsync(ownerConnectionString, tenant, locked: false, async work =>
        {
            var (target, others) = await work.LoadRecoveryAsync(loginId, suspend, cancellationToken);
            await StaffDoor.RequireRecoveryOrOpenAsync(work.UnitOfWork, tenant, target.User.Id, cancellationToken);
            return (target.Person, (IReadOnlyList<Person>)others.Select(o => o.Person).ToList());
        }, cancellationToken);

    /// <summary>無効から戻してよい人か（管理者でなく、無効）。違えば断る。</summary>
    public static void EnsureCanReactivate(Person person)
    {
        if (person.UsageStatus != UsageStatuses.Disabled)
        {
            throw new InvalidOperationException("この人は無効ではありません。利用停止中の人は、管理者の画面で停止を解除してください。何も変えていません。");
        }

        if (person.IsAdmin)
        {
            throw new InvalidOperationException("管理者の職種がある人は、前のパスワードと鍵のままでは戻せません。--recover-admin を使ってください。何も変えていません。");
        }
    }

    // ---- 変える ----

    /// <summary>
    /// ロックを解く。<paramref name="trust"/> があれば、その接続元を「なじみの接続元」にする（認めたことは、解除とは別の符号でも監査に残す）。
    /// ロックが掛かっていない人にも通し、理由の行と監査を毎回残す。資格情報・セッション・利用状態は変えない。
    /// </summary>
    public static Task<UnlockResult> UnlockAsync(string ownerConnectionString, TenantId tenant, string loginId, IPAddress? trust, string reason, CancellationToken cancellationToken)
    {
        var trimmed = SelfApprovalOperator.RequireReason(reason);
        SourceKey? source = trust is null ? null : SourceKey.From(trust);
        return RunAsync(ownerConnectionString, tenant, locked: true, async work =>
        {
            var (user, person) = (await work.LoadAsync([(loginId, "対象の利用者")], cancellationToken))[0];
            if (person.UsageStatus != UsageStatuses.Active)
            {
                throw new InvalidOperationException("この人は利用停止中か無効なので、ロックを解いても使えません。先に、有効に戻してください。何も変えていません。");
            }

            var released = await LoginLocks.ClearAsync(work.UnitOfWork, user, work.Now, cancellationToken);
            if (source is { } key)
            {
                await using var command = new NpgsqlCommand(TrustSourceSql, (NpgsqlConnection)work.UnitOfWork.Connection, (NpgsqlTransaction)work.UnitOfWork.Transaction);
                command.Parameters.AddWithValue("tenant", tenant.Value);
                command.Parameters.AddWithValue("user", user.Id.Value);
                command.Parameters.AddWithValue("source", key.Network);
                command.Parameters.AddWithValue("now", work.Now);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            var action = await work.AddActionAsync(user.Id, OperatorAccountAction.Unlocked, source?.Network, trimmed, cancellationToken);
            work.Record(AuditAction.UserUnlockedByOperator, action);
            if (source is not null)
            {
                work.Record(AuditAction.UserSourceTrustedByOperator, action);
            }

            await work.CommitAsync(cancellationToken);
            return new UnlockResult(person, released, source?.ToString(), await work.ReadReceiptsAsync([action], cancellationToken));
        }, cancellationToken);
    }

    /// <summary>
    /// 管理者を戻す：有効にし、仮のパスワードと新しい2つ目の要素の鍵に替え、ロックを解き、セッションを終える。同じトランザクションで
    /// <paramref name="suspend"/> の人を止める（分けると、間に、止める前の人が戻した人をまた止められる。12節）。すでに止まっている人には何も足さない。
    /// </summary>
    public static async Task<RecoverResult> RecoverAdminAsync(
        string ownerConnectionString, TenantId tenant, TenantCode tenantCode, string loginId, IReadOnlyList<string> suspend, string password, string reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenantCode);
        var trimmed = SelfApprovalOperator.RequireReason(reason);
        var hash = PasswordPolicy.Hash(password); // 時間がかかるので、ロックを取る前に済ませる
        var secret = OneTimeCode.NewSecret();
        return await RunAsync(ownerConnectionString, tenant, locked: true, async work =>
        {
            var ((user, person), others) = await work.LoadRecoveryAsync(loginId, suspend, cancellationToken);
            var door = await StaffDoor.RequireRecoveryOrOpenAsync(work.UnitOfWork, tenant, user.Id, cancellationToken);
            if (PasswordPolicy.Validate(password, user.LoginId, user.DisplayName) is { } weak)
            {
                throw new InvalidOperationException(weak + "何も変えていません。");
            }

            var action = await work.AddActionAsync(user.Id, OperatorAccountAction.Recovered, null, trimmed, cancellationToken);
            work.Record(AuditAction.AdminRecovered, action);
            var firstKey = user.SecondFactorSecret is null;
            var until = work.Now + AuthPolicy.TemporaryPasswordLifetime;
            user.PasswordHash = hash;
            user.MustChangePassword = true;
            user.TemporaryUntil = until;
            user.TemporaryIssuedBy = null; // 運用者が出した。鍵の登録者も同じ
            user.SecondFactorSecret = secret;
            user.SecondFactorEnrolledBy = null;
            user.SecondFactorLastStep = null;
            user.CredentialRevision++; // 戻す前に出ていたこの人の申請を、承認できなくする（4.3 の順4）
            await LoginLocks.ClearAsync(work.UnitOfWork, user, work.Now, cancellationToken);
            foreach (var session in await work.Db.Sessions.Where(s => s.UserId == user.Id && s.EndedAt == null).ToListAsync(cancellationToken))
            {
                session.EndedAt = work.Now;
                session.EndReason = "password_reset";
            }

            work.Db.SecondFactorChanges.Add(new SecondFactorChange
            {
                Id = Guid.CreateVersion7(), UserId = user.Id, Kind = firstKey ? SecondFactorChange.Enrolled : SecondFactorChange.ReEnrolled, OperatorActionId = action, ChangedAt = work.Now,
            });
            if (user.UsageStatus != UsageStatuses.Active)
            {
                await work.ApplyUsageAsync(user, UsageStatuses.Active, trimmed, cancellationToken);
            }

            var (stopped, already) = (new List<Person>(), new List<Person>());
            foreach (var (other, before) in others)
            {
                if (other.UsageStatus == UsageStatuses.Active)
                {
                    await work.ApplyUsageAsync(other, UsageStatuses.Suspended, trimmed, cancellationToken);
                    stopped.Add(before);
                }
                else
                {
                    already.Add(before);
                }
            }

            // 戻した環境の門が閉じている間に戻した管理者は、この回の見直し役として入れる（db-backup-restore.md 6.2、#1643）。
            await door.RecordReviewerAsync(work.UnitOfWork, tenant, user.Id, cancellationToken);

            // 戻した人は使える管理者なので、ここで止めた人が管理者でも、使える管理者は0人にならない（4.2 の1）。
            await work.CommitAsync(cancellationToken);
            return new RecoverResult(
                person, OneTimeCode.OtpAuthUri(secret, tenantCode.Value, user.LoginId), until, stopped, already, await work.ReadReceiptsAsync([action, .. work.UsageChanges], cancellationToken));
        }, cancellationToken);
    }

    /// <summary>無効にする。<paramref name="confirmed"/> は運用者が見て打ち直した状態で、ロックの後に違っていれば断る。</summary>
    public static Task<UsageResult> DisableAsync(string ownerConnectionString, TenantId tenant, Person confirmed, string reason, CancellationToken cancellationToken) =>
        ChangeUsageAsync(ownerConnectionString, tenant, confirmed, UsageStatuses.Disabled, reason,
            (work, person) => work.EnsureUsableAdminRemainsAsync(new UserId(person.UserId), cancellationToken), cancellationToken);

    /// <summary>無効から有効に戻す。資格情報は変えない。<paramref name="confirmed"/> は <see cref="DisableAsync"/> と同じ。</summary>
    public static Task<UsageResult> ReactivateAsync(string ownerConnectionString, TenantId tenant, Person confirmed, string reason, CancellationToken cancellationToken) =>
        ChangeUsageAsync(ownerConnectionString, tenant, confirmed, UsageStatuses.Active, reason,
            (_, person) =>
            {
                EnsureCanReactivate(person);
                return Task.CompletedTask;
            }, cancellationToken);

    private static Task<UsageResult> ChangeUsageAsync(
        string ownerConnectionString, TenantId tenant, Person confirmed, string status, string reason, Func<Work, Person, Task> ensure, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(confirmed);
        var trimmed = SelfApprovalOperator.RequireReason(reason);
        return RunAsync(ownerConnectionString, tenant, locked: true, async work =>
        {
            var (user, person) = (await work.LoadAsync([(confirmed.LoginId, "対象の利用者")], cancellationToken))[0];
            if (person.UserId != confirmed.UserId || person.UsageRevision != confirmed.UsageRevision || person.RolesRevision != confirmed.RolesRevision)
            {
                throw new InvalidOperationException("確かめている間に、この人の利用状態か職種が変わりました。何も変えていません。もう一度、初めから確かめてください。");
            }

            await ensure(work, person);
            await work.ApplyUsageAsync(user, status, trimmed, cancellationToken);
            await work.CommitAsync(cancellationToken);
            return new UsageResult(person, await work.ReadReceiptsAsync(work.UsageChanges, cancellationToken));
        }, cancellationToken);
    }

    /// <summary>
    /// 1つの完全なアドレスとして読む。範囲（<c>/24</c>）・省略した書き方（<c>192.0.2</c>。<see cref="IPAddress.Parse(string)"/> は別のアドレスとして読む）・
    /// 角括弧やポート・ゾーンのついた書き方は断る。
    /// </summary>
    public static IPAddress RequireOneAddress(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var shaped = text.All(c => char.IsAsciiHexDigit(c) || c is '.' or ':');
        return shaped && IPAddress.TryParse(text, out var address) && (address.AddressFamily == AddressFamily.InterNetworkV6 || address.ToString() == text)
            ? address
            : throw new ArgumentException("--trust-source には、1つの完全な IP アドレスを指定してください（例：192.0.2.10）。範囲や省略した書き方は使えません。何も変えていません。");
    }

    // ---- 共通 ----

    /// <summary>
    /// 1回のコマンドの作業。<paramref name="locked"/> なら、7.1 の1の勧告ロックを取ってから <paramref name="work"/> を行う。コミットしなければ取り消す。
    /// DB の失敗は、値の入りうる元の文を出さず、SQLSTATE だけの文にして断る。
    /// </summary>
    private static async Task<T> RunAsync<T>(string ownerConnectionString, TenantId tenant, bool locked, Func<Work, Task<T>> work, CancellationToken cancellationToken)
    {
        Work? state = null;
        try
        {
            await using var services = AccessOperator.OwnerServices(ownerConnectionString);
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await unitOfWork.BeginAsync(cancellationToken);
            if (locked)
            {
                await using (var command = new NpgsqlCommand("SELECT set_config('lock_timeout', @timeout, true)", (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction))
                {
                    command.Parameters.AddWithValue("timeout", LockTimeout);
                    await command.ExecuteScalarAsync(cancellationToken);
                }

                await AdminOperationGuard.LockTenantAsync(unitOfWork, tenant, cancellationToken);
            }

            // 時刻はロックの後に読む（履歴の順と時刻の順をそろえる。7.1）。
            state = new Work(
                scope.ServiceProvider.GetRequiredService<AccessDbContext>(), unitOfWork, scope.ServiceProvider.GetRequiredService<IAuditRecorder>(), tenant, TimeProvider.System.GetUtcNow(), locked);
            var result = await work(state);
            if (!state.Committed)
            {
                await unitOfWork.RollbackAsync(cancellationToken); // 読んだだけ
            }

            return result;
        }
        catch (CommitOutcomeUnknownException ex)
        {
            throw new InvalidOperationException("DB との接続が切れて、変わったかどうかが分かりません。職員の今の状態を確かめてから、もう一度使ってください。", ex);
        }
        catch (Exception ex) when (ex is DbUpdateException or NpgsqlException)
        {
            var code = ((ex as PostgresException) ?? (ex.InnerException as PostgresException))?.SqlState;
            throw new InvalidOperationException(
                $"DB の処理に失敗しました（{(code is null ? "接続の失敗" : "SQLSTATE " + code)}）。"
                + (state is { Committed: true } ? "変更は済んでいます。職員の今の状態を確かめてください。" : "何も変えていません。時間をおいて、もう一度使ってください。"), ex);
        }
    }

    private sealed class Work(AccessDbContext db, IUnitOfWork unitOfWork, IAuditRecorder audit, TenantId tenant, DateTimeOffset now, bool locked)
    {
        public AccessDbContext Db => db;

        public IUnitOfWork UnitOfWork => unitOfWork;

        public DateTimeOffset Now => now;

        /// <summary>コミットしたか。した後の失敗を「何も変えていません」と言わないための印。</summary>
        public bool Committed { get; private set; }

        /// <summary>このコマンドで足した、利用状態の履歴の行。</summary>
        public List<Guid> UsageChanges { get; } = [];

        /// <summary>
        /// 指定した利用者を、指定した順で読む。ロックつきなら、利用者の行を ID の順にロックしてから読む（7.1 の3）。
        /// 見つからなければ、どの引数の人かを順番で言って断る（打たれた値は文に入れない）。
        /// </summary>
        public async Task<IReadOnlyList<(UserAccount User, Person Person)>> LoadAsync(IReadOnlyList<(string LoginId, string Label)> people, CancellationToken cancellationToken)
        {
            var ids = new List<UserId>();
            foreach (var (text, label) in people)
            {
                var id = LoginId.TryParse(text, out var login)
                    ? await db.Users.AsNoTracking().Where(u => u.TenantId == tenant && u.LoginId == login).Select(u => (UserId?)u.Id).SingleOrDefaultAsync(cancellationToken)
                    : null;
                ids.Add(id ?? throw new InvalidOperationException($"{label}が、この医療機関に見つかりません。何も変えていません。"));
            }

            if (locked)
            {
                await AdminOperationGuard.LockUserRowsAsync(unitOfWork, ids, cancellationToken);
            }

            var result = new List<(UserAccount, Person)>();
            foreach (var id in ids)
            {
                var user = await db.Users.SingleAsync(u => u.Id == id, cancellationToken);
                var staff = await db.Staff.AsNoTracking().SingleAsync(s => s.UserId == id, cancellationToken);
                var change = await db.UserUsageChanges.AsNoTracking().Where(c => c.UserId == id).OrderByDescending(c => c.Revision).FirstOrDefaultAsync(cancellationToken);
                var by = change?.ChangedBy is { } actor ? (await db.Users.AsNoTracking().Where(u => u.Id == actor).Select(u => u.LoginId).SingleAsync(cancellationToken)).Value : null;
                result.Add((user, new Person(
                    id.Value, user.LoginId.Value, user.DisplayName, staff.Roles, staff.RolesRevision, user.UsageStatus, user.UsageRevision, user.CredentialStatus,
                    change is null ? null : new SelfApprovalOperator.UsageChange(change.StatusAfter, change.ChangedAt, by, change.Reason))));
            }

            return result;
        }

        /// <summary>復旧の対象と、一緒に止める人（重なりは1人にまとめる）を読み、断る条件を確かめる。</summary>
        public async Task<((UserAccount User, Person Person) Target, IReadOnlyList<(UserAccount User, Person Person)> Suspend)> LoadRecoveryAsync(
            string loginId, IReadOnlyList<string> suspend, CancellationToken cancellationToken)
        {
            var people = await LoadAsync(
                [(loginId, "対象の利用者"), .. suspend.Select((s, i) => (s, $"--suspend の {(i + 1).ToString(CultureInfo.InvariantCulture)} 番目の利用者"))], cancellationToken);
            var target = people[0];
            if (!target.Person.IsAdmin)
            {
                throw new InvalidOperationException("この人には管理者の職種がありません。無効にした職員を戻すには --reactivate-user、ロックを解くには --unlock-user を使ってください。何も変えていません。");
            }

            switch (target.User.CredentialStatus)
            {
                case CredentialStatuses.AwaitingReissue:
                    throw new InvalidOperationException("取り込んだ後の、再発行を待つ管理者です。--reissue-imported-admin を使ってください。何も変えていません。");
                case CredentialStatuses.NotIssued:
                    throw new InvalidOperationException(
                        "登録したばかりで、最初のパスワードと鍵がまだそろっていない管理者です。最初の資格情報は、2人の管理者が分けて渡します（staff-administration.md 8.2節）。"
                        + "ほかの管理者が入れないなら、先にその人を戻してください。何も変えていません。");
            }

            if (people.Skip(1).Any(p => p.User.Id == target.User.Id))
            {
                throw new InvalidOperationException("戻す人自身を --suspend に指定しています。何も変えていません。");
            }

            return (target, people.Skip(1).DistinctBy(p => p.User.Id).ToList());
        }

        /// <summary>この人を止めても、使える管理者（4.2）が1人以上残るか。残らなければ断る。</summary>
        public async Task EnsureUsableAdminRemainsAsync(UserId person, CancellationToken cancellationToken)
        {
            if (!await AdminOperationGuard.UsableAdmins(db, now).AnyAsync(u => u.Id != person, cancellationToken))
            {
                throw new InvalidOperationException("無効にすると、使える管理者がいなくなります。先に、ほかの管理者を --recover-admin で戻してください。何も変えていません。");
            }
        }

        /// <summary>理由の行を足して保存する。鍵の記録がこの行を指す外部キーは EF のモデルにないので、先に入れる。</summary>
        public async Task<Guid> AddActionAsync(UserId user, string kind, IPNetwork? trusted, string reason, CancellationToken cancellationToken)
        {
            var action = new OperatorAccountAction { Id = Guid.CreateVersion7(), UserId = user, Kind = kind, TrustedSource = trusted, Reason = reason, PerformedAt = now };
            db.OperatorAccountActions.Add(action);
            await db.SaveChangesAsync(cancellationToken);
            return action.Id;
        }

        /// <summary>監査に積む。行為者は入れない（system になる）。理由・アドレスも入れない。</summary>
        public void Record(AuditAction action, Guid target) =>
            audit.Record(new AuditEvent(action, AuditOutcome.Succeeded) { Target = new AuditTarget(AuditTargetType.OperatorAccountAction, AuditTargetId.From(target)) });

        public async Task ApplyUsageAsync(UserAccount user, string status, string reason, CancellationToken cancellationToken)
        {
            await StaffUsageService.ApplyAsync(db, audit, user, status, changedBy: null, reason, now, approver: null, ApprovalKinds.Operator, requestId: null, cancellationToken);
            UsageChanges.Add(db.UserUsageChanges.Local.Single(c => c.UserId == user.Id && c.Revision == user.UsageRevision).Id);
        }

        public async Task CommitAsync(CancellationToken cancellationToken)
        {
            await db.SaveChangesAsync(cancellationToken);
            await unitOfWork.CommitAsync(cancellationToken);
            Committed = true;
        }

        /// <summary>
        /// 残した監査の記録の番号と日時（運用の記録との突き合わせに出す。12節）。コミットの後に読む。読めなくても変更は済んでいるので、
        /// 失敗にせず空を返す（復旧では、ここで止まると、もう有効になった鍵を渡せない）。
        /// </summary>
        public async Task<IReadOnlyList<AuditReceipt>> ReadReceiptsAsync(IReadOnlyCollection<Guid> targets, CancellationToken cancellationToken)
        {
            try
            {
                await unitOfWork.BeginAsync(cancellationToken);
                var receipts = new List<AuditReceipt>();
                await using (var command = new NpgsqlCommand(
                    "SELECT action, chain_seq, occurred_at FROM audit.audit_entry WHERE tenant_id = @tenant AND target_id = ANY(@targets) ORDER BY chain_seq",
                    (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction))
                {
                    command.Parameters.AddWithValue("tenant", tenant.Value);
                    command.Parameters.AddWithValue("targets", targets.ToArray());
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        receipts.Add(new AuditReceipt(reader.GetString(0), reader.GetInt64(1), new DateTimeOffset(reader.GetFieldValue<DateTime>(2), TimeSpan.Zero)));
                    }
                }

                await unitOfWork.RollbackAsync(cancellationToken);
                return receipts;
            }
            catch (NpgsqlException)
            {
                return [];
            }
        }
    }
}
