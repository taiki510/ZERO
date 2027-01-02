using System.Text;
using System.Text.Json.Nodes;
using static Zero.Api.Tests.Orders.MasterFiles;

namespace Zero.Api.Tests.Orders;

/// <summary>決まりを1つだけ破ったファイル。<see cref="Place"/> は断る行の場所の始まり（null はファイル全体の誤りで、場所を問わない）。<see cref="Code"/> は設計メモに名前がある符号だけ。</summary>
internal sealed record BadMasterFile(byte[] Bytes, string? Place, string? Code = null);

/// <summary>
/// MF-2 の材料：4.2・4.3節の決まりを1つずつ破ったファイル（境界の1つ外）と、境界のちょうどのファイル（通るべきもの）。#1668 の受入テスト。
/// どれも、検証を通る小さなファイル（<see cref="SmallDrugs"/> など）から1か所だけを変えて作る。架空の値だけを使う。
/// </summary>
internal static class MasterFileCases
{
    private const string Reserved = "master.source_reserved";
    private const string OutOfRange = "master.out_of_range";
    private const string UnknownItem = "master.unknown_item";
    private const string TotalUnitsMissing = "master-total-units-missing";

    private static BadMasterFile Bad(JsonObject file, Action<JsonObject> change, string? place, string? code = null)
    {
        change(file);
        return new BadMasterFile(Bytes(file), place, code);
    }

    private static BadMasterFile Raw(Func<string, string> change, string? place = null) => new(Encoding.UTF8.GetBytes(change(Encoding.UTF8.GetString(Bytes(SmallDrugs())))), place);

    private static JsonObject Item(JsonObject file, string group, int index) => file[group]![index]!.AsObject();

    private static BadMasterFile Drug(Action<JsonObject> change, string place, string? code = null, int index = 0) =>
        Bad(SmallDrugs(), f => change(Item(f, "drugs", index)), $"drugs[{index}]{place}", code);

    private static BadMasterFile Dose(Action<JsonObject> change, string place, string? code = null) =>
        Bad(SmallDrugs(), f => change(Item(f, "usages", 0)), $"usages[0]{place}", code);

    private static BadMasterFile Ill(Action<JsonObject> change, string place, string group = "diseases") =>
        Bad(SmallDiseases(), f => change(Item(f, group, 0)), $"{group}[0]{place}");

    private static BadMasterFile Lab(Action<JsonObject> change, string place) => Bad(SmallLabTests(), f => change(Item(f, "labTests", 0)), $"labTests[0]{place}");

    private static string Repeat(string s, int count) => string.Concat(Enumerable.Repeat(s, count));

    private static JsonArray UnitsOf(int count, bool total) =>
        new([.. Enumerable.Range(0, count).Select(i => (JsonNode?)(total ? TotalUnit($"tu{i}", $"総{i}", 0) : i == 0 ? Unit("unit", "単位", "product", 0) : Unit($"u{i}", $"単{i}", "product", 0)))]);

    // ======================= (a) 形の検証（4.2節と 4.3節の最初の表） =======================

    public static readonly SortedDictionary<string, BadMasterFile> Form = new(FormCases(), StringComparer.Ordinal);

    private static Dictionary<string, BadMasterFile> FormCases()
    {
        var cases = new Dictionary<string, BadMasterFile>(StringComparer.Ordinal)
        {
            // ---- ファイル全体（4.2節） ----
            ["空のファイル"] = new([], null),
            ["JSON の並び"] = new("[]"u8.ToArray(), null),
            ["JSON の null"] = new("null"u8.ToArray(), null),
            ["UTF-8 として壊れたバイト"] = new([.. Bytes(SmallDrugs()).Select(b => b == (byte)'C' ? (byte)0xFF : b)], null),
            ["UTF-16"] = new(Encoding.Unicode.GetBytes(SmallDrugs().ToJsonString()), null),
            ["注釈"] = Raw(t => "/* 架空 */" + t),
            ["行の注釈"] = Raw(t => "// 架空\n" + t),
            ["末尾のカンマ"] = Raw(t => t[..^1] + ",}"),
            ["途中で切れている"] = Raw(t => t[..(t.Length / 2)]),
            ["後ろに余りがある"] = Raw(t => t + "{}"),
            ["深さ8を超える入れ子"] = Raw(t => t.Replace("\"strength\":null", "\"strength\":[[[[[[[[1]]]]]]]]", StringComparison.Ordinal)),

            // ---- 項目の名前 ----
            ["根の知らない項目"] = Bad(SmallDrugs(), f => f["memo"] = "x", "", UnknownItem),
            ["薬の知らない項目"] = Drug(d => d["maxDose"] = "1", "", UnknownItem),
            ["単位の知らない項目"] = Drug(d => d["units"]![0]!["note"] = "x", ".units[0]", UnknownItem),
            ["含量の知らない項目"] = Drug(d => d["strength"]!["label"] = "mg", ".strength", UnknownItem),
            ["投与総量の単位に基準がある"] = Drug(d => d["totalUnits"]![0]!["substance"] = "product", ".totalUnits[0]", UnknownItem, 1),
            ["用法の知らない項目"] = Dose(u => u["note"] = "x", "", UnknownItem),
            ["病名の知らない項目"] = Ill(d => d["note"] = "x", ""),
            ["修飾語の知らない項目"] = Ill(d => d["note"] = "x", "", "modifiers"),
            ["検査の知らない項目"] = Lab(d => d["unit"] = "x", ""),
            ["大文字の違う項目"] = Drug(d => { d.Remove("name"); d["Name"] = "架空"; }, ""),
            ["根の項目が2つ"] = Raw(t => t.Replace("\"version\":\"2027.1.5\"", "\"version\":\"2027.1.5\",\"version\":\"2027.1.6\"", StringComparison.Ordinal)),
            ["含量の項目が2つ"] = Raw(t => t.Replace("\"amount\":\"250\"", "\"amount\":\"250\",\"amount\":\"25\"", StringComparison.Ordinal), "drugs[0].strength"),

            // ---- 組（4.1節） ----
            ["組がない"] = new(Bytes(File_("2027.1.5")), null),
            ["2つの組が混ざる"] = Bad(SmallDrugs(), f => f["labTests"] = SmallLabTests()["labTests"]!.DeepClone(), null),
            ["修飾語だけ"] = Bad(SmallDiseases(), f => f.Remove("diseases"), null),
            ["病名だけで修飾語がない"] = Bad(SmallDiseases(), f => f.Remove("modifiers"), null),
            ["薬が0件"] = Bad(SmallDrugs(), f => f["drugs"] = new JsonArray(), "drugs"),
            ["用法が0件"] = Bad(SmallDrugs(), f => f["usages"] = new JsonArray(), "usages"),
            ["病名が0件"] = Bad(SmallDiseases(), f => f["diseases"] = new JsonArray(), "diseases"),
            ["検査が0件"] = Bad(SmallLabTests(), f => f["labTests"] = new JsonArray(), "labTests"),
            ["薬が並びでない"] = Bad(SmallDrugs(), f => f["drugs"] = new JsonObject(), "drugs"),
            ["薬の1件が文字列"] = Bad(SmallDrugs(), f => f["drugs"]![0] = "架空", "drugs[0]"),

            // ---- 出典・版・公開日 ----
            ["出典が空"] = Bad(SmallDrugs(), f => f["source"] = "", "source"),
            ["出典が101字"] = Bad(SmallDrugs(), f => f["source"] = Repeat("架", 101), "source"),
            ["出典が埋め込みと同じ"] = Bad(SmallDrugs(), f => f["source"] = "ZERO架空マスタ", "source", Reserved),
            ["出典が ZERO で始まる"] = Bad(SmallDrugs(), f => f["source"] = "ZERO の別のマスタ", "source", Reserved),
            ["出典が小文字の zero で始まる"] = Bad(SmallDrugs(), f => f["source"] = "zero架空", "source", Reserved),
            ["出典が全角の ＺＥＲＯ で始まる"] = Bad(SmallDrugs(), f => f["source"] = "ＺＥＲＯ架空", "source", Reserved),
            ["出典が空白の後に ZERO"] = Bad(SmallDrugs(), f => f["source"] = " ZERO架空", "source", Reserved),
            ["出典の ZERO に見えない文字が挟まる"] = Bad(SmallDrugs(), f => f["source"] = "ZE\u200BRO架空", "source", Reserved),
            ["検査の出典が ZERO で始まる"] = Bad(SmallLabTests(), f => f["source"] = "ZERO架空マスタ", "source", Reserved),
            ["病名の出典が ZERO で始まる"] = Bad(SmallDiseases(), f => f["source"] = "ZERO架空マスタ", "source", Reserved),
            ["出典に U+FFFE"] = Bad(SmallDrugs(), f => f["source"] = "架空\uFFFEマスタ", "source"),
            ["出典が数"] = Bad(SmallDrugs(), f => f["source"] = 1, "source"),
            ["版が空"] = Bad(SmallDrugs(), f => f["version"] = "", "version"),
            ["版が51字"] = Bad(SmallDrugs(), f => f["version"] = Repeat("1", 51), "version"),
            ["公開日が実在しない"] = Bad(SmallDrugs(), f => f["publishedOn"] = "2027-02-29", "publishedOn"),
            ["公開日の区切りが違う"] = Bad(SmallDrugs(), f => f["publishedOn"] = "2027/01/01", "publishedOn"),
            ["公開日に時刻がある"] = Bad(SmallDrugs(), f => f["publishedOn"] = "2027-01-01T00:00:00", "publishedOn"),
            ["公開日が0を省いた形"] = Bad(SmallDrugs(), f => f["publishedOn"] = "2027-1-1", "publishedOn"),
            ["公開日が1899年"] = Bad(SmallDrugs(), f => f["publishedOn"] = "1899-12-31", "publishedOn"),
            ["公開日が2101年"] = Bad(SmallDrugs(), f => f["publishedOn"] = "2101-01-01", "publishedOn"),

            // ---- 符号 ----
            ["薬の符号が空"] = Drug(d => d["code"] = "", ".code"),
            ["薬の符号が33字"] = Drug(d => d["code"] = Repeat("K", 33), ".code"),
            ["薬の符号に記号"] = Drug(d => d["code"] = "KY-0001", ".code"),
            ["薬の符号が全角"] = Drug(d => d["code"] = "ＫＹ０００１", ".code"),
            ["薬の符号の末尾に改行"] = Drug(d => d["code"] = "KY0001\n", ".code"),
            ["薬の符号が重なる"] = Drug(d => d["code"] = "KY0001", "", null, 1),
            ["用法の符号が重なる"] = Bad(SmallDrugs(), f => f["usages"]![1]!["code"] = "KV0001", "usages[1]"),
            ["病名の符号が重なる"] = Bad(SmallDiseases(), f => f["diseases"]![1]!["code"] = "KE0001", "diseases[1]"),
            ["修飾語の符号が重なる"] = Bad(SmallDiseases(), f => f["modifiers"]![1]!["code"] = "KN0001", "modifiers[1]"),
            ["検査の符号が重なる"] = Bad(SmallLabTests(), f => f["labTests"]![1]!["code"] = "ZL6001", "labTests[1]"),
            ["用法の符号に空白"] = Dose(u => u["code"] = "KV 001", ".code"),
            ["病名の符号に記号"] = Ill(d => d["code"] = "KE.0001", ".code"),
            ["修飾語の符号の末尾に改行"] = Ill(d => d["code"] = "KN0001\n", ".code", "modifiers"),
            ["検査の符号が ZL でない"] = Lab(d => d["code"] = "KL6001", ".code"),
            ["検査の符号が3桁"] = Lab(d => d["code"] = "ZL600", ".code"),
            ["検査の符号が5桁"] = Lab(d => d["code"] = "ZL60011", ".code"),
            ["検査の符号の末尾に改行"] = Lab(d => d["code"] = "ZL6001\n", ".code"),
            ["単位の符号に記号"] = Drug(d => d["units"]![1]!["code"] = "m/g", ".units[1].code"),
            ["単位の符号が重なる"] = Drug(d => d["units"]!.AsArray().Add(Unit("tablet", "錠", "product", 1)), ".units[2]"),
            ["投与総量の単位の符号が重なる"] = Drug(d => d["totalUnits"]!.AsArray().Add(TotalUnit("kit", "キット", 0)), ".totalUnits[1]", null, 1),
            ["製剤の単位の書式"] = Drug(d => d["productUnit"] = "tab let", ".productUnit"),

            // ---- 名前・カナ・表示名（長さは Unicode の文字の数） ----
            ["薬の名前が空"] = Drug(d => d["name"] = "", ".name"),
            ["薬の名前が201字"] = Drug(d => d["name"] = Repeat("薬", 201), ".name"),
            ["薬の名前が null"] = Drug(d => d["name"] = null, ".name"),
            ["薬のカナが201字"] = Drug(d => d["nameKana"] = Repeat("ク", 201), ".nameKana"),
            ["用法の名前が空"] = Dose(u => u["name"] = "", ".name"),
            ["用法の名前が101字"] = Dose(u => u["name"] = Repeat("用", 101), ".name"),
            ["病名が201字"] = Ill(d => d["name"] = Repeat("病", 201), ".name"),
            ["修飾語が51字"] = Ill(d => d["name"] = Repeat("語", 51), ".name", "modifiers"),
            ["検査の名前が101字"] = Lab(d => d["name"] = Repeat("検", 101), ".name"),
            ["単位の表示名が空"] = Drug(d => d["units"]![0]!["label"] = "", ".units[0].label"),
            ["単位の表示名が21字"] = Drug(d => d["units"]![0]!["label"] = Repeat("錠", 21), ".units[0].label"),
            ["投与総量の単位の表示名が21字"] = Drug(d => d["totalUnits"]![0]!["label"] = Repeat("キ", 21), ".totalUnits[0].label", null, 1),
            ["名前に U+0000"] = Drug(d => d["name"] = "架空\0薬", ".name"),
            ["名前に対になっていないサロゲート"] = Raw(t => t.Replace("架空小薬C錠", "架空\\ud842薬", StringComparison.Ordinal), "drugs[2].name"),
            ["病名のカナに U+0000"] = Ill(d => d["nameKana"] = "ビョウ\0", ".nameKana"),

            // ---- 真偽値・数・含量 ----
            ["使えるかが文字列"] = Drug(d => d["available"] = "true", ".available"),
            ["使えるかが数"] = Dose(u => u["available"] = 1, ".available"),
            ["使えるかが null"] = Lab(d => d["available"] = null, ".available"),
            ["含量が0"] = Drug(d => d["strength"]!["amount"] = "0", ".strength"),
            ["含量が負"] = Drug(d => d["strength"]!["amount"] = "-250", ".strength"),
            ["含量が1億を超える"] = Drug(d => d["strength"]!["amount"] = "100000001", ".strength"),
            ["含量が小数5桁"] = Drug(d => d["strength"]!["amount"] = "0.00001", ".strength"),
            ["含量が指数"] = Drug(d => d["strength"]!["amount"] = "1e3", ".strength"),
            ["含量が小数点で始まる"] = Drug(d => d["strength"]!["amount"] = ".5", ".strength"),
            ["含量に符号"] = Drug(d => d["strength"]!["amount"] = "+5", ".strength"),
            ["含量に桁の区切り"] = Drug(d => d["strength"]!["amount"] = "1,000", ".strength"),
            ["含量に空白"] = Drug(d => d["strength"]!["amount"] = "250 ", ".strength"),
            ["含量が全角"] = Drug(d => d["strength"]!["amount"] = "２５０", ".strength"),
            ["含量が空"] = Drug(d => d["strength"]!["amount"] = "", ".strength"),
            ["含量が JSON の数"] = Drug(d => d["strength"]!["amount"] = 250, ".strength"),
            ["含量の単位の書式"] = Drug(d => d["strength"]!["unit"] = "m g", ".strength"),
            ["含量の単位がない"] = Drug(d => d["strength"]!.AsObject().Remove("unit"), ".strength"),
            ["投与経路が知らない値"] = Drug(d => d["route"] = "nasal", ".route"),

            // ---- 単位の並び ----
            ["単位が0件"] = Drug(d => d["units"] = new JsonArray(), ".units"),
            ["単位が21件"] = Drug(d => d["units"] = UnitsOf(21, false), ".units", null, 1),
            ["投与総量の単位が21件"] = Drug(d => d["totalUnits"] = UnitsOf(21, true), ".totalUnits", null, 1),
            ["単位の桁が4"] = Drug(d => d["units"]![0]!["decimals"] = 4, ".units[0].decimals", OutOfRange),
            ["単位の桁が負"] = Drug(d => d["units"]![0]!["decimals"] = -1, ".units[0].decimals", OutOfRange),
            ["単位の桁が文字列"] = Drug(d => d["units"]![0]!["decimals"] = "1", ".units[0].decimals"),
            ["単位の桁が小数"] = Drug(d => d["units"]![0]!["decimals"] = 1.5, ".units[0].decimals"),
            ["投与総量の単位の桁が4"] = Drug(d => d["totalUnits"]![0]!["decimals"] = 4, ".totalUnits[0].decimals", OutOfRange, 1),
            ["単位の基準が知らない値"] = Drug(d => d["units"]![0]!["substance"] = "both", ".units[0].substance"),

            // ---- 用法（DB の CHECK と同じ） ----
            ["用法の時点が知らない値"] = Dose(u => u["timings"]![0] = "dawn", ".timings"),
            ["用法の回数が0"] = Dose(u => { u["timings"] = new JsonArray(); u["timesPerDay"] = 0; }, ".timesPerDay"),
            ["用法の回数が25"] = Dose(u => { u["timings"] = new JsonArray(); u["timesPerDay"] = 25; }, ".timesPerDay"),
            ["用法の回数と時点の数が違う"] = Dose(u => u["timesPerDay"] = 2, ""),
            ["用法に時点があるのに回数がない"] = Dose(u => u["timesPerDay"] = null, ""),
            ["日数か回数かが知らない値"] = Dose(u => u["durationKind"] = "weeks", ".durationKind"),

            // ---- 請求用コード・検体・位置 ----
            ["薬の請求用コードが8桁"] = Drug(d => d["claimCode"] = "99020000", ".claimCode"),
            ["薬の請求用コードが全角"] = Drug(d => d["claimCode"] = "９９０２００００１", ".claimCode"),
            ["薬の請求用コードの末尾に改行"] = Drug(d => d["claimCode"] = "990200001\n", ".claimCode"),
            ["薬の請求用コードが null"] = Drug(d => d["claimCode"] = null, ".claimCode"),
            ["検査の請求用コードが10桁"] = Lab(d => d["claimCode"] = "1902000010", ".claimCode"),
            ["病名のコードが6桁"] = Ill(d => d["claimCode"] = "920010", ".claimCode"),
            ["病名のコードが未コード化の符号"] = Ill(d => d["claimCode"] = "0000999", ".claimCode"),
            ["修飾語のコードが3桁"] = Ill(d => d["claimCode"] = "970", ".claimCode", "modifiers"),
            ["検体が知らない値"] = Lab(d => d["specimen"] = "saliva", ".specimen"),
            ["修飾語の位置が知らない値"] = Ill(d => d["position"] = "middle", ".position", "modifiers"),
        };

        // ---- 必須の項目を1つずつ除く ----
        foreach (var name in new[] { "source", "version", "publishedOn" })
            cases[$"根の {name} がない"] = Bad(SmallDrugs(), f => f.Remove(name), "");
        foreach (var name in new[] { "code", "name", "nameKana", "productUnit", "strength", "route", "available", "units" })
            cases[$"薬の {name} がない"] = Drug(d => d.Remove(name), "");
        foreach (var name in new[] { "code", "label", "substance", "decimals" })
            cases[$"単位の {name} がない"] = Drug(d => d["units"]![0]!.AsObject().Remove(name), ".units[0]");
        foreach (var name in new[] { "code", "label", "decimals" })
            cases[$"投与総量の単位の {name} がない"] = Drug(d => d["totalUnits"]![0]!.AsObject().Remove(name), ".totalUnits[0]", null, 1);
        foreach (var name in new[] { "code", "name", "timings", "timesPerDay", "durationKind", "available" })
            cases[$"用法の {name} がない"] = Dose(u => u.Remove(name), "");
        foreach (var name in new[] { "code", "claimCode", "name", "nameKana", "available" })
            cases[$"病名の {name} がない"] = Ill(d => d.Remove(name), "");
        foreach (var name in new[] { "code", "claimCode", "name", "nameKana", "position", "available" })
            cases[$"修飾語の {name} がない"] = Ill(d => d.Remove(name), "", "modifiers");
        foreach (var name in new[] { "code", "name", "nameKana", "specimen", "available" })
            cases[$"検査の {name} がない"] = Lab(d => d.Remove(name), "");
        return cases;
    }

    // ======================= (b) 中身の検証（4.3節の「文字」と、量の食い違い1〜6） =======================

    public static readonly SortedDictionary<string, BadMasterFile> Content = new(ContentCases(), StringComparer.Ordinal);

    private static Dictionary<string, BadMasterFile> ContentCases()
    {
        var cases = new Dictionary<string, BadMasterFile>(StringComparer.Ordinal)
        {
            // ---- 見えない文字は、どの項目でも（文字の種類は下で1つずつ） ----
            ["薬のカナの途中に見えない文字"] = Drug(d => d["nameKana"] = "カク\u200Bウ", ".nameKana"),
            ["単位の表示名の途中に見えない文字"] = Drug(d => d["units"]![0]!["label"] = "錠\u3164", ".units[0].label"),
            ["投与総量の単位の表示名の途中に見えない文字"] = Drug(d => d["totalUnits"]![0]!["label"] = "キッ\u2800ト", ".totalUnits[0].label", null, 1),
            ["用法の名前の途中に見えない文字"] = Dose(u => u["name"] = "1日3回\u200B 毎食後", ".name"),
            ["病名の途中に見えない文字"] = Ill(d => d["name"] = "架空\uFE00病", ".name"),
            ["修飾語の途中に見えない文字"] = Ill(d => d["name"] = "慢\u3164性", ".name", "modifiers"),
            ["検査の名前の途中に見えない文字"] = Lab(d => d["name"] = "架空\u2800検査", ".name"),
            ["出典の途中に見えない文字"] = Bad(SmallDrugs(), f => f["source"] = "架空\u200Bの外部マスタ", "source"),
            ["版の途中に見えない文字"] = Bad(SmallDrugs(), f => f["version"] = "2027.\u200B1.5", "version"),
            ["名前の前に空白"] = Drug(d => d["name"] = " 架空小薬A錠 250", ".name"),
            ["名前の後ろに全角の空白"] = Drug(d => d["name"] = "架空小薬A錠 250　", ".name"),
            ["単位の表示名の後ろに空白"] = Drug(d => d["units"]![0]!["label"] = "錠 ", ".units[0].label"),

            // ---- 1：製剤の単位 ----
            ["1_製剤の単位が単位の並びにない"] = Drug(d => d["productUnit"] = "capsule", ""),
            ["1_製剤の単位が成分量としてだけある"] = Drug(d => d["productUnit"] = "mg", ""),

            // ---- 2：成分量の単位と含量 ----
            ["2_含量がないのに成分量の単位がある"] = Drug(d => d["strength"] = null, ""),
            ["2_成分量の単位が含量の単位と違う"] = Drug(d => d["strength"]!["unit"] = "g", ""),

            // ---- 3：符号と表示名が1対1（埋め込みにない単位で見る） ----
            ["3_同じ符号で表示が違う"] = Bad(SmallDrugs(), f =>
            {
                f["drugs"]![0]!["units"]!.AsArray().Add(Unit("vial", "バイアル", "product", 0));
                f["drugs"]![2]!["units"]!.AsArray().Add(Unit("vial", "瓶", "product", 0));
            }, "drugs["),
            ["3_違う符号で表示が同じ"] = Bad(SmallDrugs(), f =>
            {
                f["drugs"]![0]!["units"]!.AsArray().Add(Unit("vial", "バイアル", "product", 0));
                f["drugs"]![2]!["units"]!.AsArray().Add(Unit("vl", "バイアル", "product", 0));
            }, "drugs["),
            ["3_違う符号で表示が比べる形で同じ"] = Bad(SmallDrugs(), f =>
            {
                f["drugs"]![0]!["units"]!.AsArray().Add(Unit("vial", "バイアル", "product", 0));
                f["drugs"]![2]!["units"]!.AsArray().Add(Unit("vl", "ﾊﾞｲｱﾙ", "product", 0));
            }, "drugs["),
            ["3_単位と投与総量の単位の間で表示が同じ"] = Bad(SmallDrugs(), f =>
            {
                f["drugs"]![0]!["units"]!.AsArray().Add(Unit("vial", "バイアル", "product", 0));
                f["drugs"]![1]!["totalUnits"]!.AsArray().Add(TotalUnit("vl", "バイアル", 0));
            }, "drugs["),
            ["3_ug の表示が mg（同じファイルに mg がある）"] = Bad(SmallDrugs(), f => f["drugs"]!.AsArray().Add(Tablet("KY0004", "架空小薬D錠 250", "250", "ug", "mg")), "drugs["),

            // ---- 4：埋め込みの単位とも1対1 ----
            ["4_ug の表示が mg（同じファイルに mg がない）"] = Bad(SmallDrugs(), f => f["drugs"]![0] = Tablet("KY0001", "架空小薬A錠 250", "250", "ug", "mg"), "drugs["),
            ["4_埋め込みの符号 mg に別の表示"] = Bad(SmallDrugs(), f => f["drugs"]![0] = Tablet("KY0001", "架空小薬A錠 250", "250", "mg", "g"), "drugs["),
            ["4_埋め込みの符号 tablet に新しい表示"] = Bad(SmallDrugs(), f =>
            {
                f["drugs"]![0]!["units"]![0]!["label"] = "粒";
                f["drugs"]![2]!["units"]![0]!["label"] = "粒";
            }, "drugs["),
            ["4_埋め込みの投与総量の単位 kit に別の表示"] = Drug(d => d["totalUnits"]![0]!["label"] = "箱", "", null, 1),

            // ---- 5：含量の桁 ----
            ["5_含量の小数の桁が成分量の単位の桁を超える"] = Drug(d => d["strength"]!["amount"] = "62.5", ""),
            ["5_小数4桁の含量を3桁の単位で持つ"] = Drug(d => { d["strength"]!["amount"] = "0.0625"; d["units"]![1]!["decimals"] = 3; }, ""),

            // ---- 6：投与総量の単位・用法の時点 ----
            ["6_注射の薬に投与総量の単位がない"] = Drug(d => d.Remove("totalUnits"), "", TotalUnitsMissing, 1),
            ["6_注射の薬の投与総量の単位が0件"] = Drug(d => d["totalUnits"] = new JsonArray(), "", TotalUnitsMissing, 1),
            ["6_外用の薬に投与総量の単位がない"] = Drug(d => { d.Remove("totalUnits"); d["route"] = "external"; }, "", TotalUnitsMissing, 1),
            ["6_内服の薬に投与総量の単位がある"] = Drug(d => d["totalUnits"] = new JsonArray(TotalUnit("kit", "キット", 0)), ""),
            ["6_用法の時点が重なる"] = Dose(u => { u["timings"] = new JsonArray("morning", "morning"); u["timesPerDay"] = 2; }, ""),
        };

        // ---- 名前の途中に1つでも混ざれば拒む文字（4.3節の一覧と MF-2） ----
        foreach (var rune in new[]
                 {
                     0x09, 0x0A, 0x1B, 0x7F, 0x85, // 制御文字
                     0xAD, 0x200B, 0x200E, 0x202E, 0x2066, 0xFEFF, 0xE0001, // 見えない・向きを変える文字
                     0x2028, 0x2029, // 行と段落の区切り
                     0xE000, 0xF0000, // 私用領域
                     0x0378, 0xFFFE, 0x1FFFF, // 未割り当て
                     0xFFFD, // 文字化けの跡
                     0xFE00, 0xFE0F, 0xE0100, 0x180B, 0x180F, 0x034F, 0x115F, 0x1160, 0x3164, 0xFFA0, 0x2800, // 分類では見つからない見えない文字
                 })
        {
            var mixed = "架空" + char.ConvertFromUtf32(rune) + "薬A錠";
            cases[$"名前の途中に U+{rune:X4}"] = Drug(d => d["name"] = mixed, ".name");
        }

        return cases;
    }

    // ======================= 通るべきもの（境界のちょうど） =======================

    public static readonly SortedDictionary<string, byte[]> Good = new(GoodCases(), StringComparer.Ordinal);

    private static Dictionary<string, byte[]> GoodCases()
    {
        static byte[] Of(JsonObject file, Action<JsonObject> change)
        {
            change(file);
            return Bytes(file);
        }

        static byte[] OneDrug(Action<JsonObject> change, int index = 0) => Of(SmallDrugs(), f => change(Item(f, "drugs", index)));

        return new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["小さな薬と用法"] = Bytes(SmallDrugs()),
            ["小さな病名"] = Bytes(SmallDiseases()),
            ["小さな検査"] = Bytes(SmallLabTests()),
            ["先頭の BOM"] = [0xEF, 0xBB, 0xBF, .. Bytes(SmallDrugs())],
            ["comment を書く"] = Of(SmallDrugs(), f => f["comment"] = "架空の説明"),
            ["薬だけ"] = Of(SmallDrugs(), f => f.Remove("usages")),
            ["用法だけ"] = Of(SmallDrugs(), f => f.Remove("drugs")),
            ["修飾語が0件"] = Of(SmallDiseases(), f => f["modifiers"] = new JsonArray()),
            ["出典が100字（補助の面の漢字。UTF-16 では200）"] = Of(SmallDrugs(), f => f["source"] = Repeat("𠮟", 100)),
            ["出典の途中に ZERO がある"] = Of(SmallDrugs(), f => f["source"] = "架空ZEROマスタ"),
            ["版が50字"] = Of(SmallDrugs(), f => f["version"] = Repeat("1", 50)),
            ["公開日が1900年の始まり"] = Of(SmallDrugs(), f => f["publishedOn"] = "1900-01-01"),
            ["公開日が2100年の終わり"] = Of(SmallDrugs(), f => f["publishedOn"] = "2100-12-31"),
            ["公開日がうるう日"] = Of(SmallDrugs(), f => f["publishedOn"] = "2028-02-29"),
            ["薬の符号が32字"] = OneDrug(d => d["code"] = Repeat("k_9Z", 8)),
            ["薬の名前が200字（補助の面の漢字）"] = OneDrug(d => d["name"] = Repeat("𠮟", 200)),
            ["薬の名前に全角の空白と記号"] = OneDrug(d => d["name"] = "架空　俱𠮟（〈①〉・～％＆）250"),
            ["薬のカナが200字"] = OneDrug(d => d["nameKana"] = Repeat("ク", 200)),
            ["薬のカナが空"] = OneDrug(d => d["nameKana"] = ""),
            ["用法の名前が100字"] = Of(SmallDrugs(), f => f["usages"]![0]!["name"] = Repeat("用", 100)),
            ["病名が200字"] = Of(SmallDiseases(), f => f["diseases"]![0]!["name"] = Repeat("病", 200)),
            ["修飾語が50字"] = Of(SmallDiseases(), f => f["modifiers"]![0]!["name"] = Repeat("語", 50)),
            ["検査の名前が100字"] = Of(SmallLabTests(), f => f["labTests"]![0]!["name"] = Repeat("検", 100)),
            ["単位の表示名が20字"] = OneDrug(d => d["units"]!.AsArray().Add(Unit("kakuu", Repeat("単", 20), "product", 3))),
            ["含量が1億"] = OneDrug(d => d["strength"]!["amount"] = "100000000"),
            ["含量が小数4桁（成分量の単位なし）"] = OneDrug(d => { d["strength"]!["amount"] = "0.0001"; d["units"]!.AsArray().RemoveAt(1); }),
            ["含量の末尾の0は桁に数えない"] = OneDrug(d => { d["strength"]!["amount"] = "2.50"; d["units"]![1]!["decimals"] = 1; }),
            ["単位が20件"] = OneDrug(d => d["units"] = UnitsOf(20, false), 1),
            ["投与総量の単位が20件"] = OneDrug(d => d["totalUnits"] = UnitsOf(20, true), 1),
            ["外用の薬"] = OneDrug(d => d["route"] = "external", 1),
            ["同じ薬の製剤量と投与総量が同じ単位"] = OneDrug(d => d["totalUnits"] = new JsonArray(TotalUnit("unit", "単位", 0)), 1),
            ["ug と mg を正しい表示で持つ"] = Of(SmallDrugs(), f => f["drugs"]!.AsArray().Add(Tablet("KY0004", "架空小薬D錠 62.5", "62.5", "ug", "μg", 1))),
            ["用法の回数が24（時点なし）"] = Of(SmallDrugs(), f => { f["usages"]![0]!["timings"] = new JsonArray(); f["usages"]![0]!["timesPerDay"] = 24; }),
            ["請求用コードがない薬"] = OneDrug(d => d.Remove("claimCode")),
            ["請求用コードがない検査"] = Of(SmallLabTests(), f => f["labTests"]![0]!.AsObject().Remove("claimCode")),
            ["検体がその他"] = Of(SmallLabTests(), f => f["labTests"]![0]!["specimen"] = "other"),
        };
    }
}
