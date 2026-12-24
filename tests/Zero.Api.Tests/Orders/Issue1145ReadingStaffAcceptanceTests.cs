using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1145（リスクA、HZ-528）の受入試験：同じ検体かもしれない別の報告の結び付けが取り消されたことを、残った報告を読む医師・看護師に伝える（LR-28）、
/// 管理栄養士には事実だけを伝える（LR-29）。設計メモ 6.4.1・7.7、lab-results-review.md 7節。実装より先に qa が書いた。
/// </summary>
public sealed class Issue1145ReadingStaffAcceptanceTests : Issue1145RemainingResendTestBase
{
    // ---------- LR-28 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1145")]
    [Trait("Req", "REQ-603")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR28_after_the_undo_the_remaining_report_tells_who_undid_the_other_one_when_and_why_and_is_marked_wherever_it_is_read()
    {
        var x = await RlSetupAsync();
        var (a, resent) = await PairAsync(x);
        // 取り消す前は、どこにも出ない
        await AssertMarkEverywhereAsync(x.F.DoctorA, resent, x.P1, expected: false);
        Assert.Empty(await PreviousAsync(x.F.DoctorA, resent));

        await UndoAsync(x, a, x.P1);
        var linkId = await LinkIdAsync(a, 1);
        var undoneAt = (DateTime)(await ScalarAdminAsync("SELECT unlinked_at FROM orders.lab_result_unlink WHERE link_id = @l", ("l", Guid.Parse(linkId))))!;
        foreach (var (who, reader) in new[] { ("医師", x.F.DoctorA), ("看護師", x.F.Nurse), ("取り消した医事職員", x.Clerk2) })
        {
            var row = Assert.Single(await PreviousAsync(reader, resent));
            AssertFields(PreviousUnlinkFields, row, who);
            Assert.Equal((linkId, "架空検査センター", AccA, x.D), ((string)row["linkId"]!, (string)row["sourceName"]!, (string)row["accessionNo"]!, (string)row["collectedOn"]!));
            Assert.Equal((true, true, false, false), ((bool)row["sameCollectedOn"]!, (bool)row["sameOrder"]!, (bool)row["sameReport"]!, (bool)row["nowLinkedToThisPatient"]!));
            Assert.Equal(UnlinkReason, (string)row["reason"]!);
            Assert.Equal(x.Clerk2Staff.StaffId.ToString(), (string)row["unlinkedBy"]!["staffId"]!);
            Assert.False(string.IsNullOrEmpty((string?)row["unlinkedBy"]!["displayName"]));
            Assert.Equal(undoneAt, DateTimeOffset.Parse((string)row["unlinkedAt"]!, CultureInfo.InvariantCulture).UtcDateTime);
            Assert.Equal(who == "取り消した医事職員", (bool)row["byMe"]!);
        }

        await AssertMarkEverywhereAsync(x.F.DoctorA, resent, x.P1, expected: true);
        await AssertMarkEverywhereAsync(x.F.Nurse, resent, x.P1, expected: true, pendingList: false);
        // 値を読めない医事職員にも、真偽の印は返す（7.7 の結び付けの形）
        Assert.True(FlagOf(LiveLinkOf(await DetailOkAsync(x.S.Clerk, resent))));
        // 自分の一覧（scope=mine）の行にも出る
        Assert.True(FlagOf(Assert.Single(Items(await PendingOkAsync(x.F.DoctorA)), i => (string)i["reportId"]! == resent)));
        // 取り消した A は前の患者のどこにも戻らない
        Assert.Null(ReportOf(await LabResultsOkAsync(x.F.DoctorA, x.P1), a));

        // 確認済みになっても、印は消えない（確認の状態を変えない）
        await ReviewCurrentOkAsync(x.F.DoctorA, resent, x.P1);
        await AssertMarkEverywhereAsync(x.F.DoctorA, resent, x.P1, expected: true, pendingList: false);
        Assert.Equal(Reviewed, (string)ReportOf(await LabResultsOkAsync(x.F.DoctorA, x.P1), resent)!["reviewState"]!);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1145")]
    [Trait("Req", "REQ-602-2")]
    [Trait("Req", "REQ-603")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR28_a_resend_linked_by_hand_after_the_undo_also_tells_the_reader_even_when_the_reason_says_nothing_about_it()
    {
        var x = await RlSetupAsync();
        var a = await ImportOneAsync(x, AccA, Row1(x, AccA));
        await UndoAsync(x, a, x.P1);
        var resent = await ImportOneAsync(x, AccX, Row1(x, AccX), linked: false);
        await LinkByHandAsync(x, resent, x.P1, x.C.O1, "確認済み"); // 中身のない理由
        var row = Assert.Single(await PreviousAsync(x.F.DoctorB, resent));
        Assert.Equal((AccA, UnlinkReason, false), ((string)row["accessionNo"]!, (string)row["reason"]!, (bool)row["sameReport"]!));
        await AssertMarkEverywhereAsync(x.F.DoctorB, resent, x.P1, expected: true);
    }

    /// <summary>A を結び付け直した先で、X の印と前の取消の出方が分かれる。A 自身には「同じ報告」の取消として出る（印は付けない）。</summary>
    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1145")]
    [Trait("Req", "REQ-602-6")]
    [Trait("Hazard", "HZ-528")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LR28_relinking_the_undone_report_keeps_the_history_for_the_reader_and_clears_the_mark_only_when_it_returned_to_the_same_patient(bool samePatient)
    {
        var x = await RlSetupAsync();
        var (a, resent) = await PairAsync(x);
        await UndoAsync(x, a, x.P1);
        var target = samePatient ? x.P1 : x.P2;
        await LinkByHandAsync(x, a, target);

        var onX = Assert.Single(await PreviousAsync(x.F.DoctorA, resent));
        Assert.Equal((AccA, false, samePatient), ((string)onX["accessionNo"]!, (bool)onX["sameReport"]!, (bool)onX["nowLinkedToThisPatient"]!));
        await AssertMarkEverywhereAsync(x.F.DoctorA, resent, x.P1, expected: !samePatient);

        var onA = await PreviousAsync(x.F.DoctorA, a);
        if (samePatient)
        {
            var row = Assert.Single(onA);
            AssertFields(PreviousUnlinkFields, row, "同じ報告");
            Assert.Equal((await LinkIdAsync(a, 1), true, true, UnlinkReason),
                ((string)row["linkId"]!, (bool)row["sameReport"]!, (bool)row["nowLinkedToThisPatient"]!, (string)row["reason"]!));
        }
        else
        {
            Assert.Empty(onA); // P1' の画面に、前の患者 P1 の取消を出さない
        }

        await AssertMarkEverywhereAsync(x.F.DoctorA, a, target, expected: false);
    }

    /// <summary>前の患者の取消を今の患者の画面に出さない（逆向き）と、P1' にある同じ採取日の報告に P1 の取消が付かないこと。</summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1145")]
    [Trait("Req", "REQ-602-6")]
    [Trait("Hazard", "HZ-528")]
    [Trait("Hazard", "HZ-001")]
    public async Task LR28_an_undone_link_to_the_other_patient_is_never_shown_on_this_patient()
    {
        var x = await RlSetupAsync();
        var moved = await ImportOneAsync(x, AccA, Row2(x, AccA));
        var ofP2 = await ImportOneAsync(x, AccX, Row2(x, AccX));
        await UndoAsync(x, moved, x.P2);
        await LinkByHandAsync(x, moved, x.P1);
        var ofP1 = await ImportOneAsync(x, "SPC-8888", Row1(x, "SPC-8888"));
        foreach (var report in new[] { moved, ofP1 })
        {
            Assert.Empty(await PreviousAsync(x.F.DoctorA, report));
            await AssertMarkEverywhereAsync(x.F.DoctorA, report, x.P1, expected: false);
        }

        Assert.Single(await PreviousAsync(x.F.DoctorA, ofP2)); // P1' に残った側には出る（場面が空振りでないこと）
        await AssertMarkEverywhereAsync(x.F.DoctorA, ofP2, x.P2, expected: true);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1145")]
    [Trait("Req", "REQ-603")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR28_several_undone_links_are_listed_newest_first_and_one_of_them_still_away_keeps_the_mark()
    {
        var x = await RlSetupAsync();
        var first = await ImportOneAsync(x, AccA, Row1(x, AccA));
        var second = await ImportOneAsync(x, "SPC-4202", Row1(x, "SPC-4202"));
        var resent = await ImportOneAsync(x, AccX, Row1(x, AccX));
        await UndoAsync(x, first, x.P1, "架空：1件目の取消");
        await UndoAsync(x, second, x.P1, "架空：2件目の取消");
        Assert.Equal(["SPC-4202", AccA], (await PreviousAsync(x.F.DoctorA, resent)).Select(r => (string)r["accessionNo"]!));

        await LinkByHandAsync(x, first, x.P1);
        Assert.Equal([("SPC-4202", false), (AccA, true)], (await PreviousAsync(x.F.DoctorA, resent)).Select(r => ((string)r["accessionNo"]!, (bool)r["nowLinkedToThisPatient"]!)));
        await AssertMarkEverywhereAsync(x.F.DoctorA, resent, x.P1, expected: true); // 2件目はまだ離れている
    }

    // ---------- LR-29 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1145")]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR29_a_dietitian_is_told_only_the_fact_and_no_response_carries_the_reason_the_staff_or_the_other_accession()
    {
        var x = await RlSetupAsync();
        var (a, resent) = await PairAsync(x);
        await ReviewCurrentOkAsync(x.F.DoctorB, resent, x.P1);
        await UndoAsync(x, a, x.P1);
        await AssertMarkEverywhereAsync(x.F.Dietitian, resent, x.P1, expected: true, pendingList: false);

        static async Task<string> RawOkAsync(Task<HttpResponseMessage> send)
        {
            var response = await send;
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadAsStringAsync(Ct);
        }

        string[] hidden = ["previousUnlinks", "sameSpecimenLinks", AccA, a, UnlinkReason, "検体の取り違え", x.Clerk2Staff.StaffId.ToString(), "職員47"];
        // 照らす値が、伝えてよい職員の応答には本当に出ていること（空振りを防ぐ）
        var byDoctor = await RawOkAsync(DetailAsync(x.F.DoctorA, resent));
        foreach (var text in hidden.Where(t => t != a)) Assert.Contains(text, byDoctor, StringComparison.OrdinalIgnoreCase);

        foreach (var (place, raw) in new[]
                 {
                     ("7.7", await RawOkAsync(DetailAsync(x.F.Dietitian, resent))),
                     ("7.1", await RawOkAsync(LabResultsAsync(x.F.Dietitian, x.P1))),
                     ("時系列", await RawOkAsync(HistoryRawAsync(x.F.Dietitian, x.P1))),
                 })
        {
            Assert.Contains(resent, raw, StringComparison.OrdinalIgnoreCase);
            for (var i = 0; i < hidden.Length; i++)
                Assert.False(raw.Contains(hidden[i], StringComparison.OrdinalIgnoreCase), $"{place} の応答に、管理栄養士に返さないもの（{i + 1} 番目）がある");
        }

        // 取り消した報告そのものは、今までどおり読めない
        Assert.Equal(HttpStatusCode.Forbidden, (await DetailAsync(x.F.Dietitian, a)).StatusCode);
        // 結び付け直した報告の「同じ報告の取消」も、管理栄養士には出ない
        await LinkByHandAsync(x, a, x.P1);
        var relinked = await RawOkAsync(DetailAsync(x.F.Dietitian, a));
        foreach (var text in new[] { "previousUnlinks", "sameSpecimenLinks", UnlinkReason, x.Clerk2Staff.StaffId.ToString() })
            Assert.DoesNotContain(text, relinked, StringComparison.OrdinalIgnoreCase);
        Assert.False(FlagOf(LiveLinkOf(JsonNode.Parse(relinked)!)));
    }
}
