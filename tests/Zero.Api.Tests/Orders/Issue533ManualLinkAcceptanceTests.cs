using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 検査結果の手での結び付け・取消と、共通の【患者の照合】、冪等キー、権限、医療機関の分離、同時（#533、リスクA）。実装より先に qa が書いた。
/// 設計メモ 10.1 の LR-6〜LR-9・LR-11・LR-12・LR-18。受入条件：違いがあれば理由がないと結び付けられない／別の患者・別の患者の指示を名乗ると 409／
/// 取り消すと一覧に戻り、結び付け直しは新しい番号／指示なしの結果は確認する医師が要る／requestId の使い回しで別の操作を済んだと思わせない。
/// </summary>
public sealed class Issue533ManualLinkAcceptanceTests : Issue533LabResultTestBase
{
    /// <summary>未照合の報告を1件作って reportId を返す（指示の識別子の既定は空）。</summary>
    private async Task<string> UnmatchedReportAsync(LrCtx c, string accession, string orderRef = "", string patientNumber = "", int person = 1, string sex = "M",
        string kana = "カクウ　タロウ", string? birth = null)
    {
        await ImportOkAsync(c.S.Clerk, File([R(accession, orderRef, patientNumber, c.Today, person: person, sex: sex, kana: kana, birth: birth)]));
        return await ReportIdAsync(c, accession);
    }

    // ---------- LR-6 ----------

    [Fact]
    [Trait("Req", "REQ-602-2")]
    [Trait("Req", "REQ-602-3")]
    [Trait("Hazard", "HZ-001")]
    public async Task LR6_a_difference_in_kana_birth_date_or_sex_needs_a_reason_and_the_reason_actor_time_version_and_identity_differ_are_recorded()
    {
        var c = await LrSetupAsync();
        var cases = new (string Accession, string Sex, string Kana, string? Birth)[]
        {
            ("K-KANA", "M", "ホカノ　ヒト", null),
            ("K-BIRTH", "M", "カクウ　タロウ", "1979-01-01"),
            ("K-SEX", "F", "カクウ　タロウ", null),
        };
        var version = await DemographicsVersionOfAsync(c.S.Clerk, c.P1);
        foreach (var (accession, sex, kana, birth) in cases)
        {
            var reportId = await UnmatchedReportAsync(c, accession, sex: sex, kana: kana, birth: birth);
            var linksBefore = (await RowsAsync(c.S.Tenant)).Links;
            await AssertProblemOrBadRequestAsync(await LinkAsync(c.S.Clerk, reportId, c.P1, version, 1, null, c.S.PhysicianStaff.StaffId), "link-reason-required");
            Assert.Equal(linksBefore, (await RowsAsync(c.S.Tenant)).Links);
            AssertSuccess(await LinkAsync(c.S.Clerk, reportId, c.P1, version, 1, null, c.S.PhysicianStaff.StaffId, reason: "表記の揺れと確かめた"));
            Assert.Equal(1, await CountAsync("""
                SELECT count(*) FROM orders.lab_result_link WHERE tenant_id = @t AND report_id = @r AND method = 'manual' AND identity_differ
                  AND reason = '表記の揺れと確かめた' AND linked_by = @by AND linked_at IS NOT NULL AND demographics_version >= 1
                """, ("t", c.S.Tenant.Id), ("r", Guid.Parse(reportId)), ("by", c.S.ClerkStaffId)));
        }
    }

    [Fact]
    [Trait("Req", "REQ-602-2")]
    [Trait("Hazard", "HZ-001")]
    public async Task LR6_only_the_patient_number_differs_or_only_the_order_ref_differs_or_the_number_is_malformed_still_counts_as_a_difference_that_needs_a_reason()
    {
        var c = await LrSetupAsync();
        // P2 の番号を書いた報告を、同じ読み・同じ生年月日・同じ性別の P1 に結び付ける（P1 と同じ値を書き、番号だけが P1' のもの）
        var numberOnly = await UnmatchedReportAsync(c, "K-NO", "", c.N2, person: 1);
        AssertBadRequest(await LinkOrderAsync(c, numberOnly, c.P1, c.O1), "link-reason-required");
        AssertSuccess(await LinkOrderAsync(c, numberOnly, c.P1, c.O1, reason: "番号の転記ミスと電話で確認した"));
        Assert.True(await IdentityDifferOfAsync(numberOnly));

        // 番号は P1 と同じで、指示の識別子だけが違う（ZERO にない指示の識別子）
        var orderOnly = await UnmatchedReportAsync(c, "K-ORD", Guid.NewGuid().ToString(), c.N1);
        AssertBadRequest(await LinkOrderAsync(c, orderOnly, c.P1, c.O1), "link-reason-required");
        AssertBadRequest(await LinkNoOrderAsync(c, orderOnly, c.P1), "link-reason-required"); // 指示なしを選んでも、ファイルの指示の識別子が空でなければ違い
        AssertSuccess(await LinkOrderAsync(c, orderOnly, c.P1, c.O1, reason: "依頼書の指示番号の書き間違い"));
        Assert.True(await IdentityDifferOfAsync(orderOnly));

        // 書式の誤った患者番号は比べられない＝違い
        var malformed = await UnmatchedReportAsync(c, "K-BAD", "", "ZZZ-0");
        AssertBadRequest(await LinkOrderAsync(c, malformed, c.P1, c.O1), "link-reason-required");
        AssertSuccess(await LinkOrderAsync(c, malformed, c.P1, c.O1, reason: "番号の桁が欠けていた"));

        // 理由が空白だけ（全角を含む）は理由として数えない
        var blank = await UnmatchedReportAsync(c, "K-BLANK", "", c.N2, person: 1);
        AssertBadRequest(await LinkOrderAsync(c, blank, c.P1, c.O1, reason: " 　 "), "link-reason-required");
    }

    [Fact]
    [Trait("Req", "REQ-602-2")]
    public async Task LR6_when_file_number_and_order_ref_are_empty_and_the_other_fields_match_no_reason_is_needed_and_the_preview_names_the_selected_patient()
    {
        var c = await LrSetupAsync();
        var reportId = await UnmatchedReportAsync(c, "K-SAME");
        var preview = await c.S.Clerk.GetAsync($"{Reports}/{reportId}/link-preview?patientId={c.P1}");
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var json = (await JsonOf(preview))!;
        Assert.Equal(c.P1, (string)json["patientId"]!); // 応答の先頭の patientId（画面が選んだ患者と照らす）
        Assert.Contains(c.N1, json.ToJsonString());
        AssertSuccess(await LinkNoOrderAsync(c, reportId, c.P1));
        Assert.False(await IdentityDifferOfAsync(reportId));
        Assert.True(await CountAuditAsync(c.S.Tenant, "patient.viewed", c.P1) >= 1); // 並べを開いたら閲覧の記録
    }

    [Fact]
    [Trait("Req", "REQ-602-3")]
    public async Task LR6_when_the_patient_demographics_were_corrected_after_the_preview_the_link_is_409_patient_demographics_changed_and_nothing_is_written()
    {
        var c = await LrSetupAsync();
        var reportId = await UnmatchedReportAsync(c, "K-STALE");
        var opened = await OpenAsync(c.S.Clerk, c.P1);
        var stale = (string)opened["demographicsVersion"]!["versionId"]!;
        Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(c.S.Clerk, c.P1, opened, phone: "000-0000-9999", reason: "電話番号の訂正")).StatusCode); // 患者の訂正は新しい版を作るので 201（Issue87PatientsRecordsTests と同じ）
        var before = await RowsAsync(c.S.Tenant);
        await AssertProblemAsync(await LinkAsync(c.S.Clerk, reportId, c.P1, stale, 1, null, c.S.PhysicianStaff.StaffId), HttpStatusCode.Conflict, "patient-demographics-changed");
        Assert.Equal(before, await RowsAsync(c.S.Tenant));
        // 別の患者の版の行の ID を渡しても同じ（その患者の版でなければ通らない）
        var otherVersion = await DemographicsVersionOfAsync(c.S.Clerk, c.P2);
        var wrong = await LinkAsync(c.S.Clerk, reportId, c.P1, otherVersion, 1, null, c.S.PhysicianStaff.StaffId);
        Assert.True(wrong.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest or HttpStatusCode.NotFound);
        Assert.Equal(before, await RowsAsync(c.S.Tenant));
    }

    // ---------- LR-7 ----------

    [Fact]
    [Trait("Req", "REQ-602-2")]
    [Trait("Hazard", "HZ-001")]
    public async Task LR7_choosing_another_patients_order_is_409_context_mismatch_with_a_denied_audit_and_nothing_is_written_and_the_same_goes_for_unlinking_as_another_patient()
    {
        var c = await LrSetupAsync();
        var reportId = await UnmatchedReportAsync(c, "X-CTX", "", c.N1);
        var before = await RowsAsync(c.S.Tenant);
        var denied = await DeniedCountAsync(c.S.Tenant);
        var version = await DemographicsVersionOfAsync(c.S.Clerk, c.P1);
        await AssertProblemAsync(await LinkAsync(c.S.Clerk, reportId, c.P1, version, 1, c.O2), HttpStatusCode.Conflict, "lab-result-context-mismatch"); // 患者 P1 に P2 の指示
        Assert.Equal(before, await RowsAsync(c.S.Tenant));
        Assert.True(await DeniedCountAsync(c.S.Tenant) > denied, "拒否の記録がない");
        // 結び付けた後に、別の患者を名乗って取り消す
        AssertSuccess(await LinkOrderAsync(c, reportId, c.P1, c.O1));
        var deniedAfter = await DeniedCountAsync(c.S.Tenant);
        await AssertProblemAsync(await UnlinkAsync(c.S.Clerk, reportId, 1, c.P2), HttpStatusCode.Conflict, "lab-result-context-mismatch");
        Assert.Equal(1, await LiveLinksAsync(c.S.Tenant, reportId));
        Assert.Equal(0, (await RowsAsync(c.S.Tenant)).Unlinks);
        Assert.True(await DeniedCountAsync(c.S.Tenant) > deniedAfter);
        // 取消した指示・下書きの指示にも結び付けない
        var (draft, _) = await CreateLabOkAsync(c.S.Physician, c.E2, c.P2);
        var another = await UnmatchedReportAsync(c, "X-DRAFT", "", c.N2, person: 2);
        var p2version = await DemographicsVersionOfAsync(c.S.Clerk, c.P2);
        await AssertProblemAsync(await LinkAsync(c.S.Clerk, another, c.P2, p2version, 1, draft), HttpStatusCode.Conflict, "lab-order-not-current");
        var (cancelled, cancelledVersion) = await FinalizedLabAsync(c.S, c.M, c.P2, c.E2);
        Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(c.S.Physician, cancelled, c.P2, c.E2, cancelledVersion)).StatusCode);
        await AssertProblemAsync(await LinkAsync(c.S.Clerk, another, c.P2, p2version, 1, cancelled), HttpStatusCode.Conflict, "lab-order-not-current");
        Assert.Equal(0, await LiveLinksAsync(c.S.Tenant, another));
    }

    // ---------- LR-8 ----------

    [Fact]
    [Trait("Req", "REQ-602-4")]
    [Trait("Req", "REQ-602-5")]
    [Trait("Req", "REQ-602-6")]
    public async Task LR8_unlinking_returns_the_report_to_the_unmatched_list_and_the_order_to_Ordered_and_relinking_to_another_patient_gets_a_new_link_number_and_both_patients_are_audited_on_read()
    {
        var c = await LrSetupAsync();
        await ImportOkAsync(c.S.Clerk, File([R("W-1", c.O1, c.N1, c.Today)]));
        var reportId = await ReportIdAsync(c, "W-1");
        Assert.Equal("ResultAvailable", await ProgressOfAsync(c.S.Physician, c.E1, c.O1), ignoreCase: true);
        Assert.Equal(0, (int)(await UnmatchedAsync(c.S.Clerk))["totalCount"]!);

        // 取消には患者と理由が要る。理由なしは 400
        Assert.Equal(HttpStatusCode.BadRequest, (await UnlinkAsync(c.S.Clerk, reportId, 1, c.P1, reason: "")).StatusCode);
        Assert.Equal(1, await LiveLinksAsync(c.S.Tenant, reportId));
        AssertSuccess(await UnlinkAsync(c.S.Clerk, reportId, 1, c.P1));
        Assert.Equal(0, await LiveLinksAsync(c.S.Tenant, reportId));
        Assert.Equal(1, (int)(await UnmatchedAsync(c.S.Clerk))["totalCount"]!); // 「結び付けの取消」として一覧に戻る
        Assert.Equal("Ordered", await ProgressOfAsync(c.S.Physician, c.E1, c.O1), ignoreCase: true);
        Assert.Equal(1, await AuditCountAsync(c.S.Tenant, "lab_report.unlinked"));
        // 既に取り消した結び付けをもう一度取り消す（別の requestId）は 409
        await AssertProblemAsync(await UnlinkAsync(c.S.Clerk, reportId, 1, c.P1), HttpStatusCode.Conflict, "already-unlinked");
        Assert.Equal(1, (await RowsAsync(c.S.Tenant)).Unlinks);

        // 別の患者 P1' に結び付け直す：新しい番号 2。古い番号 1 を期待すると 409、生きている結び付けがある間の重ねは 409
        var version2 = await DemographicsVersionOfAsync(c.S.Clerk, c.P2);
        await AssertProblemAsync(await LinkAsync(c.S.Clerk, reportId, c.P2, version2, 1, null, c.S.PhysicianStaff.StaffId, "確認した"), HttpStatusCode.Conflict, "lab-report-link-conflict");
        AssertSuccess(await LinkAsync(c.S.Clerk, reportId, c.P2, version2, 2, null, c.S.PhysicianStaff.StaffId, "検査会社に確認して P1' の結果と分かった"));
        Assert.Equal(c.P2, (string)(await ScalarAdminAsync("SELECT patient_id::text FROM orders.lab_result_link WHERE tenant_id = @t AND report_id = @r AND link_no = 2", ("t", c.S.Tenant.Id), ("r", Guid.Parse(reportId))))!);
        await AssertProblemAsync(await LinkAsync(c.S.Clerk, reportId, c.P1, await DemographicsVersionOfAsync(c.S.Clerk, c.P1), 3, null, c.S.PhysicianStaff.StaffId, "重ねて"), HttpStatusCode.Conflict, "lab-report-already-linked");
        Assert.Equal(1, await LiveLinksAsync(c.S.Tenant, reportId));
        Assert.Equal("Ordered", await ProgressOfAsync(c.S.Physician, c.E1, c.O1), ignoreCase: true); // 前の患者の指示に結果は戻らない

        // 報告の詳細を読むと、履歴に出る患者（前の患者を含む）ごとに閲覧の記録が残る
        var p1Views = await CountAuditAsync(c.S.Tenant, "patient.viewed", c.P1);
        var p2Views = await CountAuditAsync(c.S.Tenant, "patient.viewed", c.P2);
        var detail = await c.S.Clerk.GetAsync($"{Reports}/{reportId}");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        Assert.Equal(c.P2, (string)(await JsonOf(detail))!["patientId"]!);
        Assert.True(await CountAuditAsync(c.S.Tenant, "patient.viewed", c.P1) > p1Views);
        Assert.True(await CountAuditAsync(c.S.Tenant, "patient.viewed", c.P2) > p2Views);
    }

    // ---------- LR-9 ----------

    [Fact]
    [Trait("Req", "REQ-602-7")]
    public async Task LR9_a_result_without_an_order_needs_an_active_physician_as_reviewer_and_a_reviewer_must_not_be_sent_with_an_order()
    {
        var c = await LrSetupAsync();
        var reportId = await UnmatchedReportAsync(c, "V-1");
        var version = await DemographicsVersionOfAsync(c.S.Clerk, c.P1);
        AssertBadRequest(await LinkAsync(c.S.Clerk, reportId, c.P1, version, 1, null, null), "reviewer-required");
        AssertBadRequest(await LinkAsync(c.S.Clerk, reportId, c.P1, version, 1, null, c.S.ClerkStaffId), "reviewer-not-physician");
        var (nurse, nurseStaff) = await StaffOfAsync(c.S.Tenant, Role.Nurse);
        AssertBadRequest(await LinkAsync(c.S.Clerk, reportId, c.P1, version, 1, null, nurseStaff.StaffId), "reviewer-not-physician");
        AssertBadRequest(await LinkAsync(c.S.Clerk, reportId, c.P1, version, 1, null, Guid.NewGuid()), "reviewer-not-physician");
        Assert.Equal(HttpStatusCode.BadRequest, (await LinkAsync(c.S.Clerk, reportId, c.P1, version, 1, c.O1, c.S.PhysicianStaff.StaffId)).StatusCode); // 指示があるのに確認する医師を送ったら 400（符号は設計メモにない）
        Assert.Equal(0, await LiveLinksAsync(c.S.Tenant));
        AssertSuccess(await LinkAsync(nurse, reportId, c.P1, version, 1, null, c.S.PhysicianStaff.StaffId)); // 看護師も同じ操作ができる
        Assert.Equal(1, await LiveLinksAsync(c.S.Tenant, reportId));
    }

    // ---------- LR-11 同時 ----------

    [Fact]
    [Trait("Req", "REQ-601-6")]
    public async Task LR11_the_same_file_imported_at_the_same_time_makes_one_set_of_rows_and_two_staff_linking_the_same_report_at_the_same_time_only_one_wins()
    {
        var c = await LrSetupAsync();
        var file = File([R("P-1", c.O1, c.N1, c.Today), R("P-2", "", c.N2, c.Today, person: 2)]);
        var (nurse, _) = await StaffOfAsync(c.S.Tenant, Role.Nurse);
        var results = await Task.WhenAll(new[] { c.S.Clerk, nurse, c.S.Clerk, nurse }.Select(b => ImportAsync(b, file)));
        Assert.All(results, r => Assert.True(r.Status is HttpStatusCode.Created or HttpStatusCode.OK, $"{(int)r.Status}"));
        Assert.Equal(1, results.Count(r => r.Status == HttpStatusCode.Created));
        var rows = await RowsAsync(c.S.Tenant);
        Assert.Equal(1, rows.Imports);
        Assert.Equal(2, rows.Reports);
        Assert.Equal(2, rows.Results);
        Assert.Equal(1, rows.Links);

        var reportId = await ReportIdAsync(c, "P-2");
        var v2 = await DemographicsVersionOfAsync(c.S.Clerk, c.P2);
        var v1 = await DemographicsVersionOfAsync(c.S.Clerk, c.P1);
        var attempts = await Task.WhenAll(
            LinkAsync(c.S.Clerk, reportId, c.P2, v2, 1, null, c.S.PhysicianStaff.StaffId),
            LinkAsync(nurse, reportId, c.P1, v1, 1, null, c.S.PhysicianStaff.StaffId, "同時に別の患者へ"));
        Assert.Equal(1, attempts.Count(a => a.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created));
        Assert.Contains(attempts, a => a.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(1, await LiveLinksAsync(c.S.Tenant, reportId));
    }

    [Fact]
    [Trait("Req", "REQ-602-2")]
    public async Task LR11_cancelling_an_order_and_linking_a_report_to_it_at_the_same_time_never_leaves_a_live_result_on_a_cancelled_order()
    {
        var c = await LrSetupAsync();
        for (var i = 0; i < 3; i++)
        {
            var (order, version) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1);
            var reportId = await UnmatchedReportAsync(c, $"RACE-{i}", "", c.N1);
            var cancel = CancelLabAsync(c.S.Physician, order, c.P1, c.E1, version);
            var link = LinkOrderAsync(c, reportId, c.P1, order);
            await Task.WhenAll(cancel, link);
            var cancelled = (await cancel).StatusCode == HttpStatusCode.OK;
            var linked = (await link).StatusCode is HttpStatusCode.OK or HttpStatusCode.Created;
            Assert.False(cancelled && linked, "取消と結び付けの両方が成功した");
            Assert.Equal(0, await CountAsync("""
                SELECT count(*) FROM orders.lab_result_link l JOIN orders.lab_order_cancellation x ON x.tenant_id = l.tenant_id AND x.lab_order_id = l.lab_order_id
                WHERE l.tenant_id = @t AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)
                """, ("t", c.S.Tenant.Id)));
        }
    }

    // ---------- LR-12 ----------

    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Req", "REQ-703")]
    public async Task LR12_dietitian_gets_403_for_import_list_and_link_and_another_clinics_staff_cannot_see_reports_lists_or_import_rows()
    {
        var c = await LrSetupAsync();
        await ImportOkAsync(c.S.Clerk, File([R("Q-1", "", c.N1, c.Today)]));
        var reportId = await ReportIdAsync(c, "Q-1");
        var (dietitian, _) = await StaffOfAsync(c.S.Tenant, Role.Dietitian);
        var rows = await RowsAsync(c.S.Tenant);
        Assert.Equal(HttpStatusCode.Forbidden, (await ImportRawAsync(dietitian, File([R("Q-2", "", c.N1, c.Today)]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await dietitian.GetAsync($"{Reports}/unmatched")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await dietitian.GetAsync(Imports)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await dietitian.GetAsync($"{Reports}/{reportId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await LinkAsync(dietitian, reportId, c.P1, await DemographicsVersionOfAsync(c.S.Clerk, c.P1), 1, null, c.S.PhysicianStaff.StaffId)).StatusCode);
        Assert.Equal(rows, await RowsAsync(c.S.Tenant));
        Assert.True(await DeniedCountAsync(c.S.Tenant) >= 5);

        // 別の医療機関
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        await SeedSourceAsync(other.Tenant, SourceCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Clerk.GetAsync($"{Reports}/{reportId}")).StatusCode);
        Assert.Equal(0, (int)(await UnmatchedAsync(other.Clerk))["totalCount"]!);
        Assert.Empty((await JsonOf(await other.Clerk.GetAsync(Imports)))!["items"]!.AsArray());
        var otherPatient = await RegisterOkAsync(other.Clerk, Person(1));
        var crossLink = await LinkAsync(other.Clerk, reportId, otherPatient.Id, await DemographicsVersionOfAsync(other.Clerk, otherPatient.Id), 1, null, other.PhysicianStaff.StaffId);
        Assert.Equal(HttpStatusCode.NotFound, crossLink.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await UnlinkAsync(other.Clerk, reportId, 1, otherPatient.Id)).StatusCode);
        // 同じ検査会社の符号・受付番号でも、別の医療機関では別の報告として入る
        Assert.Equal(HttpStatusCode.Created, (await ImportAsync(other.Clerk, File([R("Q-1", "", otherPatient.Number, c.Today)]))).Status);
        Assert.Equal(1, (await RowsAsync(other.Tenant)).Reports);
        Assert.Equal(rows.Reports, (await RowsAsync(c.S.Tenant)).Reports);
    }

    // ---------- LR-18 冪等キー ----------

    [Fact]
    [Trait("Req", "REQ-602-2")]
    public async Task LR18a_reusing_a_request_id_for_another_report_patient_or_order_is_409_request_id_reused_and_a_same_body_resend_is_200_with_one_link()
    {
        var c = await LrSetupAsync();
        var x = await UnmatchedReportAsync(c, "RX", "", c.N1);
        var y = await UnmatchedReportAsync(c, "RY", "", c.N2, person: 2);
        var r = Guid.NewGuid();
        var v1 = await DemographicsVersionOfAsync(c.S.Clerk, c.P1);
        var v2 = await DemographicsVersionOfAsync(c.S.Clerk, c.P2);
        AssertSuccess(await LinkAsync(c.S.Clerk, x, c.P1, v1, 1, c.O1, null, null, r));

        var other = await LinkAsync(c.S.Clerk, y, c.P2, v2, 1, c.O2, null, null, r); // 別の報告・別の患者・別の指示に同じ r
        await AssertProblemAsync(other, HttpStatusCode.Conflict, "request-id-reused");
        var body = await other.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(x, body, StringComparison.Ordinal);
        Assert.DoesNotContain(c.P1, body, StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM orders.lab_result_link WHERE tenant_id = @t AND report_id = @r", ("t", c.S.Tenant.Id), ("r", Guid.Parse(y))));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_report r WHERE r.tenant_id = @t AND r.id = @r AND r.initial_outcome = 'unmatched'", ("t", c.S.Tenant.Id), ("r", Guid.Parse(y))));
        Assert.Contains(((await UnmatchedAsync(c.S.Clerk))["items"]!.AsArray()), i => (string)i!["reportId"]! == y);

        // 同じ報告 X に、患者だけ・指示だけを変えて同じ r
        await AssertProblemAsync(await LinkAsync(c.S.Clerk, x, c.P2, v2, 1, c.O1, null, null, r), HttpStatusCode.Conflict, "request-id-reused");
        await AssertProblemAsync(await LinkAsync(c.S.Clerk, x, c.P1, v1, 1, null, c.S.PhysicianStaff.StaffId, null, r), HttpStatusCode.Conflict, "request-id-reused");
        // 同じ本文の送り直しは 200 で結び付けは1つ（二度押しを同時に送っても同じ）
        var resend = await LinkAsync(c.S.Clerk, x, c.P1, v1, 1, c.O1, null, null, r);
        Assert.Equal(HttpStatusCode.OK, resend.StatusCode);
        var parallel = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => LinkAsync(c.S.Clerk, x, c.P1, v1, 1, c.O1, null, null, r)));
        Assert.All(parallel, p => Assert.Equal(HttpStatusCode.OK, p.StatusCode));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_result_link WHERE tenant_id = @t AND report_id = @r", ("t", c.S.Tenant.Id), ("r", Guid.Parse(x))));
    }

    [Fact]
    [Trait("Req", "REQ-602-4")]
    public async Task LR18b_reusing_a_request_id_when_unlinking_another_report_or_patient_is_409_and_the_link_stays_alive_and_a_same_body_resend_is_200_with_one_unlink()
    {
        var c = await LrSetupAsync();
        await ImportOkAsync(c.S.Clerk, File([R("UX", c.O1, c.N1, c.Today), R("UY", c.O2, c.N2, c.Today, person: 2)]));
        var x = await ReportIdAsync(c, "UX");
        var y = await ReportIdAsync(c, "UY");
        var r = Guid.NewGuid();
        AssertSuccess(await UnlinkAsync(c.S.Clerk, x, 1, c.P1, requestId: r));
        await AssertProblemAsync(await UnlinkAsync(c.S.Clerk, y, 1, c.P2, requestId: r), HttpStatusCode.Conflict, "request-id-reused"); // 別の報告・別の患者
        await AssertProblemAsync(await UnlinkAsync(c.S.Clerk, x, 1, c.P2, requestId: r), HttpStatusCode.Conflict, "request-id-reused"); // 同じ報告・別の患者
        Assert.Equal(1, await LiveLinksAsync(c.S.Tenant, y)); // y の結び付けは生きたまま
        Assert.Equal(1, (await RowsAsync(c.S.Tenant)).Unlinks);
        var resend = await UnlinkAsync(c.S.Clerk, x, 1, c.P1, requestId: r);
        Assert.Equal(HttpStatusCode.OK, resend.StatusCode);
        Assert.Equal(1, (await RowsAsync(c.S.Tenant)).Unlinks);
    }

    [Fact]
    [Trait("Req", "REQ-601-6")]
    public async Task LR18c_reusing_a_request_id_for_another_file_is_409_even_if_the_other_file_was_already_imported_by_someone_else_and_the_same_file_resend_is_200()
    {
        var c = await LrSetupAsync();
        var f = File([R("IF", c.O1, c.N1, c.Today)]);
        var g = File([R("IG", c.O2, c.N2, c.Today, person: 2)], batch: "B-0002");
        var (nurse, _) = await StaffOfAsync(c.S.Tenant, Role.Nurse);
        var r = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Created, (await ImportAsync(c.S.Clerk, f, r)).Status);
        var rows = await RowsAsync(c.S.Tenant);
        var reused = await ImportAsync(c.S.Clerk, g, r);
        Assert.Equal(HttpStatusCode.Conflict, reused.Status);
        Assert.Equal(ProblemOf("request-id-reused"), (string?)reused.Body?["type"]);
        Assert.Equal(rows, await RowsAsync(c.S.Tenant));
        // G をほかの職員が先に取り込んでいても、同じ職員の r の使い回しは 200 でなく 409
        Assert.Equal(HttpStatusCode.Created, (await ImportAsync(nurse, g)).Status);
        var after = await RowsAsync(c.S.Tenant);
        Assert.Equal(HttpStatusCode.Conflict, (await ImportAsync(c.S.Clerk, g, r)).Status);
        Assert.Equal(after, await RowsAsync(c.S.Tenant));
        // 同じ r・同じ F の送り直しは 200 alreadyImported
        var resend = await ImportAsync(c.S.Clerk, f, r);
        Assert.Equal(HttpStatusCode.OK, resend.Status);
        Assert.True((bool)resend.Body!["alreadyImported"]!);
        Assert.Equal(after, await RowsAsync(c.S.Tenant));
    }

    // ---------- 検査会社の登録（7.8・REQ-601 の1） ----------

    [Fact]
    [Trait("Req", "REQ-601-1")]
    public async Task source_admin_registers_a_source_and_only_an_admin_can_and_an_inactive_source_refuses_imports()
    {
        var c = await LrSetupAsync();
        var (admin, _) = await StaffOfAsync(c.S.Tenant, Role.Admin);
        var create = await admin.PostAsync("/api/admin/lab-result-sources", new JsonObject { ["code"] = "LABY", ["name"] = "架空検査所", ["format"] = "zero-fictional-v1", ["active"] = true });
        Assert.True(create.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"{(int)create.StatusCode}");
        Assert.Equal(HttpStatusCode.Forbidden, (await c.S.Clerk.PostAsync("/api/admin/lab-result-sources", new JsonObject { ["code"] = "LABZ", ["name"] = "x", ["format"] = "zero-fictional-v1", ["active"] = true })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync("/api/admin/lab-result-sources", new JsonObject { ["code"] = "lab", ["name"] = "x", ["format"] = "zero-fictional-v1", ["active"] = true })).StatusCode); // 符号の書式
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync("/api/admin/lab-result-sources", new JsonObject { ["code"] = "LABW", ["name"] = "x", ["format"] = "hl7", ["active"] = true })).StatusCode); // 知らない形式
        // 表は FORCE ROW LEVEL SECURITY なので、所有者の接続でも医療機関を設定しないと行が見えない
        await ExecOwnerAsync(c.S.Tenant.Id, "UPDATE orders.lab_result_source SET active = false WHERE code = 'LABY'", expectRows: 1);
        var good = R("SRC-1", "", "", c.Today);
        var inactive = await ImportAsync(c.S.Clerk, File([good], source: "LABY"));
        Assert.Equal("source-inactive", CodeOf(inactive));
        Assert.Equal(0, (await RowsAsync(c.S.Tenant)).Reports);
    }

    // ---------- 補助 ----------

    private async Task<bool> IdentityDifferOfAsync(string reportId) =>
        (bool)(await ScalarAdminAsync("SELECT identity_differ FROM orders.lab_result_link WHERE report_id = @r ORDER BY link_no DESC LIMIT 1", ("r", Guid.Parse(reportId))))!;

    private static void AssertBadRequest(HttpResponseMessage response, string code) => AssertProblemOrBadRequestAsync(response, code).GetAwaiter().GetResult();

    private static async Task AssertProblemOrBadRequestAsync(HttpResponseMessage response, string code)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ProblemOf(code), await ProblemTypeAsync(response));
    }

    private async Task ExecOwnerAsync(Guid tenantId, string sql, int expectRows)
    {
        await using var connection = new Npgsql.NpgsqlConnection(Root.Database.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        await using (var set = new Npgsql.NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, false)", connection))
        {
            set.Parameters.AddWithValue("t", tenantId.ToString());
            await set.ExecuteNonQueryAsync(Ct);
        }

        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        Assert.Equal(expectRows, await command.ExecuteNonQueryAsync(Ct)); // 0行なら検査会社が外れていない（確かめが空振りしない）
    }
}
