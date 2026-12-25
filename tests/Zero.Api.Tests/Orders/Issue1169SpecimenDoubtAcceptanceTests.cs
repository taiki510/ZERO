using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1169（リスクA、HZ-572）の受入試験：同じ検体かもしれない別の報告が取り消された結果への対応に注意を出し（LF-20）、当たらない対応は変えず（LF-21）、
/// X に関わる医師が確かめたと記録するまで対応済みにさせない（LF-22・LF-23）。伝えた後の疑いと、消える場合（LF-24）。実装より先に qa が書いた。
/// 返す情報の範囲（LF-25）と医師の知らせ（LF-28）は <see cref="Issue1169SpecimenDoubtInformationTests"/>、順番と同時（LF-26）は <see cref="Issue1169SpecimenDoubtOrderTests"/>。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "1169")]
[Trait("Hazard", "HZ-572")]
public sealed class Issue1169SpecimenDoubtAcceptanceTests : Issue1169SpecimenDoubtTestBase
{
    // ---------- LF-20 注意 ----------

    [Theory]
    [Trait("Req", "REQ-605-2")]
    [InlineData("same-day-only")]
    [InlineData("same-order-only")]
    [InlineData("linked-by-hand-after-the-undo")]
    public async Task LF20_undoing_the_other_report_marks_the_nurses_and_the_clerks_instructions_everywhere_and_puts_them_first(string scene)
    {
        var x = await SdSetupAsync();
        // 先に出した、当たらない報告への指示（何もなければ、こちらが一覧の先頭）
        var unrelated = await ImportUnrelatedAsync(x);
        var calmNurse = await ReviewAndInstructAsync(x, x.F.DoctorB, unrelated);
        var calmClerk = await InstructOkAsync(x.F.DoctorB, unrelated, x.P1, x.F.KindClerk);

        var a = await ImportOneAsync(x, AccA, Row1(x, AccA));
        string resent;
        if (scene == "linked-by-hand-after-the-undo")
        {
            await UndoAsync(x, a, x.P1);
            resent = await ImportOneAsync(x, AccX, Row1(x, AccX), linked: false);
            await LinkByHandAsync(x, resent, x.P1, x.C.O1);
        }
        else
        {
            resent = await ImportOneAsync(x, AccX, scene == "same-day-only" ? Row1(x, AccX, orderRef: x.O1b) : Row1(x, AccX, day: 2));
        }

        var nurse = await ReviewAndInstructAsync(x, x.F.DoctorB, resent);
        var clerk = await InstructOkAsync(x.F.DoctorB, resent, x.P1, x.F.KindClerk);
        if (scene != "linked-by-hand-after-the-undo")
        {
            await AssertOpenListAsync(x.F.Nurse, 0, calmNurse, nurse);
            await AssertOpenListAsync(x.F.Clerk, 0, calmClerk, clerk);
            await AssertDoubtEverywhereAsync(x, resent, nurse, null);
            await UndoAsync(x, a, x.P1);
        }

        foreach (var id in new[] { nurse, clerk }) await AssertDoubtEverywhereAsync(x, resent, id, false);
        foreach (var id in new[] { calmNurse, calmClerk }) await AssertDoubtEverywhereAsync(x, unrelated, id, null);
        await AssertOpenListAsync(x.F.Nurse, 1, nurse, calmNurse);
        await AssertOpenListAsync(x.F.Clerk, 1, clerk, calmClerk);
        Assert.Equal(2, DoubtCountOf(await ListOkAsync(x.F.Nurse, "all")));
        Assert.Equal(2, DoubtCountOf(await ListOkAsync(x.F.DoctorB, "instructed"))); // 指示した医師の一覧でも数える
    }

    [Fact]
    [Trait("Req", "REQ-605-2")]
    public async Task LF20_a_limited_list_still_counts_every_doubt_and_keeps_the_oldest_doubt_first()
    {
        var x = await SdSetupAsync();
        var calm = await ReviewAndInstructAsync(x, x.F.DoctorB, await ImportUnrelatedAsync(x));
        var (a, resent, phone) = await InstructedPairAsync(x);
        var guide = await InstructOkAsync(x.F.DoctorB, resent, x.P1, x.F.KindGuide);
        await UndoAsync(x, a, x.P1);
        await AssertOpenListAsync(x.F.Nurse, 2, phone, guide, calm);
        var limited = await ListOkAsync(x.F.Nurse, limit: 1);
        Assert.Equal(Ids(phone), FollowUpIdsOf(limited));
        Assert.Equal((3, 2), ((int)limited["totalCount"]!, DoubtCountOf(limited)));
    }

    // ---------- LF-21 当たらない対応 ----------

    [Theory]
    [Trait("Req", "REQ-605-2")]
    [Trait("Req", "REQ-605-3")]
    [InlineData("another-day-and-order")]
    [InlineData("undone-from-another-patient")]
    [InlineData("own-previous-link")]
    [InlineData("another-clinic")]
    [InlineData("other-report-still-linked")]
    public async Task LF21_unrelated_undos_change_neither_the_mark_nor_the_order_nor_the_counts_and_the_completion_goes_through(string scene)
    {
        var x = await SdSetupAsync();
        var (thirdOrder, _) = await FinalizedLabAsync(x.S, x.C.M, x.P1, x.C.E1); // どの報告とも当たらない指示と採取日
        var calm = await ReviewAndInstructAsync(x, x.F.DoctorB, await ImportOneAsync(x, "SPU-9001", Row1(x, "SPU-9001", orderRef: thirdOrder, day: 4)));
        var resent = await ImportOneAsync(x, AccX, Row1(x, AccX));
        Func<Task> undo = () => Task.CompletedTask;
        switch (scene)
        {
            case "another-day-and-order":
                var other = await ImportUnrelatedAsync(x, AccA);
                undo = () => UndoAsync(x, other, x.P1);
                break;
            case "undone-from-another-patient":
                var p2 = await ImportOneAsync(x, AccA, Row2(x, AccA)); // 採取日は同じ
                undo = () => UndoAsync(x, p2, x.P2);
                break;
            case "own-previous-link":
                await UndoAsync(x, resent, x.P1);
                await LinkByHandAsync(x, resent, x.P1, x.C.O1);
                break;
            case "another-clinic":
                var y = await SdSetupAsync("kakuu-02", "架空第二クリニック");
                Assert.Equal(x.D, y.D);
                var elsewhere = await ImportOneAsync(y, AccX, Row1(y, AccX)); // 受付番号も採取日も同じ
                undo = () => UndoAsync(y, elsewhere, y.P1);
                break;
            case "other-report-still-linked":
                await ImportOneAsync(x, AccA, Row1(x, AccA));
                break;
        }

        var id = await ReviewAndInstructAsync(x, x.F.DoctorB, resent);
        await AssertOpenListAsync(x.F.Nurse, 0, calm, id);
        await undo();

        await AssertDoubtEverywhereAsync(x, resent, id, null);
        await AssertOpenListAsync(x.F.Nurse, 0, calm, id);
        await AssertCreatedAsync(await CompleteAsync(x.F.Nurse, id, x.P1));
        await AssertOpenListAsync(x.F.Nurse, 0, calm);
    }

    // ---------- LF-22 完了の止めと外し方 ----------

    [Fact]
    [Trait("Req", "REQ-605-3")]
    public async Task LF22_until_a_physician_confirms_no_role_can_complete_but_attempts_retractions_withdrawals_and_instructions_go_through()
    {
        var x = await SdSetupAsync();
        var visit = await VisitTodayAsync(x);
        var (a, resent, phone) = await InstructedPairAsync(x);
        var clerk = await InstructOkAsync(x.F.DoctorB, resent, x.P1, x.F.KindClerk);
        var explain = await InstructOkAsync(x.F.DoctorB, resent, x.P1, x.F.KindExplain);
        await UndoAsync(x, a, x.P1);

        await AssertStoppedByDoubtAsync(x, a, () => CompleteAsync(x.F.Nurse, phone, x.P1));
        await AssertStoppedByDoubtAsync(x, a, () => CompleteAsync(x.F.Clerk, clerk, x.P1));
        await AssertStoppedByDoubtAsync(x, a, () => CompleteAsync(x.F.DoctorB, explain, x.P1, "explained_at_visit", encounterId: visit));

        // 起きた事実の記録と、指示・取り下げは止めない
        var attempt = await RecordOkAsync(q => AttemptAsync(x.F.Nurse, phone, x.P1, "reached", 20, q));
        await RecordOkAsync(q => RetractAsync(x.F.Nurse, phone, x.P1, attempt, requestId: q));
        await RecordOkAsync(q => AttemptAsync(x.F.Clerk, clerk, x.P1, "not_reached", 15, q));
        await AssertCreatedAsync(await WithdrawAsync(x.F.DoctorB, clerk, x.P1));
        var guide = await InstructOkAsync(x.F.DoctorC, resent, x.P1, x.F.KindGuide); // ふつうの指示は出せて、初めから疑いが付く
        foreach (var id in new[] { phone, explain, guide }) await AssertDoubtEverywhereAsync(x, resent, id, false);
        await AssertStoppedByDoubtAsync(x, a, () => CompleteAsync(x.F.Nurse, phone, x.P1)); // 試みを記録しても外れない

        // 医師の1回の記録で、X の指示が全部外れる
        await AckAsync(x, x.F.DoctorB, a);
        await AssertCreatedAsync(await CompleteAsync(x.F.Nurse, phone, x.P1));
        await AssertCreatedAsync(await CompleteAsync(x.F.DoctorB, explain, x.P1, "explained_at_visit", encounterId: visit));
        await AssertCreatedAsync(await CompleteAsync(x.F.Nurse, guide, x.P1));
    }

    [Fact]
    [Trait("Req", "REQ-605-1")]
    [Trait("Req", "REQ-605-3")]
    public async Task LF22_explaining_right_now_is_refused_without_leaving_an_instruction_and_the_same_instruction_goes_through_without_it()
    {
        var x = await SdSetupAsync();
        var visit = await VisitTodayAsync(x);
        var (a, resent) = await PairAsync(x);
        await ReviewCurrentOkAsync(x.F.DoctorB, resent, x.P1);
        await UndoAsync(x, a, x.P1);
        await AssertStoppedByDoubtAsync(x, a, () => InstructCurrentAsync(x.F.DoctorB, resent, x.P1, x.F.KindExplain, encounterId: visit, completeAtVisit: true));
        await AssertStoppedByDoubtAsync(x, a, () => InstructCurrentAsync(x.F.DoctorC, resent, x.P1, x.F.KindExplain, encounterId: visit, completeAtVisit: true)); // X に関わらない医師も同じ

        var id = await InstructOkAsync(x.F.DoctorB, resent, x.P1, x.F.KindExplain); // 「いま説明した」を外せば指示だけ出せる
        await AssertDoubtEverywhereAsync(x, resent, id, false);
        await AckAsync(x, x.F.DoctorB, a);
        await AssertCreatedAsync(await WithdrawAsync(x.F.DoctorB, id, x.P1));
        await AssertCreatedAsync(await InstructCurrentAsync(x.F.DoctorB, resent, x.P1, x.F.KindExplain, encounterId: visit, completeAtVisit: true));
    }

    /// <summary>止めを外せるのは、X のこの結び付けを確認したか指示した医師だけ。A だけを確認した医師の既読は、記録できても外さない。</summary>
    [Theory]
    [Trait("Req", "REQ-605-3")]
    [Trait("Req", "REQ-604-7")]
    [InlineData("reviewed-the-resend")]
    [InlineData("only-instructed-on-the-resend")]
    public async Task LF22_only_a_doctor_involved_in_the_resend_releases_the_completion(string involvement)
    {
        var x = await SdSetupAsync();
        var (a, resent) = await PairAsync(x);
        await ReviewCurrentOkAsync(x.F.DoctorA, a, x.P1);
        await ReviewCurrentOkAsync(x.F.DoctorB, resent, x.P1);
        var id = await InstructOkAsync(x.F.DoctorC, resent, x.P1, x.F.KindPhone);
        await UndoAsync(x, a, x.P1);

        await AckAsync(x, x.F.DoctorA, a);
        await AssertDoubtEverywhereAsync(x, resent, id, false);
        await AssertOpenListAsync(x.F.Nurse, 1, id);
        await AssertStoppedByDoubtAsync(x, a, () => CompleteAsync(x.F.Nurse, id, x.P1));

        // どちらにも関わらない医師は既読にできず、止まったまま
        await AssertProblemAsync(await UnlinkAckAsync(x.F.DoctorD, a, 1, x.P1), HttpStatusCode.Forbidden, "not-reviewer");
        await AssertDoubtEverywhereAsync(x, resent, id, false);

        await AckAsync(x, involvement == "reviewed-the-resend" ? x.F.DoctorB : x.F.DoctorC, a);
        await AssertDoubtEverywhereAsync(x, resent, id, true); // 止めは外れるが、注意は残る
        await AssertOpenListAsync(x.F.Nurse, 0, id);
        await AssertCreatedAsync(await CompleteAsync(x.F.Nurse, id, x.P1));
    }

    [Theory]
    [Trait("Req", "REQ-605-3")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LF22_when_two_matching_reports_are_undone_both_have_to_be_confirmed(bool bySameDoctor)
    {
        var x = await SdSetupAsync();
        var a1 = await ImportOneAsync(x, "SPC-4101", Row1(x, "SPC-4101")); // X と採取日が同じ（指示は違う）
        var a2 = await ImportOneAsync(x, "SPC-4102", Row1(x, "SPC-4102", orderRef: x.O1b, day: 2)); // X と指示が同じ（採取日は違う）
        var resent = await ImportOneAsync(x, AccX, Row1(x, AccX, orderRef: x.O1b));
        await ReviewCurrentOkAsync(x.F.DoctorB, resent, x.P1);
        var id = await InstructOkAsync(x.F.DoctorC, resent, x.P1, x.F.KindPhone);
        await UndoAsync(x, a1, x.P1);
        await UndoAsync(x, a2, x.P1);

        await AckAsync(x, x.F.DoctorB, a1);
        await AssertDoubtEverywhereAsync(x, resent, id, false);
        await AssertStoppedByDoubtAsync(x, a2, () => CompleteAsync(x.F.Nurse, id, x.P1));
        await AckAsync(x, bySameDoctor ? x.F.DoctorB : x.F.DoctorC, a2);
        await AssertDoubtEverywhereAsync(x, resent, id, true);
        await AssertCreatedAsync(await CompleteAsync(x.F.Nurse, id, x.P1));
    }

    /// <summary>既読と確認・指示の順番は比べない（6.6b の5）。既読にした医師が、後から X に関わった時点で外れる。</summary>
    [Theory]
    [Trait("Req", "REQ-605-3")]
    [InlineData("reviews-the-resend")]
    [InlineData("instructs-on-the-resend")]
    public async Task LF22_a_confirmation_made_before_the_resend_arrived_counts_once_that_doctor_is_involved_in_the_resend(string involvement)
    {
        var x = await SdSetupAsync();
        var a = await ImportOneAsync(x, AccA, Row1(x, AccA));
        await ReviewCurrentOkAsync(x.F.DoctorB, a, x.P1);
        await UndoAsync(x, a, x.P1);
        await AckAsync(x, x.F.DoctorB, a);
        var resent = await ImportOneAsync(x, AccX, Row1(x, AccX), linked: false);
        await LinkByHandAsync(x, resent, x.P1, x.C.O1);

        Guid id;
        if (involvement == "reviews-the-resend")
        {
            id = await ReviewAndInstructAsync(x, x.F.DoctorB, resent);
        }
        else
        {
            id = await ReviewAndInstructAsync(x, x.F.DoctorC, resent); // 既読にした医師B は、まだ X に関わらない
            await AssertDoubtEverywhereAsync(x, resent, id, false);
            await AssertStoppedByDoubtAsync(x, a, () => CompleteAsync(x.F.Nurse, id, x.P1));
            await InstructOkAsync(x.F.DoctorB, resent, x.P1, x.F.KindGuide);
        }

        await AssertDoubtEverywhereAsync(x, resent, id, true);
        await AssertCreatedAsync(await CompleteAsync(x.F.Nurse, id, x.P1));
    }

    // ---------- LF-23 結び付け直し ----------

    [Fact]
    [Trait("Req", "REQ-605-3")]
    public async Task LF23_linking_the_undone_report_back_does_not_clear_the_doubt_until_the_doctor_confirms()
    {
        var x = await SdSetupAsync();
        var (a, resent, id) = await InstructedPairAsync(x);
        await UndoAsync(x, a, x.P1);
        await LinkByHandAsync(x, a, x.P1);
        await AssertDoubtEverywhereAsync(x, resent, id, false);
        await AssertOpenListAsync(x.F.Nurse, 1, id);
        await AssertStoppedByDoubtAsync(x, a, () => CompleteAsync(x.F.Nurse, id, x.P1));

        await AckAsync(x, x.F.DoctorB, a);
        await AssertDoubtEverywhereAsync(x, resent, id, null);
        await AssertCreatedAsync(await CompleteAsync(x.F.Nurse, id, x.P1));
    }

    [Fact]
    [Trait("Req", "REQ-605-3")]
    public async Task LF23_after_the_confirmation_linking_back_clears_the_mark_and_another_undo_of_the_same_report_brings_the_stop_back()
    {
        var x = await SdSetupAsync();
        var (a, resent, id) = await InstructedPairAsync(x);
        await UndoAsync(x, a, x.P1);
        await AckAsync(x, x.F.DoctorB, a);
        await AssertDoubtEverywhereAsync(x, resent, id, true);
        await LinkByHandAsync(x, a, x.P1);
        await AssertDoubtEverywhereAsync(x, resent, id, null); // 許した残る危険（15節）

        // 既読は取り消した結び付けごと。同じ報告の2回目の取消は、確かめていない
        await UndoAsync(x, a, x.P1);
        await AssertDoubtEverywhereAsync(x, resent, id, false);
        await AssertStoppedByDoubtAsync(x, a, () => CompleteAsync(x.F.Nurse, id, x.P1));
        await AckAsync(x, x.F.DoctorB, a, linkNo: 2);
        await AssertDoubtEverywhereAsync(x, resent, id, true);
    }

    [Theory]
    [Trait("Req", "REQ-605-3")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LF23_linking_the_undone_report_to_another_patient_keeps_the_mark_after_the_confirmation(bool relinkBeforeTheConfirmation)
    {
        var x = await SdSetupAsync();
        var (a, resent, id) = await InstructedPairAsync(x);
        await UndoAsync(x, a, x.P1);
        if (relinkBeforeTheConfirmation)
        {
            await LinkByHandAsync(x, a, x.P2);
            await AssertDoubtEverywhereAsync(x, resent, id, false);
            await AckAsync(x, x.F.DoctorB, a);
        }
        else
        {
            await AckAsync(x, x.F.DoctorB, a);
            await LinkByHandAsync(x, a, x.P2);
        }

        await AssertDoubtEverywhereAsync(x, resent, id, true);
        await AssertCreatedAsync(await CompleteAsync(x.F.Nurse, id, x.P1));
    }

    [Fact]
    [Trait("Req", "REQ-605-3")]
    public async Task LF23_another_matching_undo_after_the_confirmation_brings_the_doubt_and_the_stop_back()
    {
        var x = await SdSetupAsync();
        var second = await ImportOneAsync(x, "SPC-4102", Row1(x, "SPC-4102"));
        var (a, resent, id) = await InstructedPairAsync(x);
        await UndoAsync(x, a, x.P1);
        await AckAsync(x, x.F.DoctorB, a);
        await AssertDoubtEverywhereAsync(x, resent, id, true);

        await UndoAsync(x, second, x.P1);
        await AssertDoubtEverywhereAsync(x, resent, id, false);
        await AssertOpenListAsync(x.F.Nurse, 1, id);
        await AssertStoppedByDoubtAsync(x, second, () => CompleteAsync(x.F.Nurse, id, x.P1));
        await AckAsync(x, x.F.DoctorB, second);
        await AssertDoubtEverywhereAsync(x, resent, id, true);
    }

    // ---------- LF-24 伝えた後の疑いと、消える場合 ----------

    [Fact]
    [Trait("Req", "REQ-605-2")]
    public async Task LF24_an_undo_after_the_completion_brings_the_instruction_back_first_until_a_doctor_confirms()
    {
        var x = await SdSetupAsync();
        var calm = await ReviewAndInstructAsync(x, x.F.DoctorB, await ImportUnrelatedAsync(x));
        var (a, resent, id) = await InstructedPairAsync(x);
        await AssertCreatedAsync(await CompleteAsync(x.F.Nurse, id, x.P1));
        await AssertOpenListAsync(x.F.Nurse, 0, calm);

        await UndoAsync(x, a, x.P1);
        await AssertOpenListAsync(x.F.Nurse, 1, id, calm);
        await AssertDoubtEverywhereAsync(x, resent, id, false);
        Assert.Equal(StateCompleted, await StateOfAsync(x.F.Nurse, x.P1, id)); // 状態は対応済みのまま

        await AckAsync(x, x.F.DoctorB, a);
        await AssertOpenListAsync(x.F.Nurse, 0, calm);
        Assert.True(DoubtOf(RowOf(await ListOkAsync(x.F.Nurse, include: "closed"), id), "閉じた一覧"));
        await AssertDoubtEverywhereAsync(x, resent, id, true);
    }

    [Fact]
    [Trait("Req", "REQ-605-2")]
    [Trait("Req", "REQ-605-3")]
    public async Task LF24_marking_the_completion_as_a_mistake_reopens_it_with_the_doubt_and_the_stop()
    {
        var x = await SdSetupAsync();
        var (a, resent, id) = await InstructedPairAsync(x);
        var done = await RecordOkAsync(q => CompleteAsync(x.F.Nurse, id, x.P1, requestId: q));
        await UndoAsync(x, a, x.P1);
        await RecordOkAsync(q => RetractAsync(x.F.Nurse, id, x.P1, done, requestId: q));
        Assert.Equal(StatePending, await StateOfAsync(x.F.Nurse, x.P1, id));
        await AssertDoubtEverywhereAsync(x, resent, id, false);
        await AssertOpenListAsync(x.F.Nurse, 1, id);
        await AssertStoppedByDoubtAsync(x, a, () => CompleteAsync(x.F.Nurse, id, x.P1));
    }

    /// <summary>取り下げは、X が P1 の検体でないときの操作の代わりにならない（6.6b の5）：一覧にも知らせにも出ない。X の結び付けを取り消して初めて、伝えた事実が知らせに出る。</summary>
    [Fact]
    [Trait("Req", "REQ-605-2")]
    [Trait("Req", "REQ-602-5")]
    public async Task LF24_a_withdrawn_instruction_leaves_the_open_list_silently_and_only_undoing_the_resend_tells_that_the_patient_was_contacted()
    {
        var x = await SdSetupAsync();
        var (a, resent, id) = await InstructedPairAsync(x);
        await RecordOkAsync(q => AttemptAsync(x.F.Nurse, id, x.P1, "reached", 20, q));
        await UndoAsync(x, a, x.P1);
        await AssertOpenListAsync(x.F.Nurse, 1, id);
        await AssertCreatedAsync(await WithdrawAsync(x.F.DoctorB, id, x.P1));

        await AssertOpenListAsync(x.F.Nurse, 0);
        Assert.Empty(Items(await ListOkAsync(x.F.Nurse), "unlinkNotices"));
        await AssertDoubtEverywhereAsync(x, resent, id, false);

        await UndoAsync(x, resent, x.P1);
        var notice = Assert.Single(Items(await ListOkAsync(x.F.Nurse), "unlinkNotices"));
        Assert.Equal((id.ToString(), x.P1, true), ((string)notice["followUpId"]!, (string)notice["patientId"]!, (bool)notice["contactedPatient"]!));
        await AssertDoubtEverywhereAsync(x, resent, id, null, inLabResults: false);
    }

    [Fact]
    [Trait("Req", "REQ-605-2")]
    [Trait("Req", "REQ-602-5")]
    public async Task LF24_undoing_the_resend_itself_replaces_the_doubt_with_the_undo_notice()
    {
        var x = await SdSetupAsync();
        var (a, resent, id) = await InstructedPairAsync(x);
        await UndoAsync(x, a, x.P1);
        await AssertDoubtEverywhereAsync(x, resent, id, false);

        await UndoAsync(x, resent, x.P1);
        Assert.Equal(StateStopped, await StateOfAsync(x.F.Nurse, x.P1, id));
        Assert.Null(DoubtOf(await FollowUpDetailOkAsync(x.F.Nurse, x.P1, id), "詳細"));
        Assert.Null(DoubtOf(FollowUpIn(await PatientFollowUpsOkAsync(x.F.Clerk, x.P1), id), "患者ごとの読み"));
        var list = await ListOkAsync(x.F.Nurse);
        Assert.Empty(Items(list));
        Assert.Equal(0, DoubtCountOf(list));
        Assert.Equal(id.ToString(), (string)Assert.Single(Items(list, "unlinkNotices"))["followUpId"]!);
    }
}
