using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 同じ日の予約の409（same-day-appointment-exists）が、appointment.manage を持たない職員（管理栄養士）に、
/// 栄養指導以外の予約を見せないことの受入試験（#385。リスクA。実装前に qa が書いた）。
/// docs/specs/appointments.md 7.1 節の357行（一覧では nutrition_guidance の行だけ）に合わせ、364行の409も種類で絞る。
/// appointment.manage を持つ職員（医師・看護師・医事職員）には、種類で絞らずに返す。作成と変更（日付の変更）の両方の口で確かめる。
/// </summary>
[Trait("Issue", "385")]
[Trait("Status", "Pending")]
public sealed class Issue385SameDayKindFilterTests : AppointmentTestBase
{
    private const string ConflictType = "urn:zero:problem:same-day-appointment-exists";

    private static JsonArray Existing(string text) => (JsonArray)JsonNode.Parse(text)!["existingAppointments"]!;

    private static Task<HttpResponseMessage> NutritionCreate(Browser b, string patientId, Setup s, DateOnly day, string time = "10:00", bool ack = false) =>
        CreateApptAsync(b, ApptBody(patientId, s, day, time, kind: "nutrition_guidance", withoutPhysician: true, sameDayAcknowledged: ack));

    /// <summary>準備用。同じ日に何件も作るので、確認済みの印を付けて医事職員が作る。</summary>
    private static Task<Created> SeedAsync(Setup s, JsonObject body)
    {
        body["sameDayAcknowledged"] = true;
        return CreateApptOkAsync(s.Clerk, body);
    }

    private static Browser StaffWithManage(Setup s, string who, Browser nurse) => who switch
    {
        "clerk" => s.Clerk,
        "physician" => s.Physician,
        _ => nurse,
    };

    /// <summary>
    /// 準備用。予約済みの予約を「来院せず」にする。来院せずの API は予約の日が今日以前のときしか使えず、
    /// 作成の口は今より前の日時を拒むため、未来の日の来院せずの予約は管理用の接続で 5.2・6.1 のとおりに入れる
    /// （2件目の出来事 marked_noshow：booked → noshow、中身は1件目の写し。いまの状態の行を2件目に合わせる）。
    /// </summary>
    private async Task MarkNoShowInDbAsync(Setup s, string appointmentId)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        async Task Exec(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            command.Parameters.AddWithValue("t", s.Tenant.Id);
            command.Parameters.AddWithValue("i", Guid.Parse(appointmentId));
            command.Parameters.AddWithValue("by", s.ClerkStaffId);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        }

        await Exec("INSERT INTO reception.appointment_event (id, tenant_id, appointment_id, sequence, previous_sequence, from_status, to_status, cause, service_date, start_time, " +
                   "duration_minutes, department_id, attending_physician, kind, memo, changed_by) " +
                   "SELECT gen_random_uuid(), tenant_id, appointment_id, 2, 1, 'booked', 'noshow', 'marked_noshow', service_date, start_time, duration_minutes, department_id, " +
                   "attending_physician, kind, memo, @by FROM reception.appointment_event WHERE tenant_id = @t AND appointment_id = @i AND sequence = 1");
        await Exec("UPDATE reception.appointment_state SET status = 'noshow', last_sequence = 2, updated_at = now() " +
                   "WHERE tenant_id = @t AND appointment_id = @i AND last_sequence = 1");
        await tx.CommitAsync(Ct);
    }

    // ---------- 作成の口 ----------

    [Fact]
    [Trait("Req", "REQ-101-5")]
    [Trait("Req", "REQ-107")]
    public async Task REQ107_create_dietitian_is_not_told_about_a_consultation_or_test_on_the_same_day_and_it_is_created_without_409()
    {
        var s = await SetUpReceptionAsync();
        var dietitian = await LoginAsync(s.Tenant, "test-user-13", "架空 栄養一", Role.Dietitian);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var consultation = await SeedAsync(s, ApptBody(patient.Id, s, day, "09:00", kind: "consultation"));
        var test = await SeedAsync(s, ApptBody(patient.Id, s, day, "09:30", kind: "test_only"));

        var response = await NutritionCreate(dietitian, patient.Id, s, day, "13:00");

        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, "診察・検査の予約だけの日は 409 にならずに作られる。実際：" + text);
        Assert.DoesNotContain(consultation.Id, text, StringComparison.Ordinal);
        Assert.DoesNotContain(test.Id, text, StringComparison.Ordinal);
        Assert.Equal(3, await CountAppointmentsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-101-5")]
    [Trait("Req", "REQ-107")]
    public async Task REQ107_create_dietitian_gets_409_with_only_the_nutrition_appointment_when_the_day_has_both_kinds()
    {
        var s = await SetUpReceptionAsync();
        var dietitian = await LoginAsync(s.Tenant, "test-user-13", "架空 栄養一", Role.Dietitian);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var consultation = await SeedAsync(s, ApptBody(patient.Id, s, day, "09:00", kind: "consultation"));
        var nutrition = await SeedAsync(s, ApptBody(patient.Id, s, day, "11:00", kind: "nutrition_guidance"));
        var test = await SeedAsync(s, ApptBody(patient.Id, s, day, "09:30", kind: "test_only"));

        var response = await NutritionCreate(dietitian, patient.Id, s, day, "14:00");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.Equal(ConflictType, (string)JsonNode.Parse(text)!["type"]!);
        var rows = Existing(text);
        var only = Assert.Single(rows);
        Assert.Equal(nutrition.Id, (string)only!["appointmentId"]!);
        Assert.Equal("11:00", (string)only["startTime"]!);
        Assert.Equal("nutrition_guidance", (string)only["kind"]!);
        Assert.DoesNotContain(consultation.Id, text, StringComparison.Ordinal);
        Assert.DoesNotContain(test.Id, text, StringComparison.Ordinal);
        Assert.DoesNotContain("09:00", text, StringComparison.Ordinal);
        Assert.DoesNotContain("09:30", text, StringComparison.Ordinal);
        Assert.Equal(3, await CountAppointmentsAsync(s.Tenant));

        // 確かめたうえでの再送は作られる
        Assert.Equal(HttpStatusCode.Created, (await NutritionCreate(dietitian, patient.Id, s, day, "14:00", ack: true)).StatusCode);
        Assert.Equal(4, await CountAppointmentsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-101-5")]
    [Trait("Req", "REQ-107")]
    public async Task REQ107_create_dietitian_does_not_count_a_cancelled_nutrition_appointment_and_other_patients_are_not_shown()
    {
        var s = await SetUpReceptionAsync();
        var dietitian = await LoginAsync(s.Tenant, "test-user-13", "架空 栄養一", Role.Dietitian);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var other = await RegisterOkAsync(s.Clerk, Person(2), Decision(patient.Id));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var cancelled = await SeedAsync(s, ApptBody(patient.Id, s, day, "09:00", kind: "nutrition_guidance"));
        Assert.Equal(HttpStatusCode.OK, (await CancelApptAsync(s.Clerk, cancelled.Id, patient.Id, 1)).StatusCode);
        await SeedAsync(s, ApptBody(other.Id, s, day, "10:00", kind: "nutrition_guidance"));

        Assert.Equal(HttpStatusCode.Created, (await NutritionCreate(dietitian, patient.Id, s, day, "13:00")).StatusCode);
    }

    [Theory]
    [InlineData("clerk")]
    [InlineData("physician")]
    [InlineData("nurse")]
    [Trait("Req", "REQ-101-5")]
    public async Task REQ101_5_create_staff_with_appointment_manage_still_see_every_kind_in_the_409(string who)
    {
        var s = await SetUpReceptionAsync();
        var browser = who switch
        {
            "clerk" => s.Clerk,
            "physician" => s.Physician,
            _ => (await LoginStaffAsync(s.Tenant, "test-user-12", "架空 看護一", Role.Nurse)).Item1,
        };
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var consultation = await SeedAsync(s, ApptBody(patient.Id, s, day, "09:00", kind: "consultation"));
        var nutrition = await SeedAsync(s, ApptBody(patient.Id, s, day, "11:00", kind: "nutrition_guidance"));
        var test = await SeedAsync(s, ApptBody(patient.Id, s, day, "09:30", kind: "test_only"));

        var response = await CreateApptAsync(browser, ApptBody(patient.Id, s, day, "15:00"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var ids = Existing(await response.Content.ReadAsStringAsync(Ct)).Select(r => (string)r!["appointmentId"]!).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { consultation.Id, nutrition.Id, test.Id }.OrderBy(x => x).ToArray(), ids);
    }

    [Fact]
    [Trait("Req", "REQ-101-5")]
    [Trait("Req", "REQ-107")]
    public async Task REQ107_create_dietitian_does_not_count_a_noshow_nutrition_appointment_and_it_is_created_without_409()
    {
        var s = await SetUpReceptionAsync();
        var dietitian = await LoginAsync(s.Tenant, "test-user-13", "架空 栄養一", Role.Dietitian);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var noShow = await SeedAsync(s, ApptBody(patient.Id, s, day, "09:00", kind: "nutrition_guidance"));
        await MarkNoShowInDbAsync(s, noShow.Id);
        var consultation = await SeedAsync(s, ApptBody(patient.Id, s, day, "10:00", kind: "consultation"));

        var response = await NutritionCreate(dietitian, patient.Id, s, day, "13:00");

        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, "来院せずの栄養指導と診察だけの日は 409 にならずに作られる。実際：" + text);
        Assert.DoesNotContain(noShow.Id, text, StringComparison.Ordinal);
        Assert.DoesNotContain(consultation.Id, text, StringComparison.Ordinal);
    }

    /// <summary>
    /// 受入条件4：appointment.manage を持つ職員が「栄養指導の予約」を作るときも、種類で絞らない。
    /// 「職員の権限で絞る」実装と「作る予約の種類で絞る」誤った実装を見分ける（PR #392 の security-reviewer の必須1）。
    /// </summary>
    [Theory]
    [InlineData("clerk")]
    [InlineData("physician")]
    [InlineData("nurse")]
    [Trait("Req", "REQ-101-5")]
    public async Task REQ101_5_create_staff_with_appointment_manage_creating_a_nutrition_appointment_still_get_409_with_every_consultation_and_test(string who)
    {
        var s = await SetUpReceptionAsync();
        var nurse = await LoginAsync(s.Tenant, "test-user-12", "架空 看護一", Role.Nurse);
        var browser = StaffWithManage(s, who, nurse);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var consultation = await SeedAsync(s, ApptBody(patient.Id, s, day, "09:00", kind: "consultation"));
        var test = await SeedAsync(s, ApptBody(patient.Id, s, day, "09:30", kind: "test_only"));

        var response = await NutritionCreate(browser, patient.Id, s, day, "13:00");

        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, "診察・検査の予約がある日に栄養指導を作ると 409。実際：" + text);
        Assert.Equal(ConflictType, (string)JsonNode.Parse(text)!["type"]!);
        var ids = Existing(text).Select(r => (string)r!["appointmentId"]!).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { consultation.Id, test.Id }.OrderBy(x => x).ToArray(), ids);
        Assert.Equal(2, await CountAppointmentsAsync(s.Tenant));

        // 確かめたうえでの再送は作られる
        Assert.Equal(HttpStatusCode.Created, (await NutritionCreate(browser, patient.Id, s, day, "13:00", ack: true)).StatusCode);
        Assert.Equal(3, await CountAppointmentsAsync(s.Tenant));
    }

    // ---------- 変更の口（日付を変える） ----------

    [Fact]
    [Trait("Req", "REQ-101-5")]
    [Trait("Req", "REQ-107")]
    public async Task REQ107_change_dietitian_moving_to_a_day_with_only_a_consultation_is_not_409_and_the_date_changes()
    {
        var s = await SetUpReceptionAsync();
        var dietitian = await LoginAsync(s.Tenant, "test-user-13", "架空 栄養一", Role.Dietitian);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        var target = today.AddDays(9);
        var consultation = await SeedAsync(s, ApptBody(patient.Id, s, target, "09:00", kind: "consultation"));
        var mine = await SeedAsync(s, ApptBody(patient.Id, s, today.AddDays(7), "10:00", kind: "nutrition_guidance"));

        var response = await ChangeAsync(dietitian, mine.Id, patient.Id, 1, new JsonObject { ["serviceDate"] = D(target) });

        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, "診察だけの日への変更は 409 にならない。実際：" + text);
        Assert.DoesNotContain(consultation.Id, text, StringComparison.Ordinal);
        Assert.Equal(2, await LastSequenceInDbAsync(mine.Id));
    }

    [Fact]
    [Trait("Req", "REQ-101-5")]
    [Trait("Req", "REQ-107")]
    public async Task REQ107_change_dietitian_moving_to_a_day_with_a_nutrition_appointment_gets_409_with_only_that_one_and_nothing_changes()
    {
        var s = await SetUpReceptionAsync();
        var dietitian = await LoginAsync(s.Tenant, "test-user-13", "架空 栄養一", Role.Dietitian);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        var target = today.AddDays(9);
        var consultation = await SeedAsync(s, ApptBody(patient.Id, s, target, "09:00", kind: "consultation"));
        var nutrition = await SeedAsync(s, ApptBody(patient.Id, s, target, "11:00", kind: "nutrition_guidance"));
        var mine = await SeedAsync(s, ApptBody(patient.Id, s, today.AddDays(7), "10:00", kind: "nutrition_guidance"));

        var response = await ChangeAsync(dietitian, mine.Id, patient.Id, 1, new JsonObject { ["serviceDate"] = D(target) });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.Equal(ConflictType, (string)JsonNode.Parse(text)!["type"]!);
        var only = Assert.Single(Existing(text));
        Assert.Equal(nutrition.Id, (string)only!["appointmentId"]!);
        Assert.Equal("nutrition_guidance", (string)only["kind"]!);
        Assert.DoesNotContain(consultation.Id, text, StringComparison.Ordinal);
        Assert.DoesNotContain("09:00", text, StringComparison.Ordinal);
        Assert.Equal(1, await LastSequenceInDbAsync(mine.Id));

        // 確かめたうえでの再送は変更される
        var again = await ChangeAsync(dietitian, mine.Id, patient.Id, 1, new JsonObject { ["serviceDate"] = D(target), ["sameDayAcknowledged"] = true });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-101-5")]
    public async Task REQ101_5_change_staff_with_appointment_manage_still_see_every_kind_in_the_409()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        var target = today.AddDays(9);
        var consultation = await SeedAsync(s, ApptBody(patient.Id, s, target, "09:00", kind: "consultation"));
        var nutrition = await SeedAsync(s, ApptBody(patient.Id, s, target, "11:00", kind: "nutrition_guidance"));
        var mine = await SeedAsync(s, ApptBody(patient.Id, s, today.AddDays(7), "10:00"));

        var response = await ChangeAsync(s.Clerk, mine.Id, patient.Id, 1, new JsonObject { ["serviceDate"] = D(target) });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var ids = Existing(await response.Content.ReadAsStringAsync(Ct)).Select(r => (string)r!["appointmentId"]!).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { consultation.Id, nutrition.Id }.OrderBy(x => x).ToArray(), ids);
    }

    /// <summary>
    /// 受入条件4：appointment.manage を持つ職員が「栄養指導の予約」の日付を変えるときも、種類で絞らない
    /// （PR #392 の security-reviewer の必須1。作成の口と同じく、作る・変える予約の種類で絞る誤った実装を落とす）。
    /// </summary>
    [Theory]
    [InlineData("clerk")]
    [InlineData("physician")]
    [InlineData("nurse")]
    [Trait("Req", "REQ-101-5")]
    public async Task REQ101_5_change_staff_with_appointment_manage_moving_a_nutrition_appointment_still_get_409_with_every_consultation_and_test_and_nothing_changes(string who)
    {
        var s = await SetUpReceptionAsync();
        var nurse = await LoginAsync(s.Tenant, "test-user-12", "架空 看護一", Role.Nurse);
        var browser = StaffWithManage(s, who, nurse);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        var target = today.AddDays(9);
        var consultation = await SeedAsync(s, ApptBody(patient.Id, s, target, "09:00", kind: "consultation"));
        var test = await SeedAsync(s, ApptBody(patient.Id, s, target, "09:30", kind: "test_only"));
        var mine = await SeedAsync(s, ApptBody(patient.Id, s, today.AddDays(7), "10:00", kind: "nutrition_guidance"));

        var response = await ChangeAsync(browser, mine.Id, patient.Id, 1, new JsonObject { ["serviceDate"] = D(target) });

        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, "診察・検査の予約がある日へ栄養指導を移すと 409。実際：" + text);
        Assert.Equal(ConflictType, (string)JsonNode.Parse(text)!["type"]!);
        var ids = Existing(text).Select(r => (string)r!["appointmentId"]!).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { consultation.Id, test.Id }.OrderBy(x => x).ToArray(), ids);
        Assert.Equal(1, await LastSequenceInDbAsync(mine.Id));

        // 確かめたうえでの再送は変更される
        var again = await ChangeAsync(browser, mine.Id, patient.Id, 1, new JsonObject { ["serviceDate"] = D(target), ["sameDayAcknowledged"] = true });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(2, await LastSequenceInDbAsync(mine.Id));
    }

    /// <summary>変更の口でも、取り消し・来院せずの栄養指導と、別の患者の栄養指導は数えない（PR #392 の security-reviewer の推奨1・2）。</summary>
    [Fact]
    [Trait("Req", "REQ-101-5")]
    [Trait("Req", "REQ-107")]
    public async Task REQ107_change_dietitian_does_not_count_cancelled_or_noshow_nutrition_appointments_or_other_patients_and_the_date_changes()
    {
        var s = await SetUpReceptionAsync();
        var dietitian = await LoginAsync(s.Tenant, "test-user-13", "架空 栄養一", Role.Dietitian);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var other = await RegisterOkAsync(s.Clerk, Person(2), Decision(patient.Id));
        var today = await ServerTodayAsync(s.Clerk);
        var target = today.AddDays(9);
        var cancelled = await SeedAsync(s, ApptBody(patient.Id, s, target, "09:00", kind: "nutrition_guidance"));
        Assert.Equal(HttpStatusCode.OK, (await CancelApptAsync(s.Clerk, cancelled.Id, patient.Id, 1)).StatusCode);
        var noShow = await SeedAsync(s, ApptBody(patient.Id, s, target, "09:30", kind: "nutrition_guidance"));
        await MarkNoShowInDbAsync(s, noShow.Id);
        var others = await SeedAsync(s, ApptBody(other.Id, s, target, "10:00", kind: "nutrition_guidance"));
        var mine = await SeedAsync(s, ApptBody(patient.Id, s, today.AddDays(7), "10:00", kind: "nutrition_guidance"));

        var response = await ChangeAsync(dietitian, mine.Id, patient.Id, 1, new JsonObject { ["serviceDate"] = D(target) });

        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, "取り消し・来院せず・別の患者の栄養指導だけの日への変更は 409 にならない。実際：" + text);
        Assert.DoesNotContain(cancelled.Id, text, StringComparison.Ordinal);
        Assert.DoesNotContain(noShow.Id, text, StringComparison.Ordinal);
        Assert.DoesNotContain(others.Id, text, StringComparison.Ordinal);
        Assert.Equal(2, await LastSequenceInDbAsync(mine.Id));
    }

    // ---------- 順番を入れ替えても成り立つ（design-and-verification 3.5） ----------

    [Theory]
    [InlineData(385001)]
    [InlineData(385002)]
    [InlineData(385003)]
    public async Task REQ107_order_independence_dietitian_409_never_contains_a_non_nutrition_appointment_whatever_the_creation_order(int seed)
    {
        var s = await SetUpReceptionAsync();
        var dietitian = await LoginAsync(s.Tenant, "test-user-13", "架空 栄養一", Role.Dietitian);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var rng = new Random(seed);
        var plan = new (string Kind, string Time)[]
        {
            ("consultation", "08:00"), ("test_only", "08:30"), ("consultation", "09:00"), ("nutrition_guidance", "11:00"), ("test_only", "12:00"),
        }.OrderBy(_ => rng.Next()).ToArray();
        var nutritionIds = new List<string>();
        var otherIds = new List<string>();
        foreach (var (kind, time) in plan)
        {
            var created = await SeedAsync(s, ApptBody(patient.Id, s, day, time, kind: kind));
            (kind == "nutrition_guidance" ? nutritionIds : otherIds).Add(created.Id);
        }

        var response = await NutritionCreate(dietitian, patient.Id, s, day, "16:00");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.Equal(nutritionIds, Existing(text).Select(r => (string)r!["appointmentId"]!).ToList());
        foreach (var id in otherIds) Assert.DoesNotContain(id, text, StringComparison.Ordinal);
    }
}
