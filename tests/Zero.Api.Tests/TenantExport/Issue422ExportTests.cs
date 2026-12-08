namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 訂正・取消・破棄の行の書き出し・取り込み（#422、リスクA。record-corrections.md 13節、tenant-export.md 4.2・3.3）の受入試験。実装より先に qa が書いた。
/// 場面（SeedScenarioAsync）に、訂正した記録・破棄した訂正の下書き・取消した記録・取消から写した書き直しを足してある。
/// 危険事象 HZ-103・HZ-108 の取り込みの版：取消の行を書き出さないと、取り込んだ先で取消した記録（別の患者の内容）が生きた記録として戻る。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue422ExportTests : TenantExportTestBase
{
    [Fact]
    [Trait("Req", "#422-13")]
    [Trait("Hazard", "HZ-108")]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ108_HZ103_voidings_discards_corrections_and_rewrites_round_trip_unchanged()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var original = await SnapshotAsync(Root.Database, s.Tenant.Id);
        Assert.NotEmpty(original["records.record_voiding"]);
        Assert.NotEmpty(original["records.record_draft_discard"]);

        var (target, folder) = await RoundTripAsync(s.Tenant);

        Assert.NotEmpty(RowsOf(folder, "records/record_voiding.ndjson"));
        Assert.NotEmpty(RowsOf(folder, "records/record_draft_discard.ndjson"));
        AssertSnapshotsEqual(original, await SnapshotAsync(target.Database, s.Tenant.Id), "取り込んだ記録の表");
        Assert.Equal(1, await CountAsync(target.Database,
            "SELECT count(*) FROM records.record_version WHERE tenant_id = @t AND version_number = 2 AND correction_reason IS NOT NULL", ("t", s.Tenant.Id)));
        Assert.Equal(1, await CountAsync(target.Database,
            "SELECT count(*) FROM records.clinical_record WHERE tenant_id = @t AND rewrite_of_record_id IS NOT NULL", ("t", s.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "#422-13")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_an_export_without_the_voiding_row_of_a_rewritten_record_is_refused_and_nothing_is_imported()
    {
        // 取消の行だけを抜いたファイル：書き直しの記録の外部キー（取消の行を指す）で止まり、取消した記録が生きた記録として入らない
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(s.Tenant);
        var tampered = Clone(folder);
        Rewrite(tampered, "records/record_voiding.ndjson", _ => []);
        var target = await NewTargetAsync();

        var (exit, _) = await ImportAsync(target, tampered);

        Assert.NotEqual(0, exit);
        Assert.Empty(await TenantsOfAsync(target.Database));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM records.clinical_record"));
    }

    [Fact]
    [Trait("Req", "#422-13")]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_an_export_with_a_version_added_after_the_voiding_is_refused_by_the_trigger()
    {
        // 取消の後の版：元の DB では起きない形。取り込みが止まってよい（13節）
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(s.Tenant);
        var tampered = Clone(folder);
        var voidedRecord = (string)RowsOf(folder, "records/record_voiding.ndjson").Single()["recordId"]!;
        Rewrite(tampered, "records/record_version.ndjson", rows =>
        {
            var latest = rows.Where(r => (string)r["recordId"]! == voidedRecord).OrderByDescending(r => (int)r["versionNumber"]!).First();
            var added = latest.DeepClone().AsObject();
            added["id"] = Guid.NewGuid().ToString();
            added["versionNumber"] = (int)latest["versionNumber"]! + 1;
            added["supersedesVersionId"] = (string)latest["id"]!;
            added["supersedesVersionNumber"] = (int)latest["versionNumber"]!;
            added["correctionReason"] = "取消の後の訂正（試験）";
            added["finalizeRequestId"] = Guid.NewGuid().ToString();
            rows.Add(added);
            return rows;
        });
        var target = await NewTargetAsync();

        var (exit, _) = await ImportAsync(target, tampered);

        Assert.NotEqual(0, exit);
        Assert.Empty(await TenantsOfAsync(target.Database));
    }
}
