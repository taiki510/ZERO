using System.Text.Json.Nodes;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 作業の一覧で、次回の目安を読む患者を要る分だけにする（#561。PR #1175 のセキュリティ R2。実装者の試験）。
/// 目安を読むと、本体の側に患者ごとの閲覧の記録が残る。ほかの条件だけで当たっている患者は、目安を読んでも印の文が変わらないので読まない。
/// </summary>
[Trait("Issue", "561")]
public sealed class Issue561ListReadTests : Issue561ZeroTestBase
{
    private const string OnlyReason = "いまの条件には当たらないが、拾った理由が残っている";

    [Fact]
    [Trait("Req", "NB-10")]
    [Trait("Req", "REQ-701")]
    public async Task R2_the_list_reads_the_guides_only_of_patients_whose_mark_depends_on_them()
    {
        var c = await ZeroAsync();
        await UseGuideAsync(c);
        await SetDaysAsync(c.Admin, SinceLastVisitDays, 70);
        var byVisit = await PatAsync(c, 1); // 最終受診から80日：目安がなくても当たる
        await GuideAtAsync(c, byVisit, -80, -20);
        var byGuide = await PatAsync(c, 2); // 最終受診から60日：当たるのは目安だけ
        await GuideAtAsync(c, byGuide, -60, -20);
        await ExtractOkAsync(c.S.Clerk);
        var (first, second) = ((await OpenTaskAsync(c, byVisit))!.Value, (await OpenTaskAsync(c, byGuide))!.Value);

        async Task<(string? First, string? Second)> MarksAsync()
        {
            Spy.Clear();
            var response = await c.S.Clerk.GetAsync($"{Care}/tasks");
            var items = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!["items"]!.AsArray();
            string? Text(Guid task) => (string?)Assert.Single(items, i => (string?)i!["taskId"] == task.ToString())!["matchStateText"];
            return (Text(first), Text(second));
        }

        Assert.Equal((null, null), await MarksAsync());
        Assert.DoesNotContain(Spy.Requests, r => IsGuideRead(r) && IsFor(r, byVisit.Id));
        Assert.Single(Spy.Requests, r => IsGuideRead(r) && IsFor(r, byGuide.Id));

        // 最終受診の条件を使わなくすると、患者1も目安を読まないと決まらない。日数を延ばして、2人とも「理由だけが残っている」になる。
        await SetDaysAsync(c.Admin, SinceLastVisitDays, null);
        await UseGuideAsync(c, 200);
        await ExtractOkAsync(c.S.Clerk);
        var (a, b) = await MarksAsync();
        Assert.Contains(OnlyReason, a ?? "", StringComparison.Ordinal);
        Assert.Contains(OnlyReason, b ?? "", StringComparison.Ordinal);
        Assert.Contains(Spy.Requests, r => IsGuideRead(r) && IsFor(r, byVisit.Id));
    }
}
