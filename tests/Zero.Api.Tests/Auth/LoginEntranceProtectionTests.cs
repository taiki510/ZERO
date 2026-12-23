using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;

namespace Zero.Api.Tests.Auth;

/// <summary>
/// #146 の実装担当が足した試験（受入試験は qa の <see cref="LoginRateLimitTests"/>）。設計メモ authentication.md 12.13節「足す試験」に沿う。
/// 名前の Issue146_n は受入条件の番号。架空のアドレス（TEST-NET-1・2・3）だけを使う。
/// </summary>
public sealed class LoginEntranceProtectionTests : AuthTestBase
{
    protected override void ConfigureHost(IWebHostBuilder builder) => SourceIpStartupFilter.Install(builder);

    private static string Ip(int n) => $"192.0.2.{n}";

    private static string Ip2(int n) => $"198.51.100.{n % 250 + 1}";

    private async Task<(TestTenant Tenant, TestUser User, TestUser Admin)> SetUpAsync()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        await SetTenantSettingAsync(tenant, "auth.lockout_failure_count", "3");
        await SetTenantSettingAsync(tenant, "auth.lockout_duration", "5");
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");
        var admin = await CreateUserAsync(tenant, "test-admin-01", "試験 管理者", isAdmin: true);
        return (tenant, user, admin);
    }

    private static object Body(string tenantCode, string userId, string password = Wrong) =>
        new { tenantCode, userId, password, secondFactorCode = "000000" };

    private async Task FailAsync(TestUser user, string ip, int times)
    {
        var browser = NewBrowser(ip);
        await browser.VisitAsync();
        for (var i = 0; i < times; i++)
        {
            Clock.Advance(TimeSpan.FromSeconds(1));
            using var failed = await browser.SendAsync(HttpMethod.Post, AuthApi.Login, Body(user.Tenant.Code, user.UserId));
            Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
        }
    }

    /// <summary>ワンタイムコードは一度使った刻み以前を使えないので、成功させる前に刻みを進める。</summary>
    private async Task<HttpStatusCode> LoginFromAsync(TestUser user, string ip, Browser? browser = null)
    {
        Clock.Advance(TimeSpan.FromSeconds(31));
        using var response = await (browser ?? NewBrowser(ip)).LoginAsync(user, Clock.GetUtcNow());
        return response.StatusCode;
    }

    /// <summary>（医療機関、ログインID）ごとの制限（L2）を、接続元を毎回変えて使い切る。</summary>
    private static async Task FillPerLoginIdLimitAsync(Func<string, Browser> browserFor, TestTenant tenant, string userId, int offset)
    {
        for (var i = 0; i < 60; i++)
        {
            var browser = browserFor(Ip2(offset + i));
            await browser.VisitAsync();
            using var response = await browser.SendAsync(HttpMethod.Post, AuthApi.Login, Body(tenant.Code, userId));
            if (response.StatusCode == HttpStatusCode.TooManyRequests) return;
        }

        Assert.Fail("L2 に当たらなかった");
    }

    // ---- 受入条件1：接続元の鍵 ----

    [Theory]
    [InlineData("2001:db8:1:2:aaaa::1", "2001:db8:1:2:bbbb::9", true)] // 同じ /64
    [InlineData("2001:db8:1:2::1", "2001:db8:1:3::1", false)] // 別の /64
    [InlineData("::ffff:192.0.2.7", "192.0.2.7", true)] // IPv4 を写した IPv6 は IPv4 と同じ
    [InlineData("192.0.2.7", "192.0.2.8", false)]
    [Trait("Req", "REQ-ACCESS-146-1")]
    public void Issue146_1_source_keys_group_an_ipv6_64_and_unmap_ipv4(string a, string b, bool same)
    {
        Assert.Equal(same, SourceKey.From(IPAddress.Parse(a)) == SourceKey.From(IPAddress.Parse(b)));
        Assert.Equal(SourceKey.Unknown, SourceKey.From(null));
        Assert.Equal("::/128", SourceKey.Unknown.ToString());
    }

    // ---- 受入条件1：L2 のなじみの接続元 ----

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-1")]
    public async Task Issue146_1_a_familiar_source_can_still_log_in_after_others_used_up_the_per_login_id_limit()
    {
        var (tenant, user, _) = await SetUpAsync();
        Assert.Equal(HttpStatusCode.OK, await LoginFromAsync(user, Ip(10)));

        await FillPerLoginIdLimitAsync(NewBrowser, tenant, user.UserId, 0);

        Assert.Equal(HttpStatusCode.OK, await LoginFromAsync(user, Ip(10))); // なじみの接続元は L2 から外れる
        Assert.Equal(HttpStatusCode.TooManyRequests, await LoginFromAsync(user, Ip(11))); // 新しい端末は L2 に当たる（12.12節の限界）
    }

    // ---- 受入条件2：なじみのない接続元の合計のロック ----

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-2")]
    public async Task Issue146_2_failures_from_two_sources_lock_new_sources_but_not_a_familiar_one_and_the_lock_ends_after_the_set_time()
    {
        var (tenant, user, _) = await SetUpAsync();
        Assert.Equal(HttpStatusCode.OK, await LoginFromAsync(user, Ip(20))); // なじみの接続元にする
        await FailAsync(user, Ip(21), 3); // 接続元21のロック（合計3）
        await FailAsync(user, Ip(22), 3); // 接続元22のロック（合計6＝設定の2倍）

        var fromNewSource = await LoginFromAsync(user, Ip(23));
        var fromFamiliar = await LoginFromAsync(user, Ip(20));
        Clock.Advance(TimeSpan.FromMinutes(6));
        var afterTheLock = await LoginFromAsync(user, Ip(23));

        Assert.Equal(HttpStatusCode.Unauthorized, fromNewSource);
        Assert.Equal(HttpStatusCode.OK, fromFamiliar);
        Assert.Equal(HttpStatusCode.OK, afterTheLock);
        var audit = await ReadAuthAuditAsync(tenant);
        Assert.Contains(audit, r => r.Action == "account.lockout" && r.Body.Contains("\"lockout_scope\":\"unfamiliar\"", StringComparison.Ordinal));
        Assert.Equal(2, audit.Count(r => r.Action == "account.lockout" && r.Body.Contains("\"lockout_scope\":\"source\"", StringComparison.Ordinal)));
        Assert.Contains(audit, r => r.Action == "account.unlock" && r.Body.Contains("\"lockout_scope\":\"unfamiliar\"", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-2")]
    public async Task Issue146_2_failures_from_one_source_alone_never_reach_the_unfamiliar_total()
    {
        var (_, user, _) = await SetUpAsync();
        await FailAsync(user, Ip(24), 3);
        var browser = NewBrowser(Ip(24));
        await browser.VisitAsync();
        for (var i = 0; i < 5; i++) // ロック中の試行は数えない
        {
            Clock.Advance(TimeSpan.FromSeconds(1));
            using var locked = await browser.SendAsync(HttpMethod.Post, AuthApi.Login, Body(user.Tenant.Code, user.UserId));
        }

        Assert.Equal(3, await ReadUnfamiliarFailureCountAsync(user));
        Assert.Equal(HttpStatusCode.OK, await LoginFromAsync(user, Ip(25)));
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-2")]
    public async Task Issue146_2_a_wrong_current_password_counts_only_on_that_source_row()
    {
        var (_, user, _) = await SetUpAsync();
        var browser = NewBrowser(Ip(30));
        Clock.Advance(TimeSpan.FromSeconds(31));
        using (var login = await browser.LoginAsync(user, Clock.GetUtcNow()))
        {
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        }

        var answers = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
        {
            using var change = await browser.PostAsync(AuthApi.ChangePassword, new { currentPassword = i < 3 ? Wrong : Password, newPassword = NewOne });
            answers.Add(change.StatusCode);
        }

        Assert.All(answers, a => Assert.Equal(HttpStatusCode.Forbidden, a)); // 4回目は正しくても、この接続元はロック中
        Assert.Equal(0, await ReadUnfamiliarFailureCountAsync(user)); // なじみのない接続元の合計には入れない
        Assert.Equal(HttpStatusCode.OK, await LoginFromAsync(user, Ip(31))); // 別の接続元からは入れる
    }

    // ---- 受入条件1：429 の形と、ほかの入口の方針 ----

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-1")]
    public async Task Issue146_1_the_429_body_is_the_same_for_the_source_limit_and_the_login_id_limit_and_carries_retry_after()
    {
        var (tenant, _, _) = await SetUpAsync();
        var flooder = NewBrowser(Ip(40));
        await flooder.VisitAsync();
        HttpResponseMessage? bySource = null;
        for (var i = 0; i < 100 && bySource is null; i++)
        {
            var response = await flooder.SendAsync(HttpMethod.Post, AuthApi.Login, Body(tenant.Code, $"nobody-{i:D4}"));
            if (response.StatusCode == HttpStatusCode.TooManyRequests) bySource = response; else response.Dispose();
        }

        HttpResponseMessage? byLoginId = null;
        for (var i = 0; i < 60 && byLoginId is null; i++)
        {
            var browser = NewBrowser(Ip2(i));
            await browser.VisitAsync();
            var response = await browser.SendAsync(HttpMethod.Post, AuthApi.Login, Body(tenant.Code, "nobody-9999"));
            if (response.StatusCode == HttpStatusCode.TooManyRequests) byLoginId = response; else response.Dispose();
        }

        Assert.NotNull(bySource);
        Assert.NotNull(byLoginId);
        using (bySource)
        using (byLoginId)
        {
            var a = await bySource.Content.ReadAsStringAsync(Ct);
            var b = await byLoginId.Content.ReadAsStringAsync(Ct);
            Assert.Equal(a, b);
            Assert.Equal(ProblemTypes.TooManyRequests, JsonNode.Parse(a)?["type"]?.GetValue<string>());
            Assert.Equal(10, bySource.Headers.RetryAfter?.Delta?.TotalSeconds); // 窓の1区切り（60秒÷6）
            Assert.Equal(10, byLoginId.Headers.RetryAfter?.Delta?.TotalSeconds);
        }
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-1")]
    public void Issue146_1_only_the_login_and_status_entrances_carry_a_rate_limiting_policy()
    {
        _ = NewBrowser();
        var policies = Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<EnableRateLimitingAttribute>() is not null)
            .Select(e => $"{string.Join(",", e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])} /{e.RoutePattern.RawText?.TrimStart('/')} {e.Metadata.GetMetadata<EnableRateLimitingAttribute>()!.PolicyName}")
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(
            ["GET /api/system/status zero.anonymous.system-status", "POST /api/auth/login zero.login.source"],
            policies);
    }

    // ---- 受入条件4：最低応答時間 ----

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-4")]
    public async Task Issue146_4_none_of_the_three_failures_answers_before_the_minimum_response_time()
    {
        // DI の時計は止まっている（FakeClock）。最低応答時間がそれで待つと、この試験は終わらない。
        var (tenant, user, _) = await SetUpAsync();
        var minimum = Services.GetRequiredService<IOptions<LoginProtectionOptions>>().Value.MinimumResponse;
        var browser = NewBrowser(Ip(50));
        await browser.VisitAsync();

        foreach (var body in new object[]
                 {
                     new { tenantCode = "kakuu-99", userId = user.UserId, password = Wrong, secondFactorCode = "000000" },
                     Body(tenant.Code, "nobody-0001"),
                     Body(tenant.Code, user.UserId),
                 })
        {
            var watch = Stopwatch.StartNew();
            using var response = await browser.SendAsync(HttpMethod.Post, AuthApi.Login, body);
            watch.Stop();
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.True(watch.Elapsed >= minimum, $"最低応答時間 {minimum.TotalMilliseconds}ms より速く返った：{watch.Elapsed.TotalMilliseconds:F0}ms");
        }
    }

    // ---- 受入条件5：存在しないログインIDの失敗の記録 ----

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-5")]
    public async Task Issue146_5_failures_for_missing_login_ids_from_one_source_are_written_once_per_ten_minutes()
    {
        var (tenant, _, _) = await SetUpAsync();
        var browser = NewBrowser(Ip(60));
        await browser.VisitAsync();
        for (var i = 0; i < 5; i++)
        {
            using var response = await browser.SendAsync(HttpMethod.Post, AuthApi.Login, Body(tenant.Code, $"nobody-{i:D4}"));
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        using (var other = await NewBrowser(Ip(61)).LoginAsync(new TestUser(tenant, "nobody-0100", "架空 不在", Wrong, SecretFor("nobody-0100"), false), Clock.GetUtcNow()))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, other.StatusCode);
        }

        var rows = (await ReadAuthAuditAsync(tenant)).Where(r => r.Action == "login.failed" && r.SubjectUserId is null).ToList();
        Assert.Equal(2, rows.Count); // 接続元60から1件、61から1件
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-5")]
    public void Issue146_5_when_the_record_limiter_is_full_it_does_not_write_and_logs_the_count_without_addresses()
    {
        var clock = new FakeClock();
        using var factory = LoggerFactory.Create(b => b.AddProvider(Logs));
        var limiter = new MissingLoginRecordLimiter(factory.CreateLogger<MissingLoginRecordLimiter>(), clock);
        var tenant = TenantId.New();
        for (var i = 0; i < MissingLoginRecordLimiter.Capacity; i++)
        {
            Assert.True(limiter.ShouldRecord(tenant, SourceKey.From(new IPAddress(BitConverter.GetBytes(0x0A000000 + i)))));
        }

        Assert.False(limiter.ShouldRecord(tenant, SourceKey.From(IPAddress.Parse("203.0.113.77")))); // 覚えがいっぱい：書かない側
        Assert.False(limiter.ShouldRecord(tenant, SourceKey.From(new IPAddress(BitConverter.GetBytes(0x0A000000))))); // 10分以内の2件目
        clock.Advance(MissingLoginRecordLimiter.Interval);
        Assert.True(limiter.ShouldRecord(tenant, SourceKey.From(IPAddress.Parse("203.0.113.78")))); // 古い覚えを片付けて書く

        var lines = Logs.Lines.Where(l => l.Contains("MissingLoginRecordLimiter", StringComparison.Ordinal)).ToList();
        Assert.Contains(lines, l => l.Contains("いっぱい", StringComparison.Ordinal) && l.Contains("1 件", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains(tenant.Value.ToString(), StringComparison.Ordinal) && l.Contains("1 件", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("203.0.113.", StringComparison.Ordinal) || l.Contains("10.0.", StringComparison.Ordinal));
    }

    // ---- 受入条件1：中継のヘッダー（設定がない構成） ----

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-1")]
    public async Task Issue146_1_without_proxy_settings_x_forwarded_for_changes_neither_the_source_nor_the_audit_and_is_logged_as_a_count()
    {
        var (tenant, user, _) = await SetUpAsync();
        var browser = NewBrowser(Ip(70));
        await browser.VisitAsync();
        for (var i = 0; i < 3; i++)
        {
            Clock.Advance(TimeSpan.FromSeconds(1));
            using var response = await SendWithForwardedForAsync(browser, "198.51.100.77", Body(tenant.Code, user.UserId));
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        var failures = (await ReadAuthAuditAsync(tenant)).Where(r => r.Action == "login.failed").ToList();
        Assert.All(failures, r => Assert.Contains("\"client_address\":\"192.0.2.70\"", r.Body, StringComparison.Ordinal));
        Assert.NotEqual(HttpStatusCode.OK, await LoginFromAsync(user, Ip(70))); // ロックの鍵もヘッダーではなく接続元
        Assert.Contains(Logs.Lines, l => l.Contains("X-Forwarded-For が届きました", StringComparison.Ordinal));
        Assert.DoesNotContain(Logs.Lines, l => l.Contains("198.51.100.77", StringComparison.Ordinal));
    }

    private static Task<HttpResponseMessage> SendWithForwardedForAsync(Browser browser, string forwardedFor, object body) =>
        browser.SendWithHeaderAsync(HttpMethod.Post, AuthApi.Login, body, "X-Forwarded-For", forwardedFor);

    // ---- 臨床安全レビュー必須1：再起動の後も、なじみの端末の本人は L2 に止められない ----

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-1")]
    public async Task Issue146_1_after_a_restart_the_familiar_source_is_loaded_from_the_database_before_requests()
    {
        var (tenant, user, _) = await SetUpAsync();
        Assert.Equal(HttpStatusCode.OK, await LoginFromAsync(user, Ip(80)));

        await using var restarted = Restart(loadOnStartup: true);
        await FillPerLoginIdLimitAsync(ip => BrowserOf(restarted, ip), tenant, user.UserId, 0);

        Assert.Equal(HttpStatusCode.OK, await LoginFromAsync(user, Ip(80), BrowserOf(restarted, Ip(80))));
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-3")]
    public async Task Issue146_3_without_the_startup_load_the_administrators_unlock_puts_the_familiar_source_back()
    {
        var (tenant, user, admin) = await SetUpAsync();
        Assert.Equal(HttpStatusCode.OK, await LoginFromAsync(user, Ip(81)));

        await using var restarted = Restart(loadOnStartup: false);
        await FillPerLoginIdLimitAsync(ip => BrowserOf(restarted, ip), tenant, user.UserId, 100);
        var before = await LoginFromAsync(user, Ip(81), BrowserOf(restarted, Ip(81)));

        var adminBrowser = BrowserOf(restarted, Ip(82));
        Assert.Equal(HttpStatusCode.OK, await LoginFromAsync(admin, Ip(82), adminBrowser));
        using var unlock = await adminBrowser.PostAsync($"/api/admin/users/{user.UserId}/unlock");
        var after = await LoginFromAsync(user, Ip(81), BrowserOf(restarted, Ip(81)));

        Assert.Equal(HttpStatusCode.TooManyRequests, before); // 記憶が空のまま（読み込みを止めた構成）
        Assert.Equal(HttpStatusCode.NoContent, unlock.StatusCode);
        Assert.Equal(HttpStatusCode.OK, after);
    }

    private WebApplicationFactory<Program> Restart(bool loadOnStartup) => Root.WithWebHostBuilder(builder =>
    {
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
            if (!loadOnStartup)
            {
                var loader = services.Single(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(FamiliarSourcesLoader));
                services.Remove(loader);
            }
        });
        SourceIpStartupFilter.Install(builder);
    });

    private static Browser BrowserOf(WebApplicationFactory<Program> app, string ip)
    {
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add(SourceIpStartupFilter.Header, ip);
        return new Browser(client);
    }

    private async Task<int> ReadUnfamiliarFailureCountAsync(TestUser user)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT unfamiliar_failure_count FROM access.user_account WHERE login_id = @id", connection);
        command.Parameters.AddWithValue("id", user.UserId);
        return (int)(await command.ExecuteScalarAsync(Ct))!;
    }
}

/// <summary>中継機の後ろに置いた構成（authentication.md 12.2節）。信用する中継機は 192.0.2.250 だけ。</summary>
public sealed class ForwardedHeaderTests : AuthTestBase
{
    private const string Proxy = "192.0.2.250";

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        SourceIpStartupFilter.Install(builder);
        builder.UseSetting("Zero:ReverseProxy:TrustedProxies:0", Proxy);
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-1")]
    public async Task Issue146_1_behind_a_trusted_proxy_the_rightmost_forwarded_address_is_the_source_and_forged_left_values_do_not_matter()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var viaProxy = NewBrowser(Proxy);
        await viaProxy.VisitAsync();
        var untrusted = NewBrowser("192.0.2.251");
        await untrusted.VisitAsync();

        using (await viaProxy.SendWithHeaderAsync(HttpMethod.Post, AuthApi.Login, Body(tenant.Code), "X-Forwarded-For", "198.51.100.20")) { }
        using (await viaProxy.SendWithHeaderAsync(HttpMethod.Post, AuthApi.Login, Body(tenant.Code), "X-Forwarded-For", "203.0.113.5, 198.51.100.21")) { }
        using (await untrusted.SendWithHeaderAsync(HttpMethod.Post, AuthApi.Login, Body(tenant.Code), "X-Forwarded-For", "198.51.100.22")) { }
        using (await viaProxy.SendAsync(HttpMethod.Post, AuthApi.Login, Body(tenant.Code))) { } // 中継機から、ヘッダーなし

        var addresses = (await ReadAuthAuditAsync(tenant)).Where(r => r.Action == "login.failed").Select(r => r.Body).ToList();
        Assert.Equal(4, addresses.Count);
        Assert.Contains("\"client_address\":\"198.51.100.20\"", addresses[0], StringComparison.Ordinal);
        Assert.Contains("\"client_address\":\"198.51.100.21\"", addresses[1], StringComparison.Ordinal);
        Assert.Contains("\"client_address\":\"192.0.2.251\"", addresses[2], StringComparison.Ordinal);
        Assert.Contains($"\"client_address\":\"{Proxy}\"", addresses[3], StringComparison.Ordinal);
        Assert.Contains(Logs.Lines, l => l.Contains("X-Forwarded-For がない・読めない", StringComparison.Ordinal));
        Assert.DoesNotContain(Logs.Lines, l => l.Contains("203.0.113.5", StringComparison.Ordinal));
    }

    private static object Body(string tenantCode) => new { tenantCode, userId = "nobody-0001", password = Wrong, secondFactorCode = "000000" };

    [Theory]
    [InlineData("TrustedNetworks:0", "0.0.0.0/0", "TrustedNetworks")]
    [InlineData("TrustedNetworks:0", "::/0", "TrustedNetworks")]
    [InlineData("TrustedNetworks:0", "10.0.0.0/8", "TrustedNetworks")]
    [InlineData("TrustedNetworks:0", "2001:db8::/32", "TrustedNetworks")]
    [InlineData("TrustedNetworks:0", "not-a-network", "TrustedNetworks")]
    [InlineData("TrustedNetworks:0", "::ffff:0.0.0.0/96", "TrustedNetworks")] // IPv4 の全体を IPv6 の形で書いた範囲（#183）
    [InlineData("TrustedNetworks:0", "::ffff:10.0.0.0/104", "TrustedNetworks")] // 10.0.0.0/8 に当たる
    [InlineData("TrustedNetworks:0", "::ffff:192.0.2.0/120", "TrustedNetworks")] // 狭くても IPv4 は IPv4 の形で書かせる
    [InlineData("TrustedNetworks:0", "::/80", "TrustedNetworks")] // /48 より狭いが、IPv4 を写した範囲を丸ごと含む
    [InlineData("TrustedNetworks:0", "::ffff:0:0/96", "TrustedNetworks")]
    [InlineData("TrustedProxies:0", "not-an-address", "TrustedProxies")]
    [InlineData("ForwardLimit", "0", "ForwardLimit")]
    [InlineData("ForwardLimit", "4", "ForwardLimit")]
    [Trait("Req", "REQ-ACCESS-146-1")]
    public void Issue146_1_unsafe_or_unreadable_proxy_settings_stop_the_start(string key, string value, string named)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Zero:ReverseProxy:" + key] = value }).Build();

        var error = Assert.Throws<InvalidOperationException>(() => ReverseProxy.Read(configuration));

        Assert.Contains("Zero:ReverseProxy:" + named, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(value, error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// IPv4 を IPv6 の形で書いた範囲は、/48 の確かめを抜けて IPv4 の利用者全員を中継機として信用させうるので、広さによらず起動を止める
    /// （#183。PR #181 のコードレビュー推奨1）。止めた理由が「広すぎる」ではなくこの条件であることまで照らす（lessons.md：当たった条件まで照らす）。
    /// </summary>
    [Theory]
    [InlineData("::ffff:0.0.0.0/96")]
    [InlineData("::ffff:10.0.0.0/104")]
    [InlineData("::ffff:192.0.2.0/120")]
    [InlineData("::ffff:192.0.2.1/128")]
    [InlineData("::/80")]
    [InlineData("::/48")]
    [Trait("Req", "REQ-ACCESS-146-1")]
    [Trait("Issue", "183-AC1")]
    public void Issue183_1_ranges_written_as_ipv4_mapped_ipv6_stop_the_start(string value)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Zero:ReverseProxy:TrustedNetworks:0"] = value }).Build();

        var error = Assert.Throws<InvalidOperationException>(() => ReverseProxy.Read(configuration));

        Assert.Contains("Zero:ReverseProxy:TrustedNetworks", error.Message, StringComparison.Ordinal);
        Assert.Contains("IPv4 を写した IPv6 の範囲", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(value, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("192.0.2.0/24")]
    [InlineData("2001:db8:1::/48")]
    [InlineData("2001:db8::/64")]
    [InlineData("::1/128")]
    [Trait("Req", "REQ-ACCESS-146-1")]
    [Trait("Issue", "183-AC1")]
    public void Issue183_1_ranges_that_do_not_touch_ipv4_mapped_addresses_are_still_accepted(string value)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Zero:ReverseProxy:TrustedNetworks:0"] = value }).Build();

        var proxy = ReverseProxy.Read(configuration);

        Assert.Single(proxy.Networks);
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-1")]
    public void Issue146_1_proxy_settings_drop_the_default_loopback_trust()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Zero:ReverseProxy:TrustedNetworks:0"] = "192.0.2.0/24",
            ["Zero:ReverseProxy:ForwardLimit"] = "2",
        }).Build();

        var proxy = ReverseProxy.Read(configuration);
        var options = proxy.Options();

        Assert.False(proxy.IsTrusted(IPAddress.Loopback));
        Assert.True(proxy.IsTrusted(IPAddress.Parse("192.0.2.9")));
        Assert.Empty(options.KnownProxies);
        Assert.Equal(2, options.ForwardLimit);
        Assert.Single(options.KnownIPNetworks);
    }
}

/// <summary>
/// L1 と #147 の照合の上限が両方効いていること（12.13節）。接続プールを4にして、照合の枠を1・待ち行列を4にする。
/// 最低応答時間を2秒にして、待ちの間に照合の枠を持たないことを確かめる。
/// </summary>
public sealed class LoginVerificationGateTests : AuthTestBase
{
    protected override string? ConnectionStringSuffix => ";Maximum Pool Size=4;Timeout=10";

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        SourceIpStartupFilter.Install(builder);
        builder.UseSetting("Zero:LoginProtection:MinimumResponseMilliseconds", "2000");
    }

    private static object Body(string tenantCode, int n) => new { tenantCode, userId = $"nobody-{n:D4}", password = "Kakuu-Pass-wrong9", secondFactorCode = "000000" };

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-1")]
    [Trait("Issue", "147-AC3")]
    public async Task Issue146_1_many_sources_at_once_beyond_the_verification_limit_get_429_with_the_same_body()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        Assert.Equal(1, Services.GetRequiredService<LoginVerificationGate>().PermitLimit);
        var browsers = new List<Browser>();
        for (var i = 0; i < 20; i++)
        {
            var browser = NewBrowser($"198.51.100.{i + 1}"); // L1 にも L2 にも当たらない数ずつ
            await browser.VisitAsync();
            browsers.Add(browser);
        }

        var responses = await Task.WhenAll(browsers.Select((b, i) => b.SendAsync(HttpMethod.Post, AuthApi.Login, Body(tenant.Code, i))));

        var limited = responses.Where(r => r.StatusCode == HttpStatusCode.TooManyRequests).ToList();
        Assert.NotEmpty(limited);
        Assert.All(responses, r => Assert.True(r.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests, $"応答 {(int)r.StatusCode}"));
        Assert.Equal(1, limited[0].Headers.RetryAfter?.Delta?.TotalSeconds);
        Assert.Equal(ProblemTypes.TooManyRequests, JsonNode.Parse(await limited[0].Content.ReadAsStringAsync(Ct))?["type"]?.GetValue<string>());
        foreach (var response in responses) response.Dispose();
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-1")]
    [Trait("Issue", "147-AC3")]
    public async Task Issue146_1_the_verification_slot_is_not_held_while_waiting_for_the_minimum_response_time()
    {
        // 枠1・待ち行列4。前の要求が照合の枠を返したのを見てから、次を送る。決まった間隔で送ると、混んだ CI で照合が
        // その間隔より遅いときに、枠の持ち方が正しくても待ち行列があふれて 429 になる（#714）。
        // 最低応答時間（2秒）の間も枠を持つなら、どの要求も、送ってから2秒がたつまで枠が返らない。
        var gate = Services.GetRequiredService<LoginVerificationGate>();
        Assert.Equal(1, gate.PermitLimit);
        var minimum = Services.GetRequiredService<IOptions<LoginProtectionOptions>>().Value.MinimumResponse;
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var browsers = new List<Browser>();
        for (var i = 0; i < 8; i++)
        {
            var browser = NewBrowser($"198.51.100.{i + 101}");
            await browser.VisitAsync();
            browsers.Add(browser);
        }

        var sent = new List<Task<HttpResponseMessage>>();
        var releasedAfter = new List<TimeSpan>(); // 送ってから、枠が返ったのを見るまで
        for (var i = 0; i < browsers.Count; i++)
        {
            var watch = Stopwatch.StartNew();
            sent.Add(browsers[i].SendAsync(HttpMethod.Post, AuthApi.Login, Body(tenant.Code, i)));
            while (gate.Statistics() is var now && (now.TotalSuccessfulLeases != i + 1 || now.CurrentAvailablePermits != 1))
            {
                Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60), $"{i + 1}件目の照合の枠が返らない");
                await Task.Delay(20, Ct);
            }

            releasedAfter.Add(watch.Elapsed);
        }

        var responses = await Task.WhenAll(sent);
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode));
        // 待ちの間も枠を持つ作りでは、枠が返るのは必ず最低応答時間の後になる（タイマーの刻みの分だけ手前で比べる）。
        // 混んで照合が遅い要求があってもよいように、1件でも手前で返れば、待ちの前に返していると分かる。
        var held = minimum - TimeSpan.FromMilliseconds(100);
        Assert.True(releasedAfter.Any(t => t < held), $"照合の枠が返るまで（ms）：{string.Join(", ", releasedAfter.Select(t => (int)t.TotalMilliseconds))}");
        foreach (var response in responses) response.Dispose();
    }
}

/// <summary>配置の設定 Zero:LoginProtection が範囲外なら起動しない（12.12節）。</summary>
public sealed class LoginProtectionSettingsTests
{
    [Theory]
    [InlineData(nameof(LoginProtectionOptions.PerSourcePermitLimit), 4)]
    [InlineData(nameof(LoginProtectionOptions.PerLoginIdPermitLimit), 1001)]
    [InlineData(nameof(LoginProtectionOptions.PerSourceWindowSeconds), 5)]
    [InlineData(nameof(LoginProtectionOptions.PerLoginIdWindowSeconds), 3601)]
    [InlineData(nameof(LoginProtectionOptions.MinimumResponseMilliseconds), 50)]
    [Trait("Req", "REQ-ACCESS-146-1")]
    public void Issue146_1_out_of_range_login_protection_settings_are_named_and_refused(string name, int value)
    {
        var options = new LoginProtectionOptions();
        typeof(LoginProtectionOptions).GetProperty(name)!.SetValue(options, value);

        var result = new LoginProtectionOptionsValidator().Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Zero:LoginProtection:" + name, result.FailureMessage, StringComparison.Ordinal);
        Assert.Empty(new LoginProtectionOptions().Problems()); // 既定値は範囲の中
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-1")]
    public async Task Issue146_1_the_application_does_not_start_with_an_out_of_range_setting()
    {
        await using var root = new ZeroApiFactory();
        await root.InitializeAsync();
        await using var app = root.WithWebHostBuilder(b => b.UseSetting("Zero:LoginProtection:MinimumResponseMilliseconds", "50"));

        var error = Assert.ThrowsAny<Exception>(() => app.CreateClient());

        Assert.Contains("MinimumResponseMilliseconds", error.ToString(), StringComparison.Ordinal);
    }
}
