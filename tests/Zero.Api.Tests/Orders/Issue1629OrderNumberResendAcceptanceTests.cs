using System.Net;
using System.Text.Json.Nodes;
using N = Zero.Api.Tests.Orders.Issue1629OrderNumbers;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1629（リスクA、HZ-528・HZ-572）の受入試験：「同じ検体かもしれない」の守り（#1133・#1145・#1169）が、依頼番号で返った結果でも効くこと（SC-8。設計メモ 4.4.1）。
/// 指示が同じかを UUID の文字だけで比べていると、番号で返った結果で守りが黙って効かなくなる。そこで、どの場面も採取日を変え、「同じ指示」だけが根拠になるようにする。
/// 前の結果と送り直しの書き方の組（番号と番号、UUID と番号、番号と UUID）と、前の結果が指示に結び付いていたか・ファイルの番号だけが指示を指すかを掛け合わせる。実装より先に qa が書いた。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "1629")]
public sealed class Issue1629OrderNumberResendAcceptanceTests : Issue1169SpecimenDoubtTestBase
{
    private async Task<string> RefAsync(string labOrderId, string form) => form == "number" ? await N.TextOfAsync(Root.Database, labOrderId) : labOrderId;

    /// <summary>
    /// 前の結果 A（採取日は診療日、指示は O1）を P1 に結び付ける。linkedToOrder が偽なら、生年月日の違いで手に回し、指示を選ばずに結び付ける
    /// （A が O1 を指すことは、ファイルの識別子だけから分かる）。
    /// </summary>
    private async Task<string> FirstAsync(RlCtx x, string form, bool linkedToOrder)
    {
        var orderRef = await RefAsync(x.C.O1, form);
        if (linkedToOrder) return await ImportOneAsync(x, AccA, Row1(x, AccA, orderRef: orderRef));
        var a = await ImportOneAsync(x, AccA, Row1(x, AccA, orderRef: orderRef, birth: "1979-01-01"), linked: false);
        await LinkByHandAsync(x, a, x.P1);
        return a;
    }

    /// <summary>#1133：取り消した検体の送り直しは、採取日が違っても、同じ指示なら自動で結び付かず、手で結び付けるときに前の取消を知らせる。</summary>
    [Theory]
    [Trait("Req", "REQ-602-1")]
    [Trait("Req", "REQ-602-2")]
    [Trait("Hazard", "HZ-528")]
    [InlineData("number", "number", true)]
    [InlineData("uuid", "number", true)]
    [InlineData("number", "uuid", true)]
    [InlineData("number", "number", false)]
    [InlineData("uuid", "number", false)]
    [InlineData("number", "uuid", false)]
    public async Task SC8_a_resend_of_an_undone_specimen_with_the_same_order_but_another_collection_day_is_held_back_and_told_when_linking_by_hand(string first, string again, bool linkedToOrder)
    {
        var x = await SdSetupAsync();
        var a = await FirstAsync(x, first, linkedToOrder);
        await UndoAsync(x, a, x.P1);
        var resent = await ImportOneAsync(x, AccX, Row1(x, AccX, orderRef: await RefAsync(x.C.O1, again), day: 1), linked: false);
        Assert.Equal(PreviouslyUnlinked, await ReasonOfAsync(x.C, AccX));

        var preview = (await JsonOf(await x.S.Clerk.GetAsync($"{Reports}/{resent}/link-preview?patientId={x.P1}")))!;
        var told = Assert.Single(ArrayOf(preview, "sameSpecimenUnlinks"));
        Assert.Equal((await LinkIdAsync(a, 1), false, true), ((string)told["linkId"]!, (bool)told["sameCollectedOn"]!, (bool)told["sameOrder"]!));
        var before = await RowsAsync(x.S.Tenant);
        await AssertProblemAsync(await LinkOrderAsync(x.C, resent, x.P1, x.C.O1, reason: "架空の理由"), HttpStatusCode.Conflict, "same-specimen-unlinks-changed"); // 知らせを読まずに送る
        Assert.Equal(before, await RowsAsync(x.S.Tenant));
        await LinkByHandAsync(x, resent, x.P1, x.C.O1);

        // 止めすぎない：同じ患者の別の指示の、別の日の検体は、番号で返っても自動で結び付く
        await ImportOneAsync(x, "SPC-9100", Row1(x, "SPC-9100", orderRef: await RefAsync(x.O1b, "number"), day: 2));
    }

    /// <summary>
    /// #1145・#1169：両方が結び付いた後に A を取り消すと、残る X のことを、取り消す職員・読む職員・X を確認した医師・対応の担当に知らせ、医師が確かめるまで対応済みにさせない。
    /// </summary>
    [Theory]
    [Trait("Req", "REQ-602-4")]
    [Trait("Req", "REQ-604-7")]
    [Trait("Req", "REQ-605-3")]
    [Trait("Hazard", "HZ-528")]
    [Trait("Hazard", "HZ-572")]
    [InlineData("number", "number", true)]
    [InlineData("uuid", "number", true)]
    [InlineData("number", "uuid", true)]
    [InlineData("number", "number", false)]
    [InlineData("uuid", "number", false)]
    [InlineData("number", "uuid", false)]
    public async Task SC8_undoing_one_of_two_results_of_the_same_order_tells_everyone_about_the_other_and_stops_the_follow_up_until_a_doctor_confirms(string first, string again, bool linkedToOrder)
    {
        var x = await SdSetupAsync();
        var a = await FirstAsync(x, first, linkedToOrder);
        var resent = await ImportOneAsync(x, AccX, Row1(x, AccX, orderRef: await RefAsync(x.C.O1, again), day: 1));
        // 対照：同じ患者の別の指示の、別の日の結果には、何も出ない
        var calm = await ImportOneAsync(x, "SPC-9100", Row1(x, "SPC-9100", orderRef: await RefAsync(x.O1b, "number"), day: 2));
        var followUp = await ReviewAndInstructAsync(x, x.F.DoctorB, resent);
        await ReviewCurrentOkAsync(x.F.DoctorC, calm, x.P1);

        // 取り消す職員（前と後）
        Assert.Equal([resent], await RemainingIdsAsync(x.Clerk2, a, 1));
        await UndoAsync(x, a, x.P1);
        var remaining = Assert.Single(ArrayOf(LinkOf(await DetailOkAsync(x.Clerk2, a), 1), "sameSpecimenLinks"));
        Assert.Equal((resent, false, true), ((string)remaining["reportId"]!, (bool)remaining["sameCollectedOn"]!, (bool)remaining["sameOrder"]!));

        // 読む職員：詳細・結果の表・時系列の印（確認済みなので、確認待ちの一覧は見ない）
        var previous = Assert.Single(await PreviousAsync(x.F.DoctorA, resent));
        Assert.Equal((AccA, false, true), ((string)previous["accessionNo"]!, (bool)previous["sameCollectedOn"]!, (bool)previous["sameOrder"]!));
        await AssertMarkEverywhereAsync(x.F.DoctorA, resent, x.P1, expected: true, pendingList: false);
        await AssertMarkEverywhereAsync(x.F.DoctorA, calm, x.P1, expected: false, pendingList: false);

        // X を確認した医師への知らせと、対応の担当の疑い・止め。別の結果だけを確認した医師には出ない
        await AssertNoticeAsync(x, x.F.DoctorB, a, ByRemaining, nowLinked: false, resent);
        await AssertNoNoticeAsync(x.F.DoctorC, a);
        await AssertProblemAsync(await UnlinkAckAsync(x.F.DoctorC, a, 1, x.P1), HttpStatusCode.Forbidden, "not-reviewer");
        await AssertDoubtEverywhereAsync(x, resent, followUp, false);
        await AssertStoppedByDoubtAsync(x, a, () => CompleteAsync(x.F.Nurse, followUp, x.P1));
        await AckAsync(x, x.F.DoctorB, a);
        await AssertDoubtEverywhereAsync(x, resent, followUp, true);
        await AssertCreatedAsync(await CompleteAsync(x.F.Nurse, followUp, x.P1));
    }
}
