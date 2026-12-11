namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// K1 で［閉じた作業］を選んでいる間も、絞り込み（担当なし・担当が無効／自分の作業／すべて）の件数を出せるよう、
/// 閉じた作業の読み（state=closed）も開いた作業の件数（counts）を返すことを確かめる（care-followup.md 12.4。PR #615 の画面の確認の必須5）。
/// 架空のデータだけを使う。
/// </summary>
[Trait("Issue", "556")]
public sealed class Issue556ClosedListCountsTests : CareTestBase
{
    [Fact]
    [Trait("Req", "12.4-counts")]
    public async Task ClosedList_returns_the_open_task_counts_the_same_as_the_open_list()
    {
        var c = await SetUpCareAsync();
        await OpenCase02TaskAsync(c);

        var open = await ListTasksAsync(c, c.NurseA, "state=open");
        var closed = await ListTasksAsync(c, c.NurseA, "state=closed&from=2000-01-01");

        var openCounts = open["counts"]!;
        Assert.True((int)openCounts["all"]! >= 1, "開いた作業がない（場面が空）");
        Assert.NotNull(closed["counts"]);
        foreach (var name in new[] { "all", "unassigned", "mine" })
            Assert.Equal((int)openCounts[name]!, (int)closed["counts"]![name]!);
        Assert.Empty(closed["items"]!.AsArray()); // 閉じた作業の行には、開いた作業を混ぜない
    }
}
