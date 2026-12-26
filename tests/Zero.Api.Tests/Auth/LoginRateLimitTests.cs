using System.Diagnostics;
using System.Net;

namespace Zero.Api.Tests.Auth;

/// <summary>
/// ログインの入口の回数制限（#146、リスクA。Claude Security F1・F3・F8・F9・F11）。実装より先に qa が書いた受入試験（PR #155）。
/// 実装前に付けていた Status=Pending は、実装の PR で外した。数に頼る試験は「十分に多い回数なら、必ずどこかで制限に当たる」という形にして、
/// 実装が決める上限の値には依存させない（決めた値は authentication.md 12.4節）。
/// 実装の PR で次の2つを直した（理由は PR の本文）：
/// (1) Issue146_3 の別の医療機関の試験は、対象のログインIDが自分の医療機関にもあったので、別の医療機関にだけあるIDにした。
/// (2) Issue146_4 の処理の形の試験は、SQL の数ではなく、照合の前のトランザクションと、照合の後のトランザクションの接続元の行のロックまでに
/// 送る文の並びを比べる形にした（設計メモ 12.13節の仮定5の直し。書き込みの数は場合で違い、最低応答時間で隠す）。
/// </summary>
public sealed class LoginRateLimitTests : AuthTestBase
{
    /// <summary>制限に十分当たる回数（上限の実装値がこれ以下であること自体が仮定。PR 本文の仮定1）。</summary>
    private const int Flood = 200;

    /// <summary>1つの（医療機関、ログインID）への、接続元をばらした試行の回数（仮定2）。</summary>
    private const int Spread = 60;

    protected override void ConfigureHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder) => SourceIpStartupFilter.Install(builder);

    private static string Ip(int n) => $"192.0.2.{n}"; // 文書用の予約アドレス（TEST-NET-1）

    private static string Ip2(int n) => $"198.51.100.{n % 250 + 1}"; // TEST-NET-2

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

    private static async Task<IReadOnlyList<HttpStatusCode>> FloodAsync(Browser browser, string tenantCode, string userId, int count, bool withAntiforgery = true)
    {
        if (withAntiforgery) await browser.VisitAsync();
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < count; i++)
        {
            using var response = await browser.SendAsync(HttpMethod.Post, AuthApi.Login, Body(tenantCode, userId), withAntiforgery);
            codes.Add(response.StatusCode);
        }

        return codes;
    }

    // ---- 1. 接続元ごとと（医療機関、ログインID）ごとの回数制限（受入条件1。F3） ----

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-1")]
    public async Task Issue146_1_one_source_sending_too_many_logins_gets_429_with_retry_after()
    {
        var (tenant, _, _) = await SetUpAsync();
        var attacker = NewBrowser(Ip(10));
        await attacker.VisitAsync();

        HttpResponseMessage? limited = null;
        for (var i = 0; i < Flood && limited is null; i++)
        {
            // 利用者IDを毎回変える（（医療機関、ログインID）ごとの制限ではなく、接続元ごとの制限に当てる）
            var response = await attacker.SendAsync(HttpMethod.Post, AuthApi.Login, Body(tenant.Code, $"nobody-{i:D4}"));
            if (response.StatusCode == HttpStatusCode.TooManyRequests) limited = response; else response.Dispose();
        }

        Assert.NotNull(limited);
        Assert.True(limited.Headers.RetryAfter is not null, "429 には Retry-After を付ける");
        limited.Dispose();
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-1")]
    public async Task Issue146_1_a_limited_source_does_not_stop_other_sources_from_logging_in()
    {
        var (tenant, user, _) = await SetUpAsync();
        var codes = await FloodAsync(NewBrowser(Ip(10)), tenant.Code, "nobody-0001", Flood);
        Assert.Contains(HttpStatusCode.TooManyRequests, codes);

        using var other = await NewBrowser(Ip(11)).LoginAsync(user, Clock.GetUtcNow());

        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-1")]
    public async Task Issue146_1_requests_over_the_limit_are_refused_before_the_antiforgery_check_the_password_check_and_the_database()
    {
        // F3：認証なしの要求ごとに PBKDF2 が走る。制限に当たった要求は、偽造リクエスト対策のトークンがなくても
        // 400 ではなく 429 になる（制限が最初の関門）。そして記録（access.auth_event）も増やさない。
        var (tenant, _, _) = await SetUpAsync();
        var attacker = NewBrowser(Ip(20));

        var codes = await FloodAsync(attacker, tenant.Code, "test-user-01", Flood, withAntiforgery: false);

        Assert.Contains(HttpStatusCode.TooManyRequests, codes);
        var firstLimited = codes.ToList().IndexOf(HttpStatusCode.TooManyRequests);
        Assert.DoesNotContain(codes.Skip(firstLimited), c => c != HttpStatusCode.TooManyRequests); // 一度当たったら、その窓の間は当たり続ける
        var recorded = (await ReadAuthAuditAsync(tenant)).Count(r => r.Action == "login.failed");
        Assert.True(recorded <= firstLimited, $"制限に当たった要求が記録を増やしている：記録 {recorded} 件、制限の前の要求 {firstLimited} 件");
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-1")]
    public async Task Issue146_1_one_login_id_tried_from_many_sources_is_limited_too()
    {
        var (tenant, _, _) = await SetUpAsync();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < Spread; i++)
        {
            var browser = NewBrowser(Ip2(i)); // 接続元は毎回別
            await browser.VisitAsync();
            using var response = await browser.SendAsync(HttpMethod.Post, AuthApi.Login, Body(tenant.Code, "test-user-01"));
            statuses.Add(response.StatusCode);
        }

        Assert.Contains(HttpStatusCode.TooManyRequests, statuses);
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-1")]
    public async Task Issue146_1_the_per_login_id_limit_is_the_same_whether_or_not_the_login_id_exists()
    {
        // 制限への当たり方が違うと、実在するかの手がかりになる（F8・F9）。
        var (tenant, _, _) = await SetUpAsync();
        var existing = await UntilLimitedAsync(tenant.Code, "test-user-01", 0);
        var missing = await UntilLimitedAsync(tenant.Code, "test-user-99", 100);

        Assert.True(existing > 0 && missing > 0, "どちらも制限に当たらない");
        Assert.Equal(existing, missing);
    }

    private async Task<int> UntilLimitedAsync(string tenantCode, string userId, int offset)
    {
        for (var i = 0; i < 100; i++)
        {
            var browser = NewBrowser(Ip2(offset + i));
            await browser.VisitAsync();
            using var response = await browser.SendAsync(HttpMethod.Post, AuthApi.Login, Body(tenantCode, userId));
            if (response.StatusCode == HttpStatusCode.TooManyRequests) return i;
        }

        return -1;
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-1")]
    public async Task Issue146_1_a_normal_login_from_a_quiet_source_is_not_limited_and_other_endpoints_are_not_throttled_by_a_login_flood()
    {
        var (tenant, user, _) = await SetUpAsync();
        var codes = await FloodAsync(NewBrowser(Ip(30)), tenant.Code, "nobody-0001", Flood);
        Assert.Contains(HttpStatusCode.TooManyRequests, codes);

        using var session = await NewBrowser(Ip(30)).GetAsync(AuthApi.Session); // 入口だけが対象
        using var quiet = await NewBrowser(Ip(31)).LoginAsync(user, Clock.GetUtcNow());

        Assert.Equal(HttpStatusCode.Unauthorized, session.StatusCode);
        Assert.Equal(HttpStatusCode.OK, quiet.StatusCode);
    }

    // ---- 2. 失敗の繰り返しのロックを、締め出しに使いにくくする（受入条件2。F1） ----

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-2")]
    public async Task Issue146_2_failures_from_one_source_do_not_lock_the_real_user_out_from_the_users_own_source()
    {
        // 仮定3：ロックは接続元を加味する。攻撃者の接続元からの失敗の繰り返しは、本人の接続元からのログインを止めない。
        var (tenant, user, _) = await SetUpAsync();
        await LockAsync(tenant, user, Ip(40));

        Clock.Advance(TimeSpan.FromSeconds(31));
        using var attackerRight = await NewBrowser(Ip(40)).LoginAsync(user, Clock.GetUtcNow()); // 攻撃者の接続元は止まったまま
        using var owner = await NewBrowser(Ip(41)).LoginAsync(user, Clock.GetUtcNow().AddSeconds(30));

        Assert.NotEqual(HttpStatusCode.OK, attackerRight.StatusCode);
        Assert.Equal(HttpStatusCode.OK, owner.StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-2")]
    public async Task Issue146_2_the_administrator_is_not_locked_out_by_failures_from_an_outside_source()
    {
        // F1：管理者もロックされると解除できる人がいなくなる。
        var (tenant, _, admin) = await SetUpAsync();
        await LockAsync(tenant, admin, Ip(42));

        Clock.Advance(TimeSpan.FromSeconds(31));
        using var own = await NewBrowser(Ip(43)).LoginAsync(admin, Clock.GetUtcNow());

        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-2")]
    public async Task Issue146_2_failures_from_the_same_source_still_lock_the_account_and_the_lock_ends_after_the_set_time()
    {
        // 既存の NFR-005 を弱めない：同じ接続元（本人の端末の入力ミス）の失敗は、設定の回数でロックし、時間が過ぎれば解ける。
        var (tenant, user, _) = await SetUpAsync();
        await LockAsync(tenant, user, Ip(44));

        Clock.Advance(TimeSpan.FromSeconds(31));
        using var duringLock = await NewBrowser(Ip(44)).LoginAsync(user, Clock.GetUtcNow());
        Clock.Advance(TimeSpan.FromMinutes(6));
        using var afterLock = await NewBrowser(Ip(44)).LoginAsync(user, Clock.GetUtcNow());

        Assert.NotEqual(HttpStatusCode.OK, duringLock.StatusCode);
        Assert.Equal(HttpStatusCode.OK, afterLock.StatusCode);
    }

    // ---- 3. 管理者がロックだけを解く操作（受入条件3） ----
    // 仮定4：POST /api/admin/users/{userId}/unlock、本文なし、204。管理者でなければ 403、未ログインは 401、
    // 対象が見えない（存在しない・別の医療機関）なら 404（再設定 7.4 と同じ形）。

    private static string Unlock(string userId) => $"/api/admin/users/{Uri.EscapeDataString(userId)}/unlock";

    /// <summary>その接続元から、設定の回数（3）だけ失敗させてロックにかける。</summary>
    private async Task LockAsync(TestTenant tenant, TestUser user, string ip)
    {
        var browser = NewBrowser(ip);
        await browser.VisitAsync();
        for (var i = 0; i < 3; i++)
        {
            Clock.Advance(TimeSpan.FromSeconds(1));
            using var failed = await browser.SendAsync(HttpMethod.Post, AuthApi.Login, Body(tenant.Code, user.UserId));
        }
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-3")]
    public async Task Issue146_3_an_administrator_can_unlock_a_locked_user_without_resetting_the_password()
    {
        var (tenant, user, admin) = await SetUpAsync();
        await LockAsync(tenant, user, Ip(50));
        var before = await ReadStoredPasswordAsync(user);
        var adminBrowser = NewBrowser(Ip(51));
        using var adminLogin = await adminBrowser.LoginAsync(admin, Clock.GetUtcNow());

        using var unlock = await adminBrowser.PostAsync(Unlock(user.UserId));
        Clock.Advance(TimeSpan.FromSeconds(31));
        using var login = await NewBrowser(Ip(50)).LoginAsync(user, Clock.GetUtcNow()); // 元のパスワードのまま、時間を待たずに入れる

        Assert.Equal(HttpStatusCode.NoContent, unlock.StatusCode);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal(before, await ReadStoredPasswordAsync(user));
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-3")]
    public async Task Issue146_3_unlocking_is_audited_with_who_unlocked_whom_and_does_not_end_the_users_other_sessions()
    {
        var (tenant, user, admin) = await SetUpAsync();
        var userBrowser = NewBrowser(Ip(52));
        using var existing = await userBrowser.LoginAsync(user, Clock.GetUtcNow()); // 失敗のロックの前から入っているセッション
        await LockAsync(tenant, user, Ip(53));
        var adminBrowser = NewBrowser(Ip(51));
        using var adminLogin = await adminBrowser.LoginAsync(admin, Clock.GetUtcNow().AddSeconds(31));

        using var unlock = await adminBrowser.PostAsync(Unlock(user.UserId));

        Assert.Equal(HttpStatusCode.NoContent, unlock.StatusCode);
        var audit = await ReadAuthAuditAsync(tenant);
        Assert.Contains(audit, r => r.Action == "account.unlock" && r.SubjectUserId == user.UserId && r.Body.Contains("actor=" + admin.UserId, StringComparison.Ordinal));
        Assert.DoesNotContain(audit, r => r.Action == "password.reset");
        await AssertWorkspaceAsync(await userBrowser.GetAsync(AuthApi.Session), user); // パスワードの再設定と違い、セッションは終えない
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-3")]
    public async Task Issue146_3_only_an_administrator_can_unlock_and_anonymous_callers_are_refused()
    {
        var (tenant, user, _) = await SetUpAsync();
        var peer = await CreateUserAsync(tenant, "test-user-02", "試験 花子");
        await LockAsync(tenant, user, Ip(54));
        var peerBrowser = NewBrowser(Ip(55));
        using var peerLogin = await peerBrowser.LoginAsync(peer, Clock.GetUtcNow().AddSeconds(31));

        using var byPeer = await peerBrowser.PostAsync(Unlock(user.UserId));
        using var anonymous = await NewBrowser(Ip(56)).PostAsync(Unlock(user.UserId));
        using var selfByNonAdmin = await peerBrowser.PostAsync(Unlock(peer.UserId));

        Assert.Equal(HttpStatusCode.Forbidden, byPeer.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, selfByNonAdmin.StatusCode);
        Clock.Advance(TimeSpan.FromSeconds(31));
        using var stillLocked = await NewBrowser(Ip(54)).LoginAsync(user, Clock.GetUtcNow());
        Assert.NotEqual(HttpStatusCode.OK, stillLocked.StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-3")]
    public async Task Issue146_3_an_administrator_cannot_unlock_a_user_of_another_clinic_and_the_answer_matches_a_missing_user()
    {
        var (_, _, adminA) = await SetUpAsync();
        var tenantB = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        await SetTenantSettingAsync(tenantB, "auth.lockout_failure_count", "3");
        var userB = await CreateUserAsync(tenantB, "test-user-03", "試験 次郎"); // 医療機関 A にはないログインID
        await LockAsync(tenantB, userB, Ip(57));
        var adminBrowser = NewBrowser(Ip(58));
        using var adminLogin = await adminBrowser.LoginAsync(adminA, Clock.GetUtcNow().AddSeconds(31));

        using var other = await adminBrowser.PostAsync(Unlock(userB.UserId)); // 同じログインIDが他の医療機関にだけある
        using var missing = await adminBrowser.PostAsync(Unlock("nobody-0001"));

        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(await other.Content.ReadAsStringAsync(Ct), await missing.Content.ReadAsStringAsync(Ct));
        Clock.Advance(TimeSpan.FromSeconds(31));
        using var stillLocked = await NewBrowser(Ip(57)).LoginAsync(userB, Clock.GetUtcNow());
        Assert.NotEqual(HttpStatusCode.OK, stillLocked.StatusCode);
        Assert.DoesNotContain(await ReadAuthAuditAsync(tenantB), r => r.Action == "account.unlock");
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-3")]
    public async Task Issue146_3_unlocking_an_unlocked_user_changes_nothing_and_a_locked_administrator_can_be_unlocked_by_another_administrator()
    {
        var (tenant, user, admin) = await SetUpAsync();
        var admin2 = await CreateUserAsync(tenant, "test-admin-02", "試験 管理者二", isAdmin: true);
        var admin2Browser = NewBrowser(Ip(59));
        using var admin2Login = await admin2Browser.LoginAsync(admin2, Clock.GetUtcNow());
        using var noop = await admin2Browser.PostAsync(Unlock(user.UserId)); // ロックされていない利用者
        await LockAsync(tenant, admin, Ip(60));

        using var unlock = await admin2Browser.PostAsync(Unlock(admin.UserId));
        Clock.Advance(TimeSpan.FromSeconds(31));
        using var login = await NewBrowser(Ip(60)).LoginAsync(admin, Clock.GetUtcNow());

        Assert.Equal(HttpStatusCode.NoContent, noop.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, unlock.StatusCode);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.DoesNotContain(await ReadAuthAuditAsync(tenant), r => r.Action == "account.unlock" && r.SubjectUserId == user.UserId); // 何も解いていないものは記録しない
    }

    // ---- 4. 失敗の種類によらず、DBの処理の形がそろう（受入条件4。F8・F9） ----

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-4")]
    public async Task Issue146_4_unknown_clinic_unknown_login_id_and_wrong_password_send_the_same_database_reads_up_to_the_source_row_lock()
    {
        // 仮定5（設計メモ 12.13節で直した）：Npgsql の ActivitySource（"Npgsql"）で、1回のログイン要求が送る SQL を集め、
        // 照合の前のトランザクションの全体と、照合の後のトランザクションの接続元の行のロック（login_source_state への SELECT … FOR UPDATE）
        // までの文の並び（パラメータを除いた SQL）が、3つの場合で同じことを確かめる。実在する利用者の失敗は、まだ行のない接続元から送る。
        var (tenant, user, _) = await SetUpAsync();
        var browser = NewBrowser(Ip(70));
        await browser.VisitAsync();

        var unknownClinic = await CommandsUpToSourceLockAsync(browser, new { tenantCode = "kakuu-99", userId = user.UserId, password = Wrong, secondFactorCode = "000000" });
        var unknownUser = await CommandsUpToSourceLockAsync(browser, Body(tenant.Code, "nobody-0001"));
        var wrongPassword = await CommandsUpToSourceLockAsync(browser, Body(tenant.Code, user.UserId));

        Assert.True(wrongPassword.Count > 4, "SQL を集められていない（ActivitySource の仮定が外れた可能性）：" + string.Join(" | ", wrongPassword));
        Assert.Contains(wrongPassword, c => c.Contains("access.user_account", StringComparison.Ordinal) && c.Contains("FOR NO KEY UPDATE", StringComparison.Ordinal)); // #84 で、履歴の外部キーの照らしを待たせない強さにそろえた（staff-administration.md 7.1）
        Assert.Equal(wrongPassword, unknownUser);
        Assert.Equal(wrongPassword, unknownClinic);
    }

    /// <summary>この試験の DB に送られた SQL を、接続元の行のロックまで集める（ほかの試験が並行して送る SQL は DB の名前で除く）。</summary>
    private async Task<IReadOnlyList<string>> CommandsUpToSourceLockAsync(Browser browser, object body)
    {
        var database = new Npgsql.NpgsqlConnectionStringBuilder(Root.Database.ConnectionString).Database;
        var commands = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Npgsql",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                var db = activity.GetTagItem("db.namespace") as string ?? activity.GetTagItem("db.name") as string;
                var text = activity.GetTagItem("db.query.text") as string ?? activity.GetTagItem("db.statement") as string;
                if (db == database && text is not null) commands.Enqueue(text);
            },
        };
        ActivitySource.AddActivityListener(listener);
        using var response = await browser.SendAsync(HttpMethod.Post, AuthApi.Login, body);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var all = commands.ToList();
        var end = all.FindIndex(c => c.Contains("access.login_source_state", StringComparison.Ordinal) && c.Contains("FOR UPDATE", StringComparison.Ordinal));
        Assert.True(end >= 0, "接続元の行のロックが送られていない：" + string.Join(" | ", all));
        return all.Take(end + 1).ToList();
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-4")]
    public async Task Issue146_4_the_three_failures_look_the_same_from_outside_and_none_of_them_answers_much_faster()
    {
        // 応答時間の差は揺れるので、最低応答時間（または同じ処理）で、中央値が大きく違わないことだけを見る（仮定6：2倍以内）。
        var (tenant, user, _) = await SetUpAsync();
        var browser = NewBrowser(Ip(71));
        await browser.VisitAsync();

        var unknownClinic = await MedianMillisecondsAsync(browser, new { tenantCode = "kakuu-99", userId = user.UserId, password = Wrong, secondFactorCode = "000000" });
        var unknownUser = await MedianMillisecondsAsync(browser, Body(tenant.Code, "nobody-0001"));
        var wrongPassword = await MedianMillisecondsAsync(browser, Body(tenant.Code, user.UserId));

        var slowest = Math.Max(unknownClinic, Math.Max(unknownUser, wrongPassword));
        var fastest = Math.Min(unknownClinic, Math.Min(unknownUser, wrongPassword));
        Assert.True(slowest <= fastest * 2, $"応答時間の中央値の差が大きい：医療機関なし {unknownClinic}ms、ID なし {unknownUser}ms、パスワード違い {wrongPassword}ms");
    }

    private static async Task<double> MedianMillisecondsAsync(Browser browser, object body)
    {
        var times = new List<double>();
        for (var i = 0; i < 5; i++)
        {
            var watch = Stopwatch.StartNew();
            using var response = await browser.SendAsync(HttpMethod.Post, AuthApi.Login, body);
            watch.Stop();
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode); // 5回なので制限には当たらない（仮定1）
            times.Add(watch.Elapsed.TotalMilliseconds);
        }

        times.Sort();
        return times[times.Count / 2];
    }

    // ---- 5. 存在しないログインIDの失敗の記録を制限する（受入条件5。F11） ----

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-5")]
    public async Task Issue146_5_failures_for_a_login_id_that_does_not_exist_cannot_grow_the_audit_table_without_limit()
    {
        // 仮定7：同じ存在しないログインIDの失敗は、まとめる（1件に回数を持たせる）か、上限で止める。60回試して、20行以下。
        var (tenant, _, _) = await SetUpAsync();
        var before = (await ReadAuthAuditAsync(tenant)).Count;

        for (var i = 0; i < Spread; i++)
        {
            var browser = NewBrowser(Ip2(i));
            await browser.VisitAsync();
            using var response = await browser.SendAsync(HttpMethod.Post, AuthApi.Login, Body(tenant.Code, "nobody-0001"));
        }

        var added = (await ReadAuthAuditAsync(tenant)).Count - before;
        Assert.True(added <= 20, $"存在しないログインIDの失敗が {added} 行増えた");
    }

    [Fact]
    [Trait("Req", "REQ-ACCESS-146-5")]
    public async Task Issue146_5_failures_for_an_existing_user_are_still_recorded_one_by_one()
    {
        // 実在する利用者の失敗は、ロックの根拠と追跡のために、これまでどおり1回ずつ残す（まとめるのは存在しないIDだけ）。
        var (tenant, user, _) = await SetUpAsync();
        var browser = NewBrowser(Ip(80));
        await browser.VisitAsync();
        for (var i = 0; i < 2; i++)
        {
            Clock.Advance(TimeSpan.FromSeconds(1));
            using var failed = await browser.SendAsync(HttpMethod.Post, AuthApi.Login, Body(tenant.Code, user.UserId));
        }

        var failures = (await ReadAuthAuditAsync(tenant)).Count(r => r.Action == "login.failed" && r.SubjectUserId == user.UserId);

        Assert.Equal(2, failures);
    }
}
