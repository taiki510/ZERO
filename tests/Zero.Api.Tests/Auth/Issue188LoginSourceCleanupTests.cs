using System.Net;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Zero.Api.Tests.TenantIsolation;
using Zero.Kernel.Identifiers;

namespace Zero.Api.Tests.Auth;

/// <summary>
/// ログインの接続元の記録（access.login_source_state）の古い行の片付け（#188、リスクA）の受入試験。
/// 実装より先に、実装者とは別に qa が書いた（設計メモ docs/specs/login-source-cleanup.md、ADR-0021、
/// #188 のコメントの「設計メモへの反映の推奨」(1)〜(7) を含む）。実装前なので、実装が要る試験には Status=Pending を付けている。
/// 名前の Issue188_N は #188 の受入条件の番号（1 片付けと記録、2 消えない行、3 医療機関の範囲、4 ロック中の利用者への失敗、5 架空データ）。
///
/// 設計メモが決めていない点（推測して置いた。実装で形が違えば、下の「片付けの口」の一箇所だけを直す）：
/// 片付けの内部の口の名前と引数。メモ 8.1節は「医療機関1つ分を片付ける口と、全体を1回まわす口」としか書かない。
/// ここでは Zero.Modules.Access の internal な型 LoginSourceStateCleanup（IHostedService として登録される）に、
/// 医療機関1つ分の CleanTenantAsync(TenantId, int 1回のトランザクションの上限, CancellationToken) と、
/// 全体の RunOnceAsync(CancellationToken) があるものとして、反射で呼ぶ（型がなくてもこのプロジェクトがビルドできるように）。
///
/// 試験のデータは架空のものと、文書用の予約アドレス（192.0.2.0/24、198.51.100.0/24、203.0.113.0/24、2001:db8::/32）だけ。
/// 時刻の古さは DB の now() から相対（make_interval）で入れる。背後の処理の時機（起動の5分後・24時間ごと）は待たない。
/// </summary>
public sealed class Issue188LoginSourceCleanupTests : AuthTestBase
{
    private const double Day = 86400;
    private const double Retain = 30 * Day; // 30日 = 720時間（FamiliarFor と同じ。メモ 3.1節）
    private const double Minute = 60;
    private const string Sources = "access.login_source_state";

    protected override void ConfigureHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder) => SourceIpStartupFilter.Install(builder);

    private static string Ip(int n) => $"192.0.2.{n}"; // TEST-NET-1

    private static string Ip2(int n) => $"198.51.100.{n}"; // TEST-NET-2

    private static string V6(int n) => $"2001:db8:0:{n:x}::/64"; // 文書用の IPv6

    // ---- 土台 ----

    private async Task<(TestTenant Tenant, TestUser User)> SetUpAsync(string code = "kakuu-01", string name = "架空第一クリニック")
    {
        var tenant = await CreateTenantAsync(code, name);
        await SetTenantSettingAsync(tenant, "auth.lockout_failure_count", "3");
        await SetTenantSettingAsync(tenant, "auth.lockout_duration", "5");
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");
        return (tenant, user);
    }

    private async Task<NpgsqlConnection> OpenAdminAsync()
    {
        var connection = new NpgsqlConnection(Root.Database.AdminConnectionString); // 管理用の接続は行単位のセキュリティを越える
        await connection.OpenAsync(Ct);
        return connection;
    }

    /// <summary>
    /// 接続元の行を1つ入れる。時刻は「いまから何秒前か」で渡す（null は列が空。負の値は未来）。
    /// 作成は管理用の接続（zero_app に与えた権限とは関係なく入れられる）。
    /// </summary>
    private async Task SeedAsync(TestTenant tenant, TestUser user, string source, double? failureAgo, double? successAgo, double? lockedAgo = null, int failures = 1)
    {
        await using var connection = await OpenAdminAsync();
        await using var command = new NpgsqlCommand(
            $"""
            INSERT INTO {Sources} (tenant_id, user_id, source, consecutive_failures, locked_until, last_failure_at, last_success_at)
            SELECT u.tenant_id, u.id, @source::cidr, @failures,
                   CASE WHEN @locked::float8 IS NULL THEN NULL ELSE now() - make_interval(secs => @locked::float8) END,
                   CASE WHEN @failure::float8 IS NULL THEN NULL ELSE now() - make_interval(secs => @failure::float8) END,
                   CASE WHEN @success::float8 IS NULL THEN NULL ELSE now() - make_interval(secs => @success::float8) END
            FROM access.user_account u WHERE u.tenant_id = @tenant AND u.login_id = @login
            """,
            connection);
        command.Parameters.AddWithValue("tenant", tenant.Id);
        command.Parameters.AddWithValue("login", user.UserId);
        command.Parameters.AddWithValue("source", source);
        command.Parameters.AddWithValue("failures", failures);
        command.Parameters.AddWithValue("locked", (object?)lockedAgo ?? DBNull.Value);
        command.Parameters.AddWithValue("failure", (object?)failureAgo ?? DBNull.Value);
        command.Parameters.AddWithValue("success", (object?)successAgo ?? DBNull.Value);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
    }

    /// <summary>消えるはずの3種類（メモ 8.1節）。</summary>
    private async Task<string[]> SeedThreeStaleAsync(TestTenant tenant, TestUser user)
    {
        string[] sources = [Ip(1), Ip(2), Ip(3)];
        await SeedAsync(tenant, user, sources[0] + "/32", failureAgo: 31 * Day, successAgo: null); // 古い失敗だけ
        await SeedAsync(tenant, user, sources[1] + "/32", failureAgo: 40 * Day, successAgo: null, lockedAgo: 31 * Day); // 期限の過ぎたロック（locked_until が31日前）
        await SeedAsync(tenant, user, sources[2] + "/32", failureAgo: 31 * Day, successAgo: 31 * Day); // 成功も31日前
        return sources;
    }

    private async Task<List<string>> SourcesOfAsync(TestTenant tenant)
    {
        await using var connection = await OpenAdminAsync();
        await using var command = new NpgsqlCommand($"SELECT host(source) || '/' || masklen(source) FROM {Sources} WHERE tenant_id = @t ORDER BY 1", connection);
        command.Parameters.AddWithValue("t", tenant.Id);
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct)) rows.Add(reader.GetString(0));
        return rows;
    }

    private async Task<long> CountAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await OpenAdminAsync();
        await using var command = new NpgsqlCommand(sql, connection); // 呼び出しは試験の定数の SQL だけ
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private sealed record CleanupRecord(Guid Id, int DeletedCount, DateTimeOffset CleanedAt, DateTimeOffset StaleBefore);

    private async Task<List<CleanupRecord>> RecordsAsync(TestTenant tenant)
    {
        await using var connection = await OpenAdminAsync();
        await using var command = new NpgsqlCommand(
            "SELECT id, deleted_count, cleaned_at, stale_before FROM access.login_source_cleanup WHERE tenant_id = @t ORDER BY cleaned_at, id", connection);
        command.Parameters.AddWithValue("t", tenant.Id);
        var rows = new List<CleanupRecord>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
            rows.Add(new CleanupRecord(reader.GetGuid(0), reader.GetInt32(1), reader.GetFieldValue<DateTimeOffset>(2), reader.GetFieldValue<DateTimeOffset>(3)));
        return rows;
    }

    private sealed record AuditEntryRow(string ActorKind, Guid? ActorUserId, string Outcome, string TargetType, string TargetId, string? ClientAddress);

    private async Task<List<AuditEntryRow>> CleanupAuditAsync(TestTenant tenant)
    {
        await using var connection = await OpenAdminAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT actor_kind, actor_user_id, outcome, target_type, target_id::text, client_address::text
            FROM audit.audit_entry WHERE tenant_id = @t AND action = 'login_sources.cleaned' ORDER BY chain_seq
            """,
            connection);
        command.Parameters.AddWithValue("t", tenant.Id);
        var rows = new List<AuditEntryRow>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
            rows.Add(new AuditEntryRow(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5)));
        return rows;
    }

    private async Task<long> AuditCountAsync(TestTenant tenant) =>
        await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t", ("t", tenant.Id));

    // ---- 片付けの口（設計メモが名前を決めていない。反射で呼ぶ。実装に合わせて直すのはここだけ） ----

    private static readonly Type? CleanupType = typeof(Zero.Modules.Access.AccessModule).Assembly.GetType("Zero.Modules.Access.LoginSourceStateCleanup");

    private object CleanupInstance()
    {
        Assert.True(CleanupType is not null, "Zero.Modules.Access.LoginSourceStateCleanup がない（#188 の実装前。メモ 4.2節）");
        var hosted = Services.GetServices<IHostedService>().FirstOrDefault(s => s.GetType() == CleanupType);
        Assert.True(hosted is not null, "LoginSourceStateCleanup が IHostedService として登録されていない（メモ 4.2節）");
        return hosted;
    }

    /// <summary>医療機関1つ分を片付ける。batchSize は1回のトランザクションで消す件数の上限（既定は設計の5,000）。</summary>
    private Task CleanTenantAsync(TestTenant tenant, int batchSize = 5000) => InvokeAsync("CleanTenantAsync", tenant.Id, batchSize);

    /// <summary>全体を1回まわす（有効な医療機関すべて）。</summary>
    private Task RunOnceAsync() => InvokeAsync("RunOnceAsync", null, 0);

    private async Task InvokeAsync(string name, Guid? tenantId, int batchSize)
    {
        var instance = CleanupInstance();
        var method = CleanupType!.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.True(method is not null, $"LoginSourceStateCleanup.{name} がない（設計メモが名前を決めていない。試験の「片付けの口」を実装に合わせて直す）");
        var args = method.GetParameters().Select(p =>
            p.ParameterType == typeof(TenantId) ? (object)new TenantId(tenantId!.Value)
            : p.ParameterType == typeof(Guid) ? tenantId!.Value
            : p.ParameterType == typeof(int) ? batchSize
            : p.ParameterType == typeof(CancellationToken) ? Ct
            : p.HasDefaultValue ? p.DefaultValue! : throw new InvalidOperationException($"引数 {p.Name} の渡し方が分からない")).ToArray();
        var result = method.Invoke(instance, args);
        if (result is Task task) await task;
    }

    private IsolationDb Db => new(Root);

    private static async Task<NpgsqlTransaction> BeginAsync(NpgsqlConnection connection, TestTenant tenant) =>
        await IsolationDb.BeginForAsync(connection, tenant.Id.ToString());

    // ---- 1. 古い行を片付け、記録が残る（受入条件1） ----

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-ACCESS-188-1")]
    public async Task Issue188_1_stale_rows_are_deleted_and_one_cleanup_record_and_one_system_audit_entry_are_written_together()
    {
        var (tenant, user) = await SetUpAsync();
        await SeedThreeStaleAsync(tenant, user);
        Assert.Empty(await CleanupAuditAsync(tenant));

        await CleanTenantAsync(tenant);

        Assert.Empty(await SourcesOfAsync(tenant));
        var record = Assert.Single(await RecordsAsync(tenant));
        Assert.Equal(3, record.DeletedCount);
        Assert.InRange((record.CleanedAt - record.StaleBefore - TimeSpan.FromDays(30)).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(1)); // stale_before = cleaned_at - 30日（720時間）
        var audit = Assert.Single(await CleanupAuditAsync(tenant));
        Assert.Equal("system", audit.ActorKind); // (2) Actor は null のままで、AuditRecorder が system にする
        Assert.Null(audit.ActorUserId);
        Assert.Equal("succeeded", audit.Outcome);
        Assert.Equal("login_source_cleanup", audit.TargetType);
        Assert.Equal(record.Id.ToString(), audit.TargetId);
        Assert.Null(audit.ClientAddress);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-ACCESS-188-1")]
    public async Task Issue188_1_when_nothing_is_stale_no_record_and_no_audit_entry_are_written_and_a_second_run_writes_nothing_more()
    {
        var (tenant, user) = await SetUpAsync();
        await SeedAsync(tenant, user, Ip(9) + "/32", failureAgo: 1 * Day, successAgo: null);
        var auditBefore = await AuditCountAsync(tenant);

        await CleanTenantAsync(tenant);

        Assert.Empty(await RecordsAsync(tenant));
        Assert.Equal(auditBefore, await AuditCountAsync(tenant));
        Assert.Single(await SourcesOfAsync(tenant));

        await SeedThreeStaleAsync(tenant, user);
        await CleanTenantAsync(tenant);
        await CleanTenantAsync(tenant); // 続けて呼んでも、もう消す行がないので増えない
        Assert.Single(await RecordsAsync(tenant));
        Assert.Single(await CleanupAuditAsync(tenant));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-ACCESS-188-1")]
    public async Task Issue188_1_more_stale_rows_than_one_batch_are_deleted_in_batches_with_one_record_each_that_add_up()
    {
        var (tenant, user) = await SetUpAsync();
        for (var i = 1; i <= 7; i++) await SeedAsync(tenant, user, V6(i), failureAgo: 45 * Day, successAgo: null); // IPv6 の /64 を変えながら失敗を送った攻撃の形

        await CleanTenantAsync(tenant, batchSize: 3);

        Assert.Empty(await SourcesOfAsync(tenant));
        var records = await RecordsAsync(tenant);
        Assert.Equal([3, 3, 1], records.Select(r => r.DeletedCount).OrderByDescending(c => c).ToArray());
        Assert.Equal(7, records.Sum(r => r.DeletedCount));
        Assert.Equal(records.Count, (await CleanupAuditAsync(tenant)).Count); // 記録1件につき監査ログ1件
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-ACCESS-188-1")]
    public async Task Issue188_1_cleanup_does_not_run_at_host_start_and_does_not_block_start()
    {
        // (3) 試験のホストでは背後の処理を動かさない（起動の5分後に実時間で動く。DB の now() と FakeClock の食い違いを避ける）。
        // 型がまだないときに「動かなかった」で通ってしまわないよう、片付けの型が登録されていることも確かめる。
        var (tenant, user) = await SetUpAsync();
        await SeedThreeStaleAsync(tenant, user);
        _ = CleanupInstance();

        var browser = NewBrowser();
        await browser.VisitAsync(); // 起動を待たせない（ここまで来られる）
        await Task.Delay(TimeSpan.FromSeconds(2), Ct);

        Assert.Equal(3, (await SourcesOfAsync(tenant)).Count);
        Assert.Empty(await RecordsAsync(tenant));
    }

    // ---- 2. 消えない行・境目・DBの絞り込み（受入条件2） ----

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-ACCESS-188-2")]
    public async Task Issue188_2_rows_with_an_active_lock_a_recent_success_or_a_recent_failure_are_not_deleted()
    {
        var (tenant, user) = await SetUpAsync();
        await SeedAsync(tenant, user, Ip(1) + "/32", failureAgo: 40 * Day, successAgo: null, lockedAgo: -3600); // ロック中（1時間後まで）
        await SeedAsync(tenant, user, Ip(2) + "/32", failureAgo: 60 * Day, successAgo: 29 * Day); // 29日前に成功したなじみ。最後の失敗は古い
        await SeedAsync(tenant, user, Ip(3) + "/32", failureAgo: 29 * Day, successAgo: null); // 29日前の失敗だけ
        await SeedAsync(tenant, user, Ip(4) + "/32", failureAgo: 31 * Day, successAgo: 1 * Day); // 昨日成功（失敗は古い）
        await SeedAsync(tenant, user, Ip(5) + "/32", failureAgo: 31 * Day, successAgo: null); // これだけが消える

        await CleanTenantAsync(tenant);

        Assert.Equal([Ip(1) + "/32", Ip(2) + "/32", Ip(3) + "/32", Ip(4) + "/32"], await SourcesOfAsync(tenant));
        Assert.Equal(1, Assert.Single(await RecordsAsync(tenant)).DeletedCount);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-ACCESS-188-2")]
    public async Task Issue188_2_the_thirty_day_boundary_is_one_minute_on_each_side_for_failure_success_and_lock()
    {
        var (tenant, user) = await SetUpAsync();
        await SeedAsync(tenant, user, Ip(1) + "/32", failureAgo: Retain + Minute, successAgo: null); // 30日と1分前の失敗：消える
        await SeedAsync(tenant, user, Ip(2) + "/32", failureAgo: Retain - Minute, successAgo: null); // 30日より1分新しい失敗：残る
        await SeedAsync(tenant, user, Ip(3) + "/32", failureAgo: Retain + Minute, successAgo: Retain + Minute); // 成功も30日と1分前：消える
        await SeedAsync(tenant, user, Ip(4) + "/32", failureAgo: Retain + Minute, successAgo: Retain - Minute); // 成功が1分新しい：残る
        await SeedAsync(tenant, user, Ip(5) + "/32", failureAgo: Retain + Minute, successAgo: null, lockedAgo: -Minute); // ロックの期限が1分後：残る
        await SeedAsync(tenant, user, Ip(6) + "/32", failureAgo: Retain + Minute, successAgo: null, lockedAgo: Minute); // ロックの期限が1分前に過ぎた：消える

        await CleanTenantAsync(tenant);

        Assert.Equal([Ip(2) + "/32", Ip(4) + "/32", Ip(5) + "/32"], await SourcesOfAsync(tenant));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-ACCESS-188-2")]
    public async Task Issue188_2_an_unconditional_delete_by_the_app_role_only_removes_rows_the_policy_allows()
    {
        // (4) zero_app_login（アプリの実際の接続）で、条件なしの DELETE を送る。アプリの文に条件を書き忘れても、守りの行は消えない（RESTRICTIVE のポリシー）。
        var (tenant, user) = await SetUpAsync();
        await SeedAsync(tenant, user, Ip(1) + "/32", failureAgo: 40 * Day, successAgo: null, lockedAgo: -3600); // ロック中
        await SeedAsync(tenant, user, Ip(2) + "/32", failureAgo: 60 * Day, successAgo: 29 * Day); // なじみ
        await SeedAsync(tenant, user, Ip(3) + "/32", failureAgo: 29 * Day, successAgo: null); // 最近の失敗
        await SeedAsync(tenant, user, Ip(4) + "/32", failureAgo: Retain - Minute, successAgo: null); // ポリシーの日数の境目（残る）
        await SeedAsync(tenant, user, Ip(5) + "/32", failureAgo: Retain + Minute, successAgo: null); // 境目（消える）
        await SeedAsync(tenant, user, Ip(6) + "/32", failureAgo: 90 * Day, successAgo: null); // 古い（消える）

        await using var app = await Db.OpenAppAsync();
        await using var tx = await BeginAsync(app, tenant);
        var deleted = await IsolationDb.ExecAsync(app, $"DELETE FROM {Sources}", tx);
        await tx.CommitAsync(Ct);

        Assert.Equal(2, deleted);
        Assert.Equal([Ip(1) + "/32", Ip(2) + "/32", Ip(3) + "/32", Ip(4) + "/32"], await SourcesOfAsync(tenant));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-ACCESS-188-2")]
    public async Task Issue188_2_the_delete_policy_is_restrictive_for_the_app_role_only_and_is_written_in_hours_not_days()
    {
        // (5) pg_policies で、DELETE だけに効く RESTRICTIVE のポリシーが zero_app にあり、医療機関の分離の許可（PERMISSIVE）はそのまま1つであること。
        // (1) 30日は interval '30 days' でなく '720 hours'（夏時間でアプリの FamiliarFor とずれない）。式の中の日数の書き方を読む。
        await CreateTenantAsync("kakuu-01", "架空第一クリニック"); // 起動して移行を当てる
        await using var connection = await OpenAdminAsync();
        var policies = new List<(string Name, string Permissive, string[] Roles, string Cmd, string Qual)>();
        await using (var command = new NpgsqlCommand(
            "SELECT policyname::text, permissive, roles::text[], cmd, coalesce(qual, '') FROM pg_policies WHERE schemaname = 'access' AND tablename = 'login_source_state'", connection))
        await using (var reader = await command.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
                policies.Add((reader.GetString(0), reader.GetString(1), reader.GetFieldValue<string[]>(2), reader.GetString(3), reader.GetString(4)));
        }

        var permissive = policies.Where(p => p.Permissive == "PERMISSIVE").ToList();
        var restrictive = policies.Where(p => p.Permissive == "RESTRICTIVE").ToList();
        Assert.Single(permissive); // tenant_isolation のまま、許可のポリシーは1つ
        Assert.Equal("ALL", permissive[0].Cmd);
        var delete = Assert.Single(restrictive);
        Assert.Equal("DELETE", delete.Cmd);
        Assert.Equal(["zero_app"], delete.Roles); // 所有者には掛けない（メモ 4.1節）
        Assert.DoesNotContain("day", delete.Qual, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("720", delete.Qual, StringComparison.Ordinal);
        Assert.Contains("now()", delete.Qual, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-ACCESS-188-2")]
    public async Task Issue188_2_the_owner_is_not_held_back_by_the_delete_policy_but_still_by_tenant_isolation()
    {
        // 将来の破棄（NFR-063）が所有者の権限で条件なしに消せるように、RESTRICTIVE は所有者に効かない。医療機関の分離（FORCE）は所有者にも効く。
        var (a, userA) = await SetUpAsync("kakuu-01", "架空第一クリニック");
        var (b, userB) = await SetUpAsync("kakuu-02", "架空第二クリニック");
        await SeedAsync(a, userA, Ip(1) + "/32", failureAgo: 1 * Day, successAgo: 1 * Day, lockedAgo: -3600); // 守りの対象の行
        await SeedAsync(b, userB, Ip(1) + "/32", failureAgo: 1 * Day, successAgo: 1 * Day, lockedAgo: -3600);

        await using var owner = await Db.OpenOwnerAsync();
        await using var tx = await BeginAsync(owner, a);
        var deleted = await IsolationDb.ExecAsync(owner, $"DELETE FROM {Sources}", tx);
        await tx.RollbackAsync(Ct);

        Assert.Equal(1, deleted); // Aの行だけ。Bの行は所有者にも見えない
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-ACCESS-188-2")]
    public async Task Issue188_2_privileges_on_the_two_tables_are_exactly_select_insert_update_delete_and_select_insert_for_the_app_roles()
    {
        // 実装の PR が DatabasePrivilegeManifest に足す値を、DB の実際の権限で先に固定する。
        await CreateTenantAsync("kakuu-01", "架空第一クリニック"); // 起動して移行を当てる
        await using var connection = await OpenAdminAsync();
        foreach (var role in new[] { "zero_app", "zero_app_login" })
        {
            Assert.Equal("DELETE,INSERT,SELECT,UPDATE", await PrivilegesAsync(connection, role, Sources));
            Assert.Equal("INSERT,SELECT", await PrivilegesAsync(connection, role, "access.login_source_cleanup"));
        }

        // access.session など、ほかの表には DELETE を足さない（別のチケット。メモ 9節）
        Assert.DoesNotContain("DELETE", await PrivilegesAsync(connection, "zero_app", "access.session"), StringComparison.Ordinal);
        Assert.DoesNotContain("DELETE", await PrivilegesAsync(connection, "zero_app", "access.auth_event"), StringComparison.Ordinal);
    }

    private static async Task<string> PrivilegesAsync(NpgsqlConnection connection, string role, string table)
    {
        var granted = new List<string>();
        foreach (var privilege in new[] { "DELETE", "INSERT", "SELECT", "UPDATE" })
        {
            await using var command = new NpgsqlCommand("SELECT has_table_privilege(@r, @t, @p)", connection);
            command.Parameters.AddWithValue("r", role);
            command.Parameters.AddWithValue("t", table);
            command.Parameters.AddWithValue("p", privilege);
            if ((bool)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!) granted.Add(privilege);
        }

        return string.Join(',', granted);
    }

    // ---- 3. 医療機関の範囲（受入条件3） ----

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-ACCESS-188-3")]
    public async Task Issue188_3_cleaning_one_clinic_leaves_the_other_clinics_rows_records_and_audit_chain_untouched()
    {
        var (a, userA) = await SetUpAsync("kakuu-01", "架空第一クリニック");
        var (b, userB) = await SetUpAsync("kakuu-02", "架空第二クリニック");
        await SeedThreeStaleAsync(a, userA);
        await SeedThreeStaleAsync(b, userB);
        var auditBeforeB = await AuditCountAsync(b);

        await CleanTenantAsync(a);

        Assert.Empty(await SourcesOfAsync(a));
        Assert.Equal(3, (await SourcesOfAsync(b)).Count);
        Assert.Single(await RecordsAsync(a));
        Assert.Empty(await RecordsAsync(b));
        Assert.Single(await CleanupAuditAsync(a));
        Assert.Empty(await CleanupAuditAsync(b));
        Assert.Equal(auditBeforeB, await AuditCountAsync(b)); // Bの連鎖は増えない
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-ACCESS-188-3")]
    public async Task Issue188_3_a_full_run_cleans_each_active_clinic_separately_and_skips_an_inactive_clinic()
    {
        var (a, userA) = await SetUpAsync("kakuu-01", "架空第一クリニック");
        var (b, userB) = await SetUpAsync("kakuu-02", "架空第二クリニック");
        var (c, userC) = await SetUpAsync("kakuu-03", "架空第三クリニック");
        await SeedThreeStaleAsync(a, userA);
        await SeedThreeStaleAsync(b, userB);
        await SeedThreeStaleAsync(c, userC);
        await using (var connection = await OpenAdminAsync())
        {
            await using var command = new NpgsqlCommand("UPDATE tenancy.tenant SET status = 'inactive' WHERE id = @id", connection);
            command.Parameters.AddWithValue("id", c.Id);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        }

        await RunOnceAsync();

        Assert.Empty(await SourcesOfAsync(a));
        Assert.Empty(await SourcesOfAsync(b));
        Assert.Equal(3, (await SourcesOfAsync(c)).Count); // 無効にした医療機関には触れない
        Assert.Equal(3, Assert.Single(await RecordsAsync(a)).DeletedCount);
        Assert.Equal(3, Assert.Single(await RecordsAsync(b)).DeletedCount);
        Assert.Empty(await RecordsAsync(c));
        Assert.Single(await CleanupAuditAsync(a));
        Assert.Single(await CleanupAuditAsync(b));
        Assert.Empty(await CleanupAuditAsync(c));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-ACCESS-188-3")]
    public async Task Issue188_3_the_app_role_set_to_one_clinic_cannot_delete_another_clinics_stale_rows()
    {
        var (a, _) = await SetUpAsync("kakuu-01", "架空第一クリニック");
        var (b, userB) = await SetUpAsync("kakuu-02", "架空第二クリニック");
        await SeedThreeStaleAsync(b, userB);

        await using var app = await Db.OpenAppAsync();
        await using var tx = await BeginAsync(app, a);
        var deleted = await IsolationDb.ExecAsync(app, $"DELETE FROM {Sources} WHERE tenant_id = @b", tx, ("b", b.Id)); // Bの行を名指しする
        await tx.CommitAsync(Ct);

        Assert.Equal(0, deleted);
        Assert.Equal(3, (await SourcesOfAsync(b)).Count);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-ACCESS-188-3")]
    public async Task Issue188_3_the_cleanup_record_table_is_append_only_for_the_app_role_checked_and_tenant_isolated()
    {
        var (a, userA) = await SetUpAsync("kakuu-01", "架空第一クリニック");
        var (b, userB) = await SetUpAsync("kakuu-02", "架空第二クリニック");
        Assert.NotNull(userA);
        Assert.NotNull(userB);
        foreach (var t in new[] { a, b }) // 片付けの口に頼らず、管理用の接続で記録を1件ずつ入れる（表の守りだけを確かめる）
        {
            await using var seed = await OpenAdminAsync();
            await using var insert = new NpgsqlCommand(
                "INSERT INTO access.login_source_cleanup (tenant_id, id, cleaned_at, stale_before, deleted_count) VALUES (@t, gen_random_uuid(), now(), now() - interval '720 hours', 3)", seed);
            insert.Parameters.AddWithValue("t", t.Id);
            await insert.ExecuteNonQueryAsync(Ct);
        }

        await using var app = await Db.OpenAppAsync();
        await using (var tx = await BeginAsync(app, a))
        {
            Assert.Equal(1L, await IsolationDb.ScalarAsync(app, "SELECT count(*) FROM access.login_source_cleanup", tx)); // 自分の医療機関の記録だけ読める
            await tx.RollbackAsync(Ct);
        }

        foreach (var sql in new[] { "UPDATE access.login_source_cleanup SET deleted_count = 1", "DELETE FROM access.login_source_cleanup" })
        {
            await using var tx = await BeginAsync(app, a);
            var denied = await Assert.ThrowsAsync<PostgresException>(() => IsolationDb.ExecAsync(app, sql, tx));
            Assert.Equal("42501", denied.SqlState); // 追記だけ（SELECT・INSERT）
            await tx.RollbackAsync(Ct);
        }

        foreach (var count in new[] { 0, 5001 })
        {
            await using var tx = await BeginAsync(app, a);
            var bad = await Assert.ThrowsAsync<PostgresException>(() => IsolationDb.ExecAsync(app,
                "INSERT INTO access.login_source_cleanup (tenant_id, id, cleaned_at, stale_before, deleted_count) VALUES (@t, gen_random_uuid(), now(), now(), @c)", tx, ("t", a.Id), ("c", count)));
            Assert.Equal("23514", bad.SqlState); // CHECK deleted_count BETWEEN 1 AND 5000
            await tx.RollbackAsync(Ct);
        }

        await using (var tx = await BeginAsync(app, a))
        {
            var other = await Assert.ThrowsAsync<PostgresException>(() => IsolationDb.ExecAsync(app,
                "INSERT INTO access.login_source_cleanup (tenant_id, id, cleaned_at, stale_before, deleted_count) VALUES (@t, gen_random_uuid(), now(), now(), 1)", tx, ("t", b.Id)));
            Assert.Equal("42501", other.SqlState); // 別の医療機関の行は作れない（行単位のセキュリティの WITH CHECK の違反）
            await tx.RollbackAsync(Ct);
        }

        await using var admin = await OpenAdminAsync();
        await using var catalog = new NpgsqlCommand(
            "SELECT relrowsecurity, relforcerowsecurity FROM pg_class WHERE oid = 'access.login_source_cleanup'::regclass", admin);
        await using var reader = await catalog.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        Assert.True(reader.GetBoolean(0));
        Assert.True(reader.GetBoolean(1));
    }

    // ---- 同時の動き・失敗したとき（メモ 4.3節・7節） ----

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-ACCESS-188-1")]
    public async Task Issue188_1_a_row_locked_by_a_login_is_skipped_without_waiting_and_deleted_in_the_next_run()
    {
        var (tenant, user) = await SetUpAsync();
        await SeedThreeStaleAsync(tenant, user);
        var locked = Ip(1) + "/32";

        await using var login = await Db.OpenAppAsync();
        await using var loginTx = await BeginAsync(login, tenant);
        await IsolationDb.ScalarAsync(login, $"SELECT 1 FROM {Sources} WHERE source = @s::cidr FOR UPDATE", loginTx, ("s", locked)); // ログインの tx2 が行をロック中

        var run = CleanTenantAsync(tenant);
        var finished = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(10), Ct));
        Assert.True(finished == run, "片付けが行のロックを待っている（SKIP LOCKED で飛ばすこと）");
        await run;
        Assert.Equal([locked], await SourcesOfAsync(tenant));
        Assert.Equal(2, Assert.Single(await RecordsAsync(tenant)).DeletedCount); // 記録は実際に消した分だけ

        await loginTx.RollbackAsync(Ct);
        await CleanTenantAsync(tenant);
        Assert.Empty(await SourcesOfAsync(tenant));
        Assert.Equal(3, (await RecordsAsync(tenant)).Sum(r => r.DeletedCount));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-ACCESS-188-1")]
    public async Task Issue188_1_a_failing_cleanup_throws_nothing_deletes_nothing_without_its_record_and_logs_no_login_details()
    {
        // 消したのに記録がない、を作らない：記録の書き込みを失敗させると、消した行も戻る。例外は外に出さず、警告のログだけ。
        var (tenant, user) = await SetUpAsync();
        await SeedThreeStaleAsync(tenant, user);
        await ExecOwnerAsync("REVOKE INSERT ON access.login_source_cleanup FROM zero_app");
        var auditBefore = await AuditCountAsync(tenant);

        await RunOnceAsync(); // 例外を外に出さない

        Assert.Equal(3, (await SourcesOfAsync(tenant)).Count);
        Assert.Empty(await RecordsAsync(tenant));
        Assert.Equal(auditBefore, await AuditCountAsync(tenant));
        Assert.Contains(Logs.Lines, l => l.Contains("LoginSourceStateCleanup", StringComparison.Ordinal) && l.Contains(tenant.Id.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(Logs.Lines, l => l.Contains("192.0.2.", StringComparison.Ordinal) || l.Contains(user.UserId, StringComparison.Ordinal));

        await ExecOwnerAsync("GRANT INSERT ON access.login_source_cleanup TO zero_app");
        await RunOnceAsync(); // 次の回に消える
        Assert.Empty(await SourcesOfAsync(tenant));
        Assert.Single(await RecordsAsync(tenant));
    }

    private async Task ExecOwnerAsync(string sql)
    {
        await using var owner = new NpgsqlConnection(Root.Database.OwnerConnectionString);
        await owner.OpenAsync(Ct);
        await IsolationDb.ExecAsync(owner, sql);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-ACCESS-188-5")]
    public async Task Issue188_5_a_successful_cleanup_logs_only_the_clinic_id_and_the_count()
    {
        var (tenant, user) = await SetUpAsync();
        var sources = await SeedThreeStaleAsync(tenant, user);

        await RunOnceAsync();

        Assert.Contains(Logs.Lines, l => l.Contains("LoginSourceStateCleanup", StringComparison.Ordinal) && l.Contains(tenant.Id.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(Logs.Lines, l => sources.Any(s => l.Contains(s, StringComparison.Ordinal)) || l.Contains(user.UserId, StringComparison.Ordinal));
    }

    // ---- 4. ロック中の利用者への、行のない接続元からの失敗では行を作らない（受入条件4） ----

    private static object LoginBodyOf(TestTenant tenant, string userId) =>
        new { tenantCode = tenant.Code, userId, password = Wrong, secondFactorCode = "000000" };

    /// <summary>なじみのない接続元のロック（利用者の行の unfamiliar_locked_until）を、アプリの時計（FakeClock）を基準に直接入れる。</summary>
    private async Task SetUnfamiliarLockAsync(TestUser user, TimeSpan fromNow, int failureCount)
    {
        await using var connection = await OpenAdminAsync();
        await using var command = new NpgsqlCommand(
            """
            UPDATE access.user_account
            SET unfamiliar_locked_until = @until, unfamiliar_failure_count = @count, unfamiliar_window_started_at = @window
            WHERE tenant_id = @t AND login_id = @login
            """,
            connection);
        command.Parameters.AddWithValue("until", Clock.GetUtcNow() + fromNow);
        command.Parameters.AddWithValue("window", Clock.GetUtcNow() - TimeSpan.FromMinutes(10));
        command.Parameters.AddWithValue("count", failureCount);
        command.Parameters.AddWithValue("t", user.Tenant.Id);
        command.Parameters.AddWithValue("login", user.UserId);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
    }

    private async Task<(HttpStatusCode Status, long Rows)> FailFromNewSourceAsync(TestTenant tenant, TestUser user, string source)
    {
        var browser = NewBrowser(source);
        await browser.VisitAsync();
        using var response = await browser.SendAsync(HttpMethod.Post, AuthApi.Login, LoginBodyOf(tenant, user.UserId));
        var rows = await CountAsync($"SELECT count(*) FROM {Sources} WHERE tenant_id = @t AND host(source) = @s", ("t", tenant.Id), ("s", source));
        return (response.StatusCode, rows);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-ACCESS-188-4")]
    public async Task Issue188_4_a_failure_from_a_new_source_against_a_user_under_the_unfamiliar_lock_makes_no_row_but_is_still_recorded()
    {
        var (tenant, user) = await SetUpAsync();
        await SetUnfamiliarLockAsync(user, TimeSpan.FromMinutes(30), failureCount: 6);
        var failedBefore = (await ReadAuthAuditAsync(tenant)).Count(r => r.Action == "login.failed" && r.SubjectUserId == user.UserId);

        var (status, rows) = await FailFromNewSourceAsync(tenant, user, Ip(30));
        var (status2, rows2) = await FailFromNewSourceAsync(tenant, user, Ip2(31)); // 別の接続元からも
        var all = await CountAsync($"SELECT count(*) FROM {Sources} WHERE tenant_id = @t", ("t", tenant.Id));

        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal(HttpStatusCode.Unauthorized, status2);
        Assert.Equal(0, rows);
        Assert.Equal(0, rows2);
        Assert.Equal(0, all);
        var failedAfter = (await ReadAuthAuditAsync(tenant)).Count(r => r.Action == "login.failed" && r.SubjectUserId == user.UserId);
        Assert.Equal(failedBefore + 2, failedAfter); // 記録はこれまでどおり1回ずつ書く
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-ACCESS-188-4")]
    public async Task Issue188_4_without_the_unfamiliar_lock_a_failure_from_a_new_source_still_makes_a_row_and_counts()
    {
        var (tenant, user) = await SetUpAsync();

        var (status, rows) = await FailFromNewSourceAsync(tenant, user, Ip(32));

        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal(1, rows); // いまの動き（数えるには、失敗を受けた後の行が要る）
        Assert.Equal(1L, await CountAsync($"SELECT consecutive_failures::bigint FROM {Sources} WHERE tenant_id = @t", ("t", tenant.Id)));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-ACCESS-188-4")]
    public async Task Issue188_4_after_an_expired_unfamiliar_lock_the_unlock_is_recorded_and_the_failure_makes_a_row_and_counts()
    {
        var (tenant, user) = await SetUpAsync();
        await SetUnfamiliarLockAsync(user, TimeSpan.FromMinutes(-1), failureCount: 6); // 期限が1分前に過ぎた

        var (status, rows) = await FailFromNewSourceAsync(tenant, user, Ip(33));

        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal(1, rows);
        Assert.Contains(await ReadAuthAuditAsync(tenant), r =>
            r.Action == "account.unlock" && r.SubjectUserId == user.UserId && r.Body.Contains("\"lockout_scope\":\"unfamiliar\"", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-ACCESS-188-4")]
    public async Task Issue188_4_whether_a_row_is_made_follows_the_current_lock_not_an_earlier_one()
    {
        // 期限の切れたロックが解けた後にまたロックが掛かると、次の新しい接続元の失敗では行を作らない（いまのロックで決まる）。
        var (tenant, user) = await SetUpAsync();
        await SetUnfamiliarLockAsync(user, TimeSpan.FromMinutes(-1), failureCount: 6);
        var (_, first) = await FailFromNewSourceAsync(tenant, user, Ip(34));
        await SetUnfamiliarLockAsync(user, TimeSpan.FromMinutes(20), failureCount: 6);

        var (status, second) = await FailFromNewSourceAsync(tenant, user, Ip(35));

        Assert.Equal(1, first);
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal(0, second);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-ACCESS-188-4")]
    public async Task Issue188_4_a_user_under_the_unfamiliar_lock_sends_the_same_statements_up_to_the_source_row_lock_as_an_unknown_login_id()
    {
        // 12.7節の比較（LoginRateLimitTests.Issue146_4_*）はそのまま通る必要がある。それに加えて、ロック中の利用者への「パスワードが違う」も、
        // 比べる範囲（照合の前のトランザクション全体と、接続元の行のロックまで）の文の並びが、ID なしの場合と同じであること（F8・F9）。
        var (tenant, user) = await SetUpAsync();
        await SetUnfamiliarLockAsync(user, TimeSpan.FromMinutes(30), failureCount: 6);
        var browser = NewBrowser(Ip(70));
        await browser.VisitAsync();

        var unknownUser = await CommandsUpToSourceLockAsync(browser, LoginBodyOf(tenant, "nobody-0001"));
        var lockedUser = await CommandsUpToSourceLockAsync(browser, LoginBodyOf(tenant, user.UserId));

        Assert.True(lockedUser.Count > 4, "SQL を集められていない：" + string.Join(" | ", lockedUser));
        Assert.Equal(unknownUser, lockedUser);
    }

    private async Task<IReadOnlyList<string>> CommandsUpToSourceLockAsync(Browser browser, object body)
    {
        var database = new NpgsqlConnectionStringBuilder(Root.Database.ConnectionString).Database;
        var commands = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = source => source.Name == "Npgsql",
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                var db = activity.GetTagItem("db.namespace") as string ?? activity.GetTagItem("db.name") as string;
                var text = activity.GetTagItem("db.query.text") as string ?? activity.GetTagItem("db.statement") as string;
                if (db == database && text is not null) commands.Enqueue(text);
            },
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);
        using var response = await browser.SendAsync(HttpMethod.Post, AuthApi.Login, body);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var all = commands.ToList();
        var end = all.FindIndex(c => c.Contains(Sources, StringComparison.Ordinal) && c.Contains("FOR UPDATE", StringComparison.Ordinal));
        Assert.True(end >= 0, "接続元の行のロックが送られていない：" + string.Join(" | ", all));
        return all.Take(end + 1).ToList();
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-ACCESS-188-4")]
    public async Task Issue188_4_a_password_change_under_the_unfamiliar_lock_from_a_new_source_is_403_and_makes_no_row()
    {
        var (tenant, user) = await SetUpAsync();
        var familiar = NewBrowser(Ip(1));
        using var login = await familiar.LoginAsync(user, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        await SetUnfamiliarLockAsync(user, TimeSpan.FromMinutes(30), failureCount: 6);
        var rowsBefore = await CountAsync($"SELECT count(*) FROM {Sources} WHERE tenant_id = @t", ("t", tenant.Id));
        var fromNew = NewBrowser(Ip(40)).WithCookies(new Dictionary<string, string>(familiar.Cookies)); // 同じセッションで、行のない接続元から送る

        using var response = await fromNew.PostAsync(AuthApi.ChangePassword, new { currentPassword = user.Password, newPassword = NewOne });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(rowsBefore, await CountAsync($"SELECT count(*) FROM {Sources} WHERE tenant_id = @t", ("t", tenant.Id)));
    }
}
