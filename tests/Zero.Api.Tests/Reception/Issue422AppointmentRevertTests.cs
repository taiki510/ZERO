using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 記録がすべて取消された「診察終了」の受付を取り消したとき、予約の「受診済み」を「予約済み」に戻す（#422、リスクA。H1、HZ-204・HZ-108）。実装より先に qa が書いた。
/// 設計メモ docs/specs/record-corrections.md の 3.1・6.6（fulfilled → booked の出来事 encounter_cancelled）、appointments.md 6.2 の不変条件・6.4。
/// 予約と受付の補助（Issue368Base）の上に置く（記録の補助とは別の基底なので、取消の API はここで直接呼ぶ）。
/// </summary>
public sealed class Issue422AppointmentRevertTests : Issue368Base
{
    private static async Task<(string RecordId, string VersionId)> FinalizedAsync(Browser physician, string encounterId, string patientId)
    {
        var (recordId, revision) = await DraftAsync(physician, encounterId, patientId);
        var response = await FinalizeRecordAsync(physician, recordId, patientId, encounterId, revision);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (recordId, (string)(await JsonOf(response))!["versionId"]!);
    }

    private static Task<HttpResponseMessage> VoidAsync(Browser physician, string recordId, string patientId, string encounterId, string versionId) =>
        physician.PostAsync($"/api/records/{recordId}/void", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["versionId"] = versionId,
            ["reason"] = "架空の理由：別の患者の受付に書いた",
        });

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ204_HZ108_cancelling_a_finished_encounter_whose_records_are_all_voided_returns_the_fulfilled_appointment_to_booked()
    {
        var s = await SetUpReceptionAsync();
        var p1b = await RegisterOkAsync(s.Clerk, Person(2));
        var today = await ServerTodayAsync(s.Clerk);
        var appointment = await TodayAppointmentAsync(s, p1b.Id, today);
        var encounterId = await ArriveOkAsync(s.Clerk, p1b.Id, s, appointment);
        var (recordId, versionId) = await FinalizedAsync(s.Physician, encounterId, p1b.Id);
        Assert.Equal("fulfilled", await StatusInDbAsync(appointment)); // 記録の確定で受診済み（appointments.md 6.5）

        // 取消だけでは予約も受付も変わらない（3.1）
        Assert.Equal(HttpStatusCode.OK, (await VoidAsync(s.Physician, recordId, p1b.Id, encounterId, versionId)).StatusCode);
        Assert.Equal("fulfilled", await StatusInDbAsync(appointment));
        Assert.Equal("examination_finished", await EncounterStatusInDbAsync(encounterId));

        var response = await CancelAsync(s.Clerk, encounterId, p1b.Id, "架空の理由：来院していない患者の受付");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(appointment, (string?)(await JsonOf(response))!["restoredAppointmentId"]);
        Assert.Equal("cancelled", await EncounterStatusInDbAsync(encounterId));
        Assert.Equal("booked", await StatusInDbAsync(appointment));
        var events = await EventRowsAsync(appointment);
        var last = events[^1];
        Assert.Equal("encounter_cancelled", Cause(last));
        Assert.Equal("fulfilled", last["from_status"]);
        Assert.Equal("booked", last["to_status"]);
        Assert.True(last["encounter_id"] is null || last["encounter_id"] is System.DBNull); // appointments.md 6.4・289行：戻す出来事（booked）は受付を持たない（CHECK ck_appointment_event_encounter）。受付との結び付きは restoredAppointmentId と受付の遷移で確かめる
        Assert.Equal(0L, await LinkViolationsAsync(s.Tenant)); // appointments.md 6.2 の不変条件は保たれる
    }

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task HZ204_a_fulfilled_appointment_whose_encounter_still_has_a_live_record_is_not_changed_by_a_refused_cancel()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        var appointment = await TodayAppointmentAsync(s, p.Id, today);
        var encounterId = await ArriveOkAsync(s.Clerk, p.Id, s, appointment);
        await FinalizedAsync(s.Physician, encounterId, p.Id);
        var eventsBefore = await CountEventsAsync(appointment);

        var response = await CancelAsync(s.Clerk, encounterId, p.Id, "架空の理由");

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "encounter-has-records");
        Assert.Equal("fulfilled", await StatusInDbAsync(appointment));
        Assert.Equal(eventsBefore, await CountEventsAsync(appointment));
    }
}
