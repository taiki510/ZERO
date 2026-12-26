using System.Net;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 結び付けの取消で疑いが出た検査結果を引用した記録の版は、医師が今の結び付けで確認するまで刷れない（#550 の D。docs/specs/documents.md 7.4.2、23.2 の R1・R3〜R7・R10・R14〜R16・R18）。実装より先に qa が書いた。
/// 刷る医師 C は、P1 のどの報告にも確認も対応の指示もしていない。止まったときは、どれも印刷の行と「刷った」監査が増えず、紙を返さない（<see cref="Issue550RecordPrintBase.StopsAsync"/>）。
/// 確かめていないこと：同じ指示・違う採取日で「同じ検体かもしれない」に当たる場合（当たるかは既にある LabResultMatching.SameSpecimen が決め、その試験は Issue1133・Issue1145 にある。ここでは同じ採取日だけ）。
/// </summary>
[Trait("Issue", "550")]
[Trait("Status", "Pending")]
[Trait("Req", "REQ-324")]
public sealed class Issue550RecordPrintSuspicionTests : Issue550RecordPrintBase
{
    /// <summary>止まらず、紙に状態の段がなく、刷ったときの結び付けがちょうど残る。</summary>
    private async Task PrintsWithoutStateAsync(Browser doctor, Rv version, params (string Report, int LinkNo)[] links)
    {
        var printed = await RecordPrintOkAsync(doctor, version);
        Assert.Empty(StatesOf(printed));
        var expected = new List<(string, string)>();
        foreach (var (report, no) in links) expected.Add((report, await LinkIdAsync(report, no)));
        Assert.Equal(expected.OrderBy(x => x.Item1, StringComparer.Ordinal), (await PrintedLinksAsync(printed)).OrderBy(x => x.Report, StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Hazard", "HZ-541")]
    public async Task R1_HZ541_a_result_nobody_reviewed_is_printed_when_no_link_was_ever_removed()
    {
        var w = await WorldAsync();
        var (c, _) = await AnotherDoctorAsync(w, 71);
        var a = await LabAsync(w.Q, "R1-A");
        var version = await QuotedAsync(w, w.Doctor, await ValueAsync(a));

        Assert.Equal(("current", false), await QuoteStateAsync(c, version, await ValueAsync(a)));
        await PrintsWithoutStateAsync(c, version, (a, 1));
    }

    /// <summary>R3（前の結び付けは確認されていた）と R4（前の結び付けは誰も確認していない）。前の確認の有無で変わらない。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Hazard", "HZ-528")]
    [Trait("Hazard", "HZ-596")]
    public async Task R3_R4_HZ528_after_the_same_report_was_linked_again_the_print_waits_for_a_review_of_the_present_link(bool reviewedBefore)
    {
        var w = await WorldAsync();
        var (c, _) = await AnotherDoctorAsync(w, 71);
        var a = await LabAsync(w.Q, "R3-A");
        var value = await ValueAsync(a);
        var version = await QuotedAsync(w, w.Doctor, value);
        if (reviewedBefore) await ReviewCurrentOkAsync(w.Doctor, a, w.P1);
        await RelinkUnreviewedAsync(w, a, acknowledge: reviewedBefore);

        var quotation = await QuotationIdAsync(version, value);
        await StopsUnreviewedAsync(w, c, version, value);
        await StopsAsync(w, Unreviewed, () => RecordPrintRawAsync(c, version, unlinked: [quotation]), [quotation]); // 確かめの一覧では通せない
        await StopsUnreviewedAsync(w, w.Doctor, version, value); // 書いた医師・前に確認した医師でも同じ
        Assert.Equal("current", (await QuoteStateAsync(c, version, value)).State); // 版を読んでも印はない

        await ReviewCurrentOkAsync(w.DoctorB, a, w.P1);
        await PrintsWithoutStateAsync(c, version, (a, 2));
    }

    /// <summary>R5 と、送り直しの側の同じ形（PR #1237 の申し送り4）：取り消されたのは P1' への結び付けだけ。P1 への結び付けは一度も取り消していないので、疑いにしない。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Hazard", "HZ-541")]
    public async Task R5_HZ541_a_link_to_another_patient_that_was_removed_is_no_suspicion_for_this_patient(bool theSameReport)
    {
        var w = await WorldAsync();
        var (c, _) = await AnotherDoctorAsync(w, 71);
        // A を先に P1' に結び付けて取り消す（結果の生年月日は P1 のものなので、理由が要る）
        await ImportOkAsync(w.Clerk, Batch(TwoItems(w.Q.C, "R5-A", 1, collected: Yesterday(w.Q.C), reported: Yesterday(w.Q.C), viaOrder: false)));
        var a = await ReportIdAsync(w.Q.C, "R5-A");
        AssertSuccess(await LinkSeeingUnlinksAsync(w.Clerk, a, w.P2, await DemographicsVersionOfAsync(w.Clerk, w.P2), reviewer: w.Q.C.S.PhysicianStaff.StaffId, reason: "架空の理由：受付の控えと合った"));
        var x = theSameReport ? a : await LabAsync(w.Q, "R5-X");
        await UnlinkOkAsync(w.Q, a, w.P2);
        if (theSameReport) await LinkAgainAsync(w, a, 2);
        var value = await ValueAsync(x);
        var version = await QuotedAsync(w, w.Doctor, value);

        Assert.Equal(("current", false), await QuoteStateAsync(c, version, value));
        await PrintsWithoutStateAsync(c, version, (x, theSameReport ? 2 : 1));
    }

    [Fact]
    [Trait("Hazard", "HZ-528")]
    public async Task R6_a_review_of_the_present_link_is_enough_for_the_old_value_but_the_corrected_value_needs_another_review()
    {
        var w = await WorldAsync();
        var (c, _) = await AnotherDoctorAsync(w, 71);
        var a = await LabAsync(w.Q, "R6-A", hba1c: "7.45");
        var old = await QuotedAsync(w, w.Doctor, await ValueAsync(a));
        await RelinkUnreviewedAsync(w, a, acknowledge: false);
        await ReviewCurrentOkAsync(w.DoctorB, a, w.P1);
        await CorrectLabAsync(w.Q, "R6-A", hba1c: "8.10");
        var corrected = await ValueAsync(a, version: 2);
        var now = await QuotedAsync(w, w.Doctor, corrected);

        Assert.Equal(SourceCorrected, StateAfter(await RecordPrintOkAsync(c, old), "7.45 %"));
        await StopsUnreviewedAsync(w, c, now, corrected);

        await ReviewCurrentOkAsync(w.DoctorB, a, w.P1);
        await PrintsWithoutStateAsync(c, now, (a, 2));
    }

    [Fact]
    [Trait("Hazard", "HZ-528")]
    [Trait("Hazard", "HZ-596")]
    public async Task R7_HZ528_a_value_corrected_before_anyone_reviewed_the_present_link_also_waits_for_the_review()
    {
        var w = await WorldAsync();
        var (c, _) = await AnotherDoctorAsync(w, 71);
        var a = await LabAsync(w.Q, "R7-A", hba1c: "7.45");
        var value = await ValueAsync(a);
        var version = await QuotedAsync(w, w.Doctor, value);
        await RelinkUnreviewedAsync(w, a, acknowledge: false);
        await CorrectLabAsync(w.Q, "R7-A", hba1c: "8.10");
        Assert.Equal("superseded", (await QuoteStateAsync(c, version, value)).State);

        await StopsUnreviewedAsync(w, c, version, value);

        await ReviewCurrentOkAsync(w.DoctorB, a, w.P1);
        var printed = await RecordPrintOkAsync(c, version);
        Assert.Equal([SourceCorrected], StatesOf(printed));
        Assert.Equal(SourceCorrected, StateAfter(printed, "7.45 %"));
    }

    [Fact]
    [Trait("Hazard", "HZ-528")]
    [Trait("Hazard", "HZ-596")]
    public async Task R10_HZ528_every_quoted_report_needs_its_own_review_and_the_answer_names_only_the_ones_that_remain()
    {
        var w = await WorldAsync();
        var (c, _) = await AnotherDoctorAsync(w, 71);
        var (one, two) = (await LabAsync(w.Q, "R10-A"), await LabAsync(w.Q, "R10-B", hba1c: "6.91"));
        var (first, firstFpg, second) = (await ValueAsync(one), await ValueAsync(one, "FPG"), await ValueAsync(two));
        var version = await QuotedAsync(w, w.Doctor, first, firstFpg, second);
        foreach (var report in new[] { one, two }) await UnlinkOkAsync(w.Q, report, w.P1);
        foreach (var report in new[] { one, two }) await LinkAgainAsync(w, report, 2);

        await StopsUnreviewedAsync(w, c, version, first, firstFpg, second); // 同じ報告の2項目は、引用ごとに名指しする
        await ReviewCurrentOkAsync(w.DoctorB, two, w.P1);
        await StopsUnreviewedAsync(w, c, version, first, firstFpg);

        await ReviewCurrentOkAsync(w.DoctorB, one, w.P1);
        await PrintsWithoutStateAsync(c, version, (one, 2), (two, 2));
    }

    [Fact]
    [Trait("Hazard", "HZ-528")]
    [Trait("Hazard", "HZ-596")]
    public async Task R14_HZ528_after_a_report_of_the_same_specimen_was_unlinked_the_resend_that_remains_waits_for_a_review()
    {
        var w = await WorldAsync();
        var (c, _) = await AnotherDoctorAsync(w, 71);
        var (a, x) = (await LabAsync(w.Q, "R14-A"), await LabAsync(w.Q, "R14-X"));
        var value = await ValueAsync(x);
        var version = await QuotedAsync(w, w.Doctor, value);
        await UnlinkOkAsync(w.Q, a, w.P1);

        await StopsUnreviewedAsync(w, c, version, value);
        Assert.Equal(("current", true), await QuoteStateAsync(c, version, value));
        await LinkAgainAsync(w, a, 2); // A を結び付け直しただけでは、疑いは解けない
        await StopsUnreviewedAsync(w, c, version, value);
        Assert.Equal(("current", true), await QuoteStateAsync(c, version, value));

        await ReviewCurrentOkAsync(w.DoctorB, x, w.P1);
        await PrintsWithoutStateAsync(c, version, (x, 1));
        Assert.Equal(("current", true), await QuoteStateAsync(c, version, value)); // 確認しても、取消があった事実は窓に出る

        // 取消の後に刷ったのに、C にも A の取消の知らせが出る（紙が外に出ていることを知らせる）
        var notice = await NoticeOkAsync(c, a);
        AssertOnlyPrinted(notice);
        Assert.Equal([("referral", w.Today, (string?)w.Today)], CopiesOf(VersionRowOf(RemainingOf(notice, x), version)));
    }

    [Fact]
    [Trait("Hazard", "HZ-528")]
    public async Task R15_a_resend_that_was_already_reviewed_is_printed_and_the_reading_before_the_print_says_that_a_link_was_removed()
    {
        var w = await WorldAsync();
        var (c, _) = await AnotherDoctorAsync(w, 71);
        var (a, x) = (await LabAsync(w.Q, "R15-A"), await LabAsync(w.Q, "R15-X"));
        var value = await ValueAsync(x);
        var version = await QuotedAsync(w, w.Doctor, value);
        await ReviewCurrentOkAsync(w.DoctorB, x, w.P1);
        Assert.Equal(("current", false), await QuoteStateAsync(c, version, value));
        await UnlinkOkAsync(w.Q, a, w.P1);

        Assert.Equal(("current", true), await QuoteStateAsync(c, version, value));
        await PrintsWithoutStateAsync(c, version, (x, 1));
    }

    [Fact]
    [Trait("Hazard", "HZ-528")]
    [Trait("Hazard", "HZ-589")]
    [Trait("Hazard", "HZ-596")]
    public async Task R16_HZ528_when_both_are_quoted_the_resend_needs_a_review_first_and_then_the_unlinked_value_needs_the_acknowledgement()
    {
        var w = await WorldAsync();
        var (c, _) = await AnotherDoctorAsync(w, 71);
        var (a, x) = (await LabAsync(w.Q, "R16-A", hba1c: "7.45"), await LabAsync(w.Q, "R16-X", hba1c: "6.91"));
        var (valueA, valueX) = (await ValueAsync(a), await ValueAsync(x));
        var version = await QuotedAsync(w, w.Doctor, valueA, valueX);
        var quotationA = await QuotationIdAsync(version, valueA);
        await UnlinkOkAsync(w.Q, a, w.P1);

        await StopsUnreviewedAsync(w, c, version, valueX);
        await StopsAsync(w, Unreviewed, () => RecordPrintRawAsync(c, version, unlinked: [quotationA]), [await QuotationIdAsync(version, valueX)]); // A を確かめていても、先に X で止まる
        await ReviewCurrentOkAsync(w.DoctorB, x, w.P1);
        await StopsAsync(w, CopyUnlinked, () => RecordPrintRawAsync(c, version));

        var printed = await RecordPrintOkAsync(c, version, unlinked: [quotationA]);
        Assert.Equal([AnotherPatient], StatesOf(printed));
        Assert.Equal(AnotherPatient, StateAfter(printed, "7.45 %"));
        Assert.Equal(LinkRows((x, await LiveLinkIdAsync(x))), await PrintedLinksAsync(printed));
    }

    [Fact]
    [Trait("Hazard", "HZ-541")]
    public async Task R18_HZ541_a_report_of_a_different_specimen_is_not_stopped_by_the_unlink_and_its_print_raises_no_notice()
    {
        var w = await WorldAsync();
        var (c, _) = await AnotherDoctorAsync(w, 71);
        var a = await LabAsync(w.Q, "R18-A");
        var y = await OtherSpecimenAsync(w, "R18-Y");
        var value = await ValueAsync(y);
        var version = await QuotedAsync(w, w.Doctor, value);
        await UnlinkOkAsync(w.Q, a, w.P1);

        Assert.Equal(("current", false), await QuoteStateAsync(c, version, value));
        await PrintsWithoutStateAsync(c, version, (y, 1));
        await AssertNotConcernedAsync(w, c, a);
    }
}
