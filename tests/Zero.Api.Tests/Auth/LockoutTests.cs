using Microsoft.AspNetCore.Hosting;
using System.Net;

namespace Zero.Api.Tests.Auth;

/// <summary>NFR-005（認証失敗の繰り返しでログインを止める）。回数と時間は医療機関ごとの設定（auth.lockout_failure_count、auth.lockout_duration）。</summary>
public sealed class LockoutTests : AuthTestBase
{
    private const int Failures = 3; // 設定の下限（範囲 3〜10）
    private static readonly TimeSpan Duration = TimeSpan.FromMinutes(5); // 設定の下限（範囲 5〜1440 分）

    /// <summary>
    /// ロックを確かめる試験が、（医療機関コード、ログインID）ごとの回数の制限（#146 の L2。既定 1分に10回）の 429 で通ってしまわないよう、
    /// この試験の起動では L2 を大きくする（authentication.md 12.13節「既存の試験への影響」）。L2 そのものは LoginRateLimitTests が確かめる。
    /// </summary>
    protected override void ConfigureHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder) =>
        builder.UseSetting("Zero:LoginProtection:PerLoginIdPermitLimit", "1000");

    private async Task<(TestTenant Tenant, TestUser User, TestUser Bystander)> SetUpAsync()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        await SetTenantSettingAsync(tenant, "auth.lockout_failure_count", Failures.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await SetTenantSettingAsync(tenant, "auth.lockout_duration", "5");
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");
        var bystander = await CreateUserAsync(tenant, "test-user-02", "試験 花子");
        return (tenant, user, bystander);
    }

    private async Task FailAsync(Browser browser, TestUser user, int times)
    {
        for (var i = 0; i < times; i++)
        {
            Clock.Advance(TimeSpan.FromSeconds(1));
            using var response = await browser.LoginAsync(user, Clock.GetUtcNow(), password: Wrong);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "NFR-005-1")]
    public async Task NFR005_1_after_the_set_number_of_failures_even_the_right_password_and_code_cannot_log_in()
    {
        var (_, user, _) = await SetUpAsync();
        var browser = NewBrowser();
        await FailAsync(browser, user, Failures);
        Clock.Advance(TimeSpan.FromSeconds(31));

        using var right = await browser.LoginAsync(user, Clock.GetUtcNow());
        using var session = await browser.GetAsync(AuthApi.Session);

        Assert.True(right.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Locked or HttpStatusCode.TooManyRequests);
        Assert.Equal(HttpStatusCode.Unauthorized, session.StatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-005-1")]
    public async Task NFR005_1_one_failure_fewer_than_the_limit_does_not_lock()
    {
        var (_, user, _) = await SetUpAsync();
        var browser = NewBrowser();
        await FailAsync(browser, user, Failures - 1);
        Clock.Advance(TimeSpan.FromSeconds(31));

        using var right = await browser.LoginAsync(user, Clock.GetUtcNow());

        Assert.Equal(HttpStatusCode.OK, right.StatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-005-1")]
    public async Task NFR005_1_locking_one_account_does_not_stop_the_other_accounts()
    {
        var (_, user, bystander) = await SetUpAsync();
        await FailAsync(NewBrowser(), user, Failures);
        Clock.Advance(TimeSpan.FromSeconds(31));

        using var other = await NewBrowser().LoginAsync(bystander, Clock.GetUtcNow());

        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-005-1")]
    public async Task NFR005_1_failures_sent_at_the_same_time_cannot_get_past_the_limit()
    {
        var (_, user, _) = await SetUpAsync();
        var attempts = Enumerable.Range(0, Failures * 5)
            .Select(async _ =>
            {
                var browser = NewBrowser();
                using var response = await browser.LoginAsync(user, Clock.GetUtcNow(), password: Wrong);
                return response.StatusCode;
            });

        var results = await Task.WhenAll(attempts);
        Clock.Advance(TimeSpan.FromSeconds(31));
        using var right = await NewBrowser().LoginAsync(user, Clock.GetUtcNow());

        Assert.All(results, r => Assert.True((int)r < 500));
        Assert.NotEqual(HttpStatusCode.OK, right.StatusCode); // 数え落としがなく、設定の回数でとまっている
        Assert.Equal(HttpStatusCode.Unauthorized, right.StatusCode); // 回数の制限（429）ではなく、ロックで止まっている（#146）
    }

    [Fact]
    [Trait("Req", "NFR-005-1")]
    public async Task NFR005_1_the_lock_reply_does_not_tell_an_attacker_whether_the_user_exists()
    {
        var (_, user, _) = await SetUpAsync();
        var browser = NewBrowser();
        await FailAsync(browser, user, Failures);
        var ghost = user with { UserId = "test-nobody-99" };
        for (var i = 0; i < Failures; i++)
        {
            using var failure = await browser.LoginAsync(ghost, Clock.GetUtcNow(), password: Wrong);
        }

        using var lockedReply = await browser.LoginAsync(user, Clock.GetUtcNow());
        using var ghostReply = await browser.LoginAsync(ghost, Clock.GetUtcNow());

        Assert.Equal(ghostReply.StatusCode, lockedReply.StatusCode);
        Assert.True(TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(
            await lockedReply.Content.ReadAsStringAsync(Ct), await ghostReply.Content.ReadAsStringAsync(Ct)));
    }

    [Fact]
    [Trait("Req", "NFR-005-2")]
    public async Task NFR005_2_after_the_set_time_the_account_can_log_in_again_but_not_a_moment_before()
    {
        var (_, user, _) = await SetUpAsync();
        var browser = NewBrowser();
        await FailAsync(browser, user, Failures);

        Clock.Advance(Duration - TimeSpan.FromSeconds(Failures + 10));
        using var early = await NewBrowser().LoginAsync(user, Clock.GetUtcNow());
        Clock.Advance(TimeSpan.FromSeconds(Failures + 10) + TimeSpan.FromSeconds(31));
        using var later = await NewBrowser().LoginAsync(user, Clock.GetUtcNow());

        Assert.NotEqual(HttpStatusCode.OK, early.StatusCode);
        Assert.Equal(HttpStatusCode.OK, later.StatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-005-2")]
    public async Task NFR005_2_attempts_during_the_lock_do_not_extend_it_forever()
    {
        var (_, user, _) = await SetUpAsync();
        var browser = NewBrowser();
        await FailAsync(browser, user, Failures);

        // ロック中に試しても、時間（5分）の終わりは後ろにずれない。攻撃者が本人を締め出し続けられない。
        for (var i = 0; i < 4; i++)
        {
            Clock.Advance(TimeSpan.FromSeconds(60));
            using var attempt = await browser.LoginAsync(user, Clock.GetUtcNow(), password: Wrong);
        }

        Clock.Advance(TimeSpan.FromSeconds(60));
        using var right = await NewBrowser().LoginAsync(user, Clock.GetUtcNow());

        Assert.Equal(HttpStatusCode.OK, right.StatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-005-3")]
    public async Task NFR005_3_the_lock_and_the_release_are_in_the_audit_log_without_the_password()
    {
        var (tenant, user, _) = await SetUpAsync();
        await FailAsync(NewBrowser(), user, Failures);
        Clock.Advance(Duration + TimeSpan.FromSeconds(31));
        using var released = await NewBrowser().LoginAsync(user, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, released.StatusCode);

        var audit = await ReadAuthAuditAsync(tenant);

        Assert.Contains(audit, a => a.Action.Contains("lockout", StringComparison.OrdinalIgnoreCase) && a.SubjectUserId == user.UserId);
        Assert.Contains(audit, a => a.Action.Contains("unlock", StringComparison.OrdinalIgnoreCase) && a.SubjectUserId == user.UserId);
        Assert.DoesNotContain(audit, a => a.Body.Contains(Wrong, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "NFR-005-1")]
    public async Task NFR005_1_a_failure_in_one_clinic_does_not_count_against_the_same_user_id_in_another_clinic()
    {
        var (_, userA, _) = await SetUpAsync();
        var other = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        var userB = await CreateUserAsync(other, userA.UserId, "試験 次郎"); // 利用者IDの一意は医療機関の中だけ
        await FailAsync(NewBrowser(), userA, Failures);
        Clock.Advance(TimeSpan.FromSeconds(31));

        using var login = await NewBrowser().LoginAsync(userB, Clock.GetUtcNow());

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }
}
