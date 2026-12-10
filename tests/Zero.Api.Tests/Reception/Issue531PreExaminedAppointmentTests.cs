using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 予診（#531）の完了の定義（リスクA）の失敗の場面：予約から作った受付を「予診済み」にしてから取り消すと、予約が「予約済み」に戻る
/// （PR #593 のコードレビュー 22f4592 の必須2(c)。preinterview.md 6.6・6.7、appointments.md 6.4。ReceptionEndpoints の取消で PreExamined を Accepted と同じ側に扱う所）。
/// 予診のある受付は、予診を取り消すまで受付を取り消せない（PI-10）。出てくる値はすべて架空。
/// </summary>
public sealed class Issue531PreExaminedAppointmentTests : Issue368Base
{
    [Fact]
    [Trait("Req", "REQ-105")]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task PI08_cancelling_a_pre_examined_encounter_made_from_an_appointment_returns_the_appointment_to_booked()
    {
        var s = await SetUpReceptionAsync();
        var (nurse, _) = await LoginStaffAsync(s.Tenant, "test-user-21", "架空 看護一", Role.Nurse);
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        var appointment = await TodayAppointmentAsync(s, p.Id, today);
        var encounterId = await ArriveOkAsync(s.Clerk, p.Id, s, appointment);
        Assert.Equal("arrived", await StatusInDbAsync(appointment));
        var acceptedAt = (await GetEncounterAsync(s.Clerk, encounterId))["acceptedAt"]!.GetValue<DateTimeOffset>();

        var recorded = await nurse.PostAsync($"{Enc}/{encounterId}/preinterviews", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = p.Id,
            ["measuredAt"] = acceptedAt.ToString("O", CultureInfo.InvariantCulture),
            ["measurements"] = new JsonArray(),
            ["interview"] = "架空の聞き取り",
        });
        Assert.Equal(HttpStatusCode.Created, recorded.StatusCode);
        var preinterviewId = (string)(await JsonOf(recorded))!["preinterviewId"]!;
        Assert.Equal("pre_examined", await EncounterStatusInDbAsync(encounterId));
        Assert.Equal("arrived", await StatusInDbAsync(appointment)); // 予診では予約は変わらない

        // 予診が生きている間は取り消せず、予約も変わらない。
        var eventsBefore = await CountEventsAsync(appointment);
        await AssertProblemAsync(await CancelAsync(s.Clerk, encounterId, p.Id, "架空の理由"), HttpStatusCode.Conflict, "encounter-has-records");
        Assert.Equal("arrived", await StatusInDbAsync(appointment));
        Assert.Equal(eventsBefore, await CountEventsAsync(appointment));

        var voided = await nurse.PostAsync($"/api/preinterviews/{preinterviewId}/void", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = p.Id,
            ["encounterId"] = encounterId,
            ["expectedVersionNumber"] = 1,
            ["reason"] = "架空の理由：別の患者の受付に記録した",
        });
        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        Assert.Equal("pre_examined", await EncounterStatusInDbAsync(encounterId));

        var response = await CancelAsync(s.Clerk, encounterId, p.Id, "架空の理由：来院していない患者の受付");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("cancelled", await EncounterStatusInDbAsync(encounterId));
        Assert.Equal("booked", await StatusInDbAsync(appointment));
        var last = (await EventRowsAsync(appointment))[^1];
        Assert.Equal("encounter_cancelled", Cause(last));
        Assert.Equal("arrived", last["from_status"]);
        Assert.Equal("booked", last["to_status"]);
        Assert.Equal(0L, await LinkViolationsAsync(s.Tenant));
    }
}
