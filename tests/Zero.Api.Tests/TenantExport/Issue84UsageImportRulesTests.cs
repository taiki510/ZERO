using System.Text.Json.Nodes;
using Zero.Api.Tests.Access;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 利用状態の取り込みで、実装で決めた規則（#84 の実装A。docs/specs/staff-administration.md 21.1、tenant-export.md 32節）。
/// 受入テスト（Issue84UsageExportTests）は符号の名前を見ないので、当たった規則の符号と項目まで照らす。実装者が書いた。
/// </summary>
[Trait("Issue", "84")]
[Trait("Req", "SA-70")]
public sealed class Issue84UsageImportRulesTests : TenantExportTestBase
{
    private const string UserFile = "access/user.ndjson";
    private const string UsageFile = "access/user_usage_change.ndjson";

    private async Task<(TestTenant Tenant, TestStaff Nurse, string Folder)> ExportAsync(bool byOperator = false)
    {
        var tenant = await CreateTenantAsync("kakuu-84", "架空八四医院");
        var (admin, _) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        var nurse = await CreateStaffAsync(tenant, "test-user-12", "架空 看護一", Role.Nurse);
        if (byOperator)
        {
            await StaffUsage.DisableByOperatorInDbAsync(Root, nurse.StaffId);
        }
        else
        {
            await StaffUsage.SuspendOkAsync(Root, admin, nurse.StaffId);
        }

        return (tenant, nurse, await ExportOkAsync(tenant));
    }

    [Fact]
    public async Task An_operator_row_survives_the_round_trip()
    {
        var (tenant, nurse, folder) = await ExportAsync(byOperator: true);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);
        var change = Assert.Single(await StaffUsage.ChangesAsync(target.Root, nurse.StaffId));
        Assert.Equal(("operator", (string?)null, "operator", StaffUsage.Disabled), (change.ActorKind, change.ChangedBy, change.ApprovalKind, change.After));
        Assert.Equal(LinesOf(folder, UsageFile), LinesOf(await ExportOkAsync(tenant, target.Database), UsageFile));
    }

    [Theory]
    [InlineData(UsageFile, "actorKind", "\"operator\"", "actorKind", "access.usage_actor_mismatch")] // 運用者の行に、操作した利用者がいる
    [InlineData(UsageFile, "actorKind", "\"batch\"", "actorKind", "access.usage_actor_mismatch")]
    [InlineData(UsageFile, "changedBy", "null", "actorKind", "access.usage_actor_mismatch")] // だれがしたか分からない行
    [InlineData(UsageFile, "approvalKind", "\"operator\"", "approvalKind", "access.usage_actor_mismatch")]
    [InlineData(UsageFile, "approvalKind", "\"other_admin\"", "approvalKind", "access.usage_approval_unknown")] // 申請と決定の表は実装Bで足す
    [InlineData(UsageFile, "changeRequestId", "\"d0000000-0000-4000-8000-0000000000d0\"", "approvalKind", "access.usage_approval_unknown")]
    [InlineData(UsageFile, "statusAfter", "\"active\"", "statusAfter", "access.usage_transition_not_allowed")]
    [InlineData(UsageFile, "reason", "\"  \"", "reason", "value.invalid")]
    [InlineData(UsageFile, "revision", "0", "revision", "value.out_of_range")]
    [InlineData(UserFile, "usageStatus", "\"retired\"", "usageStatus", "value.invalid")]
    [InlineData(UserFile, "usageStatus", "null", "usageStatus", "value.required")] // 今の版で利用状態がないものを、有効と読まない
    [InlineData(UserFile, "usageRevision", "2", "usageRevision", "access.usage_history_inconsistent")]
    [InlineData(UserFile, "usageRevision", "-1", "usageRevision", "value.out_of_range")]
    [InlineData(UserFile, "credentialRevision", "-1", "credentialRevision", "value.out_of_range")]
    [InlineData(UserFile, "credentialRevision", "2147483647", "credentialRevision", "value.out_of_range")] // 取り込みで1つ進めると桁があふれる
    public async Task A_tampered_row_is_rejected_with_its_rule_and_field(string file, string field, string value, string reportedField, string rule)
    {
        var (_, nurse, exported) = await ExportAsync();
        var folder = Clone(exported);
        var user = (await StaffUsage.UserIdAsync(Root, nurse.StaffId)).ToString();
        Rewrite(folder, file, rows =>
        {
            rows.Single(r => (string?)r[file == UserFile ? "id" : "userId"] == user)[field] = JsonNode.Parse(value);
            return rows;
        });

        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);
        Assert.Equal(1, exit);
        Assert.Contains($"の項目 {reportedField} が規則 {rule} に反しています", output, StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM access.user_account"));
    }
}
