using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;

namespace Zero.Api.Tests.Access;

// 運用者のコマンド（#84 の実装D。docs/specs/staff-administration.md 12節・19節の SA-40〜SA-44・21節の D の行）の受入テストの共通部分。
// 実装より先に、実装者とは別に書いている（qa）。運用者のコマンドの入口（OperatorCommands.TryRunAsync。今ある）・HTTP の API・DB の表だけを通して確かめ、まだない型は使わない。
// 設計メモになくてここで置いた前提は、設計メモ 21.5節に書いた（違っていたら、試験とその節を一緒に直す）。
//
// 時計：運用者のコマンドは本物の時計で動き、試験のアプリは止まった時計（2026-12-02 から）で動く。本物の時計のほうが進んでいるので、
// コマンドが出した仮のパスワードは試験の中で期限が切れず、API が出した仮のパスワードは、コマンドから見ると期限が切れている。
// 架空のデータだけを使う。

/// <summary>運用者がアカウントに行ったことの1行（access.operator_account_action。5.10節）。</summary>
public sealed record OperatorAction(Guid Id, Guid UserId, string Kind, string? TrustedSource, string Reason);

/// <summary>運用者のコマンドを呼ぶ・残したものを読む関数。</summary>
public static class StaffOperator
{
    public const string Unlock = "--unlock-user";
    public const string Recover = "--recover-admin";
    public const string Reactivate = "--reactivate-user";
    public const string Disable = "--disable-user";
    public const string AllowSelfApproval = "--allow-self-approval";

    /// <summary>監査の符号（13節）。</summary>
    public const string UnlockedAction = "user.unlocked_by_operator";
    public const string SourceTrustedAction = "user.source_trusted_by_operator";
    public const string RecoveredAction = "admin.recovered";

    /// <summary>理由。監査や出力に出たかを探せるよう、ほかに現れない印を入れておく。</summary>
    public const string ReasonMark = "試験の印ZR";
    public const string Reason = "院長から電話。折り返して本人と確かめた（" + ReasonMark + "）";

    /// <summary>復旧のときに標準入力で渡す仮のパスワード（架空）。</summary>
    public const string Temporary = "Kakuu-Pass-Recover2026x";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>コマンドを呼ぶ。コマンドとして認識されなければ（実装がまだない）、その旨で落とす。</summary>
    public static async Task<(int Exit, string Output)> RunAsync(ZeroApiFactory root, TextReader input, params string[] args)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Zero"] = root.Database.ConnectionString, ["ConnectionStrings:ZeroMigration"] = root.Database.OwnerConnectionString,
        }).Build();
        var output = new StringWriter();
        var exit = await OperatorCommands.TryRunAsync(args, configuration, TestHostEnvironment.Testing, input, output, Ct);
        Assert.True(exit.HasValue, $"運用者のコマンド {args[0]} が認識されない（通常の起動に回った）");
        return (exit.Value, output.ToString());
    }

    public static Task<(int Exit, string Output)> RunAsync(ZeroApiFactory root, string input, params string[] args) => RunAsync(root, new StringReader(input), args);

    /// <summary>対象の利用者IDを打ち直して、無効にする・戻す。</summary>
    public static Task<(int Exit, string Output)> ConfirmedAsync(ZeroApiFactory root, string command, TestTenant tenant, string userId) =>
        RunAsync(root, userId + "\n", command, tenant.Code, userId, "--reason", Reason);

    public static async Task<string> ConfirmedOkAsync(ZeroApiFactory root, string command, TestStaff target)
    {
        var (exit, output) = await ConfirmedAsync(root, command, target.User.Tenant, target.User.UserId);
        Assert.True(exit == 0, $"{command} が {exit} で終わった：{output}");
        return output;
    }

    /// <summary>管理者を戻し、出た鍵を持つ利用者（仮のパスワード）を返す。</summary>
    public static async Task<(TestUser User, string Output)> RecoverOkAsync(ZeroApiFactory root, TestStaff target, params TestStaff[] suspend)
    {
        var (exit, output) = await RecoverAsync(root, target, Temporary, suspend);
        Assert.True(exit == 0, $"{Recover} が {exit} で終わった：{output}");
        return (target.User with { Password = Temporary, SecondFactorSecret = TenantExportTestBase.Base32Decode(KeyOf(output)) }, output);
    }

    public static Task<(int Exit, string Output)> RecoverAsync(ZeroApiFactory root, TestStaff target, string password, params TestStaff[] suspend) =>
        RunAsync(root, password + "\n", [Recover, target.User.Tenant.Code, target.User.UserId, .. suspend.SelectMany(s => new[] { "--suspend", s.User.UserId }), "--reason", Reason]);

    /// <summary>出力の otpauth の行の鍵（Base32）。行がちょうど1つあることも確かめる。</summary>
    public static string KeyOf(string output)
    {
        var line = Assert.Single(output.Split('\n').Select(l => l.Trim()), l => l.StartsWith("otpauth://totp/", StringComparison.Ordinal));
        var key = Regex.Match(line, "[?&]secret=([A-Za-z2-7]+)");
        Assert.True(key.Success, "otpauth の行に鍵がない");
        return key.Groups[1].Value;
    }

    /// <summary>
    /// 医療機関の職員に関わる行の全部と、運用者のコマンドが残す監査の行の数をまとめた値。断られたコマンドで何も変わらないこと・別の医療機関が変わらないことの確かめ用。
    /// 値そのものは出さない（資格情報を含むため、ハッシュ値で比べる）。
    /// </summary>
    public static async Task<string> SnapshotAsync(ZeroApiFactory root, Guid tenant) =>
        (string)(await StaffUsage.ScalarAsync(root,
            """
            SELECT concat_ws(' ',
              'user:' || (SELECT md5(coalesce(string_agg(to_jsonb(x)::text, '|' ORDER BY x.id), '')) FROM access.user_account x WHERE tenant_id = @t),
              'staff:' || (SELECT md5(coalesce(string_agg(to_jsonb(x)::text, '|' ORDER BY x.id), '')) FROM access.staff x WHERE tenant_id = @t),
              'session:' || (SELECT md5(coalesce(string_agg(to_jsonb(x)::text, '|' ORDER BY x.id), '')) FROM access.session x WHERE tenant_id = @t),
              'source:' || (SELECT md5(coalesce(string_agg(to_jsonb(x)::text, '|' ORDER BY x.user_id, x.source), '')) FROM access.login_source_state x WHERE tenant_id = @t),
              'usage:' || (SELECT count(*) FROM access.user_usage_change WHERE tenant_id = @t), 'roles:' || (SELECT count(*) FROM access.staff_role_change WHERE tenant_id = @t),
              'policy:' || (SELECT count(*) FROM access.approval_policy_change WHERE tenant_id = @t), 'factor:' || (SELECT count(*) FROM access.second_factor_change WHERE tenant_id = @t),
              'reset:' || (SELECT count(*) FROM access.password_reset WHERE tenant_id = @t), 'decision:' || (SELECT count(*) FROM access.staff_change_decision WHERE tenant_id = @t),
              'operator:' || (SELECT count(*) FROM access.operator_account_action WHERE tenant_id = @t),
              'audit:' || (SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action IN
                ('user.unlocked_by_operator', 'user.source_trusted_by_operator', 'admin.recovered', 'staff.suspended', 'staff.resumed', 'staff.disabled', 'staff.reactivated', 'approval_policy.changed')))
            """, ("t", tenant)))!;

    /// <summary>解除・復旧の理由の行（5.10節。残した順）。</summary>
    public static async Task<IReadOnlyList<OperatorAction>> ActionsAsync(ZeroApiFactory root, TestTenant tenant)
    {
        await using var connection = await StaffUsage.OpenAdminAsync(root);
        await using var command = new NpgsqlCommand(
            "SELECT id, user_id, kind, trusted_source::text, reason FROM access.operator_account_action WHERE tenant_id = @t ORDER BY performed_at, id", connection);
        command.Parameters.AddWithValue("t", tenant.Id);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<OperatorAction>();
        while (await reader.ReadAsync(Ct)) rows.Add(new OperatorAction(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetString(4)));
        return rows;
    }

    /// <summary>
    /// 解除・復旧の理由の行が、この理由で1行だけ残り（名指しした人・コマンドの種類・認めた接続元も合う）、監査の対象がその行であること（5.10・13節）。行を返す。
    /// <paramref name="trusted"/> は、`--trust-source` で認めた接続元の、保存の形。
    /// </summary>
    public static async Task<OperatorAction> AssertActionAuditedAsync(ZeroApiFactory root, TestStaff target, string command, string? output, string reason = Reason, string? trusted = null)
    {
        var tenant = target.User.Tenant;
        var row = Assert.Single(await ActionsAsync(root, tenant), r => r.Reason == reason);
        var (kind, action) = command == Unlock ? ("unlocked", UnlockedAction) : ("recovered", RecoveredAction);
        Assert.Equal((await StaffUsage.UserIdAsync(root, target.StaffId), kind, trusted), (row.UserId, row.Kind, row.TrustedSource));
        await AssertAuditedAsync(root, tenant, action, row.Id, output);
        return row;
    }

    /// <summary>
    /// 監査に、この操作が1行だけ、行為者 system で残り、その連鎖の番号と日時（秒まで、協定世界時）が出力にあること。
    /// <paramref name="target"/> は、利用状態の変更なら履歴の行、解除・復旧なら理由の行（5.10・13節）。
    /// </summary>
    public static async Task AssertAuditedAsync(ZeroApiFactory root, TestTenant tenant, string action, Guid target, string? output)
    {
        var row = await StaffUsage.ScalarAsync(root,
            """
            SELECT string_agg(concat_ws('|', chain_seq, to_char(occurred_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS'), actor_kind, coalesce(actor_user_id::text, '-'), outcome), ' ; ')
            FROM audit.audit_entry WHERE tenant_id = @t AND action = @a AND target_id = @g
            """, ("t", tenant.Id), ("a", action), ("g", target)) as string;
        Assert.True(row is not null, $"監査に {action} がない（対象が違う場合もここで落ちる）");
        var columns = row.Split('|');
        Assert.True(columns.Length == 5, $"{action} が2行以上ある");
        Assert.Equal(("system", "-", "succeeded"), (columns[2], columns[3], columns[4]));
        if (output is null) return;
        Assert.Matches($@"(?<!\d){columns[0]}(?!\d)", output);
        Assert.Contains(columns[1], output, StringComparison.Ordinal);
    }

    /// <summary>この職員の、最後の利用状態の変更の行が、運用者のコマンドで残したものであること。行を返す。</summary>
    public static async Task<UsageChange> AssertLastChangeByOperatorAsync(ZeroApiFactory root, TestStaff target, string before, string after)
    {
        var last = (await StaffUsage.ChangesAsync(root, target.StaffId))[^1];
        Assert.Equal((before, after, "operator", null, "operator", null, null, Reason),
            (last.Before, last.After, last.ActorKind, last.ChangedBy, last.ApprovalKind, last.ChangeRequestId, last.ApprovedBy, last.Reason));
        var now = await StaffUsage.StateAsync(root, target.StaffId);
        Assert.Equal((after, last.Revision), (now.Status, now.Revision)); // 今の状態と履歴の最後が合う（不変条件5）
        return last;
    }

    /// <summary>監査の書き込みを、この DB でだけ失敗させる（途中で止まった場合）。</summary>
    public static Task<int> BreakAuditAsync(ZeroApiFactory root) => StaffUsage.ExecAsync(root,
        """
        CREATE FUNCTION audit.zz_test_refuse() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'audit is broken for the test'; END $$;
        CREATE TRIGGER zz_test_refuse BEFORE INSERT ON audit.audit_entry FOR EACH ROW EXECUTE FUNCTION audit.zz_test_refuse();
        """);

    public static Task<int> RepairAuditAsync(ZeroApiFactory root) => StaffUsage.ExecAsync(root, "DROP TRIGGER zz_test_refuse ON audit.audit_entry");
}

/// <summary>打ち直しを待つ間に、別の人が操作した場面を作る入力。最初に読まれたときに操作を行い、その後で1行を返す。</summary>
public sealed class DuringPrompt(Func<Task> action, string line) : TextReader
{
    private bool _done;

    /// <summary>打ち直しを1回でも求められたか。</summary>
    public bool WasAsked => _done;

    public override async Task<string?> ReadLineAsync()
    {
        if (_done) return null;
        _done = true;
        await action();
        return line;
    }

    public override async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken) => await ReadLineAsync();

    public override string? ReadLine() => throw new InvalidOperationException("この試験の入力は、非同期に読む（今ある運用者のコマンドと同じ）。");
}

/// <summary>運用者のコマンドの試験の土台。</summary>
public abstract class Issue84OperatorTestBase : Issue84ApprovalTestBase
{
    protected const string OtherClinic = "kakuu-85";

    protected Task<string> SnapshotAsync(TestTenant tenant) => StaffOperator.SnapshotAsync(Root, tenant.Id);

    /// <summary>この医療機関だけにいる3人目の管理者（ログイン済み）。止めた人・残る人の役に使う。</summary>
    protected Task<(Browser Browser, TestStaff Staff)> ThirdAdminAsync(TestTenant tenant) => LoggedInAsync(tenant, "test-admin-03", Role.Admin);

    /// <summary>復旧で出た仮のパスワードで入り、自分のパスワードに変えて入り直す。</summary>
    protected async Task<(Browser Browser, TestUser User)> ComeBackAsync(TestUser recovered)
    {
        var temporary = await LoginWithTemporaryPasswordAsync(recovered);
        using (var change = await temporary.PostAsync(AuthApi.ChangePassword, new { currentPassword = recovered.Password, newPassword = NewOne }))
            Assert.True(change.IsSuccessStatusCode, $"最初のパスワードの変更が {(int)change.StatusCode}");
        var own = recovered with { Password = NewOne };
        return (await LoginAgainOkAsync(own), own);
    }

    protected async Task AssertCannotLoginAsync(TestUser user, string because)
    {
        var (_, status, _) = await TryLoginAsync(user);
        Assert.True(status == HttpStatusCode.Unauthorized, $"{because}：401 のはずが {(int)status}");
    }

    /// <summary>誤ったパスワードで続けて失敗し、正しくても入れない状態（失敗のロック）にする。</summary>
    protected async Task LockByFailuresAsync(TestUser user)
    {
        for (var i = 0; i < 5; i++)
        {
            Clock.Advance(TimeSpan.FromSeconds(1));
            using var wrong = await NewBrowser().LoginAsync(user, Clock.GetUtcNow(), password: Wrong);
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        await AssertCannotLoginAsync(user, "ロックの準備");
    }
}
