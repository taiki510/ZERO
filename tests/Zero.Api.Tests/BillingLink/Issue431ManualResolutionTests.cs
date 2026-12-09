using System.Net;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #431（BL-5）の受入試験：会計確定の後は ZERO から取り消さず、レセコンで訂正が要ることを示し、済んだことを記録できる（設計メモ billing-link-m3.md 12.4 の削除の結果・12.5。M3B-18）。
/// 受入条件4（REQ-505 の3）、HZ-111。
/// 会計済みは、模擬の相手の会計済みの印（MarkMedicalDataBilled。#430）で作る：削除がレセコンに拒まれ（rejected）、ZERO はレセコンの中途データを消さない。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue431ManualResolutionTests : Issue431Base
{
    /// <summary>中途データを送り、模擬の相手の側で会計済みにする。(準備, 中途データの送信の ID) を返す。</summary>
    private async Task<(Ready431 R, string Md)> BilledAsync()
    {
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        Md().MarkBilled(r.S.Tenant.Id, (await MdLedgerAsync(md))[0].DataRef!);
        return (r, md);
    }

    // ======================= 会計確定の後は ZERO から取り消さない =======================

    [Fact]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B18_a_deletion_of_billed_medical_data_is_rejected_the_data_stays_at_the_receipt_system_and_the_screen_shows_a_fix_at_receipt_is_needed()
    {
        var (r, md) = await BilledAsync();
        await CorrectRecordAsync(r, r.RecordVersionId);

        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);

        var deletion = await DeletionOfAsync(md);
        Assert.NotNull(deletion);
        Assert.Equal(("send", "rejected"), await LastAttemptAsync(deletion!));
        Assert.Equal("rejected", await DeletionStatusAsync(r)); // 「レセコンで訂正が要る」
        Assert.Equal(1, Md().LiveCount(r.S.Tenant.Id)); // ZERO から消していない
        Assert.Equal("accepted", (string?)(await ScreenMdStateAsync(r.S.Clerk, r.EncounterId))["status"]); // 送信の状態は受理のまま
        AssertParts(await ChangedPartsAsync(r), "削除が拒まれた後も、印はそのまま", "records");

        // 新しい世代は作れない（削除が deleted でない。二重の会計にしない）
        await AssertStatusAsync(await ReplaceMdAsync(r, md), HttpStatusCode.Conflict, "replace-not-allowed");
        Assert.Single(await MdGenerationsAsync(r.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B18_fixed_at_receipt_is_recorded_with_who_and_when_and_audit_and_the_ledger_status_is_unchanged()
    {
        var (r, md) = await BilledAsync();
        await CorrectRecordAsync(r, r.RecordVersionId);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        var attempts = await AttemptsAsync(r.S.Tenant);

        await FixedAtReceiptOkAsync(r, md, "架空のメモ：レセコンで数量を直した");

        Assert.Equal(1, await ManualResolutionsAsync(r.S.Tenant));
        var row = (string?)await ScalarAdminAsync("""
            SELECT kind || '/' || submission_id::text || '/' || patient_id::text || '/' || resolved_by::text || '/' || (resolved_at IS NOT NULL)::text
            FROM billing_link.manual_resolution WHERE encounter_id = @e
            """, ("e", Guid.Parse(r.EncounterId)));
        Assert.Equal($"fixed_at_receipt/{md}/{r.PatientId}/{r.S.ClerkStaffId}/true", row);
        Assert.Equal(1, await CountAuditAsync(r.S.Tenant, "billing_link.manual_resolution_recorded", r.PatientId));
        Assert.Equal(attempts, await AttemptsAsync(r.S.Tenant)); // 相手に何も送らない
        Assert.Equal("rejected", await DeletionStatusAsync(r)); // 台帳の削除の状態は変えない（「直した」は示しだけを消す）
        Assert.Equal("accepted", (string?)(await ScreenMdStateAsync(r.S.Clerk, r.EncounterId))["status"]);
        AssertParts(await ChangedPartsAsync(r), "「直した」の記録の後");
    }

    // ======================= 印の消え方と戻り方 =======================

    [Fact]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B18_fixed_at_receipt_clears_both_parts_and_a_later_correction_brings_back_only_the_record_part()
    {
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        var v2 = await CorrectRecordAsync(r, r.RecordVersionId);
        await AddPrescriptionVersionAsync(r.R.Prescriptions[0].VersionId);
        AssertParts(await ChangedPartsAsync(r), "訂正と処方の変更", "prescriptions", "records");

        await FixedAtReceiptOkAsync(r, md);
        AssertParts(await ChangedPartsAsync(r), "「直した」の記録の後");

        await CorrectRecordAsync(r, v2);
        AssertParts(await ChangedPartsAsync(r), "記録の後にさらに訂正", "records");
    }

    [Fact]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B18_two_resolutions_on_the_same_basis_compare_with_the_latest_one()
    {
        // 同じ R に2回記録したら、seq が最大の記録（2回目）の写しと比べる。1回目と比べる作りだと、2回目の後も印が残る
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        var v2 = await CorrectRecordAsync(r, r.RecordVersionId);
        await FixedAtReceiptOkAsync(r, md);
        await CorrectRecordAsync(r, v2);
        AssertParts(await ChangedPartsAsync(r), "1回目の記録の後の訂正", "records");

        await FixedAtReceiptOkAsync(r, md);
        AssertParts(await ChangedPartsAsync(r), "2回目の記録の後");

        await AddPrescriptionVersionAsync(r.R.Prescriptions[0].VersionId);
        AssertParts(await ChangedPartsAsync(r), "2回目の記録の後の処方の変更", "prescriptions");
    }

    [Fact]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B18_a_resolution_on_a_submission_that_is_not_the_current_basis_is_409_not_latest_submission_and_writes_nothing()
    {
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        await CorrectRecordAsync(r, r.RecordVersionId);

        // 中途データがあれば、来院の送信は記録の基準でない
        var before = await Written431Async(r.S.Tenant);
        await AssertStatusAsync(await FixedAtReceiptAsync(r, r.R.VisitSubmissionId!), HttpStatusCode.Conflict, "not-latest-submission");
        Assert.Equal(before, await Written431Async(r.S.Tenant));

        // 削除して新しい世代を送り、さらに訂正すると、前の世代は基準でない
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        Assert.Equal("accepted", Status(await StateAsync(await ReplaceMdAsync(r, md), HttpStatusCode.OK)));
        var generations = await MdGenerationsAsync(r.EncounterId);
        Assert.Equal(2, generations.Count);
        await VoidRecordAsync(r, (string)(await ScalarAdminAsync(
            "SELECT id::text FROM records.record_version WHERE record_id = @r ORDER BY version_number DESC LIMIT 1", ("r", Guid.Parse(r.RecordId))))!);
        AssertParts(await ChangedPartsAsync(r), "新しい世代の後の取消", "records");

        before = await Written431Async(r.S.Tenant);
        await AssertStatusAsync(await FixedAtReceiptAsync(r, generations[0]), HttpStatusCode.Conflict, "not-latest-submission");
        Assert.Equal(before, await Written431Async(r.S.Tenant));
        await FixedAtReceiptOkAsync(r, generations[1]);
        AssertParts(await ChangedPartsAsync(r), "今の基準への記録の後");
    }

    [Fact]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B18_a_resolution_without_a_mark_and_without_a_rejected_deletion_is_409_and_writes_nothing()
    {
        // 何も変わっていない受付に「直した」を記録できると、後の変化を隠す写しが積まれる
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        var before = await Written431Async(r.S.Tenant);

        var response = await FixedAtReceiptAsync(r, md);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(before, await Written431Async(r.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B18_a_resolution_on_a_deleted_generation_before_the_new_generation_is_409_writes_nothing_and_keeps_the_mark_and_the_resend_needed()
    {
        // #431 のPMの記録（PR #474 の臨床安全の推奨）：削除済みの世代（今の R）を指す「直した」は受けない。
        // 受けると印が消えて新しい世代の送り忘れ（HZ-111）か、レセコンの手入力と新しい世代の二重（HZ-107）になりうる。エラーの code は設計メモに決まりがないので見ない
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        await CorrectRecordAsync(r, r.RecordVersionId);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        Assert.Equal("deleted", await DeletionStatusAsync(r));
        AssertParts(await ChangedPartsAsync(r), "削除の後（記録の部分の印は残る）", "records");
        var before = await Written431Async(r.S.Tenant);
        var attempts = await AttemptsAsync(r.S.Tenant);
        var audits = await CountAuditAsync(r.S.Tenant, "billing_link.manual_resolution_recorded", r.PatientId);

        var response = await FixedAtReceiptAsync(r, md, "架空のメモ：レセコンで直した");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(before, await Written431Async(r.S.Tenant));
        Assert.Equal(0, await ManualResolutionsAsync(r.S.Tenant));
        Assert.Equal(attempts, await AttemptsAsync(r.S.Tenant));
        Assert.Equal(audits, await CountAuditAsync(r.S.Tenant, "billing_link.manual_resolution_recorded", r.PatientId));
        AssertParts(await ChangedPartsAsync(r), "拒まれた「直した」の後も、印はそのまま", "records");
        Assert.Equal("deleted", await DeletionStatusAsync(r)); // 「削除済み・送り直しが要る」の示しも残る

        // 対照：新しい世代を送れば、その世代が R になり印は消える（409 が口のないための素通りでないことは、ほかの試験の記録の 200 で確かめている）
        Assert.Equal(HttpStatusCode.OK, (await ReplaceMdAsync(r, md)).StatusCode);
        AssertParts(await ChangedPartsAsync(r), "新しい世代の後");
    }

    [Fact]
    [Trait("Req", "REQ-505-3")]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Hazard", "HZ-123")]
    public async Task M3B18_an_encounter_whose_deletion_was_rejected_still_cannot_be_cancelled_after_fixed_at_receipt_medical_data_deletion_required()
    {
        // 「直した」は「レセコンの中途データを今の中身に合わせた」の意味で、中途データはレセコンに残る（12.5）。受付の取消は止まったまま
        var (r, md) = await BilledAsync();
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        await FixedAtReceiptOkAsync(r, md);
        await VoidRecordAsync(r, r.RecordVersionId);

        var before = await Written431Async(r.S.Tenant);
        await AssertStatusAsync(await CancelAsync(r.S.Clerk, r.EncounterId, r.PatientId, "架空の理由：来院していない"), HttpStatusCode.Conflict, "medical-data-deletion-required");
        Assert.Equal(before, await Written431Async(r.S.Tenant));
        Assert.NotEqual("cancelled", await EncounterStatusAsync(r.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B18_after_the_receipt_system_removes_the_reason_resending_the_same_deletion_deletes_it()
    {
        // 拒否の理由をレセコンの側で除いた（会計を戻した）形：1回目の削除だけを台本で Rejected にし、送り直しは本物に回す
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        Respond("DeleteMedicalDataAsync", "Rejected", "90");
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        var deletion = (await DeletionOfAsync(md))!;
        Assert.Equal("rejected", await DeletionStatusAsync(r));

        _ = await StateAsync(await ResendAsync(r.S.Clerk, deletion, r.PatientId, r.EncounterId), HttpStatusCode.OK); // 応答の status の読み方は決まっていないので、台帳と画面で確かめる
        Assert.Equal(("send", "deleted"), await LastAttemptAsync(deletion));
        Assert.Equal("deleted", await DeletionStatusAsync(r));
        Assert.Equal(0, Md().LiveCount(r.S.Tenant.Id));
        Assert.Equal(1L, await KindCountAsync(r.S.Tenant, "medical_data_deletion")); // 試行で増やす（削除の送信は1つ）
    }

    // ======================= メモの検査 =======================

    [Theory]
    [Trait("Req", "REQ-505-3")]
    [InlineData(201, "")]
    [InlineData(10, "\u0007")]
    [InlineData(10, "\u001b")]
    public async Task M3B18_a_note_over_200_characters_or_with_control_characters_is_400_and_nothing_is_written(int length, string control)
    {
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        await CorrectRecordAsync(r, r.RecordVersionId);
        var before = await Written431Async(r.S.Tenant);

        var note = new string('架', length) + control;
        var response = await FixedAtReceiptAsync(r, md, note);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await Written431Async(r.S.Tenant));
        AssertParts(await ChangedPartsAsync(r), "拒まれた記録の後", "records");
    }

    [Fact]
    [Trait("Req", "REQ-505-3")]
    public async Task M3B18_a_note_of_exactly_200_characters_and_no_note_are_accepted()
    {
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        var v2 = await CorrectRecordAsync(r, r.RecordVersionId);
        await FixedAtReceiptOkAsync(r, md, new string('架', 200));
        await CorrectRecordAsync(r, v2);
        await FixedAtReceiptOkAsync(r, md, null);
        Assert.Equal(2, await ManualResolutionsAsync(r.S.Tenant));
    }

    [Theory]
    [Trait("Req", "REQ-505-3")]
    [InlineData("made_up")]
    [InlineData("")]
    public async Task M3B18_an_unknown_kind_is_400_and_receipt_visit_cancelled_at_receipt_on_a_live_encounter_is_409(string kind)
    {
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        await CorrectRecordAsync(r, r.RecordVersionId);
        var before = await Written431Async(r.S.Tenant);

        Assert.Equal(HttpStatusCode.BadRequest, (await ResolveAsync(r.S.Clerk, r.EncounterId, r.PatientId, kind, md)).StatusCode);
        // receipt_visit_cancelled_at_receipt は受付が取消で、receipt_system の結び付けがあるときだけ（12.5）
        Assert.Equal(HttpStatusCode.Conflict, (await ResolveAsync(r.S.Clerk, r.EncounterId, r.PatientId, "receipt_visit_cancelled_at_receipt", null)).StatusCode);
        Assert.Equal(before, await Written431Async(r.S.Tenant));
    }
}
