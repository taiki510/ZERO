using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 「診察終了」から戻した後に記録を取消して受付を取り消したとき、予約の「受診済み」を「予約済み」に戻す（#545、RL-24、HZ-161）。
/// 実装より先に、実装者とは別に qa が書いた。設計メモ docs/specs/reception-list-remaining.md の 4.3・5.3、appointments.md 6.2・6.4。
/// 予約と記録の補助（Issue368Base）の上に置く（会計連携の補助とは別の基底なので、戻しの口はここで直接呼ぶ）。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue545AppointmentRevertTests : Issue368Base
{
    private async Task<long> SequenceAsync(string encounterId) =>
        Convert.ToInt64(await ScalarAdminAsync("SELECT last_sequence FROM reception.encounter_state WHERE encounter_id = @e", ("e", Guid.Parse(encounterId))), Inv);

    private async Task RevertOkAsync(Browser browser, string encounterId, string patientId, string from, string to)
    {
        var response = await browser.PostAsync($"{Enc}/{encounterId}/status-reverts", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["fromStatus"] = from, ["toStatus"] = to,
            ["expectedSequence"] = await SequenceAsync(encounterId), ["reason"] = "架空の理由：別の患者の受付で記録を確定した",
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"戻しが {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    private Task<long> InconsistenciesAsync(TestTenant tenant) =>
        CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'reception.appointment_inconsistency_detected'", ("t", tenant.Id));

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-161")]
    public async Task RL24_finalize_then_revert_then_void_then_cancel_returns_the_fulfilled_appointment_to_booked_without_an_inconsistency()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(2));
        var appointment = await TodayAppointmentAsync(s, p.Id, await ServerTodayAsync(s.Clerk));
        var e = await ArriveOkAsync(s.Clerk, p.Id, s, appointment);
        var (recordId, revision) = await DraftAsync(s.Physician, e, p.Id);
        var finalized = await FinalizeRecordAsync(s.Physician, recordId, p.Id, e, revision);
        Assert.Equal(HttpStatusCode.OK, finalized.StatusCode);
        var versionId = (string)(await JsonOf(finalized))!["versionId"]!;
        Assert.Equal("fulfilled", await StatusInDbAsync(appointment));

        await RevertOkAsync(s.Physician, e, p.Id, "examination_finished", "in_examination");
        Assert.Equal("fulfilled", await StatusInDbAsync(appointment)); // 戻しでは変えない（4.3）
        var voided = await s.Physician.PostAsync($"/api/records/{recordId}/void", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p.Id, ["encounterId"] = e, ["versionId"] = versionId,
            ["reason"] = "架空の理由：別の患者の受付に書いた",
        });
        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        var inconsistencies = await InconsistenciesAsync(s.Tenant);

        var response = await CancelAsync(s.Clerk, e, p.Id, "架空の理由：来院していない患者の受付");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(appointment, (string?)(await JsonOf(response))!["restoredAppointmentId"]);
        Assert.Equal("cancelled", await EncounterStatusInDbAsync(e));
        Assert.Equal("booked", await StatusInDbAsync(appointment));
        var last = (await EventRowsAsync(appointment))[^1];
        Assert.Equal("encounter_cancelled", Cause(last));
        Assert.Equal("fulfilled", last["from_status"]);
        Assert.Equal("booked", last["to_status"]);
        Assert.Equal(inconsistencies, await InconsistenciesAsync(s.Tenant));
        Assert.Equal(0L, await LinkViolationsAsync(s.Tenant)); // appointments.md 6.2 の不変条件
    }

    [Theory]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-161")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RL24_cancelling_an_unreverted_accepted_or_in_examination_encounter_still_returns_the_arrived_appointment_to_booked(bool started)
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(3));
        var appointment = await TodayAppointmentAsync(s, p.Id, await ServerTodayAsync(s.Clerk));
        var e = await ArriveOkAsync(s.Clerk, p.Id, s, appointment);
        if (started) Assert.Equal(HttpStatusCode.OK, (await StartAsync(s.Physician, e, p.Id)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, e, p.Id, "架空の理由")).StatusCode);

        Assert.Equal("booked", await StatusInDbAsync(appointment));
        var last = (await EventRowsAsync(appointment))[^1];
        Assert.Equal("arrived", last["from_status"]); // 今のまま（arrived から戻す）
        Assert.Equal(0L, await LinkViolationsAsync(s.Tenant));
    }
}
