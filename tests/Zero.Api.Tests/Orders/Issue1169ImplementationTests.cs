using System.Net;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1169（リスクA、HZ-572）の実装者の試験：同じ検体の疑いの止め（docs/specs/lab-result-followups.md 6.2 の7・6.4 の7a）と、冪等キーの順番。
/// 対応済みが記録されて応答だけが届かず、その後に A が取り消されたとき、同じ requestId の送り直しは 200 で、「記録していない」と読ませない（6.2・6.4 の2が先）。
/// 実装前の確かめ（PR #1195）で、新しい止めとの組み合わせの試験がないと挙がったもの。
/// </summary>
[Trait("Issue", "1169")]
[Trait("Hazard", "HZ-572")]
public sealed class Issue1169ImplementationTests : Issue1169SpecimenDoubtTestBase
{
    private Task<long> CompletionsAsync(RlCtx x) =>
        CountAsync("SELECT count(*) FROM orders.lab_followup_action WHERE tenant_id = @t AND entry_kind = 'completion'", ("t", x.S.Tenant.Id));

    [Fact]
    [Trait("Req", "REQ-605-3")]
    public async Task Resending_a_recorded_completion_after_the_undo_returns_the_same_result_while_a_new_completion_is_refused()
    {
        var x = await SdSetupAsync();
        var (a, resent, id) = await InstructedPairAsync(x);
        var other = await InstructOkAsync(x.F.DoctorB, resent, x.P1, x.F.KindGuide);
        var (requestId, at) = (Guid.NewGuid(), MinutesAgo(10));
        Task<HttpResponseMessage> Send(Guid followUp, Guid request) => ActionAsync(x.F.Nurse, followUp, x.P1, "completion", at, "phone", requestId: request);
        await AssertCreatedAsync(await Send(id, requestId)); // 応答が届かなかったとする
        await UndoAsync(x, a, x.P1);
        var audits = await FollowUpAuditsAsync(x);

        var again = await Send(id, requestId);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var body = (await JsonOf(again))!;
        Assert.Equal((id.ToString(), StateCompleted), ((string)body["followUpId"]!, (string)body["state"]!));
        Assert.Equal((1, audits), (await CompletionsAsync(x), await FollowUpAuditsAsync(x)));

        // 送り直しでなければ止まる（200 が、止めが効いていないためでないこと）
        await AssertStoppedByDoubtAsync(x, a, () => Send(other, Guid.NewGuid()));
        await AssertDoubtEverywhereAsync(x, resent, id, false);
    }

    [Fact]
    [Trait("Req", "REQ-605-1")]
    [Trait("Req", "REQ-605-3")]
    public async Task Resending_a_recorded_explained_right_now_instruction_after_the_undo_returns_the_same_result_while_a_new_one_is_refused()
    {
        var x = await SdSetupAsync();
        var visit = await VisitTodayAsync(x);
        var (a, resent) = await PairAsync(x);
        await ReviewCurrentOkAsync(x.F.DoctorB, resent, x.P1);
        var requestId = Guid.NewGuid();
        Task<HttpResponseMessage> Send(Guid request) =>
            InstructCurrentAsync(x.F.DoctorB, resent, x.P1, x.F.KindExplain, encounterId: visit, completeAtVisit: true, requestId: request);
        await AssertCreatedAsync(await Send(requestId));
        var id = await FollowUpIdByRequestAsync(requestId);
        await UndoAsync(x, a, x.P1);
        var (rows, audits) = (await LfRowsAsync(x.S.Tenant), await FollowUpAuditsAsync(x));

        var again = await Send(requestId);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var body = (await JsonOf(again))!;
        Assert.Equal((id.ToString(), StateCompleted), ((string)body["followUpId"]!, (string)body["state"]!));
        Assert.Equal((rows, audits), (await LfRowsAsync(x.S.Tenant), await FollowUpAuditsAsync(x)));

        await AssertStoppedByDoubtAsync(x, a, () => Send(Guid.NewGuid()));
    }
}
