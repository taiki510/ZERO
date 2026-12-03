using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Patients;

/// <summary>
/// #234：無操作のロックを解いた（ロック中のセッションのままログインした）直後の書き込み・検索が、
/// 偽造リクエスト対策のトークン違いで 400 にならないこと。ロックを解く応答で渡すトークンが、新しいセッションに結びついていることを確かめる。
/// 画面と同じく、ロックを解いた後に GET /api/auth/session を呼び直さず、ロックを解く応答の Set-Cookie だけでトークンを受け取る。
/// </summary>
public sealed class Issue234UnlockRequestTokenTests : PatientsTestBase
{
    private async Task<(Browser Clerk, TestStaff Staff)> LockedClerkAsync()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var staff = await CreateStaffAsync(tenant, "test-user-01", "架空 事務一", Role.Clerk);
        var clerk = NewBrowser();
        using var login = await clerk.LoginAsync(staff.User, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        using var locked = await clerk.PostAsync(AuthApi.Lock);
        Assert.Equal(HttpStatusCode.NoContent, locked.StatusCode);
        return (clerk, staff);
    }

    private async Task UnlockAsync(Browser clerk, TestStaff staff)
    {
        Clock.Advance(TimeSpan.FromSeconds(31)); // 同じワンタイムコードを使い回さない
        using var unlock = await clerk.LoginAsync(staff.User, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, unlock.StatusCode);
    }

    [Fact]
    [Trait("Req", "Issue-234")]
    public async Task Issue234_after_unlocking_activity_register_search_and_change_pass_without_rereading_the_session()
    {
        var (clerk, staff) = await LockedClerkAsync();
        await UnlockAsync(clerk, staff);

        using var activity = await clerk.PostAsync(AuthApi.Activity);
        Assert.Equal(HttpStatusCode.NoContent, activity.StatusCode);

        using var search = await SearchAsync(clerk, new JsonObject { ["nameKanaPrefix"] = "カクウ" });
        Assert.Equal(HttpStatusCode.OK, search.StatusCode);

        var registered = await RegisterOkAsync(clerk, Person(1));

        var opened = await OpenAsync(clerk, registered.Id);
        using var change = await CorrectAsync(clerk, registered.Id, opened, address: "架空県架空市7-7-7");
        Assert.True(change.IsSuccessStatusCode, $"ロックを解いた後の住所の変更が通らない：{(int)change.StatusCode} {await change.Content.ReadAsStringAsync(Ct)}");
    }

    [Fact]
    [Trait("Req", "Issue-234")]
    public async Task Issue234_the_check_is_not_weakened_a_token_from_before_the_unlock_is_still_rejected()
    {
        var (clerk, staff) = await LockedClerkAsync();
        var tokenBeforeUnlock = clerk.Cookies[AuthApi.AntiforgeryCookie];
        await UnlockAsync(clerk, staff);

        // ロックを解く前（前のセッション）のトークンは、新しいセッションでは使えない。
        using var stale = await clerk.SendAsync(HttpMethod.Post, AuthApi.Activity, new { }, antiforgeryToken: tokenBeforeUnlock);
        Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);

        // トークンを付けない書き込みも、これまでどおり断る。
        using var missing = await clerk.SendAsync(HttpMethod.Post, AuthApi.Activity, new { }, withAntiforgery: false);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
    }

    [Fact]
    [Trait("Req", "Issue-234")]
    public async Task Issue234_after_a_failed_unlock_attempt_the_next_correct_attempt_still_passes_the_check()
    {
        var (clerk, staff) = await LockedClerkAsync();
        Clock.Advance(TimeSpan.FromSeconds(31));

        // 誤ったパスワードでロックを解こうとする（前のセッションは終わる）。応答で渡るトークンで、次のログインが通ること。
        using var wrong = await clerk.LoginAsync(staff.User, Clock.GetUtcNow(), password: "Kakuu-Pass-wrong9");
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);

        await UnlockAsync(clerk, staff);
        using var activity = await clerk.PostAsync(AuthApi.Activity);
        Assert.Equal(HttpStatusCode.NoContent, activity.StatusCode);
    }
}
