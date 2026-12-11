using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 時間を進める通し試験（#273 確かめ1。設計メモ 9.2）。CASE-02（受診予定→未受診→抽出→割当→連絡→引継ぎ→閉じる）と、変種・危険の筋書き。
/// 実装より先に qa が書いた受入試験。実装の PR で Status=Pending を外す。
/// 試験名の頭に、確かめる受入条件（AC=#273 の範囲・確かめ）・CASE-02 の ID・HZ を入れる。
/// </summary>
[Trait("Issue", "273")]
public sealed class CareThroughTimeTests : CareTestBase
{
    [Fact]
    public async Task AC_range1_CASE02_runs_from_missed_appointment_to_handoff_and_close()
    {
        var c = await SetUpCareAsync();
        var d0 = Today();
        await PutSourceAsync(c,
            PatientResource("pt-2", "P-0002"), PatientResource("pt-3", "P-0003"),
            EncounterResource("enc-2-0", "pt-2", "finished", d0),
            AppointmentResource("ap-2-28", "pt-2", "booked", d0.AddDays(28)));
        await UseC2Async(c);

        // D0：P2 を台帳に登録
        await EnrollOkAsync(c, "P-0002");

        // D+21：連携元の予約を取り消す
        AdvanceDays(21);
        await PutSourceAsync(c, AppointmentResource("ap-2-28", "pt-2", "cancelled", d0.AddDays(28), cancelReason: "患者の都合"));

        // D+28〜D+41：毎日抽出しても、作業はできない（C2 は42日以上）
        for (var day = 28; day <= 41; day++)
        {
            AdvanceDays(day == 28 ? 7 : 1);
            await ExtractOkAsync(c);
            Assert.Equal(0, await TaskCountAsync(c, "P-0002"));
        }

        // D+42：P2 に作業が1つできる。理由は C2・基準日 D0・42日・経過42日（CASE-02-R3・S1）。P2' には作業がない（S2）
        AdvanceDays(1);
        await ExtractOkAsync(c);
        Assert.Equal(1, await OpenTaskCountAsync(c, "P-0002"));
        Assert.Equal(0, await TaskCountAsync(c, "P-0003"));
        var taskId = await OpenTaskIdAsync(c, "P-0002");
        Assert.Equal("since_last_visit", await Db("SELECT condition_kind FROM care.task_trigger WHERE tenant_id=@t AND task_id=@i", ("t", c.Tenant.Id), ("i", taskId)));
        Assert.Equal("last_visit", await Db("SELECT reference_basis FROM care.task_trigger WHERE tenant_id=@t AND task_id=@i", ("t", c.Tenant.Id), ("i", taskId)));
        Assert.Equal(d0, (DateOnly)(await Db("SELECT reference_date FROM care.task_trigger WHERE tenant_id=@t AND task_id=@i", ("t", c.Tenant.Id), ("i", taskId)))!); // date 列は Npgsql 10 で DateOnly
        Assert.Equal(42, await Db("SELECT threshold_days FROM care.task_trigger WHERE tenant_id=@t AND task_id=@i", ("t", c.Tenant.Id), ("i", taskId)));
        Assert.Equal(42, await Db("SELECT elapsed_days FROM care.task_trigger WHERE tenant_id=@t AND task_id=@i", ("t", c.Tenant.Id), ("i", taskId)));
        // 担当のない作業は、一覧の「担当なし」に出る
        Assert.True(ListHasTask(await ListTasksAsync(c, c.NurseA, "state=open&assignee=none"), taskId));

        // D+42：看護師Aが自分に割り当て、連絡（不通）を記録。作業は開いたまま（R4・R5）
        Assert.Equal(HttpStatusCode.OK, (await AssignAsync(c, taskId, "P-0002", to: c.NurseA, by: c.NurseA)).StatusCode);
        Assert.Equal("assign", await Db("SELECT kind FROM care.task_assignment WHERE tenant_id=@t AND task_id=@i", ("t", c.Tenant.Id), ("i", taskId)));
        Assert.Equal(HttpStatusCode.Created, (await ContactAsync(c, taskId, "P-0002", c.NurseA, "not_reached")).StatusCode);
        Assert.Equal("open", await TaskStatusAsync(c, taskId));
        Assert.False(ListHasTask(await ListTasksAsync(c, c.NurseA, "state=open&assignee=none"), taskId));
        Assert.Equal(1, await Count("SELECT count(*) FROM care.contact_attempt WHERE tenant_id=@t AND task_id=@i AND entry_kind='attempt'", ("t", c.Tenant.Id), ("i", taskId)));

        // D+43：抽出しても新しい作業はできない（already_open）
        AdvanceDays(1);
        await ExtractOkAsync(c);
        Assert.Equal(1, await TaskCountAsync(c, "P-0002"));
        Assert.Equal(1, await Db("SELECT already_open_count FROM care.extraction_run WHERE tenant_id=@t ORDER BY run_at DESC LIMIT 1", ("t", c.Tenant.Id)));

        // D+44：看護師Aが看護師Bに引き継ぐ（メモつき）。開いた作業は1つのまま（R6）
        AdvanceDays(1);
        var handoff = await AssignAsync(c, taskId, "P-0002", to: c.NurseB, by: c.NurseA, memo: "明日以降は看護師Bが担当します");
        Assert.Equal(HttpStatusCode.OK, handoff.StatusCode);
        Assert.Equal(1, await OpenTaskCountAsync(c, "P-0002"));
        Assert.Equal("handoff", await Db("SELECT kind FROM care.task_assignment WHERE tenant_id=@t AND task_id=@i ORDER BY changed_at DESC, id LIMIT 1", ("t", c.Tenant.Id), ("i", taskId)));
        Assert.Equal(c.NurseB.StaffId, await Db("SELECT assignee_staff_id FROM care.task WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", taskId)));
        Assert.False(ListHasTask(await ListTasksAsync(c, c.NurseA, "state=open&assignee=" + c.NurseA.StaffId), taskId));
        Assert.True(ListHasTask(await ListTasksAsync(c, c.NurseB, "state=open&assignee=me"), taskId));
        // 担当が替わっても、前の担当の連絡の結果（不通）とメモ、引継ぎのメモが、看護師Bの作業の詳細に見える（#273「担当が替わっても引き継がれる」。8.1 の GET /tasks/{id}）。
        // 項目名は設計メモにないので、応答の本文に値が載っていることだけを比べる
        var detailForB = await (await As(c.NurseB)).GetAsync($"{Care}/tasks/{taskId}");
        Assert.Equal(HttpStatusCode.OK, detailForB.StatusCode);
        var detailText = RawText((await JsonOf(detailForB))!);
        Assert.Contains("not_reached", detailText, StringComparison.Ordinal);
        Assert.Contains("折り返しを依頼", detailText, StringComparison.Ordinal);
        Assert.Contains("明日以降は看護師Bが担当します", detailText, StringComparison.Ordinal);

        // D+45：D+49 の予約が入る。P2' の予約では閉じられない（S2）。P2 の予約で「対応済み（予約あり）」で閉じる（R7・R8）
        AdvanceDays(1);
        await PutSourceAsync(c,
            AppointmentResource("ap-2-49", "pt-2", "booked", d0.AddDays(49)),
            AppointmentResource("ap-3-49", "pt-3", "booked", d0.AddDays(49)));
        Assert.Equal(HttpStatusCode.Created, (await ContactAsync(c, taskId, "P-0002", c.NurseB, "reached", note: "予約を取ると言った")).StatusCode);
        var wrongPatientAppointment = await CloseAsync(c, taskId, "P-0002", c.NurseB, "appointment_booked", appointmentRef: "APPT-ap-3-49");
        Assert.Equal(HttpStatusCode.Conflict, wrongPatientAppointment.StatusCode);
        Assert.EndsWith("appointment-not-for-patient", await ProblemCodeAsync(wrongPatientAppointment), StringComparison.Ordinal);
        Assert.Equal("open", await TaskStatusAsync(c, taskId));
        var closed = await CloseAsync(c, taskId, "P-0002", c.NurseB, "appointment_booked", appointmentRef: "APPT-ap-2-49");
        Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        Assert.Equal("done", await TaskStatusAsync(c, taskId));
        Assert.Equal(c.NurseB.StaffId, await Db("SELECT closed_by FROM care.task WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", taskId)));
        Assert.Equal("APPT-ap-2-49", await Db("SELECT outcome_appointment_ref FROM care.task WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", taskId)));
        Assert.NotNull(await Db("SELECT closed_at FROM care.task WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", taskId)));

        // D+45〜D+48：毎日抽出しても作業はできない（先の予定がある）
        for (var day = 45; day <= 48; day++)
        {
            if (day > 45) AdvanceDays(1);
            await ExtractOkAsync(c);
            Assert.Equal(0, await OpenTaskCountAsync(c, "P-0002"));
        }

        // D+49：予約どおりに受診し、予約が fulfilled。抽出しても作業はできない（R8）
        AdvanceDays(1);
        await PutSourceAsync(c,
            EncounterResource("enc-2-49", "pt-2", "finished", d0.AddDays(49), appointmentId: "ap-2-49"),
            AppointmentResource("ap-2-49", "pt-2", "fulfilled", d0.AddDays(49)));
        await ExtractOkAsync(c);
        Assert.Equal(1, await TaskCountAsync(c, "P-0002"));
        Assert.Equal(0, await OpenTaskCountAsync(c, "P-0002"));
    }

    [Fact]
    public async Task AC_CASE02_R9_S3_assigned_task_never_shows_in_unassigned_list_after_assignment_until_closed()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        Assert.Equal(HttpStatusCode.OK, (await AssignAsync(c, taskId, "P-0002", c.NurseA, c.NurseA)).StatusCode);
        for (var day = 0; day < 7; day++)
        {
            AdvanceDays(1);
            await ExtractOkAsync(c);
            Assert.False(ListHasTask(await ListTasksAsync(c, c.NurseA, "state=open&assignee=none"), taskId), $"D+{42 + day + 1} に担当なしの欄へ出た");
        }
    }

    [Fact]
    public async Task AC_range4_primary_staff_gets_automatic_assignment_when_task_is_picked()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsyncWithPrimary(c);
        Assert.Equal("auto", await Db("SELECT kind FROM care.task_assignment WHERE tenant_id=@t AND task_id=@i", ("t", c.Tenant.Id), ("i", taskId)));
        Assert.Equal(c.NurseA.StaffId, await Db("SELECT assignee_staff_id FROM care.task WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", taskId)));
        Assert.False(ListHasTask(await ListTasksAsync(c, c.NurseA, "state=open&assignee=none"), taskId));
    }

    private Task<Guid> OpenCase02TaskAsyncWithPrimary(Ctx c) => OpenCase02TaskAsync(c, c.NurseA.StaffId);

    [Fact]
    public async Task AC_range4_conditions_default_to_unused_and_nothing_is_picked_and_user_is_told()
    {
        var c = await SetUpCareAsync();
        var d0 = Today();
        await PutSourceAsync(c, PatientResource("pt-2", "P-0002"), EncounterResource("enc-2-0", "pt-2", "finished", d0));
        await EnrollOkAsync(c, "P-0002"); // 日数の設定を何もしない（既定は「使わない」。ADR-0014）
        AdvanceDays(400);
        var run = await ExtractAsync(c);
        Assert.Equal(HttpStatusCode.OK, run.StatusCode);
        Assert.Equal(0, await TaskCountAsync(c, "P-0002"));
        Assert.Null(await Db("SELECT overdue_days FROM care.extraction_run WHERE tenant_id=@t ORDER BY run_at DESC LIMIT 1", ("t", c.Tenant.Id)));
        Assert.Null(await Db("SELECT since_last_visit_days FROM care.extraction_run WHERE tenant_id=@t ORDER BY run_at DESC LIMIT 1", ("t", c.Tenant.Id)));
        var conditions = await (await As(c.NurseA)).GetAsync($"{Care}/conditions");
        Assert.Equal(HttpStatusCode.OK, conditions.StatusCode);
        var text = RawText((await JsonOf(conditions))!);
        Assert.Contains("条件が設定されていない", text, StringComparison.Ordinal); // CASE-02-S5：設定していないことが分かる
    }

    [Fact]
    public async Task AC_range4_conditions_show_value_and_which_condition_picked_the_patient_CASE02_S4()
    {
        var c = await SetUpCareAsync();
        await OpenCase02TaskAsync(c);
        var conditions = RawText((await JsonOf(await (await As(c.NurseA)).GetAsync($"{Care}/conditions")))!);
        Assert.Contains("42", conditions, StringComparison.Ordinal);
        Assert.Contains("先の予定がない", conditions, StringComparison.Ordinal);
        // 検査値・病名・処方を使わない（F-23）：応答にそれらの語が条件として出ない
        Assert.DoesNotContain("HbA1c", conditions, StringComparison.OrdinalIgnoreCase);
    }

    // ---- 変種と危険の筋書き ----

    [Fact]
    public async Task AC_CASE02_v4_patient_who_missed_the_booked_appointment_gets_a_new_task_when_the_fact_changed()
    {
        var c = await SetUpCareAsync();
        var d0 = Today();
        var taskId = await OpenCase02TaskAsync(c);
        await PutSourceAsync(c, AppointmentResource("ap-2-49", "pt-2", "booked", d0.AddDays(49)));
        AdvanceDays(3);
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(c, taskId, "P-0002", c.NurseA, "appointment_booked", appointmentRef: "APPT-ap-2-49")).StatusCode);
        // D+49：来なかった（受診を入れず、予約を noshow に）。C1 も7日で使う
        await SetDaysAsync(c, "care.extraction.overdue_days", 7);
        AdvanceDays(4);
        await PutSourceAsync(c, AppointmentResource("ap-2-49", "pt-2", "noshow", d0.AddDays(49)));
        AdvanceDays(7); // D+56
        await ExtractOkAsync(c);
        Assert.Equal(1, await OpenTaskCountAsync(c, "P-0002"));
        Assert.Equal(2, await TaskCountAsync(c, "P-0002"));
        Assert.Equal("appointment_overdue", await Db("""
            SELECT condition_kind FROM care.task_trigger tr JOIN care.task t ON t.tenant_id=tr.tenant_id AND t.id=tr.task_id
            WHERE t.tenant_id=@t AND t.status='open' AND tr.condition_kind='appointment_overdue' LIMIT 1
            """, ("t", c.Tenant.Id)));
    }

    [Fact]
    public async Task HZ201_noshow_appointment_is_not_treated_like_cancelled_and_is_picked_by_C1()
    {
        var c = await SetUpCareAsync();
        var d0 = Today();
        await PutSourceAsync(c, PatientResource("pt-2", "P-0002"),
            EncounterResource("enc-2-0", "pt-2", "finished", d0.AddDays(-60)),
            AppointmentResource("ap-2-m7", "pt-2", "noshow", d0.AddDays(-7)));
        await SetDaysAsync(c, "care.extraction.overdue_days", 7);
        await EnrollOkAsync(c, "P-0002");
        await ExtractOkAsync(c);
        Assert.Equal(1, await OpenTaskCountAsync(c, "P-0002"));
        Assert.Equal("appointment_overdue", await Db("""
            SELECT condition_kind FROM care.task_trigger WHERE tenant_id=@t ORDER BY seq LIMIT 1
            """, ("t", c.Tenant.Id)));
    }

    [Fact]
    public async Task HZ202_C2_off_does_not_pick_cancelled_and_not_rebooked_patient_and_limitation_is_shown()
    {
        var c = await SetUpCareAsync();
        await SetUpCase02Async(c);
        await SetDaysAsync(c, "care.extraction.since_last_visit_days", null); // C2 を「使わない」
        await SetDaysAsync(c, "care.extraction.overdue_days", 7); // C1 だけ使う
        var d0 = Today();
        AdvanceDays(21);
        await PutSourceAsync(c, AppointmentResource("ap-2-28", "pt-2", "cancelled", d0.AddDays(28), cancelReason: "患者の都合"));
        AdvanceDays(30);
        await ExtractOkAsync(c);
        Assert.Equal(0, await TaskCountAsync(c, "P-0002"));
        var conditions = (await JsonOf(await (await As(c.NurseA)).GetAsync($"{Care}/conditions")))!;
        Assert.Contains(conditions["limitations"]!.AsArray(), l => ((string?)l)!.Contains("取り消して取り直していない", StringComparison.Ordinal));
    }

    [Fact]
    public async Task HZ203_cancelled_task_does_not_block_a_new_task_for_the_same_patient()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        Assert.Equal(HttpStatusCode.OK, (await CancelTaskAsync(c, taskId, "P-0002", c.NurseA)).StatusCode);
        Assert.Equal(0, await OpenTaskCountAsync(c, "P-0002"));
        AdvanceDays(1);
        await ExtractOkAsync(c);
        Assert.Equal(1, await OpenTaskCountAsync(c, "P-0002"));
        Assert.Equal(2, await TaskCountAsync(c, "P-0002"));
        Assert.NotEqual(taskId, await OpenTaskIdAsync(c, "P-0002"));
    }

    [Fact]
    public async Task HZ203_S27_done_task_with_same_facts_is_not_repicked_but_shown_as_still_matching_after_close()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        Assert.Equal(HttpStatusCode.Created, (await ContactAsync(c, taskId, "P-0002", c.NurseA, "wrong_number")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(c, taskId, "P-0002", c.NurseA, "unreachable")).StatusCode);
        AdvanceDays(1);
        await ExtractOkAsync(c);
        Assert.Equal(0, await OpenTaskCountAsync(c, "P-0002")); // 拾い直しの日数は使っていない
        var list = await ListTasksAsync(c, c.NurseA);
        Assert.Contains("P-0002", list[StillMatchingField]!.ToJsonString(), StringComparison.Ordinal); // 黙って落とさない
    }

    [Fact]
    public async Task HZ203_S27_done_task_with_same_facts_is_repicked_after_the_configured_days()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        // 「連絡がつかない」で閉じるには、誤記の印のない連絡の記録が要る（#556。care-followup.md 12.11 の7）
        Assert.Equal(HttpStatusCode.Created, (await ContactAsync(c, taskId, "P-0002", c.NurseA, "not_reached")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(c, taskId, "P-0002", c.NurseA, "unreachable")).StatusCode);
        await SetDaysAsync(c, "care.extraction.repick_after_close_days", 14);
        AdvanceDays(13);
        await ExtractOkAsync(c);
        Assert.Equal(0, await OpenTaskCountAsync(c, "P-0002"));
        AdvanceDays(1);
        await ExtractOkAsync(c);
        Assert.Equal(1, await OpenTaskCountAsync(c, "P-0002"));
    }

    [Fact]
    public async Task HZ203_retraction_after_close_makes_the_done_task_repickable_without_waiting()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var contact = await ContactAsync(c, taskId, "P-0002", c.NurseA, "reached", note: "つながった（別の患者だった）");
        Assert.Equal(HttpStatusCode.Created, contact.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(c, taskId, "P-0002", c.NurseA, "other")).StatusCode);
        var attemptId = (Guid)(await Db("SELECT id FROM care.contact_attempt WHERE tenant_id=@t AND task_id=@i AND entry_kind='attempt'", ("t", c.Tenant.Id), ("i", taskId)))!;
        AdvanceDays(1);
        var versionBefore = await TaskVersionAsync(c, taskId);
        var retract = await (await As(c.NurseA)).PostAsync($"{Care}/tasks/{taskId}/contacts/{attemptId}/retraction", new JsonObject
        {
            ["patientKey"] = Key("P-0002"),
            ["clientRequestId"] = Guid.NewGuid().ToString(),
            ["reason"] = "別の患者に電話していた",
        });
        Assert.Equal(HttpStatusCode.Created, retract.StatusCode);
        Assert.Equal(versionBefore, await TaskVersionAsync(c, taskId)); // 作業の行は変わらない
        Assert.Equal("done", await TaskStatusAsync(c, taskId));
        await ExtractOkAsync(c);
        Assert.Equal(1, await OpenTaskCountAsync(c, "P-0002")); // 拾い直す側に倒れる
    }

    [Fact]
    public async Task AC_source_unreadable_day_extraction_returns_503_and_creates_or_closes_nothing()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        await EnrollOkAsync(c, "P-0003");
        var before = await TablesRowCountAsync(c);
        var versionBefore = await TaskVersionAsync(c, taskId);
        var runsBefore = await Count("SELECT count(*) FROM care.extraction_run WHERE tenant_id=@t", ("t", c.Tenant.Id));
        // 連携元を読めない日にする。方法は設計メモにない（G8：e2e の口に、連携元の可用を切り替える口があると推測）。
        Assert.True((await (await As(c.NurseA)).SendAsync(HttpMethod.Put, DevSourceAvailability, new JsonObject { ["available"] = false })).IsSuccessStatusCode);
        AdvanceDays(1);
        var run = await ExtractAsync(c);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, run.StatusCode);
        Assert.EndsWith("care-source-unavailable", await ProblemCodeAsync(run), StringComparison.Ordinal);
        Assert.Equal(before, await TablesRowCountAsync(c));
        Assert.Equal("open", await TaskStatusAsync(c, taskId));
        Assert.Equal(versionBefore, await TaskVersionAsync(c, taskId));
        // 失敗の実行が記録され、「受診あり」や「対象外」に数えられていない
        Assert.Equal(runsBefore + 1, await Count("SELECT count(*) FROM care.extraction_run WHERE tenant_id=@t", ("t", c.Tenant.Id)));
        Assert.Equal("source_failed", await Db("SELECT outcome FROM care.extraction_run WHERE tenant_id=@t ORDER BY run_at DESC LIMIT 1", ("t", c.Tenant.Id)));
        Assert.Equal(0, await Db("SELECT out_of_scope_count FROM care.extraction_run WHERE tenant_id=@t ORDER BY run_at DESC LIMIT 1", ("t", c.Tenant.Id)));
        // 戻れば、次の抽出は普通に動く
        Assert.True((await (await As(c.NurseA)).SendAsync(HttpMethod.Put, DevSourceAvailability, new JsonObject { ["available"] = true })).IsSuccessStatusCode);
        await ExtractOkAsync(c);
    }

    [Fact]
    public async Task AC_source_failing_in_the_middle_of_an_extraction_returns_503_and_uses_none_of_the_partial_reads()
    {
        // 設計メモ 6.1 の4：連携元が抽出の途中で読めなくなったら、途中まで読めた結果も使わず source_failed を記録して 503。
        // 読めなかった患者を「受診あり」「対象外」に数えず、登録の状態・作業の印も更新しない（PR #329 の実装前の確かめ 必須2）。
        // 途中で失敗させる方法は設計メモにない（G8 の続き：可用の口に「n 回読んだ後に失敗する」を足すと推測。読み＝連携元の口の1回の呼び出し）。
        // 患者を読む順と、1人の中での読みの順は実装が決めるので、n を 1 から全部を読み終える手前まで動かし、どこで止まっても同じことを確かめる。
        var c = await SetUpCareAsync();
        var d0 = Today();
        await PutSourceAsync(c,
            PatientResource("pt-2", "P-0002"), EncounterResource("enc-2-0", "pt-2", "finished", d0),
            PatientResource("pt-11", "P-0011"), EncounterResource("enc-11-0", "pt-11", "finished", d0),
            PatientResource("pt-12", "P-0012"), EncounterResource("enc-12-0", "pt-12", "finished", d0));
        await UseC2Async(c);
        await EnrollOkAsync(c, "P-0002");
        await EnrollOkAsync(c, "P-0011");
        await EnrollOkAsync(c, "P-0012");
        AdvanceDays(42);
        // P-0002・P-0011 は C2 で拾われるはず。P-0012 は今日受診したので拾われない（読めれば not_matching か対象外に数えられる側）
        await PutSourceAsync(c, EncounterResource("enc-12-42", "pt-12", "finished", Today()));
        var before = await TablesRowCountAsync(c);
        var runsBefore = await Count("SELECT count(*) FROM care.extraction_run WHERE tenant_id=@t", ("t", c.Tenant.Id));
        // 3人 × 3つの読み（患者・予定・受診。4.2 の表）＝ 9。最後の読みの手前で止まる場合まで試す
        for (var failAfter = 1; failAfter <= 8; failAfter++)
        {
            Assert.True((await (await As(c.NurseA)).SendAsync(HttpMethod.Put, DevSourceAvailability,
                new JsonObject { ["available"] = true, ["failAfterReads"] = failAfter })).IsSuccessStatusCode);
            var run = await ExtractAsync(c);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, run.StatusCode);
            Assert.EndsWith("care-source-unavailable", await ProblemCodeAsync(run), StringComparison.Ordinal);
            // 継続管理の表の行の数が変わらない（読めた患者の分だけ作業を作らない）
            Assert.Equal(before, await TablesRowCountAsync(c));
            Assert.Equal(0, await TaskCountAsync(c, "P-0002"));
            Assert.Equal(0, await TaskCountAsync(c, "P-0011"));
            // 失敗の実行が1行だけ増え、source_failed で、どの件数にも数えていない
            Assert.Equal(runsBefore + failAfter, await Count("SELECT count(*) FROM care.extraction_run WHERE tenant_id=@t", ("t", c.Tenant.Id)));
            Assert.Equal("source_failed", await Db("SELECT outcome FROM care.extraction_run WHERE tenant_id=@t ORDER BY run_at DESC LIMIT 1", ("t", c.Tenant.Id)));
            Assert.Equal(0L, await Count("""
                SELECT created_count + already_open_count + suppressed_count + unreadable_count + out_of_scope_count + not_matching_count
                FROM care.extraction_run WHERE tenant_id=@t ORDER BY run_at DESC LIMIT 1
                """, ("t", c.Tenant.Id)));
            Assert.Equal(0, await Db("SELECT out_of_scope_count FROM care.extraction_run WHERE tenant_id=@t ORDER BY run_at DESC LIMIT 1", ("t", c.Tenant.Id)));
            // 登録の状態も更新しない（一度も抽出していないので NULL のまま。6.1 の4）
            Assert.Equal(0L, await Count("SELECT count(*) FROM care.enrollment WHERE tenant_id=@t AND (last_source_state IS NOT NULL OR last_run_id IS NOT NULL)", ("t", c.Tenant.Id)));
            Clock.Advance(TimeSpan.FromSeconds(1)); // 実行の行の run_at の順を決める
        }

        // 対照：連携元が最後まで読めれば、同じ日の抽出で2人に作業ができる（上の確かめが、拾う患者のいない空振りでないこと）
        Assert.True((await (await As(c.NurseA)).SendAsync(HttpMethod.Put, DevSourceAvailability, new JsonObject { ["available"] = true })).IsSuccessStatusCode);
        await ExtractOkAsync(c);
        Assert.Equal(1, await OpenTaskCountAsync(c, "P-0002"));
        Assert.Equal(1, await OpenTaskCountAsync(c, "P-0011"));
        Assert.Equal(0, await TaskCountAsync(c, "P-0012"));
    }

    [Fact]
    public async Task AC_6_7_enrollment_that_becomes_unreadable_in_source_is_listed_not_silently_dropped()
    {
        var c = await SetUpCareAsync();
        await SetUpCase02Async(c);
        await PutSourceAsync(c, PatientResource("pt-5", "P-0005"), PatientResource("pt-6", "P-0006"), PatientResource("pt-7", "P-0007"));
        await EnrollOkAsync(c, "P-0005");
        await EnrollOkAsync(c, "P-0006");
        await EnrollOkAsync(c, "P-0007");
        await ExtractOkAsync(c);
        // (ii) 同じ番号の患者が2人になる、(iii) active=false、(iv) 死亡
        await PutSourceAsync(c, PatientResource("pt-5b", "P-0005"));
        await PutSourceAsync(c, PatientResource("pt-6", "P-0006", active: false));
        await PutSourceAsync(c, PatientResource("pt-7", "P-0007", deceased: true));
        AdvanceDays(1);
        await ExtractOkAsync(c);
        var list = await ListTasksAsync(c, c.NurseA);
        var review = list[NeedsCheckField]!.ToJsonString();
        foreach (var number in new[] { "P-0005", "P-0006", "P-0007" })
            Assert.Contains(number, review, StringComparison.Ordinal); // 件数だけでなく、患者番号が出る
        var sinceBefore = await Db("SELECT source_state_since_run_id FROM care.enrollment WHERE tenant_id=@t AND patient_key_value='P-0006'", ("t", c.Tenant.Id));
        AdvanceDays(1);
        await ExtractOkAsync(c);
        Assert.Equal(sinceBefore, await Db("SELECT source_state_since_run_id FROM care.enrollment WHERE tenant_id=@t AND patient_key_value='P-0006'", ("t", c.Tenant.Id))); // 同じ状態が続く間は最初の日のまま
        // 条件を2つとも使わない日の抽出では、状態は変わらない（欄から消えない）
        await SetDaysAsync(c, "care.extraction.since_last_visit_days", null);
        AdvanceDays(1);
        await ExtractOkAsync(c);
        Assert.Contains("P-0006", (await ListTasksAsync(c, c.NurseA))[NeedsCheckField]!.ToJsonString(), StringComparison.Ordinal);
        // 連携元を元に戻すと、次の抽出で欄から消える
        await SetDaysAsync(c, "care.extraction.since_last_visit_days", 42);
        await PutSourceAsync(c, PatientResource("pt-6", "P-0006"));
        AdvanceDays(1);
        await ExtractOkAsync(c);
        Assert.DoesNotContain("P-0006", (await ListTasksAsync(c, c.NurseA))[NeedsCheckField]!.ToJsonString(), StringComparison.Ordinal);
        // 登録を終えても消える
        var enrollmentId = (Guid)(await Db("SELECT id FROM care.enrollment WHERE tenant_id=@t AND patient_key_value='P-0007'", ("t", c.Tenant.Id)))!;
        var version = Convert.ToInt32(await Db("SELECT version FROM care.enrollment WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", enrollmentId)), System.Globalization.CultureInfo.InvariantCulture);
        var end = await (await As(c.NurseA)).PostAsync($"{Care}/enrollments/{enrollmentId}/end", new JsonObject
        {
            ["patientKey"] = Key("P-0007"), ["expectedVersion"] = version, ["reason"] = "deceased", ["note"] = "連携元で死亡の記録",
        });
        Assert.Equal(HttpStatusCode.OK, end.StatusCode);
        Assert.DoesNotContain("P-0007", (await ListTasksAsync(c, c.NurseA))[NeedsCheckField]!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task HZ_recorded_extraction_keeps_the_conditions_used_for_each_run()
    {
        var c = await SetUpCareAsync();
        await OpenCase02TaskAsync(c);
        Assert.Equal(42, await Db("SELECT since_last_visit_days FROM care.extraction_run WHERE tenant_id=@t ORDER BY run_at DESC LIMIT 1", ("t", c.Tenant.Id)));
        Assert.Equal("completed", await Db("SELECT outcome FROM care.extraction_run WHERE tenant_id=@t ORDER BY run_at DESC LIMIT 1", ("t", c.Tenant.Id)));
        Assert.True(await Count("SELECT count(*) FROM care.extraction_run WHERE tenant_id=@t AND created_count=1", ("t", c.Tenant.Id)) >= 1);
    }

    [Fact]
    public async Task HZ_range6_visit_after_the_appointment_for_another_reason_counts_as_a_visit_and_the_limitation_is_shown()
    {
        // 診療科で絞らない決定（6.2）の帰結：別の用件の受診でも「受診あり」になり拾われない。そのことが条件の表示にいつも出る。
        var c = await SetUpCareAsync();
        await SetUpCase02Async(c);
        var d0 = Today();
        await PutSourceAsync(c, EncounterResource("enc-2-other", "pt-2", "finished", d0.AddDays(30))); // 別の用件の外来
        AdvanceDays(42);
        await ExtractOkAsync(c);
        Assert.Equal(0, await TaskCountAsync(c, "P-0002"));
        var conditions = (await JsonOf(await (await As(c.NurseA)).GetAsync($"{Care}/conditions")))!;
        Assert.Contains(conditions["limitations"]!.AsArray(), l => ((string?)l)!.Contains("別の用件", StringComparison.Ordinal));
    }

    [Fact]
    public async Task HZ_phone_visits_are_not_counted_by_default_so_a_phone_only_patient_is_picked()
    {
        var c = await SetUpCareAsync();
        var d0 = Today();
        await PutSourceAsync(c, PatientResource("pt-2", "P-0002"),
            EncounterResource("enc-2-0", "pt-2", "finished", d0.AddDays(-60)),
            EncounterResource("enc-2-v", "pt-2", "finished", d0.AddDays(-3), cls: "VR"));
        await UseC2Async(c);
        await EnrollOkAsync(c, "P-0002");
        await ExtractOkAsync(c);
        Assert.Equal(1, await OpenTaskCountAsync(c, "P-0002"));
    }

    [Fact]
    public async Task AC_boundary_C2_is_picked_at_exactly_42_days_not_at_41_E2_S03_S04()
    {
        var c = await SetUpCareAsync();
        var d0 = Today();
        await PutSourceAsync(c, PatientResource("pt-2", "P-0002"), EncounterResource("enc-2-0", "pt-2", "finished", d0));
        await UseC2Async(c);
        await EnrollOkAsync(c, "P-0002");
        AdvanceDays(41);
        await ExtractOkAsync(c);
        Assert.Equal(0, await TaskCountAsync(c, "P-0002"));
        AdvanceDays(1);
        await ExtractOkAsync(c);
        Assert.Equal(1, await TaskCountAsync(c, "P-0002"));
    }

    [Fact]
    public async Task AC_E2_S13_entered_in_error_encounter_does_not_count_as_a_visit()
    {
        var c = await SetUpCareAsync();
        var d0 = Today();
        await PutSourceAsync(c, PatientResource("pt-2", "P-0002"), EncounterResource("enc-2-0", "pt-2", "finished", d0.AddDays(-50)),
            EncounterResource("enc-2-err", "pt-2", "entered-in-error", d0.AddDays(-5)));
        await UseC2Async(c);
        await EnrollOkAsync(c, "P-0002");
        await ExtractOkAsync(c);
        Assert.Equal(1, await OpenTaskCountAsync(c, "P-0002"));
    }

    [Fact]
    public async Task AC_E2_S21_fulfilled_appointment_without_encounter_is_not_treated_as_attended()
    {
        var c = await SetUpCareAsync();
        var d0 = Today();
        await PutSourceAsync(c, PatientResource("pt-2", "P-0002"),
            EncounterResource("enc-2-0", "pt-2", "finished", d0.AddDays(-60)),
            AppointmentResource("ap-2-m10", "pt-2", "fulfilled", d0.AddDays(-10)));
        await SetDaysAsync(c, "care.extraction.overdue_days", 7);
        await EnrollOkAsync(c, "P-0002");
        await ExtractOkAsync(c);
        Assert.Equal(1, await OpenTaskCountAsync(c, "P-0002"));
    }

    [Fact]
    public async Task AC_E2_S20_appointment_at_0030_japan_time_is_counted_on_the_japan_date()
    {
        var c = await SetUpCareAsync();
        var d0 = Today();
        var appt = AppointmentResource("ap-2-late", "pt-2", "noshow", d0.AddDays(-7));
        appt["start"] = $"{D(d0.AddDays(-7))}T00:30:00+09:00"; // UTC では前の日
        await PutSourceAsync(c, PatientResource("pt-2", "P-0002"), EncounterResource("enc-2-0", "pt-2", "finished", d0.AddDays(-60)), appt);
        await SetDaysAsync(c, "care.extraction.overdue_days", 7);
        await EnrollOkAsync(c, "P-0002");
        await ExtractOkAsync(c);
        Assert.Equal(7, await Db("SELECT elapsed_days FROM care.task_trigger WHERE tenant_id=@t ORDER BY seq LIMIT 1", ("t", c.Tenant.Id)));
    }

    [Fact]
    public async Task AC_range4_unreadable_condition_setting_is_shown_as_unreadable_not_as_not_configured()
    {
        // T-S7(c) に当たる：保存値を DB で範囲外に書き換えると、使わないに倒れるが、「設定していない」とは別の文で出る（7.1）
        var c = await SetUpCareAsync();
        await SetUpCase02Async(c);
        await Db("UPDATE care.setting SET value='{\"days\": 99999}'::jsonb WHERE tenant_id=@t AND key='care.extraction.since_last_visit_days'", ("t", c.Tenant.Id));
        // 設定の保存先が別の表の場合に備え、書き換えた行の数は問わない（保存先が違えば、この試験は実装の PR で直す）
        AdvanceDays(60);
        await ExtractOkAsync(c);
        Assert.Equal(0, await TaskCountAsync(c, "P-0002"));
        var text = RawText((await JsonOf(await (await As(c.NurseA)).GetAsync($"{Care}/conditions")))!);
        Assert.Contains("設定が読めないため", text, StringComparison.Ordinal);
        Assert.DoesNotContain("条件が設定されていないので", text, StringComparison.Ordinal);
        Assert.Equal(1, await Count("SELECT count(*) FROM care.extraction_run WHERE tenant_id=@t AND 'care.extraction.since_last_visit_days' = ANY(failsafe_setting_keys)", ("t", c.Tenant.Id)));
    }

    [Fact]
    public async Task AC_range7_task_is_returned_as_fhir_task_with_the_provisional_code_system_and_known_code()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var response = await (await As(c.NurseA)).GetAsync($"{Care}/tasks/{taskId}/fhir");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var task = (await JsonOf(response))!;
        Assert.Equal("Task", (string?)task["resourceType"]);
        Assert.Equal("order", (string?)task["intent"]);
        Assert.Equal("https://zero-emr.invalid/fhir/CodeSystem/care-task-kind", (string?)task["code"]!["coding"]![0]!["system"]);
        Assert.Equal("missed-visit-follow-up", (string?)task["code"]!["coding"]![0]!["code"]);
        Assert.Equal("https://zero-emr.invalid/fhir/NamingSystem/care-task", (string?)task["identifier"]![0]!["system"]);
        Assert.Equal(taskId.ToString(), (string?)task["identifier"]![0]!["value"], ignoreCase: true);
        Assert.Equal("P-0002", (string?)task["for"]!["identifier"]!["value"]);
    }
}
