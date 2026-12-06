using System.Globalization;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Modules.Access;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// #384（リスクA）の受入試験。取り込み（--import-tenant）が、書き出しフォルダの access/staff_role_change.ndjson の id で、
/// DB 全体で共有する職種変更の連番（access.staff_role_change の id）を進める処理に、上限と順序の防御を置く。
/// 実装より先に qa が書いた（1〜4）。実装のPRで、上限（<see cref="Zero.Modules.Access.AccessModule.MaxImportedRoleChangeId"/>、2^53−1）と
/// 下限（1）が決まったので、境界の試験（上限の値は通る、上限＋1・0・負の値は拒まれて連番が動かない）を足した（#393 のレビューの申し送り）。
/// 受入条件 3 は試験の名前を <c>Req=#384-3</c> にした試験（検証の前に進めない）で固め、5（文書とコメント）は試験にしない。
/// 設計メモ docs/specs/tenant-export.md 3.1節、8.4・8.5 節、12.4 節。
/// 範囲の外の値は、bigint の最大・その1つ手前に加え、上限のそばではないがまともな上限なら必ず拒む 2^62 でも確かめる
/// （上限のそばだけを拒む作りを通さないため。#393 のレビュー）。
/// </summary>
[Trait("Issue", "384")]
public sealed class Issue384RoleChangeSequenceTests : TenantExportTestBase
{
    private const string RoleChangeFile = "access/staff_role_change.ndjson";

    private const string SequenceSql =
        "SELECT last_value::text || '/' || is_called::text FROM access.staff_role_change_id_seq";

    private static Task<string> SequenceStateAsync(TestDatabase db) =>
        TextsAsync(db, SequenceSql).ContinueWith(t => t.Result.Single(), TaskScheduler.Default);

    /// <summary>取り込み先に先にある別の医療機関 C（管理者を戻して職種の変更を試せる状態）。</summary>
    private async Task<(TargetSite Target, Scenario C, Browser CAdmin)> TargetWithOtherTenantAsync()
    {
        var c = await SeedScenarioAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, await ExportOkAsync(c.Tenant));
        var (cAdmin, _) = await ReissueAndLoginAsync(target, c.Tenant, c.AdminStaff1.User.UserId, c.AdminStaff1.User.DisplayName);
        return (target, c, cAdmin);
    }

    [Theory]
    [Trait("Req", "#384-1")]
    [Trait("Req", "#384-2")]
    [InlineData(9223372036854775807L)]
    [InlineData(9223372036854775806L)]
    // 上限のそばではないが、まともな上限なら必ず拒む値（2^62。連番の半分）。上限のそばだけを拒む作りを通さないため（#393 のレビュー）。
    [InlineData(4611686018427387904L)]
    public async Task Import_RejectsAnOutOfRangeRoleChangeIdWritesNothingAndLeavesTheSharedSequenceAlone(long id)
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);
        var (target, c, cAdmin) = await TargetWithOtherTenantAsync();
        var tampered = Clone(folder);
        Rewrite(tampered, RoleChangeFile, rows => { rows[^1]["id"] = JsonValue.Create(id); return rows; }); // 目録は作り直す（fixManifest 既定 true）

        var tenantsBefore = await TenantsOfAsync(target.Database);
        var cBefore = await SnapshotAsync(target.Database, c.Tenant.Id);
        var sequenceBefore = await SequenceStateAsync(target.Database);

        var (exit, _) = await ImportAsync(target, tampered);

        Assert.Equal(1, exit);
        Assert.Equal(tenantsBefore, await TenantsOfAsync(target.Database)); // 医療機関 A は作られない
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM access.staff WHERE tenant_id = @t", ("t", a.Tenant.Id)));
        AssertSnapshotsEqual(cBefore, await SnapshotAsync(target.Database, c.Tenant.Id), "拒んだ取り込みの後の C");
        Assert.Equal(sequenceBefore, await SequenceStateAsync(target.Database)); // 条件 2：last_value と is_called

        // 条件 2：ほかの医療機関で職種の変更が成功する
        await PutRolesAsync(cAdmin, c.Setup.ClerkStaffId, "試験のため（取り込みの拒否の後）", Role.Clerk, Role.Nurse);
    }

    [Fact]
    [Trait("Req", "#384-3")]
    public async Task Import_RejectedForAnotherReasonAfterAValidLookingRoleChangeId_DoesNotAdvanceTheSharedSequence()
    {
        // 連番を進める処理は行の検証の後。id は範囲内でも、別の理由（実在しない職員の職種変更の行）で拒まれるなら、連番は動かない。
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);
        var (target, c, cAdmin) = await TargetWithOtherTenantAsync();
        var tampered = Clone(folder);
        Rewrite(tampered, RoleChangeFile, rows =>
        {
            rows[^1]["id"] = JsonValue.Create(100000L);
            rows[^1]["staffId"] = Guid.NewGuid().ToString();
            return rows;
        });
        var sequenceBefore = await SequenceStateAsync(target.Database);

        var (exit, _) = await ImportAsync(target, tampered);

        Assert.NotEqual(0, exit);
        Assert.Equal(sequenceBefore, await SequenceStateAsync(target.Database));
        await PutRolesAsync(cAdmin, c.Setup.ClerkStaffId, "試験のため（取り込みの拒否の後）", Role.Clerk, Role.Nurse);
    }

    [Fact]
    [Trait("Req", "#384-4")]
    public async Task Import_OfAValidExportIntoANonEmptyDatabase_StillAdvancesTheSequencePastTheImportedIdsAndLaterRoleChangesDoNotCollide()
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);
        var (target, c, cAdmin) = await TargetWithOtherTenantAsync();
        var importedMax = RowsOf(folder, RoleChangeFile).Max(r => (long)r["id"]!);

        await ImportOkAsync(target, folder);

        var lastValue = long.Parse((await TextsAsync(target.Database, "SELECT last_value::text FROM access.staff_role_change_id_seq")).Single(), CultureInfo.InvariantCulture);
        Assert.True(lastValue >= importedMax, $"連番 {lastValue} が取り込んだ最大の id {importedMax} 以上");
        var (aAdmin, _) = await ReissueAndLoginAsync(target, a.Tenant, a.AdminStaff1.User.UserId, a.AdminStaff1.User.DisplayName);
        await PutRolesAsync(aAdmin, a.Setup.ClerkStaffId, "試験のため（取り込みの後）", Role.Clerk, Role.Nurse);
        await PutRolesAsync(cAdmin, c.Setup.ClerkStaffId, "試験のため（取り込みの後）", Role.Clerk, Role.Nurse);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM (SELECT id FROM access.staff_role_change GROUP BY id HAVING count(*) > 1) d"));
        Assert.True(await CountAsync(target.Database, "SELECT max(id) FROM access.staff_role_change") > importedMax);
    }

    [Theory]
    [Trait("Req", "#384-1")]
    [Trait("Req", "#384-2")]
    [InlineData(AccessModule.MaxImportedRoleChangeId + 1)] // 上限＋1
    [InlineData(0L)] // 下限（1）の1つ手前。連番は1から始まるので、通常の書き込みでは出ない
    [InlineData(-1L)]
    public async Task Import_RejectsARoleChangeIdJustOutsideTheAllowedRangeAndLeavesTheSharedSequenceAlone(long id)
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);
        var (target, c, cAdmin) = await TargetWithOtherTenantAsync();
        var tampered = Clone(folder);
        Rewrite(tampered, RoleChangeFile, rows => { rows[^1]["id"] = JsonValue.Create(id); return rows; });
        var tenantsBefore = await TenantsOfAsync(target.Database);
        var sequenceBefore = await SequenceStateAsync(target.Database);

        var (exit, _) = await ImportAsync(target, tampered);

        Assert.Equal(1, exit);
        Assert.Equal(tenantsBefore, await TenantsOfAsync(target.Database));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM access.staff WHERE tenant_id = @t", ("t", a.Tenant.Id)));
        Assert.Equal(sequenceBefore, await SequenceStateAsync(target.Database));
        await PutRolesAsync(cAdmin, c.Setup.ClerkStaffId, "試験のため（取り込みの拒否の後）", Role.Clerk, Role.Nurse);
    }

    [Fact]
    [Trait("Req", "#384-1")]
    [Trait("Req", "#384-4")]
    public async Task Import_AcceptsARoleChangeIdAtTheUpperBound_AndLaterRoleChangesStillSucceed()
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);
        var (target, c, cAdmin) = await TargetWithOtherTenantAsync();
        var edited = Clone(folder);
        Rewrite(edited, RoleChangeFile, rows => { rows[^1]["id"] = JsonValue.Create(AccessModule.MaxImportedRoleChangeId); return rows; });

        await ImportOkAsync(target, edited);

        Assert.Equal($"{AccessModule.MaxImportedRoleChangeId}/true", await SequenceStateAsync(target.Database));
        await PutRolesAsync(cAdmin, c.Setup.ClerkStaffId, "試験のため（上限の番号の取り込みの後）", Role.Clerk, Role.Nurse);
        Assert.True(await CountAsync(target.Database, "SELECT max(id) FROM access.staff_role_change") > AccessModule.MaxImportedRoleChangeId);
    }
}
