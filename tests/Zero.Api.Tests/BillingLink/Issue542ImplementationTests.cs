using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 会計の結果と「会計済み」（#542、billing-link-m3.md 14節）の、実装の PR で足した試験（受入テストとは別）。
/// 受入テストの準備は ZERO が持ち主の医療機関で模擬の相手に患者の識別情報を登録しないので、found の流れはここで、患者の台帳に登録して確かめる
/// （<see cref="SettlementMockMeans.RegisterPatient"/>）。あわせて、臨床安全の確かめの推奨（取消の受付の照会で部品を呼ばない）と、
/// セキュリティの申し送り（部品が負の金額を返したら DB の CHECK の 500 でなく「取得できなかった」の行にする）を確かめる。
/// </summary>
[Trait("Issue", "542")]
public sealed class Issue542ImplementationTests : Issue542Base
{
    private async Task<Case542> RegisteredCaseAsync(Setup s, int person)
    {
        var c = await CaseAsync(s, person);
        SettlementMockMeans.RegisterPatient(AdapterObject(), s.Tenant.Id, c.Number, c.Kana, c.Birth);
        return c;
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    [Trait("Hazard", "HZ-129")]
    public async Task AC2_found_then_confirm_settles_the_encounter_with_the_transition_pointing_to_the_confirmation_and_no_amount_in_the_reply()
    {
        var s = await SetUpReceptionAsync();
        var c = await RegisteredCaseAsync(s, 1);
        SettlementMockMeans.Settle(AdapterObject(), s.Tenant.Id, await VisitRefOfAsync(c.R), billed: 48217, paid: 48217, unpaid: 0);

        var inquiry = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);
        Assert.Equal("found", SettleState(inquiry));
        Assert.Equal(48217, (long?)InvoicesOf(inquiry)[0]!["billed"]!["yen"]);
        Assert.Contains("confirm", inquiry["allowedActions"]!.AsArray().Select(a => (string?)a));

        var response = await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, InquiryIdOf(inquiry));
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        IdentifierNoise.AssertNumberNotShown("48217", text); // GUID・日付と重なっても落ちない（#705）
        Assert.Equal("manual", (string?)JsonNode.Parse(text)!["confirmation"]!["mode"]);
        await AssertSettledAsync(c.EncounterId);

        var source = await ScalarAdminAsync("""
            SELECT source_id FROM reception.encounter_status_change WHERE encounter_id = @e AND to_status = 'settled' AND cause = 'settlement_confirmed'
            """, ("e", Guid.Parse(c.EncounterId)));
        var confirmation = await ScalarAdminAsync($"SELECT id FROM {ConfirmationTable} WHERE encounter_id = @e", ("e", Guid.Parse(c.EncounterId)));
        Assert.NotNull(confirmation);
        Assert.Equal(confirmation, source);
        Assert.Equal(1, await AuditCountAsync(s.Tenant, "billing_link.settlement_confirmed"));

        // 会計済みの後の読み：confirm は出さない（照会はできる）
        var viewed = await ViewOkAsync(s.Clerk, c.EncounterId);
        Assert.DoesNotContain("confirm", viewed["allowedActions"]!.AsArray().Select(a => (string?)a));
        Assert.NotNull(viewed["confirmation"]);
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    [Trait("Hazard", "HZ-129")]
    public async Task AC3_inquiring_on_a_cancelled_encounter_does_not_call_the_receipt_system()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var number = NewNumber();
        var p = await PatientAsync(s, 1, number);
        var today = await DbTodayAsync();
        var e = await EncounterAsync(s, p.PatientId);
        var visit = ReceiptSide(s.Tenant.Id, number, today, p.NameKana, p.BirthDate);
        await AssertStatusAsync(await LinkVisitAsync(s.Clerk, e, p.PatientId, today, visit), HttpStatusCode.OK);
        SettlementMockMeans.Settle(AdapterObject(), s.Tenant.Id, visit);
        await AssertStatusAsync(await CancelAsync(s.Clerk, e, p.PatientId, "架空の理由：別の患者で受け付けた"), HttpStatusCode.OK);
        var calls = CallsOf(FindMethod);
        var written = await Written542Async(s.Tenant);

        await AssertProblemAsync(await InquireSettlementAsync(s.Clerk, e, p.PatientId), HttpStatusCode.Conflict, "encounter-cancelled");

        Assert.Equal(calls, CallsOf(FindMethod));
        Assert.Equal(written, await Written542Async(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-510-3")]
    [Trait("Hazard", "HZ-130")]
    public async Task AC1_a_negative_billed_amount_from_the_adapter_is_unavailable_not_a_server_error()
    {
        var s = await SetUpReceptionAsync();
        var c = await RegisteredCaseAsync(s, 1);
        Listed(c.Number, c.Kana, c.Birth, true, [InvoiceOf(c, NewInvoice(), billed: -1, paid: 0, unpaid: 0)]);

        var settlement = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);

        Assert.Equal("unavailable", SettleState(settlement));
        Assert.Equal("malformed_response", (string?)settlement["cause"]);
        Assert.Empty(InvoicesOf(settlement));
        Assert.Equal(0, await InvoiceRowsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    [Trait("Hazard", "HZ-129")]
    public async Task AC2_with_the_setting_on_a_found_inquiry_settles_automatically_and_the_encounter_list_shows_settled()
    {
        var s = await SetUpReceptionAsync();
        var c = await RegisteredCaseAsync(s, 1);
        await SetSettingAsync(s, SettleOnFoundKey, JsonValue.Create(true));
        SettlementMockMeans.Settle(AdapterObject(), s.Tenant.Id, await VisitRefOfAsync(c.R));

        var settlement = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);

        Assert.Equal("found", SettleState(settlement));
        Assert.Equal("automatic", (string?)settlement["confirmation"]!["mode"]);
        await AssertSettledAsync(c.EncounterId);
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    [Trait("Hazard", "HZ-129")]
    [Trait("Hazard", "HZ-123")]
    public async Task AC3_when_only_the_receipt_visit_is_cancelled_and_the_encounter_remains_confirming_and_inquiring_are_409_receipt_visit_cancelled()
    {
        // 受付が残ったまま来院だけが取り消される形（12.6 の最後の形）：取消の送信のトランザクション1と2の間に記録ができると、
        // 結果は cancelled で残り、ZERO の受付は取消にならない。受入テストでは作れない形なので、ここで作る（14.6 の4、照会の手順2）。
        var s = await SetUpReceptionAsync();
        var r = await Ready431Async(setup: s, prescriptions: _ => [], person: 1, withAppointment: true);
        var c = new Case542(r, 1, (string)Distinct(1)["nameKana"]!, DateOnly.ParseExact((string)Distinct(1)["birthDate"]!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        SettlementMockMeans.RegisterPatient(AdapterObject(), s.Tenant.Id, c.Number, c.Kana, c.Birth);
        await SettledAtReceiptAsync(c);
        var inquiry = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);
        Assert.Equal("found", SettleState(inquiry));
        await VoidRecordAsync(r, r.RecordVersionId);

        var held = Hold("CancelVisitAsync");
        var cancelling = CancelReceiptVisitAsync(r);
        await held.EnteredAsync(cancelling);
        await SecondRecordAsync(r); // トランザクション1の後・2の前に、同じ受付に記録を書いて確定する
        held.Release();
        var cancelled = await AssertStatusAsync(await cancelling, HttpStatusCode.Conflict, "encounter-has-records");
        Assert.True((bool?)cancelled?["receiptVisitCancelled"] ?? false, "前提：レセコンの受付だけが取り消された形になっていない");
        Assert.Equal("awaiting_billing", await EncounterStatusAsync(c.EncounterId)); // 前提：受付は残り、記録は確定済み（encounter-not-finished で先に断られない）

        var calls = CallsOf(FindMethod);
        var written = await Written542Async(s.Tenant);

        // 会計済み：照会の後にレセコンの受付を取り消したので断る（SettlementOperations の 14.6 の手順4）
        await AssertProblemAsync(await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, InquiryIdOf(inquiry)), HttpStatusCode.Conflict, "receipt-visit-cancelled");
        // 照会：取り消したレセコンの受付に問い合わせない（照会の手順2。部品を呼ばない）
        await AssertProblemAsync(await InquireSettlementAsync(s.Clerk, c.EncounterId, c.PatientId), HttpStatusCode.Conflict, "receipt-visit-cancelled");

        Assert.Equal(calls, CallsOf(FindMethod));
        Assert.Equal(written, await Written542Async(s.Tenant));
        Assert.Equal(0, await ConfirmationsAsync(s.Tenant));
        Assert.Equal("awaiting_billing", await EncounterStatusAsync(c.EncounterId));
    }
    /// <summary>
    /// 受付一覧の行の会計連携（billing-link-m3.md 14.9。画面の「会計確定済み」の根拠）：最新の照会の結果と照会日時だけを返し、金額・伝票番号を返さない。
    /// 照会がなければ null。最新の照会（seq が最大）が found でなくなれば、一覧も found でなくなる。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-502-3")]
    [Trait("Hazard", "HZ-129")]
    public async Task AC1_the_reception_list_row_carries_only_the_latest_inquiry_state_and_time_without_amounts()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        Assert.Null((await ListRowAsync(s, c.EncounterId))["billing"]!["settlement"]);

        var invoice = NewInvoice();
        Listed(c.Number, c.Kana, c.Birth, true, [InvoiceOf(c, invoice, billed: 48217, paid: 48000, unpaid: 217)]);
        var inquiry = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);
        Assert.Equal("found", SettleState(inquiry));

        var list = await AssertStatusAsync(await s.Clerk.GetAsync("/api/encounters"), HttpStatusCode.OK);
        var row = list!["items"]!.AsArray().Single(i => (string?)i!["encounterId"] == c.EncounterId)!;
        var settlement = row["billing"]!["settlement"]!.AsObject();
        Assert.Equal(["inquiredAt", "state"], settlement.Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.Equal("found", (string?)settlement["state"]);
        Assert.Equal((string?)inquiry["inquiredAt"], (string?)settlement["inquiredAt"]);
        var text = list.ToJsonString();
        IdentifierNoise.AssertNumberNotShown("48217", text); // GUID・日付と重なっても落ちない（#705）
        Assert.DoesNotContain(invoice, text, StringComparison.Ordinal);

        // 次の照会で決められなくなった（伝票の組が2つ）：一覧も最新の結果に変わる（古い found を残さない）。
        Listed(c.Number, c.Kana, c.Birth, true, [InvoiceOf(c, NewInvoice(), group: NewInvoice()), InvoiceOf(c, NewInvoice(), group: NewInvoice())]);
        Assert.Equal("ambiguous", SettleState(await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId)));
        Assert.Equal("ambiguous", (string?)(await ListRowAsync(s, c.EncounterId))["billing"]!["settlement"]!["state"]);
    }

    private static async Task<JsonNode> ListRowAsync(Setup s, string encounterId)
    {
        var list = await AssertStatusAsync(await s.Clerk.GetAsync("/api/encounters"), HttpStatusCode.OK);
        return list!["items"]!.AsArray().Single(i => (string?)i!["encounterId"] == encounterId)!;
    }
}
