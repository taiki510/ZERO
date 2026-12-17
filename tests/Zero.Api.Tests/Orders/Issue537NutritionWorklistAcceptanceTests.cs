using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 管理栄養士の一覧と、依頼の受け付け（#537、リスクA）の受入試験。実装より先に qa が書いた。
/// 設計メモの対応：NR-3・NR-4・NR-6・NR-7（11.1）、6.8・6.9、7.6、9節。要求：REQ-412 の2、REQ-107 の1・2、REQ-702 の2。
/// 受入条件：「依頼は管理栄養士の一覧に、予約の種類『栄養指導』の予約と並んで出る。患者ID・氏名・年齢・依頼した医師・依頼の内容・受付の状態が出る。受け付けた管理栄養士・日時が残る」
/// 「管理栄養士の閲覧の範囲（認可）」「一覧から依頼を開く画面も、開いている患者の切り替えの共通の仕組みを通す（応答の先頭に patientId）」。
/// </summary>
public sealed class Issue537NutritionWorklistAcceptanceTests : Issue537NutritionTestBase
{
    private async Task<(NrCtx C, Browser Dietitian, TestStaff DietitianStaff)> WithDietitianAsync()
    {
        var c = await TwoNutritionPatientsAsync();
        var (browser, staff) = await StaffOfAsync(c.S.Tenant, Role.Dietitian, 60);
        return (c, browser, staff);
    }

    // ---------- 一覧に出るもの（NR-3、REQ-412 の2、REQ-107 の1・2） ----------

    [Fact]
    [Trait("Req", "REQ-412-2")]
    [Trait("Req", "REQ-107-1")]
    [Trait("Req", "REQ-107-2")]
    public async Task NR3_the_worklist_shows_nutrition_appointments_and_unaccepted_requests_side_by_side_with_patient_physician_content_and_encounter_status()
    {
        var (c, dietitian, _) = await WithDietitianAsync();
        var today = await ServerTodayAsync(c.S.Clerk);
        // 予約は所有者の接続で入れる（今日の固定の時刻を API で作ると、その時刻を過ぎた実行で 422 appointment-in-past になるため）
        var appointment = await SeedNutritionAppointmentAsync(c.S, c.P1, today);
        var consultation = await SeedNutritionAppointmentAsync(c.S, c.P2, today, "10:00", "consultation"); // 診察の予約は並ばない
        var (id, versionId) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, "架空の試験：血糖の食事指導", "炭水化物の配分を説明してほしい", "架空の注意：嚥下に不安がある");
        var (draftId, _) = await CreateNrOkAsync(c.S.Physician, c.E2, c.P2); // 下書きは一覧に出ない

        var list = await WorklistOkAsync(dietitian);
        Assert.Equal(today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), (string)list["date"]!);
        var appointments = list["appointments"]!.AsArray();
        Assert.Contains(appointments, a => (string?)a!["appointmentId"] == appointment);
        Assert.DoesNotContain(appointments, a => (string?)a!["appointmentId"] == consultation);

        var row = RequestRow(list, id)!;
        Assert.NotNull(row);
        Assert.Null(RequestRow(list, draftId));
        Assert.Equal(versionId, (string)row["versionId"]!);
        Assert.Equal(c.P1, (string)row["patient"]!["patientId"]!);
        Assert.False(string.IsNullOrWhiteSpace((string?)row["patient"]!["patientNumber"]));
        Assert.False(string.IsNullOrWhiteSpace((string?)row["patient"]!["name"]));
        Assert.True((int)row["patient"]!["age"]! >= 0);
        Assert.Equal(c.S.PhysicianStaff.StaffId.ToString(), (string)row["requestedBy"]!["staffId"]!);
        Assert.False(string.IsNullOrEmpty((string?)row["requestedBy"]!["displayName"]));
        Assert.False(string.IsNullOrEmpty((string?)row["finalizedAt"]));
        Assert.False((bool)row["contentWithheld"]!);
        Assert.Equal("架空の試験：血糖の食事指導", (string)row["purpose"]!);
        Assert.Equal("炭水化物の配分を説明してほしい", (string)row["requestedGuidance"]!);
        Assert.Equal("架空の注意：嚥下に不安がある", (string)row["cautions"]!);
        Assert.Null(row["acceptance"]);
        Assert.False((bool)row["cancelled"]!);
        Assert.Equal(c.E1, (string)row["encounter"]!["encounterId"]!); // 受付の状態
        Assert.Equal("accepted", (string)row["encounter"]!["status"]!);
        // 同じ患者の予約と依頼は別の行のまま（1行にまとめない。依頼が隠れないため）
        Assert.Contains(appointments, a => (string?)a!["appointmentId"] == appointment);
    }

    /// <summary>
    /// 一覧の行の患者IDと、患者番号・氏名・年齢の組が、その行の患者本人のものか（HZ-010。PR #743 の臨床安全レビューの必須1で足した。テスト担当）。
    /// 2人は患者番号・氏名・生年月日（年齢）・性別の4項目がすべて違う。B は依頼・予約を作った後に氏名と生年月日を訂正して版をずらし、行に今の版の値が出ることを見る。
    /// 年齢は ?date= の日の時点の値（A は明日が40歳の誕生日なので、今日の一覧で39、明日の一覧で40）。依頼の行と予約の行のそれぞれで確かめる。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-412-2")]
    [Trait("Req", "REQ-107-1")]
    [Trait("Hazard", "HZ-010")]
    public async Task NR3_HZ010_every_request_and_appointment_row_carries_its_own_patients_number_name_and_age_on_the_asked_date_even_after_a_correction()
    {
        var s = await SetUpReceptionAsync();
        var dietitian = (await StaffOfAsync(s.Tenant, Role.Dietitian, 60)).Browser;
        var today = await ServerTodayAsync(s.Clerk);
        var tomorrow = today.AddDays(1);
        static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        static JsonObject Body(string name, string kana, string birth, string sex) => new()
        {
            ["name"] = name, ["nameKana"] = kana, ["birthDate"] = birth, ["sex"] = sex, ["duplicateDecision"] = null,
        };

        // 40年前（4の倍数の年）の明日に生まれた A は、今日39歳・明日40歳（2月29日の前後でも同じ）。B は性別・氏名・生年月日がすべて A と違う。
        var birthA = tomorrow.AddYears(-40);
        var a = await RegisterOkAsync(s.Clerk, Body("架空　花子", "カクウ　ハナコ", Iso(birthA), "female"));
        var b = await RegisterOkAsync(s.Clerk, Body("架空　次郎", "カクウ　ジロウ", "1975-07-07", "male"));
        Assert.NotEqual(a.Number, b.Number);
        var eA = await CreateOkAsync(s.Clerk, CreateBody(a.Id, s));
        var eB = await CreateOkAsync(s.Clerk, CreateBody(b.Id, s));
        var (requestB, _) = await FinalizedNrAsync(s.Physician, b.Id, eB, "架空の試験：Bの依頼");
        var (requestA, _) = await FinalizedNrAsync(s.Physician, a.Id, eA, "架空の試験：Aの依頼");
        var appointmentsToday = new Dictionary<string, Registered>
        {
            [await SeedNutritionAppointmentAsync(s, b.Id, today, "09:30")] = b,
            [await SeedNutritionAppointmentAsync(s, a.Id, today, "10:00")] = a,
        };
        var appointmentsTomorrow = new Dictionary<string, Registered>
        {
            [await SeedNutritionAppointmentAsync(s, a.Id, tomorrow, "09:30")] = a,
            [await SeedNutritionAppointmentAsync(s, b.Id, tomorrow, "10:00")] = b,
        };

        // B の基本情報を訂正して版を進める（依頼・予約はその前に作ってある）
        var opened = await OpenAsync(s.Clerk, b.Id);
        var corrected = await CorrectAsync(s.Clerk, b.Id, opened, name: "架空　三郎", nameKana: "カクウ　サブロウ", birthDate: "1975-07-08", reason: "試験：訂正");
        Assert.Equal(HttpStatusCode.Created, corrected.StatusCode);

        var current = new Dictionary<string, (string Number, string Name, DateOnly Birth)>
        {
            [a.Id] = (a.Number, "架空　花子", birthA),
            [b.Id] = (b.Number, "架空　三郎", new DateOnly(1975, 7, 8)), // いまの版
        };
        void AssertOwnIdentity(JsonNode row, Registered owner, DateOnly day, string where)
        {
            var patient = row["patient"]!;
            var (number, name, birth) = current[owner.Id];
            Assert.True(owner.Id == (string?)patient["patientId"], $"{where}：行の患者IDが違う");
            Assert.True(number == (string?)patient["patientNumber"], $"{where}：患者番号が行の患者のものでない");
            Assert.True(name == (string?)patient["name"], $"{where}：氏名が行の患者の今の版のものでない（{(string?)patient["name"]}）");
            Assert.True(AgeOn(birth, day) == (int)patient["age"]!, $"{where}：年齢が {Iso(day)} の時点の行の患者のものでない（{(int)patient["age"]!}）");
        }

        foreach (var (day, list, appointmentsOfDay) in new[]
                 {
                     (today, await WorklistOkAsync(dietitian), appointmentsToday),
                     (tomorrow, await WorklistOkAsync(dietitian, Iso(tomorrow)), appointmentsTomorrow),
                 })
        {
            Assert.Equal(Iso(day), (string)list["date"]!);
            AssertOwnIdentity(RequestRow(list, requestA)!, a, day, $"{Iso(day)} の A の依頼の行");
            AssertOwnIdentity(RequestRow(list, requestB)!, b, day, $"{Iso(day)} の B の依頼の行");
            var rows = list["appointments"]!.AsArray();
            Assert.Equal(appointmentsOfDay.Count, rows.Count);
            foreach (var (appointmentId, owner) in appointmentsOfDay)
            {
                var row = rows.FirstOrDefault(r => (string?)r!["appointmentId"] == appointmentId);
                Assert.NotNull(row);
                AssertOwnIdentity(row!, owner, day, $"{Iso(day)} の予約 {appointmentId} の行");
            }
        }

        // 年齢が ?date= の日で数えられていること（A は今日39、明日40）
        Assert.Equal(39, (int)RequestRow(await WorklistOkAsync(dietitian), requestA)!["patient"]!["age"]!);
        Assert.Equal(40, (int)RequestRow(await WorklistOkAsync(dietitian, Iso(tomorrow)), requestA)!["patient"]!["age"]!);
    }

    [Fact]
    [Trait("Req", "REQ-412-2")]
    [Trait("Req", "REQ-107-2")]
    public async Task NR3_accepting_records_the_dietitian_and_time_and_an_accepted_request_without_a_record_stays_for_any_day_like_an_unaccepted_one()
    {
        var (c, dietitian, staff) = await WithDietitianAsync();
        var today = await ServerTodayAsync(c.S.Clerk);
        var (accepted, acceptedVersion) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, "受け付ける依頼");
        var (waiting, _) = await FinalizedNrAsync(c.S.Physician, c.P2, c.E2, "受け付けない依頼");

        var accept = await AcceptNrAsync(dietitian, accepted, c.P1, acceptedVersion);
        Assert.Equal(HttpStatusCode.OK, accept.StatusCode);
        Assert.Equal(1, await CountNrAcceptancesAsync(c.S.Tenant));

        var list = await WorklistOkAsync(dietitian);
        var row = RequestRow(list, accepted)!;
        Assert.Equal(staff.StaffId.ToString(), (string)row["acceptance"]!["acceptedBy"]!["staffId"]!);
        Assert.False(string.IsNullOrEmpty((string?)row["acceptance"]!["acceptedAt"]));
        Assert.NotNull(RequestRow(list, waiting));

        // 医師の診察画面の一覧にも、受け付けた職員・日時が出る
        var physicianView = Assert.Single((await ListNrOkAsync(c.S.Physician, c.E1))["finalized"]!.AsArray())!;
        Assert.Equal(staff.StaffId.ToString(), (string)physicianView["acceptance"]!["acceptedBy"]!["staffId"]!);

        // 次の日・前の日の一覧：受け付けていない依頼も、記録のない受け付けた依頼も残る（日付によらない）。
        // #538 の nutrition-records.md 6.8 の (b) が依頼メモ 6.8 の2（受け付けた依頼は受け付けた日だけ）を置き換えた（ADR-0053 の決定5。#538 の PR で直した）
        var tomorrow = await WorklistOkAsync(dietitian, today.AddDays(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        Assert.NotNull(RequestRow(tomorrow, accepted));
        Assert.NotNull(RequestRow(tomorrow, waiting));
        var yesterday = await WorklistOkAsync(dietitian, today.AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        Assert.NotNull(RequestRow(yesterday, accepted));
    }

    [Fact]
    [Trait("Req", "REQ-412-2")]
    public async Task NR3_a_request_without_an_encounter_that_day_shows_no_encounter_and_a_cancelled_unaccepted_request_leaves_the_list()
    {
        var (c, dietitian, _) = await WithDietitianAsync();
        var (id, versionId) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, "取り消す依頼");
        var (keep, _) = await FinalizedNrAsync(c.S.Physician, c.P2, c.E2, "残る依頼");

        var today = await ServerTodayAsync(c.S.Clerk);
        var future = await WorklistOkAsync(dietitian, today.AddDays(3).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Null(RequestRow(future, id)!["encounter"]); // その日の受付がない →「本日の受付なし」

        Assert.Equal(HttpStatusCode.OK, (await CancelNrAsync(c.S.Physician, id, c.P1, c.E1, versionId)).StatusCode);
        var list = await WorklistOkAsync(dietitian);
        Assert.Null(RequestRow(list, id));
        Assert.NotNull(RequestRow(list, keep));
    }

    // ---------- 閲覧の範囲（認可） ----------

    [Fact]
    [Trait("Req", "REQ-412-2")]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-101")]
    public async Task NR3_the_worklist_and_opening_a_request_are_open_to_dietitians_physicians_and_nurses_and_closed_to_clerks_and_admins()
    {
        var (c, dietitian, _) = await WithDietitianAsync();
        var (id, _) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, "閲覧の範囲の試験");
        var nurse = (await StaffOfAsync(c.S.Tenant, Role.Nurse, 61)).Browser;
        var admin = (await StaffOfAsync(c.S.Tenant, Role.Admin, 62)).Browser;

        foreach (var browser in new[] { dietitian, nurse, c.S.Physician })
        {
            Assert.Equal(HttpStatusCode.OK, (await WorklistAsync(browser)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await OpenNrAsync(browser, id)).StatusCode);
        }

        foreach (var browser in new[] { c.S.Clerk, admin })
        {
            var list = await WorklistAsync(browser);
            Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
            var listText = await list.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain("閲覧の範囲の試験", listText, StringComparison.Ordinal);
            var open = await OpenNrAsync(browser, id);
            Assert.Equal(HttpStatusCode.Forbidden, open.StatusCode);
            Assert.DoesNotContain("閲覧の範囲の試験", await open.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        // 未ログインは 401
        Assert.Equal(HttpStatusCode.Unauthorized, (await NewBrowser().GetAsync(Worklist)).StatusCode);
        // 医事職員の拒否は記録に残る
        Assert.True(await CountAsync("SELECT count(*) FROM access.authorization_denial") >= 1);
    }

    [Fact]
    [Trait("Req", "REQ-412-2")]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-101")]
    public async Task NR3_only_a_dietitian_can_accept_and_physicians_nurses_clerks_and_admins_get_403_and_nothing_is_written()
    {
        var (c, _, _) = await WithDietitianAsync();
        var (id, versionId) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, "受け付けの権限の試験");
        var nurse = (await StaffOfAsync(c.S.Tenant, Role.Nurse, 63)).Browser;
        var admin = (await StaffOfAsync(c.S.Tenant, Role.Admin, 64)).Browser;
        foreach (var browser in new[] { c.S.Physician, nurse, c.S.Clerk, admin })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await AcceptNrAsync(browser, id, c.P1, versionId)).StatusCode);
        }

        Assert.Equal(0, await CountNrAcceptancesAsync(c.S.Tenant));
        Assert.Null(RequestRow(await WorklistOkAsync(c.S.Physician), id)!["acceptance"]);
    }

    // ---------- 依頼を開く・受け付けの照合（NR-4、共通の【患者の照合】） ----------

    [Fact]
    [Trait("Req", "REQ-412-2")]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-008")]
    public async Task NR4_opening_a_request_puts_the_patient_and_encounter_first_so_the_screen_can_check_the_open_patient()
    {
        var (c, dietitian, _) = await WithDietitianAsync();
        var (id, versionId) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, "開く依頼の目的", "指導", "注意");

        var response = await OpenNrAsync(dietitian, id);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = (await JsonOf(response))!;
        Assert.Equal(c.P1, (string)json["patientId"]!);
        Assert.Equal(c.E1, (string)json["encounterId"]!);
        Assert.Equal("開く依頼の目的", (string)json["purpose"]!);
        Assert.Equal(c.S.PhysicianStaff.StaffId.ToString(), (string)json["requestedBy"]!["staffId"]!);
        Assert.Equal(c.P1, json.AsObject().First().Value!.ToString()); // 先頭の項目が patientId（7.6）
        Assert.NotEqual(c.P2, (string)json["patientId"]!);
        _ = versionId;

        Assert.Equal(HttpStatusCode.NotFound, (await OpenNrAsync(dietitian, Guid.NewGuid().ToString())).StatusCode);
        // 下書きの依頼は開けない（確定した版がない）
        var (draftId, _) = await CreateNrOkAsync(c.S.Physician, c.E2, c.P2);
        Assert.InRange((int)(await OpenNrAsync(dietitian, draftId)).StatusCode, 404, 409);
        Assert.DoesNotContain("架空", await (await OpenNrAsync(dietitian, draftId)).Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-412-2")]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-008")]
    public async Task NR4_accepting_with_another_patient_or_a_wrong_version_is_refused_and_nothing_is_written()
    {
        var (c, dietitian, _) = await WithDietitianAsync();
        var (id, versionId) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, "P1 の依頼");
        var (id2, versionId2) = await FinalizedNrAsync(c.S.Physician, c.P2, c.E2, "P2 の依頼");

        // 本文の患者が依頼の患者と違う
        var wrongPatient = await AcceptNrAsync(dietitian, id, c.P2, versionId);
        Assert.Equal(HttpStatusCode.Conflict, wrongPatient.StatusCode);
        Assert.Equal(ProblemOf("nutrition-request-context-mismatch"), await ProblemTypeAsync(wrongPatient));
        var text = await wrongPatient.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("P1 の依頼", text, StringComparison.Ordinal);
        Assert.DoesNotContain(c.P1, text, StringComparison.Ordinal);
        // 別の依頼の版を名指し（P2 の版を P1 の依頼に）
        var wrongVersion = await AcceptNrAsync(dietitian, id, c.P1, versionId2);
        Assert.Equal(HttpStatusCode.Conflict, wrongVersion.StatusCode);
        Assert.Equal(ProblemOf("nutrition-request-not-current"), await ProblemTypeAsync(wrongVersion));
        // 患者なし・知らない依頼
        Assert.Equal(HttpStatusCode.BadRequest, (await dietitian.PostAsync($"{Nr}/{id}/accept", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["expectedVersionId"] = versionId })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AcceptNrAsync(dietitian, Guid.NewGuid().ToString(), c.P1, versionId)).StatusCode);

        Assert.Equal(0, await CountNrAcceptancesAsync(c.S.Tenant));
        Assert.Equal((1L, 1L, 1L, 0L, 0L), await NrRowsOfPatientAsync(c.P1));
        // 正しい組み合わせなら受け付けられ、もう一方の患者の依頼には何も起きない
        Assert.Equal(HttpStatusCode.OK, (await AcceptNrAsync(dietitian, id, c.P1, versionId)).StatusCode);
        Assert.Equal((1L, 1L, 1L, 0L, 1L), await NrRowsOfPatientAsync(c.P1));
        Assert.Equal((1L, 1L, 1L, 0L, 0L), await NrRowsOfPatientAsync(c.P2));
        _ = id2;
    }

    // ---------- 受け付けの二度押し・取消との競合（NR-6、6.9） ----------

    [Fact]
    [Trait("Req", "REQ-412-2")]
    public async Task NR6_accepting_twice_with_the_same_request_is_200_with_one_row_and_another_dietitian_or_another_request_gets_already_accepted_or_request_id_reused()
    {
        var (c, dietitian, staff) = await WithDietitianAsync();
        var second = await StaffOfAsync(c.S.Tenant, Role.Dietitian, 65);
        var (id, versionId) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, "二度押しの依頼");
        var (id2, versionId2) = await FinalizedNrAsync(c.S.Physician, c.P2, c.E2, "別の依頼");
        var request = Guid.NewGuid();

        var first = await AcceptNrAsync(dietitian, id, c.P1, versionId, request);
        var again = await AcceptNrAsync(dietitian, id, c.P1, versionId, request);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(1, await CountNrAcceptancesAsync(c.S.Tenant));

        // 別の管理栄養士は受け付けられない。受け付けた人と日時が返る
        var late = await AcceptNrAsync(second.Browser, id, c.P1, versionId);
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Equal(ProblemOf("nutrition-request-already-accepted"), await ProblemTypeAsync(late));
        Assert.Contains(staff.StaffId.ToString(), await late.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        // 同じ人が別の requestId で受け付け直しても受け付けの行は増えない
        Assert.Equal(HttpStatusCode.Conflict, (await AcceptNrAsync(dietitian, id, c.P1, versionId)).StatusCode);

        // 同じ requestId を別の依頼（別の患者）に送ると 409 request-id-reused で、別の依頼は受け付けられず、前の依頼の情報は返らない
        var reused = await AcceptNrAsync(dietitian, id2, c.P2, versionId2, request);
        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);
        Assert.Equal(ProblemOf("request-id-reused"), await ProblemTypeAsync(reused));
        var text = await reused.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(c.P1, text, StringComparison.Ordinal);
        Assert.DoesNotContain("二度押しの依頼", text, StringComparison.Ordinal);
        Assert.Equal(1, await CountNrAcceptancesAsync(c.S.Tenant));
        Assert.Null(RequestRow(await WorklistOkAsync(dietitian), id2)!["acceptance"]);
    }

    [Fact]
    [Trait("Req", "REQ-412-2")]
    public async Task NR6_two_dietitians_accepting_at_the_same_time_leave_exactly_one_acceptance_and_the_same_request_sent_twice_at_once_gives_200_twice()
    {
        var (c, dietitian, _) = await WithDietitianAsync();
        var second = await StaffOfAsync(c.S.Tenant, Role.Dietitian, 66);
        var (id, versionId) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, "同時に受け付ける依頼");
        var results = await Task.WhenAll(AcceptNrAsync(dietitian, id, c.P1, versionId), AcceptNrAsync(second.Browser, id, c.P1, versionId));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        var loser = Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(ProblemOf("nutrition-request-already-accepted"), await ProblemTypeAsync(loser));
        Assert.Equal(1, await CountNrAcceptancesAsync(c.S.Tenant));

        var (id2, versionId2) = await FinalizedNrAsync(c.S.Physician, c.P2, c.E2, "二度押しが同時に届く依頼");
        var same = Guid.NewGuid();
        var twice = await Task.WhenAll(AcceptNrAsync(dietitian, id2, c.P2, versionId2, same), AcceptNrAsync(dietitian, id2, c.P2, versionId2, same));
        Assert.All(twice, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(2, await CountNrAcceptancesAsync(c.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-412-2")]
    public async Task NR6_cancel_before_accept_refuses_the_accept_and_cancel_after_accept_is_allowed_and_shown_as_cancelled_on_the_list()
    {
        var (c, dietitian, _) = await WithDietitianAsync();
        var (before, beforeVersion) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, "受け付ける前に取り消す依頼");
        var (after, afterVersion) = await FinalizedNrAsync(c.S.Physician, c.P2, c.E2, "受け付けた後に取り消す依頼");

        Assert.Equal(HttpStatusCode.OK, (await CancelNrAsync(c.S.Physician, before, c.P1, c.E1, beforeVersion)).StatusCode);
        var refused = await AcceptNrAsync(dietitian, before, c.P1, beforeVersion);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(ProblemOf("nutrition-request-not-current"), await ProblemTypeAsync(refused));
        Assert.Equal(0, await CountNrAcceptancesAsync(c.S.Tenant));

        Assert.Equal(HttpStatusCode.OK, (await AcceptNrAsync(dietitian, after, c.P2, afterVersion)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CancelNrAsync(c.S.Physician, after, c.P2, c.E2, afterVersion)).StatusCode);
        var row = RequestRow(await WorklistOkAsync(dietitian), after)!;
        Assert.NotNull(row); // 受け付けた管理栄養士が知るために残る
        Assert.True((bool)row["cancelled"]!);
        Assert.NotNull(row["acceptance"]);
    }

    [Fact]
    [Trait("Req", "REQ-412-2")]
    public async Task NR6_a_cancel_and_an_accept_sent_at_the_same_time_never_leave_a_request_that_is_cancelled_and_accepted_but_missing_from_the_list()
    {
        var (c, dietitian, _) = await WithDietitianAsync();
        for (var i = 0; i < 4; i++)
        {
            var (id, versionId) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, $"競合する依頼{i}");
            var results = await Task.WhenAll(CancelNrAsync(c.S.Physician, id, c.P1, c.E1, versionId), AcceptNrAsync(dietitian, id, c.P1, versionId));
            Assert.Equal(HttpStatusCode.OK, results[0].StatusCode); // 取消は、受け付けの前でも後でも通る
            var cancelled = (long)await CountAsync("SELECT count(*) FROM orders.nutrition_request_cancellation WHERE nutrition_request_id = @r", ("r", Guid.Parse(id)));
            var accepted = (long)await CountAsync("SELECT count(*) FROM orders.nutrition_request_acceptance WHERE nutrition_request_id = @r", ("r", Guid.Parse(id)));
            Assert.Equal(1, cancelled);
            var row = RequestRow(await WorklistOkAsync(dietitian), id);
            if (accepted == 0)
            {
                Assert.Equal(HttpStatusCode.Conflict, results[1].StatusCode);
                Assert.Equal(ProblemOf("nutrition-request-not-current"), await ProblemTypeAsync(results[1]));
                Assert.Null(row);
            }
            else
            {
                Assert.Equal(HttpStatusCode.OK, results[1].StatusCode);
                Assert.NotNull(row); // 取消の行も受け付けの行もあるのに一覧から消える状態にならない
                Assert.True((bool)row["cancelled"]!);
            }
        }
    }

    // ---------- 中身を出す範囲と閲覧の記録（NR-3・NR-7、6.8 の6、REQ-702 の2） ----------

    [Fact]
    [Trait("Req", "REQ-412-2")]
    [Trait("Req", "REQ-702-2")]
    [Trait("Hazard", "HZ-101")]
    public async Task NR3_the_worklist_gives_the_content_only_for_patients_with_an_encounter_today_and_records_one_view_per_such_patient_and_none_for_the_others()
    {
        var (c, dietitian, _) = await WithDietitianAsync();
        var (id1, _) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, "今日の受付がある患者の目的", "指導1", "注意1");
        var (id1b, _) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, "同じ患者のもう1件", "", "");
        var (id2, _) = await FinalizedNrAsync(c.S.Physician, c.P2, c.E2, "今日の受付がない患者の目的", "指導2", "注意2");
        await ShiftServiceDateAsync(c.E2, -1); // P2 の受付は昨日になった（今日の受付がない）

        var list = await WorklistOkAsync(dietitian);
        var withContent = RequestRow(list, id1)!;
        Assert.False((bool)withContent["contentWithheld"]!);
        Assert.Equal("今日の受付がある患者の目的", (string)withContent["purpose"]!);
        Assert.False((bool)RequestRow(list, id1b)!["contentWithheld"]!);

        var withheld = RequestRow(list, id2)!; // 依頼がある事実・患者・医師・状態は見える。中身だけ除く
        Assert.True((bool)withheld["contentWithheld"]!);
        Assert.Null(withheld["purpose"]);
        Assert.Null(withheld["requestedGuidance"]);
        Assert.Null(withheld["cautions"]);
        Assert.Equal(c.P2, (string)withheld["patient"]!["patientId"]!);
        Assert.Equal(c.S.PhysicianStaff.StaffId.ToString(), (string)withheld["requestedBy"]!["staffId"]!);
        var raw = withheld.ToJsonString();
        Assert.DoesNotContain("今日の受付がない患者の目的", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("指導2", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("注意2", raw, StringComparison.Ordinal);

        // 閲覧の記録：中身を入れた行の患者ごとに1件（同じ患者の依頼が2件でも1回）。中身を除いた患者には積まない
        Assert.Equal(1, await CountPatientViewedOfWorklistAsync(c.S.Tenant, c.P1));
        Assert.Equal(0, await CountPatientViewedOfWorklistAsync(c.S.Tenant, c.P2));
        Assert.Equal(0, await CountPatientViewedOfWorklistAsync(c.S.Tenant, c.P2, "patient.viewed_without_appointment"));
        await WorklistOkAsync(dietitian);
        Assert.Equal(2, await CountPatientViewedOfWorklistAsync(c.S.Tenant, c.P1)); // 読むたびに1件
        Assert.Equal(0, await CountPatientViewedOfWorklistAsync(c.S.Tenant, c.P2));
    }

    [Fact]
    [Trait("Req", "REQ-412-2")]
    [Trait("Req", "REQ-702-2")]
    public async Task NR7_choosing_a_past_date_does_not_widen_the_content_and_a_cancelled_row_is_decided_the_same_way()
    {
        var (c, dietitian, _) = await WithDietitianAsync();
        var (id, versionId) = await FinalizedNrAsync(c.S.Physician, c.P2, c.E2, "過去の日付で読む依頼");
        await ShiftServiceDateAsync(c.E2, -1);
        var yesterday = (await ServerTodayAsync(c.S.Clerk)).AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        // その日（昨日）に P2 の受付があっても、今日の受付がなければ中身は除く。閲覧の記録も残らない
        var list = await WorklistOkAsync(dietitian, yesterday);
        var row = RequestRow(list, id)!;
        Assert.True((bool)row["contentWithheld"]!);
        Assert.Null(row["purpose"]);
        Assert.Equal((string)(await JsonOf(await OpenNrAsync(dietitian, id, "result_followup")))!["encounterId"]!, c.E2);
        Assert.Equal(0, await CountPatientViewedOfWorklistAsync(c.S.Tenant, c.P2));

        // 受け付けた後に取消した依頼（取消の印つき）も、今日の受付がない患者なら中身は除く
        await AcceptNrAsync(dietitian, id, c.P2, versionId);
        await CancelNrAsync(c.S.Physician, id, c.P2, c.E2, versionId);
        var cancelled = RequestRow(await WorklistOkAsync(dietitian), id)!;
        Assert.True((bool)cancelled["cancelled"]!);
        Assert.True((bool)cancelled["contentWithheld"]!);
        Assert.Null(cancelled["purpose"]);
    }

    [Fact]
    [Trait("Req", "REQ-702-2")]
    [Trait("Req", "REQ-412-2")]
    [Trait("Hazard", "HZ-101")]
    public async Task NR7_with_the_access_reason_setting_the_list_still_opens_and_a_request_of_a_patient_without_an_encounter_today_needs_a_reason_to_open()
    {
        var (c, dietitian, _) = await WithDietitianAsync();
        var (id1, _) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, "今日の受付がある患者の目的");
        var (id2, _) = await FinalizedNrAsync(c.S.Physician, c.P2, c.E2, "理由がいる患者の目的");
        await ShiftServiceDateAsync(c.E2, -1);
        await EnableAccessReasonRequiredAsync(c.S.Tenant);

        // 一覧は 403 にならない。P1 は中身つき、P2 は中身なし
        var list = await WorklistOkAsync(dietitian);
        Assert.False((bool)RequestRow(list, id1)!["contentWithheld"]!);
        Assert.True((bool)RequestRow(list, id2)!["contentWithheld"]!);
        Assert.Equal(1, await CountPatientViewedOfWorklistAsync(c.S.Tenant, c.P1));
        Assert.Equal(0, await CountPatientViewedOfWorklistAsync(c.S.Tenant, c.P2));

        // 今日の受付がある患者の依頼は、理由なしで開ける
        Assert.Equal(HttpStatusCode.OK, (await OpenNrAsync(dietitian, id1)).StatusCode);
        // 今日の受付がない患者の依頼は、理由なしで 403 access-reason-required。中身は返らず、拒否が記録される
        var denied = await OpenNrAsync(dietitian, id2);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(ProblemOf("access-reason-required"), await ProblemTypeAsync(denied));
        Assert.DoesNotContain("理由がいる患者の目的", await denied.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        // 決まりにない理由も通らない
        Assert.Equal(HttpStatusCode.Forbidden, (await OpenNrAsync(dietitian, id2, "curiosity")).StatusCode);
        // 理由つきなら開け、受付なしの閲覧として理由つきで記録される
        var ok = await OpenNrAsync(dietitian, id2, "result_followup");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var body = (await JsonOf(ok))!;
        Assert.Equal(c.P2, (string)body["patientId"]!);
        Assert.Equal("理由がいる患者の目的", (string)body["purpose"]!);
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'patient.viewed_without_appointment' AND outcome = 'succeeded'
              AND access_reason = 'result_followup' AND patient_id = @p
            """, ("t", c.S.Tenant.Id), ("p", Guid.Parse(c.P2))));
    }

    [Fact]
    [Trait("Req", "REQ-412-2")]
    public async Task NR_opening_a_request_records_a_view_of_that_patient_and_the_contents_are_not_in_the_logs_or_audit_rows()
    {
        var (c, dietitian, _) = await WithDietitianAsync();
        var (id, _) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, "ログに出さない目的の文字", "ログに出さない指導の文字", "ログに出さない注意の文字");
        Assert.Equal(HttpStatusCode.OK, (await OpenNrAsync(dietitian, id)).StatusCode);
        await WorklistOkAsync(dietitian);
        Assert.True(await CountAuditAsync(c.S.Tenant, "patient.viewed", c.P1) >= 2);
        Assert.Equal(0, await CountAuditAsync(c.S.Tenant, "patient.viewed", c.P2));
        foreach (var text in new[] { "ログに出さない目的の文字", "ログに出さない指導の文字", "ログに出さない注意の文字" })
        {
            Assert.False(await AuditRowsContainAsync(c.S.Tenant, text), text);
        }

        AssertLogsDoNotContain("ログに出さない目的の文字", "ログに出さない指導の文字", "ログに出さない注意の文字");
        Assert.True(await CountAuditAsync(c.S.Tenant, "nutrition_request.finalized", c.P1) == 1);
        Assert.Equal(0, await CountAuditAsync(c.S.Tenant, "nutrition_request.accepted", c.P1));
        Assert.Equal(HttpStatusCode.OK, (await AcceptNrAsync(dietitian, id, c.P1, (string)(await JsonOf(await OpenNrAsync(dietitian, id)))!["versionId"]!)).StatusCode);
        Assert.Equal(1, await CountAuditAsync(c.S.Tenant, "nutrition_request.accepted", c.P1));
    }
}
