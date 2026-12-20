using System.Net;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 検査会社の訂正と対応（#536、リスクA）：「結果が訂正された」の印（REQ-604 の6の後半）、医師の確認し直しまで閉じない（PR #932 の S2）、
/// 医事職員と訂正の値（PR #935 の M1。6.6 の8）、取り込めていない訂正（PR #932 の S4。6.6a）。
/// 設計メモ docs/specs/lab-result-followups.md 10.1 の LF-9・LF-19。実装より先に qa が書いた（実装前の受入テスト）。
/// 403 の符号は 6.6 の4 の判定の順に従う：値を読めない職員（医事職員）は担当かどうかに関わらず cannot-read-values が先、
/// 値を読めるが担当でない職員（管理栄養士）は not-assignee（PR #935 のコードレビュー R2）。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue536FollowUpCorrectionAcceptanceTests : Issue536LabFollowUpTestBase
{
    // ---------- LF-9 ----------

    [Fact]
    [Trait("Req", "REQ-604-6")]
    [Trait("Hazard", "HZ-573")]
    public async Task LF9_a_correction_after_the_instruction_marks_it_blocks_completion_until_an_assignee_acks_and_the_physician_re_reviews()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F9-1");
        var quiet = await ReviewedReportAsync(f, "F9-Q");
        var id = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone);
        var other = await InstructOkAsync(f.DoctorA, quiet, f.C.P1, f.KindPhone);
        Assert.Null((await FollowUpDetailOkAsync(f.Nurse, f.C.P1, id))["correctionMark"]);

        // 1項目の訂正を取り込むと印が付き、一覧の先頭に出て、件数に数える
        await ImportOkAsync(f.Clerk, Batch(TwoItems(f.C, "F9-1", hba1c: "8.80")));
        var list = await ListOkAsync(f.Nurse);
        Assert.Equal(id.ToString(), (string)Items(list)[0]["followUpId"]!);
        Assert.Equal(other.ToString(), (string)Items(list)[1]["followUpId"]!);
        Assert.NotNull(RowOf(list, id)!["correctionMark"]);
        Assert.Null(RowOf(list, other)!["correctionMark"]);
        Assert.Equal(1, (int)list["correctionMarkCount"]!);
        Assert.Equal(1, (int)(await CountOkAsync(f.Nurse))["correctionMarks"]!);
        var detail = await FollowUpDetailOkAsync(f.Nurse, f.C.P1, id);
        Assert.NotNull(detail["correctionMark"]);
        Assert.Equal(PendingCorrected, (string)detail["reportReviewState"]!);
        Assert.Equal(PendingCorrected, (string)RowOf(list, id)!["reportReviewState"]!);
        // 看護師の詳細には指示のときの値と今の値が並ぶ（値の並べは record.history.read を持つ職員に返す）
        var raw = await RawAsync(await FollowUpDetailRawAsync(f.Nurse, f.C.P1, id));
        Assert.Contains("\"7.40\"", raw);
        Assert.Contains("\"8.80\"", raw);

        // 印のある間は完了が 409 correction-unacknowledged。連絡の試みは記録できる（6.4 の注）
        var before = await LfRowsAsync(f.S.Tenant);
        await AssertProblemAsync(await CompleteAsync(f.Nurse, id, f.C.P1), HttpStatusCode.Conflict, "lab-followup-correction-unacknowledged");
        Assert.Equal(before, await LfRowsAsync(f.S.Tenant));
        Assert.Equal(HttpStatusCode.Created, (await AttemptAsync(f.Nurse, id, f.C.P1, "reached")).StatusCode);

        // 画面が古い訂正・古い値で確かめると 409 changed-since-view
        await AssertProblemAsync(await CorrectionAckAsync(f.Nurse, id, f.C.P1, reportId, resultIds: (await CurrentResultIdsAsync(reportId)).Take(1)),
            HttpStatusCode.Conflict, "lab-report-changed-since-view");
        await AssertProblemAsync(await CorrectionAckAsync(f.Nurse, id, f.C.P1, reportId, correctionId: Guid.NewGuid()), HttpStatusCode.Conflict, "lab-report-changed-since-view");

        // 看護師が確かめると印が消える。医師がまだ確認し直していないので、看護師も医師も完了は 409 lab-report-not-reviewed（S2）
        Assert.Equal(HttpStatusCode.Created, (await CorrectionAckAsync(f.Nurse, id, f.C.P1, reportId)).StatusCode);
        Assert.Null((await FollowUpDetailOkAsync(f.Nurse, f.C.P1, id))["correctionMark"]);
        Assert.Equal(PendingCorrected, (string)RowOf(await ListOkAsync(f.Nurse), id)!["reportReviewState"]!);
        var mid = await LfRowsAsync(f.S.Tenant);
        await AssertProblemAsync(await CompleteAsync(f.Nurse, id, f.C.P1), HttpStatusCode.Conflict, "lab-report-not-reviewed");
        await AssertProblemAsync(await CompleteAsync(f.DoctorA, id, f.C.P1), HttpStatusCode.Conflict, "lab-report-not-reviewed");
        Assert.Equal(mid, await LfRowsAsync(f.S.Tenant));
        Assert.Equal(HttpStatusCode.Created, (await AttemptAsync(f.Nurse, id, f.C.P1, "not_reached", minutesAgo: 3)).StatusCode);

        // 医師が確認し直すと完了できる
        await ReviewCurrentOkAsync(f.DoctorB, reportId, f.C.P1);
        Assert.Equal(Reviewed, (string)(await FollowUpDetailOkAsync(f.Nurse, f.C.P1, id))["reportReviewState"]!);
        Assert.Equal(HttpStatusCode.Created, (await CompleteAsync(f.Nurse, id, f.C.P1, minutesAgo: 1)).StatusCode);
        Assert.Equal(1, await LfAuditCountAsync(f.S.Tenant, "lab_followup.correction_acked"));
    }

    [Fact]
    [Trait("Req", "REQ-604-6")]
    [Trait("Hazard", "HZ-573")]
    public async Task LF9_re_reviewed_but_unacknowledged_corrections_still_block_completion_and_a_physicians_explained_at_visit_completion_is_also_blocked()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F9-R");
        var id = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindExplain);
        await ImportOkAsync(f.Clerk, Batch(TwoItems(f.C, "F9-R", fpg: "150")));
        // 確認し直す前：医師の受診時に説明も 409 not-reviewed（訂正の印より先でも後でも、何も書かない）
        var before = await LfRowsAsync(f.S.Tenant);
        var early = await CompleteAsync(f.DoctorA, id, f.C.P1, "explained_at_visit", encounterId: f.C.E1);
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Contains(await ProblemTypeAsync(early), new[] { ProblemOf("lab-report-not-reviewed"), ProblemOf("lab-followup-correction-unacknowledged") });
        // 確認し直した後、印を確かめていなければ correction-unacknowledged
        await ReviewCurrentOkAsync(f.DoctorA, reportId, f.C.P1);
        await AssertProblemAsync(await CompleteAsync(f.DoctorA, id, f.C.P1, "explained_at_visit", encounterId: f.C.E1), HttpStatusCode.Conflict, "lab-followup-correction-unacknowledged");
        Assert.Equal(before, await LfRowsAsync(f.S.Tenant));
        // 医師が確かめれば閉じられる
        Assert.Equal(HttpStatusCode.Created, (await CorrectionAckAsync(f.DoctorA, id, f.C.P1, reportId)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await CompleteAsync(f.DoctorA, id, f.C.P1, "explained_at_visit", encounterId: f.C.E1)).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-604-6")]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-573")]
    public async Task LF9_clerk_and_values_1_to_4_the_clerk_never_receives_values_cannot_ack_with_403_cannot_read_values_and_a_nurse_or_physician_ack_lets_the_clerk_complete()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F9-C");
        var id = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindClerk);
        var nurseKind = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone);
        // 値は日付・版・番号と重ならない形にする（PR #935 のセキュリティ R3）
        await ImportOkAsync(f.Clerk, Batch(TwoItems(f.C, "F9-C", hba1c: "9.37", fpg: "187")));
        var values = new[] { "7.40", "9.37", "130", "187" };
        var allIds = await AllResultIdsAsync(reportId);

        // (1) 医事職員の 7.4・7.2・7.3 の生の本文に値・値の ID・単位・基準範囲がない。correctionValuesWithheld = true、項目の名前は出る
        var clerkDetail = await FollowUpDetailRawAsync(f.Clerk, f.C.P1, id);
        Assert.Equal(HttpStatusCode.OK, clerkDetail.StatusCode);
        var clerkRaw = await RawAsync(clerkDetail);
        foreach (var v in values) Assert.DoesNotContain($"\"{v}\"", clerkRaw);
        foreach (var rid in allIds) Assert.DoesNotContain(rid, clerkRaw);
        Assert.DoesNotContain("mg/dL", clerkRaw);
        Assert.DoesNotContain("\"6.2\"", clerkRaw);
        Assert.True((bool)(await JsonOf(await FollowUpDetailRawAsync(f.Clerk, f.C.P1, id)))!["correctionValuesWithheld"]!);
        Assert.Contains("HbA1c", clerkRaw);
        Assert.NotNull((await JsonOf(await FollowUpDetailRawAsync(f.Clerk, f.C.P1, id)))!["correctionMark"]);
        foreach (var raw in new[] { await RawAsync(await PatientFollowUpsRawAsync(f.Clerk, f.C.P1)), await RawAsync(await ListRawAsync(f.Clerk)), await RawAsync(await ListRawAsync(f.Clerk, "all")) })
        {
            foreach (var v in values) Assert.DoesNotContain($"\"{v}\"", raw);
            foreach (var rid in allIds) Assert.DoesNotContain(rid, raw);
        }

        // 同じ指示を看護師・医師が読むと値の並べが返る
        foreach (var b in new[] { f.Nurse, f.DoctorA })
        {
            var r = await RawAsync(await FollowUpDetailRawAsync(b, f.C.P1, id));
            Assert.Contains("\"9.37\"", r);
            Assert.Contains("\"7.40\"", r);
        }

        // (2) 医事職員の確かめは 403 cannot-read-values（担当の種類でも、看護師の種類でも。値を読めない判定が担当の判定より先）。何も書かず、拒否の記録、印は消えない
        var denied = await DeniedCountAsync(f.S.Tenant);
        var before = await LfRowsAsync(f.S.Tenant);
        await AssertProblemAsync(await CorrectionAckAsync(f.Clerk, id, f.C.P1, reportId), HttpStatusCode.Forbidden, "cannot-read-values");
        await AssertProblemAsync(await CorrectionAckAsync(f.Clerk, nurseKind, f.C.P1, reportId), HttpStatusCode.Forbidden, "cannot-read-values");
        Assert.Equal(before, await LfRowsAsync(f.S.Tenant));
        Assert.True(await DeniedCountAsync(f.S.Tenant) >= denied + 2);
        Assert.NotNull((await JsonOf(await FollowUpDetailRawAsync(f.Clerk, f.C.P1, id)))!["correctionMark"]);
        await ReviewCurrentOkAsync(f.DoctorB, reportId, f.C.P1); // 医師は確認し直した。それでも印があるので医事職員は閉じられない
        await AssertProblemAsync(await CompleteAsync(f.Clerk, id, f.C.P1), HttpStatusCode.Conflict, "lab-followup-correction-unacknowledged");

        // (3) 管理栄養士は値を読めるが担当でない：403 not-assignee。看護師が確かめると印が消え、医事職員が完了できる
        await AssertProblemAsync(await CorrectionAckAsync(f.Dietitian, id, f.C.P1, reportId), HttpStatusCode.Forbidden, "not-assignee");
        Assert.Equal(HttpStatusCode.Created, (await CorrectionAckAsync(f.Nurse, id, f.C.P1, reportId)).StatusCode);
        Assert.Null((await JsonOf(await FollowUpDetailRawAsync(f.Clerk, f.C.P1, id)))!["correctionMark"]);
        Assert.Equal(HttpStatusCode.Created, (await CompleteAsync(f.Clerk, id, f.C.P1)).StatusCode);
        // 医師が確かめても同じ（看護師の種類の指示を医師が確かめる）
        Assert.Equal(HttpStatusCode.Created, (await CorrectionAckAsync(f.DoctorC, nurseKind, f.C.P1, reportId)).StatusCode);
        // 看護師の種類を医事職員が確かめるのも、看護師の種類を管理栄養士が確かめるのも、上のとおり 403
        await AssertProblemAsync(await CorrectionAckAsync(f.Dietitian, nurseKind, f.C.P1, reportId), HttpStatusCode.Forbidden, "not-assignee");
    }

    [Fact]
    [Trait("Req", "REQ-604-6")]
    [Trait("Hazard", "HZ-573")]
    public async Task LF9_4_marks_come_back_on_each_new_value_correction_and_on_completed_instructions_but_not_for_unchanged_re_reports_or_corrections_before_the_instruction()
    {
        var f = await LfSetupAsync();
        var reportId = await ManualLinkedReportAsync(f.V, "F9-4");
        var y = Yesterday(f.C);
        // 指示の前の訂正：確認し直してから指示するので印は付かない
        await ImportOkAsync(f.Clerk, Batch(TwoItems(f.C, "F9-4", collected: y, reported: y, viaOrder: false, hba1c: "7.10")));
        await ReviewCurrentOkAsync(f.DoctorA, reportId, f.C.P1);
        var id = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone);
        Assert.Null((await FollowUpDetailOkAsync(f.Nurse, f.C.P1, id))["correctionMark"]);
        // 値の変わらない再報告（報告日だけ違う）では付かない
        await ImportOkAsync(f.Clerk, Batch(TwoItems(f.C, "F9-4", collected: y, reported: f.C.Today, viaOrder: false, hba1c: "7.10")));
        Assert.Null((await FollowUpDetailOkAsync(f.Nurse, f.C.P1, id))["correctionMark"]);

        // 完了の後の訂正でも付き、閉じた指示が include=open に出る
        await RecordOkAsync(q => CompleteAsync(f.Nurse, id, f.C.P1, requestId: q));
        await ImportOkAsync(f.Clerk, Batch(TwoItems(f.C, "F9-4", collected: y, reported: f.C.Today, viaOrder: false, hba1c: "7.20")));
        Assert.NotNull((await FollowUpDetailOkAsync(f.Nurse, f.C.P1, id))["correctionMark"]);
        Assert.Contains(id.ToString(), await ListIdsAsync(f.Nurse));
        Assert.Equal(HttpStatusCode.Created, (await CorrectionAckAsync(f.Nurse, id, f.C.P1, reportId)).StatusCode);
        Assert.DoesNotContain(id.ToString(), await ListIdsAsync(f.Nurse));
        // 確かめた後にさらに訂正が入れば、最新の訂正が変わるので印がまた付く
        await ImportOkAsync(f.Clerk, Batch(TwoItems(f.C, "F9-4", collected: y, reported: f.C.Today, viaOrder: false, hba1c: "7.30")));
        Assert.NotNull((await FollowUpDetailOkAsync(f.Nurse, f.C.P1, id))["correctionMark"]);
        // 同じ訂正をもう一度確かめても 200 で二重に書かない
        Assert.Equal(HttpStatusCode.Created, (await CorrectionAckAsync(f.Nurse, id, f.C.P1, reportId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CorrectionAckAsync(f.Nurse, id, f.C.P1, reportId)).StatusCode);
        Assert.Equal(2, (await LfRowsAsync(f.S.Tenant)).CorrectionAcks);

        // 医師が取り下げて指示し直せる（開いた指示で）
        await ReviewCurrentOkAsync(f.DoctorA, reportId, f.C.P1);
        var open =await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindClerk);
        await ImportOkAsync(f.Clerk, Batch(TwoItems(f.C, "F9-4", collected: y, reported: f.C.Today, viaOrder: false, hba1c: "7.50")));
        Assert.Equal(HttpStatusCode.Created, (await WithdrawAsync(f.DoctorA, open, f.C.P1, "訂正を受けて指示し直す")).StatusCode);
        await ReviewCurrentOkAsync(f.DoctorA, reportId, f.C.P1);
        await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindClerk);
    }

    // ---------- LF-19 ----------

    [Fact]
    [Trait("Req", "REQ-604-6")]
    [Trait("Req", "REQ-603-5")]
    [Trait("Hazard", "HZ-579")]
    public async Task LF19_1_an_identity_changed_rejection_marks_open_instructions_as_identity_suspect_lists_them_first_and_blocks_completion_even_after_ack()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F19-1");
        var calm = await ReviewedReportAsync(f, "F19-CALM");
        var id = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone);
        var other = await InstructOkAsync(f.DoctorA, calm, f.C.P1, f.KindPhone);
        Assert.Equal("report-identity-changed", CodeOf(await ImportAsync(f.Clerk, Batch(TwoItems(f.C, "F19-1", number: f.C.N2)))));

        var list = await ListOkAsync(f.Nurse);
        Assert.Equal(id.ToString(), (string)Items(list)[0]["followUpId"]!);
        var mark = RowOf(list, id)!["blockedCorrection"]!;
        Assert.True((bool)mark["identitySuspect"]!);
        Assert.False((bool)mark["acknowledged"]!);
        Assert.Null(RowOf(list, other)!["blockedCorrection"]);
        Assert.Equal(1, (int)list["blockedCorrectionCount"]!);
        Assert.Equal(1, (int)(await CountOkAsync(f.Nurse))["blockedCorrections"]!);

        // 担当でない職種は 403 not-assignee、別の患者は 409（何も書かない）
        var before = await LfRowsAsync(f.S.Tenant);
        await AssertProblemAsync(await FollowUpBlockedAckAsync(f.Clerk, id, f.C.P1, reportId), HttpStatusCode.Forbidden, "not-assignee");
        await AssertProblemAsync(await FollowUpBlockedAckAsync(f.Nurse, id, f.C.P2, reportId), HttpStatusCode.Conflict, "lab-result-context-mismatch");
        await AssertProblemAsync(await FollowUpBlockedAckAsync(f.Nurse, id, f.C.P1, reportId, rejectionId: Guid.NewGuid()), HttpStatusCode.Conflict, "lab-report-changed-since-view");
        Assert.Equal(before, await LfRowsAsync(f.S.Tenant));

        // 確かめても、識別の欄の違う拒否がある間は、看護師の完了も医師の完了も 409 identity-suspect。開いたまま一覧に残る
        Assert.Equal(HttpStatusCode.Created, (await FollowUpBlockedAckAsync(f.Nurse, id, f.C.P1, reportId)).StatusCode);
        Assert.True((bool)(await FollowUpDetailOkAsync(f.Nurse, f.C.P1, id))["blockedCorrection"]!["acknowledged"]!);
        var mid = await LfRowsAsync(f.S.Tenant);
        await AssertProblemAsync(await CompleteAsync(f.Nurse, id, f.C.P1), HttpStatusCode.Conflict, "lab-followup-identity-suspect");
        await AssertProblemAsync(await CompleteAsync(f.DoctorA, id, f.C.P1), HttpStatusCode.Conflict, "lab-followup-identity-suspect");
        Assert.Equal(mid, await LfRowsAsync(f.S.Tenant));
        Assert.Contains(id.ToString(), await ListIdsAsync(f.Nurse));
        Assert.Equal(HttpStatusCode.Created, (await AttemptAsync(f.Nurse, id, f.C.P1, "reached")).StatusCode); // 試みは止めない

        // 検査会社の受けられる訂正が入ると印が消え、訂正の印と確認し直しを経て完了できる
        await ImportOkAsync(f.Clerk, Batch(TwoItems(f.C, "F19-1", hba1c: "7.70")));
        Assert.Null((await FollowUpDetailOkAsync(f.Nurse, f.C.P1, id))["blockedCorrection"]);
        await ReviewCurrentOkAsync(f.DoctorB, reportId, f.C.P1);
        Assert.Equal(HttpStatusCode.Created, (await CorrectionAckAsync(f.Nurse, id, f.C.P1, reportId)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await CompleteAsync(f.Nurse, id, f.C.P1, minutesAgo: 1)).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-604-6")]
    [Trait("Hazard", "HZ-579")]
    public async Task LF19_1_a_physician_can_withdraw_an_identity_suspect_instruction()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F19-W");
        var id = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone);
        Assert.Equal("report-identity-changed", CodeOf(await ImportAsync(f.Clerk, Batch(TwoItems(f.C, "F19-W", number: f.C.N2)))));
        Assert.Equal(HttpStatusCode.Created, (await WithdrawAsync(f.DoctorA, id, f.C.P1, "検体の取り違えの疑い")).StatusCode);
        Assert.Equal(StateWithdrawn, await StateOfAsync(f.Nurse, f.C.P1, id));
    }

    [Fact]
    [Trait("Req", "REQ-604-6")]
    [Trait("Hazard", "HZ-579")]
    public async Task LF19_2_a_rejection_after_completion_lists_the_closed_instruction_first_in_open_until_acked_then_only_in_closed()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F19-2");
        var id = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone);
        await RecordOkAsync(q => CompleteAsync(f.Nurse, id, f.C.P1, requestId: q));
        Assert.DoesNotContain(id.ToString(), await ListIdsAsync(f.Nurse));

        Assert.Equal("report-identity-changed", CodeOf(await ImportAsync(f.Clerk, Batch(TwoItems(f.C, "F19-2", number: f.C.N2)))));
        var list = await ListOkAsync(f.Nurse);
        Assert.Equal(id.ToString(), (string)Items(list)[0]["followUpId"]!);
        Assert.Equal(StateCompleted, (string)RowOf(list, id)!["state"]!);
        Assert.NotNull(RowOf(list, id)!["blockedCorrection"]);
        Assert.Equal(HttpStatusCode.Created, (await FollowUpBlockedAckAsync(f.Nurse, id, f.C.P1, reportId)).StatusCode);
        Assert.DoesNotContain(id.ToString(), await ListIdsAsync(f.Nurse));
        Assert.Contains(id.ToString(), await ListIdsAsync(f.Nurse, include: "closed"));
    }

    [Fact]
    [Trait("Req", "REQ-604-6")]
    [Trait("Hazard", "HZ-579")]
    public async Task LF19_3_4_6_other_rejections_block_completion_until_acked_identical_repeats_do_not_ask_again_and_complete_at_visit_is_409_writing_nothing()
    {
        var f = await LfSetupAsync();
        var reportId = await ManualLinkedReportAsync(f.V, "F19-3");
        await ReviewCurrentOkAsync(f.DoctorA, reportId, f.C.P1);
        var y = Yesterday(f.C);
        var id = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone);
        // 項目の欠けた訂正（item-missing）
        Assert.Equal("report-item-missing", CodeOf(await ImportAsync(f.Clerk, Batch(TwoItems(f.C, "F19-3", collected: y, reported: y, viaOrder: false, hba1c: "8.00").Take(1).ToArray()))));
        var mark = (await FollowUpDetailOkAsync(f.Nurse, f.C.P1, id))["blockedCorrection"]!;
        Assert.False((bool)mark["identitySuspect"]!);

        // (6) 印のある報告への completeAtVisit は 409、指示も完了も書かない
        var before = await LfRowsAsync(f.S.Tenant);
        await AssertProblemAsync(await InstructCurrentAsync(f.DoctorA, reportId, f.C.P1, f.KindExplain, encounterId: f.C.E1, completeAtVisit: true),
            HttpStatusCode.Conflict, "lab-followup-blocked-correction-unacknowledged");
        // (3) 確かめるまで完了は 409、確かめた後は完了できる
        await AssertProblemAsync(await CompleteAsync(f.Nurse, id, f.C.P1), HttpStatusCode.Conflict, "lab-followup-blocked-correction-unacknowledged");
        Assert.Equal(before, await LfRowsAsync(f.S.Tenant));
        Assert.Equal(HttpStatusCode.Created, (await FollowUpBlockedAckAsync(f.Nurse, id, f.C.P1, reportId)).StatusCode);

        // (4) 同じ中身の拒否が繰り返し届いても求めは戻らない。中身の違う拒否では戻る
        Assert.Equal("report-item-missing", CodeOf(await ImportAsync(f.Clerk, Batch(TwoItems(f.C, "F19-3", collected: y, reported: y, viaOrder: false, hba1c: "8.00").Take(1).ToArray()))));
        Assert.True((bool)(await FollowUpDetailOkAsync(f.Nurse, f.C.P1, id))["blockedCorrection"]!["acknowledged"]!);
        Assert.Equal("report-item-missing", CodeOf(await ImportAsync(f.Clerk, Batch(TwoItems(f.C, "F19-3", collected: y, reported: y, viaOrder: false, hba1c: "8.40").Take(1).ToArray()))));
        Assert.False((bool)(await FollowUpDetailOkAsync(f.Nurse, f.C.P1, id))["blockedCorrection"]!["acknowledged"]!);
        await AssertProblemAsync(await CompleteAsync(f.Nurse, id, f.C.P1), HttpStatusCode.Conflict, "lab-followup-blocked-correction-unacknowledged");
        Assert.Equal(HttpStatusCode.Created, (await FollowUpBlockedAckAsync(f.Nurse, id, f.C.P1, reportId)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await CompleteAsync(f.Nurse, id, f.C.P1)).StatusCode);
        Assert.True(await LfAuditCountAsync(f.S.Tenant, "lab_followup.blocked_correction_acked") >= 2);
    }
}
