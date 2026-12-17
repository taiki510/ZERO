using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 病名の取消（#470）の、送った後に変わった印の lastChangedAt（docs/specs/diseases.md 15.7 の1）。実装の PR で足した試験（受入テストの #767 にはない）。
/// 送った後に病名を取消すと、印の lastChangedAt が取消の時刻になる（記録の確定・処方の確定より後の出来事なので、候補のうちいちばん新しい）。示すためだけの値で、印の判定には使わない。
/// </summary>
public sealed class Issue470DiseaseCancelLastChangedAtTests : Issue467Base
{
    [Fact]
    [Trait("Req", "REQ-406-13")]
    public async Task DZ40_REQ406_13_last_changed_at_of_the_mark_is_the_cancellation_time_after_cancelling_a_sent_disease()
    {
        var r = await Ready467Async();
        await SendMdIdAsync(r);
        var (diseaseId, versionId) = r.Diseases[0];

        var response = await r.S.Physician.PostAsync($"/api/diseases/{diseaseId}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = r.PatientId, ["encounterId"] = r.EncounterId, ["versionId"] = versionId,
            ["cause"] = "other", ["reason"] = "架空の理由：二重に付けた",
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"病名の取消が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        var cancelledAt = Instant((string)(await JsonOf(response))!["cancelledAt"]!);

        var changed = (await GetBillingOkAsync(r.S.Clerk, r.EncounterId))["state"]?["changedAfterSubmission"];
        Assert.True(changed is JsonObject, "取消の後に送った後に変わった印がない");
        Assert.Equal(["diseases"], changed!["parts"]!.AsArray().Select(x => (string)x!).ToArray());
        Assert.Equal(cancelledAt, Instant((string)changed["lastChangedAt"]!));
    }

    private static DateTimeOffset Instant(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
}
