using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 連携元の種類 zero（本体そのものを連携元にする。docs/specs/fhir-read-api.md 10.1節）で、診療支援層の基本形が拡張（Task）なしで動くこと（受入条件2。T-B1・T-B2）と、
/// 抽出の結果が動かした職員で変わらないこと（T-Z3 の抽出の段。3.4節）を確かめる。qa の受入テストの PR #411 が「足りないもの」に挙げた試験で、実装の PR で足した。
/// データは本体の予約・受付の API（過ぎた日の予約・受診は、Issue368Base と同じく管理用の接続）で作る。診療支援層の時計（試験の FakeClock）の「今日」を d0 とし、
/// 本体の予約・受付の日付は d0 からの日数で置く（DB の時計と試験の時計は別なので、日付は管理用の接続で置き直す）。架空のデータだけ。
/// </summary>
[Trait("Issue", "308")]
public sealed class Issue308ZeroSourceTests : FhirApiTestBase
{
    private const string Care = "/api/care";

    private static readonly string[] BasicFormTypes = ["Patient", "Appointment", "Encounter"];

    protected override bool RecordsPortCalls => true;

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.UseSetting("CareSupport:Sources:kakuu-01:Kind", "zero"); // PatientIdentifierSystem は省く（本体の名前空間に決まる）
    }

    private DateOnly CareToday() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Clock.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo")).DateTime);

    private static JsonObject KeyOf(Registered p) => new() { ["system"] = PatientNumberSystem, ["value"] = p.Number };

    /// <summary>診療支援層の時計で d 日の、受診済み（finished）の受付を作る。</summary>
    private async Task<string> FinishedVisitOnAsync(Setup s, Registered p, DateOnly day)
    {
        var encounterId = await CreateOkAsync(s.Clerk, CreateBody(p.Id, s));
        await FinalizeOkAsync(s.Physician, encounterId, p.Id);
        await AdminExecAsync("UPDATE reception.encounter SET accepted_at = @at, service_date = @d WHERE id = @i",
            ("d", day), ("at", new DateTimeOffset(day.ToDateTime(new TimeOnly(9, 0)), TimeSpan.FromHours(9)).ToUniversalTime()), ("i", Guid.Parse(encounterId)));
        return encounterId;
    }

    private static async Task SetSinceLastVisitDaysAsync(Browser admin, int days)
    {
        var response = await admin.SendAsync(HttpMethod.Put, "/api/settings/care.extraction.since_last_visit_days", new JsonObject
        {
            ["value"] = new JsonObject { ["days"] = days }, ["useDefault"] = false, ["expectedRevision"] = 0, ["reason"] = "試験の設定",
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task EnrollAsync(Browser nurse, Registered p)
    {
        var lookup = await nurse.PostAsync($"{Care}/source-patients/lookup", new JsonObject { ["patientKey"] = KeyOf(p) });
        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
        var body = (await JsonOf(lookup))!;
        Assert.Equal("readable", (string?)body["state"]);
        Assert.Equal(p.Number, (string?)body["patient"]!["patientNumber"]);
        var enroll = await nurse.PostAsync($"{Care}/enrollments", new JsonObject
        {
            ["patientKey"] = KeyOf(p), ["confirmedBirthDate"] = (string?)body["patient"]!["birthDate"], ["program"] = "diabetes", ["primaryStaffId"] = null,
        });
        Assert.Equal(HttpStatusCode.Created, enroll.StatusCode);
    }

    private Task<long> OpenTaskCountAsync(Registered p) =>
        CountAsync("SELECT count(*) FROM care.task WHERE patient_key_system = @s AND patient_key_value = @v AND status = 'open'", ("s", PatientNumberSystem), ("v", p.Number));

    private async Task<(Guid Id, int Version)> OpenTaskAsync(Registered p)
    {
        var id = (Guid)(await ScalarAdminAsync("SELECT id FROM care.task WHERE patient_key_system = @s AND patient_key_value = @v AND status = 'open'",
            ("s", PatientNumberSystem), ("v", p.Number)))!;
        var version = (int)(await ScalarAdminAsync("SELECT version FROM care.task WHERE id = @i", ("i", id)))!;
        return (id, version);
    }

    [Fact]
    [Trait("Req", "T-B1")]
    [Trait("Req", "T-B2")]
    public async Task AC2_T_B1_T_B2_case02_runs_on_the_zero_source_with_core_data_and_the_port_only_sees_patient_appointment_and_encounter_reads()
    {
        var s = await SetUpReceptionAsync();
        var staffs = await CareStaffsAsync(s);
        var (_, nurse2) = await LoginStaffAsync(s.Tenant, "test-z-nurse2", "架空 看護二", Role.Nurse);
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var d0 = CareToday();

        // CASE-02 の (b)：最終受診から日がたち、次の予定を取り消して、未受診のまま。
        await FinishedVisitOnAsync(s, p, d0.AddDays(-50));
        var cancelled = await SeedBookedAsync(s, p.Id, d0.AddDays(-20), "10:00");
        Assert.Equal(HttpStatusCode.OK, (await CancelApptAsync(s.Clerk, cancelled, p.Id, 1)).StatusCode);
        await SetSinceLastVisitDaysAsync(staffs.Admin, 42);
        await EnrollAsync(staffs.Nurse, p);

        // 抽出 → 拾われる
        Assert.Equal(HttpStatusCode.OK, (await s.Clerk.PostAsync($"{Care}/extraction-runs")).StatusCode);
        Assert.Equal(1, await OpenTaskCountAsync(p));
        var (taskId, version) = await OpenTaskAsync(p);

        // 割当 → 連絡 → 引継ぎ（別の職員へ割り当て直す）
        Assert.Equal(HttpStatusCode.OK, (await staffs.Nurse.PostAsync($"{Care}/tasks/{taskId}/assignment", new JsonObject
        {
            ["patientKey"] = KeyOf(p), ["expectedVersion"] = version, ["toStaffId"] = s.ClerkStaffId.ToString(), ["memo"] = null,
        })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await s.Clerk.PostAsync($"{Care}/tasks/{taskId}/contacts", new JsonObject
        {
            ["patientKey"] = KeyOf(p), ["clientRequestId"] = Guid.NewGuid().ToString(),
            ["attemptedAt"] = Clock.GetUtcNow().AddMinutes(-5).ToString("o", CultureInfo.InvariantCulture),
            ["method"] = "phone", ["result"] = "not_reached", ["note"] = "架空の折り返し依頼",
        })).StatusCode);
        (_, version) = await OpenTaskAsync(p);
        Assert.Equal(HttpStatusCode.OK, (await s.Clerk.PostAsync($"{Care}/tasks/{taskId}/assignment", new JsonObject
        {
            ["patientKey"] = KeyOf(p), ["expectedVersion"] = version, ["toStaffId"] = nurse2.StaffId.ToString(), ["memo"] = "架空の引継ぎ",
        })).StatusCode);

        // 本体の予約の API で予約を取り、その予約で閉じる（同じ患者の有効な予定かを、本体の口から読んで確かめる）
        var booked = await CreateApptOkAsync(s.Clerk, ApptBody(p.Id, s, (await ServerTodayAsync(s.Clerk)).AddDays(7)));
        (_, version) = await OpenTaskAsync(p);
        var close = await staffs.Nurse.PostAsync($"{Care}/tasks/{taskId}/close", new JsonObject
        {
            ["patientKey"] = KeyOf(p), ["expectedVersion"] = version, ["outcome"] = "appointment_booked", ["appointmentRef"] = booked.Id, ["note"] = "架空の予約で閉じた",
        });
        Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        Assert.Equal(0, await OpenTaskCountAsync(p));
        Assert.Equal("appointment_booked", (string?)await ScalarAdminAsync("SELECT outcome FROM care.task WHERE id = @i", ("i", taskId)));

        // T-B2：その間に本体の口に来た要求は、Patient・Appointment・Encounter の読みだけ（Task の口はない。T-R2 と同じく 404）
        var calls = PortCalls.ToArray();
        Assert.NotEmpty(calls);
        Assert.All(calls, c => Assert.Contains(c, BasicFormTypes));
        Assert.Contains("Patient", calls);
        Assert.Contains("Appointment", calls);
        Assert.Contains("Encounter", calls);
        Assert.Equal(404, (await FhirAsync(s.Clerk, "Task", null, P("patient", p.Id))).Status);

        // T-L3（zero の連携元で）：読みごとに fhir.* の監査が患者IDつきで残る
        Assert.True(await CountFhirAuditAsync(s.Tenant, "fhir.patient_read", p.Id, "succeeded") >= 1);
        Assert.True(await CountFhirAuditAsync(s.Tenant, "fhir.appointments_searched", p.Id, "succeeded") >= 1);
        Assert.True(await CountFhirAuditAsync(s.Tenant, "fhir.encounters_searched", p.Id, "succeeded") >= 1);
    }

    [Fact]
    [Trait("Req", "T-Z3")]
    public async Task AC6_T_Z3_dietitian_and_clerk_running_the_extraction_pick_the_same_patients_even_with_appointments_hidden_from_the_dietitian()
    {
        var s = await SetUpReceptionAsync();
        var staffs = await CareStaffsAsync(s);
        var withConsultation = await RegisterOkAsync(s.Clerk, Person(1));
        var withoutPlan = await RegisterOkAsync(s.Clerk, Person(2), Decision(withConsultation.Id));
        var d0 = CareToday();
        await FinishedVisitOnAsync(s, withConsultation, d0.AddDays(-50));
        await FinishedVisitOnAsync(s, withoutPlan, d0.AddDays(-50));
        // 管理栄養士の予約の画面では見えない種類（診察）の先の予約。これが見えなければ「先の予定がない」と誤って拾う（3.4節）
        await CreateApptOkAsync(s.Clerk, ApptBody(withConsultation.Id, s, (await ServerTodayAsync(s.Clerk)).AddDays(10), kind: "consultation"));
        await SetSinceLastVisitDaysAsync(staffs.Admin, 42);
        await EnrollAsync(staffs.Nurse, withConsultation);
        await EnrollAsync(staffs.Nurse, withoutPlan);

        Assert.Equal(HttpStatusCode.OK, (await staffs.Dietitian.PostAsync($"{Care}/extraction-runs")).StatusCode);
        var byDietitian = (await OpenTaskCountAsync(withConsultation), await OpenTaskCountAsync(withoutPlan));
        Assert.Equal(HttpStatusCode.OK, (await s.Clerk.PostAsync($"{Care}/extraction-runs")).StatusCode);
        var byClerk = (await OpenTaskCountAsync(withConsultation), await OpenTaskCountAsync(withoutPlan));

        Assert.Equal((0L, 1L), byDietitian);
        Assert.Equal(byDietitian, byClerk);
        var runs = await CountAsync("SELECT count(*) FROM care.extraction_run WHERE outcome = 'completed' AND enrolled_count = 2");
        Assert.Equal(2, runs);
    }
}
