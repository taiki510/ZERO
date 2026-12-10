using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #542（M3-13）の受入試験：受付を「会計済み」にする（設計メモ 14.3・14.6・14.8・14.11。M3B-27・31〜33）。
/// 受入条件：医事職員の操作で会計済みにできる／自動は設定で、既定は使わない／照会が受付・患者のものでなければ会計済みにできない／
/// 二重に送っても1回／古い照会では進まない／途中で状態が変わったら進まない（HZ-106・HZ-129）。
/// 実装前の受入テスト。Status=Pending。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue542ConfirmTests : Issue542Base
{
    // ======================= 会計済みにできる（M3B-27、REQ-510 の4） =======================

    [Fact]
    [Trait("Req", "REQ-510-4")]
    public async Task AC2_a_clerk_confirms_after_a_found_inquiry_and_the_encounter_becomes_settled_with_the_transition_pointing_to_the_confirmation()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        await SettledAtReceiptAsync(c, billed: 48217);
        var inquiry = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);
        var audits = await AuditCountAsync(s.Tenant, "billing_link.settlement_confirmed");

        var response = await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, InquiryIdOf(inquiry));
        var text = await response.Content.ReadAsStringAsync(Ct);

        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        Assert.Contains("manual", text, StringComparison.Ordinal);
        Assert.DoesNotContain("48217", text, StringComparison.Ordinal); // 応答に金額・伝票番号を返さない
        await AssertSettledAsync(c.EncounterId);
        Assert.Equal(1, await ConfirmationsAsync(s.Tenant));
        Assert.Equal(1, await ConfirmedInvoicesAsync(s.Tenant));
        Assert.Equal(audits + 1, await AuditCountAsync(s.Tenant, "billing_link.settlement_confirmed"));
        var transition = (string?)await ScalarAdminAsync("""
            SELECT t.cause || '|' || (t.source_id = k.id)::text || '|' || t.changed_by_kind
            FROM reception.encounter_status_change t JOIN billing_link.settlement_confirmation k ON k.encounter_id = t.encounter_id
            WHERE t.encounter_id = @e AND t.to_status = 'settled'
            """, ("e", Guid.Parse(c.EncounterId)));
        Assert.Equal("settlement_confirmed|true|staff", transition);
        // 読みの口にも「会計済み」の印（誰が・いつ・手動）
        var viewed = await ViewOkAsync(s.Clerk, c.EncounterId);
        Assert.Equal("manual", (string?)viewed["confirmation"]!["mode"]);
        Assert.DoesNotContain("confirm", ((JsonArray)viewed["allowedActions"]!).Select(a => (string?)a).ToArray());
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    public async Task AC2_an_encounter_that_is_only_finished_without_sending_medical_data_can_be_settled_too()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner); // 中途データを送らずにレセコンで会計した受付（会計待ちを通らない）
        var r = await Ready431Async(setup: s, owner: ReceiptSystemOwner, person: 1);
        var body = Distinct(1);
        var c = new Case542(r, 1, (string)body["nameKana"]!, DateOnly.ParseExact((string)body["birthDate"]!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("examination_finished", await EncounterStatusAsync(c.EncounterId));
        await SettledAtReceiptAsync(c);

        await SettleOkAsync(c);

        await AssertSettledAsync(c.EncounterId);
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    public async Task AC2_an_encounter_whose_record_is_not_finalized_cannot_be_settled_and_nothing_is_written()
    {
        var s = await SetUpReceptionAsync();
        var (e, p) = await AcceptedOnlyAsync(s, 1);
        var inquiry = await InquireOkAsync542(s.Clerk, e, p.PatientId);
        Assert.Equal("found", SettleState(inquiry));
        var written = await Written542Async(s.Tenant);

        var response = await ConfirmSettlementAsync(s.Clerk, e, p.PatientId, InquiryIdOf(inquiry));

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "encounter-not-finished");
        Assert.Equal(written, await Written542Async(s.Tenant));
        Assert.Equal("accepted", await EncounterStatusAsync(e));
        Assert.DoesNotContain("confirm", ((JsonArray)(await ViewOkAsync(s.Clerk, e))["allowedActions"]!).Select(a => (string?)a).ToArray());
    }

    [Fact]
    [Trait("Req", "REQ-105")]
    public async Task AC2_after_settlement_later_sends_and_corrections_still_succeed_and_the_state_stays_settled()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        await SettledAtReceiptAsync(c);
        await SettleOkAsync(c);

        await SendMdOkAsync(c.R.R);
        await CorrectRecordAsync(c.R, c.R.RecordVersionId);

        await AssertSettledAsync(c.EncounterId);
        Assert.Equal(1, await ConfirmationsAsync(s.Tenant));
    }

    // ======================= 古い照会・状態の変化（M3B-31・32、HZ-106・HZ-129） =======================

    [Fact]
    [Trait("Req", "REQ-510-4")]
    [Trait("Hazard", "HZ-129")]
    public async Task AC3_an_older_inquiry_cannot_settle_only_the_latest_one_can()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        await SettledAtReceiptAsync(c);
        var first = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);
        var second = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId); // 別の画面が照会し直した
        var written = await Written542Async(s.Tenant);

        var stale = await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, InquiryIdOf(first));

        await AssertProblemAsync(stale, HttpStatusCode.Conflict, "settlement-inquiry-stale");
        Assert.Equal(written, await Written542Async(s.Tenant));
        var ok = await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, InquiryIdOf(second));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    [Trait("Hazard", "HZ-106")]
    public async Task AC3_when_the_latest_inquiry_turned_into_patient_mismatch_an_older_found_cannot_settle()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        await SettledAtReceiptAsync(c);
        var found = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);
        Listed(NewNumber(), c.Kana, c.Birth, true, [InvoiceOf(c, NewInvoice())]);
        var mismatch = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);
        Assert.Equal("patient_mismatch", SettleState(mismatch));

        await AssertProblemAsync(await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, InquiryIdOf(found)), HttpStatusCode.Conflict, "settlement-inquiry-stale");
        await AssertProblemAsync(await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, InquiryIdOf(mismatch)), HttpStatusCode.Conflict, "settlement-patient-mismatch");
        Assert.Equal(0, await ConfirmationsAsync(s.Tenant));
        Assert.NotEqual("settled", await EncounterStatusAsync(c.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    [Trait("Hazard", "HZ-106")]
    public async Task AC3_confirming_with_another_patient_in_the_body_is_refused_before_anything_is_written()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        var other = await PatientAsync(s, 2, NewNumber());
        await SettledAtReceiptAsync(c);
        var inquiry = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);
        var written = await Written542Async(s.Tenant);

        var response = await ConfirmSettlementAsync(s.Clerk, c.EncounterId, other.PatientId, InquiryIdOf(inquiry));

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "record-context-mismatch");
        Assert.Equal(written, await Written542Async(s.Tenant));
        Assert.NotEqual("settled", await EncounterStatusAsync(c.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    [Trait("Hazard", "HZ-106")]
    public async Task AC3_after_the_patients_receipt_number_was_moved_confirming_is_refused()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        var someone = await PatientAsync(s, 90, null);
        await SettledAtReceiptAsync(c);
        var inquiry = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);
        await MovePatientLinkAsOwnerAsync(s, c.Number, c.PatientId, NewNumber(), someone.PatientId);

        await AssertProblemAsync(await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, InquiryIdOf(inquiry)), HttpStatusCode.Conflict, "patient-link-changed");
        Assert.Equal(0, await ConfirmationsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    [Trait("Hazard", "HZ-129")]
    public async Task AC3_when_the_receipt_visit_was_cancelled_after_the_found_inquiry_confirming_is_refused()
    {
        var s = await SetUpReceptionAsync();
        // 記録のある受付は取り消せない（encounter-has-records）ので、記録をすべて取消した受付で ZERO の取消の口（12.6）を使う
        var r = await Ready431Async(setup: s, prescriptions: _ => [], person: 1, withAppointment: true);
        var c = new Case542(r, 1, (string)Distinct(1)["nameKana"]!, DateOnly.ParseExact((string)Distinct(1)["birthDate"]!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        RegisterPatientAtReceipt(s.Tenant.Id, c.Number, c.Kana, c.Birth);
        await SettledAtReceiptAsync(c);
        var inquiry = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);
        Assert.Equal("found", SettleState(inquiry));
        await VoidRecordAsync(r, r.RecordVersionId);
        var cancel = await CancelReceiptVisitAsync(c.R);
        Assert.True(cancel.StatusCode == HttpStatusCode.OK, $"レセコンの受付の取消が {(int)cancel.StatusCode} {await cancel.Content.ReadAsStringAsync(Ct)}");

        // ZERO の取消の口は受付も取り消す（12.6）ので、14.6 の4 の最初の判定（受付の取消）で断る。
        // 受付が残ったまま来院だけが取り消される形は、外から作れない（receipt-visit-cancelled の判定は同時に動いたときの備え。実装の試験で確かめる）
        await AssertProblemAsync(await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, InquiryIdOf(inquiry)), HttpStatusCode.Conflict, "encounter-cancelled");
        Assert.Equal(0, await ConfirmationsAsync(s.Tenant));
        Assert.Equal("cancelled", await EncounterStatusAsync(c.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    [Trait("Hazard", "HZ-129")]
    public async Task AC3_when_a_second_encounter_on_the_same_key_appeared_after_the_inquiry_confirming_is_refused_as_stale()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        await SettledAtReceiptAsync(c);
        var inquiry = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);
        await EncounterAsync(s, c.PatientId, sameDayReason: "架空の理由：再度受付");

        await AssertProblemAsync(await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, InquiryIdOf(inquiry)), HttpStatusCode.Conflict, "settlement-inquiry-stale");
        Assert.Equal(0, await ConfirmationsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    public async Task AC3_an_inquiry_of_another_encounter_cannot_be_used_to_settle_this_one()
    {
        var s = await SetUpReceptionAsync();
        var c1 = await CaseAsync(s, 1);
        var c2 = await CaseAsync(s, 2);
        await SettledAtReceiptAsync(c1);
        await SettledAtReceiptAsync(c2);
        var inquiry2 = await InquireOkAsync542(s.Clerk, c2.EncounterId, c2.PatientId);

        var response = await ConfirmSettlementAsync(s.Clerk, c1.EncounterId, c1.PatientId, InquiryIdOf(inquiry2));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await ConfirmationsAsync(s.Tenant));
    }

    // ======================= 二重送信・同時（M3B-32） =======================

    [Fact]
    [Trait("Req", "REQ-510-4")]
    public async Task AC4_the_same_key_again_is_200_and_adds_neither_a_row_nor_an_audit_nor_an_amount()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        await SettledAtReceiptAsync(c, billed: 48217);
        var key = Guid.NewGuid();
        var inquiryId = await SettleOkAsync(c, key);
        var rows = await Written542Async(s.Tenant);
        var audits = await AuditCountAsync(s.Tenant, "billing_link.settlement_confirmed");

        var again = await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, inquiryId, key);
        var text = await again.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.DoesNotContain("48217", text, StringComparison.Ordinal);
        Assert.Equal(rows, await Written542Async(s.Tenant));
        Assert.Equal(audits, await AuditCountAsync(s.Tenant, "billing_link.settlement_confirmed"));
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    public async Task AC4_the_same_key_with_another_inquiry_is_idempotency_key_reused()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        await SettledAtReceiptAsync(c);
        var key = Guid.NewGuid();
        await SettleOkAsync(c, key);
        var newer = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);

        await AssertProblemAsync(await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, InquiryIdOf(newer), key), HttpStatusCode.Conflict, "idempotency-key-reused");
        Assert.Equal(1, await ConfirmationsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    public async Task AC4_a_different_key_after_it_was_settled_is_encounter_already_settled_and_shows_no_amount()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        await SettledAtReceiptAsync(c, billed: 48217);
        var inquiryId = await SettleOkAsync(c);

        var response = await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, inquiryId);
        var text = await response.Content.ReadAsStringAsync(Ct);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "encounter-already-settled");
        Assert.DoesNotContain("48217", text, StringComparison.Ordinal);
        Assert.Equal(1, await ConfirmationsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    public async Task AC4_two_clerks_confirming_at_the_same_time_settle_once_and_the_other_is_already_settled()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        await SettledAtReceiptAsync(c);
        var inquiry = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);

        var responses = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, InquiryIdOf(inquiry))));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        var other = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Contains(Problem("encounter-already-settled"), await other.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(1, await ConfirmationsAsync(s.Tenant));
        Assert.Equal(1, await AdminCountAsync("SELECT count(*) FROM reception.encounter_status_change WHERE encounter_id = @e AND to_status = 'settled'", ("e", Guid.Parse(c.EncounterId))));
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    public async Task AC4_the_same_key_sent_for_two_encounters_at_the_same_time_lets_only_one_through()
    {
        var s = await SetUpReceptionAsync();
        var c1 = await CaseAsync(s, 1);
        var c2 = await CaseAsync(s, 2);
        await SettledAtReceiptAsync(c1);
        await SettledAtReceiptAsync(c2);
        var i1 = await InquireOkAsync542(s.Clerk, c1.EncounterId, c1.PatientId);
        var i2 = await InquireOkAsync542(s.Clerk, c2.EncounterId, c2.PatientId);
        var key = Guid.NewGuid();

        var responses = await Task.WhenAll(
            ConfirmSettlementAsync(s.Clerk, c1.EncounterId, c1.PatientId, InquiryIdOf(i1), key),
            ConfirmSettlementAsync(s.Clerk, c2.EncounterId, c2.PatientId, InquiryIdOf(i2), key));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        var other = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Contains(Problem("idempotency-key-reused"), await other.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(1, await ConfirmationsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    [Trait("Hazard", "HZ-129")]
    public async Task AC4_one_invoice_confirmed_for_two_encounters_at_the_same_time_settles_only_one()
    {
        var s = await SetUpReceptionAsync();
        var c1 = await CaseAsync(s, 1);
        var c2 = await CaseAsync(s, 2);
        var shared = NewInvoice();
        Listed(c1.Number, c1.Kana, c1.Birth, true, [InvoiceOf(c1, shared)]);
        Listed(c2.Number, c2.Kana, c2.Birth, true, [InvoiceOf(c2, shared)]);
        var i1 = await InquireOkAsync542(s.Clerk, c1.EncounterId, c1.PatientId);
        var i2 = await InquireOkAsync542(s.Clerk, c2.EncounterId, c2.PatientId);
        Assert.Equal("found", SettleState(i1));
        Assert.Equal("found", SettleState(i2)); // 2つとも会計済みの前の照会なので、どちらも found

        var responses = await Task.WhenAll(
            ConfirmSettlementAsync(s.Clerk, c1.EncounterId, c1.PatientId, InquiryIdOf(i1)),
            ConfirmSettlementAsync(s.Clerk, c2.EncounterId, c2.PatientId, InquiryIdOf(i2)));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        var other = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
        var text = await other.Content.ReadAsStringAsync(Ct);
        Assert.Contains(Problem("invoice-settled-elsewhere"), text, StringComparison.Ordinal);
        Assert.DoesNotContain(c1.EncounterId, text, StringComparison.Ordinal);
        Assert.DoesNotContain(c2.EncounterId + "\"", text.Replace(Problem("invoice-settled-elsewhere"), ""), StringComparison.Ordinal);
        Assert.Equal(1, await ConfirmationsAsync(s.Tenant));
        Assert.Equal(1, await ConfirmedInvoicesAsync(s.Tenant));
        Assert.Equal(1, await AdminCountAsync("SELECT count(*) FROM reception.encounter_status_change WHERE tenant_id = @t AND to_status = 'settled'", ("t", s.Tenant.Id)));
    }

    // ======================= 設定：自動の「会計済み」（M3B-33、ADR-0014） =======================

    [Fact]
    [Trait("Req", "REQ-510-4")]
    public async Task AC2_by_default_a_found_inquiry_does_not_settle()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        await SettledAtReceiptAsync(c);

        Assert.Equal("found", SettleState(await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId)));

        Assert.NotEqual("settled", await EncounterStatusAsync(c.EncounterId));
        Assert.Equal(0, await ConfirmationsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    public async Task AC2_with_the_setting_on_a_found_inquiry_settles_automatically_by_the_inquiring_clerk()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        await SettledAtReceiptAsync(c);
        await SetSettingAsync(s, SettleOnFoundKey, JsonValue.Create(true));

        Assert.Equal("found", SettleState(await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId)));

        await AssertSettledAsync(c.EncounterId);
        var row = (string?)await ScalarAdminAsync("SELECT mode || '|' || (confirmed_by = @by)::text || '|' || (idempotency_key IS NULL)::text FROM billing_link.settlement_confirmation WHERE encounter_id = @e",
            ("e", Guid.Parse(c.EncounterId)), ("by", s.ClerkStaffId));
        Assert.Equal("automatic|true|true", row);
        Assert.Equal(1, await ConfirmedInvoicesAsync(s.Tenant));
    }

    [Theory]
    [Trait("Req", "REQ-510-4")]
    [Trait("Hazard", "HZ-106")]
    [InlineData("not_found")]
    [InlineData("patient_mismatch")]
    [InlineData("ambiguous")]
    [InlineData("unavailable")]
    public async Task AC2_with_the_setting_on_only_a_found_inquiry_settles(string outcome)
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        await SetSettingAsync(s, SettleOnFoundKey, JsonValue.Create(true));
        switch (outcome)
        {
            case "patient_mismatch": Listed(NewNumber(), c.Kana, c.Birth, true, [InvoiceOf(c, NewInvoice())]); break;
            case "ambiguous": Listed(c.Number, c.Kana, c.Birth, true, [InvoiceOf(c, NewInvoice(), NewInvoice()), InvoiceOf(c, NewInvoice(), NewInvoice())]); break;
            case "unavailable": Respond(FindMethod, "Unknown", "Timeout", null); break;
            default: break; // not_found：レセコンで会計をまだ確定していない
        }

        Assert.Equal(outcome, SettleState(await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId)));

        Assert.NotEqual("settled", await EncounterStatusAsync(c.EncounterId));
        Assert.Equal(0, await ConfirmationsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    public async Task AC2_with_the_setting_on_an_encounter_still_in_examination_only_the_inquiry_is_written()
    {
        var s = await SetUpReceptionAsync();
        var (e, p) = await AcceptedOnlyAsync(s, 1);
        await SetSettingAsync(s, SettleOnFoundKey, JsonValue.Create(true));

        var response = await InquireSettlementAsync(s.Clerk, e, p.PatientId);
        var text = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Contains("autoSettleSkipped", text, StringComparison.Ordinal);
        Assert.Equal("found", await LatestOutcomeAsync(e));
        Assert.Equal("accepted", await EncounterStatusAsync(e));
        Assert.Equal(0, await ConfirmationsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    public async Task AC2_when_the_setting_cannot_be_read_it_is_treated_as_not_used()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        await SettledAtReceiptAsync(c);
        await AddUnreadableSettingAsync(s, SettleOnFoundKey);

        Assert.Equal("found", SettleState(await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId)));

        Assert.NotEqual("settled", await EncounterStatusAsync(c.EncounterId));
    }

    // ---------- 準備 ----------

    /// <summary>receipt_system の医療機関で、受付だけを作り（記録は確定しない）レセコンの受付に結び付け、会計を確定させる。</summary>
    [Fact]
    [Trait("Req", "REQ-510-4")]
    [Trait("Hazard", "HZ-129")]
    public async Task AC3_confirming_on_a_cancelled_encounter_is_refused_as_encounter_cancelled_and_writes_nothing()
    {
        var s = await SetUpReceptionAsync();
        var (e, p) = await AcceptedOnlyAsync(s, 1);
        var inquiry = await InquireOkAsync542(s.Clerk, e, p.PatientId);
        Assert.Equal("found", SettleState(inquiry));
        var cancel = await CancelAsync(s.Clerk, e, p.PatientId, "架空の理由：別の患者で受け付けた"); // レセコンが持ち主の医療機関は ZERO の受付の取消（レセコンの取消はレセコンの側。12.6 の ReceiptSystemOwned）
        Assert.True(cancel.StatusCode == HttpStatusCode.OK, $"受付の取消が {(int)cancel.StatusCode}: {await cancel.Content.ReadAsStringAsync(Ct)}");
        Assert.Equal("cancelled", await EncounterStatusAsync(e));
        var written = await Written542Async(s.Tenant);

        await AssertProblemAsync(await ConfirmSettlementAsync(s.Clerk, e, p.PatientId, InquiryIdOf(inquiry)), HttpStatusCode.Conflict, "encounter-cancelled");

        Assert.Equal(0, await ConfirmationsAsync(s.Tenant));
        Assert.Equal(written, await Written542Async(s.Tenant));
        Assert.Equal("cancelled", await EncounterStatusAsync(e));
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    [Trait("Hazard", "HZ-129")]
    public async Task AC3_inquiring_on_a_cancelled_encounter_is_refused_as_encounter_cancelled_and_writes_no_inquiry()
    {
        var s = await SetUpReceptionAsync();
        var (e, p) = await AcceptedOnlyAsync(s, 1);
        var cancel = await CancelAsync(s.Clerk, e, p.PatientId, "架空の理由：別の患者で受け付けた"); // レセコンが持ち主の医療機関は ZERO の受付の取消（レセコンの取消はレセコンの側。12.6 の ReceiptSystemOwned）
        Assert.True(cancel.StatusCode == HttpStatusCode.OK, $"受付の取消が {(int)cancel.StatusCode}: {await cancel.Content.ReadAsStringAsync(Ct)}");
        var written = await Written542Async(s.Tenant);

        await AssertProblemAsync(await InquireSettlementAsync(s.Clerk, e, p.PatientId), HttpStatusCode.Conflict, "encounter-cancelled");

        Assert.Equal(written, await Written542Async(s.Tenant)); // 照会の行も伝票の行も書かない
        Assert.Equal("cancelled", await EncounterStatusAsync(e));
    }

    private async Task<(string EncounterId, Person429 Patient)> AcceptedOnlyAsync(Setup s, int person)
    {
        await SetOwnerAsync(s, ReceiptSystemOwner); // 結び付け（receipt-visit-link）はレセコンが持ち主の医療機関だけ（設計メモ 6.1）
        var number = NewNumber();
        var p = await PatientAsync(s, person, number);
        var today = await DbTodayAsync();
        var e = await EncounterAsync(s, p.PatientId);
        var visit = ReceiptSide(s.Tenant.Id, number, today, p.NameKana, p.BirthDate);
        await AssertStatusAsync(await LinkVisitAsync(s.Clerk, e, p.PatientId, today, visit), HttpStatusCode.OK);
        SettleAtReceipt(s.Tenant.Id, visit, NewInvoice(), null, 3210, 3000, 210);
        return (e, p);
    }
}
