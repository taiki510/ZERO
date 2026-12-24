using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 本体の標準 API の読みの基本形（#308、リスクA）の受入試験：範囲（受入条件1・7。T-R1〜T-R3）、Appointment と Encounter の変換（受入条件4。T-A1〜T-A4）、
/// 検索の値の確かめ（#326 の対策3。T-E2〜T-E4）、件数の上限（5.1）、Patient の変換（6.1）。
/// 実装より先に qa が書いた（設計メモ docs/specs/fhir-read-api.md v0.3 の 5・6・11・12.1）。実装の PR（#308）で Status=Pending を外した。
/// </summary>
[Trait("Issue", "308")]
public sealed class Issue308FhirReadAcceptanceTests : FhirApiTestBase
{
    private static readonly string[] InvalidCodes = ["invalid", "not-supported"];

    // ---------- 範囲（受入条件1・7） ----------

    [Fact]
    [Trait("Req", "T-R1")]
    public async Task AC1_T_R1_metadata_declares_only_the_listed_resources_with_the_listed_search_parameters()
    {
        var s = await SetUpReceptionAsync();
        var result = await FhirAsync(s.Clerk, "metadata", null);

        Assert.Equal(200, result.Status);
        var cs = result.Node;
        Assert.Equal("CapabilityStatement", (string?)cs["resourceType"]);
        Assert.Equal("instance", (string?)cs["kind"]);
        Assert.Equal("4.0.1", (string?)cs["fhirVersion"]);
        Assert.Contains("json", cs["format"]!.AsArray().Select(f => (string?)f));
        var resources = cs["rest"]![0]!["resource"]!.AsArray();
        // ServiceRequest・DiagnosticReport は #562（missed-lab-follow-up.md 4.2）。検索だけで、1件の読みは作らない
        Assert.Equal(["Appointment", "DiagnosticReport", "Encounter", "Patient", "ServiceRequest"], resources.Select(r => (string)r!["type"]!).Order(StringComparer.Ordinal));

        static string[] Search(JsonNode r) => r["searchParam"] is JsonArray a ? a.Select(p => (string)p!["name"]!).Order(StringComparer.Ordinal).ToArray() : [];
        static string[] Interactions(JsonNode r) => r["interaction"]!.AsArray().Select(i => (string)i!["code"]!).Order(StringComparer.Ordinal).ToArray();
        var patient = resources.Single(r => (string)r!["type"]! == "Patient")!;
        Assert.Equal(["read", "search-type"], Interactions(patient));
        Assert.Equal(["birthdate", "identifier", "phonetic"], Search(patient)); // phonetic・birthdate は件数だけの検索（#557、ADR-0062）
        foreach (var type in new[] { "Appointment", "Encounter" })
        {
            var r = resources.Single(x => (string)x!["type"]! == type)!;
            Assert.Equal(["search-type"], Interactions(r));
            Assert.Equal(["date", "patient", "status"], Search(r));
        }

        foreach (var (type, parameters) in new[] { ("ServiceRequest", new[] { "authored", "category", "occurrence", "patient" }), ("DiagnosticReport", ["category", "date", "patient"]) })
        {
            var r = resources.Single(x => (string)x!["type"]! == type)!;
            Assert.Equal(["search-type"], Interactions(r));
            Assert.Equal(parameters, Search(r));
        }

        foreach (var absent in new[] { "Task", "EpisodeOfCare", "Practitioner" })
            Assert.DoesNotContain($"\"{absent}\"", result.Json, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "T-R2")]
    [InlineData("Task")]
    [InlineData("EpisodeOfCare")]
    [InlineData("Practitioner")]
    [InlineData("Condition")]
    public async Task AC2_T_R2_resources_outside_the_basic_form_are_404_not_supported(string resourceType)
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));

        var search = await FhirAsync(s.Clerk, resourceType, null, P("patient", p1.Id));
        Assert.Equal(404, search.Status);
        Assert.Equal("not-supported", search.IssueCode);
        var read = await FhirAsync(s.Clerk, resourceType, Guid.NewGuid().ToString());
        Assert.Equal(404, read.Status);
        Assert.Equal(0, await CountAllFhirAuditAsync(s.Tenant)); // 読みでないので fhir.* の監査も残らない
    }

    [Theory]
    [Trait("Req", "T-R2")]
    [InlineData("_history")]
    [InlineData("$everything")]
    public async Task AC2_T_R2_read_styles_outside_the_basic_form_are_405(string style)
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));

        var result = await FhirAsync(s.Clerk, "Patient", $"{p1.Id}/{style}"); // 推測 F2
        Assert.Equal(405, result.Status);
        Assert.DoesNotContain("架空", result.Json, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "T-R3")]
    [InlineData("Appointment", "_count", "10")]
    [InlineData("Appointment", "_sort", "date")]
    [InlineData("Appointment", "_elements", "status")]
    [InlineData("Appointment", "_include", "Appointment:patient")]
    [InlineData("Encounter", "appointment", "Appointment/00000000-0000-4000-8000-000000000001")]
    [InlineData("Encounter", "_revinclude", "Appointment:patient")]
    [InlineData("Patient", "name", "架空")]
    [InlineData("Patient", "birthdate", "1980-04-02")]
    public async Task AC1_T_R3_unknown_parameters_are_400_and_not_silently_ignored(string resourceType, string name, string value)
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        (string, string)[] parameters = resourceType == "Patient"
            ? [P("identifier", $"{PatientNumberSystem}|{p1.Number}"), P(name, value)]
            : [P("patient", p1.Id), P(name, value)];

        var result = await FhirAsync(s.Clerk, resourceType, null, parameters);

        Assert.Equal(400, result.Status);
        Assert.Contains(result.IssueCode, InvalidCodes);
        Assert.DoesNotContain("架空", result.Json, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "T-R3")]
    [InlineData("Appointment")]
    [InlineData("Encounter")]
    public async Task AC6_T_R3_search_without_patient_is_400_population_reads_are_closed(string resourceType)
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        await TodayAppointmentAsync(s, p1.Id, today);

        Assert.Equal(400, (await FhirAsync(s.Clerk, resourceType, null)).Status);
        Assert.Equal(400, (await FhirAsync(s.Clerk, resourceType, null, P("date", $"ge{Iso(today)}"))).Status);
        Assert.Equal(400, (await FhirAsync(s.Clerk, resourceType, null, P("status", "booked,arrived"))).Status);
        // patient が2つ（「どれか」の , を含む値も）は「ちょうど1つ」でない
        var p2 = await RegisterOkAsync(s.Clerk, Person(2), Decision(p1.Id));
        Assert.Equal(400, (await FhirAsync(s.Clerk, resourceType, null, P("patient", p1.Id), P("patient", p2.Id))).Status);
        Assert.Equal(400, (await FhirAsync(s.Clerk, resourceType, null, P("patient", $"{p1.Id},{p2.Id}"))).Status);
    }

    [Fact]
    [Trait("Req", "T-R3")]
    public async Task AC1_T_R3_patient_search_needs_exactly_one_identifier_with_the_zero_patient_number_system()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2), Decision(p1.Id));

        Assert.Equal(400, (await FhirAsync(s.Clerk, "Patient", null)).Status);
        Assert.Equal(400, (await FhirAsync(s.Clerk, "Patient", null, P("identifier", $"{PatientNumberSystem}|{p1.Number}"), P("identifier", $"{PatientNumberSystem}|{p2.Number}"))).Status);
        Assert.Equal(400, (await FhirAsync(s.Clerk, "Patient", null, P("identifier", $"{PatientNumberSystem}|{p1.Number},{PatientNumberSystem}|{p2.Number}"))).Status);
        var otherSystem = await FhirAsync(s.Clerk, "Patient", null, P("identifier", $"https://example.invalid/other|{p1.Number}"));
        Assert.True(otherSystem.Status == 400 || (otherSystem.Status == 200 && otherSystem.Resources.Count == 0), $"別の system で患者が返った：{otherSystem.Status} {otherSystem.Json}");
        var noSystem = await FhirAsync(s.Clerk, "Patient", null, P("identifier", p1.Number));
        Assert.True(noSystem.Status == 400 || (noSystem.Status == 200 && noSystem.Resources.Count == 0), $"system なしで患者が返った：{noSystem.Status}");
    }

    // ---------- Patient の変換（6.1） ----------

    [Fact]
    [Trait("Req", "6.1")]
    public async Task AC4_patient_by_number_and_by_id_return_the_identity_fields_of_the_current_version()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));

        var byNumber = await PatientByNumberAsync(s.Clerk, p1.Number);
        Assert.Equal(200, byNumber.Status);
        Assert.Equal("searchset", (string?)byNumber.Node["type"]);
        var patient = Assert.Single(byNumber.Resources);
        Assert.Equal(p1.Id, (string?)patient["id"]);
        Assert.Equal(p1.Number, IdentifierValue(patient, PatientNumberSystem));
        Assert.Equal("1980-04-02", (string?)patient["birthDate"]);
        Assert.Equal("male", (string?)patient["gender"]);
        Assert.True((bool)patient["active"]!);
        var names = patient["name"]!.AsArray();
        Assert.Equal("official", (string?)names[0]!["use"]);
        Assert.Equal("架空　太郎", (string?)names[0]!["text"]);
        Assert.Equal("カクウ　タロウ", (string?)names[1]!["text"]);
        Assert.Contains("SYL", names[1]!.ToJsonString(), StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty((string?)patient["meta"]?["versionId"]));

        var byId = await FhirAsync(s.Clerk, "Patient", p1.Id);
        Assert.Equal(200, byId.Status);
        Assert.Equal("Patient", (string?)byId.Node["resourceType"]);
        Assert.Equal(p1.Id, (string?)byId.Node["id"]);
        Assert.Equal(p1.Number, IdentifierValue(byId.Node, PatientNumberSystem));
    }

    // ---------- Appointment（受入条件4） ----------

    [Fact]
    [Trait("Req", "T-A1")]
    public async Task AC4_T_A1_each_appointment_state_maps_one_to_one_and_noshow_and_cancelled_are_different_values()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        var booked = await TodayAppointmentAsync(s, p1.Id, today, "00:00");
        var arrived = await TodayAppointmentAsync(s, p1.Id, today, "00:15");
        await ArriveOkAsync(s.Clerk, p1.Id, s, arrived);
        var fulfilled = await TodayAppointmentAsync(s, p1.Id, today, "00:30");
        await FinalizeOkAsync(s.Physician, await ArriveSameDayOkAsync(s.Clerk, p1.Id, s, fulfilled), p1.Id); // 同じ日・同じ診療科の2回目の受付なので理由を付ける
        var noShow = await TodayAppointmentAsync(s, p1.Id, today, "00:45");
        Assert.Equal(HttpStatusCode.OK, (await NoShowAsync(s.Clerk, noShow, p1.Id, 1)).StatusCode);
        var cancelled = await TodayAppointmentAsync(s, p1.Id, today, "01:00");
        Assert.Equal(HttpStatusCode.OK, (await CancelApptAsync(s.Clerk, cancelled, p1.Id, 1)).StatusCode);

        var result = await AppointmentsAsync(s.Clerk, p1.Id, P("date", $"ge{Iso(today)}"));

        Assert.Equal(200, result.Status);
        Assert.Equal(5, result.Resources.Count);
        Assert.Equal("booked", (string?)ResourceWithId(result, booked)["status"]);
        Assert.Equal("arrived", (string?)ResourceWithId(result, arrived)["status"]);
        Assert.Equal("fulfilled", (string?)ResourceWithId(result, fulfilled)["status"]);
        Assert.Equal("noshow", (string?)ResourceWithId(result, noShow)["status"]);
        Assert.Equal("cancelled", (string?)ResourceWithId(result, cancelled)["status"]);
        Assert.Null(ResourceWithId(result, noShow)["cancelationReason"]); // 来院せずは取り消しの理由を持たない（混ぜない）

        // 並びは start の古い順（5.1）
        Assert.Equal([booked, arrived, fulfilled, noShow, cancelled], result.Resources.Select(r => (string)r["id"]!));

        // status での絞り込み（カンマ区切りは「どれか」）
        var onlyNoShowOrCancelled = await AppointmentsAsync(s.Clerk, p1.Id, P("status", "noshow,cancelled"));
        Assert.Equal(200, onlyNoShowOrCancelled.Status);
        Assert.Equal(new[] { noShow, cancelled }.Order(StringComparer.Ordinal), onlyNoShowOrCancelled.Resources.Select(r => (string)r["id"]!).Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Req", "T-A1")]
    public async Task AC4_T_A1_appointment_carries_patient_reference_start_with_jst_offset_kind_and_department()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        var future = today.AddDays(7);
        var created = await CreateApptOkAsync(s.Clerk, ApptBody(p1.Id, s, future, "10:30", duration: 30, kind: "nutrition_guidance"));

        var result = await AppointmentsAsync(s.Clerk, p1.Id, P("date", $"ge{Iso(today)}"));
        var appointment = ResourceWithId(result, created.Id);

        Assert.Equal($"{Iso(future)}T10:30:00+09:00", (string?)appointment["start"]);
        Assert.Equal($"{Iso(future)}T11:00:00+09:00", (string?)appointment["end"]);
        Assert.Equal(30, (int)appointment["minutesDuration"]!);
        var participants = appointment["participant"]!.AsArray();
        var patientParticipant = participants.Single(p => p!["actor"]?["reference"] is not null)!;
        Assert.Equal($"Patient/{p1.Id}", (string?)patientParticipant["actor"]!["reference"]);
        Assert.Equal("required", (string?)patientParticipant["required"]);
        Assert.Equal("accepted", (string?)patientParticipant["status"]);
        var physician = participants.Single(p => p!["actor"]?["reference"] is null)!;
        Assert.Equal("架空 医師一", (string?)physician["actor"]!["display"]);
        Assert.DoesNotContain("Practitioner/", result.Json, StringComparison.Ordinal);
        var kind = appointment["appointmentType"]!["coding"]![0]!;
        Assert.Equal(AppointmentKindSystem, (string?)kind["system"]);
        Assert.Equal("nutrition_guidance", (string?)kind["code"]);
        var department = appointment["serviceType"]![0]!["coding"]![0]!;
        Assert.Equal(DepartmentSystem, (string?)department["system"]);
        Assert.Equal("01", (string?)department["code"]);
        Assert.Equal("内科", (string?)department["display"]);
        Assert.False(string.IsNullOrEmpty((string?)appointment["created"]));
        Assert.Equal(created.LastSequence.ToString(System.Globalization.CultureInfo.InvariantCulture), (string?)appointment["meta"]?["versionId"]);
    }

    [Fact]
    [Trait("Req", "T-A2")]
    public async Task AC4_T_A2_reverted_noshow_and_appointment_restored_by_cancelling_the_encounter_are_booked()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        var reverted = await TodayAppointmentAsync(s, p1.Id, today, "00:00");
        Assert.Equal(HttpStatusCode.OK, (await NoShowAsync(s.Clerk, reverted, p1.Id, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RevertNoShowAsync(s.Clerk, reverted, p1.Id, 2, "架空の戻しの理由")).StatusCode);
        var restored = await TodayAppointmentAsync(s, p1.Id, today, "00:30");
        var encounterId = await ArriveOkAsync(s.Clerk, p1.Id, s, restored);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, encounterId, p1.Id, "架空の取消の理由")).StatusCode);
        Assert.Equal("booked", await StatusInDbAsync(restored));

        var result = await AppointmentsAsync(s.Clerk, p1.Id, P("date", $"ge{Iso(today)}"));

        Assert.Equal("booked", (string?)ResourceWithId(result, reverted)["status"]);
        Assert.Equal("booked", (string?)ResourceWithId(result, restored)["status"]);
        Assert.Null(ResourceWithId(result, restored)["cancelationReason"]);
    }

    [Theory]
    [Trait("Req", "T-A3")]
    [InlineData("patient_request", "pat", "患者の都合")]
    [InlineData("clinic", "prov", "医療機関の都合")]
    [InlineData("entered_in_error", "oth-err", "誤って作った予約")]
    [InlineData("other", "other", "その他")]
    public async Task AC4_T_A3_cancel_reason_is_only_the_kind_code_and_fixed_display_and_staff_text_and_memo_never_appear(string kind, string code, string display)
    {
        const string ReasonText = "架空の取消理由ＲＳＮ７３１";
        const string MemoText = "架空の予約メモＭＥＭ４２９";
        const string RevertText = "架空の戻し理由ＲＶＴ５５８";
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        var cancelled = await SeedBookedAsync(s, p1.Id, today, "00:00", memo: MemoText);
        Assert.Equal(HttpStatusCode.OK, (await CancelApptAsync(s.Clerk, cancelled, p1.Id, 1, kind, ReasonText)).StatusCode);
        var withMemo = await CreateApptOkAsync(s.Clerk, ApptBody(p1.Id, s, today.AddDays(3), memo: MemoText));
        var reverted = await SeedBookedAsync(s, p1.Id, today, "00:30", memo: MemoText);
        Assert.Equal(HttpStatusCode.OK, (await NoShowAsync(s.Clerk, reverted, p1.Id, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RevertNoShowAsync(s.Clerk, reverted, p1.Id, 2, RevertText)).StatusCode);

        var result = await AppointmentsAsync(s.Clerk, p1.Id, P("date", $"ge{Iso(today)}"));

        Assert.Equal(200, result.Status);
        var reason = ResourceWithId(result, cancelled)["cancelationReason"]!;
        var coding = Assert.Single(reason["coding"]!.AsArray())!;
        Assert.Equal("http://terminology.hl7.org/CodeSystem/appointment-cancellation-reason", (string?)coding["system"]);
        Assert.Equal(code, (string?)coding["code"]);
        Assert.Equal(display, (string?)reason["text"]);
        Assert.Null(ResourceWithId(result, withMemo.Id)["comment"]);
        // 生の本文で探す（lessons：ToJsonString は日本語を逃がすので使わない）
        foreach (var text in new[] { ReasonText, MemoText, RevertText, "ＲＳＮ７３１", "ＭＥＭ４２９", "ＶＴ５５８" })
            Assert.DoesNotContain(text, result.Json, StringComparison.Ordinal);
        Assert.Contains(display, result.Json, StringComparison.Ordinal); // 本文が日本語を逃がさない形であること（逃がしていれば下の探しが空振りする）
        Assert.DoesNotContain("requestId", result.Json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(s.ClerkStaffId.ToString(), result.Json, StringComparison.OrdinalIgnoreCase); // 作った職員・出来事の職員を出さない
    }

    [Fact]
    [Trait("Req", "T-A4")]
    public async Task AC4_T_A4_every_appointment_has_identifier_and_only_encounters_made_from_it_reference_it_even_when_cancelled()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        var a1 = await TodayAppointmentAsync(s, p1.Id, today, "00:00");
        var a2 = await TodayAppointmentAsync(s, p1.Id, today, "00:30");
        var fromA1 = await ArriveOkAsync(s.Clerk, p1.Id, s, a1);
        var fromA2Cancelled = await ArriveSameDayOkAsync(s.Clerk, p1.Id, s, a2); // 同じ日・同じ診療科の2回目の受付なので理由を付ける
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, fromA2Cancelled, p1.Id, "架空の取消の理由ＥＮＣ")).StatusCode);
        var walkIn = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s, s.Diabetes, sameDayReason: SameDayReason, acknowledged: true));

        var appointments = await AppointmentsAsync(s.Clerk, p1.Id, P("date", $"ge{Iso(today)}"));
        foreach (var appointment in appointments.Resources)
            Assert.Equal((string)appointment["id"]!, IdentifierValue(appointment, AppointmentSystem));

        var encounters = await EncountersAsync(s.Clerk, p1.Id, P("date", $"ge{Iso(today)}"));
        Assert.Equal(200, encounters.Status);
        Assert.Equal(3, encounters.Resources.Count);
        var e1 = ResourceWithId(encounters, fromA1);
        Assert.Equal($"Appointment/{a1}", (string?)e1["appointment"]![0]!["reference"]);
        Assert.Equal("arrived", (string?)e1["status"]);
        Assert.Equal(fromA1, IdentifierValue(e1, EncounterSystem));
        Assert.Equal("AMB", (string?)e1["class"]!["code"]);
        Assert.Equal("http://terminology.hl7.org/CodeSystem/v3-ActCode", (string?)e1["class"]!["system"]);
        Assert.Equal($"Patient/{p1.Id}", (string?)e1["subject"]!["reference"]);
        Assert.EndsWith("+09:00", (string?)e1["period"]!["start"], StringComparison.Ordinal);
        Assert.Null(e1["period"]!["end"]);
        var e2 = ResourceWithId(encounters, fromA2Cancelled);
        Assert.Equal("entered-in-error", (string?)e2["status"]);
        Assert.Equal($"Appointment/{a2}", (string?)e2["appointment"]![0]!["reference"]);
        var e3 = ResourceWithId(encounters, walkIn);
        Assert.Null(e3["appointment"]);
        Assert.Equal("03", (string?)e3["serviceType"]!["coding"]![0]!["code"]); // Encounter.serviceType は FHIR R4 では 0..1 の CodeableConcept（配列でない。Appointment は配列）
        foreach (var text in new[] { "架空の取消の理由ＥＮＣ", SameDayReason })
            Assert.DoesNotContain(text, encounters.Json, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "T-A4")]
    public async Task AC4_encounter_states_map_in_progress_and_finished()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2), Decision(p1.Id));
        var today = await ServerTodayAsync(s.Clerk);
        var started = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        Assert.Equal(HttpStatusCode.OK, (await StartAsync(s.Physician, started, p1.Id)).StatusCode);
        var finished = await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s));
        await FinalizeOkAsync(s.Physician, finished, p2.Id);

        Assert.Equal("in-progress", (string?)ResourceWithId(await EncountersAsync(s.Clerk, p1.Id, P("date", $"ge{Iso(today)}")), started)["status"]);
        Assert.Equal("finished", (string?)ResourceWithId(await EncountersAsync(s.Clerk, p2.Id, P("date", $"ge{Iso(today)}")), finished)["status"]);
    }

    // ---------- 件数の上限（5.1） ----------

    [Fact]
    [Trait("Req", "5.1")]
    public async Task AC6_more_than_500_results_is_422_too_costly_and_never_truncated()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        await SeedManyBookedAsync(s, p1.Id, today.AddDays(1), 500);

        var atLimit = await AppointmentsAsync(s.Clerk, p1.Id, P("date", $"ge{Iso(today)}"));
        Assert.Equal(200, atLimit.Status);
        Assert.Equal(500, atLimit.Resources.Count);
        Assert.Null(atLimit.Node["link"]?.AsArray().FirstOrDefault(l => (string?)l!["relation"] == "next")); // ページに分けない

        await SeedManyBookedAsync(s, p1.Id, today.AddDays(40), 1);
        var over = await AppointmentsAsync(s.Clerk, p1.Id, P("date", $"ge{Iso(today)}"));
        Assert.Equal(422, over.Status);
        Assert.Equal("too-costly", over.IssueCode);
        Assert.Null(over.Node["entry"]);
    }

    // ---------- 値の確かめ（#326 の対策3） ----------

    [Fact]
    [Trait("Req", "T-E2")]
    public async Task AC6_T_E2_patient_number_with_wrong_check_digit_is_zero_results()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var last = p1.Number[^1];
        var wrong = p1.Number[..^1] + (last == '9' ? '0' : (char)(last + 1));

        var result = await PatientByNumberAsync(s.Clerk, wrong);

        Assert.Equal(200, result.Status);
        Assert.Empty(result.Resources);
        Assert.Equal(1, await CountFhirAuditAsync(s.Tenant, "fhir.patient_searched", null, "succeeded"));
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "fhir.patient_read", null));
    }

    [Theory]
    [Trait("Req", "T-E2")]
    [InlineData("12A45")]
    [InlineData("１２３４５")]
    [InlineData("12345678901234567890123456789012345678901234567890")]
    [InlineData("")]
    public async Task AC6_T_E2_malformed_patient_numbers_are_400_and_the_value_appears_neither_in_response_nor_logs(string value)
    {
        var s = await SetUpReceptionAsync();
        await RegisterOkAsync(s.Clerk, Person(1));

        var result = await PatientByNumberAsync(s.Clerk, value);

        Assert.Equal(400, result.Status);
        Assert.Equal("OperationOutcome", (string?)result.Node["resourceType"]);
        if (value.Length > 0)
        {
            Assert.DoesNotContain(value, result.Json, StringComparison.Ordinal);
            AssertLogsDoNotContain(value);
        }
    }

    [Fact]
    [Trait("Req", "T-E2")]
    public async Task AC6_T_E2_patient_number_and_id_never_appear_in_logs_on_successful_reads()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterWithLongNumberAsync(s, Person(1)); // 短い番号は GUID・時刻の中に偶然現れるので、長い番号にする

        Assert.Equal(200, (await PatientByNumberAsync(s.Clerk, p1.Number)).Status);
        Assert.Equal(200, (await FhirAsync(s.Clerk, "Patient", p1.Id)).Status);

        AssertLogsDoNotContainStandalone(p1.Number); // 番号は識別子として独立した形で照合する（部分一致にしない）
        AssertLogsDoNotContain("架空　太郎", "カクウ");
    }

    [Theory]
    [Trait("Req", "T-E3")]
    [InlineData("ge2026-12-01T00:00:00")]
    [InlineData("ge2026-12-01T00:00:00+09:00")]
    [InlineData("ge2026-12-01Z")]
    [InlineData("sa2026-12-01")]
    [InlineData("eb2026-12-01")]
    [InlineData("ap2026-12-01")]
    [InlineData("ge2026-13-01")]
    [InlineData("ge20261201")]
    [InlineData("ge2026-12")]
    public async Task AC6_T_E3_date_with_time_zone_or_unknown_prefix_is_400(string date)
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));

        Assert.Equal(400, (await AppointmentsAsync(s.Clerk, p1.Id, P("date", date))).Status);
        Assert.Equal(400, (await EncountersAsync(s.Clerk, p1.Id, P("date", date))).Status);
    }

    [Fact]
    [Trait("Req", "T-E3")]
    public async Task AC6_T_E3_more_than_two_date_parameters_and_malformed_ids_and_statuses_are_400()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));

        Assert.Equal(400, (await AppointmentsAsync(s.Clerk, p1.Id, P("date", "ge2026-01-01"), P("date", "le2027-01-01"), P("date", "lt2027-02-01"))).Status);
        Assert.Equal(400, (await AppointmentsAsync(s.Clerk, p1.Id, P("status", "waitlist-unknown"))).Status);
        Assert.Equal(400, (await FhirAsync(s.Clerk, "Appointment", null, P("patient", "not-a-uuid"))).Status);
        Assert.Equal(400, (await FhirAsync(s.Clerk, "Patient", "not-a-uuid")).Status);
        // Patient/<id> の参照の形は受け付ける
        Assert.Equal(200, (await FhirAsync(s.Clerk, "Appointment", null, P("patient", $"Patient/{p1.Id}"))).Status);
    }

    [Fact]
    [Trait("Req", "T-E4")]
    public async Task AC6_T_E4_date_only_values_are_japan_dates_so_early_morning_appointments_are_on_that_day()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        var day = today.AddDays(5);
        var early = await SeedBookedAsync(s, p1.Id, day, "00:30"); // 世界時では前日の 15:30
        var lateMorning = await SeedBookedAsync(s, p1.Id, day, "08:45"); // 世界時では前日の 23:45
        var dayBefore = await SeedBookedAsync(s, p1.Id, day.AddDays(-1), "23:30");

        var geDay = await AppointmentsAsync(s.Clerk, p1.Id, P("date", $"ge{Iso(day)}"));
        Assert.Equal(new[] { early, lateMorning }.Order(StringComparer.Ordinal), geDay.Resources.Select(r => (string)r["id"]!).Order(StringComparer.Ordinal));
        var ltDay = await AppointmentsAsync(s.Clerk, p1.Id, P("date", $"lt{Iso(day)}"));
        Assert.Equal([dayBefore], ltDay.Resources.Select(r => (string)r["id"]!));
        var gtBefore = await AppointmentsAsync(s.Clerk, p1.Id, P("date", $"gt{Iso(day.AddDays(-1))}"));
        Assert.Equal(new[] { early, lateMorning }.Order(StringComparer.Ordinal), gtBefore.Resources.Select(r => (string)r["id"]!).Order(StringComparer.Ordinal));
        var leDay = await AppointmentsAsync(s.Clerk, p1.Id, P("date", $"le{Iso(day)}"), P("date", $"ge{Iso(day)}"));
        Assert.Equal(2, leDay.Resources.Count);
    }

    [Fact]
    [Trait("Req", "T-E4")]
    public async Task AC6_T_E4_encounter_accepted_in_the_early_morning_jst_belongs_to_that_japan_date()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        var encounterId = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        // 受付の時刻は DB の時計で決まるので、管理用の接続で「5日前の日本時間 02:00」に置き直す（列は reception.encounter の accepted_at・service_date）
        var day = today.AddDays(-5);
        await AdminExecAsync("UPDATE reception.encounter SET accepted_at = @at, service_date = @d WHERE id = @i",
            ("d", day), ("at", new DateTimeOffset(day.Year, day.Month, day.Day, 2, 0, 0, TimeSpan.FromHours(9)).ToUniversalTime()), ("i", Guid.Parse(encounterId)));

        Assert.Single((await EncountersAsync(s.Clerk, p1.Id, P("date", $"ge{Iso(day)}"))).Resources);
        Assert.Empty((await EncountersAsync(s.Clerk, p1.Id, P("date", $"lt{Iso(day)}"))).Resources);
        Assert.Empty((await EncountersAsync(s.Clerk, p1.Id, P("date", $"ge{Iso(day.AddDays(1))}"))).Resources);
    }
}
