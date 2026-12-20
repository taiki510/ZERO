using System.Net;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 結び付けの取消と対応（REQ-602 の5・6、HZ-528・HZ-572）と、共通の【患者の照合】（HZ-570、CASE-03-S1、HZ-010）、医療機関の分離。
/// 設計メモ docs/specs/lab-result-followups.md 10.1 の LF-7・LF-8・LF-10（API の側）・LF-11・LF-13・LF-15。実装より先に qa が書いた（実装前の受入テスト）。
/// </summary>
public sealed class Issue536FollowUpUnlinkAndPatientAcceptanceTests : Issue536LabFollowUpTestBase
{
    // ---------- LF-7 ----------

    [Fact]
    [Trait("Req", "REQ-602-5")]
    [Trait("Hazard", "HZ-572")]
    [Trait("Hazard", "HZ-528")]
    public async Task LF7_unlinking_stops_open_instructions_keeps_completed_ones_marked_and_notifies_the_assignee_role_and_the_instructing_physician_until_acked()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F7-1"); // 確認は医師B
        var open = await InstructOkAsync(f.DoctorC, reportId, f.C.P1, f.KindPhone); // 指示は医師C（確認していない医師）
        await RecordOkAsync(q => AttemptAsync(f.Nurse, open, f.C.P1, "not_reached", 30, q));
        var done = await InstructOkAsync(f.DoctorC, reportId, f.C.P1, f.KindGuide);
        await RecordOkAsync(q => CompleteAsync(f.Nurse, done, f.C.P1, requestId: q));
        var link = await LiveLinkNoAsync(reportId);

        await UnlinkLiveAsync(f, reportId, f.C.P1);

        // 開いていた指示は stopped_by_unlink（消えない）。完了していた指示は completed のまま linkUnlinked
        Assert.Equal(StateStopped, await StateOfAsync(f.Nurse, f.C.P1, open));
        var doneDetail = await FollowUpDetailOkAsync(f.Nurse, f.C.P1, done);
        Assert.Equal(StateCompleted, (string)doneDetail["state"]!);
        Assert.NotNull(doneDetail["linkUnlinked"]);
        Assert.NotNull(FollowUpIn(await PatientFollowUpsOkAsync(f.Nurse, f.C.P1, "closed"), open) ?? FollowUpIn(await PatientFollowUpsOkAsync(f.Nurse, f.C.P1), open));

        // 担当の職種（看護師）の一覧の unlinkNotices に、前の患者の組つきで出る。完了していたものは contactedPatient = true、不通だけのものは false
        var list = await ListOkAsync(f.Nurse);
        var notices = Items(list, "unlinkNotices");
        var nOpen = Assert.Single(notices, n => (string)n["followUpId"]! == open.ToString());
        var nDone = Assert.Single(notices, n => (string)n["followUpId"]! == done.ToString());
        Assert.False((bool)nOpen["contactedPatient"]!);
        Assert.True((bool)nDone["contactedPatient"]!);
        Assert.Equal(f.C.P1, (string)nDone["patientId"]!);
        Assert.Equal(f.C.N1, (string)nDone["patientNumber"]!);
        Assert.Equal(2, (int)list["unlinkNoticeCount"]!);
        Assert.Equal(2, (int)(await CountOkAsync(f.Nurse))["unlinkNotices"]!);

        // 指示した医師（医師C）の未確認の一覧の unlinkNotices に followUps[] つきで出る
        var cNotice = Assert.Single(Items(await PendingOkAsync(f.DoctorC), "unlinkNotices"), n => (string)n["reportId"]! == reportId);
        var cFollowUps = FollowUpsIn(cNotice);
        Assert.Equal(2, cFollowUps.Length);
        Assert.True((bool)cFollowUps.Single(x => (string)x["followUpId"]! == done.ToString())["contactedPatient"]!);
        // 確認も指示もしていない医師Dは既読にできない（403 not-reviewer）。医師Cはできる
        await AssertProblemAsync(await UnlinkAckAsync(f.DoctorD, reportId, link, f.C.P1), HttpStatusCode.Forbidden, "not-reviewer");
        AssertSuccess(await UnlinkAckAsync(f.DoctorC, reportId, link, f.C.P1));
        Assert.DoesNotContain(Items(await PendingOkAsync(f.DoctorC), "unlinkNotices"), n => (string)n["reportId"]! == reportId);

        // 取消の後の試み・完了・指示は 409
        await AssertProblemAsync(await AttemptAsync(f.Nurse, open, f.C.P1, "reached"), HttpStatusCode.Conflict, "lab-followup-stopped");
        await AssertProblemAsync(await CompleteAsync(f.Nurse, open, f.C.P1), HttpStatusCode.Conflict, "lab-followup-stopped");
        await AssertProblemAsync(await InstructAsync(f.DoctorA, reportId, f.C.P1, link, await LatestReviewIdAsync(reportId), await CurrentResultIdsAsync(reportId), f.KindPhone),
            HttpStatusCode.Conflict, "lab-report-not-linked");

        // 担当でない職種（医事職員）は確かめられない。看護師が確かめると知らせは消え、確かめた stopped_by_unlink は include=closed にだけ出る
        await AssertProblemAsync(await FollowUpUnlinkAckAsync(f.Clerk, open, f.C.P1), HttpStatusCode.Forbidden, "not-assignee");
        await AssertProblemAsync(await FollowUpUnlinkAckAsync(f.Nurse, open, f.C.P2), HttpStatusCode.Conflict, "lab-result-context-mismatch");
        Assert.Equal(HttpStatusCode.Created, (await FollowUpUnlinkAckAsync(f.Nurse, open, f.C.P1, "架空：訂正の連絡は不要と判断")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await FollowUpUnlinkAckAsync(f.Nurse, open, f.C.P1)).StatusCode);
        Assert.Equal(1, (await LfRowsAsync(f.S.Tenant)).UnlinkAcks);
        Assert.DoesNotContain(Items(await ListOkAsync(f.Nurse), "unlinkNotices"), n => (string)n["followUpId"]! == open.ToString());
        Assert.Contains(open.ToString(), await ListIdsAsync(f.Nurse, include: "closed"));
        Assert.Contains(Items(await ListOkAsync(f.Nurse), "unlinkNotices"), n => (string)n["followUpId"]! == done.ToString());
        // 取消のない指示の取消の確かめは 404
        var live = await ReviewedReportAsync(f, "F7-LIVE");
        var liveId = await InstructOkAsync(f.DoctorA, live, f.C.P1, f.KindPhone);
        Assert.Equal(HttpStatusCode.NotFound, (await FollowUpUnlinkAckAsync(f.Nurse, liveId, f.C.P1)).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-602-5")]
    [Trait("Hazard", "HZ-572")]
    public async Task LF7_withdrawn_instructions_stay_withdrawn_and_appear_in_the_notice_only_when_a_reached_attempt_came_before_the_withdrawal()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F7-W");
        var told = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone);
        await RecordOkAsync(q => AttemptAsync(f.Nurse, told, f.C.P1, "reached", 30, q));
        Assert.Equal(HttpStatusCode.Created, (await WithdrawAsync(f.DoctorA, told, f.C.P1)).StatusCode);
        var silent = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindGuide);
        await RecordOkAsync(q => AttemptAsync(f.Nurse, silent, f.C.P1, "not_reached", 20, q));
        Assert.Equal(HttpStatusCode.Created, (await WithdrawAsync(f.DoctorA, silent, f.C.P1)).StatusCode);

        await UnlinkLiveAsync(f, reportId, f.C.P1);
        Assert.Equal(StateWithdrawn, await StateOfAsync(f.Nurse, f.C.P1, told));
        Assert.Equal(StateWithdrawn, await StateOfAsync(f.Nurse, f.C.P1, silent));
        Assert.NotNull((await FollowUpDetailOkAsync(f.Nurse, f.C.P1, told))["linkUnlinked"]);
        var notices = Items(await ListOkAsync(f.Nurse), "unlinkNotices");
        Assert.True((bool)Assert.Single(notices, n => (string)n["followUpId"]! == told.ToString())["contactedPatient"]!);
        Assert.DoesNotContain(notices, n => (string)n["followUpId"]! == silent.ToString());
    }

    [Fact]
    [Trait("Req", "REQ-602-5")]
    [Trait("Hazard", "HZ-572")]
    public async Task LF7_retractions_after_the_unlink_do_not_weaken_contacted_patient_but_retractions_before_the_unlink_still_count()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F7-S3");
        // 完了していた指示
        var completed = await InstructOkAsync(f.DoctorC, reportId, f.C.P1, f.KindPhone);
        var completion = await RecordOkAsync(q => CompleteAsync(f.Nurse, completed, f.C.P1, requestId: q));
        // つながった試みのあと取り下げた指示
        var withdrawn = await InstructOkAsync(f.DoctorC, reportId, f.C.P1, f.KindGuide);
        var reached = await RecordOkAsync(q => AttemptAsync(f.Nurse, withdrawn, f.C.P1, "reached", 25, q));
        Assert.Equal(HttpStatusCode.Created, (await WithdrawAsync(f.DoctorC, withdrawn, f.C.P1)).StatusCode);
        // 取消の前に、つながった試みへ誤記の印を付けた指示（印は取消の前なので contactedPatient から外れる）
        var before = await InstructOkAsync(f.DoctorC, reportId, f.C.P1, f.KindClerk);
        var wrong = await RecordOkAsync(q => AttemptAsync(f.Clerk, before, f.C.P1, "reached", 20, q));
        await RecordOkAsync(q => RetractAsync(f.Clerk, before, f.C.P1, wrong, requestId: q));

        await UnlinkLiveAsync(f, reportId, f.C.P1);

        // 取消の後に、完了とつながった試みへ誤記の印を付ける（after_unlink = true）
        var r1 = await RetractAsync(f.Nurse, completed, f.C.P1, completion, "この患者の結果ではなかった");
        Assert.Equal(HttpStatusCode.Created, r1.StatusCode);
        Assert.Equal(StateStopped, (string)(await JsonOf(r1))!["state"]!); // 完了を打ち消すと、取消があるので中止
        Assert.Equal(HttpStatusCode.Created, (await RetractAsync(f.Nurse, withdrawn, f.C.P1, reached, "この患者の結果ではなかった")).StatusCode);
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM orders.lab_followup_action WHERE tenant_id = @t AND entry_kind = 'retraction' AND after_unlink = true", ("t", f.S.Tenant.Id)));

        // 知らせは contactedPatient = true のまま出続け、取消の後の印（理由）が知らせに並ぶ
        var listRaw = await RawAsync(await ListRawAsync(f.Nurse));
        var notices = Items((await JsonOf(await ListRawAsync(f.Nurse)))!, "unlinkNotices");
        Assert.True((bool)Assert.Single(notices, n => (string)n["followUpId"]! == completed.ToString())["contactedPatient"]!);
        Assert.True((bool)Assert.Single(notices, n => (string)n["followUpId"]! == withdrawn.ToString())["contactedPatient"]!);
        Assert.Contains("この患者の結果ではなかった", listRaw);
        // 取消の前の印は今のとおり外れる：その指示は中止の知らせとして出るが contactedPatient は偽（医事職員の担当）
        var clerkNotice = Assert.Single(Items(await ListOkAsync(f.Clerk), "unlinkNotices"), n => (string)n["followUpId"]! == before.ToString());
        Assert.False((bool)clerkNotice["contactedPatient"]!);
        // 指示した医師の followUps[] の contactedPatient も真のまま
        var cNotice = Assert.Single(Items(await PendingOkAsync(f.DoctorC), "unlinkNotices"), n => (string)n["reportId"]! == reportId);
        Assert.True((bool)FollowUpsIn(cNotice).Single(x => (string)x["followUpId"]! == completed.ToString())["contactedPatient"]!);
        Assert.True((bool)FollowUpsIn(cNotice).Single(x => (string)x["followUpId"]! == withdrawn.ToString())["contactedPatient"]!);
        Assert.False((bool)FollowUpsIn(cNotice).Single(x => (string)x["followUpId"]! == before.ToString())["contactedPatient"]!);
    }

    // ---------- LF-8 ----------

    [Fact]
    [Trait("Req", "REQ-602-6")]
    [Trait("Hazard", "HZ-528")]
    [Trait("Hazard", "HZ-572")]
    public async Task LF8_relinking_to_P2_moves_no_instruction_and_later_corrections_never_mark_or_leak_values_into_P1s_unlinked_instructions()
    {
        var f = await LfSetupAsync();
        var reportId = await ManualLinkedReportAsync(f.V, "F8-1");
        await ReviewCurrentOkAsync(f.DoctorA, reportId, f.C.P1);
        var stopped = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone);
        var completed = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindGuide);
        await RecordOkAsync(q => CompleteAsync(f.Nurse, completed, f.C.P1, requestId: q));
        var withdrawn = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindClerk);
        Assert.Equal(HttpStatusCode.Created, (await WithdrawAsync(f.DoctorA, withdrawn, f.C.P1)).StatusCode);
        var p1Ids = new[] { stopped, completed, withdrawn };

        await UnlinkLiveAsync(f, reportId, f.C.P1);
        await RelinkAsync(f, reportId, f.C.P2);
        // P2 の側に指示はない。P1 の側に残る
        Assert.DoesNotContain(FollowUpsIn(await PatientFollowUpsOkAsync(f.Nurse, f.C.P2, "all")), x => p1Ids.Contains(Guid.Parse((string)x["followUpId"]!)));
        Assert.Equal(StateStopped, await StateOfAsync(f.Nurse, f.C.P1, stopped));
        Assert.Equal(HttpStatusCode.NotFound, (await FollowUpDetailRawAsync(f.Nurse, f.C.P2, stopped)).StatusCode); // 指示の患者がパスの患者でなければ 404

        // 結び付け直した後に、値を変える訂正と識別の欄の違う拒まれる訂正を取り込む（P2 の値：日付・版と重ならない値）
        var y = Yesterday(f.C);
        await ImportOkAsync(f.Clerk, Batch(TwoItems(f.C, "F8-1", collected: y, reported: f.C.Today, viaOrder: false, hba1c: "9.73", fpg: "211")));
        Assert.Equal("report-identity-changed", CodeOf(await ImportAsync(f.Clerk, Batch(TwoItems(f.C, "F8-1", collected: y, reported: f.C.Today, viaOrder: false, hba1c: "9.84", number: f.C.N2)))));
        // P2 の側は訂正を受け持つ：結び付け直した新しい結び付けには確認がないので、確認の状態は「未確認」（確認メモ 5.4 の表。
        // 「未確認（訂正あり）」は、その結び付けに確認が1つ以上あるときだけ）。訂正の事実は確認の状態と別の「訂正あり」の印（7.1 の correctionState）で出る
        var p2Report = ReportOf(await LabResultsOkAsync(f.DoctorA, f.C.P2), reportId)!;
        Assert.Equal(Pending, (string)p2Report["reviewState"]!);
        Assert.Equal("corrected", (string)p2Report["correctionState"]!);

        foreach (var id in p1Ids)
        {
            var d = await FollowUpDetailOkAsync(f.Nurse, f.C.P1, id);
            Assert.Null(d["correctionMark"]);
            Assert.Null(d["blockedCorrection"]);
            Assert.Null(d["reportReviewState"]);
            Assert.NotNull(d["linkUnlinked"]);
        }

        var list = await ListOkAsync(f.Nurse);
        Assert.DoesNotContain(Items(list), i => p1Ids.Contains(Guid.Parse((string)i["followUpId"]!)) && (i["correctionMark"] is not null || i["blockedCorrection"] is not null));
        Assert.Equal(0, (int)list["correctionMarkCount"]!);
        Assert.Equal(0, (int)list["blockedCorrectionCount"]!);
        var count = await CountOkAsync(f.Nurse);
        Assert.Equal(0, (int)count["correctionMarks"]!);
        Assert.Equal(0, (int)count["blockedCorrections"]!);

        // P1 の 7.2・7.4 の生の本文に、値（訂正前・訂正後）・値の ID がない
        var values = new[] { "7.40", "130", "9.73", "211", "9.84" };
        var resultIds = await AllResultIdsAsync(reportId);
        var raws = new List<string> { await RawAsync(await PatientFollowUpsRawAsync(f.Nurse, f.C.P1)), await RawAsync(await PatientFollowUpsRawAsync(f.Nurse, f.C.P1, "all")) };
        foreach (var id in p1Ids) raws.Add(await RawAsync(await FollowUpDetailRawAsync(f.DoctorA, f.C.P1, id)));
        raws.Add(await RawAsync(await ListRawAsync(f.Nurse, "all", "closed")));
        foreach (var raw in raws)
        {
            foreach (var v in values) Assert.DoesNotContain($"\"{v}\"", raw);
            foreach (var rid in resultIds) Assert.DoesNotContain(rid, raw);
        }

        // P1 の指示への確かめは 409 lab-followup-link-unlinked で何も書かない
        var before = await LfRowsAsync(f.S.Tenant);
        await AssertProblemAsync(await CorrectionAckAsync(f.Nurse, completed, f.C.P1, reportId), HttpStatusCode.Conflict, "lab-followup-link-unlinked");
        await AssertProblemAsync(await FollowUpBlockedAckAsync(f.Nurse, completed, f.C.P1, reportId), HttpStatusCode.Conflict, "lab-followup-link-unlinked");
        Assert.Equal(before, await LfRowsAsync(f.S.Tenant));

        // P2 で確認し直して指示すると、新しい指示が P2 に結び付く
        await ReviewCurrentOkAsync(f.DoctorA, reportId, f.C.P2);
        var p2 = await InstructOkAsync(f.DoctorA, reportId, f.C.P2, f.KindPhone);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_followup WHERE id = @f AND patient_id = @p", ("f", p2), ("p", Guid.Parse(f.C.P2))));
        Assert.Equal(StatePending, await StateOfAsync(f.Nurse, f.C.P2, p2));
    }

    // ---------- LF-10 ----------

    [Fact]
    [Trait("Req", "REQ-605-1")]
    [Trait("Hazard", "HZ-570")]
    public async Task LF10_every_write_with_another_patients_id_is_409_context_mismatch_writes_nothing_and_leaves_a_denied_record()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F10-1");
        var id = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone);
        var attempt = await RecordOkAsync(q => AttemptAsync(f.Nurse, id, f.C.P1, "reached", 20, q));
        await ImportOkAsync(f.Clerk, Batch(TwoItems(f.C, "F10-1", hba1c: "8.10")));
        var unlinkedReport = await ReviewedReportAsync(f, "F10-U");
        var unlinked = await InstructOkAsync(f.DoctorA, unlinkedReport, f.C.P1, f.KindPhone);
        await UnlinkLiveAsync(f, unlinkedReport, f.C.P1);
        var blockedReport = await ReviewedReportAsync(f, "F10-B");
        var blocked = await InstructOkAsync(f.DoctorA, blockedReport, f.C.P1, f.KindPhone);
        Assert.Equal("report-identity-changed", CodeOf(await ImportAsync(f.Clerk, Batch(TwoItems(f.C, "F10-B", number: f.C.N2)))));
        var calm = await ReviewedReportAsync(f, "F10-C");

        var rows = await LfRowsAsync(f.S.Tenant);
        var denied = await DeniedCountAsync(f.S.Tenant);
        var writes = new Func<Task<HttpResponseMessage>>[]
        {
            () => InstructCurrentAsync(f.DoctorA, calm, f.C.P2, f.KindPhone),
            () => AttemptAsync(f.Nurse, id, f.C.P2, "reached"),
            () => CompleteAsync(f.Nurse, id, f.C.P2),
            () => RetractAsync(f.Nurse, id, f.C.P2, attempt),
            () => WithdrawAsync(f.DoctorA, id, f.C.P2),
            () => CorrectionAckAsync(f.Nurse, id, f.C.P2, reportId),
            () => FollowUpBlockedAckAsync(f.Nurse, blocked, f.C.P2, blockedReport),
            () => FollowUpUnlinkAckAsync(f.Nurse, unlinked, f.C.P2),
        };
        for (var i = 0; i < writes.Length; i++)
        {
            var response = await writes[i]();
            Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{i} 番目の書き込みが {(int)response.StatusCode}");
            Assert.Equal(ProblemOf("lab-result-context-mismatch"), await ProblemTypeAsync(response));
            Assert.DoesNotContain(f.C.P1, await RawAsync(response)); // 409 は中身を返さない
        }

        Assert.Equal(rows, await LfRowsAsync(f.S.Tenant));
        Assert.True(await DeniedCountAsync(f.S.Tenant) >= denied + writes.Length);
    }

    // ---------- LF-11 ----------

    [Fact]
    [Trait("Req", "CASE-03-S1")]
    [Trait("Hazard", "HZ-570")]
    [Trait("Hazard", "HZ-010")]
    public async Task LF11_instructions_and_records_for_P3_stay_on_P3_and_every_list_row_carries_the_identifying_set_of_the_same_patient_as_the_link()
    {
        var f = await LfSetupAsync();
        // P1 と P1'（同じ読み・生年月日の違う別の患者。#533 の Person(1)・Person(2)）にそれぞれ報告と指示
        var r1 = await ReviewedReportAsync(f, "F11-1");
        var r2 = await ReviewedReportAsync(f, "F11-2", person: 2);
        var p2Before = await PatientFollowUpsOkAsync(f.Nurse, f.C.P2);
        var id1 = await InstructOkAsync(f.DoctorA, r1, f.C.P1, f.KindPhone);
        await RecordOkAsync(q => AttemptAsync(f.Nurse, id1, f.C.P1, "reached", 20, q));
        await RecordOkAsync(q => CompleteAsync(f.Nurse, id1, f.C.P1, requestId: q));
        Assert.Equal(p2Before.ToJsonString(), (await PatientFollowUpsOkAsync(f.Nurse, f.C.P2)).ToJsonString());
        var id2 = await InstructOkAsync(f.DoctorA, r2, f.C.P2, f.KindPhone);
        Assert.Null(FollowUpIn(await PatientFollowUpsOkAsync(f.Nurse, f.C.P2, "all"), id1));
        Assert.Null(FollowUpIn(await PatientFollowUpsOkAsync(f.Nurse, f.C.P1, "all"), id2));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM orders.lab_followup_action a JOIN orders.lab_followup x ON x.tenant_id = a.tenant_id AND x.id = a.followup_id WHERE a.patient_id <> x.patient_id"));

        // 一覧の各行：患者 ID・患者番号・氏名・カナ・生年月日が同じ患者の組で、報告と患者の組が結び付けの組と同じ
        var rows = Items(await ListOkAsync(f.Nurse, "all", "closed")).Concat(Items(await ListOkAsync(f.Nurse, "all"))).ToArray();
        Assert.NotEmpty(rows);
        foreach (var row in rows)
        {
            var pid = (string)row["patientId"]!;
            var banner = await OpenAsync(f.Nurse, pid);
            Assert.Equal((string)banner["patientNumber"]!, (string)row["patientNumber"]!);
            Assert.Equal((string)banner["name"]!, (string)row["name"]!);
            Assert.Equal((string)banner["nameKana"]!, (string)row["nameKana"]!);
            Assert.Equal((string)banner["birthDate"]!, (string)row["birthDate"]!);
            Assert.Equal(1, await CountAsync("""
                SELECT count(*) FROM orders.lab_followup x JOIN orders.lab_result_link l ON l.tenant_id = x.tenant_id AND l.id = x.link_id
                WHERE x.id = @f AND l.patient_id = @p AND l.report_id = @r
                """, ("f", Guid.Parse((string)row["followUpId"]!)), ("p", Guid.Parse(pid)), ("r", Guid.Parse((string)row["reportId"]!))));
        }

        // 一覧と患者ごとの読みの件数（P1' の開いた指示は1つ、P1 は0）
        Assert.Equal(1, (int)(await PatientFollowUpsOkAsync(f.Nurse, f.C.P2))["openCount"]!);
        Assert.Equal(0, (int)(await PatientFollowUpsOkAsync(f.Nurse, f.C.P1))["openCount"]!);
    }

    [Fact]
    [Trait("Req", "CASE-01-R4")]
    public async Task LF11_the_patient_read_carries_open_and_open_explain_at_visit_counts_and_reviewed_reports_without_instruction_show_an_empty_follow_up_list()
    {
        var f = await LfSetupAsync();
        var r1 = await ReviewedReportAsync(f, "F11-X");
        var none = await ReviewedReportAsync(f, "F11-N");
        await InstructOkAsync(f.DoctorA, r1, f.C.P1, f.KindExplain);
        await InstructOkAsync(f.DoctorA, r1, f.C.P1, f.KindPhone);
        var read = await PatientFollowUpsOkAsync(f.DoctorA, f.C.P1);
        Assert.Equal(2, (int)read["openCount"]!);
        Assert.Equal(1, (int)read["openExplainAtVisitCount"]!);
        // 確認メモ 7.1 の reports[] に、報告ごとの指示の要約（確認済みで指示のない報告は followUps: []。HZ-575）
        var table = await LabResultsOkAsync(f.DoctorA, f.C.P1);
        Assert.Equal(2, FollowUpsIn(ReportOf(table, r1)).Length);
        var empty = ReportOf(table, none)!["followUps"];
        Assert.NotNull(empty);
        Assert.Empty(empty!.AsArray());
    }

    // ---------- LF-13 ----------

    [Fact]
    [Trait("Req", "NFR-tenant-isolation")]
    public async Task LF13_another_tenant_cannot_read_or_write_instructions_even_with_the_same_kind_codes()
    {
        var f = await LfSetupAsync();
        var g = await LfSetupAsync("kakuu-02", "架空第二クリニック"); // 別の医療機関（医療機関コードは一意なので別のコード）。同じ種類の符号・同じ受付番号
        var r1 = await ReviewedReportAsync(f, "F13-1");
        var r2 = await ReviewedReportAsync(g, "F13-1");
        var id = await InstructOkAsync(f.DoctorA, r1, f.C.P1, f.KindPhone);
        await InstructOkAsync(g.DoctorA, r2, g.C.P1, g.KindPhone);

        Assert.DoesNotContain(id.ToString(), await ListIdsAsync(g.Nurse, "all"));
        Assert.Equal(1, (int)(await CountOkAsync(g.Nurse))["all"]!);
        Assert.Equal(HttpStatusCode.NotFound, (await FollowUpDetailRawAsync(g.Nurse, g.C.P1, id)).StatusCode);
        var rows = await LfRowsAsync(f.S.Tenant);
        Assert.Equal(HttpStatusCode.NotFound, (await AttemptAsync(g.Nurse, id, g.C.P1, "reached")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await WithdrawAsync(g.DoctorA, id, g.C.P1)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await FollowUpUnlinkAckAsync(g.Nurse, id, g.C.P1)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await InstructCurrentAsync(g.DoctorA, r1, g.C.P1, g.KindPhone)).StatusCode);
        Assert.Equal(rows, await LfRowsAsync(f.S.Tenant));
    }

    // ---------- LF-15 ----------

    [Fact]
    [Trait("Req", "CASE-03-R5")]
    [Trait("Req", "CASE-03-R6")]
    [Trait("Hazard", "HZ-574")]
    public async Task LF15_through_review_instruction_attempts_and_explanation_the_report_is_always_in_some_list_and_an_unvisited_patient_stays_open()
    {
        var f = await LfSetupAsync();
        var reportId = await LinkedReportAsync(f.V, "F15-1");
        Assert.Contains(reportId, await PendingReportIdsAsync(f.DoctorA, "all")); // 未確認
        await ReviewCurrentOkAsync(f.DoctorA, reportId, f.C.P1);
        var id = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindExplain);
        Assert.Contains(id.ToString(), await ListIdsAsync(f.DoctorB)); // 医師の担当の対応待ち
        await RecordOkAsync(q => AttemptAsync(f.Nurse, id, f.C.P1, "not_reached", 30, q));
        Assert.Contains(id.ToString(), await ListIdsAsync(f.DoctorB));
        await RecordOkAsync(q => AttemptAsync(f.Nurse, id, f.C.P1, "reached", 20, q));
        Assert.Contains(id.ToString(), await ListIdsAsync(f.DoctorB)); // 来院しなければ開いたまま（予約・来院で自動に閉じない）
        Assert.Contains(id.ToString(), await ListIdsAsync(f.DoctorB, "all"));
        await RecordOkAsync(q => CompleteAsync(f.DoctorA, id, f.C.P1, "explained_at_visit", encounterId: f.C.E1, requestId: q));
        Assert.Contains(id.ToString(), await ListIdsAsync(f.DoctorB, include: "closed"));
        Assert.DoesNotContain(id.ToString(), await ListIdsAsync(f.DoctorB));
    }
}
