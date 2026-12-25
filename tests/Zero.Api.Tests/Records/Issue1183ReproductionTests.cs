using System.Net;

namespace Zero.Api.Tests.Records;

/// <summary>
/// #1183 の再現（PR #1160 の臨床安全の E1。HZ-104）：本文に版・試みの番号がない、直す前の画面の要求で、見ていない訂正の書きかけが確定・上書きされる。
/// 操作はチケットのとおり：
///  1. タブA で、第1版の下書き（revision 2）の確定の窓を開いたままにする。
///  2. タブB で同じ下書きを確定し、［訂正する］を押して、理由と文を書きかけで1回保存する（第2版。これも revision 2）。
///  3. タブA で［確定する］を押す（または、書き足した分の自動の保存が走る）。
/// 直す前は 200 で、第2版の書きかけが確定する・前の文で上書きされ訂正の理由も消える。直した後は 400 で何も変わらない（前の版の画面を開いたままのタブを想定）。
/// タブB の操作だけは、番号つきの本文を知らない直す前のサーバーでも流せるように、400 なら番号を除いて送り直す。タブA の要求には使わない。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue1183ReproductionTests : Issue1183TestBase
{
    [Theory]
    [Trait("Req", "REQ-320-5")]
    [Trait("Hazard", "HZ-104")]
    [InlineData(Soap)]
    [InlineData(Addendum)]
    [InlineData(Nutrition)]
    public async Task HZ104_a_finalize_without_draft_numbers_never_finalizes_a_correction_the_window_did_not_show(string kind)
    {
        var (doc, seenByA, versions, before) = await TwoTabsAsync(kind);

        var body = FinalizeBodyOf(doc, seenByA);
        WithoutNumbers(body);
        var response = await PostFinalizeAsync(doc, body);

        Assert.True(versions == await VersionCountAsync(doc), $"タブA の窓に出ていない第2版の書きかけが確定した（応答は {(int)response.StatusCode}）");
        Assert.Equal(before, await StateAsync(doc.S));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [Trait("Req", "REQ-321-3")]
    [Trait("Hazard", "HZ-104")]
    [InlineData(Soap)]
    [InlineData(Addendum)]
    [InlineData(Nutrition)]
    public async Task HZ104_a_save_without_draft_numbers_never_overwrites_a_correction_or_its_reason(string kind)
    {
        var (doc, seenByA, _, before) = await TwoTabsAsync(kind);

        var body = await SaveBodyOfAsync(doc, seenByA, "タブAが第1版のつもりで書き足した文", reason: null);
        WithoutNumbers(body);
        var response = await PutDraftAsync(doc, body);

        var now = await SeeAsync(doc);
        Assert.True((now.Text, now.Reason) == ("タブBの訂正の書きかけ", ReasonOfB),
            $"タブB の訂正の書きかけが変わった（応答は {(int)response.StatusCode}。文は {(now.Text == "タブBの訂正の書きかけ" ? "そのまま" : "上書き")}、理由は {(now.Reason is null ? "消えた" : "残った")}）");
        Assert.Equal(before, await StateAsync(doc.S));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>チケットの操作1・2。タブA が見ている下書き（第1版）と、確定した版の数・DB の中身を返す。</summary>
    private async Task<(Doc Doc, Seen SeenByA, long Versions, string Before)> TwoTabsAsync(string kind)
    {
        var doc = await SetUpDocAsync(kind);
        var seenByA = await WriteAsync(doc, await SeeAsync(doc), "タブAの窓に出ている文");
        var v1 = await FinalizeAnyAsync(doc, seenByA);
        var onB = await WriteAsync(doc, await CorrectAsync(doc, v1), "タブBの訂正の書きかけ");
        Assert.Equal((1, 2, seenByA.Revision), (seenByA.VersionNumber, onB.VersionNumber, onB.Revision)); // 別の版なのに revision が同じ
        return (doc, seenByA, await VersionCountAsync(doc), await StateAsync(doc.S));
    }

    protected override async Task<Seen> WriteAsync(Doc doc, Seen seen, string text, string? reason = ReasonOfB)
    {
        var body = await SaveBodyOfAsync(doc, seen, text, reason);
        var response = await PutDraftAsync(doc, body);
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            WithoutNumbers(body);
            response = await PutDraftAsync(doc, body);
        }

        return seen with { Revision = (int)(await OkAsync(response))["revision"]!, Text = text, Reason = seen.VersionNumber > 1 ? reason : null };
    }

    protected override async Task<string> FinalizeAnyAsync(Doc doc, Seen seen)
    {
        var body = FinalizeBodyOf(doc, seen);
        var response = await PostFinalizeAsync(doc, body);
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            WithoutNumbers(body);
            response = await PostFinalizeAsync(doc, body);
        }

        return (string)(await OkAsync(response))["versionId"]!;
    }

    private static void WithoutNumbers(System.Text.Json.Nodes.JsonObject body)
    {
        body.Remove("versionNumber");
        body.Remove("attemptNumber");
    }
}
