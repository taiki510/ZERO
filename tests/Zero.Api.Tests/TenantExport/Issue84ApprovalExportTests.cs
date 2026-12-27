using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Access;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 申請・決定・職種の承認の書き出しと取り込み（#84 の実装B。SA-70 のうち実装Bの分。docs/specs/staff-administration.md 14節）。実装前の受入テスト。
/// 確かめていないこと（後の実装の分）：API で登録した人（実装C）、運用者のコマンドで戻した人（実装D）、権限の設定の申請を API で作ること（実装F。ここでは行を DB に直接入れて、取り込みが拒まないことだけを見る）。
/// 推測：ファイルは access/staff_change_request.ndjson・access/staff_change_decision.ndjson、項目名は 5.3・5.4 の列の名前を camelCase にしたもの（ほかの種類と同じ付け方）。
/// 拒む規則の符号の名前は設計メモにないので、「規則の符号つきで拒まれ、何も入らない」ことを見る。
/// </summary>
[Trait("Issue", "84")]
public sealed class Issue84ApprovalExportTests : TenantExportTestBase
{
    private const string UserFile = "access/user.ndjson";
    private const string StaffFile = "access/staff.ndjson";
    private const string RoleFile = "access/staff_role_change.ndjson";
    private const string UsageFile = "access/user_usage_change.ndjson";
    private const string RequestFile = "access/staff_change_request.ndjson";
    private const string DecisionFile = "access/staff_change_decision.ndjson";

    /// <summary>申請と承認を足す直前の形の版（tenant-export.md 5.4節。版36が実装A、版37が #550 の D、版38が申請と承認）。</summary>
    private const int VersionBeforeApproval = 37;

    private const string NobodyId = "d0000000-0000-4000-8000-0000000000d0";
    private const string Secret = "本人の家庭の事情のため（試験）"; // 理由は自由記述。断りの出力に出してはいけない

    private static readonly string[] ApprovalFields = ["changeRequestId", "approvedBy", "approvalKind"];

    private static readonly string[] Snapshots =
    [
        "SELECT (to_jsonb(r) - 'tenant_id')::text FROM access.staff_change_request r WHERE tenant_id = @t ORDER BY id",
        "SELECT (to_jsonb(d) - 'tenant_id')::text FROM access.staff_change_decision d WHERE tenant_id = @t ORDER BY change_request_id",
        "SELECT (to_jsonb(c) - 'tenant_id' - 'id')::text FROM access.staff_role_change c WHERE tenant_id = @t ORDER BY id",
        "SELECT (to_jsonb(u) - 'tenant_id')::text FROM access.user_usage_change u WHERE tenant_id = @t ORDER BY user_id, revision",
        "SELECT concat_ws('|', id, array_to_string(roles, ','), roles_revision) FROM access.staff WHERE tenant_id = @t ORDER BY id",
    ];

    private sealed record Seed(TestTenant Tenant, TestStaff A, TestStaff B, TestStaff Applied, TestStaff Waiting, TestStaff Demoted, TestStaff DisabledAdmin, Guid AppliedRequest, Guid DisableRequest, Guid Pending);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<Guid> RequestAsync(Browser admin, TestStaff target, params Role[] roles)
    {
        using var response = await StaffApproval.PutRolesAsync(admin, target.StaffId, (await StaffApproval.RolesAsync(Root, target.StaffId)).Revision, Secret, roles);
        return await StaffApproval.AcceptedIdAsync(response);
    }

    private async Task<Guid> RequestUsageAsync(Browser admin, TestStaff target, string status)
    {
        using var response = await StaffUsage.SendAsync(admin, target.StaffId, status, (await StaffUsage.StateAsync(Root, target.StaffId)).Revision, Secret);
        return await StaffApproval.AcceptedIdAsync(response);
    }

    private static async Task OkAsync(Task<HttpResponseMessage> sending)
    {
        using var response = await sending;
        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NoContent, $"準備の操作が {(int)response.StatusCode}：{await response.Content.ReadAsStringAsync(Token)}");
    }

    private async Task<Browser> LoginAsync(TestUser user)
    {
        Clock.Advance(TimeSpan.FromSeconds(30));
        var browser = NewBrowser();
        await OkAsync(browser.LoginAsync(user, Clock.GetUtcNow()));
        return browser;
    }

    /// <summary>
    /// 14節の状態のうち実装Bで作れるものの全部：期限切れ・申請者が降格した・却下・取り下げ・適用済みの職種・無効になった管理者・無効から戻った人・停止中の人・
    /// 承認済みの兼務・兼務で自分が承認した職種・承認済みの権限の設定・承認待ち（資格情報の版が 0 でない申請者のものも）。
    /// </summary>
    private async Task<Seed> SeedAsync()
    {
        var tenant = await CreateTenantAsync("kakuu-84", "架空八四医院");
        var (a, aStaff) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        var bStaff = await CreateStaffAsync(tenant, "test-admin-02", "架空 管理二", Role.Admin);
        var staff = new List<TestStaff>();
        for (var i = 1; i <= 9; i++) staff.Add(await CreateStaffAsync(tenant, $"test-nurse-{i:00}", $"架空 看護{i}", Role.Nurse));
        var demoted = await CreateStaffAsync(tenant, "test-admin-03", "架空 管理三", Role.Admin);
        var disabledAdmin = await CreateStaffAsync(tenant, "test-admin-04", "架空 管理四", Role.Admin);

        await RequestAsync(a, staff[0], Role.Clerk); // 期限切れになる
        Clock.Advance(StaffApproval.Lifetime + TimeSpan.FromDays(1));
        a = await LoginAsync(aStaff.User);
        var b = await LoginAsync(bStaff.User);
        await OkAsync(b.PostAsync(AuthApi.ChangePassword, new { currentPassword = Password, newPassword = NewOne })); // B の資格情報の版を1にする
        b = await LoginAsync(bStaff.User with { Password = NewOne });
        var c = await LoginAsync(demoted.User);

        await RequestAsync(c, staff[1], Role.Nurse, Role.Admin); // 申請した C が降格する
        await OkAsync(StaffApproval.ApproveAsync(b, await RequestAsync(a, demoted, Role.Clerk)));
        await OkAsync(StaffApproval.RejectAsync(b, await RequestAsync(a, staff[2], Role.Clerk), Secret));
        await OkAsync(StaffApproval.WithdrawAsync(a, await RequestAsync(a, staff[2], Role.Clerk)));
        var applied = await RequestAsync(a, staff[3], Role.Nurse, Role.Clerk);
        await OkAsync(StaffApproval.ApproveAsync(b, applied));
        var disable = await RequestUsageAsync(a, disabledAdmin, StaffUsage.Disabled);
        await OkAsync(StaffApproval.ApproveAsync(b, disable));
        await StaffUsage.DisableOkAsync(Root, a, staff[4].StaffId);
        await OkAsync(StaffApproval.ApproveAsync(b, await RequestUsageAsync(a, staff[4], StaffUsage.Active)));
        await StaffUsage.SuspendOkAsync(Root, a, staff[5].StaffId);
        await RequestAsync(b, staff[7], Role.Clerk); // 守る変更でない申請の承認待ち。兼務を許した後だと、すぐ適用されて（200）承認待ちにならない（4.4）
        using (var policy = await StaffApproval.PutPolicyAsync(a, true, 0)) await OkAsync(StaffApproval.ApproveAsync(b, await StaffApproval.AcceptedIdAsync(policy)));
        await ExecAsync(Root.Database,
            """
            WITH r AS (
                INSERT INTO access.staff_change_request
                    (id, tenant_id, kind, setting_key, base_setting_revision, requested_setting_value, reason, requester_usage_revision, requester_roles_revision, requester_credential_revision, requested_by, requested_at, expires_at)
                SELECT gen_random_uuid(), @t, 'permission_setting', 'staff.patient_registration_roles', 0, '["nurse"]'::jsonb, '試験', 0, 0, 0, @a, now(), now() + interval '7 days' FROM generate_series(1, 2)
                RETURNING id)
            SELECT count(*) FROM r
            """, ("t", tenant.Id), ("a", await StaffUsage.UserIdAsync(Root, aStaff.StaffId)));
        await ExecAsync(Root.Database,
            """
            INSERT INTO access.staff_change_decision (tenant_id, change_request_id, outcome, requested_by, decided_by, decided_at, approval_kind)
            SELECT tenant_id, id, 'approved', requested_by, @b, now(), 'other_admin' FROM access.staff_change_request WHERE tenant_id = @t AND kind = 'permission_setting' ORDER BY id LIMIT 1
            """, ("t", tenant.Id), ("b", await StaffUsage.UserIdAsync(Root, bStaff.StaffId)));
        var pending = await RequestAsync(a, staff[6], Role.Nurse, Role.Admin);
        await OkAsync(StaffApproval.PutRolesAsync(a, staff[8].StaffId, 0, Secret, Role.Clerk)); // 兼務なので、自分で承認してすぐ適用される
        return new Seed(tenant, aStaff, bStaff, staff[3], staff[6], demoted, disabledAdmin, applied, disable, pending);
    }

    private static async Task<List<string>> ApprovalRowsAsync(TestDatabase db, Guid tenant)
    {
        var all = new List<string>();
        foreach (var sql in Snapshots) all.AddRange(await TextsAsync(db, sql, ("t", tenant)));
        return all;
    }

    [Fact]
    [Trait("Req", "SA-70")]
    [Trait("Req", "NFR-009-2")]
    public async Task SA70_part_B_requests_decisions_and_approved_histories_survive_the_round_trip_but_the_old_requests_cannot_be_approved()
    {
        var s = await SeedAsync();
        var before = await ApprovalRowsAsync(Root.Database, s.Tenant.Id);
        Assert.Equal(2, before.Count(r => r.Contains("\"approval_kind\": \"self\"", StringComparison.Ordinal))); // 自分で承認した決定と、その職種の履歴も往復に入っている
        var folder = await ExportOkAsync(s.Tenant);
        var target = await NewTargetAsync();

        await ImportOkAsync(target, folder);

        Assert.Equal(before, await ApprovalRowsAsync(target.Database, s.Tenant.Id));
        var again = await ExportOkAsync(s.Tenant, target.Database);
        foreach (var file in new[] { RequestFile, DecisionFile, UsageFile, StaffFile }) Assert.Equal(LinesOf(folder, file), LinesOf(again, file));
        Assert.Equal((false, 0), await StaffApproval.PolicyAsync(target.Root, s.Tenant.Id)); // 兼務は書き出さない。取り込んだ先は「許さない」から始まる

        // 管理者2人が入れるようになっても、前の承認待ちの申請は承認できない。出し直せば承認できる
        var (a, _) = await ReissueAndLoginAsync(target, s.Tenant, s.A.User.UserId, s.A.User.DisplayName);
        var (b, _) = await ReissueAndLoginAsync(target, s.Tenant, s.B.User.UserId, s.B.User.DisplayName);
        Assert.Empty(await StaffApproval.ListAsync(b, StaffApproval.Pending));
        using (var old = await StaffApproval.ApproveAsync(b, s.Pending)) await StaffUsage.AssertProblemAsync(old, HttpStatusCode.Conflict, StaffApproval.RequesterChanged);
        Assert.Equal(("nurse", 0), await StaffApproval.RolesAsync(target.Root, s.Waiting.StaffId));
        using var renewed = await StaffApproval.PutRolesAsync(a, s.Applied.StaffId, 1, Secret, Role.Nurse); // 取り込んだ版番号の続きから変えられる
        await OkAsync(StaffApproval.ApproveAsync(b, await StaffApproval.AcceptedIdAsync(renewed)));
        Assert.Equal(("nurse", 2), await StaffApproval.RolesAsync(target.Root, s.Applied.StaffId));
    }

    [Fact]
    [Trait("Req", "SA-70")]
    public async Task SA70_part_B_an_export_of_the_version_before_approvals_is_read_with_its_role_changes_marked_as_older()
    {
        var tenant = await CreateTenantAsync("kakuu-84", "架空八四医院");
        var (a, aStaff) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        var (b, _) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        await OkAsync(StaffApproval.ApproveAsync(b, await RequestAsync(a, nurse, Role.Nurse, Role.Clerk)));
        await OkAsync(StaffApproval.ApproveAsync(b, await RequestAsync(a, nurse, Role.Clerk)));
        var folder = await ExportOkAsync(tenant);
        MakeVersionBeforeApproval(folder);
        var target = await NewTargetAsync();

        await ImportOkAsync(target, folder);

        Assert.Equal(("clerk", 2), await StaffApproval.RolesAsync(target.Root, nurse.StaffId));
        var history = await StaffApproval.RoleHistoryAsync(target.Root, nurse.StaffId);
        Assert.Equal(["nurse→clerk,nurse", "clerk,nurse→clerk"], history.Select(h => $"{h.Before}→{h.After}"));
        Assert.All(history, h => Assert.Equal(("before_approval", (Guid?)null, (Guid?)null), (h.ApprovalKind, h.ChangeRequestId, h.ApprovedBy)));
        Assert.Empty(await StaffApproval.RequestsAsync(target.Root, tenant.Id));
        await ReissueAndLoginAsync(target, tenant, aStaff.User.UserId, aStaff.User.DisplayName);
    }

    /// <summary>今の書き出しから申請・決定と承認の項目を除き、足す前の形の版に直す。</summary>
    private static void MakeVersionBeforeApproval(string folder)
    {
        Issue345FormatVersionTests.MakeVersion38(folder); // 後の版で足した登録した人（#84 の実装C、版39）を先に除き、申請と承認だけの違いにする（実装Cの PR で足した）
        foreach (var file in new[] { RequestFile, DecisionFile }) File.Delete(Path.Combine(folder, file));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = VersionBeforeApproval;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => (string?)f!["path"] is RequestFile or DecisionFile).ToList()) files.Remove(entry);
        });
        Rewrite(folder, StaffFile, rows => Without(rows, "rolesRevision"));
        Rewrite(folder, RoleFile, rows => Without(rows, ApprovalFields));
    }

    private static List<JsonObject> Without(List<JsonObject> rows, params string[] fields)
    {
        foreach (var row in rows)
            foreach (var field in fields) Assert.True(row.Remove(field), $"書き出しに {field} がない");
        return rows;
    }

    [Theory]
    [InlineData("history-of-a-rejected-request")]
    [InlineData("history-without-a-decision")]
    [InlineData("history-by-another-approver")]
    [InlineData("history-by-another-requester")]
    [InlineData("history-without-an-approver")]
    [InlineData("approved-request-without-its-role-change")]
    [InlineData("approved-disabling-turned-into-a-rejection")]
    [InlineData("self-approval-by-another-person")]
    [InlineData("approver-without-the-admin-role")]
    [InlineData("two-decisions")]
    [InlineData("two-requests-with-one-id")]
    [InlineData("requester-usage-revision-from-the-future")]
    [InlineData("requester-roles-revision-from-the-future")]
    [InlineData("requester-credential-revision-from-the-future")]
    [InlineData("roles-revision-differs-from-the-history")]
    [InlineData("roles-differ-from-the-history")]
    [InlineData("unknown-kind")]
    [InlineData("target-not-in-the-export")]
    [InlineData("requester-not-in-the-export")]
    [Trait("Req", "SA-70")]
    [Trait("Req", "SA-11")]
    [Trait("Req", "NFR-009-2")]
    public async Task SA70_part_B_an_export_whose_approvals_do_not_fit_together_is_rejected_with_a_rule_and_nothing_is_written(string tamper)
    {
        var s = await SeedAsync();
        var folder = Clone(await ExportOkAsync(s.Tenant));
        var (applied, disable, pending) = (s.AppliedRequest.ToString(), s.DisableRequest.ToString(), s.Pending.ToString());
        var nurseUser = (await StaffUsage.UserIdAsync(Root, s.Waiting.StaffId)).ToString();
        var otherAdmin = (await StaffUsage.UserIdAsync(Root, s.DisabledAdmin.StaffId)).ToString();
        var staffId = s.Applied.StaffId.ToString();

        void Edit(string file, string key, string value, Action<JsonObject> edit) => Rewrite(folder, file, rows =>
        {
            edit(rows.Single(r => (string?)r[key] == value));
            return rows;
        });
        void Copy(string file, string key, string value) => Rewrite(folder, file, rows =>
        {
            var at = rows.FindIndex(r => (string?)r[key] == value);
            rows.Insert(at + 1, rows[at].DeepClone().AsObject());
            return rows;
        });
        void Remove(string file, string key, string value) => Rewrite(folder, file, rows =>
        {
            Assert.Equal(1, rows.RemoveAll(r => (string?)r[key] == value));
            return rows;
        });
        static void Reject(JsonObject decision)
        {
            decision["outcome"] = "rejected";
            decision["approvalKind"] = null;
            decision["reason"] = Secret;
        }

        switch (tamper)
        {
            case "history-of-a-rejected-request": Edit(DecisionFile, "changeRequestId", applied, Reject); break;
            case "history-without-a-decision": Remove(DecisionFile, "changeRequestId", applied); break;
            case "history-by-another-approver": Edit(RoleFile, "changeRequestId", applied, r => r["approvedBy"] = otherAdmin); break;
            case "history-by-another-requester": Edit(RoleFile, "changeRequestId", applied, r => r["changedBy"] = otherAdmin); break;
            case "history-without-an-approver": Edit(RoleFile, "changeRequestId", applied, r => r["approvedBy"] = null); break;
            case "approved-request-without-its-role-change": // 職員の今の状態も、履歴がなかった形にそろえる
                Remove(RoleFile, "changeRequestId", applied);
                Edit(StaffFile, "id", staffId, r =>
                {
                    r["roles"] = new JsonArray("nurse");
                    r["rolesRevision"] = 0;
                });
                break;
            case "approved-disabling-turned-into-a-rejection": Edit(DecisionFile, "changeRequestId", disable, Reject); break;
            case "self-approval-by-another-person":
                Edit(DecisionFile, "changeRequestId", applied, r => r["approvalKind"] = "self");
                Edit(RoleFile, "changeRequestId", applied, r => r["approvalKind"] = "self");
                break;
            case "approver-without-the-admin-role":
                Edit(DecisionFile, "changeRequestId", applied, r => r["decidedBy"] = nurseUser);
                Edit(RoleFile, "changeRequestId", applied, r => r["approvedBy"] = nurseUser);
                break;
            case "two-decisions": Copy(DecisionFile, "changeRequestId", applied); break;
            case "two-requests-with-one-id": Copy(RequestFile, "id", pending); break;
            case "requester-usage-revision-from-the-future": Edit(RequestFile, "id", pending, r => r["requesterUsageRevision"] = 5); break;
            case "requester-roles-revision-from-the-future": Edit(RequestFile, "id", pending, r => r["requesterRolesRevision"] = 5); break;
            case "requester-credential-revision-from-the-future": Edit(RequestFile, "id", pending, r => r["requesterCredentialRevision"] = 5); break; // 通すと、版が追いついたときに承認待ちへ戻る
            case "roles-revision-differs-from-the-history": Edit(StaffFile, "id", staffId, r => r["rolesRevision"] = 2); break;
            case "roles-differ-from-the-history": Edit(StaffFile, "id", staffId, r => r["roles"] = new JsonArray("physician")); break;
            case "unknown-kind": Edit(RequestFile, "id", pending, r => r["kind"] = "grant"); break;
            case "target-not-in-the-export": Edit(RequestFile, "id", pending, r => r["staffId"] = NobodyId); break;
            default: Edit(RequestFile, "id", pending, r => r["requestedBy"] = NobodyId); break;
        }

        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);

        Assert.True(exit == 1, $"{tamper} が拒まれない（{exit}）");
        Assert.Contains("規則", output, StringComparison.Ordinal);
        Assert.Contains("access/", output, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, output, StringComparison.Ordinal);
        Assert.DoesNotContain(s.Applied.User.DisplayName, output, StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM access.user_account WHERE tenant_id = @t", ("t", s.Tenant.Id)));
    }

    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(int.MaxValue - 1)]
    [InlineData(int.MaxValue - 1000)]
    [Trait("Req", "SA-70")]
    public async Task SA70_a_credential_revision_that_leaves_no_room_for_later_changes_is_rejected_on_import(int revision)
    {
        // #1257 のセキュリティの推奨 R1：上限の近くを受け付けると、その後の再発行や再設定で版を進められず、正しく使った医療機関の書き出しが戻せなくなる
        var (folder, tenant, _) = await WithCredentialRevisionAsync(revision);
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit == 1, $"{revision} が拒まれない");
        Assert.Contains("規則", output, StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM access.user_account WHERE tenant_id = @t", ("t", tenant.Id)));
    }

    [Fact]
    [Trait("Req", "SA-70")]
    public async Task SA70_a_large_but_reachable_credential_revision_goes_through_import_reissue_export_and_import_again()
    {
        var (folder, tenant, admin) = await WithCredentialRevisionAsync(1000);
        var first = await NewTargetAsync();
        await ImportOkAsync(first, folder);
        await ReissueAndLoginAsync(first, tenant, admin.User.UserId, admin.User.DisplayName);
        Assert.Equal(1002, (await StaffUsage.StateAsync(first.Root, admin.StaffId)).CredentialRevision); // 取り込みで1、再発行で1
        var second = await NewTargetAsync();
        await ImportOkAsync(second, await ExportOkAsync(tenant, first.Database));
        Assert.Equal(1003, (await StaffUsage.StateAsync(second.Root, admin.StaffId)).CredentialRevision);
    }

    private async Task<(string Folder, TestTenant Tenant, TestStaff Admin)> WithCredentialRevisionAsync(int revision)
    {
        var tenant = await CreateTenantAsync("kakuu-84", "架空八四医院");
        var admin = await CreateStaffAsync(tenant, "test-admin-01", "架空 管理一", Role.Admin);
        var folder = Clone(await ExportOkAsync(tenant));
        Rewrite(folder, UserFile, rows =>
        {
            Assert.Single(rows)["credentialRevision"] = revision;
            return rows;
        });
        return (folder, tenant, admin);
    }
}
