using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;
using Zero.Api.Tests.TenantIsolation;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Patients;
using Zero.Modules.Tenancy;

namespace Zero.Api.Tests.Access;

// 復元した環境の記録と、職員を入れる門・患者番号の門（#1643、リスクA。docs/specs/db-backup-restore.md 5・6節、13節の分1a）の受入テストの共通部分。
// 実装より先に、実装者とは別に書いている（qa）。HTTP の API・運用者のコマンド・DB の表だけを通して確かめ、まだない型は使わない。
// 設計メモと食い違う点は、#1643 の architect の確かめのコメント（2026-12-31 の画面の設計の後）に従う。
//
// 設計メモに名前や順番がなく、ここで置いた前提（違っていたら、実装の PR で RecoveryOperator の中だけを合わせる。確かめる中身は変えない）：
//   - 動かした人の名前は --by <名前> で渡す
//   - --begin-recovery の標準入力は、DB の名前 → T の打ち直し（--recovered-to に渡したのと同じ文字。unknown なら unknown）の順
//   - --open-to-staff の標準入力は、3つの問い（元の環境を止めた・見直しが済んだ・T を知らせた）への「はい」→ T の打ち直しの順
//   - --confirm-patient-number の標準入力は、診察券 → T の後に刷った紙 → 前に戻した環境 の順。「なし」か、検査数字つきの患者番号。10万以上大きい答えは、その答えのすぐ後にもう一度同じ番号
//   - --verify-audit-chains は引数を取らず、1つでも合わない連鎖があれば 0 以外で終わる
// 架空のデータだけを使う。

/// <summary>ログインの結果。本文は、もう一度読めるよう文字で持つ。</summary>
internal sealed record LoginReply(HttpStatusCode Status, string Body, Browser Browser);

/// <summary>架空の医療機関と、管理者・医事職員・医師。</summary>
internal sealed record Clinic(TestTenant Tenant, TestStaff Admin, TestStaff Clerk, TestStaff Physician);

/// <summary>写しの世代1つ（DB のサーバーの中のファイル）。平文の架空のデータだけで、試験の終わりに消す。</summary>
internal sealed record Generation(string Path, DateTimeOffset TakenAt);

/// <summary>写しの入れ方。どれも実際の pg_restore を使う。</summary>
public enum RestoreMode
{
    Plain,
    DataOnly,
    Clean,
}

/// <summary>
/// 1つの環境（DB とアプリ）。元の環境と、戻した環境を並べて使うので、試験の土台（1つの DB に決まっている）を継がずに部品で置く。
/// アプリは、要るときに起動し、<see cref="StopAppAsync"/> で止める（戻す・移行する前は、動いている環境でも止める）。
/// </summary>
internal sealed class RecoverySite : IAsyncDisposable
{
    private App? _app;

    private RecoverySite(TestDatabase database, FakeClock clock) => (Database, Clock) = (database, clock);

    public TestDatabase Database { get; }

    public FakeClock Clock { get; }

    public LogSink Logs { get; } = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>初期化だけをした、空の DB。</summary>
    public static async Task<RecoverySite> EmptyAsync(FakeClock clock)
    {
        var site = new RecoverySite(new TestDatabase(), clock);
        await site.Database.CreateAsync();
        return site;
    }

    /// <summary>空の DB に、製品と同じ --migrate を当てた環境（始めからの環境）。</summary>
    public static async Task<RecoverySite> MigratedAsync(FakeClock clock)
    {
        var site = await EmptyAsync(clock);
        await site.MigrateAsync();
        return site;
    }

    /// <summary>始めからの環境を、速く作る（ひな形の複製に環境の記録を足したもの）。</summary>
    public static async Task<RecoverySite> InitialAsync(FakeClock clock)
    {
        var site = new RecoverySite(TestDatabase.FromMigratedTemplate(), clock);
        await site.Database.CreateAsync();
        return site;
    }

    public string DatabaseName => new NpgsqlConnectionStringBuilder(Database.AdminConnectionString).Database!;

    public IConfiguration Configuration => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["ConnectionStrings:Zero"] = Database.ConnectionString,
        ["ConnectionStrings:ZeroMigration"] = Database.OwnerConnectionString,
    }).Build();

    public async Task MigrateAsync()
    {
        var (exit, output) = await RunAsync("", "--migrate");
        Assert.True(exit == 0, $"--migrate が {exit} で終わった：{output}");
    }

    /// <summary>運用者のコマンドを呼ぶ。認識されなければ（実装がまだない）、その旨で落とす。</summary>
    public async Task<(int Exit, string Output)> RunAsync(string input, params string[] args)
    {
        var output = new StringWriter();
        var exit = await OperatorCommands.TryRunAsync(args, Configuration, TestHostEnvironment.Testing, new StringReader(input), output, Ct);
        Assert.True(exit.HasValue, $"運用者のコマンド {args[0]} が認識されない（通常の起動に回った）");
        return (exit.Value, output.ToString());
    }

    // ---- アプリ ----

    public Browser NewBrowser()
    {
        _app ??= new App(this);
        return new Browser(_app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false })) { Database = Database };
    }

    /// <summary>別の環境でもらった Cookie を、この環境へ持ち込んだブラウザ（戻した環境が、前と同じ場所で動き始めた場面）。</summary>
    public Browser BrowserWithCookiesOf(Browser other) => NewBrowser().WithCookies(other.Cookies.ToDictionary(c => c.Key, c => c.Value), other);

    public IServiceProvider Services
    {
        get
        {
            _ = NewBrowser();
            return _app!.Services;
        }
    }

    public async Task StopAppAsync()
    {
        if (_app is { } app)
        {
            _app = null;
            await app.DisposeAsync();
        }
    }

    /// <summary>新しいブラウザでログインする。同じワンタイムコードは使い回せないので、30秒進める。</summary>
    public async Task<LoginReply> LoginAsync(TestUser user, string? password = null, string? code = null, Browser? browser = null)
    {
        Clock.Advance(TimeSpan.FromSeconds(30));
        browser ??= NewBrowser();
        using var response = await browser.LoginAsync(user, Clock.GetUtcNow(), password, code);
        return new LoginReply(response.StatusCode, await response.Content.ReadAsStringAsync(Ct), browser);
    }

    public async Task<Browser> LoginOkAsync(TestUser user)
    {
        var reply = await LoginAsync(user);
        Assert.True(reply.Status == HttpStatusCode.OK, $"{user.UserId} がログインできるはずが {(int)reply.Status}：{reply.Body}");
        return reply.Browser;
    }

    // ---- 架空の医療機関と職員 ----

    public async Task<TestTenant> CreateTenantAsync(string code, string name)
    {
        var id = await TenancyModule.CreateTenantAsync(Database.OwnerConnectionString, TenantCode.Parse(code), name, Ct);
        return new TestTenant(id.Value, code, name);
    }

    public async Task<TestStaff> CreateStaffAsync(TestTenant tenant, string userId, string displayName, params Role[] roles)
    {
        var secret = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(userId))[..20]; // 利用者IDから決まる架空の鍵
        var (_, staff) = await AccessOperator.CreateUserAsync(
            Database.OwnerConnectionString, new TenantId(tenant.Id), LoginId.Parse(userId), displayName, RecoveryOperator.StaffPassword,
            roles.Select(r => Enum.Parse<StaffRole>(r.ToString())).ToArray(), secret, requireNoUsers: false, Clock, Ct);
        return new TestStaff(new TestUser(tenant, userId, displayName, RecoveryOperator.StaffPassword, secret, roles.Contains(Role.Admin)), staff.Value, roles);
    }

    public async Task<Clinic> CreateClinicAsync(string code = "kakuu-43", string name = "架空四三医院")
    {
        var tenant = await CreateTenantAsync(code, name);
        return new Clinic(
            tenant,
            await CreateStaffAsync(tenant, "test-admin-01", "試験 管理一", Role.Admin),
            await CreateStaffAsync(tenant, "test-clerk-01", "試験 事務一", Role.Clerk),
            await CreateStaffAsync(tenant, "test-doctor-01", "試験 医師一", Role.Physician));
    }

    // ---- DB ----

    public async Task<NpgsqlConnection> OpenAdminAsync()
    {
        var connection = new NpgsqlConnection(Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        return connection;
    }

    public async Task<object?> ScalarAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await OpenAdminAsync();
        return await IsolationDb.ScalarAsync(connection, sql, null, parameters);
    }

    public async Task<long> CountAsync(string sql, params (string Name, object Value)[] parameters) =>
        Convert.ToInt64(await ScalarAsync(sql, parameters), CultureInfo.InvariantCulture);

    /// <summary>管理用の接続で、追記だけの表の守り（トリガー）を越えて書く。状態の表の行を作るためだけに使う。</summary>
    public async Task ForceAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await OpenAdminAsync();
        await IsolationDb.ExecAsync(connection, "SET session_replication_role = replica");
        await IsolationDb.ExecAsync(connection, sql, null, parameters);
        await IsolationDb.ExecAsync(connection, "SET session_replication_role = DEFAULT");
    }

    /// <summary>今の組に合う環境の記録の行の数。</summary>
    public Task<long> EnvironmentRowsHereAsync(string kind) => CountAsync(
        """
        SELECT count(*) FROM platform.environment_event e, pg_control_system() c, pg_database d
        WHERE d.datname = current_database() AND e.system_identifier = c.system_identifier AND e.database_oid = d.oid AND e.kind = @k
        """, ("k", kind));

    public Task<long> EnvironmentRowsAsync() => CountAsync("SELECT count(*) FROM platform.environment_event");

    public Task<long> LiveSessionsAsync(TestTenant? tenant = null) =>
        CountAsync("SELECT count(*) FROM access.session WHERE ended_at IS NULL AND (@all OR tenant_id = @t)", ("all", tenant is null), ("t", tenant?.Id ?? Guid.Empty));

    public Task<long> PatientsAsync(TestTenant tenant) => CountAsync("SELECT count(*) FROM patients.patient WHERE tenant_id = @t", ("t", tenant.Id));

    /// <summary>連番の今の本体（検査数字を除いた番号）。まだ1人も登録していなければ 0。</summary>
    public Task<long> LastBodyAsync(TestTenant tenant) => CountAsync("SELECT coalesce(max(last_body), 0) FROM patients.patient_number_counter WHERE tenant_id = @t", ("t", tenant.Id));

    public Task<long> SystemAuditRowsAsync(TestTenant tenant) =>
        CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND actor_kind = 'system'", ("t", tenant.Id));

    /// <summary>医療機関の職員・セッション・資格情報・連番・門の確かめの行をまとめた値（中身は出さない）。断られたコマンドで何も変わらないことの確かめ用。</summary>
    public async Task<string> SnapshotAsync(TestTenant tenant)
    {
        var parts = new List<string>();
        foreach (var table in new[]
                 {
                     "access.user_account", "access.staff", "access.session", "access.login_source_state", "access.user_usage_change", "access.staff_role_change", "access.password_reset",
                     "access.second_factor_change", "access.operator_account_action", "access.recovery_opening", "access.recovery_reviewer",
                     "patients.patient", "patients.patient_number_counter", "patients.patient_number_recovery", "tenancy.tenant_origin",
                 })
        {
            parts.Add(table + ":" + await ScalarAsync(
                $"SELECT count(*) || '/' || md5(coalesce(string_agg(to_jsonb(x)::text, '|' ORDER BY to_jsonb(x)::text), '')) FROM {table} x WHERE tenant_id = @t", ("t", tenant.Id)));
        }

        parts.Add("audit(system):" + await SystemAuditRowsAsync(tenant));
        return string.Join(' ', parts);
    }

    // ---- 写しを取る・戻す（実際の pg_dump・pg_restore） ----

    /// <summary>門の記録の表ができる前の世代を作るときに、写しから外す表（5.3 の順番の表の8行目）。</summary>
    private static readonly string[] GateTables =
        ["platform.environment_event", "tenancy.tenant_origin", "access.recovery_opening", "access.recovery_reviewer", "patients.patient_number_recovery"];

    public async Task<Generation> DumpAsync(bool withoutGateTables = false)
    {
        var path = $"/tmp/zero-1643-{Guid.NewGuid():N}.dump";
        var exclude = withoutGateTables ? string.Concat(GateTables.Select(t => $" --exclude-table={t}")) : "";
        var (exit, log) = await PgTool.RunAsync(Database.AdminConnectionString, $"pg_dump -U {PgTool.UserOf(Database.AdminConnectionString)} -Fc{exclude} -f {path} {DatabaseName}");
        Assert.True(exit == 0, $"pg_dump が {exit} で終わった：{log}");
        return new Generation(path, DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// 写しを、この DB に戻す。アプリは先に止める。既にものがある DB への流し込みは、重なった分のエラーで終了コードが 0 にならないので、終了コードは見ず、
    /// 流し込んだ医療機関の行が入ったことを、呼ぶ側が <see cref="AssertArrivedAsync"/> で確かめる。
    /// </summary>
    public async Task RestoreAsync(Generation generation, RestoreMode mode)
    {
        await StopAppAsync();
        NpgsqlConnection.ClearAllPools();
        var options = mode switch
        {
            RestoreMode.Plain => "",
            RestoreMode.DataOnly => " --data-only --disable-triggers",
            RestoreMode.Clean => " --clean --if-exists",
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
        };
        await PgTool.RunAsync(Database.AdminConnectionString, $"pg_restore -U {PgTool.UserOf(Database.AdminConnectionString)} -d {DatabaseName}{options} {generation.Path}");
    }

    public async Task AssertArrivedAsync(TestTenant tenant) =>
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM tenancy.tenant WHERE id = @t", ("t", tenant.Id)));

    /// <summary>全部の表を空にする（5.3 の順番の表の7行目）。</summary>
    public async Task TruncateEverythingAsync()
    {
        await StopAppAsync();
        await ForceAsync(
            """
            DO $$
            DECLARE names text;
            BEGIN
              SELECT string_agg(format('%I.%I', n.nspname, c.relname), ', ') INTO names
              FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
              WHERE c.relkind IN ('r', 'p') AND n.nspname NOT LIKE 'pg\_%' AND n.nspname <> 'information_schema';
              EXECUTE 'TRUNCATE ' || names || ' CASCADE';
            END
            $$
            """);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAppAsync();
        await Database.DisposeAsync();
    }

    private sealed class App(RecoverySite site) : WebApplicationFactory<Program>
    {
        private readonly List<object> _servers = [];

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Zero", site.Database.ConnectionString);
            builder.UseSetting("ConnectionStrings:ZeroMigration", site.Database.OwnerConnectionString);
            builder.UseSetting("Database:MigrateOnStartup", "false");
            builder.UseSetting("Zero:LoginSourceCleanup:Enabled", "false");
            builder.UseSetting("Zero:LoginProtection:PerLoginIdPermitLimit", "1000"); // 続けての失敗を門まで届かせる（利用者IDごとの回数の制限の 429 は LoginEntranceProtectionTests）
            builder.UseSetting("BillingLink:Automation:Enabled", "false");
            builder.UseSetting("BillingLink:Adapter", "mock");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(site.Clock);
                services.AddLogging(logging => logging.AddProvider(site.Logs));
            });
        }

        protected override IHost CreateHost(IHostBuilder builder)
        {
            var host = base.CreateHost(builder);
            if (RateLimiterTimerRelease.CaptureServer(host) is { } server) _servers.Add(server);
            return host;
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            foreach (var server in _servers) await RateLimiterTimerRelease.ReleaseAsync(server);
            _servers.Clear();
        }
    }
}

/// <summary>
/// DB のサーバーの中にある pg_dump・pg_restore を動かす。手元にも CI の実行機にもこれらの道具がないので、試験の管理用の接続
/// （使い捨てのサーバーのスーパーユーザー。<see cref="TestDatabase"/>）から COPY … FROM PROGRAM で呼ぶ。コマンドに入るのは、試験が作った GUID と定数だけ。
/// </summary>
internal static class PgTool
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static string UserOf(string adminConnectionString) => new NpgsqlConnectionStringBuilder(adminConnectionString).Username!;

    public static async Task<(int Exit, string Log)> RunAsync(string adminConnectionString, string command)
    {
        Assert.Matches(@"\A[A-Za-z0-9_./= -]+\z", command);
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(adminConnectionString) { Database = "postgres", Pooling = false }.ConnectionString);
        await connection.OpenAsync(Ct);
        var log = $"/tmp/zero-1643-{Guid.NewGuid():N}.log";
        await IsolationDb.ExecAsync(connection, "CREATE TEMP TABLE tool_output (seq bigserial, line text)");
        await IsolationDb.ExecAsync(connection, $"COPY tool_output (line) FROM PROGRAM '{command} >{log} 2>&1; echo $?; tail -n 8 {log} | tr -d \"\\\\\\\\\"; rm -f {log}'");
        var lines = ((string)(await IsolationDb.ScalarAsync(connection, "SELECT string_agg(line, chr(10) ORDER BY seq) FROM tool_output"))!).Split('\n', 2);
        return (int.Parse(lines[0], CultureInfo.InvariantCulture), lines.Length > 1 ? lines[1] : "");
    }

    public static async Task DeleteAsync(string adminConnectionString, Generation generation)
    {
        var (exit, log) = await RunAsync(adminConnectionString, $"rm -f {generation.Path}");
        Assert.True(exit == 0, log);
    }
}

/// <summary>運用者のコマンド（分1a）。名前・引数・標準入力の順番の前提は、ここだけに置く（ファイルの頭の注）。</summary>
internal static class RecoveryOperator
{
    public const string Begin = "--begin-recovery";
    public const string Open = "--open-to-staff";
    public const string ConfirmNumber = "--confirm-patient-number";
    public const string VerifyChains = "--verify-audit-chains";

    /// <summary>動かした人の名前（架空）。</summary>
    public const string By = "試験 運用者";

    public const string None = "なし";
    public const string Yes = "はい";
    public const string Unknown = "unknown";

    /// <summary>職員の、T の前のパスワード（架空）。</summary>
    public const string StaffPassword = "Kakuu-Pass-2026x";

    /// <summary>見直し役が、仮のパスワードの代わりに決めるパスワード（架空）。</summary>
    public const string ReviewerPassword = "Kakuu-Pass-new2027";

    public const string NotOpen = "environment-not-open";
    public const string NumberNotConfirmed = "patient-number-not-confirmed";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>T。コマンドは本物の時計で動くので、本物の今より2日前の、切りのよい分にする。</summary>
    public static DateTimeOffset SomeT()
    {
        var t = DateTimeOffset.UtcNow.AddDays(-2).ToOffset(TimeSpan.FromHours(9));
        return new DateTimeOffset(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0, t.Offset);
    }

    public static string TextOf(DateTimeOffset? t) => t is { } at ? at.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture) : Unknown;

    public static async Task<(int Exit, string Output)> BeginAsync(RecoverySite site, DateTimeOffset? t, string? databaseName = null, string? retyped = null)
    {
        await site.StopAppAsync();
        return await site.RunAsync($"{databaseName ?? site.DatabaseName}\n{retyped ?? TextOf(t)}\n", Begin, "--recovered-to", TextOf(t), "--by", By);
    }

    public static async Task<string> BeginOkAsync(RecoverySite site, DateTimeOffset? t)
    {
        var (exit, output) = await BeginAsync(site, t);
        Assert.True(exit == 0, $"{Begin} が {exit} で終わった：{output}");
        return output;
    }

    public static Task<(int Exit, string Output)> OpenAsync(RecoverySite site, TestTenant tenant, DateTimeOffset? t, string stopped = Yes, string reviewed = Yes, string told = Yes, string? retyped = null) =>
        site.RunAsync($"{stopped}\n{reviewed}\n{told}\n{retyped ?? TextOf(t)}\n", Open, tenant.Code, "--by", By);

    public static async Task<string> OpenOkAsync(RecoverySite site, TestTenant tenant, DateTimeOffset t)
    {
        var (exit, output) = await OpenAsync(site, tenant, t);
        Assert.True(exit == 0, $"{Open} が {exit} で終わった：{output}");
        return output;
    }

    /// <summary>これまでに渡した最も大きい患者番号を、3か所について答える。</summary>
    public static Task<(int Exit, string Output)> ConfirmAsync(RecoverySite site, TestTenant tenant, string card, string paper = None, string previous = None) =>
        site.RunAsync($"{card}\n{paper}\n{previous}\n", ConfirmNumber, tenant.Code, "--by", By);

    public static async Task<string> ConfirmOkAsync(RecoverySite site, TestTenant tenant, string card, string paper = None, string previous = None)
    {
        var (exit, output) = await ConfirmAsync(site, tenant, card, paper, previous);
        Assert.True(exit == 0, $"{ConfirmNumber} が {exit} で終わった：{output}");
        return output;
    }

    /// <summary>管理者を運用者のコマンドで戻す（見直し役にする）。仮のパスワードと新しい鍵を持つ利用者を返す。</summary>
    public static async Task<TestUser> RecoverAdminOkAsync(RecoverySite site, TestStaff admin)
    {
        var (exit, output) = await RecoverAdminAsync(site, admin);
        Assert.True(exit == 0, $"{StaffOperator.Recover} が {exit} で終わった：{output}");
        return admin.User with { Password = StaffOperator.Temporary, SecondFactorSecret = TenantExportTestBase.Base32Decode(StaffOperator.KeyOf(output)) };
    }

    public static Task<(int Exit, string Output)> RecoverAdminAsync(RecoverySite site, TestStaff admin) =>
        site.RunAsync(StaffOperator.Temporary + "\n", StaffOperator.Recover, admin.User.Tenant.Code, admin.User.UserId, "--reason", StaffOperator.Reason);

    /// <summary>見直し役が仮のパスワードを変え、入り直すところまで進める。</summary>
    public static async Task<(Browser Browser, TestUser User)> EnterAsReviewerAsync(RecoverySite site, TestStaff admin)
    {
        var temporary = await RecoverAdminOkAsync(site, admin);
        var first = await site.LoginAsync(temporary);
        Assert.Equal(HttpStatusCode.Forbidden, first.Status);
        Assert.True(JsonNode.Parse(first.Body)?["passwordChangeRequired"]?.GetValue<bool>() == true, "見直し役の最初のログインが、新しいパスワードを求める 403 でない");
        using (var change = await first.Browser.PostAsync(AuthApi.ChangePassword, new { currentPassword = temporary.Password, newPassword = ReviewerPassword }))
            Assert.True(change.IsSuccessStatusCode, $"見直し役のパスワードの変更が {(int)change.StatusCode}");
        var own = temporary with { Password = ReviewerPassword };
        return (await site.LoginOkAsync(own), own);
    }

    /// <summary>6節の順で、職員の門と患者番号の門を開ける。</summary>
    public static async Task<Browser> OpenEverythingAsync(RecoverySite site, Clinic clinic, DateTimeOffset t, string highest)
    {
        await RecoverAdminOkAsync(site, clinic.Admin);
        await OpenOkAsync(site, clinic.Tenant, t);
        await ConfirmOkAsync(site, clinic.Tenant, highest);
        return await site.LoginOkAsync(clinic.Clerk.User);
    }

    /// <summary>患者番号の、検査数字を除いた本体。</summary>
    public static long BodyOf(string number) => long.Parse(number, CultureInfo.InvariantCulture) / 10;

    /// <summary>本体から、検査数字の合う患者番号を作る（末尾の10通りから、今ある検査が受けるものを選ぶ）。</summary>
    public static string NumberOf(long body) =>
        Assert.Single(Enumerable.Range(0, 10).Select(d => (body * 10 + d).ToString(CultureInfo.InvariantCulture)), n => PatientNumber.TryParse(n, out _));

    /// <summary>検査数字だけが違う番号。</summary>
    public static string WithWrongCheckDigit(string number) => number[..^1] + (char)('0' + (number[^1] - '0' + 1) % 10);
}

/// <summary>2つの門が開いているかを、外から見る。</summary>
internal static class RecoveryDoors
{
    private static int _seed;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>職員を入れる門。見直し役でない職員の、正しい入力でのログインで見る。</summary>
    public static async Task AssertStaffAsync(RecoverySite site, TestUser user, bool open, string because)
    {
        var reply = await site.LoginAsync(user);
        if (open)
        {
            Assert.True(reply.Status == HttpStatusCode.OK, $"{because}：職員の門が開いているはずが {(int)reply.Status}：{reply.Body}");
            return;
        }

        Assert.True(reply.Status == HttpStatusCode.Forbidden && TypeOf(reply.Body).EndsWith(":" + RecoveryOperator.NotOpen, StringComparison.Ordinal),
            $"{because}：職員の門が閉じているはずが {(int)reply.Status}：{reply.Body}");
        using var session = await reply.Browser.GetAsync(AuthApi.Session);
        Assert.Equal(HttpStatusCode.Unauthorized, session.StatusCode);
    }

    /// <summary>
    /// 患者番号の門。職員の門が閉じている間は画面から登録を試せないので、製品と同じ登録の口を通る運用者の生成
    /// （--generate-synthetic-patients。1人だけ）で見る。閉じていれば、患者も連番も増えない。
    /// </summary>
    public static async Task AssertPatientsAsync(RecoverySite site, TestTenant tenant, bool open, string because)
    {
        var before = (await site.PatientsAsync(tenant), await site.LastBodyAsync(tenant));
        int? exit = null;
        try
        {
            (exit, _) = await site.RunAsync("", "--generate-synthetic-patients", tenant.Code, "1", (16430000 + Interlocked.Increment(ref _seed)).ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception e) when (!open && e is not Xunit.Sdk.XunitException)
        {
            // 門で断られたことが、例外のまま出てもよい。下で、何も増えていないことを見る。
        }

        var after = (await site.PatientsAsync(tenant), await site.LastBodyAsync(tenant));
        if (open)
        {
            Assert.True(exit == 0 && after == (before.Item1 + 1, before.Item2 + 1), $"{because}：患者番号の門が開いているはずが、登録できない（終了コード {exit}、患者と連番 {before} → {after}）");
        }
        else
        {
            Assert.True(exit != 0 && after == before, $"{because}：患者番号の門が閉じているはずが、登録できた（終了コード {exit}、患者と連番 {before} → {after}）");
        }
    }

    public static async Task AssertBothAsync(RecoverySite site, Clinic clinic, bool staff, bool patients, string because)
    {
        await AssertStaffAsync(site, clinic.Clerk.User, staff, because);
        await AssertPatientsAsync(site, clinic.Tenant, patients, because);
    }

    public static string TypeOf(string body) => (string?)JsonNode.Parse(body)?["type"] ?? "";

    /// <summary>画面と同じ口で、架空の患者を1人登録する。</summary>
    public static async Task<(HttpStatusCode Status, string Body)> RegisterAsync(Browser browser, int person, Guid? requestId = null, JsonObject? decision = null)
    {
        using var response = await browser.PostAsync("/api/patients", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["name"] = "架空　太郎",
            ["nameKana"] = "カクウ　タロウ",
            ["birthDate"] = new DateOnly(1950, 1, 1).AddDays(person).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["sex"] = "male",
            ["postalCode"] = "1000001",
            ["address"] = "架空県架空市1-2-3",
            ["phone"] = $"000-0000-{person:D4}",
            ["duplicateDecision"] = decision,
        });
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    public static async Task<string> RegisterOkAsync(Browser browser, int person, Guid? requestId = null)
    {
        var (status, body) = await RegisterAsync(browser, person, requestId);
        Assert.True(status == HttpStatusCode.Created, $"登録できるはずが {(int)status}：{body}");
        return (string)JsonNode.Parse(body)!["patientNumber"]!;
    }
}

/// <summary>この受入テストの土台。作った環境と写しを、終わりに片付ける。</summary>
public abstract class RecoveryTestBase : IAsyncDisposable
{
    private readonly List<RecoverySite> _sites = [];
    private readonly List<Generation> _generations = [];

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    private protected FakeClock Clock { get; } = new();

    private protected async Task<RecoverySite> MigratedSiteAsync() => Keep(await RecoverySite.MigratedAsync(Clock));

    private protected async Task<RecoverySite> InitialSiteAsync() => Keep(await RecoverySite.InitialAsync(Clock));

    private protected async Task<RecoverySite> EmptySiteAsync() => Keep(await RecoverySite.EmptyAsync(Clock));

    private protected async Task<Generation> DumpAsync(RecoverySite site, bool withoutGateTables = false)
    {
        var generation = await site.DumpAsync(withoutGateTables);
        _generations.Add(generation);
        return generation;
    }

    /// <summary>空の DB に写しを戻し、--migrate を当てた環境（手で戻したときの、いちばん普通の順番）。</summary>
    private protected async Task<RecoverySite> RestoredSiteAsync(Generation generation)
    {
        var site = await EmptySiteAsync();
        await site.RestoreAsync(generation, RestoreMode.Plain);
        await site.MigrateAsync();
        return site;
    }

    private RecoverySite Keep(RecoverySite site)
    {
        _sites.Add(site);
        return site;
    }

    public async ValueTask DisposeAsync()
    {
        if (_sites.Count > 0)
        {
            foreach (var generation in _generations) await PgTool.DeleteAsync(_sites[0].Database.AdminConnectionString, generation);
        }

        foreach (var site in _sites) await site.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}
