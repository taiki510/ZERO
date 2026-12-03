using System.Net;
using System.Security.Cryptography;
using Npgsql;

namespace Zero.Api.Tests.Auth;

/// <summary>
/// 認証なしの要求でDBの接続を使い切られないこと（#147、リスクA。Claude Security F3・F4）。実装より先に qa が書いた受入試験。
/// 受入条件1：ログインのパスワードの照合を、DBの接続（トランザクション）を持っていない間に行う。
/// 受入条件2：<c>PlatformDbContext</c> が Kernel と同じ接続プールを使う（または上限を設定で明示する）。
/// 受入条件3：認証なしの入口（ログイン・状態確認）に同時実行数か回数の上限がある。
/// 受入条件4：<c>docs/specs/tenant-isolation.md</c> 3.2節に接続の上限の決まりがある。
/// 別のqaが書く #146（ログインの回数制限）の試験とは別のファイルで、型も共有しない（この中の補助は private）。
/// 実装前に付けていた <c>Status=Pending</c> は、実装のPR（#147）で外した。
/// </summary>
public sealed class UnauthenticatedConnectionBudgetTests : AuthTestBase
{
    private const int PoolSize = 5;

    // 受入条件2の試験が「プールの上限」を数えるので、アプリの接続の上限を小さくしておく。
    protected override string? ConnectionStringSuffix => $";Maximum Pool Size={PoolSize};Timeout=5";

    private async Task<(TestTenant Tenant, TestUser User)> SetUpAsync()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");
        return (tenant, user);
    }

    // ---- 受入条件1：照合の間、DBの接続（トランザクション）を持たない ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Req", "NFR-005-1")]
    [Trait("Issue", "147-AC1")]
    public async Task AC1_the_password_is_verified_while_the_request_holds_no_open_transaction(bool rightPassword)
    {
        // 保存の値を、照合に1秒前後かかる回数のハッシュに差し替える。要求の間に、実行用の利用者のトランザクションが
        // 1つも開いていない状態が、照合の下限（500 ms）以上続いたことを確かめる。
        // 測り方：トランザクションが開いていた時間の長さで測ると、ランナーの負荷（他の試験の照合がCPUとスレッドプールを使う）で
        // 「開いている短い間」が引き延ばされて、割合でも落ちた（#204）。そこで向きを逆にして、「開いていない間」の長さを見る。
        // 正しい実装では、照合は接続の外で行うので、開いていない間は照合の時間以上ある。負荷は照合を長くするだけで、縮めない。
        // 接続を持ったまま照合すると、照合の間ずっと開いているので、開いていない間はほぼなくなる。
        var (_, user) = await SetUpAsync();
        await ReplaceStoredHashAsync(user, SlowHash(user.Password, iterations: 6_000_000));
        var browser = NewBrowser();
        await browser.VisitAsync();

        var login = Task.Run(async () =>
        {
            var started = DateTimeOffset.UtcNow;
            using var response = await browser.LoginAsync(user, Clock.GetUtcNow(), password: rightPassword ? null : Wrong);
            return (response.StatusCode, Elapsed: DateTimeOffset.UtcNow - started);
        }, Ct);
        var freeGap = await LongestTransactionFreeGapWhileAsync(login);
        var (status, elapsed) = await login;

        Assert.Equal(rightPassword ? HttpStatusCode.OK : HttpStatusCode.Unauthorized, status);
        Assert.True(elapsed > TimeSpan.FromMilliseconds(500), $"照合が速すぎて、この試験は何も確かめていない（{elapsed.TotalMilliseconds:F0} ms）。回数を上げる");
        Assert.True(freeGap >= TimeSpan.FromMilliseconds(500),
            $"トランザクションが開いていない状態が最長 {freeGap.TotalMilliseconds:F0} ms しか続かなかった（照合の間も接続を持っている。要求 {elapsed.TotalMilliseconds:F0} ms）");
    }

    [Fact]
    [Trait("Req", "NFR-005-1")]
    [Trait("Issue", "147-AC1")]
    public async Task AC1_a_login_for_a_missing_user_or_clinic_does_not_keep_a_transaction_open_for_long()
    {
        // 医療機関コードがない・利用者IDがない場合の照合（ダミーとの照合）の見張り。ダミーの照合は既定の回数で短い（数十ms）ので、
        // 今の実装でも通る（Pending にしない）。接続を持ったまま長く照合する変更が入ったら落ちる、という守りだけ。
        // 照合の最中に接続を持たないことそのものは、回数を上げられる上の試験（実在の利用者）で確かめる。
        var (_, user) = await SetUpAsync();
        var browser = NewBrowser();
        await browser.VisitAsync();
        var missingUser = new TestUser(user.Tenant, "test-nobody-99", "架空 不在", Password, SecretFor("test-nobody-99"), false);
        var missingClinic = new TestUser(new TestTenant(Guid.NewGuid(), "kakuu-99", "架空 不在医療機関"), user.UserId, user.DisplayName, Password, user.SecondFactorSecret, false);

        foreach (var target in new[] { missingUser, missingClinic })
        {
            var login = Task.Run(async () =>
            {
                var results = new List<HttpStatusCode>();
                for (var i = 0; i < 8; i++)
                {
                    using var response = await browser.CopyCookies().LoginAsync(target, Clock.GetUtcNow(), password: Wrong);
                    results.Add(response.StatusCode);
                }

                return results;
            }, Ct);
            var longest = await OldestOpenTransactionWhileAsync(login);

            Assert.All(await login, s => Assert.Equal(HttpStatusCode.Unauthorized, s));
            Assert.True(longest < TimeSpan.FromMilliseconds(400), $"{target.UserId}：トランザクションが {longest.TotalMilliseconds:F0} ms 開いたままだった");
        }
    }

    [Fact]
    [Trait("Req", "NFR-005-1")]
    [Trait("Issue", "147-AC1")]
    public async Task AC1_concurrent_wrong_passwords_are_all_recorded_so_that_moving_the_verification_does_not_lose_counts()
    {
        // 「重い照合は行のロックの外」の決まりは保つ。照合を接続の外に出しても、同時の失敗を数え落とさない（NFR-005 の1）。
        // 回数の制限（#146）で一部が 429 になっても成り立つよう、「401 を返した数 ＝ 失敗の記録の数」で確かめる。
        var (tenant, user) = await SetUpAsync();
        await SetTenantSettingAsync(tenant, "auth.lockout_failure_count", "10");
        var visitor = NewBrowser();
        await visitor.VisitAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            using var response = await visitor.CopyCookies().LoginAsync(user, Clock.GetUtcNow(), password: Wrong);
            return response.StatusCode;
        }));

        var unauthorized = responses.Count(s => s == HttpStatusCode.Unauthorized);
        Assert.All(responses, s => Assert.True(s is HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests, $"想定外の応答 {(int)s}"));
        Assert.True(unauthorized > 0);
        var failed = (await ReadAuthAuditAsync(tenant)).Count(r => r.Action == "login.failed" && r.SubjectUserId == user.UserId);
        Assert.Equal(unauthorized, failed);
    }

    // ---- 受入条件2：Platform が接続の枠を別に持たない ----

    [Fact]
    [Trait("Req", "NFR-001-3")]
    [Trait("Issue", "147-AC2")]
    public async Task AC2_status_checks_and_logged_in_requests_together_never_hold_more_connections_than_one_pool_allows()
    {
        // 仮定：「同じ接続プールを使う」側の形（受入条件2の前半）。アプリ全体で実行用の利用者の接続が、
        // 接続文字列の Maximum Pool Size（ここでは5）を超えない。2つのプールを別に持つ今は、状態確認（Platform）とセッションの確認
        // （Kernel）を同時に流すと最大10本になる。「上限を設定で明示する」側を選ぶ場合は、この試験を
        // 「両方の上限の合計 ≦ max_connections」の確認に直し、PRに理由を書く。
        var (_, user) = await SetUpAsync();
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(user, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        var load = Task.Run(async () =>
        {
            var sessionStatuses = new List<HttpStatusCode>();
            for (var round = 0; round < 5; round++)
            {
                var tasks = Enumerable.Range(0, 30).Select(async i =>
                {
                    if (i % 2 == 0)
                    {
                        using var status = await NewBrowser().GetAsync("/api/system/status");
                        return (Session: false, status.StatusCode);
                    }

                    using var session = await browser.CopyCookies().GetAsync(AuthApi.Session);
                    return (Session: true, session.StatusCode);
                });
                foreach (var (isSession, code) in await Task.WhenAll(tasks))
                {
                    if (isSession) sessionStatuses.Add(code);
                }
            }

            return sessionStatuses;
        }, Ct);
        var peak = await PeakAppConnectionsWhileAsync(load);
        var sessionStatuses = await load;

        Assert.True(peak <= PoolSize, $"同時に開いた実行用の接続が {peak} 本（上限 {PoolSize}）");
        Assert.All(sessionStatuses, s => Assert.Equal(HttpStatusCode.OK, s)); // 状態確認の山の中でも、ログイン済みの確認が接続の不足で落ちない
    }

    [Fact]
    [Trait("Req", "NFR-001-3")]
    [Trait("Issue", "147-AC2")]
    public async Task AC2_after_a_burst_of_status_checks_the_pool_is_usable_again_for_login()
    {
        // 状態確認が接続を返さない・解放しない不具合が入っても気づけるように、山のあとのログインを確かめる。
        var (_, user) = await SetUpAsync();
        var visitor = NewBrowser();
        await Task.WhenAll(Enumerable.Range(0, 40).Select(async _ =>
        {
            using var response = await visitor.CopyCookies().GetAsync("/api/system/status");
            Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.TooManyRequests, $"応答 {(int)response.StatusCode}");
        }));
        await Task.Delay(TimeSpan.FromSeconds(1), Ct); // 回数の制限の窓が短く切れてもよい（仮定。窓の長さは実装が決める）

        using var login = await NewBrowser().LoginAsync(user, Clock.GetUtcNow());

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    // ---- 受入条件3：認証なしの入口に上限がある ----

    [Fact]
    [Trait("Req", "NFR-001-3")]
    [Trait("Issue", "147-AC3")]
    public async Task AC3_a_burst_of_anonymous_status_checks_is_limited_with_429_and_never_ends_in_a_server_error()
    {
        // 仮定：上限を超えた要求には 429 を返す（ASP.NET Core 標準の Rate Limiting の既定）。バーストは300件（上限はこれより小さい）。
        var visitor = NewBrowser();

        var codes = await Task.WhenAll(Enumerable.Range(0, 300).Select(async _ =>
        {
            using var response = await visitor.CopyCookies().GetAsync("/api/system/status");
            return response.StatusCode;
        }));

        Assert.Contains(HttpStatusCode.TooManyRequests, codes);
        Assert.Contains(HttpStatusCode.OK, codes); // 全部を断らない（最初の要求は通る）
        Assert.DoesNotContain(codes, c => (int)c >= 500);
    }

    [Fact]
    [Trait("Req", "NFR-001-3")]
    [Trait("Issue", "147-AC3")]
    public async Task AC3_a_burst_of_logins_is_limited_before_any_verification_or_audit_row_is_made()
    {
        // 制限を超えた要求は、パスワードの照合やDBの処理より前に断る。断った要求は監査にも残らない
        // （残すと、外から記録を際限なく増やせる。#146 の F11 とも重なるので、数は「通した要求の数以下」とだけ言う）。
        var (tenant, user) = await SetUpAsync();
        var visitor = NewBrowser();
        await visitor.VisitAsync();
        var stranger = new TestUser(user.Tenant, "test-nobody-99", "架空 不在", Password, SecretFor("test-nobody-99"), false);

        var codes = await Task.WhenAll(Enumerable.Range(0, 300).Select(async _ =>
        {
            using var response = await visitor.CopyCookies().LoginAsync(stranger, Clock.GetUtcNow(), password: Wrong);
            return response.StatusCode;
        }));

        Assert.Contains(HttpStatusCode.TooManyRequests, codes);
        Assert.DoesNotContain(codes, c => (int)c >= 500);
        var passedThrough = codes.Count(c => c == HttpStatusCode.Unauthorized);
        var rows = (await ReadAuthAuditAsync(tenant)).Count(r => r.Action == "login.failed");
        Assert.True(rows <= passedThrough, $"断った要求まで監査に残っている（通した {passedThrough} 件、記録 {rows} 件）");
    }

    [Fact]
    [Trait("Req", "NFR-001-3")]
    [Trait("Issue", "147-AC3")]
    public async Task AC3_the_limits_do_not_get_in_the_way_of_a_single_ordinary_clinic_user()
    {
        // 上限が低すぎて普通の使い方まで断らないこと（Pending にしない。いまも通り、実装後も守る）。
        var (_, user) = await SetUpAsync();
        var browser = NewBrowser();

        using var status = await browser.GetAsync("/api/system/status");
        using var login = await browser.LoginAsync(user, Clock.GetUtcNow());
        using var session = await browser.GetAsync(AuthApi.Session);

        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        await AssertWorkspaceAsync(session, user);
    }

    // ---- 受入条件4：設計メモ ----

    [Fact]
    [Trait("Issue", "147-AC4")]
    public void AC4_tenant_isolation_spec_section_3_2_states_the_connection_limit_rule()
    {
        var text = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "docs", "specs", "tenant-isolation.md"));
        var start = text.IndexOf("### 3.2", StringComparison.Ordinal);
        var end = text.IndexOf("### 3.3", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "3.2節が見つからない");
        var section = text[start..end];

        Assert.Contains("max_connections", section, StringComparison.Ordinal);
        Assert.Contains("Maximum Pool Size", section, StringComparison.Ordinal);
        Assert.Contains("#147", section, StringComparison.Ordinal);
    }

    // ---- 補助（このクラスの中だけ。#146 の試験と型を共有しない） ----

    /// <summary>
    /// 処理が終わるまで 1 ms おきに、実行用の利用者のトランザクションが1つも開いていないかを見て、
    /// 「開いていない」が続いた最長の時間（連続した観測の最初と最後の時刻の差）を返す。
    /// 数えるのは、前後を「開いている」観測にはさまれた間だけ（要求が始まる前の空き、終わったあとの空きを数えない）。
    /// 前後の開いている観測は、照合の前（要求の始め）と後（セッションの作成）のトランザクション。
    /// </summary>
    private async Task<TimeSpan> LongestTransactionFreeGapWhileAsync(Task running)
    {
        const string Sql = """
            SELECT count(*) FROM pg_stat_activity
            WHERE datname = current_database() AND usename = 'zero_app_login' AND xact_start IS NOT NULL AND pid <> pg_backend_pid()
            """;
        await using var admin = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        TimeSpan? freeSince = null; // 「開いている」を見たあとの、最初の「開いていない」観測の時刻
        var seenOpen = false;
        var longest = TimeSpan.Zero;
        while (!running.IsCompleted)
        {
            await using var command = new NpgsqlCommand(Sql, admin);
            var open = (long)(await command.ExecuteScalarAsync(Ct))! > 0;
            var now = clock.Elapsed;
            if (open)
            {
                if (seenOpen && freeSince is { } since) longest = TimeSpan.FromTicks(Math.Max(longest.Ticks, (now - since).Ticks));
                seenOpen = true;
                freeSince = null;
            }
            else if (seenOpen)
            {
                freeSince ??= now;
            }

            await Task.Delay(1, Ct);
        }

        return longest;
    }

    /// <summary>
    /// 処理が終わるまで 20 ms おきに、実行用の利用者が開いているトランザクションのうち一番古いものの年齢を測り、最大を返す。
    /// 管理用の接続（スーパーユーザー）から pg_stat_activity を読む。
    /// </summary>
    private async Task<TimeSpan> OldestOpenTransactionWhileAsync(Task running)
    {
        const string Sql = """
            SELECT coalesce(max(extract(epoch FROM (clock_timestamp() - xact_start))), 0)
            FROM pg_stat_activity
            WHERE datname = current_database() AND usename = 'zero_app_login' AND xact_start IS NOT NULL AND pid <> pg_backend_pid()
            """;
        await using var admin = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);
        var oldest = 0.0;
        while (!running.IsCompleted)
        {
            await using var command = new NpgsqlCommand(Sql, admin);
            oldest = Math.Max(oldest, Convert.ToDouble(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture));
            await Task.Delay(20, Ct);
        }

        return TimeSpan.FromSeconds(oldest);
    }

    /// <summary>負荷が終わるまで 5 ms おきに、実行用の利用者の接続の数を数え、最大を返す。</summary>
    private async Task<int> PeakAppConnectionsWhileAsync(Task running)
    {
        const string Sql = "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND usename = 'zero_app_login'";
        await using var admin = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);
        var peak = 0;
        while (!running.IsCompleted)
        {
            await using var command = new NpgsqlCommand(Sql, admin);
            peak = Math.Max(peak, (int)(long)(await command.ExecuteScalarAsync(Ct))!);
            await Task.Delay(5, Ct);
        }

        return peak;
    }

    /// <summary>ASP.NET Core Identity の V3 形式（HMACSHA256、塩16バイト、鍵32バイト）で、回数を指定して作る。</summary>
    private static string SlowHash(string password, int iterations)
    {
        var salt = new byte[16];
        new Random(147).NextBytes(salt); // 同じ種で同じ値
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, 32);
        var bytes = new byte[1 + 4 + 4 + 4 + salt.Length + key.Length];
        bytes[0] = 0x01;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(1), 1); // PRF = HMACSHA256
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(5), (uint)iterations);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(9), (uint)salt.Length);
        salt.CopyTo(bytes, 13);
        key.CopyTo(bytes, 13 + salt.Length);
        return Convert.ToBase64String(bytes);
    }

    private async Task ReplaceStoredHashAsync(TestUser user, string hash)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString); // 管理用は行単位のセキュリティを越える
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("UPDATE access.user_account SET password_hash = @h WHERE login_id = @id", connection);
        command.Parameters.AddWithValue("h", hash);
        command.Parameters.AddWithValue("id", user.UserId.ToLowerInvariant());
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
    }

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CLAUDE.md"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("リポジトリの根が見つからない");
    }
}
