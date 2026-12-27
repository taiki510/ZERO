using System.Net;
using System.Net.Http.Json;

namespace Zero.Api.Tests.Auth;

/// <summary>
/// 試験の道具 <see cref="Browser"/> が、画面と同じに「表示している利用者」を申告すること（#1287、session-user-match.md 3.1・8.3節）。
/// サーバーの照合の試験（SU-1〜11。2つ目のPR）が「前のタブ」を作るのに使うので、道具が後の利用者の値を送っていたら
/// 照合を外しても気づけない。アプリは起動せず、送った要求のヘッダーだけを見る。架空の利用者だけを使う。
/// </summary>
[Trait("Req", "NFR-012")]
public sealed class BrowserScreenUserTests
{
    private const string Hanako = "kakuu-01/test-user-01";
    private const string Jiro = "kakuu-01/test-user-02";
    private const string Business = "/api/patients";

    [Fact]
    public async Task Issue1287_browser_claims_the_logged_in_user_except_on_login_and_session()
    {
        using var server = new FakeServer();
        var browser = server.NewBrowser();
        Assert.Null(await server.ClaimAsync(browser, Business));

        await FakeServer.LogInAsync(browser, "test-user-01");
        Assert.Null(server.LastClaim);
        Assert.Equal(Hanako, await server.ClaimAsync(browser, Business));
        Assert.Equal(Hanako, await server.ClaimAsync(browser, AuthApi.Logout));
        Assert.Null(await server.ClaimAsync(browser, AuthApi.Session));
    }

    [Fact]
    public async Task Issue1287_old_tab_shares_cookies_but_keeps_claiming_its_own_user()
    {
        using var server = new FakeServer();
        var later = server.NewBrowser();
        await FakeServer.LogInAsync(later, "test-user-01");
        var oldTab = later.OpenTab();

        await FakeServer.LogInAsync(later, "test-user-02");

        Assert.Equal(later.Cookies[AuthApi.SessionCookie], oldTab.Cookies[AuthApi.SessionCookie]);
        Assert.Equal(Jiro, await server.ClaimAsync(later, Business));
        Assert.Equal(Hanako, await server.ClaimAsync(oldTab, Business));
        // セッションの確認が後の利用者を答えても、前のタブの申告は替わらない（画面と同じ。4.3節）
        await server.ClaimAsync(oldTab, AuthApi.Session);
        Assert.Equal(Hanako, await server.ClaimAsync(oldTab, Business));
    }

    [Fact]
    public async Task Issue1287_a_browser_given_only_cookies_learns_its_user_from_the_session()
    {
        using var server = new FakeServer();
        var browser = server.NewBrowser();
        await FakeServer.LogInAsync(browser, "test-user-01");
        var reopened = server.NewBrowser().WithCookies(new Dictionary<string, string>(browser.Cookies));
        Assert.Null(await server.ClaimAsync(reopened, Business));
        await server.ClaimAsync(reopened, AuthApi.Session);
        Assert.Equal(Hanako, await server.ClaimAsync(reopened, Business));
        Assert.Equal(Hanako, await server.ClaimAsync(browser.CopyCookies(), Business));
    }

    [Fact]
    public async Task Issue1287_an_explicit_claim_replaces_the_browsers_own()
    {
        using var server = new FakeServer();
        var browser = server.NewBrowser();
        await FakeServer.LogInAsync(browser, "test-user-01");
        using var response = await browser.SendWithHeaderAsync(HttpMethod.Get, Business, null, AuthApi.ScreenUserHeader, Jiro);
        Assert.Equal(Jiro, server.LastClaim);
    }

    /// <summary>ログインした利用者を覚え、セッションの確認で答えるだけの偽のサーバー。</summary>
    private sealed class FakeServer : HttpMessageHandler
    {
        private readonly HttpClient _client;
        private string? _userId;

        public FakeServer() => _client = new HttpClient(this, disposeHandler: false) { BaseAddress = new Uri("http://localhost") };

        /// <summary>最後の要求に付いていた申告（値が2つ以上なら「,」でつなぐ）。なければ null。</summary>
        public string? LastClaim { get; private set; }

        public Browser NewBrowser() => new(_client);

        public static async Task LogInAsync(Browser browser, string userId)
        {
            using var response = await browser.PostAsync(AuthApi.Login, new { userId });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        public async Task<string?> ClaimAsync(Browser browser, string path)
        {
            using var response = await browser.GetAsync(path);
            return LastClaim;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastClaim = request.Headers.TryGetValues(AuthApi.ScreenUserHeader, out var values) ? string.Join(",", values) : null;
            var path = request.RequestUri!.AbsolutePath;
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            if (path == AuthApi.Login)
            {
                var body = await request.Content!.ReadFromJsonAsync<Dictionary<string, string>>(cancellationToken);
                _userId = body!["userId"];
                response.Headers.Add("Set-Cookie", $"{AuthApi.SessionCookie}=kakuu-session-{_userId}; path=/");
            }

            if (path is AuthApi.Login or AuthApi.Session) response.Content = JsonContent.Create(new { tenantCode = "kakuu-01", userId = _userId });
            return response;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _client.Dispose();
            base.Dispose(disposing);
        }
    }
}
