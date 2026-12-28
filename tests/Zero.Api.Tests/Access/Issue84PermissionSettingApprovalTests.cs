using System.Net;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 権限の設定（職種に許す範囲を広げる・狭める設定）の変更が、申請と承認を通ること（#84 の実装F。docs/specs/staff-administration.md 11.3・4.3・4.4、SA-62・SA-11・SA-9、NFR-009 の2）。
/// 実装前の受入テスト。効いたかどうかは、設定の値だけでなく、看護師が患者を実際に登録できるかで見る。
/// </summary>
[Trait("Issue", "84")]
[Trait("Req", "SA-62")]
[Trait("Req", "NFR-009-2")]
public sealed class Issue84PermissionSettingApprovalTests : Issue84SecuritySettingsTestBase
{
    private const string Key = SecuritySettings.Registration;

    private static async Task<string> ValueAsync(Browser admin)
    {
        var item = await SecuritySettings.ItemAsync(admin, Key);
        return string.Join(",", StaffDirectoryApi.Names(item["value"])) + "/" + (long)item["revision"]!;
    }

    private Task<(Browser Browser, TestStaff Staff)> WorkingNurseAsync(TestTenant tenant) => LoggedInAsync(tenant, "test-nurse-01", Role.Nurse);

    // ---- 2人で変える ----

    [Fact]
    [Trait("Req", "SA-11")]
    public async Task SA62_a_change_takes_effect_only_after_another_admin_approves_it_and_the_history_names_both()
    {
        var w = await TwoAdminsAsync();
        var (nurse, _) = await WorkingNurseAsync(w.Tenant);
        var id = await RequestSettingAsync(w.Tenant, w.A, Key, "nurse");

        Assert.Equal(HttpStatusCode.Forbidden, await TryRegisterPatientAsync(nurse, 1)); // まだ広がっていない
        using (var own = await StaffApproval.ApproveAsync(w.A, id)) await StaffUsage.AssertProblemAsync(own, HttpStatusCode.Conflict, "needs-another-admin"); // 6.4：409 と、拒否の記録
        Assert.Equal(1, await DeniedCountAsync(w.Tenant, ApproveOperation, w.AStaff));
        Assert.Equal("/0", await ValueAsync(w.A));
        Assert.Empty(await PermissionChangesAsync(w.Tenant));
        Assert.Empty(await DecisionsAsync(w.Tenant));

        // 承認する人は、だれが・どの設定を・何から何に・なぜ変えたいかを見て決める
        var detail = await StaffApproval.DetailAsync(w.B, id);
        Assert.Equal(("permission_setting", StaffApproval.Pending, Key, SecuritySettings.Reason, true),
            ((string?)detail["kind"], (string?)detail["status"], (string?)detail["settingKey"], (string?)detail["reason"], (bool)detail["canApprove"]!));
        Assert.True(StaffApproval.ShowsPerson(detail["requester"], w.AStaff.User));
        Assert.Equal((0, "nurse"), (detail["before"]!["settingValue"]?.AsArray().Count ?? 0, string.Join(",", StaffDirectoryApi.Names(detail["after"]!["settingValue"]))));

        Clock.Advance(TimeSpan.FromMinutes(5));
        var approvedAt = Clock.GetUtcNow();
        await ApproveOkAsync(w.B, id);

        Assert.Equal("nurse/1", await ValueAsync(w.A));
        Assert.Equal(HttpStatusCode.Created, await TryRegisterPatientAsync(nurse, 1));
        var row = Assert.Single(await PermissionChangesAsync(w.Tenant));
        Assert.Equal((Key, 1L, w.AStaff.User.UserId, w.BStaff.User.UserId, "other_admin", id, SecuritySettings.Reason, approvedAt),
            (row.Key, row.Revision, row.ChangedBy, row.ApprovedBy, row.ApprovalKind, row.ChangeRequestId, row.Reason, row.ChangedAt));
        Assert.Equal((null, "[\"nurse\"]"), (row.Old, row.New));
        Assert.Equal((1, 1), (await AuditRowsAsync(w.Tenant, "staff.change_requested", await UserIdOf(w.AStaff), id), await AuditRowsAsync(w.Tenant, "staff.change_approved", await UserIdOf(w.BStaff), id)));
        Assert.Equal((1, 1), (await AuditRowsAsync(w.Tenant, SecuritySettings.Changed, await UserIdOf(w.BStaff), id), await AuditCountAsync(w.Tenant, SecuritySettings.Changed))); // 適用した人・申請を指す（13節）
        Assert.Empty(await StaffDirectoryApi.NoticesAsync((await LoggedInAsync(w.Tenant, "test-admin-03", Role.Admin)).Browser)); // 2人が関わった変更は、ほかの管理者に知らせない（9節）
    }

    [Fact]
    public async Task SA62_narrowing_a_permission_and_going_back_to_the_default_also_need_another_admin()
    {
        var w = await TwoAdminsAsync();
        var (nurse, _) = await WorkingNurseAsync(w.Tenant);
        await ChangeSettingByTwoAsync(w.Tenant, w.A, w.B, Key, "nurse");

        var narrow = await RequestSettingAsync(w.Tenant, w.B, Key);
        Assert.Equal(HttpStatusCode.Created, await TryRegisterPatientAsync(nurse, 1)); // 承認されるまで、できるまま
        await ApproveOkAsync(w.A, narrow);
        Assert.Equal(HttpStatusCode.Forbidden, await TryRegisterPatientAsync(nurse, 2));
        await ChangeSettingByTwoAsync(w.Tenant, w.A, w.B, Key, "nurse");

        using var response = await SecuritySettings.PutDefaultAsync(w.A, Key, 3);
        var toDefault = await StaffApproval.AcceptedIdAsync(response);
        Assert.Equal("nurse/3", await ValueAsync(w.A));
        await ApproveOkAsync(w.B, toDefault);
        Assert.Equal(("/4", "default"), (await ValueAsync(w.A), (string?)(await SecuritySettings.ItemAsync(w.A, Key))["source"]));
        Assert.Equal(HttpStatusCode.Forbidden, await TryRegisterPatientAsync(nurse, 2));
        Assert.Equal([1L, 2L, 3L, 4L], (await PermissionChangesAsync(w.Tenant)).Select(r => r.Revision));
    }

    // ---- 1人で変える（兼務） ----

    [Fact]
    [Trait("Req", "SA-12")]
    [Trait("Hazard", "HZ-803")]
    public async Task SA62_a_clinic_that_allows_self_approval_changes_it_alone_with_200_and_the_other_admins_are_told()
    {
        var w = await ClinicAsync();
        await ApproveOkAsync(w.B, await RequestSelfApprovalAsync(w.Tenant, w.A));
        var (nurse, _) = await LoggedInAsync(w.Tenant, "test-nurse-02", Role.Nurse);

        await SecuritySettings.PutOkAsync(w.A, Key, NurseNames); // 200 で、すぐ効く（守る変更ではない。ほかに管理者がいてもよい）

        Assert.Equal(HttpStatusCode.Created, await TryRegisterPatientAsync(nurse, 1));
        var row = Assert.Single(await PermissionChangesAsync(w.Tenant));
        Assert.Equal((w.AStaff.User.UserId, w.AStaff.User.UserId, "self"), (row.ChangedBy, row.ApprovedBy, row.ApprovalKind));
        var decision = Assert.Single(await DecisionsAsync(w.Tenant), d => d.RequestId == row.ChangeRequestId);
        Assert.Equal(("approved", "self"), (decision.Outcome, decision.ApprovalKind)); // 1人でも、申請と決定は残る

        foreach (var admin in new[] { w.B, w.C })
        {
            var notice = Assert.Single(await StaffDirectoryApi.NoticesAsync(admin), n => n.Kind == Notice.Permission);
            Assert.Equal((Notice.Admins, Key, row.Id), (notice.Audience, (string?)notice.Json["settingKey"], notice.Id));
            StaffDirectoryApi.AssertPerson(w.AStaff, notice.Json["performedBy"], "変えた人");
        }

        Assert.DoesNotContain(await StaffDirectoryApi.NoticesAsync(w.A), n => n.Kind == Notice.Permission);
    }

    // ---- 効かせない ----

    [Theory]
    [InlineData("reject")]
    [InlineData("withdraw")]
    [InlineData("expire")]
    [InlineData("setting-moved")]
    [InlineData("requester-suspended")]
    [Trait("Req", "SA-14")]
    public async Task SA62_a_request_that_was_closed_or_went_out_of_date_can_never_be_applied(string how)
    {
        var w = await TwoAdminsAsync();
        var id = await RequestSettingAsync(w.Tenant, w.A, Key, "nurse");
        var b = w.B;
        string? code = null;
        switch (how)
        {
            case "reject":
                using (var response = await StaffApproval.RejectAsync(w.B, id)) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                break;
            case "withdraw":
                using (var response = await StaffApproval.WithdrawAsync(w.A, id)) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                break;
            case "expire":
                Clock.Advance(StaffApproval.Lifetime);
                b = await LoginAgainOkAsync(w.BStaff.User);
                code = StaffApproval.Expired;
                break;
            case "setting-moved":
                await WritePermissionSettingDirectAsync(w.Tenant, Key, "[]"); // 申請の後に、設定の版番号が進んだ
                code = StaffApproval.Stale;
                break;
            default:
                await StaffUsage.SuspendOkAsync(Root, w.B, w.AStaff.StaffId);
                await StaffUsage.ResumeOkAsync(Root, w.B, w.AStaff.StaffId);
                code = StaffApproval.RequesterChanged;
                break;
        }

        var before = await ValueAsync(b);
        using (var response = await StaffApproval.ApproveAsync(b, id))
        {
            if (code is null) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            else await StaffUsage.AssertProblemAsync(response, HttpStatusCode.Conflict, code);
        }

        Assert.Equal(before, await ValueAsync(b));
        Assert.Empty(await PermissionChangesAsync(w.Tenant));
        Assert.DoesNotContain(await DecisionsAsync(w.Tenant), d => d.Outcome == "approved");
        Assert.Equal(0, await AuditCountAsync(w.Tenant, SecuritySettings.Changed));
        await ChangeSettingByTwoAsync(w.Tenant, b, await AnotherAdminAsync(w), Key, "nurse"); // 対照：出し直せば通る
        Assert.StartsWith("nurse/", await ValueAsync(b), StringComparison.Ordinal);
    }

    private async Task<Browser> AnotherAdminAsync(Admins w) => (await LoggedInAsync(w.Tenant, "test-admin-03", Role.Admin)).Browser;

    [Fact]
    [Trait("Req", "SA-19")]
    public async Task SA62_sending_the_same_change_twice_is_one_request_and_a_different_one_waits_for_its_turn()
    {
        var w = await TwoAdminsAsync();
        var id = await RequestSettingAsync(w.Tenant, w.A, SecuritySettings.DelegatedRecord, "nurse");

        using (var again = await SecuritySettings.PutAsync(w.A, SecuritySettings.DelegatedRecord, NurseNames, 0)) Assert.Equal(id, await StaffApproval.AcceptedIdAsync(again));
        using (var wider = await SecuritySettings.PutAsync(w.A, SecuritySettings.DelegatedRecord, NurseAndClerk, 0)) await StaffUsage.AssertProblemAsync(wider, HttpStatusCode.Conflict, "change-pending");
        using (var byOther = await SecuritySettings.PutAsync(w.B, SecuritySettings.DelegatedRecord, NurseNames, 0)) await StaffUsage.AssertProblemAsync(byOther, HttpStatusCode.Conflict, "change-pending");
        Assert.Single(await RequestsAsync(w.Tenant));

        var otherKey = await RequestSettingAsync(w.Tenant, w.A, Key, "nurse"); // 別の設定の申請は、並んで待てる
        await ApproveOkAsync(w.B, otherKey);
        Assert.Equal(StaffApproval.Pending, await StaffApproval.StatusAsync(w.B, id)); // 別の設定の変更では、期限切れ・変わったにならない
        Assert.Equal([Key], (await PermissionChangesAsync(w.Tenant)).Select(r => r.Key));
        Assert.Equal(0, (long)(await SecuritySettings.ItemAsync(w.A, SecuritySettings.DelegatedRecord))["revision"]!); // 承認した設定と、効いた設定が同じ
        await ApproveOkAsync(w.B, id);
    }

    [Fact]
    [Trait("Req", "SA-15")]
    public async Task SA62_two_approvals_at_once_apply_the_change_once()
    {
        var w = await TwoAdminsAsync();
        var c = await AnotherAdminAsync(w);
        var id = await RequestSettingAsync(w.Tenant, w.A, Key, "nurse");

        var responses = await InOrderAsync(w.Tenant, () => StaffApproval.ApproveAsync(w.B, id), () => StaffApproval.ApproveAsync(w.B, id), () => StaffApproval.ApproveAsync(c, id));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode));
        foreach (var response in responses) response.Dispose();
        Assert.Equal("nurse/1", await ValueAsync(w.A));
        Assert.Equal(w.BStaff.User.UserId, Assert.Single(await PermissionChangesAsync(w.Tenant)).ApprovedBy);
        Assert.Single(await DecisionsAsync(w.Tenant));
        Assert.Equal(1, await AuditCountAsync(w.Tenant, SecuritySettings.Changed));
    }

    [Theory]
    [InlineData("suspend", true)]
    [InlineData("remove-factor", true)]
    [InlineData("suspend", false)]
    [Trait("Req", "SA-15")]
    public async Task SA62_an_admin_who_lost_their_standing_while_waiting_changes_nothing_and_leaves_no_request(string lost, bool dual)
    {
        // ロックを取った後に、操作した人を読み直す（7.1・6.4）。兼務の医療機関では、1回の要求で適用まで進むので、読み直しがなければ、止められた人が権限を広げられる
        var w = await ClinicAsync();
        if (dual) await ApproveOkAsync(w.B, await RequestSelfApprovalAsync(w.Tenant, w.A));
        var before = await SettingsSnapshotAsync(w.Tenant);
        var denied = await DeniedCountAsync(w.Tenant, SettingsOperation, w.BStaff);

        var responses = await InOrderAsync(w.Tenant,
            () => lost == "suspend" ? StaffUsage.SendAsync(w.A, w.BStaff.StaffId, StaffUsage.Suspended, 0) : RemoveFactorAsync(w.A, w.BStaff),
            () => SecuritySettings.PutAsync(w.B, Key, NurseNames, 0));

        Assert.True(responses[0].IsSuccessStatusCode, $"先の操作が {(int)responses[0].StatusCode}");
        await AssertForbiddenAsync(responses[1], "待つ間に資格を失った人の、権限の設定の変更");
        foreach (var response in responses) response.Dispose();
        Assert.Equal(before, await SettingsSnapshotAsync(w.Tenant)); // 設定・申請・決定・履歴・監査のどれも変わらない
        Assert.Equal(denied + 1, await DeniedCountAsync(w.Tenant, SettingsOperation, w.BStaff));

        using var control = await SecuritySettings.PutAsync(w.A, Key, NurseNames, 0); // 対照：同じ要求が、資格のある人なら通る
        Assert.Equal(dual ? HttpStatusCode.OK : HttpStatusCode.Accepted, control.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SA62_a_change_that_cannot_be_audited_leaves_nothing_and_works_afterwards(bool dual)
    {
        var w = await TwoAdminsAsync();
        if (dual) await ApproveOkAsync(w.B, await RequestSelfApprovalAsync(w.Tenant, w.A));
        var id = dual ? Guid.Empty : await RequestSettingAsync(w.Tenant, w.A, Key, "nurse");
        var before = await SettingsSnapshotAsync(w.Tenant);
        Task<HttpResponseMessage> Send() => dual ? SecuritySettings.PutAsync(w.A, Key, NurseNames, 0) : StaffApproval.ApproveAsync(w.B, id);

        await using (await HoldAuditLockAsync(w.Tenant))
        {
            using var failed = await Send();
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        }

        Assert.Equal(before, await SettingsSnapshotAsync(w.Tenant));
        using (var again = await Send()) Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal("nurse/1", await ValueAsync(w.A));
    }

    // ---- 断る ----

    [Fact]
    [Trait("Req", "SA-9")]
    public async Task SA62_people_without_the_permission_and_invalid_values_leave_no_request()
    {
        var w = await TwoAdminsAsync();
        var (nurse, nurseStaff) = await WorkingNurseAsync(w.Tenant);
        var before = await SettingsSnapshotAsync(w.Tenant);

        using (var response = await SecuritySettings.PutAsync(nurse, Key, NurseNames, 0)) await AssertForbiddenAsync(response, "看護師が自分の範囲を広げる");
        Assert.Equal(1, await DeniedCountAsync(w.Tenant, SettingsOperation, nurseStaff));
        // 表で「×」の職種（管理栄養士・管理者）、正しい職種との混ぜ書き、重なり、知らない職種、型の違い
        foreach (var value in new object[] { new[] { "dietitian" }, new[] { "admin" }, new[] { "nurse", "dietitian" }, new[] { "nurse", "admin" }, new[] { "nurse", "nurse" }, new[] { "nobody" }, new[] { "NURSE" }, "nurse", true, 1, new { nurse = true } })
        {
            using var response = await SecuritySettings.PutAsync(w.A, Key, value, 0);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{System.Text.Json.JsonSerializer.Serialize(value)} が {(int)response.StatusCode}");
        }

        using (var noReason = await SecuritySettings.PutAsync(w.A, Key, NurseNames, 0, " ")) Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        using (var stale = await SecuritySettings.PutAsync(w.A, Key, NurseNames, 3)) Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using (var forged = await w.A.SendAsync(HttpMethod.Put, AuthzApi.Setting(Key), new { value = NurseNames, useDefault = false, expectedRevision = 0, reason = "試験" }, withAntiforgery: false))
            Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.Equal(before, await SettingsSnapshotAsync(w.Tenant));

        var id = await RequestSettingAsync(w.Tenant, w.A, Key, "nurse"); // 対照。看護師は、自分の範囲が広がる申請を承認も却下もできない
        using (var response = await StaffApproval.ApproveAsync(nurse, id)) await AssertForbiddenAsync(response, "看護師の承認");
        Assert.Empty(await DecisionsAsync(w.Tenant));
    }

    [Fact]
    public async Task SA62_a_role_that_is_allowed_from_the_start_is_accepted_and_widens_nobody()
    {
        // 患者の登録は、医事職員にはもともとできる（表の「○」）。その職種だけの値も受け付け、広げるのは候補（「△」）の職種だけ（authorization.md 4節）
        var w = await TwoAdminsAsync();
        var (nurse, _) = await WorkingNurseAsync(w.Tenant);
        var (clerk, _) = await LoggedInAsync(w.Tenant, "test-clerk-01", Role.Clerk);

        await ChangeSettingByTwoAsync(w.Tenant, w.A, w.B, Key, "clerk");

        Assert.Equal("[\"clerk\"]", Assert.Single(await PermissionChangesAsync(w.Tenant)).New);
        Assert.Equal(HttpStatusCode.Forbidden, await TryRegisterPatientAsync(nurse, 1));
        Assert.Equal(HttpStatusCode.Created, await TryRegisterPatientAsync(clerk, 1));
        Assert.EndsWith("/1", await ValueAsync(w.A), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SA-9")]
    [Trait("Req", "NFR-007")]
    public async Task SA62_SA9_an_admin_of_another_clinic_can_neither_see_nor_decide_the_request_and_is_not_affected_by_it()
    {
        var w = await TwoAdminsAsync();
        var other = await TwoAdminsAsync("kakuu-85", "架空八五医院");
        var (nurse, _) = await WorkingNurseAsync(other.Tenant);
        var id = await RequestSettingAsync(w.Tenant, w.A, Key, "nurse");

        foreach (var send in new Func<Task<HttpResponseMessage>>[] { () => StaffApproval.ApproveAsync(other.A, id), () => StaffApproval.RejectAsync(other.A, id), () => other.A.GetAsync(StaffApproval.DetailPath(id)) })
        {
            using var response = await send();
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        Assert.Empty(await StaffApproval.ListAsync(other.A));
        await ApproveOkAsync(w.B, id);
        Assert.Equal(("nurse/1", "/0"), (await ValueAsync(w.A), await ValueAsync(other.A)));
        Assert.Equal(HttpStatusCode.Forbidden, await TryRegisterPatientAsync(nurse, 1));
        Assert.Empty(await PermissionChangesAsync(other.Tenant));
    }
}
