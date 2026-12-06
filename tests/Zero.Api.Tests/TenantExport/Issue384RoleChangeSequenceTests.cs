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
/// レビュー（#394）で、上限を置いて番号を書き出したまま入れる作りでは、上限ちょうどの取り込みの後に取り込み先で振られた番号が
/// 次の取り込みで拒まれると分かったので、取り込みは番号を振り直す作りに変え、その往復の試験と、番号の重なりを拒む試験を足した。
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

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.Equal(1, exit);
        Assert.Contains($"{RoleChangeFile} の", output, StringComparison.Ordinal);
        Assert.Contains("項目 id が規則 value.out_of_range", output, StringComparison.Ordinal);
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

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.Equal(1, exit); // 何も書かずに拒む（終了コード3「データは入ったが有効にできなかった」などでは通さない）
        Assert.Contains("項目 staffId が規則 reference.missing", output, StringComparison.Ordinal);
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

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.Equal(1, exit);
        Assert.Contains($"{RoleChangeFile} の", output, StringComparison.Ordinal);
        Assert.Contains("項目 id が規則 value.out_of_range", output, StringComparison.Ordinal);
        Assert.Equal(tenantsBefore, await TenantsOfAsync(target.Database));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM access.staff WHERE tenant_id = @t", ("t", a.Tenant.Id)));
        Assert.Equal(sequenceBefore, await SequenceStateAsync(target.Database));
        await PutRolesAsync(cAdmin, c.Setup.ClerkStaffId, "試験のため（取り込みの拒否の後）", Role.Clerk, Role.Nurse);
    }

    [Fact]
    [Trait("Req", "#384-1")]
    [Trait("Req", "#384-4")]
    public async Task Import_AcceptsARoleChangeIdAtTheUpperBound_RenumbersItAndDoesNotMoveTheSharedSequenceBeyondTheImportedRows()
    {
        // 取り込みは職種の変更の番号を取り込み先の連番で振り直す（3.1節）。上限ちょうどの番号を入れても、連番は入れた行の数だけしか進まない。
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);
        var (target, c, cAdmin) = await TargetWithOtherTenantAsync();
        var edited = Clone(folder);
        Rewrite(edited, RoleChangeFile, rows => { rows[^1]["id"] = JsonValue.Create(AccessModule.MaxImportedRoleChangeId); return rows; });
        var rowCount = RowsOf(edited, RoleChangeFile).Count;
        var lastBefore = long.Parse((await TextsAsync(target.Database, "SELECT last_value::text FROM access.staff_role_change_id_seq")).Single(), CultureInfo.InvariantCulture);

        await ImportOkAsync(target, edited);

        var lastAfter = long.Parse((await TextsAsync(target.Database, "SELECT last_value::text FROM access.staff_role_change_id_seq")).Single(), CultureInfo.InvariantCulture);
        Assert.Equal(lastBefore + rowCount, lastAfter);
        Assert.Equal(lastAfter, await CountAsync(target.Database, "SELECT max(id) FROM access.staff_role_change"));
        // 並びの順は書き出しの番号の順のまま（上限の番号にした最後の行が、A の中で最も大きい番号になる）
        var lastRow = RowsOf(edited, RoleChangeFile).Last();
        Assert.Equal(
            $"{lastRow["staffId"]}|{lastRow["reason"]}",
            (await TextsAsync(target.Database, "SELECT staff_id::text || '|' || reason FROM access.staff_role_change WHERE tenant_id = @t ORDER BY id DESC LIMIT 1", ("t", a.Tenant.Id))).Single());
        await PutRolesAsync(cAdmin, c.Setup.ClerkStaffId, "試験のため（上限の番号の取り込みの後）", Role.Clerk, Role.Nurse);
        Assert.True(await CountAsync(target.Database, "SELECT max(id) FROM access.staff_role_change") <= AccessModule.MaxImportedRoleChangeId);
    }

    [Fact]
    [Trait("Req", "#384-4")]
    public async Task Import_AfterAnUpperBoundImportAndARoleChange_TheOtherTenantsExportStillImportsIntoAnEmptyDatabase()
    {
        // レビュー（#394）の場面：上限ちょうどの番号の書き出しを取り込み → 取り込み先の別の医療機関 C で職種を変える
        // → C を書き出す → 空の DB に取り込む。上限を置いて番号を書き出したまま入れる作りでは、C の新しい番号が上限を超え、ここで拒まれた。
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);
        var (target, c, cAdmin) = await TargetWithOtherTenantAsync();
        var edited = Clone(folder);
        Rewrite(edited, RoleChangeFile, rows => { rows[^1]["id"] = JsonValue.Create(AccessModule.MaxImportedRoleChangeId); return rows; });
        await ImportOkAsync(target, edited);
        await PutRolesAsync(cAdmin, c.Setup.ClerkStaffId, "試験のため（上限の番号の取り込みの後）", Role.Clerk, Role.Nurse);

        var cFolder = await ExportOkAsync(c.Tenant, target.Database);
        Assert.All(RowsOf(cFolder, RoleChangeFile), r => Assert.InRange((long)r["id"]!, 1L, AccessModule.MaxImportedRoleChangeId));
        var fresh = await NewTargetAsync();
        var (exit, output) = await ImportAsync(fresh, cFolder);

        Assert.True(exit == 0, output);
        Assert.Equal(
            await TextsAsync(target.Database, "SELECT staff_id::text || '|' || array_to_string(roles_after, ',') || '|' || reason FROM access.staff_role_change WHERE tenant_id = @t ORDER BY id", ("t", c.Tenant.Id)),
            await TextsAsync(fresh.Database, "SELECT staff_id::text || '|' || array_to_string(roles_after, ',') || '|' || reason FROM access.staff_role_change WHERE tenant_id = @t ORDER BY id", ("t", c.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "#384-1")]
    public async Task Import_RejectsDuplicateRoleChangeIdsWritesNothingAndLeavesTheSharedSequenceAlone()
    {
        // 番号は並びの順を決めるのに使うので、重なりは拒む（振り直す前は主キーが拒んでいた）。
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);
        var (target, _, _) = await TargetWithOtherTenantAsync();
        var tampered = Clone(folder);
        Rewrite(tampered, RoleChangeFile, rows =>
        {
            Assert.True(rows.Count >= 2, "職種の変更が2行以上ある書き出しで確かめる");
            rows[^1]["id"] = JsonValue.Create((long)rows[0]["id"]!);
            return rows;
        });
        var tenantsBefore = await TenantsOfAsync(target.Database);
        var sequenceBefore = await SequenceStateAsync(target.Database);

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.Equal(1, exit);
        Assert.Contains("項目 id が規則 value.duplicate", output, StringComparison.Ordinal);
        Assert.Equal(tenantsBefore, await TenantsOfAsync(target.Database));
        Assert.Equal(sequenceBefore, await SequenceStateAsync(target.Database));
    }
}
