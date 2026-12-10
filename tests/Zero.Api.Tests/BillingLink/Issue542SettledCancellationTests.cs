using System.Net;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 会計済みの受付の取消（#542 の PR #592 のレビューの必須1。billing-link-m3.md 14.3）。
/// 会計済みにした後に記録をすべて取り消しても、受付の取消の口・レセコンの受付の取消の口のどちらでも 409 <c>encounter-settled</c> で、何も書かず部品も呼ばない
/// （書き出しの遷移の一覧に settled → cancelled はなく、取り消すと書き出しが取り込めなくなる。戻すのは M3-16 の手での戻し）。
/// </summary>
[Trait("Issue", "542")]
public sealed class Issue542SettledCancellationTests : Issue542Base
{
    /// <summary>処方のない受付を作って記録を確定し、レセコンで会計を確定させ、会計済みにしてから、記録をすべて取り消す。</summary>
    private async Task<Case542> SettledWithoutLiveRecordsAsync(string owner, bool withAppointment = false)
    {
        var s = await SetUpReceptionAsync();
        if (owner == ReceiptSystemOwner) await SetOwnerAsync(s, ReceiptSystemOwner);
        var r = await Ready431Async(setup: s, owner: owner, prescriptions: _ => [], person: 1, withAppointment: withAppointment);
        var body = Distinct(1);
        var kana = (string)body["nameKana"]!;
        var birth = DateOnly.ParseExact((string)body["birthDate"]!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        RegisterPatientAtReceipt(s.Tenant.Id, r.R.Number, kana, birth);
        var c = new Case542(r, 1, kana, birth);
        await SettledAtReceiptAsync(c);
        await SettleOkAsync(c);
        await AssertSettledAsync(c.EncounterId);

        await VoidRecordAsync(r, r.RecordVersionId); // 14.3：記録の取消は会計済みの後も止めない
        return c;
    }

    private Task<long> StatusChangesAsync(string encounterId) =>
        AdminCountAsync("SELECT count(*) FROM reception.encounter_status_change WHERE encounter_id = @e", ("e", Guid.Parse(encounterId)));

    [Fact]
    [Trait("Req", "REQ-510-4")]
    public async Task AC2_a_settled_encounter_whose_records_are_all_voided_cannot_be_cancelled_by_the_receipt_visit_cancellation_and_nothing_is_sent()
    {
        var c = await SettledWithoutLiveRecordsAsync(ZeroOwner, withAppointment: true);
        var changes = await StatusChangesAsync(c.EncounterId);
        var cancellations = await KindCountAsync(c.S.Tenant, "visit_cancellation");
        var appointment = await AppointmentStatusAsync(c.R.AppointmentId!);

        var response = await CancelReceiptVisitAsync(c.R);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "encounter-settled");
        Assert.Equal(0, CallsOf("CancelVisitAsync"));
        Assert.Equal("settled", await EncounterStatusAsync(c.EncounterId));
        Assert.Equal(changes, await StatusChangesAsync(c.EncounterId));
        Assert.Equal(cancellations, await KindCountAsync(c.S.Tenant, "visit_cancellation"));
        Assert.Equal(appointment, await AppointmentStatusAsync(c.R.AppointmentId!));
        Assert.Equal(1, await ConfirmationsAsync(c.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    public async Task AC2_a_settled_encounter_whose_records_are_all_voided_cannot_be_cancelled_by_the_encounter_cancellation_when_zero_owns_the_receipt_visit()
    {
        var c = await SettledWithoutLiveRecordsAsync(ZeroOwner);
        var changes = await StatusChangesAsync(c.EncounterId);

        var response = await CancelAsync(c.S.Clerk, c.EncounterId, c.PatientId, "架空の理由：別の患者で受け付けた");

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "encounter-settled");
        Assert.Equal("settled", await EncounterStatusAsync(c.EncounterId));
        Assert.Equal(changes, await StatusChangesAsync(c.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    public async Task AC2_a_settled_encounter_whose_records_are_all_voided_cannot_be_cancelled_by_the_encounter_cancellation_when_the_receipt_system_owns_the_visit()
    {
        var c = await SettledWithoutLiveRecordsAsync(ReceiptSystemOwner);
        var changes = await StatusChangesAsync(c.EncounterId);

        var response = await CancelAsync(c.S.Clerk, c.EncounterId, c.PatientId, "架空の理由：別の患者で受け付けた");

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "encounter-settled");
        Assert.Equal("settled", await EncounterStatusAsync(c.EncounterId));
        Assert.Equal(changes, await StatusChangesAsync(c.EncounterId));
    }
}
