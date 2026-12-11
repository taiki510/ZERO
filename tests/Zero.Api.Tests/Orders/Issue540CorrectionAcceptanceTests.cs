using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 処方の訂正（#540、リスクA。REQ-405 の1）の受入試験。実装より先に qa が書いた。
/// 設計は docs/specs/prescriptions.md 15.6.0〜15.6.2・15.6.4・15.7・15.12、ADR-0041。危険事象：HZ-101（別のタブ・別の患者の画面）、HZ-103（確定した版の書き換え）、
/// HZ-111（訂正の後の会計）、HZ-113（訂正済みを今の処方として読む）。
/// </summary>
public sealed class Issue540CorrectionAcceptanceTests : Issue540Base
{
    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-103")]
    public async Task C1_a_finalized_prescription_is_corrected_with_a_reason_version_2_becomes_current_and_version_1_stays_unchanged_in_the_version_list()
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync("1.5");
        var before = await VersionFingerprintAsync(v1);

        var v2 = await CorrectOkAsync(s, m, rx, p, e, v1, "3", "架空の理由：量を取り違えた");

        Assert.Equal(before, await VersionFingerprintAsync(v1)); // 訂正の前の内容は書き換わらない
        var versions = (await VersionsOkAsync(s.Physician, rx));
        Assert.Equal(p, (string)versions["patientId"]!);
        Assert.Equal(e, (string)versions["encounterId"]!);
        var list = versions["versions"]!.AsArray();
        Assert.Equal([1, 2], list.Select(v => (int)v!["versionNumber"]!).ToArray());
        Assert.Equal([v1, v2], list.Select(v => (string)v!["versionId"]!).ToArray());
        Assert.Equal("架空の理由：量を取り違えた", (string)list[1]!["correctionReason"]!);
        Assert.Equal(1.5m, Dec(list[0]!["lines"]![0]!["dose"]!["amount"]));
        Assert.Equal(3m, Dec(list[1]!["lines"]![0]!["dose"]!["amount"]));
        Assert.Null(versions["cancellation"]);

        // 受付の一覧の今の確定版は版2だけ（版1は今の処方として出ない）
        var current = (await ListRxOkAsync(s.Physician, e))["finalized"]!.AsArray().Single()!;
        Assert.Equal(rx, (string)current["prescriptionId"]!);
        Assert.Equal(v2, (string)current["versionId"]!);
        Assert.Equal(3m, Dec(current["lines"]![0]!["dose"]!["amount"]));
        Assert.Equal(2, await CountRxVersionsAsync(s.Tenant));
        Assert.Equal(1, await CountPrescriptionsAsync(s.Tenant));
    }

    [Theory]
    [Trait("Req", "REQ-405-1")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("　　")] // 全角の空白だけ
    public async Task C2_finalizing_a_correction_without_a_usable_reason_is_400_and_no_version_is_added(string? reason)
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        var c = await StartAndSaveCorrectionAsync(s, m, rx, p, e, v1, "3", reason);

        var response = await FinalizeRxAsync(s.Physician, rx, p, e, c.Revision);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var type = await ProblemTypeAsync(response);
        Assert.Contains(type, new[] { ProblemOf("correction-reason-required"), ProblemOf("correction-reason-too-long") });
        Assert.Equal(1, await CountRxVersionsAsync(s.Tenant));
        Assert.Equal(v1, (string)(await ListRxOkAsync(s.Physician, e))["finalized"]![0]!["versionId"]!);
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    public async Task C2_a_reason_over_500_characters_is_400_correction_reason_too_long_when_saving_and_no_version_is_added()
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        var c = await StartCorrectionOkAsync(s.Physician, rx, p, e, v1);

        var response = await SaveRxAsync(s.Physician, rx, CorrectionSaveBody(p, e, c.Revision, new string('あ', 501), StandardLine(m, 1, "3")));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ProblemOf("correction-reason-too-long"), await ProblemTypeAsync(response));
        Assert.Equal(1, await CountRxVersionsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    public async Task C3_a_reason_on_a_version_1_draft_is_400_correction_reason_not_allowed()
    {
        var (s, m, p, e) = await OneEncounterAsync();
        var (rx, rev) = await CreateRxOkAsync(s.Physician, e, p);

        var response = await SaveRxAsync(s.Physician, rx, CorrectionSaveBody(p, e, rev, "架空の理由", StandardLine(m)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ProblemOf("correction-reason-not-allowed"), await ProblemTypeAsync(response));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    public async Task C4_sending_the_same_request_id_twice_makes_one_correction_draft_and_a_different_base_with_the_same_id_is_409()
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        var key = Guid.NewGuid();

        var first = await StartCorrectionAsync(s.Physician, rx, p, e, v1, key);
        var second = await StartCorrectionAsync(s.Physician, rx, p, e, v1, key);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal((int)(await JsonOf(first))!["revision"]!, (int)(await JsonOf(second))!["revision"]!);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.prescription_draft WHERE prescription_id = @r AND version_number = 2", ("r", Guid.Parse(rx))));

        // 同じ ID で別の版を指す（別の処方の版）：409
        var (rx2, v2) = await FinalizedRxAsync(s, m, p, e, "2");
        var reused = await StartCorrectionAsync(s.Physician, rx2, p, e, v2, key);
        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);
        Assert.Equal(ProblemOf("request-id-reused"), await ProblemTypeAsync(reused));

        // 別の要求 ID で同じ処方の訂正をもう一度始めると、生きている下書きがあるので 409（設計 15.6.1 の手順6）
        var another = await StartCorrectionAsync(s.Physician, rx, p, e, v1);
        Assert.Equal(HttpStatusCode.Conflict, another.StatusCode);
        Assert.Equal(ProblemOf("open-draft-exists"), await ProblemTypeAsync(another));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.prescription_draft WHERE prescription_id = @r AND version_number = 2", ("r", Guid.Parse(rx))));

        // 同じ最終確定の二度送りは版を1つしか作らない（最初の下書きをそのまま使う）
        var started = (int)(await JsonOf(first))!["revision"]!;
        var saved = await SaveRxAsync(s.Physician, rx, CorrectionSaveBody(p, e, started, ReasonOk, StandardLine(m, 1, "3")));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var c = new Correction(2, 1, (int)(await JsonOf(saved))!["revision"]!);
        var fin = Guid.NewGuid();
        var f1 = await FinalizeRxAsync(s.Physician, rx, p, e, c.Revision, fin);
        var f2 = await FinalizeRxAsync(s.Physician, rx, p, e, c.Revision, fin);
        Assert.Equal(HttpStatusCode.OK, f1.StatusCode);
        Assert.Equal(HttpStatusCode.OK, f2.StatusCode);
        Assert.Equal((string)(await JsonOf(f1))!["versionId"]!, (string)(await JsonOf(f2))!["versionId"]!);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.prescription_version WHERE prescription_id = @r AND version_number = 2", ("r", Guid.Parse(rx))));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-101")]
    public async Task C5_starting_a_correction_from_a_version_that_is_not_the_latest_is_409_version_not_latest_and_does_not_return_the_content()
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        var v2 = await CorrectOkAsync(s, m, rx, p, e, v1, "3");
        var drafts = await DraftRowsAsync(s.Tenant);

        var response = await StartCorrectionAsync(s.Physician, rx, p, e, v1); // 別のタブで古い版を見たまま

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ProblemOf("version-not-latest"), await ProblemTypeAsync(response));
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(DrugAName, text, StringComparison.Ordinal);
        Assert.Contains(v2, text, StringComparison.Ordinal); // 最新の版の ID だけは返す
        Assert.Equal(drafts, await DraftRowsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-101")]
    public async Task C6_a_second_correction_while_one_is_open_is_409_open_draft_exists_and_after_discarding_it_attempt_2_can_be_started()
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        var first = await StartAndSaveCorrectionAsync(s, m, rx, p, e, v1, "3");

        var second = await StartCorrectionAsync(s.Physician, rx, p, e, v1);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(ProblemOf("open-draft-exists"), await ProblemTypeAsync(second));

        // 破棄しても元の確定版は今のまま
        Assert.Equal(HttpStatusCode.OK, (await DiscardCorrectionAsync(s.Physician, rx, p, e, first)).StatusCode);
        Assert.Equal(v1, (string)(await ListRxOkAsync(s.Physician, e))["finalized"]![0]!["versionId"]!);
        // 試み1の破棄を送り直しても、新しい試みを破棄しない
        var again = await StartCorrectionOkAsync(s.Physician, rx, p, e, v1);
        Assert.Equal(2, again.VersionNumber);
        Assert.Equal(first.AttemptNumber + 1, again.AttemptNumber);
        Assert.Equal(HttpStatusCode.OK, (await DiscardCorrectionAsync(s.Physician, rx, p, e, first)).StatusCode);
        Assert.Single((await ListRxOkAsync(s.Physician, e))["myDrafts"]!.AsArray());
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-101")]
    public async Task C7_correcting_with_the_body_of_another_patient_or_encounter_is_409_context_mismatch_and_nothing_is_written_for_start_save_finalize_discard()
    {
        var (s, m, p1, e1, p2, e2) = await TwoPatientsAsync();
        var (rx1, v1) = await FinalizedRxAsync(s, m, p1, e1);
        var (_, _) = await FinalizedRxAsync(s, m, p2, e2, "2");
        var c = await StartAndSaveCorrectionAsync(s, m, rx1, p1, e1, v1, "3");
        var p1Before = await RowsOfPatientAsync(p1);
        var p2Before = await RowsOfPatientAsync(p2);
        var drafts = await DraftRowsAsync(s.Tenant);

        foreach (var (patientId, encounterId) in new[] { (p2, e1), (p1, e2), (p2, e2) })
        {
            var start = await StartCorrectionAsync(s.Physician, rx1, patientId, encounterId, v1);
            Assert.Equal(HttpStatusCode.Conflict, start.StatusCode);
            Assert.Equal(ProblemOf("prescription-context-mismatch"), await ProblemTypeAsync(start));
            Assert.DoesNotContain(DrugAName, await start.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

            var save = await SaveRxAsync(s.Physician, rx1, CorrectionSaveBody(patientId, encounterId, c.Revision, ReasonOk, StandardLine(m, 1, "9")));
            Assert.Equal(ProblemOf("prescription-context-mismatch"), await ProblemTypeAsync(save));
            var finalize = await FinalizeRxAsync(s.Physician, rx1, patientId, encounterId, c.Revision);
            Assert.Equal(ProblemOf("prescription-context-mismatch"), await ProblemTypeAsync(finalize));
            var discard = await DiscardCorrectionAsync(s.Physician, rx1, patientId, encounterId, c);
            Assert.Equal(ProblemOf("prescription-context-mismatch"), await ProblemTypeAsync(discard));
            var cancel = await CancelRxAsync(s.Physician, rx1, patientId, encounterId, v1);
            Assert.Equal(ProblemOf("prescription-context-mismatch"), await ProblemTypeAsync(cancel));
        }

        Assert.Equal(p1Before, await RowsOfPatientAsync(p1));
        Assert.Equal(p2Before, await RowsOfPatientAsync(p2));
        Assert.Equal(drafts, await DraftRowsAsync(s.Tenant));
        Assert.Equal(0, await CancellationRowsAsync(s.Tenant));
        Assert.Null(await ScalarAdminAsync("SELECT discarded_at FROM orders.prescription_draft WHERE prescription_id = @r AND version_number = 2", ("r", Guid.Parse(rx1))));
        Assert.True(await CountAuditAsync(s.Tenant, "prescription.finalized", null, "denied") >= 1
                    || await CountAsync("SELECT count(*) FROM access.authorization_denial") >= 1, "取り違えの未遂の拒否の記録がない");
        // 自分の側の画面は変わらない：P1 の今の確定版は版1のまま
        Assert.Equal(v1, (string)(await ListRxOkAsync(s.Physician, e1))["finalized"]![0]!["versionId"]!);
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Req", "REQ-701")]
    public async Task C8_a_doctor_who_is_not_the_author_and_staff_without_the_order_permission_get_403_and_nothing_is_written()
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        var (other, _) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 医師二", Role.Physician);
        var (nurse, _) = await LoginStaffAsync(s.Tenant, "test-user-24", "架空 看護師", Role.Nurse);
        var drafts = await DraftRowsAsync(s.Tenant);

        var byOther = await StartCorrectionAsync(other, rx, p, e, v1);
        Assert.Equal(HttpStatusCode.Forbidden, byOther.StatusCode);
        Assert.Equal(ProblemOf("not-prescription-author"), await ProblemTypeAsync(byOther));
        Assert.DoesNotContain(DrugAName, await byOther.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await CancelRxAsync(other, rx, p, e, v1)).StatusCode);
        foreach (var browser in new[] { nurse, s.Clerk })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await StartCorrectionAsync(browser, rx, p, e, v1)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await CancelRxAsync(browser, rx, p, e, v1)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await VersionsAsync(browser, rx)).StatusCode);
        }

        Assert.Equal(drafts, await DraftRowsAsync(s.Tenant));
        Assert.Equal(0, await CancellationRowsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-011")]
    public async Task C9_a_prescription_of_another_clinic_cannot_be_corrected_cancelled_or_listed_and_looks_like_it_does_not_exist()
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        var s2 = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        await SeedMastersAsync(s2.Tenant);

        Assert.Equal(HttpStatusCode.NotFound, (await StartCorrectionAsync(s2.Physician, rx, p, e, v1)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CancelRxAsync(s2.Physician, rx, p, e, v1)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await VersionsAsync(s2.Physician, rx)).StatusCode);
        Assert.Equal(0, await CancellationRowsAsync(s.Tenant));
        Assert.Equal(1, await CountRxVersionsAsync(s.Tenant));
    }

    [Theory]
    [Trait("Req", "REQ-405-1")]
    [InlineData("examination_finished")]
    [InlineData("in_examination")]
    public async Task C10_a_prescription_can_be_corrected_after_the_record_is_finalized_and_the_correction_does_not_block_a_later_record_finalization_or_change_the_state(string state)
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        if (state == "examination_finished") await FinishExaminationAsync(s, p, e);
        else Assert.Equal(HttpStatusCode.OK, (await StartAsync(s.Physician, e, p)).StatusCode);

        var c = await StartAndSaveCorrectionAsync(s, m, rx, p, e, v1, "3");
        Assert.Equal(state, await StatusOfAsync(s.Clerk, e)); // 訂正の下書きは受付の状態を変えない

        var fin = await FinalizeRxAsync(s.Physician, rx, p, e, c.Revision);
        Assert.Equal(HttpStatusCode.OK, fin.StatusCode);
        Assert.Equal(state, await StatusOfAsync(s.Clerk, e));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    public async Task C11_an_open_correction_draft_does_not_block_finalizing_a_record_while_a_version_1_draft_still_does()
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        Assert.Equal(HttpStatusCode.OK, (await StartAsync(s.Physician, e, p)).StatusCode);
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, e, p);
        revision = await SaveOkAsync(s.Physician, recordId, p, e, revision, "架空の訴え", "", "", "");
        await StartAndSaveCorrectionAsync(s, m, rx, p, e, v1, "3");
        var (newRx, _) = await CreateRxOkAsync(s.Physician, e, p); // 版1の下書き

        var blocked = await FinalizeAsync(s.Physician, recordId, p, e, revision);
        Assert.Equal(ProblemOf("open-prescription-drafts"), await ProblemTypeAsync(blocked));
        Assert.Equal(HttpStatusCode.OK, (await DiscardCorrectionAsync(s.Physician, newRx, p, e, new Correction(1, 1, 1))).StatusCode);

        var finalize = await FinalizeAsync(s.Physician, recordId, p, e, revision);
        Assert.Equal(HttpStatusCode.OK, finalize.StatusCode); // 訂正の下書きが残っていても通る
        Assert.Equal("examination_finished", await StatusOfAsync(s.Clerk, e));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    public async Task C12_open_corrections_lists_only_the_authors_unclosed_correction_drafts_across_encounters_and_drops_them_after_finalize_or_discard()
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p, s, s.Diabetes));
        var (rx2, v2) = await FinalizedRxAsync(s, m, p, e2, "2");
        var (other, _) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 医師二", Role.Physician);
        var c1 = await StartAndSaveCorrectionAsync(s, m, rx, p, e, v1, "3");
        var c2 = await StartAndSaveCorrectionAsync(s, m, rx2, p, e2, v2, "4");

        var list = await OpenCorrectionsAsync(s.Physician);
        Assert.Equal(new[] { rx, rx2 }.Order().ToArray(), list.Select(i => (string)i!["prescriptionId"]!).Order().ToArray());
        Assert.All(list, i => Assert.Equal(p, (string)i!["patientId"]!));
        Assert.DoesNotContain(DrugAName, list.ToJsonString(), StringComparison.Ordinal); // 中身は返さない
        Assert.Empty(await OpenCorrectionsAsync(other)); // 別の医師の一覧には出ない

        Assert.Equal(HttpStatusCode.OK, (await FinalizeRxAsync(s.Physician, rx, p, e, c1.Revision)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await DiscardCorrectionAsync(s.Physician, rx2, p, e2, c2)).StatusCode);
        Assert.Empty(await OpenCorrectionsAsync(s.Physician));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Req", "REQ-403-6")]
    [Trait("Hazard", "HZ-113")]
    public async Task C13_copy_sources_and_the_timeline_show_only_the_current_version_mark_an_open_correction_and_still_allow_copying_it()
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync("1.5");
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p, s, s.Diabetes));
        var v2 = await CorrectOkAsync(s, m, rx, p, e, v1, "3");

        var sources = SourceItems(await SourcesOkAsync(s.Physician, e2));
        var item = sources.Single(i => (string)i!["prescriptionId"]! == rx)!;
        Assert.Equal(v2, (string)item["versionId"]!); // 訂正済みの版1は出ない
        Assert.DoesNotContain(v1, sources.ToJsonString(), StringComparison.Ordinal);
        var history = (await JsonOf(await HistoryRxAsync(s.Physician, p)))!["otherItems"]!.AsArray().Single(i => (string?)i!["prescriptionId"] == rx)!;
        Assert.Equal(v2, (string)history["versionId"]!);
        Assert.Equal(2, (int)history["versionNumber"]!);

        // 2回目の訂正を始めて置き去りにする：元の版が候補に出続け、訂正中の印が付き、写すことはできる
        await StartCorrectionOkAsync(s.Physician, rx, p, e, v2);
        item = SourceItems(await SourcesOkAsync(s.Physician, e2)).Single(i => (string)i!["prescriptionId"]! == rx)!;
        Assert.NotNull(item["correctionInProgress"]);
        Assert.NotEqual(System.Text.Json.JsonValueKind.False, item["correctionInProgress"]!.GetValueKind());
        history = (await JsonOf(await HistoryRxAsync(s.Physician, p)))!["otherItems"]!.AsArray().Single(i => (string?)i!["prescriptionId"] == rx)!;
        Assert.NotNull(history["correctionInProgress"]);
        var copied = await CreateRxAsync(s.Physician, e2, p, copyFromVersionId: v2);
        Assert.Equal(HttpStatusCode.Created, copied.StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    public async Task C14_a_correction_whose_copied_drug_is_no_longer_usable_is_marked_and_cannot_be_finalized_until_the_doctor_reselects()
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        await SeedMastersAsync(s.Tenant, "2026.12.2", DrugA); // 薬が使えなくなった版

        var started = await StartCorrectionOkAsync(s.Physician, rx, p, e, v1);
        var fin = await FinalizeRxAsync(s.Physician, rx, p, e, started.Revision);

        Assert.Equal(HttpStatusCode.Conflict, fin.StatusCode);
        Assert.Equal(ProblemOf("master-entry-unavailable"), await ProblemTypeAsync(fin));
        Assert.Equal(1, await CountRxVersionsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Req", "REQ-403-6")]
    [Trait("Hazard", "HZ-113")]
    public async Task C15_copying_version_1_after_it_was_corrected_through_the_api_is_409_copy_source_not_current_and_nothing_is_written()
    {
        // 臨床安全レビュー M1：開いたままの古い画面・前回の処方から、訂正済みの版1（誤りと分かった量）を写す。
        // Issue421 の REQ403_6 は DB に直接版2を足す形で、15.5 の新しい CHECK（supersedes_version_number）で壊れるため、API の訂正でも確かめる。
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync("1.5");
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p, s, s.Diabetes)); // 同じ患者の次の受診
        var v2 = await CorrectOkAsync(s, m, rx, p, e, v1, "3");
        var before = (await CountPrescriptionsAsync(s.Tenant), await CountRxVersionsAsync(s.Tenant), await DraftRowsAsync(s.Tenant), await CountRxContentsAsync(s.Tenant));

        var copy = await CreateRxAsync(s.Physician, e2, p, copyFromVersionId: v1);

        Assert.Equal(HttpStatusCode.Conflict, copy.StatusCode);
        Assert.Equal(ProblemOf("copy-source-not-current"), await ProblemTypeAsync(copy));
        Assert.Equal(before, (await CountPrescriptionsAsync(s.Tenant), await CountRxVersionsAsync(s.Tenant), await DraftRowsAsync(s.Tenant), await CountRxContentsAsync(s.Tenant)));
        Assert.Empty((await ListRxOkAsync(s.Physician, e2))["myDrafts"]!.AsArray());

        // 対照：今の確定版（版2）からは写せる（上の 409 が、写すこと自体の失敗ではないことを確かめる）
        Assert.Equal(HttpStatusCode.Created, (await CreateRxAsync(s.Physician, e2, p, copyFromVersionId: v2)).StatusCode);
    }
}
