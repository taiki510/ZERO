using System.Net;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;

namespace Zero.Api.Tests.Auth;

/// <summary>
/// 別の医療機関の利用者からは届かないこと（REQ-703、NFR-015 の1）と、#104 のレビューから #83 に引き継がれた2点
/// （同時ログインがプールの上限を超えても止まらない、<c>ITenantContext.SetAsync</c> の失敗で「設定済みなのにトランザクションには設定がない」状態を作らない）。
/// </summary>
public sealed class AuthTenantAndPoolTests : AuthTestBase
{
    protected override string? ConnectionStringSuffix => ";Maximum Pool Size=4;Timeout=5";

    private async Task<(TestUser A, TestUser AAdmin, TestUser B, TestUser BAdmin)> TwoClinicsAsync()
    {
        var clinicA = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var clinicB = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        return (
            await CreateUserAsync(clinicA, "test-user-01", "試験 太郎"),
            await CreateUserAsync(clinicA, "test-admin-01", "試験 管理者", isAdmin: true),
            await CreateUserAsync(clinicB, "test-user-11", "架空 ビー二郎"),
            await CreateUserAsync(clinicB, "test-admin-11", "架空 ビー管理者", isAdmin: true));
    }

    [Fact]
    [Trait("Req", "REQ-703-2")]
    public async Task REQ703_2_an_admin_of_clinic_a_resetting_a_user_of_clinic_b_gets_the_same_reply_as_for_a_user_who_does_not_exist()
    {
        var (_, aAdmin, b, _) = await TwoClinicsAsync();
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(aAdmin, Clock.GetUtcNow());
        var body = new { identityVerificationMethod = "窓口で確認" };

        using var other = await browser.PostAsync(AuthApi.AdminResetPassword(b.UserId), body);
        using var nonexistent = await browser.PostAsync(AuthApi.AdminResetPassword("test-nobody-99"), body);

        Assert.Equal(nonexistent.StatusCode, other.StatusCode);
        Assert.True(TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(
            await other.Content.ReadAsStringAsync(Ct), await nonexistent.Content.ReadAsStringAsync(Ct)));
        // Bの利用者のパスワードは変わっていない
        Clock.Advance(TimeSpan.FromSeconds(31));
        using var bStillWorks = await NewBrowser().LoginAsync(b, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, bStillWorks.StatusCode);
    }

    [Theory]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    [Trait("Req", "REQ-703-2")]
    public async Task REQ703_2_an_admin_of_clinic_a_enrolling_or_removing_the_second_factor_of_a_clinic_b_user_gets_the_not_found_reply_and_b_is_unchanged(string method)
    {
        // 登録の応答は新しい秘密の鍵を返すので、届けば別の医療機関の利用者を乗っ取れる（コードレビュー必須3）。
        var (_, aAdmin, b, _) = await TwoClinicsAsync();
        var bBrowser = NewBrowser();
        using var bLogin = await bBrowser.LoginAsync(b, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, bLogin.StatusCode);
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(aAdmin, Clock.GetUtcNow());

        using var other = await browser.SendAsync(new HttpMethod(method), $"{AuthApi.EnrollSecondFactor}/{b.UserId}", method == "PUT" ? AuthApi.EnrollSecondFactorBody : null);
        using var nonexistent = await browser.SendAsync(new HttpMethod(method), $"{AuthApi.EnrollSecondFactor}/test-nobody-99", method == "PUT" ? AuthApi.EnrollSecondFactorBody : null);

        Assert.Equal(HttpStatusCode.NotFound, nonexistent.StatusCode);
        Assert.Equal(nonexistent.StatusCode, other.StatusCode);
        var otherBody = await other.Content.ReadAsStringAsync(Ct);
        Assert.True(TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(otherBody, await nonexistent.Content.ReadAsStringAsync(Ct)));
        Assert.DoesNotContain("otpauth", otherBody, StringComparison.Ordinal);

        // Bの利用者のセッションは続き、元の鍵のコードで新しくログインできる（鍵は変わっていない・消えていない）。
        await AssertWorkspaceAsync(await bBrowser.GetAsync(AuthApi.Session), b);
        Clock.Advance(TimeSpan.FromSeconds(31));
        using var bStillWorks = await NewBrowser().LoginAsync(b, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, bStillWorks.StatusCode);
        Assert.DoesNotContain(await ReadAuthAuditAsync(b.Tenant), r => r.Action.StartsWith("second_factor.", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "NFR-015-1")]
    public async Task NFR015_1_the_audit_log_of_clinic_a_never_holds_records_about_clinic_b_users_and_the_reverse()
    {
        var (a, _, b, _) = await TwoClinicsAsync();
        using var loginA = await NewBrowser().LoginAsync(a, Clock.GetUtcNow());
        using var loginB = await NewBrowser().LoginAsync(b, Clock.GetUtcNow());
        using var failB = await NewBrowser().LoginAsync(b, Clock.GetUtcNow(), password: Wrong);

        var auditA = await ReadAuthAuditAsync(a.Tenant);
        var auditB = await ReadAuthAuditAsync(b.Tenant);

        Assert.DoesNotContain(auditA, r => r.SubjectUserId == b.UserId || r.Body.Contains(b.DisplayName, StringComparison.Ordinal));
        Assert.DoesNotContain(auditB, r => r.SubjectUserId == a.UserId || r.Body.Contains(a.DisplayName, StringComparison.Ordinal));
        Assert.NotEmpty(auditA);
        Assert.NotEmpty(auditB);
    }

    [Fact]
    [Trait("Req", "REQ-703-3")]
    public async Task REQ703_3_the_session_reply_of_a_clinic_a_user_never_contains_clinic_b_data()
    {
        var (a, _, b, _) = await TwoClinicsAsync();
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(a, Clock.GetUtcNow());

        var text = await (await browser.GetAsync(AuthApi.Session)).Content.ReadAsStringAsync(Ct);

        Assert.DoesNotContain(b.DisplayName, text, StringComparison.Ordinal);
        Assert.DoesNotContain(b.Tenant.Id.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(b.Tenant.DisplayName, text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-703-5")]
    public async Task REQ703_5_logging_in_to_clinic_b_with_a_clinic_a_cookie_replaces_the_session_and_does_not_keep_clinic_a()
    {
        // tenant-isolation.md 7.1の11：ログイン済みの利用者がログインの入口を呼んでも 500 にならず、成功すれば Cookie が置き換わる。
        var (a, _, b, _) = await TwoClinicsAsync();
        var browser = NewBrowser();
        using var loginA = await browser.LoginAsync(a, Clock.GetUtcNow());
        var oldCookies = browser.CopyCookies();
        Clock.Advance(TimeSpan.FromSeconds(31));

        using var loginB = await browser.LoginAsync(b, Clock.GetUtcNow());
        using var session = await browser.GetAsync(AuthApi.Session);
        using var oldSession = await oldCookies.GetAsync(AuthApi.Session);

        Assert.Equal(HttpStatusCode.OK, loginB.StatusCode);
        await AssertWorkspaceAsync(session, b);
        Assert.NotEqual(HttpStatusCode.OK, oldSession.StatusCode); // 置き換えられた前のセッションは、サーバー側でも使えない
    }

    [Fact]
    [Trait("Req", "NFR-015-1")]
    public async Task NFR015_1_a_clinic_a_user_id_typed_with_clinic_b_code_and_the_right_password_does_not_log_in()
    {
        var (a, _, _, _) = await TwoClinicsAsync();
        var browser = NewBrowser();
        await browser.VisitAsync();

        using var response = await browser.PostAsync(AuthApi.Login, Browser.LoginBody(a with { Tenant = new TestTenant(Guid.Empty, "kakuu-02", "架空第二クリニック") }, Clock.GetUtcNow()));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ---- #104 から引き継いだ1：同時ログインの数がプールの上限を超えても止まらない ----

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_more_simultaneous_logins_than_the_connection_pool_size_all_finish_without_waiting_on_each_other()
    {
        // 接続のプールの上限は4（ConnectionStringSuffix）。ログインの入口が作業の単位の接続を持ったまま、
        // 医療機関の台帳を引くために2本目を取ると、4つ以上が同時に来た時点で全員が2本目を待って止まる。
        var (a, _, _, _) = await TwoClinicsAsync();
        var now = Clock.GetUtcNow();

        var logins = Enumerable.Range(0, 24).Select(async i =>
        {
            var browser = NewBrowser();
            await browser.VisitAsync();
            using var response = await browser.PostAsync(AuthApi.Login, Browser.LoginBody(a, now, password: i % 2 == 0 ? null : Wrong));
            return response.StatusCode;
        });
        var finished = await Task.WhenAny(Task.WhenAll(logins), Task.Delay(TimeSpan.FromSeconds(30), Ct));

        Assert.True(finished is Task<HttpStatusCode[]>, "同時ログインが30秒以内に終わらない（プールの取り合いで止まっている）");
        var results = await (Task<HttpStatusCode[]>)finished;
        Assert.DoesNotContain(results, r => (int)r >= 500);
    }

    // ---- #104 から引き継いだ2：SetAsync の設定し直しに失敗したら、設定済みのまま残さない ----

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_when_re_applying_the_tenant_to_the_open_transaction_fails_the_context_is_not_left_set()
    {
        var context = new TenantContext();
        context.OnSet(_ => throw new InvalidOperationException("設定し直しに失敗（試験用）"));
        var clinic = new TenantId(Guid.Parse("a0000000-0000-4000-8000-00000000000a"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => context.SetAsync(clinic, Ct));

        // 「設定済みなのにトランザクションには設定がない」状態を作らない：元に戻す（Current が null）か、使えない状態にする（Required が例外）。
        Assert.Throws<InvalidOperationException>(() => context.Required);
    }
}
