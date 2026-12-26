using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using S = Zero.Api.Tests.Records.Issue1244Support;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 測定の項目の取り込みで、変更の履歴があるのに、項目と同じ revision の行がない書き出しを拒む（#1244、リスクA。docs/specs/preinterview.md 17.6、PR #1250 の臨床安全 R6）。
/// 受入テスト（Issue1244MeasurementItemNameExportTests）が「設計が決めていない」として残したことを、実装で決めて開発担当が書いた。
/// これがないと、項目の名前と一緒に revision をずらすか、同じ revision の履歴の行を消すだけで、名前の照らしをよけられる。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "1244")]
public sealed class Issue1244CurrentChangeExportTests : TenantExportTestBase
{
    private const string ItemFile = "records/measurement_item.ndjson";
    private const string ChangeFile = "records/measurement_item_change.ndjson";
    private const string Forged = "偽の名前";

    /// <summary>項目2つ（どちらも範囲を1回変え、履歴が2行）と、標準の項目。</summary>
    private async Task<(TestTenant Tenant, string Item)> SeedAsync()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoginStaffAsync(tenant, "test-user-91", "架空 管理一", Role.Admin);
        await S.AddStandardAsync(admin);
        var items = new[] { await S.AddItemAsync(admin, "腹囲"), await S.AddItemAsync(admin, "首の太さ") };
        foreach (var item in items) await S.ExpectAsync(await S.ChangeAsync(admin, item, b => (b["rangeLow"], b["rangeHigh"]) = (10, 200)), System.Net.HttpStatusCode.OK);
        return (tenant, items[0]);
    }

    private static List<JsonObject> WithName(List<JsonObject> rows, string item, int? revision = null)
    {
        var row = rows.Single(r => (string)r["id"]! == item);
        row["name"] = Forged;
        if (revision is { } r) row["revision"] = r;
        return rows;
    }

    [Theory]
    [Trait("Req", "PI-26")]
    [Trait("Hazard", "HZ-135")]
    [InlineData("名前と revision を先へずらす")]
    [InlineData("名前を変え、同じ revision の履歴の行を消す")]
    [InlineData("同じ revision の履歴の行を消すだけ")]
    public async Task PI26_HZ135_an_export_with_changes_but_none_at_the_revision_of_the_item_is_refused_and_writes_nothing(string tamper)
    {
        var (tenant, item) = await SeedAsync();
        var folder = Clone(await ExportOkAsync(tenant));
        if (tamper.StartsWith("名前", StringComparison.Ordinal)) Rewrite(folder, ItemFile, rows => WithName(rows, item, tamper.Contains("ずらす", StringComparison.Ordinal) ? 3 : null));
        if (tamper.Contains("消す", StringComparison.Ordinal))
            Rewrite(folder, ChangeFile, rows => rows.Where(r => (string)r["itemId"]! != item || (int)r["revision"]! != 2).ToList());

        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);

        Assert.True(exit != 0, $"{tamper}：受け入れた");
        Assert.Contains("records.measurement_item_without_current_change", output, StringComparison.Ordinal);
        foreach (var hidden in new[] { Forged, "腹囲", item }) Assert.DoesNotContain(hidden, output, StringComparison.Ordinal); // 値・ID を出さない
        Assert.Empty(await TenantsOfAsync(target.Database));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM records.measurement_item"));
    }
}
