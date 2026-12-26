using System.Net;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 停止・無効の人がログインできず、有効なセッションも失効すること（#84 の実装A。SA-1・SA-2・SA-3、NFR-007 の2。
/// docs/specs/staff-administration.md 4.1・4.2 の不変条件4・7.3）。実装前の受入テスト。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "84")]
public sealed class Issue84UsageLoginAndSessionTests : Issue84UsageTestBase
{
    private const string Sources = "access.login_source_state";

    protected override void ConfigureHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        SourceIpStartupFilter.Install(builder);
    }

    private static string Ip(int n) => $"192.0.2.{n}"; // TEST-NET-1

    [Theory]
    [InlineData(StaffUsage.Suspended)]
    [InlineData(StaffUsage.Disabled)]
    [Trait("Req", "SA-1")]
    [Trait("Req", "NFR-007-2")]
    public async Task SA1_a_stopped_user_with_the_right_credentials_gets_the_same_401_as_an_unknown_user_and_no_session(string status)
    {
        var (tenant, admin, _) = await OneAdminAsync();
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        await LoginAgainOkAsync(nurse.User); // 止める前は、この資格情報で入れる
        if (status == StaffUsage.Suspended) await SuspendOkAsync(admin, nurse);
        else await DisableOkAsync(admin, nurse);

        var (browser, code, body) = await TryLoginAsync(nurse.User);
        var (_, unknownCode, unknownBody) = await TryLoginAsync(nurse.User with { UserId = "test-nobody-99" });

        Assert.Equal(HttpStatusCode.Unauthorized, code);
        Assert.Equal(unknownCode, code);
        Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(unknownBody, body), "止めた人であることが応答から分かる");
        Assert.False(browser.Cookies.ContainsKey(AuthApi.SessionCookie));
        Assert.Equal(0, await StaffUsage.LiveSessionsAsync(Root, nurse.StaffId));
    }

    [Theory]
    [InlineData(StaffUsage.Suspended)]
    [InlineData(StaffUsage.Disabled)]
    [Trait("Req", "SA-1")]
    public async Task SA1_a_stopped_user_sends_the_same_statements_up_to_the_source_row_lock_as_an_unknown_user(string status)
    {
        // 応答の時間の差で、止めた人だと分からないようにする（設計メモ 7.3、認証メモ 12.7節）。
        var (tenant, admin, _) = await OneAdminAsync();
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        if (status == StaffUsage.Suspended) await SuspendOkAsync(admin, nurse);
        else await DisableOkAsync(admin, nurse);
        var browser = NewBrowser(Ip(70));
        await browser.VisitAsync();

        var unknown = await CommandsUpToSourceLockAsync(browser, nurse.User with { UserId = "test-nobody-99" });
        var stopped = await CommandsUpToSourceLockAsync(browser, nurse.User);

        Assert.True(stopped.Count > 4, "SQL を集められていない：" + string.Join(" | ", stopped));
        Assert.Equal(unknown, stopped);
    }

    [Fact]
    [Trait("Req", "SA-1")]
    public async Task SA1_failed_logins_while_suspended_neither_count_nor_lock_nor_record_whom_they_were_for()
    {
        var (tenant, admin, _) = await OneAdminAsync();
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        await SetTenantSettingAsync(tenant, "auth.lockout_failure_count", "3");
        await SuspendOkAsync(admin, nurse);
        var recordsBefore = (await ReadAuthAuditAsync(tenant)).Count(r => r.SubjectUserId == nurse.User.UserId);

        for (var i = 0; i < 4; i++) // 有効な人なら3回目でロックされる
        {
            Clock.Advance(TimeSpan.FromSeconds(30));
            using var wrong = await NewBrowser(Ip(71)).LoginAsync(nurse.User, Clock.GetUtcNow(), password: Wrong);
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        // 誰あてかは残らない（「利用者がいない」と同じ。設計メモ 7.3）
        var records = await ReadAuthAuditAsync(tenant);
        Assert.Equal(recordsBefore, records.Count(r => r.SubjectUserId == nurse.User.UserId));
        Assert.DoesNotContain(records, r => r.Action == "account.lockout");
        Assert.Contains(records, r => r.Action == "login.failed" && r.SubjectUserId is null); // 試みそのものは残る
        var userId = await StaffUsage.UserIdAsync(Root, nurse.StaffId);
        Assert.Equal(0L, await StaffUsage.ScalarAsync(Root, "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'login.failed' AND (actor_user_id = @u OR target_id::text = @g)",
            ("t", tenant.Id), ("u", userId), ("g", userId.ToString())));
        Assert.Equal(0L, await StaffUsage.ScalarAsync(Root, "SELECT count(*) FROM access.login_source_state WHERE user_id = @u", ("u", userId)));
        Assert.Equal(0, await StaffUsage.ScalarAsync(Root, "SELECT unfamiliar_failure_count FROM access.user_account WHERE id = @u", ("u", userId)));

        // 解除すると、同じ接続元からすぐ入れる（停止中の誤りでロックされていない）
        await ResumeOkAsync(admin, nurse);
        Clock.Advance(TimeSpan.FromSeconds(30));
        using var login = await NewBrowser(Ip(71)).LoginAsync(nurse.User, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Theory]
    [InlineData(StaffUsage.Suspended)]
    [InlineData(StaffUsage.Disabled)]
    [Trait("Req", "SA-2")]
    [Trait("Req", "NFR-007-2")]
    public async Task SA2_every_session_of_the_stopped_user_ends_with_the_reason_and_the_next_request_is_401_while_others_stay(string status)
    {
        var (tenant, admin, _) = await OneAdminAsync();
        var (first, nurse) = await LoggedInAsync(tenant, "test-nurse-01", Role.Nurse);
        var second = await LoginAgainOkAsync(nurse.User);
        var locked = await LoginAgainOkAsync(nurse.User);
        using (var lockIt = await locked.PostAsync(AuthApi.Lock)) Assert.True(lockIt.IsSuccessStatusCode);
        var (other, otherStaff) = await LoggedInAsync(tenant, "test-nurse-02", Role.Nurse);
        var live = await StaffUsage.LiveSessionsAsync(Root, nurse.StaffId);
        Assert.Equal(3, live); // 前のログインで終わらないこと（対照）

        if (status == StaffUsage.Suspended) await SuspendOkAsync(admin, nurse);
        else await DisableOkAsync(admin, nurse);

        foreach (var browser in new[] { first, second, locked })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(browser));
            using var next = await browser.PostAsync(AuthApi.Activity);
            Assert.Equal(HttpStatusCode.Unauthorized, next.StatusCode);
        }

        Assert.Equal(0, await StaffUsage.LiveSessionsAsync(Root, nurse.StaffId));
        Assert.Equal([StaffUsage.EndReason, StaffUsage.EndReason, StaffUsage.EndReason], await StaffUsage.EndReasonsAsync(Root, nurse.StaffId));
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(other));
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(admin));
        Assert.Equal(1, await StaffUsage.LiveSessionsAsync(Root, otherStaff.StaffId));
    }

    [Fact]
    [Trait("Req", "SA-2")]
    public async Task SA2_a_session_left_open_by_mistake_is_still_401_for_a_stopped_user_and_is_ended_by_the_disabling()
    {
        // 二重の守り：セッションを終え損ねても、要求ごとの確かめが利用状態を見て断る（設計メモ 7.3）。
        var (tenant, admin, _) = await OneAdminAsync();
        var (browser, nurse) = await LoggedInAsync(tenant, "test-nurse-01", Role.Nurse);
        await SuspendOkAsync(admin, nurse);
        var userId = await StaffUsage.UserIdAsync(Root, nurse.StaffId);
        Assert.Equal(1, await StaffUsage.ExecAsync(Root, "UPDATE access.session SET ended_at = NULL, end_reason = NULL WHERE user_id = @u", ("u", userId)));

        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(browser));

        await StaffUsage.ExecAsync(Root, "UPDATE access.session SET ended_at = NULL, end_reason = NULL WHERE user_id = @u", ("u", userId)); // 確かめが終えていても、もう一度開けておく
        await DisableOkAsync(admin, nurse);
        Assert.Equal(0, await StaffUsage.LiveSessionsAsync(Root, nurse.StaffId));
        Assert.Equal([StaffUsage.EndReason], await StaffUsage.EndReasonsAsync(Root, nurse.StaffId));
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusAsync(browser));
    }

    [Fact]
    [Trait("Req", "SA-3")]
    public async Task SA3_the_suspension_waits_for_a_login_in_progress_and_then_ends_its_session()
    {
        // 進行中のログインを、利用者の行のロックと、未コミットのセッションで作る（SecondFactorRemovalRaceTests と同じ形）。
        var (tenant, admin, _) = await OneAdminAsync();
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        var revision = (await StateAsync(nurse)).Revision;
        await using var inFlight = await StaffUsage.OpenAdminAsync(Root);
        await using var tx = await inFlight.BeginTransactionAsync(Ct);
        var userId = await StaffUsage.UserIdAsync(Root, nurse.StaffId);
        await IsolationDb.ScalarAsync(inFlight, "SELECT id FROM access.user_account WHERE id = @u FOR NO KEY UPDATE", tx, ("u", userId));
        await IsolationDb.ExecAsync(inFlight, "INSERT INTO access.session (id, tenant_id, user_id, kind, created_at, last_activity_at) VALUES (gen_random_uuid(), @t, @u, 'full', now(), now())", tx, ("t", tenant.Id), ("u", userId));

        var suspension = StaffUsage.SendAsync(admin, nurse.StaffId, StaffUsage.Suspended, revision);
        Assert.True(await WaitUntilBlockedAsync(suspension), "停止が、進行中のログインの行のロックを待たずに終わった");
        await tx.CommitAsync(Ct);
        using var response = await suspension.WaitAsync(TimeSpan.FromSeconds(60), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, await StaffUsage.LiveSessionsAsync(Root, nurse.StaffId));
        Assert.Equal([StaffUsage.EndReason], await StaffUsage.EndReasonsAsync(Root, nurse.StaffId));
    }

    [Fact]
    [Trait("Req", "SA-3")]
    public async Task SA3_a_login_that_waited_for_a_suspension_is_401_and_leaves_no_session()
    {
        // 逆の順：ログインが資格情報を照合した後、停止が先に確定する。ログインは行のロックの後に読み直した状態で断る。
        var (tenant, _, _) = await OneAdminAsync();
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        await using var stopping = await StaffUsage.OpenAdminAsync(Root);
        await using var tx = await stopping.BeginTransactionAsync(Ct);
        Assert.Equal(1, await IsolationDb.ExecAsync(stopping,
            "UPDATE access.user_account u SET usage_status = 'suspended', usage_revision = 1 FROM access.staff s WHERE s.user_id = u.id AND s.id = @s", tx, ("s", nurse.StaffId)));

        var login = NewBrowser().LoginAsync(nurse.User, Clock.GetUtcNow());
        Assert.True(await WaitUntilBlockedAsync(login), "ログインが、停止の行のロックを待たずに終わった");
        await tx.CommitAsync(Ct);
        using var response = await login.WaitAsync(TimeSpan.FromSeconds(60), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, await StaffUsage.LiveSessionsAsync(Root, nurse.StaffId));
    }

    [Fact]
    [Trait("Req", "SA-3")]
    public async Task SA3_logins_racing_with_suspensions_over_http_never_leave_a_live_session()
    {
        // 補助：実際の HTTP で同時に走らせる（どちらが先になるかは決められない。決めた順の確かめは上の2つ）。
        var (tenant, admin, _) = await OneAdminAsync();
        for (var i = 0; i < 8; i++)
        {
            var nurse = await CreateStaffAsync(tenant, $"test-nurse-{i:00}", "架空 看護", Role.Nurse);
            var login = NewBrowser().LoginAsync(nurse.User, Clock.GetUtcNow());
            var suspension = StaffUsage.SendAsync(admin, nurse.StaffId, StaffUsage.Suspended, 0);
            using var loginResponse = await login;
            using var suspensionResponse = await suspension;

            Assert.Equal(HttpStatusCode.OK, suspensionResponse.StatusCode);
            Assert.True(loginResponse.StatusCode is HttpStatusCode.OK or HttpStatusCode.Unauthorized, $"ログインが {(int)loginResponse.StatusCode}");
            Assert.Equal(0, await StaffUsage.LiveSessionsAsync(Root, nurse.StaffId));
            Assert.Equal(StaffUsage.Suspended, (await StateAsync(nurse)).Status);
        }
    }

    /// <summary>この DB の接続のどれかが、ほかの接続のロックを待つまで待つ。その前に要求が終わったら false。</summary>
    private async Task<bool> WaitUntilBlockedAsync(Task request)
    {
        await using var watcher = await StaffUsage.OpenAdminAsync(Root);
        for (var i = 0; i < 1200; i++)
        {
            var blocked = (long)(await IsolationDb.ScalarAsync(watcher, "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND cardinality(pg_blocking_pids(pid)) > 0"))!;
            if (blocked > 0) return true;
            if (request.IsCompleted) return false;
            await Task.Delay(50, Ct);
        }

        return false;
    }

    /// <summary>ログインの要求が、接続元の行のロックまでに DB へ送った文の並び（Issue188LoginSourceCleanupTests と同じ集め方）。</summary>
    private async Task<IReadOnlyList<string>> CommandsUpToSourceLockAsync(Browser browser, TestUser user)
    {
        var database = new NpgsqlConnectionStringBuilder(Root.Database.ConnectionString).Database;
        var commands = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = source => source.Name == "Npgsql",
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                var db = activity.GetTagItem("db.namespace") as string ?? activity.GetTagItem("db.name") as string;
                var text = activity.GetTagItem("db.query.text") as string ?? activity.GetTagItem("db.statement") as string;
                if (db == database && text is not null) commands.Enqueue(text);
            },
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);
        Clock.Advance(TimeSpan.FromSeconds(30));
        using var response = await browser.LoginAsync(user, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var all = commands.ToList();
        var end = all.FindIndex(c => c.Contains(Sources, StringComparison.Ordinal) && (c.Contains("FOR UPDATE", StringComparison.Ordinal) || c.Contains("FOR NO KEY UPDATE", StringComparison.Ordinal)));
        Assert.True(end >= 0, "接続元の行のロックが送られていない：" + string.Join(" | ", all));
        return all.Take(end + 1).ToList();
    }
}
