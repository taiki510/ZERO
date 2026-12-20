using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 投与総量がない理由の符号と文言（#911、prescription-slips.md 3.4 の R9）。実装者（開発担当）が足した試験。
/// 受入試験 <c>PS16_R9_the_finalize_400_tells_apart_a_missing_master_unit_list_from_a_total_the_physician_has_not_entered</c> は、
/// 項目名が決まっていなかったので「2つの場合で行の中身が違う」ことだけを見る。実装の項目名（<c>lineProblems[].totalQuantityCause</c>・<c>message</c>、
/// 下書きの <c>review[].totalQuantityCause</c>）が決まったので、ここで符号と「マスタの更新が要る」と分かる文そのものを照らす（臨床安全の実装前の確かめの推奨）。
/// 架空のデータだけを使う。
/// </summary>
[Trait("Issue", "911")]
public sealed class Issue911TotalQuantityCauseTests : Issue911TotalQuantityTestBase
{
    private const string MasterUpdateText = "マスタの更新が要ります";

    private static JsonObject LineProblem(JsonNode? body, int lineNo)
    {
        var problems = body?["lineProblems"] as JsonArray;
        Assert.NotNull(problems);
        return Assert.IsType<JsonObject>(Assert.Single(problems, p => (int?)p?["lineNo"] == lineNo));
    }

    private static JsonObject ReviewLine(JsonNode list, string rx, int lineNo)
    {
        var draft = ((JsonArray)list["myDrafts"]!).Single(d => (string?)d!["prescriptionId"] == rx)!;
        return Assert.IsType<JsonObject>(((JsonArray)draft["review"]!).Single(r => (int?)r!["lineNo"] == lineNo));
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-563")]
    public async Task PS16_R9_cause_codes_and_the_message_say_master_update_required_only_when_the_master_lacks_the_units()
    {
        // (1) 単位の一覧がない環境：確定の 400 の行の理由は master-update-required で、文に「マスタの更新が要ります」。title も同じことを言う
        var (s, mOld, p, e) = await OneTotalEncounterAsync(withTotalUnits: false);
        var (rxOld, revOld) = await EmptyRxAsync(s, p, e);
        revOld = await SaveRxOkAsync(s.Physician, rxOld, p, e, revOld, InsulinLine(mOld, 1, null), StandardLine(mOld, 2));
        var unloaded = await FinalizeRxAsync(s.Physician, rxOld, p, e, revOld);
        Assert.Equal(HttpStatusCode.BadRequest, unloaded.StatusCode);
        var unloadedJson = await JsonOf(unloaded);
        Assert.Equal("urn:zero:problem:prescription-incomplete", (string?)unloadedJson!["type"]);
        var problem = LineProblem(unloadedJson, 1);
        Assert.Equal("master-update-required", (string?)problem["totalQuantityCause"]);
        Assert.Contains(MasterUpdateText, (string?)problem["message"], StringComparison.Ordinal);
        Assert.Contains(MasterUpdateText, (string?)unloadedJson["title"], StringComparison.Ordinal);
        Assert.Contains("total-quantity-missing", ((JsonArray)problem["reasons"]!).Select(r => (string?)r));
        Assert.DoesNotContain((JsonArray)unloadedJson["lineProblems"]!, x => (int?)x?["lineNo"] == 2); // 内服の揃った行は挙げない
        Assert.Equal("master-update-required", (string?)ReviewLine(await ListRxOkAsync(s.Physician, e), rxOld, 1)["totalQuantityCause"]);

        // (2) 単位の一覧を読み込んだ後：古い版を指す行は reselect-current-drug（選び直せば直る）。マスタの更新が要るとは言わない
        var mNew = await SeedTotalMastersAsync(s.Tenant, "2026.12.5");
        var oldReview = ReviewLine(await ListRxOkAsync(s.Physician, e), rxOld, 1);
        Assert.Equal("reselect-current-drug", (string?)oldReview["totalQuantityCause"]);

        // (3) 今の版の薬で医師が入れていない：not-entered。文に「マスタの更新が要ります」を出さない
        var (rxNew, revNew) = await EmptyRxAsync(s, p, e);
        revNew = await SaveRxOkAsync(s.Physician, rxNew, p, e, revNew, InsulinLine(mNew, 1, null));
        var notEntered = await FinalizeRxAsync(s.Physician, rxNew, p, e, revNew);
        Assert.Equal(HttpStatusCode.BadRequest, notEntered.StatusCode);
        var notEnteredJson = await JsonOf(notEntered);
        var notEnteredProblem = LineProblem(notEnteredJson, 1);
        Assert.Equal("not-entered", (string?)notEnteredProblem["totalQuantityCause"]);
        Assert.DoesNotContain(MasterUpdateText, (string?)notEnteredProblem["message"], StringComparison.Ordinal);
        Assert.DoesNotContain(MasterUpdateText, (string?)notEnteredJson!["title"], StringComparison.Ordinal);
        Assert.Equal("not-entered", (string?)ReviewLine(await ListRxOkAsync(s.Physician, e), rxNew, 1)["totalQuantityCause"]);
        Assert.Equal(0, await CountRxVersionsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    public async Task PS43_review_carries_the_total_beside_the_daily_amount_and_no_cause_when_entered()
    {
        // 7.6：review の行に total（amount・unitLabel）と totalRequired。揃った行の理由は null、内服の行は totalRequired = false
        var (s, m, p, e) = await OneTotalEncounterAsync();
        var (rx, revision) = await EmptyRxAsync(s, p, e);
        await SaveRxOkAsync(s.Physician, rx, p, e, revision, InsulinLine(m, 1, "3"), StandardLine(m, 2));
        var list = await ListRxOkAsync(s.Physician, e);
        var insulin = ReviewLine(list, rx, 1);
        Assert.True((bool)insulin["totalRequired"]!);
        Assert.Equal(3m, decimal.Parse((string)insulin["total"]!["amount"]!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("キット", (string?)insulin["total"]!["unitLabel"]);
        Assert.Null(insulin["totalQuantityCause"]);
        var oral = ReviewLine(list, rx, 2);
        Assert.False((bool)oral["totalRequired"]!);
        Assert.Null(oral["total"]);
    }
}
