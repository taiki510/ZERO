using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #543（M3-14、リスクA）の受入試験：栄養指導の記録を中途データに入れる（billing-medical-data.md 12.3 の2・3・7・9、12.4、12.6。ADR-0058 の決定2・3）。
/// LN-04（確定して取消していない記録の今の版を、実施の事実だけで送る。中身・算定の項目を持たない。医師の記録が混ざらない。不変条件）、
/// LN-05（記録の下書き・訂正の下書きで 409。検査の指示の下書きは 409 open-order-drafts）、LN-14（栄養指導だけの受付は今のまま 409 no-finalized-record）。
/// 実装より先に qa が書いた（実装の PR で Status=Pending を外す）。危険事象：HZ-111、HZ-519、HZ-531、新しい危険事象の案 (c)(d)（12.14）。CASE-01-R9。
/// </summary>
public sealed class Issue543NutritionSendTests : Issue543Base
{
    private static readonly string[] Accepted = ["accepted", "accepted_with_warning"];

    /// <summary>明細の表の列（12.4）。4欄（subjective〜plan）と算定の項目の列を持たない。</summary>
    private static readonly string[] NutritionItemColumns =
    [
        "guidance_form", "guidance_minutes", "guided_at", "item_no", "nutrition_request_id", "record_id", "record_version_id", "record_version_number",
        "recorded_by", "submission_id", "submission_kind", "tenant_id",
    ];

    // ======================= LN-04 =======================

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Req", "REQ-505-1")]
    [Trait("Req", "CASE-01-R9")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Hazard", "HZ-519")]
    public async Task LN04_R9_finalized_live_nutrition_records_are_sent_as_their_current_version_with_only_the_facts_and_voided_ones_and_the_physicians_record_are_not()
    {
        // 依頼つきの記録（30分・個別）、依頼のない記録（20分・集団 → 25分に訂正した版2）、確定して取消した記録。同じ受付の医師の記録（SOAP）は確定済み
        var r = await Ready543Async(request: true);
        var (_, dietitianStaff) = await DietitianOfAsync(r.S);
        // 指導の日時は、今より前で（先の日時は 400）、受付の後の秒にそろえる（受付の診療日の中。日付をまたがない）
        var accepted = await GuidedAtAsync(r.EncounterId);
        if (await DbNowAsync() - accepted < TimeSpan.FromSeconds(4)) await Task.Delay(TimeSpan.FromSeconds(4), Ct);
        var now = await DbNowAsync();
        var at = new DateTimeOffset(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), now.Offset).AddSeconds(-3);
        var withRequest = await FinalizedNgAsync(r.S, r.EncounterId, r.PatientId, r.RequestId, 30, "individual", at);
        var corrected = await CorrectNgAsync(r, await FinalizedNgAsync(r.S, r.EncounterId, r.PatientId, null, 20, "group", at.AddSeconds(1)), 25);
        var voided = await FinalizedNgAsync(r.S, r.EncounterId, r.PatientId, null, 40, "individual", at.AddSeconds(2));
        await VoidNgAsync(r, voided);

        var state = await SendMdOkAsync(r.R);

        Assert.Contains(Status(state), Accepted);
        var md = SubmissionIdOf(state);
        var rows = await NutritionItemsAsync(md);
        // 指導の日時の順。今の版・版の番号・日時・時間・形・依頼の有無・書き手（確定した管理栄養士）のまま
        var expected = new[]
        {
            new NutritionItemRow(1, Guid.Parse(withRequest.RecordId), Guid.Parse(withRequest.VersionId), 1, at, 30, "individual", Guid.Parse(r.RequestId!), dietitianStaff.StaffId),
            new NutritionItemRow(2, Guid.Parse(corrected.RecordId), Guid.Parse(corrected.VersionId), 2, at.AddSeconds(1), 25, "group", null, dietitianStaff.StaffId),
        };
        Assert.True(expected.SequenceEqual(rows), $"栄養指導の明細が違う。\n期待：{string.Join("\n", expected)}\n実際：{string.Join("\n", rows)}");
        // 不変条件：送った明細の版の集まり＝送った時点の CurrentVersions（医師の記録の版・取消した記録・訂正前の版を含まない）
        Assert.Equal(await CurrentNutritionVersionsAsync(r.EncounterId), rows.Select(x => x.VersionId).Order().ToArray());
        Assert.DoesNotContain(rows, x => x.VersionId == Guid.Parse(r.X.RecordVersionId) || x.RecordId == Guid.Parse(r.X.RecordId));
        var c = await ItemCountsOfAsync(md);
        Assert.Equal<(int?, int?, int?, int?)>((1, 0, 0, 2), (c.Drug, c.Disease, c.Lab, c.Nutrition));

        // 明細の表に4欄と算定の項目の列がない（ADR-0058 の決定3）
        var columns = (await RowsAdminAsync("""
            SELECT column_name FROM information_schema.columns WHERE table_schema = 'billing_link' AND table_name = 'submission_nutrition_item' ORDER BY column_name
            """)).Select(x => (string)x["column_name"]!).ToArray();
        Assert.Equal(NutritionItemColumns, columns);

        // 模擬の相手にも事実だけが届き、4欄の文がどこにもない。部品の明細の型に4欄・算定の項目がない
        var received = Assert.Single(ReceivedRaw(r.S.Tenant.Id));
        var nutrition = ReceivedItemsOf(received, "Nutrition");
        Assert.Equal(2, nutrition.Count);
        Assert.Contains(nutrition, item => item.Contains("30") && item.Any(v => v.Equals("individual", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains(nutrition, item => item.Contains("25") && item.Any(v => v.Equals("group", StringComparison.OrdinalIgnoreCase)));
        var leaves = string.Join("\n", MdMock.Leaves(received));
        foreach (var mark in NgSoap.Append("咳が続く")) Assert.DoesNotContain(mark, leaves, StringComparison.Ordinal);
        var itemType = BillingReflection.Find("MedicalDataNutritionItem");
        foreach (var property in itemType.GetProperties())
        {
            foreach (var forbidden in new[] { "Subjective", "Objective", "Assessment", "Plan", "Claim", "Fee", "Point" })
                Assert.False(property.Name.Contains(forbidden, StringComparison.OrdinalIgnoreCase), $"部品の栄養指導の明細の型に {property.Name} がある（中身・算定の項目を持たない。12.4・12.9）");
        }
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-519")]
    public async Task LN04_the_preview_shows_only_the_facts_of_the_nutrition_records_and_not_their_content_nor_the_physicians_record_and_writes_and_asks_nothing()
    {
        var r = await Ready543Async(ReceiptSystemOwner, request: true);
        var ng = await FinalizedNgAsync(r, withRequest: true, minutes: 35, form: "group");
        var before = await Written543Async(r.S.Tenant);

        var preview = await PreviewOkAsync(r.S.Clerk, r.EncounterId);

        var nutrition = Plain(preview["nutrition"] ?? throw new Xunit.Sdk.XunitException($"下見に nutrition がない（12.6。推測 (2)）：{preview.ToJsonString()}"));
        foreach (var expected in new[] { "35", "group", "架空 栄養士一" }) Assert.Contains(expected, nutrition, StringComparison.Ordinal);
        var whole = Plain(preview);
        foreach (var mark in NgSoap) Assert.DoesNotContain(mark, whole, StringComparison.Ordinal); // 医事職員に中身を見せない（REQ-701）
        foreach (var physician in new[] { "咳が続く", "胸部に雑音なし" }) Assert.DoesNotContain(physician, nutrition, StringComparison.Ordinal); // 医師の記録は栄養指導に混ざらない
        Assert.DoesNotContain(r.X.RecordVersionId, nutrition, StringComparison.Ordinal);
        Assert.Equal(0L, (long?)preview["nutritionRequestsAwaitingRecord"] ?? -1); // 依頼に記録が結び付いた
        Assert.Equal(before, await Written543Async(r.S.Tenant));
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync") + CallsOf("FindMedicalDataAsync"));
        _ = ng;
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN04_a_request_without_a_record_is_not_sent_does_not_stop_the_send_and_is_counted_in_nutritionRequestsAwaitingRecord()
    {
        var r = await Ready543Async(request: true);

        var preview = await PreviewOkAsync(r.S.Clerk, r.EncounterId);
        Assert.Equal(1L, (long?)preview["nutritionRequestsAwaitingRecord"] ?? -1);
        Assert.DoesNotContain("open-nutrition-record-drafts", BlockersOf(preview));
        var state = await SendMdOkAsync(r.R);

        Assert.Contains(Status(state), Accepted);
        var md = SubmissionIdOf(state);
        Assert.Empty(await NutritionItemsAsync(md));
        var c = await ItemCountsOfAsync(md);
        Assert.Equal<(int?, int?, int?, int?)>((1, 0, 0, 0), (c.Drug, c.Disease, c.Lab, c.Nutrition)); // 0 を入れる（NULL にしない）
        Assert.Empty(ReceivedItemsOf(Assert.Single(ReceivedRaw(r.S.Tenant.Id)), "Nutrition"));
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    [InlineData(ZeroOwner)]
    [InlineData(ReceiptSystemOwner)]
    public async Task LN04_a_nutrition_only_medical_data_without_prescription_or_disease_is_sent(string owner)
    {
        var r = await Ready543Async(owner, prescriptions: _ => []);
        var ng = await FinalizedNgAsync(r);

        var state = await SendMdOkAsync(r.R);

        Assert.Contains(Status(state), Accepted);
        var md = SubmissionIdOf(state);
        Assert.Equal(Guid.Parse(ng.VersionId), Assert.Single(await NutritionItemsAsync(md)).VersionId);
        var c = await ItemCountsOfAsync(md);
        Assert.Equal<(int?, int?, int?, int?)>((0, 0, 0, 1), (c.Drug, c.Disease, c.Lab, c.Nutrition));
    }

    // ======================= LN-05 =======================

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Hazard", "HZ-531")]
    [InlineData("first_draft")]
    [InlineData("correction_draft")]
    public async Task LN05_an_open_nutrition_record_draft_is_409_open_nutrition_record_drafts_with_count_and_author_only_and_after_finalize_or_discard_it_can_be_sent(string kind)
    {
        var r = await Ready543Async();
        var (_, dietitianStaff) = await DietitianOfAsync(r.S);
        string recordId;
        int revision, versionNumber, attempt;
        Ng543? finalized = null;
        if (kind == "first_draft")
        {
            (recordId, revision, versionNumber, attempt) = await NgDraftAsync(r.S, r.EncounterId, r.PatientId, null);
        }
        else
        {
            finalized = await FinalizedNgAsync(r);
            recordId = finalized.RecordId;
            (revision, versionNumber, attempt) = await NgCorrectionDraftAsync(r.S, r.EncounterId, r.PatientId, finalized, 50);
        }

        var before = await Written543Async(r.S.Tenant);

        var refused = await SendMdAsync(r.R);

        var body = await AssertStatusAsync(refused, HttpStatusCode.Conflict, "open-nutrition-record-drafts");
        var text = Plain(body);
        Assert.Contains(1L, NumbersIn(body)); // 件数
        Assert.Contains(dietitianStaff.StaffId.ToString(), text, StringComparison.Ordinal); // 書き手の staffId
        Assert.Contains("架空 栄養士一", text, StringComparison.Ordinal); // 書き手の表示名
        Assert.DoesNotContain(recordId, text, StringComparison.Ordinal); // 記録の ID を返さない
        foreach (var mark in NgSoap) Assert.DoesNotContain(mark, text, StringComparison.Ordinal); // 中身を返さない
        Assert.Equal(before, await Written543Async(r.S.Tenant));
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync"));
        Assert.Contains("open-nutrition-record-drafts", BlockersOf(await PreviewOkAsync(r.S.Clerk, r.EncounterId)));

        if (kind == "first_draft")
        {
            await DiscardNgAsync(r.S, r.EncounterId, r.PatientId, recordId, versionNumber, attempt, revision);
            var md = await SendMdIdAsync(r.X);
            Assert.Empty(await NutritionItemsAsync(md)); // 破棄した下書きは送らない
        }
        else
        {
            var (dietitian, _) = await DietitianOfAsync(r.S);
            var done = await dietitian.PostAsync($"/api/nutrition-records/{recordId}/finalize", new JsonObject
            {
                ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = r.PatientId, ["encounterId"] = r.EncounterId, ["expectedRevision"] = revision,
            });
            Assert.Equal(HttpStatusCode.OK, done.StatusCode);
            var md = await SendMdIdAsync(r.X);
            var row = Assert.Single(await NutritionItemsAsync(md));
            Assert.Equal((2, 50), (row.VersionNumber, row.Minutes)); // 訂正を確定した版を送る
            Assert.NotEqual(Guid.Parse(finalized!.VersionId), row.VersionId);
        }
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN05_a_lab_order_draft_made_after_reverting_the_encounter_is_409_open_order_drafts_and_nothing_is_written()
    {
        // 検査の指示の下書きは、記録の確定で止まるので、送信で当たるのは「診察終了」から手で戻した受付（ADR-0055）だけ。receipt_system で結び付けだけの受付は戻せる
        var r = await Ready543Async(ReceiptSystemOwner);
        var sequence = Convert.ToInt64(await ScalarAdminAsync("SELECT last_sequence FROM reception.encounter_state WHERE encounter_id = @e", ("e", Guid.Parse(r.EncounterId))),
            System.Globalization.CultureInfo.InvariantCulture);
        var revert = await r.S.Physician.PostAsync($"{Enc}/{r.EncounterId}/status-reverts", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = r.PatientId, ["fromStatus"] = "examination_finished", ["toStatus"] = "in_examination",
            ["expectedSequence"] = sequence, ["reason"] = "架空の理由：もう一度診ることにした",
        });
        Assert.True(revert.StatusCode == HttpStatusCode.OK, $"戻しが {(int)revert.StatusCode}: {await revert.Content.ReadAsStringAsync(Ct)}");
        var created = await CreateLabAsync(r.S.Physician, r.EncounterId, r.PatientId);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var before = await Written543Async(r.S.Tenant);

        await AssertStatusAsync(await SendMdAsync(r.R), HttpStatusCode.Conflict, "open-order-drafts");

        Assert.Equal(before, await Written543Async(r.S.Tenant));
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync"));
    }

    // ======================= LN-14 =======================

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-519")]
    public async Task LN14_a_nutrition_only_encounter_without_a_physician_record_is_still_409_no_finalized_record_and_the_dietitians_finalize_does_not_move_the_encounter()
    {
        var r = await Ready543Async(ReceiptSystemOwner, prescriptions: _ => [], finalizeRecord: false);
        var status = await EncounterStatusAsync(r.EncounterId);
        await FinalizedNgAsync(r);
        Assert.Equal(status, await EncounterStatusAsync(r.EncounterId)); // 管理栄養士の確定で受付が進まない（NG-12）
        var before = await Written543Async(r.S.Tenant);

        await AssertStatusAsync(await SendMdAsync(r.R), HttpStatusCode.Conflict, "no-finalized-record");

        Assert.Equal(before, await Written543Async(r.S.Tenant));
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync"));
        Assert.Equal(status, await EncounterStatusAsync(r.EncounterId));
    }
}
