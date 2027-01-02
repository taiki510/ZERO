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
        ["ZERO架空マスタ|2026.12.1|disease"] = "d5ce17c2f246bd4e4d47c0df53755528de52f6bbd2bad70f9d126f0698b71ada|88313eca68cf8bdf68c795efd842eee13bfbfbce90196bf885929f13f264ba9d|14",
        ["ZERO架空マスタ|2026.12.1|drug"] = "4023a27dc041e6bf46669939c93b022c0954d3000262843d0427a09cd8789430|94f0b9c956b4b93132ad3e8049fbb4fd929c8c03fa6fc14788fd87d158394c60|20",
        ["ZERO架空マスタ|2026.12.1|lab"] = "7764e611fd144aa1d1717c92a47d67cb243c51813834683b314a7acf08f0a8c8|4b48c3a27f24a7193eb5845b8e774af6093dc18b6e311fae92cd613d6e543a25|12",
        ["ZERO架空マスタ|2026.12.1|usage"] = "2d5e2b2fa6fe09ca884b11f6e90173c8e367487c4e651dec535f027650d87bf4|23669e12c37426397a2574e5e091d9432d69f216066e69b03c5a3de3779a26e8|6",
        ["ZERO架空マスタ|2026.12.2|disease"] = "8f31e1a46db1a5b312e0098d51c40ef079b9ef8a9052e956f7e06ac63f86e97f|88313eca68cf8bdf68c795efd842eee13bfbfbce90196bf885929f13f264ba9d|14",
        ["ZERO架空マスタ|2026.12.2|drug"] = "64d38cae2cf7bf7be6c0721b864b550d24ff096e029789108487c1adb03cb036|f1fca624553376ffa88eb1d789e3dd413e2582c78613ee6a7d0fcc492fc6554a|20",
        ["ZERO架空マスタ|2026.12.2|lab"] = "7bfcaadf621a18a56474c1b1a99d72b6666093f282144cc38ebc2f2a9bd0cfb0|4d85f7eb773b3d48fe4eecf48b5fd97d010df6e2ab964ea4f8c53aef5721649e|12",
        ["ZERO架空マスタ|2026.12.2|usage"] = "ec4a813e9509102f5be466d068268e1a501f296ffa2a0440751b94e39f4ce57d|23669e12c37426397a2574e5e091d9432d69f216066e69b03c5a3de3779a26e8|6",
        ["ZERO架空マスタ|2026.12.3|drug"] = "d22f12aaaf058498b53eaccdc1ab567b15fcea9667e022fb04fdb5449eb967de|309776e3a444f44eea0d6730b1e60a6d77daaae1ebb9bc8b2259ef001c6017fb|29",
        ["ZERO架空マスタ|2026.12.3|usage"] = "219a615e70456c73481a84d31e9542dd5400db6f7fcd29d1ec3d80c1cefa76c3|07b3297d4cdf2db209da2d60fcc2bf1a3da3a16073cf9eb66f35803ebc3a2160|6",
        ["ZERO架空マスタ|2026.12.4|drug"] = "fc62fb104520b1b5a077c0c601e89d91722087ede38954f7461636e277062105|09b822d8146d1688e297bc28ee5f5716896f2e251967093309dcefe8e2492473|37",
        ["ZERO架空マスタ|2026.12.4|usage"] = "c502ba8281bc38be4fb91d0add49af60219e347028b75f70a42e52a07ded21e9|c1ae04e758501bbd303769c6693359bb4995a3bd9a222b867df8eb0726c6c4f2|7",
        ["架空の外部マスタ|2027.1.1|disease"] = "94c7f9cdc581147bec3caa69aa15ae2465695e838a149de411d5f2c686faa28e|9bbf26311b65a773cd6f3da7919c1ad1310b50b0d42c2822b4b3a96713cf4ac7|6",
        ["架空の外部マスタ|2027.1.1|drug"] = "b0db152057b191966df96dbe54a4ab4921b8717b61125e1627edd2604c5d18d8|9a160ad50e6c9c8a3e7d144e670ca8444de664bad0e2f74646fff3fced9904d3|20",
        ["架空の外部マスタ|2027.1.1|lab"] = "c31fd8aefe9357db1cc08029d291528ab601067f4ac55d0a224b8fabdc9683c9|cc6486c0d49a5b29e165b51a0b9ecb1a70bd2eaf9cf1db0e0739795836d46b00|7",
        ["架空の外部マスタ|2027.1.1|usage"] = "bd4213e85319d937c80c1c979c98353498263b7ce9b38db41191224444f6a52a|6fb9d9966a4327af0182350a07ec6745a604ad246dbdf71f88b7af2278f3636b|5",
        ["架空の外部マスタ|2027.1.9|drug"] = "9ad880a49e0b6b787f5b8c354402786171c635cfd96ae916be24cfa62c0d36bf|988b5e8f85250ce09306cd2a0e1a73106af1acb64498da49b2e0a5d123d91fb1|3",
        ["架空の外部マスタ|2027.1.9|usage"] = "a103fa3334d705c75a50e423edf1bec313ffb5a90016798386cf7633d8649f0f|d96ad5496a4a810b5a49cce8bc481578fd2f4d28cedcdd216466e124980efced|1",
        ["架空の外部マスタ|2027.2.1|drug"] = "6bed69520d87e326292d57da80a80bd0002ce24332b337b8c59c4fc2a332bb35|f397b2535bdc771f43b69bb4a983576c0aac427a0aaad7d8fed14aee4061b334|22",
        ["架空の外部マスタ|2027.2.1|usage"] = "2e1097442ebbb975192c8f4496dd324579c727ec73bb5ced7336fb3f984f027b|f0e5d932cb8b6f53d543b8dee0b7ecaa1741d212ffba0204d87b01c9051353af|6",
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
