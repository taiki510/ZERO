using System.Net;
using Npgsql;

namespace Zero.Api.Tests.Auth;

/// <summary>
/// #148（Claude Security F7、リスクA）。2つ目の要素の解除（<c>DELETE /api/auth/second-factor/{userId}</c>）は、利用者の行をロックしてから
/// セッションを一覧する。そうでないと、同じ時に進んでいるログインのまだコミットされていないセッションを取りこぼし、
/// 2つ目の要素は消えたのに最大12時間のセッションが残る（authentication.md 7.5「解除し、その利用者のセッションを終える」に反する）。
/// 実装より先に qa が書いた受入試験。
/// </summary>
public sealed class SecondFactorRemovalRaceTests : AuthTestBase
{
    private async Task<(TestUser User, Browser Admin)> UserAndLoggedInAdminAsync(string userId = "test-user-01")
    {
        var clinic = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var user = await CreateUserAsync(clinic, userId, "試験 太郎");
        var admin = await CreateUserAsync(clinic, "test-admin-01", "試験 管理者", isAdmin: true);
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(admin, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return (user, browser);
    }

    private async Task<NpgsqlConnection> OpenOwnerAsync()
    {
        var connection = new NpgsqlConnection(Root.Database.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        return connection;
    }

    /// <summary>
    /// 試験のDBで、行のロックを待っている接続が現れるまで待つ。現れたら true。それより先に <paramref name="request"/> が終わったら false
    /// （ロックを待たなかった）。待ちの上限は、混んだ CI でも要求が DB に着くのに足りる長さ（60秒）で、上限に届いたら失敗にする。
    /// </summary>
    private async Task<bool> WaitUntilLockWaitingAsync(Task request)
    {
        await using var admin = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            if (request.IsCompleted) return false;
            await using var command = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND pid <> pg_backend_pid()", admin);
            if ((long)(await command.ExecuteScalarAsync(Ct))! > 0) return !request.IsCompleted;
            await Task.Delay(TimeSpan.FromMilliseconds(50), Ct);
        }

        return false;
    }

    private async Task<long> CountLiveSessionsAsync(TestUser user)
    {
        await using var connection = await OpenOwnerAsync();
        await using var tx = await TenantIsolation.IsolationDb.BeginForAsync(connection, user.Tenant.Id.ToString());
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM access.session s JOIN access.user_account u ON u.id = s.user_id WHERE u.login_id = @id AND s.ended_at IS NULL", connection, tx);
        command.Parameters.AddWithValue("id", user.UserId);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    [Trait("Req", "148-1")]
    public async Task AC148_1_removing_the_second_factor_waits_for_a_login_in_progress_and_then_ends_its_session()
    {
        // 決定的な再現：進行中のログインを、利用者の行のロック（FOR UPDATE。LoginAsync と同じ）と未コミットのセッションで作る。
        var (user, admin) = await UserAndLoggedInAdminAsync();
        await using var inFlight = await OpenOwnerAsync();
        await using var tx = await TenantIsolation.IsolationDb.BeginForAsync(inFlight, user.Tenant.Id.ToString());
        Guid userRowId;
        await using (var find = new NpgsqlCommand("SELECT id FROM access.user_account WHERE login_id = @id FOR UPDATE", inFlight, tx))
        {
            find.Parameters.AddWithValue("id", user.UserId);
            userRowId = (Guid)(await find.ExecuteScalarAsync(Ct))!;
        }

        await using (var insert = new NpgsqlCommand(
            "INSERT INTO access.session (id, tenant_id, user_id, kind, created_at, last_activity_at) VALUES (@s, @t, @u, 'full', now(), now())", inFlight, tx))
        {
            insert.Parameters.AddWithValue("s", Guid.NewGuid());
            insert.Parameters.AddWithValue("t", user.Tenant.Id);
            insert.Parameters.AddWithValue("u", userRowId);
            await insert.ExecuteNonQueryAsync(Ct);
        }

        var removal = admin.SendAsync(HttpMethod.Delete, $"{AuthApi.EnrollSecondFactor}/{user.UserId}");

        // 行のロックを待つので、ログインが終わるまでは返らない（ロックしていれば返らない。していなければ、取りこぼして先に返る）。
        // 固定の秒数だけ待つと、混んだ CI で、解除の要求が DB に着くのが遅れたり、コミットが遅れたりして、サーバー側の
        // lock_timeout（5秒）を超え 503 になった（#706）。そこで、解除がロックの待ちに入ったことを DB で確かめてから、すぐにコミットする。
        var waiting = await WaitUntilLockWaitingAsync(removal);
        Assert.True(waiting, "解除が、進行中のログインの行のロックを待たずに終わった（FindAndLockAsync で行をロックしていない）");

        await tx.CommitAsync(Ct);
        using var response = await removal.WaitAsync(TimeSpan.FromSeconds(60), Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(0, await CountLiveSessionsAsync(user));
    }

    [Fact]
    [Trait("Req", "148-2")]
    public async Task AC148_2_logins_racing_with_removing_the_second_factor_never_leave_a_live_session()
    {
        // 実際のHTTPで同時に走らせる（時間の窓が狭いので、利用者を替えて繰り返す）。ログインが先なら解除が終わらせ、
        // 解除が先ならログインは2つ目の要素がなく失敗する。どちらでも、解除の後に生きたセッションは残らない。
        var (first, admin) = await UserAndLoggedInAdminAsync("test-user-00");
        var users = new List<TestUser> { first };
        for (var i = 1; i < 8; i++)
            users.Add(await CreateUserAsync(first.Tenant, $"test-user-{i:00}", "試験 次郎"));

        foreach (var user in users)
        {
            var login = NewBrowser().LoginAsync(user, Clock.GetUtcNow());
            var removal = admin.SendAsync(HttpMethod.Delete, $"{AuthApi.EnrollSecondFactor}/{user.UserId}");
            using var loginResponse = await login;
            using var removalResponse = await removal;

            Assert.Equal(HttpStatusCode.NoContent, removalResponse.StatusCode);
            Assert.Equal(0, await CountLiveSessionsAsync(user));
        }
    }

    [Fact]
    [Trait("Req", "148-fail")]
    public async Task AC148_failure_removing_for_a_user_who_does_not_exist_or_has_no_second_factor_changes_nothing_and_leaves_other_sessions()
    {
        // 失敗・境界の場合：行のロックを足しても、見えない利用者は 404、未登録の利用者は何も変えない。他の利用者のセッションは終わらない。
        var (user, admin) = await UserAndLoggedInAdminAsync();
        var other = await CreateUserAsync(user.Tenant, "test-user-02", "試験 三郎");
        using var otherLogin = await NewBrowser().LoginAsync(other, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, otherLogin.StatusCode);

        using var missing = await admin.SendAsync(HttpMethod.Delete, $"{AuthApi.EnrollSecondFactor}/test-nobody-99");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        using var first = await admin.SendAsync(HttpMethod.Delete, $"{AuthApi.EnrollSecondFactor}/{user.UserId}");
        using var again = await admin.SendAsync(HttpMethod.Delete, $"{AuthApi.EnrollSecondFactor}/{user.UserId}"); // 二重に送る
        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);

        Assert.Equal(1, await CountLiveSessionsAsync(other));
        var removed = (await ReadAuthAuditAsync(user.Tenant)).Count(r => r.Action == "second_factor.remove");
        Assert.Equal(1, removed); // 二度目は未登録なので記録しない
    }
}
