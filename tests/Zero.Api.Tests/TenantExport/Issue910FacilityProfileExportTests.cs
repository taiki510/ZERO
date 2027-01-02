using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 医療機関の届け出た情報の書き出し・取り込み（#910、設計メモ docs/specs/prescription-slips.md の 13節のうち Access の部分）の受入試験。
/// 実装前の受入テスト（qa が実装より先に書いた）。
/// 根拠：項目の種類 access.facility_profile_version を足し、形の版を1つ上げる。古い版の書き出しは医療機関の情報なしとして取り込む。
/// 取り込みでは、医療機関の情報の版のつながりと、記録した職員が settings.update を持つ職種（管理者）であることを確かめ、
/// 元の入口（API）が境界でかける値の形の検査（5.7）と文字の共通の拒否を同じ関数でかける。
///
/// 実装の型はまだないので、運用者の手順（--export-tenant / --import-tenant）・HTTP の API・DB の表・書き出しのファイルだけを使う。
/// 設計メモにない点で推測したもの（実装で食い違えば、試験か設計メモのどちらかを直す）：
/// <list type="bullet">
/// <item>E1 ファイルは access/facility_profile_version.ndjson、項目名は列名のキャメルケース（version・prevVersion・name・prefectureCode・recordedBy など）。</item>
/// <item>E2 形の版：この試験を書いた時点の main の版は19（#539）。医療機関の情報を入れた版は 19 + 1（<see cref="PreviousFormatVersion"/>）。
///    先にほかの PR（M3-12b など）が版を上げたら、実装の PR でこの定数を合わせる。</item>
/// <item>E3 拒んだときの出力に、規則の符号かファイルの名前として facility_profile_version が出る（13節「規則の符号で、どのファイルの何行目かを出して拒む」。
///    規則の符号そのものは設計メモにないので照らさない）。</item>
/// </list>
/// 架空のデータだけを使う。
/// </summary>
[Trait("Issue", "910")]
public sealed class Issue910FacilityProfileExportTests : TenantExportTestBase
{
    /// <summary>この試験を書いた時点の main の書き出しの形の版（E2）。医療機関の情報を入れた版はこれの次。</summary>
    private const int PreviousFormatVersion = 19;

    private const string ProfileFile = "access/facility_profile_version.ndjson";
    private const string ProfileTable = "access.facility_profile_version";

    private sealed record ProfileScenario(TestTenant Tenant, TestStaff Admin, TestStaff Physician);

    private static JsonObject Body(int expectedVersion, string name, string address, string? phone, string prefectureCode, string institutionCode)
    {
        var body = new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["expectedVersion"] = expectedVersion, ["name"] = name, ["address"] = address,
            ["prefectureCode"] = prefectureCode, ["institutionCode"] = institutionCode,
        };
        if (phone is not null) body["phone"] = phone;
        return body;
    }

    /// <summary>管理者のいる軽い医療機関に、管理者が版1（電話あり）・版2（電話なし）を記録する。</summary>
    private async Task<ProfileScenario> SeedAsync()
    {
        var (tenant, admin, _, physician, _) = await SeedLightAsync("kakuu-01", admins: 1);
        var browser = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await browser.LoginAsync(admin.User, Clock.GetUtcNow())).StatusCode);
        foreach (var body in new[]
                 {
                     Body(0, "架空甲内科〈1〉", "架空県甲市架空町〈1〉番地", "000-1001-0001", "13", "0000001"),
                     Body(1, "架空甲内科〈2〉", "架空県甲市架空町〈2〉番地", null, "13", "0000001"),
                 })
        {
            var response = await browser.PostAsync("/api/facility-profile/versions", body);
            Assert.True(response.StatusCode == HttpStatusCode.Created, $"医療機関の情報の記録が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        }

        return new ProfileScenario(tenant, admin, physician);
    }

    private static Task<List<string>> ProfileRowsAsync(TestDatabase db, Guid tenantId) =>
        TextsAsync(db, $"SELECT (to_jsonb(v) - 'tenant_id')::text FROM {ProfileTable} v WHERE v.tenant_id = @t ORDER BY version", ("t", tenantId));

    private async Task AssertRefusedAsync(ProfileScenario sc, string folder, string why)
    {
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit != 0, $"細工した書き出しを受け入れた（{why}）：{output}");
        Assert.Contains("facility_profile_version", output, StringComparison.Ordinal); // E3
        Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM {ProfileTable} WHERE tenant_id = @t", ("t", sc.Tenant.Id)));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM access.staff WHERE tenant_id = @t", ("t", sc.Tenant.Id))); // 丸ごと拒む
    }

    private static void SetField(string folder, int version, string field, JsonNode? value) =>
        Rewrite(folder, ProfileFile, rows =>
        {
            foreach (var row in rows.Where(r => (int?)r["version"] == version)) row[field] = value?.DeepClone();
            return rows;
        });

    // ======================= 往復 =======================

    [Fact]
    [Trait("Req", "REQ-511")]
    [Trait("Req", "#274-8.1")]
    public async Task PS27_export_facility_profile_versions_round_trip_unchanged_and_the_format_version_is_raised_by_one()
    {
        var sc = await SeedAsync();
        var before = await ProfileRowsAsync(Root.Database, sc.Tenant.Id);
        Assert.Equal(2, before.Count); // 場面の作り方の誤りを先に落とす

        var (target, folder) = await RoundTripAsync(sc.Tenant);

        Assert.Equal(before, await ProfileRowsAsync(target.Database, sc.Tenant.Id));
        Assert.Equal(PreviousFormatVersion + 22, (int?)ManifestOf(folder)["formatVersion"]); // 医療機関の情報で版20、その後 #545（手での戻しと受付の設定）が版21に、#538（栄養指導の記録）が版22に、#911（処方の行の投与総量）が版23に、#546（問診）が版24に、#543（会計連携の検査・栄養指導の明細）が版25に、#949（検査結果への対応）が版26に、#541（処方箋の発行・交付・始末）が版27に、#547（記録のひな形）が版28に、#535（O欄への引用）が版29に、#562（検査漏れの列）が版30に、#609（患者の背景）が版31に、#557（台帳の登録の確かめと主担当の履歴）が版32に、#561（次回の目安による抽出の列）が版33に、#550（文書と様式）が版34に、#550 の C（印刷・交付・渡し方・設定）が版35に、#84（利用状態と変更の履歴）が版36に、#550 の D（記録の版の印刷）が版37に、#84 の実装B（権限の変更の申請と承認）が版38に、#84 の実装C（職員を登録した人）が版39に、#1635（診療科の版番号と変更の記録）が版40に、#1629（検査の依頼番号）が版41に上げた（#545・#538・#911・#546・#543・#949・#541・#547・#535・#562 の PR で合わせた）
        Assert.Equal(2, RowsOf(folder, ProfileFile).Count);
        Assert.Contains(ManifestOf(folder)["files"]!.AsArray(), f => (string?)f!["path"] == ProfileFile && (string?)f["itemType"] == ProfileTable);
    }

    [Fact]
    [Trait("Req", "REQ-511")]
    public async Task PS27_export_every_column_of_the_facility_profile_table_except_tenant_id_is_written()
    {
        var sc = await SeedAsync();
        var folder = await ExportOkAsync(sc.Tenant);
        var columns = await TextsAsync(Root.Database, "SELECT column_name FROM information_schema.columns WHERE table_schema = 'access' AND table_name = 'facility_profile_version'");
        var row = RowsOf(folder, ProfileFile).First();
        var exported = row.Select(p => System.Text.RegularExpressions.Regex.Replace(p.Key, "([A-Z])", m => "_" + m.Value.ToLowerInvariant())).ToList();
        var unassigned = columns.Where(c => c != "tenant_id" && !exported.Contains(c)).ToList();
        Assert.True(unassigned.Count == 0, $"{ProfileTable} の列 {string.Join(",", unassigned)} が書き出しにない");
        Assert.DoesNotContain("tenant_id", exported);
    }

    [Fact]
    [Trait("Req", "REQ-511")]
    public async Task PS27_export_an_export_of_the_previous_format_version_imports_with_no_facility_profile()
    {
        var sc = await SeedAsync();
        var folder = Clone(await ExportOkAsync(sc.Tenant));
        Issue345FormatVersionTests.MakeVersion19(folder); // 医療機関の情報のファイルと、版21（#545）で足した受付の設定・版22（#538）で足した栄養指導の記録・版23（#911）で足した投与総量・版24（#546）で足した問診のファイル・項目を外して版19にする

        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);
        Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM {ProfileTable} WHERE tenant_id = @t", ("t", sc.Tenant.Id)));
        Assert.True(await CountAsync(target.Database, "SELECT count(*) FROM access.staff WHERE tenant_id = @t", ("t", sc.Tenant.Id)) > 0);
    }

    [Fact]
    [Trait("Req", "REQ-511")]
    public async Task PS27_export_an_old_format_version_that_carries_the_facility_profile_file_is_refused()
    {
        var sc = await SeedAsync();
        var folder = Clone(await ExportOkAsync(sc.Tenant));
        Issue345FormatVersionTests.MakeVersion20(folder); // 版21（#545）・版22（#538）・版23（#911）・版24（#546）で足したものだけを外す（医療機関の情報のファイルは残す）
        RewriteManifest(folder, m => m["formatVersion"] = PreviousFormatVersion); // 古い版を名乗りながら新しいファイルを持つ

        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit != 0, $"古い版を名乗る書き出しに医療機関の情報のファイルがあるのに受け入れた：{output}");
        Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM {ProfileTable} WHERE tenant_id = @t", ("t", sc.Tenant.Id)));
    }

    // ======================= 細工の拒否（13節。件数とハッシュ値は書き直して目録の確かめを通す） =======================

    [Fact]
    [Trait("Req", "REQ-511")]
    public async Task PS27_export_a_file_whose_version_chain_is_broken_is_refused_whole()
    {
        var sc = await SeedAsync();
        var folder = Clone(await ExportOkAsync(sc.Tenant));
        Rewrite(folder, ProfileFile, rows => [.. rows.Where(r => (int?)r["version"] != 1)]); // 版2だけが残り、前の版（1）がない
        await AssertRefusedAsync(sc, folder, "版のつながりが切れている");
    }

    [Fact]
    [Trait("Req", "REQ-511")]
    [Trait("Req", "REQ-701")]
    public async Task PS27_export_a_version_recorded_by_staff_without_settings_update_is_refused_whole()
    {
        // 記録した職員を医師（settings.update を持たない職種）に書き換える（13節「記録した職員が settings.update を持つ職種」）
        var sc = await SeedAsync();
        var folder = Clone(await ExportOkAsync(sc.Tenant));
        SetField(folder, 1, "recordedBy", sc.Physician.StaffId.ToString());
        await AssertRefusedAsync(sc, folder, "記録した職員が管理者でない");
    }

    [Theory]
    [Trait("Req", "REQ-511")]
    [Trait("Hazard", "HZ-566")]
    [InlineData("prefectureCode", "48")]
    [InlineData("institutionCode", "000001")]
    [InlineData("institutionCode", "0000001\n")]
    [InlineData("phone", "0001001000")]
    [InlineData("name", "架空甲内科\u0007")]
    [InlineData("name", "架空甲​内科")]
    [InlineData("address", "")]
    public async Task PS27_export_a_value_the_api_would_refuse_is_refused_on_import_too(string field, string value)
    {
        // 元の入口（API）が境界でかける検査（5.7 の値の形と文字の共通の拒否）を、取り込みでも同じ関数でかける（13節）
        var sc = await SeedAsync();
        var folder = Clone(await ExportOkAsync(sc.Tenant));
        SetField(folder, 1, field, value);
        await AssertRefusedAsync(sc, folder, $"{field} の値の形の誤り");
    }
}
