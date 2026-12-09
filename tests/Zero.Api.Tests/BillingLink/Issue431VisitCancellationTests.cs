using System.Net;
using System.Text.Json.Nodes;

using Zero.Api.Tests.BillingLink.ReceiptSystemContract;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #431（BL-5）の受入試験：受付の取消（設計メモ billing-link-m3.md 12.6・12.9。M3B-21・M3B-22）。受入条件5（REQ-505 の4、ADR-0035 決定2）、HZ-123・HZ-106・HZ-105・HZ-111。
/// zero：レセコンの受付を先に取り消し、取り消せたと分かったトランザクション（結果を書くトランザクション2）で ZERO の受付を取消にする。取り消せなかったら知らせる。
/// receipt_system：ZERO から取り消さず、レセコンの側で取り消すよう知らせ、「レセコンで取り消した」の記録まで一覧に出す。
/// 処方のある受付は今は取り消せない（IEncounterRecordPresence。12.8 の REQ-405 の行）ので、取消の受付は処方なし・記録をすべて取消した形で作る。
/// 取消の権限の印（appointment.manage）の照会・送り直しの入口は <see cref="Issue431AuthorizationAndLogTests"/>。
/// この試験は、#422 の HZ111_H1_after_sending_a_voided_encounter_cannot_be_cancelled_and_stays_marked（送った受付は取り消せない）の期待を置き換える（12.8・12.11）。
/// その試験の差し替えは、設計どおり実装の PR で理由を書いて行う（qa は既存の試験を変えない）。
/// 実装の PR（#431）で Status=Pending を外した。
/// </summary>
public sealed class Issue431VisitCancellationTests : Issue431Base
{
    /// <summary>zero の医療機関で、予約から受付を作り、処方なしで記録を確定 → 来院を送って受理 → 記録をすべて取消、まで進める（取り消せる受付）。</summary>
    private async Task<Ready431> CancellableAsync(Setup? setup = null, int person = 1, string? number = null)
    {
        var r = await Ready431Async(setup: setup, prescriptions: _ => [], person: person, number: number, withAppointment: true);
        await VoidRecordAsync(r, r.RecordVersionId);
        return r;
    }

    private static async Task<HttpResponseMessage> CancelOkAsync(Ready431 r, Guid? key = null)
    {
        var response = await CancelReceiptVisitAsync(r, key);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"レセコンの受付の取消が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return response;
    }

    // ======================= zero：Reception の取消は止まる =======================

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-123")]
    [Trait("Hazard", "HZ-106")]
    public async Task M3B21_HZ123_reception_cancel_of_an_encounter_whose_visit_was_accepted_on_a_zero_clinic_is_409_receipt_visit_cancellation_required_and_writes_nothing()
    {
        var r = await CancellableAsync();
        var before = await Written431Async(r.S.Tenant);

        await AssertStatusAsync(await CancelAsync(r.S.Clerk, r.EncounterId, r.PatientId, "架空の理由：別の患者で受け付けた"), HttpStatusCode.Conflict, "receipt-visit-cancellation-required");

        Assert.Equal(before, await Written431Async(r.S.Tenant));
        Assert.True(await ReceiptVisitAliveAsync(r));
        Assert.Equal("fulfilled", await AppointmentStatusAsync(r.AppointmentId!));
    }

    // ======================= zero：レセコンの受付の取消の口 =======================

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-123")]
    [Trait("Hazard", "HZ-106")]
    public async Task M3B21_the_receipt_visit_cancellation_cancels_the_mock_visit_then_the_encounter_in_the_same_transaction_and_the_appointment_goes_back_to_booked()
    {
        var r = await CancellableAsync();
        Assert.True(await ReceiptVisitAliveAsync(r));

        await CancelOkAsync(r);

        Assert.False(await ReceiptVisitAliveAsync(r));
        Assert.Equal("cancelled", await EncounterStatusAsync(r.EncounterId));
        Assert.Equal("booked", await AppointmentStatusAsync(r.AppointmentId!));
        var cancellation = (await CancellationOfAsync(r.EncounterId))!;
        Assert.Equal(("send", "cancelled"), await LastAttemptAsync(cancellation));
        var row = (string?)await ScalarAdminAsync("""
            SELECT c.generation || '/' || (c.visit_link_id = v.id)::text || '/' || (c.patient_id = v.patient_id)::text || '/' || (c.external_patient_number = v.external_patient_number)::text
              || '/' || (c.cancellation_reason IS NOT NULL)::text
            FROM billing_link.submission c JOIN billing_link.visit_link v ON v.encounter_id = c.encounter_id WHERE c.id = @c
            """, ("c", Guid.Parse(cancellation)));
        Assert.Equal("1/true/true/true/true", row);
        Assert.Equal(1, await CountAuditAsync(r.S.Tenant, "billing_link.visit_cancellation_requested", r.PatientId));
        Assert.Equal(1, CallsOf("CancelVisitAsync"));
        // 取消の受付では印を出さない（12.3 の5）
        AssertParts(await ChangedPartsAsync(r), "取消の受付");
    }

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-123")]
    public async Task M3B21_when_the_receipt_system_rejects_the_cancellation_the_encounter_stays_the_failure_is_shown_and_a_resend_after_removing_the_reason_cancels()
    {
        var r = await CancellableAsync();
        Respond("CancelVisitAsync", "Rejected", "90");

        var response = await CancelOkAsync(r);

        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains("rejected", text, StringComparison.Ordinal); // 「レセコンの受付を取り消せませんでした」の元になる状態を返す
        var cancellation = (await CancellationOfAsync(r.EncounterId))!;
        Assert.Equal(("send", "rejected"), await LastAttemptAsync(cancellation));
        Assert.NotEqual("cancelled", await EncounterStatusAsync(r.EncounterId));
        Assert.Equal("fulfilled", await AppointmentStatusAsync(r.AppointmentId!));
        Assert.True(await ReceiptVisitAliveAsync(r));
        // Reception の取消はまだ止まる（取消の送信が cancelled でない）
        await AssertStatusAsync(await CancelAsync(r.S.Clerk, r.EncounterId, r.PatientId, "架空の理由"), HttpStatusCode.Conflict, "receipt-visit-cancellation-required");

        // レセコンの側で拒否の理由を除いた後、同じ取消の送信を送り直す（試行を増やす）
        Assert.Equal(HttpStatusCode.OK, (await ResendAsync(r.S.Clerk, cancellation, r.PatientId, r.EncounterId)).StatusCode);
        Assert.Equal(("send", "cancelled"), await LastAttemptAsync(cancellation));
        Assert.Equal("cancelled", await EncounterStatusAsync(r.EncounterId));
        Assert.False(await ReceiptVisitAliveAsync(r));
        Assert.Equal(1L, await KindCountAsync(r.S.Tenant, "visit_cancellation"));
    }

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-123")]
    public async Task M3B21_not_found_at_the_receipt_system_reads_as_cancelled_and_cancels_the_encounter()
    {
        var r = await CancellableAsync();
        Respond("CancelVisitAsync", "NotFound");

        await CancelOkAsync(r);

        Assert.Equal(("send", "cancelled"), await LastAttemptAsync((await CancellationOfAsync(r.EncounterId))!));
        Assert.Equal("cancelled", await EncounterStatusAsync(r.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-123")]
    [Trait("Hazard", "HZ-106")]
    public async Task M3B21_an_unknown_cancellation_that_did_reach_leaves_the_encounter_until_the_inquiry_finds_nothing_then_cancels_it()
    {
        var r = await CancellableAsync();
        ForwardThenRespond("CancelVisitAsync", "Unknown", "Timeout", null);

        await CancelOkAsync(r);

        var cancellation = (await CancellationOfAsync(r.EncounterId))!;
        Assert.Equal(("send", "unknown"), await LastAttemptAsync(cancellation));
        Assert.NotEqual("cancelled", await EncounterStatusAsync(r.EncounterId)); // 取り消せたと言い切れないので取り消さない
        await AssertStatusAsync(await CancelAsync(r.S.Clerk, r.EncounterId, r.PatientId, "架空の理由"), HttpStatusCode.Conflict, "billing-state-unsettled");

        Assert.Equal(HttpStatusCode.OK, (await InquireAsync(r.S.Clerk, cancellation, r.PatientId, r.EncounterId)).StatusCode);

        Assert.Equal(("inquire", "cancelled"), await LastAttemptAsync(cancellation));
        Assert.Equal("cancelled", await EncounterStatusAsync(r.EncounterId));
        Assert.Equal("booked", await AppointmentStatusAsync(r.AppointmentId!));
    }

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-123")]
    public async Task M3B21_an_unknown_cancellation_that_did_not_reach_is_still_present_by_the_inquiry_and_the_resend_cancels()
    {
        var r = await CancellableAsync();
        Respond("CancelVisitAsync", "Unknown", "Timeout", null);
        await CancelOkAsync(r);
        var cancellation = (await CancellationOfAsync(r.EncounterId))!;

        Assert.Equal(HttpStatusCode.OK, (await InquireAsync(r.S.Clerk, cancellation, r.PatientId, r.EncounterId)).StatusCode);
        Assert.Equal(("inquire", "still_present"), await LastAttemptAsync(cancellation));
        Assert.NotEqual("cancelled", await EncounterStatusAsync(r.EncounterId));

        Assert.Equal(HttpStatusCode.OK, (await ResendAsync(r.S.Clerk, cancellation, r.PatientId, r.EncounterId)).StatusCode);
        Assert.Equal("cancelled", await EncounterStatusAsync(r.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-123")]
    public async Task M3B21_after_a_rejection_a_hand_cancellation_at_the_receipt_system_is_picked_up_by_the_inquiry()
    {
        // #474 の臨床安全の推奨1：拒まれた後に、職員がレセコンの側で手で受付を取り消したときの道
        var r = await CancellableAsync();
        Respond("CancelVisitAsync", "Rejected", "90");
        await CancelOkAsync(r);
        var cancellation = (await CancellationOfAsync(r.EncounterId))!;
        Means().CancelReceiptSide(r.S.Tenant.Id, (string)(await VisitLinkRowAsync(r.EncounterId))!["external_visit_ref"]!);

        Assert.Equal(HttpStatusCode.OK, (await InquireAsync(r.S.Clerk, cancellation, r.PatientId, r.EncounterId)).StatusCode);

        Assert.Equal(("inquire", "cancelled"), await LastAttemptAsync(cancellation));
        Assert.Equal("cancelled", await EncounterStatusAsync(r.EncounterId));
    }

    // ======================= 受けない状態 =======================

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-105")]
    public async Task M3B21_an_encounter_that_still_has_a_live_record_is_409_encounter_has_records_before_anything_is_sent()
    {
        // 外へ送る前に ZERO の側で取り消せることを確かめる（レセコンだけ取り消して ZERO が残る形を減らす。12.6 の手順4）
        var r = await Ready431Async(prescriptions: _ => [], withAppointment: true);
        var before = await Written431Async(r.S.Tenant);

        await AssertStatusAsync(await CancelReceiptVisitAsync(r), HttpStatusCode.Conflict, "encounter-has-records");

        Assert.Equal(before, await Written431Async(r.S.Tenant));
        Assert.Equal(0, CallsOf("CancelVisitAsync"));
        Assert.True(await ReceiptVisitAliveAsync(r));
    }

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-123")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B21_an_encounter_with_medical_data_at_the_receipt_system_is_409_medical_data_deletion_required_on_both_entries()
    {
        var r = await Ready431Async(withAppointment: true);
        var md = await SendMdIdAsync(r);
        var before = await Written431Async(r.S.Tenant);

        await AssertStatusAsync(await CancelAsync(r.S.Clerk, r.EncounterId, r.PatientId, "架空の理由"), HttpStatusCode.Conflict, "medical-data-deletion-required");
        await AssertStatusAsync(await CancelReceiptVisitAsync(r), HttpStatusCode.Conflict, "medical-data-deletion-required");

        Assert.Equal(before, await Written431Async(r.S.Tenant));
        Assert.Equal(0, CallsOf("CancelVisitAsync"));

        // 削除して deleted になれば、この理由では止まらない（処方があるので、次は記録・処方の 409）
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        var after = await CancelReceiptVisitAsync(r);
        Assert.Equal(HttpStatusCode.Conflict, after.StatusCode);
        Assert.NotEqual(Problem("medical-data-deletion-required"), (string?)(await JsonOf(after))?["type"]);
    }

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-123")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B22_a_receipt_system_encounter_with_medical_data_at_the_receipt_system_is_409_medical_data_deletion_required_before_receipt_system_owned()
    {
        // 実装の PR で足した（PR #476 のコードの推奨1。設計メモ 12.6 の MedicalDataLive は ReceiptSystemOwned より先）
        var r = await Ready431Async(ReceiptSystemOwner);
        var md = await SendMdIdAsync(r);
        var before = await Written431Async(r.S.Tenant);

        await AssertStatusAsync(await CancelAsync(r.S.Clerk, r.EncounterId, r.PatientId, "架空の理由"), HttpStatusCode.Conflict, "medical-data-deletion-required");

        Assert.Equal(before, await Written431Async(r.S.Tenant));
        Assert.Equal(1, Md().LiveCount(r.S.Tenant.Id));

        // 削除して deleted になれば、この理由では止まらない（処方があるので、次は記録・処方の 409）
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        var after = await CancelAsync(r.S.Clerk, r.EncounterId, r.PatientId, "架空の理由");
        Assert.Equal(HttpStatusCode.Conflict, after.StatusCode);
        Assert.Equal(Problem("encounter-has-records"), (string?)(await JsonOf(after))?["type"]);
    }

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-123")]
    public async Task M3B21_a_receipt_system_clinic_cannot_use_the_receipt_visit_cancellation_409_receipt_visit_cancellation_not_used()
    {
        var r = await Ready431Async(ReceiptSystemOwner, prescriptions: _ => []);
        await VoidRecordAsync(r, r.RecordVersionId);
        var before = await Written431Async(r.S.Tenant);

        await AssertStatusAsync(await CancelReceiptVisitAsync(r), HttpStatusCode.Conflict, "receipt-visit-cancellation-not-used");

        Assert.Equal(before, await Written431Async(r.S.Tenant));
        Assert.Equal(0, CallsOf("CancelVisitAsync"));
    }

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-123")]
    public async Task M3B21_the_same_key_returns_the_current_state_another_key_is_409_already_cancelling_and_a_cancelled_encounter_is_409_encounter_cancelled()
    {
        var r = await CancellableAsync();
        Respond("CancelVisitAsync", "Rejected", "90");
        var key = Guid.NewGuid();
        await CancelOkAsync(r, key);
        var before = await Written431Async(r.S.Tenant);

        Assert.Equal(HttpStatusCode.OK, (await CancelReceiptVisitAsync(r, key)).StatusCode);
        await AssertStatusAsync(await CancelReceiptVisitAsync(r), HttpStatusCode.Conflict, "already-cancelling");
        Assert.Equal(before, await Written431Async(r.S.Tenant));
        Assert.Equal(1, CallsOf("CancelVisitAsync"));

        Assert.Equal(HttpStatusCode.OK, (await ResendAsync(r.S.Clerk, (await CancellationOfAsync(r.EncounterId))!, r.PatientId, r.EncounterId)).StatusCode);
        Assert.Equal("cancelled", await EncounterStatusAsync(r.EncounterId));
        await AssertStatusAsync(await CancelReceiptVisitAsync(r), HttpStatusCode.Conflict, "encounter-cancelled");
    }

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-123")]
    public async Task M3B21_two_simultaneous_cancellations_with_different_keys_make_one_cancellation_submission()
    {
        var r = await CancellableAsync();
        var codes = (await Task.WhenAll(CancelReceiptVisitAsync(r), CancelReceiptVisitAsync(r))).Select(x => x.StatusCode).Order().ToArray();

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], codes);
        Assert.Equal(1L, await KindCountAsync(r.S.Tenant, "visit_cancellation"));
        Assert.Equal(1, CallsOf("CancelVisitAsync"));
    }

    [Theory]
    [Trait("Req", "REQ-505-4")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("　 ")]
    public async Task M3B21_a_missing_or_blank_reason_is_400_and_nothing_is_written(string? reason)
    {
        var r = await CancellableAsync();
        var before = await Written431Async(r.S.Tenant);

        Assert.Equal(HttpStatusCode.BadRequest, (await CancelReceiptVisitAsync(r.S.Clerk, r.EncounterId, r.PatientId, reason)).StatusCode);

        Assert.Equal(before, await Written431Async(r.S.Tenant));
        Assert.Equal(0, CallsOf("CancelVisitAsync"));
    }

    // ======================= トランザクション1と2の間（12.6 の最後の形） =======================

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-105")]
    [Trait("Hazard", "HZ-123")]
    public async Task M3B21_a_draft_made_between_the_two_transactions_keeps_the_encounter_records_the_cancelled_result_and_later_sends_are_409_receipt_visit_cancelled()
    {
        var r = await CancellableAsync();
        var held = Hold("CancelVisitAsync");
        var cancelling = CancelReceiptVisitAsync(r);
        await held.EnteredAsync(cancelling);

        // トランザクション1の後・2の前に、医師が同じ受付に記録の下書きを作る
        var (draftId, draftRevision) = await CreateDraftOkAsync(r.S.Physician, r.EncounterId, r.PatientId);
        held.Release();
        var response = await cancelling;

        var body = await AssertStatusAsync(response, HttpStatusCode.Conflict, "encounter-has-records");
        Assert.True((bool?)body?["receiptVisitCancelled"] ?? false, "応答に receiptVisitCancelled: true がない（12.6 の最後の形）");
        var cancellation = (await CancellationOfAsync(r.EncounterId))!;
        Assert.Equal(("send", "cancelled"), await LastAttemptAsync(cancellation)); // 結果は捨てない（レセコンで取り消した事実を台帳に残す）
        Assert.NotEqual("cancelled", await EncounterStatusAsync(r.EncounterId));
        Assert.False(await ReceiptVisitAliveAsync(r));

        // 取り消したレセコンの受付に送らない
        var before = await Written431Async(r.S.Tenant);
        await AssertStatusAsync(await SubmitAsync(r.S.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.Conflict, "receipt-visit-cancelled");
        await AssertStatusAsync(await SendMdAsync(r.S.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.Conflict, "receipt-visit-cancelled");
        await AssertStatusAsync(await ResendAsync(r.S.Clerk, r.R.VisitSubmissionId!, r.PatientId, r.EncounterId), HttpStatusCode.Conflict, "receipt-visit-cancelled");
        Assert.Equal(before, await Written431Async(r.S.Tenant));

        // 下書きを片付けると、Reception の取消で取り消せる（口の答えは None）
        Assert.Equal(HttpStatusCode.OK, (await r.S.Physician.PostAsync($"{Rec}/{draftId}/discard", new JsonObject
        {
            ["patientId"] = r.PatientId,
            ["encounterId"] = r.EncounterId,
            ["versionNumber"] = 1,
            ["attemptNumber"] = 1,
            ["expectedRevision"] = draftRevision,
            ["reason"] = "架空の理由：誤って書き始めた",
        })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(r.S.Clerk, r.EncounterId, r.PatientId, "架空の理由：別の患者で受け付けた")).StatusCode);
        Assert.Equal("cancelled", await EncounterStatusAsync(r.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B21_while_the_cancellation_is_in_flight_a_medical_data_send_is_409_and_does_not_reach_the_mock()
    {
        // #431 の臨床安全の推奨4：取り消すつもりの受付（別の患者の受付であることが多い）に、取消の結果を待つ間に中途データが届く道を塞ぐ
        var r = await CancellableAsync();
        var held = Hold("CancelVisitAsync");
        var cancelling = CancelReceiptVisitAsync(r);
        await held.EnteredAsync(cancelling);

        // 間に、記録を書いて確定する。
        // 【直しの意図（テスト担当、PR #478 の CI 失敗の調べを受けて）】以前はここで処方も確定していたが、取消できる状態の受付は
        // examination_finished で、処方は作れない（prescriptions.md 3.3、409 encounter-examination-finished）。生きている処方があると
        // 取消の口も encounter-has-records で止まるので、この経路で処方を先に作る形もとれない。処方の段は仕様の上で起こりえないため外した。
        // 代わりに、送信の 409 の符号を visit-cancellation-unsettled（12.6・手順1a）と確かめる。符号を見ないままだと、手順1a を外しても
        // 後ろの medical-data-empty の 409 で通ってしまい、この試験が防御を守らないため（期待値を強める向きの直し）。
        var (recordId, revision) = await CreateDraftOkAsync(r.S.Physician, r.EncounterId, r.PatientId);
        revision = await SaveOkAsync(r.S.Physician, recordId, r.PatientId, r.EncounterId, revision, "架空の訴え", "架空の所見", "架空の評価", "架空の計画");
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(r.S.Physician, recordId, r.PatientId, r.EncounterId, revision)).StatusCode);
        var before = await MdSubmissionsAsync(r.S.Tenant);

        var send = await SendMdAsync(r.S.Clerk, r.EncounterId, r.PatientId);

        await AssertStatusAsync(send, HttpStatusCode.Conflict, "visit-cancellation-unsettled");
        Assert.Equal(before, await MdSubmissionsAsync(r.S.Tenant));
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync"));
        held.Release();
        _ = await cancelling;
        Assert.Equal(0, Md().LiveCount(r.S.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Hazard", "HZ-123")]
    public async Task M3B21_a_cancel_attempted_while_the_visit_send_is_in_flight_is_409_billing_state_unsettled_and_the_accepted_result_is_not_written_onto_a_cancelled_encounter()
    {
        // 送信のトランザクション1の後・2の前に取り消すと、受理の結果が取消の受付に書かれる（口を外す変異で落ちる）
        var r = await Ready431Async(prescriptions: _ => [], link: false, withAppointment: true);
        var held = Hold("SubmitVisitAsync");
        var sending = SubmitAsync(r.S.Clerk, r.EncounterId, r.PatientId);
        await held.EnteredAsync(sending);
        await VoidRecordAsync(r, r.RecordVersionId);

        await AssertStatusAsync(await CancelAsync(r.S.Clerk, r.EncounterId, r.PatientId, "架空の理由"), HttpStatusCode.Conflict, "billing-state-unsettled");

        held.Release();
        Assert.Equal("accepted", Status(await StateAsync(await sending, HttpStatusCode.OK)));
        Assert.NotEqual("cancelled", await EncounterStatusAsync(r.EncounterId));
        // 受理の後は、レセコンの受付の取消の口から取り消す
        await AssertStatusAsync(await CancelAsync(r.S.Clerk, r.EncounterId, r.PatientId, "架空の理由"), HttpStatusCode.Conflict, "receipt-visit-cancellation-required");
    }

    // ======================= zero の conflict（#431 の臨床安全の推奨3） =======================

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-123")]
    public async Task M3B21_a_zero_encounter_whose_visit_is_conflict_is_not_cancelled_silently()
    {
        // conflict は「レセコンに同じ鍵の受付があり、内容が違う」。黙って取り消すと、ZERO は取消なのにレセコンの来院が残りうる
        var s = await SetUpReceptionAsync();
        var today = await DbTodayAsync();
        var number = Means().Arrange(s.Tenant.Id, Issue428Fault.DifferentVisitAlreadyThere, today, "01");
        var r = await Ready431Async(setup: s, prescriptions: _ => [], number: number, link: false);
        var id = SubmissionIdOf(await SubmitOkAsync(s.Clerk, r.AsVisit));
        await MakeAttemptsOldAsync(s.Tenant, id);
        Assert.Equal("conflict", Status(await InquireOkAsync(s.Clerk, r.AsVisit, id)));
        await VoidRecordAsync(r, r.RecordVersionId);

        var response = await CancelAsync(s.Clerk, r.EncounterId, r.PatientId, "架空の理由：別の患者で受け付けた");

        var text = await response.Content.ReadAsStringAsync(Ct);
        if (response.StatusCode == HttpStatusCode.OK)
        {
            // 取り消すなら、レセコンの側を確かめるよう示し、記録まで一覧に出す（receipt_system と同じ示し）
            var json = JsonNode.Parse(text)!;
            Assert.True(json["receiptVisitCancellation"] is not null, $"conflict の受付を示しなしで取り消した：{text}");
            Assert.Contains("at_receipt", Plain(RowOf(await ListAsync(s.Clerk), r.EncounterId)), StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.NotEqual("cancelled", await EncounterStatusAsync(r.EncounterId));
        }
    }

    // ======================= receipt_system（M3B-22） =======================

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-123")]
    public async Task M3B22_a_receipt_system_encounter_is_cancelled_by_reception_with_at_receipt_required_nothing_reaches_the_mock_and_the_list_shows_it_until_recorded()
    {
        var r = await Ready431Async(ReceiptSystemOwner, prescriptions: _ => []);
        await VoidRecordAsync(r, r.RecordVersionId);
        var received = Received(r.S.Tenant.Id);

        var response = await CancelAsync(r.S.Clerk, r.EncounterId, r.PatientId, "架空の理由：別の患者で受け付けた");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("at_receipt_required", (string?)(await JsonOf(response))!["receiptVisitCancellation"]);
        Assert.Equal("cancelled", await EncounterStatusAsync(r.EncounterId));
        Assert.Equal(0, CallsOf("CancelVisitAsync")); // ZERO からレセコンの受付を取り消さない（ADR-0035 決定2）
        Assert.Equal(received, Received(r.S.Tenant.Id));
        Assert.Contains("at_receipt_required", Plain(RowOf(await ListAsync(r.S.Clerk), r.EncounterId)), StringComparison.Ordinal);

        // 職員がレセコンの側で取り消したことを記録すると、一覧の示しが消える
        var recorded = await ResolveAsync(r.S.Clerk, r.EncounterId, r.PatientId, "receipt_visit_cancelled_at_receipt", null);
        Assert.True(recorded.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"記録が {(int)recorded.StatusCode}: {await recorded.Content.ReadAsStringAsync(Ct)}");
        Assert.DoesNotContain("at_receipt_required", Plain(RowOf(await ListAsync(r.S.Clerk), r.EncounterId)), StringComparison.Ordinal);
        Assert.Equal(1, await CountAuditAsync(r.S.Tenant, "billing_link.manual_resolution_recorded", r.PatientId));
        Assert.Equal(1L, await AdminCountAsync(
            "SELECT count(*) FROM billing_link.manual_resolution m JOIN billing_link.visit_link v ON v.id = m.visit_link_id WHERE m.encounter_id = @e AND m.kind = 'receipt_visit_cancelled_at_receipt' AND m.submission_id IS NULL",
            ("e", Guid.Parse(r.EncounterId))));
    }

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-105")]
    public async Task M3B22_an_encounter_without_a_link_or_any_sent_visit_is_cancelled_as_before()
    {
        var r = await Ready431Async(prescriptions: _ => [], link: false, withAppointment: true);
        await VoidRecordAsync(r, r.RecordVersionId);

        var response = await CancelAsync(r.S.Clerk, r.EncounterId, r.PatientId, "架空の理由：来院していない");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null((await JsonOf(response))!["receiptVisitCancellation"]?.GetValue<string>());
        Assert.Equal("cancelled", await EncounterStatusAsync(r.EncounterId));
        Assert.Equal("booked", await AppointmentStatusAsync(r.AppointmentId!));
    }

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-123")]
    public async Task M3B22_a_rejected_visit_on_a_zero_clinic_is_cancelled_by_reception_because_nothing_is_at_the_receipt_system()
    {
        var s = await SetUpReceptionAsync();
        Respond("SubmitVisitAsync", "Rejected", "90");
        var r = await Ready431Async(setup: s, prescriptions: _ => [], link: false, withAppointment: true);
        Assert.Equal("rejected", Status(await StateAsync(await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK)));
        await VoidRecordAsync(r, r.RecordVersionId);

        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, r.EncounterId, r.PatientId, "架空の理由")).StatusCode);
        Assert.Equal("cancelled", await EncounterStatusAsync(r.EncounterId));
    }
}
