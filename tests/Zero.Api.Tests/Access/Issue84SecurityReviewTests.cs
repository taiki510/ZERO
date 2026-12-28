using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.Records;
using Zero.Api.Tests.TenantIsolation;
using Zero.Kernel.Settings;
using Zero.Modules.Access;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 今の安全設定と、前回確かめた時点との差、「確かめた」の記録（#84 の実装F。docs/specs/staff-administration.md 6.5・11.2、SA-61・SA-9、NFR-013 の2）。実装前の受入テスト。
/// 「変更の記録がない差」は <see cref="Issue84SecurityReviewIntegrityTests"/> で見る。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
[Trait("Req", "SA-61")]
[Trait("Req", "NFR-013-2")]
public sealed class Issue84SecurityReviewTests : Issue84SecuritySettingsTestBase
{
    private const string AuditSetting = Audit.AuditApi.AccessReasonRequiredSetting;
    private const string BillingSetting = "billing_link.terminal_busy_resend_interval";

    /// <summary>試験だけのモジュールが持つ設定。コードが変わって、設定が増えた・使われなくなった・値を読めなくなった場面を作る。</summary>
    private readonly SwitchableListing _extra = new();

    private sealed class SwitchableListing : ITenantSettingListing
    {
        public const string Key = "zz_test.kept_days";

        public (int Value, string Source, long Revision)? Current { get; set; }

        public Task<IReadOnlyList<TenantSettingListItem>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<TenantSettingListItem>>(
            Current is { } now ? [new TenantSettingListItem(Key, "operation", "integer", 1, 99, "day", Json("7"), Json(Invariant(now.Value)), now.Source, now.Revision)] : []);
    }

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.ConfigureServices(services => services.AddSingleton<ITenantSettingListing>(_extra));
    }

    private static void AssertChangedBy(JsonObject entry, TestStaff requested, TestStaff? approved, string reason, DateTimeOffset at)
    {
        var change = Assert.Single(entry["changes"]!.AsArray())!;
        StaffDirectoryApi.AssertPerson(requested, change["requestedBy"], "申請した人");
        StaffDirectoryApi.AssertPerson(approved, change["approvedBy"], "承認した人");
        Assert.Equal((reason, at), ((string?)change["reason"], change["at"]!.GetValue<DateTimeOffset>()));
    }

    // ---- 前回なし・変更なし ----

    [Fact]
    public async Task SA61_before_the_first_confirmation_everything_is_shown_as_the_current_value_and_after_it_nothing_differs()
    {
        var w = await ClinicAsync();
        var first = await SecurityReview.DiffAsync(w.A);

        Assert.True(first.ContainsKey("previous") && first["previous"] is null, "一度も確かめていないのに、前回がある（または項目がない）");
        foreach (var never in new[] { Difference.Changed, Difference.Removed, Difference.Physician }) Assert.Empty(SecurityReview.Of(first, never)); // 比べる前回がないのに「変わった」と言わない
        SecurityReview.AssertNothingUnrecorded(first);
        Assert.Equal(("5", "30", "10", "[]"), (SecurityReview.CurrentSetting(first, SecuritySettings.LockoutCount), SecurityReview.CurrentSetting(first, SecuritySettings.LockoutDuration),
            SecurityReview.CurrentSetting(first, SecuritySettings.IdleLock), SecurityReview.CurrentSetting(first, SecuritySettings.Registration)));
        using (var response = await w.A.GetAsync("/api/settings"))
            foreach (var item in (await JsonOf(response))!.AsArray()) Assert.Equal(item!["value"]?.ToJsonString() ?? "null", SecurityReview.CurrentSetting(first, (string)item["key"]!)); // 設定の一覧にあるものは、全部出る
        foreach (var (staff, roles) in new[] { (w.AStaff, "admin"), (w.BStaff, "admin"), (w.CStaff, "admin"), (w.Doctor, "physician"), (w.Nurse, "nurse") })
        {
            var entry = Assert.Single(SecurityReview.Entries(first).Concat(SecurityReview.Unchanged(first)), e => (string?)e["staff"]?["userId"] == staff.User.UserId);
            StaffDirectoryApi.AssertPerson(staff, entry["staff"], "職員");
            Assert.Equal((roles, "active"), (SecurityReview.Roles(entry["after"]), (string?)entry["after"]!["usageStatus"]));
        }

        Clock.Advance(TimeSpan.FromMinutes(2));
        var confirmedAt = Clock.GetUtcNow();
        await SecurityReview.ConfirmOkAsync(w.A);
        Clock.Advance(TimeSpan.FromMinutes(2));

        var next = await SecurityReview.DiffAsync(w.B); // 別の管理者が読んでも同じ
        Assert.Empty(SecurityReview.Entries(next));
        Assert.Equal(SecurityReview.HashOf(first), SecurityReview.HashOf(next));
        Assert.Equal((confirmedAt, Clock.GetUtcNow()), (next["previous"]!["reviewedAt"]!.GetValue<DateTimeOffset>(), next["asOf"]!.GetValue<DateTimeOffset>()));
        StaffDirectoryApi.AssertPerson(w.AStaff, next["previous"]!["reviewedBy"], "確かめた人");
        foreach (var key in new[] { SecuritySettings.LockoutCount, SecuritySettings.Registration, AuditSetting, BillingSetting })
            Assert.Contains(SecurityReview.Unchanged(next), e => (string?)e["settingKey"] == key); // 変わっていない設定も、今の値を開いて見られる
    }

    [Fact]
    public async Task SA61_the_kept_copy_and_the_audit_name_people_only_by_id()
    {
        var w = await ClinicAsync();
        await SecuritySettings.PutOkAsync(w.A, SecuritySettings.LockoutCount, 3);
        var diff = await SecurityReview.ConfirmOkAsync(w.A);

        var id = (Guid)(await StaffUsage.ScalarAsync(Root, "SELECT id FROM access.security_review WHERE tenant_id = @t", ("t", w.Tenant.Id)))!;
        Assert.Equal(1, await AuditRowsAsync(w.Tenant, SecuritySettings.Reviewed, await UserIdOf(w.AStaff), id));
        Assert.Equal("security_review", await AuditTargetTypeAsync(w.Tenant, SecuritySettings.Reviewed, id.ToString()));
        Assert.Equal(await UserIdOf(w.AStaff), await StaffUsage.ScalarAsync(Root, "SELECT reviewed_by FROM access.security_review WHERE id = @i", ("i", id)));
        Assert.Equal(true, await StaffUsage.ScalarAsync(Root, "SELECT btrim(app_version) <> '' FROM access.security_review WHERE id = @i", ("i", id)));

        var kept = (string)(await StaffUsage.ScalarAsync(Root, "SELECT to_jsonb(r)::text FROM access.security_review r WHERE id = @i", ("i", id)))!;
        var audited = (string)(await StaffUsage.ScalarAsync(Root, "SELECT to_jsonb(a)::text FROM audit.audit_entry a WHERE target_id = @i", ("i", id)))!;
        foreach (var staff in new[] { w.AStaff, w.BStaff, w.CStaff, w.Doctor, w.Nurse })
        {
            Assert.Contains(staff.StaffId.ToString(), kept, StringComparison.OrdinalIgnoreCase); // 対照：だれの分かは、職員の ID で残っている
            foreach (var hidden in new[] { staff.User.UserId, staff.User.DisplayName })
            {
                Assert.DoesNotContain(hidden, kept, StringComparison.Ordinal);
                Assert.DoesNotContain(hidden, audited, StringComparison.Ordinal);
            }
        }

        Assert.DoesNotContain(SecuritySettings.ReasonMark, kept, StringComparison.Ordinal);
        Assert.Contains(SecuritySettings.LockoutCount, kept, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(SecurityReview.HashOf(diff)));
    }

    // ---- 差の種類ごと ----

    [Fact]
    public async Task SA61_a_changed_setting_shows_the_values_and_who_asked_who_approved_when_and_why()
    {
        var w = await ClinicAsync();
        await SecuritySettings.PutOkAsync(w.A, SecuritySettings.LockoutCount, 3);
        await SecurityReview.ConfirmOkAsync(w.C);
        Clock.Advance(TimeSpan.FromMinutes(1));

        var authAt = Clock.GetUtcNow();
        await SecuritySettings.PutOkAsync(w.B, SecuritySettings.LockoutCount, 10, "ロックが多いため（試験）");
        var request = await RequestSettingAsync(w.Tenant, w.A, SecuritySettings.Registration, "nurse");
        Clock.Advance(TimeSpan.FromMinutes(1));
        var approvedAt = Clock.GetUtcNow();
        await ApproveOkAsync(w.B, request);
        await SecuritySettings.PutOkAsync(w.A, AuditSetting, true);
        await SecuritySettings.PutOkAsync(w.A, BillingSetting, 600);

        var diff = await SecurityReview.DiffAsync(w.C);

        SecurityReview.AssertNothingUnrecorded(diff);
        var auth = SecurityReview.Only(diff, Difference.Changed, SecuritySettings.LockoutCount);
        Assert.Equal(("3", "10"), (SecurityReview.Value(auth["before"]), SecurityReview.Value(auth["after"])));
        AssertChangedBy(auth, w.BStaff, null, "ロックが多いため（試験）", authAt); // 前回より前の変更（A の3回）は、その間の変更に入らない
        var permission = SecurityReview.Only(diff, Difference.Changed, SecuritySettings.Registration);
        Assert.Equal(("[]", "[\"nurse\"]"), (SecurityReview.Value(permission["before"]), SecurityReview.Value(permission["after"])));
        AssertChangedBy(permission, w.AStaff, w.BStaff, SecuritySettings.Reason, approvedAt); // 申請した人と承認した人を分ける
        foreach (var (key, before, after) in new[] { (AuditSetting, "false", "true"), (BillingSetting, "120", "600") }) // ほかのモジュールの設定は、値の差だけ
        {
            var other = SecurityReview.Only(diff, Difference.Changed, key);
            Assert.Equal((before, after), (SecurityReview.Value(other["before"]), SecurityReview.Value(other["after"])));
        }

        Assert.Equal(4, SecurityReview.Entries(diff).Count);
        Assert.DoesNotContain(SecurityReview.Unchanged(diff), e => (string?)e["settingKey"] == SecuritySettings.LockoutCount);
        await SecurityReview.ConfirmOkAsync(w.C);
        Assert.Empty(SecurityReview.Entries(await SecurityReview.DiffAsync(w.A)));
    }

    [Fact]
    public async Task SA61_a_setting_that_was_loosened_and_put_back_is_still_shown_with_both_changes()
    {
        var w = await TwoAdminsAsync();
        await SecuritySettings.PutOkAsync(w.A, SecuritySettings.LockoutCount, 3);
        await SecurityReview.ConfirmOkAsync(w.A);
        await SecuritySettings.PutOkAsync(w.B, SecuritySettings.LockoutCount, 10);
        Clock.Advance(TimeSpan.FromMinutes(1));
        await SecuritySettings.PutOkAsync(w.B, SecuritySettings.LockoutCount, 3);

        var entry = SecurityReview.Only(await SecurityReview.DiffAsync(w.A), Difference.Changed, SecuritySettings.LockoutCount); // 版番号の差も差（11.2）

        Assert.Equal(("3", "3", 2), (SecurityReview.Value(entry["before"]), SecurityReview.Value(entry["after"]), entry["changes"]!.AsArray().Count));
    }

    [Fact]
    public async Task SA61_changes_to_people_show_the_person_and_giving_or_taking_the_physician_role_is_always_set_apart()
    {
        var w = await ClinicAsync();
        var (second, third) = (await NurseAsync(w.Tenant, 2), await NurseAsync(w.Tenant, 3));
        var retired = await CreateStaffAsync(w.Tenant, "test-doctor-02", "架空 医師二", Role.Physician);
        await SecurityReview.ConfirmOkAsync(w.C);
        Clock.Advance(TimeSpan.FromMinutes(1));
        var at = Clock.GetUtcNow();

        await ApproveOkAsync(w.B, await RequestRolesAsync(w.A, w.Nurse, Role.Nurse, Role.Clerk)); // ほかの職種
        await ApproveOkAsync(w.B, await RequestRolesAsync(w.A, second, Role.Nurse, Role.Physician)); // 医師を付ける
        await ApproveOkAsync(w.B, await RequestRolesAsync(w.A, w.Doctor, Role.Clerk)); // 医師を外す
        await StaffUsage.DisableOkAsync(Root, w.A, retired.StaffId); // 医師を無効にする
        await SuspendOkAsync(w.A, third);
        var newcomer = (await RegisterOkAsync(w.Tenant, w.A, NewUser, NewName, Role.Nurse)).Staff;

        var diff = await SecurityReview.DiffAsync(w.C);

        SecurityReview.AssertNothingUnrecorded(diff);
        var roles = SecurityReview.Only(diff, Difference.Changed, w.Nurse);
        StaffDirectoryApi.AssertPerson(w.Nurse, roles["staff"], "職種の変わった人");
        Assert.Equal(("nurse", "clerk,nurse"), (SecurityReview.Roles(roles["before"]), SecurityReview.Roles(roles["after"])));
        AssertChangedBy(roles, w.AStaff, w.BStaff, StaffApproval.Reason, at);
        var given = SecurityReview.Only(diff, Difference.Physician, second);
        Assert.Equal(("nurse", "nurse,physician"), (SecurityReview.Roles(given["before"]), SecurityReview.Roles(given["after"])));
        AssertChangedBy(given, w.AStaff, w.BStaff, StaffApproval.Reason, at);
        var taken = SecurityReview.Only(diff, Difference.Physician, w.Doctor);
        Assert.Equal(("physician", "clerk"), (SecurityReview.Roles(taken["before"]), SecurityReview.Roles(taken["after"])));
        var stopped = SecurityReview.Only(diff, Difference.Physician, retired); // 医師を無効にした・戻したも、ここに入れる（20.11節）
        Assert.Equal(("active", "disabled"), ((string?)stopped["before"]!["usageStatus"], (string?)stopped["after"]!["usageStatus"]));
        var suspended = SecurityReview.Only(diff, Difference.Changed, third);
        Assert.Equal(("active", "suspended"), ((string?)suspended["before"]!["usageStatus"], (string?)suspended["after"]!["usageStatus"]));
        AssertChangedBy(suspended, w.AStaff, null, StaffUsage.Reason, at);
        var added = SecurityReview.Only(diff, Difference.Added, newcomer);
        Assert.True(added["before"] is null, "増えた人に、前の値がある");
        foreach (var untouched in new[] { w.AStaff, w.BStaff, w.CStaff }) Assert.False(SecurityReview.Has(diff, untouched));

        await SecurityReview.ConfirmOkAsync(w.C);
        Assert.Empty(SecurityReview.Entries(await SecurityReview.DiffAsync(w.C)));
    }

    [Fact]
    public async Task SA61_self_approval_is_shown_even_after_it_was_confirmed_for_as_long_as_it_is_allowed()
    {
        var w = await TwoAdminsAsync();
        Assert.Empty(SecurityReview.Of(await SecurityReview.DiffAsync(w.A), Difference.SelfApproval));
        await ApproveOkAsync(w.B, await RequestSelfApprovalAsync(w.Tenant, w.A));
        for (var i = 0; i < 2; i++)
        {
            var entry = Assert.Single(SecurityReview.Of(await SecurityReview.ConfirmOkAsync(w.A), Difference.SelfApproval));
            Assert.True((bool)entry["after"]!["selfApproval"]!);
        }

        SecurityReview.AssertNothingUnrecorded(await SecurityReview.DiffAsync(w.A));
        using (var stop = await StaffApproval.PutPolicyAsync(w.A, false, 1)) Assert.Equal(HttpStatusCode.OK, stop.StatusCode);
        var stopped = await SecurityReview.ConfirmOkAsync(w.A);
        Assert.Contains(SecurityReview.Entries(stopped), e => (bool?)e["before"]?["selfApproval"] == true && (bool?)e["after"]?["selfApproval"] == false); // やめたことも、1度は差に出る
        Assert.Empty(SecurityReview.Entries(await SecurityReview.DiffAsync(w.A)));
    }

    [Fact]
    public async Task SA61_settings_that_appear_disappear_or_cannot_be_read_are_shown_apart_and_an_unreadable_one_stays_after_the_confirmation()
    {
        var w = await TwoAdminsAsync();
        await SecurityReview.ConfirmOkAsync(w.A);

        _extra.Current = (7, "default", 0);
        Assert.Equal("7", SecurityReview.Value(SecurityReview.Only(await SecurityReview.ConfirmOkAsync(w.A), Difference.Added, SwitchableListing.Key)["after"]));

        _extra.Current = (7, "failSafe", 1); // 保存された値を読めず、決まった値に倒した
        for (var i = 0; i < 2; i++)
        {
            var invalid = SecurityReview.Entries(await SecurityReview.ConfirmOkAsync(w.A))[0]; // いちばん上
            Assert.Equal((Difference.Invalid, SwitchableListing.Key), (SecurityReview.CategoryOf(invalid), (string?)invalid["settingKey"]));
        }

        _extra.Current = null;
        var removed = SecurityReview.Only(await SecurityReview.DiffAsync(w.A), Difference.Removed, SwitchableListing.Key);
        Assert.Equal(("7", true), (SecurityReview.Value(removed["before"]), removed["after"] is null));
        await SecurityReview.ConfirmOkAsync(w.A);
        Assert.Empty(SecurityReview.Entries(await SecurityReview.DiffAsync(w.A)));

        await WritePermissionSettingDirectAsync(w.Tenant, SecuritySettings.Registration, "[\"nobody\"]"); // Access の設定でも同じ
        SecurityReview.Only(await SecurityReview.DiffAsync(w.A), Difference.Invalid, SecuritySettings.Registration);
    }

    [Fact]
    [Trait("Req", "NFR-013-2")]
    public async Task SA61_the_ranges_of_the_preinterview_measurements_are_part_of_what_is_confirmed()
    {
        var w = await TwoAdminsAsync();
        var item = (await Issue1244Support.AddStandardAsync(w.A))["body_weight"];
        await SecurityReview.ConfirmOkAsync(w.A);
        var before = SecurityReview.HashOf(await SecurityReview.DiffAsync(w.A));

        using (var response = await Issue1244Support.ChangeAsync(w.B, item, b =>
               {
                   b["rangeLow"] = 1;
                   b["rangeHigh"] = 299;
               })) Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var diff = await SecurityReview.DiffAsync(w.A);
        Assert.NotEqual(before, SecurityReview.HashOf(diff));
        var entry = Assert.Single(SecurityReview.Of(diff, Difference.Changed));
        Assert.Contains(item, (string)entry["settingKey"]!, StringComparison.OrdinalIgnoreCase); // 名前でなく、行の変わらない ID で指す（tenant-settings.md 5.4）
        Assert.Contains("299", SecurityReview.Value(entry["after"]), StringComparison.Ordinal);
        Assert.DoesNotContain("299", SecurityReview.Value(entry["before"]), StringComparison.Ordinal);
    }

    // ---- 見たものだけを確かめる ----

    [Theory]
    [InlineData("auth")]
    [InlineData("permission")]
    [InlineData("module-setting")]
    [InlineData("roles")]
    [InlineData("usage")]
    [InlineData("self-approval")]
    [InlineData("registered")]
    [InlineData("changed-and-put-back")]
    public async Task SA61_what_changed_after_it_was_read_is_never_confirmed(string what)
    {
        var w = await ClinicAsync();
        var seen = SecurityReview.HashOf(await SecurityReview.DiffAsync(w.C));
        switch (what)
        {
            case "auth": await SecuritySettings.PutOkAsync(w.A, SecuritySettings.LockoutDuration, 5); break;
            case "permission": await ChangeSettingByTwoAsync(w.Tenant, w.A, w.B, SecuritySettings.Registration, "nurse"); break;
            case "module-setting": await SecuritySettings.PutOkAsync(w.A, BillingSetting, 600); break;
            case "roles": await ApproveOkAsync(w.B, await RequestRolesAsync(w.A, w.Nurse, Role.Physician)); break;
            case "usage": await SuspendOkAsync(w.A, w.Nurse); break;
            case "self-approval": await ApproveOkAsync(w.B, await RequestSelfApprovalAsync(w.Tenant, w.A)); break;
            case "registered": await RegisterOkAsync(w.Tenant, w.A, NewUser, NewName, Role.Nurse); break;
            default:
                await SuspendOkAsync(w.A, w.Nurse);
                await ResumeOkAsync(w.A, w.Nurse);
                break;
        }

        using (var response = await SecurityReview.ConfirmAsync(w.C, seen)) await StaffUsage.AssertProblemAsync(response, HttpStatusCode.Conflict, "snapshot-changed");
        Assert.Equal((0L, 0L), (await SecurityReview.CountAsync(Root, w.Tenant), await AuditCountAsync(w.Tenant, SecuritySettings.Reviewed)));
        Assert.True((await SecurityReview.DiffAsync(w.C))["previous"] is null);
        await SecurityReview.ConfirmOkAsync(w.C); // 対照：読み直せば確かめられる
    }

    [Fact]
    public async Task SA61_a_malformed_or_unknown_hash_confirms_nothing_and_the_audit_must_be_written_too()
    {
        var w = await TwoAdminsAsync();
        var hash = SecurityReview.HashOf(await SecurityReview.DiffAsync(w.A));
        foreach (var body in new JsonObject[] { [], new() { ["snapshotHash"] = null }, new() { ["snapshotHash"] = 5 }, new() { ["snapshotHash"] = "" }, new() { ["snapshotHash"] = new JsonArray(hash) } })
        {
            using var response = await w.A.PostAsync(SecurityReview.Path, body);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{body.ToJsonString()} が {(int)response.StatusCode}");
        }

        using (var wrong = await SecurityReview.ConfirmAsync(w.A, new string('0', hash.Length))) await StaffUsage.AssertProblemAsync(wrong, HttpStatusCode.Conflict, "snapshot-changed");
        await using (await HoldAuditLockAsync(w.Tenant))
        {
            using var failed = await SecurityReview.ConfirmAsync(w.A, hash);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        }

        Assert.Equal(0, await SecurityReview.CountAsync(Root, w.Tenant));
        using var ok = await SecurityReview.ConfirmAsync(w.A, hash);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal((1L, 1L), (await SecurityReview.CountAsync(Root, w.Tenant), await AuditCountAsync(w.Tenant, SecuritySettings.Reviewed)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Req", "SA-15")]
    public async Task SA61_a_confirmation_and_a_role_change_at_the_same_moment_never_hide_the_change_or_report_a_false_one(bool confirmFirst)
    {
        // 確かめる操作も、読む操作も、職員の操作のロックを取る（11.2）。履歴と監査の片方だけが見えることがない
        var w = await ClinicAsync();
        await SecurityReview.ConfirmOkAsync(w.C);
        var id = await RequestRolesAsync(w.A, w.Nurse, Role.Physician);
        var hash = SecurityReview.HashOf(await SecurityReview.DiffAsync(w.C));
        Func<Task<HttpResponseMessage>> confirm = () => SecurityReview.ConfirmAsync(w.C, hash), approve = () => StaffApproval.ApproveAsync(w.B, id), read = () => w.A.GetAsync(SecurityReview.DiffPath);

        var responses = await InOrderAsync(w.Tenant, confirmFirst ? [confirm, approve, read] : [approve, confirm, read]);

        Assert.Equal(confirmFirst ? [HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK] : [HttpStatusCode.OK, HttpStatusCode.Conflict, HttpStatusCode.OK], responses.Select(r => r.StatusCode));
        foreach (var diff in new[] { (await JsonOf(responses[2]))!.AsObject(), await SecurityReview.DiffAsync(w.C) })
        {
            SecurityReview.AssertNothingUnrecorded(diff);
            SecurityReview.Only(diff, Difference.Physician, w.Nurse); // どちらの順でも、確かめていない変更が差に残る
        }

        foreach (var response in responses) response.Dispose();
        Assert.Equal(confirmFirst ? 2 : 1, await SecurityReview.CountAsync(Root, w.Tenant));
    }

    [Theory]
    [InlineData("remove-factor")]
    [InlineData("reset-password")]
    [Trait("Req", "SA-15")]
    public async Task SA61_an_admin_whose_session_was_ended_while_waiting_confirms_nothing_and_the_change_stays_in_the_difference(string how)
    {
        // 乗っ取りに気づいた A が B のログインを切る間に、B の「確かめた」が待っている。通ると、B の変更が差の一覧から消える（7.1・6.4）。
        // 先の操作は、写しを変えないもの（資格情報）にする。停止や職種の変更だと snapshot-changed で先に止まり、読み直しがなくても通ってしまう
        var w = await ClinicAsync();
        await SecurityReview.ConfirmOkAsync(w.C);
        await SecuritySettings.PutOkAsync(w.B, SecuritySettings.LockoutCount, 10);
        var hash = SecurityReview.HashOf(await SecurityReview.DiffAsync(w.B));
        var before = await SettingsSnapshotAsync(w.Tenant);
        var denied = await DeniedCountAsync(w.Tenant, "security_review.confirm", w.BStaff);

        var responses = await InOrderAsync(w.Tenant, () => how == "remove-factor" ? RemoveFactorAsync(w.A, w.BStaff) : ResetAsync(w.A, w.BStaff), () => SecurityReview.ConfirmAsync(w.B, hash));

        Assert.True(responses[0].IsSuccessStatusCode, $"先の操作が {(int)responses[0].StatusCode}");
        await AssertForbiddenAsync(responses[1], "待つ間にセッションを終えられた人の確かめ");
        foreach (var response in responses) response.Dispose();
        Assert.Equal(before, await SettingsSnapshotAsync(w.Tenant)); // 確かめた記録も、その監査も増えない
        Assert.Equal(denied + 1, await DeniedCountAsync(w.Tenant, "security_review.confirm", w.BStaff));
        SecurityReview.Only(await SecurityReview.DiffAsync(w.A), Difference.Changed, SecuritySettings.LockoutCount);

        using var control = await SecurityReview.ConfirmAsync(w.C, hash); // 対照：写しは変わっていない。同じハッシュを、資格のある人なら確かめられる
        Assert.Equal(HttpStatusCode.OK, control.StatusCode);
    }

    // ---- だれが見てよいか ----

    [Fact]
    [Trait("Req", "SA-9")]
    public async Task SA61_SA9_only_people_who_may_read_both_the_settings_and_the_staff_can_read_or_confirm()
    {
        var w = await ClinicAsync();
        var hash = SecurityReview.HashOf(await SecurityReview.DiffAsync(w.A));
        foreach (var role in new[] { Role.Physician, Role.Nurse, Role.Dietitian, Role.Clerk })
        {
            var (browser, staff) = await LoggedInAsync(w.Tenant, $"test-{role.ToString().ToLowerInvariant()}-11", role);
            var refused = (await ReadDeniedRecordsAsync(w.Tenant)).Count;
            using (var read = await browser.GetAsync(SecurityReview.DiffPath))
            {
                await AssertForbiddenAsync(read, $"{role} の差の一覧");
                Assert.DoesNotContain(w.AStaff.User.UserId, await read.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
            }

            using (var confirm = await SecurityReview.ConfirmAsync(browser, hash)) await AssertForbiddenAsync(confirm, $"{role} の確かめ");
            Assert.True((await ReadDeniedRecordsAsync(w.Tenant)).Count >= refused + 2, $"{role} の拒否が、2つとも記録されていない"); // 差の一覧は2つの操作を求めるので、2行残ってもよい
            Assert.Equal(1, await DeniedCountAsync(w.Tenant, "security_review.confirm", staff));
        }

        using (var anonymous = await NewBrowser().GetAsync(SecurityReview.DiffPath)) Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using (var forged = await w.A.SendAsync(HttpMethod.Post, SecurityReview.Path, new { snapshotHash = hash }, withAntiforgery: false)) Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        (await w.B.PostAsync(AuthApi.Lock)).Dispose();
        using (var locked = await w.B.GetAsync(SecurityReview.DiffPath)) StaffUsage.AssertRefused(locked, "ロック中の差の一覧");
        using (var locked = await SecurityReview.ConfirmAsync(w.B, hash)) StaffUsage.AssertRefused(locked, "ロック中の確かめ");
        Assert.Equal(0, await SecurityReview.CountAsync(Root, w.Tenant));

        // 今は、2つの権限の片方だけを持つ職種がない。口が両方の操作を求めていることを、口の定義で確かめる（片方を持つ職種が後からできても漏れない）
        var endpoint = Assert.Single(Root.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>().Distinct(),
            e => "/" + e.RoutePattern.RawText!.Trim('/') == SecurityReview.DiffPath && e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Contains("GET"));
        var required = endpoint.Metadata.OfType<AuthorizationPolicy>().SelectMany(p => p.Requirements).OfType<OperationRequirement>().Where(r => r.Operations.Count == 1).Select(r => r.Operation.Id);
        Assert.Subset(required.ToHashSet(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal) { "settings.read", "staff.read" });
    }

    [Fact]
    [Trait("Req", "SA-9")]
    [Trait("Req", "NFR-007")]
    public async Task SA61_SA9_another_clinic_is_neither_shown_nor_confirmed_nor_used_as_the_previous_time()
    {
        var w = await ClinicAsync();
        var other = await ClinicAsync("kakuu-85", "架空八五医院");
        await SecuritySettings.PutOkAsync(other.A, SecuritySettings.LockoutCount, 3);
        await SuspendOkAsync(other.A, other.Nurse);
        var foreign = await SecurityReview.ConfirmOkAsync(other.A);

        var text = await SecurityReview.TextAsync(w.A);
        var own = await SecurityReview.DiffAsync(w.A);

        Assert.True(own["previous"] is null, "別の医療機関の「確かめた」が、前回になった");
        Assert.Equal("5", SecurityReview.CurrentSetting(own, SecuritySettings.LockoutCount));
        foreach (var staff in new[] { other.AStaff, other.Nurse, other.Doctor }) Assert.DoesNotContain(staff.StaffId.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"suspended\"", text, StringComparison.Ordinal); // 別の医療機関の、同じ利用者ID・同じ氏名の人の状態が混ざらない
        using (var response = await SecurityReview.ConfirmAsync(w.A, SecurityReview.HashOf(foreign))) await StaffUsage.AssertProblemAsync(response, HttpStatusCode.Conflict, "snapshot-changed");
        Assert.Equal((0L, 1L), (await SecurityReview.CountAsync(Root, w.Tenant), await SecurityReview.CountAsync(Root, other.Tenant)));

        // DB の守り：追記だけで、別の医療機関の行は見えない
        await SecurityReview.ConfirmOkAsync(w.A);
        Assert.Equal(true, await StaffUsage.ScalarAsync(Root, "SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = 'access.security_review'::regclass"));
        Assert.Equal(false, await StaffUsage.ScalarAsync(Root, "SELECT has_any_column_privilege('zero_app', 'access.security_review', 'UPDATE') OR has_table_privilege('zero_app', 'access.security_review', 'DELETE, TRUNCATE, TRIGGER')"));
        await using var app = await new IsolationDb(Root).OpenAppAsync();
        await using (var transaction = await IsolationDb.BeginForAsync(app, w.Tenant.Id.ToString()))
            Assert.Equal(1L, await IsolationDb.ScalarAsync(app, "SELECT count(*) FROM access.security_review", transaction));
        foreach (var sql in new[] { "DELETE FROM access.security_review", "UPDATE access.security_review SET app_version = app_version", "TRUNCATE access.security_review" })
        {
            await using var transaction = await IsolationDb.BeginForAsync(app, w.Tenant.Id.ToString());
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => IsolationDb.ExecAsync(app, sql, transaction))).SqlState);
        }
    }

    // ---- ほかの管理者への知らせ（9節） ----

    [Fact]
    [Trait("Req", "SA-52")]
    [Trait("Hazard", "HZ-803")]
    public async Task SA61_an_admin_who_loosens_a_setting_and_confirms_it_alone_cannot_keep_it_from_the_other_admins()
    {
        var w = await ClinicAsync();
        await SecurityReview.ConfirmOkAsync(w.C);
        await StaffDirectoryApi.AckOkAsync(w.B, Assert.Single(await StaffDirectoryApi.NoticesAsync(w.B)).Key);
        await StaffDirectoryApi.AckOkAsync(w.A, Assert.Single(await StaffDirectoryApi.NoticesAsync(w.A)).Key);
        await SecuritySettings.PutOkAsync(w.A, SecuritySettings.LockoutCount, 10);
        Clock.Advance(TimeSpan.FromMinutes(1));
        await SecurityReview.ConfirmOkAsync(w.A);

        Assert.Empty(SecurityReview.Entries(await SecurityReview.DiffAsync(w.B))); // 差の一覧には、もう出ない
        var notices = (await StaffDirectoryApi.NoticesAsync(w.B)).Where(n => !n.Acknowledged).ToList();
        Assert.Equal(["auth_setting_change", "security_review"], notices.Select(n => n.Kind).Order(StringComparer.Ordinal));
        foreach (var notice in notices)
        {
            Assert.Equal((Notice.Admins, "user"), (notice.Audience, notice.ActorKind));
            StaffDirectoryApi.AssertPerson(w.AStaff, notice.Json["performedBy"], notice.Kind + " の行った人");
        }

        Assert.DoesNotContain(await StaffDirectoryApi.NoticesAsync(w.A), n => !n.Acknowledged); // 行った人には出ない
        var review = notices.Single(n => n.Kind == "security_review").Key;
        using (var own = await StaffDirectoryApi.AckAsync(w.A, review)) Assert.Equal(HttpStatusCode.NotFound, own.StatusCode);
        await StaffDirectoryApi.AckOkAsync(w.B, [.. notices.Select(n => n.Key)]);
        Assert.Equal(0, (await StaffDirectoryApi.CountAsync(w.B)).Unacknowledged);
    }

    // ---- 設定の一覧の漏れ ----

    [Fact]
    public async Task SA61_every_module_that_can_change_a_setting_also_lists_its_settings()
    {
        var (_, admin, _) = await OneAdminAsync(); // アプリを起動する
        await using var scope = Root.Services.CreateAsyncScope();
        var writers = scope.ServiceProvider.GetServices<ITenantSettingWriter>().Select(w => w.GetType().Assembly.GetName().Name).ToHashSet(StringComparer.Ordinal);
        var listings = scope.ServiceProvider.GetServices<ITenantSettingListing>().Where(l => l != _extra).Select(l => l.GetType().Assembly.GetName().Name).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("Zero.Modules.Access", writers); // auth.* の変更の口も、同じ形で足す（11.1）
        var missing = writers.Except(listings).ToList();
        Assert.True(missing.Count == 0, $"変えられるのに一覧に出ない設定を持つモジュール：{string.Join("、", missing)}"); // 差の一覧から漏れ、だれも気づかないまま変えられる

        foreach (var (key, standard) in new (string, string?)[]
                 {
                     (AuditSetting, "false"), (Audit.AuditApi.AfterHoursSetting, null), (Audit.AuditApi.BulkViewSetting, null), (BillingSetting, "120"),
                     ("billing_link.terminal_busy_resend_max", null), ("billing_link.receipt_visit_owner", null), ("billing_link.send_trigger", null),
                     ("billing_link.reconciliation_schedule", "false"), ("billing_link.reconciliation_time", null), ("billing_link.settle_on_invoice_found", null),
                 })
        {
            var item = await SecuritySettings.ItemAsync(admin, key);
            Assert.Equal(("default", 0L), ((string?)item["source"], (long)item["revision"]!));
            if (standard is not null) Assert.Equal(standard, item["value"]!.ToJsonString());
        }
    }
}
