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
    [Trait("Issue", "288")]
    public async Task AC1_the_password_is_verified_while_the_request_holds_no_open_transaction(bool rightPassword)
    {
        // 保存の値を、照合に1秒前後かかる回数のハッシュに差し替え、照合の前のトランザクション（tx1）と後のトランザクション（tx2）を、
        // DBのロックでそれぞれ止めて確かめる（#204）。
        // 測り方の理由：これまでの形（トランザクションの開いた時間の閾値・割合、開いていない間の長さを 1 ms おきの観測で測る）は、
        // どれも数 ms しかない tx1 を観測の時刻でとらえることに頼っていて、負荷で観測が間引かれると誤って落ちた。
        // ここでは、tx1 と tx2 をロックで止めて、止まっている間に（いつ見ても同じ値の）DBが記録した時刻を読む。
        // - tx1：医療機関の表を ACCESS EXCLUSIVE でロックしておく。tx1 は医療機関を引くところで止まる。止まった接続と、その
        //   トランザクションの開始時刻（xact_start）を読む。
        // - tx2：利用者の行を FOR UPDATE でロックしておく。tx2 は利用者の行のロックで止まる。止まった接続と xact_start を読む。
        // - tx1 の終わり：tx1 の接続が空いた（idle になった）時刻（state_change）。正しい実装では、空いている間は照合の時間（1秒前後。
        //   負荷では延びるだけ）続くので、観測の間隔（数十 ms）に対して数十倍の余裕がある。
        // 確かめること：tx2 が tx1 と別のトランザクションで、tx1 の終わりから tx2 の開始までが照合の下限（500 ms）以上あり、
        // その間（DBの記録の時刻）の半分以上にわたって開いているのを見た、実行用の利用者のほかのトランザクションがない。
        // 「半分以上」は同じ時間軸の割合で、負荷は間（分母）と開いていた時間（分子）の両方を延ばすので動きにくい（#208）。
        // 照合を別のトランザクションで包むと、そのトランザクションは間のほぼ全部（間から、前後の往復と観測の間隔を引いた分）開いている。
        // 以前の固定の長さの下限（200 ms、その後の「試験で測った照合の時間の 3/4」）は、負荷で照合と関係ない短い開きが延びると誤って落ち、
        // 下限を上げると今度は照合を包む変更を負荷の下で見逃した（#284 のレビュー）。接続の後始末（DISCARD ALL）を実行中の観測は数えない。
        // 照合を tx2 のロックの後（tx2 の中）へ動かす変更は、この試験では見つけられない（間の外になる）。その変更は照合のガード
        // （VerifyOutsideTransaction の、トランザクションの中なら例外）と、間が 500 ms 以上ある確かめで止まる。
        // 接続を持ったまま照合すると、tx1 が照合の後まで開いている（空いた観測がないか、間がほぼ0）か、照合の間に別の
        // トランザクションが開いているか、tx2 が tx1 のまま来るかのどれかになって落ちる。
        // 全件の並行実行の負荷で時々落ちていた原因（#288）。(1)(2) は #284 で直した形をそのまま使い、(3) をこの直しで足した。
        // (1) tx1 のロックを放した直後の「まだ待っている」表示を tx2 と取り違えた → tx1 が一度待ちから戻るまで tx1 の待ちを tx2 と見ない（tx1Moved）。
        // (2) ほかのトランザクションを固定の 200 ms と比べ、負荷で延びた短い開きを拾った → 間に対する割合（半分）で見る。
        // (3) 空いている接続の中で PostgreSQL が内部で始める短いトランザクション（共有の無効化キューの追いつき）を、アプリのトランザクションと
        //     数えた（#284 の後の main の CI と、手元の負荷の山で再現）→ 空いている接続はトランザクションを持たないとみなす（AppBackendsAsync）。
        // 残る時間の比較（照合の下限 500 ms、ハッシュの 600 ms）は、負荷では通る側にしか動かない。
        var (_, user) = await SetUpAsync();
        var hashing = System.Diagnostics.Stopwatch.StartNew();
        var slowHash = SlowHash(user.Password, iterations: 6_000_000);
        hashing.Stop();
        Assert.True(hashing.Elapsed > TimeSpan.FromMilliseconds(600),
            $"この機械では照合が速すぎて（{hashing.Elapsed.TotalMilliseconds:F0} ms）、照合の下限 500 ms を確かめられない。回数を上げる");
        await ReplaceStoredHashAsync(user, slowHash);
        var browser = NewBrowser();
        await browser.VisitAsync();

        var (status, window) = await ObserveTransactionsAroundVerificationAsync(user, async () =>
        {
            using var response = await browser.LoginAsync(user, Clock.GetUtcNow(), password: rightPassword ? null : Wrong);
            return response.StatusCode;
        });

        Assert.Equal(rightPassword ? HttpStatusCode.OK : HttpStatusCode.Unauthorized, status);
        Assert.True(window.Tx1 is not null, "照合の前のトランザクション（tx1）が医療機関の表のロックで止まらなかった（試験の前提が崩れている）");
        Assert.True(window.Tx2 is not null, "照合の後のトランザクション（tx2）が利用者の行のロックで止まらなかった（試験の前提が崩れている）");
        // 失敗の文には、見たことだけを書く（どの変更で落ちたかは、文からは決めつけない）。
        Assert.False(window.Tx2!.SameTransactionAs(window.Tx1!),
            "利用者の行のロックで止まったトランザクションが、医療機関の表のロックで止まったものと同じ（接続・開始時刻が同じ）だった（照合の間に接続を持っている疑い）");
        Assert.True(window.Tx1End is not null,
            "医療機関の表のロックで止まったトランザクションの接続が空いているのを、利用者の行のロックで止まるまでに一度も見なかった（照合の前か間に接続を持っている疑い）");
        var gap = window.Tx2.XactStart - window.Tx1End!.Value;
        var spans = window.OthersOpen
            .Select(o => (o.Transaction, Open: Earlier(o.LastSeenOpen, window.Tx2.XactStart) - Later(o.Transaction.XactStart, window.Tx1End.Value)))
            .ToList();
        var minimum = gap * 0.5;
        var longOnes = spans.Where(s => s.Open >= minimum).ToList();
        Assert.True(longOnes.Count == 0,
            $"照合の前のトランザクションの接続が空いてから照合の後のトランザクションが始まるまでの間（{gap.TotalMilliseconds:F0} ms）に、" +
            $"その半分（{minimum.TotalMilliseconds:F0} ms）以上にわたって開いているほかのトランザクションを {longOnes.Count} 件見た（照合の間に接続を持っている疑い）。" +
            $"見たほかのトランザクションの、間の中で開いていた長さ：{(spans.Count == 0 ? "なし" : string.Join(", ", spans.Select(s => $"{Math.Max(0, s.Open.TotalMilliseconds):F0} ms")))}。" +
            $"その中身（接続、tx1 の接続が空いた時刻からの開始と最後に見た時刻、最後に見た様子）：{string.Join(" / ", window.OthersOpen.Select(o => Describe(o, window)))}");
        Assert.True(gap >= TimeSpan.FromMilliseconds(500),
            $"照合の前のトランザクションの接続が空いた時刻から、照合の後のトランザクションの開始まで（DBの記録の時刻）が {gap.TotalMilliseconds:F0} ms しかなく、照合の下限 500 ms に足りない（照合の間に接続を持っている疑い）");
    }

    [Fact]
    [Trait("Req", "NFR-005-1")]
    [Trait("Issue", "147-AC1")]
    [Trait("Issue", "208")]
    public async Task AC1_a_login_for_a_missing_user_or_clinic_does_not_keep_a_transaction_open_during_the_dummy_verification()
    {
        // 医療機関コードがない・利用者IDがない場合の照合（ダミーとの照合）の見張り。ダミーの照合は既定の回数で短い（数十 ms）ので、
        // 回数は上げられない。固定の長さの閾値（以前は 400 ms）は負荷で誤って落ちたので、次の2つに直した（#208）。
        // 決まった時点の確かめ：tx1（照合の前）を医療機関の表のロックで止め、tx2（照合の後）を利用者の表の EXCLUSIVE ロック
        //   （普通の読み取りは通し、FOR UPDATE だけを止める。利用者がいなくても止まる）で止め、止まった時点で、tx2 が tx1 と別の
        //   トランザクションで、ほかに開いているトランザクションがないことを見る。負荷は止まっている時点の様子を変えない。
        // 割合の確かめ：tx1 のロックを放してから tx2 が止まるまでの時間のうち、tx1 がまだ開いていた時間の割合（その間のほとんどは
        //   ダミーの照合）を 1 回ごとに測り、8回の中央値で見る。接続を持ったまま照合すると、ほぼ 1 になる。正しい実装では、
        //   tx1 は取り消すだけなので小さい。負荷は分子・分母の両方を延ばすので、割合は動きにくく、中央値で1回の外れも吸収する。
        var (_, user) = await SetUpAsync();
        var browser = NewBrowser();
        await browser.VisitAsync();
        var missingUser = new TestUser(user.Tenant, "test-nobody-99", "架空 不在", Password, SecretFor("test-nobody-99"), false);
        var missingClinic = new TestUser(new TestTenant(Guid.NewGuid(), "kakuu-99", "架空 不在医療機関"), user.UserId, user.DisplayName, Password, user.SecondFactorSecret, false);

        foreach (var target in new[] { missingUser, missingClinic })
        {
            var shares = new List<double>();
            for (var i = 0; i < 8; i++)
            {
                var observed = await ObserveMissingLoginAsync(async () =>
                {
                    using var response = await browser.CopyCookies().LoginAsync(target, Clock.GetUtcNow(), password: Wrong);
                    return response.StatusCode;
                });

                Assert.Equal(HttpStatusCode.Unauthorized, observed.Status);
                Assert.True(observed.Tx1 is not null, $"{target.UserId}：照合の前のトランザクション（tx1）が医療機関の表のロックで止まらなかった（試験の前提が崩れている）");
                Assert.True(observed.Tx2 is not null, $"{target.UserId}：照合の後のトランザクション（tx2）が利用者の表のロックで止まらなかった（試験の前提が崩れている）");
                Assert.False(observed.Tx2!.SameTransactionAs(observed.Tx1!), $"{target.UserId}：tx2 が tx1 と同じトランザクションだった（照合の間に接続を持っている疑い）");
                Assert.True(observed.OtherOpen == 0, $"{target.UserId}：tx2 が止まった時点で、ほかに開いているトランザクションが {observed.OtherOpen} 件あった");
                shares.Add(observed.Tx1OpenShare);
            }

            shares.Sort();
            var median = (shares[3] + shares[4]) / 2;
            Assert.True(median < 0.5, $"{target.UserId}：tx1 のロックを放してから tx2 が止まるまでのうち、tx1 が開いていた割合の中央値が {median:F2}（照合の間に接続を持っている疑い）。各回：{string.Join(", ", shares.Select(x => x.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)))}");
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
    /// 実行用の利用者（zero_app_login）のDBの接続1本の、ある時点の様子（pg_stat_activity の1行）。<see cref="ObservedAt"/> は読んだ時刻（DBの時計）。
    /// <see cref="Housekeeping"/> は、接続をプールから借り直したときの後始末（DISCARD ALL）を実行中。
    /// <see cref="XactStart"/> は、アプリがトランザクションを持っている（state が idle でない）ときだけ入る（#288。<see cref="AppBackendsAsync"/>）。
    /// <see cref="Activity"/> は、state・待ち・文の先頭（失敗の文で、何の接続だったかを後から調べるため）。
    /// </summary>
    private sealed record AppBackend(int Pid, DateTime? XactStart, DateTime? StateChange, bool WaitingForLock, DateTime ObservedAt, bool Housekeeping, string Activity);

    /// <summary>ロックで止めた、実行用の利用者のトランザクション（接続と、DBが記録した開始時刻）。</summary>
    private sealed record HeldTransaction(int Pid, DateTime XactStart)
    {
        public bool SameTransactionAs(HeldTransaction other) => Pid == other.Pid && XactStart == other.XactStart;
    }

    /// <summary>
    /// 照合の前後のトランザクションの観測の結果。<see cref="Tx1End"/> は tx1 の接続が空いた時刻（DBの記録。空いた観測がなければ null）。
    /// <see cref="OthersOpen"/> は、tx1 を放してから tx2 が止まるまでの間に開いているのを見た、tx1・tx2 以外のトランザクションと、
    /// それが開いているのを最後に見た時刻（DBの時計）。接続の後始末（DISCARD ALL）を実行中の観測は含めない。
    /// </summary>
    private sealed record VerificationWindow(HeldTransaction? Tx1, DateTime? Tx1End, HeldTransaction? Tx2, IReadOnlyCollection<SeenOpen> OthersOpen);

    /// <summary>
    /// tx1・tx2 以外に開いているのを見たトランザクションと、それが開いているのを最後に見た時刻（DBの時計）と、そのときの様子
    /// （<see cref="AppBackend.Activity"/>。失敗の文で、何のトランザクションだったかを後から調べるため。#288）。
    /// </summary>
    private sealed record SeenOpen(HeldTransaction Transaction, DateTime LastSeenOpen, string LastActivity);

    /// <summary>失敗の文に出す、ほかのトランザクション1件の中身（#288）。時刻は tx1 の接続が空いた時刻から（DBの時計、ms）。</summary>
    private static string Describe(SeenOpen other, VerificationWindow window)
    {
        var pid = other.Transaction.Pid == window.Tx1?.Pid ? "tx1 と同じ接続" : other.Transaction.Pid == window.Tx2?.Pid ? "tx2 と同じ接続" : "別の接続";
        var origin = window.Tx1End ?? other.Transaction.XactStart;
        return $"{pid}、開始 {(other.Transaction.XactStart - origin).TotalMilliseconds:F0} ms、最後に見た {(other.LastSeenOpen - origin).TotalMilliseconds:F0} ms、" +
            $"tx1 の開始 {((window.Tx1?.XactStart ?? origin) - origin).TotalMilliseconds:F0} ms、様子「{other.LastActivity}」";
    }

    private static DateTime Earlier(DateTime a, DateTime b) => a < b ? a : b;

    private static DateTime Later(DateTime a, DateTime b) => a > b ? a : b;

    /// <summary>
    /// 照合の前（tx1）と後（tx2）のトランザクションを、管理用の接続のロックで止めて観測する（#204）。
    /// 1. 医療機関の表を ACCESS EXCLUSIVE でロックし、利用者の行を FOR UPDATE でロックしてから、ログインを送る。
    /// 2. 医療機関の表のロックを待つ実行用の接続が出るまで待ち、それを tx1 とする（止まっているので、いつ読んでも同じ値）。ロックを放す。
    /// 3. 利用者の行のロックを待つ実行用の接続が出るまで待ち、それを tx2 とする。その間、tx1 の接続が空いた時刻と、
    ///    tx1・tx2 以外に開いていたトランザクションを記録する。tx2 を見つけたらロックを放し、ログインの結果を待つ。
    /// 待ちはどれも、ログインが終わるか試験の取り消しまで（アプリのロックの待ちの上限は lock_timeout の5秒なので、止めている間の観測は数 ms〜数十 ms で済ませる）。
    /// </summary>
    private async Task<(HttpStatusCode Status, VerificationWindow Window)> ObserveTransactionsAroundVerificationAsync(TestUser user, Func<Task<HttpStatusCode>> send)
    {
        await using var observer = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await observer.OpenAsync(Ct);
        await using var tenantGate = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await tenantGate.OpenAsync(Ct);
        await using var userGate = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await userGate.OpenAsync(Ct);

        await using var tenantLock = await tenantGate.BeginTransactionAsync(Ct);
        await using (var command = new NpgsqlCommand("LOCK TABLE tenancy.tenant IN ACCESS EXCLUSIVE MODE", tenantGate, tenantLock))
        {
            await command.ExecuteNonQueryAsync(Ct);
        }

        await using var userLock = await userGate.BeginTransactionAsync(Ct);
        await using (var command = new NpgsqlCommand("SELECT 1 FROM access.user_account WHERE login_id = @id FOR UPDATE", userGate, userLock))
        {
            command.Parameters.AddWithValue("id", user.UserId.ToLowerInvariant());
            Assert.Equal(1, await command.ExecuteScalarAsync(Ct));
        }

        var login = Task.Run(send, Ct);
        HeldTransaction? tx1 = null;
        HeldTransaction? tx2 = null;
        DateTime? tx1End = null;
        var seen = new Dictionary<HeldTransaction, (DateTime At, string Activity)>();
        var tenantReleased = false;
        var tx1Moved = false;
        try
        {
            while (tx1 is null && !login.IsCompleted)
            {
                var waiting = (await AppBackendsAsync(observer)).FirstOrDefault(b => b.WaitingForLock && b.XactStart is not null);
                if (waiting is not null) tx1 = new HeldTransaction(waiting.Pid, waiting.XactStart!.Value);
                else await Task.Delay(5, Ct);
            }

            await tenantLock.CommitAsync(Ct);
            tenantReleased = true;

            while (tx1 is not null && tx2 is null && !login.IsCompleted)
            {
                foreach (var backend in await AppBackendsAsync(observer))
                {
                    if (backend.Pid == tx1.Pid && backend.XactStart is null && tx1End is null) tx1End = backend.StateChange;
                    if (backend.XactStart is not { } started) continue;
                    var transaction = new HeldTransaction(backend.Pid, started);
                    // tx1 のロックを放した直後は、tx1 が待ちから戻る前の「まだ待っている」表示を読むことがある（負荷が高いと長い）。
                    // tx1 が一度でも待っていない状態になるまでは、tx1 と同じトランザクションの待ちを tx2 とは見ない。
                    if (transaction.SameTransactionAs(tx1) && !backend.WaitingForLock) tx1Moved = true;
                    if (backend.WaitingForLock && (tx1Moved || !transaction.SameTransactionAs(tx1))) tx2 = transaction;
                    else if (!transaction.SameTransactionAs(tx1) && !backend.Housekeeping) seen[transaction] = (backend.ObservedAt, backend.Activity);
                }

                if (tx2 is null) await Task.Delay(5, Ct);
            }
        }
        finally
        {
            if (!tenantReleased) await tenantLock.RollbackAsync(Ct);
            await userLock.RollbackAsync(Ct);
        }

        var status = await login;
        if (tx2 is not null) seen.Remove(tx2); // tx2 の、ロックの文より前（BEGIN と設定）に開いているのを見た分
        return (status, new VerificationWindow(tx1, tx1End, tx2, seen.Select(p => new SeenOpen(p.Key, p.Value.At, p.Value.Activity)).ToList()));
    }

    private sealed record MissingLoginObservation(HttpStatusCode Status, HeldTransaction? Tx1, HeldTransaction? Tx2, int OtherOpen, double Tx1OpenShare);

    /// <summary>
    /// 利用者・医療機関がないログイン1回の、tx1・tx2 の観測（#208）。医療機関の表を ACCESS EXCLUSIVE、利用者の表を EXCLUSIVE でロックして送り、
    /// tx1 が止まったら医療機関の表のロックを放し、tx2 が止まるまで 1 ms おきに見て、tx1 がまだ開いていた最後の時刻を記録する。
    /// tx2 が止まった時点でほかに開いている実行用の利用者のトランザクション（tx2 以外。接続の後始末の DISCARD ALL は除く）を数える。
    /// </summary>
    private async Task<MissingLoginObservation> ObserveMissingLoginAsync(Func<Task<HttpStatusCode>> send)
    {
        await using var observer = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await observer.OpenAsync(Ct);
        await using var tenantGate = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await tenantGate.OpenAsync(Ct);
        await using var userGate = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await userGate.OpenAsync(Ct);
        await using var tenantLock = await tenantGate.BeginTransactionAsync(Ct);
        await using (var command = new NpgsqlCommand("LOCK TABLE tenancy.tenant IN ACCESS EXCLUSIVE MODE", tenantGate, tenantLock))
        {
            await command.ExecuteNonQueryAsync(Ct);
        }

        await using var userLock = await userGate.BeginTransactionAsync(Ct);
        await using (var command = new NpgsqlCommand("LOCK TABLE access.user_account IN EXCLUSIVE MODE", userGate, userLock))
        {
            await command.ExecuteNonQueryAsync(Ct);
        }

        var login = Task.Run(send, Ct);
        HeldTransaction? tx1 = null;
        HeldTransaction? tx2 = null;
        var otherOpen = 0;
        var tenantReleased = false;
        var released = System.Diagnostics.Stopwatch.StartNew();
        var lastOpen = TimeSpan.Zero;
        var stalledAt = TimeSpan.Zero;
        try
        {
            while (tx1 is null && !login.IsCompleted)
            {
                var waiting = (await AppBackendsAsync(observer)).FirstOrDefault(b => b.WaitingForLock && b.XactStart is not null);
                if (waiting is not null) tx1 = new HeldTransaction(waiting.Pid, waiting.XactStart!.Value);
                else await Task.Delay(1, Ct);
            }

            released.Restart();
            await tenantLock.CommitAsync(Ct);
            tenantReleased = true;

            while (tx1 is not null && tx2 is null && !login.IsCompleted)
            {
                var at = released.Elapsed;
                var backends = await AppBackendsAsync(observer);
                var waiting = backends.FirstOrDefault(b => b.WaitingForLock && b.XactStart is not null
                    && !new HeldTransaction(b.Pid, b.XactStart!.Value).SameTransactionAs(tx1));
                if (waiting is not null)
                {
                    tx2 = new HeldTransaction(waiting.Pid, waiting.XactStart!.Value);
                    stalledAt = at;
                    otherOpen = backends.Count(b => b.XactStart is not null && b.Pid != waiting.Pid && !b.Housekeeping);
                }
                else if (backends.Any(b => b.Pid == tx1.Pid && b.XactStart == tx1.XactStart))
                {
                    lastOpen = at; // tx1 はまだ開いている（観測の前の時刻で記録するので、開いていた時間を短めに見積もる）
                    await Task.Delay(1, Ct);
                }
                else
                {
                    await Task.Delay(1, Ct);
                }
            }
        }
        finally
        {
            if (!tenantReleased) await tenantLock.RollbackAsync(Ct);
            await userLock.RollbackAsync(Ct);
        }

        var status = await login;
        var share = stalledAt > TimeSpan.Zero ? Math.Min(1.0, lastOpen / stalledAt) : 1.0;
        return new MissingLoginObservation(status, tx1, tx2, otherOpen, share);
    }

    private static async Task<IReadOnlyList<AppBackend>> AppBackendsAsync(NpgsqlConnection admin)
    {
        // 管理用の接続は自動コミットなので、文ごとに新しい pg_stat_activity を読む（トランザクションの中だと同じ写しを読み続ける）。
        // 空いている（state が idle の）接続は、xact_start が入っていてもトランザクションを持っていないとみなす（#288）。
        // ほかの試験がDBを作る・移行するときの多数の変更で、PostgreSQL の共有の無効化キュー（sinval）があふれると、PostgreSQL は空いている
        // 接続の中で短いトランザクションを内部で始めて追いつく。負荷が高いとそれがロック（SInvalWrite など）の待ちで数秒続き、
        // state は idle のまま xact_start が入って見える（再現した失敗の様子：「idle LWLock:SInvalWrite ROLLBACK」、tx1 と同じ接続）。
        // アプリが照合の間にトランザクションを持つと、その接続は idle in transaction（または active）になるので、これで見逃さない。
        const string Sql = """
            SELECT pid, CASE WHEN state = 'idle' THEN NULL ELSE xact_start END, state_change, coalesce(wait_event_type = 'Lock', false),
                   clock_timestamp(),
                   state = 'active' AND upper(btrim(query)) = 'DISCARD ALL',
                   concat_ws(' ', state, wait_event_type || ':' || wait_event, left(regexp_replace(query, '\s+', ' ', 'g'), 80))
            FROM pg_stat_activity
            WHERE datname = current_database() AND usename = 'zero_app_login'
            """;
        await using var command = new NpgsqlCommand(Sql, admin);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<AppBackend>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(new AppBackend(
                reader.GetInt32(0),
                reader.IsDBNull(1) ? null : reader.GetDateTime(1),
                reader.IsDBNull(2) ? null : reader.GetDateTime(2),
                reader.GetBoolean(3),
                reader.GetDateTime(4),
                !reader.IsDBNull(5) && reader.GetBoolean(5),
                reader.GetString(6)));
        }

        return rows;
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
