using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 予約の API（#345。#306 の T-1、リスクA）の受入試験。実装より先に、実装者とは別に qa が書いた
/// （docs/specs/appointments.md v0.5 の 6.1・7.1・7.3・8・10.1・11.1 の T-1。要求は REQ-101 の1・3・4・5・7、REQ-107、REQ-702・703）。
/// 名前の REQ101_4 などは要求の受入条件の番号、HZ は docs/requirements/hazards.md の事象、ISO は医療機関の分離。
/// T-1 にない試験：予約から受付を作る・受付の取消で戻す・記録の確定で受診済みにする（6.3〜6.5、7.2）は T-2。
/// 「来院」「受診済み」の予約は、T-1 の API では作れないので、管理用の接続で出来事を足して用意する（SeedProgressAsync。外部キーの照らしを止めて入れる）。
/// </summary>
[Trait("Issue", "345")]
public sealed class Issue345AppointmentAcceptanceTests : AppointmentTestBase
{
    private static string BirthOf(int i) => new DateOnly(1980, 4, 1).AddDays(i).ToString("yyyy-MM-dd", Inv);

    /// <summary>
    /// 応答の本文に患者番号を返していないこと（8.1 の「識別情報を返さない」）。番号は "13" のような短い数字なので、本文の文字の全体から探すと、
    /// 必ず入る予約ID（乱数の GUID）や日付・時刻に偶然含まれて揺れる。そこで JSON を読み、(1) 患者番号の項目名がない、
    /// (2) どの文字の値も患者番号と等しくない、(3) GUID・日付・時刻でない文字の値（detail などの文）に、前後が数字でない形で患者番号が入っていない、を確かめる。
    /// </summary>
    private static void AssertNoPatientNumber(string text, string patientNumber)
    {
        Assert.DoesNotContain("\"" + patientNumber + "\"", text, StringComparison.Ordinal);
        var token = new System.Text.RegularExpressions.Regex(
            "(?<![0-9])" + System.Text.RegularExpressions.Regex.Escape(patientNumber) + "(?![0-9])");
        var stamp = new System.Text.RegularExpressions.Regex(@"^(\d{4}-\d{2}-\d{2}|\d{2}:\d{2}(:\d{2})?)$");
        void Walk(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject obj:
                    foreach (var (name, child) in obj)
                    {
                        Assert.False(name.Contains("number", StringComparison.OrdinalIgnoreCase), $"患者番号の項目 {name} を返している");
                        Walk(child);
                    }
                    break;
                case JsonArray array:
                    foreach (var child in array)
                        Walk(child);
                    break;
                case JsonValue value when value.TryGetValue<string>(out var str):
                    Assert.NotEqual(patientNumber, str);
                    if (!Guid.TryParse(str, out _) && !stamp.IsMatch(str))
                        Assert.False(token.IsMatch(str), "文字の値に患者番号が入っている");
                    break;
            }
        }
        Walk(JsonNode.Parse(text));
    }

    /// <summary>今日の予約済みの予約に、来院（と受診済み）の出来事を管理用の接続で足す。受付は本物（同じ患者の今日の受付）を指す。</summary>
    private async Task SeedProgressAsync(Setup s, string appointmentId, string encounterId, bool fulfilled)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        async Task Exec(string sql, params (string Name, object Value)[] parameters)
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
            await command.ExecuteNonQueryAsync(Ct);
        }

        // 受付の appointment_id（T-2）がまだない形でも入れられるよう、外部キーの照らし（トリガー）だけを止める。CHECK は効いたまま。
        await Exec("SET LOCAL session_replication_role = replica");
        const string copy =
            "INSERT INTO reception.appointment_event (id, tenant_id, appointment_id, sequence, previous_sequence, from_status, to_status, cause, service_date, start_time, " +
            "duration_minutes, department_id, attending_physician, kind, memo, encounter_id, changed_by) " +
            "SELECT gen_random_uuid(), tenant_id, appointment_id, @seq, @prev, @from, @to, @cause, service_date, start_time, duration_minutes, department_id, " +
            "attending_physician, kind, memo, @e, changed_by FROM reception.appointment_event WHERE appointment_id = @a AND sequence = 1";
        var a = Guid.Parse(appointmentId);
        var e = Guid.Parse(encounterId);
        await Exec(copy, ("seq", 2), ("prev", 1), ("from", "booked"), ("to", "arrived"), ("cause", "arrived"), ("e", e), ("a", a));
        if (fulfilled) await Exec(copy, ("seq", 3), ("prev", 2), ("from", "arrived"), ("to", "fulfilled"), ("cause", "fulfilled"), ("e", e), ("a", a));
        await Exec("UPDATE reception.appointment_state SET status = @st, last_sequence = @n WHERE appointment_id = @a",
            ("st", fulfilled ? "fulfilled" : "arrived"), ("n", fulfilled ? 3 : 2), ("a", a));
        await tx.CommitAsync(Ct);
    }

    // ---------- REQ-101 の1：予約を作る ----------

    [Fact]
    [Trait("Req", "REQ-101-1")]
    public async Task REQ101_1_clerk_creates_an_appointment_with_date_time_physician_kind_and_memo_and_the_first_event_is_created_booked()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);

        var created = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, day, "10:30", 30, s.Diabetes, kind: "test_only", memo: "架空のメモ：空腹で来院"));
        Assert.Equal("booked", (string)created.Body["status"]!);
        Assert.Equal(1, created.LastSequence);

        var id = Guid.Parse(created.Id);
        Assert.Equal(Guid.Parse(patient.Id), await ScalarAdminAsync("SELECT patient_id FROM reception.appointment WHERE id = @i", ("i", id)));
        Assert.Equal(s.ClerkStaffId, await ScalarAdminAsync("SELECT created_by FROM reception.appointment WHERE id = @i", ("i", id))); // 本文でなくログインした職員
        var first = Assert.Single(await EventRowsAsync(created.Id));
        Assert.Equal(1, first["sequence"]);
        Assert.Null(first["previous_sequence"]);
        Assert.Null(first["from_status"]);
        Assert.Equal("booked", first["to_status"]);
        Assert.Equal("created", first["cause"]);
        Assert.Equal(D(day), first["service_date"]);
        Assert.Equal("10:30:00", first["start_time"]);
        Assert.Equal(30, first["duration_minutes"]);
        Assert.Equal(s.Diabetes, first["department_id"]);
        Assert.Equal(s.PhysicianStaff.StaffId, first["attending_physician"]);
        Assert.Equal("test_only", first["kind"]);
        Assert.Equal("架空のメモ：空腹で来院", first["memo"]);
        Assert.Equal(s.ClerkStaffId, first["changed_by"]);
        Assert.Equal("booked", await StatusInDbAsync(created.Id));
        Assert.Equal(1, await LastSequenceInDbAsync(created.Id));

        // 担当医なしの予約も作れる（5.2 で NULL 可）
        var noPhysician = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, day.AddDays(1), withoutPhysician: true));
        Assert.Null((await EventRowsAsync(noPhysician.Id))[0]["attending_physician"]);
    }

    [Theory]
    [Trait("Req", "REQ-101-1")]
    [InlineData("missing-request-id")]
    [InlineData("missing-patient")]
    [InlineData("bad-date")]
    [InlineData("bad-time")]
    [InlineData("time-with-seconds")]
    [InlineData("duration-4")]
    [InlineData("duration-481")]
    [InlineData("bad-kind")]
    [InlineData("memo-501")]
    public async Task REQ101_1_invalid_input_is_400_and_nothing_is_created(string defect)
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var body = ApptBody(patient.Id, s, day);
        switch (defect)
        {
            case "missing-request-id": body.Remove("requestId"); break;
            case "missing-patient": body.Remove("patientId"); break;
            case "bad-date": body["serviceDate"] = "2026/12/31"; break;
            case "bad-time": body["startTime"] = "10:5"; break;
            case "time-with-seconds": body["startTime"] = "10:00:30"; break;
            case "duration-4": body["durationMinutes"] = 4; break;
            case "duration-481": body["durationMinutes"] = 481; break;
            case "bad-kind": body["kind"] = "surgery"; break;
            default: body["memo"] = new string('あ', 501); break;
        }

        var response = await CreateApptAsync(s.Clerk, body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountAppointmentsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-101-1")]
    public async Task REQ101_1_past_time_inactive_physician_or_department_are_422_and_unknown_patient_is_404_and_nothing_is_created()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var nurse = await CreateStaffAsync(s.Tenant, "test-user-12", "架空 看護一", Role.Nurse);
        var inactive = await SeedDepartmentAsync(s.Tenant, "99", "廃止した科", 9, active: false);
        var today = await ServerTodayAsync(s.Clerk);

        var past = await CreateApptAsync(s.Clerk, ApptBody(patient.Id, s, today.AddDays(-1)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, past.StatusCode);
        Assert.Equal("urn:zero:problem:appointment-in-past", await ProblemTypeAsync(past));
        var nurseAsPhysician = await CreateApptAsync(s.Clerk, ApptBody(patient.Id, s, today.AddDays(7), physician: nurse.StaffId));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, nurseAsPhysician.StatusCode);
        Assert.Equal("urn:zero:problem:physician-not-active", await ProblemTypeAsync(nurseAsPhysician));
        var inactiveDepartment = await CreateApptAsync(s.Clerk, ApptBody(patient.Id, s, today.AddDays(7), department: inactive));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, inactiveDepartment.StatusCode);
        Assert.Equal("urn:zero:problem:department-not-active", await ProblemTypeAsync(inactiveDepartment));
        Assert.False((await CreateApptAsync(s.Clerk, ApptBody(patient.Id, s, today.AddDays(7), department: Guid.NewGuid()))).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CreateApptAsync(s.Clerk, ApptBody(Guid.NewGuid().ToString(), s, today.AddDays(7)))).StatusCode);

        Assert.Equal(0, await CountAppointmentsAsync(s.Tenant));
        Assert.Equal(0, await CountEventsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-101-1")]
    [Trait("Hazard", "HZ-205")]
    public async Task REQ101_1_marked_patient_needs_identity_link_acknowledgement_and_the_409_carries_no_identity_information()
    {
        var s = await SetUpReceptionAsync();
        var a = await RegisterOkAsync(s.Clerk, Person(1));
        var b = await RegisterOkAsync(s.Clerk, Person(2), Decision(a.Id));
        Assert.Equal(HttpStatusCode.Created, (await LinkAsync(s.Clerk, a.Id, b.Id, "疑い（試験の理由）")).StatusCode);
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);

        var refused = await CreateApptAsync(s.Clerk, ApptBody(a.Id, s, day, identityLinkAcknowledged: false));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("urn:zero:problem:identity-link-acknowledgement-required", await ProblemTypeAsync(refused));
        var text = await refused.Content.ReadAsStringAsync(Ct);
        AssertNoPatientData(text); // 氏名・カナ・住所・電話番号を返さない（8.1）
        Assert.DoesNotContain(BirthOf(1), text, StringComparison.Ordinal);
        Assert.DoesNotContain(BirthOf(2), text, StringComparison.Ordinal);
        Assert.Equal(0, await CountAppointmentsAsync(s.Tenant));

        var created = await CreateApptOkAsync(s.Clerk, ApptBody(a.Id, s, day, identityLinkAcknowledged: true));
        Assert.Equal(true, await ScalarAdminAsync("SELECT identity_link_acknowledged FROM reception.appointment WHERE id = @i", ("i", Guid.Parse(created.Id))));
    }

    // ---------- HZ-205：作成の応答の識別情報（7.1、8.1） ----------

    [Fact]
    [Trait("Req", "REQ-101-1")]
    [Trait("Hazard", "HZ-205")]
    public async Task HZ205_create_response_carries_same_kana_and_identity_mark_flags_of_the_booked_patient()
    {
        var s = await SetUpReceptionAsync();
        var a = await RegisterOkAsync(s.Clerk, Person(1));
        var b = await RegisterOkAsync(s.Clerk, Person(2), Decision(a.Id)); // 同じ読み
        Assert.Equal(HttpStatusCode.Created, (await LinkAsync(s.Clerk, a.Id, b.Id, "疑い（試験の理由）")).StatusCode);
        var c = await RegisterOkAsync(s.Clerk, new JsonObject
        {
            ["name"] = "架空　花子", ["nameKana"] = "カクウ　ハナコ", ["birthDate"] = "1990-01-01", ["sex"] = "female", ["duplicateDecision"] = null,
        });
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);

        var forB = await CreateApptOkAsync(s.Clerk, ApptBody(b.Id, s, day, identityLinkAcknowledged: true));
        Assert.True((bool)forB.Body["hasSameKana"]!);
        Assert.True((bool)forB.Body["hasActiveIdentityLink"]!);
        var forC = await CreateApptOkAsync(s.Clerk, ApptBody(c.Id, s, day));
        Assert.False((bool)forC.Body["hasSameKana"]!);
        Assert.False((bool)forC.Body["hasActiveIdentityLink"]!);
    }

    [Fact]
    [Trait("Req", "REQ-101-1")]
    [Trait("Hazard", "HZ-205")]
    public async Task HZ205_create_response_identity_is_that_of_the_body_patient_not_the_look_alike_without_address_or_phone_and_is_audited_without_opening_the_patient()
    {
        var s = await SetUpReceptionAsync();
        await EnableAccessReasonRequiredAsync(s.Tenant); // 受付のない患者を開くと理由を求める設定でも、予約は取れる（OpenAsync を呼ばない）
        var a = await RegisterOkAsync(s.Clerk, Person(1));
        var b = await RegisterOkAsync(s.Clerk, Person(2), Decision(a.Id)); // 同じ氏名・同じ読み。生年月日・患者番号・患者ID が違う
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);

        var response = await CreateApptAsync(s.Clerk, ApptBody(b.Id, s, day));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Ct);
        var body = JsonNode.Parse(text)!;
        Assert.Equal(b.Id, (string)body["patientId"]!);
        Assert.Equal(b.Number, (string)body["patientNumber"]!);
        Assert.Equal(BirthOf(2), (string)body["birthDate"]!);
        Assert.Equal("架空　太郎", (string)body["name"]!);
        Assert.Equal("カクウ　タロウ", (string)body["nameKana"]!);
        Assert.Equal("male", (string)body["sex"]!);
        Assert.Equal(AgeOn(DateOnly.Parse(BirthOf(2), Inv), ServerClockTokyoToday()), (int)body["age"]!);
        Assert.DoesNotContain(a.Id, text, StringComparison.Ordinal);
        Assert.DoesNotContain(BirthOf(1), text, StringComparison.Ordinal);
        Assert.NotEqual(a.Number, (string)body["patientNumber"]!);
        AssertNoPatientData(text, identityRowAllowed: true); // 住所・電話番号は返さない

        Assert.Equal(1, await CountAuditAsync(s.Tenant, "reception.appointment_created", b.Id));
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "reception.appointment_created", a.Id));
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "patient.viewed", b.Id));
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "patient.viewed_without_appointment", b.Id));
    }

    // ---------- REQ-101 の1：二度送り（7.1、6.6。v0.5 で決めた順と比べる相手） ----------

    [Fact]
    [Trait("Req", "REQ-101-1")]
    [Trait("Hazard", "HZ-205")]
    public async Task REQ101_1_resend_with_the_same_request_id_and_content_returns_200_with_the_same_identity_and_writes_nothing()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var requestId = Guid.NewGuid();

        var first = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, day, memo: "架空のメモ", requestId: requestId));
        var counts = (await CountAppointmentsAsync(s.Tenant), await CountEventsAsync(s.Tenant), await CountAuditAsync(s.Tenant, "reception.appointment_created", patient.Id));

        // sameDayAcknowledged = false のままでも、1回目に自分が作った予約に当たって 409 same-day-appointment-exists にならない（v0.5。冪等キーの照らしが先）
        var again = await CreateApptAsync(s.Clerk, ApptBody(patient.Id, s, day, memo: "架空のメモ", requestId: requestId));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var body = (await JsonOf(again))!;
        Assert.Equal(first.Id, (string)body["appointmentId"]!);
        Assert.Equal(patient.Id, (string)body["patientId"]!);
        Assert.Equal(patient.Number, (string)body["patientNumber"]!);
        Assert.Equal(BirthOf(1), (string)body["birthDate"]!);
        Assert.Equal("booked", (string)body["status"]!);
        Assert.Equal(1, (int)body["lastSequence"]!);
        Assert.Equal(counts, (await CountAppointmentsAsync(s.Tenant), await CountEventsAsync(s.Tenant), await CountAuditAsync(s.Tenant, "reception.appointment_created", patient.Id)));
    }

    [Fact]
    [Trait("Req", "REQ-101-1")]
    public async Task REQ101_1_resend_after_a_change_is_compared_with_the_first_event_and_returns_200_with_the_current_status_and_sequence()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var requestId = Guid.NewGuid();
        var first = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, day, "10:00", requestId: requestId));
        Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(s.Clerk, first.Id, patient.Id, 1, new JsonObject { ["startTime"] = "11:00" })).StatusCode);

        // 1件目の出来事（10:00）と同じ本文の送り直しは 200。今の中身（11:00）と比べると request-id-reused になる実装はここで落ちる
        var again = await CreateApptAsync(s.Clerk, ApptBody(patient.Id, s, day, "10:00", requestId: requestId));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var body = (await JsonOf(again))!;
        Assert.Equal(first.Id, (string)body["appointmentId"]!);
        Assert.Equal("booked", (string)body["status"]!);
        Assert.Equal(2, (int)body["lastSequence"]!); // 今の番号（v0.5）
        Assert.Equal(1, await CountAppointmentsAsync(s.Tenant));
        Assert.Equal(2, await CountEventsAsync(s.Tenant));

        // 今の中身（11:00）で送ると、1件目と違うので request-id-reused
        var asNow = await CreateApptAsync(s.Clerk, ApptBody(patient.Id, s, day, "11:00", requestId: requestId));
        Assert.Equal(HttpStatusCode.Conflict, asNow.StatusCode);
        Assert.Equal("urn:zero:problem:request-id-reused", await ProblemTypeAsync(asNow));
    }

    [Theory]
    [Trait("Req", "REQ-101-1")]
    [InlineData("patientId")]
    [InlineData("serviceDate")]
    [InlineData("startTime")]
    [InlineData("durationMinutes")]
    [InlineData("departmentId")]
    [InlineData("attendingPhysician")]
    [InlineData("kind")]
    [InlineData("memo")]
    public async Task REQ101_1_same_request_id_with_a_different_content_is_409_request_id_reused_with_only_the_appointment_id(string item)
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2), Decision(p1.Id));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var requestId = Guid.NewGuid();
        var first = await CreateApptOkAsync(s.Clerk, ApptBody(p1.Id, s, day, memo: "架空のメモ", requestId: requestId));

        var body = ApptBody(p1.Id, s, day, memo: "架空のメモ", requestId: requestId);
        body[item] = item switch
        {
            "patientId" => p2.Id,
            "serviceDate" => D(day.AddDays(1)),
            "startTime" => "10:15",
            "durationMinutes" => 20,
            "departmentId" => s.Diabetes.ToString(),
            "attendingPhysician" => null,
            "kind" => "test_only",
            _ => "架空の別のメモ",
        };
        var response = await CreateApptAsync(s.Clerk, body);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.Equal("urn:zero:problem:request-id-reused", (string)JsonNode.Parse(text)!["type"]!);
        Assert.Contains(first.Id, text, StringComparison.Ordinal);
        AssertNoPatientData(text); // 氏名・カナ・住所・電話番号がない
        Assert.DoesNotContain(BirthOf(1), text, StringComparison.Ordinal);
        AssertNoPatientNumber(text, p1.Number);
        Assert.DoesNotContain("\"status\"", text, StringComparison.Ordinal); // 状態も返さない（problem の status は数値なので文字の値として探す）
        Assert.Equal(1, await CountAppointmentsAsync(s.Tenant));
        Assert.Equal(1, await CountEventsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-101-1")]
    public async Task REQ101_1_the_same_request_id_of_another_staff_member_is_a_new_appointment()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var requestId = Guid.NewGuid();
        var first = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, day, requestId: requestId));

        var other = await CreateApptOkAsync(s.Physician, ApptBody(patient.Id, s, day, "15:00", sameDayAcknowledged: true, requestId: requestId));
        Assert.NotEqual(first.Id, other.Id);
        Assert.Equal(2, await CountAppointmentsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-101-1")]
    public async Task REQ101_1_concurrent_double_submit_with_the_same_request_id_creates_one_appointment()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var requestId = Guid.NewGuid();

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => CreateApptAsync(s.Clerk, ApptBody(patient.Id, s, day, requestId: requestId))));

        Assert.All(responses, r => Assert.True(r.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"{(int)r.StatusCode}"));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        var ids = new HashSet<string>();
        foreach (var r in responses) ids.Add((string)(await JsonOf(r))!["appointmentId"]!);
        Assert.Single(ids);
        Assert.Equal(1, await CountAppointmentsAsync(s.Tenant));
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "reception.appointment_created", patient.Id));
    }

    // ---------- REQ-101 の5：同じ患者・同じ日 ----------

    [Fact]
    [Trait("Req", "REQ-101-5")]
    public async Task REQ101_5_same_patient_same_day_is_409_with_only_id_time_and_kind_and_acknowledgement_creates_it_and_cancelled_ones_do_not_count()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var other = await RegisterOkAsync(s.Clerk, Person(2), Decision(patient.Id));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var cancelled = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, day, "09:00"));
        Assert.Equal(HttpStatusCode.OK, (await CancelApptAsync(s.Clerk, cancelled.Id, patient.Id, 1)).StatusCode);

        // 取り消した予約は数えない
        var x = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, day, "10:00"));
        // 別の患者は知らせない
        await CreateApptOkAsync(s.Clerk, ApptBody(other.Id, s, day, "10:00"));

        var conflict = await CreateApptAsync(s.Clerk, ApptBody(patient.Id, s, day, "14:00", kind: "test_only"));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var text = await conflict.Content.ReadAsStringAsync(Ct);
        Assert.Equal("urn:zero:problem:same-day-appointment-exists", (string)JsonNode.Parse(text)!["type"]!);
        Assert.Contains(x.Id, text, StringComparison.Ordinal);
        Assert.Contains("10:00", text, StringComparison.Ordinal);
        Assert.Contains("consultation", text, StringComparison.Ordinal);
        Assert.DoesNotContain(cancelled.Id, text, StringComparison.Ordinal);
        AssertNoPatientData(text); // 識別情報の項目がない（8.1）
        Assert.DoesNotContain(BirthOf(1), text, StringComparison.Ordinal);
        AssertNoPatientNumber(text, patient.Number);
        Assert.Equal(3, await CountAppointmentsAsync(s.Tenant));

        Assert.Equal(HttpStatusCode.Created, (await CreateApptAsync(s.Clerk, ApptBody(patient.Id, s, day, "14:00", kind: "test_only", sameDayAcknowledged: true))).StatusCode);
        Assert.Equal(4, await CountAppointmentsAsync(s.Tenant));
    }

    // ---------- REQ-101 の7、HZ-201：状態を分けて持つ ----------

    [Fact]
    [Trait("Req", "REQ-101-7")]
    [Trait("Hazard", "HZ-201")]
    public async Task REQ101_7_HZ201_booked_noshow_and_cancelled_are_reached_by_their_operations_and_the_list_tells_noshow_from_cancelled()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2), Decision(p1.Id));
        var p3 = await RegisterOkAsync(s.Clerk, Person(3), Decision(p1.Id, p2.Id));
        var today = await ServerTodayAsync(s.Clerk);
        var yesterday = today.AddDays(-1);
        var noShow = await SeedBookedAsync(s, p1.Id, yesterday, "09:00");
        var cancelled = await SeedBookedAsync(s, p2.Id, yesterday, "09:30");
        var untouched = await SeedBookedAsync(s, p3.Id, yesterday, "10:00");

        Assert.Equal(HttpStatusCode.OK, (await NoShowAsync(s.Clerk, noShow, p1.Id, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CancelApptAsync(s.Clerk, cancelled, p2.Id, 1, "patient_request")).StatusCode);
        Assert.Equal("noshow", await StatusInDbAsync(noShow));
        Assert.Equal("cancelled", await StatusInDbAsync(cancelled));

        var list = await ListApptOkAsync(s.Clerk, yesterday);
        Assert.Equal(3, list["items"]!.AsArray().Count); // 来院せず・取り消しの行も返す
        var rowNoShow = ApptRowOf(list, noShow)!;
        var rowCancelled = ApptRowOf(list, cancelled)!;
        var rowUntouched = ApptRowOf(list, untouched)!;
        Assert.Equal("noshow", (string)rowNoShow["status"]!);
        Assert.Equal("cancelled", (string)rowCancelled["status"]!);
        Assert.Equal("booked", (string)rowUntouched["status"]!);
        Assert.Null((string?)rowNoShow["cancelReasonKind"]);
        Assert.Equal("patient_request", (string)rowCancelled["cancelReasonKind"]!);
        // 予約日を過ぎて未処理（overdue）は予約済みの行だけ
        Assert.True((bool)rowUntouched["overdue"]!);
        Assert.False((bool)rowNoShow["overdue"]!);
        Assert.False((bool)rowCancelled["overdue"]!);
        Assert.Equal(D(today), (string)list["serverToday"]!);

        // 来院せずを戻すと予約済み（遅れて来たなど）
        Assert.Equal(HttpStatusCode.OK, (await RevertNoShowAsync(s.Clerk, noShow, p1.Id, 2, "架空の理由：遅れて来院")).StatusCode);
        Assert.Equal("booked", await StatusInDbAsync(noShow));
        Assert.Equal(["created", "marked_noshow", "noshow_reverted"], (await EventRowsAsync(noShow)).Select(r => (string)r["cause"]!));
        Assert.Equal(["created", "cancelled"], (await EventRowsAsync(cancelled)).Select(r => (string)r["cause"]!));
    }

    // ---------- REQ-101 の3：一覧 ----------

    [Fact]
    [Trait("Req", "REQ-101-3")]
    [Trait("Hazard", "HZ-205")]
    public async Task REQ101_3_HZ205_list_rows_carry_their_own_patients_identity_and_flags_time_kind_status_and_memo_presence_only()
    {
        var s = await SetUpReceptionAsync();
        var a = await RegisterOkAsync(s.Clerk, Person(1));
        var b = await RegisterOkAsync(s.Clerk, Person(2), Decision(a.Id)); // 同じ氏名・同じ読み
        Assert.Equal(HttpStatusCode.Created, (await LinkAsync(s.Clerk, a.Id, b.Id, "疑い（試験の理由）")).StatusCode);
        var c = await RegisterOkAsync(s.Clerk, new JsonObject
        {
            ["name"] = "架空　花子", ["nameKana"] = "カクウ　ハナコ", ["birthDate"] = "1990-01-01", ["sex"] = "female", ["duplicateDecision"] = null,
        });
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var ia = await CreateApptOkAsync(s.Clerk, ApptBody(a.Id, s, day, "09:00", memo: "秘匿理由：架空のメモ", identityLinkAcknowledged: true));
        var ib = await CreateApptOkAsync(s.Clerk, ApptBody(b.Id, s, day, "09:15", 30, s.Diabetes, kind: "nutrition_guidance", identityLinkAcknowledged: true));
        var ic = await CreateApptOkAsync(s.Clerk, ApptBody(c.Id, s, day, "09:30", withoutPhysician: true));

        var response = await ListApptAsync(s.Clerk, day);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Ct);
        var list = JsonNode.Parse(text)!;
        foreach (var (id, patient, birth) in new[] { (ia.Id, a, BirthOf(1)), (ib.Id, b, BirthOf(2)) })
        {
            var row = ApptRowOf(list, id)!;
            Assert.Equal(patient.Id, (string)row["patientId"]!);
            Assert.Equal(patient.Number, (string)row["patientNumber"]!);
            Assert.Equal(birth, (string)row["birthDate"]!);
            Assert.Equal("架空　太郎", (string)row["name"]!);
            Assert.True((bool)row["hasSameKana"]!);
            Assert.True((bool)row["hasActiveIdentityLink"]!);
        }

        var rowA = ApptRowOf(list, ia.Id)!;
        Assert.Equal("09:00", (string)rowA["startTime"]!);
        Assert.Equal(15, (int)rowA["durationMinutes"]!);
        Assert.Equal("consultation", (string)rowA["kind"]!);
        Assert.Equal("booked", (string)rowA["status"]!);
        Assert.Equal("内科", (string)rowA["department"]!["name"]!);
        Assert.Equal("架空 医師一", (string)rowA["attendingPhysician"]!["displayName"]!);
        Assert.True((bool)rowA["hasMemo"]!);
        Assert.Equal(1, (int)rowA["lastSequence"]!);
        var rowB = ApptRowOf(list, ib.Id)!;
        Assert.Equal("nutrition_guidance", (string)rowB["kind"]!);
        Assert.False((bool)rowB["hasMemo"]!);
        var rowC = ApptRowOf(list, ic.Id)!;
        Assert.Equal(c.Id, (string)rowC["patientId"]!);
        Assert.False((bool)rowC["hasSameKana"]!);
        Assert.False((bool)rowC["hasActiveIdentityLink"]!);
        Assert.Null(rowC["attendingPhysician"]);

        AssertNoPatientData(text, identityRowAllowed: true); // 住所・電話番号・メモの中身（秘匿理由）は返さない
    }

    [Fact]
    [Trait("Req", "REQ-101-3")]
    public async Task REQ101_3_list_is_per_day_and_can_be_narrowed_to_one_physician()
    {
        var s = await SetUpReceptionAsync();
        var second = await CreateStaffAsync(s.Tenant, "test-user-15", "架空 医師二", Role.Physician);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var other = await RegisterOkAsync(s.Clerk, Person(2), Decision(patient.Id));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var byFirst = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, day, "09:00"));
        var bySecond = await CreateApptOkAsync(s.Clerk, ApptBody(other.Id, s, day, "09:00", physician: second.StaffId));
        var nextDay = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, day.AddDays(1), "09:00"));

        var all = await ListApptOkAsync(s.Clerk, day);
        Assert.NotNull(ApptRowOf(all, byFirst.Id));
        Assert.NotNull(ApptRowOf(all, bySecond.Id));
        Assert.Null(ApptRowOf(all, nextDay.Id));
        var narrowed = await ListApptOkAsync(s.Clerk, day, second.StaffId);
        Assert.Null(ApptRowOf(narrowed, byFirst.Id));
        Assert.NotNull(ApptRowOf(narrowed, bySecond.Id));
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Clerk.GetAsync($"{Appt}?date=2026-13-40")).StatusCode);
    }

    // ---------- REQ-101 の4：変更・来院せず・戻し・取消の履歴 ----------

    [Fact]
    [Trait("Req", "REQ-101-4")]
    public async Task REQ101_4_change_and_cancel_keep_the_previous_status_the_content_at_that_time_who_and_when_readable_through_the_api()
    {
        var s = await SetUpReceptionAsync();
        var (nurse, nurseStaff) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 看護一", Role.Nurse);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var created = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, day, "10:00", memo: "架空のメモ一"));

        var changed = await ChangeAsync(nurse, created.Id, patient.Id, 1,
            new JsonObject { ["startTime"] = "11:30", ["durationMinutes"] = 45, ["departmentId"] = s.Diabetes.ToString(), ["memo"] = "架空のメモ二" }, "架空の理由：患者の都合");
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(2, (int)(await JsonOf(changed))!["lastSequence"]!);
        var cancelled = await CancelApptAsync(s.Physician, created.Id, patient.Id, 2, "other", "架空の理由：その他の事情");
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);

        var rows = await EventRowsAsync(created.Id);
        Assert.Equal(3, rows.Count);
        Assert.Equal([1, 2, 3], rows.Select(r => (int)r["sequence"]!));
        Assert.Equal(["created", "changed", "cancelled"], rows.Select(r => (string)r["cause"]!));
        Assert.Equal(new string?[] { null, "booked", "booked" }, rows.Select(r => (string?)r["from_status"]));
        Assert.Equal(["booked", "booked", "cancelled"], rows.Select(r => (string)r["to_status"]!));
        Assert.Equal([s.ClerkStaffId, nurseStaff.StaffId, s.PhysicianStaff.StaffId], rows.Select(r => (Guid)r["changed_by"]!));
        Assert.Equal("10:00:00", rows[0]["start_time"]); // 前の中身が残る
        Assert.Equal("架空のメモ一", rows[0]["memo"]);
        Assert.Equal("11:30:00", rows[1]["start_time"]);
        Assert.Equal(45, rows[1]["duration_minutes"]);
        Assert.Equal(s.Diabetes, rows[1]["department_id"]);
        Assert.Equal("架空のメモ二", rows[1]["memo"]);
        Assert.Equal("架空の理由：患者の都合", rows[1]["reason"]);
        Assert.Equal("other", rows[2]["cancel_reason_kind"]);
        Assert.Equal("架空の理由：その他の事情", rows[2]["reason"]);
        Assert.Equal(ContentOf(rows[1]), ContentOf(rows[2])); // 取消（状態だけの出来事）は前の中身を写す
        Assert.True((DateTime)rows[0]["changed_at"]! <= (DateTime)rows[1]["changed_at"]! && (DateTime)rows[1]["changed_at"]! <= (DateTime)rows[2]["changed_at"]!);

        var one = await GetApptOkAsync(s.Clerk, created.Id, patient.Id);
        Assert.Equal("cancelled", (string)one["status"]!);
        var events = one["events"]!.AsArray();
        Assert.Equal(3, events.Count);
        Assert.Equal("booked", (string)events[1]!["fromStatus"]!);
        Assert.Equal("booked", (string)events[1]!["toStatus"]!);
        Assert.Equal("10:00", (string)events[0]!["startTime"]!);
        Assert.Equal("11:30", (string)events[1]!["startTime"]!);
        Assert.Equal("架空 看護一", (string)events[1]!["changedBy"]!["displayName"]!);
        Assert.Equal("架空 医師一", (string)events[2]!["changedBy"]!["displayName"]!);
        Assert.Equal("cancelled", (string)events[2]!["toStatus"]!);
        Assert.NotNull(events[2]!["changedAt"]);
    }

    [Fact]
    [Trait("Req", "REQ-101-4")]
    [Trait("Hazard", "HZ-201")]
    public async Task REQ101_4_noshow_and_revert_keep_who_and_when_and_copy_the_previous_content()
    {
        var s = await SetUpReceptionAsync();
        var (nurse, nurseStaff) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 看護一", Role.Nurse);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var yesterday = (await ServerTodayAsync(s.Clerk)).AddDays(-1);
        var id = await SeedBookedAsync(s, patient.Id, yesterday, "09:00", memo: "架空のメモ");

        Assert.Equal(HttpStatusCode.OK, (await NoShowAsync(s.Clerk, id, patient.Id, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RevertNoShowAsync(nurse, id, patient.Id, 2, "架空の理由：遅れて来院")).StatusCode);

        var rows = await EventRowsAsync(id);
        Assert.Equal(["created", "marked_noshow", "noshow_reverted"], rows.Select(r => (string)r["cause"]!));
        Assert.Equal(new string?[] { null, "booked", "noshow" }, rows.Select(r => (string?)r["from_status"]));
        Assert.Equal(["booked", "noshow", "booked"], rows.Select(r => (string)r["to_status"]!));
        Assert.Equal(new int?[] { null, 1, 2 }, rows.Select(r => (int?)r["previous_sequence"]));
        Assert.Equal(s.ClerkStaffId, rows[1]["changed_by"]);
        Assert.Equal(nurseStaff.StaffId, rows[2]["changed_by"]);
        Assert.Null(rows[1]["reason"]);
        Assert.Equal("架空の理由：遅れて来院", rows[2]["reason"]);
        Assert.Equal(ContentOf(rows[0]), ContentOf(rows[1])); // 状態だけの出来事は中身を前の行から写す
        Assert.Equal(ContentOf(rows[1]), ContentOf(rows[2]));
        Assert.All(rows, r => Assert.Null(r["encounter_id"]));
        Assert.All(rows, r => Assert.Null(r["cancel_reason_kind"]));

        var one = await GetApptOkAsync(s.Clerk, id, patient.Id);
        Assert.Equal(["created", "marked_noshow", "noshow_reverted"], one["events"]!.AsArray().Select(e => (string)e!["cause"]!));
        Assert.Equal("架空 看護一", (string)one["events"]![2]!["changedBy"]!["displayName"]!);
    }

    // ---------- 6.1：遷移の可否 ----------

    [Fact]
    [Trait("Req", "REQ-101-7")]
    [Trait("Hazard", "HZ-201")]
    public async Task REQ101_7_a_future_appointment_cannot_be_marked_noshow_422_and_nothing_is_written()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var created = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, (await ServerTodayAsync(s.Clerk)).AddDays(1)));
        var before = await AppointmentRowsSnapshotAsync(s.Tenant);

        var response = await NoShowAsync(s.Clerk, created.Id, patient.Id, 1);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("urn:zero:problem:appointment-not-yet-due", await ProblemTypeAsync(response));
        Assert.Equal(before, await AppointmentRowsSnapshotAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-101-4")]
    [Trait("Hazard", "HZ-201")]
    public async Task REQ101_4_cancelled_and_noshow_appointments_go_nowhere_except_revert_from_noshow_and_nothing_is_written()
    {
        var s = await SetUpReceptionAsync();
        var nurse = await LoginAsync(s.Tenant, "test-user-12", "架空 看護一", Role.Nurse);
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2), Decision(p1.Id));
        var today = await ServerTodayAsync(s.Clerk);
        var cancelled = await SeedBookedAsync(s, p1.Id, today, "00:00"); // 今日（来院せずにできる日）で、予約日を過ぎていない
        var noShow = await SeedBookedAsync(s, p2.Id, today, "00:00");
        Assert.Equal(HttpStatusCode.OK, (await CancelApptAsync(s.Clerk, cancelled, p1.Id, 1, "clinic")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await NoShowAsync(s.Clerk, noShow, p2.Id, 1)).StatusCode);
        var before = await AppointmentRowsSnapshotAsync(s.Tenant);

        var attempts = new (string Name, Task<HttpResponseMessage> Call)[]
        {
            ("cancelled-change", ChangeAsync(s.Clerk, cancelled, p1.Id, 2, new JsonObject { ["memo"] = "架空のメモ" })),
            ("cancelled-noshow", NoShowAsync(s.Clerk, cancelled, p1.Id, 2)),
            ("cancelled-revert", RevertNoShowAsync(s.Clerk, cancelled, p1.Id, 2)),
            ("cancelled-cancel-by-another-staff", CancelApptAsync(nurse, cancelled, p1.Id, 2, "clinic")),
            ("noshow-change", ChangeAsync(s.Clerk, noShow, p2.Id, 2, new JsonObject { ["memo"] = "架空のメモ" })),
            ("noshow-cancel", CancelApptAsync(s.Clerk, noShow, p2.Id, 2, "patient_request")),
            ("noshow-noshow-by-another-staff", NoShowAsync(nurse, noShow, p2.Id, 2)),
        };
        foreach (var (name, call) in attempts)
        {
            var response = await call;
            Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{name}: {(int)response.StatusCode}");
            Assert.True(await ProblemTypeAsync(response) == "urn:zero:problem:appointment-transition-not-allowed", $"{name}: {await ProblemTypeAsync(response)}");
        }

        Assert.Equal(before, await AppointmentRowsSnapshotAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-101-4")]
    [Trait("Hazard", "HZ-204")]
    public async Task REQ101_4_arrived_appointment_cannot_be_changed_or_cancelled_and_fulfilled_goes_nowhere()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2), Decision(p1.Id));
        var today = await ServerTodayAsync(s.Clerk);
        var arrived = await SeedBookedAsync(s, p1.Id, today, "00:00");
        var fulfilled = await SeedBookedAsync(s, p2.Id, today, "00:00");
        await SeedProgressAsync(s, arrived, await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s)), fulfilled: false);
        await SeedProgressAsync(s, fulfilled, await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s)), fulfilled: true);
        var before = await AppointmentRowsSnapshotAsync(s.Tenant);

        var cancelArrived = await CancelApptAsync(s.Clerk, arrived, p1.Id, 2);
        Assert.Equal(HttpStatusCode.Conflict, cancelArrived.StatusCode);
        Assert.Equal("urn:zero:problem:appointment-arrived", await ProblemTypeAsync(cancelArrived)); // 先に受付を取り消す
        var attempts = new (string Name, Task<HttpResponseMessage> Call)[]
        {
            ("arrived-change", ChangeAsync(s.Clerk, arrived, p1.Id, 2, new JsonObject { ["memo"] = "架空のメモ" })),
            ("arrived-noshow", NoShowAsync(s.Clerk, arrived, p1.Id, 2)),
            ("arrived-revert", RevertNoShowAsync(s.Clerk, arrived, p1.Id, 2)),
            ("fulfilled-change", ChangeAsync(s.Clerk, fulfilled, p2.Id, 3, new JsonObject { ["memo"] = "架空のメモ" })),
            ("fulfilled-noshow", NoShowAsync(s.Clerk, fulfilled, p2.Id, 3)),
            ("fulfilled-revert", RevertNoShowAsync(s.Clerk, fulfilled, p2.Id, 3)),
            ("fulfilled-cancel", CancelApptAsync(s.Clerk, fulfilled, p2.Id, 3)),
        };
        foreach (var (name, call) in attempts)
        {
            var response = await call;
            Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{name}: {(int)response.StatusCode}");
        }

        Assert.Equal(before, await AppointmentRowsSnapshotAsync(s.Tenant));
    }

    // ---------- 7.1：変更の決まり（予約日を過ぎた予約、日時の判定、同じ日） ----------

    [Fact]
    [Trait("Req", "REQ-101-4")]
    [Trait("Hazard", "HZ-201")]
    public async Task REQ101_4_HZ201_an_overdue_appointment_cannot_be_changed_in_any_item_409_appointment_overdue()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        var id = await SeedBookedAsync(s, patient.Id, today.AddDays(-1));
        var before = await AppointmentRowsSnapshotAsync(s.Tenant);

        foreach (var change in new[]
                 {
                     new JsonObject { ["serviceDate"] = D(today.AddDays(7)) }, // 来なかった事実を先の日付で上書きしない
                     new JsonObject { ["memo"] = "架空のメモ" },
                     new JsonObject { ["attendingPhysician"] = null },
                 })
        {
            var response = await ChangeAsync(s.Clerk, id, patient.Id, 1, change);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("urn:zero:problem:appointment-overdue", await ProblemTypeAsync(response));
        }

        Assert.Equal(before, await AppointmentRowsSnapshotAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-101-4")]
    public async Task REQ101_4_change_without_date_or_time_passes_after_todays_start_time_and_a_change_into_the_past_is_422()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        var todays = await SeedBookedAsync(s, patient.Id, today, "00:01"); // 今日。日時を送らない変更は、開始時刻が過ぎていても通る
        var future = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, today.AddDays(7), sameDayAcknowledged: true));

        // 日時を送らない変更（メモ・担当医）は通る
        Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(s.Clerk, todays, patient.Id, 1, new JsonObject { ["memo"] = "架空のメモ" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(s.Clerk, todays, patient.Id, 2, new JsonObject { ["attendingPhysician"] = null })).StatusCode);
        Assert.Equal(3, await LastSequenceInDbAsync(todays));

        // 日時を送って今より前になる変更は 422
        var before = await AppointmentRowsSnapshotAsync(s.Tenant);
        var timeOnly = await ChangeAsync(s.Clerk, todays, patient.Id, 3, new JsonObject { ["startTime"] = "00:00" }); // 実行時刻によらず今より前になる唯一の時刻（00:05 だと 0時0分〜5分は未来になり、落ちる。#390）
        Assert.Equal(HttpStatusCode.UnprocessableEntity, timeOnly.StatusCode);
        Assert.Equal("urn:zero:problem:appointment-in-past", await ProblemTypeAsync(timeOnly));
        var dateIntoPast = await ChangeAsync(s.Clerk, future.Id, patient.Id, 1, new JsonObject { ["serviceDate"] = D(today.AddDays(-1)) });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, dateIntoPast.StatusCode);
        Assert.Equal("urn:zero:problem:appointment-in-past", await ProblemTypeAsync(dateIntoPast));
        Assert.Equal(before, await AppointmentRowsSnapshotAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-101-5")]
    public async Task REQ101_5_changing_the_date_onto_a_day_with_another_appointment_is_409_and_acknowledgement_lets_it_through()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var existing = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, day, "09:00"));
        var moving = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, day.AddDays(1), "09:00"));

        var conflict = await ChangeAsync(s.Clerk, moving.Id, patient.Id, 1, new JsonObject { ["serviceDate"] = D(day), ["startTime"] = "15:00" });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("urn:zero:problem:same-day-appointment-exists", await ProblemTypeAsync(conflict));
        Assert.Contains(existing.Id, await conflict.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(1, await LastSequenceInDbAsync(moving.Id));

        var acknowledged = await ChangeAsync(s.Clerk, moving.Id, patient.Id, 1,
            new JsonObject { ["serviceDate"] = D(day), ["startTime"] = "15:00", ["sameDayAcknowledged"] = true });
        Assert.Equal(HttpStatusCode.OK, acknowledged.StatusCode);
        Assert.Equal(D(day), await ScalarAdminAsync("SELECT service_date::text FROM reception.appointment_state WHERE appointment_id = @a", ("a", Guid.Parse(moving.Id))));
    }

    [Theory]
    [Trait("Req", "REQ-101-4")]
    [InlineData("missing-kind")]
    [InlineData("bad-kind")]
    [InlineData("other-without-reason")]
    [InlineData("reason-201")]
    public async Task REQ101_4_cancel_needs_a_reason_kind_and_a_text_for_other_otherwise_400_and_nothing_is_written(string defect)
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var created = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, (await ServerTodayAsync(s.Clerk)).AddDays(7)));
        var before = await AppointmentRowsSnapshotAsync(s.Tenant);

        var body = new JsonObject { ["patientId"] = patient.Id, ["expectedSequence"] = 1, ["cancelReasonKind"] = "patient_request", ["reason"] = null };
        switch (defect)
        {
            case "missing-kind": body.Remove("cancelReasonKind"); break;
            case "bad-kind": body["cancelReasonKind"] = "noshow"; break; // 来院せずを取消の理由に押し込めない（HZ-201）
            case "other-without-reason": body["cancelReasonKind"] = "other"; break;
            default: body["reason"] = new string('あ', 201); break;
        }

        var response = await s.Clerk.PostAsync($"{Appt}/{created.Id}/cancel", body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await AppointmentRowsSnapshotAsync(s.Tenant));
    }

    // ---------- 6.1 の最後：二度押しと expectedSequence ----------

    [Fact]
    [Trait("Req", "REQ-101-4")]
    public async Task REQ101_4_double_press_of_noshow_revert_and_cancel_with_the_same_expected_sequence_is_200_with_one_event_each()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2), Decision(p1.Id));
        var yesterday = (await ServerTodayAsync(s.Clerk)).AddDays(-1);
        var a = await SeedBookedAsync(s, p1.Id, yesterday);
        var b = await SeedBookedAsync(s, p2.Id, yesterday);

        var noShow1 = await NoShowAsync(s.Clerk, a, p1.Id, 1);
        var noShow2 = await NoShowAsync(s.Clerk, a, p1.Id, 1);
        Assert.Equal(HttpStatusCode.OK, noShow1.StatusCode);
        Assert.Equal(HttpStatusCode.OK, noShow2.StatusCode);
        Assert.Equal(2, (int)(await JsonOf(noShow2))!["lastSequence"]!);
        Assert.Equal("noshow", (string)(await JsonOf(noShow2))!["status"]!);
        Assert.Equal(2, await CountEventsAsync(a));

        Assert.Equal(HttpStatusCode.OK, (await RevertNoShowAsync(s.Clerk, a, p1.Id, 2)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RevertNoShowAsync(s.Clerk, a, p1.Id, 2)).StatusCode);
        Assert.Equal(3, await CountEventsAsync(a));

        Assert.Equal(HttpStatusCode.OK, (await CancelApptAsync(s.Clerk, b, p2.Id, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CancelApptAsync(s.Clerk, b, p2.Id, 1)).StatusCode);
        Assert.Equal(2, await CountEventsAsync(b));
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "reception.appointment_status_changed", p2.Id)); // 二度目は記録も足さない
    }

    [Fact]
    [Trait("Req", "REQ-101-4")]
    public async Task REQ101_4_an_old_expected_sequence_is_409_appointment_changed_even_if_the_last_event_is_the_same_staffs_same_operation()
    {
        var s = await SetUpReceptionAsync();
        var nurse = await LoginAsync(s.Tenant, "test-user-12", "架空 看護一", Role.Nurse);
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2), Decision(p1.Id));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var created = await CreateApptOkAsync(s.Clerk, ApptBody(p1.Id, s, day));
        Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(s.Clerk, created.Id, p1.Id, 1, new JsonObject { ["memo"] = "架空のメモ" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CancelApptAsync(s.Clerk, created.Id, p1.Id, 2)).StatusCode);
        // 最後の出来事は同じ職員の取消だが、送った番号（1）のすぐ次ではない
        var stale = await CancelApptAsync(s.Clerk, created.Id, p1.Id, 1);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var body = (await JsonOf(stale))!;
        Assert.Equal("urn:zero:problem:appointment-changed", (string)body["type"]!);
        Assert.Equal(3, (int)body["lastSequence"]!); // 今の番号を返す（画面は読み直す）

        // 別の職員の同じ操作は二度押しにしない
        var other = await CreateApptOkAsync(s.Clerk, ApptBody(p2.Id, s, day));
        Assert.Equal(HttpStatusCode.OK, (await CancelApptAsync(s.Clerk, other.Id, p2.Id, 1)).StatusCode);
        var byNurse = await CancelApptAsync(nurse, other.Id, p2.Id, 1);
        Assert.Equal(HttpStatusCode.Conflict, byNurse.StatusCode);
        Assert.Equal("urn:zero:problem:appointment-changed", await ProblemTypeAsync(byNurse));

        // 2つのタブ：同じ番号で別の変更を送ると後の方が 409
        var tabs = await CreateApptOkAsync(s.Clerk, ApptBody(p2.Id, s, day.AddDays(1)));
        Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(s.Clerk, tabs.Id, p2.Id, 1, new JsonObject { ["memo"] = "架空のタブ一" })).StatusCode);
        var second = await ChangeAsync(s.Clerk, tabs.Id, p2.Id, 1, new JsonObject { ["memo"] = "架空のタブ二" });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("urn:zero:problem:appointment-changed", await ProblemTypeAsync(second));
        Assert.Equal("架空のタブ一", (await EventRowsAsync(tabs.Id))[^1]["memo"]);
    }

    // ---------- 患者の照らし（7.1、10.1） ----------

    [Theory]
    [Trait("Req", "REQ-101-4")]
    [Trait("Hazard", "HZ-204")]
    [InlineData("change")]
    [InlineData("no-show")]
    [InlineData("revert-no-show")]
    [InlineData("cancel")]
    public async Task REQ101_4_write_with_another_patient_is_409_patient_mismatch_even_with_an_old_sequence_and_nothing_is_written(string operation)
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2), Decision(p1.Id)); // 同姓同名の別の患者の画面から
        var yesterday = (await ServerTodayAsync(s.Clerk)).AddDays(-1);
        var id = await SeedBookedAsync(s, p1.Id, yesterday);
        if (operation == "revert-no-show") Assert.Equal(HttpStatusCode.OK, (await NoShowAsync(s.Clerk, id, p1.Id, 1)).StatusCode);
        if (operation == "change")
        {
            // 予約日を過ぎた予約の変更は 409 overdue になるので、変更は先の日付の予約で試す
            id = (await CreateApptOkAsync(s.Clerk, ApptBody(p1.Id, s, yesterday.AddDays(8)))).Id;
            Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(s.Clerk, id, p1.Id, 1, new JsonObject { ["memo"] = "架空のメモ" })).StatusCode);
        }

        var current = await LastSequenceInDbAsync(id);
        var before = await AppointmentRowsSnapshotAsync(s.Tenant);
        foreach (var sequence in new[] { current, current == 1 ? 7 : current - 1 }) // 今の番号と、今と違う番号（古い番号。1件目だけの予約では先の番号）の両方
        {
            var response = operation switch
            {
                "change" => await ChangeAsync(s.Clerk, id, p2.Id, sequence, new JsonObject { ["memo"] = "架空の別のメモ" }),
                "no-show" => await NoShowAsync(s.Clerk, id, p2.Id, sequence),
                "revert-no-show" => await RevertNoShowAsync(s.Clerk, id, p2.Id, sequence),
                _ => await CancelApptAsync(s.Clerk, id, p2.Id, sequence),
            };
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.Equal("urn:zero:problem:appointment-patient-mismatch", (string)JsonNode.Parse(text)!["type"]!); // appointment-changed より先（7.1 の順）
            Assert.Null(JsonNode.Parse(text)!["lastSequence"]); // 別の患者の予約の番号・状態を返さない
        }

        Assert.Equal(before, await AppointmentRowsSnapshotAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-101-4")]
    public async Task REQ101_4_single_appointment_needs_patient_id_400_and_another_patient_is_409_without_memo_or_reason()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2), Decision(p1.Id));
        var created = await CreateApptOkAsync(s.Clerk, ApptBody(p1.Id, s, (await ServerTodayAsync(s.Clerk)).AddDays(7), memo: "秘匿理由：架空のメモ"));
        Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(s.Clerk, created.Id, p1.Id, 1, new JsonObject { ["startTime"] = "11:00" }, "秘匿理由：架空の変更の理由")).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await GetApptAsync(s.Clerk, created.Id, null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await GetApptAsync(s.Clerk, created.Id, "not-a-guid")).StatusCode);
        var mismatch = await GetApptAsync(s.Clerk, created.Id, p2.Id);
        Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
        var text = await mismatch.Content.ReadAsStringAsync(Ct);
        Assert.Equal("urn:zero:problem:appointment-patient-mismatch", (string)JsonNode.Parse(text)!["type"]!);
        Assert.DoesNotContain("秘匿理由", text, StringComparison.Ordinal);
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "reception.appointment_viewed", p1.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await GetApptAsync(s.Clerk, Guid.NewGuid().ToString(), p1.Id)).StatusCode);

        var ok = await GetApptAsync(s.Clerk, created.Id, p1.Id);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var okText = await ok.Content.ReadAsStringAsync(Ct);
        Assert.Contains("秘匿理由：架空のメモ", okText, StringComparison.Ordinal);
        Assert.Contains("秘匿理由：架空の変更の理由", okText, StringComparison.Ordinal);
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "reception.appointment_viewed", p1.Id));
    }

    // ---------- 権限（7.1、REQ-107） ----------

    [Fact]
    [Trait("Req", "REQ-107")]
    public async Task REQ107_dietitian_creates_only_nutrition_guidance_appointments_and_others_are_403_with_nothing_created()
    {
        var s = await SetUpReceptionAsync();
        var dietitian = await LoginAsync(s.Tenant, "test-user-13", "架空 栄養一", Role.Dietitian);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);

        foreach (var kind in new[] { "consultation", "test_only" })
            Assert.Equal(HttpStatusCode.Forbidden, (await CreateApptAsync(dietitian, ApptBody(patient.Id, s, day, kind: kind))).StatusCode);
        Assert.Equal(0, await CountAppointmentsAsync(s.Tenant));

        var created = await CreateApptOkAsync(dietitian, ApptBody(patient.Id, s, day, kind: "nutrition_guidance", withoutPhysician: true));
        Assert.Equal("booked", (string)created.Body["status"]!);
        Assert.Equal(1, await CountAppointmentsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-107")]
    public async Task REQ107_dietitian_sees_only_nutrition_guidance_rows_in_the_list_and_in_the_patients_appointments()
    {
        var s = await SetUpReceptionAsync();
        var dietitian = await LoginAsync(s.Tenant, "test-user-13", "架空 栄養一", Role.Dietitian);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var nutrition = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, day, "09:00", kind: "nutrition_guidance"));
        var consultation = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, day, "10:00", sameDayAcknowledged: true));
        var testOnly = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, day, "11:00", kind: "test_only", sameDayAcknowledged: true));

        var list = await ListApptAsync(dietitian, day);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var listText = await list.Content.ReadAsStringAsync(Ct);
        Assert.Contains(nutrition.Id, listText, StringComparison.Ordinal);
        Assert.DoesNotContain(consultation.Id, listText, StringComparison.Ordinal);
        Assert.DoesNotContain(testOnly.Id, listText, StringComparison.Ordinal);
        Assert.Single(JsonNode.Parse(listText)!["items"]!.AsArray()); // ほかの行は数えず、あることも知らせない

        var mine = await PatientApptsAsync(dietitian, patient.Id, day, day);
        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        var mineText = await mine.Content.ReadAsStringAsync(Ct);
        Assert.Contains(nutrition.Id, mineText, StringComparison.Ordinal);
        Assert.DoesNotContain(consultation.Id, mineText, StringComparison.Ordinal);
        Assert.DoesNotContain(testOnly.Id, mineText, StringComparison.Ordinal);

        // 医事職員には3件とも見える
        var all = await ListApptOkAsync(s.Clerk, day);
        Assert.Equal(3, all["items"]!.AsArray().Count);
    }

    [Theory]
    [Trait("Req", "REQ-107")]
    [InlineData("get")]
    [InlineData("change")]
    [InlineData("change-kind-to-consultation")]
    [InlineData("no-show")]
    [InlineData("revert-no-show")]
    [InlineData("cancel")]
    public async Task REQ107_dietitian_touching_a_non_nutrition_appointment_is_403_with_a_denial_record_and_nothing_written_even_with_another_patient(string operation)
    {
        var s = await SetUpReceptionAsync();
        var dietitian = await LoginAsync(s.Tenant, "test-user-13", "架空 栄養一", Role.Dietitian);
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2), Decision(p1.Id));
        var today = await ServerTodayAsync(s.Clerk);
        string id;
        if (operation == "change-kind-to-consultation")
        {
            id = (await CreateApptOkAsync(s.Clerk, ApptBody(p1.Id, s, today.AddDays(7), kind: "nutrition_guidance"))).Id; // 栄養指導を診察に変える
        }
        else if (operation is "change" or "get")
        {
            id = (await CreateApptOkAsync(s.Clerk, ApptBody(p1.Id, s, today.AddDays(7), memo: "秘匿理由：架空のメモ"))).Id;
        }
        else
        {
            id = await SeedBookedAsync(s, p1.Id, today.AddDays(-1), memo: "秘匿理由：架空のメモ");
            if (operation == "revert-no-show") Assert.Equal(HttpStatusCode.OK, (await NoShowAsync(s.Clerk, id, p1.Id, 1)).StatusCode);
        }

        var sequence = await LastSequenceInDbAsync(id);
        var before = await AppointmentRowsSnapshotAsync(s.Tenant);
        foreach (var patientId in new[] { p1.Id, p2.Id }) // 種類による 403 は患者の照らしより先（v0.5）
        {
            var denied = await CountDeniedAuditAsync(s.Tenant);
            var response = operation switch
            {
                "get" => await GetApptAsync(dietitian, id, patientId),
                "change" => await ChangeAsync(dietitian, id, patientId, sequence, new JsonObject { ["memo"] = "架空の別のメモ" }),
                "change-kind-to-consultation" => await ChangeAsync(dietitian, id, patientId, sequence, new JsonObject { ["kind"] = "consultation" }),
                "no-show" => await NoShowAsync(dietitian, id, patientId, sequence),
                "revert-no-show" => await RevertNoShowAsync(dietitian, id, patientId, sequence),
                _ => await CancelApptAsync(dietitian, id, patientId, sequence),
            };
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.DoesNotContain("秘匿理由", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
            Assert.True(await CountDeniedAuditAsync(s.Tenant) > denied, "拒否の記録が残らない");
        }

        Assert.Equal(before, await AppointmentRowsSnapshotAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-107")]
    public async Task REQ107_dietitian_may_change_noshow_revert_and_cancel_nutrition_guidance_appointments()
    {
        var s = await SetUpReceptionAsync();
        var dietitian = await LoginAsync(s.Tenant, "test-user-13", "架空 栄養一", Role.Dietitian);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        var future = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, today.AddDays(7), kind: "nutrition_guidance"));
        var past = await SeedBookedAsync(s, patient.Id, today.AddDays(-1), kind: "nutrition_guidance");

        Assert.Equal(HttpStatusCode.OK, (await GetApptAsync(dietitian, future.Id, patient.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(dietitian, future.Id, patient.Id, 1, new JsonObject { ["startTime"] = "14:00" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CancelApptAsync(dietitian, future.Id, patient.Id, 2)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await NoShowAsync(dietitian, past, patient.Id, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RevertNoShowAsync(dietitian, past, patient.Id, 2)).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-101-3")]
    public async Task REQ101_admin_cannot_view_or_create_appointments()
    {
        var s = await SetUpReceptionAsync();
        var admin = await LoginAsync(s.Tenant, "test-user-14", "架空 管理一", Role.Admin);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var created = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, day));

        Assert.Equal(HttpStatusCode.Forbidden, (await ListApptAsync(admin, day)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PatientApptsAsync(admin, patient.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetApptAsync(admin, created.Id, patient.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CreateApptAsync(admin, ApptBody(patient.Id, s, day, "15:00", sameDayAcknowledged: true))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CancelApptAsync(admin, created.Id, patient.Id, 1)).StatusCode);
        Assert.Equal(1, await CountAppointmentsAsync(s.Tenant));
        Assert.Equal("booked", await StatusInDbAsync(created.Id));
    }

    [Theory]
    [Trait("Req", "REQ-101-1")]
    [InlineData(Role.Physician)]
    [InlineData(Role.Nurse)]
    public async Task REQ101_1_physician_and_nurse_may_create_view_and_cancel_appointments(Role role)
    {
        var s = await SetUpReceptionAsync();
        var user = await LoginAsync(s.Tenant, "test-user-16", "架空 職員", role);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);

        var created = await CreateApptOkAsync(user, ApptBody(patient.Id, s, day));
        Assert.NotNull(ApptRowOf(await ListApptOkAsync(user, day), created.Id));
        Assert.Equal(HttpStatusCode.OK, (await CancelApptAsync(user, created.Id, patient.Id, 1)).StatusCode);
    }

    // ---------- 認証・偽造リクエスト対策（口の数だけ） ----------

    [Fact]
    [Trait("Req", "REQ-101-1")]
    public async Task REQ101_unauthenticated_and_forged_requests_do_not_read_or_write_anything()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        var future = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, today.AddDays(7)));
        var past = await SeedBookedAsync(s, patient.Id, today.AddDays(-1));
        var anonymous = NewBrowser();

        // 読む3つ
        Assert.Equal(HttpStatusCode.Unauthorized, (await ListApptAsync(anonymous)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PatientApptsAsync(anonymous, patient.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetApptAsync(anonymous, future.Id, patient.Id)).StatusCode);
        // 書く5つ
        Assert.Equal(HttpStatusCode.Unauthorized, (await CreateApptAsync(anonymous, ApptBody(patient.Id, s, today.AddDays(8)))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ChangeAsync(anonymous, future.Id, patient.Id, 1, new JsonObject { ["memo"] = "架空" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await NoShowAsync(anonymous, past, patient.Id, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RevertNoShowAsync(anonymous, past, patient.Id, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await CancelApptAsync(anonymous, future.Id, patient.Id, 1)).StatusCode);

        var before = await AppointmentRowsSnapshotAsync(s.Tenant);
        var forged = new (string Path, JsonObject Body)[]
        {
            (Appt, ApptBody(patient.Id, s, today.AddDays(8))),
            ($"{Appt}/{future.Id}/change", new JsonObject { ["patientId"] = patient.Id, ["expectedSequence"] = 1, ["memo"] = "架空" }),
            ($"{Appt}/{past}/no-show", new JsonObject { ["patientId"] = patient.Id, ["expectedSequence"] = 1 }),
            ($"{Appt}/{past}/revert-no-show", new JsonObject { ["patientId"] = patient.Id, ["expectedSequence"] = 1 }),
            ($"{Appt}/{future.Id}/cancel", new JsonObject { ["patientId"] = patient.Id, ["expectedSequence"] = 1, ["cancelReasonKind"] = "patient_request" }),
        };
        foreach (var (path, body) in forged)
        {
            var response = await s.Clerk.SendAsync(HttpMethod.Post, path, body, withAntiforgery: false);
            Assert.False(response.IsSuccessStatusCode, $"{path} {(int)response.StatusCode}");
        }

        Assert.Equal(before, await AppointmentRowsSnapshotAsync(s.Tenant));
    }

    // ---------- 監査とログ（8.2、8.3） ----------

    [Fact]
    [Trait("Req", "REQ-702")]
    public async Task AUDIT_patients_appointments_are_audited_with_the_patient_and_return_only_that_patients_rows_without_identity()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2), Decision(p1.Id));
        var today = await ServerTodayAsync(s.Clerk);
        var mine = await CreateApptOkAsync(s.Clerk, ApptBody(p1.Id, s, today.AddDays(7)));
        var old = await SeedBookedAsync(s, p1.Id, today.AddDays(-30)); // 過去90日の中
        var tooOld = await SeedBookedAsync(s, p1.Id, today.AddDays(-120)); // 既定の範囲の外
        var theirs = await CreateApptOkAsync(s.Clerk, ApptBody(p2.Id, s, today.AddDays(7)));

        var response = await PatientApptsAsync(s.Clerk, p1.Id);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains(mine.Id, text, StringComparison.Ordinal);
        Assert.Contains(old, text, StringComparison.Ordinal);
        Assert.DoesNotContain(tooOld, text, StringComparison.Ordinal);
        Assert.DoesNotContain(theirs.Id, text, StringComparison.Ordinal);
        AssertNoPatientData(text); // 識別情報（氏名・カナ）も返さない
        Assert.DoesNotContain(BirthOf(1), text, StringComparison.Ordinal);
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "reception.patient_appointments_viewed", p1.Id));
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "reception.patient_appointments_viewed", p2.Id));

        Assert.Equal(HttpStatusCode.NotFound, (await PatientApptsAsync(s.Clerk, Guid.NewGuid().ToString())).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-702")]
    public async Task AUDIT_each_operation_leaves_its_record_with_the_patient_and_no_memo_or_reason_text_reaches_the_audit_or_the_logs()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        var created = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, today.AddDays(7), memo: "秘匿理由：架空のメモ"));
        Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(s.Clerk, created.Id, patient.Id, 1, new JsonObject { ["memo"] = "秘匿理由：架空のメモ二" }, "秘匿理由：架空の変更")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CancelApptAsync(s.Clerk, created.Id, patient.Id, 2, "other", "秘匿理由：架空の取消")).StatusCode);
        var past = await SeedBookedAsync(s, patient.Id, today.AddDays(-1));
        Assert.Equal(HttpStatusCode.OK, (await NoShowAsync(s.Clerk, past, patient.Id, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RevertNoShowAsync(s.Clerk, past, patient.Id, 2, "秘匿理由：架空の戻し")).StatusCode);
        await ListApptOkAsync(s.Clerk, today.AddDays(7));
        await GetApptOkAsync(s.Clerk, created.Id, patient.Id);

        Assert.Equal(1, await CountAuditAsync(s.Tenant, "reception.appointment_created", patient.Id)); // 用意した過去の予約は API を通していない
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "reception.appointment_changed", patient.Id));
        Assert.Equal(3, await CountAuditAsync(s.Tenant, "reception.appointment_status_changed", patient.Id)); // 取消・来院せず・戻し（作成・変更を除く）
        Assert.True(await CountAuditAsync(s.Tenant, "reception.appointment_list_viewed", null) >= 1);
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "reception.appointment_viewed", patient.Id));

        Assert.False(await AuditRowsContainAsync(s.Tenant, "秘匿理由"));
        Assert.False(await AuditRowsContainAsync(s.Tenant, "架空　太郎"));
        AssertLogsDoNotContain("秘匿理由", "架空　太郎", "カクウ", "架空県", "000-0000-");
    }

    [Fact]
    [Trait("Req", "REQ-702")]
    public async Task AUDIT_failure_paths_do_not_copy_the_memo_or_reason_text_into_the_response_or_the_logs()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2), Decision(p1.Id));
        var day = (await ServerTodayAsync(s.Clerk)).AddDays(7);
        var created = await CreateApptOkAsync(s.Clerk, ApptBody(p1.Id, s, day));
        const string marker = "秘匿理由の目印";
        var tooLongMemo = marker + new string('あ', 500);
        var tooLongReason = marker + new string('あ', 200);

        var responses = new List<HttpResponseMessage>
        {
            await CreateApptAsync(s.Clerk, ApptBody(p1.Id, s, day.AddDays(1), memo: tooLongMemo)), // 400
            await ChangeAsync(s.Clerk, created.Id, p1.Id, 1, new JsonObject { ["memo"] = tooLongMemo }), // 400
            await CancelApptAsync(s.Clerk, created.Id, p1.Id, 1, "other", tooLongReason), // 400
            await CancelApptAsync(s.Clerk, created.Id, p2.Id, 1, "other", marker), // 409（別の患者）
            await ChangeAsync(s.Clerk, created.Id, p1.Id, 9, new JsonObject { ["memo"] = marker }), // 409（番号が古い）
        };

        Assert.Equal([HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.Conflict, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode));
        foreach (var response in responses)
            Assert.DoesNotContain(marker, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.False(await AuditRowsContainAsync(s.Tenant, marker));
        AssertLogsDoNotContain(marker);
        Assert.Equal(1, await CountEventsAsync(created.Id));
    }

    [Fact]
    [Trait("Req", "REQ-101-4")]
    [Trait("Hazard", "HZ-201")]
    public async Task stopped_midway_when_the_audit_cannot_be_written_no_appointment_or_event_is_left()
    {
        // 完了の定義の「途中で止まった」：監査を書けないときは、業務の書き込みも残らない（ADR-0012、10.1 の「監査に書けない」）
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var today = await ServerTodayAsync(s.Clerk);
        var future = await CreateApptOkAsync(s.Clerk, ApptBody(patient.Id, s, today.AddDays(7)));
        var past = await SeedBookedAsync(s, patient.Id, today.AddDays(-1));
        var before = await AppointmentRowsSnapshotAsync(s.Tenant);
        await using (var admin = new NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await admin.OpenAsync(Ct);
            await using var revoke = new NpgsqlCommand("REVOKE INSERT ON audit.audit_entry FROM zero_app", admin);
            await revoke.ExecuteNonQueryAsync(Ct);
        }

        var responses = new[]
        {
            await CreateApptAsync(s.Clerk, ApptBody(patient.Id, s, today.AddDays(8))),
            await ChangeAsync(s.Clerk, future.Id, patient.Id, 1, new JsonObject { ["memo"] = "架空のメモ" }),
            await CancelApptAsync(s.Clerk, future.Id, patient.Id, 1),
            await NoShowAsync(s.Clerk, past, patient.Id, 1),
        };

        Assert.All(responses, r => Assert.True((int)r.StatusCode >= 500, $"{(int)r.StatusCode}"));
        Assert.Equal(before, await AppointmentRowsSnapshotAsync(s.Tenant));
    }

    // ---------- 医療機関の分離（REQ-703） ----------

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    public async Task ISO_another_clinics_user_gets_the_same_404_as_for_a_nonexistent_appointment_and_changes_nothing()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var pa = await RegisterOkAsync(a.Clerk, Person(1));
        var todayA = await ServerTodayAsync(a.Clerk);
        var future = await CreateApptOkAsync(a.Clerk, ApptBody(pa.Id, a, todayA.AddDays(7), memo: "秘匿理由：架空のメモ"));
        var past = await SeedBookedAsync(a, pa.Id, todayA.AddDays(-1));
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var pb = await RegisterOkAsync(b.Clerk, Person(1));
        var before = await AppointmentRowsSnapshotAsync(a.Tenant);
        var missing = Guid.NewGuid().ToString();

        async Task SameAsMissing(Func<string, Task<HttpResponseMessage>> call, string foreignId, string name)
        {
            var foreign = await call(foreignId);
            var unknown = await call(missing);
            Assert.True(foreign.StatusCode == HttpStatusCode.NotFound, $"{name}: {(int)foreign.StatusCode}");
            Assert.Equal(unknown.StatusCode, foreign.StatusCode);
            Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(
                (await unknown.Content.ReadAsStringAsync(Ct)).Replace(missing, "X", StringComparison.Ordinal),
                (await foreign.Content.ReadAsStringAsync(Ct)).Replace(foreignId, "X", StringComparison.Ordinal)), name);
        }

        await SameAsMissing(id => GetApptAsync(b.Clerk, id, pa.Id), future.Id, "get");
        await SameAsMissing(id => ChangeAsync(b.Clerk, id, pa.Id, 1, new JsonObject { ["memo"] = "架空" }), future.Id, "change");
        await SameAsMissing(id => CancelApptAsync(b.Clerk, id, pa.Id, 1), future.Id, "cancel");
        await SameAsMissing(id => NoShowAsync(b.Clerk, id, pa.Id, 1), past, "no-show");
        await SameAsMissing(id => RevertNoShowAsync(b.Clerk, id, pa.Id, 1), past, "revert-no-show");
        Assert.Equal(before, await AppointmentRowsSnapshotAsync(a.Tenant));

        // Bの利用者がAの患者で予約を作る・Aの患者の予約を読むことはできない
        Assert.Equal(HttpStatusCode.NotFound, (await CreateApptAsync(b.Clerk, ApptBody(pa.Id, b, todayA.AddDays(7)))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PatientApptsAsync(b.Clerk, pa.Id)).StatusCode);
        Assert.False((await CreateApptAsync(b.Clerk, ApptBody(pb.Id, b, todayA.AddDays(7), department: a.Internal))).IsSuccessStatusCode);
        Assert.False((await CreateApptAsync(b.Clerk, ApptBody(pb.Id, b, todayA.AddDays(7), physician: a.PhysicianStaff.StaffId))).IsSuccessStatusCode);
        Assert.Equal(0, await CountAppointmentsAsync(b.Tenant));

        // 一覧にAの予約が出ない
        var listB = await (await ListApptAsync(b.Clerk, todayA.AddDays(7))).Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(future.Id, listB, StringComparison.Ordinal);
        Assert.DoesNotContain(pa.Id, listB, StringComparison.Ordinal);
        Assert.DoesNotContain("秘匿理由", listB, StringComparison.Ordinal);
    }
}
