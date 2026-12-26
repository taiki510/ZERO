using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Access;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 申請・決定・承認を持つ履歴の取り込みで、実装で決めた規則（#84 の実装B。docs/specs/staff-administration.md 21.2、tenant-export.md 34節）。
/// 受入テスト（Issue84ApprovalExportTests）は符号の名前を見ないので、当たった規則の符号と項目まで照らす。実装者が書いた。
/// </summary>
[Trait("Issue", "84")]
[Trait("Req", "SA-70")]
public sealed class Issue84ApprovalImportRulesTests : TenantExportTestBase
{
    private const string UserFile = "access/user.ndjson";
    private const string StaffFile = "access/staff.ndjson";
    private const string RoleFile = "access/staff_role_change.ndjson";
    private const string RequestFile = "access/staff_change_request.ndjson";
    private const string DecisionFile = "access/staff_change_decision.ndjson";

    private sealed record Seed(TestTenant Tenant, TestStaff A, TestStaff B, TestStaff Nurse, Guid Request);

    /// <summary>看護師に医事の職種を足し（承認済み）、続けて看護師の職種を外した（承認済み）医療機関。</summary>
    private async Task<Seed> SeedAsync()
    {
        var tenant = await CreateTenantAsync("kakuu-84", "架空八四医院");
        var (a, aStaff) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        var (b, bStaff) = await LoggedInAsync(tenant, "test-admin-02", Role.Admin);
        var nurse = await CreateStaffAsync(tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        var first = await ChangeAsync(a, b, nurse, 0, Role.Nurse, Role.Clerk);
        await ChangeAsync(a, b, nurse, 1, Role.Clerk);
        return new Seed(tenant, aStaff, bStaff, nurse, first);
    }

    private static async Task<Guid> ChangeAsync(Browser a, Browser b, TestStaff target, int revision, params Role[] roles)
    {
        using var response = await StaffApproval.PutRolesAsync(a, target.StaffId, revision, StaffApproval.Reason, roles);
        var id = await StaffApproval.AcceptedIdAsync(response);
        using var approved = await StaffApproval.ApproveAsync(b, id);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        return id;
    }

    [Fact]
    public async Task A_history_whose_clock_went_back_is_not_rejected_because_the_order_is_the_number_not_the_time()
    {
        var s = await SeedAsync();
        await ExecAsync(Root.Database,
            "UPDATE access.staff_role_change SET changed_at = changed_at - interval '1 hour' WHERE id = (SELECT max(id) FROM access.staff_role_change WHERE staff_id = @s)", ("s", s.Nurse.StaffId));
        var target = await NewTargetAsync();
        await ImportOkAsync(target, await ExportOkAsync(s.Tenant));
        Assert.Equal(["nurse→clerk,nurse", "clerk,nurse→clerk"], (await StaffApproval.RoleHistoryAsync(target.Root, s.Nurse.StaffId)).Select(h => $"{h.Before}→{h.After}"));
    }

    [Theory]
    [InlineData(RoleFile, "approvedBy", "null", "approvalKind", "access.role_change_approval_unknown")]
    [InlineData(RoleFile, "approvalKind", "\"before_approval\"", "approvalKind", "access.role_change_approval_unknown")] // 申請を指したまま「仕組みより前」と名乗る
    [InlineData(RoleFile, "approvalKind", "\"operator\"", "approvalKind", "access.role_change_approval_unknown")]
    [InlineData(RoleFile, "changeRequestId", "\"d0000000-0000-4000-8000-0000000000d0\"", "changeRequestId", "reference.missing")]
    [InlineData(RequestFile, "requestedRoles", "[\"physician\"]", "changeRequestId", "access.staff_change_history_mismatch")] // 承認した中身と、適用された中身が違う
    [InlineData(RequestFile, "requestedRoles", "[\"nurse\"]", "requestedRoles", "value.invalid")]
    [InlineData(RequestFile, "requestedRoles", "null", "requestedRoles", "access.staff_change_fields_mismatch")]
    [InlineData(RequestFile, "staffId", "null", "staffId", "access.staff_change_fields_mismatch")]
    [InlineData(RequestFile, "settingKey", "\"staff.patient_registration_roles\"", "settingKey", "access.staff_change_fields_mismatch")]
    [InlineData(RequestFile, "baseSettingValue", "\"1\"", "baseSettingValue", "access.staff_change_fields_mismatch")]
    [InlineData(RequestFile, "baseUsageRevision", "0", "baseUsageRevision", "access.staff_change_fields_mismatch")]
    [InlineData(RequestFile, "baseRolesRevision", "9", "baseRolesRevision", "access.staff_change_revision_ahead")]
    [InlineData(RequestFile, "baseRolesRevision", "1", "changeRequestId", "access.staff_change_history_mismatch")] // 何番目の変更かが違う
    [InlineData(RequestFile, "requesterCredentialRevision", "9", "requesterCredentialRevision", "access.staff_change_revision_ahead")]
    [InlineData(RequestFile, "requesterRolesRevision", "-1", "requesterRolesRevision", "value.out_of_range")]
    [InlineData(RequestFile, "reason", "\"  \"", "reason", "value.invalid")]
    [InlineData(RequestFile, "reason", "\"試験\\u0000\"", "reason", "value.invalid")]
    [InlineData(RequestFile, "expiresAt", "\"2020-01-01T00:00:00.000000Z\"", "expiresAt", "value.invalid")]
    [InlineData(RequestFile, "kind", "\"disable\"", "requestedRoles", "access.staff_change_fields_mismatch")]
    [InlineData(DecisionFile, "approvalKind", "null", "approvalKind", "access.staff_change_decision_mismatch")]
    [InlineData(DecisionFile, "approvalKind", "\"self\"", "approvalKind", "access.staff_change_decision_mismatch")]
    [InlineData(DecisionFile, "outcome", "\"applied\"", "outcome", "value.invalid")]
    [InlineData(DecisionFile, "reason", "\"試験\"", "reason", "access.staff_change_decision_mismatch")]
    [InlineData(StaffFile, "rolesRevision", "5", "rolesRevision", "access.roles_revision_mismatch")]
    [InlineData(StaffFile, "rolesRevision", "null", "rolesRevision", "value.required")] // 今の版で版番号がないものを、履歴の行数で埋めない
    [InlineData(UserFile, "credentialRevision", "1000000001", "credentialRevision", "value.out_of_range")]
    public async Task A_tampered_row_is_rejected_with_its_rule_and_field(string file, string field, string value, string reportedField, string rule)
    {
        var s = await SeedAsync();
        var folder = Clone(await ExportOkAsync(s.Tenant));
        var (key, id) = file switch
        {
            RequestFile => ("id", s.Request.ToString()),
            RoleFile or DecisionFile => ("changeRequestId", s.Request.ToString()),
            StaffFile => ("id", s.Nurse.StaffId.ToString()),
            _ => ("id", (await StaffUsage.UserIdAsync(Root, s.Nurse.StaffId)).ToString()),
        };
        // baseUsageRevision を足す・kind を disable に変える行は、kind の順に先に当たる項目の規則になる
        if (value == "\"disable\"")
        {
            Rewrite(folder, file, rows => { rows.Single(r => (string?)r[key] == id)["baseUsageRevision"] = 0; return rows; });
        }

        Rewrite(folder, file, rows =>
        {
            rows.Single(r => (string?)r[key] == id)[field] = JsonNode.Parse(value);
            return rows;
        });

        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);
        Assert.Equal(1, exit);
        Assert.Contains($"の項目 {reportedField} が規則 {rule} に反しています", output, StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM access.user_account"));
    }

    [Fact]
    public async Task An_approved_request_whose_history_row_claims_to_be_older_than_approvals_is_rejected()
    {
        // 履歴の3つの項目をまとめて「仕組みより前」に直しても、承認された申請に対の履歴がないので拒む
        var s = await SeedAsync();
        var folder = Clone(await ExportOkAsync(s.Tenant));
        Rewrite(folder, RoleFile, rows =>
        {
            var row = rows.Single(r => (string?)r["changeRequestId"] == s.Request.ToString());
            (row["changeRequestId"], row["approvedBy"], row["approvalKind"]) = (null, null, "before_approval");
            return rows;
        });
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);
        Assert.Equal(1, exit);
        Assert.Contains("の項目 changeRequestId が規則 access.staff_change_history_mismatch に反しています", output, StringComparison.Ordinal);
    }
}
