using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Zero.Kernel.Identifiers;
using Zero.Modules.Orders;
using static Zero.Api.Tests.Orders.MasterFiles;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 一度出した版の中身を変えないこと（#1668、設計メモ docs/specs/order-master-loading.md 4.4節、13.2節の MF-6。HZ-310）。
/// 要約値と、DB に入る行の値を固定する。どちらかが変わると、前に読み込んだ医療機関の書き出しが、新しい版の ZERO で取り込めなくなるか、量の読み方が変わる。
/// 今の main でも通る回帰試験（固定値は、読む部品を作り直す前の LoadMasterAsync で作った）。実装のPRで読む部品を替えても、変えずに通ること。
/// </summary>
[Trait("Issue", "1668")]
public sealed class Issue1668MasterDigestTests : Issue1668TestBase
{
    /// <summary>版（出典|版|種類）→ 要約値|DB に入る行の値の要約|行の数。足すのはよいが、変えない・消さない。</summary>
    private static readonly SortedDictionary<string, string> Fixed = new(StringComparer.Ordinal)
    {
    };

    [Fact]
    [Trait("Req", "NFR-033")]
    [Trait("Hazard", "HZ-310")]
    public async Task MF6_the_digest_and_every_stored_row_of_the_embedded_releases_and_of_the_samples_never_change()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var files = OrderMasterCatalog.Releases.DistinctBy(r => r.Resource).Select(OrderMasterCatalog.ReadJson)
            .Concat(new[] { Drugs, DrugsSecond, Diseases, LabTests, ContentMismatch }.Select(Text)).ToList();
        foreach (var json in files) await OrdersModule.LoadMasterAsync(Root.Database.OwnerConnectionString, new TenantId(tenant.Id), json, Ct);

        var actual = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var release in await TextsAsync("SELECT source || '|' || version || '|' || kind || '|' || content_sha256 FROM orders.master_release WHERE tenant_id = @t", ("t", tenant.Id)))
        {
            var parts = release.Split('|');
            var rows = await RowsAsync(await ReleaseIdAsync(tenant, parts[2], parts[1], parts[0]));
            rows.Sort(StringComparer.Ordinal);
            actual[string.Join('|', parts[..3])] = $"{parts[3]}|{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', rows))))}|{rows.Count}";
        }

        Assert.True(Fixed.All(f => actual.GetValueOrDefault(f.Key) == f.Value) && actual.Count == Fixed.Count,
            "固定した版の中身が変わった・消えた（中身を直すときは、版を上げた新しいファイルを足す）。今の値：\n" + string.Join('\n', actual.Select(a => $"[\"{a.Key}\"] = \"{a.Value}\",")));
    }

    [Fact]
    [Trait("Req", "NFR-033")]
    public void MF6_every_embedded_release_has_a_source_that_starts_with_ZERO_so_that_no_outside_file_can_ever_collide_with_it()
    {
        Assert.NotEmpty(OrderMasterCatalog.Releases);
        Assert.All(OrderMasterCatalog.Releases, r => Assert.StartsWith("ZERO", r.Source, StringComparison.Ordinal));
        Assert.DoesNotContain(new[] { Drugs, DrugsSecond, Diseases, LabTests, ContentMismatch }, f => ((string)Json(f)["source"]!).StartsWith("ZERO", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    [Trait("Req", "NFR-033")]
    [Trait("Hazard", "HZ-114")]
    [Trait("Status", "Pending")]
    public async Task MF6_the_embedded_masters_pass_the_same_checks_except_the_reserved_source_and_the_total_units_of_the_three_old_releases()
    {
        using var folder = new MasterFolder();
        foreach (var release in OrderMasterCatalog.Releases.DistinctBy(r => r.Resource))
        {
            var json = JsonNode.Parse(OrderMasterCatalog.ReadJson(release))!.AsObject();
            var reserved = (await MasterCommand.CheckAsync(folder.Write("master.json", json))).AssertExit(1, release.Resource);
            Assert.Contains(reserved.Problems, p => p.Code == "master.source_reserved");

            json["source"] = Source; // 出典の予約のほかに、合わない所がないか
            var run = await MasterCommand.CheckAsync(folder.Write("master.json", json));
            var old = json["drugs"] is not null && release.Version is "2026.12.1" or "2026.12.2" or "2026.12.3";
            run.AssertExit(old ? 1 : 0, release.Resource);
            if (old) Assert.All(run.Problems, p => Assert.Equal("master-total-units-missing", p.Code));
        }
    }
}
