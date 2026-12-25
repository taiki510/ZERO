using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 同じ患者へ結び付け直した報告を、誰も確認しないうちにもう一度取り消したときの、取消の知らせの相手（#1199、リスクA、HZ-589・HZ-528）の受入試験。実装より先に qa が、実装者とは独立に書いた。
/// 決まりの場所：docs/specs/documents.md 14節の4（相手に「同じ報告の、同じ患者への前の結び付けで確認・指示した医師」を足す）、lab-results-import.md 6.4.1「知らせの相手を広げる決まり」、
/// lab-results-review.md 6.7・7.6、lab-result-followups.md 6.6b。文書の版が載ること、書き出しの照らし、順番を入れ替えた確かめは、それぞれ
/// Issue1199RepeatedUnlinkNoticeDocumentTests・Issue1199RepeatedUnlinkNoticeExportTests・Issue1145RemainingResendOrderTests の LR33 にある。
///
/// 決まりの文から読み取った点（違えば、設計メモかこのファイルのどちらかを直す）：
/// R1 前の結び付けだけに関わった医師の知らせの basis は this-report（6.4.1 の API の4「A を確認したか A に対応を指示した」。A は報告）。
/// R2 「前の」は、取り消した結び付けより番号が小さいもの。後の結び付けを確認した医師に、それより前の取消の知らせは出さない（今と同じ）。
/// R3 「同じ検体かもしれない別の報告の側」（受入条件3）は、残っている報告 X の、同じ患者への前の結び付けで確認・指示した医師にも、A の取消の知らせを出すこと。
/// R4 相手を広げても、対応の止めを外せる医師（concernsMe）は広げない（LF-28 のまま）。
/// 決めていない点（照らさない）：前の結び付けだけに関わった医師の知らせの followUps[] の中身。reviewedByMe・concernsMe・reviewedAt は、今の（取り消した）結び付けだけの値（【PMの判断】と実装の PR）。
/// </summary>
[Trait("Issue", "1199")]
[Trait("Hazard", "HZ-528")]
public sealed class Issue1199RepeatedUnlinkNoticeAcceptanceTests : Issue1169SpecimenDoubtTestBase
{
    private const string SecondReason = "架空：やはり別の患者の検体だった";

    /// <summary>その報告の取消の知らせを、結び付けの番号ごとに返す（同じ取消が2行出れば落ちる）。件数が一覧と同じことも照らす。</summary>
    private static async Task<Dictionary<int, JsonNode>> NoticesOfAsync(Browser doctor, string reportId) =>
        (await NoticesAsync(doctor)).Where(n => (string)n["reportId"]! == reportId).ToDictionary(n => (int)n["linkNo"]!);

    /// <summary>その報告について、この医師に出ている取消の知らせの、結び付けの番号（小さい順）。</summary>
    private static async Task AssertNumbersAsync(Browser doctor, string reportId, params int[] expected)
    {
        var actual = (await NoticesOfAsync(doctor, reportId)).Keys.Order().ToArray();
        Assert.Equal(expected, actual);
    }

    /// <summary>「確認した」か「（別の医師が確認した後に）対応を指示しただけ」のどちらかで、医師C を今の結び付けに関わらせる。</summary>
    private async Task InvolveDoctorCAsync(RlCtx x, string reportId, string by)
    {
        await ReviewCurrentOkAsync(by == "reviewed" ? x.F.DoctorC : x.F.DoctorB, reportId, x.P1);
        if (by == "instructed") await InstructOkAsync(x.F.DoctorC, reportId, x.P1, x.F.KindPhone);
    }

    /// <summary>医師B が結び付け1を確認 → 取消（医師B は既読）→ P1 へ結び付け直し → 誰も確認しないうちに、もう一度取消。</summary>
    private async Task<string> UndoneTwiceAsync(RlCtx x)
    {
        var a = await ImportOneAsync(x, AccA, Row1(x, AccA));
        await ReviewCurrentOkAsync(x.F.DoctorB, a, x.P1);
        await UndoAsync(x, a, x.P1);
        await AckAsync(x, x.F.DoctorB, a);
        await LinkByHandAsync(x, a, x.P1);
        await UndoAsync(x, a, x.P1, SecondReason);
        return a;
    }

    // ---------- 受入条件1：2回目の取消の知らせ ----------

    /// <summary>チケットの順。1回目の知らせを、結び付け直す前に読んでも、結び付け直した後（「今は結び付け直されている」の印つき）に読んでも、2回目の取消が届く。</summary>
    [Theory]
    [Trait("Req", "REQ-604-7")]
    [Trait("Hazard", "HZ-589")]
    [InlineData("reviewed", true)]
    [InlineData("reviewed", false)]
    [InlineData("instructed", true)]
    [InlineData("instructed", false)]
    public async Task The_second_undo_before_anyone_reviews_reaches_the_doctor_who_reviewed_or_instructed_under_the_first_link(string involvement, bool readBeforeRelinking)
    {
        var x = await SdSetupAsync();
        var a = await ImportOneAsync(x, AccA, Row1(x, AccA));
        await InvolveDoctorCAsync(x, a, involvement);
        await UndoAsync(x, a, x.P1);
        if (readBeforeRelinking) await AckAsync(x, x.F.DoctorC, a);
        await LinkByHandAsync(x, a, x.P1);
        if (!readBeforeRelinking)
        {
            Assert.True(FlagOf((await NoticesOfAsync(x.F.DoctorC, a))[1], "nowLinkedToThisPatient"));
            await AckAsync(x, x.F.DoctorC, a);
        }

        Assert.Empty(await NoticesAsync(x.F.DoctorC)); // 結び付け直しただけでは、知らせは増えない
        await UndoAsync(x, a, x.P1, SecondReason);

        var notice = Assert.Single(await NoticesOfAsync(x.F.DoctorC, a));
        Assert.Equal(2, notice.Key);
        Assert.Equal((x.P1, x.C.N1, "架空　太郎"), ((string)notice.Value["patientId"]!, (string)notice.Value["patientNumber"]!, (string)notice.Value["name"]!)); // 前の患者 P1 の組
        Assert.Equal((SecondReason, x.D, ByThisReport, false), ((string)notice.Value["unlinkReason"]!, (string)notice.Value["collectedOn"]!, (string)notice.Value["basis"]!,
            FlagOf(notice.Value, "nowLinkedToThisPatient")));
        Assert.Empty(ArrayOf(notice.Value, "remaining"));
        Assert.Null(notice.Value["reviewedAt"]); // 取り消した結び付け2では確認していない（画面が「確認済みにした結果です」と書かない）
        foreach (var uninvolved in new[] { x.F.DoctorA, x.F.DoctorD }) Assert.Empty(await NoticesAsync(uninvolved)); // どの結び付けにも関わらない医師
    }

    /// <summary>1回目の知らせを読んでいなければ、2つの取消が別々に出て、片方を既読にしてももう片方は残る。</summary>
    [Theory]
    [Trait("Req", "REQ-604-7")]
    [Trait("Hazard", "HZ-589")]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Two_unread_undos_of_the_same_report_are_told_separately_and_reading_one_leaves_the_other(int readFirst)
    {
        var x = await SdSetupAsync();
        var a = await ImportOneAsync(x, AccA, Row1(x, AccA));
        await ReviewCurrentOkAsync(x.F.DoctorB, a, x.P1);
        await UndoAsync(x, a, x.P1);
        await LinkByHandAsync(x, a, x.P1);
        await UndoAsync(x, a, x.P1, SecondReason);

        var notices = await NoticesOfAsync(x.F.DoctorB, a);
        Assert.Equal([1, 2], notices.Keys.Order());
        Assert.Equal((UnlinkReason, SecondReason), ((string)notices[1]["unlinkReason"]!, (string)notices[2]["unlinkReason"]!));
        await AckAsync(x, x.F.DoctorB, a, readFirst);
        await AssertNumbersAsync(x.F.DoctorB, a, 3 - readFirst);
        await AckAsync(x, x.F.DoctorB, a, 3 - readFirst);
        Assert.Empty(await NoticesAsync(x.F.DoctorB));
    }

    /// <summary>直前の結び付けだけでなく、もっと前の結び付けに関わった医師にも、3回目の取消が届く。</summary>
    [Fact]
    [Trait("Req", "REQ-604-7")]
    [Trait("Hazard", "HZ-589")]
    public async Task The_third_undo_reaches_the_reviewers_of_every_earlier_link_to_the_same_patient()
    {
        var x = await SdSetupAsync();
        var a = await ImportOneAsync(x, AccA, Row1(x, AccA));
        await ReviewCurrentOkAsync(x.F.DoctorB, a, x.P1);
        await UndoAsync(x, a, x.P1);
        await LinkByHandAsync(x, a, x.P1);
        await ReviewCurrentOkAsync(x.F.DoctorC, a, x.P1);
        await UndoAsync(x, a, x.P1);
        await AssertNumbersAsync(x.F.DoctorB, a, 1, 2); // 別の医師が結び付け2を確認していても、結び付け1の医師に届く
        await AssertNumbersAsync(x.F.DoctorC, a, 2); // 結び付け1の取消は、後から確認した医師には出さない（R2）
        await LinkByHandAsync(x, a, x.P1);
        await UndoAsync(x, a, x.P1, SecondReason);

        await AssertNumbersAsync(x.F.DoctorB, a, 1, 2, 3);
        await AssertNumbersAsync(x.F.DoctorC, a, 2, 3);
        Assert.Empty(await NoticesAsync(x.F.DoctorD));
    }

    /// <summary>両方の結び付けを同じ医師が確認しても、取消1つに知らせは1つ。今の作りでも通る守り。</summary>
    [Fact]
    [Trait("Req", "REQ-604-7")]
    public async Task A_doctor_who_reviewed_both_links_gets_one_notice_for_each_undo()
    {
        var x = await SdSetupAsync();
        var a = await ImportOneAsync(x, AccA, Row1(x, AccA));
        for (var no = 1; no <= 2; no++)
        {
            await ReviewCurrentOkAsync(x.F.DoctorB, a, x.P1);
            await UndoAsync(x, a, x.P1);
            if (no == 1) await LinkByHandAsync(x, a, x.P1);
        }

        await AssertNumbersAsync(x.F.DoctorB, a, 1, 2);
        Assert.Equal(2, (await NoticesAsync(x.F.DoctorB)).Length);
    }

    // ---------- 受入条件2：広げない相手 ----------

    /// <summary>間に別の患者への結び付けがあっても、患者ごとに分ける：P1 の取消は P1 で確認した医師だけ、P1' の取消は P1' で確認した医師だけ。</summary>
    [Fact]
    [Trait("Req", "REQ-604-7")]
    [Trait("Hazard", "HZ-589")]
    [Trait("Hazard", "HZ-010")]
    public async Task With_a_link_to_another_patient_between_each_undo_reaches_only_the_doctors_of_that_patients_links()
    {
        var x = await SdSetupAsync();
        var a = await ImportOneAsync(x, AccA, Row1(x, AccA));
        await ReviewCurrentOkAsync(x.F.DoctorB, a, x.P1); // 結び付け1：P1、医師B
        await UndoAsync(x, a, x.P1);
        await LinkByHandAsync(x, a, x.P2);
        await ReviewCurrentOkAsync(x.F.DoctorC, a, x.P2); // 結び付け2：P1'、医師C
        await UndoAsync(x, a, x.P2);
        await LinkByHandAsync(x, a, x.P1);
        await UndoAsync(x, a, x.P1, SecondReason); // 結び付け3：P1、誰も確認していない
        await LinkByHandAsync(x, a, x.P2);
        await UndoAsync(x, a, x.P2, SecondReason); // 結び付け4：P1'、誰も確認していない

        var (ofB, ofC) = (await NoticesOfAsync(x.F.DoctorB, a), await NoticesOfAsync(x.F.DoctorC, a));
        Assert.Equal([1, 3], ofB.Keys.Order());
        Assert.Equal([2, 4], ofC.Keys.Order());
        Assert.All(ofB.Values, n => Assert.Equal((x.P1, x.C.N1), ((string)n["patientId"]!, (string)n["patientNumber"]!)));
        Assert.All(ofC.Values, n => Assert.Equal((x.P2, x.C.N2), ((string)n["patientId"]!, (string)n["patientNumber"]!)));
        await AssertProblemAsync(await UnlinkAckAsync(x.F.DoctorC, a, 3, x.P1), HttpStatusCode.Forbidden, "not-reviewer");
        await AssertProblemAsync(await UnlinkAckAsync(x.F.DoctorB, a, 4, x.P2), HttpStatusCode.Forbidden, "not-reviewer");
        Assert.Equal(0, await AckRowsAsync(x));
    }

    /// <summary>別の患者への前の結び付けだけで確認した医師には、知らせも、その患者のことも出ない。既読も断る。今の作りでも通る守り（患者を見ずに広げると落ちる）。</summary>
    [Fact]
    [Trait("Req", "REQ-604-7")]
    [Trait("Hazard", "HZ-010")]
    public async Task A_doctor_who_reviewed_only_for_another_patient_is_not_told_and_cannot_ack()
    {
        var x = await SdSetupAsync();
        var a = await ImportOneAsync(x, AccA, Row1(x, AccA));
        await ReviewCurrentOkAsync(x.F.DoctorB, a, x.P1);
        await InstructOkAsync(x.F.DoctorC, a, x.P1, x.F.KindPhone);
        await UndoAsync(x, a, x.P1);
        await LinkByHandAsync(x, a, x.P2);
        await UndoAsync(x, a, x.P2, SecondReason);

        foreach (var doctor in new[] { x.F.DoctorB, x.F.DoctorC })
        {
            await AssertNumbersAsync(doctor, a, 1);
            using var response = await doctor.GetAsync("/api/lab-reviews/pending");
            var raw = await RawAsync(response);
            Assert.Contains(x.P1, raw, StringComparison.OrdinalIgnoreCase); // 生の本文を読めている
            Assert.DoesNotContain(x.P2, raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(SecondReason, raw, StringComparison.Ordinal);
            await AssertProblemAsync(await UnlinkAckAsync(doctor, a, 2, x.P2), HttpStatusCode.Forbidden, "not-reviewer");
        }

        Assert.Equal(0, await AckRowsAsync(x));
    }

    /// <summary>
    /// 同じ患者の、同じ検体と見なせない別の報告だけを確認した医師には広げない（「同じ患者のどれかの結び付けに関わる」まで広げると落ちる）。今の作りでも通る守り。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-604-7")]
    public async Task A_doctor_who_reviewed_only_an_unrelated_report_of_the_same_patient_is_not_told_and_cannot_ack()
    {
        var x = await SdSetupAsync();
        await ReviewCurrentOkAsync(x.F.DoctorD, await ImportUnrelatedAsync(x), x.P1);
        var a = await UndoneTwiceAsync(x);
        Assert.Empty(await NoticesAsync(x.F.DoctorD));
        var rows = await AckRowsAsync(x);
        await AssertProblemAsync(await UnlinkAckAsync(x.F.DoctorD, a, 2, x.P1), HttpStatusCode.Forbidden, "not-reviewer");
        Assert.Equal(rows, await AckRowsAsync(x));
    }

    /// <summary>別の医療機関に、同じ受付番号の報告を同じ順で確認した医師がいても、互いの2回目の取消は出ず、既読は 404 で何も書かない。</summary>
    [Fact]
    [Trait("Req", "REQ-604-7")]
    [Trait("Hazard", "HZ-011")]
    [Trait("Hazard", "HZ-589")]
    public async Task The_second_undo_in_one_clinic_is_told_only_to_the_doctor_of_that_clinic()
    {
        var x = await SdSetupAsync();
        var other = await SdSetupAsync("kakuu-02", "架空第二クリニック");
        var theirs = await ImportOneAsync(other, AccA, Row1(other, AccA));
        await ReviewCurrentOkAsync(other.F.DoctorB, theirs, other.P1);
        await UndoAsync(other, theirs, other.P1);
        await AckAsync(other, other.F.DoctorB, theirs);
        await LinkByHandAsync(other, theirs, other.P1); // あちらは結び付いたまま
        var ours = await UndoneTwiceAsync(x);

        await AssertNumbersAsync(x.F.DoctorB, ours, 2);
        Assert.Empty(await NoticesAsync(other.F.DoctorB));
        Assert.Equal(HttpStatusCode.NotFound, (await UnlinkAckAsync(other.F.DoctorB, ours, 2, x.P1)).StatusCode);
        Assert.Equal(1, await AckRowsAsync(x)); // 結び付け1の既読だけ
        Assert.Equal(1, await AckRowsAsync(other));

        await UndoAsync(other, theirs, other.P1, SecondReason);
        await AssertNumbersAsync(other.F.DoctorB, theirs, 2);
        await AssertNumbersAsync(x.F.DoctorB, ours, 2);
        Assert.Single(await NoticesAsync(x.F.DoctorB));
        Assert.Single(await NoticesAsync(other.F.DoctorB));
    }

    // ---------- 受入条件3：既読の口を、知らせの相手にそろえる ----------

    /// <summary>知らせが出た医師は既読にでき、消える。権限がない・別の患者・使い回し・二重に送った場合は、今の決まりのまま。</summary>
    [Fact]
    [Trait("Req", "REQ-604-7")]
    [Trait("Hazard", "HZ-589")]
    public async Task The_doctor_of_the_first_link_can_ack_the_second_undo_once_and_no_one_else_and_no_other_patient_can()
    {
        const string AckAudits = "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = 'lab_report.unlink_notice_acked' AND outcome = 'succeeded'";
        var x = await SdSetupAsync();
        var a = await ImportOneAsync(x, AccA, Row1(x, AccA));
        await ReviewCurrentOkAsync(x.F.DoctorB, a, x.P1);
        await UndoAsync(x, a, x.P1);
        var first = Guid.NewGuid();
        AssertSuccess(await UnlinkAckAsync(x.F.DoctorB, a, 1, x.P1, first));
        await LinkByHandAsync(x, a, x.P1);
        await UndoAsync(x, a, x.P1, SecondReason);
        var audits = await CountAsync(AckAudits, ("t", x.S.Tenant.Id));

        // 断る：関わりのない医師、看護師、ログインしていない、別の患者（拒否の記録つき）、1回目の既読の requestId の使い回し、ない番号
        await AssertProblemAsync(await UnlinkAckAsync(x.F.DoctorD, a, 2, x.P1), HttpStatusCode.Forbidden, "not-reviewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await UnlinkAckAsync(x.F.Nurse, a, 2, x.P1)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await UnlinkAckAsync(NewBrowser(), a, 2, x.P1)).StatusCode);
        var denied = await DeniedCountAsync(x.S.Tenant);
        await AssertProblemAsync(await UnlinkAckAsync(x.F.DoctorB, a, 2, x.P2), HttpStatusCode.Conflict, "lab-result-context-mismatch");
        Assert.True(await DeniedCountAsync(x.S.Tenant) > denied);
        await AssertProblemAsync(await UnlinkAckAsync(x.F.DoctorB, a, 2, x.P1, first), HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal(HttpStatusCode.NotFound, (await UnlinkAckAsync(x.F.DoctorB, a, 3, x.P1)).StatusCode);
        Assert.Equal(1, await AckRowsAsync(x));
        Assert.Equal(audits, await CountAsync(AckAudits, ("t", x.S.Tenant.Id)));
        await AssertNumbersAsync(x.F.DoctorB, a, 2); // 断られた操作では消えない

        // 受ける：二度押し（同時）と送り直しでも、行と監査は1つ
        var request = Guid.NewGuid();
        var both = await Task.WhenAll(UnlinkAckAsync(x.F.DoctorB, a, 2, x.P1, request), UnlinkAckAsync(x.F.DoctorB, a, 2, x.P1, request));
        Assert.All(both, AssertSuccess);
        Assert.Equal(HttpStatusCode.OK, (await UnlinkAckAsync(x.F.DoctorB, a, 2, x.P1, request)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await UnlinkAckAsync(x.F.DoctorB, a, 2, x.P1)).StatusCode);
        Assert.Equal(2, await AckRowsAsync(x));
        Assert.Equal(audits + 1, await CountAsync(AckAudits, ("t", x.S.Tenant.Id)));
        Assert.Empty(await NoticesAsync(x.F.DoctorB));
    }

    /// <summary>2回目の知らせを読んでから記録するまでの間に、また結び付け直されても、知らせは消えず、既読にできる。</summary>
    [Theory]
    [Trait("Req", "REQ-604-7")]
    [Trait("Hazard", "HZ-589")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Linking_the_report_again_before_the_ack_neither_removes_the_second_notice_nor_refuses_the_ack(bool samePatient)
    {
        var x = await SdSetupAsync();
        var a = await UndoneTwiceAsync(x);
        await LinkByHandAsync(x, a, samePatient ? x.P1 : x.P2);
        var notice = Assert.Single(await NoticesOfAsync(x.F.DoctorB, a));
        Assert.Equal((2, samePatient), (notice.Key, FlagOf(notice.Value, "nowLinkedToThisPatient")));
        await AckAsync(x, x.F.DoctorB, a, 2);
        Assert.Empty(await NoticesAsync(x.F.DoctorB));
    }

    // ---------- 受入条件3：同じ検体かもしれない別の報告の側（R3・R4） ----------

    /// <summary>残っている X を、X の前の結び付けでだけ確認・指示した医師にも、A の取消が届く。</summary>
    [Theory]
    [Trait("Req", "REQ-604-7")]
    [InlineData("reviewed")]
    [InlineData("instructed")]
    public async Task The_undo_of_a_report_reaches_the_doctor_involved_only_in_an_earlier_link_of_the_remaining_resend(string involvement)
    {
        var x = await SdSetupAsync();
        var (a, resent) = await PairAsync(x);
        await InvolveDoctorCAsync(x, resent, involvement);
        await UndoAsync(x, resent, x.P1);
        await AckAsync(x, x.F.DoctorC, resent);
        await LinkByHandAsync(x, resent, x.P1, x.C.O1);
        Assert.Empty(await NoticesAsync(x.F.DoctorC));
        await UndoAsync(x, a, x.P1);

        await AssertNoticeAsync(x, x.F.DoctorC, a, ByRemaining, nowLinked: false, resent);
        var stays = Assert.Single(ArrayOf(await NoticeAsync(x.F.DoctorC, a), "remaining"));
        Assert.False(FlagOf(stays, "concernsMe")); // 今の結び付けには関わっていない（R4）
        Assert.False(FlagOf(stays, "reviewedByMe")); // 前の結び付けでの確認を、今の確認と読ませない（【PMの判断】）
        Assert.Empty(await NoticesAsync(x.F.DoctorD));
        await AckAsync(x, x.F.DoctorC, a);
        await AssertNoNoticeAsync(x.F.DoctorC, a);
    }

    /// <summary>X の前の結び付けが別の患者へのものなら、それを確認した医師には広げない。今の作りでも通る守り。</summary>
    [Fact]
    [Trait("Req", "REQ-604-7")]
    [Trait("Hazard", "HZ-010")]
    public async Task The_undo_of_a_report_does_not_reach_a_doctor_who_reviewed_the_remaining_resend_only_for_another_patient()
    {
        var x = await SdSetupAsync();
        var (a, resent) = await PairAsync(x);
        await UndoAsync(x, resent, x.P1);
        await LinkByHandAsync(x, resent, x.P2);
        await ReviewCurrentOkAsync(x.F.DoctorC, resent, x.P2);
        await UndoAsync(x, resent, x.P2);
        await LinkByHandAsync(x, resent, x.P1, x.C.O1);
        await UndoAsync(x, a, x.P1);

        await AssertNumbersAsync(x.F.DoctorC, resent, 2); // P1' の取消の知らせだけ
        await AssertNoNoticeAsync(x.F.DoctorC, a);
        await AssertProblemAsync(await UnlinkAckAsync(x.F.DoctorC, a, 1, x.P1), HttpStatusCode.Forbidden, "not-reviewer");
        Assert.Equal(0, await AckRowsAsync(x));
    }

    /// <summary>
    /// 相手を広げても、対応の「対応済み」の止めを外す医師は広げない（lab-result-followups.md 6.6b の5・LF-28）：X の前の結び付けだけに関わった医師の既読では外れず、
    /// 今の結び付けに関わる医師の既読で外れる。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-605-3")]
    [Trait("Hazard", "HZ-572")]
    public async Task The_ack_of_the_doctor_of_an_earlier_link_does_not_release_the_completion_of_the_follow_up_on_the_remaining_resend()
    {
        var x = await SdSetupAsync();
        var (a, resent) = await PairAsync(x);
        await ReviewCurrentOkAsync(x.F.DoctorB, resent, x.P1);
        await UndoAsync(x, resent, x.P1);
        await LinkByHandAsync(x, resent, x.P1, x.C.O1);
        var id = await ReviewAndInstructAsync(x, x.F.DoctorC, resent);
        await UndoAsync(x, a, x.P1);

        var stays = Assert.Single(ArrayOf(await NoticeAsync(x.F.DoctorB, a), "remaining"));
        Assert.False(FlagOf(stays, "concernsMe"));
        Assert.False(FlagOf(stays, "reviewedByMe")); // 医師B が確認したのは、前の結び付け（【PMの判断】）
        await AckAsync(x, x.F.DoctorB, a);
        await AssertDoubtEverywhereAsync(x, resent, id, false);
        await AssertStoppedByDoubtAsync(x, a, () => CompleteAsync(x.F.Nurse, id, x.P1));
        await AckAsync(x, x.F.DoctorC, a);
        await AssertDoubtEverywhereAsync(x, resent, id, true);
        await AssertCreatedAsync(await CompleteAsync(x.F.Nurse, id, x.P1));
    }
}
