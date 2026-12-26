using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Access;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 利用状態と履歴の書き出しと取り込み（#84 の実装A。SA-70 のうち実装Aの分。docs/specs/staff-administration.md 14）。実装前の受入テスト。
/// 確かめていないこと（後の実装の分）：申請と決定（実装B）、未発行の人と API で登録した人（実装C）、運用者が戻した人（実装F）、取り込みの後の承認（実装B）。
/// 推測：書き出しのファイルは access/user_usage_change.ndjson、項目名は 5.5 の列の名前を camelCase にしたもの（ほかの種類と同じ付け方）。
/// 拒む規則の符号の名前は設計メモにないので、access.no_admin のほかは「規則の符号つきで拒まれ、何も入らない」ことを見る。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "84")]
public sealed class Issue84UsageExportTests : TenantExportTestBase
{
    private const string UserFile = "access/user.ndjson";
    private const string UsageFile = "access/user_usage_change.ndjson";

    /// <summary>利用状態を足す直前の形の版。</summary>
    private const int VersionBeforeUsage = 34;

    /// <summary>利用者の行に足す項目（14節）。</summary>
    private static readonly string[] FieldsAdded = ["usageStatus", "usageRevision", "credentialRevision", "lastLoginAt"];

    private const string HistorySql = "SELECT (to_jsonb(c) - 'tenant_id')::text FROM access.user_usage_change c WHERE tenant_id = @t ORDER BY user_id, revision";

    private sealed record People(TestTenant Tenant, Browser Admin, TestStaff AdminStaff, TestStaff SuspendedAdmin, TestStaff Suspended, TestStaff Disabled, TestStaff Resumed)
    {
        public IEnumerable<TestStaff> All => [AdminStaff, SuspendedAdmin, Suspended, Disabled, Resumed];
    }

    /// <summary>有効・停止中（管理者と医師）・無効・停止を解いた人がいる医療機関。</summary>
    private async Task<People> SeedAsync(bool withChanges = true)
    {
        var tenant = await CreateTenantAsync("kakuu-84", "架空八四医院");
        var (admin, adminStaff) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        var people = new People(tenant, admin, adminStaff,
            await CreateStaffAsync(tenant, "test-admin-02", "架空 管理二", Role.Admin),
            await CreateStaffAsync(tenant, "test-user-11", "架空 医師一", Role.Physician),
            await CreateStaffAsync(tenant, "test-user-12", "架空 看護一", Role.Nurse),
            await CreateStaffAsync(tenant, "test-user-13", "架空 事務一", Role.Clerk));
        if (!withChanges) return people;
        await StaffUsage.SuspendOkAsync(Root, admin, people.SuspendedAdmin.StaffId);
        await StaffUsage.SuspendOkAsync(Root, admin, people.Suspended.StaffId);
        await StaffUsage.DisableOkAsync(Root, admin, people.Disabled.StaffId);
        await StaffUsage.SuspendOkAsync(Root, admin, people.Resumed.StaffId);
        await StaffUsage.ResumeOkAsync(Root, admin, people.Resumed.StaffId);
        return people;
    }

    [Fact]
    [Trait("Req", "SA-70")]
    public async Task SA70_part_A_the_usage_status_and_the_history_survive_the_round_trip_and_only_the_credential_revision_grows_by_one()
    {
        var p = await SeedAsync();
        using (var reset = await p.Admin.PostAsync(AuthApi.AdminResetPassword(p.Suspended.User.UserId), new { identityVerificationMethod = "窓口で確認（試験）" }))
            Assert.Equal(HttpStatusCode.OK, reset.StatusCode); // 資格情報の版が 0 でない人を1人置く
        var states = new Dictionary<Guid, UsageState>();
        foreach (var staff in p.All) states[staff.StaffId] = await StaffUsage.StateAsync(Root, staff.StaffId);
        Assert.Equal(6, (await TextsAsync(Root.Database, HistorySql, ("t", p.Tenant.Id))).Count); // 停止2・停止と無効・停止と解除の6行

        var folder = await ExportOkAsync(p.Tenant);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);

        foreach (var staff in p.All)
        {
            var before = states[staff.StaffId];
            Assert.Equal(before with { CredentialRevision = before.CredentialRevision + 1 }, await StaffUsage.StateAsync(target.Root, staff.StaffId));
        }

        Assert.Equal(await TextsAsync(Root.Database, HistorySql, ("t", p.Tenant.Id)), await TextsAsync(target.Database, HistorySql, ("t", p.Tenant.Id)));

        // もう一度書き出すと、資格情報の版のほかは同じ行になる（14節）
        var again = await ExportOkAsync(p.Tenant, target.Database);
        Assert.Equal(LinesOf(folder, UsageFile), LinesOf(again, UsageFile));
        List<string> UsersOf(string from, int added) => RowsOf(from, UserFile).Select(row =>
        {
            row["credentialRevision"] = (int)row["credentialRevision"]! + added;
            return row.ToJsonString(LineOptions);
        }).ToList();
        Assert.Equal(UsersOf(folder, 1), UsersOf(again, 0));
    }

    [Fact]
    [Trait("Req", "SA-70")]
    public async Task SA70_part_A_after_the_import_only_an_active_admin_is_reissued_and_the_stopped_people_stay_out_until_resumed()
    {
        var p = await SeedAsync();
        var target = await NewTargetAsync();
        await ImportOkAsync(target, await ExportOkAsync(p.Tenant));
        Assert.Equal(0, (await RunAsync(target.Database, "", "--activate-tenant", p.Tenant.Code)).Exit);

        // 停止中の管理者は、運用者の口でも戻せない（鍵も出さない）
        var refused = await ReissueAsync(target, p.Tenant.Code, p.SuspendedAdmin.User.UserId);
        Assert.NotEqual(0, refused.Exit);
        Assert.Null(refused.Secret);
        Assert.Equal(StaffUsage.Suspended, (await StaffUsage.StateAsync(target.Root, p.SuspendedAdmin.StaffId)).Status);

        var (admin, _) = await ReissueAndLoginAsync(target, p.Tenant, p.AdminStaff.User.UserId, p.AdminStaff.User.DisplayName);
        using (var disabled = await admin.PostAsync(AuthApi.AdminResetPassword(p.Disabled.User.UserId), new { identityVerificationMethod = "窓口で確認（試験）" }))
            await StaffUsage.AssertProblemAsync(disabled, HttpStatusCode.Conflict, "user-disabled");
        await StaffUsage.ResumeOkAsync(target.Root, admin, p.Suspended.StaffId); // 取り込んだ版番号の続きから変えられる
        var changes = await StaffUsage.ChangesAsync(target.Root, p.Suspended.StaffId);
        Assert.Equal([(1, StaffUsage.Suspended), (2, StaffUsage.Active)], changes.Select(c => (c.Revision, c.After)));
    }

    [Fact]
    [Trait("Req", "SA-70")]
    public async Task SA70_part_A_an_export_of_the_version_before_the_usage_status_is_read_as_everyone_active()
    {
        var p = await SeedAsync(withChanges: false);
        var folder = await ExportOkAsync(p.Tenant);
        MakeVersionBeforeUsage(folder);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);

        foreach (var staff in p.All)
        {
            var state = await StaffUsage.StateAsync(target.Root, staff.StaffId);
            Assert.Equal((StaffUsage.Active, 0), (state.Status, state.Revision));
            Assert.Empty(await StaffUsage.ChangesAsync(target.Root, staff.StaffId));
        }

        Assert.Equal(0, (await RunAsync(target.Database, "", "--activate-tenant", p.Tenant.Code)).Exit);
        await ReissueAndLoginAsync(target, p.Tenant, p.AdminStaff.User.UserId, p.AdminStaff.User.DisplayName);
    }

    [Fact]
    [Trait("Req", "SA-70")]
    [Trait("Req", "SA-6")]
    public async Task SA70_part_A_an_export_without_an_active_admin_is_rejected_as_no_admin()
    {
        // 取り込むと、だれも入れず、だれも戻せない医療機関になる（不変条件1）。履歴とも合う形にして、この規則だけで止まることを見る。
        var p = await SeedAsync();
        var folder = Clone(await ExportOkAsync(p.Tenant));
        var admin = (await StaffUsage.UserIdAsync(Root, p.AdminStaff.StaffId)).ToString();
        var other = (await StaffUsage.UserIdAsync(Root, p.SuspendedAdmin.StaffId)).ToString();
        Rewrite(folder, UsageFile, rows =>
        {
            var row = rows.Single(r => (string?)r["userId"] == other).DeepClone().AsObject(); // 停止の行の写しを、残る管理者の停止にする
            row["id"] = Guid.CreateVersion7().ToString();
            row["userId"] = admin;
            row["changedBy"] = other;
            return Sorted([.. rows, row]);
        });
        Rewrite(folder, UserFile, rows =>
        {
            var row = rows.Single(r => (string?)r["id"] == admin);
            row["usageStatus"] = StaffUsage.Suspended;
            row["usageRevision"] = 1;
            return rows;
        });

        await AssertRejectedAsync(p, folder, "access.no_admin");
    }

    [Theory]
    [InlineData("status-differs-from-the-last-change")]
    [InlineData("history-removed")]
    [InlineData("revision-gap")]
    [InlineData("chain-broken")]
    [InlineData("duplicate-revision")]
    [InlineData("duplicate-id")]
    [InlineData("unknown-status")]
    [InlineData("disabled-by-one-admin-without-suspension")]
    [InlineData("actor-not-in-the-export")]
    [InlineData("user-not-in-the-export")]
    [Trait("Req", "SA-70")]
    public async Task SA70_part_A_an_export_whose_usage_history_is_inconsistent_is_rejected_with_a_rule_and_nothing_is_written(string tamper)
    {
        var p = await SeedAsync();
        var folder = Clone(await ExportOkAsync(p.Tenant));
        var disabled = (await StaffUsage.UserIdAsync(Root, p.Disabled.StaffId)).ToString();
        List<JsonObject> OfDisabled(List<JsonObject> rows) => [.. rows.Where(r => (string?)r["userId"] == disabled).OrderBy(r => (int)r["revision"]!)];
        if (tamper == "status-differs-from-the-last-change")
        {
            Rewrite(folder, UserFile, rows => // 無効の人を、履歴に残さずに有効と書き換える
            {
                rows.Single(r => (string?)r["id"] == disabled)["usageStatus"] = StaffUsage.Active;
                return rows;
            });
        }
        else
        {
            Rewrite(folder, UsageFile, rows =>
            {
                var own = OfDisabled(rows);
                Assert.Equal(2, own.Count);
                switch (tamper)
                {
                    case "history-removed":
                        return [.. rows.Except(own)];
                    case "revision-gap":
                        own[1]["revision"] = 3;
                        break;
                    case "chain-broken": // 2行目の「前」が、1行目の「後」と違う
                        own[1]["statusBefore"] = StaffUsage.Active;
                        own[1]["statusAfter"] = StaffUsage.Suspended;
                        break;
                    case "duplicate-revision":
                        var copy = own[1].DeepClone().AsObject();
                        copy["id"] = Guid.CreateVersion7().ToString();
                        return Sorted([.. rows, copy]);
                    case "duplicate-id":
                        own[1]["id"] = (string)own[0]["id"]!;
                        break;
                    case "unknown-status":
                        own[1]["statusAfter"] = "retired";
                        break;
                    case "disabled-by-one-admin-without-suspension":
                        own[1]["statusBefore"] = StaffUsage.Active;
                        own[1]["revision"] = 1;
                        rows.Remove(own[0]);
                        break;
                    case "actor-not-in-the-export":
                        own[1]["changedBy"] = "d0000000-0000-4000-8000-0000000000d0";
                        break;
                    default:
                        own[1]["userId"] = "d0000000-0000-4000-8000-0000000000d0";
                        break;
                }

                return rows;
            });
            if (tamper == "disabled-by-one-admin-without-suspension")
            {
                Rewrite(folder, UserFile, rows =>
                {
                    rows.Single(r => (string?)r["id"] == disabled)["usageRevision"] = 1;
                    return rows;
                });
            }
        }

        await AssertRejectedAsync(p, folder, "規則");
    }

    /// <summary>並びの鍵（id の順）で並べ直す。並びの誤りで先に拒まれて、見たい規則に届かないことを避ける。</summary>
    private static List<JsonObject> Sorted(List<JsonObject> rows) => [.. rows.OrderBy(r => (string)r["id"]!, StringComparer.Ordinal)];

    private async Task AssertRejectedAsync(People p, string folder, string expected)
    {
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);
        Assert.Equal(1, exit);
        Assert.Contains(expected, output, StringComparison.Ordinal);
        Assert.Contains("access/", output, StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM access.user_account WHERE tenant_id = @t", ("t", p.Tenant.Id)));
        Assert.DoesNotContain(p.Disabled.User.DisplayName, output, StringComparison.Ordinal);
        Assert.DoesNotContain("端末の紛失", output, StringComparison.Ordinal); // 理由（自由記述）を出さない
    }

    /// <summary>今の書き出しから利用状態の項目とファイルを除き、足す前の形の版に直す。</summary>
    private static void MakeVersionBeforeUsage(string folder)
    {
        Assert.Empty(RowsOf(folder, UsageFile));
        File.Delete(Path.Combine(folder, UsageFile));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = VersionBeforeUsage;
            var files = m["files"]!.AsArray();
            files.Remove(files.Single(f => (string?)f!["path"] == UsageFile));
        });
        Rewrite(folder, UserFile, rows =>
        {
            foreach (var row in rows)
                foreach (var field in FieldsAdded) row.Remove(field);
            return rows;
        });
    }
}
