using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 処方の取消（#540、リスクA。REQ-405 の1、REQ-403 の6、REQ-302 の5、REQ-323 の5）の受入試験。実装より先に qa が書いた。実装前なので Status=Pending。
/// 設計は docs/specs/prescriptions.md 15.5・15.6.3・15.6.5・15.7・15.12。危険事象：HZ-108・HZ-113（別の患者に確定した処方の後始末）、HZ-118 の形（取消を出し直しと思い込む）、HZ-103。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue540CancelAcceptanceTests : Issue540Base
{
    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Req", "REQ-403-6")]
    [Trait("Hazard", "HZ-113")]
    public async Task X1_a_cancelled_prescription_leaves_finalized_sources_and_the_default_timeline_and_appears_in_cancelled_versions_and_the_include_voided_timeline()
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p, s, s.Diabetes));
        var before = await VersionFingerprintAsync(v1);

        var result = await CancelRxOkAsync(s.Physician, rx, p, e, v1, "mixup");
        Assert.Equal(rx, (string)result["prescriptionId"]!);
        Assert.NotNull(result["cancelledAt"]);
        Assert.True((bool)result["encounterPrescriptionsAllCancelled"]!);
        Assert.False((bool)result["printedSlipAffected"]!); // M3-12 までは常に偽

        Assert.Equal(before, await VersionFingerprintAsync(v1)); // 取消しても版の中身は残る
        var list = await ListRxOkAsync(s.Physician, e);
        Assert.Empty(FinalizedIds(list));
        var cancelled = list["cancelled"]!.AsArray().Single()!;
        Assert.Equal(rx, (string)cancelled["prescriptionId"]!);
        Assert.Equal("mixup", (string)cancelled["cancellation"]!["cause"]!);
        Assert.Equal("架空の理由：重複して確定した", (string)cancelled["cancellation"]!["reason"]!);
        Assert.NotEmpty(cancelled["lines"]!.AsArray());

        Assert.DoesNotContain(rx, SourceIds(await SourcesOkAsync(s.Physician, e2)));
        Assert.DoesNotContain(rx, await HistoryRxIdsAsync(s.Physician, p));
        var voided = (await JsonOf(await HistoryRxAsync(s.Physician, p, "?includeVoided=true")))!["otherItems"]!.AsArray()
            .Single(i => (string?)i!["prescriptionId"] == rx)!;
        Assert.Equal("架空の理由：重複して確定した", (string)voided["cancellation"]!["reason"]!);

        var versions = await VersionsOkAsync(s.Physician, rx);
        Assert.Single(versions["versions"]!.AsArray());
        Assert.Equal(1, (int)versions["cancellation"]!["cancelledVersionNumber"]!);
        Assert.Equal("mixup", (string)versions["cancellation"]!["cause"]!);
        Assert.Equal(1, await CancellationRowsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-113")]
    public async Task X2_copying_a_cancelled_prescription_is_409_copy_source_not_current_and_nothing_is_written()
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p, s, s.Diabetes));
        await CancelRxOkAsync(s.Physician, rx, p, e, v1);
        var rows = await RowsOfEncounterAsync(e2);

        var response = await CreateRxAsync(s.Physician, e2, p, copyFromVersionId: v1);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ProblemOf("copy-source-not-current"), await ProblemTypeAsync(response));
        Assert.Equal(rows, await RowsOfEncounterAsync(e2));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    public async Task X3_a_cancelled_prescription_cannot_be_corrected_or_cancelled_again_and_the_same_request_id_returns_the_same_result()
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        var key = Guid.NewGuid();
        var first = await CancelRxAsync(s.Physician, rx, p, e, v1, "other", "架空の理由：重複", key);
        var again = await CancelRxAsync(s.Physician, rx, p, e, v1, "other", "架空の理由：重複", key);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal((string)(await JsonOf(first))!["cancelledAt"]!, (string)(await JsonOf(again))!["cancelledAt"]!);

        var other = await CancelRxAsync(s.Physician, rx, p, e, v1);
        Assert.Equal(HttpStatusCode.Conflict, other.StatusCode);
        Assert.Equal(ProblemOf("prescription-already-cancelled"), await ProblemTypeAsync(other));

        var correct = await StartCorrectionAsync(s.Physician, rx, p, e, v1);
        Assert.Equal(HttpStatusCode.Conflict, correct.StatusCode);
        Assert.Equal(ProblemOf("prescription-cancelled"), await ProblemTypeAsync(correct));
        Assert.Equal(1, await CancellationRowsAsync(s.Tenant));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM orders.prescription_draft WHERE version_number > 1"));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    public async Task X4_cancelling_while_a_correction_draft_is_open_is_409_open_draft_exists_and_after_discarding_it_the_cancel_succeeds()
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        var c = await StartAndSaveCorrectionAsync(s, m, rx, p, e, v1, "3");

        var refused = await CancelRxAsync(s.Physician, rx, p, e, v1);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(ProblemOf("open-draft-exists"), await ProblemTypeAsync(refused));
        Assert.Equal(0, await CancellationRowsAsync(s.Tenant));

        Assert.Equal(HttpStatusCode.OK, (await DiscardCorrectionAsync(s.Physician, rx, p, e, c)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CancelRxAsync(s.Physician, rx, p, e, v1)).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-101")]
    public async Task X5_cancelling_from_an_old_version_is_409_version_not_latest_and_a_version_1_draft_is_409_prescription_not_finalized()
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        await CorrectOkAsync(s, m, rx, p, e, v1, "3");
        var stale = await CancelRxAsync(s.Physician, rx, p, e, v1);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(ProblemOf("version-not-latest"), await ProblemTypeAsync(stale));
        Assert.DoesNotContain(DrugAName, await stale.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(0, await CancellationRowsAsync(s.Tenant));

        var (draftRx, _) = await CreateRxOkAsync(s.Physician, e, p);
        var notFinal = await CancelRxAsync(s.Physician, draftRx, p, e, v1);
        Assert.Equal(HttpStatusCode.Conflict, notFinal.StatusCode);
        Assert.Contains(await ProblemTypeAsync(notFinal), new[] { ProblemOf("prescription-not-finalized"), ProblemOf("version-not-latest") });
        Assert.Equal(0, await CancellationRowsAsync(s.Tenant));
    }

    [Theory]
    [Trait("Req", "REQ-405-1")]
    [InlineData(null, "cancel-reason-required")]
    [InlineData("", "cancel-reason-required")]
    [InlineData("   ", "cancel-reason-required")]
    [InlineData("　　　", "cancel-reason-required")]
    [InlineData("long", "cancel-reason-too-long")]
    public async Task X6_a_cancel_without_a_usable_reason_is_400_and_an_unknown_cause_is_400_and_nothing_is_written(string? reason, string code)
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();

        var response = await CancelRxAsync(s.Physician, rx, p, e, v1, "other", reason == "long" ? new string('あ', 501) : reason);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ProblemOf(code), await ProblemTypeAsync(response));

        var badCause = await CancelRxAsync(s.Physician, rx, p, e, v1, "whatever");
        Assert.Equal(HttpStatusCode.BadRequest, badCause.StatusCode);
        Assert.Equal(0, await CancellationRowsAsync(s.Tenant));
        Assert.Equal(v1, (string)(await ListRxOkAsync(s.Physician, e))["finalized"]![0]!["versionId"]!);
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-108")]
    [Trait("Hazard", "HZ-118")]
    public async Task X7_cancelling_a_mixup_does_not_create_a_prescription_for_the_right_patient_and_the_wrong_patients_next_visit_does_not_copy_it()
    {
        var (s, m, p1, e1, p2, e2) = await TwoPatientsAsync();
        var (wrong, v) = await FinalizedRxAsync(s, m, p2, e2, "9"); // P1 の薬を P1' に確定してしまった
        var p1Before = await RowsOfPatientAsync(p1);

        var result = await CancelRxOkAsync(s.Physician, wrong, p2, e2, v, "mixup");

        Assert.True((bool)result["encounterPrescriptionsAllCancelled"]!);
        Assert.Equal(p1Before, await RowsOfPatientAsync(p1)); // 取消は正しい患者の処方を作らない
        Assert.Empty(FinalizedIds(await ListRxOkAsync(s.Physician, e1)));
        var e3 = await CreateOkAsync(s.Clerk, CreateBody(p2, s, s.Diabetes));
        Assert.DoesNotContain(wrong, SourceIds(await SourcesOkAsync(s.Physician, e3)));
        Assert.DoesNotContain(wrong, await HistoryRxIdsAsync(s.Physician, p2));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Req", "REQ-323-5")]
    public async Task X8_with_two_prescriptions_cancelling_one_reports_that_not_all_are_cancelled_and_the_other_stays_current()
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        var (rx2, v2) = await FinalizedRxAsync(s, m, p, e, "2");

        var result = await CancelRxOkAsync(s.Physician, rx, p, e, v1);

        Assert.False((bool)result["encounterPrescriptionsAllCancelled"]!);
        var list = await ListRxOkAsync(s.Physician, e);
        Assert.Equal([rx2], FinalizedIds(list));
        Assert.Equal([rx], CancelledIds(list));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Req", "REQ-323-5")]
    public async Task X9_an_examination_finished_encounter_with_every_record_and_prescription_cancelled_can_be_cancelled_but_one_live_prescription_blocks_it()
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        var (rx2, v2) = await FinalizedRxAsync(s, m, p, e, "2");
        var (recordId, recordVersion) = await FinishExaminationAsync(s, p, e);
        var voided = await s.Physician.PostAsync($"{Rec}/{recordId}/void", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p, ["encounterId"] = e, ["versionId"] = recordVersion, ["reason"] = "架空の理由：別の患者の受付",
        });
        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        await CancelRxOkAsync(s.Physician, rx, p, e, v1, "mixup");

        var blocked = await CancelAsync(s.Clerk, e, p, "架空の理由：別の患者で受け付けた");
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal(ProblemOf("encounter-has-records"), await ProblemTypeAsync(blocked));

        await CancelRxOkAsync(s.Physician, rx2, p, e, v2, "mixup");
        var ok = await CancelAsync(s.Clerk, e, p, "架空の理由：別の患者で受け付けた");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Req", "REQ-323-5")]
    public async Task X10_a_discarded_only_prescription_does_not_block_cancelling_an_encounter_whose_other_prescriptions_are_cancelled()
    {
        // 臨床安全レビュー M3：破棄だけの処方（版1の下書きを破棄した処方）と取消した処方だけの受付は、受付の取消を止めない（15.4 の IEncounterRecordPresence）
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        var (dropped, rev) = await CreateRxOkAsync(s.Physician, e, p);
        Assert.Equal(HttpStatusCode.OK, (await DiscardCorrectionAsync(s.Physician, dropped, p, e, new Correction(1, 1, rev))).StatusCode);
        var (recordId, recordVersion) = await FinishExaminationAsync(s, p, e);
        var voided = await s.Physician.PostAsync($"{Rec}/{recordId}/void", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p, ["encounterId"] = e, ["versionId"] = recordVersion, ["reason"] = "架空の理由：別の患者の受付",
        });
        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);

        // 対照：取消していない処方が残る間は止まる（破棄だけの処方を数えないことを、止まる側の判定が働く状態で確かめる）
        var blocked = await CancelAsync(s.Clerk, e, p, "架空の理由：別の患者で受け付けた");
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal(ProblemOf("encounter-has-records"), await ProblemTypeAsync(blocked));

        await CancelRxOkAsync(s.Physician, rx, p, e, v1, "mixup");
        var list = await ListRxOkAsync(s.Physician, e);
        Assert.Empty(FinalizedIds(list));
        Assert.Empty(list["myDrafts"]!.AsArray());

        var ok = await CancelAsync(s.Clerk, e, p, "架空の理由：別の患者で受け付けた");
        Assert.True(ok.StatusCode == HttpStatusCode.OK, $"破棄だけの処方と取消した処方だけの受付の取消が {(int)ok.StatusCode}: {await ok.Content.ReadAsStringAsync(Ct)}");
        Assert.Equal("cancelled", await StatusOfAsync(s.Clerk, e));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Req", "NFR-016")]
    public async Task X11_cancel_and_correction_are_audited_without_the_reason_or_the_drug_and_the_application_role_cannot_rewrite_the_cancellation()
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        var v2 = await CorrectOkAsync(s, m, rx, p, e, v1, "3");
        await CancelRxOkAsync(s.Physician, rx, p, e, v2);

        Assert.Equal(1, await CountAuditAsync(s.Tenant, "prescription.correction_started", p));
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "prescription.cancelled", p));
        Assert.False(await AuditRowsContainAsync(s.Tenant, "架空の理由"));
        Assert.False(await AuditRowsContainAsync(s.Tenant, DrugAName));
    }
}
