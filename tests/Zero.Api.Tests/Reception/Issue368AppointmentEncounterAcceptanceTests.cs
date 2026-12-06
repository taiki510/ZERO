using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 予約と受付の結び付け（#368。#306 の T-2、リスクA）の受入試験（API を通すもの）。実装より先に qa が書いた。
/// 設計メモ docs/specs/appointments.md の 6.3（予約から受付）・6.4（受付の取消による戻し）・6.5（確定で受診済み）・7.2・7.3・8・10.1。
/// 重点：患者の取り違え（別の患者の予約への結び付け）、取消による戻しの記録、認可、二重・同時、失敗のとき何も書かない。
/// </summary>
[Trait("Issue", "368")]
public sealed class Issue368AppointmentEncounterAcceptanceTests : Issue368Base
{
    private static readonly bool[] AcknowledgedBoth = [false, true];

    private async Task<(Setup S, DateOnly Today, Registered P1, Registered P2)> TwoSameReadingPatientsAsync()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2), Decision(p1.Id)); // 同じ氏名・同じ読みの別の患者
        return (s, await ServerTodayAsync(s.Clerk), p1, p2);
    }

    // ---------- 6.3：予約から受付を作る（REQ-103 の1） ----------

    [Fact]
    [Trait("Req", "REQ-103-1")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ103_1_arriving_from_an_appointment_links_the_encounter_moves_it_to_arrived_and_records_the_encounter_in_the_event()
    {
        var (s, today, p1, _) = await TwoSameReadingPatientsAsync();
        var appointment = await TodayAppointmentAsync(s, p1.Id, today);
        var before = await EventRowsAsync(appointment);

        var encounterId = await ArriveOkAsync(s.Clerk, p1.Id, s, appointment);

        Assert.Equal(appointment, await EncounterAppointmentInDbAsync(encounterId));
        Assert.Equal("arrived", await StatusInDbAsync(appointment));
        Assert.Equal(2, await LastSequenceInDbAsync(appointment));
        var events = await EventRowsAsync(appointment);
        Assert.Equal(2, events.Count);
        Assert.Equal("arrived", Cause(events[1]));
        Assert.Equal("booked", events[1]["from_status"]);
        Assert.Equal("arrived", events[1]["to_status"]);
        Assert.Equal(Guid.Parse(encounterId), events[1]["encounter_id"]);
        Assert.Equal(s.ClerkStaffId, events[1]["changed_by"]);
        Assert.Equal(ContentOf(before[0]), ContentOf(events[1])); // 状態だけの出来事：中身は前の行のまま

        // 受付の1件と一覧の項目 appointmentId、予約の1件・一覧の結び付いた受付ID
        Assert.Equal(appointment, (string?)(await GetEncounterAsync(s.Clerk, encounterId))["appointmentId"]);
        Assert.Equal(appointment, (string?)RowOf(await ListAsync(s.Clerk), encounterId)!["appointmentId"]);
        var row = ApptRowOf(await ListApptOkAsync(s.Clerk, today), appointment)!;
        Assert.Equal("arrived", (string)row["status"]!);
        Assert.Equal(encounterId, (string?)row["encounterId"]);

        Assert.Equal(1, await CountAuditAsync(s.Tenant, "reception.encounter_created", p1.Id));
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "reception.appointment_status_changed", p1.Id));
        Assert.Equal(0, await LinkViolationsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ101_8_arriving_with_another_patients_appointment_is_409_mismatch_and_writes_nothing()
    {
        var (s, today, p1, p2) = await TwoSameReadingPatientsAsync();
        var appointmentOfP1 = await TodayAppointmentAsync(s, p1.Id, today);
        var encountersBefore = await CountEncountersAsync(s.Tenant);
        var snapshot = await AppointmentRowsSnapshotAsync(s.Tenant);
        var created = await CountAuditAsync(s.Tenant, "reception.encounter_created", null);
        var changed = await CountAuditAsync(s.Tenant, "reception.appointment_status_changed", null);

        // 同じ読みの別の患者 p2 を開いたまま、p1 の予約から受付を作る。同一人物の疑いの印を認めても止まる
        foreach (var acknowledged in AcknowledgedBoth)
        {
            var response = await CreateAsync(s.Clerk, ArriveBody(p2.Id, s, appointmentOfP1, acknowledged: acknowledged));
            await AssertProblemAsync(response, HttpStatusCode.Conflict, "appointment-patient-mismatch");
        }

        Assert.Equal(encountersBefore, await CountEncountersAsync(s.Tenant));
        Assert.Equal(snapshot, await AppointmentRowsSnapshotAsync(s.Tenant));
        Assert.Equal(created, await CountAuditAsync(s.Tenant, "reception.encounter_created", null));
        Assert.Equal(changed, await CountAuditAsync(s.Tenant, "reception.appointment_status_changed", null));
        Assert.Equal("booked", await StatusInDbAsync(appointmentOfP1));
        Assert.Equal(0, await CountEncountersOfAppointmentAsync(appointmentOfP1));
    }

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ101_8_the_patient_check_comes_before_the_state_check_so_another_patients_appointment_is_409_mismatch_in_every_state_without_an_encounterId()
    {
        // 6.3 の順：予約を探す → 患者の照らし → 今日か → 状態。状態を先に見ると、別の患者の画面に結び付いた受付IDや予約の状態（来院せず・取消・別の日）が漏れる
        var (s, today, p1, p2) = await TwoSameReadingPatientsAsync();
        var p3 = await RegisterOkAsync(s.Clerk, Person(3));
        var booked = await TodayAppointmentAsync(s, p1.Id, today, "00:10");
        var arrived = await TodayAppointmentAsync(s, p1.Id, today);
        await ArriveOkAsync(s.Clerk, p1.Id, s, arrived);
        var fulfilled = await TodayAppointmentAsync(s, p3.Id, today);
        await FinalizeOkAsync(s.Physician, await ArriveOkAsync(s.Clerk, p3.Id, s, fulfilled), p3.Id);
        Assert.Equal("fulfilled", await StatusInDbAsync(fulfilled));
        var noShowToday = await TodayAppointmentAsync(s, p1.Id, today);
        Assert.Equal(HttpStatusCode.OK, (await NoShowAsync(s.Clerk, noShowToday, p1.Id, 1)).StatusCode);
        var noShowYesterday = await SeedBookedAsync(s, p1.Id, today.AddDays(-1));
        Assert.Equal(HttpStatusCode.OK, (await NoShowAsync(s.Clerk, noShowYesterday, p1.Id, 1)).StatusCode);
        var cancelled = await TodayAppointmentAsync(s, p1.Id, today, "00:30");
        Assert.Equal(HttpStatusCode.OK, (await CancelApptAsync(s.Clerk, cancelled, p1.Id, 1)).StatusCode);
        var otherDay = (await CreateApptOkAsync(s.Clerk, ApptBody(p1.Id, s, today.AddDays(3)))).Id;
        var encounters = await CountEncountersAsync(s.Tenant);
        var snapshot = await AppointmentRowsSnapshotAsync(s.Tenant);
        var created = await CountAuditAsync(s.Tenant, "reception.encounter_created", null);
        var changed = await CountAuditAsync(s.Tenant, "reception.appointment_status_changed", null);

        var baseline = await ArriveAsync(s.Clerk, p2.Id, s, booked);
        await AssertProblemAsync(baseline, HttpStatusCode.Conflict, "appointment-patient-mismatch");
        var baselineBody = (await baseline.Content.ReadAsStringAsync(Ct)).Replace(booked, "X", StringComparison.Ordinal);

        foreach (var id in (string[])[arrived, fulfilled, noShowToday, noShowYesterday, cancelled, otherDay])
        foreach (var revert in AcknowledgedBoth) // revertNoShow あり・なし
        foreach (var acknowledged in AcknowledgedBoth)
        {
            var response = await CreateAsync(s.Clerk, ArriveBody(p2.Id, s, id, revert, acknowledged: acknowledged));
            await AssertProblemAsync(response, HttpStatusCode.Conflict, "appointment-patient-mismatch");
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain("encounterId", text, StringComparison.OrdinalIgnoreCase);
            Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(baselineBody, text.Replace(id, "X", StringComparison.Ordinal)), "本文が予約の状態で変わっている");
        }

        Assert.Equal(encounters, await CountEncountersAsync(s.Tenant));
        Assert.Equal(snapshot, await AppointmentRowsSnapshotAsync(s.Tenant));
        Assert.Equal(created, await CountAuditAsync(s.Tenant, "reception.encounter_created", null));
        Assert.Equal(changed, await CountAuditAsync(s.Tenant, "reception.appointment_status_changed", null));
        Assert.Equal(0, await LinkViolationsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-101-7")]
    [Trait("Hazard", "HZ-201")]
    public async Task REQ101_7_revertNoShow_does_not_skip_the_today_and_patient_checks_so_a_past_no_show_stays_and_another_patients_no_show_stays()
    {
        // 来院せずの分岐（6.3 の手順5）が手順3・4より先に効くと、前日に来なかった事実が上書きされ、別の患者の来院せずが戻る（HZ-201・HZ-204）
        var (s, today, p1, p2) = await TwoSameReadingPatientsAsync();
        var yesterday = await SeedBookedAsync(s, p1.Id, today.AddDays(-1));
        Assert.Equal(HttpStatusCode.OK, (await NoShowAsync(s.Clerk, yesterday, p1.Id, 1)).StatusCode);
        var noShowToday = await TodayAppointmentAsync(s, p1.Id, today);
        Assert.Equal(HttpStatusCode.OK, (await NoShowAsync(s.Clerk, noShowToday, p1.Id, 1)).StatusCode);
        var encounters = await CountEncountersAsync(s.Tenant);
        var snapshot = await AppointmentRowsSnapshotAsync(s.Tenant);
        var created = await CountAuditAsync(s.Tenant, "reception.encounter_created", null);
        var changed = await CountAuditAsync(s.Tenant, "reception.appointment_status_changed", null);

        await AssertProblemAsync(await ArriveAsync(s.Clerk, p1.Id, s, yesterday, revertNoShow: true), HttpStatusCode.Conflict, "appointment-not-today");
        await AssertProblemAsync(await ArriveAsync(s.Clerk, p2.Id, s, noShowToday, revertNoShow: true), HttpStatusCode.Conflict, "appointment-patient-mismatch");
        await AssertProblemAsync(await ArriveAsync(s.Clerk, p2.Id, s, yesterday, revertNoShow: true), HttpStatusCode.Conflict, "appointment-patient-mismatch");

        Assert.Equal(snapshot, await AppointmentRowsSnapshotAsync(s.Tenant));
        Assert.Equal("noshow", await StatusInDbAsync(yesterday));
        Assert.Equal("noshow", await StatusInDbAsync(noShowToday));
        Assert.Equal(encounters, await CountEncountersAsync(s.Tenant));
        Assert.Equal(created, await CountAuditAsync(s.Tenant, "reception.encounter_created", null));
        Assert.Equal(changed, await CountAuditAsync(s.Tenant, "reception.appointment_status_changed", null));
    }

    [Fact]
    [Trait("Req", "REQ-103-1")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ103_1_unknown_appointment_and_another_tenants_appointment_are_404_with_the_same_body_and_write_nothing()
    {
        var (s, today, p1, _) = await TwoSameReadingPatientsAsync();
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var otherPatient = await RegisterOkAsync(other.Clerk, Person(1));
        var otherAppointment = await TodayAppointmentAsync(other, otherPatient.Id, today);
        var otherSnapshot = await AppointmentRowsSnapshotAsync(other.Tenant);

        var unknownId = Guid.NewGuid().ToString();
        var unknown = await ArriveAsync(s.Clerk, p1.Id, s, unknownId);
        var foreign = await ArriveAsync(s.Clerk, p1.Id, s, otherAppointment);

        await AssertProblemAsync(unknown, HttpStatusCode.NotFound, "appointment-not-found");
        await AssertProblemAsync(foreign, HttpStatusCode.NotFound, "appointment-not-found");
        Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(
            (await unknown.Content.ReadAsStringAsync(Ct)).Replace(unknownId, "X", StringComparison.Ordinal),
            (await foreign.Content.ReadAsStringAsync(Ct)).Replace(otherAppointment, "X", StringComparison.Ordinal))); // 本文の全体が同じ（別の医療機関の予約の有無が本文から分からない）
        Assert.Equal(0, await CountEncountersAsync(s.Tenant));
        Assert.Equal(otherSnapshot, await AppointmentRowsSnapshotAsync(other.Tenant));
        Assert.Equal(0, await CountEncountersAsync(other.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-103-1")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ103_1_an_appointment_of_another_day_is_409_not_today_and_nothing_is_written()
    {
        var (s, today, p1, _) = await TwoSameReadingPatientsAsync();
        var future = (await CreateApptOkAsync(s.Clerk, ApptBody(p1.Id, s, today.AddDays(3)))).Id;
        var past = await SeedBookedAsync(s, p1.Id, today.AddDays(-1));
        var snapshot = await AppointmentRowsSnapshotAsync(s.Tenant);

        foreach (var id in (string[])[future, past])
            await AssertProblemAsync(await ArriveAsync(s.Clerk, p1.Id, s, id), HttpStatusCode.Conflict, "appointment-not-today");

        Assert.Equal(0, await CountEncountersAsync(s.Tenant));
        Assert.Equal(snapshot, await AppointmentRowsSnapshotAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-101-7")]
    [Trait("Hazard", "HZ-201")]
    public async Task REQ101_7_a_no_show_appointment_needs_revertNoShow_and_then_leaves_the_revert_and_the_arrival_in_the_history()
    {
        var (s, today, p1, _) = await TwoSameReadingPatientsAsync();
        var appointment = await TodayAppointmentAsync(s, p1.Id, today);
        Assert.Equal(HttpStatusCode.OK, (await NoShowAsync(s.Clerk, appointment, p1.Id, 1)).StatusCode);
        var snapshot = await AppointmentRowsSnapshotAsync(s.Tenant);

        await AssertProblemAsync(await ArriveAsync(s.Clerk, p1.Id, s, appointment), HttpStatusCode.Conflict, "appointment-noshow");
        Assert.Equal(snapshot, await AppointmentRowsSnapshotAsync(s.Tenant));
        Assert.Equal(0, await CountEncountersAsync(s.Tenant));

        var encounterId = await ArriveOkAsync(s.Clerk, p1.Id, s, appointment, revertNoShow: true);

        var events = await EventRowsAsync(appointment);
        Assert.Equal("created,marked_noshow,noshow_reverted,arrived", Causes(events));
        Assert.Equal(Guid.Parse(encounterId), events[3]["encounter_id"]);
        Assert.Equal("arrived", await StatusInDbAsync(appointment));
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "reception.encounter_created", p1.Id));
        Assert.Equal(3, await CountAuditAsync(s.Tenant, "reception.appointment_status_changed", p1.Id)); // 来院せず・戻し・来院
        Assert.Equal(0, await LinkViolationsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-103-1")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ103_1_a_second_encounter_from_an_arrived_or_fulfilled_appointment_is_409_with_the_first_encounter_and_a_cancelled_appointment_is_409()
    {
        var (s, today, p1, p2) = await TwoSameReadingPatientsAsync();
        var arrived = await TodayAppointmentAsync(s, p1.Id, today);
        var first = await ArriveOkAsync(s.Clerk, p1.Id, s, arrived);

        var second = await CreateAsync(s.Clerk, ArriveBody(p1.Id, s, arrived, department: s.Diabetes)); // 診療科を変えても2つ目は作らない
        await AssertProblemAsync(second, HttpStatusCode.Conflict, "appointment-already-arrived");
        Assert.Equal(first, (string?)(await JsonOf(second))!["encounterId"]);

        // 受診済み
        var fulfilled = await TodayAppointmentAsync(s, p2.Id, today);
        var fulfilledEncounter = await ArriveOkAsync(s.Clerk, p2.Id, s, fulfilled);
        await FinalizeOkAsync(s.Physician, fulfilledEncounter, p2.Id);
        Assert.Equal("fulfilled", await StatusInDbAsync(fulfilled));
        var again = await ArriveAsync(s.Clerk, p2.Id, s, fulfilled);
        await AssertProblemAsync(again, HttpStatusCode.Conflict, "appointment-already-arrived");
        Assert.Equal(fulfilledEncounter, (string?)(await JsonOf(again))!["encounterId"]);

        // 取り消し
        var cancelled = await TodayAppointmentAsync(s, p1.Id, today, "01:00");
        Assert.Equal(HttpStatusCode.OK, (await CancelApptAsync(s.Clerk, cancelled, p1.Id, 1)).StatusCode);
        await AssertProblemAsync(await ArriveAsync(s.Clerk, p1.Id, s, cancelled), HttpStatusCode.Conflict, "appointment-cancelled");

        Assert.Equal(1, await CountEncountersOfAppointmentAsync(arrived));
        Assert.Equal(1, await CountEncountersOfAppointmentAsync(fulfilled));
        Assert.Equal(0, await CountEncountersOfAppointmentAsync(cancelled));
        Assert.Equal(0, await LinkViolationsAsync(s.Tenant));
        Assert.Equal(2, await CountEventsAsync(arrived));
    }

    [Fact]
    [Trait("Req", "REQ-103-1")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ103_1_two_encounters_from_the_same_appointment_at_the_same_time_let_only_one_through()
    {
        for (var round = 0; round < 3; round++)
        {
            var s = await SetUpReceptionAsync($"kakuu-0{round + 1}", $"架空第{round + 1}クリニック");
            var nurse = await LoginAsync(s.Tenant, "test-user-12", "架空 看護一", Role.Nurse);
            var p1 = await RegisterOkAsync(s.Clerk, Person(1));
            var today = await ServerTodayAsync(s.Clerk);
            var appointment = await TodayAppointmentAsync(s, p1.Id, today);

            var a = ArriveAsync(s.Clerk, p1.Id, s, appointment);
            var b = ArriveAsync(nurse, p1.Id, s, appointment);
            var results = await Task.WhenAll(a, b);

            Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Created));
            var winner = results.Single(r => r.StatusCode == HttpStatusCode.Created);
            var loser = results.Single(r => r.StatusCode != HttpStatusCode.Created);
            // 6.3 の1（patient_day のロック）で順に並ぶので、負けた側は手順5で appointment-already-arrived になり、勝った側の受付IDを返す（10.1）
            await AssertProblemAsync(loser, HttpStatusCode.Conflict, "appointment-already-arrived");
            Assert.Equal((string)(await JsonOf(winner))!["encounterId"]!, (string?)(await JsonOf(loser))!["encounterId"]);
            Assert.Equal(1, await CountEncountersOfAppointmentAsync(appointment));
            Assert.Equal(2, await CountEventsAsync(appointment));
            Assert.Equal(0, await LinkViolationsAsync(s.Tenant));
        }
    }

    [Fact]
    [Trait("Req", "REQ-103-1")]
    [Trait("Hazard", "HZ-104")]
    public async Task REQ103_1_resending_the_same_request_returns_the_first_encounter_and_a_different_appointment_with_the_same_request_id_is_409()
    {
        var (s, today, p1, _) = await TwoSameReadingPatientsAsync();
        var a = await TodayAppointmentAsync(s, p1.Id, today);
        var b = await TodayAppointmentAsync(s, p1.Id, today, "01:00");
        var requestId = Guid.NewGuid();

        var first = await ArriveAsync(s.Clerk, p1.Id, s, a, requestId: requestId);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var encounterId = (string)(await JsonOf(first))!["encounterId"]!;
        var events = await CountEventsAsync(a);
        var audits = await CountAuditAsync(s.Tenant, "reception.encounter_created", null);

        var resend = await ArriveAsync(s.Clerk, p1.Id, s, a, requestId: requestId);
        Assert.Equal(HttpStatusCode.OK, resend.StatusCode);
        Assert.Equal(encounterId, (string)(await JsonOf(resend))!["encounterId"]!);

        // appointmentId も「中身が同じか」の比べに入る
        await AssertProblemAsync(await ArriveAsync(s.Clerk, p1.Id, s, b, requestId: requestId), HttpStatusCode.Conflict, "request-id-reused");
        // 予約なしで同じ requestId を送っても、中身が違う
        await AssertProblemAsync(await CreateAsync(s.Clerk, CreateBody(p1.Id, s, requestId: requestId)), HttpStatusCode.Conflict, "request-id-reused");

        Assert.Equal(1, await CountEncountersAsync(s.Tenant));
        Assert.Equal(events, await CountEventsAsync(a));
        Assert.Equal(audits, await CountAuditAsync(s.Tenant, "reception.encounter_created", null));
        Assert.Equal("booked", await StatusInDbAsync(b));
    }

    // ---------- 認可（8.1、7.1 の最後の段落）：受付の権限で決まる ----------

    [Fact]
    [Trait("Req", "REQ-103-1")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ103_1_dietitian_and_admin_cannot_arrive_from_an_appointment_403_with_a_denied_record_and_nothing_written()
    {
        var (s, today, p1, _) = await TwoSameReadingPatientsAsync();
        var dietitian = await LoginAsync(s.Tenant, "test-user-13", "架空 栄養一", Role.Dietitian);
        var admin = await LoginAsync(s.Tenant, "test-user-14", "架空 管理一", Role.Admin);
        var appointment = await TodayAppointmentAsync(s, p1.Id, today);
        var snapshot = await AppointmentRowsSnapshotAsync(s.Tenant);
        var denied = await CountDeniedAuditAsync(s.Tenant);

        Assert.Equal(HttpStatusCode.Forbidden, (await ArriveAsync(dietitian, p1.Id, s, appointment)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ArriveAsync(admin, p1.Id, s, appointment)).StatusCode);

        Assert.Equal(denied + 2, await CountDeniedAuditAsync(s.Tenant));
        Assert.Equal(0, await CountEncountersAsync(s.Tenant));
        Assert.Equal(snapshot, await AppointmentRowsSnapshotAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-103-1")]
    public async Task REQ103_1_nurse_and_physician_can_arrive_from_an_appointment_and_the_record_shows_who_did_it()
    {
        var (s, today, p1, p2) = await TwoSameReadingPatientsAsync();
        var nurse = await LoginAsync(s.Tenant, "test-user-12", "架空 看護一", Role.Nurse);
        var a = await TodayAppointmentAsync(s, p1.Id, today);
        var b = await TodayAppointmentAsync(s, p2.Id, today);

        await ArriveOkAsync(nurse, p1.Id, s, a);
        await ArriveOkAsync(s.Physician, p2.Id, s, b);

        Assert.Equal("arrived", await StatusInDbAsync(a));
        Assert.Equal("arrived", await StatusInDbAsync(b));
        Assert.Equal(s.PhysicianStaff.StaffId, (await EventRowsAsync(b))[1]["changed_by"]);
    }

    [Fact]
    [Trait("Req", "REQ-103-1")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ103_1_a_malformed_appointmentId_is_400_and_writes_nothing()
    {
        var (s, _, p1, _) = await TwoSameReadingPatientsAsync();
        var body = CreateBody(p1.Id, s);
        body["appointmentId"] = "not-a-guid";

        Assert.Equal(HttpStatusCode.BadRequest, (await CreateAsync(s.Clerk, body)).StatusCode);
        Assert.Equal(0, await CountEncountersAsync(s.Tenant));
    }

    // ---------- 予約なしの受付は今のまま（3.3、6.2 の不変条件） ----------

    [Fact]
    [Trait("Req", "REQ-101-8")]
    public async Task REQ101_8_an_encounter_without_an_appointment_has_a_null_link_and_does_not_touch_the_appointments_of_the_same_patient()
    {
        var (s, today, p1, _) = await TwoSameReadingPatientsAsync();
        var appointment = await TodayAppointmentAsync(s, p1.Id, today);
        var snapshot = await AppointmentRowsSnapshotAsync(s.Tenant);

        var encounterId = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));

        Assert.Null(await EncounterAppointmentInDbAsync(encounterId));
        Assert.Null((await GetEncounterAsync(s.Clerk, encounterId))["appointmentId"]);
        Assert.Equal(snapshot, await AppointmentRowsSnapshotAsync(s.Tenant)); // 予約は「予約済み」のまま。勝手に結び付けない
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "reception.appointment_status_changed", p1.Id));
    }

    // ---------- 6.4：受付の取消による戻し（HZ-204 の (b)） ----------

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ101_8_cancelling_a_linked_encounter_returns_the_appointment_to_booked_and_records_from_status_staff_and_time()
    {
        var (s, today, p1, _) = await TwoSameReadingPatientsAsync();
        var appointment = await TodayAppointmentAsync(s, p1.Id, today);
        var encounterId = await ArriveOkAsync(s.Clerk, p1.Id, s, appointment);
        var arrivedContent = ContentOf((await EventRowsAsync(appointment))[1]);

        var response = await CancelAsync(s.Clerk, encounterId, p1.Id, "架空の誤りの理由");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(appointment, (string?)(await JsonOf(response))!["restoredAppointmentId"]);
        Assert.Equal("cancelled", await EncounterStatusInDbAsync(encounterId));
        Assert.Equal("booked", await StatusInDbAsync(appointment));
        var events = await EventRowsAsync(appointment);
        Assert.Equal("created,arrived,encounter_cancelled", Causes(events));
        var last = events[2];
        Assert.Equal("arrived", last["from_status"]);
        Assert.Equal("booked", last["to_status"]);
        Assert.Equal(2, last["previous_sequence"]);
        Assert.Equal(s.ClerkStaffId, last["changed_by"]);
        Assert.Null(last["encounter_id"]);
        Assert.Null(last["reason"]); // 取消の理由は受付の遷移に残り、予約の出来事には写さない
        Assert.Equal(arrivedContent, ContentOf(last));
        Assert.Equal(true, await ScalarAdminAsync("SELECT abs(extract(epoch FROM (now() - changed_at))) < 60 FROM reception.appointment_event WHERE appointment_id = @a AND sequence = 3", ("a", Guid.Parse(appointment))));

        Assert.Equal(1, await CountAuditAsync(s.Tenant, "reception.encounter_cancelled", p1.Id));
        Assert.Equal(2, await CountAuditAsync(s.Tenant, "reception.appointment_status_changed", p1.Id)); // 来院・戻し
        Assert.Equal(0, await CountLiveEncountersOfAppointmentAsync(appointment));
        Assert.Equal(0, await LinkViolationsAsync(s.Tenant));
        // 戻した予約は予約一覧で「予約済み」で、結び付いた受付IDはない
        var row = ApptRowOf(await ListApptOkAsync(s.Clerk, today), appointment)!;
        Assert.Equal("booked", (string)row["status"]!);
        Assert.Null(row["encounterId"]);
    }

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ101_8_after_the_return_the_appointment_can_be_arrived_again_with_the_right_patient_but_not_with_the_wrong_one()
    {
        var (s, today, p1, p2) = await TwoSameReadingPatientsAsync();
        // 電話で同じ読みの別の患者 p1 を選んで予約し、来院したのは p2 だった、という誤り（10.2）
        var appointment = await TodayAppointmentAsync(s, p1.Id, today);
        var wrong = await ArriveOkAsync(s.Clerk, p1.Id, s, appointment);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, wrong, p1.Id, "架空の取り違え")).StatusCode);

        // 予約の患者は変わらないので、p2 では結び付けられない。誤りは予約の取消（登録の誤り）→ 正しい患者で予約し直し
        await AssertProblemAsync(await ArriveAsync(s.Clerk, p2.Id, s, appointment), HttpStatusCode.Conflict, "appointment-patient-mismatch");
        var sequence = await LastSequenceInDbAsync(appointment);
        Assert.Equal(HttpStatusCode.OK, (await CancelApptAsync(s.Clerk, appointment, p1.Id, sequence, "entered_in_error")).StatusCode);
        var fresh = await SeedBookedAsync(s, p2.Id, today);
        var right = await ArriveOkAsync(s.Clerk, p2.Id, s, fresh);

        Assert.Equal(fresh, await EncounterAppointmentInDbAsync(right));
        Assert.Equal("cancelled", await StatusInDbAsync(appointment));
        Assert.Equal(0, await LinkViolationsAsync(s.Tenant));

        // 取り消していない側でも、受付を取り消した予約から、同じ患者の受付をもう一度作れる
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, right, p2.Id, "架空の理由")).StatusCode);
        var again = await ArriveOkAsync(s.Clerk, p2.Id, s, fresh);
        Assert.NotEqual(right, again);
        Assert.Equal("arrived", await StatusInDbAsync(fresh));
        Assert.Equal(Guid.Parse(again), (await EventRowsAsync(fresh)).Last()["encounter_id"]);
        Assert.Equal(1, await CountLiveEncountersOfAppointmentAsync(fresh));
    }

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ101_8_cancelling_an_encounter_from_another_patients_screen_is_409_and_keeps_the_appointment_arrived()
    {
        var (s, today, p1, p2) = await TwoSameReadingPatientsAsync();
        var appointment = await TodayAppointmentAsync(s, p1.Id, today);
        var encounterId = await ArriveOkAsync(s.Clerk, p1.Id, s, appointment);
        var snapshot = await AppointmentRowsSnapshotAsync(s.Tenant);

        var response = await CancelAsync(s.Clerk, encounterId, p2.Id, "架空の理由");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("accepted", await EncounterStatusInDbAsync(encounterId));
        Assert.Equal(snapshot, await AppointmentRowsSnapshotAsync(s.Tenant));
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "reception.encounter_cancelled", null));
    }

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ101_8_cancelling_an_encounter_that_has_a_record_is_refused_and_the_appointment_stays_arrived()
    {
        var (s, today, p1, _) = await TwoSameReadingPatientsAsync();
        var appointment = await TodayAppointmentAsync(s, p1.Id, today);
        var encounterId = await ArriveOkAsync(s.Clerk, p1.Id, s, appointment);
        await DraftAsync(s.Physician, encounterId, p1.Id);
        var snapshot = await AppointmentRowsSnapshotAsync(s.Tenant);

        await AssertProblemAsync(await CancelAsync(s.Clerk, encounterId, p1.Id, "架空の理由"), HttpStatusCode.Conflict, "encounter-has-records");

        Assert.Equal("arrived", await StatusInDbAsync(appointment));
        Assert.Equal(snapshot, await AppointmentRowsSnapshotAsync(s.Tenant));
        Assert.Equal(0, await LinkViolationsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-101-8")]
    public async Task REQ101_8_cancelling_an_encounter_without_an_appointment_leaves_every_appointment_alone_and_has_no_restored_id()
    {
        var (s, today, p1, _) = await TwoSameReadingPatientsAsync();
        var appointment = await TodayAppointmentAsync(s, p1.Id, today);
        var encounterId = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        var snapshot = await AppointmentRowsSnapshotAsync(s.Tenant);

        var response = await CancelAsync(s.Clerk, encounterId, p1.Id, "架空の理由");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null((await JsonOf(response))!["restoredAppointmentId"]);
        Assert.Equal(snapshot, await AppointmentRowsSnapshotAsync(s.Tenant));
        Assert.Equal("booked", await StatusInDbAsync(appointment));
    }

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ101_8_resending_the_cancel_after_another_encounter_arrived_changes_nothing_and_keeps_the_appointment_arrived_with_the_new_encounter()
    {
        var (s, today, p1, _) = await TwoSameReadingPatientsAsync();
        var appointment = await TodayAppointmentAsync(s, p1.Id, today);
        var a = await ArriveOkAsync(s.Clerk, p1.Id, s, appointment);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, a, p1.Id, "架空の理由")).StatusCode);
        var b = await ArriveOkAsync(s.Clerk, p1.Id, s, appointment);
        var snapshot = await AppointmentRowsSnapshotAsync(s.Tenant);
        var audits = await CountAuditAsync(s.Tenant, "reception.appointment_status_changed", null);

        var resend = await CancelAsync(s.Clerk, a, p1.Id, "架空の理由");

        Assert.Equal(HttpStatusCode.OK, resend.StatusCode);
        Assert.Equal(appointment, (string?)(await JsonOf(resend))!["restoredAppointmentId"]); // 予約のいまの状態でなく、この受付を指す encounter_cancelled の出来事から引く（6.4）
        Assert.Equal("arrived", await StatusInDbAsync(appointment));
        Assert.Equal(Guid.Parse(b), (await EventRowsAsync(appointment)).Last()["encounter_id"]);
        Assert.Equal(4, await CountEventsAsync(appointment));
        Assert.Equal(snapshot, await AppointmentRowsSnapshotAsync(s.Tenant));
        Assert.Equal(audits, await CountAuditAsync(s.Tenant, "reception.appointment_status_changed", null));
        Assert.Equal("accepted", await EncounterStatusInDbAsync(b));
        Assert.Equal(0, await LinkViolationsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ101_8_if_the_appointment_is_in_an_unexpected_state_the_cancel_still_goes_through_the_appointment_stays_and_the_mismatch_is_audited_and_logged_without_patient_data()
    {
        var (s, today, p1, _) = await TwoSameReadingPatientsAsync();
        // 予約にメモを入れておく（ログにメモが出ないことの確かめを、メモがある予約で行う。#306 の申し送り、#376）
        var appointment = await SeedBookedAsync(s, p1.Id, today, "00:00", memo: "架空のメモ：検査の準備");
        var encounterId = await ArriveOkAsync(s.Clerk, p1.Id, s, appointment);
        // 業務の道では起きない食い違いを管理用の接続で作る：記録がないのに予約だけ「受診済み」
        await AdminExecAsync("""
            INSERT INTO reception.appointment_event (id, tenant_id, appointment_id, sequence, previous_sequence, from_status, to_status, cause, service_date, start_time,
                duration_minutes, department_id, attending_physician, kind, memo, encounter_id, changed_by)
            SELECT gen_random_uuid(), tenant_id, appointment_id, 3, 2, 'arrived', 'fulfilled', 'fulfilled', service_date, start_time,
                duration_minutes, department_id, attending_physician, kind, memo, encounter_id, changed_by
              FROM reception.appointment_event WHERE appointment_id = @a AND sequence = 2
            """, ("a", Guid.Parse(appointment)));
        await AdminExecAsync("UPDATE reception.appointment_state SET status = 'fulfilled', last_sequence = 3 WHERE appointment_id = @a", ("a", Guid.Parse(appointment)));
        var snapshot = await AppointmentRowsSnapshotAsync(s.Tenant);
        var mismatches = await CountAuditAsync(s.Tenant, InconsistencyAudit, p1.Id);
        var logsBefore = Logs.Lines.Count;

        var response = await CancelAsync(s.Clerk, encounterId, p1.Id, "架空の取消の理由");

        // 14節の8（344周の決定）：取消は通し、予約の行は変えずに残し、食い違いを監査とログで知らせる（誤った受付を取り消せない害のほうが大きい）
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null((await JsonOf(response))!["restoredAppointmentId"]); // 戻していない
        Assert.Equal("cancelled", await EncounterStatusInDbAsync(encounterId));
        Assert.Equal(snapshot, await AppointmentRowsSnapshotAsync(s.Tenant));
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "reception.encounter_cancelled", p1.Id));
        Assert.Equal(mismatches + 1, await CountAuditAsync(s.Tenant, InconsistencyAudit, p1.Id));
        AssertLogCarriesNoPatientData(logsBefore, appointment, "架空の取消の理由");
    }

    private static string InconsistencyAudit => "reception.appointment_inconsistency_detected";

    /// <summary>
    /// 食い違いを知らせるログに、予約か受付のIDは出るが、氏名・メモ・取消の理由は出ない（8.3）。
    /// 予約のIDが出ることは、操作より後の行（logsBefore 行目より後）だけで見る（予約の作成・来院のログに出たIDで通ってしまわないように。PR #370 のコードのレビューの推奨1）。
    /// 患者情報が出ないことは、試験の始めからのすべての行で見る。
    /// </summary>
    private void AssertLogCarriesNoPatientData(int logsBefore, string appointmentId, params string[] forbidden)
    {
        var lines = Logs.Lines;
        Assert.Contains(lines.Skip(logsBefore), l => l.Contains(appointmentId, StringComparison.OrdinalIgnoreCase));
        foreach (var fragment in forbidden.Concat(["架空　太郎", "カクウ", "架空のメモ"]))
            Assert.DoesNotContain(lines, l => l.Contains(fragment, StringComparison.Ordinal));
    }

    // ---------- 6.5：記録の確定による「受診済み」 ----------

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ101_8_finalizing_the_record_of_a_linked_encounter_makes_the_appointment_fulfilled_and_a_second_finalize_changes_nothing()
    {
        var (s, today, p1, p2) = await TwoSameReadingPatientsAsync();
        var appointment = await TodayAppointmentAsync(s, p1.Id, today);
        var otherAppointment = await TodayAppointmentAsync(s, p2.Id, today);
        var encounterId = await ArriveOkAsync(s.Clerk, p1.Id, s, appointment);
        await ArriveOkAsync(s.Clerk, p2.Id, s, otherAppointment);
        var (recordId, revision) = await DraftAsync(s.Physician, encounterId, p1.Id);

        Assert.Equal(HttpStatusCode.OK, (await FinalizeRecordAsync(s.Physician, recordId, p1.Id, encounterId, revision)).StatusCode);

        Assert.Equal("fulfilled", await StatusInDbAsync(appointment));
        var events = await EventRowsAsync(appointment);
        Assert.Equal("created,arrived,fulfilled", Causes(events));
        Assert.Equal("arrived", events[2]["from_status"]);
        Assert.Equal(Guid.Parse(encounterId), events[2]["encounter_id"]);
        Assert.Equal(s.PhysicianStaff.StaffId, events[2]["changed_by"]);
        Assert.Equal(ContentOf(events[1]), ContentOf(events[2]));
        Assert.Equal("arrived", await StatusInDbAsync(otherAppointment)); // 別の患者の予約は動かない
        Assert.Equal(2, await CountAuditAsync(s.Tenant, "reception.appointment_status_changed", p1.Id)); // 来院・受診済み

        // 2件目の確定（別の記録）では変わらない
        await FinalizeOkAsync(s.Physician, encounterId, p1.Id);
        Assert.Equal(3, await CountEventsAsync(appointment));
        Assert.Equal("fulfilled", await StatusInDbAsync(appointment));
        Assert.Equal(0, await LinkViolationsAsync(s.Tenant));

        // 受診済みになった予約は変えられず、取り消せない
        Assert.Equal(HttpStatusCode.Conflict, (await CancelApptAsync(s.Clerk, appointment, p1.Id, 3)).StatusCode);
        Assert.Equal(3, await CountEventsAsync(appointment));
    }

    [Theory]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    [InlineData("appointment-went-back-to-booked")]
    [InlineData("appointment-cancelled")]
    public async Task REQ101_8_if_the_appointment_is_in_an_unexpected_state_the_finalize_still_goes_through_the_appointment_stays_and_the_mismatch_is_audited_and_logged_without_patient_data(string unexpected)
    {
        var (s, today, p1, _) = await TwoSameReadingPatientsAsync();
        // 予約にメモを入れておく（ログにメモが出ないことの確かめを、メモがある予約で行う。#306 の申し送り、#376）
        var appointment = await SeedBookedAsync(s, p1.Id, today, "00:00", memo: "架空のメモ：検査の準備");
        var encounterId = await ArriveOkAsync(s.Clerk, p1.Id, s, appointment);
        var (recordId, revision) = await DraftAsync(s.Physician, encounterId, p1.Id);
        // 業務の道では起きない食い違いを管理用の接続で作る（不具合・移行のずれの想定）。受付は取り消さず「来院」のまま、予約だけを動かす。
        // いまの状態は最後の出来事と一致しなければならない（T-1 の外部キー）ので、取消の試験と同じく、出来事を足してから状態を動かす。
        // 出来事は CHECK（ck_appointment_event_cause）が許す移り変わりだけで作る：予定へ戻る（arrived → booked）、さらに取消（booked → cancelled）。
        await AdminExecAsync("""
            INSERT INTO reception.appointment_event (id, tenant_id, appointment_id, sequence, previous_sequence, from_status, to_status, cause, service_date, start_time,
                duration_minutes, department_id, attending_physician, kind, memo, encounter_id, changed_by)
            SELECT gen_random_uuid(), tenant_id, appointment_id, 3, 2, 'arrived', 'booked', 'encounter_cancelled', service_date, start_time,
                duration_minutes, department_id, attending_physician, kind, memo, NULL, changed_by
              FROM reception.appointment_event WHERE appointment_id = @a AND sequence = 2
            """, ("a", Guid.Parse(appointment)));
        switch (unexpected)
        {
            case "appointment-went-back-to-booked":
                await AdminExecAsync("UPDATE reception.appointment_state SET status = 'booked', last_sequence = 3 WHERE appointment_id = @a", ("a", Guid.Parse(appointment)));
                break;
            default: // appointment-cancelled
                await AdminExecAsync("""
                    INSERT INTO reception.appointment_event (id, tenant_id, appointment_id, sequence, previous_sequence, from_status, to_status, cause, service_date, start_time,
                        duration_minutes, department_id, attending_physician, kind, memo, encounter_id, cancel_reason_kind, changed_by)
                    SELECT gen_random_uuid(), tenant_id, appointment_id, 4, 3, 'booked', 'cancelled', 'cancelled', service_date, start_time,
                        duration_minutes, department_id, attending_physician, kind, memo, NULL, 'entered_in_error', changed_by
                      FROM reception.appointment_event WHERE appointment_id = @a AND sequence = 3
                    """, ("a", Guid.Parse(appointment)));
                await AdminExecAsync("UPDATE reception.appointment_state SET status = 'cancelled', last_sequence = 4 WHERE appointment_id = @a", ("a", Guid.Parse(appointment)));
                break;
        }
        Assert.NotEqual("cancelled", await EncounterStatusInDbAsync(encounterId)); // 受付は取り消していない（予約だけが想定外の状態）
        Assert.Equal(unexpected == "appointment-cancelled" ? "cancelled" : "booked", await StatusInDbAsync(appointment)); // 準備が効いている

        var snapshot = await AppointmentRowsSnapshotAsync(s.Tenant);
        var mismatches = await CountAuditAsync(s.Tenant, InconsistencyAudit, p1.Id);
        var logsBefore = Logs.Lines.Count;

        var response = await FinalizeRecordAsync(s.Physician, recordId, p1.Id, encounterId, revision);

        // 14節の8（344周の決定）：確定は通し（医師の記録を止めない）、予約の行は変えずに残し、食い違いを監査とログで知らせる
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("examination_finished", await EncounterStatusInDbAsync(encounterId));
        // 記録の版が確定として残った（予約の食い違いのために医師の記録が失われない。HZ-206。#306 の申し送り、#376）
        Assert.Equal(1L, await CountAsync("SELECT count(*) FROM records.record_version WHERE record_id = @r AND version_number = 1 AND finalized_from_revision = @v",
            ("r", Guid.Parse(recordId)), ("v", revision)));
        Assert.Equal(snapshot, await AppointmentRowsSnapshotAsync(s.Tenant)); // 別の予約を「受診済み」にもしない
        Assert.Equal(mismatches + 1, await CountAuditAsync(s.Tenant, InconsistencyAudit, p1.Id));
        AssertLogCarriesNoPatientData(logsBefore, appointment, "架空の訴え", "架空の所見", "架空の評価", "架空の計画");
    }

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ101_8_finalizing_the_record_of_an_encounter_without_an_appointment_touches_no_appointment()
    {
        var (s, today, p1, _) = await TwoSameReadingPatientsAsync();
        var appointment = await TodayAppointmentAsync(s, p1.Id, today);
        var encounterId = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));

        await FinalizeOkAsync(s.Physician, encounterId, p1.Id);

        Assert.Equal("booked", await StatusInDbAsync(appointment)); // 同じ患者の同じ日の予約でも、結び付いていなければ受診済みにしない
        Assert.Equal(1, await CountEventsAsync(appointment));
    }

    // ---------- 来院した予約は、予約の側から取消・変更できない（6.1。予約と受付が食い違う道を作らない） ----------

    [Fact]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ101_8_an_arrived_appointment_cannot_be_cancelled_or_changed_from_the_appointment_side()
    {
        var (s, today, p1, _) = await TwoSameReadingPatientsAsync();
        var appointment = await TodayAppointmentAsync(s, p1.Id, today);
        var encounterId = await ArriveOkAsync(s.Clerk, p1.Id, s, appointment);
        var snapshot = await AppointmentRowsSnapshotAsync(s.Tenant);

        await AssertProblemAsync(await CancelApptAsync(s.Clerk, appointment, p1.Id, 2), HttpStatusCode.Conflict, "appointment-arrived");
        Assert.Equal(HttpStatusCode.Conflict, (await ChangeAsync(s.Clerk, appointment, p1.Id, 2, new JsonObject { ["memo"] = "架空のメモ" })).StatusCode);

        Assert.Equal(snapshot, await AppointmentRowsSnapshotAsync(s.Tenant));
        Assert.Equal("accepted", await EncounterStatusInDbAsync(encounterId));
    }
}
