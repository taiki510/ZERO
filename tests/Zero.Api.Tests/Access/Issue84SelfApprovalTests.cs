using System.Net;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 誰が承認できるか（#84 の実装B。docs/specs/staff-administration.md 4.4 の表、NFR-009、【PM追記】の1・2）。実装前の受入テスト。
/// 兼務（自分で承認してよい）× ほかの管理者の状態 × 変更の種類の全部の組を、組ごとに新しい医療機関で確かめる。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
public sealed class Issue84SelfApprovalTests : Issue84ApprovalTestBase
{
    /// <summary>ほかの管理者B の状態。</summary>
    private static readonly string[] Others = ["none", "usable", "suspended", "no-factor", "expired-password", "disabled"];

    protected override void ConfigureHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.UseSetting("Zero:LoginProtection:PerSourcePermitLimit", "1000"); // 1つの試験で10の医療機関にログインする
    }

    private sealed record World(TestTenant Tenant, Browser A, TestStaff AStaff, Browser? B, TestStaff? BStaff)
    {
        public Browser UsableB => B ?? throw new InvalidOperationException("ほかの管理者がいない組");

        public TestStaff Other => BStaff ?? throw new InvalidOperationException("ほかの管理者がいない組");
    }

    private async Task<World> WorldAsync(string code, bool dual, string other)
    {
        var (tenant, a, aStaff) = await OneAdminAsync(code);
        Browser? b = null;
        TestStaff? bStaff = null;
        if (other != "none")
        {
            (b, bStaff) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
            if (other == "suspended") await SuspendOkAsync(a, bStaff);
            if (other == "expired-password") a = await ExpireTemporaryPasswordAsync(a, bStaff, aStaff);
            if (other == "disabled") await StaffUsage.DisableByOperatorInDbAsync(Root, bStaff.StaffId);
            if (other == "no-factor")
            {
                using var removed = await RemoveFactorAsync(a, bStaff);
                Assert.True(removed.IsSuccessStatusCode, $"2つ目の要素の解除が {(int)removed.StatusCode}");
            }
        }

        if (dual) await AllowSelfApprovalAsync(tenant);
        return new World(tenant, a, aStaff, b, bStaff);
    }

    /// <summary>この組が作れるか。B を対象にする変更は、数える管理者B がいるときだけ。</summary>
    private static bool Applies(string change, bool dual, string other) => change switch
    {
        "remove-admin" or "disable-admin" => other is "usable" or "suspended" or "no-factor" or "expired-password",
        "allow-dual" => !dual,
        _ => true,
    };

    [Theory]
    [InlineData("grant-admin", true)]
    [InlineData("remove-admin", true)]
    [InlineData("physician-to-self", true)]
    [InlineData("disable-admin", true)]
    [InlineData("return-admin", true)]
    [InlineData("allow-dual", true)]
    [InlineData("add-role", false)]
    [InlineData("physician-to-other", false)]
    [InlineData("nurse-to-self", false)]
    [InlineData("return-nurse", false)]
    [Trait("Req", "SA-12")]
    [Trait("Req", "SA-13")]
    [Trait("Req", "SA-16")]
    [Trait("Req", "NFR-009-1")]
    [Trait("Req", "NFR-009-2")]
    public async Task SA12_every_combination_of_dual_role_other_admins_and_change_has_the_approver_of_the_table(string change, bool guarded)
    {
        var number = 0;
        foreach (var dual in new[] { false, true })
        foreach (var other in Others.Where(o => Applies(change, dual, o)))
        {
            var because = $"{change}、兼務 {dual}、ほかの管理者 {other}";
            var w = await WorldAsync($"kakuu-84{(char)('a' + number++)}", dual, other);
            var target = await TargetAsync(w, change);
            var before = await SnapshotAsync(w, target);
            var counted = other is "usable" or "suspended" or "no-factor" or "expired-password"; // 停止中・2つ目の要素のない・仮のパスワードの期限が切れた管理者も「別の管理者」に数える（SA-13、HZ-804 の決定）
            var immediate = dual && (!guarded || !counted);

            using var response = await SendAsync(w, change, target);

            var a = await UserIdOf(w.AStaff);
            if (immediate)
            {
                Assert.True(response.StatusCode == HttpStatusCode.OK, $"{because}：すぐ適用される 200 のはずが {(int)response.StatusCode}");
                Assert.NotEqual(before, await SnapshotAsync(w, target));
                var decision = Assert.Single(await DecisionsAsync(w.Tenant));
                Assert.True(new DecisionRow(Assert.Single(await RequestsAsync(w.Tenant)).Id, "approved", a, a, "self", null) == decision, $"{because}：自分で承認した決定の行でない");
                Assert.True(("self", (Guid?)decision.RequestId, (Guid?)a) == await LastApprovalAsync(w, change, target), $"{because}：履歴が、自分で承認した申請を指していない");
                continue;
            }

            Assert.True(response.StatusCode == HttpStatusCode.Accepted, $"{because}：承認待ちの 202 のはずが {(int)response.StatusCode}");
            var id = await StaffApproval.AcceptedIdAsync(response);
            Assert.Equal(other == "usable" ? 1 : 0, (int)(await JsonOf(response))!["approversAvailable"]!);
            Assert.True(before == await SnapshotAsync(w, target), $"{because}：承認の前に変わった");
            var denied = await DeniedCountAsync(w.Tenant, ApproveOperation, w.AStaff);
            await AssertApprovalRefusedAsync(w.Tenant, w.A, id, NeedsAnotherAdmin);
            Assert.True(before == await SnapshotAsync(w, target), $"{because}：自分の承認で変わった");
            Assert.Equal(denied + 1, await DeniedCountAsync(w.Tenant, ApproveOperation, w.AStaff));
            if (other != "usable") continue;

            await ApproveOkAsync(w.UsableB, id);
            Assert.NotEqual(before, await SnapshotAsync(w, target));
            var b = await UserIdOf(w.Other);
            Assert.True(("other_admin", (Guid?)id, (Guid?)b) == await LastApprovalAsync(w, change, target), $"{because}：履歴の承認者が B でない");
        }

        Assert.True(number >= 5, "組が足りない");
    }

    private async Task<TestStaff> TargetAsync(World w, string change)
    {
        switch (change)
        {
            case "remove-admin" or "disable-admin":
                return w.Other;
            case "physician-to-self" or "nurse-to-self" or "allow-dual":
                return w.AStaff;
            case "return-admin":
                var admin = await CreateStaffAsync(w.Tenant, "test-admin-09", "架空 退職済", Role.Admin);
                await StaffUsage.DisableByOperatorInDbAsync(Root, admin.StaffId);
                return admin;
            default:
                var nurse = await NurseAsync(w.Tenant);
                if (change == "return-nurse") await DisableOkAsync(w.A, nurse);
                return nurse;
        }
    }

    private async Task<HttpResponseMessage> SendAsync(World w, string change, TestStaff target) => change switch
    {
        "grant-admin" => await PutRolesNowAsync(w.A, target, Role.Nurse, Role.Admin),
        "remove-admin" => await PutRolesNowAsync(w.A, target, Role.Clerk),
        "physician-to-self" => await PutRolesNowAsync(w.A, target, Role.Admin, Role.Physician),
        "nurse-to-self" => await PutRolesNowAsync(w.A, target, Role.Admin, Role.Nurse),
        "add-role" => await PutRolesNowAsync(w.A, target, Role.Nurse, Role.Clerk),
        "physician-to-other" => await PutRolesNowAsync(w.A, target, Role.Physician),
        "disable-admin" => await StaffUsage.SendAsync(w.A, target.StaffId, StaffUsage.Disabled, (await StateAsync(target)).Revision),
        "return-admin" or "return-nurse" => await StaffUsage.SendAsync(w.A, target.StaffId, StaffUsage.Active, (await StateAsync(target)).Revision),
        "allow-dual" => await StaffApproval.PutPolicyAsync(w.A, true, 0),
        _ => throw new ArgumentOutOfRangeException(nameof(change), change, null),
    };

    private async Task<string> SnapshotAsync(World w, TestStaff target)
    {
        var state = await StateAsync(target);
        return $"{await RolesOfAsync(target)} {state.Status}/{state.Revision} {await StaffApproval.PolicyAsync(Root, w.Tenant.Id)}";
    }

    /// <summary>適用された変更の履歴の最後の行の、承認の種類・申請・承認者。</summary>
    private async Task<(string Kind, Guid? Request, Guid? ApprovedBy)> LastApprovalAsync(World w, string change, TestStaff target)
    {
        if (change is "disable-admin" or "return-admin" or "return-nurse")
        {
            var usage = (await ChangesAsync(target))[^1];
            return (usage.ApprovalKind, usage.ChangeRequestId, usage.ApprovedBy);
        }

        if (change == "allow-dual")
        {
            var text = (string)(await StaffUsage.ScalarAsync(Root,
                "SELECT concat_ws('|', approval_kind, change_request_id::text, approved_by::text) FROM access.approval_policy_change WHERE tenant_id = @t ORDER BY revision DESC LIMIT 1", ("t", w.Tenant.Id)))!;
            var parts = text.Split('|');
            return (parts[0], Guid.Parse(parts[1]), Guid.Parse(parts[2]));
        }

        var roles = Assert.Single(await RoleHistoryAsync(target));
        return (roles.ApprovalKind, roles.ChangeRequestId, roles.ApprovedBy);
    }

    // ---- 承認のときに、今の値で決め直す（7.2 の4） ----

    [Fact]
    [Trait("Req", "SA-12")]
    public async Task SA12_whether_the_requester_may_approve_is_decided_by_the_values_at_approval_time()
    {
        // (1) 兼務を許していないときに出した申請。運用者が許した後は、自分で承認できる
        var alone = await WorldAsync("kakuu-84a", dual: false, "none");
        var nurse = await NurseAsync(alone.Tenant);
        var first = await RequestRolesAsync(alone.A, nurse, Role.Nurse, Role.Clerk);
        Assert.False((bool)(await StaffApproval.DetailAsync(alone.A, first))["canApprove"]!);
        await AllowSelfApprovalAsync(alone.Tenant);
        Assert.True((bool)(await StaffApproval.DetailAsync(alone.A, first))["canApprove"]!);
        await ApproveOkAsync(alone.A, first);
        Assert.Equal("self", Assert.Single(await RoleHistoryAsync(nurse)).ApprovalKind);

        // (2) 兼務あり・管理者が1人のときに出した申請でも、承認の前に2人目が増えたら、守る変更は自分で承認できない
        var growing = await WorldAsync("kakuu-84b", dual: false, "none");
        var target = await NurseAsync(growing.Tenant);
        var second = await RequestRolesAsync(growing.A, target, Role.Nurse, Role.Admin);
        await AllowSelfApprovalAsync(growing.Tenant);
        Assert.True((bool)(await StaffApproval.DetailAsync(growing.A, second))["canApprove"]!);
        await CreateStaffAsync(growing.Tenant, "test-admin-02", "架空 管理二", Role.Admin);
        Assert.False((bool)(await StaffApproval.DetailAsync(growing.A, second))["canApprove"]!);
        await AssertApprovalRefusedAsync(growing.Tenant, growing.A, second, NeedsAnotherAdmin);
        Assert.Equal(("nurse", 0), await RolesOfAsync(target));
    }

    // ---- 兼務を許す・やめる ----

    [Fact]
    [Trait("Req", "SA-16")]
    [Trait("Req", "NFR-009-1")]
    public async Task SA16_allowing_the_dual_role_takes_two_admins_and_stopping_it_takes_one()
    {
        var w = await TwoAdminsAsync();
        using (var read = await w.A.GetAsync(StaffApproval.PolicyPath))
        {
            var policy = (await JsonOf(read))!;
            Assert.Equal((HttpStatusCode.OK, false, 0), (read.StatusCode, (bool)policy["selfApproval"]!, (int)policy["revision"]!));
        }

        var id = await RequestSelfApprovalAsync(w.Tenant, w.A);
        Assert.Empty(await StaffApproval.PolicyChangesAsync(Root, w.Tenant.Id));
        await ApproveOkAsync(w.B, id);
        Assert.Equal((true, 1), await StaffApproval.PolicyAsync(Root, w.Tenant.Id));

        using (var stop = await StaffApproval.PutPolicyAsync(w.B, false, 1)) Assert.Equal(HttpStatusCode.OK, stop.StatusCode); // 安全な側へは、すぐ戻せる
        Assert.Equal((false, 2), await StaffApproval.PolicyAsync(Root, w.Tenant.Id));
        Assert.Equal(
            ["false|true|1|user|test-admin-01|test-admin-02|other_admin", "true|false|2|user|test-admin-02|-|not_required"],
            await StaffApproval.PolicyChangesAsync(Root, w.Tenant.Id));
        Assert.Equal(2, await AuditCountAsync(w.Tenant, "approval_policy.changed"));

        // 前の承認は使い回せない。もう一度許すには、もう一度別の管理者の承認が要る
        using (var replay = await StaffApproval.ApproveAsync(w.B, id)) Assert.Equal(HttpStatusCode.OK, replay.StatusCode); // 同じ決定の送り直し。適用は1回だけ
        Assert.Equal((false, 2), await StaffApproval.PolicyAsync(Root, w.Tenant.Id));
        var again = await RequestSelfApprovalAsync(w.Tenant, w.A);
        Assert.NotEqual(id, again);

        // 承認待ちの間に兼務の設定が動いたら、その申請は承認できない（「前」の版が違う）
        await AllowByOperatorAndStopAsync(w);
        await AssertApprovalRefusedAsync(w.Tenant, w.B, again, StaffApproval.Stale);
    }

    /// <summary>承認待ちの間に、兼務の版番号が2つ進んだ形（true → false）を DB に作る。</summary>
    private async Task AllowByOperatorAndStopAsync(Admins w)
    {
        await StaffUsage.ExecAsync(Root,
            """
            WITH changed AS (UPDATE access.approval_policy SET self_approval = false, revision = 4 WHERE tenant_id = @t RETURNING tenant_id)
            INSERT INTO access.approval_policy_change
                (id, tenant_id, self_approval_before, self_approval_after, revision, actor_kind, changed_by, change_request_id, approved_by, approval_kind, reason, changed_at)
            SELECT gen_random_uuid(), tenant_id, before, NOT before, revision, 'operator', NULL, NULL, NULL, 'operator', '試験の準備', now()
            FROM changed, (VALUES (false, 3), (true, 4)) v (before, revision)
            """, ("t", w.Tenant.Id));
        Assert.Equal((false, 4), await StaffApproval.PolicyAsync(Root, w.Tenant.Id));
    }

    // ---- 使える管理者がいなくなる変更（不変条件1） ----

    [Theory]
    [InlineData("none", false)]
    [InlineData("none", true)]
    [InlineData("suspended", true)]
    [InlineData("no-factor", true)]
    [InlineData("expired-password", false)]
    [InlineData("expired-password", true)]
    [InlineData("disabled", true)]
    [Trait("Req", "SA-6")]
    public async Task SA6_the_only_usable_admin_cannot_drop_their_own_role_or_disable_themselves(string other, bool dual)
    {
        var w = await WorldAsync("kakuu-84", dual, other);
        var before = await SnapshotAsync(w, w.AStaff);
        var counts = await RowCountsAsync(w.Tenant);

        using (var demote = await PutRolesNowAsync(w.A, w.AStaff, Role.Physician)) await StaffUsage.AssertProblemAsync(demote, HttpStatusCode.Conflict, LastAdmin);
        using (var disable = await StaffUsage.SendAsync(w.A, w.AStaff.StaffId, StaffUsage.Disabled, (await StateAsync(w.AStaff)).Revision))
            await StaffUsage.AssertProblemAsync(disable, HttpStatusCode.Conflict, LastAdmin);

        Assert.Equal(before, await SnapshotAsync(w, w.AStaff));
        Assert.Equal(counts, await RowCountsAsync(w.Tenant));
        Assert.Equal(1, await StaffUsage.UsableAdminsAsync(Root, w.Tenant.Id, Clock.GetUtcNow()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Req", "SA-6")]
    [Trait("Req", "SA-19")]
    public async Task SA6_an_approval_that_would_leave_no_usable_admin_is_409_last_admin_even_though_the_request_was_allowed(bool disable)
    {
        // 7.2 の5：申請したときには B がいたので受け付けられた。その後に B が無効になると、兼務を許しているので A は自分で承認できる立場になり、
        // 承認の時点で使える管理者を数え直さないと、管理者が0人になる
        var w = await WorldAsync("kakuu-84", dual: true, "usable");
        var leave = disable ? await RequestUsageAsync(w.A, w.AStaff, StaffUsage.Disabled) : await RequestRolesAsync(w.A, w.AStaff, Role.Physician);
        await ApproveOkAsync(w.UsableB, await RequestUsageAsync(w.A, w.Other, StaffUsage.Disabled));
        Assert.Equal(StaffUsage.Disabled, (await StateAsync(w.Other)).Status);
        var before = await SnapshotAsync(w, w.AStaff);
        var counts = await RowCountsAsync(w.Tenant);

        var detail = await StaffApproval.DetailAsync(w.A, leave);
        Assert.Equal((StaffApproval.Pending, "last_admin", false), ((string?)detail["status"], (string?)detail["approveBlockedBy"], (bool)detail["canApprove"]!));
        await AssertApprovalRefusedAsync(w.Tenant, w.A, leave, LastAdmin);

        Assert.Equal(before, await SnapshotAsync(w, w.AStaff));
        Assert.Equal(counts, await RowCountsAsync(w.Tenant));
        Assert.Equal(1, await StaffUsage.UsableAdminsAsync(Root, w.Tenant.Id, Clock.GetUtcNow()));
        Assert.Equal(HttpStatusCode.OK, await SessionStatusAsync(w.A));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Req", "SA-5")]
    [Trait("Req", "SA-6")]
    [Trait("Req", "SA-12")]
    public async Task SA6_SA12_an_admin_can_leave_only_when_another_usable_admin_approves(bool disable)
    {
        var w = await WorldAsync("kakuu-84", dual: true, "usable"); // 兼務を許していても、管理者が2人いる間は自分だけで抜けられない
        var id = disable ? await RequestUsageAsync(w.A, w.AStaff, StaffUsage.Disabled) : await RequestRolesAsync(w.A, w.AStaff, Role.Physician);
        await AssertApprovalRefusedAsync(w.Tenant, w.A, id, NeedsAnotherAdmin);

        await ApproveOkAsync(w.UsableB, id);

        Assert.Equal(1, await StaffUsage.UsableAdminsAsync(Root, w.Tenant.Id));
        Assert.Equal(disable ? HttpStatusCode.Unauthorized : HttpStatusCode.OK, await SessionStatusAsync(w.A));
        Assert.Equal(disable ? StaffUsage.Disabled : StaffUsage.Active, (await StateAsync(w.AStaff)).Status);
        Assert.Equal(disable ? "admin" : "physician", (await RolesOfAsync(w.AStaff)).Roles);
        using var alone = await PutRolesNowAsync(w.UsableB, w.Other, Role.Clerk); // 残った B は、もう抜けられない
        await StaffUsage.AssertProblemAsync(alone, HttpStatusCode.Conflict, LastAdmin);
    }
}
