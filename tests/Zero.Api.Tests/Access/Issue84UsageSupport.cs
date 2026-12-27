using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.Patients;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Access;

// 職員の利用状態（#84 の実装A。docs/specs/staff-administration.md 21節の A の行、ADR-0065）の受入テストの共通部分。
// 実装より先に、実装者とは別に書いている（qa）。HTTP の API と DB の表だけを通して確かめ、まだない型は使わない。
//
// 設計メモに名前がなく、ここで置いた推測（違っていたら、実装のPRで名前だけを合わせる。確かめる中身は変えない）：
//   - 履歴の応答は、変更ごとの行の並びを持つ（項目名は決めつけず、応答の本文に理由と状態が出ることだけを見る）
//   - 「作らない」移り変わり（無効からの戻し・無効から停止・同じ状態）を求めたときの応答の番号は設計メモにない。4xx であることと、何も変わらないことだけを見る
// 架空のデータだけを使う。

/// <summary>利用者の利用状態と2つの版番号（access.user_account）。</summary>
public sealed record UsageState(string Status, int Revision, int CredentialRevision);

/// <summary>利用状態の履歴の1行（access.user_usage_change）。</summary>
public sealed record UsageChange(Guid Id, int Revision, string Before, string After, string ActorKind, string? ChangedBy, string ApprovalKind, Guid? ChangeRequestId, Guid? ApprovedBy, string Reason);

/// <summary>利用状態の API と DB の読み書き。ほかのモジュールの試験の土台からも使えるように、継承でなく関数で置く。</summary>
public static class StaffUsage
{
    public const string Active = "active";
    public const string Suspended = "suspended";
    public const string Disabled = "disabled";

    /// <summary>セッションを終えた理由（設計メモ 7.3）。</summary>
    public const string EndReason = "usage_stopped";

    /// <summary>理由の既定の文（架空）。</summary>
    public const string Reason = "端末の紛失のため（試験）";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>利用状態を変える（POST。staff.manage）。</summary>
    public static string Path(Guid staffId) => $"/api/admin/staff/{staffId}/usage";

    /// <summary>利用状態の履歴（GET。staff.read）。</summary>
    public static string HistoryPath(Guid staffId) => $"/api/admin/staff/{staffId}/usage/history";

    public static string UnlockPath(string userId) => $"/api/admin/users/{Uri.EscapeDataString(userId)}/unlock";

    public static string SecondFactorPath(string userId) => $"{AuthApi.EnrollSecondFactor}/{Uri.EscapeDataString(userId)}";

    public static Task<HttpResponseMessage> SendAsync(Browser admin, Guid staffId, string status, int usageRevision, string reason = Reason) =>
        admin.PostAsync(Path(staffId), new { status, reason, usageRevision });

    /// <summary>今の版番号で変え、200 と、新しい状態・1つ増えた版番号が返ることまで確かめる。</summary>
    public static async Task<UsageState> ChangeOkAsync(ZeroApiFactory root, Browser admin, Guid staffId, string status, string reason = Reason)
    {
        var before = await StateAsync(root, staffId);
        using var response = await SendAsync(admin, staffId, status, before.Revision, reason);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{before.Status} → {status} が {(int)response.StatusCode}：{text}");
        var json = JsonNode.Parse(text)!;
        Assert.Equal(status, (string?)json["usageStatus"]);
        Assert.Equal(before.Revision + 1, (int)json["usageRevision"]!);
        var after = await StateAsync(root, staffId);
        Assert.Equal(before with { Status = status, Revision = before.Revision + 1 }, after); // 資格情報の版は、利用状態の変更では動かない
        return after;
    }

    public static Task<UsageState> SuspendOkAsync(ZeroApiFactory root, Browser admin, Guid staffId) => ChangeOkAsync(root, admin, staffId, Suspended);

    public static Task<UsageState> ResumeOkAsync(ZeroApiFactory root, Browser admin, Guid staffId) => ChangeOkAsync(root, admin, staffId, Active, "見つかったため（試験）");

    /// <summary>管理者でない人を、1人の管理者で無効にする（停止を経る。4.1）。</summary>
    public static async Task<UsageState> DisableOkAsync(ZeroApiFactory root, Browser admin, Guid staffId)
    {
        if ((await StateAsync(root, staffId)).Status == Active) await SuspendOkAsync(root, admin, staffId);
        return await ChangeOkAsync(root, admin, staffId, Disabled, "退職のため（試験）");
    }

    public static async Task<UsageState> StateAsync(ZeroApiFactory root, Guid staffId)
    {
        await using var connection = await OpenAdminAsync(root);
        await using var command = new NpgsqlCommand(
            "SELECT u.usage_status, u.usage_revision, u.credential_revision FROM access.staff s JOIN access.user_account u ON u.tenant_id = s.tenant_id AND u.id = s.user_id WHERE s.id = @s", connection);
        command.Parameters.AddWithValue("s", staffId);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct), $"職員 {staffId} の行がない");
        return new UsageState(reader.GetString(0), reader.GetInt32(1), reader.GetInt32(2));
    }

    /// <summary>履歴の全部の行（版番号の順）。変えた人は利用者ID。</summary>
    public static async Task<IReadOnlyList<UsageChange>> ChangesAsync(ZeroApiFactory root, Guid staffId)
    {
        await using var connection = await OpenAdminAsync(root);
        await using var command = new NpgsqlCommand(
            """
            SELECT c.id, c.revision, c.status_before, c.status_after, c.actor_kind, a.login_id, c.approval_kind, c.change_request_id, c.approved_by, c.reason
            FROM access.user_usage_change c
            JOIN access.staff s ON s.tenant_id = c.tenant_id AND s.user_id = c.user_id
            LEFT JOIN access.user_account a ON a.tenant_id = c.tenant_id AND a.id = c.changed_by
            WHERE s.id = @s ORDER BY c.revision
            """, connection);
        command.Parameters.AddWithValue("s", staffId);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<UsageChange>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(new UsageChange(
                reader.GetGuid(0), reader.GetInt32(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetGuid(7), reader.IsDBNull(8) ? null : reader.GetGuid(8), reader.GetString(9)));
        }

        return rows;
    }

    public static async Task<Guid> UserIdAsync(ZeroApiFactory root, Guid staffId) =>
        (Guid)(await ScalarAsync(root, "SELECT user_id FROM access.staff WHERE id = @s", ("s", staffId)))!;

    public static async Task<long> LiveSessionsAsync(ZeroApiFactory root, Guid staffId) =>
        (long)(await ScalarAsync(root, "SELECT count(*) FROM access.session x JOIN access.staff s ON s.tenant_id = x.tenant_id AND s.user_id = x.user_id WHERE s.id = @s AND x.ended_at IS NULL", ("s", staffId)))!;

    /// <summary>終わったセッションの理由（終わった順）。</summary>
    public static async Task<IReadOnlyList<string>> EndReasonsAsync(ZeroApiFactory root, Guid staffId)
    {
        await using var connection = await OpenAdminAsync(root);
        await using var command = new NpgsqlCommand(
            "SELECT x.end_reason FROM access.session x JOIN access.staff s ON s.tenant_id = x.tenant_id AND s.user_id = x.user_id WHERE s.id = @s AND x.ended_at IS NOT NULL ORDER BY x.created_at, x.id", connection);
        command.Parameters.AddWithValue("s", staffId);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(Ct)) rows.Add(reader.GetString(0));
        return rows;
    }

    /// <summary>資格情報の今の値（ハッシュ・鍵・状態・資格情報の版・終わっていないセッションの数）をつないだもの。値そのものは比べるだけで、失敗の文に出さない。</summary>
    public static async Task<string> CredentialsAsync(ZeroApiFactory root, Guid staffId) =>
        (string)(await ScalarAsync(root,
            """
            SELECT md5(concat_ws('|', coalesce(u.password_hash, '-'), coalesce(encode(u.second_factor_secret, 'hex'), '-'), u.credential_status, u.must_change_password::text)) || '/' || u.credential_revision || '/' ||
                   (SELECT count(*) FROM access.session x WHERE x.tenant_id = u.tenant_id AND x.user_id = u.id AND x.ended_at IS NULL)
            FROM access.staff s JOIN access.user_account u ON u.tenant_id = s.tenant_id AND u.id = s.user_id WHERE s.id = @s
            """, ("s", staffId)))!;

    /// <summary>
    /// 「使える管理者」（設計メモ 4.2）の数。実装の数え方を使わず、試験の中で数える。
    /// <paramref name="now"/> を渡すと、仮のパスワードの期限が切れた人を数えない（HZ-804 の決定。実装Bから）。
    /// </summary>
    public static async Task<long> UsableAdminsAsync(ZeroApiFactory root, Guid tenant, DateTimeOffset? now = null) =>
        (long)(await ScalarAsync(root,
            """
            SELECT count(*) FROM access.staff s JOIN access.user_account u ON u.tenant_id = s.tenant_id AND u.id = s.user_id
            WHERE s.tenant_id = @t AND 'admin' = ANY (s.roles) AND u.usage_status = 'active' AND u.credential_status = 'active' AND u.password_hash IS NOT NULL AND u.second_factor_secret IS NOT NULL
              AND (@any OR u.temporary_until IS NULL OR u.temporary_until > @n)
            """, ("t", tenant), ("any", now is null), ("n", (now ?? DateTimeOffset.UnixEpoch).UtcDateTime)))!;

    /// <summary>
    /// 有効な利用者を、運用者の承認で無効にした状態を DB に作る。実装Aでは、管理者の職種がある人を無効にする API の道がまだない（実装B）ので、
    /// 「無効の管理者」を要る試験だけが使う。今の状態と履歴の最後の行が合う形で書く（不変条件5）。セッションも終える（不変条件4）。
    /// </summary>
    public static async Task DisableByOperatorInDbAsync(ZeroApiFactory root, Guid staffId)
    {
        await using var connection = await OpenAdminAsync(root);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var insert = new NpgsqlCommand(
            """
            INSERT INTO access.user_usage_change (id, tenant_id, user_id, revision, status_before, status_after, actor_kind, changed_by, approval_kind, change_request_id, approved_by, reason, changed_at)
            SELECT gen_random_uuid(), u.tenant_id, u.id, u.usage_revision + 1, u.usage_status, 'disabled', 'operator', NULL, 'operator', NULL, NULL, '退職のため（試験の準備）', now()
            FROM access.staff s JOIN access.user_account u ON u.tenant_id = s.tenant_id AND u.id = s.user_id WHERE s.id = @s
            """, connection, transaction))
        {
            insert.Parameters.AddWithValue("s", staffId);
            Assert.Equal(1, await insert.ExecuteNonQueryAsync(Ct));
        }

        await using (var update = new NpgsqlCommand(
            """
            UPDATE access.user_account u SET usage_status = 'disabled', usage_revision = u.usage_revision + 1
            FROM access.staff s WHERE s.tenant_id = u.tenant_id AND s.user_id = u.id AND s.id = @s
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("s", staffId);
            Assert.Equal(1, await update.ExecuteNonQueryAsync(Ct));
        }

        await using (var end = new NpgsqlCommand(
            """
            UPDATE access.session x SET ended_at = now(), end_reason = 'usage_stopped'
            FROM access.staff s WHERE s.tenant_id = x.tenant_id AND s.user_id = x.user_id AND s.id = @s AND x.ended_at IS NULL
            """, connection, transaction))
        {
            end.Parameters.AddWithValue("s", staffId);
            await end.ExecuteNonQueryAsync(Ct);
        }

        await transaction.CommitAsync(Ct);
    }

    public static async Task<object?> ScalarAsync(ZeroApiFactory root, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await OpenAdminAsync(root);
        return await IsolationDb.ScalarAsync(connection, sql, null, parameters);
    }

    public static async Task<int> ExecAsync(ZeroApiFactory root, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await OpenAdminAsync(root);
        return await IsolationDb.ExecAsync(connection, sql, null, parameters);
    }

    public static async Task<NpgsqlConnection> OpenAdminAsync(ZeroApiFactory root)
    {
        var connection = new NpgsqlConnection(root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        return connection;
    }

    // ---- 判定の部品 ----

    /// <summary>応答の番号と、問題の種類（type の末尾の符号）を確かめる。</summary>
    public static async Task<JsonNode> AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == status, $"{(int)status} {code} のはずが {(int)response.StatusCode}：{text}");
        var json = JsonNode.Parse(text)!;
        Assert.EndsWith(":" + code, (string?)json["type"], StringComparison.Ordinal);
        return json;
    }

    public static void AssertRefused(HttpResponseMessage response, string because) =>
        Assert.True((int)response.StatusCode is >= 400 and < 500, $"{because}：断られるはずが {(int)response.StatusCode}");
}

/// <summary>
/// 医療機関ごとの勧告ロック（設計メモ 7.1 の1。職種・利用状態・管理者による資格情報の操作が最初に取る）を、試験の接続で握る。
/// 要求を1つずつ列に並べてから放し、「どちらが先か」を決められる。破棄で放す。
/// </summary>
public sealed class StaffOperationGate : IAsyncDisposable
{
    private readonly ZeroApiFactory _root;
    private readonly NpgsqlConnection _connection;
    private readonly NpgsqlTransaction _transaction;

    private StaffOperationGate(ZeroApiFactory root, NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        _root = root;
        _connection = connection;
        _transaction = transaction;
    }

    public static async Task<StaffOperationGate> HoldAsync(ZeroApiFactory root, Guid tenant)
    {
        var connection = await StaffUsage.OpenAdminAsync(root);
        var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await IsolationDb.ScalarAsync(connection, "SELECT pg_advisory_xact_lock(hashtextextended('access.staff.roles:' || @tenant, 0))", transaction, ("tenant", tenant.ToString()));
        return new StaffOperationGate(root, connection, transaction);
    }

    /// <summary>この DB で勧告ロックを待っている接続が <paramref name="count"/> になるまで待つ。その前に要求が終わったら false（ロックを取らずに進んだ）。</summary>
    public async Task<bool> WaitForWaitersAsync(int count, Task request)
    {
        await using var watcher = await StaffUsage.OpenAdminAsync(_root);
        for (var i = 0; i < 1200; i++)
        {
            var waiting = (long)(await IsolationDb.ScalarAsync(
                watcher, "SELECT count(*) FROM pg_locks l JOIN pg_database d ON d.oid = l.database WHERE d.datname = current_database() AND l.locktype = 'advisory' AND NOT l.granted"))!;
            if (waiting >= count) return true;
            if (request.IsCompleted) return false;
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        return false;
    }

    public async Task ReleaseAsync() => await _transaction.CommitAsync(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync()
    {
        await _transaction.DisposeAsync();
        await _connection.DisposeAsync();
    }
}

/// <summary>利用状態の試験の土台。管理者2人と、診療中の医師・看護師がいる架空の医療機関を作る。</summary>
public abstract class Issue84UsageTestBase : PatientsTestBase
{
    protected const string SelfTarget = "self-target";
    protected const string SuspendFirst = "suspend-first";
    protected const string UserDisabled = "user-disabled";
    protected const string LastAdmin = "last-admin";
    protected const string NeedsAnotherAdmin = "needs-another-admin";
    protected const string RevisionMismatch = "revision-mismatch";

    /// <summary>利用状態を変える操作（設計メモ 6.1）。拒否の記録に残る符号。</summary>
    protected const string ManageOperation = "staff.manage";

    protected const string ReadOperation = "staff.read";

    /// <summary>資格情報の操作の拒否の記録に残る符号（今あるもの）。</summary>
    protected const string CredentialOperation = "user.credentials.update";

    protected static readonly object ResetBody = new { identityVerificationMethod = "窓口で職員証を確認（試験）" };

    /// <summary>医療機関と、ログインした管理者A。管理者は A の1人だけ。</summary>
    protected async Task<(TestTenant Tenant, Browser Admin, TestStaff AdminStaff)> OneAdminAsync(string code = "kakuu-84", string name = "架空八四医院")
    {
        var tenant = await CreateTenantAsync(code, name);
        var (admin, staff) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        return (tenant, admin, staff);
    }

    protected Task<UsageState> StateAsync(TestStaff staff) => StaffUsage.StateAsync(Root, staff.StaffId);

    protected Task<IReadOnlyList<UsageChange>> ChangesAsync(TestStaff staff) => StaffUsage.ChangesAsync(Root, staff.StaffId);

    protected Task<UsageState> SuspendOkAsync(Browser admin, TestStaff staff) => StaffUsage.SuspendOkAsync(Root, admin, staff.StaffId);

    protected Task<UsageState> ResumeOkAsync(Browser admin, TestStaff staff) => StaffUsage.ResumeOkAsync(Root, admin, staff.StaffId);

    protected Task<UsageState> DisableOkAsync(Browser admin, TestStaff staff) => StaffUsage.DisableOkAsync(Root, admin, staff.StaffId);

    /// <summary>もう一度、新しいブラウザでログインする（同じワンタイムコードは使い回せないので、30秒進める）。</summary>
    protected async Task<(Browser Browser, HttpStatusCode Status, string Body)> TryLoginAsync(TestUser user)
    {
        Clock.Advance(TimeSpan.FromSeconds(30));
        var browser = NewBrowser();
        using var response = await browser.LoginAsync(user, Clock.GetUtcNow());
        return (browser, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    protected async Task<Browser> LoginAgainOkAsync(TestUser user)
    {
        var (browser, status, body) = await TryLoginAsync(user);
        Assert.True(status == HttpStatusCode.OK, $"{user.UserId} がログインできるはずが {(int)status}：{body}");
        return browser;
    }

    /// <summary>
    /// 再設定で受け取った仮のパスワードでログインする。資格情報が正しくても、答えは 200 でなく 403 `passwordChangeRequired` で、
    /// 新しいパスワードを決めるためだけのセッションになる（docs/specs/authentication.md の応答の表、NFR-006 の2）。
    /// </summary>
    protected async Task<Browser> LoginWithTemporaryPasswordAsync(TestUser user)
    {
        var (browser, status, body) = await TryLoginAsync(user);
        Assert.True(status == HttpStatusCode.Forbidden && RequiresPasswordChange(body), $"{user.UserId} の仮のパスワードでのログインが、新しいパスワードを求める 403 でなく {(int)status}");
        return browser;
    }

    protected static bool RequiresPasswordChange(string body) => JsonNode.Parse(body)?["passwordChangeRequired"]?.GetValue<bool>() == true;

    protected static async Task<HttpStatusCode> SessionStatusAsync(Browser browser)
    {
        using var response = await browser.GetAsync(AuthApi.Session);
        return response.StatusCode;
    }

    /// <summary>要求をした人・操作ごとの拒否の記録の数。</summary>
    protected async Task<int> DeniedCountAsync(TestTenant tenant, string operation, TestStaff actor) =>
        (await ReadDeniedRecordsAsync(tenant)).Count(d => d.Operation == operation && d.Actor == actor.User.UserId);

    protected static Task<HttpResponseMessage> ResetAsync(Browser admin, TestStaff target) =>
        admin.PostAsync(AuthApi.AdminResetPassword(target.User.UserId), ResetBody);

    /// <summary>2つ目の要素の登録・再登録。本人確認の方法は実装Cで必須になるので、先に付けておく。</summary>
    protected static Task<HttpResponseMessage> EnrolAsync(Browser admin, TestStaff target) =>
        admin.SendAsync(HttpMethod.Put, StaffUsage.SecondFactorPath(target.User.UserId), ResetBody);

    protected static Task<HttpResponseMessage> RemoveFactorAsync(Browser admin, TestStaff target) =>
        admin.SendAsync(HttpMethod.Delete, StaffUsage.SecondFactorPath(target.User.UserId));

    protected static Task<HttpResponseMessage> UnlockAsync(Browser admin, TestStaff target) =>
        admin.PostAsync(StaffUsage.UnlockPath(target.User.UserId));

    /// <summary>監査ログの行の数（操作の符号・操作した人・対象の ID を照らす）。</summary>
    protected async Task<long> AuditRowsAsync(TestTenant tenant, string action, Guid actorUserId, Guid targetId) =>
        (long)(await StaffUsage.ScalarAsync(Root,
            "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = @a AND actor_user_id = @u AND target_id::text = @g",
            ("t", tenant.Id), ("a", action), ("u", actorUserId), ("g", targetId.ToString())))!;

    protected async Task<long> AuditCountAsync(TestTenant tenant, string action) =>
        (long)(await StaffUsage.ScalarAsync(Root, "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = @a", ("t", tenant.Id), ("a", action)))!;
}
