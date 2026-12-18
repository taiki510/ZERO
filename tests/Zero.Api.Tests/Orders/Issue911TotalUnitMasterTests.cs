using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Kernel.Identifiers;
using Zero.Modules.Orders;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 投与総量の単位のマスタ（#911、M3-12b、リスクA）の読み込みの受入試験。実装より先に qa が、実装者とは独立に書いた。実装前なので Status=Pending。
/// 受入条件（docs/specs/prescription-slips.md）：
/// PS-38（マスタの新しい版のファイルで、注射・外用の薬に totalUnits がないものは読み込みが master-total-units-missing で拒まれる。今の版（2026.12.1〜.3）の読み込み直しは拒まれない。3.4 の R6）、
/// PS-41（マスタの新しい版（totalUnits あり）を読み込め、今の版の読み込み直しが要約値の違いで止まらない＝今の版の要約値が変わっていない）、
/// 3.4 の架空のマスタ（2026.12.4 で ZX0101・ZXI001 にキット（桁0）、外用の架空薬に軟膏 g（桁1）・貼付剤 枚（桁0））、5.2（totalUnits の code・label・decimals）。
/// 読み込みは今の口 <see cref="OrdersModule.LoadMasterAsync(string, TenantId, string, CancellationToken)"/>（所有者の接続）を使う。
/// 起動時の読み込み（3.4 の R9）は DevApp/Issue911DevelopmentSeedTotalUnitTests。DB の守り（UPDATE・DELETE・TRUNCATE）は Issue911TotalQuantityDatabaseTests。
///
/// 推測した点（実装で食い違えば、設計メモか試験のどちらかを直す）：
/// M1 拒んだときの例外は、今の master-version-content-changed と同じく InvalidOperationException で、文言の先頭が符号（master-total-units-missing）。文言に薬の符号が出る（3.4「薬の符号を出す」）。
/// M2 「新しい版」はファイルの version の値で決まり、2026.12.1〜.3 より後の版（2026.12.9・2026.12.10・2027.1.1）はどれも対象。文字列の大小で比べる実装は 2026.12.10 を古い版と取り違えるので、それも当てる。
/// M3 2026.12.4 の外用の薬の符号は設計メモにないので、版の中の route = 'external' の行から探す。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "911")]
public sealed class Issue911TotalUnitMasterTests : OrdersTestBase
{
    private const string Source = "ZERO架空マスタ";

    /// <summary>今の埋め込みのファイルの要約値（Issue447PrescriptionExportTests.EmbeddedReleases と同じ値）。2026.12.4 を足しても変わらない（5.2・PS-41）。</summary>
    private static readonly (string Kind, string Version, string Sha)[] ExistingDigests =
    [
        ("drug", "2026.12.1", "4023a27dc041e6bf46669939c93b022c0954d3000262843d0427a09cd8789430"),
        ("drug", "2026.12.2", "64d38cae2cf7bf7be6c0721b864b550d24ff096e029789108487c1adb03cb036"),
        ("drug", "2026.12.3", "d22f12aaaf058498b53eaccdc1ab567b15fcea9667e022fb04fdb5449eb967de"),
        ("usage", "2026.12.1", "2d5e2b2fa6fe09ca884b11f6e90173c8e367487c4e651dec535f027650d87bf4"),
        ("usage", "2026.12.2", "ec4a813e9509102f5be466d068268e1a501f296ffa2a0440751b94e39f4ce57d"),
        ("usage", "2026.12.3", "219a615e70456c73481a84d31e9542dd5400db6f7fcd29d1ec3d80c1cefa76c3"),
    ];

    private static string Embedded(string version)
    {
        using var stream = typeof(OrdersModule).Assembly.GetManifestResourceStream($"Zero.Modules.Orders.Masters.zero-fictional-master-{version}.json")
            ?? throw new Xunit.Sdk.XunitException($"埋め込みのマスタ {version} がない（2026.12.4 は #911 の実装で足す。prescription-slips.md 3.4）");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private Task<int> LoadAsync(TestTenant tenant, string json) =>
        OrdersModule.LoadMasterAsync(Root.Database.OwnerConnectionString, new TenantId(tenant.Id), json, Ct);

    /// <summary>試験だけの出典のマスタのファイル。drugs は (符号, 投与経路, totalUnits の JSON か null（項目を書かない）)。</summary>
    private static string TestMasterJson(string version, params (string Code, string Route, string? TotalUnits)[] drugs)
    {
        var drugArray = new JsonArray();
        foreach (var (code, route, totals) in drugs)
        {
            var drug = new JsonObject
            {
                ["code"] = code,
                ["name"] = $"架空試験薬{code}",
                ["nameKana"] = "カクウシケンヤク",
                ["productUnit"] = route == "oral" ? "tablet" : "unit",
                ["strength"] = null,
                ["route"] = route,
                ["available"] = true,
                ["units"] = JsonNode.Parse(route == "oral"
                    ? """[ { "code": "tablet", "label": "錠", "substance": "product", "decimals": 1 } ]"""
                    : """[ { "code": "unit", "label": "単位", "substance": "product", "decimals": 0 } ]"""),
            };
            if (totals is not null) drug["totalUnits"] = JsonNode.Parse(totals);
            drugArray.Add(drug);
        }

        return new JsonObject
        {
            ["source"] = "ZERO試験マスタ（#911）",
            ["version"] = version,
            ["publishedOn"] = "2026-12-09",
            ["drugs"] = drugArray,
            ["usages"] = JsonNode.Parse("""[ { "code": "ZU0101", "name": "1日1回 朝食後", "timings": ["morning"], "timesPerDay": 1, "durationKind": "days", "available": true } ]"""),
        }.ToJsonString();
    }

    private async Task<long> ReleasesOfAsync(TestTenant tenant, string source, string version) =>
        await CountAsync("SELECT count(*) FROM orders.master_release WHERE tenant_id = @t AND source = @s AND version = @v", ("t", tenant.Id), ("s", source), ("v", version));

    // ======================= PS-38：注射・外用の単位の抜けを拒む（3.4 の R6） =======================

    [Theory]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-563")]
    [InlineData("2026.12.9", "injection", null)]
    [InlineData("2026.12.9", "external", null)]
    [InlineData("2026.12.9", "injection", "[]")]
    [InlineData("2026.12.10", "injection", null)]   // M2：文字列の大小では 2026.12.3 より前に並ぶ版
    [InlineData("2027.1.1", "external", "[]")]
    public async Task PS38_a_new_master_file_with_an_injection_or_external_drug_without_total_units_is_refused_master_total_units_missing(string version, string route, string? totals)
    {
        var s = await SetUpReceptionAsync();
        var json = TestMasterJson(version,
            ("ZXQ001", "oral", null),
            ("ZXQ002", "injection", """[ { "code": "kit", "label": "キット", "decimals": 0 } ]"""),
            ("ZXQ909", route, totals));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => LoadAsync(s.Tenant, json));

        Assert.StartsWith("master-total-units-missing", error.Message, StringComparison.Ordinal);
        Assert.Contains("ZXQ909", error.Message, StringComparison.Ordinal); // 抜けた薬の符号を出す
        Assert.DoesNotContain("ZXQ002", error.Message, StringComparison.Ordinal); // 揃った薬は挙げない
        Assert.Equal(0, await ReleasesOfAsync(s.Tenant, "ZERO試験マスタ（#911）", version)); // 版は何も入らない（医薬品も用法も）
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM orders.drug WHERE tenant_id = @t AND code LIKE 'ZXQ%'", ("t", s.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    public async Task PS38_a_new_master_file_whose_injection_and_external_drugs_all_have_total_units_loads_them_with_their_labels_and_decimals()
    {
        var s = await SetUpReceptionAsync();
        var json = TestMasterJson("2026.12.9",
            ("ZXQ001", "oral", null),
            ("ZXQ002", "injection", """[ { "code": "kit", "label": "キット", "decimals": 0 }, { "code": "pen", "label": "ペン", "decimals": 0 } ]"""),
            ("ZXQ003", "external", """[ { "code": "g", "label": "g", "decimals": 1 } ]"""));

        Assert.Equal(2, await LoadAsync(s.Tenant, json)); // 医薬品と用法の2つの版

        var rows = await CountAsync("SELECT count(*) FROM orders.drug_total_unit WHERE tenant_id = @t", ("t", s.Tenant.Id));
        Assert.Equal(3, rows);
        Assert.Equal("ZXQ002:kit:キット:0,ZXQ002:pen:ペン:0,ZXQ003:g:g:1", (string?)await ScalarAdminAsync("""
            SELECT string_agg(drug_code || ':' || unit_code || ':' || unit_label || ':' || decimals, ',' ORDER BY drug_code, unit_code)
            FROM orders.drug_total_unit WHERE tenant_id = @t
            """, ("t", s.Tenant.Id)));
        Assert.Equal(2, await ReleasesOfAsync(s.Tenant, "ZERO試験マスタ（#911）", "2026.12.9"));
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-310")]
    public async Task PS38_PS41_the_existing_embedded_releases_with_injection_drugs_and_no_total_units_load_and_reload_without_being_refused()
    {
        // 今の版のファイル（2026.12.1〜.3）は注射の薬（ZX0101・ZXI001）に totalUnits を持たないが、要約値を変えないため対象の外（3.4 の R6）
        var s = await SetUpReceptionAsync();
        foreach (var version in new[] { "2026.12.1", "2026.12.2", "2026.12.3" })
            await LoadAsync(s.Tenant, Embedded(version));
        foreach (var version in new[] { "2026.12.1", "2026.12.2", "2026.12.3" })
            Assert.Equal(0, await LoadAsync(s.Tenant, Embedded(version))); // 読み込み直しは何もしない（止まらない）

        Assert.Equal(0, await CountAsync("SELECT count(*) FROM orders.drug_total_unit WHERE tenant_id = @t", ("t", s.Tenant.Id)));
    }

    // ======================= PS-41：新しい版 2026.12.4 と、今の版の要約値 =======================

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-310")]
    public void PS41_the_digests_of_the_embedded_releases_2026_12_1_to_3_are_unchanged_and_2026_12_4_is_in_the_catalog()
    {
        // 今の版のファイルに手を入れない（totalUnits: [] を足すだけでも要約値が変わり、読み込み直しと古い書き出しの取り込みが止まる。5.2）
        var releases = OrderMasterCatalog.Releases;
        foreach (var (kind, version, sha) in ExistingDigests)
        {
            var release = Assert.Single(releases, r => r.Kind == kind && r.Source == Source && r.Version == version);
            Assert.Equal(sha, release.ContentSha256);
        }

        Assert.Single(releases, r => r.Kind == "drug" && r.Source == Source && r.Version == "2026.12.4");
        Assert.Single(releases, r => r.Kind == "usage" && r.Source == Source && r.Version == "2026.12.4");
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-310")]
    [Trait("Hazard", "HZ-563")]
    public async Task PS41_2026_12_4_loads_after_the_older_releases_and_reloading_any_of_them_is_not_stopped()
    {
        var s = await SetUpReceptionAsync();
        foreach (var version in new[] { "2026.12.1", "2026.12.2", "2026.12.3" })
            await LoadAsync(s.Tenant, Embedded(version));

        Assert.Equal(2, await LoadAsync(s.Tenant, Embedded("2026.12.4"))); // 医薬品と用法の2つの版が入る

        foreach (var version in new[] { "2026.12.1", "2026.12.2", "2026.12.3", "2026.12.4" })
            Assert.Equal(0, await LoadAsync(s.Tenant, Embedded(version))); // master-version-content-changed で止まらない
        Assert.Equal(8, await CountAsync("SELECT count(*) FROM orders.master_release WHERE tenant_id = @t AND source = @s", ("t", s.Tenant.Id), ("s", Source)));
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-563")]
    public async Task PS41_2026_12_4_gives_kits_to_both_fictional_insulins_and_total_units_to_every_injection_and_external_drug_and_none_to_oral_drugs()
    {
        var s = await SetUpReceptionAsync();
        await LoadAsync(s.Tenant, Embedded("2026.12.4"));
        var release = (Guid)(await ScalarAdminAsync("SELECT id FROM orders.master_release WHERE tenant_id = @t AND kind = 'drug' AND source = @s AND version = '2026.12.4'",
            ("t", s.Tenant.Id), ("s", Source)))!;
        async Task<string?> TotalsOf(string drug) => (string?)await ScalarAdminAsync("""
            SELECT string_agg(unit_code || ':' || unit_label || ':' || decimals, ',' ORDER BY unit_code)
            FROM orders.drug_total_unit WHERE release_id = @r AND drug_code = @d
            """, ("r", release), ("d", drug));

        // 架空インスリン注（3.4 の架空のマスタ）。どちらも投与経路は注射のまま
        foreach (var insulin in new[] { "ZX0101", "ZXI001" })
        {
            Assert.Equal("kit:キット:0", await TotalsOf(insulin));
            Assert.Equal("injection", (string?)await ScalarAdminAsync("SELECT route FROM orders.drug WHERE release_id = @r AND code = @d", ("r", release), ("d", insulin)));
        }

        // 外用の架空薬：軟膏（g・桁1）と貼付剤（枚・桁0）がある（M3）。名前は「架空」で始める
        var externals = await TextsAdminAsync("SELECT code || '|' || name FROM orders.drug WHERE release_id = @r AND route = 'external' ORDER BY code", ("r", release));
        Assert.NotEmpty(externals);
        Assert.All(externals, x => Assert.StartsWith("架空", x.Split('|')[1], StringComparison.Ordinal));
        var externalTotals = new List<string>();
        foreach (var x in externals) externalTotals.Add(await TotalsOf(x.Split('|')[0]) ?? "");
        Assert.Contains(externalTotals, t => t.Split(',').Contains("g:g:1"));
        Assert.Contains(externalTotals, t => t.Split(',').Contains("sheet:枚:0"));

        // 注射・外用の薬はどれも投与総量の単位を持ち（読み込みが拒まない形）、内服の薬は持たない
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM orders.drug d WHERE d.release_id = @r AND d.route IN ('injection', 'external')
              AND NOT EXISTS (SELECT 1 FROM orders.drug_total_unit u WHERE u.tenant_id = d.tenant_id AND u.release_id = d.release_id AND u.drug_code = d.code)
            """, ("r", release)));
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM orders.drug_total_unit u JOIN orders.drug d ON d.tenant_id = u.tenant_id AND d.release_id = u.release_id AND d.code = u.drug_code
            WHERE u.release_id = @r AND d.route = 'oral'
            """, ("r", release)));
    }

    private async Task<List<string>> TextsAdminAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct)) result.Add(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "");
        return result;
    }
}
