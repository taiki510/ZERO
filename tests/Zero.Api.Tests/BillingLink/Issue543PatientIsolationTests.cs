using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #543（M3-14、リスクA）の受入試験 LN-15：別の患者・別の医療機関の検査の指示・栄養指導の記録が、送信・下見・409・模擬の相手・印に混ざらない（billing-medical-data.md 12.5・12.13）。
/// 取り違えやすい組として、同じ日に、同じ読み・同じ生年月日の別の患者 P2 を置き、P2 にも P1 と同じ形のもの（当日の指示、前の受付の「次回の受診時」の指示、
/// 確定した栄養指導の記録とその下書き、記録のない依頼）を置く。危険事象 HZ-106。実装より先に qa が書いた。
/// </summary>
public sealed class Issue543PatientIsolationTests : Issue543Base
{
    /// <summary>P1 と P2（同じ読み・同じ生年月日）の受付。どちらも前の受付（7日前）に「次回の受診時」の LDL の指示がある。</summary>
    private sealed record Pair(Setup S, Ready543 P1, Ng543 P1Ng, Lab543 P1Earlier, Ready543 P2, Ng543 P2Ng, Lab543 P2Earlier,
        (string RecordId, int Revision, int VersionNumber, int AttemptNumber) P2Draft)
    {
        public string P2DraftId => P2Draft.RecordId;
    }

    private async Task<Pair> PairAsync(Setup? setup = null)
    {
        var s = setup ?? await SetUpReceptionAsync();
        var person1 = await PatientAsync(s, 1, NewNumber());
        var person2 = await TwinPatientAsync(s, 2, person1, NewNumber());
        var (_, p1Earlier) = await EarlierEncounterWithLabAsync(s, person1.PatientId, 7, Lab(NextVisit, Ldl));
        var (_, p2Earlier) = await EarlierEncounterWithLabAsync(s, person2.PatientId, 7, Lab(NextVisit, Ldl));

        // P2 を先に作る（P2 の指示・記録・下書き・依頼が、P1 の受付を作る前から台帳にある形）
        var p2 = await Ready543Async(setup: s, patient: person2, labs: [Lab(SameDay, Fpg), Lab(SameDay, Tg)], request: true);
        var p2Ng = await FinalizedNgAsync(p2);
        var p2Draft = await NgDraftAsync(s, p2.EncounterId, p2.PatientId, null);
        var p1 = await Ready543Async(setup: s, patient: person1, labs: [Lab(SameDay, Hba1c)]);
        var p1Ng = await FinalizedNgAsync(p1);
        return new Pair(s, p1, p1Ng, p1Earlier, p2, p2Ng, p2Earlier, p2Draft);
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task LN15_the_send_preview_and_mock_of_p1_carry_nothing_of_a_same_name_same_birthdate_patient_p2_or_of_another_tenant()
    {
        var other = await PairAsync(await SetUpReceptionAsync("kakuu-03", "架空第三クリニック")); // 別の医療機関の、同じ形のデータ
        var a = await PairAsync();

        var preview = await PreviewOkAsync(a.S.Clerk, a.P1.EncounterId);
        Assert.DoesNotContain("open-nutrition-record-drafts", BlockersOf(preview)); // P2 の下書きで P1 が止まらない
        var labs = Plain(preview["labs"]);
        Assert.Contains(LabNames[Hba1c], labs, StringComparison.Ordinal);
        foreach (var code in new[] { Fpg, Tg, Ldl }) Assert.DoesNotContain(LabNames[code], labs, StringComparison.Ordinal);
        var notSent = preview["labsNotSent"] as JsonArray ?? throw new Xunit.Sdk.XunitException($"下見に labsNotSent の配列がない：{preview.ToJsonString()}");
        Assert.Single(notSent); // P1 の前の受付の LDL だけ（P2 のものを数えない）
        Assert.Equal(0L, (long?)preview["nutritionRequestsAwaitingRecord"] ?? -1); // P2 の記録のない依頼を数えない
        var nutrition = preview["nutrition"] as JsonArray ?? throw new Xunit.Sdk.XunitException($"下見に nutrition の配列がない：{preview.ToJsonString()}");
        Assert.Single(nutrition);
        var previewText = Plain(preview);
        foreach (var id in new[] { a.P2.PatientId, a.P2.EncounterId, a.P2Ng.RecordId, a.P2.LabOf(Fpg).LabOrderId, a.P2Earlier.LabOrderId, other.P1.PatientId })
            Assert.DoesNotContain(id, previewText, StringComparison.OrdinalIgnoreCase);

        var md = await SendMdIdAsync(a.P1.X);

        var labRows = await LabItemsAsync(md);
        Assert.Equal([Guid.Parse(a.P1.LabOf(Hba1c).LabOrderId)], labRows.Select(x => x.LabOrderId).Distinct().ToArray());
        var ngRow = Assert.Single(await NutritionItemsAsync(md));
        Assert.Equal(Guid.Parse(a.P1Ng.VersionId), ngRow.VersionId);
        var received = Assert.Single(ReceivedRaw(a.S.Tenant.Id));
        Assert.Single(ReceivedItemsOf(received, "Labs"));
        Assert.Single(ReceivedItemsOf(received, "Nutrition"));
        Assert.Empty(ReceivedRaw(other.S.Tenant.Id)); // 別の医療機関の相手には何も届かない
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Hazard", "HZ-531")]
    public async Task LN15_the_open_nutrition_draft_409_of_p1_counts_and_names_only_p1s_drafts()
    {
        var a = await PairAsync();
        var (p1Draft, _, _, _) = await NgDraftAsync(a.S, a.P1.EncounterId, a.P1.PatientId, null);

        var body = await AssertStatusAsync(await SendMdAsync(a.P1.R), HttpStatusCode.Conflict, "open-nutrition-record-drafts");

        Assert.Contains(1L, NumbersIn(body)); // P1 の1件だけ（P2 の下書きを足して2件にしない）
        Assert.DoesNotContain(2L, NumbersIn(body));
        var text = Plain(body);
        foreach (var id in new[] { p1Draft, a.P2DraftId, a.P2.PatientId }) Assert.DoesNotContain(id, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN15_cancelling_p2s_lab_and_correcting_p2s_nutrition_record_marks_only_p2s_encounter_in_the_reception_list()
    {
        var a = await PairAsync();
        await SendMdIdAsync(a.P1.X);
        await AssertStatusAsync(await SendMdAsync(a.P2.R), HttpStatusCode.Conflict, "open-nutrition-record-drafts"); // P2 は自分の下書きで止まる
        var d = a.P2Draft;
        await DiscardNgAsync(a.S, a.P2.EncounterId, a.P2.PatientId, d.RecordId, d.VersionNumber, d.AttemptNumber, d.Revision);
        await SendMdIdAsync(a.P2.X);
        AssertParts(await ChangedPartsAsync(a.P1.X), "送った直後の P1");
        AssertParts(await ChangedPartsAsync(a.P2.X), "送った直後の P2");

        await CancelLabOkAsync(a.P2, a.P2.LabOf(Fpg));
        await CorrectNgAsync(a.P2, a.P2Ng);

        AssertParts(await ChangedPartsAsync(a.P1.X), "P2 の取消・訂正の後の P1（同じ読み・同じ生年月日）");
        AssertParts(await ChangedPartsAsync(a.P2.X), "P2 の取消・訂正の後の P2", LabPart, NutritionPart);
    }
}

/// <summary>
/// LN-15 の後半：受付ごとの読み（DueFromEarlier）が別の患者の指示を返すように差し替えた口では、送信・下見が 500 で何も書かず、相手を呼ばない（12.5 の照らし）。
/// 差し替えは Orders の口 IEncounterLabOrdersForBilling（推測 (7)）を包んで行う。口の型が見つからない版（実装の前）では差し替わらず、試験は 500 の確かめで落ちる。
/// </summary>
public sealed class Issue543DueFromEarlierSwapTests : Issue543Base
{
    protected override bool WrapDueFromEarlier => true;

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task LN15_when_due_from_earlier_returns_another_patients_order_the_send_and_preview_are_500_and_nothing_is_written()
    {
        // 持ち主は receipt_system（zero では来院の送信で受付が先に「会計待ち」に進むので、「中途データの送信で進まない」を確かめられない。設計メモ 6.1 の手順10）
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var person1 = await PatientAsync(s, 1, NewNumber());
        var person2 = await TwinPatientAsync(s, 2, person1, NewNumber());
        await EarlierEncounterWithLabAsync(s, person1.PatientId, 7, Lab(NextVisit, Ldl));
        var p1 = await Ready543Async(ReceiptSystemOwner, setup: s, patient: person1, labs: [Lab(SameDay, Hba1c)]);
        Assert.Contains(LabNames[Ldl], Plain((await PreviewOkAsync(s.Clerk, p1.EncounterId))["labsNotSent"]), StringComparison.Ordinal); // 前提：差し替える前は読める
        Assert.Equal("examination_finished", await EncounterStatusAsync(p1.EncounterId)); // 前提：送る前は「診察終了」

        SwapPatientTo = Guid.Parse(person2.PatientId);
        SwapDueFromEarlier = true;
        var before = await Written543Async(s.Tenant);
        var calls = CallsOf("SubmitMedicalDataAsync");

        var preview = await PreviewAsync(s.Clerk, p1.EncounterId);
        var send = await SendMdAsync(p1.R);

        Assert.Equal(HttpStatusCode.InternalServerError, preview.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, send.StatusCode);
        Assert.DoesNotContain(person2.PatientId, await send.Content.ReadAsStringAsync(Ct), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await Written543Async(s.Tenant));
        Assert.Equal(calls, CallsOf("SubmitMedicalDataAsync"));
        Assert.Equal("examination_finished", await EncounterStatusAsync(p1.EncounterId));
    }
}
