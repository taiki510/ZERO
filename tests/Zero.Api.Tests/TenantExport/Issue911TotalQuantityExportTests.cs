using System.Text.Json.Nodes;
using static Zero.Api.Tests.TenantExport.OrdersExportCatalog;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 投与総量を書き出し・取り込みに入れる（#911、M3-12b、リスクA。設計メモ docs/specs/prescription-slips.md の 13節のうち「orders.prescription_line に
/// totalAmount・totalUnit・totalUnitDecimals を足す。形の版を1つ上げる。古い版の書き出しは投与総量なしとして取り込む」と、
/// 「元の入口（API）が境界でかける検査を取り込みでも同じ関数でかける：投与総量の桁と単位（行の外部キーと同じ確かめ）」）の受入試験。
/// 実装より先に qa が、実装者とは独立に書いた。
///
/// 実装の型はまだないので、運用者の手順（--export-tenant / --import-tenant）・HTTP の API・DB の表・書き出しのファイルだけを使う。
/// マスタは埋め込みの目録の 2026.12.4（#911 の実装で足す）を <see cref="TenantExportTestBase.LoadCatalogMasterAsync"/> で読み込む。
/// 推測した点（実装で食い違えば、試験か設計メモのどちらかを直す）：
/// <list type="bullet">
/// <item>X1 項目名は列名のキャメルケース（totalAmount・totalUnit・totalUnitDecimals）。量は今の doseAmount と同じ小数点以下4桁の10進の文字列（tenant-export.md 15.4）。
///    投与総量のない行の3つの項目は null（項目を省いてもよい）。<see cref="OrdersExportCatalog.Keys"/> の行の項目の一覧（関門ではない試験の表）は実装の PR で足す。</item>
/// <item>X2 形の版：この試験を書いた時点の main の版は22（#538）。投与総量を入れた版は 22 + 1。先にほかの PR（M3-12c など）が版を上げたら、実装の PR でこの定数と
///    「前の版」の作り方を合わせる。</item>
/// <item>X3 拒んだときの出力に、規則の符号かファイルの名前として prescription_line が出る（13節「規則の符号で、どのファイルの何行目かを出して拒む」。符号は設計メモにないので照らさない）。</item>
/// </list>
/// 架空のデータだけを使う。
/// </summary>
[Trait("Issue", "911")]
public sealed class Issue911TotalQuantityExportTests : TenantExportTestBase
{
    /// <summary>この試験を書いた時点の main の書き出しの形の版（X2）。</summary>
    private const int PreviousFormatVersion = 22;

    private const string CatalogDrugVersion4 = "2026.12.4";

    private static readonly string[] TotalKeys = ["totalAmount", "totalUnit", "totalUnitDecimals"];

    private static readonly string[] TotalColumns = ["total_amount", "total_unit", "total_unit_decimals"];

    private sealed record TotalScenario(Scenario S, CatalogRelease R4, string ExternalDrug, string ExternalTotalUnit, int ExternalTotalDecimals);

    /// <summary>
    /// 7.3節の場面に 2026.12.4 を読み込み、p1 の受付に、インスリン（時点ごと・投与総量 3キット）・内服（投与総量なし）・外用（投与総量 1）の3行の処方を確定する。
    /// 外用の薬の符号と単位は設計メモにないので、版の route = 'external' の行から読む。
    /// </summary>
    private async Task<TotalScenario> SeedAsync()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var r4 = await LoadCatalogMasterAsync(s.Tenant, CatalogDrugVersion4);
        var external = (await TextsAsync(Root.Database, """
            SELECT d.code || '|' || du.unit_code || '|' || tu.unit_code || '|' || tu.decimals
            FROM orders.drug d
            JOIN orders.drug_unit du ON du.tenant_id = d.tenant_id AND du.release_id = d.release_id AND du.drug_code = d.code AND du.substance = 'product'
            JOIN orders.drug_total_unit tu ON tu.tenant_id = d.tenant_id AND tu.release_id = d.release_id AND tu.drug_code = d.code
            WHERE d.release_id = @r AND d.route = 'external' AND d.available ORDER BY d.code, du.unit_code, tu.unit_code LIMIT 1
            """, ("r", r4.DrugRelease))).Single().Split('|');
        var p1 = s.PatientIds[0];
        var encounter = await CreateOkAsync(s.Setup.Clerk, CreateBody(p1, s.Setup, department: s.Setup.Diabetes, visitKind: "return",
            sameDayReason: "別の診療科の受診（試験）", acknowledged: false));
        var insulin = CatalogLine(r4, 1, CatalogInsulin, CatalogPerTiming(("morning", "6"), ("noon", "4"), ("evening", "8")), CatalogTid, "28");
        insulin["total"] = new JsonObject { ["amount"] = "3", ["unit"] = "kit" };
        var externalLine = CatalogLine(r4, 3, external[0], CatalogUniform("1", external[1]), CatalogTid, "14");
        externalLine["total"] = new JsonObject { ["amount"] = "1", ["unit"] = external[2] };
        await FinalizedPrescriptionAsync(s.Setup.Physician, encounter, p1, [], insulin, CatalogLine(r4, 2, CatalogDrugA, CatalogUniform("1")), externalLine);
        return new TotalScenario(s, r4, external[0], external[2], int.Parse(external[3], System.Globalization.CultureInfo.InvariantCulture));
    }

    private static Task<List<string>> TotalsAsync(TestDatabase db, Guid tenantId) =>
        TextsAsync(db, """
            SELECT content_id || '|' || line_no || '|' || drug_code || '|' || coalesce(total_amount::text, '-') || '|' || coalesce(total_unit, '-') || '|' ||
                   coalesce(total_unit_decimals::text, '-')
            FROM orders.prescription_line WHERE tenant_id = @t ORDER BY 1
            """, ("t", tenantId));

    private static string? Text(JsonNode? node) =>
        node is null ? null : node.GetValueKind() == System.Text.Json.JsonValueKind.String ? (string?)node : node.ToJsonString();

    private async Task AssertRefusedAsync(TotalScenario x, string folder, string why)
    {
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit != 0, $"細工した書き出しを受け入れた（{why}）：{output}");
        Assert.Contains("prescription_line", output, StringComparison.Ordinal); // X3
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM orders.prescription WHERE tenant_id = @t", ("t", x.S.Tenant.Id)));
    }

    private static void EditLine(string folder, Func<JsonObject, bool> which, Action<JsonObject> edit) =>
        Rewrite(folder, LineFile, rows =>
        {
            var hit = rows.Where(which).ToList();
            Assert.NotEmpty(hit); // 細工の対象がない（場面の作り方の誤り）を先に落とす
            foreach (var row in hit) edit(row);
            return rows;
        });

    private static bool IsInsulinWithTotal(JsonObject r) => (string?)r["drugCode"] == CatalogInsulin && Text(r["totalUnit"]) == "kit";

    // ======================= 往復と形の版 =======================

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Req", "#274-8.1")]
    [Trait("Hazard", "HZ-114")]
    public async Task PS43_export_line_totals_are_written_as_three_fields_and_round_trip_unchanged_and_the_format_version_is_raised_by_one()
    {
        var x = await SeedAsync();
        var before = await TotalsAsync(Root.Database, x.S.Tenant.Id);
        Assert.Contains(before, l => l.EndsWith("|3.0000|kit|0", StringComparison.Ordinal)); // 場面の作り方の誤りを先に落とす

        var (target, folder) = await RoundTripAsync(x.S.Tenant);

        Assert.Equal(before, await TotalsAsync(target.Database, x.S.Tenant.Id));
        Assert.Equal(PreviousFormatVersion + 19, (int?)ManifestOf(folder)["formatVersion"]); // 投与総量は版23で足し、#546（問診）が版24に、#543（会計連携の検査・栄養指導の明細）が版25に、#949（検査結果への対応）が版26に、#541（処方箋の発行・交付・始末）が版27に、#547（記録のひな形）が版28に、#535（O欄への引用）が版29に、#562（検査漏れの列）が版30に、#609（患者の背景）が版31に、#557（台帳の登録の確かめと主担当の履歴）が版32に、#561（次回の目安による抽出の列）が版33に、#550（文書と様式）が版34に、#550 の C（印刷・交付・渡し方・設定）が版35に、#84（利用状態と変更の履歴）が版36に、#550 の D（記録の版の印刷）が版37に、#84 の実装B（権限の変更の申請と承認）が版38に、#84 の実装C（職員を登録した人）が版39に、#1635（診療科の版番号と変更の記録）が版40に、#1629（検査の依頼番号）が版41に上げた（#546・#543・#949・#541・#547・#535・#562 の PR で合わせた）
        var rows = RowsOf(folder, LineFile);
        var insulin = Assert.Single(rows, IsInsulinWithTotal);
        Assert.Equal("3.0000", Text(insulin["totalAmount"])); // 量と同じく小数点以下4桁の10進の文字列（X1）
        Assert.Equal("0", Text(insulin["totalUnitDecimals"]));
        var external = Assert.Single(rows, r => (string?)r["drugCode"] == x.ExternalDrug);
        Assert.Equal(x.ExternalTotalUnit, Text(external["totalUnit"]));
        // 投与総量のない行は3つとも null（か項目がない）
        foreach (var oral in rows.Where(r => (string?)r["drugCode"] == CatalogDrugA))
            foreach (var key in TotalKeys)
                Assert.Null(Text(oral[key]));
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    public async Task PS43_export_every_line_row_carries_the_three_total_fields_and_no_total_column_is_left_out()
    {
        var x = await SeedAsync();
        var folder = await ExportOkAsync(x.S.Tenant);
        var columns = await TextsAsync(Root.Database, "SELECT column_name FROM information_schema.columns WHERE table_schema = 'orders' AND table_name = 'prescription_line' AND column_name LIKE 'total%' ORDER BY 1");
        Assert.Equal(TotalColumns, columns.ToArray());
        foreach (var row in RowsOf(folder, LineFile).Where(r => Text(r["totalAmount"]) is not null))
            foreach (var key in TotalKeys)
                Assert.True(row.ContainsKey(key), $"投与総量のある行に {key} がない");
        Assert.Contains(RowsOf(folder, LineFile), r => Text(r["totalAmount"]) is not null);
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-310")]
    public async Task PS43_export_an_export_of_the_previous_format_version_imports_its_lines_with_no_total()
    {
        // 古い版の書き出し（投与総量のなかった時代）は、投与総量なしとして取り込む。注射の確定版も、投与総量のない古い処方としてそのまま入る
        var x = await SeedAsync();
        var folder = Clone(await ExportOkAsync(x.S.Tenant));
        // #546 が版24（問診）を足したので、問診のファイルを先に外して版23にする（外さないと、版22を名乗る書き出しが問診のファイルで拒まれる。#546 の PR で合わせた）
        Issue345FormatVersionTests.MakeVersion23(folder);
        Rewrite(folder, LineFile, rows =>
        {
            foreach (var row in rows)
                foreach (var key in TotalKeys)
                    row.Remove(key);
            return rows;
        });
        RewriteManifest(folder, m => m["formatVersion"] = PreviousFormatVersion);

        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);

        var totals = await TotalsAsync(target.Database, x.S.Tenant.Id);
        Assert.NotEmpty(totals);
        Assert.All(totals, l => Assert.EndsWith("|-|-|-", l, StringComparison.Ordinal));
        Assert.True(await CountAsync(target.Database, "SELECT count(*) FROM orders.prescription_version WHERE tenant_id = @t", ("t", x.S.Tenant.Id)) > 0);
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-310")]
    public async Task PS43_export_an_old_format_version_that_carries_total_fields_is_refused()
    {
        var x = await SeedAsync();
        var folder = Clone(await ExportOkAsync(x.S.Tenant));
        // #546 が版24（問診）を足したので、問診のファイルを先に外す（外さないと問診のファイルでも拒まれ、投与総量の項目で拒まれることを確かめなくなる。#546 の PR で合わせた）
        Issue345FormatVersionTests.MakeVersion23(folder);
        RewriteManifest(folder, m => m["formatVersion"] = PreviousFormatVersion); // 古い版を名乗りながら投与総量の項目を持つ

        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit != 0, $"古い版を名乗る書き出しに投与総量の項目があるのに受け入れた：{output}");
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM orders.prescription WHERE tenant_id = @t", ("t", x.S.Tenant.Id)));
    }

    // ======================= 細工の拒否（13節：投与総量の桁と単位を、行の外部キーと同じく確かめる。件数とハッシュ値は書き直して目録の確かめを通す） =======================

    [Theory]
    [Trait("Req", "REQ-511-2")]
    [Trait("Req", "REQ-402-2")]
    [Trait("Hazard", "HZ-114")]
    [InlineData("dose-unit-as-total-unit")]
    [InlineData("another-drugs-total-unit")]
    [InlineData("decimals-not-the-masters")]
    [InlineData("amount-beyond-decimals")]
    [InlineData("amount-not-positive")]
    [InlineData("unit-without-amount")]
    [InlineData("amount-without-unit")]
    [InlineData("total-on-an-oral-line")]
    public async Task PS43_export_a_line_total_the_api_would_refuse_is_refused_on_import_whole(string tamper)
    {
        var x = await SeedAsync();
        var folder = Clone(await ExportOkAsync(x.S.Tenant));
        switch (tamper)
        {
            case "dose-unit-as-total-unit":
                EditLine(folder, IsInsulinWithTotal, r => r["totalUnit"] = "unit"); // インスリンの1回量の単位
                break;
            case "another-drugs-total-unit":
                EditLine(folder, IsInsulinWithTotal, r => { r["totalUnit"] = x.ExternalTotalUnit; r["totalUnitDecimals"] = x.ExternalTotalDecimals; });
                break;
            case "decimals-not-the-masters":
                EditLine(folder, IsInsulinWithTotal, r => r["totalUnitDecimals"] = 1);
                break;
            case "amount-beyond-decimals":
                EditLine(folder, IsInsulinWithTotal, r => r["totalAmount"] = "1.5000");
                break;
            case "amount-not-positive":
                EditLine(folder, IsInsulinWithTotal, r => r["totalAmount"] = "0.0000");
                break;
            case "unit-without-amount":
                EditLine(folder, IsInsulinWithTotal, r => r["totalAmount"] = null);
                break;
            case "amount-without-unit":
                EditLine(folder, IsInsulinWithTotal, r => { r["totalUnit"] = null; r["totalUnitDecimals"] = null; });
                break;
            case "total-on-an-oral-line":
                EditLine(folder, r => (string?)r["drugCode"] == CatalogDrugA, r => { r["totalAmount"] = "1.0000"; r["totalUnit"] = "kit"; r["totalUnitDecimals"] = 0; });
                break;
        }

        await AssertRefusedAsync(x, folder, tamper);
    }
}
