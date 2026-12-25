namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 片付いたかを、患者の最後に閉じた作業だけでなく、対応済みの作業のすべての理由の指示で決める（docs/specs/missed-lab-follow-up.md 5.3）。実装者の試験。
/// 受入テストの LM7_a_task_closed_as_done_… は「別の指示は拾う」の側を、ここは「前に片付けた指示を拾い直さない」の側を確かめる（わざと壊す確かめの (c) で見つけた穴）。
/// </summary>
[Trait("Issue", "562")]
public sealed class Issue562SettledByOrderTests : Issue562Base
{
    [Fact]
    [Trait("Req", "LM-7")]
    [Trait("Hazard", "HZ-224")]
    public async Task An_order_settled_by_an_earlier_closed_task_is_not_picked_again_after_a_later_task_for_another_order_is_closed()
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        await AddWithOverdueOrderAsync(c, 1, 20);
        var later = Today().AddDays(-10);
        await PutSourceAsync(c, OrderResource("so-1b", 1, later, later));
        await RunAsync(c);
        var first = await OpenLabTaskAsync(c, 1);
        await AssertReasonOrdersAsync(first, "so-1a");
        await CloseOkAsync(c, first, 1);

        AdvanceDays(4);
        await RunAsync(c);
        var second = await OpenLabTaskAsync(c, 1);
        await AssertReasonOrdersAsync(second, "so-1b");
        await CloseOkAsync(c, second, 1);

        var run = await RunAsync(c);

        Assert.Empty(await OpenNumbersAsync(c)); // 最後に閉じた作業の理由にない so-1a も、前の作業が片付けている
        Assert.Equal((0, 1), ((int)run["labCreatedCount"]!, (int)run["labSuppressedCount"]!));
    }
}
