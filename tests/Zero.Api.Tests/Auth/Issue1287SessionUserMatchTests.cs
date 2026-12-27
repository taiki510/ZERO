using System.Net;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.Patients;
using Zero.Modules.Access;
using static Zero.Api.Tests.Auth.ScreenUserMatch;

namespace Zero.Api.Tests.Auth;

/// <summary>
/// 画面が表示している利用者と、Cookie のセッションの利用者の照合（#1287、リスクA）の受入試験：入口の約束（SU-1・2・4〜10）。
/// 設計は docs/specs/session-user-match.md 3節・8.1。実装より先に qa が、実装者とは独立に書いた。業務の書き込みごとの確かめ（SU-3）は
/// Issue1287BusinessWrite*Tests、順番を入れ替えた確かめ（SU-11）は Issue1287OrderIndependenceTests。
///
/// 「前のタブ」は <see cref="SwitchInAnotherTabAsync"/>（Cookie の入れ物は共有し、表示している利用者はタブごと）で作る。
///
/// 設計メモが決めていなくて、試験で幅を持たせた点：
/// - 値が空の X-Zero-Screen-User は、「ヘッダーがない」（400）と「一致しない」（401）のどちらでもよい（中継機が空のヘッダーを落とすことがある）。通さないことだけを見る。
/// - 「type なし」の 401 は、urn:zero: で始まる type がないこと（標準の RFC の URL は付いてよい）。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "1287")]
[Trait("Req", "NFR-012-3")]
public sealed class Issue1287SessionUserMatchTests : PatientsTestBase
{
    private static readonly TimeSpan Idle = TimeSpan.FromMinutes(10);

    /// <summary>花子（kakuu-01 の医事職員）、同じ医療機関の次郎、別の医療機関（kakuu-02）の、花子と同じ利用者ID の人。</summary>
    private sealed record People(TestTenant Tenant, TestTenant Elsewhere, TestUser Hanako, TestUser Jiro, TestUser SameIdElsewhere);

    private async Task<People> PeopleAsync()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var elsewhere = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        foreach (var t in new[] { tenant, elsewhere }) await SetTenantSettingAsync(t, "auth.idle_lock_after", "10");
        return new People(
            tenant, elsewhere,
            (await CreateStaffAsync(tenant, "test-user-01", "試験 花子", Role.Clerk)).User,
            (await CreateStaffAsync(tenant, "test-user-02", "試験 次郎", Role.Clerk, Role.Physician)).User,
            (await CreateStaffAsync(elsewhere, "test-user-01", "架空 三郎", Role.Clerk, Role.Physician)).User);
    }

    private static TestUser NextOf(People people, string next) => next == "同じ医療機関の別の利用者" ? people.Jiro : people.SameIdElsewhere;

    private async Task<Browser> LoggedInAsync(TestUser user)
    {
        var tab = NewBrowser();
        await LogInAsync(tab, user, Clock);
        return tab;
    }

    /// <summary>花子のタブ（Old）を残したまま、別のタブ（Now）で next がログインした状態。</summary>
    private async Task<(Browser Old, Browser Now)> SwitchedAsync(TestUser first, TestUser next)
    {
        var now = await LoggedInAsync(first);
        return (await SwitchInAnotherTabAsync(now, next, Clock), now);
    }

    /// <summary>照合の対象の口：登録された全エンドポイントから、認証なしの口（AccessModule.AnonymousEndpoints）だけを除いた全部（3.2）。</summary>
    private List<(string Method, string Pattern)> MatchedEndpoints()
    {
        _ = NewBrowser(); // アプリを起動する
        var keys = Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(TenantIsolation.ApiIsolationHarnessTests.EndpointKeys)
            .Where(key => !AccessModule.AnonymousEndpoints.Contains(key))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        // 列挙が空振りしていない：書き込み・印刷・ロック・操作の知らせ・読み・画像の中身が入っている
        foreach (var known in new[]
                 {
                     "POST /api/patients", "GET /api/patients/{patientId}", "POST /api/encounters", "POST /api/records/{recordId}/finalize", "POST /api/prescriptions/{prescriptionId}/finalize",
                     "POST /api/prescriptions/{prescriptionId}/slips", "POST /api/records/{recordId}/versions/{versionId}/prints", "POST /api/lab-result-imports",
                     $"POST {AuthApi.Lock}", $"POST {AuthApi.Activity}", $"POST {AuthApi.ChangePassword}", "GET /api/questionnaires/{questionnaireId:guid}/images/{imageId:guid}/content",
                 })
            Assert.Contains(known, keys);
        return keys.Select(key => (key.Split(' ', 2)[0], key.Split(' ', 2)[1])).ToList();
    }

    /// <summary>口ごとに送り、期待と違う答えを全部集めて落とす（最初の1つで止めると、漏れた口の全体が分からない）。</summary>
    private static async Task EveryEndpointAnswersAsync(string expected, List<(string Method, string Pattern)> endpoints, Func<HttpMethod, string, object?, Task<HttpResponseMessage>> send)
    {
        var wrong = new List<string>();
        foreach (var (method, pattern) in endpoints)
        {
            using var response = await send(MethodOf(method), Concretize(pattern), method is "GET" or "HEAD" ? null : new { });
            var answer = await AnswerAsync(response);
            if (answer != expected) wrong.Add($"{method} {pattern} → {answer}");
            else AssertSessionCookieUntouched(response, $"{method} {pattern}");
        }

        Assert.True(wrong.Count == 0, $"{expected} にならない口が {endpoints.Count} のうち {wrong.Count}：\n{string.Join('\n', wrong.Take(20))}");
    }

    // ---------- SU-1・4：対象の口の全部が、違う利用者の申告を断る ----------

    [Theory]
    [InlineData("同じ医療機関の別の利用者")]
    [InlineData("別の医療機関の同じ利用者ID")] // SU-4：医療機関コードも比べる
    [Trait("Req", "NFR-007")]
    public async Task SU1_SU4_every_endpoint_that_needs_a_login_refuses_the_previous_users_tab(string next)
    {
        var people = await PeopleAsync();
        var (old, now) = await SwitchedAsync(people.Hanako, NextOf(people, next));

        // トークンは、いまの Cookie のもの（画面が送るたびに読み直すのと同じ）なので、断る理由は照合だけ
        await EveryEndpointAnswersAsync(MismatchAnswer, MatchedEndpoints(), (method, path, body) => old.SendAsync(method, path, body));

        // 後の利用者のセッションは、ロックもされず終わってもいない
        await AssertWorkspaceAsync(await now.GetAsync(AuthApi.Session), NextOf(people, next));
    }

    [Fact]
    public async Task SU2_every_endpoint_that_needs_a_login_answers_400_when_the_screen_does_not_say_whom_it_shows()
    {
        var people = await PeopleAsync();
        var tab = await LoggedInAsync(people.Hanako);

        await EveryEndpointAnswersAsync(RequiredAnswer, MatchedEndpoints(), (method, path, body) => tab.SendClaimingAsync(method, path, body));

        await AssertWorkspaceAsync(await tab.GetAsync(AuthApi.Session), people.Hanako);
    }

    /// <summary>照合しない口（3.2）：申告が合わなくても、なくても、いまと同じに答える。ここまで断ると、前のタブは「誰がログインしているか」を尋ねられず、ログインもできない。</summary>
    [Fact]
    public async Task SU1_the_session_question_the_login_and_the_status_are_not_matched()
    {
        var people = await PeopleAsync();
        var (_, now) = await SwitchedAsync(people.Hanako, people.Jiro);
        foreach (var claims in new[] { new[] { ClaimOf(people.Hanako) }, [] })
        {
            using var session = await now.SendClaimingAsync(HttpMethod.Get, AuthApi.Session, null, claims);
            await AssertWorkspaceAsync(session, people.Jiro); // 照らすのは画面。サーバーはいまの Cookie の持ち主を答える
            using var status = await now.SendClaimingAsync(HttpMethod.Get, "/api/system/status", null, claims);
            using var health = await now.SendClaimingAsync(HttpMethod.Get, "/healthz", null, claims);
            using var unknown = await now.SendClaimingAsync(HttpMethod.Get, "/api/kakuu-nai-api", null, claims);
            Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.NotFound), (status.StatusCode, health.StatusCode, unknown.StatusCode));
        }

        Clock.Advance(TimeSpan.FromSeconds(31));
        using var login = await now.SendClaimingAsync(HttpMethod.Post, AuthApi.Login, Browser.LoginBody(people.Hanako, Clock.GetUtcNow()), ClaimOf(people.Jiro));
        await AssertWorkspaceAsync(login, people.Hanako);
    }

    // ---------- SU-5：断った要求は、後の利用者の無操作の時刻を進めない ----------

    private static Task<HttpResponseMessage> SendAsync(Browser tab, string request, params string[]? claims)
    {
        var (method, path, body) = request switch
        {
            "読み" => (HttpMethod.Get, $"{Api}/correction-reviews/count", (object?)null),
            "操作の知らせ" => (HttpMethod.Post, AuthApi.Activity, new { }),
            "業務の書き込み" => (HttpMethod.Post, Api, WithId(Person(1))),
            _ => throw new ArgumentException(request),
        };
        return tab.SendAsync(method, path, body, claims: claims);
    }

    private static System.Text.Json.Nodes.JsonObject WithId(System.Text.Json.Nodes.JsonObject body)
    {
        body["requestId"] = Guid.NewGuid().ToString();
        return body;
    }

    [Theory]
    [InlineData("読み", "前の利用者")]
    [InlineData("操作の知らせ", "前の利用者")]
    [InlineData("業務の書き込み", "前の利用者")]
    [InlineData("読み", "申告なし")]
    [InlineData("操作の知らせ", "申告なし")]
    [InlineData("業務の書き込み", "申告なし")]
    [Trait("Req", "NFR-012-2")]
    public async Task SU5_a_refused_request_does_not_keep_the_later_users_session_alive(string request, string claim)
    {
        var people = await PeopleAsync();
        var (old, now) = await SwitchedAsync(people.Hanako, people.Jiro);
        Clock.Advance(Idle - TimeSpan.FromMinutes(1)); // 次郎は、ログインの後に離席している

        using var refused = claim == "申告なし" ? await SendAsync(now, request, []) : await SendAsync(old, request, null);
        Assert.Equal(claim == "申告なし" ? RequiredAnswer : MismatchAnswer, await AnswerAsync(refused));
        await AssertWorkspaceAsync(await now.GetAsync(AuthApi.Session), people.Jiro);

        Clock.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1)); // 次郎の最後の操作（ログイン）から10分を過ぎた
        using var after = await now.GetAsync(AuthApi.Session);
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
    }

    /// <summary>上の裏付け：同じ時刻の同じ要求が、合う申告なら時刻を進める（進めないなら、上の試験は照合と関係なく通る）。</summary>
    [Theory]
    [InlineData("読み")]
    [InlineData("操作の知らせ")]
    [InlineData("業務の書き込み")]
    [Trait("Req", "NFR-012-2")]
    public async Task SU5_the_same_request_with_the_matching_user_does_keep_the_session_alive(string request)
    {
        var people = await PeopleAsync();
        var (_, now) = await SwitchedAsync(people.Hanako, people.Jiro);
        Clock.Advance(Idle - TimeSpan.FromMinutes(1));

        using var accepted = await SendAsync(now, request, null);
        Assert.True(accepted.IsSuccessStatusCode, $"{request} が {(int)accepted.StatusCode}");
        Clock.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1));

        await AssertWorkspaceAsync(await now.GetAsync(AuthApi.Session), people.Jiro);
    }

    // ---------- SU-6：前の利用者のタブのロック・ログアウトは、後の利用者のセッションに触れない ----------

    [Theory]
    [InlineData(AuthApi.Lock, "同じ医療機関の別の利用者")]
    [InlineData(AuthApi.Lock, "別の医療機関の同じ利用者ID")]
    [InlineData(AuthApi.Logout, "同じ医療機関の別の利用者")]
    [InlineData(AuthApi.Logout, "別の医療機関の同じ利用者ID")] // ログアウトはハンドラーの中で比べるので、医療機関の比べも別に確かめる
    public async Task SU6_the_previous_users_tab_cannot_lock_or_end_the_later_users_session(string path, string next)
    {
        var people = await PeopleAsync();
        var later = NextOf(people, next);
        var (old, now) = await SwitchedAsync(people.Hanako, later);
        var cookie = now.Cookies[AuthApi.SessionCookie];

        await RefusedWithoutTraceAsync(Root.Database, $"前のタブの POST {path}", () => old.PostAsync(path));

        Assert.Equal(cookie, now.Cookies[AuthApi.SessionCookie]);
        await AssertWorkspaceAsync(await now.GetAsync(AuthApi.Session), later);
        using var activity = await now.PostAsync(AuthApi.Activity); // トークンも使えるまま
        Assert.Equal(HttpStatusCode.NoContent, activity.StatusCode);
    }

    [Fact]
    public async Task SU6_logout_still_ends_the_own_session_and_answers_204_without_a_claim_or_without_a_session()
    {
        var people = await PeopleAsync();
        var tab = await LoggedInAsync(people.Hanako);
        var copy = tab.CopyCookies();
        using (var own = await tab.PostAsync(AuthApi.Logout)) Assert.Equal(HttpStatusCode.NoContent, own.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await copy.GetAsync(AuthApi.Session)).StatusCode);

        // セッションがなければ、申告があってもいまと同じ 204（3.2。前の利用者のタブが二重に押した）
        using (var again = await tab.PostAsync(AuthApi.Logout)) Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);

        // 申告のないログアウト（まだ誰にも結び付いていないページ）は、いまと同じに終える
        await LogInAsync(tab, people.Jiro, Clock);
        var second = tab.CopyCookies();
        using (var unclaimed = await tab.SendClaimingAsync(HttpMethod.Post, AuthApi.Logout, new { })) Assert.Equal(HttpStatusCode.NoContent, unclaimed.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync(AuthApi.Session)).StatusCode);
    }

    // ---------- SU-7：患者を開く読み ----------

    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Req", "REQ-704-1")]
    public async Task SU7_the_previous_users_tab_cannot_open_a_patient_and_no_view_is_recorded_for_the_later_user()
    {
        var people = await PeopleAsync();
        var now = await LoggedInAsync(people.Hanako);
        var patient = await RegisterOkAsync(now, Person(1));
        await OpenAsync(now, patient.Id); // 前の利用者は、前に開いている（自動の読み直しにあたる）
        var old = await SwitchInAnotherTabAsync(now, people.Jiro, Clock);

        foreach (var path in new[] { $"{Api}/{patient.Id}", $"{Api}/{patient.Id}?include=address,phone", $"{Api}/{patient.Id}/allergies", $"/api/record-history/{patient.Id}", "/api/encounters" })
        {
            await RefusedWithoutTraceAsync(Root.Database, $"前のタブの GET {path}", () => old.GetAsync(path));
            using var response = await old.GetAsync(path);
            AssertNoPatientData(await response.Content.ReadAsStringAsync(Ct));
        }

        using (var search = await old.PostAsync($"{Api}/search", new { nameKanaPrefix = "カクウ" }))
        {
            await AssertMismatchAsync(search, "前のタブの検索");
            AssertNoPatientData(await search.Content.ReadAsStringAsync(Ct));
        }

        // 裏付け：次郎のタブは同じ患者を開けて、閲覧の記録は1行だけ増え、次郎の名前になる
        var before = await ViewsOfAsync(people, patient.Id);
        await OpenAsync(now, patient.Id);
        var after = await ViewsOfAsync(people, patient.Id);
        Assert.Equal([.. before, people.Jiro.UserId], after);
        Assert.DoesNotContain(people.Jiro.UserId, before);
    }

    /// <summary>その患者の閲覧の記録（患者を開いた記録）の、見た人の利用者ID（起きた順）。</summary>
    private async Task<string[]> ViewsOfAsync(People people, string patientId)
    {
        await using var connection = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand("""
            SELECT coalesce(array_agg(u.login_id ORDER BY a.chain_seq), '{}') FROM audit.audit_entry a
            JOIN access.user_account u ON u.tenant_id = a.tenant_id AND u.id = a.actor_user_id
            WHERE a.tenant_id = @t AND a.chain_kind = 'audit' AND a.action LIKE 'patient.viewed%' AND a.patient_id = @p
            """, connection);
        command.Parameters.AddWithValue("t", people.Tenant.Id);
        command.Parameters.AddWithValue("p", Guid.Parse(patientId));
        return (string[])(await command.ExecuteScalarAsync(Ct))!;
    }

    // ---------- SU-8：同じ利用者なら、前のタブをそのまま使える ----------

    [Theory]
    [InlineData("ログインし直した")]
    [InlineData("ロックして再認証した")]
    [InlineData("別の利用者が入り、本人がまた入った")] // 6節の「A→B→A」
    public async Task SU8_the_same_user_signing_in_again_in_another_tab_leaves_the_first_tab_usable(string how)
    {
        var people = await PeopleAsync();
        var other = await LoggedInAsync(people.Hanako);
        var first = other.OpenTab();
        var session = other.Cookies[AuthApi.SessionCookie];
        if (how == "ロックして再認証した")
        {
            using var locked = await other.PostAsync(AuthApi.Lock);
            Assert.Equal(HttpStatusCode.NoContent, locked.StatusCode);
        }
        else if (how == "別の利用者が入り、本人がまた入った")
        {
            await LogInAsync(other, people.Jiro, Clock);
            await AssertMismatchAsync(await first.PostAsync(AuthApi.Activity), "次郎が入っている間の、花子のタブ");
        }

        await LogInAsync(other, people.Hanako, Clock);
        Assert.NotEqual(session, first.Cookies[AuthApi.SessionCookie]); // セッションは新しい。セッションの ID では照らさない（3.1）

        var patient = await RegisterOkAsync(first, Person(1)); // 書き込み
        await OpenAsync(first, patient.Id); // 読み
        using var activity = await first.PostAsync(AuthApi.Activity);
        Assert.Equal(HttpStatusCode.NoContent, activity.StatusCode);
    }

    // ---------- SU-9：セッションの状態との順番 ----------

    private static readonly (HttpMethod Method, string Path)[] Requests =
    [
        (HttpMethod.Get, $"{Api}/correction-reviews/count"), (HttpMethod.Post, Api), (HttpMethod.Post, AuthApi.Activity), (HttpMethod.Post, AuthApi.Lock), (HttpMethod.Post, AuthApi.ChangePassword),
    ];

    [Theory]
    [InlineData("ロック中")]
    [InlineData("新しいパスワードが要る")]
    public async Task SU9_the_previous_users_tab_is_told_of_the_change_even_when_the_later_user_cannot_use_the_workspace(string state)
    {
        var people = await PeopleAsync();
        var now = await LoggedInAsync(people.Hanako);
        var old = now.OpenTab();
        if (state == "ロック中")
        {
            await LogInAsync(now, people.Jiro, Clock);
            using var locked = await now.PostAsync(AuthApi.Lock);
            Assert.Equal(HttpStatusCode.NoContent, locked.StatusCode);
        }
        else
        {
            var admin = await LoggedInAsync((await CreateStaffAsync(people.Tenant, "test-admin-01", "試験 管理者", Role.Admin)).User);
            using var reset = await admin.PostAsync(AuthApi.AdminResetPassword(people.Jiro.UserId), new { identityVerificationMethod = "窓口で確認（試験）" });
            var code = (string)(await JsonOf(reset))!["resetCode"]!;
            Clock.Advance(TimeSpan.FromSeconds(31));
            using var login = await now.LoginAsync(people.Jiro, Clock.GetUtcNow(), password: code);
            Assert.Equal(HttpStatusCode.Forbidden, login.StatusCode);
        }

        foreach (var (method, path) in Requests)
            await RefusedWithoutTraceAsync(Root.Database, $"{state}の次郎がいる間の {method} {path}", () => old.SendAsync(method, path, method == HttpMethod.Get ? null : new { currentPassword = Password, newPassword = NewOne }));

        // 次郎自身の画面には、いまと同じ答え（ロック中・新しいパスワードが要る間は、業務は 403）
        using var own = await now.GetAsync($"{Api}/correction-reviews/count");
        Assert.Equal("403", await AnswerAsync(own));
    }

    [Theory]
    [InlineData("失効した")]
    [InlineData("ログアウトした")]
    [InlineData("Cookie がない")]
    [Trait("Req", "NFR-012-2")]
    public async Task SU9_without_a_live_session_the_answer_is_a_plain_401_whatever_the_screen_claims(string state)
    {
        var people = await PeopleAsync();
        var (old, now) = await SwitchedAsync(people.Hanako, people.Jiro);
        if (state == "ログアウトした")
        {
            using var logout = await now.PostAsync(AuthApi.Logout);
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        }
        else if (state == "失効した") Clock.Advance(Idle + TimeSpan.FromSeconds(1));

        // 失効の確かめは口ごとに新しい Cookie の写しで行う（最初の 401 が Cookie を消すため）
        Browser Sender(Browser tab) => state == "Cookie がない" ? NewBrowser() : tab.CopyCookies();
        foreach (var (method, path) in Requests)
        {
            foreach (var claims in new[] { new[] { ClaimOf(people.Hanako) }, [ClaimOf(people.Jiro)], [] })
            {
                using var response = await Sender(old).SendAsync(method, path, method == HttpMethod.Get ? null : new { }, claims: claims);
                Assert.True(await AnswerAsync(response) == "401", $"{state}：{method} {path}（申告 {claims.Length}）が {await AnswerAsync(response)}");
            }
        }
    }

    // ---------- SU-10：形の崩れた値、応答とログ ----------

    /// <summary>「花子のセッション」に送る、花子の正しい値に見えるが一致しない値。</summary>
    public static TheoryData<string, string[]> NotQuiteHanako => new()
    {
        { "同じ正しい値が2つ", ["kakuu-01/test-user-01", "kakuu-01/test-user-01"] },
        { "正しい値と、別の利用者", ["kakuu-01/test-user-01", "kakuu-01/test-user-02"] },
        { "別の利用者と、正しい値", ["kakuu-01/test-user-02", "kakuu-01/test-user-01"] },
        { "1つのヘッダーに「,」で2つ", ["kakuu-01/test-user-01,kakuu-01/test-user-01"] },
        { "空", [""] },
        { "「/」なし（利用者ID だけ）", ["test-user-01"] },
        { "「/」なし（つないだだけ）", ["kakuu-01test-user-01"] },
        { "利用者ID がない", ["kakuu-01/"] },
        { "医療機関がない", ["/test-user-01"] },
        { "「/」が2つ", ["kakuu-01/test-user-01/"] },
        { "後ろに続きがある", ["kakuu-01/test-user-010"] },
        { "途中まで", ["kakuu-01/test-user-0"] },
        { "大文字の利用者ID", ["kakuu-01/TEST-USER-01"] },
        { "大文字の医療機関", ["KAKUU-01/test-user-01"] },
        { "「/」を %2F と書いた", ["kakuu-01%2Ftest-user-01"] },
        { "長い値", ["kakuu-01/test-user-01" + new string('a', 4000)] },
        { "長い値（空白の後）", ["kakuu-01/test-user-01 " + new string('a', 4000)] },
    };

    [Theory]
    [MemberData(nameof(NotQuiteHanako))]
    public async Task SU10_a_value_that_is_not_exactly_the_session_user_is_not_a_match(string what, string[] claims)
    {
        var people = await PeopleAsync();
        var tab = await LoggedInAsync(people.Hanako);
        var body = WithId(Person(1));
        string[] accepted = what == "空" ? [MismatchAnswer, RequiredAnswer] : [MismatchAnswer]; // 空はどちらでもよい（クラスの説明）

        var before = await DatabaseStateAsync(Root.Database);
        foreach (var (method, path, content) in new[] { (HttpMethod.Get, $"{Api}/correction-reviews/count", (object?)null), (HttpMethod.Post, Api, body), (HttpMethod.Post, AuthApi.Lock, new { }) })
        {
            using var response = await tab.SendClaimingAsync(method, path, content, claims);
            var answer = await AnswerAsync(response);
            Assert.True(accepted.Contains(answer), $"{what}：{method} {path} が {answer}");
        }

        using (var logout = await tab.SendClaimingAsync(HttpMethod.Post, AuthApi.Logout, new { }, claims))
        {
            // 空のヘッダーのログアウトは「ヘッダーなし」（204 で終える）と読んでもよいので、ここでは見ない
            if (what != "空") await AssertMismatchAsync(logout, $"{what}：ログアウト");
        }

        if (what == "空") return;
        Assert.Empty(ChangedTables(before, await DatabaseStateAsync(Root.Database)));
        await AssertWorkspaceAsync(await tab.GetAsync(AuthApi.Session), people.Hanako);
        Assert.Equal(HttpStatusCode.Created, (await tab.PostAsync(Api, body)).StatusCode); // 裏付け：同じ本文が、正しい申告なら通る
    }

    [Theory]
    [InlineData("前の利用者")]
    [InlineData("知らない値")]
    [InlineData("申告なし")]
    public async Task SU10_neither_the_reply_nor_the_log_shows_the_claimed_value_or_who_is_signed_in_now(string claim)
    {
        const string marker = "kakuu-99/mejirushi-zqx7"; // どの架空データにも現れない値
        var people = await PeopleAsync();
        var (_, now) = await SwitchedAsync(people.Hanako, people.Jiro);
        string[] claims = claim switch { "前の利用者" => [ClaimOf(people.Hanako)], "知らない値" => [marker], _ => [] };
        string[] hidden = [marker, "mejirushi", people.Jiro.UserId, people.Jiro.DisplayName, people.Hanako.UserId, people.Hanako.DisplayName, people.Tenant.Code, people.Tenant.DisplayName];
        const string pattern = "/api/patients/{patientId}";
        var patient = Guid.NewGuid();
        var seen = Logs.Lines.Count;

        using var response = await now.SendClaimingAsync(HttpMethod.Get, pattern.Replace("{patientId}", patient.ToString(), StringComparison.Ordinal), null, claims);
        using var logout = claims.Length == 0 ? null : await now.SendClaimingAsync(HttpMethod.Post, AuthApi.Logout, new { }, claims);

        Assert.Equal(claims.Length == 0 ? RequiredAnswer : MismatchAnswer, await AnswerAsync(response));
        if (logout is not null) await AssertMismatchAsync(logout, "ログアウト");
        foreach (var reply in new[] { response, logout }.OfType<HttpResponseMessage>())
        {
            var raw = await reply.Content.ReadAsStringAsync(Ct) + string.Join(' ', reply.Headers.Concat(reply.Content.Headers).SelectMany(h => h.Value));
            foreach (var word in hidden) IdentifierNoise.AssertDoesNotContainOutsideIds(word, System.Text.RegularExpressions.Regex.Unescape(raw), "断った応答");
        }

        var lines = Logs.Lines.Skip(seen).ToList();
        Assert.NotEmpty(lines);
        foreach (var word in hidden) Assert.DoesNotContain(lines, l => IdentifierNoise.ContainsOutsideIds(l, word));

        // 3.4：断ったことは、口の型（値を入れない）と、セッションの利用者の内部ID の1行で残る（申告がない場合の1行は、設計メモが分けて書いていないので見ない）
        if (claims.Length == 0) return;
        var userId = await InternalIdAsync(people.Jiro);
        var line = Assert.Single(lines, l => l.Contains(pattern, StringComparison.Ordinal) && l.Contains(userId, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(patient.ToString(), line, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<string> InternalIdAsync(TestUser user)
    {
        await using var connection = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand("SELECT id::text FROM access.user_account WHERE tenant_id = @t AND login_id = @l", connection);
        command.Parameters.AddWithValue("t", user.Tenant.Id);
        command.Parameters.AddWithValue("l", user.UserId);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }
}
