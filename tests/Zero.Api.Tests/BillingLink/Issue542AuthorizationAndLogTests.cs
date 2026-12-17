using System.Net;
using System.Text.Json.Nodes;

using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #542（M3-13）の受入試験：権限（医事職員だけが変える）、別の医療機関、入力の不正、形の外れた応答、ログと監査に患者情報・金額を出さない
/// （設計メモ 14.9・14.10・14.11 の M3B-34、REQ-701・REQ-703）。実装前の受入テスト。Status=Pending。
/// </summary>
public sealed class Issue542AuthorizationAndLogTests : Issue542Base
{
    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task AC2_a_physician_and_a_nurse_cannot_inquire_or_settle_and_the_denial_is_recorded_without_calling_the_receipt_system()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        await SettledAtReceiptAsync(c);
        var inquiry = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);
        var (nurse, _) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 看護一", Role.Nurse);
        var written = await Written542Async(s.Tenant);
        var calls = CallsOf(FindMethod);
        var denials = await DenialsAsync(s.Tenant);

        foreach (var who in new[] { s.Physician, nurse })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await InquireSettlementAsync(who, c.EncounterId, c.PatientId)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await ConfirmSettlementAsync(who, c.EncounterId, c.PatientId, InquiryIdOf(inquiry))).StatusCode);
        }

        Assert.Equal(written, await Written542Async(s.Tenant));
        Assert.Equal(calls, CallsOf(FindMethod));
        Assert.Equal(denials + 4, await DenialsAsync(s.Tenant));
        Assert.NotEqual("settled", await EncounterStatusAsync(c.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task AC1_a_physician_and_a_nurse_can_read_the_result_but_see_no_inquire_or_confirm_action_and_the_view_is_audited()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        await SettledAtReceiptAsync(c, billed: 48217);
        await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);
        var (nurse, _) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 看護一", Role.Nurse);
        var views = await AuditCountAsync(s.Tenant, "billing_link.settlement_viewed");

        foreach (var who in new[] { s.Physician, nurse })
        {
            var viewed = await ViewOkAsync(who, c.EncounterId);
            Assert.Equal("found", SettleState(viewed));
            Assert.Equal(48217, (long?)InvoicesOf(viewed).Single()!["billed"]!["yen"]);
            var actions = ((JsonArray)viewed["allowedActions"]!).Select(a => (string?)a).ToArray();
            Assert.DoesNotContain("inquire", actions);
            Assert.DoesNotContain("confirm", actions);
        }

        Assert.Equal(views + 2, await AuditCountAsync(s.Tenant, "billing_link.settlement_viewed"));
        var clerkActions = ((JsonArray)(await ViewOkAsync(s.Clerk, c.EncounterId))["allowedActions"]!).Select(a => (string?)a).ToArray();
        Assert.Contains("inquire", clerkActions);
        Assert.Contains("confirm", clerkActions);
    }

    [Fact]
    [Trait("Req", "REQ-702")]
    public async Task AC1_unauthenticated_requests_are_401()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        var anonymous = NewBrowser();

        Assert.Equal(HttpStatusCode.Unauthorized, (await InquireSettlementAsync(anonymous, c.EncounterId, c.PatientId)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ConfirmSettlementAsync(anonymous, c.EncounterId, c.PatientId, Guid.NewGuid().ToString())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ViewSettlementAsync(anonymous, c.EncounterId)).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task AC1_another_clinics_encounter_and_inquiry_are_404_and_nothing_is_written_or_sent()
    {
        var a = await SetUpReceptionAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var ca = await CaseAsync(a, 1);
        var cb = await CaseAsync(b, 1);
        await SettledAtReceiptAsync(ca);
        await SettledAtReceiptAsync(cb);
        var inquiryA = await InquireOkAsync542(a.Clerk, ca.EncounterId, ca.PatientId);
        var writtenA = await Written542Async(a.Tenant);
        var writtenB = await Written542Async(b.Tenant);
        var calls = CallsOf(FindMethod);

        Assert.Equal(HttpStatusCode.NotFound, (await InquireSettlementAsync(b.Clerk, ca.EncounterId, ca.PatientId)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ViewSettlementAsync(b.Clerk, ca.EncounterId)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ConfirmSettlementAsync(b.Clerk, ca.EncounterId, ca.PatientId, InquiryIdOf(inquiryA))).StatusCode);
        // 自分の受付に、別の医療機関の照会の ID を使う
        Assert.Equal(HttpStatusCode.NotFound, (await ConfirmSettlementAsync(b.Clerk, cb.EncounterId, cb.PatientId, InquiryIdOf(inquiryA))).StatusCode);

        Assert.Equal(calls, CallsOf(FindMethod));
        Assert.Equal(writtenA, await Written542Async(a.Tenant));
        Assert.Equal(writtenB, await Written542Async(b.Tenant));
        Assert.NotEqual("settled", await EncounterStatusAsync(ca.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task AC1_another_clinics_result_never_appears_in_this_clinics_view()
    {
        var a = await SetUpReceptionAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var ca = await CaseAsync(a, 1);
        var cb = await CaseAsync(b, 1); // 同じ架空の患者（同じカナ・生年月日）の別の医療機関の受付
        await SettledAtReceiptAsync(ca, billed: 48217);
        await InquireOkAsync542(a.Clerk, ca.EncounterId, ca.PatientId);

        var viewed = await ViewOkAsync(b.Clerk, cb.EncounterId);

        Assert.Equal("none", SettleState(viewed));
        IdentifierNoise.AssertNumberNotShown("48217", viewed.ToJsonString()); // GUID・日付と重なっても落ちない（#705）
        Assert.Equal(0, await InquiriesAsync(b.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-702")]
    public async Task AC1_malformed_ids_and_bodies_are_400_and_nothing_is_written()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        await SettledAtReceiptAsync(c);
        var inquiry = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);
        var written = await Written542Async(s.Tenant);

        Assert.Equal(HttpStatusCode.BadRequest, (await InquireSettlementAsync(s.Clerk, "not-a-guid", c.PatientId)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await InquireSettlementAsync(s.Clerk, c.EncounterId, "not-a-guid")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Clerk.PostAsync($"{Enc}/{c.EncounterId}/settlement-inquiries", new JsonObject())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, "not-a-guid")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Clerk.PostAsync($"{Enc}/{c.EncounterId}/settlement-confirmations",
            new JsonObject { ["patientId"] = c.PatientId, ["inquiryId"] = InquiryIdOf(inquiry) })).StatusCode); // 二重送信の鍵がない
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Clerk.PostAsync($"{Enc}/{c.EncounterId}/settlement-confirmations",
            new JsonObject { ["patientId"] = c.PatientId, ["inquiryId"] = InquiryIdOf(inquiry), ["idempotencyKey"] = "nil" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await InquireSettlementAsync(s.Clerk, Guid.NewGuid().ToString(), c.PatientId)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, Guid.NewGuid().ToString())).StatusCode);

        Assert.Equal(written, await Written542Async(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-510-3")]
    [Trait("Hazard", "HZ-130")]
    public async Task AC1_an_adapter_that_throws_is_unavailable_and_its_message_is_not_logged_or_shown()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        var leak = NewNumber();
        Next(FindMethod, (_, _, _) => throw new InvalidOperationException($"相手の内部エラー {leak}"));

        var response = await InquireSettlementAsync(s.Clerk, c.EncounterId, c.PatientId);
        var text = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("unavailable", SettleState(SettlementOf(JsonNode.Parse(text)!)));
        Assert.DoesNotContain(leak, text, StringComparison.Ordinal);
        AssertNoWordInLogs(leak);
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task AC1_logs_and_audit_rows_never_carry_the_receipt_patient_number_invoice_numbers_or_amounts()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        var invoice = await SettledAtReceiptAsync(c, billed: 48217, paid: 40001, unpaid: 8216);
        var foreignNumber = NewNumber();
        var foreignInvoice = NewInvoice();
        await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);
        Listed(foreignNumber, c.Kana, c.Birth, true, [InvoiceOf(c, foreignInvoice, null, 99991, 99991, 0)]);
        await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId); // patient_mismatch
        await SettleOkAsync(c);
        await ViewOkAsync(s.Physician, c.EncounterId);
        await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, Guid.NewGuid().ToString()); // 拒否

        AssertNoWordInLogs(c.Number, invoice, foreignNumber, foreignInvoice, "48217", "40001", "8216", "99991");
        var audit = (string?)await ScalarAdminAsync("""
            SELECT coalesce(string_agg(e::text, ' '), '') FROM audit.audit_entry e
            WHERE e.tenant_id = @t AND e.action LIKE 'billing_link.settlement%'
            """, ("t", s.Tenant.Id));
        Assert.False(string.IsNullOrEmpty(audit), "監査が残っていない");        foreach (var secret in new[] { c.Number, invoice, foreignNumber, foreignInvoice })
            Assert.DoesNotContain(secret, audit, StringComparison.Ordinal); // 英字で始まる長い番号は、部分一致のままでも偶然には重ならない
        // 金額（数字だけ）は、監査の行のハッシュの16進・日付・GUID の数字の並びと偶然重なるので、値として出ていないかを見る
        // （2026-12-17 の main の CI で、ハッシュの中の「48217」で落ちた。#705）
        foreach (var amount in new[] { "48217", "40001", "99991" })
            IdentifierNoise.AssertNumberNotShown(amount, audit, "監査の行");
        Assert.True(await AuditCountAsync(s.Tenant, "billing_link.settlement_inquired") >= 2);
        Assert.Equal(1, await AuditCountAsync(s.Tenant, "billing_link.settlement_patient_mismatch"));
    }
}
