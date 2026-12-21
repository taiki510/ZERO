using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #542（M3-13）の受入試験：会計の結果の照会（設計メモ 14.4・14.9・14.11。M3B-26・28〜30・36）。
/// 受入条件：金額は表示だけで計算しない／照会できないときは「取得できなかった」で 0 円と出さない／【患者の照合】で違えば出さない／
/// 同じ日・同じ診療科の2来院を取り違えない（HZ-106・HZ-129・HZ-130）。
/// 実装前の受入テスト。Status=Pending。
/// </summary>
public sealed class Issue542InquiryTests : Issue542Base
{
    // ======================= REQ-510 の1・2：伝票番号・請求額・入金額・未収・照会日時（M3B-26） =======================

    [Fact]
    [Trait("Req", "REQ-510-1")]
    public async Task AC1_an_inquiry_after_the_receipt_system_settled_returns_invoice_amounts_and_the_inquiry_time_and_keeps_the_rows()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        var invoice = await SettledAtReceiptAsync(c, billed: 48217, paid: 40000, unpaid: 8217);

        var settlement = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);

        Assert.Equal("found", SettleState(settlement));
        var line = Assert.Single(InvoicesOf(settlement))!;
        Assert.Equal(invoice, (string?)line["invoiceNumber"]);
        Assert.Equal(48217, (long?)line["billed"]!["yen"]);
        Assert.Equal(40000, (long?)line["paid"]!["yen"]);
        Assert.Equal(8217, (long?)line["unpaid"]!["yen"]);
        Assert.True((bool)line["billed"]!["obtained"]!);
        Assert.False(string.IsNullOrEmpty((string?)settlement["inquiredAt"]), "照会日時がない（古い結果を今の結果と読ませない）");
        Assert.Equal(1, await InquiriesAsync(s.Tenant));
        Assert.Equal(1, await InvoiceRowsAsync(s.Tenant));
        Assert.Equal("found", await LatestOutcomeAsync(c.EncounterId));
        // 読みの口も同じ値（受付ごとの最新の照会）
        var viewed = await ViewOkAsync(s.Clerk, c.EncounterId);
        Assert.Equal(InquiryIdOf(settlement), InquiryIdOf(viewed));
        Assert.Equal(48217, (long?)InvoicesOf(viewed)[0]!["billed"]!["yen"]);
    }

    [Fact]
    [Trait("Req", "REQ-510-2")]
    public async Task AC1_two_invoices_of_one_group_stay_two_lines_and_nothing_is_added_up()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        var group = NewInvoice();
        Listed(c.Number, c.Kana, c.Birth, true, [InvoiceOf(c, NewInvoice(), group, 11111, 11111, 0), InvoiceOf(c, NewInvoice(), group, 22222, 20000, 2222)]);

        var settlement = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);

        Assert.Equal("found", SettleState(settlement));
        Assert.Equal(2, InvoicesOf(settlement).Count);
        Assert.Equal(2, await InvoiceRowsAsync(s.Tenant));
        var text = settlement.ToJsonString();
        IdentifierNoise.AssertNumberNotShown("33333", text); // 請求額の合計（GUID・日付と重なっても落ちない。#705）
        Assert.DoesNotContain("otal", text);  // 合計の項目を作らない
        Assert.DoesNotContain("sum", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Req", "REQ-510-2")]
    public async Task AC1_a_missing_amount_is_not_obtained_and_an_overpaid_unpaid_stays_negative()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        Listed(c.Number, c.Kana, c.Birth, true, [InvoiceOf(c, NewInvoice(), null, 5000, null, null)]);

        var line = InvoicesOf(await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId)).Single()!;

        Assert.True((bool)line["billed"]!["obtained"]!);
        Assert.False((bool)line["paid"]!["obtained"]!, "相手が返さなかった入金額を 0 円にしてはならない");
        Assert.Null(line["paid"]!["yen"]);
        Assert.False((bool)line["unpaid"]!["obtained"]!, "決められなかった未収を 0 円にしてはならない（HZ-130）");
        Assert.Null(line["unpaid"]!["yen"]);

        Listed(c.Number, c.Kana, c.Birth, true, [InvoiceOf(c, NewInvoice(), null, 1000, 1500, -500)]);
        var over = InvoicesOf(await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId)).Single()!;
        Assert.Equal(-500, (long?)over["unpaid"]!["yen"]);
    }

    // ======================= REQ-510 の3：取得できなかったと該当なしを分ける（M3B-30、HZ-130） =======================

    [Theory]
    [Trait("Req", "REQ-510-3")]
    [Trait("Hazard", "HZ-130")]
    [InlineData("Timeout", "timeout")]
    [InlineData("Transport", "transport")]
    [InlineData("AdapterFault", "adapter_fault")]
    [InlineData("MalformedResponse", "malformed_response")]
    public async Task AC1_an_unreachable_or_malformed_answer_is_unavailable_with_no_zero_and_cannot_settle(string unknownCause, string expectedCause)
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        await SettledAtReceiptAsync(c);
        Respond(FindMethod, "Unknown", unknownCause, null);

        var settlement = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);

        Assert.Equal("unavailable", SettleState(settlement));
        Assert.Equal(expectedCause, (string?)settlement["cause"]);
        Assert.Empty(InvoicesOf(settlement));
        Assert.DoesNotContain("\"yen\":0", settlement.ToJsonString().Replace(" ", ""), StringComparison.Ordinal);
        Assert.Equal(0, await InvoiceRowsAsync(s.Tenant));
        var confirm = await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, InquiryIdOf(settlement));
        await AssertProblemAsync(confirm, HttpStatusCode.Conflict, "settlement-not-found");
        Assert.NotEqual("settled", await EncounterStatusAsync(c.EncounterId));
        // 照会し直せる（今度は相手が答える）
        Assert.Equal("found", SettleState(await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId)));
    }

    [Fact]
    [Trait("Req", "REQ-510-3")]
    [Trait("Hazard", "HZ-130")]
    public async Task AC1_a_truncated_invoice_list_without_candidates_is_unavailable_not_no_invoice()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        Listed(c.Number, c.Kana, c.Birth, true, [], truncated: true);

        var settlement = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);

        Assert.Equal("unavailable", SettleState(settlement));
        Assert.Equal("income_list_truncated", (string?)settlement["cause"]);
    }

    [Fact]
    [Trait("Req", "REQ-510-3")]
    [Trait("Hazard", "HZ-130")]
    public async Task AC1_no_candidate_and_no_truncation_is_not_found_and_shows_no_amount()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1); // レセコンで会計をまだ確定していない

        var settlement = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);

        Assert.Equal("not_found", SettleState(settlement));
        Assert.Empty(InvoicesOf(settlement));
        var confirm = await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, InquiryIdOf(settlement));
        await AssertProblemAsync(confirm, HttpStatusCode.Conflict, "settlement-not-found");
    }

    [Fact]
    [Trait("Req", "REQ-510-3")]
    public async Task AC1_an_encounter_never_inquired_reads_as_none_with_no_invoice()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);

        var viewed = await ViewOkAsync(s.Clerk, c.EncounterId);

        Assert.Equal("none", SettleState(viewed));
        Assert.Empty(InvoicesOf(viewed));
    }

    [Fact]
    [Trait("Req", "REQ-510-3")]
    public async Task AC1_an_invoice_of_another_day_or_another_department_is_not_a_candidate()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        Listed(c.Number, c.Kana, c.Birth, true, [
            new Inv(NewInvoice(), null, c.Today.AddDays(-1), "01", 1000, 1000, 0),
            new Inv(NewInvoice(), null, c.Today, "03", 2000, 2000, 0)]);

        var settlement = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);

        Assert.Equal("not_found", SettleState(settlement));
        Assert.Empty(InvoicesOf(settlement));
    }

    // ======================= 【患者の照合】（M3B-28・29、HZ-106） =======================

    [Fact]
    [Trait("Req", "REQ-510-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task AC3_an_inquiry_naming_another_patient_is_refused_without_calling_the_receipt_system_or_writing()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        var other = await PatientAsync(s, 2, NewNumber());
        await SettledAtReceiptAsync(c);
        var written = await Written542Async(s.Tenant);
        var calls = CallsOf(FindMethod);

        var response = await InquireSettlementAsync(s.Clerk, c.EncounterId, other.PatientId);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "record-context-mismatch");
        Assert.Equal(calls, CallsOf(FindMethod));
        Assert.Equal(written, await Written542Async(s.Tenant));
        Assert.True(await DenialsAsync(s.Tenant) + await AuditRowsOfPatientAsync(s.Tenant, other.PatientId) + await AuditRowsOfPatientAsync(s.Tenant, c.PatientId) > 0,
            "拒否の記録が残っていない");
    }

    [Theory]
    [Trait("Req", "REQ-510-1")]
    [Trait("Hazard", "HZ-106")]
    [InlineData("number", "patient_number_differs")]
    [InlineData("kana", "identity_differs")]
    [InlineData("birth", "identity_differs")]
    [InlineData("missing", "identity_not_comparable")]
    public async Task AC3_an_answer_of_another_patient_is_patient_mismatch_with_no_amount_shown_kept_or_settleable(string what, string expectedCause)
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        var foreignInvoice = NewInvoice();
        var number = what == "number" ? NewNumber() : c.Number;
        var kana = what == "kana" ? "シケン　ベツジン" : c.Kana;
        var birth = what == "birth" ? c.Birth.AddYears(1) : c.Birth;
        Listed(number, kana, birth, identity: what != "missing", [InvoiceOf(c, foreignInvoice, null, 99991, 99991, 0)]);
        var audits = await AuditCountAsync(s.Tenant, "billing_link.settlement_patient_mismatch");

        var response = await InquireSettlementAsync(s.Clerk, c.EncounterId, c.PatientId);
        var text = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var settlement = SettlementOf(JsonNode.Parse(text)!);
        Assert.Equal("patient_mismatch", SettleState(settlement));
        Assert.Equal(expectedCause, (string?)settlement["cause"]);
        Assert.Empty(InvoicesOf(settlement));
        Assert.DoesNotContain(foreignInvoice, text, StringComparison.Ordinal);
        IdentifierNoise.AssertNumberNotShown("99991", text); // GUID・日付と重なっても落ちない（#705）
        if (what == "number") Assert.DoesNotContain(number, text, StringComparison.Ordinal);
        Assert.Equal(0, await InvoiceRowsAsync(s.Tenant)); // 別の患者のものかもしれない金額を残さない
        Assert.Equal(audits + 1, await AuditCountAsync(s.Tenant, "billing_link.settlement_patient_mismatch"));
        // 読み直しても何も出ない・会計済みにできない
        var viewed = await ViewOkAsync(s.Clerk, c.EncounterId);
        Assert.Equal("patient_mismatch", SettleState(viewed));
        IdentifierNoise.AssertNumberNotShown("99991", viewed.ToJsonString());
        var confirm = await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, InquiryIdOf(settlement));
        await AssertProblemAsync(confirm, HttpStatusCode.Conflict, "settlement-patient-mismatch");
        Assert.NotEqual("settled", await EncounterStatusAsync(c.EncounterId));
        Assert.Equal(0, await ConfirmationsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-510-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task AC3_a_patient_the_receipt_system_does_not_know_is_patient_mismatch()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        Respond(FindMethod, "PatientNotFound");

        var settlement = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);

        Assert.Equal("patient_mismatch", SettleState(settlement));
        Assert.Equal("patient_not_found", (string?)settlement["cause"]);
    }

    [Fact]
    [Trait("Req", "REQ-510-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task AC3_after_the_patients_receipt_number_was_moved_the_inquiry_is_refused_and_not_sent()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        var someone = await PatientAsync(s, 90, null);
        await SettledAtReceiptAsync(c);
        await MovePatientLinkAsOwnerAsync(s, c.Number, c.PatientId, NewNumber(), someone.PatientId);
        var calls = CallsOf(FindMethod);
        var written = await Written542Async(s.Tenant);

        var response = await InquireSettlementAsync(s.Clerk, c.EncounterId, c.PatientId);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "patient-link-changed");
        Assert.Equal(calls, CallsOf(FindMethod));
        Assert.Equal(written, await Written542Async(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-510-1")]
    public async Task AC3_an_encounter_without_a_receipt_visit_link_cannot_be_inquired()
    {
        var s = await SetUpReceptionAsync();
        var r = await Ready431Async(setup: s, person: 1, link: false);

        var response = await InquireSettlementAsync(s.Clerk, r.EncounterId, r.PatientId);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "receipt-visit-not-linked");
        Assert.Equal(0, await InquiriesAsync(s.Tenant));
    }

    // ======================= 同じ日・同じ診療科の2来院（M3B-29・36、HZ-129） =======================

    [Fact]
    [Trait("Req", "REQ-510-1")]
    [Trait("Hazard", "HZ-129")]
    public async Task AC3_two_invoice_groups_are_ambiguous_and_show_no_amount()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        Listed(c.Number, c.Kana, c.Birth, true, [InvoiceOf(c, NewInvoice(), NewInvoice(), 111, 111, 0), InvoiceOf(c, NewInvoice(), NewInvoice(), 222, 222, 0)]);

        var settlement = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);

        Assert.Equal("ambiguous", SettleState(settlement));
        Assert.Equal("multiple_invoice_groups", (string?)settlement["cause"]);
        Assert.Equal(2, (int?)settlement["candidateCount"]);
        Assert.Empty(InvoicesOf(settlement));
        Assert.Equal(0, await InvoiceRowsAsync(s.Tenant));
        await AssertProblemAsync(await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, InquiryIdOf(settlement)), HttpStatusCode.Conflict, "settlement-not-found");
    }

    [Fact]
    [Trait("Req", "REQ-510-1")]
    [Trait("Hazard", "HZ-129")]
    public async Task AC3_receipt_system_owner_two_encounters_on_the_same_key_with_only_one_settled_are_both_ambiguous()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var p = await PatientAsync(s, 1, NewNumber());
        var today = await DbTodayAsync();
        var e1 = await EncounterAsync(s, p.PatientId);
        var e2 = await EncounterAsync(s, p.PatientId, sameDayReason: "架空の理由：再度受付");
        var v1 = ReceiptSide(s.Tenant.Id, await NumberOfAsync(s, p.PatientId), today, p.NameKana, p.BirthDate, time: new TimeOnly(9, 0, 0));
        var v2 = ReceiptSide(s.Tenant.Id, await NumberOfAsync(s, p.PatientId), today, p.NameKana, p.BirthDate, time: new TimeOnly(10, 0, 0));
        await AssertStatusAsync(await LinkVisitAsync(s.Clerk, e1, p.PatientId, today, v1), HttpStatusCode.OK);
        await AssertStatusAsync(await LinkVisitAsync(s.Clerk, e2, p.PatientId, today, v2), HttpStatusCode.OK);
        SettleAtReceipt(s.Tenant.Id, v1, NewInvoice(), null, 5000, 5000, 0); // E1 の来院だけを会計確定

        foreach (var e in new[] { e1, e2 })
        {
            var settlement = await InquireOkAsync542(s.Clerk, e, p.PatientId);
            Assert.Equal("ambiguous", SettleState(settlement));
            Assert.Equal("receipt_visits_not_one", (string?)settlement["cause"]);
            Assert.Empty(InvoicesOf(settlement));
            IdentifierNoise.AssertDoesNotContainOutsideIds("5000", settlement.ToJsonString(), "照会の応答");
            await AssertProblemAsync(await ConfirmSettlementAsync(s.Clerk, e, p.PatientId, InquiryIdOf(settlement)), HttpStatusCode.Conflict, "encounter-not-finished"); // 記録を確定していない受付は、14.6 の4 の最初の判定（状態）で断る。照会が found でない場合の断り（settlement-not-found）は、記録を確定した受付の試験で確かめる
            Assert.NotEqual("settled", await EncounterStatusAsync(e));
        }

        Assert.Equal(0, await ConfirmationsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-510-1")]
    [Trait("Hazard", "HZ-129")]
    public async Task AC3_zero_owner_with_a_second_visit_registered_directly_at_the_receipt_system_is_ambiguous()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        ReceiptSide(s.Tenant.Id, c.Number, c.Today, c.Kana, c.Birth, time: await TimeFarFromNowAsync()); // レセコンの受付画面で別に受け付けた（ZERO の側の受付時刻と必ず違う時刻。#683）
        await SettledAtReceiptAsync(c, billed: 7777);

        var settlement = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);

        Assert.Equal("ambiguous", SettleState(settlement));
        Assert.Equal("receipt_visits_not_one", (string?)settlement["cause"]);
        Assert.Empty(InvoicesOf(settlement));
        IdentifierNoise.AssertDoesNotContainOutsideIds("7777", settlement.ToJsonString(), "照会の応答");
    }

    [Fact]
    [Trait("Req", "REQ-510-1")]
    [Trait("Hazard", "HZ-129")]
    public async Task AC3_a_second_zero_encounter_on_the_same_key_makes_the_inquiry_ambiguous_even_when_the_receipt_system_lists_one_visit()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        await EncounterAsync(s, c.PatientId, sameDayReason: "架空の理由：再度受付"); // 結び付けのない2つ目の受付
        await SettledAtReceiptAsync(c, billed: 6543);

        var settlement = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);

        Assert.Equal("ambiguous", SettleState(settlement));
        Assert.Equal("multiple_zero_encounters", (string?)settlement["cause"]);
        Assert.Equal(2, (int?)settlement["candidateCount"]);
        Assert.Empty(InvoicesOf(settlement));
    }

    [Fact]
    [Trait("Req", "REQ-510-3")]
    [Trait("Hazard", "HZ-129")]
    public async Task AC3_when_the_receipt_visit_list_cannot_be_read_the_inquiry_is_unavailable_not_found()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        await SettledAtReceiptAsync(c);
        FailVisitList(s.Tenant.Id, c.Today);

        var settlement = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);

        Assert.Equal("unavailable", SettleState(settlement));
        Assert.Equal("visit_list_unavailable", (string?)settlement["cause"]);
        Assert.Empty(InvoicesOf(settlement));
    }

    [Fact]
    [Trait("Req", "REQ-510-1")]
    [Trait("Hazard", "HZ-129")]
    public async Task AC3_an_invoice_already_used_for_another_encounters_settlement_is_ambiguous()
    {
        var s = await SetUpReceptionAsync();
        var c1 = await CaseAsync(s, 1);
        var c2 = await CaseAsync(s, 2);
        var shared = NewInvoice();
        await SettledAtReceiptAsync(c1, invoice: shared);
        await SettleOkAsync(c1);
        Listed(c2.Number, c2.Kana, c2.Birth, true, [InvoiceOf(c2, shared)]); // 別の患者の受付に、使用済みの伝票が返ってきた

        var settlement = await InquireOkAsync542(s.Clerk, c2.EncounterId, c2.PatientId);

        Assert.Equal("ambiguous", SettleState(settlement));
        Assert.Equal("invoice_settled_elsewhere", (string?)settlement["cause"]);
        Assert.Empty(InvoicesOf(settlement));
        Assert.DoesNotContain(c1.EncounterId, settlement.ToJsonString(), StringComparison.Ordinal); // 別の受付のIDを出さない
    }

    private async Task<string> NumberOfAsync(Setup s, string patientId) =>
        (string)(await ScalarAdminAsync("SELECT external_patient_number FROM billing_link.patient_link_current WHERE tenant_id = @t AND patient_id = @p",
            ("t", s.Tenant.Id), ("p", Guid.Parse(patientId))))!;
}
