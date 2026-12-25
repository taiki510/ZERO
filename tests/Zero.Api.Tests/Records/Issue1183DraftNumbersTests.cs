using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 下書きの名指しの、実装で決めた細部（#1183、HZ-104）。受入試験は <see cref="Issue1183DraftNumbersAcceptanceTests"/>。
/// </summary>
public sealed class Issue1183DraftNumbersTests : Issue1183TestBase
{
    [Theory]
    [Trait("Req", "REQ-320-5")]
    [Trait("Req", "REQ-321-1")]
    [Trait("Hazard", "HZ-104")]
    [InlineData(Soap)]
    [InlineData(Addendum)]
    [InlineData(Nutrition)]
    public async Task Resending_a_finalize_with_another_attempt_of_the_same_version_is_request_id_reused_not_the_finalized_version(string kind)
    {
        // 訂正の1回目をやめ、作り直した2回目を確定した。同じ requestId で、版と revision は同じ・試みだけ1回目の本文を「確定した」と答えない
        var doc = await SetUpDocAsync(kind);
        var v1 = await FinalizeAnyAsync(doc, await WriteAsync(doc, await SeeAsync(doc), "第1版の文"));
        var first = await WriteAsync(doc, await CorrectAsync(doc, v1), "やめた訂正");
        await ThrowAwayAsync(doc, first);
        var second = await WriteAsync(doc, await CorrectAsync(doc, v1), "作り直した訂正");
        Assert.Equal((first.VersionNumber, first.Revision, 1, 2), (second.VersionNumber, second.Revision, first.AttemptNumber, second.AttemptNumber));
        var requestId = Guid.NewGuid();
        var v2 = (string)(await OkAsync(await PostFinalizeAsync(doc, FinalizeBodyOf(doc, second, requestId))))["versionId"]!;
        var before = await StateAsync(doc.S);

        var other = await PostFinalizeAsync(doc, FinalizeBodyOf(doc, first, requestId));
        var body = JsonNode.Parse(await other.Content.ReadAsStringAsync(Ct))!;
        Assert.Equal((HttpStatusCode.Conflict, "urn:zero:problem:request-id-reused"), (other.StatusCode, (string)body["type"]!));

        // 本当の送り直しは、確定した版を返す
        Assert.Equal(v2, (string)(await OkAsync(await PostFinalizeAsync(doc, FinalizeBodyOf(doc, second, requestId))))["versionId"]!);
        Assert.Equal(before, await StateAsync(doc.S));
        Assert.Equal("作り直した訂正", await TextOfVersionAsync(v2));
    }
}
