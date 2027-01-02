using System.Net;

using Zero.Api.Tests.BillingLink.ReceiptSystemContract;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #429（BL-3）の受入試験：持ち主が zero の医療機関の、来院の送信の前の確かめ（設計メモ 6.1、ADR-0035 決定7。受入条件5・9、M3B-11）。
/// レセコンの側に、同じ患者番号・診療日・レセコンの診療科コードで、ZERO の送信の結び付け（owner = zero）に載っていない受付が1つでもあれば、
/// 409 receipt-visit-exists-elsewhere で送らず何も書かない。一覧が読めなければ 503 receipt-visit-list-unavailable。
/// 確かめを外す変異（送る前の一覧を呼ばない・件数を見ない）で、会計済み・保険組合せ違いの2件が落ちる（模擬の相手はどちらも 16 にせず受理するため）。
/// 実装の PR で Status=Pending を外す。
/// </summary>
public sealed class Issue429PreSendCheckTests : Issue429Base
{
    [Theory]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    [InlineData(Issue428Fault.BilledVisitAlreadyThere)]
    [InlineData(Issue428Fault.OtherInsuranceCombinationVisitAlreadyThere)]
    public async Task M3B11_a_billed_or_other_insurance_visit_already_on_the_other_side_stops_the_first_send_with_409_and_nothing_reaches_the_mock_or_the_ledger(Issue428Fault fault)
    {
        var s = await SetUpReceptionAsync();
        var today = await DbTodayAsync();
        var number = Means().Arrange(s.Tenant.Id, fault, today, "01");
        var v = await FinalizedVisitAsync(s, 1, number);
        var before = await WrittenAsync(s.Tenant);

        var body = await AssertStatusAsync(await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId), HttpStatusCode.Conflict, "receipt-visit-exists-elsewhere");

        Assert.Equal(before, await WrittenAsync(s.Tenant));
        Assert.Equal(0, Received(s.Tenant.Id));
        // 本文は件数と相手の受付の識別子だけ。患者の情報（氏名・カナ・患者番号）を返さない
        var text = Plain(body!);
        IdentifierNoise.AssertNumberNotShown(v.ZeroNumber, text); // 相手の受付の識別子は日付から作るので、数字の並びの一部が重なることがある（#703）
        Assert.DoesNotContain("シケン", text, StringComparison.Ordinal);
        // 二度押しでも同じ（送らない）
        await AssertStatusAsync(await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId), HttpStatusCode.Conflict, "receipt-visit-exists-elsewhere");
        Assert.Equal(0, Received(s.Tenant.Id));
        // 監査は止めたことと件数だけ。ログに相手の受付の識別子・患者番号を出さない
        AssertNoWordInLogs(number);
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B11_a_receipt_side_visit_of_the_same_key_made_on_the_receipt_screen_stops_the_send()
    {
        var s = await SetUpReceptionAsync();
        var number = NewNumber();
        var p = await PatientAsync(s, 1, number);
        var today = await DbTodayAsync();
        _ = ReceiptSide(s.Tenant.Id, number, today, p.NameKana, p.BirthDate, department: "01");
        var v = await FinalizedVisitAsync(s, 1, number, existingPatientId: p.PatientId, existingZeroNumber: p.ZeroNumber);

        await AssertStatusAsync(await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId), HttpStatusCode.Conflict, "receipt-visit-exists-elsewhere");
        Assert.Equal(0, await SubmissionsAsync(s.Tenant));
        Assert.Equal(0, Received(s.Tenant.Id));
    }

    [Theory]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    [InlineData("other-department")]
    [InlineData("other-patient")]
    [InlineData("cancelled")]
    public async Task M3B11_a_receipt_side_visit_of_another_department_another_patient_or_a_cancelled_one_does_not_stop_the_send(string variant)
    {
        var s = await SetUpReceptionAsync();
        var number = NewNumber();
        var p = await PatientAsync(s, 1, number);
        var today = await DbTodayAsync();
        switch (variant)
        {
            case "other-department":
                _ = ReceiptSide(s.Tenant.Id, number, today, p.NameKana, p.BirthDate, department: "03");
                break;
            case "other-patient":
                _ = ReceiptSide(s.Tenant.Id, NewNumber(), today, "シケン　ベツ", new DateOnly(1970, 1, 1), department: "01");
                break;
            default:
                Means().CancelReceiptSide(s.Tenant.Id, ReceiptSide(s.Tenant.Id, number, today, p.NameKana, p.BirthDate, department: "01")); // 取り消した受付は数えない（5節）
                break;
        }

        var v = await FinalizedVisitAsync(s, 1, number, existingPatientId: p.PatientId, existingZeroNumber: p.ZeroNumber);
        Assert.Equal("accepted", Status(await SubmitOkAsync(s.Clerk, v)));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B11_a_visit_on_the_other_side_linked_by_a_zero_acceptance_is_not_counted_so_a_second_same_day_encounter_gets_the_same_day_409_not_exists_elsewhere()
    {
        // 送る前の確かめが数えないのは owner = zero の結び付けに載った受付（ZERO 自身が送って相手に作った受付）。
        // 2つ目の受付の送信は、それを数えないので送る前の確かめを通り、今のとおり同じ日・同じ診療科の 409 になる。
        var s = await SetUpReceptionAsync();
        var number = NewNumber();
        var first = await FinalizedVisitAsync(s, 1, number);
        Assert.Equal("accepted", Status(await SubmitOkAsync(s.Clerk, first)));
        var link = await VisitLinkRowAsync(first.EncounterId);
        Assert.NotNull(link);
        Assert.Equal("zero", (string?)link!["owner"]);
        Assert.NotNull(link["source_attempt_id"]);

        var second = await FinalizedVisitAsync(s, 1, number, sameDayReason: "同じ日の再診（試験）", existingPatientId: first.PatientId, existingZeroNumber: first.ZeroNumber);
        await AssertStatusAsync(await SubmitAsync(s.Clerk, second.EncounterId, second.PatientId), HttpStatusCode.Conflict, "same-day-visit-already-submitted");
        Assert.Equal(1, Received(s.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC5_when_the_list_of_the_other_side_cannot_be_read_the_send_is_503_receipt_visit_list_unavailable_and_nothing_is_written_and_after_it_recovers_the_send_goes()
    {
        var s = await SetUpReceptionAsync();
        var today = await DbTodayAsync();
        var v = await FinalizedVisitAsync(s, 1, NewNumber());
        FailVisitList(s.Tenant.Id, today);
        var before = await WrittenAsync(s.Tenant);

        await AssertStatusAsync(await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId), HttpStatusCode.ServiceUnavailable, "receipt-visit-list-unavailable");
        Assert.Equal(before, await WrittenAsync(s.Tenant));
        Assert.Equal(0, Received(s.Tenant.Id));

        FailVisitList(s.Tenant.Id, today, restore: true);
        Assert.Equal("accepted", Status(await SubmitOkAsync(s.Clerk, v)));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC5_the_resend_from_rejected_also_runs_the_pre_send_check_and_the_list_failure_of_another_clinic_does_not_stop_this_clinic()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var today = await DbTodayAsync();
        var p = await PatientAsync(a, 1, "99003");
        var rejected = await FinalizedVisitAsync(a, 1, "99003", existingPatientId: p.PatientId, existingZeroNumber: p.ZeroNumber);
        var state = await SubmitOkAsync(a.Clerk, rejected);
        Assert.Equal("rejected", Status(state));

        // 拒否の後に、ORCA の受付画面で同じ来院が受け付けられた
        _ = ReceiptSide(a.Tenant.Id, "99003", today, p.NameKana, p.BirthDate);
        var attempts = await AttemptsAsync(a.Tenant);
        await AssertStatusAsync(await ResendAsync(a.Clerk, SubmissionIdOf(state), rejected.PatientId, rejected.EncounterId), HttpStatusCode.Conflict, "receipt-visit-exists-elsewhere");
        Assert.Equal(attempts, await AttemptsAsync(a.Tenant));

        // 別の医療機関の一覧の故障は、この医療機関の送信を止めない
        FailVisitList(a.Tenant.Id, today);
        var vb = await FinalizedVisitAsync(b, 1, NewNumber());
        Assert.Equal("accepted", Status(await SubmitOkAsync(b.Clerk, vb)));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC5_a_receipt_side_visit_in_another_clinic_with_the_same_patient_number_does_not_stop_the_send()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var number = NewNumber();
        var today = await DbTodayAsync();
        _ = ReceiptSide(b.Tenant.Id, number, today, "シケン　ベツ", new DateOnly(1970, 1, 1)); // 別の医療機関の同じ番号
        var v = await FinalizedVisitAsync(a, 1, number);
        Assert.Equal("accepted", Status(await SubmitOkAsync(a.Clerk, v)));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    [Trait("Hazard", "HZ-108")]
    public async Task M3B12_a_receipt_side_visit_whose_kana_is_outside_zero_rules_is_still_counted_by_the_pre_send_check_and_the_list_is_not_503()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var today = await DbTodayAsync();
        var number = Means().Arrange(s.Tenant.Id, Issue428Fault.PatientKanaOutsideZeroRules, today, "01");
        var p = await PatientAsync(s, 1, number);

        // receipt_system の一覧では行が落ちず、not_comparable で出る
        var items = await ReceiptItemsOkAsync(s.Clerk, today);
        var row = Assert.Single(items, i => (string?)i!["externalPatientNumber"] == number);
        Assert.Equal("not_comparable", (string?)row!["identityMatch"]);
        Assert.Equal(p.PatientId, (string?)row["zeroPatient"]?["patientId"]);
        // 6.4.3：規則外のカナを落としたことの記録に、値（カナ・患者番号・生年月日）を出さない
        // 照らす値は、模擬がレセコン側に置く値（半角カナ・生年月日 1960-04-01。MockReceiptSystemControl）。ZERO 側の患者の値ではない
        AssertNoWordInLogs(number, "ｼｹﾝ ﾀﾛｳ", "ｼｹﾝ", "ﾀﾛｳ", "1960-04-01", "04/01/1960", "19600401");

        // zero に戻した医療機関の送る前の確かめは、その行を数える（一覧全体を Unknown にしない）
        await SetOwnerAsync(s, ZeroOwner);
        var v = await FinalizedVisitAsync(s, 1, number, existingPatientId: p.PatientId, existingZeroNumber: p.ZeroNumber);
        await AssertStatusAsync(await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId), HttpStatusCode.Conflict, "receipt-visit-exists-elsewhere");
    }
    [Fact]
    [Trait("Req", "REQ-103-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B16_on_the_day_a_department_link_is_moved_the_same_day_409_and_the_list_mark_agree_in_both_directions()
    {
        // PR #456 の申し送り（設計メモ 6.6 の最後の行）：同じ患者・日で、送る診療科コードが同じか、ZERO の診療科が同じ来院の送信が別の受付にあれば当たる
        var s = await SetUpReceptionAsync();
        var number = NewNumber();
        var first = await FinalizedVisitAsync(s, 1, number); // 内科（01）
        Assert.Equal("accepted", Status(await SubmitOkAsync(s.Clerk, first)));

        var (admin, _) = await AdminOfAsync(s);
        async Task Relink(Guid department, string code, string current) =>
            Assert.True((await admin.PostAsync("/api/billing/department-links", new System.Text.Json.Nodes.JsonObject
            {
                ["departmentId"] = department.ToString(),
                ["receiptDepartmentCode"] = code,
                ["reason"] = "試験の付け替え",
                ["expectedReceiptCode"] = current,
            })).IsSuccessStatusCode);
        await Relink(s.Internal, "07", current: "01");   // 内科を 07 に
        await Relink(s.Diabetes, "01", current: "03");   // 外した 01 を糖尿病内科に

        // 同じ ZERO の診療科（内科）の2つ目：送る符号は 07 で違うが、ZERO の診療科が同じなので 409
        var sameZero = await FinalizedVisitAsync(s, 1, number, sameDayReason: "同じ日の再診（試験）", existingPatientId: first.PatientId, existingZeroNumber: first.ZeroNumber);
        await AssertStatusAsync(await SubmitAsync(s.Clerk, sameZero.EncounterId, sameZero.PatientId), HttpStatusCode.Conflict, "same-day-visit-already-submitted");
        Assert.True((bool?)RowOf(await ListAsync(s.Clerk), sameZero.EncounterId)!["billing"]!["sameDayVisitSubmittedElsewhere"]);

        // 外した符号（01）を付けた別の診療科（糖尿病内科）の受付：送る符号が同じなので 409
        var sameCode = await FinalizedVisitAsync(s, 1, number, department: s.Diabetes, existingPatientId: first.PatientId, existingZeroNumber: first.ZeroNumber);
        await AssertStatusAsync(await SubmitAsync(s.Clerk, sameCode.EncounterId, sameCode.PatientId), HttpStatusCode.Conflict, "same-day-visit-already-submitted");
        Assert.True((bool?)RowOf(await ListAsync(s.Clerk), sameCode.EncounterId)!["billing"]!["sameDayVisitSubmittedElsewhere"]);
        Assert.Equal(1, Received(s.Tenant.Id));
    }
}