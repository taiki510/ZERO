using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 病名の取消（#470、リスクA。REQ-406 の13〜15）の会計連携側の受入試験。実装より先に qa が書いた。
/// 設計は docs/specs/diseases.md 15.7、ADR-0048 の決定4（ADR-0041 の決定3 を病名に広げる）、15.12 の DZ-40・DZ-42。危険事象：HZ-127・HZ-138・HZ-156・HZ-306。
/// 設計メモが決めていなくて推測した点：
/// E1 中途データの状態（GET …/billing-submissions の medicalData）に cancelledDiseaseCount（整数）が並ぶ（15.7 の4。resendRequired と同じ所）。
/// E2 取消の前の読みの sentEncounters の各要素は encounterId・serviceDate（Issue470DiseaseCancelBase の C2 と同じ）。serviceDate は他の日付と同じ "yyyy-MM-dd" の文字列。
/// </summary>
public sealed class Issue470DiseaseCancelBillingTests : Issue467Base
{
    private static async Task<JsonNode> CancelDiseaseApiAsync(Ready467 r, string diseaseId, string versionId, string? encounterId = null)
    {
        var response = await r.S.Physician.PostAsync($"/api/diseases/{diseaseId}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = r.PatientId, ["encounterId"] = encounterId ?? r.EncounterId, ["versionId"] = versionId,
            ["cause"] = "mixup", ["reason"] = "架空の理由：同じ読みの別の患者の受付に付けた",
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"病名の取消が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        var json = (await JsonOf(response))!;
        Assert.DoesNotContain(T2dmName, json.ToJsonString(), StringComparison.Ordinal);
        return json;
    }

    [Fact]
    [Trait("Req", "REQ-406-13")]
    [Trait("Req", "REQ-406-15")]
    [Trait("Hazard", "HZ-156")]
    [Trait("Hazard", "HZ-127")]
    public async Task DZ40_REQ406_13_15_cancelling_a_sent_disease_marks_diseases_blocks_the_same_generation_counts_it_and_a_new_generation_drops_it()
    {
        var r = await Ready467Async();
        var md = await SendMdIdAsync(r);
        var (cancelled, cancelledVersion) = r.Diseases[0];
        var kept = r.Diseases[1];
        AssertParts(await ChangedPartsAsync(r.R4), "送った直後");

        await CancelDiseaseApiAsync(r, cancelled, cancelledVersion);

        AssertParts(await ChangedPartsAsync(r.R4), "送った後の病名の取消", "diseases");
        var medicalData = await ScreenMdStateAsync(r.S.Clerk, r.EncounterId);
        Assert.Equal(1, (int)medicalData!["cancelledDiseaseCount"]!);
        Assert.DoesNotContain(T2dmName, medicalData.ToJsonString(), StringComparison.Ordinal);

        // 受理した世代は、同じ世代で送り直せない（相手に届かない）。受理の送り直しは中身を比べる前に 409 already-accepted で止まりうる（billing-medical-data.md 6.3）ので、
        // ここでは符号を2つのどちらかとし、取消による source-changed-since-submission は「届かなかった」の場面（下の DZ40 の not_delivered の試験）で確かめる
        // （テスト担当による試験の直し：新しい鍵の送信 SendMdAsync は中身によらず 409 already-submitted で、同じ世代の送り直しを確かめていなかった）
        await AssertSameGenerationRefusedAsync(r, md, "urn:zero:problem:already-accepted", "urn:zero:problem:source-changed-since-submission");

        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r.R4, md)).StatusCode); // 処方と病名が残るので「送り直すものなし」ではない
        var state = await StateAsync(await ReplaceMdAsync(r.R4, md), HttpStatusCode.OK);
        var g2 = Guid.Parse(SubmissionIdOf(state));
        Assert.Equal(0L, await AdminCountAsync("SELECT count(*) FROM billing_link.submission_disease_item WHERE submission_id = @s AND disease_version_id = @v",
            ("s", g2), ("v", Guid.Parse(cancelledVersion))));
        Assert.Equal(1L, await AdminCountAsync("SELECT count(*) FROM billing_link.submission_disease_item WHERE submission_id = @s AND disease_version_id = @v",
            ("s", g2), ("v", Guid.Parse(kept.VersionId))));
        AssertParts(await ChangedPartsAsync(r.R4), "新しい世代の受理の後");
    }

    /// <summary>
    /// 同じ世代の送り直し（POST /api/billing-submissions/{id}/resends。billing-link-m3.md 12.4 の最後の「同じ世代の送り直しに足す確かめ」）が 409 で、
    /// 問題の種類が <paramref name="allowed"/> のどれかで、相手（中途データの口）に届かず、何も書かない。
    /// </summary>
    private async Task AssertSameGenerationRefusedAsync(Ready467 r, string md, params string[] allowed)
    {
        var before = await Written431Async(r.S.Tenant);
        var calls = CallsOf("SubmitMedicalDataAsync");

        var resend = await ResendAsync(r.S.Clerk, md, r.PatientId, r.EncounterId);

        Assert.Equal(HttpStatusCode.Conflict, resend.StatusCode);
        var type = await ProblemTypeAsync(resend);
        Assert.True(allowed.Contains(type), $"同じ世代の送り直しの問題の種類：期待 {string.Join(" / ", allowed)}、実際 {type}");
        Assert.Equal(calls, CallsOf("SubmitMedicalDataAsync")); // 取消した病名の版を含む古い明細を送らない
        Assert.Equal(before, await Written431Async(r.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-406-13")]
    [Trait("Req", "REQ-406-15")]
    [Trait("Hazard", "HZ-127")]
    [Trait("Hazard", "HZ-111")]
    public async Task DZ40_REQ406_13_15_after_cancelling_a_disease_of_a_not_delivered_generation_the_same_generation_resend_is_409_source_changed_since_submission_and_a_new_generation_drops_it()
    {
        // 同じ世代の送り直しが中身を比べるのは、送り直せる状態（届かなかったなど。billing-medical-data.md 6.3）のとき。受理の場面（上の試験）ではその前に止まるので、
        // 取消による source-changed-since-submission はこの場面で確かめる（BL4b_PM_ii_a・M3B20 と同じ作り方。テスト担当による試験の直し）。
        // 取消を比べに入れない実装（ListAsync が取消した病名の版を返す、写しと比べない）では、送り直しが取消した病名の版を含む明細をそのまま相手へ送る（HZ-127）
        var r = await Ready467Async();
        Respond("SubmitMedicalDataAsync", "NotDelivered");
        var md = await SendMdIdAsync(r, "not_submitted");
        var (cancelled, cancelledVersion) = r.Diseases[0];
        var kept = r.Diseases[1];
        Assert.Contains(await DiseaseItemRowsAsync(r.EncounterId), x => x.VersionId == Guid.Parse(cancelledVersion)); // 前提：届かなかった世代の明細に、取消す病名の版がある

        await CancelDiseaseApiAsync(r, cancelled, cancelledVersion);

        await AssertSameGenerationRefusedAsync(r, md, "urn:zero:problem:source-changed-since-submission");

        // 新しい世代（12.4 の (b)：届かなかった世代の後に中身が変わった）は ListAsync を読み直し、取消した病名を送らず、取消していない病名は送る
        var state = await StateAsync(await ReplaceMdAsync(r.R4, md), HttpStatusCode.OK);
        Assert.True(Status(state) is "accepted" or "accepted_with_warning", $"新しい世代が受理にならない：{state.ToJsonString()}");
        var g2 = Guid.Parse(SubmissionIdOf(state));
        Assert.Equal(0L, await AdminCountAsync("SELECT count(*) FROM billing_link.submission_disease_item WHERE submission_id = @s AND disease_id = @d",
            ("s", g2), ("d", Guid.Parse(cancelled))));
        Assert.Equal(1L, await AdminCountAsync("SELECT count(*) FROM billing_link.submission_disease_item WHERE submission_id = @s AND disease_version_id = @v",
            ("s", g2), ("v", Guid.Parse(kept.VersionId))));
        AssertParts(await ChangedPartsAsync(r.R4), "新しい世代の受理の後");
    }

    // ---------- DZ-40・DZ-45 (b)・DZ-38：版が2つの受付にまたがる病名を、両方で送った後に取消す（HZ-156 の (a)。#767 の実装前の確かめの1・2） ----------

    /// <summary>2つの受付で送った病名の場面（<see cref="SentOnTwoEncountersAsync"/>）。</summary>
    private sealed record SentOnTwo(Ready467 E1, Ready467 E2, string DiseaseId, string Version1, string Version2, string Md1, string Md2, string OtherDiseaseId,
        string OtherVersion);

    /// <summary>
    /// 同じ患者の同じ日の2つの受付で、1つの病名 D の版を別々に送った場面。
    /// E1（内科）で D（2型糖尿病）の版1を付けて記録を確定し（診察終了）、中途データを送る。E2（糖尿病内科。同じ日・同じ診療科の2つ目の受付は来院を送れないため。HZ-107）で
    /// D に転帰を付け（版2）、別の病名 H（本態性高血圧症の疑い。E2 だけで付けて送る）を付けて記録を確定し、中途データを送る。どちらの受付も処方を1つ送る（取消の後も送り直すものが残る）。
    /// <paramref name="notDelivered"/> のときは、どちらの中途データの送信も相手に届かなかった（「未送信（前回届かなかった）」。同じ世代の送り直しが中身を比べる状態）にする。
    /// </summary>
    private async Task<SentOnTwo> SentOnTwoEncountersAsync(bool notDelivered = false)
    {
        string[] sent = notDelivered ? ["not_submitted"] : [];
        var e1 = await Ready467Async(diseases: x => [T2dmPrimary(x)]);
        var (d, v1) = e1.Diseases.Single();
        if (notDelivered) Respond("SubmitMedicalDataAsync", "NotDelivered");
        var md1 = await SendMdIdAsync(e1, sent);
        string? v2 = null;
        var e2 = await Ready467Async(setup: e1.S, patient: (e1.PatientId, e1.R.Number), department: e1.S.Diabetes, diseases: x => [HtnSuspected(x)],
            onEncounter: async (s, dm, pid, e, _) => v2 = await ChangeDiseaseOkAsync(s, d, pid, e, v1, "outcome",
                DiseaseBody(Coded(dm, T2dm), [Mod(dm, ModAcute), Mod(dm, ModPostOp)], primary: true, outcome: "discontinued", outcomeOn: "2025-10-01")));
        if (notDelivered) Respond("SubmitMedicalDataAsync", "NotDelivered");
        var md2 = await SendMdIdAsync(e2, sent);
        var (h, hv) = e2.Diseases.Single();

        // 前提：それぞれの受付の送った明細に、その受付で確定した D の版が入っている（E1 は版1、E2 は版2）。E2 で版2を確定しても E1 の集まりと印は変わらない（4.4）
        Assert.Equal(new[] { Guid.Parse(v1) }, await ListedVersionIdsAsync(e1.S.Tenant, e1.EncounterId));
        Assert.Equal(new[] { Guid.Parse(v2!), Guid.Parse(hv) }.Order().ToArray(), await ListedVersionIdsAsync(e1.S.Tenant, e2.EncounterId));
        Assert.Contains(await DiseaseItemRowsAsync(e1.EncounterId), x => x.VersionId == Guid.Parse(v1));
        Assert.Contains(await DiseaseItemRowsAsync(e2.EncounterId), x => x.VersionId == Guid.Parse(v2!));
        AssertParts(await ChangedPartsAsync(e1.R4), "E1 を送り、E2 で版2を確定して送った後の E1");
        AssertParts(await ChangedPartsAsync(e2.R4), "E2 を送った直後");
        return new SentOnTwo(e1, e2, d, v1, v2!, md1, md2, h, hv);
    }

    private Task<long> SentItemsOfDiseaseAsync(string submissionId, string diseaseId) =>
        AdminCountAsync("SELECT count(*) FROM billing_link.submission_disease_item WHERE submission_id = @s AND disease_id = @d",
            ("s", Guid.Parse(submissionId)), ("d", Guid.Parse(diseaseId)));

    [Fact]
    [Trait("Req", "REQ-406-13")]
    [Trait("Req", "REQ-406-15")]
    [Trait("Hazard", "HZ-156")]
    [Trait("Hazard", "HZ-127")]
    public async Task DZ40_REQ406_13_cancelling_a_disease_whose_versions_were_sent_on_two_encounters_marks_each_drops_each_sent_version_from_list_async_and_no_new_generation_sends_it()
    {
        // 誤った実装（NotCancelledCondition を病名の単位でなく、取消した版 cancelled_version_id の単位で書く）では、E1 の版1が ListAsync(E1) に残り、E1 に印が付かず、
        // E1 の新しい世代で取消した病名の版1が送られる（15.6 の S = S0 − C、15.7 の1）
        var x = await SentOnTwoEncountersAsync();

        await CancelDiseaseApiAsync(x.E2, x.DiseaseId, x.Version2); // 今の版（版2）を、診察終了の E2 から取消す

        Assert.Empty(await ListedVersionIdsAsync(x.E1.S.Tenant, x.E1.EncounterId)); // E1 の S0 = {版1}、C = {版1}
        Assert.Equal(new[] { Guid.Parse(x.OtherVersion) }, await ListedVersionIdsAsync(x.E1.S.Tenant, x.E2.EncounterId)); // E2 の S0 = {版2, H}、C = {版2}
        foreach (var (r, md, label) in new[] { (x.E1, x.Md1, "E1（版1を送った受付）"), (x.E2, x.Md2, "E2（版2を送った受付）") })
        {
            AssertParts(await ChangedPartsAsync(r.R4), $"{label}：取消の後", "diseases");
            var medicalData = await ScreenMdStateAsync(r.S.Clerk, r.EncounterId);
            Assert.True((int?)medicalData!["cancelledDiseaseCount"] == 1, $"{label}：cancelledDiseaseCount が 1 でない：{medicalData.ToJsonString()}");

            // 受理した世代は同じ世代で送り直せない。取消による source-changed-since-submission は、届かなかった場面（下の not_delivered の試験）で確かめる（テスト担当による試験の直し）
            await AssertSameGenerationRefusedAsync(r, md, "urn:zero:problem:already-accepted", "urn:zero:problem:source-changed-since-submission");

            Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r.R4, md)).StatusCode); // 処方が残るので「送り直すものなし」ではない
            var state = await StateAsync(await ReplaceMdAsync(r.R4, md), HttpStatusCode.OK);
            Assert.True(Status(state) is "accepted" or "accepted_with_warning", $"{label}：新しい世代が受理にならない：{state.ToJsonString()}");
            Assert.True(await SentItemsOfDiseaseAsync(SubmissionIdOf(state), x.DiseaseId) == 0, $"{label}：新しい世代で取消した病名の版が送られた");
            AssertParts(await ChangedPartsAsync(r.R4), $"{label}：新しい世代の受理の後");
        }

        // 取消していない H は E2 の新しい世代で送られ続ける
        var g2 = (await MdGenerationsAsync(x.E2.EncounterId))[^1];
        Assert.Equal(1L, await SentItemsOfDiseaseAsync(g2, x.OtherDiseaseId));
    }

    [Fact]
    [Trait("Req", "REQ-406-13")]
    [Trait("Req", "REQ-406-15")]
    [Trait("Hazard", "HZ-156")]
    [Trait("Hazard", "HZ-127")]
    public async Task DZ40_REQ406_13_cancelling_a_disease_whose_versions_were_sent_on_two_not_delivered_encounters_blocks_the_same_generation_resend_of_each_and_no_new_generation_sends_it()
    {
        // 上の試験の同じ世代の送り直しを、送り直せる状態（届かなかった）で確かめる（テスト担当による試験の直し）。
        // 誤った実装（取消を病名の単位でなく、取消した版 cancelled_version_id の単位で除く）では、E1 の写し {版1} と ListAsync(E1) = {版1} が同じままになり、
        // E1 の同じ世代の送り直しが止まらず、取消した病名の版1を含む明細を相手へ送る（HZ-156 の (a)）
        var x = await SentOnTwoEncountersAsync(notDelivered: true);

        await CancelDiseaseApiAsync(x.E2, x.DiseaseId, x.Version2); // 今の版（版2）を、診察終了の E2 から取消す

        foreach (var (r, md, label) in new[] { (x.E1, x.Md1, "E1（版1を送った受付）"), (x.E2, x.Md2, "E2（版2を送った受付）") })
        {
            await AssertSameGenerationRefusedAsync(r, md, "urn:zero:problem:source-changed-since-submission");

            // 新しい世代（12.4 の (b)）は ListAsync を読み直すので、取消した病名の版を送らない
            var state = await StateAsync(await ReplaceMdAsync(r.R4, md), HttpStatusCode.OK);
            Assert.True(Status(state) is "accepted" or "accepted_with_warning", $"{label}：新しい世代が受理にならない：{state.ToJsonString()}");
            Assert.True(await SentItemsOfDiseaseAsync(SubmissionIdOf(state), x.DiseaseId) == 0, $"{label}：新しい世代で取消した病名の版が送られた");
        }

        var g2 = (await MdGenerationsAsync(x.E2.EncounterId))[^1];
        Assert.Equal(1L, await SentItemsOfDiseaseAsync(g2, x.OtherDiseaseId));
    }

    [Fact]
    [Trait("Req", "REQ-406-19")]
    [Trait("Req", "REQ-406-13")]
    [Trait("Hazard", "HZ-152")]
    [Trait("Hazard", "HZ-156")]
    public async Task DZ45_DZ38_REQ406_19_13_the_preview_lists_each_encounter_that_sent_a_version_with_its_service_date_and_the_cancel_response_counts_them()
    {
        // 口 IDiseaseSubmissionFacts がいつも空を返す実装（黙って「送った受付なし」と示す。15.4）や、病名の版でなく患者の送った受付を返す実装を落とす
        var x = await SentOnTwoEncountersAsync();
        var serviceDate = x.E1.R.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var preview = await PreviewOkAsync(x.E2, x.DiseaseId, x.E2.EncounterId);
        var sent = preview["sentEncounters"]!.AsArray();
        Assert.Equal(new[] { x.E1.EncounterId, x.E2.EncounterId }.Order(StringComparer.Ordinal).ToArray(),
            sent.Select(e => (string)e!["encounterId"]!).Order(StringComparer.Ordinal).ToArray());
        Assert.All(sent, e => Assert.Equal(serviceDate, (string?)e!["serviceDate"]));
        Assert.Equal(0L, await AdminCountAsync("SELECT count(*) FROM orders.disease_cancellation WHERE disease_id = @d", ("d", Guid.Parse(x.DiseaseId)))); // 読むだけ

        // E2 だけで付けて送った H の送った受付は E2 だけ（同じ患者の E1 も中途データを送っているが、H の版を送っていない）
        var other = await PreviewOkAsync(x.E2, x.OtherDiseaseId, x.E2.EncounterId);
        Assert.Equal(new[] { x.E2.EncounterId }, other["sentEncounters"]!.AsArray().Select(e => (string)e!["encounterId"]!).ToArray());

        var cancelled = await CancelDiseaseApiAsync(x.E2, x.DiseaseId, x.Version2);
        Assert.True((int?)cancelled["sentEncounterCount"] == 2, $"取消の応答の sentEncounterCount が 2 でない：{cancelled.ToJsonString()}");
    }

    private static async Task<JsonNode> PreviewOkAsync(Ready467 r, string diseaseId, string encounterId)
    {
        var response = await r.S.Physician.GetAsync($"/api/diseases/{diseaseId}/cancellation-preview?encounterId={encounterId}");
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"取消の前の読みが {(int)response.StatusCode}: {text}");
        Assert.Equal(encounterId, (string?)JsonNode.Parse(text)!["encounterId"]);
        return JsonNode.Parse(text)!;
    }

    [Fact]
    [Trait("Req", "REQ-406-14")]
    [Trait("Hazard", "HZ-138")]
    [Trait("Hazard", "HZ-306")]
    public async Task DZ42a_REQ406_14_when_every_sent_disease_of_a_disease_only_generation_is_cancelled_the_medical_data_can_be_deleted_with_nothing_to_resend()
    {
        var r = await Ready467Async(prescriptions: _ => []);
        var md = await SendMdIdAsync(r);
        foreach (var (d, v) in r.Diseases) await CancelDiseaseApiAsync(r, d, v);

        var deletion = await DeleteMdAsync(r.R4, md);
        Assert.True(deletion.StatusCode == HttpStatusCode.OK, $"送った病名がすべて取消なのに削除が {(int)deletion.StatusCode}: {await deletion.Content.ReadAsStringAsync(Ct)}");
        var medicalData = await ScreenMdStateAsync(r.S.Clerk, r.EncounterId);
        Assert.Equal("deleted", DeletionStatusOf(medicalData));
        Assert.False((bool)medicalData!["resendRequired"]!);
        var replace = await ReplaceMdAsync(r.R4, md);
        Assert.Equal(HttpStatusCode.Conflict, replace.StatusCode);
        Assert.Equal("urn:zero:problem:medical-data-empty", await ProblemTypeAsync(replace));
        var cancel = await CancelReceiptVisitAsync(r.R4);
        Assert.DoesNotContain("medical-data", await ProblemTypeAsync(cancel), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-406-14")]
    [Trait("Hazard", "HZ-138")]
    public async Task DZ42c_REQ406_14_when_only_some_sent_diseases_are_cancelled_deletion_still_requires_a_resend()
    {
        var r = await Ready467Async(prescriptions: _ => []);
        var md = await SendMdIdAsync(r);
        var (d, v) = r.Diseases[0];
        await CancelDiseaseApiAsync(r, d, v);

        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r.R4, md)).StatusCode);
        var medicalData = await ScreenMdStateAsync(r.S.Clerk, r.EncounterId);
        Assert.True((bool)medicalData!["resendRequired"]!);
    }

    [Fact]
    [Trait("Req", "REQ-406-14")]
    [Trait("Req", "REQ-406-15")]
    [Trait("Hazard", "HZ-156")]
    public async Task DZ42e_REQ406_15_on_a_settled_encounter_the_api_still_accepts_the_nothing_to_resend_deletion()
    {
        var r = await Ready467Async(prescriptions: _ => []);
        var md = await SendMdIdAsync(r);
        foreach (var (d, v) in r.Diseases) await CancelDiseaseApiAsync(r, d, v);
        await ForceSettledAsync(r);

        var deletion = await DeleteMdAsync(r.R4, md);
        Assert.True(deletion.StatusCode == HttpStatusCode.OK, $"会計済みで削除が {(int)deletion.StatusCode}: {await deletion.Content.ReadAsStringAsync(Ct)}");
    }

    // ---------- DZ-42 (b)：処方と病名をどちらもすべて取消した世代（15.7 の3） ----------

    private static async Task CancelRxApiAsync(Ready467 r, string rx, string version)
    {
        var response = await r.S.Physician.PostAsync($"/api/prescriptions/{rx}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = r.PatientId, ["encounterId"] = r.EncounterId, ["versionId"] = version,
            ["cause"] = "mixup", ["reason"] = "架空の理由：別の患者の受付に確定した",
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"処方の取消が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    [Fact]
    [Trait("Req", "REQ-406-14")]
    [Trait("Hazard", "HZ-138")]
    [Trait("Hazard", "HZ-306")]
    [Trait("Hazard", "HZ-156")]
    public async Task DZ42b_REQ406_14_when_every_sent_prescription_and_every_sent_disease_are_cancelled_the_medical_data_can_be_deleted_with_nothing_to_resend()
    {
        var r = await Ready467Async(); // 処方1つと病名2つを送る世代
        var md = await SendMdIdAsync(r);
        Assert.NotEmpty(r.R.Prescriptions);
        foreach (var rx in r.R.Prescriptions) await CancelRxApiAsync(r, rx.PrescriptionId, rx.VersionId);
        foreach (var (d, v) in r.Diseases) await CancelDiseaseApiAsync(r, d, v);
        AssertParts(await ChangedPartsAsync(r.R4), "処方と病名をすべて取消した後", "diseases", "prescriptions");

        var deletion = await DeleteMdAsync(r.R4, md);
        Assert.True(deletion.StatusCode == HttpStatusCode.OK, $"送った処方と病名がすべて取消なのに削除が {(int)deletion.StatusCode}: {await deletion.Content.ReadAsStringAsync(Ct)}");
        var medicalData = await ScreenMdStateAsync(r.S.Clerk, r.EncounterId);
        Assert.Equal("deleted", DeletionStatusOf(medicalData));
        Assert.False((bool)medicalData!["resendRequired"]!);
        Assert.Equal(2, (int)medicalData["cancelledDiseaseCount"]!);
        var replace = await ReplaceMdAsync(r.R4, md);
        Assert.Equal(HttpStatusCode.Conflict, replace.StatusCode);
        Assert.Equal("urn:zero:problem:medical-data-empty", await ProblemTypeAsync(replace));
        await FixedAtReceiptOkAsync(r.R4, md, "架空のメモ：レセコンで病名と処方を消した"); // 同じ1つの判定で「送り直すものなし」なので受ける（15.7 の3）
        var cancel = await CancelReceiptVisitAsync(r.R4);
        Assert.DoesNotContain("medical-data", await ProblemTypeAsync(cancel), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-406-14")]
    [Trait("Hazard", "HZ-138")]
    public async Task DZ42b_REQ406_14_when_every_prescription_is_cancelled_but_a_sent_disease_remains_deletion_still_requires_a_resend()
    {
        // 境目：処方はすべて取消でも、送った病名が1つ残れば「送り直すものなし」でない（取消の前の「病名の明細が0件」の条件を置き換えた後も、残る病名は送り直す）
        var r = await Ready467Async();
        var md = await SendMdIdAsync(r);
        foreach (var rx in r.R.Prescriptions) await CancelRxApiAsync(r, rx.PrescriptionId, rx.VersionId);
        var (d, v) = r.Diseases[0];
        await CancelDiseaseApiAsync(r, d, v);

        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r.R4, md)).StatusCode);
        var medicalData = await ScreenMdStateAsync(r.S.Clerk, r.EncounterId);
        Assert.True((bool)medicalData!["resendRequired"]!);
        Assert.Equal(1, (int)medicalData["cancelledDiseaseCount"]!);
        var fixedAtReceipt = await FixedAtReceiptAsync(r.R4, md);
        Assert.Equal(HttpStatusCode.Conflict, fixedAtReceipt.StatusCode);
        Assert.Equal("urn:zero:problem:resend-required", await ProblemTypeAsync(fixedAtReceipt));
    }

    // ---------- DZ-41：取消と中途データの送信が同時（15.2 の受付のロック、REQ-406 の13） ----------

    /// <summary>
    /// 送った世代の明細と印を照らす：取消した病名の版が送った明細にあれば印 diseases が付き、なければ送った明細に取消した版がない（どちらの順でも、印のないまま
    /// 取消した病名の版が送られた状態にならない）。
    /// </summary>
    private async Task AssertNoUnmarkedCancelledVersionAsync(Ready467 r, string submissionId, string cancelledVersion, string label)
    {
        var sent = await AdminCountAsync("SELECT count(*) FROM billing_link.submission_disease_item WHERE submission_id = @s AND disease_version_id = @v",
            ("s", Guid.Parse(submissionId)), ("v", Guid.Parse(cancelledVersion)));
        var parts = await ChangedPartsAsync(r.R4);
        if (sent > 0)
            Assert.True(parts is not null && parts.Contains("diseases"), $"{label}：取消した病名の版が送られたのに印 diseases がない（印：{(parts is null ? "なし" : string.Join(",", parts))}）");
        else
            Assert.True(parts is null || !parts.Contains("diseases"), $"{label}：取消した病名の版を送っていないのに印 diseases が付いた");
        Assert.Equal(1L, await AdminCountAsync("SELECT count(*) FROM orders.disease_cancellation WHERE cancelled_version_id = @v", ("v", Guid.Parse(cancelledVersion))));
    }

    private static async Task<string> SendAcceptedAsync(Ready467 r)
    {
        var state = await StateAsync(await SendMdAsync(r.R), HttpStatusCode.OK);
        Assert.True(Status(state) is "accepted" or "accepted_with_warning", $"中途データの送信が受理にならない：{state.ToJsonString()}");
        return SubmissionIdOf(state);
    }

    [Fact]
    [Trait("Req", "REQ-406-13")]
    [Trait("Hazard", "HZ-127")]
    [Trait("Hazard", "HZ-156")]
    public async Task DZ41_REQ406_13_cancelling_before_sending_sends_no_cancelled_version_and_leaves_no_mark()
    {
        // 決まった順の1つ目：取消が確定してから送る（取消した版は送られず、印も付かない）。送った後に取消す順は DZ40 が確かめる
        var r = await Ready467Async();
        var (d, v) = r.Diseases[0];
        await CancelDiseaseApiAsync(r, d, v);

        var submission = await SendAcceptedAsync(r);

        Assert.Equal(0L, await AdminCountAsync("SELECT count(*) FROM billing_link.submission_disease_item WHERE submission_id = @s AND disease_version_id = @v",
            ("s", Guid.Parse(submission)), ("v", Guid.Parse(v))));
        Assert.Equal(1L, await AdminCountAsync("SELECT count(*) FROM billing_link.submission_disease_item WHERE submission_id = @s AND disease_version_id = @v",
            ("s", Guid.Parse(submission)), ("v", Guid.Parse(r.Diseases[1].VersionId))));
        await AssertNoUnmarkedCancelledVersionAsync(r, submission, v, "取消の後に送った");
    }

    /// <summary>接続 @p に（ほかの待ちを挟むものも含めて）止められている接続の数。</summary>
    private const string BlockedBy = """
        WITH RECURSIVE chain(pid) AS (
            SELECT a.pid FROM pg_stat_activity a WHERE a.datname = current_database() AND @p = ANY(pg_blocking_pids(a.pid))
            UNION
            SELECT a.pid FROM pg_stat_activity a JOIN chain c ON c.pid = ANY(pg_blocking_pids(a.pid)) WHERE a.datname = current_database()
        )
        SELECT count(*) FROM chain
        """;

    [Fact]
    [Trait("Req", "REQ-406-13")]
    [Trait("Hazard", "HZ-127")]
    [Trait("Hazard", "HZ-156")]
    public async Task DZ41_REQ406_13_a_send_that_runs_while_a_cancellation_is_stopped_before_its_commit_still_leaves_no_unmarked_cancelled_version()
    {
        // 決まった順の2つ目（#761 の臨床安全のレビューの推奨1）：取消を患者の病名の勧告ロック（6.0 の鍵）の手前で止め、その間に送る。
        // 送信が取消の前の状態を読めば取消した版が明細に入り、取消の確定の後の比べで印が付く。送信が受付のロックで待つ実装なら、取消の後の状態を読む。どちらでも成り立つべきこと（15.2）を見る
        var r = await Ready467Async();
        var (d, v) = r.Diseases[0];
        await using var holder = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString);
        await holder.OpenAsync(Ct);
        var tx = await holder.BeginTransactionAsync(Ct);
        await using (var hold = new Npgsql.NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended('orders.patient-diseases:' || @t || ':' || @p, 0))", holder, tx))
        {
            hold.Parameters.AddWithValue("t", r.S.Tenant.Id.ToString());
            hold.Parameters.AddWithValue("p", r.PatientId);
            await hold.ExecuteScalarAsync(Ct);
        }

        var cancelling = CancelDiseaseApiAsync(r, d, v);
        // 固定の時間でなく、取消が holder の鍵で待ちに入ったことを DB で見てから送る（#714。混むと、待ちに入る前に「待っている」と数えたり、
        // 取消の待ちがアプリの lock_timeout の5秒を超えて 503 になったりする）
        var waiting = DateTime.UtcNow.AddSeconds(60);
        while (await AdminCountAsync(BlockedBy, ("p", holder.ProcessID)) == 0)
        {
            Assert.False(cancelling.IsCompleted, "取消が患者の病名の勧告ロックで待たない（6.0 の鍵と違う鍵を使っている）");
            Assert.True(DateTime.UtcNow < waiting, "取消が患者の病名の勧告ロックの待ちに入らない");
            await Task.Delay(20, Ct);
        }

        // 送信が終わるか、送信も（取消の後ろで）待ちに入ったら、取消を進める。どちらにもならなくても3秒で進める（どの順でも成り立つことを見るので、合否には使わない）
        var sending = SendMdAsync(r.R);
        var proceed = DateTime.UtcNow.AddSeconds(3);
        while (!sending.IsCompleted && DateTime.UtcNow < proceed && await AdminCountAsync(BlockedBy, ("p", holder.ProcessID)) < 2) await Task.Delay(20, Ct);
        await tx.RollbackAsync(Ct); // 止めていた取消を進める
        await cancelling;
        var state = await StateAsync(await SeenAgainAsync(r, await sending), HttpStatusCode.OK);
        Assert.True(Status(state) is "accepted" or "accepted_with_warning", $"中途データの送信が受理にならない：{state.ToJsonString()}");

        await AssertNoUnmarkedCancelledVersionAsync(r, SubmissionIdOf(state), v, "取消を止めている間に送った");
    }

    /// <summary>
    /// 下見を読んだ後に取消が確定した送信は 409 contents-changed で止まる（#543。見た内容と違うものを送らない。billing-medical-data.md 6.1a）。
    /// そのときは、中途データの送信が1つも書かれていないことを確かめ、医事職員と同じく見直して（下見を読み直して）送る。ほかの応答はそのまま返す。
    /// </summary>
    private async Task<HttpResponseMessage> SeenAgainAsync(Ready467 r, HttpResponseMessage response)
    {
        if (response.StatusCode != HttpStatusCode.Conflict)
        {
            return response;
        }

        Assert.Contains("urn:zero:problem:contents-changed", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(0L, await AdminCountAsync("SELECT count(*) FROM billing_link.submission WHERE encounter_id = @e AND kind = 'medical_data'", ("e", Guid.Parse(r.EncounterId))));
        return await SendMdAsync(r.R);
    }

    [Theory]
    [Trait("Req", "REQ-406-13")]
    [Trait("Hazard", "HZ-127")]
    [Trait("Hazard", "HZ-156")]
    [InlineData(4711)]
    [InlineData(4712)]
    public async Task DZ41_REQ406_13_a_cancellation_and_a_send_in_parallel_never_leave_a_cancelled_version_sent_without_a_mark(int seed)
    {
        // 取消と中途データの送信を並行に送る（多数回。どちらを先に出すかと、遅らせる時間を種で決める）
        var random = new Random(seed);
        for (var round = 0; round < 6; round++)
        {
            var s = await SetUpReceptionAsync($"kakuu-{seed % 100:D2}{round}", $"架空第{round + 1}並行クリニック");
            var r = await Ready467Async(setup: s);
            var (d, v) = r.Diseases[random.Next(r.Diseases.Count)];
            var cancelFirst = random.Next(2) == 0;
            var delay = random.Next(0, 30);
            var label = $"種 {seed}、{round + 1} 回目、{(cancelFirst ? "取消" : "送信")}を {delay} ミリ秒先に出した";

            Task cancelling;
            Task<HttpResponseMessage> sending;
            if (cancelFirst)
            {
                cancelling = CancelDiseaseApiAsync(r, d, v);
                await Task.Delay(delay, Ct);
                sending = SendMdAsync(r.R);
            }
            else
            {
                sending = SendMdAsync(r.R);
                await Task.Delay(delay, Ct);
                cancelling = CancelDiseaseApiAsync(r, d, v);
            }

            await Task.WhenAll(cancelling, sending);
            var state = await StateAsync(await SeenAgainAsync(r, await sending), HttpStatusCode.OK);
            Assert.True(Status(state) is "accepted" or "accepted_with_warning", $"{label}：中途データの送信が受理にならない：{state.ToJsonString()}");
            await AssertNoUnmarkedCancelledVersionAsync(r, SubmissionIdOf(state), v, label);
        }
    }

    private async Task ForceSettledAsync(Ready467 r)
    {
        await using var admin = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand("""
            WITH last AS (SELECT sequence, to_status FROM reception.encounter_status_change WHERE tenant_id = @t AND encounter_id = @e ORDER BY sequence DESC LIMIT 1),
            ins AS (
              INSERT INTO reception.encounter_status_change (id, tenant_id, encounter_id, sequence, from_status, to_status, cause, reason, source_id, changed_at, changed_by)
              SELECT gen_random_uuid(), @t, @e, sequence + 1, to_status, 'settled', 'settlement_confirmed', NULL, gen_random_uuid(), now(), @by FROM last
              RETURNING sequence, changed_at)
            UPDATE reception.encounter_state st SET status = 'settled', last_sequence = ins.sequence, updated_at = ins.changed_at
            FROM ins WHERE st.tenant_id = @t AND st.encounter_id = @e
            """, admin);
        command.Parameters.AddWithValue("t", r.S.Tenant.Id);
        command.Parameters.AddWithValue("e", Guid.Parse(r.EncounterId));
        command.Parameters.AddWithValue("by", r.S.ClerkStaffId);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
    }
}
