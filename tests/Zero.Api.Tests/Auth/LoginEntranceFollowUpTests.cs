using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Zero.Api.Tests.Auth;

/// <summary>
/// #183（PR #181 のレビューの推奨）の試験。名前の Issue183_n は #183 の受入条件の番号。架空のアドレス（TEST-NET-1・2）だけを使う。
/// どの試験も、この試験だけの使い捨ての DB（<see cref="AuthTestBase"/>）の守り（行単位のセキュリティ・CHECK 制約）をわざと外して確かめる。
/// </summary>
public sealed class LoginEntranceFollowUpTests : AuthTestBase
{
    protected override void ConfigureHost(IWebHostBuilder builder) => SourceIpStartupFilter.Install(builder);

    private static string Ip(int n) => $"192.0.2.{n}";

    private static string Ip2(int n) => $"198.51.100.{n % 250 + 1}";

    private static object Body(string tenantCode, string userId, string password = Wrong) =>
        new { tenantCode, userId, password, secondFactorCode = "000000" };

    /// <summary>ワンタイムコードは一度使った刻み以前を使えないので、送る前に刻みを進める。</summary>
    private async Task<HttpStatusCode> LoginFromAsync(TestUser user, string ip, Browser? browser = null)
    {
        Clock.Advance(TimeSpan.FromSeconds(31));
        using var response = await (browser ?? NewBrowser(ip)).LoginAsync(user, Clock.GetUtcNow());
        return response.StatusCode;
    }

    /// <summary>この試験の DB で、表の行単位のセキュリティを外す（アプリの側の医療機関の条件だけが残る状態を作る）。</summary>
    private async Task TurnOffRowLevelSecurityAsync(string table)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        // 表の名前はこの試験の定数だけ
        await using var command = new NpgsqlCommand($"ALTER TABLE {table} NO FORCE ROW LEVEL SECURITY; ALTER TABLE {table} DISABLE ROW LEVEL SECURITY", connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    // ---- 受入条件2：ログインで利用者と設定を引く SQL に、アプリの側でも医療機関の条件を入れる ----

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-4")]
    [Trait("Issue", "183-AC2")]
    public async Task Issue183_2_even_without_row_level_security_a_login_does_not_find_a_user_of_another_clinic()
    {
        var clinicA = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var clinicB = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        var onlyInB = await CreateUserAsync(clinicB, "test-user-03", "試験 三郎");
        await TurnOffRowLevelSecurityAsync("access.user_account");

        // 医療機関 A の名前で、B にだけいる利用者の正しい資格情報を送る
        var viaA = await LoginFromAsync(onlyInB with { Tenant = clinicA }, Ip(10));
        var viaB = await LoginFromAsync(onlyInB, Ip(11));

        Assert.Equal(HttpStatusCode.Unauthorized, viaA);
        Assert.Equal(HttpStatusCode.OK, viaB); // 守りを外した DB でも、正しい医療機関なら入れる（試験の準備が壊れていない）
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-4")]
    [Trait("Issue", "183-AC2")]
    public async Task Issue183_2_even_without_row_level_security_a_login_reads_only_its_own_clinics_lockout_setting()
    {
        // A は設定の行がない（既定の5回）。B だけ3回にする。行単位のセキュリティがなくても、A のログインは B の行を読まない。
        var clinicA = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var clinicB = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        await SetTenantSettingAsync(clinicB, "auth.lockout_failure_count", "3");
        var user = await CreateUserAsync(clinicA, "test-user-01", "試験 太郎");
        await TurnOffRowLevelSecurityAsync("access.auth_setting");

        var browser = NewBrowser(Ip(20));
        await browser.VisitAsync();
        for (var i = 0; i < 3; i++)
        {
            Clock.Advance(TimeSpan.FromSeconds(1));
            using var failed = await browser.SendAsync(HttpMethod.Post, AuthApi.Login, Body(clinicA.Code, user.UserId));
            Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, await LoginFromAsync(user, Ip(20), browser)); // B の3回で止まっていれば 401
    }

    // ---- 受入条件3：なじみの接続元の記憶の読み込みが、読めない行で起動を止めない ----

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-1")]
    [Trait("Issue", "183-AC3")]
    public async Task Issue183_3_an_unreadable_row_does_not_stop_the_start_and_the_other_familiar_sources_are_still_loaded()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");
        Assert.Equal(HttpStatusCode.OK, await LoginFromAsync(user, Ip(80)));
        await InsertUnreadableSourceRowAsync(tenant, user);

        await using var restarted = Restart();
        using var warmUp = restarted.CreateClient(); // 起動する（読めない行で例外になれば、ここで落ちる）
        await FillPerLoginIdLimitAsync(ip => BrowserOf(restarted, ip), tenant, user.UserId);

        Assert.Equal(HttpStatusCode.OK, await LoginFromAsync(user, Ip(80), BrowserOf(restarted, Ip(80)))); // 読めた行は記憶に入った
        Assert.Contains(Logs.Lines, l => l.Contains("読めない行を 1 件飛ばしました", StringComparison.Ordinal));
        Assert.DoesNotContain(Logs.Lines, l => l.Contains("192.0.2.0", StringComparison.Ordinal) || l.Contains(user.UserId, StringComparison.Ordinal));
    }

    /// <summary>接続元の鍵の形（IPv4 は /32）の CHECK 制約を外し、/24 の接続元で30日以内に成功した行を入れる。</summary>
    private async Task InsertUnreadableSourceRowAsync(TestTenant tenant, TestUser user)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            ALTER TABLE access.login_source_state DROP CONSTRAINT ck_login_source_state_source;
            INSERT INTO access.login_source_state (tenant_id, user_id, source, last_success_at)
            SELECT tenant_id, id, '192.0.2.0/24'::cidr, @at FROM access.user_account WHERE tenant_id = @tenant AND login_id = @login;
            """,
            connection);
        command.Parameters.AddWithValue("tenant", tenant.Id);
        command.Parameters.AddWithValue("login", user.UserId);
        command.Parameters.AddWithValue("at", Clock.GetUtcNow());
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
    }

    private static async Task FillPerLoginIdLimitAsync(Func<string, Browser> browserFor, TestTenant tenant, string userId)
    {
        for (var i = 0; i < 60; i++)
        {
            var browser = browserFor(Ip2(i));
            await browser.VisitAsync();
            using var response = await browser.SendAsync(HttpMethod.Post, AuthApi.Login, Body(tenant.Code, userId));
            if (response.StatusCode == HttpStatusCode.TooManyRequests) return;
        }

        Assert.Fail("L2 に当たらなかった");
    }

    private WebApplicationFactory<Program> Restart() => Root.WithWebHostBuilder(builder =>
    {
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
            services.AddLogging(logging => logging.AddProvider(Logs));
        });
        SourceIpStartupFilter.Install(builder);
    });

    private static Browser BrowserOf(WebApplicationFactory<Program> app, string ip)
    {
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add(SourceIpStartupFilter.Header, ip);
        return new Browser(client);
    }
}
