using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 「変更の記録がない差」（#84 の実装F。docs/specs/staff-administration.md 11.2 の1〜3、SA-61、NFR-013 の1・2）。実装前の受入テスト。
/// ZERO の画面と運用者のコマンドを通らずに変わった跡（DB を直接変えた・監査の行がない・監査の行為者が違う・履歴の行がない）を見つけ、正しい操作では1つも出さない。
/// 細工は、追記だけの守りを越える管理用の接続で行う。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
[Trait("Req", "SA-61")]
[Trait("Req", "NFR-013-2")]
public sealed class Issue84SecurityReviewIntegrityTests : Issue84SecuritySettingsTestBase
{
    // ---- 正しい操作では出さない ----

    [Fact]
    [Trait("Req", "SA-70")]
    public async Task SA61_every_kind_of_change_made_by_two_admins_leaves_no_unrecorded_difference()
    {
        var w = await ClinicAsync();
        var (second, third) = (await NurseAsync(w.Tenant, 2), await NurseAsync(w.Tenant, 3));
        await ChangeSettingByTwoAsync(w.Tenant, w.A, w.B, SecuritySettings.Registration, "nurse");
        await SecuritySettings.PutOkAsync(w.A, SecuritySettings.LockoutCount, 3);
        await SecuritySettings.PutOkAsync(w.B, SecuritySettings.LockoutCount, 4);
        await SecuritySettings.PutOkAsync(w.B, SecuritySettings.IdleLock, 60);
        await ApproveOkAsync(w.B, await RequestRolesAsync(w.A, w.Nurse, Role.Nurse, Role.Clerk));
        using (var rejected = await StaffApproval.RejectAsync(w.B, await RequestRolesAsync(w.A, second, Role.Clerk))) Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        using (var withdrawn = await StaffApproval.WithdrawAsync(w.A, await RequestSettingAsync(w.Tenant, w.A, SecuritySettings.DelegatedRecord, "nurse"))) Assert.Equal(HttpStatusCode.OK, withdrawn.StatusCode);
        await RequestRolesAsync(w.A, second, Role.Clerk); // 承認待ちのまま
        await SuspendOkAsync(w.A, second);
        await ResumeOkAsync(w.B, second);
        await StaffUsage.DisableOkAsync(Root, w.A, third.StaffId);
        await ApproveOkAsync(w.B, await RequestUsageAsync(w.A, third, StaffUsage.Active));
        await ApproveOkAsync(w.B, await RequestUsageAsync(w.A, w.CStaff, StaffUsage.Disabled));
        await RegisterOkAsync(w.Tenant, w.A, NewUser, NewName, Role.Nurse);
        SecurityReview.AssertNothingUnrecorded(await SecurityReview.ConfirmOkAsync(w.B), "兼務を許す前：");

        await ApproveOkAsync(w.B, await RequestSelfApprovalAsync(w.Tenant, w.A));
        await ChangeRolesAloneAsync(w.A, w.Nurse, Role.Nurse);
        await SecuritySettings.PutOkAsync(w.A, SecuritySettings.DelegatedRecord, NurseAndClerk);
        using (var stop = await StaffApproval.PutPolicyAsync(w.B, false, 1)) Assert.Equal(HttpStatusCode.OK, stop.StatusCode);
        SecurityReview.AssertNothingUnrecorded(await SecurityReview.ConfirmOkAsync(w.A), "兼務をやめた後：");
        SecurityReview.AssertNothingUnrecorded(await SecurityReview.DiffAsync(w.B), "確かめた後：");
    }

    [Fact]
    public async Task SA61_changes_made_by_the_operator_commands_leave_no_unrecorded_difference()
    {
        var (tenant, a, aStaff) = await OneAdminAsync();
        var (nurse, second) = (await NurseAsync(tenant), await NurseAsync(tenant, 2));
        var (exit, output) = await StaffOperator.RunAsync(Root, tenant.Code + "\n", StaffOperator.AllowSelfApproval, tenant.Code, "--reason", StaffOperator.Reason);
        Assert.True(exit == 0, output);
        await ChangeRolesAloneAsync(a, nurse, Role.Nurse, Role.Clerk);
        await StaffOperator.ConfirmedOkAsync(Root, StaffOperator.Disable, second);
        await StaffOperator.ConfirmedOkAsync(Root, StaffOperator.Reactivate, second);
        foreach (var options in new string[][] { [], ["--trust-source", "192.0.2.10"] })
        {
            (exit, output) = await StaffOperator.RunAsync(Root, "", [StaffOperator.Unlock, tenant.Code, nurse.User.UserId, .. options, "--reason", StaffOperator.Reason]);
            Assert.True(exit == 0, output);
        }

        var (recovered, _) = await StaffOperator.RecoverOkAsync(Root, aStaff);
        (a, _) = await FirstLoginOkAsync(recovered);

        var diff = await SecurityReview.DiffAsync(a);

        SecurityReview.AssertNothingUnrecorded(diff);
        Assert.Single(SecurityReview.Of(diff, Difference.SelfApproval));
        Assert.Equal(3, (await StaffOperator.ActionsAsync(Root, tenant)).Count); // 対照：照らす行がある
    }

    // ---- 1：今の値・版番号が、履歴の最後と違う ----

    [Theory]
    [InlineData("auth-setting-after-a-recorded-change")]
    [InlineData("auth-setting-never-changed-in-zero")]
    [InlineData("auth-setting-put-back-to-the-default")]
    [InlineData("permission-setting")]
    [InlineData("physician-role")]
    [InlineData("role-without-the-revision")]
    [InlineData("usage-status")]
    [InlineData("usage-revision-only")]
    [InlineData("self-approval")]
    [Trait("Req", "NFR-013-1")]
    public async Task SA61_a_value_changed_directly_in_the_database_is_an_unrecorded_difference_even_after_it_was_confirmed(string what)
    {
        var w = await ClinicAsync();
        await SecuritySettings.PutOkAsync(w.A, SecuritySettings.LockoutCount, 3);
        SecurityReview.AssertNothingUnrecorded(await SecurityReview.ConfirmOkAsync(w.A)); // 対照
        (string, object) nurse = ("s", w.Nurse.StaffId);
        var (key, staff) = ((string?)null, (TestStaff?)null);
        switch (what)
        {
            case "auth-setting-after-a-recorded-change":
                await SetTenantSettingAsync(w.Tenant, key = SecuritySettings.LockoutCount, "10");
                break;
            case "auth-setting-never-changed-in-zero":
                await SetTenantSettingAsync(w.Tenant, key = SecuritySettings.IdleLock, "60");
                break;
            case "auth-setting-put-back-to-the-default":
                key = SecuritySettings.LockoutCount;
                await TamperAsync(1, "UPDATE access.auth_setting SET lockout_failure_count = NULL WHERE tenant_id = @t", ("t", w.Tenant.Id));
                break;
            case "permission-setting":
                await WritePermissionSettingDirectAsync(w.Tenant, key = SecuritySettings.Registration, "[\"nurse\"]");
                break;
            case "physician-role":
                staff = w.Nurse;
                await TamperAsync(1, "UPDATE access.staff SET roles = ARRAY['nurse', 'physician'], roles_revision = roles_revision + 1 WHERE id = @s", nurse);
                break;
            case "role-without-the-revision":
                staff = w.Nurse;
                await ApproveOkAsync(w.B, await RequestRolesAsync(w.A, w.Nurse, Role.Clerk));
                await TamperAsync(1, "UPDATE access.staff SET roles = ARRAY['clerk', 'physician'] WHERE id = @s", nurse);
                break;
            case "usage-status":
                staff = w.Nurse;
                await SuspendOkAsync(w.A, w.Nurse);
                await TamperAsync(1, "UPDATE access.user_account u SET usage_status = 'active' FROM access.staff s WHERE s.tenant_id = u.tenant_id AND s.user_id = u.id AND s.id = @s", nurse);
                break;
            case "usage-revision-only":
                staff = w.Nurse;
                await TamperAsync(1, "UPDATE access.user_account u SET usage_revision = usage_revision + 2 FROM access.staff s WHERE s.tenant_id = u.tenant_id AND s.user_id = u.id AND s.id = @s", nurse);
                break;
            default:
                await TamperAsync(1, "INSERT INTO access.approval_policy (tenant_id, self_approval, revision) VALUES (@t, true, 1)", ("t", w.Tenant.Id));
                break;
        }

        for (var i = 0; i < 2; i++) // 確かめたと記録しても、この差は消えない（20.11節）
        {
            var diff = await SecurityReview.ConfirmOkAsync(w.A);
            var entry = AssertUnrecorded(diff, Difference.CurrentMismatch, key, staff);
            if (what == "self-approval") Assert.True((bool)entry["after"]!["selfApproval"]!);
        }
    }

    /// <summary>この理由の「記録がない差」が1つあり、設定のキーか人が合う。どちらもなければ、設定でも人でもない項目（兼務・確かめた記録）。</summary>
    private static JsonObject AssertUnrecorded(JsonObject diff, string reason, string? key, TestStaff? staff)
    {
        var found = SecurityReview.Of(diff, Difference.Unrecorded).Where(e => (string?)e["unrecordedReason"] == reason).ToList();
        Assert.True(found.Count > 0, $"{reason} の差がない。出た差：{string.Join("、", SecurityReview.Entries(diff).Select(SecurityReview.Describe))}");
        var match = found.Where(e => (string?)e["settingKey"] == key && (string?)e["staff"]?["userId"] == staff?.User.UserId).ToList();
        Assert.True(match.Count == 1, $"{reason} の差のうち、{key ?? staff?.User.UserId ?? "設定でも人でもない項目"} が {match.Count} 件：{string.Join("、", found.Select(SecurityReview.Describe))}");
        return match[0];
    }

    // ---- 2・3：履歴と監査が、行ごと・操作した人ごとに合わない ----

    [Theory]
    [InlineData("auth-setting")]
    [InlineData("permission-setting")]
    [InlineData("roles")]
    [InlineData("usage-by-two")]
    [InlineData("usage-by-one")]
    [InlineData("self-approval-allowed")]
    [InlineData("self-approval-stopped")]
    [InlineData("usage-by-operator")]
    [InlineData("self-approval-by-operator")]
    [Trait("Req", "SA-18")]
    public async Task SA61_a_change_whose_audit_entry_is_missing_failed_or_names_someone_else_is_an_unrecorded_difference(string kind)
    {
        foreach (var damage in new[] { "missing", "someone-else", "denied" })
        {
            var w = await ClinicAsync(damage switch { "missing" => "kakuu-81", "denied" => "kakuu-82", _ => "kakuu-83" });
            var (action, target, key, staff) = await ChangeAsync(w, kind);
            SecurityReview.AssertNothingUnrecorded(await SecurityReview.DiffAsync(w.A), $"{kind} の細工の前："); // 対照：別の人が承認した正しい変更では、申請者と行為者が違っても出ない
            (string, object)[] entry = [("t", w.Tenant.Id), ("a", action), ("g", target)];
            const string Where = "WHERE tenant_id = @t AND action = @a AND target_id::text = @g";
            // someone-else：2人の変更なら申請した A が承認も行ったように、1人の変更と運用者の変更（監査の行為者は system）なら、関わっていない職員 C が行ったように書き換える
            await (damage switch
            {
                "missing" => TamperAsync(1, $"DELETE FROM audit.audit_entry {Where}", entry),
                "denied" => TamperAsync(1, $"UPDATE audit.audit_entry SET outcome = 'denied' {Where}", entry),
                _ => TamperAsync(1, $"UPDATE audit.audit_entry SET actor_kind = 'staff', actor_user_id = @u {Where}", [.. entry, ("u", await UserIdOf(action == "staff.change_approved" ? w.AStaff : w.CStaff))]),
            });

            AssertUnrecorded(await SecurityReview.ConfirmOkAsync(w.A), Difference.AuditMismatch, key, staff);
            AssertUnrecorded(await SecurityReview.DiffAsync(w.A), Difference.AuditMismatch, key, staff); // 確かめた後も消えない
        }
    }

    /// <summary>1つの変更を正しく行い、照らす監査の符号・対象と、差に出るはずの項目を返す（11.2 の表の行ごと）。</summary>
    private async Task<(string Action, string Target, string? Key, TestStaff? Staff)> ChangeAsync(Clinic w, string kind)
    {
        const string Approved = "staff.change_approved";
        switch (kind)
        {
            case "auth-setting":
                await SecuritySettings.PutOkAsync(w.A, SecuritySettings.LockoutCount, 3);
                return (SecuritySettings.Changed, Assert.Single(await AuthChangesAsync(w.Tenant)).Id, SecuritySettings.LockoutCount, null);
            case "permission-setting":
                return (Approved, (await ChangeSettingByTwoAsync(w.Tenant, w.A, w.B, SecuritySettings.Registration, "nurse")).ToString(), SecuritySettings.Registration, null);
            case "roles":
                var roles = await RequestRolesAsync(w.A, w.Nurse, Role.Physician);
                await ApproveOkAsync(w.B, roles);
                return (Approved, roles.ToString(), null, w.Nurse);
            case "usage-by-two":
                await StaffUsage.DisableOkAsync(Root, w.A, w.Doctor.StaffId);
                var back = await RequestUsageAsync(w.A, w.Doctor, StaffUsage.Active);
                await ApproveOkAsync(w.B, back);
                return (Approved, back.ToString(), null, w.Doctor);
            case "usage-by-one":
                await SuspendOkAsync(w.A, w.Nurse);
                return ("staff.suspended", Assert.Single(await ChangesAsync(w.Nurse)).Id.ToString(), null, w.Nurse);
            case "usage-by-operator":
                await StaffOperator.ConfirmedOkAsync(Root, StaffOperator.Disable, w.Nurse);
                await StaffOperator.ConfirmedOkAsync(Root, StaffOperator.Reactivate, w.Nurse);
                return ("staff.reactivated", (await ChangesAsync(w.Nurse))[^1].Id.ToString(), null, w.Nurse);
            case "self-approval-by-operator":
                foreach (var other in new[] { w.BStaff, w.CStaff }) await StaffOperator.ConfirmedOkAsync(Root, StaffOperator.Disable, other); // 管理者が1人でないと、コマンドは断る（12節）
                var (exit, output) = await StaffOperator.RunAsync(Root, w.Tenant.Code + "\n", StaffOperator.AllowSelfApproval, w.Tenant.Code, "--reason", StaffOperator.Reason);
                Assert.True(exit == 0, output);
                return ("approval_policy.changed", await LastPolicyChangeAsync(w.Tenant), null, null);
            default:
                var policy = await RequestSelfApprovalAsync(w.Tenant, w.A);
                await ApproveOkAsync(w.B, policy);
                if (kind == "self-approval-allowed") return (Approved, policy.ToString(), null, null);
                using (var stop = await StaffApproval.PutPolicyAsync(w.A, false, 1)) Assert.Equal(HttpStatusCode.OK, stop.StatusCode);
                return ("approval_policy.changed", await LastPolicyChangeAsync(w.Tenant), null, null);
        }
    }

    private async Task<string> LastPolicyChangeAsync(TestTenant tenant) =>
        (string)(await StaffUsage.ScalarAsync(Root, "SELECT id::text FROM access.approval_policy_change WHERE tenant_id = @t ORDER BY revision DESC LIMIT 1", ("t", tenant.Id)))!;

    [Theory]
    [InlineData("auth-setting", "access.auth_setting_change", "key = 'auth.lockout_failure_count' AND revision = 1")]
    [InlineData("permission-setting", "access.permission_setting_change", "key = 'staff.patient_registration_roles' AND revision = 1")]
    [InlineData("roles", "access.staff_role_change", "'physician' = ANY (roles_after)")]
    [InlineData("usage-by-one", "access.user_usage_change", "revision = 1")]
    [InlineData("self-approval-allowed", "access.approval_policy_change", "revision = 1")]
    [Trait("Req", "NFR-013-1")]
    public async Task SA61_an_audit_entry_that_points_to_a_deleted_history_row_is_an_unrecorded_difference(string kind, string table, string which)
    {
        // 最後の行でなく、前の行を消す。今の値と履歴の最後は合っているので、1の照らしだけでは見つからない
        var w = await ClinicAsync();
        var (_, _, key, staff) = await ChangeAsync(w, kind);
        switch (kind)
        {
            case "auth-setting": await SecuritySettings.PutOkAsync(w.B, SecuritySettings.LockoutCount, 5); break;
            case "permission-setting": await ChangeSettingByTwoAsync(w.Tenant, w.B, w.A, SecuritySettings.Registration); break;
            case "roles": await ApproveOkAsync(w.B, await RequestRolesAsync(w.A, w.Nurse, Role.Nurse)); break;
            case "usage-by-one": await ResumeOkAsync(w.A, w.Nurse); break;
            default:
                using (var stop = await StaffApproval.PutPolicyAsync(w.A, false, 1)) Assert.Equal(HttpStatusCode.OK, stop.StatusCode);
                break;
        }

        SecurityReview.AssertNothingUnrecorded(await SecurityReview.ConfirmOkAsync(w.C), "細工の前："); // 対照

        await TamperAsync(1, $"DELETE FROM {table} WHERE tenant_id = @t AND {which}", ("t", w.Tenant.Id));

        // 行がないので、項目（どの設定・だれ）まで分かるとは限らない。理由だけを見る
        var found = SecurityReview.Of(await SecurityReview.DiffAsync(w.C), Difference.Unrecorded);
        Assert.Contains(found, e => (string?)e["unrecordedReason"] == Difference.MissingRow);
        Assert.All(found, e => Assert.True((string?)e["settingKey"] == key || e["settingKey"] is null, SecurityReview.Describe(e))); // 別の設定の名前で出さない
        Assert.All(found, e => Assert.True((string?)e["staff"]?["userId"] == staff?.User.UserId || e["staff"] is null, SecurityReview.Describe(e))); // 別の人の名前で出さない
    }

    [Theory]
    [InlineData("request-without-its-audit", Difference.AuditMismatch)]
    [InlineData("decision-deleted", Difference.MissingRow)]
    [InlineData("review-without-its-audit", Difference.AuditMismatch)]
    [InlineData("review-by-someone-else", Difference.AuditMismatch)]
    [InlineData("review-deleted", Difference.MissingRow)]
    [InlineData("operator-action-without-its-audit", Difference.AuditMismatch)]
    [InlineData("operator-action-by-a-user", Difference.AuditMismatch)]
    [InlineData("operator-action-deleted", Difference.MissingRow)]
    [InlineData("trusted-source-without-its-audit", Difference.AuditMismatch)]
    [InlineData("trusted-source-erased", Difference.AuditMismatch)]
    public async Task SA61_requests_confirmations_and_operator_actions_are_also_matched_with_the_audit_one_by_one(string damage, string reason)
    {
        var w = await ClinicAsync();
        var request = await RequestRolesAsync(w.A, w.Nurse, Role.Clerk);
        await ApproveOkAsync(w.B, request);
        await SecurityReview.ConfirmOkAsync(w.A);
        Clock.Advance(TimeSpan.FromMinutes(1));
        await SecurityReview.ConfirmOkAsync(w.B);
        var (exit, output) = await StaffOperator.RunAsync(Root, "", StaffOperator.Unlock, w.Tenant.Code, w.Doctor.User.UserId, "--trust-source", "192.0.2.10", "--reason", StaffOperator.Reason);
        Assert.True(exit == 0, output);
        var unlocked = Assert.Single(await StaffOperator.ActionsAsync(Root, w.Tenant)).Id;
        SecurityReview.AssertNothingUnrecorded(await SecurityReview.DiffAsync(w.C), "細工の前："); // 対照

        (string, object) t = ("t", w.Tenant.Id);
        (string, object) someone = ("u", await UserIdOf(w.CStaff));
        const string FirstReview = "(SELECT id FROM access.security_review WHERE tenant_id = @t ORDER BY reviewed_at LIMIT 1)";
        await (damage switch
        {
            "request-without-its-audit" => TamperAsync(1, "DELETE FROM audit.audit_entry WHERE tenant_id = @t AND action = 'staff.change_requested' AND target_id = @r", t, ("r", request)),
            "decision-deleted" => TamperAsync(1, "DELETE FROM access.staff_change_decision WHERE tenant_id = @t AND change_request_id = @r", t, ("r", request)),
            "review-without-its-audit" => TamperAsync(1, $"DELETE FROM audit.audit_entry WHERE tenant_id = @t AND action = 'settings.security_reviewed' AND target_id = {FirstReview}", t),
            "review-by-someone-else" => TamperAsync(1, $"UPDATE audit.audit_entry SET actor_user_id = @u WHERE tenant_id = @t AND action = 'settings.security_reviewed' AND target_id = {FirstReview}", t, someone),
            "review-deleted" => TamperAsync(1, $"DELETE FROM access.security_review WHERE id = {FirstReview}", t),
            "operator-action-without-its-audit" => TamperAsync(1, "DELETE FROM audit.audit_entry WHERE tenant_id = @t AND action = 'user.unlocked_by_operator' AND target_id = @o", t, ("o", unlocked)),
            "operator-action-by-a-user" => TamperAsync(1, "UPDATE audit.audit_entry SET actor_kind = 'staff', actor_user_id = @u WHERE tenant_id = @t AND action = 'user.unlocked_by_operator' AND target_id = @o", t, someone, ("o", unlocked)),
            "operator-action-deleted" => TamperAsync(1, "DELETE FROM access.operator_account_action WHERE id = @o AND tenant_id = @t", t, ("o", unlocked)),
            "trusted-source-without-its-audit" => TamperAsync(1, "DELETE FROM audit.audit_entry WHERE tenant_id = @t AND action = 'user.source_trusted_by_operator' AND target_id = @o", t, ("o", unlocked)),
            _ => TamperAsync(1, "UPDATE access.operator_account_action SET trusted_source = NULL WHERE id = @o AND tenant_id = @t", t, ("o", unlocked)),
        });

        var found = SecurityReview.Of(await SecurityReview.DiffAsync(w.C), Difference.Unrecorded);

        Assert.Contains(found, e => (string?)e["unrecordedReason"] == reason);
        if (damage.StartsWith("operator-action-", StringComparison.Ordinal) && damage != "operator-action-deleted" || damage.StartsWith("trusted-source", StringComparison.Ordinal))
            StaffDirectoryApi.AssertPerson(w.Doctor, Assert.Single(found)["staff"], "運用者が操作したアカウントの人");
        await SecurityReview.ConfirmOkAsync(w.C);
        Assert.Contains(SecurityReview.Of(await SecurityReview.DiffAsync(w.C), Difference.Unrecorded), e => (string?)e["unrecordedReason"] == reason); // 期間で切らないので、確かめた後も残る
    }

    [Fact]
    [Trait("Req", "SA-9")]
    public async Task SA61_SA9_a_damaged_record_of_another_clinic_is_shown_only_there()
    {
        var w = await ClinicAsync();
        var other = await ClinicAsync("kakuu-85", "架空八五医院");
        await SecuritySettings.PutOkAsync(w.A, SecuritySettings.LockoutCount, 3);
        await SecuritySettings.PutOkAsync(other.A, SecuritySettings.LockoutCount, 3);
        await TamperAsync(1, "DELETE FROM audit.audit_entry WHERE tenant_id = @t AND action = 'settings.changed'", ("t", other.Tenant.Id));

        SecurityReview.AssertNothingUnrecorded(await SecurityReview.DiffAsync(w.A));
        AssertUnrecorded(await SecurityReview.DiffAsync(other.A), Difference.AuditMismatch, SecuritySettings.LockoutCount, null); // 対照。w の監査の行で埋め合わされもしない
    }

    [Fact]
    public async Task SA61_rows_older_than_approvals_are_not_reported()
    {
        // before_approval の行には、照らす監査がない。所有者の接続（移行・取り込み）だけが入れられる
        var w = await TwoAdminsAsync();
        await TamperAsync(1,
            """
            INSERT INTO access.permission_setting_change (tenant_id, key, old_value, new_value, reason, revision, changed_by, changed_at, approval_kind)
            VALUES (@t, 'staff.patient_registration_roles', NULL, '["nurse"]'::jsonb, '試験', 1, @u, now(), 'before_approval')
            """, ("t", w.Tenant.Id), ("u", await UserIdOf(w.AStaff)));
        await WritePermissionSettingDirectAsync(w.Tenant, SecuritySettings.Registration, "[\"nurse\"]");

        SecurityReview.AssertNothingUnrecorded(await SecurityReview.DiffAsync(w.A));
        await ChangeSettingByTwoAsync(w.Tenant, w.A, w.B, SecuritySettings.Registration); // 続きから変えられる
        SecurityReview.AssertNothingUnrecorded(await SecurityReview.DiffAsync(w.A));
    }
}

/// <summary>
/// 操作の順番を乱数（種を固定）で入れ替えても、差の一覧と「確かめた」が成り立つこと（#84 の実装F。SA-61・SA-62・SA-30、design-and-verification.md 3.5）。実装前の受入テスト。
/// どの順でも：(1) 正しい操作だけなら「記録がない差」は出ない、(2) 権限の設定の履歴は、どれも決定と合う、(3) 最後に確かめた後に変わったものは、必ず差に出る、(4) 見た後に変わっていたら確かめられない、
/// (5) 看護師が患者を登録できるかは、最後に承認された設定と合う。失敗の文には、種と操作の列だけを出す。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
[Trait("Req", "SA-61")]
[Trait("Req", "SA-62")]
[Trait("Req", "SA-30")]
public sealed class Issue84SecurityReviewOrderTests : Issue84SecuritySettingsTestBase
{
    private const int Steps = 45;

    private static readonly string[] Operations =
        ["auth", "auth", "request", "request", "approve", "approve", "reject", "roles", "roles-approve", "suspend", "resume", "allow", "stop", "confirm", "confirm", "confirm-seen", "look"];

    private readonly List<string> _steps = [];
    private readonly Dictionary<string, int> _succeeded = [];

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.UseSetting("Zero:LoginProtection:PerSourcePermitLimit", "1000"); // ログインの回数の制限は、この試験の対象でない
        builder.UseSetting("Zero:LoginProtection:PerLoginIdPermitLimit", "1000");
    }

    [Theory]
    [InlineData(8460)]
    [InlineData(8461)]
    [InlineData(8462)]
    public async Task SA61_SA62_no_order_of_changes_and_confirmations_hides_a_change_or_reports_a_false_one(int seed)
    {
        var random = new Random(seed);
        var w = await ClinicAsync();
        Browser[] admins = [w.A, w.B, w.C];
        await SecuritySettings.PutOkAsync(w.A, SecuritySettings.IdleLock, 60);
        string Because(string what) => $"{what}。種 {seed}、操作の列：{string.Join(" ", _steps)}";
        (Guid Id, int By)? setting = null, roles = null;
        var (seen, changedSinceSeen, changedSinceConfirmed, count) = (SecurityReview.HashOf(await SecurityReview.DiffAsync(w.A)), false, true, 3);

        void Did(string operation, bool changed = true)
        {
            _succeeded[operation] = _succeeded.GetValueOrDefault(operation) + 1;
            if (changed) (changedSinceSeen, changedSinceConfirmed) = (true, true);
        }

        async Task RunAsync(string operation)
        {
            var by = random.Next(3);
            _steps.Add($"{operation}:{by}");
            Clock.Advance(TimeSpan.FromSeconds(10));
            var admin = admins[by];
            switch (operation)
            {
                case "auth":
                    count = count == 10 ? 3 : count + 1;
                    await SecuritySettings.PutOkAsync(admin, SecuritySettings.LockoutCount, count);
                    Did(operation);
                    break;
                case "request" when setting is null:
                    var item = await SecuritySettings.ItemAsync(admin, SecuritySettings.Registration);
                    using (var response = await SecuritySettings.PutAsync(admin, SecuritySettings.Registration, item["value"]!.AsArray().Count == 0 ? NurseNames : [], (long)item["revision"]!))
                    {
                        if (response.StatusCode == HttpStatusCode.Accepted) setting = (await StaffApproval.AcceptedIdAsync(response), by);
                        else Assert.True(response.StatusCode == HttpStatusCode.OK, Because($"権限の設定が {(int)response.StatusCode}")); // 兼務なら、すぐ適用される
                        Did(operation, response.StatusCode == HttpStatusCode.OK);
                    }

                    break;
                case "approve" or "reject" when setting is { } open && open.By != by:
                    using (var response = operation == "approve" ? await StaffApproval.ApproveAsync(admin, open.Id) : await StaffApproval.RejectAsync(admin, open.Id))
                        Assert.True(response.StatusCode == HttpStatusCode.OK, Because($"{operation} が {(int)response.StatusCode}"));
                    setting = null;
                    Did(operation, operation == "approve");
                    break;
                case "roles" when roles is null:
                    using (var response = await PutRolesNowAsync(admin, w.Nurse, (await RolesOfAsync(w.Nurse)).Roles == "nurse" ? [Role.Nurse, Role.Physician] : [Role.Nurse]))
                    {
                        if (response.StatusCode == HttpStatusCode.Accepted) roles = (await StaffApproval.AcceptedIdAsync(response), by);
                        else Assert.True(response.StatusCode == HttpStatusCode.OK, Because($"職種が {(int)response.StatusCode}"));
                        Did(operation, response.StatusCode == HttpStatusCode.OK);
                    }

                    break;
                case "roles-approve" when roles is { } waiting && waiting.By != by:
                    using (var response = await StaffApproval.ApproveAsync(admin, waiting.Id)) Assert.True(response.StatusCode == HttpStatusCode.OK, Because($"職種の承認が {(int)response.StatusCode}"));
                    roles = null;
                    Did(operation);
                    break;
                case "suspend" when (await StateAsync(w.Doctor)).Status == StaffUsage.Active:
                    await SuspendOkAsync(admin, w.Doctor);
                    Did(operation);
                    break;
                case "resume" when (await StateAsync(w.Doctor)).Status == StaffUsage.Suspended:
                    await ResumeOkAsync(admin, w.Doctor);
                    Did(operation);
                    break;
                case "allow" when !(await StaffApproval.PolicyAsync(Root, w.Tenant.Id)).SelfApproval:
                    await ApproveOkAsync(admins[(by + 1) % 3], await RequestSelfApprovalAsync(w.Tenant, admin));
                    Did(operation);
                    break;
                case "stop" when (await StaffApproval.PolicyAsync(Root, w.Tenant.Id)) is { SelfApproval: true } policy:
                    using (var response = await StaffApproval.PutPolicyAsync(admin, false, policy.Revision)) Assert.True(response.StatusCode == HttpStatusCode.OK, Because($"兼務をやめるのが {(int)response.StatusCode}"));
                    Did(operation);
                    break;
                case "look":
                    seen = SecurityReview.HashOf(await SecurityReview.DiffAsync(admin));
                    changedSinceSeen = false;
                    Did(operation, false);
                    break;
                case "confirm":
                    seen = SecurityReview.HashOf(await SecurityReview.ConfirmOkAsync(admin));
                    (changedSinceSeen, changedSinceConfirmed) = (false, false);
                    Did(operation, false);
                    break;
                case "confirm-seen": // 前に見たときのまま確かめる
                    using (var response = await SecurityReview.ConfirmAsync(admin, seen))
                        Assert.True(response.StatusCode == (changedSinceSeen ? HttpStatusCode.Conflict : HttpStatusCode.OK), Because($"見た後に変わった {changedSinceSeen} のに、確かめるのが {(int)response.StatusCode}"));
                    if (!changedSinceSeen) changedSinceConfirmed = false;
                    Did(changedSinceSeen ? "confirm-refused" : operation, false);
                    break;
                default:
                    _steps[^1] += "(-)"; // いまは行えない操作
                    return;
            }

            var diff = await SecurityReview.DiffAsync(w.A);
            SecurityReview.AssertNothingUnrecorded(diff, Because("正しい操作だけ") + "：");
            var changed = SecurityReview.Entries(diff).Count(e => SecurityReview.CategoryOf(e) != Difference.SelfApproval);
            if (diff["previous"] is not null) Assert.True(changedSinceConfirmed ? SecurityReview.Entries(diff).Count > 0 : changed == 0, Because($"最後に確かめた後に変わった {changedSinceConfirmed} のに、差が {changed} 件"));
            var loose = await StaffUsage.ScalarAsync(Root,
                """
                SELECT count(*) FROM access.permission_setting_change c LEFT JOIN access.staff_change_decision d
                  ON d.tenant_id = c.tenant_id AND d.change_request_id = c.change_request_id AND d.decided_by = c.approved_by AND d.requested_by = c.changed_by AND d.outcome = 'approved'
                WHERE c.tenant_id = @t AND d.change_request_id IS NULL
                """, ("t", w.Tenant.Id));
            Assert.True(loose is 0L, Because("決定と合わない権限の設定の変更がある"));
        }

        // 乱数だけに頼らず、守りたい順番も1つずつ流す：確かめた後の変更、見た後の変更、兼務の前後
        foreach (var operation in new[] { "confirm", "auth", "confirm-seen", "look", "confirm-seen", "request", "look", "suspend", "confirm-seen", "roles", "confirm", "allow", "resume", "stop", "confirm" }) await RunAsync(operation);
        while (setting is not null) await RunAsync("approve");
        while (roles is not null) await RunAsync("roles-approve");
        for (var i = 0; i < Steps; i++) await RunAsync(Operations[random.Next(Operations.Length)]);

        foreach (var operation in new[] { "auth", "request", "approve", "roles", "roles-approve", "suspend", "resume", "allow", "stop", "confirm", "confirm-seen", "confirm-refused" })
            Assert.True(_succeeded.GetValueOrDefault(operation) > 0, Because($"{operation} が1回も通っていない"));

        var value = (await SecuritySettings.ItemAsync(w.A, SecuritySettings.Registration))["value"]!.AsArray().Count;
        var last = (await PermissionChangesAsync(w.Tenant))[^1];
        Assert.True((value > 0) == (last.New == "[\"nurse\"]"), Because("今の設定と、最後に承認された設定が違う"));
        var (nurse, _) = await LoggedInAsync(w.Tenant, "test-nurse-09", Role.Nurse);
        Assert.Equal(value > 0 ? HttpStatusCode.Created : HttpStatusCode.Forbidden, await TryRegisterPatientAsync(nurse, 1));
    }
}
