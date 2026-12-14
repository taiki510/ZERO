using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 病名の取消（REQ-406）と、看護師・管理栄養士の病名の読み（REQ-407）の受入試験（#470、リスクA）。実装より先に qa が書いた。
/// 設計は docs/specs/diseases.md 15節と ADR-0048。名前の DZ-xx は 15.12 の番号。
/// 並び：取消の正常（DZ-32）→ 入力の不正（DZ-32）→ 取消の後（DZ-33）→ 二度送る（DZ-34）→ 患者・受付の照合と受付の状態（DZ-35）→ 権限（DZ-36）
/// → 取消した病名が読みから外れる（DZ-37・DZ-38）→ 受付の取消（DZ-39）→ 取消の前の読み（DZ-45）→ 看護師・管理栄養士の読み（DZ-46）
/// → 医療機関の分離 → 監査とログ（DZ-44）→ 途中で止まった場合。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue470DiseaseCancelAcceptanceTests : Issue470DiseaseCancelBase
{
    // ---------- DZ-32：取消の正常と入力の不正（REQ-406 の1・2） ----------

    [Fact]
    [Trait("Req", "REQ-406-1")]
    [Trait("Req", "REQ-406-2")]
    [Trait("Hazard", "HZ-125")]
    public async Task DZ32_REQ406_1_2_cancelling_with_a_reason_and_cause_adds_one_cancellation_row_and_every_version_content_and_modifier_stays_the_same()
    {
        var (s, m, p, e) = await OneDiseaseEncounterAsync();
        var (d, v1) = await AddDiseaseOkAsync(s.Physician, e, p, Disease(Coded(m, T2dm), [Mod(m, ModAcute), Mod(m, ModPostOp)]));
        var v2 = await ChangeDiseaseOkAsync(s.Physician, d, p, e, v1, "updated", Disease(Coded(m, T2dm), [Mod(m, ModAcute), Mod(m, ModPostOp)], primary: true));
        var before = await AllVersionFingerprintsAsync(d);
        var rowsBefore = await DiseaseRowsOfPatientAsync(p);

        var result = await CancelDiseaseOkAsync(s.Physician, d, p, e, v2, "mixup");

        Assert.Equal(d, (string)result["diseaseId"]!);
        Assert.Equal("mixup", (string)result["cause"]!);
        Assert.Equal(e, (string)result["encounterId"]!);
        Assert.NotNull(result["cancelledAt"]);
        Assert.Equal(0, (int)result["sentEncounterCount"]!);
        var row = await CancellationRowAsync(d);
        Assert.NotNull(row);
        Assert.Equal(Guid.Parse(p), row.PatientId);
        Assert.Equal(Guid.Parse(v2), row.CancelledVersionId);
        Assert.Equal(2, row.CancelledVersionNumber);
        Assert.Equal(Guid.Parse(e), row.EncounterId);
        Assert.Equal(("mixup", CancelReason), (row.Cause, row.Reason));
        Assert.Equal(s.PhysicianStaff.StaffId, row.CancelledBy);

        Assert.Equal(before, await AllVersionFingerprintsAsync(d)); // 版・中身・修飾語は書き換えない
        Assert.Equal(rowsBefore, await DiseaseRowsOfPatientAsync(p)); // 版を足さない（取消は別の表）
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "disease.cancelled", p));
    }

    [Theory]
    [Trait("Req", "REQ-406-1")]
    [InlineData("mixup", null, "cancel-reason-required")]
    [InlineData("mixup", "", "cancel-reason-required")]
    [InlineData("mixup", "   ", "cancel-reason-required")]
    [InlineData("mixup", "　　", "cancel-reason-required")] // 全角の空白だけ
    [InlineData("other", "TOO_LONG", "cancel-reason-too-long")]
    [InlineData("wrong_patient", CancelReason, "invalid-cancel-cause")]
    [InlineData("", CancelReason, "invalid-cancel-cause")]
    public async Task DZ32_REQ406_1_a_missing_blank_or_too_long_reason_or_an_unknown_cause_is_400_and_writes_nothing(string cause, string? reason, string problem)
    {
        var (s, m, p, e) = await OneDiseaseEncounterAsync();
        var (d, v1) = await AddDiseaseOkAsync(s.Physician, e, p, Disease(Coded(m, T2dm)));
        var before = await DiseaseRowsOfPatientAsync(p);
        if (reason == "TOO_LONG") reason = new string('あ', 501);

        var response = await CancelDiseaseAsync(s.Physician, d, p, e, v1, cause, reason);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ProblemOf(problem), await ProblemTypeAsync(response));
        Assert.Equal(0, await CancellationRowsAsync(s.Tenant));
        Assert.Equal(before, await DiseaseRowsOfPatientAsync(p));
        Assert.Contains(d, CurrentIds(await ListDiseasesOkAsync(s.Physician, e)));
    }

    [Fact]
    [Trait("Req", "REQ-406-1")]
    public async Task DZ32_REQ406_1_a_reason_of_exactly_500_characters_is_accepted_and_an_unknown_field_or_a_malformed_id_is_400()
    {
        var (s, m, p, e) = await OneDiseaseEncounterAsync();
        var (d1, v1) = await AddDiseaseOkAsync(s.Physician, e, p, Disease(Coded(m, T2dm)));
        var (d2, v2) = await AddDiseaseOkAsync(s.Physician, e, p, Disease(Coded(m, Htn)));

        var unknown = CancelBody(p, e, v1);
        unknown["patientName"] = "架空　太郎";
        Assert.Equal(HttpStatusCode.BadRequest, (await CancelDiseaseAsync(s.Physician, d1, unknown)).StatusCode);
        var malformed = CancelBody(p, e, v1);
        malformed["versionId"] = "not-a-guid";
        Assert.Equal(HttpStatusCode.BadRequest, (await CancelDiseaseAsync(s.Physician, d1, malformed)).StatusCode);
        var missing = CancelBody(p, e, v1);
        missing.Remove("encounterId");
        Assert.Equal(HttpStatusCode.BadRequest, (await CancelDiseaseAsync(s.Physician, d1, missing)).StatusCode);
        Assert.Equal(0, await CancellationRowsAsync(s.Tenant));

        await CancelDiseaseOkAsync(s.Physician, d2, p, e, v2, "other", new string('い', 500));
        Assert.Equal(1, await CancellationRowsAsync(s.Tenant));
    }

    // ---------- DZ-33：取消の後・古い画面から（REQ-406 の3・4） ----------

    [Fact]
    [Trait("Req", "REQ-406-3")]
    [Trait("Hazard", "HZ-152")]
    public async Task DZ33_REQ406_3_after_cancelling_outcome_update_and_correction_are_409_disease_cancelled_and_a_second_cancel_is_409_disease_already_cancelled()
    {
        var (s, m, p, e) = await OneDiseaseEncounterAsync();
        var (d, v1) = await AddDiseaseOkAsync(s.Physician, e, p, Disease(Coded(m, T2dm)));
        await CancelDiseaseOkAsync(s.Physician, d, p, e, v1);

        foreach (var (kind, disease, reason) in new (string, JsonObject, string?)[]
                 {
                     ("outcome", Disease(Coded(m, T2dm), outcome: Outcome("cured", OutcomeDay)), null),
                     ("updated", Disease(Coded(m, T2dm), primary: true), null),
                     ("corrected", Disease(Coded(m, Htn)), "架空の訂正理由"),
                 })
        {
            var response = await ChangeDiseaseAsync(s.Physician, d, ChangeBody(p, e, v1, kind, disease, reason));
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(ProblemOf("disease-cancelled"), await ProblemTypeAsync(response));
        }

        var again = await CancelDiseaseAsync(s.Physician, d, p, e, v1, "other", "架空の理由：二度目");
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(ProblemOf("disease-already-cancelled"), await ProblemTypeAsync(again));
        Assert.DoesNotContain(s.PhysicianStaff.StaffId.ToString(), await again.Content.ReadAsStringAsync(Ct), StringComparison.OrdinalIgnoreCase); // 取消の職員を返さない

        Assert.Equal(1, await VersionsOfDiseaseAsync(d));
        Assert.Equal(1, await CancellationRowsOfDiseaseAsync(d));
        var row = await CancellationRowAsync(d);
        Assert.Equal(("mixup", CancelReason), (row!.Cause, row.Reason)); // 2回目で書き換わらない
    }

    [Fact]
    [Trait("Req", "REQ-406-4")]
    [Trait("Hazard", "HZ-125")]
    public async Task DZ33_REQ406_4_cancelling_from_an_old_version_after_another_tab_added_an_outcome_is_409_disease_version_conflict_with_only_the_current_version()
    {
        var (s, m, p, e) = await OneDiseaseEncounterAsync();
        var (d, v1) = await AddDiseaseOkAsync(s.Physician, e, p, Disease(Uncoded("秘匿架空病名甲")));
        var v2 = await ChangeDiseaseOkAsync(s.Physician, d, p, e, v1, "outcome", Disease(Uncoded("秘匿架空病名甲"), outcome: Outcome("cured", OutcomeDay)));

        var stale = await CancelDiseaseAsync(s.Physician, d, p, e, v1);

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(ProblemOf("disease-version-conflict"), await ProblemTypeAsync(stale));
        var text = await stale.Content.ReadAsStringAsync(Ct);
        Assert.Contains(v2, text, StringComparison.OrdinalIgnoreCase); // 今の版の ID（C1）
        Assert.DoesNotContain("秘匿架空病名甲", text, StringComparison.Ordinal); // 中身は返さない
        Assert.Equal(0, await CancellationRowsAsync(s.Tenant));

        await CancelDiseaseOkAsync(s.Physician, d, p, e, v2); // 今の版からは取消せる
        Assert.Equal(2, (await CancellationRowAsync(d))!.CancelledVersionNumber);
    }

    // ---------- DZ-34：二度送る（REQ-406 の5） ----------

    [Fact]
    [Trait("Req", "REQ-406-5")]
    public async Task DZ34_REQ406_5_the_same_cancel_sent_twice_makes_one_cancellation_and_returns_the_same_cancelled_at()
    {
        var (s, m, p, e) = await OneDiseaseEncounterAsync();
        var (d, v1) = await AddDiseaseOkAsync(s.Physician, e, p, Disease(Coded(m, T2dm)));
        var key = Guid.NewGuid();

        var first = await CancelDiseaseAsync(s.Physician, d, p, e, v1, "other", "架空の理由：二重に付けた", key);
        var second = await CancelDiseaseAsync(s.Physician, d, p, e, v1, "other", "架空の理由：二重に付けた", key);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal((string)(await JsonOf(first))!["cancelledAt"]!, (string)(await JsonOf(second))!["cancelledAt"]!);
        Assert.Equal(1, await CancellationRowsAsync(s.Tenant));
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "disease.cancelled", p));
    }

    [Fact]
    [Trait("Req", "REQ-406-5")]
    [Trait("Hazard", "HZ-125")]
    public async Task DZ34_REQ406_5_reusing_a_request_id_for_another_disease_or_another_patients_disease_is_409_request_id_reused_without_the_first_ids()
    {
        var (s, m, p1, e1, p2, e2) = await TwoDiseasePatientsAsync();
        var (d1, v1) = await AddDiseaseOkAsync(s.Physician, e1, p1, Disease(Coded(m, T2dm)));
        var (d1b, v1b) = await AddDiseaseOkAsync(s.Physician, e1, p1, Disease(Coded(m, Htn)));
        var (d2, v2) = await AddDiseaseOkAsync(s.Physician, e2, p2, Disease(Coded(m, T2dm)));
        var key = Guid.NewGuid();
        await CancelDiseaseOkAsyncWithKey(s, d1, p1, e1, v1, key);

        foreach (var response in new[]
                 {
                     await CancelDiseaseAsync(s.Physician, d1b, p1, e1, v1b, requestId: key), // 同じ患者の別の病名
                     await CancelDiseaseAsync(s.Physician, d2, p2, e2, v2, requestId: key),   // 別の患者の病名
                     await CancelDiseaseAsync(s.Physician, d1, p1, e1, v1, "other", requestId: key), // 同じ病名で区分が違う
                 })
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(ProblemOf("request-id-reused"), await ProblemTypeAsync(response));
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain(d1, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(p1, text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(1, await CancellationRowsAsync(s.Tenant));
        Assert.Equal(0, await CancellationRowsOfDiseaseAsync(d2));
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "disease.cancelled", p2));
    }

    private static async Task CancelDiseaseOkAsyncWithKey(Setup s, string d, string p, string e, string v, Guid key)
    {
        var response = await CancelDiseaseAsync(s.Physician, d, p, e, v, requestId: key);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
    }

    // ---------- DZ-35：患者・受付の照合と受付の状態（REQ-406 の6・7） ----------

    [Fact]
    [Trait("Req", "REQ-406-6")]
    [Trait("Hazard", "HZ-125")]
    public async Task DZ35_REQ406_6_a_body_patient_encounter_or_version_of_another_patient_is_409_disease_context_mismatch_writes_nothing_and_leaves_a_denial()
    {
        var (s, m, p1, e1, p2, e2) = await TwoDiseasePatientsAsync();
        var (d1, v1) = await AddDiseaseOkAsync(s.Physician, e1, p1, Disease(Coded(m, T2dm)));
        var (d1b, v1b) = await AddDiseaseOkAsync(s.Physician, e1, p1, Disease(Coded(m, Htn)));
        var (d2, v2) = await AddDiseaseOkAsync(s.Physician, e2, p2, Disease(Coded(m, T2dm)));

        var cases = new (string What, string Disease, JsonObject Body)[]
        {
            ("本文の患者が病名・受付の患者と違う", d1, CancelBody(p2, e1, v1)),
            ("本文の患者は病名と同じだが、受付が別の患者", d1, CancelBody(p1, e2, v1)),
            ("本文の患者と受付は P2 だが、病名は P1", d1, CancelBody(p2, e2, v1)),
            ("版が別の患者の病名の版", d1, CancelBody(p1, e1, v2)),
            ("版が同じ患者の別の病名の版", d1, CancelBody(p1, e1, v1b)),
        };
        foreach (var (what, disease, body) in cases)
        {
            var denials = await CountDenialsAsync();
            var response = await CancelDiseaseAsync(s.Physician, disease, body);
            Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{what}：{(int)response.StatusCode}");
            Assert.Equal(ProblemOf("disease-context-mismatch"), await ProblemTypeAsync(response));
            Assert.Equal(denials + 1, await CountDenialsAsync());
        }

        Assert.Equal(0, await CancellationRowsAsync(s.Tenant));
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "disease.cancelled", p1));
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "disease.cancelled", p2));
        Assert.Equal(new[] { d1, d1b }.Order().ToArray(), CurrentIds(await ListDiseasesOkAsync(s.Physician, e1)).Order().ToArray());
        Assert.Contains(d2, CurrentIds(await ListDiseasesOkAsync(s.Physician, e2)));
        Assert.True(await CountAuditAsync(s.Tenant, "disease.context_mismatch", p1, "denied") + await CountAuditAsync(s.Tenant, "disease.context_mismatch", p2, "denied") >= cases.Length);
    }

    [Theory]
    [Trait("Req", "REQ-406-7")]
    [InlineData("accepted")]
    [InlineData("pre_examined")]
    [InlineData("in_examination")]
    [InlineData("examination_finished")]
    [InlineData("awaiting_billing")]
    [InlineData("settled")]
    public async Task DZ35_REQ406_7_a_disease_can_be_cancelled_from_an_encounter_of_the_same_patient_in_any_state_but_cancelled_and_the_operating_encounter_is_kept(string status)
    {
        var (s, m, p, e1) = await OneDiseaseEncounterAsync();
        var (d, v1) = await AddDiseaseOkAsync(s.Physician, e1, p, Disease(Coded(m, T2dm)));
        await FinishExaminationAsync(s, p, e1);
        var e2 = await NextEncounterAsync(s, p); // 付けた受付でない、同じ患者の受付
        switch (status)
        {
            case "accepted": break;
            case "pre_examined": await ForceStatusAsync(s, e2, "pre_examined"); break;
            case "in_examination": Assert.Equal(HttpStatusCode.OK, (await StartAsync(s.Physician, e2, p)).StatusCode); break;
            default:
                await FinishExaminationAsync(s, p, e2);
                if (status is "awaiting_billing" or "settled") await ForceStatusAsync(s, e2, "awaiting_billing");
                if (status == "settled") await ForceStatusAsync(s, e2, "settled");
                break;
        }

        var result = await CancelDiseaseOkAsync(s.Physician, d, p, e2, v1);

        Assert.Equal(e2, (string)result["encounterId"]!);
        Assert.Equal(Guid.Parse(e2), (await CancellationRowAsync(d))!.EncounterId); // 操作した受付が残る
        Assert.Equal(status, await StatusOfAsync(s.Clerk, e2)); // 受付の状態は変えない
    }

    [Fact]
    [Trait("Req", "REQ-406-7")]
    public async Task DZ35_REQ406_7_cancelling_from_a_cancelled_encounter_is_409_encounter_cancelled_and_writes_nothing()
    {
        var (s, m, p, e1) = await OneDiseaseEncounterAsync();
        var (d, v1) = await AddDiseaseOkAsync(s.Physician, e1, p, Disease(Coded(m, T2dm)));
        var e2 = await NextEncounterAsync(s, p);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, e2, p, "架空の理由：二重の受付")).StatusCode);

        var response = await CancelDiseaseAsync(s.Physician, d, p, e2, v1);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ProblemOf("encounter-cancelled"), await ProblemTypeAsync(response));
        Assert.Equal(0, await CancellationRowsAsync(s.Tenant));
    }

    // ---------- DZ-36：権限（REQ-406 の8、REQ-407 の3） ----------

    [Theory]
    [Trait("Req", "REQ-406-8")]
    [Trait("Req", "REQ-407-3")]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Clerk)]
    [InlineData(Role.Admin)]
    public async Task DZ36_REQ406_8_REQ407_3_non_physicians_get_403_for_cancel_and_preview_nothing_is_written_no_view_is_recorded_and_a_denial_is_left(Role role)
    {
        var (s, m, p, e) = await OneDiseaseEncounterAsync();
        var (d, v1) = await AddDiseaseOkAsync(s.Physician, e, p, Disease(Coded(m, T2dm)));
        var user = await LoginAsync(s.Tenant, "test-user-23", "架空 職員", role);
        var before = await DiseaseRowsOfPatientAsync(p);
        var viewed = await CountAuditAsync(s.Tenant, "patient.viewed", p);
        var denials = await CountDenialsAsync();

        var cancel = await CancelDiseaseAsync(user, d, p, e, v1);
        var preview = await PreviewAsync(user, d, e);

        Assert.Equal(HttpStatusCode.Forbidden, cancel.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, preview.StatusCode);
        Assert.DoesNotContain(T2dmName, await preview.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(0, await CancellationRowsAsync(s.Tenant));
        Assert.Equal(before, await DiseaseRowsOfPatientAsync(p));
        Assert.Equal(viewed, await CountAuditAsync(s.Tenant, "patient.viewed", p));
        Assert.True(await CountDenialsAsync() >= denials + 2, "拒否の記録がない");
    }

    [Fact]
    [Trait("Req", "REQ-406-8")]
    public async Task DZ36_REQ406_8_a_physician_who_did_not_add_the_disease_can_cancel_it_and_is_recorded_as_the_canceller()
    {
        var (s, m, p, e) = await OneDiseaseEncounterAsync();
        var (d, v1) = await AddDiseaseOkAsync(s.Physician, e, p, Disease(Coded(m, T2dm)));
        var (other, otherStaff) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 医師二", Role.Physician);

        await CancelDiseaseOkAsync(other, d, p, e, v1, "other", "架空の理由：二重に付けた");

        Assert.Equal(otherStaff.StaffId, (await CancellationRowAsync(d))!.CancelledBy);
        var cancelled = (await ListDiseasesOkAsync(s.Physician, e))["cancelled"]!.AsArray().Single()!;
        Assert.Equal(otherStaff.StaffId.ToString(), (string)cancelled["cancellation"]!["cancelledBy"]!["staffId"]!, ignoreCase: true);
        Assert.Equal("架空 医師二", (string)cancelled["cancellation"]!["cancelledBy"]!["displayName"]!);
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task DZ36_unauthenticated_or_antiforgery_less_cancel_and_unauthenticated_reads_change_nothing()
    {
        var (s, m, p, e) = await OneDiseaseEncounterAsync();
        var (d, v1) = await AddDiseaseOkAsync(s.Physician, e, p, Disease(Coded(m, T2dm)));
        var anonymous = NewBrowser();

        Assert.Equal(HttpStatusCode.Unauthorized, (await CancelDiseaseAsync(anonymous, d, p, e, v1)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PreviewAsync(anonymous, d, e)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await CurrentDiseasesAsync(anonymous, e)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await s.Physician.SendAsync(HttpMethod.Post, $"{Dz}/{d}/cancel", CancelBody(p, e, v1), withAntiforgery: false)).StatusCode);
        Assert.Equal(0, await CancellationRowsAsync(s.Tenant));
    }

    // ---------- DZ-37・DZ-38：取消した病名が読みから外れ、取消として見える（REQ-406 の9〜11） ----------

    [Fact]
    [Trait("Req", "REQ-406-9")]
    [Trait("Req", "REQ-406-10")]
    [Trait("Hazard", "HZ-127")]
    public async Task DZ37_REQ406_9_10_a_cancelled_disease_leaves_current_list_duplicate_check_list_async_and_the_nurse_read_and_appears_in_cancelled_and_history()
    {
        var (s, m, p, e) = await OneDiseaseEncounterAsync();
        var (d, v1) = await AddDiseaseOkAsync(s.Physician, e, p, Disease(Coded(m, T2dm)));
        var (kept, _) = await AddDiseaseOkAsync(s.Physician, e, p, Disease(Coded(m, Htn)));
        var nurse = await LoginAsync(s.Tenant, "test-nurse-01", "架空 看護一", Role.Nurse);
        Assert.Contains(d, (await CurrentDiseasesOkAsync(nurse, e))["current"]!.AsArray().Select(x => (string)x!["diseaseId"]!));

        await CancelDiseaseOkAsync(s.Physician, d, p, e, v1, "mixup");

        // 今の病名の一覧から外れ、cancelled に取消の医師・日時・区分・理由つきで出る
        var list = await ListDiseasesOkAsync(s.Physician, e);
        Assert.Equal([kept], CurrentIds(list));
        Assert.Equal([d], CancelledIds(list));
        var cancellation = list["cancelled"]![0]!["cancellation"]!;
        Assert.Equal("mixup", (string)cancellation["cause"]!);
        Assert.Equal(CancelReason, (string)cancellation["reason"]!);
        Assert.Equal(1, (int)cancellation["cancelledVersionNumber"]!);
        Assert.Equal(e, (string)cancellation["encounterId"]!);
        Assert.NotNull(cancellation["cancelledAt"]);
        Assert.Equal(s.PhysicianStaff.StaffId.ToString(), (string)cancellation["cancelledBy"]!["staffId"]!, ignoreCase: true);

        // 版の履歴：すべての版と取消が見られる
        var history = (await JsonOf(await HistoryAsync(s.Physician, d, e)))!;
        Assert.Single(history["versions"]!.AsArray());
        Assert.Equal("mixup", (string)history["cancellation"]!["cause"]!);
        var keptHistory = (await JsonOf(await HistoryAsync(s.Physician, kept, e)))!;
        Assert.Null(keptHistory["cancellation"]);

        // 重複の知らせ：同じ病名を付けても disease-duplicate にならない
        var readd = await AddDiseaseAsync(s.Physician, e, p, Disease(Coded(m, T2dm)));
        Assert.Equal(HttpStatusCode.Created, readd.StatusCode);

        // 会計連携の読み（ListAsync）に取消した病名の版が出ない
        var billing = await ListForBillingAsync(s.Tenant, e);
        Assert.DoesNotContain(billing, x => x.DiseaseId == Guid.Parse(d));
        Assert.Contains(billing, x => x.DiseaseId == Guid.Parse(kept));

        // 看護師の読みにも出ない
        var nurseRead = await CurrentDiseasesOkAsync(nurse, e);
        Assert.DoesNotContain(d, nurseRead["current"]!.AsArray().Select(x => (string)x!["diseaseId"]!));
        Assert.DoesNotContain(CancelReason, nurseRead.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-406-11")]
    [Trait("Req", "REQ-406-13")]
    public async Task DZ38_REQ406_11_the_cancel_response_carries_the_cause_and_no_disease_name_or_reason()
    {
        var (s, m, p, e) = await OneDiseaseEncounterAsync();
        var (d1, v1) = await AddDiseaseOkAsync(s.Physician, e, p, Disease(Uncoded("秘匿架空病名乙")));
        var (d2, v2) = await AddDiseaseOkAsync(s.Physician, e, p, Disease(Coded(m, Htn)));

        var mixup = await CancelDiseaseAsync(s.Physician, d1, p, e, v1, "mixup", "秘匿取消理由甲");
        var other = await CancelDiseaseAsync(s.Physician, d2, p, e, v2, "other", "秘匿取消理由乙");

        var mixupText = await mixup.Content.ReadAsStringAsync(Ct);
        Assert.Equal("mixup", (string)JsonNode.Parse(mixupText)!["cause"]!);
        Assert.Equal("other", (string)(await JsonOf(other))!["cause"]!);
        foreach (var marker in new[] { "秘匿架空病名乙", "秘匿取消理由甲", HtnName })
            Assert.DoesNotContain(marker, mixupText, StringComparison.Ordinal);
    }

    // ---------- DZ-39：受付の取消（REQ-406 の12） ----------

    [Fact]
    [Trait("Req", "REQ-406-12")]
    [Trait("Hazard", "HZ-125")]
    public async Task DZ39_REQ406_12_an_encounter_whose_diseases_are_all_cancelled_can_be_cancelled_but_one_live_disease_version_keeps_it_409_encounter_has_records()
    {
        var (s, m, p1, e1, p2, e2) = await TwoDiseasePatientsAsync();
        // P1' の受付に誤って病名を2つ付け、P1' に前からある病名を別の受付で付けておく
        var (d1, v1) = await AddDiseaseOkAsync(s.Physician, e2, p2, Disease(Coded(m, T2dm)));
        var (d2, v2) = await AddDiseaseOkAsync(s.Physician, e2, p2, Disease(Coded(m, Htn)));
        _ = (p1, e1);

        await CancelDiseaseOkAsync(s.Physician, d1, p2, e2, v1);
        var stillLive = await CancelAsync(s.Clerk, e2, p2, "架空の理由：別の患者で受け付けた");
        Assert.Equal(HttpStatusCode.Conflict, stillLive.StatusCode);
        Assert.Equal(ProblemOf("encounter-has-records"), await ProblemTypeAsync(stillLive));

        await CancelDiseaseOkAsync(s.Physician, d2, p2, e2, v2);
        var cancelled = await CancelAsync(s.Clerk, e2, p2, "架空の理由：別の患者で受け付けた");
        Assert.True(cancelled.StatusCode == HttpStatusCode.OK, $"{(int)cancelled.StatusCode} {await cancelled.Content.ReadAsStringAsync(Ct)}");
        Assert.Equal("cancelled", await StatusOfAsync(s.Clerk, e2));
        Assert.Equal(2, await CancellationRowsAsync(s.Tenant)); // 取消の記録は残る
    }

    [Fact]
    [Trait("Req", "REQ-406-12")]
    public async Task DZ39_REQ406_12_a_disease_whose_later_version_was_finalized_on_another_encounter_still_blocks_that_encounter_until_cancelled()
    {
        var (s, m, p, e1) = await OneDiseaseEncounterAsync();
        var (d, v1) = await AddDiseaseOkAsync(s.Physician, e1, p, Disease(Coded(m, T2dm)));
        var e2 = await NextEncounterAsync(s, p);
        var v2 = await ChangeDiseaseOkAsync(s.Physician, d, p, e2, v1, "outcome", Disease(Coded(m, T2dm), outcome: Outcome("cured", OutcomeDay)));

        Assert.Equal(HttpStatusCode.Conflict, (await CancelAsync(s.Clerk, e2, p, "架空の理由：二重の受付")).StatusCode);
        await CancelDiseaseOkAsync(s.Physician, d, p, e2, v2, "other", "架空の理由：二重に付けた");
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, e2, p, "架空の理由：二重の受付")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, e1, p, "架空の理由：二重の受付")).StatusCode);
    }

    // ---------- DZ-45：取消の前の読み（REQ-406 の19） ----------

    [Fact]
    [Trait("Req", "REQ-406-19")]
    [Trait("Hazard", "HZ-152")]
    public async Task DZ45_REQ406_19_the_preview_of_a_disease_added_earlier_and_given_an_outcome_later_shows_it_was_not_created_here_and_lists_both_versions()
    {
        var (s, m, p, e1) = await OneDiseaseEncounterAsync();
        var (d, v1) = await AddDiseaseOkAsync(s.Physician, e1, p, Disease(Coded(m, T2dm), primary: true));
        await FinishExaminationAsync(s, p, e1);
        var e2 = await NextEncounterAsync(s, p);
        var v2 = await ChangeDiseaseOkAsync(s.Physician, d, p, e2, v1, "outcome", Disease(Coded(m, T2dm), primary: true, outcome: Outcome("cured", OutcomeDay)));
        var viewed = await CountAuditAsync(s.Tenant, "patient.viewed", p);

        var preview = await PreviewOkAsync(s.Physician, d, e2);

        Assert.Equal(e2, (string)preview["encounterId"]!);
        Assert.Equal(p, (string)preview["patientId"]!);
        Assert.Equal(d, (string)preview["disease"]!["diseaseId"]!);
        Assert.Equal(v2, (string)preview["disease"]!["versionId"]!);
        Assert.Equal(2, (int)preview["disease"]!["versionNumber"]!);
        Assert.Equal(e1, (string)preview["createdEncounter"]!["encounterId"]!);
        Assert.False((bool)preview["createdEncounter"]!["createdInThisEncounter"]!);
        var versions = preview["versions"]!.AsArray();
        Assert.Equal([1, 2], versions.Select(x => (int)x!["versionNumber"]!).ToArray());
        Assert.Equal([e1, e2], versions.Select(x => (string)x!["encounterId"]!).ToArray());
        Assert.All(versions, x => Assert.NotNull(x!["serviceDate"]));
        Assert.Contains(e2, preview["addableEncounters"]!.AsArray().Select(x => (string)x!["encounterId"]!)); // e2 は診察中・受付済み
        Assert.DoesNotContain(e1, preview["addableEncounters"]!.AsArray().Select(x => (string)x!["encounterId"]!)); // 診察終了は付けられない
        Assert.Empty(preview["sentEncounters"]!.AsArray());
        Assert.Equal(viewed + 1, await CountAuditAsync(s.Tenant, "patient.viewed", p));
        Assert.Equal(0, await CancellationRowsAsync(s.Tenant)); // 読むだけ
    }

    [Fact]
    [Trait("Req", "REQ-406-19")]
    [Trait("Hazard", "HZ-152")]
    public async Task DZ45_REQ406_19_when_every_encounter_of_the_patient_is_finished_addable_encounters_is_empty_and_created_in_this_encounter_is_true_on_its_own_encounter()
    {
        var (s, m, p, e1) = await OneDiseaseEncounterAsync();
        var (d, _) = await AddDiseaseOkAsync(s.Physician, e1, p, Disease(Coded(m, T2dm)));
        await FinishExaminationAsync(s, p, e1);

        var preview = await PreviewOkAsync(s.Physician, d, e1);

        Assert.Empty(preview["addableEncounters"]!.AsArray());
        Assert.True((bool)preview["createdEncounter"]!["createdInThisEncounter"]!);
        Assert.Single(preview["versions"]!.AsArray());
    }

    [Fact]
    [Trait("Req", "REQ-406-19")]
    [Trait("Req", "REQ-406-6")]
    [Trait("Hazard", "HZ-125")]
    public async Task DZ45_REQ406_19_previewing_another_patients_disease_through_this_encounter_is_409_without_values_or_patient_viewed_and_leaves_a_denial()
    {
        var (s, m, p1, e1, p2, e2) = await TwoDiseasePatientsAsync();
        var (d2, _) = await AddDiseaseOkAsync(s.Physician, e2, p2, Disease(Uncoded("秘匿架空病名丙")));
        var viewed1 = await CountAuditAsync(s.Tenant, "patient.viewed", p1);
        var viewed2 = await CountAuditAsync(s.Tenant, "patient.viewed", p2);
        var denials = await CountDenialsAsync();

        var response = await PreviewAsync(s.Physician, d2, e1);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ProblemOf("disease-context-mismatch"), await ProblemTypeAsync(response));
        var text = await response.Content.ReadAsStringAsync(Ct);
        foreach (var leak in new[] { "秘匿架空病名丙", p2, e2, "sentEncounters", "addableEncounters" })
            Assert.DoesNotContain(leak, text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(viewed1, await CountAuditAsync(s.Tenant, "patient.viewed", p1));
        Assert.Equal(viewed2, await CountAuditAsync(s.Tenant, "patient.viewed", p2));
        Assert.Equal(denials + 1, await CountDenialsAsync());
    }

    [Theory]
    [Trait("Req", "REQ-406-19")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task DZ45_REQ406_19_a_preview_without_a_valid_encounter_id_is_400_without_values_or_patient_viewed(string? encounterId)
    {
        var (s, m, p, e) = await OneDiseaseEncounterAsync();
        var (d, _) = await AddDiseaseOkAsync(s.Physician, e, p, Disease(Coded(m, T2dm)));
        var viewed = await CountAuditAsync(s.Tenant, "patient.viewed", p);

        var response = await PreviewAsync(s.Physician, d, encounterId);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain(T2dmName, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(viewed, await CountAuditAsync(s.Tenant, "patient.viewed", p));
    }

    [Fact]
    [Trait("Req", "REQ-406-19")]
    public async Task DZ45_REQ406_19_a_preview_of_a_cancelled_disease_is_409_disease_already_cancelled_and_from_a_cancelled_encounter_is_409_encounter_cancelled()
    {
        var (s, m, p, e1) = await OneDiseaseEncounterAsync();
        var (d, v1) = await AddDiseaseOkAsync(s.Physician, e1, p, Disease(Coded(m, T2dm)));
        var (d2, _) = await AddDiseaseOkAsync(s.Physician, e1, p, Disease(Coded(m, Htn)));
        await CancelDiseaseOkAsync(s.Physician, d, p, e1, v1);
        var e2 = await NextEncounterAsync(s, p);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, e2, p, "架空の理由：二重の受付")).StatusCode);

        var cancelledDisease = await PreviewAsync(s.Physician, d, e1);
        Assert.Equal(HttpStatusCode.Conflict, cancelledDisease.StatusCode);
        Assert.Equal(ProblemOf("disease-already-cancelled"), await ProblemTypeAsync(cancelledDisease));
        var cancelledEncounter = await PreviewAsync(s.Physician, d2, e2);
        Assert.Equal(HttpStatusCode.Conflict, cancelledEncounter.StatusCode);
        Assert.Equal(ProblemOf("encounter-cancelled"), await ProblemTypeAsync(cancelledEncounter));
        Assert.DoesNotContain(HtnName, await cancelledEncounter.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    // ---------- DZ-46：看護師・管理栄養士の読み（REQ-407） ----------

    [Theory]
    [Trait("Req", "REQ-407-1")]
    [Trait("Req", "REQ-407-2")]
    [Trait("Req", "REQ-407-7")]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Dietitian)]
    public async Task DZ46_REQ407_1_2_7_a_nurse_or_dietitian_reads_only_the_current_diseases_with_the_encounter_and_patient_first_and_one_view_record(Role role)
    {
        var (s, m, p, e) = await OneDiseaseEncounterAsync();
        var (d1, v1) = await AddDiseaseOkAsync(s.Physician, e, p, Disease(Coded(m, T2dm), primary: true));
        await ChangeDiseaseOkAsync(s.Physician, d1, p, e, v1, "corrected", Disease(Coded(m, T2dm), primary: true, suspected: true), "秘匿訂正理由丁");
        var (d2, v2) = await AddDiseaseOkAsync(s.Physician, e, p, Disease(Uncoded("架空の未コード病名"), outcome: Outcome("cured", OutcomeDay)));
        var (d3, v3) = await AddDiseaseOkAsync(s.Physician, e, p, Disease(Uncoded("秘匿架空病名戊")));
        await CancelDiseaseOkAsync(s.Physician, d3, p, e, v3, "mixup", "秘匿取消理由丙");
        var user = await LoginAsync(s.Tenant, "test-user-31", "架空 職員", role);
        var viewed = await CountAuditAsync(s.Tenant, "patient.viewed", p);

        var response = await CurrentDiseasesAsync(user, e);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Ct);
        var json = JsonNode.Parse(text)!.AsObject();

        Assert.Equal(["encounterId", "patientId"], json.Select(x => x.Key).Take(2).ToArray()); // 先頭に受付と患者
        Assert.Equal(e, (string)json["encounterId"]!);
        Assert.Equal(p, (string)json["patientId"]!);
        var current = json["current"]!.AsArray();
        Assert.Equal(new[] { d1, d2 }.Order().ToArray(), current.Select(x => (string)x!["diseaseId"]!).Order().ToArray());
        var t2dm = current.Single(x => (string)x!["diseaseId"]! == d1)!;
        Assert.Equal(T2dmName, (string)t2dm["displayName"]!);
        Assert.True((bool)t2dm["coded"]!);
        Assert.True((bool)t2dm["primary"]!);
        Assert.True((bool)t2dm["suspected"]!);
        Assert.Equal(Started, (string)t2dm["startedOn"]!);
        var uncoded = current.Single(x => (string)x!["diseaseId"]! == d2)!;
        Assert.False((bool)uncoded["coded"]!);
        Assert.Contains("cured", uncoded["outcome"]!.ToJsonString(), StringComparison.Ordinal); // C3
        Assert.Equal(OutcomeDay, (string)uncoded["outcomeOn"]!);

        // 項目の一覧を照らす：今の病名の表示に要る項目だけ（REQ-407 の2。15.5.3）
        var allowed = new HashSet<string>(StringComparer.Ordinal) { "diseaseId", "displayName", "coded", "startedOn", "suspected", "primary", "outcome", "outcomeOn" };
        foreach (var item in current) Assert.All(item!.AsObject().Select(x => x.Key), key => Assert.Contains(key, allowed));
        Assert.Equal(new HashSet<string> { "encounterId", "patientId", "current" }, json.Select(x => x.Key).ToHashSet());
        foreach (var leak in new[] { d3, v1, v2, v3, "秘匿架空病名戊", "秘匿取消理由丙", "秘匿訂正理由丁", "9000001", T2dm, "cancel", "version", "corrected" })
            Assert.DoesNotContain(leak, text, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(viewed + 1, await CountAuditAsync(s.Tenant, "patient.viewed", p));
    }

    [Theory]
    [Trait("Req", "REQ-407-3")]
    [Trait("Req", "REQ-407-4")]
    [InlineData(Role.Clerk)]
    [InlineData(Role.Admin)]
    public async Task DZ46_REQ407_4_a_clerk_or_admin_gets_403_for_the_current_read_and_no_view_is_recorded(Role role)
    {
        var (s, m, p, e) = await OneDiseaseEncounterAsync();
        await AddDiseaseOkAsync(s.Physician, e, p, Disease(Coded(m, T2dm)));
        var user = await LoginAsync(s.Tenant, "test-user-32", "架空 職員", role);
        var viewed = await CountAuditAsync(s.Tenant, "patient.viewed", p);

        var response = await CurrentDiseasesAsync(user, e);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain(T2dmName, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(viewed, await CountAuditAsync(s.Tenant, "patient.viewed", p));
    }

    [Theory]
    [Trait("Req", "REQ-407-3")]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Dietitian)]
    public async Task DZ46_REQ407_3_a_nurse_or_dietitian_gets_403_for_add_change_cancel_master_search_history_and_preview_and_nothing_is_written(Role role)
    {
        var (s, m, p, e) = await OneDiseaseEncounterAsync();
        var (d, v1) = await AddDiseaseOkAsync(s.Physician, e, p, Disease(Coded(m, T2dm)));
        var user = await LoginAsync(s.Tenant, "test-user-33", "架空 職員", role);
        var before = await DiseaseRowsOfPatientAsync(p);

        foreach (var response in new[]
                 {
                     await AddDiseaseAsync(user, e, p, Disease(Coded(m, Htn))),
                     await ChangeDiseaseAsync(user, d, ChangeBody(p, e, v1, "outcome", Disease(Coded(m, T2dm), outcome: Outcome("cured", OutcomeDay)))),
                     await CancelDiseaseAsync(user, d, p, e, v1),
                     await SearchDiseaseMasterAsync(user, "糖尿"),
                     await HistoryAsync(user, d, e),
                     await PreviewAsync(user, d, e),
                     await ListDiseasesAsync(user, e), // 医師の一覧は今のまま医師だけ
                 })
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        Assert.Equal(before, await DiseaseRowsOfPatientAsync(p));
        Assert.Equal(0, await CancellationRowsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-407-5")]
    [Trait("Hazard", "HZ-125")]
    public async Task DZ46_REQ407_5_the_current_read_decides_the_patient_from_the_encounter_so_another_patients_diseases_never_appear()
    {
        var (s, m, p1, e1, p2, e2) = await TwoDiseasePatientsAsync();
        var (d1, _) = await AddDiseaseOkAsync(s.Physician, e1, p1, Disease(Coded(m, T2dm)));
        var (d2, _) = await AddDiseaseOkAsync(s.Physician, e2, p2, Disease(Uncoded("秘匿架空病名己")));
        var nurse = await LoginAsync(s.Tenant, "test-nurse-02", "架空 看護二", Role.Nurse);

        var read = await CurrentDiseasesOkAsync(nurse, e1);

        Assert.Equal(p1, (string)read["patientId"]!);
        Assert.Equal([d1], read["current"]!.AsArray().Select(x => (string)x!["diseaseId"]!).ToArray());
        Assert.DoesNotContain(d2, read.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("秘匿架空病名己", read.ToJsonString(), StringComparison.Ordinal);
    }

    // ---------- 医療機関の分離（REQ-407 の5、15.10） ----------

    [Fact]
    [Trait("Req", "NFR-012")]
    [Trait("Req", "REQ-407-5")]
    public async Task DZ45_DZ46_another_clinics_ids_are_404_like_nonexistent_ids_for_cancel_preview_and_current_read_and_record_no_view()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var ma = await SeedDiseaseMasterAsync(a.Tenant);
        var patientA = await RegisterOkAsync(a.Clerk, Person(1));
        var encounterA = await CreateOkAsync(a.Clerk, CreateBody(patientA.Id, a));
        var (diseaseA, versionA) = await AddDiseaseOkAsync(a.Physician, encounterA, patientA.Id, Disease(Coded(ma, T2dm)));
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var mb = await SeedDiseaseMasterAsync(b.Tenant);
        var patientB = await RegisterOkAsync(b.Clerk, Person(1));
        var encounterB = await CreateOkAsync(b.Clerk, CreateBody(patientB.Id, b));
        var (diseaseB, versionB) = await AddDiseaseOkAsync(b.Physician, encounterB, patientB.Id, Disease(Coded(mb, T2dm)));
        var nurseB = await LoginAsync(b.Tenant, "test-nurse-03", "架空 看護三", Role.Nurse);
        var missing = Guid.NewGuid().ToString();
        var viewedA = await CountAuditAsync(a.Tenant, "patient.viewed", patientA.Id);

        static async Task SameAsMissing(Task<HttpResponseMessage> real, Task<HttpResponseMessage> fake, string realId, string missingId)
        {
            var r = await real;
            var x = await fake;
            Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
            Assert.Equal(x.StatusCode, r.StatusCode);
            Assert.True(TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(
                (await x.Content.ReadAsStringAsync(Ct)).Replace(missingId, "X", StringComparison.Ordinal),
                (await r.Content.ReadAsStringAsync(Ct)).Replace(realId, "X", StringComparison.Ordinal)));
        }

        await SameAsMissing(CancelDiseaseAsync(b.Physician, diseaseA, patientB.Id, encounterB, versionA),
            CancelDiseaseAsync(b.Physician, missing, patientB.Id, encounterB, versionA), diseaseA, missing);
        await SameAsMissing(CancelDiseaseAsync(b.Physician, diseaseB, patientB.Id, encounterA, versionB),
            CancelDiseaseAsync(b.Physician, diseaseB, patientB.Id, missing, versionB), encounterA, missing);
        await SameAsMissing(PreviewAsync(b.Physician, diseaseA, encounterB), PreviewAsync(b.Physician, missing, encounterB), diseaseA, missing);
        await SameAsMissing(PreviewAsync(b.Physician, diseaseB, encounterA), PreviewAsync(b.Physician, diseaseB, missing), encounterA, missing);
        await SameAsMissing(CurrentDiseasesAsync(nurseB, encounterA), CurrentDiseasesAsync(nurseB, missing), encounterA, missing);

        // B の自分の病名を、A の版の ID で取消す：A の版は見えないので 409（別の病名の版と同じ扱い）か 404 で、何も書かれない
        var foreignVersion = await CancelDiseaseAsync(b.Physician, diseaseB, patientB.Id, encounterB, versionA);
        Assert.True(foreignVersion.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound, $"{(int)foreignVersion.StatusCode}");

        Assert.Equal(0, await CancellationRowsAsync(a.Tenant));
        Assert.Equal(0, await CancellationRowsAsync(b.Tenant));
        Assert.Equal(viewedA, await CountAuditAsync(a.Tenant, "patient.viewed", patientA.Id));
    }

    // ---------- DZ-44：監査とログ（REQ-406 の17） ----------

    [Fact]
    [Trait("Req", "REQ-406-17")]
    [Trait("Req", "REQ-702")]
    public async Task DZ44_REQ406_17_cancel_preview_nurse_read_and_409_leave_audit_with_patient_id_and_no_disease_name_or_reason_in_audit_or_logs()
    {
        var (s, m, p1, e1, p2, e2) = await TwoDiseasePatientsAsync();
        var (d1, v1) = await AddDiseaseOkAsync(s.Physician, e1, p1, Disease(Uncoded("秘匿架空病名庚")));
        var (d2, v2) = await AddDiseaseOkAsync(s.Physician, e2, p2, Disease(Uncoded("秘匿架空病名辛")));
        var nurse = await LoginAsync(s.Tenant, "test-nurse-04", "架空 看護四", Role.Nurse);

        await PreviewOkAsync(s.Physician, d1, e1);
        await CancelDiseaseOkAsync(s.Physician, d1, p1, e1, v1, "mixup", "秘匿取消理由壬");
        await CancelDiseaseAsync(s.Physician, d1, p1, e1, v1, "other", "秘匿取消理由癸");   // 409 disease-already-cancelled
        await CancelDiseaseAsync(s.Physician, d2, p1, e1, v2, "mixup", "秘匿取消理由子");   // 409 disease-context-mismatch
        await CancelDiseaseAsync(s.Physician, d2, p2, e2, v2, "mixup", "　");          // 400
        await CurrentDiseasesOkAsync(nurse, e1);

        Assert.Equal(1, await CountAuditAsync(s.Tenant, "disease.cancelled", p1));
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "disease.cancelled", p2));
        foreach (var marker in new[] { "秘匿架空病名庚", "秘匿架空病名辛", "秘匿取消理由壬", "秘匿取消理由癸", "秘匿取消理由子" })
            Assert.False(await AuditRowsContainAsync(s.Tenant, marker), marker);
        AssertLogsDoNotContain("秘匿架空病名庚", "秘匿架空病名辛", "秘匿取消理由壬", "秘匿取消理由癸", "秘匿取消理由子", "架空　太郎", "カクウ");
    }

    // ---------- 途中で止まった場合（完了の定義） ----------

    [Fact]
    [Trait("Req", "REQ-702")]
    public async Task stopped_midway_when_the_audit_cannot_be_written_no_cancellation_row_is_left_and_the_disease_stays_current()
    {
        var (s, m, p, e) = await OneDiseaseEncounterAsync();
        var (d, v1) = await AddDiseaseOkAsync(s.Physician, e, p, Disease(Coded(m, T2dm)));
        await using (var admin = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await admin.OpenAsync(Ct);
            await using var revoke = new Npgsql.NpgsqlCommand("REVOKE INSERT ON audit.audit_entry FROM zero_app", admin);
            await revoke.ExecuteNonQueryAsync(Ct);
        }

        var response = await CancelDiseaseAsync(s.Physician, d, p, e, v1);

        Assert.True((int)response.StatusCode >= 500, $"{(int)response.StatusCode}");
        Assert.Equal(0, await CancellationRowsAsync(s.Tenant));
        Assert.Equal(1, await VersionsOfDiseaseAsync(d));
    }
}
