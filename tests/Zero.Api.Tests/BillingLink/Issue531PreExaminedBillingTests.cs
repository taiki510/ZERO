using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 予診（#531）の完了の定義（リスクA）の失敗の場面：「予診済み」の受付は、会計連携へ送れない（来院の送信・中途データの送信・会計済みの確かめ）。
/// PR #593 のコードレビュー 22f4592 の必須2(b)。チケットの受入条件「診察の開始・記録の確定・会計連携の送信との連動（ADR-0023）を壊さない」。
/// 来院の送信と中途データの送信は、予診済みの受付に確定した記録がないことで拒まれる（状態の比べだけを崩してもこの2つは落ちない）。
/// 状態の比べ（SettlementOperations の予診済みの拒否）を `>= Accepted` のように崩すと落ちるのは、会計済みの確かめの側。出てくる値はすべて架空。
/// </summary>
public sealed class Issue531PreExaminedBillingTests : Issue542Base
{
    private async Task<Browser> NurseAsync(Setup s) => (await LoginStaffAsync(s.Tenant, "test-user-531n", "架空 看護五三一", Role.Nurse)).Browser;

    /// <summary>看護師が聞き取りだけの予診を記録し、受付を「予診済み」にする。</summary>
    private async Task PreExamineAsync(Setup s, string encounterId, string patientId)
    {
        var nurse = await NurseAsync(s);
        var acceptedAt = (await GetEncounterAsync(s.Clerk, encounterId))["acceptedAt"]!.GetValue<DateTimeOffset>();
        var response = await nurse.PostAsync($"{Enc}/{encounterId}/preinterviews", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = patientId,
            ["measuredAt"] = acceptedAt.ToString("O", CultureInfo.InvariantCulture),
            ["measurements"] = new JsonArray(),
            ["interview"] = "架空の聞き取り",
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("pre_examined", await EncounterStatusAsync(encounterId));
    }

    [Fact]
    [Trait("Req", "REQ-105")]
    [Trait("Req", "REQ-501-1")]
    public async Task PI08_a_pre_examined_encounter_of_a_zero_owner_clinic_has_no_finalized_record_so_the_visit_is_not_sent_and_nothing_is_written_or_received()
    {
        // 拒む理由は受付の状態ではなく「確定した記録がない」（予診済みの受付に確定した記録はありえない）
        var s = await SetUpReceptionAsync();
        var p = await PatientAsync(s, 1, NewNumber());
        var e = await EncounterAsync(s, p.PatientId);
        await PreExamineAsync(s, e, p.PatientId);
        var written = await WrittenAsync(s.Tenant);

        var response = await SubmitAsync(s.Clerk, e, p.PatientId);

        await AssertStatusAsync(response, HttpStatusCode.Conflict, "no-finalized-record");
        Assert.Equal(written, await WrittenAsync(s.Tenant));
        Assert.Equal(0, Received(s.Tenant.Id));
        Assert.Equal("pre_examined", await EncounterStatusAsync(e));
    }

    [Fact]
    [Trait("Req", "REQ-105")]
    [Trait("Req", "REQ-510-4")]
    public async Task PI08_a_pre_examined_encounter_linked_to_a_receipt_visit_sends_no_medical_data_without_a_finalized_record_and_is_not_settled_by_its_status()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner); // 結び付け（receipt-visit-link）はレセコンが持ち主の医療機関だけ
        var number = NewNumber();
        var p = await PatientAsync(s, 1, number);
        var today = await DbTodayAsync();
        var e = await EncounterAsync(s, p.PatientId);
        var visit = ReceiptSide(s.Tenant.Id, number, today, p.NameKana, p.BirthDate);
        await AssertStatusAsync(await LinkVisitAsync(s.Clerk, e, p.PatientId, today, visit), HttpStatusCode.OK);
        SettleAtReceipt(s.Tenant.Id, visit, NewInvoice(), null, 3210, 3000, 210);
        await PreExamineAsync(s, e, p.PatientId);

        // 中途データ：確定した記録がなく、診察も終わっていない受付は送らない（どちらの理由で拒んでもよい。状態の比べだけを捉える試験ではない）。
        var mdBefore = await MdWrittenAsync(s.Tenant);
        var md = await SendMdAsync(s.Clerk, e, p.PatientId);
        Assert.Equal(HttpStatusCode.Conflict, md.StatusCode);
        Assert.Contains(await ProblemTypeAsync(md), new[] { Problem("no-finalized-record"), Problem("encounter-not-finished") });
        Assert.Equal(mdBefore, await MdWrittenAsync(s.Tenant));
        Assert.Empty(Md().Received(s.Tenant.Id));

        // 会計済み：レセコンで会計済みでも、予診済みの受付は会計済みにしない（状態で断る。SettlementOperations）。
        var inquiry = await InquireOkAsync542(s.Clerk, e, p.PatientId);
        Assert.Equal("found", SettleState(inquiry));
        var written = await Written542Async(s.Tenant);
        var confirm = await ConfirmSettlementAsync(s.Clerk, e, p.PatientId, InquiryIdOf(inquiry));
        await AssertProblemAsync(confirm, HttpStatusCode.Conflict, "encounter-not-finished");
        Assert.Equal(written, await Written542Async(s.Tenant));
        Assert.Equal("pre_examined", await EncounterStatusAsync(e));
    }
}
