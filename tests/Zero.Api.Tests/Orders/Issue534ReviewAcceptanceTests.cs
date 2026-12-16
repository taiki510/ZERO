using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 医師の確認（#534、リスクA）：確認済みで医師と日時が残り一覧から消える（REQ-604 の2・4、CASE-01-R4 の前半）／訂正で未確認に戻る（REQ-604 の6）／
/// 画面が出した後の訂正・取消・別の患者（共通の【患者の照合】）／二重送信と同時（冪等キー）／医師でない職員は確認できない。
/// 設計メモ 10.1 の LV-4・LV-5・LV-7・LV-8（API の部分）・LV-12。実装より先に qa が書いた（実装前の受入テスト）。
/// </summary>
public sealed class Issue534ReviewAcceptanceTests : Issue534LabReviewTestBase
{
    // ---------- LV-4 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-604-2")]
    [Trait("Req", "REQ-604-4")]
    [Trait("Req", "CASE-01-R4")]
    public async Task LV4_reviewing_records_the_reviewing_physician_and_time_removes_the_report_from_pending_and_does_not_change_any_value()
    {
        var v = await LvSetupAsync();
        var reportId = await LinkedReportAsync(v, "V4-1");
        Assert.Contains(reportId, await PendingReportIdsAsync(v.DoctorA));
        Assert.Equal(1, (int)(await LabResultsOkAsync(v.DoctorA, v.C.P1))["pendingCount"]!);
        Assert.Equal(Pending, (string)ReportOf(await LabResultsOkAsync(v.DoctorA, v.C.P1), reportId)!["reviewState"]!);
        var fingerprint = await ResultsFingerprintAsync(reportId);
        var audits = await AuditCountAsync(v.S.Tenant, "lab_report.reviewed");
        var current = await CurrentResultIdsAsync(reportId);

        var response = await ReviewCurrentAsync(v.DoctorA, reportId, v.C.P1);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Contains(v.DoctorAId.ToString(), await response.Content.ReadAsStringAsync(Ct)); // 201 で確認した医師が返る

        // 確認の行：結び付け・患者・報告・確認した医師・日時（DB の now()）・項目の数。確認の項目の行は今の値ごと
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM orders.lab_result_review w
            WHERE w.tenant_id = @t AND w.report_id = @r AND w.patient_id = @p AND w.link_id = @l AND w.reviewed_by = @by
              AND w.reviewed_at BETWEEN now() - interval '5 minutes' AND now() AND w.item_count = 2
            """, ("t", v.S.Tenant.Id), ("r", Guid.Parse(reportId)), ("p", Guid.Parse(v.C.P1)), ("l", await LiveLinkIdAsync(reportId)), ("by", v.DoctorAId)));
        var reviewed = (string?)await ScalarAdminAsync("""
            SELECT string_agg(i.result_id::text, ',' ORDER BY i.result_id::text) FROM orders.lab_result_review_item i
            JOIN orders.lab_result_review w ON w.tenant_id = i.tenant_id AND w.id = i.review_id WHERE w.report_id = @r
            """, ("r", Guid.Parse(reportId)));
        Assert.Equal(string.Join(',', current.Order(StringComparer.Ordinal)), reviewed);
        Assert.Equal(audits + 1, await AuditCountAsync(v.S.Tenant, "lab_report.reviewed"));

        // 一覧と件数から消え、表と報告の詳細に確認済み・確認した医師が出る。値は変わらない
        Assert.DoesNotContain(reportId, await PendingReportIdsAsync(v.DoctorA));
        Assert.DoesNotContain(reportId, await PendingReportIdsAsync(v.DoctorB, "all"));
        var table = await LabResultsOkAsync(v.DoctorA, v.C.P1);
        Assert.Equal(0, (int)table["pendingCount"]!);
        Assert.Equal(Reviewed, (string)ReportOf(table, reportId)!["reviewState"]!);
        var detail = await DetailAsync(v.Nurse, reportId);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        Assert.Contains(v.DoctorAId.ToString(), await detail.Content.ReadAsStringAsync(Ct)); // 看護師も、誰が確認したかを見られる（7.2 の確認の履歴）
        Assert.Equal(fingerprint, await ResultsFingerprintAsync(reportId));
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-604-2")]
    [Trait("Req", "REQ-701")]
    [InlineData("nurse")]
    [InlineData("dietitian")]
    [InlineData("clerk")]
    [InlineData("admin")]
    public async Task LV4_staff_without_lab_result_confirm_get_403_on_review_pending_list_count_and_acks_and_nothing_is_written(string who)
    {
        var v = await LvSetupAsync();
        var reportId = await LinkedReportAsync(v, "V4-403");
        var browser = who switch { "nurse" => v.Nurse, "dietitian" => v.Dietitian, "clerk" => v.S.Clerk, _ => v.Admin };
        var before = await ReviewRowsAsync(v.S.Tenant);
        var denied = await DeniedCountAsync(v.S.Tenant);

        Assert.Equal(HttpStatusCode.Forbidden, (await ReviewCurrentAsync(browser, reportId, v.C.P1)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PendingRawAsync(browser, "mine")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PendingRawAsync(browser, "all")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync($"{PendingApi}/count")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await UnlinkAckAsync(browser, reportId, 1, v.C.P1)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await BlockedAckAsync(browser, reportId, Guid.NewGuid().ToString(), v.C.P1)).StatusCode);

        Assert.Equal(before, await ReviewRowsAsync(v.S.Tenant));
        Assert.True(await DeniedCountAsync(v.S.Tenant) >= denied + 6, "403 の拒否の記録が口の数だけない");
        Assert.Contains(reportId, await PendingReportIdsAsync(v.DoctorA)); // 未確認のまま
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-604-2")]
    public async Task LV4_review_without_login_is_401_and_unknown_body_fields_are_400_and_nothing_is_written()
    {
        var v = await LvSetupAsync();
        var reportId = await LinkedReportAsync(v, "V4-400");
        var before = await ReviewRowsAsync(v.S.Tenant);
        var anonymous = NewBrowser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await ReviewCurrentAsync(anonymous, reportId, v.C.P1)).StatusCode);

        var body = new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = v.C.P1,
            ["linkNo"] = await LiveLinkNoAsync(reportId),
            ["resultIds"] = new JsonArray((await CurrentResultIdsAsync(reportId)).Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
            ["reviewedBy"] = v.S.PhysicianStaff.StaffId.ToString(), // 確認した医師を本文で名乗らせない（サーバーがログインの職員から決める）
        };
        Assert.Equal(HttpStatusCode.BadRequest, (await v.DoctorB.PostAsync($"{Reports}/{reportId}/reviews", body)).StatusCode);
        // 空の resultIds・ID の形でない文字も 400 か 409 で、書かない
        AssertStatusIn(await ReviewAsync(v.DoctorA, reportId, v.C.P1, await LiveLinkNoAsync(reportId), []), HttpStatusCode.BadRequest, HttpStatusCode.Conflict);
        AssertStatusIn(await ReviewAsync(v.DoctorA, reportId, v.C.P1, await LiveLinkNoAsync(reportId), ["not-a-uuid"]), HttpStatusCode.BadRequest);
        Assert.Equal(before, await ReviewRowsAsync(v.S.Tenant));
    }

    // ---------- LV-5 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-604-6")]
    [Trait("Req", "REQ-603-5")]
    public async Task LV5_a_correction_of_one_item_returns_a_reviewed_report_to_pending_corrected_for_the_ordering_and_the_previous_reviewer_and_keeps_the_previous_review()
    {
        var v = await LvSetupAsync();
        var reportId = await LinkedReportAsync(v, "V5-1");
        await ReviewCurrentOkAsync(v.DoctorB, reportId, v.C.P1); // 指示した医師（医師A）でない医師Bが確認した
        var firstReviewAt = (DateTime)(await ScalarAdminAsync("SELECT reviewed_at FROM orders.lab_result_review WHERE report_id = @r", ("r", Guid.Parse(reportId))))!;
        Assert.DoesNotContain(reportId, await PendingReportIdsAsync(v.DoctorA));

        // HbA1c だけを訂正した送り直し（報告日は同じ日＝前の報告日以後）
        var imported = await ImportOkAsync(v.S.Clerk, Batch(TwoItems(v.C, "V5-1", hba1c: "7.60")));
        Assert.Equal(1, (int)imported["correctedReportCount"]!);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_result WHERE report_id = @r AND item_code = 'HBA1C' AND version_number = 2 AND correction_id IS NOT NULL AND value_text = '7.60'", ("r", Guid.Parse(reportId))));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM orders.lab_result WHERE report_id = @r AND item_code = 'FPG' AND version_number > 1", ("r", Guid.Parse(reportId))));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_report_correction WHERE report_id = @r AND revision_no = 2", ("r", Guid.Parse(reportId))));

        // 未確認（訂正あり）に戻り、指示した医師と前に確認した医師の両方の一覧に出る
        var table = await LabResultsOkAsync(v.DoctorA, v.C.P1);
        Assert.Equal(PendingCorrected, (string)ReportOf(table, reportId)!["reviewState"]!);
        Assert.Equal("corrected", (string)ReportOf(table, reportId)!["correctionState"]!);
        Assert.Equal(1, (int)table["pendingCount"]!);
        Assert.Contains(reportId, await PendingReportIdsAsync(v.DoctorA));
        Assert.Contains(reportId, await PendingReportIdsAsync(v.DoctorB));
        // 7.1 の HbA1c の点は版2の値だけ（古い版は 7.1 に出さない。6.3）
        var hba1c = PointsOf(table).Where(p => (string)p["reportId"]! == reportId && (string)p["valueText"]! is "7.40" or "7.60").ToArray();
        Assert.Equal(["7.60"], hba1c.Select(p => (string)p["valueText"]!).ToArray());

        // 前の確認（医師B・日時・見た版1の値）は消えずに残り、7.2 の履歴に出る
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_result_review WHERE report_id = @r AND reviewed_by = @b", ("r", Guid.Parse(reportId)), ("b", v.DoctorBStaff.StaffId)));
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM orders.lab_result_review_item i JOIN orders.lab_result x ON x.tenant_id = i.tenant_id AND x.id = i.result_id
            WHERE i.report_id = @r AND x.item_code = 'HBA1C' AND x.version_number = 1
            """, ("r", Guid.Parse(reportId))));
        var detail = await (await DetailAsync(v.DoctorA, reportId)).Content.ReadAsStringAsync(Ct);
        Assert.Contains(v.DoctorBStaff.StaffId.ToString(), detail);
        Assert.Contains("7.40", detail); // 前の値は履歴にある
        Assert.Contains("7.60", detail);
        Assert.Equal(firstReviewAt, (DateTime)(await ScalarAdminAsync("SELECT min(reviewed_at) FROM orders.lab_result_review WHERE report_id = @r", ("r", Guid.Parse(reportId))))!);

        // 訂正の値を確認すると確認済みに戻り、「訂正あり」の印は残る
        await ReviewCurrentOkAsync(v.DoctorA, reportId, v.C.P1);
        var after = await LabResultsOkAsync(v.DoctorA, v.C.P1);
        Assert.Equal(Reviewed, (string)ReportOf(after, reportId)!["reviewState"]!);
        Assert.Equal("corrected", (string)ReportOf(after, reportId)!["correctionState"]!);
        Assert.DoesNotContain(reportId, await PendingReportIdsAsync(v.DoctorA));
        Assert.DoesNotContain(reportId, await PendingReportIdsAsync(v.DoctorB));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-604-6")]
    public async Task LV5_a_correction_that_only_adds_an_item_also_returns_the_report_to_pending_corrected_and_a_re_report_with_no_value_change_does_not()
    {
        var v = await LvSetupAsync();
        var reportId = await ManualLinkedReportAsync(v, "V5-ADD");
        await ReviewCurrentOkAsync(v.DoctorA, reportId, v.C.P1);
        var yesterday = Yesterday(v.C);

        // 報告日だけが違う再報告（昨日→今日）：訂正の行はできるが、確認の状態は変わらない
        await ImportOkAsync(v.S.Clerk, Batch(TwoItems(v.C, "V5-ADD", collected: yesterday, reported: v.C.Today, viaOrder: false)));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_report_correction WHERE report_id = @r AND changed_item_count = 0 AND added_item_count = 0", ("r", Guid.Parse(reportId))));
        Assert.Equal(Reviewed, (string)ReportOf(await LabResultsOkAsync(v.DoctorA, v.C.P1), reportId)!["reviewState"]!);
        Assert.DoesNotContain(reportId, await PendingReportIdsAsync(v.DoctorA));

        // 項目が足されただけの訂正：足された項目は版1で added-by-correction、報告は未確認（訂正あり）
        var rows = TwoItems(v.C, "V5-ADD", collected: yesterday, reported: v.C.Today, viaOrder: false)
            .Append(R("V5-ADD", "", "", v.C.Today, item: "TG", itemName: "中性脂肪", value: "150", unit: "mg/dL", low: "30", high: "149", collected: yesterday)).ToArray();
        await ImportOkAsync(v.S.Clerk, Batch(rows));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_result WHERE report_id = @r AND item_code = 'TG' AND version_number = 1 AND correction_id IS NOT NULL", ("r", Guid.Parse(reportId))));
        var table = await LabResultsOkAsync(v.DoctorA, v.C.P1);
        Assert.Equal(PendingCorrected, (string)ReportOf(table, reportId)!["reviewState"]!);
        Assert.Contains(PointsOf(table), p => (string)p["reportId"]! == reportId && (string)p["correctionState"]! == "added-by-correction");
        Assert.Contains(reportId, await PendingReportIdsAsync(v.DoctorA));
    }

    // ---------- LV-7 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-604-6")]
    [Trait("Hazard", "HZ-522")]
    public async Task LV7_a_review_with_the_result_ids_shown_before_a_correction_arrived_is_409_changed_since_view_and_nothing_is_written()
    {
        var v = await LvSetupAsync();
        var reportId = await LinkedReportAsync(v, "V7-1");
        var shown = await CurrentResultIdsAsync(reportId); // 画面が出した値
        var linkNo = await LiveLinkNoAsync(reportId);
        await ImportOkAsync(v.S.Clerk, Batch(TwoItems(v.C, "V7-1", fpg: "141")));
        var before = await ReviewRowsAsync(v.S.Tenant);

        await AssertProblemAsync(await ReviewAsync(v.DoctorA, reportId, v.C.P1, linkNo, shown), HttpStatusCode.Conflict, "lab-report-changed-since-view");
        Assert.Equal(before, await ReviewRowsAsync(v.S.Tenant));
        // 集合が足りない（今の値の一部だけ）・多い（ほかの報告の値を混ぜる）も同じ
        var now = await CurrentResultIdsAsync(reportId);
        await AssertProblemAsync(await ReviewAsync(v.DoctorA, reportId, v.C.P1, linkNo, now.Take(1)), HttpStatusCode.Conflict, "lab-report-changed-since-view");
        var other = await LinkedReportAsync(v, "V7-OTHER");
        await AssertProblemAsync(await ReviewAsync(v.DoctorA, reportId, v.C.P1, linkNo, now.Concat(await CurrentResultIdsAsync(other))), HttpStatusCode.Conflict, "lab-report-changed-since-view");
        Assert.Equal(before.Reviews, (await ReviewRowsAsync(v.S.Tenant)).Reviews);
        // 新しい値を出し直せば確認できる
        Assert.Equal(HttpStatusCode.Created, (await ReviewAsync(v.DoctorA, reportId, v.C.P1, linkNo, now)).StatusCode);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-604-6")]
    public async Task LV7_a_review_and_a_correction_sent_at_the_same_time_never_leave_a_reviewed_report_with_a_value_the_physician_did_not_see()
    {
        for (var round = 0; round < 6; round++)
        {
            var v = await LvSetupAsync();
            var accession = $"V7-RACE-{round}";
            var reportId = await LinkedReportAsync(v, accession);
            var shown = await CurrentResultIdsAsync(reportId);
            var linkNo = await LiveLinkNoAsync(reportId);
            var review = ReviewAsync(v.DoctorA, reportId, v.C.P1, linkNo, shown);
            var correction = ImportRawAsync(v.S.Clerk, Batch(TwoItems(v.C, accession, hba1c: "8.10")));
            await Task.WhenAll(review, correction);
            AssertStatusIn(await review, HttpStatusCode.Created, HttpStatusCode.Conflict);
            Assert.Equal(HttpStatusCode.Created, (await correction).StatusCode);

            // 確認の項目の行が指す値は、どれも確認のときに見た値（shown）だけ。今の HbA1c（版2）は確認されていない＝未確認（訂正あり）か、確認がない
            Assert.Equal(0, await CountAsync("""
                SELECT count(*) FROM orders.lab_result_review_item i JOIN orders.lab_result x ON x.tenant_id = i.tenant_id AND x.id = i.result_id
                WHERE i.report_id = @r AND x.version_number > 1
                """, ("r", Guid.Parse(reportId))));
            Assert.NotEqual(Reviewed, (string)ReportOf(await LabResultsOkAsync(v.DoctorA, v.C.P1), reportId)!["reviewState"]!);
            Assert.Contains(reportId, await PendingReportIdsAsync(v.DoctorA));
        }
    }

    // ---------- LV-8（API）・失敗の場合 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-604-2")]
    [Trait("Hazard", "HZ-007")]
    public async Task LV8_reviewing_with_another_patients_id_is_409_context_mismatch_with_a_denied_audit_and_nothing_is_written_in_both_directions()
    {
        var v = await LvSetupAsync();
        var r1 = await LinkedReportAsync(v, "V8-P1", person: 1);
        var r2 = await LinkedReportAsync(v, "V8-P2", person: 2);
        var before = await ReviewRowsAsync(v.S.Tenant);
        var denied = await DeniedCountAsync(v.S.Tenant);

        await AssertProblemAsync(await ReviewCurrentAsync(v.DoctorA, r1, v.C.P2), HttpStatusCode.Conflict, "lab-result-context-mismatch"); // P1 の報告を P1' の画面から
        await AssertProblemAsync(await ReviewCurrentAsync(v.DoctorA, r2, v.C.P1), HttpStatusCode.Conflict, "lab-result-context-mismatch"); // P1' の報告を P1 の画面から
        Assert.Equal(before, await ReviewRowsAsync(v.S.Tenant));
        Assert.True(await DeniedCountAsync(v.S.Tenant) >= denied + 2, "拒否の記録がない");
        // 知らない患者 ID も通らない
        AssertStatusIn(await ReviewCurrentAsync(v.DoctorA, r1, Guid.NewGuid().ToString()), HttpStatusCode.Conflict, HttpStatusCode.NotFound);
        Assert.Equal(before, await ReviewRowsAsync(v.S.Tenant));
        // 両方とも未確認のまま、それぞれの患者の表にだけ出る
        Assert.Contains(r1, await PendingReportIdsAsync(v.DoctorA));
        Assert.Contains(r2, await PendingReportIdsAsync(v.DoctorA));
        Assert.Null(ReportOf(await LabResultsOkAsync(v.DoctorA, v.C.P1), r2));
        Assert.Null(ReportOf(await LabResultsOkAsync(v.DoctorA, v.C.P2), r1));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-604-7")]
    [Trait("Req", "REQ-602-6")]
    public async Task LV8_reviewing_after_an_unlink_is_409_not_linked_and_with_the_old_link_no_after_relinking_is_409_link_conflict_and_nothing_is_written()
    {
        var v = await LvSetupAsync();
        var reportId = await LinkedReportAsync(v, "V8-LINK");
        var shown = await CurrentResultIdsAsync(reportId);
        AssertSuccess(await UnlinkAsync(v.S.Clerk, reportId, 1, v.C.P1));
        var before = await ReviewRowsAsync(v.S.Tenant);
        await AssertProblemAsync(await ReviewAsync(v.DoctorA, reportId, v.C.P1, 1, shown), HttpStatusCode.Conflict, "lab-report-not-linked");
        Assert.Equal(before, await ReviewRowsAsync(v.S.Tenant));

        // 同じ患者に結び付け直した後、古い画面（linkNo = 1）からの確認
        AssertSuccess(await LinkOrderAsync(v.C, reportId, v.C.P1, v.C.O1, expectedLinkNo: 2));
        await AssertProblemAsync(await ReviewAsync(v.DoctorA, reportId, v.C.P1, 1, shown), HttpStatusCode.Conflict, "lab-report-link-conflict");
        Assert.Equal(before, await ReviewRowsAsync(v.S.Tenant));

        // 別の患者に結び付け直した後の古い画面（P1・linkNo 2）からは、「別の患者」でなく「結び付けが変わった」（6.5 の4）
        AssertSuccess(await UnlinkAsync(v.S.Clerk, reportId, 2, v.C.P1));
        AssertSuccess(await LinkNoOrderAsync(v.C, reportId, v.C.P2, expectedLinkNo: 3, reason: "検査会社に確かめた"));
        await AssertProblemAsync(await ReviewAsync(v.DoctorA, reportId, v.C.P1, 2, shown), HttpStatusCode.Conflict, "lab-report-link-conflict");
        Assert.Equal(before, await ReviewRowsAsync(v.S.Tenant));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-604-1")]
    public async Task LV8_an_unknown_report_or_a_report_that_was_never_linked_cannot_be_reviewed()
    {
        var v = await LvSetupAsync();
        AssertStatusIn(await ReviewAsync(v.DoctorA, Guid.NewGuid().ToString(), v.C.P1, 1, [Guid.NewGuid().ToString()]), HttpStatusCode.NotFound);
        await ImportOkAsync(v.S.Clerk, Batch(R("V8-UNM", "", "", v.C.Today)));
        var unmatched = await ReportIdAsync(v.C, "V8-UNM");
        await AssertProblemAsync(await ReviewAsync(v.DoctorA, unmatched, v.C.P1, 1, await CurrentResultIdsAsync(unmatched)), HttpStatusCode.Conflict, "lab-report-not-linked");
        Assert.Equal(0, (await ReviewRowsAsync(v.S.Tenant)).Reviews);
    }

    // ---------- LV-12 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-604-2")]
    public async Task LV12_resending_the_same_request_id_returns_200_with_one_review_and_reusing_it_for_another_report_patient_or_result_set_is_409_request_id_reused()
    {
        var v = await LvSetupAsync();
        var reportId = await LinkedReportAsync(v, "V12-1");
        var other = await LinkedReportAsync(v, "V12-2");
        var requestId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Created, (await ReviewCurrentAsync(v.DoctorA, reportId, v.C.P1, requestId)).StatusCode);
        var resend = await ReviewCurrentAsync(v.DoctorA, reportId, v.C.P1, requestId);
        Assert.Equal(HttpStatusCode.OK, resend.StatusCode);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_result_review WHERE report_id = @r", ("r", Guid.Parse(reportId))));
        var before = await ReviewRowsAsync(v.S.Tenant);

        await AssertProblemAsync(await ReviewCurrentAsync(v.DoctorA, other, v.C.P1, requestId), HttpStatusCode.Conflict, "request-id-reused");
        await AssertProblemAsync(await ReviewCurrentAsync(v.DoctorA, reportId, v.C.P2, requestId), HttpStatusCode.Conflict, "request-id-reused");
        await AssertProblemAsync(await ReviewAsync(v.DoctorA, reportId, v.C.P1, await LiveLinkNoAsync(reportId), (await CurrentResultIdsAsync(reportId)).Take(1), requestId),
            HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal(before, await ReviewRowsAsync(v.S.Tenant));
        Assert.Contains(other, await PendingReportIdsAsync(v.DoctorA)); // 別の報告を「済んだ」と思わせない

        // 別の requestId での二度押しは 409 already-reviewed（何も書かない）
        await AssertProblemAsync(await ReviewCurrentAsync(v.DoctorA, reportId, v.C.P1), HttpStatusCode.Conflict, "already-reviewed");
        // 同じ requestId でも、別の医師なら別の冪等キー（UNIQUE (tenant_id, reviewed_by, request_id)）で、確認済みなので already-reviewed
        await AssertProblemAsync(await ReviewCurrentAsync(v.DoctorB, reportId, v.C.P1, requestId), HttpStatusCode.Conflict, "already-reviewed");
        Assert.Equal(before, await ReviewRowsAsync(v.S.Tenant));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-604-2")]
    public async Task LV12_double_submission_at_the_same_time_and_two_physicians_at_the_same_time_leave_exactly_one_review()
    {
        var v = await LvSetupAsync();
        var a = await LinkedReportAsync(v, "V12-SAME");
        var requestId = Guid.NewGuid();
        var link = await LiveLinkNoAsync(a);
        var ids = await CurrentResultIdsAsync(a);
        var twice = await Task.WhenAll(ReviewAsync(v.DoctorA, a, v.C.P1, link, ids, requestId), ReviewAsync(v.DoctorA, a, v.C.P1, link, ids, requestId));
        Assert.Single(twice, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Single(twice, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_result_review WHERE report_id = @r", ("r", Guid.Parse(a))));

        var b = await LinkedReportAsync(v, "V12-TWO");
        var bLink = await LiveLinkNoAsync(b);
        var bIds = await CurrentResultIdsAsync(b);
        var both = await Task.WhenAll(ReviewAsync(v.DoctorA, b, v.C.P1, bLink, bIds), ReviewAsync(v.DoctorB, b, v.C.P1, bLink, bIds));
        Assert.Single(both, r => r.StatusCode == HttpStatusCode.Created);
        var loser = both.Single(r => r.StatusCode != HttpStatusCode.Created);
        await AssertProblemAsync(loser, HttpStatusCode.Conflict, "already-reviewed");
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_result_review WHERE report_id = @r", ("r", Guid.Parse(b))));
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM orders.lab_result_review_item i JOIN orders.lab_result_review w ON w.tenant_id = i.tenant_id AND w.id = i.review_id WHERE w.report_id = @r", ("r", Guid.Parse(b))));
    }
}
