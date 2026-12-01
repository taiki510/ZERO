using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Auth;

/// <summary>
/// NFR-012（離席時の自動ロック）と、#83 に渡された3点（web-shell.md 2.1・3節）：
/// (1) ロックの状態をサーバーのセッションに持つ、(2) 「別の利用者」でログアウトAPIを呼ぶ、(3) ロックの確認で無操作の時刻を延ばさない。
/// 画面（再読み込み・別のタブ）は、サーバーの応答だけで決まる。ブラウザの代わりに <see cref="Browser"/> を使い、
/// 「同じ入れ物で呼び直す」を再読み込み・別のタブ、「入れ物の複製」を Cookie の持ち出しとして試す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class SessionLockTests : AuthTestBase
{
    private static readonly TimeSpan Idle = TimeSpan.FromMinutes(10);

    private async Task<(Browser Browser, TestUser User, TestUser Other)> LoggedInAsync()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        await SetTenantSettingAsync(tenant, "auth.idle_lock_after", "10");
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");
        var other = await CreateUserAsync(tenant, "test-user-02", "試験 花子");
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(user, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return (browser, user, other);
    }

    private static async Task LockAsync(Browser browser)
    {
        using var response = await browser.PostAsync(AuthApi.Lock);
        Assert.True(response.IsSuccessStatusCode, $"ロックのAPIが成功しない：{(int)response.StatusCode}");
    }

    [Fact]
    [Trait("Req", "NFR-012-1")]
    public async Task NFR012_1_a_locked_session_does_not_reach_the_workspace_after_a_reload()
    {
        var (browser, user, _) = await LoggedInAsync();
        await AssertWorkspaceAsync(await browser.GetAsync(AuthApi.Session), user);
        await LockAsync(browser);

        // 再読み込み＝起動時の GET /api/auth/session をもう一度呼ぶ。画面の状態は何も引き継がない。
        using var reload = await browser.GetAsync(AuthApi.Session);

        await AssertNotWorkspaceAsync(reload, "ロック中の再読み込み");
    }

    [Fact]
    [Trait("Req", "NFR-012-1")]
    public async Task NFR012_1_a_locked_session_does_not_reach_the_workspace_in_another_tab_or_with_a_copied_cookie()
    {
        var (browser, _, _) = await LoggedInAsync();
        var copiedCookies = browser.CopyCookies(); // 別の端末・別のプロファイルに Cookie の値を持ち出した場合
        await LockAsync(browser);

        using var otherTab = await browser.GetAsync(AuthApi.Session); // 同じブラウザの別のタブは Cookie を共有する
        using var copied = await copiedCookies.GetAsync(AuthApi.Session);

        await AssertNotWorkspaceAsync(otherTab, "ロック中の別のタブ");
        await AssertNotWorkspaceAsync(copied, "ロック中の、持ち出した Cookie");
    }

    [Fact]
    [Trait("Req", "NFR-012-1")]
    public async Task NFR012_1_every_business_api_rejects_a_locked_session()
    {
        var (browser, _, _) = await LoggedInAsync();
        await LockAsync(browser);

        var endpoints = BusinessEndpoints().ToList();
        Assert.NotEmpty(endpoints); // 業務のAPIが1つもないと、この試験は何も確かめない。#83 は認証が要るAPI（管理など）を最低1つ持つ
        foreach (var (method, pattern) in endpoints)
        {
            using var response = await browser.SendAsync(MethodOf(method), Concretize(pattern), method is "GET" or "HEAD" ? null : new { });
            Assert.True(
                response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.Locked,
                $"{method} {pattern} がロック中のセッションを通した：{(int)response.StatusCode}");
        }
    }

    [Fact]
    [Trait("Req", "NFR-012-1")]
    public async Task NFR012_1_the_lock_is_released_only_by_re_authenticating_as_the_same_user()
    {
        var (browser, user, _) = await LoggedInAsync();
        await LockAsync(browser);
        Clock.Advance(TimeSpan.FromSeconds(31)); // 同じワンタイムコードを使い回さない

        using var wrongPassword = await browser.LoginAsync(user, Clock.GetUtcNow(), password: "Kakuu-Pass-wrong9");
        using var stillLocked = await browser.GetAsync(AuthApi.Session);
        using var noSecondFactor = await browser.LoginAsync(user, Clock.GetUtcNow(), code: "000000");
        using var stillLockedAfterBadCode = await browser.GetAsync(AuthApi.Session);

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, noSecondFactor.StatusCode);
        await AssertNotWorkspaceAsync(stillLocked, "誤ったパスワードの後");
        await AssertNotWorkspaceAsync(stillLockedAfterBadCode, "誤った2つ目の要素の後");

        using var reAuth = await browser.LoginAsync(user, Clock.GetUtcNow());
        using var released = await browser.GetAsync(AuthApi.Session);

        Assert.Equal(HttpStatusCode.OK, reAuth.StatusCode);
        await AssertWorkspaceAsync(released, user);
    }

    [Fact]
    [Trait("Req", "NFR-012-1")]
    public async Task NFR012_1_another_users_credentials_do_not_release_the_lock_of_the_first_user()
    {
        var (browser, user, other) = await LoggedInAsync();
        await LockAsync(browser);
        Clock.Advance(TimeSpan.FromSeconds(31));

        // 別の利用者の正しい資格情報（パスワードと2つ目の要素）でロックを解こうとする。
        using var attempt = await browser.LoginAsync(other, Clock.GetUtcNow());
        using var session = await browser.GetAsync(AuthApi.Session);

        // 拒まれるか、利用者が入れ替わった新しいセッション（前の利用者の業務画面ではない）になるか。前の利用者の画面は解けない。
        Assert.NotEqual(user.UserId, (await JsonOf(session))?["userId"]?.GetValue<string>());
        // ロックした利用者の Cookie の値のほうは、解けないまま。
    }

    [Fact]
    [Trait("Req", "NFR-012-2")]
    public async Task NFR012_2_a_session_idle_past_the_server_limit_is_rejected_without_any_help_from_the_screen()
    {
        var (browser, _, _) = await LoggedInAsync();
        var copied = browser.CopyCookies();

        Clock.Advance(Idle + TimeSpan.FromSeconds(1)); // 画面のタイマーは止まっている（タブが隠れている、端末がスリープ）

        using var response = await browser.GetAsync(AuthApi.Session);
        using var viaCopy = await copied.GetAsync(AuthApi.Session);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, viaCopy.StatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-012-2")]
    public async Task NFR012_2_business_apis_reject_an_expired_session()
    {
        var (browser, _, _) = await LoggedInAsync();
        Clock.Advance(Idle + TimeSpan.FromSeconds(1));

        foreach (var (method, pattern) in BusinessEndpoints())
        {
            using var response = await browser.SendAsync(MethodOf(method), Concretize(pattern), method is "GET" or "HEAD" ? null : new { });
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "NFR-012-1")]
    public async Task NFR012_1_the_session_reply_reports_the_idle_limit_the_server_enforces()
    {
        var (browser, _, _) = await LoggedInAsync();

        var json = await JsonOf(await browser.GetAsync(AuthApi.Session));

        // 画面の自動ロックの時間（1〜3600秒）は、サーバーが失効させる時間と同じ値。設定は10分。
        Assert.Equal((int)Idle.TotalSeconds, json?["idleTimeoutSeconds"]?.GetValue<int>());
    }

    // ---- #83 に渡す3点の3つ目：ロックの確認でサーバーの期限を延ばさない ----

    [Fact]
    [Trait("Req", "NFR-012-2")]
    public async Task NFR012_2_checking_the_session_at_lock_time_does_not_extend_the_server_limit()
    {
        var (browser, _, _) = await LoggedInAsync();

        Clock.Advance(Idle - TimeSpan.FromMinutes(1)); // 無操作のまま、期限の1分前
        using var confirm = await browser.GetAsync(AuthApi.Session); // 画面がロックするときの確認
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        Clock.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1)); // 最後の操作（ログイン）から期限を過ぎる

        using var after = await browser.GetAsync(AuthApi.Session);

        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode); // 確認のぶんだけ期限が延びていない
    }

    [Fact]
    [Trait("Req", "NFR-012-2")]
    public async Task NFR012_2_locking_does_not_extend_the_server_limit_either()
    {
        var (browser, _, _) = await LoggedInAsync();

        Clock.Advance(Idle - TimeSpan.FromMinutes(1));
        await LockAsync(browser);
        Clock.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1));

        using var after = await browser.GetAsync(AuthApi.Session);

        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode); // ロック中のまま放置されても、失効はログインから数えた期限
    }

    // ---- #83 に渡す3点の2つ目：「別の利用者でログインする」はログアウトAPIでサーバーのセッションを失効させる ----

    [Fact]
    [Trait("Req", "NFR-012-3")]
    public async Task NFR012_3_logging_out_from_the_lock_screen_ends_the_server_session_so_a_reload_does_not_return_to_the_first_user()
    {
        var (browser, _, _) = await LoggedInAsync();
        var copied = browser.CopyCookies();
        await LockAsync(browser);

        using var logout = await browser.PostAsync(AuthApi.Logout); // 「別の利用者でログインする」
        using var reload = await browser.GetAsync(AuthApi.Session); // 次のログインが起きないまま再読み込み
        using var viaCopy = await copied.GetAsync(AuthApi.Session); // Cookie を消しただけではなく、サーバー側で失効している

        Assert.True(logout.IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, reload.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, viaCopy.StatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-012-3")]
    public async Task NFR012_3_after_logout_the_next_user_gets_their_own_session_and_the_old_cookie_stays_dead()
    {
        var (browser, user, other) = await LoggedInAsync();
        var oldCookies = browser.CopyCookies();
        await LockAsync(browser);
        using var logout = await browser.PostAsync(AuthApi.Logout);
        Clock.Advance(TimeSpan.FromSeconds(31));

        using var login = await browser.LoginAsync(other, Clock.GetUtcNow());
        using var session = await browser.GetAsync(AuthApi.Session);
        using var oldSession = await oldCookies.GetAsync(AuthApi.Session);

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        await AssertWorkspaceAsync(session, other);
        Assert.NotEqual(user.UserId, (await JsonOf(session))?["userId"]?.GetValue<string>());
        Assert.Equal(HttpStatusCode.Unauthorized, oldSession.StatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-012-3")]
    public async Task NFR012_3_logging_out_without_a_session_or_twice_does_not_fail()
    {
        var (browser, _, _) = await LoggedInAsync();
        using var first = await browser.PostAsync(AuthApi.Logout);
        using var second = await browser.PostAsync(AuthApi.Logout); // 二重に送った
        using var anonymous = await NewBrowser().PostAsync(AuthApi.Logout);

        foreach (var response in new[] { first, second, anonymous })
        {
            Assert.True((int)response.StatusCode < 500, $"ログアウトが 5xx：{(int)response.StatusCode}");
        }
    }

    // ---- 失敗の場合：二重に送った、順序、別の利用者 ----

    [Fact]
    [Trait("Req", "NFR-012-1")]
    public async Task NFR012_1_locking_twice_is_harmless_and_the_session_stays_locked()
    {
        var (browser, _, _) = await LoggedInAsync();

        await LockAsync(browser);
        await LockAsync(browser); // 二重に送った
        using var session = await browser.GetAsync(AuthApi.Session);

        await AssertNotWorkspaceAsync(session, "二重のロックの後");
    }

    [Fact]
    [Trait("Req", "NFR-012-1")]
    public async Task NFR012_1_an_anonymous_caller_cannot_lock_or_unlock_anyones_session()
    {
        var (browser, user, _) = await LoggedInAsync();
        var anonymous = NewBrowser();

        using var lockAttempt = await anonymous.PostAsync(AuthApi.Lock);
        using var session = await browser.GetAsync(AuthApi.Session);

        Assert.Equal(HttpStatusCode.Unauthorized, lockAttempt.StatusCode);
        await AssertWorkspaceAsync(session, user); // 他人のロックの操作で、利用者の作業が止まらない
    }

    [Fact]
    [Trait("Req", "NFR-012-1")]
    public async Task NFR012_1_two_parallel_re_authentications_with_the_same_one_time_code_do_not_produce_two_unlocked_sessions()
    {
        var (browser, user, _) = await LoggedInAsync();
        await LockAsync(browser);
        Clock.Advance(TimeSpan.FromSeconds(31));
        var body = Browser.LoginBody(user, Clock.GetUtcNow());
        var tabs = new[] { browser.CopyCookies(), browser.CopyCookies() };

        var responses = await Task.WhenAll(tabs.Select(t => t.PostAsync(AuthApi.Login, body)));

        Assert.All(responses, r => Assert.True((int)r.StatusCode < 500));
        // ワンタイムコードは一度きり。同じコードの二重送信で成功するのは多くて1つ。
        Assert.True(responses.Count(r => r.StatusCode == HttpStatusCode.OK) <= 1);
    }

    [Fact]
    [Trait("Req", "NFR-012-3")]
    public async Task NFR012_3_a_session_expired_on_the_server_while_the_screen_was_locked_asks_for_a_full_login()
    {
        var (browser, user, _) = await LoggedInAsync();
        await LockAsync(browser);
        Clock.Advance(Idle + TimeSpan.FromMinutes(5));

        using var session = await browser.GetAsync(AuthApi.Session);
        using var afterExpiry = await browser.LoginAsync(user, Clock.GetUtcNow());

        Assert.Equal(HttpStatusCode.Unauthorized, session.StatusCode);
        Assert.Equal(HttpStatusCode.OK, afterExpiry.StatusCode); // 失効後は新しいログインとして通る
        await AssertWorkspaceAsync(await browser.GetAsync(AuthApi.Session), user);
    }

    [Fact]
    [Trait("Req", "NFR-012-3")]
    public async Task NFR012_3_a_session_cookie_replaced_by_another_users_login_in_a_second_tab_is_visible_in_the_session_reply()
    {
        // web-shell.md 3節「別のタブで別の利用者がログインしたとき」。サーバーは常に Cookie の持ち主を答え、
        // 画面が前の利用者の名前を出し続けないために、応答の userId で照合できることを確かめる。
        var (browser, user, other) = await LoggedInAsync();
        Clock.Advance(TimeSpan.FromSeconds(31));

        using var secondTabLogin = await browser.LoginAsync(other, Clock.GetUtcNow()); // 同じ Cookie の入れ物＝同じブラウザ
        var json = await JsonOf(await browser.GetAsync(AuthApi.Session));

        Assert.Equal(HttpStatusCode.OK, secondTabLogin.StatusCode);
        Assert.Equal(other.UserId, json?["userId"]?.GetValue<string>());
        Assert.NotEqual(user.UserId, json?["userId"]?.GetValue<string>());
    }
}
