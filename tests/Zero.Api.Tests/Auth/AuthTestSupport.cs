using Microsoft.AspNetCore.Builder;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Tenancy;

namespace Zero.Api.Tests.Auth;

// 認証（#83、リスクA）の受入テストの共通部分。実装より先に、実装者とは別に書いている（qa、PR #115）。
// 「仮定」は #83 の設計メモ docs/specs/authentication.md に合わせて埋めた（実装担当）。仮定から変えた点は authentication.md 11節に記録した：
// 初期の管理者は HTTP のAPIではなく運用者のコマンド（tenant-isolation.md 3.4節）、セッションの Cookie の名前を明示した。
// 架空のデータだけを使う（試験 太郎、kakuu-01 など）。

/// <summary>#83 の設計で確定したら直す、APIの形の仮定。試験の本体はこの定数だけを通して呼ぶ。</summary>
public static class AuthApi
{
    // web-shell.md 3節で確定している形（ただしログインは tenant-isolation.md 3.3節のとおり医療機関コードも受け取る）
    public const string Session = "/api/auth/session";
    public const string Login = "/api/auth/login";

    // web-shell.md 3節の「例」。ロックを知らせるAPI
    public const string Lock = "/api/auth/lock";

    // web-shell.md 3節の必須事項2が「ログアウトのAPI」と書くだけで、パスは決まっていない（仮定）
    public const string Logout = "/api/auth/logout";

    // authentication.md 7節で確定
    public const string ChangePassword = "/api/auth/password";
    public const string EnrollSecondFactor = "/api/auth/second-factor";

    /// <summary>2つ目の要素の登録の本文。本人確認の方法は #84 の実装Cで必須になる（docs/specs/staff-administration.md 8.2）。架空の値。</summary>
    public static object EnrollSecondFactorBody => new { identityVerificationMethod = "窓口で職員証を確認（試験）" };

    // PR #115 のレビューで足した：画面の操作を知らせ、サーバーの無操作の時刻を進める（authentication.md 3.3節の5）
    public const string Activity = "/api/auth/activity";

    /// <summary>セッションの Cookie の名前（authentication.md 3.2節）。偽造リクエスト対策の Cookie と取り違えないために名前で選ぶ。</summary>
    public const string SessionCookie = "zero-session";

    public static string AdminResetPassword(string userId) => $"/api/admin/users/{Uri.EscapeDataString(userId)}/password-reset";

    /// <summary>偽造リクエスト対策：応答の Set-Cookie で渡る要求用トークンの Cookie 名と、返すヘッダー名（仮定。SPA の定番の形）。</summary>
    public const string AntiforgeryCookie = "XSRF-TOKEN";
    public const string AntiforgeryHeader = "X-XSRF-TOKEN";

    /// <summary>画面が表示している利用者の申告（「医療機関コード/利用者ID」。session-user-match.md 3.1節、#1287）。</summary>
    public const string ScreenUserHeader = "X-Zero-Screen-User";

    /// <summary>
    /// 認証なしで応答してよいエンドポイント（NFR-001 の3）。死活確認など患者情報を含まないものだけ。
    /// 実装側にも同じ一覧がコードとして明示されること（受入条件3）。
    /// </summary>
    public static readonly IReadOnlySet<string> AnonymousAllowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "GET /healthz",
        "GET /api/system/status",
        $"GET {Session}", // 未ログインには 401 を返すだけ
        $"POST {Login}",
        $"POST {Logout}", // 未ログインなら何もしない
        // 初期の管理者は運用者のコマンドで作り、HTTP の入口を持たない（authentication.md 7.6節。NFR-060 の1）
    };

    /// <summary>ロック中でも呼べる認証の入口。業務のAPIはこれ以外のすべて。</summary>
    public static readonly IReadOnlySet<string> AllowedWhileLocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        $"GET {Session}", $"POST {Login}", $"POST {Logout}", $"POST {Lock}",
    };
}

public sealed record TestTenant(Guid Id, string Code, string DisplayName);

/// <summary>架空の利用者。<see cref="SecondFactorSecret"/> は2つ目の要素（ワンタイムコード）の共有鍵。</summary>
public sealed record TestUser(TestTenant Tenant, string UserId, string DisplayName, string Password, byte[] SecondFactorSecret, bool IsAdmin);

public sealed record AuditRow(string Action, string? SubjectUserId, string Body);

/// <summary>端末の時計の代わり。認証・セッション・ロックの時間は DI の <see cref="TimeProvider"/> から取る前提（仮定）。</summary>
public sealed class FakeClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>ログの出力を集める（NFR-004 の2：パスワードがログに出ない）。</summary>
public sealed class LogSink : ILoggerProvider
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines = new();
    public IReadOnlyCollection<string> Lines => _lines.ToArray();
    public ILogger CreateLogger(string categoryName) => new Sink(categoryName, _lines);
    public void Dispose() { }

    private sealed class Sink(string category, System.Collections.Concurrent.ConcurrentQueue<string> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Enqueue($"{category}: {formatter(state, exception)} {exception}");
    }
}

/// <summary>RFC 6238 のワンタイムコード（30秒、6桁、HMAC-SHA1）。試験が自前で作る。</summary>
public static class Totp
{
    public static string Code(byte[] secret, DateTimeOffset at)
    {
        var step = at.ToUnixTimeSeconds() / 30;
        Span<byte> counter = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(counter, step);
        var hash = CryptographicOperations.HmacData(HashAlgorithmName.SHA1, secret, counter);
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// ブラウザの代わり。Cookie を自分で保つので、「再読み込み」「別のタブ」（同じ入れ物で呼び直す）と、
/// 「Cookie の値を別の端末に持ち出す」（<see cref="CopyCookies"/>）を区別して試せる。
/// 画面と同じに、表示している利用者をヘッダーで申告する（session-user-match.md 3.1節。#1287）。
/// </summary>
public sealed class Browser
{
    private readonly HttpClient _client;
    private readonly Dictionary<string, string> _jar;

    public Browser(HttpClient client, IDictionary<string, string>? cookies = null)
        : this(client, cookies is null ? [] : new Dictionary<string, string>(cookies), null)
    {
    }

    private Browser(HttpClient client, Dictionary<string, string> jar, string? screenUser)
    {
        _client = client;
        _jar = jar;
        ScreenUser = screenUser;
    }

    public IReadOnlyDictionary<string, string> Cookies => _jar;

    /// <summary>このブラウザがつなぐアプリの DB（準備で直接書く試験用の部品が使う。#84 の PutRolesAsync）。</summary>
    public TestDatabase? Database { get; init; }

    /// <summary>
    /// この画面が表示している利用者（「医療機関コード/利用者ID」）。まだ決まっていなければ null（ヘッダーを付けずに送る）。
    /// 成功したログインの応答でその利用者になり（画面は別の利用者のログインでページを読み込み直す）、
    /// セッションの確認の応答では、まだ決まっていないときだけ決まる（起動時の確認。後の確認では替わらない）。
    /// </summary>
    public string? ScreenUser { get; private set; }

    /// <summary>いまの Cookie をそのまま持った別のブラウザ（盗まれた Cookie の再利用を試す）。</summary>
    public Browser CopyCookies() => new(_client, new Dictionary<string, string>(_jar), ScreenUser) { Database = Database };

    /// <summary>同じ入れ物（HTTP クライアント）で、指定した Cookie だけを持つ別のブラウザ。</summary>
    /// <param name="showing">Cookie の持ち主のブラウザ。表示している利用者を引き継ぐ（省くと、このブラウザのもの）。</param>
    public Browser WithCookies(IDictionary<string, string> cookies, Browser? showing = null) =>
        new(_client, new Dictionary<string, string>(cookies), (showing ?? this).ScreenUser) { Database = Database };

    /// <summary>
    /// 同じブラウザの別のタブ。Cookie の入れ物は共有し（どちらかのログイン・ログアウトが両方に効く）、表示している利用者はタブごとに持つ。
    /// 片方で別の利用者がログインすると、もう片方は前の利用者を表示したままの「前のタブ」になる。
    /// </summary>
    public Browser OpenTab() => new(_client, _jar, ScreenUser) { Database = Database };

    /// <param name="antiforgeryToken">ヘッダーに付けるトークンを指定の値にする（別のブラウザのトークンを付ける試験）。</param>
    /// <param name="extraHeader">足すヘッダー。<see cref="AuthApi.ScreenUserHeader"/> を渡すと、いまの利用者の代わりにその値だけを送る。</param>
    /// <param name="claims">申告のヘッダーの値の並び（空なら付けない、2つ以上なら同じ名前のヘッダーを重ねる）。省くと、画面が表示している利用者（#1287）。</param>
    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null, bool withAntiforgery = true, string? antiforgeryToken = null, (string Name, string Value)? extraHeader = null, IReadOnlyList<string>? claims = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (extraHeader is { } extra) request.Headers.Add(extra.Name, extra.Value);
        if (_jar.Count > 0) request.Headers.Add("Cookie", string.Join("; ", _jar.Select(kv => $"{kv.Key}={kv.Value}")));
        if (antiforgeryToken is not null) request.Headers.Add(AuthApi.AntiforgeryHeader, antiforgeryToken);
        else if (withAntiforgery && _jar.TryGetValue(AuthApi.AntiforgeryCookie, out var token)) request.Headers.Add(AuthApi.AntiforgeryHeader, token);
        // ログインとセッションの確認には付けない（画面の出口と同じ。session-user-match.md 4.1節の1）。
        if (claims is not null)
        {
            if (claims.Count > 0) Assert.True(request.Headers.TryAddWithoutValidation(AuthApi.ScreenUserHeader, claims));
        }
        else if (ScreenUser is { } screenUser && path is not (AuthApi.Login or AuthApi.Session) && extraHeader?.Name != AuthApi.ScreenUserHeader)
            request.Headers.Add(AuthApi.ScreenUserHeader, screenUser);
        if (body is HttpContent raw) request.Content = raw; // 形の崩れた本文をそのまま送る試験（#221）
        else if (body is not null) request.Content = JsonContent.Create(body);

        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
        foreach (var setCookie in response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
        {
            var pair = setCookie.Split(';', 2)[0];
            var eq = pair.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0) continue;
            var name = pair[..eq].Trim();
            var value = pair[(eq + 1)..].Trim();
            var expired = setCookie.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase)
                          || setCookie.Contains("max-age=0", StringComparison.OrdinalIgnoreCase);
            if (value.Length == 0 || expired) _jar.Remove(name); else _jar[name] = value;
        }

        if (path == AuthApi.Login || (path == AuthApi.Session && ScreenUser is null)) ScreenUser = await UserOfAsync(response) ?? ScreenUser;
        return response;
    }

    /// <summary>セッションの応答（業務画面に進める 200、ロック中の 200、新しいパスワードが要る 403）の利用者。ほかの応答は null。</summary>
    private static async Task<string?> UserOfAsync(HttpResponseMessage response)
    {
        if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Forbidden)) return null;
        // 本文は読み込み済み（SendAsync の既定）なので、試験がもう一度読める。
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        JsonNode? body;
        try
        {
            body = JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }

        return body is JsonObject o && o["tenantCode"]?.GetValue<string>() is { } tenant && o["userId"]?.GetValue<string>() is { } user
            ? $"{tenant}/{user}"
            : null;
    }

    public Task<HttpResponseMessage> GetAsync(string path) => SendAsync(HttpMethod.Get, path);

    /// <summary>ヘッダーを1つ足して送る（#146：中継のヘッダー X-Forwarded-For の試験）。</summary>
    public Task<HttpResponseMessage> SendWithHeaderAsync(HttpMethod method, string path, object? body, string header, string value) =>
        SendAsync(method, path, body, extraHeader: (header, value));

    /// <summary>申告のヘッダーを、渡した値だけにして送る（渡さなければヘッダーなし。#1287：付け忘れ・形の崩れた値・二重の値）。</summary>
    public Task<HttpResponseMessage> SendClaimingAsync(HttpMethod method, string path, object? body, params string[] claims) =>
        SendAsync(method, path, body, claims: claims);

    public Task<HttpResponseMessage> PostAsync(string path, object? body = null) => SendAsync(HttpMethod.Post, path, body ?? new { });

    /// <summary>偽造リクエスト対策の要求用トークンを受け取る（未ログインの GET /api/auth/session への応答で渡る、という仮定）。</summary>
    public async Task VisitAsync() => (await GetAsync(AuthApi.Session)).Dispose();

    public async Task<HttpResponseMessage> LoginAsync(TestUser user, DateTimeOffset now, string? password = null, string? code = null)
    {
        if (!_jar.ContainsKey(AuthApi.AntiforgeryCookie)) await VisitAsync();
        return await PostAsync(AuthApi.Login, LoginBody(user, now, password, code));
    }

    public static object LoginBody(TestUser user, DateTimeOffset now, string? password = null, string? code = null) => new
    {
        tenantCode = user.Tenant.Code,
        userId = user.UserId,
        password = password ?? user.Password,
        secondFactorCode = code ?? Totp.Code(user.SecondFactorSecret, now),
    };
}

/// <summary>
/// 試験ごとに、使い捨てのDBでアプリを起動し、架空の医療機関・利用者を用意する。
/// 利用者の作成・監査ログの読み出し・設定の変更は、下の「接ぎ目」で authentication.md の形に合わせた。
/// </summary>
public abstract class AuthTestBase : IAsyncLifetime
{
    protected const string Password = "Kakuu-Pass-2026x";

    /// <summary>誤ったパスワード（架空）。名前は秘密情報の検査に値として読まれない短いものにしている。</summary>
    protected const string Wrong = "Kakuu-Pass-wrong9";

    /// <summary>新しいパスワード（架空）。</summary>
    protected const string NewOne = "Kakuu-Pass-new2027";

    private ZeroApiFactory _root = null!;
    private WebApplicationFactory<Program> _app = null!;

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected FakeClock Clock { get; } = new();

    protected LogSink Logs { get; } = new();

    /// <summary>プールの上限を小さくした起動にしたい試験が上書きする（#104 の引き継ぎ1）。</summary>
    protected virtual string? ConnectionStringSuffix => null;

    /// <summary>起動の前に、試験用の部品（探り口など）を足したい試験が上書きする（#85 で足した。既定は何もしない）。</summary>
    protected virtual void ConfigureHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
    }

    protected ZeroApiFactory Root => _root;

    protected IServiceProvider Services => _app.Services;

    public async ValueTask InitializeAsync()
    {
        _root = new ZeroApiFactory();
        await _root.InitializeAsync();
        _app = _root.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(Clock);
            });
            builder.ConfigureServices(services => services.AddLogging(logging => logging.AddProvider(Logs)));
            ConfigureHost(builder);
            if (ConnectionStringSuffix is { } suffix)
                builder.UseSetting("ConnectionStrings:Zero", _root.Database.ConnectionString + suffix);
        });
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        await _root.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    protected Browser NewBrowser() =>
        new(_app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false })) { Database = _root.Database };

    /// <summary>
    /// 接続元（IPアドレス）を指定したブラウザ（#146）。試験用の部品（<see cref="SourceIpStartupFilter"/>）が
    /// ヘッダー X-Test-Source-Ip を接続元として読む。使うには ConfigureHost で <see cref="SourceIpStartupFilter.Install"/> を呼ぶ。
    /// </summary>
    protected Browser NewBrowser(string sourceIp)
    {
        var client = _app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add(SourceIpStartupFilter.Header, sourceIp);
        return new Browser(client) { Database = _root.Database };
    }

    /// <summary>架空の医療機関を作る（運用者のコマンド。実在する）。</summary>
    protected async Task<TestTenant> CreateTenantAsync(string code, string name)
    {
        using var warmUp = _app.CreateClient(); // アプリを起動する（移行は当て済み）
        var id = await TenancyModule.CreateTenantAsync(_root.Database.OwnerConnectionString, TenantCode.Parse(code), name, Ct);
        return new TestTenant(id.Value, code, name);
    }

    /// <summary>利用者IDから決まる、再現できる共有鍵（乱数の種を固定する）。</summary>
    protected static byte[] SecretFor(string userId)
    {
        var random = new Random(BitConverter.ToInt32(SHA256.HashData(Encoding.UTF8.GetBytes(userId)), 0));
        var secret = new byte[20];
        random.NextBytes(secret);
        return secret;
    }

    // ---- 接ぎ目（authentication.md に合わせて実装した） ----

    /// <summary>
    /// 利用者を作る。<paramref name="enrolSecondFactor"/> が false なら、2つ目の要素は未登録。
    /// 利用者を作るAPIは #84 で作るので、ここでは運用者のコマンドと同じ所有者の経路（AccessOperator）を使う。
    /// </summary>
    protected virtual async Task<TestUser> CreateUserAsync(TestTenant tenant, string userId, string displayName, bool isAdmin = false, bool enrolSecondFactor = true)
    {
        var secret = SecretFor(userId);
        await AccessOperator.CreateUserAsync(
            _root.Database.OwnerConnectionString, new TenantId(tenant.Id), LoginId.Parse(userId), displayName, Password, isAdmin,
            enrolSecondFactor ? secret : null, requireNoUsers: false, Clock, Ct);
        return new TestUser(tenant, userId, displayName, Password, secret, isAdmin);
    }

    /// <summary>
    /// その医療機関の認証の出来事（access.auth_event。#86 で監査の auth の連鎖に移す）。本文は行の全部の列と、
    /// 操作した利用者の利用者ID、再設定の記録（本人確認の方法）をつないだもの。
    /// </summary>
    protected virtual async Task<IReadOnlyList<AuditRow>> ReadAuthAuditAsync(TestTenant tenant)
    {
        const string Sql = """
            SELECT e.action, s.login_id,
                   row_to_json(e)::text || coalesce(' actor=' || a.login_id, '') || coalesce(' reset=' || row_to_json(r)::text, '')
            FROM access.auth_event e
            LEFT JOIN access.user_account s ON s.id = e.subject_user_id
            LEFT JOIN access.user_account a ON a.id = e.actor_user_id
            LEFT JOIN access.password_reset r ON r.id = e.password_reset_id
            ORDER BY e.occurred_at, e.id
            """;
        var rows = new List<AuditRow>();
        await using var connection = await OpenOwnerForAsync(tenant);
        await using var command = new NpgsqlCommand(Sql, connection.Connection, connection.Transaction);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(new AuditRow(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2)));
        }

        return rows;
    }

    /// <summary>医療機関ごとの設定（auth.lockout_failure_count、auth.lockout_duration（分）、auth.idle_lock_after（分））を変える。</summary>
    protected virtual async Task SetTenantSettingAsync(TestTenant tenant, string key, string value)
    {
        var sql = key switch
        {
            "auth.lockout_failure_count" => "INSERT INTO access.auth_setting (tenant_id, lockout_failure_count) VALUES (@t, @v) ON CONFLICT (tenant_id) DO UPDATE SET lockout_failure_count = EXCLUDED.lockout_failure_count",
            "auth.lockout_duration" => "INSERT INTO access.auth_setting (tenant_id, lockout_duration_minutes) VALUES (@t, @v) ON CONFLICT (tenant_id) DO UPDATE SET lockout_duration_minutes = EXCLUDED.lockout_duration_minutes",
            "auth.idle_lock_after" => "INSERT INTO access.auth_setting (tenant_id, idle_lock_after_minutes) VALUES (@t, @v) ON CONFLICT (tenant_id) DO UPDATE SET idle_lock_after_minutes = EXCLUDED.idle_lock_after_minutes",
            _ => throw new ArgumentOutOfRangeException(nameof(key), key, "認証の設定のキーではない"),
        };
        await using var connection = await OpenOwnerForAsync(tenant);
        await using var command = new NpgsqlCommand(sql, connection.Connection, connection.Transaction); // SQL は上の switch の定数だけ
        command.Parameters.AddWithValue("t", tenant.Id);
        command.Parameters.AddWithValue("v", int.Parse(value, System.Globalization.CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(Ct);
        await connection.Transaction.CommitAsync(Ct);
    }

    /// <summary>DB に保存されたパスワードの値（ハッシュ）をそのまま返す。</summary>
    protected virtual async Task<string> ReadStoredPasswordAsync(TestUser user)
    {
        await using var connection = await OpenOwnerForAsync(user.Tenant);
        await using var command = new NpgsqlCommand("SELECT password_hash FROM access.user_account WHERE login_id = @id", connection.Connection, connection.Transaction);
        command.Parameters.AddWithValue("id", user.UserId.ToLowerInvariant());
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>利用者の表の行数（すべての医療機関。管理用の接続は行単位のセキュリティを越える）。初期の管理者を作る前は 0。</summary>
    protected virtual async Task<long> CountUsersAsync()
    {
        await using var connection = new NpgsqlConnection(_root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT count(*) FROM access.user_account", connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>所有者の接続で、その医療機関を設定したトランザクションを始める（tenant-isolation.md 3.4節）。</summary>
    private async Task<OwnerTransaction> OpenOwnerForAsync(TestTenant tenant)
    {
        var connection = new NpgsqlConnection(_root.Database.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        var transaction = await TenantIsolation.IsolationDb.BeginForAsync(connection, tenant.Id.ToString());
        return new OwnerTransaction(connection, transaction);
    }

    private sealed record OwnerTransaction(NpgsqlConnection Connection, NpgsqlTransaction Transaction) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Transaction.DisposeAsync();
            await Connection.DisposeAsync();
        }
    }

    // ---- 判定の部品 ----

    protected static async Task<JsonNode?> JsonOf(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 業務画面に進める応答ではない。401・403・423、または「ロック中」と分かる 200（locked が true で、権限などを含まない）。
    /// web-shell.md 3節の必須事項1「ロック中と分かる応答、または 401」。
    /// </summary>
    protected static async Task AssertNotWorkspaceAsync(HttpResponseMessage response, string because)
    {
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.Locked) return;
        var json = await JsonOf(response);
        var lockedMarker = json is JsonObject o && o["locked"]?.GetValue<bool>() == true
                           && o["permissions"] is null && o["displayName"] is null;
        Assert.True(response.IsSuccessStatusCode && lockedMarker, $"業務画面に進めてはいけない応答（{because}）：{(int)response.StatusCode}");
    }

    protected static async Task AssertWorkspaceAsync(HttpResponseMessage response, TestUser user)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await JsonOf(response);
        Assert.Equal(user.UserId, json?["userId"]?.GetValue<string>());
        Assert.NotEqual(true, json?["locked"]?.GetValue<bool>());
    }

    /// <summary>登録されたエンドポイントのうち、認証なしで応答してよい一覧と認証の入口を除いたもの（業務のAPI）。</summary>
    protected IEnumerable<(string Method, string Pattern)> BusinessEndpoints() =>
        Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .SelectMany(TenantIsolation.ApiIsolationHarnessTests.EndpointKeys)
            .Where(key => !AuthApi.AnonymousAllowed.Contains(key) && !AuthApi.AllowedWhileLocked.Contains(key))
            .Where(key => key.Contains("/api/", StringComparison.Ordinal) && !key.Contains("{**path}", StringComparison.Ordinal))
            .Select(key =>
            {
                var parts = key.Split(' ', 2);
                return (parts[0], parts[1]);
            });

    /// <summary>ルートの引数を、どこにも存在しない架空のIDで埋めて、実際に呼べるパスにする。</summary>
    protected static string Concretize(string pattern) =>
        System.Text.RegularExpressions.Regex.Replace(pattern, @"\{[^}]+\}", "d0000000-0000-4000-8000-0000000000d0");

    protected static HttpMethod MethodOf(string method) => method == "*" ? HttpMethod.Get : new HttpMethod(method);
}

/// <summary>接続元の差を試験で作るための部品（#146）。ヘッダーの値を接続元のアドレスにする。試験の起動にだけ足す。</summary>
public sealed class SourceIpStartupFilter : Microsoft.AspNetCore.Hosting.IStartupFilter
{
    public const string Header = "X-Test-Source-Ip";

    public static void Install(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder) =>
        builder.ConfigureServices(services => services.AddSingleton<Microsoft.AspNetCore.Hosting.IStartupFilter, SourceIpStartupFilter>());

    public Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> Configure(Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> next) =>
        app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                if (context.Request.Headers.TryGetValue(Header, out var value) && System.Net.IPAddress.TryParse(value.ToString(), out var ip))
                    context.Connection.RemoteIpAddress = ip;
                await nextMiddleware();
            });
            next(app);
        };
}
