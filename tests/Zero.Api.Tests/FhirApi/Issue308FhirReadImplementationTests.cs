using System.Net;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 実装の PR で足した試験（#308）。受入テスト（PR #411）のうち、準備の段で落ちて変換そのものに届かないもの（同じ日・同じ診療科の2件目の受付に
/// 同日の理由を付けていない T-A1・T-A4、医療機関 A にも同じ番号の患者を作っている T-Z1、2桁の患者番号を監査の行の全文から探す T-L3）と同じ中身を、
/// 準備を直した形で確かめる。受入テストそのものは変えず、食い違いは PR に書いて qa に返す。架空のデータだけ。
/// </summary>
[Trait("Issue", "308")]
public sealed class Issue308FhirReadImplementationTests : FhirApiTestBase
{
    /// <summary>予約から受付（同じ日・同じ診療科の2件目でも通るよう、同日の理由を付ける）。</summary>
    private static async Task<string> ArriveWithReasonAsync(Browser browser, string patientId, Setup s, string appointmentId)
    {
        var body = ArriveBody(patientId, s, appointmentId);
        body["sameDayReason"] = "架空の同日の理由";
        var response = await CreateAsync(browser, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (string)(await JsonOf(response))!["encounterId"]!;
    }

    [Fact]
    [Trait("Req", "T-A1")]
    public async Task AC4_each_appointment_state_maps_one_to_one_and_noshow_and_cancelled_are_different_values()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        var booked = await TodayAppointmentAsync(s, p1.Id, today, "00:00");
        var arrived = await TodayAppointmentAsync(s, p1.Id, today, "00:15");
        await ArriveOkAsync(s.Clerk, p1.Id, s, arrived);
        var fulfilled = await TodayAppointmentAsync(s, p1.Id, today, "00:30");
        await FinalizeOkAsync(s.Physician, await ArriveWithReasonAsync(s.Clerk, p1.Id, s, fulfilled), p1.Id);
        var noShow = await TodayAppointmentAsync(s, p1.Id, today, "00:45");
        Assert.Equal(HttpStatusCode.OK, (await NoShowAsync(s.Clerk, noShow, p1.Id, 1)).StatusCode);
        var cancelled = await TodayAppointmentAsync(s, p1.Id, today, "01:00");
        Assert.Equal(HttpStatusCode.OK, (await CancelApptAsync(s.Clerk, cancelled, p1.Id, 1)).StatusCode);

        var result = await AppointmentsAsync(s.Clerk, p1.Id, P("date", $"ge{Iso(today)}"));

        Assert.Equal(200, result.Status);
        Assert.Equal([booked, arrived, fulfilled, noShow, cancelled], result.Resources.Select(r => (string)r["id"]!));
        Assert.Equal(["booked", "arrived", "fulfilled", "noshow", "cancelled"], result.Resources.Select(r => (string)r["status"]!));
        Assert.Null(ResourceWithId(result, noShow)["cancelationReason"]);
        Assert.Equal("pat", (string?)ResourceWithId(result, cancelled)["cancelationReason"]!["coding"]![0]!["code"]);

        var onlyNoShowOrCancelled = await AppointmentsAsync(s.Clerk, p1.Id, P("status", "noshow,cancelled"));
        Assert.Equal(new[] { noShow, cancelled }.Order(StringComparer.Ordinal), onlyNoShowOrCancelled.Resources.Select(r => (string)r["id"]!).Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Req", "T-A4")]
    public async Task AC4_only_encounters_made_from_an_appointment_reference_it_even_when_cancelled_and_cancelled_encounters_are_entered_in_error()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        var a1 = await TodayAppointmentAsync(s, p1.Id, today, "00:00");
        var a2 = await TodayAppointmentAsync(s, p1.Id, today, "00:30");
        var fromA1 = await ArriveOkAsync(s.Clerk, p1.Id, s, a1);
        var fromA2Cancelled = await ArriveWithReasonAsync(s.Clerk, p1.Id, s, a2);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, fromA2Cancelled, p1.Id, "架空の取消の理由ＥＮＣ")).StatusCode);
        var walkIn = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s, s.Diabetes, sameDayReason: "架空の同日の理由", acknowledged: true));

        var appointments = await AppointmentsAsync(s.Clerk, p1.Id, P("date", $"ge{Iso(today)}"));
        Assert.All(appointments.Resources, a => Assert.Equal((string)a["id"]!, IdentifierValue(a, AppointmentSystem)));

        var encounters = await EncountersAsync(s.Clerk, p1.Id, P("date", $"ge{Iso(today)}"));
        Assert.Equal(3, encounters.Resources.Count);
        var e1 = ResourceWithId(encounters, fromA1);
        Assert.Equal($"Appointment/{a1}", (string?)e1["appointment"]![0]!["reference"]);
        Assert.Equal("arrived", (string?)e1["status"]);
        Assert.Equal("AMB", (string?)e1["class"]!["code"]);
        Assert.EndsWith("+09:00", (string?)e1["period"]!["start"], StringComparison.Ordinal);
        var e2 = ResourceWithId(encounters, fromA2Cancelled);
        Assert.Equal("entered-in-error", (string?)e2["status"]);
        Assert.Equal($"Appointment/{a2}", (string?)e2["appointment"]![0]!["reference"]);
        var e3 = ResourceWithId(encounters, walkIn);
        Assert.Null(e3["appointment"]);
        // FHIR R4 の Encounter.serviceType は 0..1 の CodeableConcept（配列でない。R5 で配列になった）。受入テストは配列として読んでいる
        Assert.Equal("03", (string?)e3["serviceType"]!["coding"]![0]!["code"]);
        foreach (var text in new[] { "架空の取消の理由ＥＮＣ", "架空の同日の理由" })
            Assert.DoesNotContain(text, encounters.Json, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "T-Z1")]
    public async Task AC6_other_tenants_patient_number_is_zero_results_when_the_caller_has_no_patient_with_that_number()
    {
        var a = await SetUpReceptionAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var pb = await RegisterOkAsync(b.Clerk, Person(1));

        var result = await PatientByNumberAsync(a.Clerk, pb.Number);

        Assert.Equal(200, result.Status);
        Assert.Empty(result.Resources);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE patient_id = @p AND tenant_id <> @t", ("p", Guid.Parse(pb.Id)), ("t", b.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "T-L3")]
    public async Task AC6_fhir_audit_rows_carry_no_search_value_patient_number_or_namespace_in_their_columns()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));

        await PatientByNumberAsync(s.Clerk, p1.Number);
        await AppointmentsAsync(s.Clerk, p1.Id, P("date", "ge2026-01-01"));

        // 監査の行のうち、値の入りうる列（対象・目的・理由）が空で、番号・名前空間・日付の値を持たない（2桁の番号は行の全文ではハッシュ値などに偶然現れるため、列ごとに見る）
        Assert.Equal(0, await CountAsync(
            "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action LIKE 'fhir.%' AND (target_type IS NOT NULL OR target_id IS NOT NULL OR purpose IS NOT NULL OR access_reason IS NOT NULL)",
            ("t", s.Tenant.Id)));
        Assert.False(await AuditRowsContainAsync(s.Tenant, PatientNumberSystem));
        Assert.False(await AuditRowsContainAsync(s.Tenant, "2026-01-01"));
    }

    [Theory]
    [Trait("Req", "T-R3")]
    [InlineData("Appointment", "gt9999-12-31")]
    [InlineData("Appointment", "lt0001-01-01")]
    [InlineData("Encounter", "gt9999-12-31")]
    [InlineData("Encounter", "lt0001-01-01")]
    public async Task AC1_T_R3_date_at_the_edge_of_the_calendar_is_400_and_does_not_throw_out_of_the_port(string resourceType, string date)
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));

        var result = await FhirAsync(s.Clerk, resourceType, null, P("patient", p1.Id), P("date", date));

        Assert.Equal(400, result.Status);
    }
}
