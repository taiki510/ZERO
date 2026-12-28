using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 職員の一覧（#84 の実装E。docs/specs/staff-administration.md 6.5・10.1節、SA-50・53、NFR-007 の3、NFR-010 の1）。実装前の受入テスト。
/// 一覧は、止める・資格情報を渡す相手を選ぶ場所なので、項目が本人のものか（別の人の値と組になっていないか）と、押す前の予告が実際の結果と合うかを見る。
/// </summary>
[Trait("Issue", "84")]
public sealed class Issue84StaffListTests : Issue84DirectoryTestBase
{
    protected override void ConfigureHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        // 利用者IDごとのログインの回数の制限は、この試験の対象でない。実時間の1分で数え、試験の時計を進めても戻らないので、同じ人を2回ロックさせると先に 429 になる
        builder.UseSetting("Zero:LoginProtection:PerLoginIdPermitLimit", "1000");
    }

    // ---- 項目（SA-50） ----

    [Fact]
    [Trait("Req", "SA-50")]
    [Trait("Req", "NFR-007-3")]
    public async Task SA50_every_member_is_listed_with_their_own_roles_state_and_last_login_even_when_disabled_or_suspended()
    {
        var w = await ClinicAsync();
        var gone = await NurseAsync(w.Tenant, 2);
        var away = await CreateStaffAsync(w.Tenant, "test-clerk-01", "架空 事務一", Role.Clerk, Role.Dietitian);
        await DisableOkAsync(w.A, gone);
        await SuspendOkAsync(w.A, away);
        await ApproveOkAsync(w.B, await RequestRolesAsync(w.A, w.Nurse, Role.Nurse, Role.Clerk));
        Clock.Advance(TimeSpan.FromMinutes(3));
        var doctor = await LoginAgainOkAsync(w.Doctor.User);
        var doctorLoggedInAt = Clock.GetUtcNow();
        Clock.Advance(TimeSpan.FromMinutes(1));

        var list = await ListAsync(w.A);

        Assert.Equal((Clock.GetUtcNow(), w.Tenant.Code, w.Tenant.DisplayName), (list["asOf"]!.GetValue<DateTimeOffset>(), (string?)list["tenantCode"], (string?)list["tenantName"]));
        TestStaff[] everyone = [w.AStaff, w.BStaff, w.CStaff, w.Doctor, w.Nurse, gone, away];
        Assert.Equal(everyone.Select(s => s.User.UserId).Order(StringComparer.Ordinal), list["staff"]!.AsArray().Select(s => (string)s!["userId"]!).Order(StringComparer.Ordinal));
        foreach (var staff in everyone)
        {
            var row = StaffDirectoryApi.Row(list, staff);
            var (usage, roles) = (await StateAsync(staff), await RolesOfAsync(staff));
            Assert.Equal((staff.StaffId, staff.User.DisplayName), (Guid.Parse((string)row["staffId"]!), (string?)row["displayName"]));
            Assert.Equal(roles, (string.Join(',', StaffDirectoryApi.Names(row["roles"])), (int)row["rolesRevision"]!));
            Assert.Equal((usage.Status, usage.Revision), ((string?)row["usageStatus"], (int)row["usageRevision"]!));
            Assert.Equal(staff.StaffId == w.AStaff.StaffId, (bool)row["isMe"]!);
            Assert.True(row["registeredAt"] is not null, "登録した日時がない");
        }

        Assert.Equal(("clerk,nurse", StaffUsage.Disabled, StaffUsage.Suspended),
            ((await RolesOfAsync(w.Nurse)).Roles, (string?)StaffDirectoryApi.Row(list, gone)["usageStatus"], (string?)StaffDirectoryApi.Row(list, away)["usageStatus"])); // 場面が名乗ったとおり
        Assert.Equal(doctorLoggedInAt, StaffDirectoryApi.Row(list, w.Doctor)["lastLoginAt"]!.GetValue<DateTimeOffset>());
        foreach (var never in new[] { w.Nurse, gone, away }) Assert.Null(StaffDirectoryApi.Row(list, never)["lastLoginAt"]);
        Assert.Equal(StaffDirectoryApi.Names(new JsonArray([.. (await PermissionsAsync(doctor)).Select(p => (JsonNode)p)])), StaffDirectoryApi.Names(StaffDirectoryApi.Row(list, w.Doctor)["permissions"]));
    }

    [Fact]
    [Trait("Req", "SA-50")]
    [Trait("Req", "NFR-007-3")]
    public async Task SA50_the_operations_a_person_can_do_follow_the_settings_of_the_clinic()
    {
        const string Register = "patient.register";
        var w = await ClinicAsync();
        var nurse = await LoginAgainOkAsync(w.Nurse.User);
        Assert.DoesNotContain(Register, StaffDirectoryApi.Names((await StaffDirectoryApi.RowAsync(w.A, w.Nurse))["permissions"]));
        using (var refused = await CallAsync(nurse, Register)) Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        using (var set = await PutSettingAsync(w.A, "staff.patient_registration_roles", NurseNames)) Assert.Equal(HttpStatusCode.OK, set.StatusCode);

        using (var allowed = await CallAsync(nurse, Register)) Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Contains(Register, StaffDirectoryApi.Names((await StaffDirectoryApi.RowAsync(w.A, w.Nurse))["permissions"]));
        Assert.DoesNotContain(Register, StaffDirectoryApi.Names((await StaffDirectoryApi.RowAsync(w.A, w.BStaff))["permissions"])); // 管理者は、診療の操作を持たない
    }

    [Fact]
    [Trait("Req", "SA-50")]
    [Trait("Req", "NFR-010-3")]
    public async Task SA50_who_registered_a_person_is_shown_and_is_empty_for_a_person_made_by_the_operator()
    {
        var w = await ClinicAsync();
        Clock.Advance(TimeSpan.FromMinutes(2));
        var newcomer = await RegisterOkAsync(w.Tenant, w.B, NewUser, NewName, Role.Nurse);

        var list = await ListAsync(w.A);

        var row = StaffDirectoryApi.Row(list, newcomer.Staff);
        StaffDirectoryApi.AssertPerson(w.BStaff, row["registeredBy"], "登録した人");
        Assert.Equal(Clock.GetUtcNow(), row["registeredAt"]!.GetValue<DateTimeOffset>());
        StaffDirectoryApi.AssertPerson(null, StaffDirectoryApi.Row(list, w.Doctor)["registeredBy"], "運用者が作った人");
    }

    [Fact]
    [Trait("Req", "SA-50")]
    [Trait("Req", "NFR-010-1")]
    public async Task SA50_a_login_id_that_suggests_sharing_is_marked_and_a_personal_one_is_not()
    {
        var (tenant, admin, _) = await OneAdminAsync();
        string[] shared = ["admin", "reception1", "nurse2026"];
        string[] personal = ["yamada-admin", "nurse1a", "admins"];
        foreach (var id in shared.Concat(personal)) await CreateStaffAsync(tenant, id, "試験 " + id, Role.Clerk);

        var list = await ListAsync(admin);

        foreach (var id in shared) Assert.True((bool)StaffDirectoryApi.Row(list, id)["sharedUserIdSuspected"]!, $"{id} に印がない");
        foreach (var id in personal) Assert.False((bool)StaffDirectoryApi.Row(list, id)["sharedUserIdSuspected"]!, $"{id} に印がある");
    }

    // ---- 資格情報 ----

    [Fact]
    [Trait("Req", "SA-50")]
    public async Task SA50_the_credentials_show_each_step_until_the_first_login_with_who_did_it_and_never_a_secret()
    {
        var w = await ClinicAsync();
        var newcomer = (await RegisterOkAsync(w.Tenant, w.A, NewUser, NewName, Role.Admin)).Staff;

        async Task<JsonObject> CredentialsAsync() => (await StaffDirectoryApi.RowAsync(w.C, newcomer))["credentials"]!.AsObject();
        var none = await CredentialsAsync();
        Assert.Equal((StaffRegistration.NotIssued, false, true, true, true),
            ((string?)none["status"], (bool)none["hasSecondFactor"]!, none["passwordIssued"] is null, none["secondFactorIssued"] is null, none["temporaryUntil"] is null));

        Clock.Advance(TimeSpan.FromMinutes(1));
        var resetAt = Clock.GetUtcNow();
        var user = await ResetOkAsync(w.A, newcomer, newcomer.User);
        var half = await CredentialsAsync();
        Assert.Equal((StaffRegistration.NotIssued, false, true), ((string?)half["status"], (bool)half["hasSecondFactor"]!, half["secondFactorIssued"] is null));
        StaffDirectoryApi.AssertPerson(w.AStaff, half["passwordIssued"]!["by"], "仮のパスワードを出した人");
        Assert.Equal((resetAt, resetAt + TimeSpan.FromHours(24)), (half["passwordIssued"]!["at"]!.GetValue<DateTimeOffset>(), half["temporaryUntil"]!.GetValue<DateTimeOffset>()));

        Clock.Advance(TimeSpan.FromMinutes(1));
        user = await EnrolOkAsync(w.B, newcomer, user);
        var both = await CredentialsAsync();
        Assert.Equal((StaffRegistration.Active, true), ((string?)both["status"], (bool)both["hasSecondFactor"]!));
        StaffDirectoryApi.AssertPerson(w.BStaff, both["secondFactorIssued"]!["by"], "2つ目の要素を登録した人");
        Assert.Equal(Clock.GetUtcNow(), both["secondFactorIssued"]!["at"]!.GetValue<DateTimeOffset>());
        foreach (var path in StaffDirectoryApi.AdminPaths)
        {
            var text = await StaffDirectoryApi.TextAsync(w.C, path);
            Assert.DoesNotContain(user.Password, text, StringComparison.Ordinal);
            Assert.DoesNotContain(await ReadStoredPasswordAsync(user), text, StringComparison.Ordinal);
            Assert.DoesNotContain(Convert.ToBase64String(user.SecondFactorSecret), text, StringComparison.Ordinal);
            Assert.DoesNotContain(Convert.ToHexString(user.SecondFactorSecret), text, StringComparison.OrdinalIgnoreCase);
        }

        await FirstLoginOkAsync(user);
        Assert.Null((await CredentialsAsync())["temporaryUntil"]); // 自分のパスワードに変えた
        using (var removed = await RemoveFactorAsync(w.A, newcomer)) Assert.True(removed.IsSuccessStatusCode);
        Assert.False((bool)(await CredentialsAsync())["hasSecondFactor"]!);
    }

    [Fact]
    [Trait("Req", "SA-50")]
    [Trait("Req", "NFR-010-3")]
    public async Task SA50_credentials_issued_by_the_operator_are_not_shown_under_the_name_of_an_admin_who_issued_earlier_ones()
    {
        var w = await ClinicAsync();
        await ResetOkAsync(w.A, w.BStaff, w.BStaff.User);
        await EnrolOkAsync(w.C, w.BStaff, w.BStaff.User);

        await StaffOperator.RecoverOkAsync(Root, w.BStaff);

        var credentials = (await StaffDirectoryApi.RowAsync(w.A, w.BStaff))["credentials"]!;
        foreach (var part in new[] { "passwordIssued", "secondFactorIssued" })
        {
            Assert.True(credentials[part] is not null, $"{part} がない");
            StaffDirectoryApi.AssertPerson(null, credentials[part]!["by"], part);
            Assert.NotEqual(Clock.GetUtcNow(), credentials[part]!["at"]!.GetValue<DateTimeOffset>()); // 前に管理者が出した時刻でない（コマンドは本物の時計で動く）
        }
    }

    [Fact]
    [Trait("Req", "SA-50")]
    public async Task SA50_a_person_locked_out_by_failures_shows_when_the_lock_ends_and_only_while_it_lasts()
    {
        var w = await ClinicAsync();
        Assert.Null((await StaffDirectoryApi.RowAsync(w.A, w.Doctor))["credentials"]!["lockedUntil"]);
        await LockByFailuresAsync(w.Doctor.User);

        var list = await ListAsync(w.A);

        var until = StaffDirectoryApi.Row(list, w.Doctor)["credentials"]!["lockedUntil"]!.GetValue<DateTimeOffset>();
        Assert.InRange(until, Clock.GetUtcNow() + TimeSpan.FromSeconds(1), Clock.GetUtcNow() + TimeSpan.FromMinutes(30));
        Assert.Null(StaffDirectoryApi.Row(list, w.Nurse)["credentials"]!["lockedUntil"]);
        Clock.Advance(until - Clock.GetUtcNow() + TimeSpan.FromSeconds(1));
        var a = await LoginAgainOkAsync(w.AStaff.User);
        Assert.Null((await StaffDirectoryApi.RowAsync(a, w.Doctor))["credentials"]!["lockedUntil"]);

        await LockByFailuresAsync(w.Doctor.User);
        Assert.NotNull((await StaffDirectoryApi.RowAsync(a, w.Doctor))["credentials"]!["lockedUntil"]);
        using (var unlocked = await UnlockAsync(a, w.Doctor)) Assert.True(unlocked.IsSuccessStatusCode);
        Assert.Null((await StaffDirectoryApi.RowAsync(a, w.Doctor))["credentials"]!["lockedUntil"]);
    }

    // ---- 今ログイン中か（止める相手を取り違えない手がかり） ----

    [Theory]
    [InlineData("active", "active")]
    [InlineData("idle-just-before", "active")]
    [InlineData("idle-passed", "none")]
    [InlineData("locked-screen", "locked")]
    [InlineData("locked-screen-and-idle-passed", "none")]
    [InlineData("older-than-the-longest-session", "none")]
    [InlineData("logged-out", "none")]
    [InlineData("only-choosing-a-new-password", "none")]
    [InlineData("suspended", "none")]
    [InlineData("never-logged-in", "none")]
    [Trait("Req", "SA-50")]
    [Trait("Hazard", "HZ-802")]
    public async Task SA50_a_person_is_shown_as_logged_in_only_while_the_session_could_still_be_used(string situation, string expected)
    {
        var w = await ClinicAsync();
        var (admin, idle) = (w.A, TimeSpan.FromMinutes(10)); // 無操作の時間の既定
        Browser? doctor = null;
        if (situation is not ("never-logged-in" or "only-choosing-a-new-password")) doctor = await LoginAgainOkAsync(w.Doctor.User);
        var lastActivity = Clock.GetUtcNow();
        switch (situation)
        {
            case "idle-just-before":
                Clock.Advance(idle - TimeSpan.FromSeconds(31));
                admin = await LoginAgainOkAsync(w.AStaff.User);
                break;
            case "idle-passed":
                Clock.Advance(idle + TimeSpan.FromSeconds(1));
                admin = await LoginAgainOkAsync(w.AStaff.User);
                break;
            case "locked-screen" or "locked-screen-and-idle-passed":
                (await doctor!.PostAsync(AuthApi.Lock)).Dispose();
                if (situation == "locked-screen") break;
                Clock.Advance(idle + TimeSpan.FromSeconds(1));
                admin = await LoginAgainOkAsync(w.AStaff.User);
                break;
            case "older-than-the-longest-session":
                await SetTenantSettingAsync(w.Tenant, "auth.idle_lock_after", "60");
                for (var minutes = 0; minutes < 12 * 60; minutes += 48)
                {
                    using var working = await doctor!.PostAsync(AuthApi.Activity);
                    Assert.Equal(HttpStatusCode.NoContent, working.StatusCode); // ずっと使い続けている
                    Clock.Advance(TimeSpan.FromMinutes(48));
                }

                admin = await LoginAgainOkAsync(w.AStaff.User);
                break;
            case "logged-out":
                (await doctor!.PostAsync(AuthApi.Logout)).Dispose();
                break;
            case "only-choosing-a-new-password":
                await LoginWithTemporaryPasswordAsync(await ResetOkAsync(w.B, w.Doctor, w.Doctor.User));
                break;
            case "suspended":
                await SuspendOkAsync(w.B, w.Doctor);
                break;
        }

        var session = (await StaffDirectoryApi.RowAsync(admin, w.Doctor))["session"]!;

        Assert.Equal(expected, (string?)session["state"]);
        if (expected != "none") Assert.Equal(lastActivity, session["lastActivityAt"]!.GetValue<DateTimeOffset>()); // 一覧を読んでも、相手の最後の操作は動かない
        Assert.Equal("active", (string?)(await StaffDirectoryApi.RowAsync(admin, w.AStaff))["session"]!["state"]);
    }

    // ---- 申請 ----

    [Theory]
    [InlineData(StaffApproval.Pending)]
    [InlineData(StaffApproval.Approved)]
    [InlineData(StaffApproval.Rejected)]
    [InlineData(StaffApproval.Withdrawn)]
    [InlineData(StaffApproval.Expired)]
    [InlineData(StaffApproval.Stale)]
    [InlineData(StaffApproval.RequesterChanged)]
    [Trait("Req", "SA-50")]
    public async Task SA50_the_last_request_for_roles_shows_its_state_people_and_reason_and_only_a_pending_one_is_listed_as_pending(string status)
    {
        const string RejectReason = "資格の証明を見てから（試験）";
        var w = await ClinicAsync();
        Assert.Null((await StaffDirectoryApi.RowAsync(w.C, w.Nurse))["lastRolesRequest"]);
        var earlier = await RequestRolesAsync(w.B, w.Nurse, Role.Clerk); // 前の申請と取り違えない
        using (var rejected = await StaffApproval.RejectAsync(w.A, earlier, "前の申請の却下（試験）")) Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        Clock.Advance(TimeSpan.FromMinutes(1));
        var requestedAt = Clock.GetUtcNow();
        var id = await RequestRolesAsync(w.A, w.Nurse, Role.Nurse, Role.Physician);
        Clock.Advance(TimeSpan.FromMinutes(1));
        var viewer = w.C;
        switch (status)
        {
            case StaffApproval.Approved:
                await ApproveOkAsync(w.B, id);
                break;
            case StaffApproval.Rejected:
                using (var rejected = await StaffApproval.RejectAsync(w.B, id, RejectReason)) Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
                break;
            case StaffApproval.Withdrawn:
                using (var withdrawn = await StaffApproval.WithdrawAsync(w.A, id)) Assert.Equal(HttpStatusCode.OK, withdrawn.StatusCode);
                break;
            case StaffApproval.Expired:
                Clock.Advance(StaffApproval.Lifetime);
                viewer = await LoginAgainOkAsync(w.CStaff.User);
                break;
            case StaffApproval.Stale:
                // 職種の版だけが進んだ状態。今の API では、承認待ちの申請を残したまま職種が変わる道がない（別の申請は 409 になる）ので、DB で作る
                await StaffUsage.ExecAsync(Root, "UPDATE access.staff SET roles_revision = roles_revision + 1 WHERE id = @s", ("s", w.Nurse.StaffId));
                break;
            case StaffApproval.RequesterChanged:
                await ResetOkAsync(w.B, w.AStaff, w.AStaff.User);
                break;
        }

        var list = await ListAsync(viewer);

        var row = StaffDirectoryApi.Row(list, w.Nurse);
        var last = row["lastRolesRequest"]!;
        Assert.Equal((id, status), (Guid.Parse((string)last["id"]!), (string?)last["status"]));
        Assert.Equal(await StaffApproval.StatusAsync(viewer, id), (string?)last["status"]); // 申請の口と同じ
        Assert.Equal((NurseNames, ["nurse", "physician"]), (StaffDirectoryApi.Names(last["before"]!["roles"]), StaffDirectoryApi.Names(last["after"]!["roles"])), RolesPair);
        Assert.Equal((requestedAt, requestedAt + StaffApproval.Lifetime), (last["requestedAt"]!.GetValue<DateTimeOffset>(), last["expiresAt"]!.GetValue<DateTimeOffset>()));
        StaffDirectoryApi.AssertPerson(w.AStaff, last["requester"], "申請した人");
        var decision = last["decision"];
        if (status is StaffApproval.Approved or StaffApproval.Rejected or StaffApproval.Withdrawn)
        {
            StaffDirectoryApi.AssertPerson(status == StaffApproval.Withdrawn ? w.AStaff : w.BStaff, decision!["decidedBy"], "決めた人");
            Assert.Equal((Clock.GetUtcNow(), status == StaffApproval.Rejected ? RejectReason : null), (decision["decidedAt"]!.GetValue<DateTimeOffset>(), (string?)decision["reason"]));
        }
        else
        {
            Assert.Null(decision);
        }

        var pending = row["pendingChanges"]!.AsArray();
        if (status == StaffApproval.Pending)
        {
            var only = Assert.Single(pending)!;
            Assert.Equal((id, "roles"), (Guid.Parse((string)only["id"]!), (string?)only["kind"]));
            StaffDirectoryApi.AssertPerson(w.AStaff, only["requester"], "承認待ちの申請をした人");
            Assert.Equal((NurseNames, ["nurse", "physician"]), (StaffDirectoryApi.Names(only["before"]!["roles"]), StaffDirectoryApi.Names(only["after"]!["roles"])), RolesPair);
        }
        else
        {
            Assert.Empty(pending);
        }

        Assert.Equal(status == StaffApproval.Pending ? 1 : 0, (int)StaffDirectoryApi.Row(list, w.AStaff)["ownPendingRequests"]!);
        Assert.Null(StaffDirectoryApi.Row(list, w.Doctor)["lastRolesRequest"]); // 別の人の申請を出さない
        Assert.Empty(StaffDirectoryApi.Row(list, w.Doctor)["pendingChanges"]!.AsArray());
    }

    private static readonly IEqualityComparer<(string[], string[])> RolesPair =
        EqualityComparer<(string[], string[])>.Create((x, y) => x.Item1.SequenceEqual(y.Item1) && x.Item2.SequenceEqual(y.Item2), x => x.Item1.Length);

    [Fact]
    [Trait("Req", "SA-50")]
    public async Task SA50_pending_requests_of_every_kind_are_shown_on_their_target_and_counted_for_their_requester()
    {
        var w = await ClinicAsync();
        await DisableOkAsync(w.A, w.Nurse);
        var back = await RequestUsageAsync(w.A, w.Nurse, StaffUsage.Active);
        var disable = await RequestUsageAsync(w.A, w.CStaff, StaffUsage.Disabled);
        var demote = await RequestRolesAsync(w.B, w.CStaff, Role.Nurse);

        var list = await ListAsync(w.B);

        (Guid, string?)[] Of(TestStaff staff) => [.. StaffDirectoryApi.Row(list, staff)["pendingChanges"]!.AsArray().Select(c => (Guid.Parse((string)c!["id"]!), (string?)c["kind"])).OrderBy(x => x.Item2, StringComparer.Ordinal)];
        Assert.Equal([(back, "reactivate")], Of(w.Nurse));
        Assert.Equal([(disable, "disable"), (demote, "roles")], Of(w.CStaff));
        Assert.Equal((StaffUsage.Disabled, StaffUsage.Active),
            ((string?)StaffDirectoryApi.Row(list, w.Nurse)["pendingChanges"]![0]!["before"]!["usageStatus"], (string?)StaffDirectoryApi.Row(list, w.Nurse)["pendingChanges"]![0]!["after"]!["usageStatus"]));
        Assert.Equal((2, 1, 0),
            ((int)StaffDirectoryApi.Row(list, w.AStaff)["ownPendingRequests"]!, (int)StaffDirectoryApi.Row(list, w.BStaff)["ownPendingRequests"]!, (int)StaffDirectoryApi.Row(list, w.CStaff)["ownPendingRequests"]!));
    }

    // ---- 使える管理者・数える管理者（4.2） ----

    [Fact]
    [Trait("Req", "SA-50")]
    public async Task SA50_usable_and_counted_admins_are_told_apart_in_every_state()
    {
        var w = await ClinicAsync();
        async Task<TestStaff> Admin(int n) => await CreateStaffAsync(w.Tenant, $"test-admin-{n:00}", $"架空 管理{n}", Role.Admin);
        var (suspended, withoutFactor, temporary, disabled) = (await Admin(11), await Admin(12), await Admin(13), await Admin(14));
        await SuspendOkAsync(w.A, suspended);
        using (var removed = await RemoveFactorAsync(w.A, withoutFactor)) Assert.True(removed.IsSuccessStatusCode);
        await StaffUsage.DisableByOperatorInDbAsync(Root, disabled.StaffId);
        var notIssued = (await RegisterOkAsync(w.Tenant, w.A, NewUser, NewName, Role.Admin)).Staff;
        await ApproveOkAsync(w.B, Assert.Single(await RequestsAsync(w.Tenant)).Id);
        await ResetOkAsync(w.A, temporary, temporary.User);

        (TestStaff Staff, bool Usable, bool Counted)[] before =
            [(w.AStaff, true, true), (suspended, false, true), (withoutFactor, false, true), (temporary, true, true), (disabled, false, false), (notIssued, false, false), (w.Doctor, false, false)];
        await VerifyAsync(w.A, before);

        Clock.Advance(TimeSpan.FromHours(25)); // 仮のパスワードの期限が切れた
        await VerifyAsync(await LoginAgainOkAsync(w.AStaff.User), [.. before.Select(x => x.Staff == temporary ? (x.Staff, false, true) : x)]);

        async Task VerifyAsync(Browser viewer, IEnumerable<(TestStaff Staff, bool Usable, bool Counted)> expected)
        {
            var list = await ListAsync(viewer);
            foreach (var (staff, usable, counted) in expected)
            {
                var row = StaffDirectoryApi.Row(list, staff);
                Assert.True((usable, counted) == ((bool)row["usableAdmin"]!, (bool)row["countedAdmin"]!), $"{staff.User.UserId}：使える・数えるが {row["usableAdmin"]}・{row["countedAdmin"]}");
            }

            Assert.Equal(await StaffUsage.UsableAdminsAsync(Root, w.Tenant.Id, Clock.GetUtcNow()), list["staff"]!.AsArray().Count(s => (bool)s!["usableAdmin"]!));
        }
    }

    // ---- 押す前の予告と、実際の結果（SA-53） ----

    [Theory]
    [CombinatorialOther]
    [Trait("Req", "SA-53")]
    public async Task SA53_whether_a_change_will_need_another_admin_is_told_in_advance_exactly_as_it_then_happens(string other, bool selfApproval)
    {
        var (tenant, a, aStaff) = await OneAdminAsync();
        var (nurse, clerk) = (await NurseAsync(tenant), await CreateStaffAsync(tenant, "test-clerk-01", "架空 事務一", Role.Clerk));
        var b = other == "none" ? null : await CreateStaffAsync(tenant, "test-admin-02", "架空 管理二", Role.Admin);
        switch (other)
        {
            case "suspended":
                await SuspendOkAsync(a, b!);
                break;
            case "without-second-factor":
                using (var removed = await RemoveFactorAsync(a, b!)) Assert.True(removed.IsSuccessStatusCode);
                break;
            case "temporary-password-expired":
                a = await ExpireTemporaryPasswordAsync(a, b!, aStaff);
                break;
            case "disabled":
                await StaffUsage.DisableByOperatorInDbAsync(Root, b!.StaffId);
                break;
        }

        if (selfApproval) await AllowSelfApprovalAsync(tenant);

        var list = await ListAsync(a);

        // 4.4 の表：兼務なら、守る変更のほかは自分で承認できる。守る変更は、ほかに数える管理者（停止中・鍵なし・期限切れを含む）がいれば別の管理者
        var alone = other is "none" or "disabled";
        Assert.Equal((selfApproval, selfApproval ? "self" : "other_admin", selfApproval && alone ? "self" : "other_admin", other == "usable" ? 1 : 0),
            ((bool)list["selfApproval"]!, (string?)list["approval"]!["normal"], (string?)list["approval"]!["guarded"], (int)list["approversAvailable"]!));
        foreach (var (kind, target, roles) in new[] { ("normal", nurse, new[] { Role.Nurse, Role.Clerk }), ("guarded", clerk, [Role.Clerk, Role.Admin]) })
        {
            using var response = await PutRolesNowAsync(a, target, roles);
            Assert.True(response.StatusCode == ((string?)list["approval"]![kind] == "self" ? HttpStatusCode.OK : HttpStatusCode.Accepted), $"{kind}：予告は {list["approval"]![kind]}、結果は {(int)response.StatusCode}");
            if (response.StatusCode == HttpStatusCode.Accepted) Assert.Equal((int)list["approversAvailable"]!, (int)(await JsonOf(response))!["approversAvailable"]!);
        }
    }

    private sealed class CombinatorialOtherAttribute : Xunit.v3.DataAttribute
    {
        private static readonly string[] Others = ["none", "usable", "suspended", "without-second-factor", "temporary-password-expired", "disabled"];
        private static readonly bool[] Either = [false, true];

        public override ValueTask<IReadOnlyCollection<ITheoryDataRow>> GetData(System.Reflection.MethodInfo testMethod, Xunit.Sdk.DisposalTracker disposalTracker) =>
            new([.. from other in Others from self in Either select new TheoryDataRow(other, self)]);

        public override bool SupportsDiscoveryEnumeration() => true;
    }

    [Theory]
    [InlineData("myself", "self_target", "self_target")]
    [InlineData("untouched", "ok", "ok")]
    [InlineData("password-issued-by-me", "ok", "needs_another_admin")]
    [InlineData("second-factor-enrolled-by-me", "needs_another_admin", "ok")]
    [InlineData("password-issued-by-the-other-admin", "ok", "ok")]
    [InlineData("second-factor-enrolled-by-the-other-admin", "ok", "ok")]
    [InlineData("suspended", "ok", "ok")]
    [InlineData("disabled", "user_disabled", "user_disabled")]
    [InlineData("password-issued-by-me-and-the-other-admin-is-suspended", "ok", "needs_another_admin")]
    [InlineData("password-issued-by-me-and-I-am-the-only-admin", "ok", "ok")]
    [Trait("Req", "SA-53")]
    public async Task SA53_what_can_be_done_to_the_credentials_is_told_in_advance_exactly_as_it_then_happens(string situation, string reset, string enrol)
    {
        foreach (var first in new[] { "resetPassword", "enrolSecondFactor" })
        {
            var tenant = await CreateTenantAsync(first == "resetPassword" ? "kakuu-84" : "kakuu-85", "架空八四医院");
            var (a, aStaff) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
            var target = await CreateStaffAsync(tenant, "test-doctor-01", "架空 医師一", Role.Physician);
            if (!situation.EndsWith("only-admin", StringComparison.Ordinal))
            {
                var (b, bStaff) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
                if (situation == "password-issued-by-the-other-admin") await ResetOkAsync(b, target, target.User);
                if (situation == "second-factor-enrolled-by-the-other-admin") await EnrolOkAsync(b, target, target.User);
                if (situation.EndsWith("admin-is-suspended", StringComparison.Ordinal)) await SuspendOkAsync(a, bStaff);
            }

            if (situation.StartsWith("password-issued-by-me", StringComparison.Ordinal)) await ResetOkAsync(a, target, target.User);
            if (situation == "second-factor-enrolled-by-me") await EnrolOkAsync(a, target, target.User);
            if (situation == "suspended") await SuspendOkAsync(a, target);
            if (situation == "disabled") await DisableOkAsync(a, target);
            if (situation == "myself") target = aStaff;

            var actions = (await StaffDirectoryApi.RowAsync(a, target))["credentialActions"]!;

            Assert.Equal((reset, enrol), ((string?)actions["resetPassword"], (string?)actions["enrolSecondFactor"]));
            using var response = await (first == "resetPassword" ? ResetAsync(a, target) : EnrolAsync(a, target));
            if ((string?)actions[first] == "ok") Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            else await StaffUsage.AssertProblemAsync(response, HttpStatusCode.Conflict, ((string)actions[first]!).Replace('_', '-'));
        }
    }

    [Fact]
    [Trait("Req", "SA-53")]
    public async Task SA53_reading_the_list_changes_nothing_and_leaves_no_refusal_behind()
    {
        // 予告は、操作の判定の関数を書き込まずに呼んで作る。呼んだだけで申請・資格情報・拒否の記録が動かないこと
        var w = await ClinicAsync();
        await RequestRolesAsync(w.A, w.Nurse, Role.Clerk);
        await SuspendOkAsync(w.B, w.Doctor);
        async Task<(string, string, int)> StateOfAllAsync() => (await StaffOperator.SnapshotAsync(Root, w.Tenant.Id), await RowCountsAsync(w.Tenant), (await ReadDeniedRecordsAsync(w.Tenant)).Count);
        var before = await StateOfAllAsync();

        foreach (var path in StaffDirectoryApi.AdminPaths) await StaffDirectoryApi.TextAsync(w.A, path);

        Assert.Equal(before, await StateOfAllAsync());
    }

    // ---- 権限・未認証・ほかの医療機関（SA-9） ----

    [Fact]
    [Trait("Req", "SA-9")]
    [Trait("Req", "SA-50")]
    [Trait("Req", "SA-51")]
    public async Task SA9_only_an_unlocked_admin_can_read_the_lists_and_each_refusal_of_a_member_is_recorded()
    {
        var w = await ClinicAsync();
        foreach (var role in new[] { Role.Physician, Role.Nurse, Role.Dietitian, Role.Clerk })
        {
            var (browser, staff) = await LoggedInAsync(w.Tenant, $"test-{RoleNames.Of(role)}-51", role);
            foreach (var path in StaffDirectoryApi.AdminPaths)
            {
                using var response = await browser.GetAsync(path);
                Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{role} の {path} が {(int)response.StatusCode}");
                Assert.DoesNotContain(w.BStaff.User.UserId, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
            }

            Assert.Equal(StaffDirectoryApi.AdminPaths.Length, await DeniedCountAsync(w.Tenant, ReadOperation, staff));
        }

        (await w.B.PostAsync(AuthApi.Lock)).Dispose();
        foreach (var path in StaffDirectoryApi.AdminPaths)
        {
            using (var anonymous = await NewBrowser().GetAsync(path)) Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            using var locked = await w.B.GetAsync(path);
            StaffUsage.AssertRefused(locked, "ロック中の " + path);
        }
    }

    [Fact]
    [Trait("Req", "SA-9")]
    [Trait("Req", "REQ-703-3")]
    public async Task SA9_nothing_of_another_clinic_appears_even_when_its_people_have_the_same_login_ids()
    {
        var w = await ClinicAsync();
        var otherTenant = await CreateTenantAsync("kakuu-85", "架空八五医院");
        var theirs = new List<TestStaff>();
        foreach (var (id, role) in new[] { ("test-admin-01", Role.Admin), ("test-doctor-01", Role.Physician), ("only.there", Role.Admin) })
            theirs.Add(await CreateStaffAsync(otherTenant, id, "別院 " + role.ToString().ToUpper(CultureInfo.InvariantCulture) + id.Length, role));
        var (b, _) = (NewBrowser(), 0);
        using (var login = await b.LoginAsync(theirs[2].User, Clock.GetUtcNow())) Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var theirRequest = await RequestRolesAsync(b, theirs[1], Role.Nurse);

        foreach (var path in StaffDirectoryApi.AdminPaths)
        {
            var text = await StaffDirectoryApi.TextAsync(w.A, path);
            foreach (var hidden in theirs.SelectMany(s => new[] { s.User.DisplayName, s.StaffId.ToString() }).Concat(["only.there", "架空八五医院", "kakuu-85", theirRequest.ToString()]))
                Assert.False(text.Contains(hidden, StringComparison.Ordinal), $"{path} に別の医療機関の {hidden} が出ている");
        }

        var row = await StaffDirectoryApi.RowAsync(w.A, w.Doctor); // 同じ利用者IDの、別の医療機関の人の申請を出さない
        Assert.Equal((null, 0), (row["lastRolesRequest"], row["pendingChanges"]!.AsArray().Count));
        Assert.Equal(2, (int)(await ListAsync(w.A))["approversAvailable"]!); // 別の医療機関の管理者を、承認できる人に数えない
    }
}
