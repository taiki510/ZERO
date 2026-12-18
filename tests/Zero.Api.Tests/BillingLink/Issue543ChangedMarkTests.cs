using System.Net;

using Npgsql;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #543（M3-14、リスクA）の受入試験：送った後に変わった印（billing-medical-data.md 12.7）、削除と送り直し（12.8）、「レセコンで直した」（12.7 の3、12.8）。
/// LN-06（取消・訂正・新しい確定で印が出る。出ないもの。時計に頼らない。来院だけ・古い行では比べない）、LN-07（同じ世代の送り直しは 409、新しい世代が反映する、
/// 「送り直すものなし」、削除の前提の広げ）、LN-08（「直した」の写しと比べる順）。実装より先に qa が書いた（実装の PR で Status=Pending を外す）。
/// 危険事象：HZ-111（主）。REQ-505 の1〜3。
/// </summary>
public sealed class Issue543ChangedMarkTests : Issue543Base
{
    private static readonly string[] Accepted = ["accepted", "accepted_with_warning"];

    // ======================= LN-06：印が出る =======================

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-505-1")]
    [Trait("Hazard", "HZ-111")]
    [InlineData(ZeroOwner)]
    [InlineData(ReceiptSystemOwner)]
    public async Task LN06_cancelling_a_sent_same_day_lab_order_after_sending_marks_lab_orders(string owner)
    {
        var r = await Ready543Async(owner, labs: [Lab(SameDay, Hba1c), Lab(SameDay, Fpg)]);
        await SendMdIdAsync(r.X);
        AssertParts(await ChangedPartsAsync(r.X), "送った直後");

        await CancelLabOkAsync(r, r.LabOf(Fpg));

        AssertParts(await ChangedPartsAsync(r.X), "送った後に当日の指示を取消した", LabPart);
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-505-1")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Hazard", "HZ-519")]
    [InlineData("new_record")]
    [InlineData("correction")]
    [InlineData("voiding")]
    public async Task LN06_a_new_finalized_nutrition_record_a_correction_or_a_voiding_after_sending_marks_nutrition_and_not_records(string change)
    {
        var r = await Ready543Async(request: true);
        Ng543? ng = change == "new_record" ? null : await FinalizedNgAsync(r, withRequest: true);
        await SendMdIdAsync(r.X);
        AssertParts(await ChangedPartsAsync(r.X), "送った直後");

        switch (change)
        {
            case "new_record": await FinalizedNgAsync(r, withRequest: true); break; // 依頼だけで送った後に、指導の記録が確定した（12.17 の4）
            case "correction": await CorrectNgAsync(r, ng!); break;
            default: await VoidNgAsync(r, ng!); break;
        }

        // 医師の記録の数（records）には栄養指導の記録を数えない（12.3 の6。HZ-519）
        AssertParts(await ChangedPartsAsync(r.X), $"送った後の栄養指導の記録の {change}", NutritionPart);
    }

    // ======================= LN-06：印が出ない =======================

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-505-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN06_cancelling_a_next_visit_order_or_accepting_a_nutrition_request_after_sending_does_not_mark()
    {
        // 送らないものの変化は印にしない（印を見慣れさせない）
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c), Lab(NextVisit, Ldl)], request: true, acceptRequest: false);
        await SendMdIdAsync(r.X);

        await CancelLabOkAsync(r, r.LabOf(Ldl));
        AssertParts(await ChangedPartsAsync(r.X), "「次回の受診時」の指示の取消");
        await AcceptRequestAsync(r.S, r.PatientId, r.RequestId!, r.RequestVersionId!);
        AssertParts(await ChangedPartsAsync(r.X), "栄養指導の依頼の受け付け");
        var (draft, _, _, _) = await NgDraftAsync(r.S, r.EncounterId, r.PatientId, r.RequestId);
        AssertParts(await ChangedPartsAsync(r.X), "栄養指導の記録の下書き（確定していない）");
        _ = draft;
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-505-1")]
    [Trait("Hazard", "HZ-111")]
    [InlineData("lab")]
    [InlineData("nutrition")]
    public async Task LN06_HZ111_a_change_whose_transaction_began_before_the_send_and_committed_after_it_still_marks(string part)
    {
        // 取消のトランザクションを送信のトランザクション1より先に始め（now() が早い）、送信がコミットした後に取消の行を足してコミットする。
        // 取消の時刻は送信の requested_at より前になるが、版の集まりは送った明細と違うので印が出る（時刻で比べる作りだと出ない。12.7 の6）
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c), Lab(SameDay, Fpg)]);
        var ng = await FinalizedNgAsync(r);
        await using var early = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await early.OpenAsync(Ct);
        await using var tx = await early.BeginTransactionAsync(Ct);
        await using (var start = new NpgsqlCommand("SELECT now()", early, tx)) await start.ExecuteScalarAsync(Ct);
        await Task.Delay(50, Ct); // 送信の now() が確かに後になるように（判定には使わない。下で前後を確かめる）

        var md = await SendMdIdAsync(r.X);
        Assert.Contains(Guid.Parse(r.LabOf(Fpg).VersionId!), (await LabItemsAsync(md)).Select(x => x.VersionId)); // 前提：送った明細に入っている
        Assert.Contains(Guid.Parse(ng.VersionId), (await NutritionItemsAsync(md)).Select(x => x.VersionId));

        var sql = part == "lab"
            ? """
              SELECT set_config('zero.tenant_id', @t, true);
              INSERT INTO orders.lab_order_cancellation (tenant_id, lab_order_id, patient_id, author, cancelled_version_id, cancelled_version_number, cause, reason, cancelled_by, cancelled_at, cancel_request_id)
              SELECT tenant_id, lab_order_id, patient_id, author, id, version_number, 'other', '架空の理由：試験の取消', author, now(), gen_random_uuid()
              FROM orders.lab_order_version WHERE id = @v
              """
            : """
              SELECT set_config('zero.tenant_id', @t, true);
              INSERT INTO records.record_voiding (tenant_id, record_id, patient_id, author, voided_version_id, voided_version_number, reason, voided_by, voided_at, void_request_id)
              SELECT tenant_id, record_id, patient_id, author, id, version_number, '架空の理由：試験の取消', author, now(), gen_random_uuid()
              FROM records.record_version WHERE id = @v
              """;
        await using (var change = new NpgsqlCommand(sql, early, tx))
        {
            change.Parameters.AddWithValue("t", r.S.Tenant.Id.ToString());
            change.Parameters.AddWithValue("v", Guid.Parse(part == "lab" ? r.LabOf(Fpg).VersionId! : ng.VersionId));
            await change.ExecuteNonQueryAsync(Ct);
        }

        await tx.CommitAsync(Ct);

        var changedAt = (DateTime)(await ScalarAdminAsync(part == "lab"
            ? "SELECT cancelled_at FROM orders.lab_order_cancellation WHERE lab_order_id = @x"
            : "SELECT voided_at FROM records.record_voiding WHERE record_id = @x", ("x", Guid.Parse(part == "lab" ? r.LabOf(Fpg).LabOrderId : ng.RecordId))))!;
        var requestedAt = (DateTime)(await ScalarAdminAsync("SELECT requested_at FROM billing_link.submission WHERE id = @s", ("s", Guid.Parse(md))))!;
        Assert.True(changedAt < requestedAt, "試験の前提：変化の時刻が送信の時刻より前（時計の前後では見落とす形）");

        AssertParts(await ChangedPartsAsync(r.X), "送信より前に始まり後にコミットした変化", part == "lab" ? LabPart : NutritionPart);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-505-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN06_a_visit_only_encounter_is_not_marked_by_lab_or_nutrition_changes()
    {
        // 来院だけを送った受付では、検査・栄養指導の部分を比べない（レセコンに ZERO の中途データがない。12.7 の1）
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c)]);
        AssertParts(await ChangedPartsAsync(r.X), "来院を送った直後");

        await CancelLabOkAsync(r, r.LabOf(Hba1c));
        await FinalizedNgAsync(r);

        AssertParts(await ChangedPartsAsync(r.X), "来院だけの受付で当日の指示の取消と栄養指導の記録の確定");
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-505-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN06_a_medical_data_row_sent_before_this_change_with_null_counts_does_not_compare_labs_or_nutrition()
    {
        // #543 の前に送った中途データ（件数 NULL、検査・栄養指導の明細なし）では、当日の指示・栄養指導があっても印を出さない（12.7 の2）
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c)]);
        var ng = await FinalizedNgAsync(r);
        var md = await SendMdIdAsync(r.X);
        await MakeLegacyAsync(md);
        AssertParts(await ChangedPartsAsync(r.X), "古い形の中途データ（今の指示・記録があっても）");

        await CancelLabOkAsync(r, r.LabOf(Hba1c));
        await CorrectNgAsync(r, ng);

        AssertParts(await ChangedPartsAsync(r.X), "古い形の中途データの後の取消・訂正");
    }

    // ======================= LN-07：送り直し =======================

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-111")]
    [InlineData("lab")]
    [InlineData("nutrition")]
    public async Task LN07_a_same_generation_resend_after_a_lab_cancel_or_a_nutrition_correction_is_409_source_changed_since_submission_and_nothing_reaches_the_mock(string part)
    {
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c), Lab(SameDay, Fpg)]);
        var ng = await FinalizedNgAsync(r);
        Respond("SubmitMedicalDataAsync", "NotDelivered");
        var md = SubmissionIdOf(await SendMdOkAsync(r.R));
        if (part == "lab") await CancelLabOkAsync(r, r.LabOf(Fpg));
        else await CorrectNgAsync(r, ng);
        var before = await Written543Async(r.S.Tenant);

        await AssertStatusAsync(await ResendAsync(r.S.Clerk, md, r.PatientId, r.EncounterId), HttpStatusCode.Conflict, "source-changed-since-submission");

        Assert.Equal(before, await Written543Async(r.S.Tenant));
        Assert.Equal(1, CallsOf("SubmitMedicalDataAsync"));
        Assert.Empty(ReceivedRaw(r.S.Tenant.Id));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-505-2")]
    [Trait("Req", "CASE-01-R9")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN07_after_deletion_the_new_generation_leaves_out_cancelled_orders_and_voided_records_and_sends_the_corrected_version_and_the_new_record_and_the_mark_clears()
    {
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c), Lab(SameDay, Fpg)], request: true);
        var corrected = await FinalizedNgAsync(r, withRequest: true);
        var voided = await FinalizedNgAsync(r);
        var md = await SendMdIdAsync(r.X);

        await CancelLabOkAsync(r, r.LabOf(Fpg));
        corrected = await CorrectNgAsync(r, corrected, 55);
        await VoidNgAsync(r, voided);
        var added = await FinalizedNgAsync(r, minutes: 15, form: "group");
        AssertParts(await ChangedPartsAsync(r.X), "送った後の取消・訂正・新しい記録", LabPart, NutritionPart);

        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r.X, md)).StatusCode);
        var state = await StateAsync(await ReplaceMdAsync(r.X, md), HttpStatusCode.OK);

        Assert.Contains(Status(state), Accepted);
        var g2 = SubmissionIdOf(state);
        await AssertLabItemsAsync(g2, r.LabOf(Hba1c));
        var nutrition = await NutritionItemsAsync(g2);
        Assert.Equal(new[] { Guid.Parse(corrected.VersionId), Guid.Parse(added.VersionId) }.Order(), nutrition.Select(x => x.VersionId).Order());
        Assert.Equal(55, nutrition.Single(x => x.VersionId == Guid.Parse(corrected.VersionId)).Minutes);
        Assert.Equal(await CurrentSameDayVersionsAsync(r.EncounterId), (await LabItemsAsync(g2)).Select(x => x.VersionId).Distinct().Order().ToArray());
        Assert.Equal(await CurrentNutritionVersionsAsync(r.EncounterId), nutrition.Select(x => x.VersionId).Order().ToArray());
        AssertParts(await ChangedPartsAsync(r.X), "新しい世代の受理の後");
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN07_when_every_sent_lab_order_and_nutrition_record_is_cancelled_and_nothing_else_was_sent_the_deletion_is_accepted_and_nothing_is_left_to_resend()
    {
        // 検査と栄養指導だけを送り（処方・病名なし）、どちらもすべて取消した受付。削除を受け、削除の後は「送り直すものなし」（12.8）
        var r = await Ready543Async(prescriptions: _ => [], labs: [Lab(SameDay, Hba1c)]);
        var ng = await FinalizedNgAsync(r);
        var md = await SendMdIdAsync(r.X);
        await CancelLabOkAsync(r, r.LabOf(Hba1c));
        await VoidNgAsync(r, ng);
        AssertParts(await ChangedPartsAsync(r.X), "すべて取消した後", LabPart, NutritionPart);

        var deletion = await DeleteMdAsync(r.X, md);
        Assert.True(deletion.StatusCode == HttpStatusCode.OK, $"送ったものがすべて取消なのに削除が {(int)deletion.StatusCode}: {await deletion.Content.ReadAsStringAsync(Ct)}");

        var medicalData = await ScreenMdStateAsync(r.S.Clerk, r.EncounterId);
        Assert.Equal("deleted", DeletionStatusOf(medicalData));
        Assert.False((bool)medicalData["resendRequired"]!); // 送り直すものがない
        await AssertStatusAsync(await ReplaceMdAsync(r.X, md), HttpStatusCode.Conflict, "medical-data-empty");
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-111")]
    [InlineData("nutrition_corrected")]
    [InlineData("one_of_two_labs_cancelled")]
    public async Task LN07_deletion_premise_1_a_lab_or_nutrition_only_medical_data_whose_content_changed_can_be_deleted_and_the_new_generation_sends_the_current_content(string change)
    {
        // 処方・病名のない中途データでも、中身が変われば削除を受ける（409 no-prescriptions-to-resend にしない。12.8 の削除の前提。#543 のコードレビュー M2）
        var nutritionOnly = change == "nutrition_corrected";
        var r = await Ready543Async(prescriptions: _ => [], labs: nutritionOnly ? Array.Empty<LabSpec>() : [Lab(SameDay, Hba1c), Lab(SameDay, Fpg)]);
        var ng = nutritionOnly ? await FinalizedNgAsync(r) : null;
        var md = await SendMdIdAsync(r.X);
        if (nutritionOnly) ng = await CorrectNgAsync(r, ng!, 45);
        else await CancelLabOkAsync(r, r.LabOf(Fpg));

        var deletion = await DeleteMdAsync(r.X, md);
        Assert.True(deletion.StatusCode == HttpStatusCode.OK, $"中身の変わった{change}の中途データの削除が {(int)deletion.StatusCode}: {await deletion.Content.ReadAsStringAsync(Ct)}");
        Assert.True((bool)(await ScreenMdStateAsync(r.S.Clerk, r.EncounterId))["resendRequired"]!);
        var g2 = SubmissionIdOf(await StateAsync(await ReplaceMdAsync(r.X, md), HttpStatusCode.OK));

        if (nutritionOnly)
            Assert.Equal((Guid.Parse(ng!.VersionId), 2, 45), Assert.Single(await NutritionItemsAsync(g2)) is var row ? (row.VersionId, row.VersionNumber, row.Minutes) : default);
        else
            await AssertLabItemsAsync(g2, r.LabOf(Hba1c));
        AssertParts(await ChangedPartsAsync(r.X), "新しい世代の受理の後");
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-505-2")]
    [Trait("Req", "REQ-405-3")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN07_deletion_premise_2_after_sending_a_prescription_and_a_nutrition_record_and_cancelling_every_prescription_the_deletion_is_accepted_and_the_new_generation_has_only_the_nutrition()
    {
        var r = await Ready543Async();
        var ng = await FinalizedNgAsync(r);
        var md = await SendMdIdAsync(r.X);
        await CancelRxAsync(r, r.R.Prescriptions[0]);
        AssertParts(await ChangedPartsAsync(r.X), "処方を全部取消した後", "prescriptions");

        var deletion = await DeleteMdAsync(r.X, md);
        Assert.True(deletion.StatusCode == HttpStatusCode.OK, $"栄養指導の記録が残る受付の削除が {(int)deletion.StatusCode}: {await deletion.Content.ReadAsStringAsync(Ct)}");
        Assert.True((bool)(await ScreenMdStateAsync(r.S.Clerk, r.EncounterId))["resendRequired"]!); // 栄養指導が残るので送り直しが要る
        var g2 = SubmissionIdOf(await StateAsync(await ReplaceMdAsync(r.X, md), HttpStatusCode.OK));

        var c = await ItemCountsOfAsync(g2);
        Assert.Equal<(int?, int?, int?, int?)>((0, 0, 0, 1), (c.Drug, c.Disease, c.Lab, c.Nutrition));
        Assert.Equal(Guid.Parse(ng.VersionId), Assert.Single(await NutritionItemsAsync(g2)).VersionId);
        Assert.Equal(0L, await AdminCountAsync("SELECT count(*) FROM billing_link.submission_drug_item WHERE submission_id = @s", ("s", Guid.Parse(g2))));
    }

    // ======================= LN-08：「レセコンで直した」 =======================

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN08_fixed_at_receipt_copies_the_current_sets_clears_the_lab_and_nutrition_parts_and_a_later_change_brings_the_mark_back()
    {
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c), Lab(SameDay, Fpg)]);
        var ng = await FinalizedNgAsync(r);
        var md = await SendMdIdAsync(r.X);
        await CancelLabOkAsync(r, r.LabOf(Fpg));
        AssertParts(await ChangedPartsAsync(r.X), "送った後の取消", LabPart);

        await FixedAtReceiptOkAsync(r.X, md);

        var (labs, nutrition) = await LastResolutionCopiesAsync(r.EncounterId);
        Assert.Equal(await CurrentSameDayVersionsAsync(r.EncounterId), labs); // その時点の今の集まりを写す（12.8 の最後の項目）
        Assert.Equal(await CurrentNutritionVersionsAsync(r.EncounterId), nutrition);
        AssertParts(await ChangedPartsAsync(r.X), "「直した」の記録の後");

        await CorrectNgAsync(r, ng);
        AssertParts(await ChangedPartsAsync(r.X), "記録の後の栄養指導の訂正", NutritionPart);
        await CancelLabOkAsync(r, r.LabOf(Hba1c));
        AssertParts(await ChangedPartsAsync(r.X), "記録の後の当日の指示の取消", LabPart, NutritionPart);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN08_a_fixed_record_with_null_copies_made_before_this_change_is_compared_through_the_M_items()
    {
        // 最後の「直した」の写しが NULL（この節より前の記録）なら、その部分は M の明細と比べる（12.7 の3 の (ii)）
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c), Lab(SameDay, Fpg)]);
        var md = await SendMdIdAsync(r.X);
        await CancelLabOkAsync(r, r.LabOf(Fpg));
        await FixedAtReceiptOkAsync(r.X, md);
        AssertParts(await ChangedPartsAsync(r.X), "「直した」の記録の後");

        Assert.Equal(1, await ExecAdminAsync("UPDATE billing_link.manual_resolution SET lab_order_versions = NULL, nutrition_record_versions = NULL WHERE encounter_id = @e",
            ("e", Guid.Parse(r.EncounterId))));

        AssertParts(await ChangedPartsAsync(r.X), "写しが NULL の古い記録：送った明細（取消前）と比べる", LabPart);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN08_an_old_M_with_null_counts_followed_by_a_fixed_record_with_copies_is_compared_to_the_copies()
    {
        // M の件数が NULL（古い）でも、その後の「直した」の記録が写しを持てば、その写しと比べる（12.7 の3 の (i)）
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c), Lab(SameDay, Fpg)]);
        var md = await SendMdIdAsync(r.X);
        await MakeLegacyAsync(md);
        await CorrectRecordAsync(r.X, r.X.RecordVersionId); // 医師の記録の訂正で records の印を出し、「直した」を記録できるようにする
        AssertParts(await ChangedPartsAsync(r.X), "古い M の後の医師の記録の訂正", "records");
        await FixedAtReceiptOkAsync(r.X, md);
        Assert.Equal(await CurrentSameDayVersionsAsync(r.EncounterId), (await LastResolutionCopiesAsync(r.EncounterId)).Labs);
        AssertParts(await ChangedPartsAsync(r.X), "「直した」の記録の後");

        await CancelLabOkAsync(r, r.LabOf(Fpg));

        AssertParts(await ChangedPartsAsync(r.X), "写しの後の当日の指示の取消", LabPart);
    }
}
