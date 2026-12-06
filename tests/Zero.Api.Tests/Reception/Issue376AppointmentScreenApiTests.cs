using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 予約の画面（#376。#306 の T-3、リスクA）が要る API の足し分の受入試験。実装より先に、実装者とは別に qa が書いた。
/// 設計メモ docs/specs/appointments.md 13.11（画面から要る API）。画面そのものの試験は web/src/appointments/appointments.test.tsx。
/// 設計メモが項目名まで決めていなくて推測した点（実装のとき食い違えば、設計メモか試験のどちらかを直す）：
/// (1) 一覧の応答の項目名：serverNow（ISO 8601 の時刻）・overdueCount（整数）・mismatchCount（整数）。行は encounterMismatch（真偽）・mismatchEncounterId（文字か null）。
/// (2) 「日をまたいだ一覧」は GET /api/appointments?view=overdue。応答の形は日ごとの一覧と同じ（items）で、行の overdue は true。予約の日の古い順。
/// (3) 数える期間は T-3 で決めると書かれている。試験は「過去90日の中」だけを確かめ、期間の外の扱い（下限なしか、分けて出すか）は決めない。
///     ただし、期間の外の件が「黙って件数から消える」ことは起きてよい形にしない：試験は 120日前の予約を使わない。
/// (4) 管理栄養士：overdueCount・mismatchCount・view=overdue のどれも、栄養指導の行だけで数える（13.11 の1）。
/// (5) 食い違いの組は、管理用の接続で作る（T-2 の試験と同じ作り方）。
/// 架空のデータだけ。
/// </summary>
[Trait("Issue", "376")]
public sealed class Issue376AppointmentScreenApiTests : Issue368Base
{
    private async Task<(Setup S, DateOnly Today, Registered P1)> SetUpWithPatientAsync()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        return (s, await ServerTodayAsync(s.Clerk), p1);
    }

    [Fact]
    [Trait("Req", "REQ-101-3")]
    public async Task REQ101_3_the_daily_list_has_the_server_time_and_the_counts_of_overdue_and_mismatched_appointments_even_when_zero()
    {
        var (s, _, _) = await SetUpWithPatientAsync();

        var list = await ListApptOkAsync(s.Clerk);

        Assert.True(DateTimeOffset.TryParse((string?)list["serverNow"], out _), "serverNow がない（端末の時計を使わず、サーバーの時刻で「10:42 時点」を出す）");
        Assert.Equal(0, (int)list["overdueCount"]!);
        Assert.Equal(0, (int)list["mismatchCount"]!);
    }

    [Fact]
    [Trait("Req", "REQ-101-4")]
    [Trait("Hazard", "HZ-201")]
    public async Task HZ201_overdue_view_returns_unprocessed_appointments_before_today_oldest_first_and_the_count_matches()
    {
        var (s, today, p1) = await SetUpWithPatientAsync();
        var old = await SeedBookedAsync(s, p1.Id, today.AddDays(-10));
        var recent = await SeedBookedAsync(s, p1.Id, today.AddDays(-2), "11:00");
        var todays = await SeedBookedAsync(s, p1.Id, today, "13:00"); // 本日はまだ「過ぎて」いない
        var future = await SeedBookedAsync(s, p1.Id, today.AddDays(3));
        // 来院せずにした予約は片付いている
        var done = await SeedBookedAsync(s, p1.Id, today.AddDays(-5));
        Assert.Equal(HttpStatusCode.OK, (await NoShowAsync(s.Clerk, done, p1.Id, 1)).StatusCode);

        var response = await s.Clerk.GetAsync($"{Appt}?view=overdue");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var view = (await JsonOf(response))!;
        var ids = view["items"]!.AsArray().Select(r => (string)r!["appointmentId"]!).ToList();

        Assert.Equal([old, recent], ids); // 予約の日の古い順
        Assert.All(view["items"]!.AsArray(), r => Assert.True((bool)r!["overdue"]!));
        Assert.DoesNotContain(todays, ids);
        Assert.DoesNotContain(future, ids);
        Assert.DoesNotContain(done, ids);
        Assert.Equal(2, (int)(await ListApptOkAsync(s.Clerk))["overdueCount"]!); // 件数と一覧が食い違わない
    }

    [Fact]
    [Trait("Req", "REQ-101-4")]
    [Trait("Hazard", "HZ-205")]
    public async Task HZ205_overdue_rows_carry_the_identity_of_the_patient_and_are_matched_by_patient_id()
    {
        var (s, today, p1) = await SetUpWithPatientAsync();
        var p2 = await RegisterOkAsync(s.Clerk, Person(2), Decision(p1.Id)); // 同じ読み
        var a1 = await SeedBookedAsync(s, p1.Id, today.AddDays(-3), "09:00");
        var a2 = await SeedBookedAsync(s, p2.Id, today.AddDays(-3), "09:30");

        var view = (await JsonOf(await s.Clerk.GetAsync($"{Appt}?view=overdue")))!;

        var r1 = ApptRowOf(view, a1)!;
        var r2 = ApptRowOf(view, a2)!;
        Assert.Equal(p1.Id, (string)r1["patientId"]!);
        Assert.Equal(p2.Id, (string)r2["patientId"]!);
        Assert.True((bool)r1["hasSameKana"]!);
        Assert.True((bool)r2["hasSameKana"]!);
        Assert.NotNull(r1["birthDate"]);
        Assert.NotNull(r1["patientNumber"]);
    }

    [Theory]
    [Trait("Req", "REQ-101-8")]
    [InlineData("date=2026-13-40")]
    [InlineData("view=everything")]
    public async Task REQ101_8_bad_list_inputs_are_rejected_with_400_and_return_no_rows(string query)
    {
        var (s, today, p1) = await SetUpWithPatientAsync();
        await SeedBookedAsync(s, p1.Id, today.AddDays(-3));

        var response = await s.Clerk.GetAsync($"{Appt}?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-107")]
    [Trait("Hazard", "HZ-205")]
    public async Task REQ107_dietitian_sees_only_nutrition_rows_in_overdue_view_and_in_both_counts_and_never_learns_of_other_rows()
    {
        var (s, today, p1) = await SetUpWithPatientAsync();
        var dietitian = await LoginAsync(s.Tenant, "test-user-13", "架空 栄養一", Role.Dietitian);
        var consult = await SeedBookedAsync(s, p1.Id, today.AddDays(-4), "09:00");
        var nutrition = await SeedBookedAsync(s, p1.Id, today.AddDays(-4), "10:00", "nutrition_guidance");

        var view = (await JsonOf(await dietitian.GetAsync($"{Appt}?view=overdue")))!;
        var ids = view["items"]!.AsArray().Select(r => (string)r!["appointmentId"]!).ToList();
        var daily = await ListApptOkAsync(dietitian);

        Assert.Equal([nutrition], ids);
        Assert.DoesNotContain(consult, ids);
        Assert.Equal(1, (int)daily["overdueCount"]!); // 診察の予約を数えない（数えると、あることを知らせてしまう）
        Assert.Equal(0, (int)daily["mismatchCount"]!);
    }

    [Theory]
    [Trait("Req", "REQ-101-1")]
    [InlineData(Role.Admin)]
    public async Task REQ101_1_staff_without_appointment_view_gets_403_from_overdue_view_and_the_count(Role role)
    {
        var (s, today, p1) = await SetUpWithPatientAsync();
        await SeedBookedAsync(s, p1.Id, today.AddDays(-3));
        var other = await LoginAsync(s.Tenant, "test-user-20", "架空 管理一", role);

        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync($"{Appt}?view=overdue")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync(Appt)).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-702")]
    [Trait("Hazard", "ISO")]
    public async Task ISO_overdue_view_and_counts_never_include_another_tenants_appointments()
    {
        var (s, today, p1) = await SetUpWithPatientAsync();
        await SeedBookedAsync(s, p1.Id, today.AddDays(-3));
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var q1 = await RegisterOkAsync(other.Clerk, Person(1));
        await SeedBookedAsync(other, q1.Id, today.AddDays(-2));
        await SeedBookedAsync(other, q1.Id, today.AddDays(-1), "10:00");

        var mine = (await JsonOf(await s.Clerk.GetAsync($"{Appt}?view=overdue")))!;

        Assert.Single(mine["items"]!.AsArray());
        Assert.Equal(1, (int)(await ListApptOkAsync(s.Clerk))["overdueCount"]!);
    }

    [Fact]
    [Trait("Hazard", "HZ-206")]
    public async Task HZ206_arrived_appointment_whose_encounter_was_cancelled_outside_the_business_path_is_marked_mismatch_in_row_and_count()
    {
        var (s, today, p1) = await SetUpWithPatientAsync();
        var appointment = await TodayAppointmentAsync(s, p1.Id, today);
        var encounterId = await ArriveOkAsync(s.Clerk, p1.Id, s, appointment);
        var normal = await TodayAppointmentAsync(s, p1.Id, today, "01:00");

        // (a) 予約は来院のまま、最後の出来事の受付だけが取り消されている（業務の道では起きない形を管理用の接続で作る）
        // 受付のいまの状態は実在する遷移の行き先と一致する外部キーがあるので、取消の遷移の行を足してから状態を変える（予約の出来事は足さない）
        await AdminExecAsync("""
            INSERT INTO reception.encounter_status_change (id, tenant_id, encounter_id, sequence, from_status, to_status, cause, reason, changed_by)
            SELECT gen_random_uuid(), tenant_id, encounter_id, 2, 'accepted', 'cancelled', 'cancelled', '架空の理由', changed_by
              FROM reception.encounter_status_change WHERE encounter_id = @e AND sequence = 1
            """, ("e", Guid.Parse(encounterId)));
        await AdminExecAsync("UPDATE reception.encounter_state SET status = 'cancelled', last_sequence = 2 WHERE encounter_id = @e", ("e", Guid.Parse(encounterId)));

        var list = await ListApptOkAsync(s.Clerk);
        var row = ApptRowOf(list, appointment)!;

        Assert.True((bool)row["encounterMismatch"]!);
        Assert.Equal(1, (int)list["mismatchCount"]!);
        Assert.False((bool)ApptRowOf(list, normal)!["encounterMismatch"]!); // 正しい行に印を付けない（付けすぎると見分けられなくなる）
        var patient = (await JsonOf(await PatientApptsAsync(s.Clerk, p1.Id)))!;
        Assert.True((bool)ApptRowOf(patient, appointment)!["encounterMismatch"]!); // 患者の予約の節でも同じ
    }

    [Fact]
    [Trait("Hazard", "HZ-206")]
    public async Task HZ206_booked_appointment_still_pointed_to_by_a_live_encounter_is_mismatch_and_names_that_encounter_for_the_jump()
    {
        var (s, today, p1) = await SetUpWithPatientAsync();
        var appointment = await TodayAppointmentAsync(s, p1.Id, today);
        var encounterId = await ArriveOkAsync(s.Clerk, p1.Id, s, appointment);
        // (b) 受付は取り消していないのに、予約が予約済みに戻っている
        await AdminExecAsync("""
            INSERT INTO reception.appointment_event (id, tenant_id, appointment_id, sequence, previous_sequence, from_status, to_status, cause, service_date, start_time,
                duration_minutes, department_id, attending_physician, kind, memo, encounter_id, changed_by)
            SELECT gen_random_uuid(), tenant_id, appointment_id, 3, 2, 'arrived', 'booked', 'encounter_cancelled', service_date, start_time,
                duration_minutes, department_id, attending_physician, kind, memo, NULL, changed_by
              FROM reception.appointment_event WHERE appointment_id = @a AND sequence = 2
            """, ("a", Guid.Parse(appointment)));
        await AdminExecAsync("UPDATE reception.appointment_state SET status = 'booked', last_sequence = 3 WHERE appointment_id = @a", ("a", Guid.Parse(appointment)));

        var list = await ListApptOkAsync(s.Clerk);
        var row = ApptRowOf(list, appointment)!;

        Assert.True((bool)row["encounterMismatch"]!);
        Assert.Equal(encounterId, (string?)row["mismatchEncounterId"]); // 受付一覧で見る先は、食い違った受付
        Assert.Equal(1, (int)list["mismatchCount"]!);
    }

    [Fact]
    [Trait("Hazard", "HZ-206")]
    public async Task HZ206_arrived_appointment_also_pointed_to_by_another_live_encounter_is_mismatch_and_names_the_other_encounter_for_the_jump()
    {
        // 13.11 の2 の (b) のうち、予約は来院のままで、最後の出来事の受付と別の取り消していない受付がこの予約を指す組（6.2 の2 に反する。実装の後に足した。PR #387 のコードのレビューの必須1）
        var (s, today, p1) = await SetUpWithPatientAsync();
        var appointment = await TodayAppointmentAsync(s, p1.Id, today);
        var arrivedEncounter = await ArriveOkAsync(s.Clerk, p1.Id, s, appointment);
        var other = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s, sameDayReason: "架空の理由：検査結果の説明のため再度受付"));
        // 予約なしで作った2件目の受付を、管理用の接続でこの予約に結び付ける（業務の道では起きない形。予約の出来事は足さない）
        await AdminExecAsync("UPDATE reception.encounter SET appointment_id = @a WHERE id = @e", ("a", Guid.Parse(appointment)), ("e", Guid.Parse(other)));

        var list = await ListApptOkAsync(s.Clerk);
        var row = ApptRowOf(list, appointment)!;

        Assert.Equal("arrived", (string?)row["status"]); // 予約の状態は来院のまま（状態だけでは食い違いに気づけない組）
        Assert.Equal(arrivedEncounter, (string?)row["encounterId"]);
        Assert.True((bool)row["encounterMismatch"]!);
        Assert.Equal(other, (string?)row["mismatchEncounterId"]); // 受付一覧で見る先は、最後の出来事の受付でなく、別の受付
        Assert.Equal(1, (int)list["mismatchCount"]!);
        var patient = (await JsonOf(await PatientApptsAsync(s.Clerk, p1.Id)))!;
        Assert.True((bool)ApptRowOf(patient, appointment)!["encounterMismatch"]!); // 患者の予約の節でも同じ
    }

    [Fact]
    [Trait("Hazard", "HZ-206")]
    public async Task HZ206_a_consistent_arrival_is_not_marked_and_cancelling_the_encounter_returns_the_appointment_and_reports_it()
    {
        var (s, today, p1) = await SetUpWithPatientAsync();
        var appointment = await TodayAppointmentAsync(s, p1.Id, today);
        var encounterId = await ArriveOkAsync(s.Clerk, p1.Id, s, appointment);
        var arrived = await ListApptOkAsync(s.Clerk);
        Assert.False((bool)ApptRowOf(arrived, appointment)!["encounterMismatch"]!);

        var cancel = await CancelAsync(s.Clerk, encounterId, p1.Id, "架空の理由");

        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        Assert.Equal(appointment, (string?)(await JsonOf(cancel))!["restoredAppointmentId"]); // 画面が「予約済みに戻しました」と出す根拠
        var after = await ListApptOkAsync(s.Clerk);
        Assert.Equal("booked", (string?)ApptRowOf(after, appointment)!["status"]);
        Assert.False((bool)ApptRowOf(after, appointment)!["encounterMismatch"]!);
        Assert.Equal(0, (int)after["mismatchCount"]!);
    }

    [Fact]
    [Trait("Req", "REQ-107")]
    public async Task REQ107_dietitian_can_read_reception_options_to_make_a_nutrition_appointment_but_not_create_an_encounter()
    {
        var (s, today, p1) = await SetUpWithPatientAsync();
        var dietitian = await LoginAsync(s.Tenant, "test-user-13", "架空 栄養一", Role.Dietitian);

        var options = await dietitian.GetAsync("/api/reception/options");

        Assert.Equal(HttpStatusCode.OK, options.StatusCode); // 13.11 の11。いまは 403 で、栄養指導の予約を画面から作れない
        var created = await CreateApptAsync(dietitian, ApptBody(p1.Id, s, today.AddDays(1), kind: "nutrition_guidance"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var arrive = await ArriveAsync(dietitian, p1.Id, s, (string)(await JsonOf(created))!["appointmentId"]!);
        Assert.Equal(HttpStatusCode.Forbidden, arrive.StatusCode); // 受付は管理栄養士の権限ではない
    }

    [Fact]
    [Trait("Req", "REQ-702")]
    public async Task REQ702_staff_without_any_appointment_permission_still_gets_403_from_reception_options()
    {
        var (s, _, _) = await SetUpWithPatientAsync();
        var admin = await LoginAsync(s.Tenant, "test-user-20", "架空 管理一", Role.Admin);

        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync("/api/reception/options")).StatusCode);
    }
}
