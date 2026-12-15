using System.Net;
using System.Text.Json.Nodes;

using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #467（BL-4b）の受入試験：病名を中途データに入れる（設計メモ billing-medical-data.md 3節の1、4.1・4.3、6.1 の手順8、diseases.md 4.3・4.4）。
/// 受入条件1（病名の明細の表と送信の内容）、2（確定した版だけ。下書き・代行入力の未確定は送らない）、3（処方と病名を1回の送信にまとめ、同じ日の2回目を作らない）、
/// PM の申し送り (i)〜(iii)（<see cref="Issue467Base"/>）。HZ-106・HZ-107・HZ-111。
/// 並び：正常（zero・receipt_system・病名だけ）→ 確定した版だけ → 1回の送信 → 患者・医療機関の取り違え → 送り直しで中身が変わらない
/// → 送った後に変わった印 → 削除と新しい世代 → 下見 → 権限・ログ → 一部だけ登録。
/// </summary>
public sealed class Issue467SendTests : Issue467Base
{
    // ======================= 正常（受入条件1・3） =======================

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task BL4b_AC1_AC3_zero_owner_sends_the_prescription_and_the_finalized_diseases_in_one_submission_and_the_rows_copy_each_version()
    {
        var r = await Ready467Async(diseases: dm => [T2dmPrimary(dm), HtnSuspected(dm), UncodedCured()]);
        var listed = await ListForBillingAsync(r.S.Tenant, r.EncounterId);
        Assert.Equal(3, listed.Count);

        var submissionId = await SendMdIdAsync(r);

        // 1回の送信：送信の行1つ、試行1つ、部品の呼び出し1回（処方と病名を別々に送らない。3節の1）
        Assert.Equal(1, CallsOf("SubmitMedicalDataAsync"));
        Assert.Equal(1, await MdSubmissionsAsync(r.S.Tenant));
        Assert.Single(await MdLedgerAsync(submissionId));
        Assert.Equal((1, 3), await ItemCountsAsync(r.EncounterId)); // 件数と明細の行の数が合う（4.1）
        Assert.Single(await DrugItemRowsAsync(r.EncounterId));

        // 病名の明細：送った時点の ListAsync の版の集まりと同じ（PM の申し送り (i)）。各列は版の値の写し（4.3）
        var rows = await DiseaseItemRowsAsync(r.EncounterId);
        Assert.Equal(listed.Select(x => x.VersionId.Value).Order().ToArray(), rows.Select(x => x.VersionId).Order().ToArray());
        Assert.Equal([1, 2, 3], rows.Select(x => x.ItemNo).Order().ToArray());
        Assert.All(rows, row => Assert.Equal(listed.Single(x => x.VersionId.Value == row.VersionId).DiseaseId.Value, row.DiseaseId));

        var t2dm = rows.Single(x => x.ClaimCode == T2dmClaim);
        Assert.Equal(Guid.Parse(r.Diseases[0].VersionId), t2dm.VersionId);
        Assert.Null(t2dm.Name); // コード化した病名は名前を持たない（4.3：未コード化のときだけ非NULL）
        Assert.Equal(["9101", "9103"], t2dm.ModifierCodes); // 修飾語の並びの順
        Assert.Equal((new DateOnly(2025, 4, 1), false, true, "none", (DateOnly?)null), (t2dm.StartedOn, t2dm.Suspected, t2dm.Primary, t2dm.Outcome, t2dm.OutcomeOn));

        var htn = rows.Single(x => x.ClaimCode == HtnClaim);
        Assert.Equal((new DateOnly(2025, 5, 10), true, false), (htn.StartedOn, htn.Suspected, htn.Primary));
        Assert.Empty(htn.ModifierCodes);

        var uncoded = rows.Single(x => x.ClaimCode == UncodedClaim);
        Assert.Equal(UncodedName, uncoded.Name);
        Assert.Equal(("cured", (DateOnly?)new DateOnly(2025, 6, 20)), (uncoded.Outcome, uncoded.OutcomeOn));

        // 模擬の相手には1件の中途データとして、薬と病名がまとめて届く
        var received = Assert.Single(Md().Received(r.S.Tenant.Id));
        foreach (var value in new[] { ClaimA, T2dmClaim, HtnClaim, UncodedClaim, "9101", "9103", UncodedName }) Assert.Contains(value, received);
        Assert.Equal(1, await CountAuditAsync(r.S.Tenant, "billing_link.medical_data_submitted", r.PatientId));
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task BL4b_AC1_AC3_receipt_system_owner_sends_diseases_with_the_prescription_once_and_marks_the_receipt_visit_once()
    {
        var r = await Ready467Async(ReceiptSystemOwner);

        await SendMdIdAsync(r);

        Assert.Equal(1, CallsOf("SubmitMedicalDataAsync"));
        Assert.Equal((1, 2), await ItemCountsAsync(r.EncounterId));
        Assert.Equal(await ListedVersionIdsAsync(r.S.Tenant, r.EncounterId), (await DiseaseItemRowsAsync(r.EncounterId)).Select(x => x.VersionId).Order().ToArray());
        Assert.Equal("awaiting_billing", (string?)(await GetEncounterAsync(r.S.Clerk, r.EncounterId))["status"]);
        Assert.Equal(1, Md().Marks(r.S.Tenant.Id)); // 印も1回（病名の分の2回目を作らない）
        Assert.Single(Md().Received(r.S.Tenant.Id));
    }

    [Theory]
    [Trait("Req", "REQ-501-1")]
    [InlineData("zero")]
    [InlineData("receipt_system")]
    public async Task BL4b_AC1_an_encounter_with_diseases_and_no_prescription_is_sent_with_only_disease_items_and_is_not_medical_data_empty(string owner)
    {
        var r = await Ready467Async(owner, prescriptions: _ => []);

        await SendMdIdAsync(r);

        Assert.Equal((0, 2), await ItemCountsAsync(r.EncounterId));
        Assert.Empty(await DrugItemRowsAsync(r.EncounterId));
        Assert.Equal(2, (await DiseaseItemRowsAsync(r.EncounterId)).Count);
        var received = Assert.Single(Md().Received(r.S.Tenant.Id));
        Assert.Contains(T2dmClaim, received);
        Assert.Contains(HtnClaim, received);
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    public async Task BL4b_AC1_an_encounter_with_neither_prescription_nor_disease_is_still_409_medical_data_empty()
    {
        var r = await Ready467Async(prescriptions: _ => [], diseases: _ => []);
        var before = await MdWrittenAsync(r.S.Tenant);

        await AssertStatusAsync(await SendMdAsync(r.R), HttpStatusCode.Conflict, "medical-data-empty");

        Assert.Equal(before, await MdWrittenAsync(r.S.Tenant));
        Assert.Equal(0, await DiseaseItemsAsync(r.S.Tenant));
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync"));
    }

    // ======================= 確定した版だけ（受入条件2） =======================

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task BL4b_AC2_only_versions_finalized_on_this_encounter_are_sent_not_those_of_an_earlier_encounter_and_only_the_latest_per_disease()
    {
        // 受付 E1（同じ患者・同じ日、会計連携に送らない）で A（2型糖尿病）と B（本態性高血圧症）を付ける
        var s = await SetUpReceptionAsync();
        var dm = await SeedDiseaseMasterAsync(s.Tenant);
        var number = NewNumber();
        var p = await PatientAsync(s, 1, number);
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p.PatientId, s));
        var (a, a1) = await AddDiseaseOkAsync(s, e1, p.PatientId, T2dmPrimary(dm));
        var (b, b1) = await AddDiseaseOkAsync(s, e1, p.PatientId, HtnSuspected(dm));

        // 受付 E2：A に転帰を付け（A の版2）、C（急性上気道炎）を付けて同じ E2 で疑いの印を変え、開始日を訂正する（C の版3だけ）
        string? a2 = null, c3 = null;
        var r = await Ready467Async(setup: s, patient: (p.PatientId, number), sameDayReason: "架空の理由：試験の再受付",
            diseases: x => [DiseaseBody(Coded(x, Uri), startedOn: "2025-09-01")],
            onEncounter: async (ss, x, pid, e2, added) =>
            {
                a2 = await ChangeDiseaseOkAsync(ss, a, pid, e2, a1, "outcome",
                    DiseaseBody(Coded(x, T2dm), [Mod(x, ModAcute), Mod(x, ModPostOp)], primary: true, outcome: "discontinued", outcomeOn: "2025-10-01"));
                var (c, c1) = added[0];
                var c2 = await ChangeDiseaseOkAsync(ss, c, pid, e2, c1, "updated", DiseaseBody(Coded(x, Uri), startedOn: "2025-09-01", suspected: true));
                c3 = await ChangeDiseaseOkAsync(ss, c, pid, e2, c2, "corrected", DiseaseBody(Coded(x, Uri), startedOn: "2025-09-03"));
            });

        await SendMdIdAsync(r);

        var rows = await DiseaseItemRowsAsync(r.EncounterId);
        Assert.Equal(new[] { Guid.Parse(a2!), Guid.Parse(c3!) }.Order().ToArray(), rows.Select(x => x.VersionId).Order().ToArray());
        Assert.Equal(await ListedVersionIdsAsync(s.Tenant, r.EncounterId), rows.Select(x => x.VersionId).Order().ToArray()); // (i)
        Assert.DoesNotContain(rows, x => x.VersionId == Guid.Parse(a1) || x.VersionId == Guid.Parse(b1) || x.DiseaseId == Guid.Parse(b));
        Assert.Equal(("discontinued", (DateOnly?)new DateOnly(2025, 10, 1)), (rows.Single(x => x.ClaimCode == T2dmClaim).Outcome, rows.Single(x => x.ClaimCode == T2dmClaim).OutcomeOn));
        Assert.Equal(new DateOnly(2025, 9, 3), rows.Single(x => x.ClaimCode == UriClaim).StartedOn);
        Assert.DoesNotContain(HtnClaim, Assert.Single(Md().Received(s.Tenant.Id))); // 前の受付の病名を毎回送らない
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Req", "REQ-307")]
    [Trait("Hazard", "HZ-111")]
    public async Task BL4b_AC2_a_disease_content_without_a_finalized_version_like_an_unconfirmed_proxy_entry_is_neither_sent_nor_previewed()
    {
        const string pending = "架空の未確定病名";
        var r = await Ready467Async(onEncounter: (s, _, pid, e, _) => PlaceUnfinalizedDiseaseAsync(s, pid, e, pending));

        var preview = await PreviewAsync(r.S.Clerk, r.EncounterId);
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.DoesNotContain(pending, await preview.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        await SendMdIdAsync(r);

        Assert.Equal((1, 2), await ItemCountsAsync(r.EncounterId));
        Assert.DoesNotContain(await DiseaseItemRowsAsync(r.EncounterId), x => x.Name == pending);
        Assert.DoesNotContain(pending, Assert.Single(Md().Received(r.S.Tenant.Id)));
    }

    // ======================= 1回の送信・同じ日の2回目を作らない（受入条件3） =======================

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL4b_AC3_after_the_combined_submission_a_new_key_is_409_already_submitted_and_the_same_key_returns_the_state_without_a_second_send()
    {
        var r = await Ready467Async(prescriptions: _ => []);
        var key = Guid.NewGuid();
        var first = SubmissionIdOf(await SendMdOkAsync(r.R, key));
        var written = await MdWrittenAsync(r.S.Tenant);
        var diseaseRows = await DiseaseItemsAsync(r.S.Tenant);

        await AssertStatusAsync(await SendMdAsync(r.R), HttpStatusCode.Conflict, "already-submitted");
        var again = await SendMdOkAsync(r.R, key);

        Assert.Equal(first, SubmissionIdOf(again));
        Assert.Equal("accepted", Status(again));
        Assert.Equal(written, await MdWrittenAsync(r.S.Tenant));
        Assert.Equal(diseaseRows, await DiseaseItemsAsync(r.S.Tenant));
        Assert.Equal(1, CallsOf("SubmitMedicalDataAsync"));
        Assert.Equal(1, Md().LiveCount(r.S.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL4b_AC3_two_concurrent_sends_of_one_encounter_with_diseases_make_one_submission_and_one_delivery()
    {
        var r = await Ready467Async();

        var responses = await Task.WhenAll(SendMdAsync(r.R), SendMdAsync(r.R));

        Assert.Equal(1, responses.Count(x => x.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, responses.Count(x => x.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(1, await MdSubmissionsAsync(r.S.Tenant));
        Assert.Equal(2, await DiseaseItemsAsync(r.S.Tenant));
        Assert.Equal(1, CallsOf("SubmitMedicalDataAsync"));
        Assert.Single(Md().Received(r.S.Tenant.Id));
    }

    // ======================= 患者・医療機関の取り違え =======================

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task BL4b_a_send_naming_another_patient_on_a_disease_only_encounter_is_409_record_context_mismatch_and_nothing_is_asked_or_written()
    {
        var r = await Ready467Async(prescriptions: _ => []);
        var other = await PatientAsync(r.S, 2, NewNumber());
        var before = await MdWrittenAsync(r.S.Tenant);

        await AssertStatusAsync(await SendMdAsync(r.S.Clerk, r.EncounterId, other.PatientId), HttpStatusCode.Conflict, "record-context-mismatch");

        Assert.Equal(before, await MdWrittenAsync(r.S.Tenant));
        Assert.Equal(0, await DiseaseItemsAsync(r.S.Tenant));
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync") + CallsOf("FindMedicalDataAsync"));
    }

    [Fact]
    [Trait("Req", "NFR-012")]
    public async Task BL4b_another_clinic_can_neither_send_nor_preview_the_diseases_of_this_clinics_encounter()
    {
        var a = await Ready467Async(prescriptions: _ => []);
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");

        var send = await SendMdAsync(b.Clerk, a.EncounterId, a.PatientId);
        var preview = await PreviewAsync(b.Clerk, a.EncounterId);

        Assert.Equal(HttpStatusCode.NotFound, send.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, preview.StatusCode);
        var text = await preview.Content.ReadAsStringAsync(Ct) + await send.Content.ReadAsStringAsync(Ct);
        foreach (var word in new[] { T2dmName, HtnName, T2dmClaim, HtnClaim }) Assert.DoesNotContain(word, text, StringComparison.Ordinal);
        Assert.Equal(0, await DiseaseItemsAsync(a.S.Tenant));
        Assert.Equal(0, await DiseaseItemsAsync(b.Tenant));
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync"));
    }

    // ======================= 送り直しで中身が変わらない（4.3、diseases.md 12節の未決3） =======================

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-111")]
    public async Task BL4b_a_resend_sends_the_same_disease_items_even_after_a_later_encounter_gave_the_disease_an_outcome()
    {
        var r = await Ready467Async(prescriptions: _ => [], diseases: dm => [HtnSuspected(dm)]);
        var (htn, htn1) = r.Diseases[0];
        Respond("SubmitMedicalDataAsync", "NotDelivered");
        var state = await SendMdOkAsync(r.R);
        // 届かなかった送信は「未送信（前回届かなかった）」で表す（REQ-503-1。"not_delivered" は状態ではなく試みの結果）
        Assert.Equal("not_submitted", Status(state));
        Assert.True((bool)state["previousAttemptNotDelivered"]!);
        Assert.Equal("not_delivered", (string)state["lastAttempt"]!["outcome"]!);
        var submissionId = SubmissionIdOf(state);
        var rowsBefore = await DiseaseItemRowsAsync(r.EncounterId);

        // 後の受付 E2 で、同じ病名に転帰を付ける（E1 の版は IsCurrent = false になるが、E1 の集まりは変わらない。diseases.md 4.4）
        var e2 = await CreateOkAsync(r.S.Clerk, CreateBody(r.PatientId, r.S, sameDayReason: "架空の理由：試験の再受付"));
        await ChangeDiseaseOkAsync(r.S, htn, r.PatientId, e2, htn1, "outcome",
            DiseaseBody(Coded(r.DM, Htn), startedOn: "2025-05-10", suspected: true, outcome: "discontinued", outcomeOn: "2025-10-01"));
        Assert.False((await ListForBillingAsync(r.S.Tenant, r.EncounterId)).Single().IsCurrent);

        var resent = await StateAsync(await ResendAsync(r.S.Clerk, submissionId, r.PatientId, r.EncounterId), HttpStatusCode.OK);

        Assert.Equal("accepted", Status(resent)); // E1 の集まりは変わっていないので、送り直しは止まらない（12.8：IsCurrent を比べない）
        Assert.Equal(rowsBefore, await DiseaseItemRowsAsync(r.EncounterId)); // 明細の行はそのまま
        var received = Assert.Single(Md().Received(r.S.Tenant.Id));
        Assert.Contains(HtnClaim, received);
        Assert.DoesNotContain(received, x => x.Contains("Discontinued", StringComparison.OrdinalIgnoreCase) || x.Contains("2025-10-01", StringComparison.Ordinal));
        Assert.Equal(2, CallsOf("SubmitMedicalDataAsync"));
    }

    [Fact]
    [Trait("Req", "REQ-505-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task BL4b_PM_ii_a_same_generation_resend_after_a_new_disease_version_on_this_encounter_is_409_source_changed_since_submission()
    {
        var r = await Ready467Async(diseases: dm => [HtnSuspected(dm)]);
        Respond("SubmitMedicalDataAsync", "NotDelivered");
        var submissionId = SubmissionIdOf(await SendMdOkAsync(r.R));
        await AddDiseaseVersionByAdminAsync(r.Diseases[0].DiseaseId, r.EncounterId);
        var before = await MdWrittenAsync(r.S.Tenant);

        await AssertStatusAsync(await ResendAsync(r.S.Clerk, submissionId, r.PatientId, r.EncounterId), HttpStatusCode.Conflict, "source-changed-since-submission");

        Assert.Equal(before, await MdWrittenAsync(r.S.Tenant));
        Assert.Equal(1, CallsOf("SubmitMedicalDataAsync"));
    }

    // ======================= 送った後に変わった印（billing-link-m3.md 12.3。PM の申し送り (ii)） =======================

    [Theory]
    [Trait("Req", "REQ-505-1")]
    [Trait("Hazard", "HZ-111")]
    [InlineData("zero")]
    [InlineData("receipt_system")]
    public async Task BL4b_PM_ii_after_sending_a_new_disease_version_on_this_encounter_marks_the_diseases_part(string owner)
    {
        var r = await Ready467Async(owner, diseases: dm => [HtnSuspected(dm)]);
        await SendMdIdAsync(r);
        AssertParts(await ChangedPartsAsync(r.R4), "送った直後");

        await AddDiseaseVersionByAdminAsync(r.Diseases[0].DiseaseId, r.EncounterId);

        AssertParts(await ChangedPartsAsync(r.R4), "その受付の病名の版が増えた", "diseases");
    }

    [Fact]
    [Trait("Req", "REQ-505-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task BL4b_PM_ii_a_change_of_the_disease_on_a_later_encounter_does_not_mark_the_sent_encounter()
    {
        var r = await Ready467Async(diseases: dm => [HtnSuspected(dm)]);
        await SendMdIdAsync(r);
        var e2 = await CreateOkAsync(r.S.Clerk, CreateBody(r.PatientId, r.S, sameDayReason: "架空の理由：試験の再受付"));
        await ChangeDiseaseOkAsync(r.S, r.Diseases[0].DiseaseId, r.PatientId, e2, r.Diseases[0].VersionId, "outcome",
            DiseaseBody(Coded(r.DM, Htn), startedOn: "2025-05-10", suspected: true, outcome: "cured", outcomeOn: "2025-10-01"));

        AssertParts(await ChangedPartsAsync(r.R4), "後の受付で病名を変えた（IsCurrent は比べない。12.8）");
    }

    // ======================= 削除と新しい世代（PM の申し送り (iii)） =======================

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-111")]
    public async Task BL4b_PM_iii_a_disease_only_submission_can_be_deleted_and_resent_as_a_new_generation_with_the_same_disease_versions()
    {
        var r = await Ready467Async(prescriptions: _ => []);
        var first = await SendMdIdAsync(r);

        var deletion = await DeleteMdAsync(r.R4, first);
        Assert.True(deletion.StatusCode == HttpStatusCode.OK, $"病名だけの中途データの削除が {(int)deletion.StatusCode}（送り直す中身（病名）があるので止めない）：{await deletion.Content.ReadAsStringAsync(Ct)}");
        Assert.Equal("deleted", await DeletionStatusAsync(r.R4));

        var replaced = await StateAsync(await ReplaceMdAsync(r.R4, first), HttpStatusCode.OK);

        Assert.Equal("accepted", Status(replaced));
        var rows = await DiseaseItemRowsAsync(r.EncounterId);
        Assert.Equal(2, rows.Count(x => x.Generation == 1));
        Assert.Equal(rows.Where(x => x.Generation == 1).Select(x => x.VersionId).Order(), rows.Where(x => x.Generation == 2).Select(x => x.VersionId).Order());
        Assert.Equal(1, Md().LiveCount(r.S.Tenant.Id));
    }

    // ======================= 下見（6.1、diseases.md 7.2） =======================

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Req", "REQ-401")]
    public async Task BL4b_AC1_the_preview_shows_the_disease_items_flags_the_uncoded_one_and_writes_and_asks_nothing()
    {
        var r = await Ready467Async(prescriptions: _ => [], diseases: dm => [T2dmPrimary(dm), UncodedCured()]);
        var before = await MdWrittenAsync(r.S.Tenant);

        var response = await PreviewAsync(r.S.Clerk, r.EncounterId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var preview = (await JsonOf(response))!;
        Assert.Equal(r.PatientId, (string?)preview["patientId"]);
        var diseases = preview["diseases"]?.AsArray() ?? throw new Xunit.Sdk.XunitException($"下見に diseases がない（推測 (P2)）：{preview.ToJsonString()}");
        Assert.Equal(2, diseases.Count);
        var versionIds = r.Diseases.Select(x => x.VersionId).Order().ToArray();
        Assert.Equal(versionIds, diseases.Select(x => (string)x!["versionId"]!).Order().ToArray());
        var uncoded = diseases.Single(x => (string?)x!["claimCode"] == UncodedClaim)!;
        Assert.False((bool)uncoded["coded"]!); // マスタにない病名と分かる（diseases.md 7.2）
        Assert.Equal(UncodedName, (string?)uncoded["name"]);
        Assert.True((bool)diseases.Single(x => (string?)x!["claimCode"] == T2dmClaim)!["coded"]!);
        var blockers = preview["blockers"]?.AsArray().Select(x => (string?)(x is JsonObject o ? o["code"] : x)).ToArray() ?? [];
        Assert.DoesNotContain("medical-data-empty", blockers); // 病名だけでも送れる

        Assert.Equal(before, await MdWrittenAsync(r.S.Tenant));
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync") + CallsOf("FindMedicalDataAsync"));
    }

    // ======================= 権限・ログ =======================

    [Theory]
    [Trait("Req", "REQ-701")]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Admin)]
    public async Task BL4b_staff_without_billing_operate_view_cannot_see_the_disease_items_in_the_preview_and_cannot_send(Role role)
    {
        var r = await Ready467Async(prescriptions: _ => []);
        var user = await LoginAsync(r.S.Tenant, "test-user-16", "架空 職員", role);

        var preview = await PreviewAsync(user, r.EncounterId);
        var send = await SendMdAsync(user, r.EncounterId, r.PatientId);

        Assert.Equal(HttpStatusCode.Forbidden, preview.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, send.StatusCode);
        var text = await preview.Content.ReadAsStringAsync(Ct);
        foreach (var word in new[] { T2dmName, HtnName, T2dmClaim, HtnClaim }) Assert.DoesNotContain(word, text, StringComparison.Ordinal);
        Assert.Equal(0, await DiseaseItemsAsync(r.S.Tenant));
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync"));
    }

    [Fact]
    [Trait("Req", "REQ-501-6")]
    public async Task BL4b_logs_and_audit_carry_no_disease_name_or_disease_claim_code()
    {
        var r = await Ready467Async(prescriptions: _ => [], diseases: dm => [T2dmPrimary(dm), UncodedCured()]);
        _ = await PreviewAsync(r.S.Clerk, r.EncounterId);
        await SendMdIdAsync(r);

        var words = new[] { UncodedName, T2dmClaim, UncodedClaim, "9101", "9103" };
        AssertNoWordInLogs(words);
        foreach (var (_, _, text) in LevelLog.Lines)
            foreach (var word in words) IdentifierNoise.AssertDoesNotContainOutsideIds(word, text, "ログ");
        foreach (var word in new[] { UncodedName, T2dmClaim, UncodedClaim }) Assert.False(await AuditRowsContainAsync(r.S.Tenant, word), $"監査に {word} が出ている");
    }

    // ======================= 一部だけ登録（5.2 の (d)、6.3） =======================

    [Fact]
    [Trait("Req", "REQ-503-7")]
    public async Task BL4b_AC4_when_only_the_diseases_remain_on_the_other_side_the_state_is_partial_with_diseases_and_it_is_not_resent()
    {
        var s = await SetUpReceptionAsync();
        var today = await DbTodayAsync();
        var r = await Ready467Async(setup: s, number: FaultNumber(s.Tenant.Id, "MedicalDataPartialDiseasesOnly", today)); // 推測 (P3)

        var state = await SendMdOkAsync(r.R);

        Assert.Equal("partial", Status(state));
        Assert.Equal(["diseases"], (StateOf(state)["partialRegistered"] ?? state["partialRegistered"])!.AsArray().Select(x => (string)x!).ToArray());
        var id = SubmissionIdOf(state);
        await AssertStatusAsync(await ResendAsync(r.S.Clerk, id, r.PatientId, r.EncounterId), HttpStatusCode.Conflict, "partial-needs-manual-fix");
        await AssertStatusAsync(await InquireAsync(r.S.Clerk, id, r.PatientId, r.EncounterId), HttpStatusCode.Conflict, "partial-needs-manual-fix");
        Assert.Equal(1, CallsOf("SubmitMedicalDataAsync"));
    }
}
