using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 処方の訂正・取消（#540、リスクA。REQ-405 の3、REQ-505、#488）の、会計連携側の受入試験。実装より先に qa が書いた。実装前なので Status=Pending。
/// 設計は docs/specs/prescriptions.md 15.8 と billing-link-m3.md 12.3・12.4。危険事象：HZ-111（訂正・取消がレセコンに届かない）、#488（処方をすべて取消した受付で削除が止まる）。
/// 処方の訂正・取消は API（POST /api/prescriptions/{id}/corrections・cancel）で行う。設計メモが決めていなくて推測した点：
/// B1 中途データの状態（GET …/billing-submissions の medicalData）の resendRequired（15.8 の4）は真偽の値。
/// B2 取消した受付の中途データの削除の後、「来院の取消」の口が返す 409 は、種類に medical-data を含まない（MedicalDataLive に当たらない）。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue540BillingTests : Issue431Base
{
    private static readonly string[] Accepted = ["accepted", "accepted_with_warning"];

    private static Task<HttpResponseMessage> StartCorrectionApiAsync(Ready431 r, string rx, string baseVersion) =>
        r.S.Physician.PostAsync($"/api/prescriptions/{rx}/corrections", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = r.PatientId, ["encounterId"] = r.EncounterId, ["baseVersionId"] = baseVersion,
        });

    private static async Task<string> CorrectRxAsync(Ready431 r, string rx, string baseVersion, string amount = "3")
    {
        var started = await StartCorrectionApiAsync(r, rx, baseVersion);
        Assert.True(started.StatusCode == HttpStatusCode.Created, $"訂正の作成が {(int)started.StatusCode}: {await started.Content.ReadAsStringAsync(Ct)}");
        var saved = await r.S.Physician.SendAsync(HttpMethod.Put, $"/api/prescriptions/{rx}/draft", new JsonObject
        {
            ["patientId"] = r.PatientId, ["encounterId"] = r.EncounterId, ["expectedRevision"] = (int)(await JsonOf(started))!["revision"]!, ["dispensing"] = "outside",
            ["correctionReason"] = "架空の理由：量の誤り", ["lines"] = new JsonArray(Line(r.R.M, 1, DrugA, Uniform(amount))),
        });
        Assert.True(saved.StatusCode == HttpStatusCode.OK, $"訂正の保存が {(int)saved.StatusCode}: {await saved.Content.ReadAsStringAsync(Ct)}");
        var revision = (int)(await JsonOf(saved))!["revision"]!;
        var body = new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = r.PatientId, ["encounterId"] = r.EncounterId, ["expectedRevision"] = revision, ["acknowledgedNoteLines"] = new JsonArray(),
        };
        var finalized = await r.S.Physician.PostAsync($"/api/prescriptions/{rx}/finalize", body);
        Assert.True(finalized.StatusCode == HttpStatusCode.OK, $"訂正の確定が {(int)finalized.StatusCode}: {await finalized.Content.ReadAsStringAsync(Ct)}");
        return (string)(await JsonOf(finalized))!["versionId"]!;
    }

    private static async Task CancelRxApiAsync(Ready431 r, string rx, string version)
    {
        var response = await r.S.Physician.PostAsync($"/api/prescriptions/{rx}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = r.PatientId, ["encounterId"] = r.EncounterId, ["versionId"] = version,
            ["cause"] = "mixup", ["reason"] = "架空の理由：別の患者の受付に確定した",
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"取消が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    [Fact]
    [Trait("Req", "REQ-405-3")]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-111")]
    public async Task B1_a_correction_after_sending_marks_prescriptions_blocks_the_same_generation_and_a_new_generation_after_deletion_sends_version_2_and_clears_the_mark()
    {
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        var rx = r.R.Prescriptions[0];
        var v2 = await CorrectRxAsync(r, rx.PrescriptionId, rx.VersionId);

        AssertParts(await ChangedPartsAsync(r), "送った後の訂正", "prescriptions");
        var sameGeneration = await SendMdAsync(r.R);
        Assert.Equal(HttpStatusCode.Conflict, sameGeneration.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        var state = await StateAsync(await ReplaceMdAsync(r, md), HttpStatusCode.OK);

        Assert.Contains(Status(state), Accepted);
        Assert.Equal(1L, await AdminCountAsync("SELECT count(*) FROM billing_link.submission_drug_item WHERE submission_id = @s AND prescription_version_id = @v",
            ("s", Guid.Parse(SubmissionIdOf(state))), ("v", Guid.Parse(v2))));
        AssertParts(await ChangedPartsAsync(r), "新しい世代の受理の後");
    }

    [Fact]
    [Trait("Req", "REQ-405-3")]
    [Trait("Hazard", "HZ-111")]
    public async Task B2_cancelling_one_of_two_prescriptions_after_sending_marks_the_change_and_the_new_generation_sends_only_the_remaining_one()
    {
        var r = await Ready431Async(prescriptions: m => [[OnceLine(m, 1)], [PrnLine(m, 1)]]);
        var md = await SendMdIdAsync(r);
        var cancelled = r.R.Prescriptions[0];
        var kept = r.R.Prescriptions[1];
        await CancelRxApiAsync(r, cancelled.PrescriptionId, cancelled.VersionId);

        AssertParts(await ChangedPartsAsync(r), "送った後の取消", "prescriptions");
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        var state = await StateAsync(await ReplaceMdAsync(r, md), HttpStatusCode.OK);

        var g2 = Guid.Parse(SubmissionIdOf(state));
        Assert.Equal(1L, await AdminCountAsync("SELECT count(*) FROM billing_link.submission_drug_item WHERE submission_id = @s AND prescription_version_id = @v", ("s", g2), ("v", Guid.Parse(kept.VersionId))));
        Assert.Equal(0L, await AdminCountAsync("SELECT count(*) FROM billing_link.submission_drug_item WHERE submission_id = @s AND prescription_version_id = @v", ("s", g2), ("v", Guid.Parse(cancelled.VersionId))));
    }

    [Fact]
    [Trait("Req", "REQ-505-1")]
    [Trait("Req", "REQ-505-2")]
    [Trait("Req", "REQ-405-3")]
    [Trait("Hazard", "HZ-111")]
    public async Task B3_every_prescription_cancelled_after_sending_still_lets_the_medical_data_be_deleted_and_nothing_is_left_to_resend_and_the_visit_can_go_on_to_cancellation_488()
    {
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        var rx = r.R.Prescriptions[0];
        await CancelRxApiAsync(r, rx.PrescriptionId, rx.VersionId);
        AssertParts(await ChangedPartsAsync(r), "すべて取消した後", "prescriptions");

        var deletion = await DeleteMdAsync(r, md);
        Assert.True(deletion.StatusCode == HttpStatusCode.OK, $"処方がすべて取消なのに削除が {(int)deletion.StatusCode}: {await deletion.Content.ReadAsStringAsync(Ct)}"); // #488

        var medicalData = await ScreenMdStateAsync(r.S.Clerk, r.EncounterId);
        Assert.Equal("deleted", DeletionStatusOf(medicalData));
        Assert.False((bool)medicalData["resendRequired"]!); // 送り直すものがない
        var replace = await ReplaceMdAsync(r, md);
        Assert.Equal(HttpStatusCode.Conflict, replace.StatusCode);
        Assert.Equal("urn:zero:problem:medical-data-empty", await ProblemTypeAsync(replace));

        var cancel = await CancelReceiptVisitAsync(r);
        Assert.DoesNotContain("medical-data", await ProblemTypeAsync(cancel), StringComparison.Ordinal); // 中途データが生きているとは扱われない
    }

    [Fact]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-106")]
    public async Task B4_a_prescription_that_was_never_cancelled_keeps_the_old_behaviour_deletion_with_a_live_prescription_needs_a_resend()
    {
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        var rx = r.R.Prescriptions[0];
        await CorrectRxAsync(r, rx.PrescriptionId, rx.VersionId);

        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);

        Assert.True((bool)(await ScreenMdStateAsync(r.S.Clerk, r.EncounterId))["resendRequired"]!);
    }

    [Fact]
    [Trait("Req", "REQ-405-3")]
    [Trait("Hazard", "HZ-111")]
    public async Task B5_an_open_correction_draft_stops_sending_medical_data_409_open_prescription_correction_and_nothing_is_written_until_it_is_finalized_or_discarded()
    {
        var r = await Ready431Async(link: true);
        var rx = r.R.Prescriptions[0];
        var started = await StartCorrectionApiAsync(r, rx.PrescriptionId, rx.VersionId);
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var json = (await JsonOf(started))!;
        var written = await Written431Async(r.S.Tenant);

        var refused = await SendMdAsync(r.R);

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("urn:zero:problem:open-prescription-correction", await ProblemTypeAsync(refused));
        var text = await refused.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(DrugA, text, StringComparison.Ordinal); // 中身を返さない
        Assert.Equal(written, await Written431Async(r.S.Tenant));

        // 破棄の後は、元の版（今の確定版）が送れる
        var discard = await r.S.Physician.PostAsync($"/api/prescriptions/{rx.PrescriptionId}/discard", new JsonObject
        {
            ["patientId"] = r.PatientId, ["encounterId"] = r.EncounterId, ["versionNumber"] = (int)json["versionNumber"]!,
            ["attemptNumber"] = (int?)json["attemptNumber"] ?? 1, ["expectedRevision"] = (int)json["revision"]!,
        });
        Assert.Equal(HttpStatusCode.OK, discard.StatusCode);
        Assert.Contains(Status(await SendMdOkAsync(r.R)), Accepted);
    }
}
