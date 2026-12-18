using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #543（M3-14、リスクA）の受入試験：検査の指示を中途データに入れる（billing-medical-data.md 12.3 の1・4、12.6、12.12。ADR-0058 の決定1）。
/// LN-01（当日の確定した指示だけを、行が指す版の値のまま送る。不変条件）、LN-02（前の受付の「次回の受診時」は送らず下見に出す）、
/// LN-03（請求用コードのない版を指す行は 409 で何も書かない）。実装より先に qa が書いた（実装の PR で Status=Pending を外す）。
/// 危険事象：HZ-111、HZ-106、新しい危険事象の案 (a)(b)(e)（12.14）。CASE-01-R9。
/// </summary>
public sealed class Issue543LabSendTests : Issue543Base
{
    private static readonly string[] Accepted = ["accepted", "accepted_with_warning"];

    // ======================= LN-01 =======================

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Req", "CASE-01-R9")]
    [Trait("Hazard", "HZ-111")]
    [InlineData(ZeroOwner)]
    [InlineData(ReceiptSystemOwner)]
    public async Task LN01_R9_only_same_day_finalized_lab_orders_are_sent_with_the_values_of_the_version_and_next_visit_date_cancelled_and_discarded_ones_are_not(string owner)
    {
        // CASE-01 の D0 の形：当日の HbA1c・空腹時血糖（外注）と HDL（院内）、次回の受診時の LDL、日付の中性脂肪、取消した当日の随時血糖、破棄した下書き
        var r = await Ready543Async(owner, labs:
        [
            Lab(SameDay, Hba1c, Fpg),
            new LabSpec(SameDay, [Hdl], Destination: "inside"),
            Lab(NextVisit, Ldl),
            Lab(OnDate, Tg),
            new LabSpec(SameDay, [RandomGlucose], Cancel: true),
            new LabSpec(SameDay, [Creatinine], Discard: true),
        ]);

        var state = await SendMdOkAsync(r.R);

        Assert.Contains(Status(state), Accepted);
        var md = SubmissionIdOf(state);
        // 指示の確定の順・行番号の順。行が指す版（2026.12.2）の請求用コード・名前・外注か院内かのまま
        await AssertLabItemsAsync(md, r.LabOf(Hba1c), r.LabOf(Hdl));
        // 不変条件：送った明細の版の集まり＝送った時点の CurrentSameDayVersions（取消した当日の指示・次回・日付の指示を含まない）
        var sentVersions = (await LabItemsAsync(md)).Select(x => x.VersionId).Distinct().Order().ToArray();
        Assert.Equal(await CurrentSameDayVersionsAsync(r.EncounterId), sentVersions);
        Assert.Equal(new[] { Guid.Parse(r.LabOf(Hba1c).VersionId!), Guid.Parse(r.LabOf(Hdl).VersionId!) }.Order(), sentVersions);
        // 件数の列：処方1・病名0・検査3・栄養指導0
        var c = await ItemCountsOfAsync(md);
        Assert.Equal<(int?, int?, int?, int?)>((1, 0, 3, 0), (c.Drug, c.Disease, c.Lab, c.Nutrition));

        // 模擬の相手にも同じ値で届き、送らない検査は届かない
        var received = Assert.Single(ReceivedRaw(r.S.Tenant.Id));
        var labs = ReceivedItemsOf(received, "Labs");
        Assert.Equal(3, labs.Count);
        foreach (var row in await LabItemsAsync(md))
            Assert.Contains(labs, item => item.Contains(row.TestCode) && item.Contains(row.ClaimCode) && item.Contains(row.TestName));
        var everything = string.Join("\n", MdMock.Leaves(received));
        foreach (var code in new[] { Ldl, Tg, RandomGlucose, Creatinine })
        {
            Assert.DoesNotContain(code, everything, StringComparison.Ordinal);
            Assert.DoesNotContain(LabNames[code], everything, StringComparison.Ordinal);
        }
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    [InlineData(ZeroOwner)]
    [InlineData(ReceiptSystemOwner)]
    public async Task LN01_a_lab_only_encounter_without_prescription_or_disease_is_sent_and_is_not_medical_data_empty(string owner)
    {
        var r = await Ready543Async(owner, prescriptions: _ => [], labs: [Lab(SameDay, Hba1c)]);

        var preview = await PreviewOkAsync(r.S.Clerk, r.EncounterId);
        Assert.DoesNotContain("medical-data-empty", BlockersOf(preview));
        var state = await SendMdOkAsync(r.R);

        Assert.Contains(Status(state), Accepted);
        var md = SubmissionIdOf(state);
        await AssertLabItemsAsync(md, r.LabOf(Hba1c));
        var c = await ItemCountsOfAsync(md);
        Assert.Equal<(int?, int?, int?, int?)>((0, 0, 1, 0), (c.Drug, c.Disease, c.Lab, c.Nutrition));
        Assert.Equal("awaiting_billing", await EncounterStatusAsync(r.EncounterId));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN01_an_encounter_whose_only_lab_order_is_next_visit_and_has_no_other_item_is_still_409_medical_data_empty_and_nothing_is_written()
    {
        // 「次回の受診時」だけの受付は、送るものがない（指示の受付で送らない。ADR-0058 の決定1）
        var r = await Ready543Async(prescriptions: _ => [], labs: [Lab(NextVisit, Ldl)]);
        var before = await Written543Async(r.S.Tenant);

        await AssertStatusAsync(await SendMdAsync(r.R), HttpStatusCode.Conflict, "medical-data-empty");

        Assert.Equal(before, await Written543Async(r.S.Tenant));
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync"));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-8")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN01_the_preview_shows_the_same_day_labs_to_be_sent_with_name_claim_code_and_destination_and_not_the_next_visit_one_and_writes_and_asks_nothing()
    {
        var r = await Ready543Async(ReceiptSystemOwner, labs: [Lab(SameDay, Hba1c), Lab(NextVisit, Ldl)]);
        var before = await Written543Async(r.S.Tenant);

        var preview = await PreviewOkAsync(r.S.Clerk, r.EncounterId);

        Assert.Equal(r.PatientId, (string?)preview["patientId"]);
        Assert.Equal(r.EncounterId, (string?)preview["encounterId"]);
        var labs = Plain(preview["labs"] ?? throw new Xunit.Sdk.XunitException($"下見に labs がない（12.6。推測 (2)）：{preview.ToJsonString()}"));
        var claim = await ClaimCodeOfAsync(r.LabOf(Hba1c).Release, Hba1c);
        foreach (var expected in new[] { LabNames[Hba1c], claim!, r.LabOf(Hba1c).LabOrderId, r.LabOf(Hba1c).VersionId!, "outside" })
            Assert.Contains(expected, labs, StringComparison.Ordinal);
        Assert.DoesNotContain(LabNames[Ldl], labs, StringComparison.Ordinal);
        Assert.DoesNotContain(r.LabOf(Ldl).LabOrderId, labs, StringComparison.Ordinal);
        // 「次回の受診時」の指示は、指示を出した受付の下見の「送らない検査（前の受付の指示）」にも出ない（この受付に当たる前の受付の指示だけ）
        Assert.DoesNotContain(LabNames[Ldl], Plain(preview["labsNotSent"]), StringComparison.Ordinal);
        Assert.Equal(before, await Written543Async(r.S.Tenant));
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync") + CallsOf("FindMedicalDataAsync"));
    }

    // ======================= LN-02 =======================

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN02_next_visit_and_date_orders_from_an_earlier_encounter_that_fall_on_this_encounter_are_not_sent_and_are_listed_in_labsNotSent()
    {
        // D-28 の受付で「次回の受診時」の LDL と、今日を日付にした中性脂肪を出した。今日の受付（当たる受付）では、当日の HbA1c だけを送る
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c)]);
        var (earlier, ldl) = await EarlierEncounterWithLabAsync(r.S, r.PatientId, 28, Lab(NextVisit, Ldl));
        var tg = await CreateLabOrderAsync(r.S, earlier, r.PatientId, new LabSpec(OnDate, [Tg], ScheduledInDays: 28), await LoadLabMasterAsync(r.S.Tenant));

        var preview = await PreviewOkAsync(r.S.Clerk, r.EncounterId);
        var notSent = preview["labsNotSent"] as JsonArray ?? throw new Xunit.Sdk.XunitException($"下見に labsNotSent の配列がない（12.6。推測 (2)）：{preview.ToJsonString()}");
        var notSentText = Plain(notSent);
        Assert.Equal(2, notSent.Count);
        foreach (var expected in new[] { LabNames[Ldl], LabNames[Tg], ldl.LabOrderId, tg.LabOrderId, "架空 医師一" }) // 検査の名前・指示・指示した医師
            Assert.Contains(expected, notSentText, StringComparison.Ordinal);
        Assert.Contains(LabNames[Hba1c], Plain(preview["labs"]), StringComparison.Ordinal);
        Assert.DoesNotContain(LabNames[Ldl], Plain(preview["labs"]), StringComparison.Ordinal);
        Assert.DoesNotContain("medical-data-empty", BlockersOf(preview)); // 送らない検査は止める理由にしない

        var md = await SendMdIdAsync(r.X);

        await AssertLabItemsAsync(md, r.LabOf(Hba1c));
        Assert.DoesNotContain(await LabItemsAsync(md), x => x.LabOrderId == Guid.Parse(ldl.LabOrderId) || x.LabOrderId == Guid.Parse(tg.LabOrderId));
        var leaves = string.Join("\n", MdMock.Leaves(Assert.Single(ReceivedRaw(r.S.Tenant.Id))));
        Assert.DoesNotContain(Ldl, leaves, StringComparison.Ordinal);
        Assert.DoesNotContain(Tg, leaves, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Req", "REQ-505-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN02_cancelling_an_encounter_in_between_moves_the_next_visit_order_onto_the_sent_encounter_but_the_sent_items_do_not_change_and_no_mark_appears()
    {
        // D-28 に「次回の受診時」の LDL。D-14 に別の用件の受付（記録なし）があり、LDL は D-14 に当たる。今日の受付を送った後に D-14 を取り消すと、
        // LDL は今日の受付に当たるようになる。当たる受付の読みで送る作りだと、送った明細の意味が変わる（ADR-0058 の決定1 で採らなかった案）
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c)]);
        var (_, ldl) = await EarlierEncounterWithLabAsync(r.S, r.PatientId, 28, Lab(NextVisit, Ldl));
        var between = await CreateOkAsync(r.S.Clerk, CreateBody(r.PatientId, r.S, sameDayReason: "架空の理由：間の受診の受付を作る"));
        Assert.Equal(1, await ExecAdminAsync("UPDATE reception.encounter SET service_date = service_date - 14 WHERE id = @e", ("e", Guid.Parse(between))));
        Assert.DoesNotContain(LabNames[Ldl], Plain((await PreviewOkAsync(r.S.Clerk, r.EncounterId))["labsNotSent"]), StringComparison.Ordinal); // 前提：今は D-14 に当たる

        var md = await SendMdIdAsync(r.X);
        var sent = await LabItemsAsync(md);
        AssertParts(await ChangedPartsAsync(r.X), "送った直後");

        var cancel = await CancelAsync(r.S.Clerk, between, r.PatientId, "架空の理由：別の患者の受付だった");
        Assert.True(cancel.StatusCode == HttpStatusCode.OK, $"間の受付の取消が {(int)cancel.StatusCode}: {await cancel.Content.ReadAsStringAsync(Ct)}");

        Assert.Equal(sent, await LabItemsAsync(md)); // 送った明細は変わらない（追記だけ）
        Assert.DoesNotContain(sent, x => x.LabOrderId == Guid.Parse(ldl.LabOrderId));
        AssertParts(await ChangedPartsAsync(r.X), "当たる受付が変わっても、送らない検査なので印にならない");
    }

    // ======================= LN-03 =======================

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN03_same_day_rows_pointing_to_a_version_without_claim_codes_are_409_lab_claim_code_missing_listing_every_hit_row_and_nothing_is_written_or_sent()
    {
        // 請求用コードのない古い版（2026.12.1）を指す当日の指示2件（3行）と、新しい版を指す当日の指示1件。今の版の値で引き直して送らない
        var r = await Ready543Async(labs:
        [
            new LabSpec(SameDay, [Hba1c, Fpg], OldRelease: true),
            new LabSpec(SameDay, [Hdl], OldRelease: true),
            Lab(SameDay, Tg),
        ]);
        Assert.Null(await ClaimCodeOfAsync(r.LabOf(Hba1c).Release, Hba1c)); // 前提：古い版には請求用コードがない
        var before = await Written543Async(r.S.Tenant);

        var response = await SendMdAsync(r.R);

        var body = await AssertStatusAsync(response, HttpStatusCode.Conflict, "lab-claim-code-missing");
        var text = Plain(body);
        foreach (var expected in new[] { r.LabOf(Hba1c).LabOrderId, r.LabOf(Hdl).LabOrderId, LabNames[Hba1c], LabNames[Fpg], LabNames[Hdl] })
            Assert.Contains(expected, text, StringComparison.Ordinal); // 当たった行をすべて返す
        Assert.DoesNotContain(r.LabOf(Tg).LabOrderId, text, StringComparison.Ordinal);
        Assert.Equal(before, await Written543Async(r.S.Tenant));
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync"));
        Assert.Empty(ReceivedRaw(r.S.Tenant.Id));
        Assert.Equal("examination_finished", await EncounterStatusAsync(r.EncounterId)); // 会計待ちに進まない

        // 下見も同じ理由と当たった行を示す
        var preview = await PreviewOkAsync(r.S.Clerk, r.EncounterId);
        Assert.Contains("lab-claim-code-missing", BlockersOf(preview));
        Assert.Contains(r.LabOf(Hba1c).LabOrderId, Plain(preview), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN03_a_dose_not_convertible_prescription_and_a_lab_without_claim_code_return_the_prescription_409_first_and_nothing_is_written()
    {
        // 確かめの順は処方 → 病名 → 検査 → 栄養指導の上限（12.6 の手順8）
        var r = await Ready543Async(prescriptions: m => [[NotConvertibleLine(m)]], labs: [new LabSpec(SameDay, [Hba1c], OldRelease: true)]);
        var before = await Written543Async(r.S.Tenant);

        await AssertStatusAsync(await SendMdAsync(r.R), HttpStatusCode.Conflict, "dose-not-convertible");

        Assert.Equal(before, await Written543Async(r.S.Tenant));
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync"));
        Assert.Empty(ReceivedRaw(r.S.Tenant.Id));
    }
}
