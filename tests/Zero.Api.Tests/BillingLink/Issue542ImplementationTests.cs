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
        Assert.DoesNotContain("48217", text, StringComparison.Ordinal);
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
}
