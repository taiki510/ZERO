using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 検査結果への対応の指示と記録（#536、M3-07、リスクA）の受入試験：指示（REQ-605 の1）、受診時に説明（CASE-01-R4 の後半）、担当の職種の一覧（REQ-605 の2）、
/// 連絡の試みと対応済み（REQ-605 の3・4）、状態の移り変わりと誤記の印・取り下げ、冪等キー、認可、種類の設定、監査。
/// 設計メモ docs/specs/lab-result-followups.md 10.1 の LF-1〜LF-6・LF-12・LF-14・LF-16・LF-18。実装より先に qa が書いた（実装前の受入テスト）。
/// </summary>
public sealed partial class Issue536FollowUpAcceptanceTests : Issue536LabFollowUpTestBase
{
    // ---------- LF-1 ----------

    [GeneratedRegex("default|recommend|suggest|preselect|priority|urgent", RegexOptions.IgnoreCase)]
    private static partial Regex ForbiddenKindKey();

    private static IEnumerable<string> Keys(JsonNode? node) => node switch
    {
        JsonObject o => o.SelectMany(kv => new[] { kv.Key }.Concat(Keys(kv.Value))),
        JsonArray a => a.SelectMany(Keys),
        _ => [],
    };

    [Fact]
    [Trait("Req", "REQ-605-1")]
    [Trait("Hazard", "HZ-576")]
    public async Task LF1_a_physician_instructs_a_kind_and_memo_on_a_reviewed_report_the_instructing_physician_time_kind_memo_and_basis_review_are_kept_and_other_roles_get_403()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F1-1");
        var reviewId = await LatestReviewIdAsync(reportId);
        var before = await LfRowsAsync(f.S.Tenant);

        // 看護師・管理栄養士・医事職員は指示できない（7.0：lab_result.confirm）。何も書かない
        foreach (var other in new[] { f.Nurse, f.Dietitian, f.Clerk })
            Assert.Equal(HttpStatusCode.Forbidden, (await InstructCurrentAsync(other, reportId, f.C.P1, f.KindPhone, "架空のメモ")).StatusCode);
        Assert.Equal(before, await LfRowsAsync(f.S.Tenant));

        // 医師A（確認したのは医師B）が指示できる（ADR-0050 の決定3：確認と指示は別の医師でよい）
        var requestId = Guid.NewGuid();
        var response = await InstructCurrentAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone, "架空のメモ：次回の受診を勧める", requestId: requestId);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(StatePending, (string)(await JsonOf(response))!["state"]!);
        var id = await FollowUpIdByRequestAsync(requestId);
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM orders.lab_followup
            WHERE id = @f AND instructed_by = @a AND kind_id = @k AND memo = '架空のメモ：次回の受診を勧める' AND review_id = @rv AND patient_id = @p AND report_id = @r AND instructed_at IS NOT NULL
            """, ("f", id), ("a", f.V.DoctorAId), ("k", f.KindPhone), ("rv", Guid.Parse(reviewId)), ("p", Guid.Parse(f.C.P1)), ("r", Guid.Parse(reportId))));

        // 詳細（7.4）に、指示した医師・日時・種類・メモが出る
        var detail = await FollowUpDetailOkAsync(f.Nurse, f.C.P1, id);
        Assert.Equal("phone", (string)detail["code"]!);
        Assert.Equal("架空のメモ：次回の受診を勧める", (string)detail["memo"]!);
        Assert.Equal(reportId, (string)detail["reportId"]!);
        Assert.Equal(reviewId, (string)detail["reviewId"]!);
        Assert.NotNull(detail["instructedAt"]);
        Assert.Contains(f.V.DoctorAId.ToString(), detail.ToJsonString());
    }

    [Fact]
    [Trait("Req", "REQ-605-1")]
    [Trait("Req", "REQ-605-6")]
    [Trait("Hazard", "HZ-576")]
    public async Task LF1_the_kind_list_is_in_display_order_has_no_default_and_does_not_change_with_report_values_or_lab_flags()
    {
        var f = await LfSetupAsync();
        async Task<string> KindsRaw()
        {
            var r = await f.DoctorA.GetAsync("/api/lab-followup-kinds");
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            return await RawAsync(r);
        }

        var first = await KindsRaw();
        // 値の違う2つの報告（基準範囲の中・外、検査会社の印 H の有無）を作って確認しても、種類の一覧は同じ
        await ImportOkAsync(f.Clerk, Batch(TwoItems(f.C, "F1-HIGH", hba1c: "11.20", hba1cFlag: "H")));
        await ImportOkAsync(f.Clerk, Batch(TwoItems(f.C, "F1-NORM", person: 2, hba1c: "5.10", hba1cFlag: "")));
        await ReviewCurrentOkAsync(f.DoctorA, await ReportIdAsync(f.C, "F1-HIGH"), f.C.P1);
        await ReviewCurrentOkAsync(f.DoctorA, await ReportIdAsync(f.C, "F1-NORM"), f.C.P2);
        Assert.Equal(first, await KindsRaw());

        // display_order の順（受診時に説明 → 電話で連絡 → 受診の案内 → 受付から電話）、既定・勧めの項目を持たない
        var codes = new[] { "explain_at_visit", "phone", "visit_guidance", "clerk_phone" };
        var positions = codes.Select(c => first.IndexOf($"\"{c}\"", StringComparison.Ordinal)).ToArray();
        Assert.All(positions, p => Assert.True(p >= 0));
        Assert.Equal(positions.Order().ToArray(), positions);
        var bad = Keys(JsonNode.Parse(first)).Where(k => ForbiddenKindKey().IsMatch(k)).Distinct(StringComparer.Ordinal).ToArray();
        Assert.True(bad.Length == 0, $"既定・勧め・急ぎの項目がある：{string.Join("・", bad)}");

        // 種類の一覧は医師のもの（7.0）
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Nurse.GetAsync("/api/lab-followup-kinds")).StatusCode);
        // active を外した種類は一覧に出ない（LF-16 の続きは別の試験）
        await SeedKindAsync(f.S.Tenant, "letter_old", "郵送（使わない）", "contact", "nurse", 5, active: false);
        Assert.DoesNotContain("\"letter_old\"", await KindsRaw());
    }

    // ---------- LF-2 ----------

    [Fact]
    [Trait("Req", "REQ-605-1")]
    [Trait("Req", "REQ-604-6")]
    [Trait("Hazard", "HZ-573")]
    [Trait("Hazard", "HZ-577")]
    public async Task LF2_unreviewed_or_corrected_reports_are_409_not_reviewed_stale_values_or_review_are_409_changed_since_view_and_a_second_open_instruction_of_the_same_kind_is_409()
    {
        var f = await LfSetupAsync();
        var reportId = await LinkedReportAsync(f.V, "F2-1");
        var before = await LfRowsAsync(f.S.Tenant);

        // 未確認の報告
        await AssertProblemAsync(await InstructAsync(f.DoctorA, reportId, f.C.P1, await LiveLinkNoAsync(reportId), Guid.NewGuid().ToString(), await CurrentResultIdsAsync(reportId), f.KindPhone),
            HttpStatusCode.Conflict, "lab-report-not-reviewed");

        // 確認の後に訂正が入り、未確認（訂正あり）に戻った報告
        await ReviewCurrentOkAsync(f.DoctorB, reportId, f.C.P1);
        var oldReview = await LatestReviewIdAsync(reportId);
        var oldIds = await CurrentResultIdsAsync(reportId);
        await ImportOkAsync(f.Clerk, Batch(TwoItems(f.C, "F2-1", hba1c: "7.90")));
        await AssertProblemAsync(await InstructCurrentAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone), HttpStatusCode.Conflict, "lab-report-not-reviewed");

        // 確認し直した後：画面が出していた値（訂正の前）・確認（訂正の前）では 409 changed-since-view
        await ReviewCurrentOkAsync(f.DoctorA, reportId, f.C.P1);
        var link = await LiveLinkNoAsync(reportId);
        await AssertProblemAsync(await InstructAsync(f.DoctorA, reportId, f.C.P1, link, await LatestReviewIdAsync(reportId), oldIds, f.KindPhone),
            HttpStatusCode.Conflict, "lab-report-changed-since-view");
        await AssertProblemAsync(await InstructAsync(f.DoctorA, reportId, f.C.P1, link, oldReview, await CurrentResultIdsAsync(reportId), f.KindPhone),
            HttpStatusCode.Conflict, "lab-report-changed-since-view");
        Assert.Equal(before, await LfRowsAsync(f.S.Tenant));

        // 今の値・今の確認なら通る。同じ種類の開いた指示がもう1つは 409、違う種類は並べて出せる
        await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone);
        await AssertProblemAsync(await InstructCurrentAsync(f.DoctorB, reportId, f.C.P1, f.KindPhone), HttpStatusCode.Conflict, "lab-followup-already-open");
        await InstructOkAsync(f.DoctorB, reportId, f.C.P1, f.KindGuide);
        Assert.Equal(before.FollowUps + 2, (await LfRowsAsync(f.S.Tenant)).FollowUps);

        // 種類が外れた・知らない種類は 400 followup-kind-invalid
        var inactive = await SeedKindAsync(f.S.Tenant, "inactive_kind", "使わない種類", "contact", "nurse", 9, active: false);
        await AssertProblemAsync(await InstructCurrentAsync(f.DoctorA, reportId, f.C.P1, inactive), HttpStatusCode.BadRequest, "followup-kind-invalid");
        await AssertProblemAsync(await InstructCurrentAsync(f.DoctorA, reportId, f.C.P1, Guid.NewGuid()), HttpStatusCode.BadRequest, "followup-kind-invalid");
        Assert.Equal(before.FollowUps + 2, (await LfRowsAsync(f.S.Tenant)).FollowUps);
    }

    // ---------- LF-3 ----------

    [Fact]
    [Trait("Req", "CASE-01-R4")]
    [Trait("Hazard", "HZ-578")]
    public async Task LF3_explained_at_visit_creates_the_instruction_and_its_completion_with_encounter_physician_and_time_in_one_transaction()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F3-OK");
        var requestId = Guid.NewGuid();
        var response = await InstructCurrentAsync(f.DoctorA, reportId, f.C.P1, f.KindExplain, encounterId: f.C.E1, completeAtVisit: true, requestId: requestId, note: "架空：診察で説明");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = await FollowUpIdByRequestAsync(requestId);
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM orders.lab_followup_action
            WHERE followup_id = @f AND entry_kind = 'completion' AND method = 'explained_at_visit' AND encounter_id = @e AND recorded_by = @a AND occurred_at IS NOT NULL AND patient_id = @p
            """, ("f", id), ("e", Guid.Parse(f.C.E1)), ("a", f.V.DoctorAId), ("p", Guid.Parse(f.C.P1))));
        Assert.Equal(StateCompleted, await StateOfAsync(f.DoctorA, f.C.P1, id));
        Assert.Equal(StateCompleted, await ExpectedStateAsync(id));
        Assert.Equal(1, await LfAuditCountAsync(f.S.Tenant, "lab_followup.instructed"));
        Assert.Equal(1, await LfAuditCountAsync(f.S.Tenant, "lab_followup.completed"));
    }

    [Fact]
    [Trait("Req", "CASE-01-R4")]
    [Trait("Hazard", "HZ-578")]
    [Trait("Hazard", "HZ-570")]
    public async Task LF3_explained_at_visit_is_rejected_for_contact_kinds_without_encounter_for_another_patients_cancelled_or_past_encounter_and_writes_neither_row()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F3-NG");
        var before = await LfRowsAsync(f.S.Tenant);
        var deniedBefore = await DeniedCountAsync(f.S.Tenant);

        await AssertProblemAsync(await InstructCurrentAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone, encounterId: f.C.E1, completeAtVisit: true),
            HttpStatusCode.BadRequest, "complete-at-visit-not-allowed");
        await AssertProblemAsync(await InstructCurrentAsync(f.DoctorA, reportId, f.C.P1, f.KindExplain, completeAtVisit: true),
            HttpStatusCode.BadRequest, "encounter-required");
        // 別の患者（P1'）の受付
        await AssertProblemAsync(await InstructCurrentAsync(f.DoctorA, reportId, f.C.P1, f.KindExplain, encounterId: f.C.E2, completeAtVisit: true),
            HttpStatusCode.Conflict, "lab-result-context-mismatch");
        Assert.True(await DeniedCountAsync(f.S.Tenant) > deniedBefore);
        // 前の日の受付
        await ShiftEncounterDateAsync(f.C.E1, 1);
        await AssertProblemAsync(await InstructCurrentAsync(f.DoctorA, reportId, f.C.P1, f.KindExplain, encounterId: f.C.E1, completeAtVisit: true),
            HttpStatusCode.Conflict, "encounter-not-today");
        await ShiftEncounterDateAsync(f.C.E1, -1);
        // 取消した受付（同じ日の別の科の受付を作って取り消す）
        var other = await CreateOkAsync(f.Clerk, CreateBody(f.C.P1, f.S, f.S.Diabetes, sameDayReason: "架空の理由：同じ日の別の科"));
        AssertSuccess(await CancelAsync(f.Clerk, other, f.C.P1, "架空の理由：受付の誤り"));
        await AssertProblemAsync(await InstructCurrentAsync(f.DoctorA, reportId, f.C.P1, f.KindExplain, encounterId: other, completeAtVisit: true),
            HttpStatusCode.Conflict, "encounter-cancelled");

        // どの失敗でも、指示も完了もできていない
        Assert.Equal(before, await LfRowsAsync(f.S.Tenant));
    }

    // ---------- LF-4 ----------

    [Fact]
    [Trait("Req", "REQ-605-2")]
    [Trait("Hazard", "HZ-574")]
    public async Task LF4_each_role_sees_its_kinds_in_scope_role_instructed_shows_the_instructing_physicians_own_and_counts_match_the_lists()
    {
        var f = await LfSetupAsync();
        var r1 = await ReviewedReportAsync(f, "F4-1");
        var nurseKind = await InstructOkAsync(f.DoctorA, r1, f.C.P1, f.KindPhone);
        var clerkKind = await InstructOkAsync(f.DoctorA, r1, f.C.P1, f.KindClerk);
        var doctorKind = await InstructOkAsync(f.DoctorB, r1, f.C.P1, f.KindExplain);

        var nurse = await ListIdsAsync(f.Nurse);
        var clerk = await ListIdsAsync(f.Clerk);
        var doctor = await ListIdsAsync(f.DoctorC);
        Assert.Contains(nurseKind.ToString(), nurse);
        Assert.DoesNotContain(clerkKind.ToString(), nurse);
        Assert.DoesNotContain(doctorKind.ToString(), nurse);
        Assert.Contains(clerkKind.ToString(), clerk);
        Assert.DoesNotContain(nurseKind.ToString(), clerk);
        Assert.Equal([doctorKind.ToString()], doctor);

        // scope=instructed は指示した医師の分だけ
        var mineA = await ListIdsAsync(f.DoctorA, "instructed");
        Assert.Equal(new[] { nurseKind.ToString(), clerkKind.ToString() }.Order(StringComparer.Ordinal), mineA.Order(StringComparer.Ordinal));
        Assert.Equal([doctorKind.ToString()], await ListIdsAsync(f.DoctorB, "instructed"));
        // 一覧の件数（totalCount）と 7.3a の件数が一覧と一致する
        Assert.Equal(1, (int)(await ListOkAsync(f.Nurse))["totalCount"]!);
        var countA = await CountOkAsync(f.DoctorA);
        Assert.Equal(1, (int)countA["role"]!);
        Assert.Equal(2, (int)countA["instructed"]!);
        Assert.Equal(3, (int)countA["all"]!);
        Assert.Equal(1, (int)(await CountOkAsync(f.Nurse))["role"]!);
        Assert.Equal(1, (int)(await CountOkAsync(f.Clerk))["role"]!);
        Assert.Equal(3, Items(await ListOkAsync(f.Nurse, "all")).Length);
        // 管理栄養士は記録できるが担当にならない：scope=role に何も出ない
        Assert.Empty(await ListIdsAsync(f.Dietitian));
    }

    // ---------- LF-5 ----------

    [Fact]
    [Trait("Req", "REQ-605-3")]
    [Trait("Req", "REQ-605-4")]
    [Trait("Hazard", "HZ-571")]
    public async Task LF5_two_not_reached_attempts_leave_it_unreached_with_count_2_a_reached_attempt_returns_to_pending_without_closing_and_only_an_explicit_completion_closes()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F5-1");
        var id = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone);

        var a1 = await AttemptAsync(f.Nurse, id, f.C.P1, "not_reached", minutesAgo: 40);
        Assert.Equal(HttpStatusCode.Created, a1.StatusCode);
        var body1 = (await JsonOf(a1))!;
        Assert.Equal(StateUnreached, (string)body1["state"]!);
        Assert.Equal(1, (int)body1["attemptCount"]!);
        Assert.Equal(HttpStatusCode.Created, (await AttemptAsync(f.Clerk, id, f.C.P1, "message_left", minutesAgo: 30)).StatusCode); // 担当でない職種でも記録できる（6.3 の注）
        var row = RowOf(await ListOkAsync(f.Nurse), id)!;
        Assert.Equal(StateUnreached, (string)row["state"]!);
        Assert.Equal(2, (int)row["attemptCount"]!);
        Assert.NotNull(row["lastAttempt"]);

        // つながった試みは閉じない（pending に戻る。3.3）
        Assert.Equal(HttpStatusCode.Created, (await AttemptAsync(f.Nurse, id, f.C.P1, "reached", minutesAgo: 20)).StatusCode);
        Assert.Equal(StatePending, await StateOfAsync(f.Nurse, f.C.P1, id));
        Assert.Contains(id.ToString(), await ListIdsAsync(f.Nurse));

        // 完了で completed、include=open から消え、include=closed に出る
        var done = await CompleteAsync(f.Nurse, id, f.C.P1, minutesAgo: 10);
        Assert.Equal(HttpStatusCode.Created, done.StatusCode);
        Assert.Equal(StateCompleted, (string)(await JsonOf(done))!["state"]!);
        Assert.DoesNotContain(id.ToString(), await ListIdsAsync(f.Nurse));
        Assert.Contains(id.ToString(), await ListIdsAsync(f.Nurse, include: "closed"));
        Assert.Equal(StateCompleted, await ExpectedStateAsync(id));

        // 記録した職員・日時・方法・結果が全件残る
        Assert.Equal(4, await CountAsync("SELECT count(*) FROM orders.lab_followup_action WHERE followup_id = @f AND recorded_by IS NOT NULL AND recorded_at IS NOT NULL AND occurred_at IS NOT NULL AND method = 'phone'", ("f", id)));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_followup_action WHERE followup_id = @f AND result = 'message_left' AND recorded_by = @c", ("f", id), ("c", f.S.ClerkStaffId)));
        // 閉じた指示への試み・完了は 409 lab-followup-completed
        await AssertProblemAsync(await AttemptAsync(f.Nurse, id, f.C.P1, "reached", minutesAgo: 1), HttpStatusCode.Conflict, "lab-followup-completed");
        await AssertProblemAsync(await CompleteAsync(f.Nurse, id, f.C.P1, minutesAgo: 1), HttpStatusCode.Conflict, "lab-followup-completed");
    }

    [Fact]
    [Trait("Req", "REQ-605-3")]
    public async Task LF5_attempt_and_completion_bodies_are_validated_future_times_too_early_times_and_other_without_note_are_400()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F5-V");
        var id = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone);
        var before = await LfRowsAsync(f.S.Tenant);
        Assert.Equal(HttpStatusCode.BadRequest, (await ActionAsync(f.Nurse, id, f.C.P1, "attempt", DateTimeOffset.UtcNow.AddHours(2), "phone", "reached")).StatusCode);
        await AssertProblemAsync(await ActionAsync(f.Nurse, id, f.C.P1, "attempt", DateTimeOffset.UtcNow.AddDays(-3), "phone", "reached"), HttpStatusCode.BadRequest, "occurred-before-instruction");
        Assert.Equal(HttpStatusCode.BadRequest, (await ActionAsync(f.Nurse, id, f.C.P1, "attempt", MinutesAgo(5), "other", "reached")).StatusCode); // other にメモなし
        Assert.Equal(HttpStatusCode.BadRequest, (await ActionAsync(f.Nurse, id, f.C.P1, "attempt", MinutesAgo(5), "phone", null)).StatusCode); // 結果なし
        Assert.Equal(HttpStatusCode.BadRequest, (await ActionAsync(f.Nurse, id, f.C.P1, "attempt", MinutesAgo(5), "explained_at_visit", "reached")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ActionAsync(f.Nurse, id, f.C.P1, "completion", MinutesAgo(5), null)).StatusCode); // 方法なし
        Assert.Equal(HttpStatusCode.BadRequest, (await ActionAsync(f.Nurse, id, f.C.P1, "unknown", MinutesAgo(5), "phone", "reached")).StatusCode);
        Assert.Equal(before, await LfRowsAsync(f.S.Tenant));
    }

    // ---------- LF-6 ----------

    [Fact]
    [Trait("Req", "REQ-605-3")]
    [Trait("Hazard", "HZ-571")]
    [Trait("Hazard", "HZ-577")]
    public async Task LF6_retracting_a_completion_reopens_it_retracted_attempts_leave_the_count_and_retracting_a_retraction_is_422_and_twice_is_409()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F6-1");
        var id = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone);
        var a1 = await RecordOkAsync(q => AttemptAsync(f.Nurse, id, f.C.P1, "not_reached", 30, q));
        await RecordOkAsync(q => AttemptAsync(f.Nurse, id, f.C.P1, "not_reached", 20, q));
        var done = await RecordOkAsync(q => CompleteAsync(f.Nurse, id, f.C.P1, minutesAgo: 10, requestId: q));
        Assert.DoesNotContain(id.ToString(), await ListIdsAsync(f.Nurse));

        // 完了の誤記の印：開いた状態（最後の試みが不通なので unreached）に戻り、一覧に再び出る
        var retractDone = await RetractAsync(f.Nurse, id, f.C.P1, done);
        Assert.Equal(HttpStatusCode.Created, retractDone.StatusCode);
        Assert.Equal(StateUnreached, (string)(await JsonOf(retractDone))!["state"]!);
        Assert.Contains(id.ToString(), await ListIdsAsync(f.Nurse));
        Assert.Equal(StateUnreached, await ExpectedStateAsync(id));

        // 試みの誤記の印は attemptCount から外れる
        var retractA1 = await RecordOkAsync(q => RetractAsync(f.Nurse, id, f.C.P1, a1, requestId: q));
        Assert.Equal(1, (int)RowOf(await ListOkAsync(f.Nurse), id)!["attemptCount"]!);
        // 誤記の印の誤記は 422 not-an-action、同じ行への二度目は 409 already-retracted、別の指示の行は 404、理由なしは 400
        await AssertProblemAsync(await RetractAsync(f.Nurse, id, f.C.P1, retractA1), HttpStatusCode.UnprocessableEntity, "not-an-action");
        await AssertProblemAsync(await RetractAsync(f.Nurse, id, f.C.P1, a1), HttpStatusCode.Conflict, "already-retracted");
        Assert.Equal(HttpStatusCode.NotFound, (await RetractAsync(f.Nurse, id, f.C.P1, Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ActionAsync(f.Nurse, id, f.C.P1, "retraction", retractsActionId: a1)).StatusCode);
        // 誤記の印の行は after_unlink = false（取消がない）
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM orders.lab_followup_action WHERE followup_id = @f AND entry_kind = 'retraction' AND after_unlink = false", ("f", id)));
    }

    [Fact]
    [Trait("Req", "REQ-605-1")]
    [Trait("Hazard", "HZ-577")]
    public async Task LF6_a_physician_withdraws_an_open_instruction_with_a_reason_it_leaves_the_lists_and_closed_or_withdrawn_instructions_cannot_be_withdrawn_or_recorded()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F6-W");
        var open = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone);
        var closed = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindGuide);
        await RecordOkAsync(q => CompleteAsync(f.Nurse, closed, f.C.P1, requestId: q));

        // 看護師は取り下げられない（7.0：lab_result.confirm）。理由なしは 400
        Assert.Equal(HttpStatusCode.Forbidden, (await WithdrawAsync(f.Nurse, open, f.C.P1)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await WithdrawAsync(f.DoctorB, open, f.C.P1, reason: "")).StatusCode);
        // 指示した医師でない医師Bが取り下げられる【推測 6.5】
        Assert.Equal(HttpStatusCode.Created, (await WithdrawAsync(f.DoctorB, open, f.C.P1)).StatusCode);
        Assert.Equal(StateWithdrawn, await StateOfAsync(f.Nurse, f.C.P1, open));
        Assert.DoesNotContain(open.ToString(), await ListIdsAsync(f.Nurse));
        Assert.Contains(open.ToString(), await ListIdsAsync(f.Nurse, include: "closed"));

        await AssertProblemAsync(await WithdrawAsync(f.DoctorA, open, f.C.P1), HttpStatusCode.Conflict, "lab-followup-withdrawn");
        await AssertProblemAsync(await WithdrawAsync(f.DoctorA, closed, f.C.P1), HttpStatusCode.Conflict, "lab-followup-completed");
        await AssertProblemAsync(await AttemptAsync(f.Nurse, open, f.C.P1, "reached"), HttpStatusCode.Conflict, "lab-followup-withdrawn");
        await AssertProblemAsync(await CompleteAsync(f.Nurse, open, f.C.P1), HttpStatusCode.Conflict, "lab-followup-withdrawn");
        // 取り下げた後は同じ種類を指示し直せる（6.5：直すときは取り下げてから指示し直す）
        await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone);
    }

    [Fact]
    [Trait("Req", "CASE-01-R4")]
    public async Task LF6_explained_at_visit_completions_and_their_retractions_need_a_physician_other_completions_can_be_recorded_by_nurse_or_clerk()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F6-P");
        var id = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindExplain);
        // 看護師は受診時に説明の完了を記録できない
        Assert.Equal(HttpStatusCode.Forbidden, (await CompleteAsync(f.Nurse, id, f.C.P1, "explained_at_visit", encounterId: f.C.E1)).StatusCode);
        // 受診時に説明の完了は受付が要る（400）。医師なら記録できる
        Assert.Equal(HttpStatusCode.BadRequest, (await CompleteAsync(f.DoctorA, id, f.C.P1, "explained_at_visit")).StatusCode);
        var done = await RecordOkAsync(q => CompleteAsync(f.DoctorC, id, f.C.P1, "explained_at_visit", encounterId: f.C.E1, requestId: q));
        // その誤記の印も医師だけ（6.5）
        Assert.Equal(HttpStatusCode.Forbidden, (await RetractAsync(f.Nurse, id, f.C.P1, done)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await RetractAsync(f.DoctorA, id, f.C.P1, done)).StatusCode);
        Assert.Equal(StatePending, await StateOfAsync(f.DoctorA, f.C.P1, id));
        // 受診時に説明の指示でも、ほかの方法の完了は看護師・医事職員が記録できる
        Assert.Equal(HttpStatusCode.Created, (await CompleteAsync(f.Clerk, id, f.C.P1, "phone")).StatusCode);
    }

    // ---------- LF-12 ----------

    [Fact]
    [Trait("Req", "REQ-605-1")]
    [Trait("Hazard", "HZ-571")]
    public async Task LF12_resending_each_write_with_the_same_request_id_is_200_with_one_row_and_reusing_it_for_other_content_is_409_without_writing()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F12-1");
        var other = await ReviewedReportAsync(f, "F12-2");

        // 指示
        var q1 = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Created, (await InstructCurrentAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone, "架空のメモ", requestId: q1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await InstructCurrentAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone, "架空のメモ", requestId: q1)).StatusCode);
        var id = await FollowUpIdByRequestAsync(q1);
        var reused = await InstructCurrentAsync(f.DoctorA, other, f.C.P1, f.KindPhone, "架空のメモ", requestId: q1);
        await AssertProblemAsync(reused, HttpStatusCode.Conflict, "request-id-reused");
        Assert.DoesNotContain(id.ToString(), await RawAsync(reused)); // 前の中身を返さない
        await AssertProblemAsync(await InstructCurrentAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone, "別のメモ", requestId: q1), HttpStatusCode.Conflict, "request-id-reused");
        await AssertProblemAsync(await InstructCurrentAsync(f.DoctorA, reportId, f.C.P1, f.KindGuide, "架空のメモ", requestId: q1), HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal(1, (await LfRowsAsync(f.S.Tenant)).FollowUps);

        // 記録（同時の二重送信を含む）
        var q2 = Guid.NewGuid();
        var at = MinutesAgo(10);
        var both = await Task.WhenAll(
            ActionAsync(f.Nurse, id, f.C.P1, "attempt", at, "phone", "not_reached", requestId: q2),
            ActionAsync(f.Nurse, id, f.C.P1, "attempt", at, "phone", "not_reached", requestId: q2));
        Assert.Equal(new[] { HttpStatusCode.Created, HttpStatusCode.OK }.Order(), both.Select(r => r.StatusCode).Order());
        Assert.Equal(1, (await LfRowsAsync(f.S.Tenant)).Actions);
        await AssertProblemAsync(await ActionAsync(f.Nurse, id, f.C.P1, "attempt", at, "phone", "reached", requestId: q2), HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal(1, (await LfRowsAsync(f.S.Tenant)).Actions);

        // 完了の二重押し：行は1つ
        var q3 = Guid.NewGuid();
        var at3 = MinutesAgo(5);
        Assert.Equal(HttpStatusCode.Created, (await ActionAsync(f.Nurse, id, f.C.P1, "completion", at3, "phone", requestId: q3)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ActionAsync(f.Nurse, id, f.C.P1, "completion", at3, "phone", requestId: q3)).StatusCode);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_followup_action WHERE followup_id = @f AND entry_kind = 'completion'", ("f", id)));

        // 取り下げ
        var id2 = await InstructOkAsync(f.DoctorA, other, f.C.P1, f.KindPhone);
        var q4 = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Created, (await WithdrawAsync(f.DoctorA, id2, f.C.P1, requestId: q4)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await WithdrawAsync(f.DoctorA, id2, f.C.P1, requestId: q4)).StatusCode);
        await AssertProblemAsync(await WithdrawAsync(f.DoctorA, id2, f.C.P1, reason: "別の理由", requestId: q4), HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal(1, (await LfRowsAsync(f.S.Tenant)).Withdrawals);
    }

    [Fact]
    [Trait("Req", "REQ-602-5")]
    public async Task LF12_resending_a_write_after_the_link_was_unlinked_is_still_200_because_the_request_id_is_checked_before_the_state()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F12-U");
        var q = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Created, (await InstructCurrentAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone, requestId: q)).StatusCode);
        var id = await FollowUpIdByRequestAsync(q);
        var qa = Guid.NewGuid();
        var at = MinutesAgo(10);
        Assert.Equal(HttpStatusCode.Created, (await ActionAsync(f.Nurse, id, f.C.P1, "attempt", at, "phone", "reached", requestId: qa)).StatusCode);
        var link = await LiveLinkNoAsync(reportId);
        var review = await LatestReviewIdAsync(reportId);
        var ids = await CurrentResultIdsAsync(reportId);
        await UnlinkLiveAsync(f, reportId, f.C.P1);

        Assert.Equal(HttpStatusCode.OK, (await InstructAsync(f.DoctorA, reportId, f.C.P1, link, review, ids, f.KindPhone, requestId: q)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ActionAsync(f.Nurse, id, f.C.P1, "attempt", at, "phone", "reached", requestId: qa)).StatusCode);
        // 新しい requestId の試みは 409 lab-followup-stopped（取消の後は足せない）
        await AssertProblemAsync(await AttemptAsync(f.Nurse, id, f.C.P1, "reached"), HttpStatusCode.Conflict, "lab-followup-stopped");
        Assert.Equal(1, (await LfRowsAsync(f.S.Tenant)).FollowUps);
        Assert.Equal(1, (await LfRowsAsync(f.S.Tenant)).Actions);
    }

    // ---------- LF-14 ----------

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task LF14_admins_register_kinds_but_cannot_instruct_record_or_read_follow_ups_and_kind_registration_needs_settings_permission()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F14-1");
        var id = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone);

        var created = await f.Admin.PostAsync("/api/admin/lab-followup-kinds", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["code"] = "letter",
            ["name"] = "手紙で連絡",
            ["handling"] = "contact",
            ["assigneeRole"] = "clerk",
            ["active"] = true,
            ["displayOrder"] = 6,
        });
        AssertSuccess(created);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_followup_kind WHERE tenant_id = @t AND code = 'letter' AND assignee_role = 'clerk'", ("t", f.S.Tenant.Id)));
        Assert.Equal(1, await LfAuditCountAsync(f.S.Tenant, "lab_followup_kind.created"));
        // explain_at_visit の扱いは医師の担当だけ（5.1 の CHECK を境界で）
        Assert.Equal(HttpStatusCode.BadRequest, (await f.Admin.PostAsync("/api/admin/lab-followup-kinds", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["code"] = "explain_nurse", ["name"] = "説明（看護師）", ["handling"] = "explain_at_visit",
            ["assigneeRole"] = "nurse", ["active"] = true, ["displayOrder"] = 7,
        })).StatusCode);
        // 医師・看護師は種類を登録できない
        foreach (var b in new[] { f.DoctorA, f.Nurse })
            Assert.Equal(HttpStatusCode.Forbidden, (await b.PostAsync("/api/admin/lab-followup-kinds", new JsonObject
            {
                ["requestId"] = Guid.NewGuid().ToString(), ["code"] = "x_kind", ["name"] = "架空", ["handling"] = "contact", ["assigneeRole"] = "nurse", ["active"] = true, ["displayOrder"] = 8,
            })).StatusCode);

        // 管理者は診療の操作も読みもできない
        Assert.Equal(HttpStatusCode.Forbidden, (await InstructCurrentAsync(f.Admin, reportId, f.C.P1, f.KindGuide)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await AttemptAsync(f.Admin, id, f.C.P1, "reached")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ListRawAsync(f.Admin)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await FollowUpDetailRawAsync(f.Admin, f.C.P1, id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PatientFollowUpsRawAsync(f.Admin, f.C.P1)).StatusCode);
        // 管理栄養士は記録できる（REQ-701 の「結果への対応の記録」の行）が、指示はできない
        Assert.Equal(HttpStatusCode.Created, (await AttemptAsync(f.Dietitian, id, f.C.P1, "not_reached")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await WithdrawAsync(f.Dietitian, id, f.C.P1)).StatusCode);
    }

    // ---------- LF-16 ----------

    [Fact]
    [Trait("Req", "REQ-605-2")]
    [Trait("Hazard", "HZ-574")]
    public async Task LF16_renaming_or_deactivating_a_kind_keeps_existing_instructions_in_the_same_assignee_list()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F16-1");
        var id = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone);

        var renamed = await f.Admin.SendAsync(HttpMethod.Put, $"/api/admin/lab-followup-kinds/{f.KindPhone}", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["name"] = "電話（名前を変えた）", ["active"] = false, ["displayOrder"] = 2,
            ["expected"] = new JsonObject { ["name"] = "電話で連絡", ["active"] = true, ["displayOrder"] = 2 },
        });
        AssertSuccess(renamed);
        // 外した種類は選べない（400）。出ている指示はそのまま看護師の一覧に残る
        await AssertProblemAsync(await InstructCurrentAsync(f.DoctorB, reportId, f.C.P1, f.KindPhone), HttpStatusCode.BadRequest, "followup-kind-invalid");
        Assert.Contains(id.ToString(), await ListIdsAsync(f.Nurse));
        Assert.DoesNotContain(id.ToString(), await ListIdsAsync(f.Clerk));
        // 符号・扱い・担当の職種は変えられない（API は名前・active・並びだけを受ける。知らない項目は 400）
        Assert.Equal(HttpStatusCode.BadRequest, (await f.Admin.SendAsync(HttpMethod.Put, $"/api/admin/lab-followup-kinds/{f.KindPhone}", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["name"] = "電話", ["active"] = true, ["displayOrder"] = 2, ["assigneeRole"] = "clerk",
            ["expected"] = new JsonObject { ["name"] = "電話（名前を変えた）", ["active"] = false, ["displayOrder"] = 2 },
        })).StatusCode);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_followup_kind WHERE id = @k AND assignee_role = 'nurse' AND code = 'phone' AND handling = 'contact'", ("k", f.KindPhone)));
    }

    // ---------- #1670 ----------

    [Fact]
    [Trait("Req", "REQ-605-1")]
    public async Task Issue1670_without_seeded_kinds_a_kind_registered_with_the_screen_body_can_be_chosen_and_instructed_by_a_physician()
    {
        var v = await LvSetupAsync(); // 種類を1件も入れない（種まきなしで開業した医療機関）
        var reportId = await LinkedReportAsync(v, "Z1670-1", 1);
        await ReviewCurrentOkAsync(v.DoctorB, reportId, v.C.P1);
        var before = JsonNode.Parse(await (await v.Admin.GetAsync("/api/admin/lab-followup-kinds")).Content.ReadAsStringAsync(Ct))!;
        Assert.Empty(before["items"]!.AsArray());

        var created = await v.Admin.PostAsync("/api/admin/lab-followup-kinds", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["code"] = "k_" + Guid.NewGuid().ToString("N")[..30], ["name"] = "受診時に説明",
            ["handling"] = "explain_at_visit", ["assigneeRole"] = "physician", ["active"] = true, ["displayOrder"] = 10,
        });
        AssertSuccess(created);

        var choices = JsonNode.Parse(await (await v.DoctorA.GetAsync("/api/lab-followup-kinds")).Content.ReadAsStringAsync(Ct))!;
        var kind = Assert.Single(choices["items"]!.AsArray())!;
        Assert.Equal("受診時に説明", (string?)kind["name"]);
        await InstructOkAsync(v.DoctorA, reportId, v.C.P1, Guid.Parse((string)kind["kindId"]!));
    }

    [Theory]
    [Trait("Req", "REQ-605-2")]
    [InlineData("別の名前", true, 2)]
    [InlineData("電話で連絡", false, 2)]
    [InlineData("電話で連絡", true, 3)]
    public async Task Issue1670_updating_a_kind_changed_after_it_was_read_is_refused_and_changes_nothing(string seenName, bool seenActive, int seenOrder)
    {
        var f = await LfSetupAsync();
        var refused = await f.Admin.SendAsync(HttpMethod.Put, $"/api/admin/lab-followup-kinds/{f.KindPhone}", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["name"] = "後から送った名前", ["active"] = false, ["displayOrder"] = 8,
            ["expected"] = new JsonObject { ["name"] = seenName, ["active"] = seenActive, ["displayOrder"] = seenOrder },
        });

        await AssertProblemAsync(refused, HttpStatusCode.Conflict, "lab-followup-kind-changed");
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_followup_kind WHERE id = @k AND name = '電話で連絡' AND active AND display_order = 2", ("k", f.KindPhone)));
        Assert.Equal(0, await LfAuditCountAsync(f.S.Tenant, "lab_followup_kind.updated"));
    }

    [Fact]
    [Trait("Req", "REQ-605-2")]
    public async Task Issue1670_updating_a_kind_without_the_values_seen_before_is_refused_and_physicians_cannot_update()
    {
        var f = await LfSetupAsync();
        static JsonObject Body(JsonNode? expected) => new()
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["name"] = "後から送った名前", ["active"] = true, ["displayOrder"] = 2, ["expected"] = expected,
        };
        var url = $"/api/admin/lab-followup-kinds/{f.KindPhone}";

        foreach (var expected in new JsonNode?[] { null, new JsonObject { ["name"] = "電話で連絡", ["active"] = true }, JsonValue.Create("電話で連絡") })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await f.Admin.SendAsync(HttpMethod.Put, url, Body(expected))).StatusCode);
        }

        var seen = new JsonObject { ["name"] = "電話で連絡", ["active"] = true, ["displayOrder"] = 2 };
        Assert.Equal(HttpStatusCode.Forbidden, (await f.DoctorA.SendAsync(HttpMethod.Put, url, Body(seen))).StatusCode);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_followup_kind WHERE id = @k AND name = '電話で連絡'", ("k", f.KindPhone)));
    }

    // ---------- LF-18 ----------

    [Fact]
    [Trait("Req", "REQ-704")]
    public async Task LF18_each_write_leaves_its_audit_action_and_the_audit_rows_hold_no_memo_reason_note_or_method_text()
    {
        var f = await LfSetupAsync();
        var reportId = await ReviewedReportAsync(f, "F18-1");
        const string Memo = "架空メモ甲乙丙";
        const string Note = "架空記録丁戊己";
        const string Reason = "架空理由庚辛壬";
        var id = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindPhone, Memo);
        var attempt = await RecordOkAsync(q => ActionAsync(f.Nurse, id, f.C.P1, "attempt", MinutesAgo(10), "other", "other", Note, requestId: q));
        await RecordOkAsync(q => RetractAsync(f.Nurse, id, f.C.P1, attempt, Reason, q));
        await RecordOkAsync(q => CompleteAsync(f.Nurse, id, f.C.P1, requestId: q));
        var id2 = await InstructOkAsync(f.DoctorA, reportId, f.C.P1, f.KindGuide, Memo);
        Assert.Equal(HttpStatusCode.Created, (await WithdrawAsync(f.DoctorA, id2, f.C.P1, Reason)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ListRawAsync(f.Nurse)).StatusCode);

        foreach (var action in new[] { "lab_followup.instructed", "lab_followup.action_recorded", "lab_followup.action_retracted", "lab_followup.completed", "lab_followup.withdrawn", "lab_followups.viewed" })
            Assert.True(await LfAuditCountAsync(f.S.Tenant, action) >= 1, $"{action} がない");
        Assert.Equal(2, await LfAuditCountAsync(f.S.Tenant, "lab_followup.instructed"));
        var auditText = await ValueColumnsTextAsync("audit.audit_entry", "x.tenant_id = @t", ("t", f.S.Tenant.Id));
        foreach (var secret in new[] { Memo, Note, Reason })
            Assert.DoesNotContain(secret, auditText);
    }
}
