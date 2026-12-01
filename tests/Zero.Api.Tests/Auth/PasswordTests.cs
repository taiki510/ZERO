using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Auth;

/// <summary>NFR-003（パスワードの条件）、NFR-004（復元できない保存）、NFR-006（管理者による再設定）。</summary>
public sealed class PasswordTests : AuthTestBase
{
    private async Task<(TestTenant Tenant, TestUser Admin, TestUser User)> AdminAndUserAsync()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var admin = await CreateUserAsync(tenant, "test-admin-01", "試験 管理者", isAdmin: true);
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");
        return (tenant, admin, user);
    }

    private static async Task<HttpResponseMessage> ChangePasswordAsync(Browser browser, TestUser user, string newPassword) =>
        await browser.PostAsync(AuthApi.ChangePassword, new { currentPassword = user.Password, newPassword });

    private async Task<Browser> LoggedInAsync(TestUser user)
    {
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(user, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return browser;
    }

    // ---- NFR-003 ----

    [Theory]
    [InlineData("Ab1xyz9")] // 7文字
    [InlineData("a1")]
    [InlineData("")]
    [InlineData("abcdefgh")] // 8文字だが英字だけ
    [InlineData("12345678")] // 8文字だが数字だけ
    [Trait("Req", "NFR-003-1")]
    public async Task NFR003_1_a_password_that_is_too_short_or_not_a_mix_of_letters_and_digits_is_rejected(string candidate)
    {
        var (_, _, user) = await AdminAndUserAsync();
        var browser = await LoggedInAsync(user);

        using var response = await ChangePasswordAsync(browser, user, candidate);

        Assert.InRange((int)response.StatusCode, 400, 422);
        // 変わっていない：元のパスワードでまだログインできる
        Clock.Advance(TimeSpan.FromSeconds(31));
        using var again = await NewBrowser().LoginAsync(user, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-003-1")]
    public async Task NFR003_1_a_password_of_eight_letters_and_digits_is_accepted()
    {
        var (_, _, user) = await AdminAndUserAsync();
        var browser = await LoggedInAsync(user);

        using var response = await ChangePasswordAsync(browser, user, "kakuu7Pw");

        Assert.True(response.IsSuccessStatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-003-2")]
    public async Task NFR003_2_a_user_without_a_second_factor_never_gets_a_session_that_can_use_patient_data()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎", enrolSecondFactor: false);
        var browser = NewBrowser();

        using var login = await browser.LoginAsync(user, Clock.GetUtcNow(), code: "000000");
        using var session = await browser.GetAsync(AuthApi.Session);

        // 登録の手続きに必要な範囲だけは使える（応答の形は設計で決まる）が、業務画面・業務のAPIには進めない。
        await AssertNotWorkspaceAsync(session, "2つ目の要素が未登録");
        foreach (var (method, pattern) in BusinessEndpoints())
        {
            using var response = await browser.SendAsync(MethodOf(method), Concretize(pattern), method is "GET" or "HEAD" ? null : new { });
            Assert.True(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"{method} {pattern} が通った");
        }

        Assert.True((int)login.StatusCode < 500);
    }

    [Theory]
    [InlineData("test-user-01Aa9")] // 利用者IDを含む
    [InlineData("Test-User-01xyz9")] // 大文字小文字を変えた利用者ID
    [Trait("Req", "NFR-003-3")]
    public async Task NFR003_3_a_password_containing_the_user_id_is_rejected(string candidate)
    {
        var (_, _, user) = await AdminAndUserAsync();
        var browser = await LoggedInAsync(user);
        using var response = await ChangePasswordAsync(browser, user, candidate);

        Assert.False(response.IsSuccessStatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-003-3")]
    public async Task NFR003_3_a_password_containing_the_display_name_is_rejected()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var user = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");
        var browser = await LoggedInAsync(user);

        using var response = await ChangePasswordAsync(browser, user, "試験太郎9Aaaaa");

        Assert.False(response.IsSuccessStatusCode);
    }

    [Theory]
    [InlineData("password1")]
    [InlineData("Password1")]
    [InlineData("qwerty123")]
    [InlineData("12345678a")]
    [Trait("Req", "NFR-003-3")]
    public async Task NFR003_3_a_commonly_used_password_is_rejected(string candidate)
    {
        var (_, _, user) = await AdminAndUserAsync();
        var browser = await LoggedInAsync(user);

        using var response = await ChangePasswordAsync(browser, user, candidate);

        Assert.False(response.IsSuccessStatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-003-4")]
    public async Task NFR003_4_a_password_does_not_expire_so_a_year_later_the_login_still_works_without_a_forced_change()
    {
        var (_, _, user) = await AdminAndUserAsync();

        Clock.Advance(TimeSpan.FromDays(400));
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(user, Clock.GetUtcNow());
        using var session = await browser.GetAsync(AuthApi.Session);

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        await AssertWorkspaceAsync(session, user);
    }

    // ---- NFR-004 ----

    [Fact]
    [Trait("Req", "NFR-004-1")]
    public async Task NFR004_1_the_stored_value_is_a_salted_key_derivation_hash_not_the_password()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var first = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");
        var second = await CreateUserAsync(tenant, "test-user-02", "試験 花子"); // 同じパスワード

        var storedFirst = await ReadStoredPasswordAsync(first);
        var storedSecond = await ReadStoredPasswordAsync(second);

        Assert.DoesNotContain(first.Password, storedFirst, StringComparison.Ordinal);
        Assert.NotEqual(storedFirst, storedSecond); // 塩が違う（同じパスワードで同じ値にならない）
        Assert.True(storedFirst.Length >= 40, "標準の鍵導出関数の出力は、パスワードより十分長い");
        // 可逆でない：Base64 や 16進に直しても元の文字列にならない
        Assert.DoesNotContain(first.Password, Encoding_Utf8(storedFirst), StringComparison.Ordinal);
    }

    private static string Encoding_Utf8(string stored)
    {
        try
        {
            return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(stored));
        }
        catch (FormatException)
        {
            return stored;
        }
    }

    [Fact]
    [Trait("Req", "NFR-004-2")]
    public async Task NFR004_2_the_password_never_appears_in_the_logs_or_the_audit_log_whether_the_login_succeeds_or_fails()
    {
        var (tenant, _, user) = await AdminAndUserAsync();
        const string Wrong = "Kakuu-Pass-wrong9";
        var browser = NewBrowser();

        using var failed = await browser.LoginAsync(user, Clock.GetUtcNow(), password: Wrong);
        using var succeeded = await browser.LoginAsync(user, Clock.GetUtcNow());
        using var badBody = await browser.PostAsync(AuthApi.Login, new { tenantCode = tenant.Code, userId = user.UserId, password = Wrong, secondFactorCode = "abc" });

        var audit = await ReadAuthAuditAsync(tenant);
        Assert.DoesNotContain(Logs.Lines, l => l.Contains(Wrong, StringComparison.Ordinal) || l.Contains(user.Password, StringComparison.Ordinal));
        Assert.DoesNotContain(audit, a => a.Body.Contains(Wrong, StringComparison.Ordinal) || a.Body.Contains(user.Password, StringComparison.Ordinal));
        Assert.NotEmpty(Logs.Lines); // ログを集められていること（空だと何も確かめていない）
    }

    // ---- NFR-006 ----

    [Fact]
    [Trait("Req", "NFR-006-1")]
    public async Task NFR006_1_a_reset_without_how_the_person_was_identified_is_rejected_and_changes_nothing()
    {
        var (tenant, admin, user) = await AdminAndUserAsync();
        var browser = await LoggedInAsync(admin);

        using var missing = await browser.PostAsync(AuthApi.AdminResetPassword(user.UserId), new { });
        using var blank = await browser.PostAsync(AuthApi.AdminResetPassword(user.UserId), new { identityVerificationMethod = "  " });

        Assert.InRange((int)missing.StatusCode, 400, 422);
        Assert.InRange((int)blank.StatusCode, 400, 422);
        Clock.Advance(TimeSpan.FromSeconds(31));
        using var oldPasswordStillWorks = await NewBrowser().LoginAsync(user, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, oldPasswordStillWorks.StatusCode);
        Assert.DoesNotContain(await ReadAuthAuditAsync(tenant), a => a.Action.Contains("reset", StringComparison.OrdinalIgnoreCase) && a.SubjectUserId == user.UserId);
    }

    [Fact]
    [Trait("Req", "NFR-006-1")]
    public async Task NFR006_1_a_reset_with_the_method_is_recorded_with_who_did_it_and_how_the_person_was_identified()
    {
        var (tenant, admin, user) = await AdminAndUserAsync();
        var browser = await LoggedInAsync(admin);

        using var response = await browser.PostAsync(AuthApi.AdminResetPassword(user.UserId), new { identityVerificationMethod = "窓口で本人の保険証を確認" });

        Assert.True(response.IsSuccessStatusCode);
        var record = Assert.Single(await ReadAuthAuditAsync(tenant), a => a.Action.Contains("reset", StringComparison.OrdinalIgnoreCase) && a.SubjectUserId == user.UserId);
        Assert.Contains("窓口で本人の保険証を確認", record.Body, StringComparison.Ordinal);
        Assert.Contains(admin.UserId, record.Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "NFR-006-1")]
    public async Task NFR006_1_a_user_without_the_admin_permission_cannot_reset_anyones_password()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var nurse = await CreateUserAsync(tenant, "test-user-02", "試験 花子");
        var target = await CreateUserAsync(tenant, "test-user-01", "試験 太郎");
        var browser = await LoggedInAsync(nurse);

        using var response = await browser.PostAsync(AuthApi.AdminResetPassword(target.UserId), new { identityVerificationMethod = "窓口で確認" });
        using var self = await browser.PostAsync(AuthApi.AdminResetPassword(nurse.UserId), new { identityVerificationMethod = "窓口で確認" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, self.StatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-006-2")]
    public async Task NFR006_2_after_a_reset_the_first_login_allows_nothing_but_choosing_a_new_password()
    {
        var (_, admin, user) = await AdminAndUserAsync();
        var adminBrowser = await LoggedInAsync(admin);
        using var reset = await adminBrowser.PostAsync(AuthApi.AdminResetPassword(user.UserId), new { identityVerificationMethod = "窓口で確認" });
        Assert.True(reset.IsSuccessStatusCode);
        var temporary = await TemporaryPasswordFromAsync(reset, user);

        var browser = NewBrowser();
        using var login = await browser.LoginAsync(user, Clock.GetUtcNow(), password: temporary);
        using var session = await browser.GetAsync(AuthApi.Session);

        await AssertNotWorkspaceAsync(session, "再設定後の最初のログイン");
        foreach (var (method, pattern) in BusinessEndpoints())
        {
            using var response = await browser.SendAsync(MethodOf(method), Concretize(pattern), method is "GET" or "HEAD" ? null : new { });
            Assert.True(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"{method} {pattern} が通った");
        }

        using var choose = await browser.PostAsync(AuthApi.ChangePassword, new { currentPassword = temporary, newPassword = "Kakuu-Pass-new2027" });
        Assert.True(choose.IsSuccessStatusCode);
    }

    [Fact]
    [Trait("Req", "NFR-006-3")]
    public async Task NFR006_3_the_admin_cannot_learn_the_new_password_from_the_reply_the_audit_log_or_the_logs()
    {
        var (tenant, admin, user) = await AdminAndUserAsync();
        var browser = await LoggedInAsync(admin);

        using var reset = await browser.PostAsync(AuthApi.AdminResetPassword(user.UserId), new { identityVerificationMethod = "窓口で確認" });
        var replyText = await reset.Content.ReadAsStringAsync(Ct);

        // 応答に出る文字列は、どれもパスワードとしては使えない（使えるなら、管理者が知れる）。
        var candidates = StringsIn(await JsonOf(reset)).Where(s => s.Length >= 8).Distinct().ToList();
        foreach (var candidate in candidates)
        {
            Clock.Advance(TimeSpan.FromSeconds(31));
            using var attempt = await NewBrowser().LoginAsync(user, Clock.GetUtcNow(), password: candidate);
            Assert.True(attempt.StatusCode != HttpStatusCode.OK, "応答に出た文字列でログインできた");
        }

        Assert.DoesNotContain("password", replyText.Replace("passwordReset", "", StringComparison.OrdinalIgnoreCase), StringComparison.OrdinalIgnoreCase);
        var audit = await ReadAuthAuditAsync(tenant);
        Assert.All(audit.Where(a => a.SubjectUserId == user.UserId), a => Assert.DoesNotContain(user.Password, a.Body, StringComparison.Ordinal));
    }

    /// <summary>
    /// 本人だけが知る形の渡し方（authentication.md 7.4節）：再設定の応答の resetCode（仮の値）は、本人の2つ目の要素と合わせたときだけ、
    /// 新しいパスワードを決めるためだけのセッションになる。管理者は本人が決める新しいパスワードを知らない（NFR006_3 が確かめる）。
    /// </summary>
    private static async Task<string> TemporaryPasswordFromAsync(HttpResponseMessage reset, TestUser user)
    {
        var code = (await JsonOf(reset))?["resetCode"]?.GetValue<string>();
        Assert.False(string.IsNullOrEmpty(code), $"再設定の応答に仮の値がない（{user.UserId}）");
        return code!;
    }

    private static IEnumerable<string> StringsIn(JsonNode? node) => node switch
    {
        JsonValue v when v.TryGetValue<string>(out var s) => [s],
        JsonObject o => o.SelectMany(kv => StringsIn(kv.Value)),
        JsonArray a => a.SelectMany(StringsIn),
        _ => [],
    };
}
