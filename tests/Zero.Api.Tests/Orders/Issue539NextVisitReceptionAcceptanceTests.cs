using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 受付一覧の目安の要約・「次回の検査あり」・次の予約と、目安から予約を取るときの照合（#539 の作る順 NV-b、リスクA）の受入試験。実装より先に qa が書いた。
/// 設計メモ docs/specs/next-visit-guide.md の 12.1 の NV-13・NV-15・NV-19（6.5・6.6・7.2・9節）。要求：REQ-512 の2・3、CASE-01-R11、HZ-204・HZ-010。
/// </summary>
public sealed class Issue539NextVisitReceptionAcceptanceTests : Issue539NextVisitTestBase
{
    // ---------- NV-15 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-2")]
    [Trait("Req", "REQ-512-3")]
    [Trait("Case", "CASE-01-R11")]
    public async Task NV15_REQ512_2_3_encounter_rows_carry_the_guide_summary_without_memo_the_next_visit_lab_count_and_the_next_appointment()
    {
        var (s, today) = await NvAsync();
        var m = await SeedLabMasterAsync(s.Tenant);
        var p = await PatientAsync(s, 0);
        var e = await EncounterAtAsync(s, p, 0);
        var plain = await PatientAsync(s, 1);
        var ePlain = await EncounterAtAsync(s, plain, 0);

        await SetGuideOkAsync(s.Physician, e, p, "weeks", intervalCount: 4, memo: "架空のメモ：次回 栄養指導の相談");
        await FinalizedLabAsync(s, m, p, e);                                       // 次回の受診時：数える
        var (cancelledLab, cancelledVersion) = await FinalizedLabAsync(s, m, p, e); // 取り消す：数えない
        Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(s.Physician, cancelledLab, p, e, cancelledVersion)).StatusCode);
        await FinalizedLabAsync(s, m, p, e, timing: "same_day");                   // 当日：数えない
        await CreateLabOkAsync(s.Physician, e, p);                                  // 下書き：数えない

        var cancelledAppt = await SeedBookedAsync(s, p, today.AddDays(14), "09:00");
        await CancelApptOkAsync(s, cancelledAppt, p);                               // 取り消した予約は次の予約でない
        var later = await SeedBookedAsync(s, p, today.AddDays(35), "11:00");
        var next = await SeedBookedAsync(s, p, today.AddDays(28), "10:30", "nutrition_guidance"); // 種類を問わない・最も早いもの

        var list = await ListAsync(s.Clerk);
        foreach (var row in new[] { RowOf(list, e)!, await EncounterRowAsync(s.Clerk, e) })
        {
            var guide = row["nextVisitGuide"]!;
            Assert.Equal("weeks", (string)guide["basis"]!);
            Assert.Equal(4, (int)guide["intervalCount"]!);
            Assert.Equal(D(today.AddDays(28)), (string)guide["targetDate"]!);
            Assert.True((bool)guide["hasMemo"]!);
            Assert.Equal(1, (int)guide["versionNumber"]!);
            Assert.Equal(1, (int)row["nextVisitLabCount"]!);
            var appointment = row["nextAppointment"]!;
            Assert.Equal(next, (string)appointment["appointmentId"]!);
            Assert.Equal(D(today.AddDays(28)), (string)appointment["serviceDate"]!);
            Assert.Equal("10:30", (string)appointment["startTime"]!);
            Assert.Equal("nutrition_guidance", (string)appointment["kind"]!);
            Assert.Equal("booked", (string)appointment["status"]!);
        }

        // メモの中身・検査の名前は受付一覧に出ない（受付一覧は医事職員も見る）
        var raw = await (await s.Clerk.GetAsync(Enc)).Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("架空のメモ", raw);
        Assert.DoesNotContain("HbA1c", raw);
        Assert.DoesNotContain(later, raw);

        // 目安・検査・予約のない受付の行
        var plainRow = RowOf(list, ePlain)!;
        Assert.Null(plainRow["nextVisitGuide"]);
        Assert.Equal(0, (int)plainRow["nextVisitLabCount"]!);
        Assert.Null(plainRow["nextAppointment"]);

        // 取り除いた目安は要約に出ない
        await RemoveGuideOkAsync(s.Physician, e, p, "withdrawn");
        Assert.Null((await EncounterRowAsync(s.Clerk, e))["nextVisitGuide"]);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-3")]
    [Trait("Req", "REQ-512-4")]
    public async Task NV15_next_appointment_counts_booked_and_noshow_after_the_visit_date_but_not_same_day_visited_or_cancelled_ones()
    {
        var (s, today) = await NvAsync();
        var p = await PatientAsync(s, 0);
        var eOld = await EncounterAtAsync(s, p, -20);
        await SetDateGuideOkAsync(s.Physician, eOld, p, today.AddDays(-6));
        await SeedBookedAsync(s, p, today.AddDays(-20), "15:00");                   // 受付と同じ日：後でない
        var arrivedAppt = await SeedBookedAsync(s, p, today, "00:00");
        await ArriveOkAsync(s, p, arrivedAppt);                                      // 来院：次の予約でない
        Assert.Null((await EncounterRowAsync(s.Clerk, eOld))["nextAppointment"]);

        var noshow = await SeedBookedAsync(s, p, today.AddDays(-10), "09:00");
        await NoShowOkAsync(s, noshow, p);                                           // 来院せず：数える予約
        var row = await EncounterRowAsync(s.Clerk, eOld);
        Assert.Equal(noshow, (string)row["nextAppointment"]!["appointmentId"]!);
        Assert.Equal("noshow", (string)row["nextAppointment"]!["status"]!);
    }

    // ---------- NV-19 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-3")]
    [Trait("Hazard", "HZ-010")]
    public async Task NV19_HZ010_each_encounter_row_shows_the_next_appointment_of_its_own_patient_and_the_same_reading_neighbour_without_one_shows_null()
    {
        var (s, today) = await NvAsync();
        var p1 = (await RegisterOkAsync(s.Clerk, Person(1))).Id;
        var p1b = (await RegisterOkAsync(s.Clerk, Person(2))).Id;  // 同じ読み
        var p3 = await PatientAsync(s, 3);                          // 4項目がすべて違う人
        // 受付を作る順と予約を作る順を逆にする（並びの位置で組み合わせると食い違う）
        var e1 = await EncounterAtAsync(s, p1, 0);
        var e1b = await EncounterAtAsync(s, p1b, 0);
        var e3 = await EncounterAtAsync(s, p3, 0);
        foreach (var (e, p) in new[] { (e1, p1), (e1b, p1b), (e3, p3) })
            await SetGuideOkAsync(s.Physician, e, p, "weeks", intervalCount: 4);
        var a3 = await SeedBookedAsync(s, p3, today.AddDays(56), "14:00", "consultation");
        var a1 = await SeedBookedAsync(s, p1, today.AddDays(28), "09:15", "nutrition_guidance");

        var list = await ListAsync(s.Clerk);
        var r1 = RowOf(list, e1)!;
        var r1b = RowOf(list, e1b)!;
        var r3 = RowOf(list, e3)!;
        Assert.Equal(p1, (string)r1["patientId"]!);
        Assert.Equal(a1, (string)r1["nextAppointment"]!["appointmentId"]!);
        Assert.Equal(D(today.AddDays(28)), (string)r1["nextAppointment"]!["serviceDate"]!);
        Assert.Equal("nutrition_guidance", (string)r1["nextAppointment"]!["kind"]!);
        Assert.Equal(p1b, (string)r1b["patientId"]!);
        Assert.Null(r1b["nextAppointment"]);
        Assert.Equal(p3, (string)r3["patientId"]!);
        Assert.Equal(a3, (string)r3["nextAppointment"]!["appointmentId"]!);
        Assert.Equal(D(today.AddDays(56)), (string)r3["nextAppointment"]!["serviceDate"]!);
        Assert.Equal("consultation", (string)r3["nextAppointment"]!["kind"]!);
        Assert.Null((await EncounterRowAsync(s.Clerk, e1b))["nextAppointment"]);
    }

    // ---------- NV-13 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-3")]
    [Trait("Hazard", "HZ-204")]
    public async Task NV13_HZ204_booking_another_patient_from_a_guides_encounter_is_409_source_patient_mismatch_creates_nothing_and_leaves_a_denial()
    {
        var (s, today) = await NvAsync();
        var p1 = (await RegisterOkAsync(s.Clerk, Person(1))).Id;
        var p1b = (await RegisterOkAsync(s.Clerk, Person(2))).Id;
        var e1 = await EncounterAtAsync(s, p1, 0);
        await SetGuideOkAsync(s.Physician, e1, p1, "weeks", intervalCount: 4, memo: "架空のメモ：P1 の目安");
        var appointmentsBefore = await CountAsync("SELECT count(*) FROM reception.appointment WHERE tenant_id = @t", ("t", s.Tenant.Id));
        var denied = await DenialsAsync(s.Tenant);

        // 画面に残った別の患者（P1'）で、P1 の目安から予約を取る
        var response = await s.Clerk.PostAsync(Appt, ApptBody(p1b, s, today.AddDays(28), e1));
        await AssertProblemAsync(response, HttpStatusCode.Conflict, "appointment-source-patient-mismatch");
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(p1, raw);
        Assert.DoesNotContain("架空のメモ", raw);
        Assert.DoesNotContain(D(today.AddDays(28)), raw);
        Assert.Equal(appointmentsBefore, await CountAsync("SELECT count(*) FROM reception.appointment WHERE tenant_id = @t", ("t", s.Tenant.Id)));
        Assert.True(await DenialsAsync(s.Tenant) > denied, "照合の誤りの拒否の記録が残っていない");

        // 正しい患者なら作れて、作った予約の患者は目安の患者
        var ok = await s.Clerk.PostAsync(Appt, ApptBody(p1, s, today.AddDays(28), e1));
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        var created = (string)(await JsonOf(ok))!["appointmentId"]!;
        Assert.Equal(p1, ((Guid)(await ScalarAdminAsync("SELECT patient_id FROM reception.appointment WHERE id = @i", ("i", Guid.Parse(created))))!).ToString());
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-3")]
    [Trait("Hazard", "HZ-204")]
    public async Task NV13_a_resend_with_the_same_requestId_is_checked_again_so_a_mismatched_source_is_409_not_200()
    {
        var (s, today) = await NvAsync();
        var p1 = (await RegisterOkAsync(s.Clerk, Person(1))).Id;
        var p1b = (await RegisterOkAsync(s.Clerk, Person(2))).Id;
        var e1 = await EncounterAtAsync(s, p1, 0);
        var e1b = await EncounterAtAsync(s, p1b, 0);
        var requestId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Created, (await s.Clerk.PostAsync(Appt, ApptBody(p1b, s, today.AddDays(28), e1b, requestId: requestId))).StatusCode);
        var count = await CountAsync("SELECT count(*) FROM reception.appointment WHERE tenant_id = @t", ("t", s.Tenant.Id));

        // 送り直しに別の患者の受付（P1 の受付）を添える：冪等キーの 200 より先に照らす
        var resend = await s.Clerk.PostAsync(Appt, ApptBody(p1b, s, today.AddDays(28), e1, requestId: requestId));
        await AssertProblemAsync(resend, HttpStatusCode.Conflict, "appointment-source-patient-mismatch");
        Assert.Equal(count, await CountAsync("SELECT count(*) FROM reception.appointment WHERE tenant_id = @t", ("t", s.Tenant.Id)));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-3")]
    public async Task NV13_a_cancelled_source_is_409_a_date_not_after_the_visit_is_422_and_an_unknown_or_other_clinics_encounter_is_the_same_404()
    {
        var (s, today) = await NvAsync();
        var p = await PatientAsync(s, 0);
        var future = await EncounterAtAsync(s, p, 30);   // 診療日が今日より後の受付（今日より後の予約で「以前」を作るため）
        var q = await PatientAsync(s, 1);
        var cancelled = await EncounterAtAsync(s, q, 0);
        await CancelEncounterOkAsync(s, cancelled, q);
        var count = await CountAsync("SELECT count(*) FROM reception.appointment WHERE tenant_id = @t", ("t", s.Tenant.Id));

        await AssertProblemAsync(await s.Clerk.PostAsync(Appt, ApptBody(q, s, today.AddDays(28), cancelled)), HttpStatusCode.Conflict, "source-encounter-cancelled");
        await AssertProblemAsync(await s.Clerk.PostAsync(Appt, ApptBody(p, s, today.AddDays(20), future)), (HttpStatusCode)422, "appointment-not-after-source-encounter");
        await AssertProblemAsync(await s.Clerk.PostAsync(Appt, ApptBody(p, s, today.AddDays(30), future)), (HttpStatusCode)422, "appointment-not-after-source-encounter");

        var b = await NvAsync("kakuu-02", "架空第二クリニック");
        var pb = await PatientAsync(b.S, 0);
        var eb = await EncounterAtAsync(b.S, pb, 0);
        var otherClinic = await s.Clerk.PostAsync(Appt, ApptBody(p, s, today.AddDays(40), eb));
        var unknown = await s.Clerk.PostAsync(Appt, ApptBody(p, s, today.AddDays(40), Guid.NewGuid().ToString()));
        await AssertProblemAsync(otherClinic, HttpStatusCode.NotFound, "source-encounter-not-found");
        await AssertProblemAsync(unknown, HttpStatusCode.NotFound, "source-encounter-not-found");
        Assert.True(TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(
            await otherClinic.Content.ReadAsStringAsync(Ct), await unknown.Content.ReadAsStringAsync(Ct)), "別の医療機関の受付と、実在しない受付で本文が違う");
        Assert.Equal(count, await CountAsync("SELECT count(*) FROM reception.appointment WHERE tenant_id = @t", ("t", s.Tenant.Id)));

        // 受付の日より後の予約は作れる（sourceEncounterId は保存しない）
        Assert.Equal(HttpStatusCode.Created, (await s.Clerk.PostAsync(Appt, ApptBody(p, s, today.AddDays(31), future))).StatusCode);
    }
}
