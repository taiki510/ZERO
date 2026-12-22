using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 処方箋の量の書き方・止める行・ページの割り方の受入試験（#541、リスクA。prescription-slips.md 6節・17.7、12.1 の PS-15〜PS-19・PS-47）。実装より先に qa が書いた。
///
/// 段の数え方の期待値（17.7。容量は1枚目 14段・2枚目以降 13段、薬名22・分量15・用法と留意事項32）は、設計メモの式から手で数えた値を試験の中に書く
/// （同じ式を試験の中で作り直して比べると、数え方の誤りを写すため）。
/// 確かめていない項目（PS-47）：桁の上限の値に【原薬量】を付けた分量は、今の量の桁（整数部8桁）では1段（15字）を超えないので、分量の折り返しは
/// 「時点ごとに異なる」と、名前の長い投与総量の単位で確かめる。紙の上のはみ出しは PS-44（#996）。
/// </summary>
[Trait("Status", "Pending")]
public sealed partial class Issue541SlipContentTests : Issue541SlipTestBase
{
    [GeneratedRegex("[０-９]|分[0-9]|×|[0-9],[0-9]")]
    private static partial Regex ForbiddenWriting();

    private static (string Label, string Quantity, string Directions, string? Note) TextOf(JsonNode line) =>
        ((string)line["quantityLabel"]!, (string)line["quantityText"]!, (string)line["directionsText"]!, (string?)line["noteText"]);

    // ======================= PS-15・PS-18 =======================

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Req", "REQ-402-10")]
    [Trait("Req", "REQ-402-14")]
    [Trait("Hazard", "HZ-563")]
    public async Task PS15_PS18_each_kind_of_line_is_written_with_its_quantity_label_basis_and_directions_as_in_the_design_examples()
    {
        var w = await WorldAsync();
        var r = await FinalizedAsync(w, await VisitAsync(w),
            StandardLine(w.M, 1, "1"),
            Line(w.M, 2, DrugA, Uniform("250", "mg", substance: "ingredient"), Tid, "28"),
            InsulinLine(w.M, 3),
            Line(w.M, 4, DrugA, Uniform("1"), Prn, "10", "times"),
            Line(w.M, 5, DrugA, PerTiming("tablet", "product", ("morning", "1"), ("noon", "1"), ("evening", "2")), Tid, "28"),
            Line(w.M, 6, DrugA, Uniform("4.5", per: "daily"), Tid, "7", note: "朝は食後すぐに"),
            OintmentLine(w.M, 7, "50"),
            Line(w.M, 8, DrugA, Uniform("0.5"), Tid, "14"));
        var issued = await IssueOkAsync(w, r);
        var lines = LinesOf(issued.Document);
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8], lines.Select(l => (int)l["lineNo"]!));

        // 6.2 の例の文字
        Assert.Equal(("1日分量", "3錠（製剤量）", "1回1錠（製剤量）　1日3回 毎食後　28日分", null), TextOf(lines[0]));
        Assert.Equal(("1日分量", "750mg【原薬量】", "1回250mg【原薬量】　1日3回 毎食後　28日分", null), TextOf(lines[1]));
        Assert.Equal(("投与総量", "3キット（製剤量）", "1回 朝6単位・昼4単位・夕8単位（製剤量）　1日3回 毎食直前　28日分", null), TextOf(lines[2]));
        Assert.Equal(("1回分量", "1錠（製剤量）", "1回1錠（製剤量）　頓用 痛いとき　10回分", null), TextOf(lines[3]));
        // 時点ごとに違う内服は、合計を刷らない（REQ-402 の14）
        Assert.Equal(("1日分量", "時点ごとに異なる（用法及び用量の欄）", "1回 朝1錠・昼1錠・夕2錠（製剤量）　1日3回 毎食後　28日分", null), TextOf(lines[4]));
        // 1日量で入れて1回量が求まる行は、1回量を量の型の1か所で求める
        Assert.Equal(("1日分量", "4.5錠（製剤量）", "1回1.5錠（製剤量）　1日3回 毎食後　7日分", "朝は食後すぐに"), TextOf(lines[5]));
        // 外用も投与総量。末尾の0を付けない
        Assert.Equal(("投与総量", "50g（製剤量）", "1回2.5g（製剤量）　1日2回 患部に塗布　14日分", null), TextOf(lines[6]));
        Assert.Equal(("1日分量", "1.5錠（製剤量）", "1回0.5錠（製剤量）　1日3回 毎食後　14日分", null), TextOf(lines[7]));

        // PS-18：量と用法の文字のどれにも「×3」「3×」「分3」・全角の数字・桁の区切りがない
        foreach (var line in lines)
            foreach (var key in new[] { "quantityLabel", "quantityText", "directionsText", "noteText" })
                Assert.DoesNotMatch(ForbiddenWriting(), (string?)line[key] ?? "");
        foreach (var key in new[] { "slipDateText", "slipLabel" }) Assert.DoesNotMatch(ForbiddenWriting(), (string)issued.Document[key]!);
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-563")]
    public async Task PS15_per_timing_doses_that_are_all_equal_still_print_the_daily_amount()
    {
        var w = await WorldAsync();
        var r = await FinalizedAsync(w, await VisitAsync(w), Line(w.M, 1, DrugA, PerTiming("tablet", "product", ("morning", "1"), ("noon", "1"), ("evening", "1")), Tid, "28"));
        var line = Assert.Single(LinesOf((await IssueOkAsync(w, r)).Document));
        Assert.Equal(("1日分量", "3錠（製剤量）"), ((string)line["quantityLabel"]!, (string)line["quantityText"]!));
    }

    // ======================= PS-16・PS-17 =======================

    /// <summary>
    /// 投与総量のない注射・外用の確定版を作る。今は確定で止まる（#911）ので、確定した後に管理用の接続で投与総量を消し、投与総量を求める前に確定した行の形にする。
    /// oldRelease なら、行の版の投与総量の単位も消す（＝投与総量の単位を持たない古い版 2026.12.3 を指す確定版の形）。
    /// </summary>
    private async Task<RxOf> WithoutTotalAsync(World w, bool oldRelease, int lineNo, params JsonObject[] lines)
    {
        var r = await FinalizedAsync(w, await VisitAsync(w), lines);
        var content = await VersionContentIdAsync(r.V);
        await ReplicaAsync(("UPDATE orders.prescription_line SET total_amount = NULL, total_unit = NULL, total_unit_decimals = NULL WHERE content_id = @c AND line_no = @n",
            [("c", content), ("n", (short)lineNo)]));
        if (oldRelease)
        {
            await ReplicaAsync(("DELETE FROM orders.drug_total_unit WHERE release_id = @r", [("r", w.M.DrugRelease)]));
            Assert.Equal(0, await CountAsync("SELECT count(*) FROM orders.drug_total_unit WHERE release_id = @r", ("r", w.M.DrugRelease)));
        }

        return r;
    }

    [Theory]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-563")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PS16_an_injection_line_without_a_total_quantity_is_not_printed_whichever_master_release_it_points_to_and_prints_after_a_correction(bool oldRelease)
    {
        var w = await WorldAsync();
        var r = await WithoutTotalAsync(w, oldRelease, 2, StandardLine(w.M, 1, "1"), InsulinLine(w.M, 2));
        var rows = await SlipRowsAsync(w.Tenant);
        AssertOnly(await NotPrintableAsync(await IssueAsync(w.Clerk, r)), "total-quantity-missing", 2);
        Assert.Equal(rows, await SlipRowsAsync(w.Tenant));
        var entry = await RxEntryAsync(w, r);
        Assert.False(entry["printable"]!.GetValue<bool>());
        Assert.Contains(("total-quantity-missing", 2), BlockersOf(entry));

        // 今の版の薬を選び直して投与総量を入れた訂正の後は刷れる
        var current = oldRelease ? await SeedTotalMastersAsync(w.Tenant, "2026.12.5") : w.M;
        var (fixedRx, _) = await CorrectAsync(w, r, "outside", StandardLine(current, 1, "1"), InsulinLine(current, 2, "3"));
        Assert.Equal("投与総量", (string)LinesOf((await IssueOkAsync(w, fixedRx)).Document)[1]["quantityLabel"]!);
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-563")]
    public async Task PS16_an_external_line_without_a_total_quantity_is_not_printed()
    {
        var w = await WorldAsync();
        var r = await WithoutTotalAsync(w, false, 1, OintmentLine(w.M, 1));
        AssertOnly(await NotPrintableAsync(await IssueAsync(w.Clerk, r)), "total-quantity-missing", 1);
        Assert.Equal(0, (await SlipRowsAsync(w.Tenant))[0]);
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Req", "REQ-402-14")]
    [Trait("Hazard", "HZ-563")]
    public async Task PS17_a_daily_dose_that_does_not_divide_into_one_dose_is_not_printed()
    {
        var w = await WorldAsync();
        var r = await FinalizedAsync(w, await VisitAsync(w), StandardLine(w.M, 1, "1"), Line(w.M, 2, DrugA, Uniform("1", per: "daily"), Tid, "28")); // 1錠を3回には割り切れない
        AssertOnly(await NotPrintableAsync(await IssueAsync(w.Clerk, r)), "once-not-convertible", 2);
        Assert.Equal(0, (await SlipRowsAsync(w.Tenant))[0]);
    }

    [Theory]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-563")]
    [InlineData("UPDATE orders.prescription_line SET dose_per = 'daily' WHERE content_id = @c AND line_no = 1", "as-needed-requires-once")]
    [InlineData("UPDATE orders.prescription_line SET duration_kind = 'days' WHERE content_id = @c AND line_no = 1", "as-needed-requires-times")]
    public async Task PS17_an_as_needed_line_with_a_daily_dose_or_a_number_of_days_is_not_printed(string sql, string code)
    {
        // 今は保存で止まる（#911 の 3.5）ので、止める前に確定した行の形を管理用の接続で作る
        var w = await WorldAsync();
        var r = await FinalizedAsync(w, await VisitAsync(w), Line(w.M, 1, DrugA, Uniform("1"), Prn, "10", "times"));
        await ReplicaAsync((sql, [("c", await VersionContentIdAsync(r.V))]));
        Assert.Contains((code, 1), await NotPrintableAsync(await IssueAsync(w.Clerk, r)));
        Assert.Equal(0, (await SlipRowsAsync(w.Tenant))[0]);
    }

    // ======================= PS-19・PS-47（段とページ） =======================

    /// <summary>補足の文字：量を含まない全角の字だけ（補足の量の確かめ REQ-402 の3 に当たらない）。</summary>
    private static string Wide(int n) => new('あ', n);

    /// <summary>ふつうの内服の行（薬名1段＋用法1段＝2段）を from から to まで。</summary>
    private static IEnumerable<JsonObject> Plain(World w, int from, int to) => Enumerable.Range(from, to - from + 1).Select(n => StandardLine(w.M, n, "1"));

    /// <summary>発行の写しと preview のページの割り方が同じであることを確かめ、割り方を返す（6.7）。</summary>
    private static async Task<string> LayoutOfIssueAsync(World w, RxOf r)
    {
        var preview = LayoutOf((await RxEntryAsync(w, r))["preview"]!);
        var issued = await IssueOkAsync(w, r);
        Assert.Equal(preview, LayoutOf(issued.Document));
        return preview;
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-562")]
    [Trait("Hazard", "HZ-563")]
    public async Task PS19_a_prescription_beyond_one_page_is_split_between_lines_and_every_page_says_its_number_of_the_total()
    {
        var w = await WorldAsync();
        var r = await FinalizedAsync(w, await VisitAsync(w), [.. Plain(w, 1, 14)]);
        var issued = await IssueOkAsync(w, r);
        Assert.Equal("1,2,3,4,5,6,7|8,9,10,11,12,13|14", LayoutOf(issued.Document)); // 1枚目 14段＝7行、2枚目以降 13段＝6行
        var pages = issued.Document["pages"]!.AsArray();
        Assert.Equal([(1, 3), (2, 3), (3, 3)], pages.Select(p => ((int)p!["pageNumber"]!, (int)p["pageCount"]!)));
        Assert.Equal("3", await SlipColumnAsync(issued.Id, "page_count"));
        // どのページにも刷る患者の欄と発行の番号は写しに1組だけあり、画面はページごとに同じ値を並べる（6.7・6.8。紙の上の確かめは PS-44、#996）
        Assert.False(string.IsNullOrEmpty((string)issued.Document["patient"]!["patientNumber"]!));
        Assert.False(string.IsNullOrEmpty((string)issued.Document["slipLabel"]!));
    }

    [Theory]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-563")]
    [InlineData("全角", 20, 0, 0, "1,2,3,4,5,6,7")]        // 番号 1.5 ＋ 20 ＝ 21.5 → 1段。合計 14段でちょうど
    [InlineData("全角", 21, 0, 0, "1,2,3,4,5,6|7")]        // 22.5 → 2段。合計 15段で最後の行が次のページへ
    [InlineData("半角英数", 0, 41, 0, "1,2,3,4,5,6,7")]    // 1.5 ＋ 20.5 ＝ 22 → 1段（ちょうど）
    [InlineData("半角英数", 0, 42, 0, "1,2,3,4,5,6|7")]    // 22.5 → 2段
    [InlineData("半角カナ", 0, 0, 41, "1,2,3,4,5,6,7")]
    [InlineData("半角カナ", 0, 0, 42, "1,2,3,4,5,6|7")]
    [InlineData("混ざり", 10, 11, 10, "1,2,3,4,5,6,7")]    // 1.5 ＋ 10 ＋ 5.5 ＋ 5 ＝ 22
    [InlineData("混ざり", 10, 11, 11, "1,2,3,4,5,6|7")]
    public async Task PS47_the_width_of_a_drug_name_counts_the_line_number_and_half_and_full_width_characters_at_the_row_boundary(string kind, int wide, int ascii, int kana, string layout)
    {
        var w = await WorldAsync();
        await AddOralDrugAsync(w, "ZXB001", new string('架', wide) + new string('A', ascii) + new string('ｶ', kana));
        var r = await FinalizedAsync(w, await VisitAsync(w), [.. Plain(w, 1, 6), OralLine(w, 7, "ZXB001")]);
        Assert.True(layout == await LayoutOfIssueAsync(w, r), $"{kind}：割り方が違う");
    }

    [Theory]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-563")]
    [InlineData(20, "1,2,3,4,5,6,7|8,9,10,11,12,13")] // 番号 2 ＋ 20 ＝ 22 → 1段。2枚目は 2×5＋3 ＝ 13段でちょうど
    [InlineData(21, "1,2,3,4,5,6,7|8,9,10,11,12|13")] // 23 → 2段。14段になり、最後の行が次のページへ
    public async Task PS47_a_two_digit_line_number_is_counted_in_the_drug_name_rows_on_a_page_filled_to_its_capacity(int wide, string layout)
    {
        var w = await WorldAsync();
        await AddOralDrugAsync(w, "ZXB001", new string('架', wide));
        var r = await FinalizedAsync(w, await VisitAsync(w), [.. Plain(w, 1, 9), OralLine(w, 10, "ZXB001"), .. Plain(w, 11, 12), StandardLine(w.M, 13, "1", note: Wide(10))]);
        Assert.Equal(layout, await LayoutOfIssueAsync(w, r));
    }

    [Theory]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-563")]
    [InlineData(59, true)]  // 薬名200字 10段（201.5÷22）＋用法 1段＋留意事項 (59＋5)÷32 ＝ 2段 → 13段。どのページにも入る最大
    [InlineData(60, false)] // 留意事項が3段になり 14段
    public async Task PS47_a_line_of_exactly_the_limit_prints_even_when_sent_to_the_second_page_and_one_row_more_is_refused(int noteLength, bool prints)
    {
        var w = await WorldAsync();
        await AddOralDrugAsync(w, "ZXB001", new string('架', 200));
        var r = await FinalizedAsync(w, await VisitAsync(w), StandardLine(w.M, 1, "1"), OralLine(w, 2, "ZXB001", Wide(noteLength)), StandardLine(w.M, 3, "1"));
        if (prints)
        {
            Assert.Equal("1|2|3", await LayoutOfIssueAsync(w, r)); // 2枚目の容量 13段ちょうど
            Assert.Empty(BlockersOf(await RxEntryAsync(w, r)));
            return;
        }

        AssertOnly(await NotPrintableAsync(await IssueAsync(w.Clerk, r)), "line-too-long-for-slip", 2);
        Assert.Equal(0, (await SlipRowsAsync(w.Tenant))[0]);
        Assert.Contains(("line-too-long-for-slip", 2), BlockersOf(await RxEntryAsync(w, r)));
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-563")]
    public async Task PS47_a_line_that_fits_only_the_first_page_is_refused_wherever_it_stands()
    {
        // 14段の行は1枚目の容量（14段）には入るが、2枚目以降（13段）に入らないので、1行目でも刷らない（6.7。どのページにも入る行だけを通す）
        var w = await WorldAsync();
        await AddOralDrugAsync(w, "ZXB001", new string('架', 200));
        var r = await FinalizedAsync(w, await VisitAsync(w), OralLine(w, 1, "ZXB001", Wide(60)));
        AssertOnly(await NotPrintableAsync(await IssueAsync(w.Clerk, r)), "line-too-long-for-slip", 1);
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-563")]
    public async Task PS47_a_quantity_text_longer_than_its_column_is_counted_in_rows()
    {
        // 「1日分量」＋「時点ごとに異なる（用法及び用量の欄）」は 21.5字で2段。用法 1段と合わせて1行3段 × 5行 ＝ 15段なので、5行目は次のページ
        // （分量の段を数えなければ 10段で、1枚に収まってしまう）
        var w = await WorldAsync();
        var uneven = Enumerable.Range(1, 5).Select(n => Line(w.M, n, DrugA, PerTiming("tablet", "product", ("morning", "1"), ("noon", "1"), ("evening", "2")), Tid, "28"));
        Assert.Equal("1,2,3,4|5", await LayoutOfIssueAsync(w, await FinalizedAsync(w, await VisitAsync(w), [.. uneven])));
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-563")]
    public async Task PS47_a_total_quantity_with_a_long_unit_name_is_counted_in_rows()
    {
        // 投与総量 4 ＋ 12 ＝ 1 ＋ 単位の名前 20 ＋（製剤量）5 ＝ 30字で2段。用法は 32字ちょうどで1段。1行3段 × 5行 ＝ 15段
        var w = await WorldAsync(extraInsulinTotal: ("box", "架空の長い名前の箱入り注射用詰め替え容器"));
        var r = await FinalizedAsync(w, await VisitAsync(w), [.. Enumerable.Range(1, 5).Select(n => InsulinLine(w.M, n, "12", "box"))]);
        Assert.Equal("1,2,3,4|5", await LayoutOfIssueAsync(w, r));
    }

    [Theory]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-563")]
    [InlineData(30, true)]  // 所在地＋名称が2段（基準）。容量は減らない
    [InlineData(31, false)] // 3段。超過 1段で、2枚目以降の容量が 12段になり、13段の行が入らない
    public async Task PS47_a_long_facility_cell_reduces_the_capacity_of_every_page(int facilityWidth, bool prints)
    {
        var w = await WorldAsync(facilityName: new string('院', 10), facilityAddress: new string('町', facilityWidth - 10));
        await AddOralDrugAsync(w, "ZXB001", new string('架', 200));
        var r = await FinalizedAsync(w, await VisitAsync(w), OralLine(w, 1, "ZXB001", Wide(59)));
        if (prints) await IssueOkAsync(w, r);
        else AssertOnly(await NotPrintableAsync(await IssueAsync(w.Clerk, r)), "line-too-long-for-slip", 1);
    }

    [Theory]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-563")]
    [InlineData(7, true)]  // 7 × 4/3 ＝ 9.3 → 1段
    [InlineData(8, false)] // 10.7 → 2段。超過 1段
    public async Task PS47_a_long_patient_name_reduces_the_capacity_counting_four_thirds_per_full_width_character(int nameLength, bool prints)
    {
        var w = await WorldAsync();
        await AddOralDrugAsync(w, "ZXB001", new string('架', 200));
        var person = Person(1);
        person["name"] = "架空　" + new string('郎', nameLength - 3);
        var r = await FinalizedAsync(w, await VisitAsync(w, personBody: person), OralLine(w, 1, "ZXB001", Wide(59)));
        if (prints) await IssueOkAsync(w, r);
        else AssertOnly(await NotPrintableAsync(await IssueAsync(w.Clerk, r)), "line-too-long-for-slip", 1);
    }

    [Theory]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-563")]
    [InlineData(195, true)]  // 13段。超過 11段で、2枚目以降の容量は 2段（ふつうの行1つ）
    [InlineData(196, false)] // 14段。超過 12段で、ふつうの行と続き・余白の印（4段）を割る
    public async Task PS47_a_frame_too_long_for_one_ordinary_line_is_refused_for_the_whole_prescription(int facilityWidth, bool prints)
    {
        var w = await WorldAsync(facilityName: new string('院', 40), facilityAddress: new string('町', facilityWidth - 40));
        var r = await FinalizedAsync(w, await VisitAsync(w), [.. Plain(w, 1, 2)]);
        if (prints)
        {
            Assert.Equal("1|2", await LayoutOfIssueAsync(w, r)); // 1枚目 3段・2枚目 2段
            return;
        }

        Assert.Contains(("slip-frame-too-long", null), await NotPrintableAsync(await IssueAsync(w.Clerk, r)));
        Assert.Contains(("slip-frame-too-long", null), BlockersOf(await RxEntryAsync(w, r)));
        Assert.Equal(0, (await SlipRowsAsync(w.Tenant))[0]);
    }
}
