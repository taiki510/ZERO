using System.Net;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1145（リスクA、HZ-528）の受入試験：残った報告を既に確認した・対応を指示した医師に、取消の知らせを出し（LR-30）、読んだ医師だけが既読にできる（LR-31）。
/// 設計メモ 6.4.1 の「知らせの相手を広げる決まり」、lab-results-review.md 6.7・7.3・7.4・7.6。実装より先に qa が書いた。
/// PR #1166 の臨床安全 R8（A を確認した医師の知らせは X を取り消しても残る。消えるのは remaining-report の知らせだけ）を含む。
/// </summary>
public sealed class Issue1145ReviewerNoticeAcceptanceTests : Issue1145RemainingResendTestBase
{
    // ---------- LR-30 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1145")]
    [Trait("Req", "REQ-604-7")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR30_the_doctor_who_reviewed_only_the_remaining_report_is_told_until_acked_and_uninvolved_doctors_are_not()
    {
        var x = await RlSetupAsync();
        var (a, resent) = await PairAsync(x);
        await ReviewCurrentOkAsync(x.F.DoctorA, a, x.P1); // 医師A：取り消される報告だけを確認
        await ReviewCurrentOkAsync(x.F.DoctorB, resent, x.P1); // 医師B：残る報告だけを確認
        await InstructOkAsync(x.F.DoctorC, resent, x.P1, x.F.KindPhone); // 医師C：残る報告に対応を指示しただけ
        foreach (var doctor in new[] { x.F.DoctorA, x.F.DoctorB, x.F.DoctorC, x.F.DoctorD }) Assert.Empty(await NoticesAsync(doctor));
        await UndoAsync(x, a, x.P1);

        await AssertNoticeAsync(x, x.F.DoctorA, a, ByThisReport, nowLinked: false, resent);
        await AssertNoticeAsync(x, x.F.DoctorB, a, ByRemaining, nowLinked: false, resent);
        await AssertNoticeAsync(x, x.F.DoctorC, a, ByRemaining, nowLinked: false, resent);
        foreach (var (doctor, reviewedByMe) in new[] { (x.F.DoctorA, false), (x.F.DoctorB, true), (x.F.DoctorC, false) })
        {
            var notice = await NoticeAsync(doctor, a);
            Assert.Equal((1, x.D, UnlinkReason), ((int)notice["linkNo"]!, (string)notice["collectedOn"]!, (string)notice["unlinkReason"]!));
            var row = Assert.Single(ArrayOf(notice, "remaining"));
            AssertFields(RemainingFields, row, "remaining");
            Assert.Equal((AccX, "架空検査センター", x.D, 1), ((string)row["accessionNo"]!, (string)row["sourceName"]!, (string)row["collectedOn"]!, (int)row["linkNo"]!));
            Assert.Equal((true, true, "auto", Reviewed), ((bool)row["sameCollectedOn"]!, (bool)row["sameOrder"]!, (string)row["method"]!, (string)row["reviewState"]!));
            Assert.Equal(reviewedByMe, (bool)row["reviewedByMe"]!);
        }

        // どちらにも関わらない医師には出ず、既読にもできない（何も書かない）
        Assert.Empty(await NoticesAsync(x.F.DoctorD));
        await AssertProblemAsync(await UnlinkAckAsync(x.F.DoctorD, a, 1, x.P1), HttpStatusCode.Forbidden, "not-reviewer");
        Assert.Equal(0, await AckRowsAsync(x));

        // 既読で、読んだ医師の知らせだけが消える
        AssertSuccess(await UnlinkAckAsync(x.F.DoctorB, a, 1, x.P1));
        Assert.Empty(await NoticesAsync(x.F.DoctorB));
        await AssertNoticeAsync(x, x.F.DoctorA, a, ByThisReport, nowLinked: false, resent);
        await AssertNoticeAsync(x, x.F.DoctorC, a, ByRemaining, nowLinked: false, resent);
        AssertSuccess(await UnlinkAckAsync(x.F.DoctorC, a, 1, x.P1));
        AssertSuccess(await UnlinkAckAsync(x.F.DoctorA, a, 1, x.P1));
        Assert.Empty(await NoticesAsync(x.F.DoctorC));
        Assert.Empty(await NoticesAsync(x.F.DoctorA));
        Assert.Equal(3, await AckRowsAsync(x));
    }

    /// <summary>両方を確認した医師は this-report。知らせを出しても、前の患者の閲覧の記録は今までどおり残る。</summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1145")]
    [Trait("Req", "REQ-604-7")]
    [Trait("Req", "REQ-702")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR30_the_doctor_who_reviewed_both_is_told_as_this_report_and_reading_the_notice_records_the_view()
    {
        var x = await RlSetupAsync();
        var (a, resent) = await PairAsync(x);
        await ReviewCurrentOkAsync(x.F.DoctorB, a, x.P1);
        await ReviewCurrentOkAsync(x.F.DoctorB, resent, x.P1);
        await UndoAsync(x, a, x.P1);
        var notice = await NoticeAsync(x.F.DoctorB, a);
        Assert.Equal(ByThisReport, (string)notice["basis"]!);
        Assert.True((bool)Assert.Single(ArrayOf(notice, "remaining"))["reviewedByMe"]!);

        // 残った報告だけに関わる医師の読みでも、出た患者の閲覧の記録が1件残る
        await InstructOkAsync(x.F.DoctorC, resent, x.P1, x.F.KindPhone);
        var views = await CountAuditAsync(x.S.Tenant, "patient.viewed", x.P1, "succeeded");
        Assert.Single(Items(await PendingOkAsync(x.F.DoctorC), "unlinkNotices"));
        Assert.Equal(views + 1, await CountAuditAsync(x.S.Tenant, "patient.viewed", x.P1, "succeeded"));
    }

    /// <summary>確認の時刻でも、結び付けの時刻でも絞らない：取消を知らないまま後から確認した医師と、取消の後に理由つきで手で結び付けた報告を確認した医師にも出す。</summary>
    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1145")]
    [Trait("Req", "REQ-604-7")]
    [Trait("Hazard", "HZ-528")]
    [InlineData("reviewed-after-the-undo")]
    [InlineData("linked-by-hand-after-the-undo")]
    public async Task LR30_a_review_made_after_the_undo_still_brings_the_notice(string scene)
    {
        var x = await RlSetupAsync();
        var a = await ImportOneAsync(x, AccA, Row1(x, AccA));
        string resent;
        if (scene == "reviewed-after-the-undo")
        {
            resent = await ImportOneAsync(x, AccX, Row1(x, AccX));
            await UndoAsync(x, a, x.P1);
        }
        else
        {
            await UndoAsync(x, a, x.P1);
            resent = await ImportOneAsync(x, AccX, Row1(x, AccX), linked: false);
            await LinkByHandAsync(x, resent, x.P1, x.C.O1);
        }

        Assert.Empty(await NoticesAsync(x.F.DoctorB));
        await ReviewCurrentOkAsync(x.F.DoctorB, resent, x.P1);
        await AssertNoticeAsync(x, x.F.DoctorB, a, ByRemaining, nowLinked: false, resent);
    }

    /// <summary>既読にする前に A が結び付け直されても、知らせは消えない（PR #1166 の S1）。同じ患者に戻ったときだけ nowLinkedToThisPatient が真。</summary>
    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1145")]
    [Trait("Req", "REQ-604-7")]
    [Trait("Hazard", "HZ-528")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LR30_relinking_the_undone_report_before_the_ack_does_not_take_the_notice_away(bool samePatient)
    {
        var x = await RlSetupAsync();
        var (a, resent) = await PairAsync(x);
        await ReviewCurrentOkAsync(x.F.DoctorA, a, x.P1);
        await ReviewCurrentOkAsync(x.F.DoctorB, resent, x.P1);
        await UndoAsync(x, a, x.P1);
        await AssertNoticeAsync(x, x.F.DoctorB, a, ByRemaining, nowLinked: false, resent);

        await LinkByHandAsync(x, a, samePatient ? x.P1 : x.P2);
        await AssertNoticeAsync(x, x.F.DoctorB, a, ByRemaining, nowLinked: samePatient, resent); // 件数も同じ（NoticesAsync が照らす）
        await AssertNoticeAsync(x, x.F.DoctorA, a, ByThisReport, nowLinked: samePatient, resent);

        foreach (var doctor in new[] { x.F.DoctorB, x.F.DoctorA })
        {
            AssertSuccess(await UnlinkAckAsync(doctor, a, 1, x.P1));
            Assert.Empty(await NoticesAsync(doctor));
        }
    }

    /// <summary>
    /// X を取り消すと、X だけに関わる医師（remaining-report）からは A の知らせが消え、X の取消の知らせに替わる。
    /// A を確認した医師（this-report）の A の知らせは残り、残りの並びが空になる（PR #1166 の R8）。
    /// </summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1145")]
    [Trait("Req", "REQ-604-7")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR30_undoing_the_remaining_report_replaces_the_notice_for_its_reviewer_but_the_reviewer_of_the_first_keeps_theirs_with_nothing_remaining()
    {
        var x = await RlSetupAsync();
        var (a, resent) = await PairAsync(x);
        await ReviewCurrentOkAsync(x.F.DoctorA, a, x.P1);
        await ReviewCurrentOkAsync(x.F.DoctorB, resent, x.P1);
        await UndoAsync(x, a, x.P1);
        await UndoAsync(x, resent, x.P1);

        await AssertNoNoticeAsync(x.F.DoctorB, a);
        await AssertNoticeAsync(x, x.F.DoctorB, resent, ByThisReport, nowLinked: false);
        await AssertNoticeAsync(x, x.F.DoctorA, a, ByThisReport, nowLinked: false);
        await AssertNoNoticeAsync(x.F.DoctorA, resent);
    }

    // ---------- LR-31 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1145")]
    [Trait("Req", "REQ-604-7")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR31_the_reviewer_of_the_remaining_report_can_still_ack_when_it_was_undone_after_reading_the_notice()
    {
        var x = await RlSetupAsync();
        var (a, resent) = await PairAsync(x);
        await ReviewCurrentOkAsync(x.F.DoctorB, resent, x.P1);
        await InstructOkAsync(x.F.DoctorC, resent, x.P1, x.F.KindPhone);
        await UndoAsync(x, a, x.P1);
        Assert.Single(await NoticesAsync(x.F.DoctorB)); // 知らせを読んだ
        await UndoAsync(x, resent, x.P1);
        AssertSuccess(await UnlinkAckAsync(x.F.DoctorB, a, 1, x.P1));
        AssertSuccess(await UnlinkAckAsync(x.F.DoctorC, a, 1, x.P1));
        Assert.Equal(2, await AckRowsAsync(x));
        // 緩い条件でも、どちらにも関わらない医師は通さない
        await AssertProblemAsync(await UnlinkAckAsync(x.F.DoctorD, a, 1, x.P1), HttpStatusCode.Forbidden, "not-reviewer");
        Assert.Equal(2, await AckRowsAsync(x));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1145")]
    [Trait("Req", "REQ-604-7")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR31_an_ack_naming_the_other_patient_or_reusing_a_request_writes_nothing_and_sending_twice_writes_one_row()
    {
        var x = await RlSetupAsync();
        var (a, resent) = await PairAsync(x);
        // 別の日・別の指示の、もう1組
        var a2 = await ImportOneAsync(x, "SPC-5505", Row1(x, "SPC-5505", orderRef: x.O1b, day: 2));
        var resent2 = await ImportOneAsync(x, "SPC-6606", Row1(x, "SPC-6606", orderRef: x.O1b, day: 2));
        foreach (var report in new[] { resent, resent2 }) await ReviewCurrentOkAsync(x.F.DoctorB, report, x.P1);
        foreach (var report in new[] { a, a2 }) await UndoAsync(x, report, x.P1);
        Assert.Equal(2, (await NoticesAsync(x.F.DoctorB)).Length);

        // 別の患者を名乗る：409、拒否の記録、書かない
        var denied = await DeniedCountAsync(x.S.Tenant);
        await AssertProblemAsync(await UnlinkAckAsync(x.F.DoctorB, a, 1, x.P2), HttpStatusCode.Conflict, "lab-result-context-mismatch");
        Assert.True(await DeniedCountAsync(x.S.Tenant) > denied);
        Assert.Equal(0, await AckRowsAsync(x));
        Assert.Equal(2, (await NoticesAsync(x.F.DoctorB)).Length);
        // 確認していない職種（看護師）は既読にできない
        Assert.Equal(HttpStatusCode.Forbidden, (await UnlinkAckAsync(x.F.Nurse, a, 1, x.P1)).StatusCode);
        Assert.Equal(0, await AckRowsAsync(x));

        // 二度押し（同時）と、後からの送り直し：行は1つ
        var request = Guid.NewGuid();
        var both = await Task.WhenAll(UnlinkAckAsync(x.F.DoctorB, a, 1, x.P1, request), UnlinkAckAsync(x.F.DoctorB, a, 1, x.P1, request));
        Assert.All(both, AssertSuccess);
        Assert.Equal(HttpStatusCode.OK, (await UnlinkAckAsync(x.F.DoctorB, a, 1, x.P1, request)).StatusCode);
        Assert.Equal(1, await AckRowsAsync(x));

        // 同じ requestId で別の取消を既読にする：409、書かず、その知らせは残る
        await AssertProblemAsync(await UnlinkAckAsync(x.F.DoctorB, a2, 1, x.P1, request), HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal(1, await AckRowsAsync(x));
        await AssertNoNoticeAsync(x.F.DoctorB, a);
        await AssertNoticeAsync(x, x.F.DoctorB, a2, ByRemaining, nowLinked: false, resent2);
    }
}
