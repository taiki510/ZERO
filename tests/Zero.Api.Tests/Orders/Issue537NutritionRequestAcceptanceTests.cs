using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 栄養指導の依頼（#537、リスクA）の受入試験のうち、医師の側：作成・保存・確定・破棄・取消、医師だけ、患者と受付の照合（H2）、二度送り、
/// 記録の確定との関係（H1）、ソフトが中身を入れないこと、監査、医療機関の分離。実装より先に qa が書いた。
/// 設計メモの対応：NR-2・NR-5・NR-8（11.1）と、H1・H2・ISO。要求：REQ-412 の1・4。
/// 受入条件：「医師が受付の中で依頼（目的・指導してほしいこと・注意点の自由記述）を出せる。出せるのは医師だけ。下書き→確定は他の指示と同じ」
/// 「依頼の中身にソフトが目標や方針を入れない」「依頼を出すときに、依頼の患者と受付の患者を照らす」。
/// </summary>
public sealed class Issue537NutritionRequestAcceptanceTests : Issue537NutritionTestBase
{
    // ---------- 流れ（REQ-412 の1、NR-2・NR-5） ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    [Trait("Req", "REQ-412-4")]
    public async Task NR2_NR5_physician_writes_purpose_guidance_and_cautions_and_finalizes_and_the_software_fills_nothing_in()
    {
        var c = await TwoNutritionPatientsAsync();
        var (id, revision) = await CreateNrOkAsync(c.S.Physician, c.E1, c.P1);

        // 作成した直後の下書きは、3つの欄とも空のまま（NR-5。既定の文・候補・自動の挿入をしない）
        var empty = await ListNrOkAsync(c.S.Physician, c.E1);
        Assert.Equal(c.E1, (string)empty["encounterId"]!);
        Assert.Equal(c.P1, (string)empty["patientId"]!);
        var draft = Assert.Single(empty["myDrafts"]!.AsArray())!;
        Assert.Equal("", (string)draft["purpose"]!);
        Assert.Equal("", (string)draft["requestedGuidance"]!);
        Assert.Equal("", (string)draft["cautions"]!);

        // 目的がないと確定できない（400 nutrition-request-incomplete）。空白だけ（全角を含む）も同じ
        foreach (var blank in new[] { "", "   ", "　　" })
        {
            revision = await SaveNrOkAsync(c.S.Physician, id, NrSaveBody(c.P1, c.E1, revision, blank, "架空の指導内容", "架空の注意点"));
            var incomplete = await FinalizeNrAsync(c.S.Physician, id, c.P1, c.E1, revision);
            Assert.Equal(HttpStatusCode.BadRequest, incomplete.StatusCode);
            Assert.Equal(ProblemOf("nutrition-request-incomplete"), await ProblemTypeAsync(incomplete));
        }

        Assert.Equal(0, await CountNrVersionsAsync(c.S.Tenant));

        // 目的だけで確定できる（指導してほしいこと・注意点は空のまま。サーバーは何も足さない）
        revision = await SaveNrOkAsync(c.S.Physician, id, NrSaveBody(c.P1, c.E1, revision, "架空の試験：間食の見直し"));
        var versionId = await FinalizeNrOkAsync(c.S.Physician, id, c.P1, c.E1, revision);

        var list = await ListNrOkAsync(c.S.Physician, c.E1);
        Assert.Empty(list["myDrafts"]!.AsArray());
        var finalized = Assert.Single(list["finalized"]!.AsArray())!;
        Assert.Equal(id, (string)finalized["nutritionRequestId"]!);
        Assert.Equal(versionId, (string)finalized["versionId"]!);
        Assert.Equal("架空の試験：間食の見直し", (string)finalized["purpose"]!);
        Assert.Equal("", (string)finalized["requestedGuidance"]!);
        Assert.Equal("", (string)finalized["cautions"]!);
        Assert.Equal(c.S.PhysicianStaff.StaffId.ToString(), (string)finalized["requestedBy"]!["staffId"]!); // 依頼した医師が残る
        Assert.False(string.IsNullOrEmpty((string?)finalized["finalizedAt"])); // 日時が残る
        Assert.Null(finalized["acceptance"]); // まだ誰も受け付けていない
        Assert.Equal(1, await CountNrVersionsAsync(c.S.Tenant));
        // 確定しても受付の状態は変わらない
        Assert.Equal("accepted", await StatusOfAsync(c.S.Clerk, c.E1));
        // 版に入った文字は、医師が入れた文字だけ
        Assert.Equal("架空の試験：間食の見直し||", (string?)await ScalarAdminAsync(
            "SELECT purpose || '|' || requested_guidance || '|' || cautions FROM orders.nutrition_request_version WHERE id = @v", ("v", Guid.Parse(versionId))));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    [Trait("Req", "REQ-412-4")]
    public async Task NR2_text_is_validated_at_the_boundary_length_control_characters_unknown_fields_and_nothing_is_added_by_the_server()
    {
        var c = await TwoNutritionPatientsAsync();
        var (id, revision) = await CreateNrOkAsync(c.S.Physician, c.E1, c.P1);

        // 1000文字を超える欄・制御文字（改行とタブは除く）は 400
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveNrAsync(c.S.Physician, id, NrSaveBody(c.P1, c.E1, revision, new string('あ', 1001)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveNrAsync(c.S.Physician, id, NrSaveBody(c.P1, c.E1, revision, "目的", new string('い', 1001)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveNrAsync(c.S.Physician, id, NrSaveBody(c.P1, c.E1, revision, "目的", "", new string('う', 1001)))).StatusCode);
        foreach (var bad in new[] { "目的\u0000", "目的\u0007", "目的\u001b[0m" })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await SaveNrAsync(c.S.Physician, id, NrSaveBody(c.P1, c.E1, revision, bad))).StatusCode);
        }

        // 知らない項目（目標値・方針の項目を足そうとする）も 400。サーバーはそういう項目を持たない
        var unknown = NrSaveBody(c.P1, c.E1, revision, "目的");
        unknown["targetEnergyKcal"] = 1600;
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveNrAsync(c.S.Physician, id, unknown)).StatusCode);
        // 欄が欠けた本文は、欠けた欄を既定の文で補わない（400）
        var missing = NrSaveBody(c.P1, c.E1, revision, "目的");
        missing.Remove("cautions");
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveNrAsync(c.S.Physician, id, missing)).StatusCode);

        // 境界の長さと、改行・タブは通る。保存した文字は一字も変わらずに読める
        var text = new string('あ', 1000);
        revision = await SaveNrOkAsync(c.S.Physician, id, NrSaveBody(c.P1, c.E1, revision, text, "一行目\n二行目\t字下げ", "注意\r\n点"));
        var draft = Assert.Single((await ListNrOkAsync(c.S.Physician, c.E1))["myDrafts"]!.AsArray())!;
        Assert.Equal(text, (string)draft["purpose"]!);
        Assert.Equal("一行目\n二行目\t字下げ", (string)draft["requestedGuidance"]!);
        Assert.Equal(revision, (int)draft["revision"]!);
        Assert.Equal(0, await CountNrVersionsAsync(c.S.Tenant));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    public async Task NR2_a_stale_revision_save_is_409_a_discarded_draft_cannot_be_saved_or_finalized_and_a_finalized_request_is_not_rewritten()
    {
        var c = await TwoNutritionPatientsAsync();
        var (id, revision) = await CreateNrOkAsync(c.S.Physician, c.E1, c.P1);
        var saved = await SaveNrOkAsync(c.S.Physician, id, NrSaveBody(c.P1, c.E1, revision, "目的その1"));
        Assert.Equal(HttpStatusCode.Conflict, (await SaveNrAsync(c.S.Physician, id, NrSaveBody(c.P1, c.E1, revision, "古い版からの上書き"))).StatusCode);
        Assert.Equal("目的その1", (string)(await ListNrOkAsync(c.S.Physician, c.E1))["myDrafts"]![0]!["purpose"]!);

        Assert.Equal(HttpStatusCode.OK, (await DiscardNrAsync(c.S.Physician, id, c.P1, c.E1, saved)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SaveNrAsync(c.S.Physician, id, NrSaveBody(c.P1, c.E1, saved, "破棄の後"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await FinalizeNrAsync(c.S.Physician, id, c.P1, c.E1, saved)).StatusCode);
        Assert.Equal(0, await CountNrVersionsAsync(c.S.Tenant));

        // 確定した依頼は、保存し直しても別の requestId で確定し直しても変わらない（確定した版は書き換えない）
        var (id2, versionId) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, "確定する目的");
        var fingerprint = await NrVersionFingerprintAsync(versionId);
        Assert.Equal(HttpStatusCode.Conflict, (await SaveNrAsync(c.S.Physician, id2, NrSaveBody(c.P1, c.E1, 2, "確定の後の書き換え"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await FinalizeNrAsync(c.S.Physician, id2, c.P1, c.E1, 2)).StatusCode);
        Assert.Equal(1, await CountNrVersionsAsync(c.S.Tenant));
        Assert.Equal(fingerprint, await NrVersionFingerprintAsync(versionId));
    }

    // ---------- 医師だけ（REQ-412 の1、権限） ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    [Trait("Hazard", "HZ-101")]
    public async Task NR2_only_a_physician_can_create_save_finalize_discard_cancel_and_list_and_others_get_403_and_nothing_is_written()
    {
        var c = await TwoNutritionPatientsAsync();
        var (id, revision) = await CreateNrOkAsync(c.S.Physician, c.E1, c.P1);
        revision = await SaveNrOkAsync(c.S.Physician, id, NrSaveBody(c.P1, c.E1, revision, "医師が書いた目的"));
        var (finalizedId, versionId) = await FinalizedNrAsync(c.S.Physician, c.P2, c.E2);
        var others = new List<(string Name, Browser Browser)> { ("clerk", c.S.Clerk) };
        foreach (var (role, n) in new[] { (Role.Nurse, 52), (Role.Dietitian, 53), (Role.Admin, 54) })
        {
            others.Add((role.ToString(), (await StaffOfAsync(c.S.Tenant, role, n)).Browser));
        }

        var before = (await NrRowsOfPatientAsync(c.P1), await NrRowsOfPatientAsync(c.P2));
        foreach (var (name, browser) in others)
        {
            Assert.True(HttpStatusCode.Forbidden == (await CreateNrAsync(browser, c.E1, c.P1)).StatusCode, $"{name} の作成が 403 でない");
            Assert.True(HttpStatusCode.Forbidden == (await SaveNrAsync(browser, id, NrSaveBody(c.P1, c.E1, revision, "他の職種の書き換え"))).StatusCode, $"{name} の保存が 403 でない");
            Assert.True(HttpStatusCode.Forbidden == (await FinalizeNrAsync(browser, id, c.P1, c.E1, revision)).StatusCode, $"{name} の確定が 403 でない");
            Assert.True(HttpStatusCode.Forbidden == (await DiscardNrAsync(browser, id, c.P1, c.E1, revision)).StatusCode, $"{name} の破棄が 403 でない");
            Assert.True(HttpStatusCode.Forbidden == (await CancelNrAsync(browser, finalizedId, c.P2, c.E2, versionId)).StatusCode, $"{name} の取消が 403 でない");
            var list = await ListNrAsync(browser, c.E1); // 受付の依頼の一覧は医師だけ（診察画面）
            Assert.True(HttpStatusCode.Forbidden == list.StatusCode, $"{name} の一覧が 403 でない");
            Assert.DoesNotContain("医師が書いた目的", await list.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        Assert.Equal(before, (await NrRowsOfPatientAsync(c.P1), await NrRowsOfPatientAsync(c.P2)));
        Assert.Equal(0, await CountNrCancellationsAsync(c.S.Tenant));

        // 作成者でない医師は、他の医師の下書きを確定・保存できず、中身を読めない
        var other = await StaffOfAsync(c.S.Tenant, Role.Physician, 55);
        var finalize = await FinalizeNrAsync(other.Browser, id, c.P1, c.E1, revision);
        Assert.InRange((int)finalize.StatusCode, 403, 404);
        Assert.InRange((int)(await SaveNrAsync(other.Browser, id, NrSaveBody(c.P1, c.E1, revision, "他の医師の書き換え"))).StatusCode, 403, 404);
        var otherList = await ListNrOkAsync(other.Browser, c.E1);
        Assert.Empty(otherList["myDrafts"]!.AsArray());
        Assert.DoesNotContain("医師が書いた目的", otherList.ToJsonString(), StringComparison.Ordinal); // 他の医師の下書きは中身なしで otherDrafts に出るだけ
        Assert.Equal(1, await CountNrVersionsAsync(c.S.Tenant));
    }

    // ---------- 患者と受付の照合（共通の【患者の照合】、H2） ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-101")]
    [Trait("Hazard", "HZ-008")]
    public async Task NR_H2_a_body_that_names_another_patient_or_encounter_is_409_context_mismatch_and_nothing_is_written()
    {
        var c = await TwoNutritionPatientsAsync();
        var (id, revision) = await CreateNrOkAsync(c.S.Physician, c.E1, c.P1);
        revision = await SaveNrOkAsync(c.S.Physician, id, NrSaveBody(c.P1, c.E1, revision, "P1 の目的"));
        var (done, doneVersion) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, "確定した P1 の目的");
        var p1Before = await NrRowsOfPatientAsync(c.P1);
        var p2Before = await NrRowsOfPatientAsync(c.P2);

        // 作成：受付 E1 に P2 を名指し
        var create = await CreateNrAsync(c.S.Physician, c.E1, c.P2);
        Assert.Equal(HttpStatusCode.Conflict, create.StatusCode);
        Assert.Equal(ProblemOf("nutrition-request-context-mismatch"), await ProblemTypeAsync(create));
        var createText = await create.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(c.P1, createText, StringComparison.Ordinal);

        foreach (var (patientId, encounterId) in new[] { (c.P2, c.E1), (c.P1, c.E2), (c.P2, c.E2) })
        {
            var save = await SaveNrAsync(c.S.Physician, id, NrSaveBody(patientId, encounterId, revision, "別の患者の画面からの上書き"));
            Assert.Equal(HttpStatusCode.Conflict, save.StatusCode);
            Assert.Equal(ProblemOf("nutrition-request-context-mismatch"), await ProblemTypeAsync(save));
            var text = await save.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain("P1 の目的", text, StringComparison.Ordinal); // 書き込みの 409 は依頼の中身を返さない
            Assert.DoesNotContain(c.P1, text, StringComparison.Ordinal);

            foreach (var response in new[]
            {
                await FinalizeNrAsync(c.S.Physician, id, patientId, encounterId, revision),
                await DiscardNrAsync(c.S.Physician, id, patientId, encounterId, revision),
                await CancelNrAsync(c.S.Physician, done, patientId, encounterId, doneVersion),
            })
            {
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                Assert.Equal(ProblemOf("nutrition-request-context-mismatch"), await ProblemTypeAsync(response));
            }
        }

        Assert.Equal(p1Before, await NrRowsOfPatientAsync(c.P1));
        Assert.Equal(p2Before, await NrRowsOfPatientAsync(c.P2));
        Assert.Equal((0L, 0L, 0L, 0L, 0L), p2Before);
        var draft = Assert.Single((await ListNrOkAsync(c.S.Physician, c.E1))["myDrafts"]!.AsArray())!;
        Assert.Equal(revision, (int)draft["revision"]!);
        Assert.Equal("P1 の目的", (string)draft["purpose"]!);
        Assert.Empty((await ListNrOkAsync(c.S.Physician, c.E2))["myDrafts"]!.AsArray());
        Assert.Equal(0, await CountNrCancellationsAsync(c.S.Tenant));
        Assert.True(await CountAuditAsync(c.S.Tenant, "nutrition_request.finalized", null, "denied") >= 1
                    || await CountAsync("SELECT count(*) FROM access.authorization_denial") >= 1, "照合の誤りの拒否の記録がない");
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    [Trait("Hazard", "HZ-101")]
    public async Task NR_H2_another_encounter_of_the_same_patient_is_409_and_only_the_opened_encounter_gets_the_request()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var eInternal = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, s.Internal));
        var eDiabetes = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, s.Diabetes));
        var (id, revision) = await CreateNrOkAsync(s.Physician, eInternal, patient.Id);
        revision = await SaveNrOkAsync(s.Physician, id, NrSaveBody(patient.Id, eInternal, revision, "内科の受付の依頼"));

        var save = await SaveNrAsync(s.Physician, id, NrSaveBody(patient.Id, eDiabetes, revision, "糖尿病内科の受付へ"));
        Assert.Equal(HttpStatusCode.Conflict, save.StatusCode);
        Assert.Equal(ProblemOf("nutrition-request-context-mismatch"), await ProblemTypeAsync(save));
        Assert.Equal(HttpStatusCode.Conflict, (await FinalizeNrAsync(s.Physician, id, patient.Id, eDiabetes, revision)).StatusCode);
        Assert.Equal(0, await CountNrVersionsAsync(s.Tenant));
        Assert.Empty((await ListNrOkAsync(s.Physician, eDiabetes))["myDrafts"]!.AsArray());
        await FinalizeNrOkAsync(s.Physician, id, patient.Id, eInternal, revision);
        Assert.Empty((await ListNrOkAsync(s.Physician, eDiabetes))["finalized"]!.AsArray());
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    public async Task NR_H2_a_body_without_the_patient_or_encounter_and_an_unknown_id_are_400_or_404_and_write_nothing()
    {
        var c = await TwoNutritionPatientsAsync();
        var (id, revision) = await CreateNrOkAsync(c.S.Physician, c.E1, c.P1);
        var before = await NrRowsOfPatientAsync(c.P1);

        var noPatient = NrSaveBody(c.P1, c.E1, revision, "目的");
        noPatient.Remove("patientId");
        var noEncounter = NrSaveBody(c.P1, c.E1, revision, "目的");
        noEncounter.Remove("encounterId");
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveNrAsync(c.S.Physician, id, noPatient)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveNrAsync(c.S.Physician, id, noEncounter)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.S.Physician.PostAsync($"{Enc}/{c.E1}/nutrition-requests", new JsonObject { ["requestId"] = Guid.NewGuid().ToString() })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.S.Physician.PostAsync($"{Nr}/{id}/finalize", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["expectedRevision"] = revision })).StatusCode);

        var unknown = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.NotFound, (await SaveNrAsync(c.S.Physician, unknown, NrSaveBody(c.P1, c.E1, 1, "目的"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await FinalizeNrAsync(c.S.Physician, unknown, c.P1, c.E1, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CreateNrAsync(c.S.Physician, Guid.NewGuid().ToString(), c.P1)).StatusCode);
        Assert.Equal(before, await NrRowsOfPatientAsync(c.P1));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    [Trait("Hazard", "HZ-101")]
    public async Task ISO_another_clinics_staff_cannot_read_create_save_finalize_cancel_accept_or_open_and_the_answer_equals_that_of_a_nonexistent_id()
    {
        var c = await TwoNutritionPatientsAsync();
        var (id, revision) = await CreateNrOkAsync(c.S.Physician, c.E1, c.P1);
        revision = await SaveNrOkAsync(c.S.Physician, id, NrSaveBody(c.P1, c.E1, revision, "この医療機関だけの目的"));
        var (done, doneVersion) = await FinalizedNrAsync(c.S.Physician, c.P2, c.E2, "確定した目的");

        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var dietitian = (await StaffOfAsync(other.Tenant, Role.Dietitian, 56)).Browser;
        var before = (await NrRowsOfPatientAsync(c.P1), await NrRowsOfPatientAsync(c.P2));
        var ghost = Guid.NewGuid().ToString();

        static async Task<(HttpStatusCode, string)> Shape(HttpResponseMessage r) => (r.StatusCode, await ProblemTypeAsync(r));
        Assert.Equal(await Shape(await other.Physician.GetAsync($"{Enc}/{Guid.NewGuid()}/nutrition-requests")), await Shape(await other.Physician.GetAsync($"{Enc}/{c.E1}/nutrition-requests")));
        Assert.Equal(await Shape(await other.Physician.PostAsync($"{Enc}/{c.E1}/nutrition-requests", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = c.P1 })),
            await Shape(await other.Physician.PostAsync($"{Enc}/{Guid.NewGuid()}/nutrition-requests", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = c.P1 })));
        Assert.Equal(HttpStatusCode.NotFound, (await SaveNrAsync(other.Physician, id, NrSaveBody(c.P1, c.E1, revision, "他の医療機関から"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await FinalizeNrAsync(other.Physician, id, c.P1, c.E1, revision)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await DiscardNrAsync(other.Physician, id, c.P1, c.E1, revision)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CancelNrAsync(other.Physician, done, c.P2, c.E2, doneVersion)).StatusCode);
        Assert.Equal(await Shape(await OpenNrAsync(dietitian, ghost)), await Shape(await OpenNrAsync(dietitian, done)));
        Assert.Equal(await Shape(await AcceptNrAsync(dietitian, ghost, c.P2, doneVersion)), await Shape(await AcceptNrAsync(dietitian, done, c.P2, doneVersion)));
        Assert.DoesNotContain("確定した目的", await (await OpenNrAsync(dietitian, done)).Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        var list = await WorklistOkAsync(dietitian);
        Assert.Empty(list["requests"]!.AsArray()); // 他の医療機関の依頼は一覧に出ない

        Assert.Equal(before, (await NrRowsOfPatientAsync(c.P1), await NrRowsOfPatientAsync(c.P2)));
        Assert.Equal(0, await CountNrAcceptancesAsync(c.S.Tenant));
    }

    // ---------- 二度送り・取消（NR-8） ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    public async Task NR8_create_and_finalize_with_the_same_request_give_one_result_and_the_same_request_for_another_patient_is_409_request_id_reused()
    {
        var c = await TwoNutritionPatientsAsync();
        var request = Guid.NewGuid();
        var first = await CreateNrAsync(c.S.Physician, c.E1, c.P1, request);
        var second = await CreateNrAsync(c.S.Physician, c.E1, c.P1, request);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.True(second.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK);
        Assert.Equal((string)(await JsonOf(first))!["nutritionRequestId"]!, (string)(await JsonOf(second))!["nutritionRequestId"]!);
        Assert.Equal(1, await CountNrAsync(c.S.Tenant));

        // 同じ requestId を別の患者・別の受付に送っても、前の依頼（別の患者）の結果を返さず、何も作らない
        var reused = await CreateNrAsync(c.S.Physician, c.E2, c.P2, request);
        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);
        Assert.Equal(ProblemOf("request-id-reused"), await ProblemTypeAsync(reused));
        var reusedText = await reused.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(c.P1, reusedText, StringComparison.Ordinal);
        Assert.Equal(1, await CountNrAsync(c.S.Tenant));
        Assert.Equal((0L, 0L, 0L, 0L, 0L), await NrRowsOfPatientAsync(c.P2));

        var id = (string)(await JsonOf(first))!["nutritionRequestId"]!;
        var revision = await SaveNrOkAsync(c.S.Physician, id, NrSaveBody(c.P1, c.E1, 1, "二度押しの目的"));
        var finalizeRequest = Guid.NewGuid();
        var f1 = await FinalizeNrAsync(c.S.Physician, id, c.P1, c.E1, revision, finalizeRequest);
        var f2 = await FinalizeNrAsync(c.S.Physician, id, c.P1, c.E1, revision, finalizeRequest);
        Assert.Equal(HttpStatusCode.OK, f1.StatusCode);
        Assert.Equal(HttpStatusCode.OK, f2.StatusCode);
        Assert.Equal((string)(await JsonOf(f1))!["versionId"]!, (string)(await JsonOf(f2))!["versionId"]!);
        Assert.Equal(1, await CountNrVersionsAsync(c.S.Tenant));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    [Trait("Hazard", "HZ-101")]
    public async Task NR8_cancel_is_for_the_author_only_with_the_current_version_and_the_same_request_for_another_request_or_version_is_409_request_id_reused_and_cancels_nothing()
    {
        var c = await TwoNutritionPatientsAsync();
        var (a, aVersion) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, "P1 の依頼 A");
        var (b, bVersion) = await FinalizedNrAsync(c.S.Physician, c.P2, c.E2, "P2 の依頼 B");
        var r = Guid.NewGuid();

        // 作成者でない医師は取り消せない
        var other = await StaffOfAsync(c.S.Tenant, Role.Physician, 57);
        Assert.Equal(HttpStatusCode.Forbidden, (await CancelNrAsync(other.Browser, a, c.P1, c.E1, aVersion)).StatusCode);
        // 今の版でない expectedVersionId は 409
        Assert.Equal(HttpStatusCode.Conflict, (await CancelNrAsync(c.S.Physician, a, c.P1, c.E1, Guid.NewGuid().ToString())).StatusCode);
        Assert.Equal(0, await CountNrCancellationsAsync(c.S.Tenant));

        var first = await CancelNrAsync(c.S.Physician, a, c.P1, c.E1, aVersion, r);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(1, await CountNrCancellationsAsync(c.S.Tenant));

        // 同じ requestId を別の患者の別の依頼 B に送る：409 request-id-reused。B は取り消されず、A・P1 の中身は応答に入らない
        var reused = await CancelNrAsync(c.S.Physician, b, c.P2, c.E2, bVersion, r);
        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);
        Assert.Equal(ProblemOf("request-id-reused"), await ProblemTypeAsync(reused));
        var text = await reused.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(c.P1, text, StringComparison.Ordinal);
        Assert.DoesNotContain("P1 の依頼 A", text, StringComparison.Ordinal);
        Assert.Equal(1, await CountNrCancellationsAsync(c.S.Tenant));
        Assert.Equal((1L, 0L, 1L, 0L, 0L), await NrRowsOfPatientAsync(c.P2));
        var dietitian = (await StaffOfAsync(c.S.Tenant, Role.Dietitian, 58)).Browser;
        Assert.NotNull(RequestRow(await WorklistOkAsync(dietitian), b)); // B は受け付けていない依頼として一覧に残る

        // 同じ依頼 A に同じ requestId で expectedVersionId だけ変えても 409
        var changedVersion = await CancelNrAsync(c.S.Physician, a, c.P1, c.E1, Guid.NewGuid().ToString(), r);
        Assert.Equal(HttpStatusCode.Conflict, changedVersion.StatusCode);
        Assert.Equal(ProblemOf("request-id-reused"), await ProblemTypeAsync(changedVersion));
        // 同じ本文で送り直すと 200（同じ結果）で、取消の行は1つのまま
        Assert.Equal(HttpStatusCode.OK, (await CancelNrAsync(c.S.Physician, a, c.P1, c.E1, aVersion, r)).StatusCode);
        Assert.Equal(1, await CountNrCancellationsAsync(c.S.Tenant));
        // 別の requestId で取り消し直すと already-cancelled
        var again = await CancelNrAsync(c.S.Physician, a, c.P1, c.E1, aVersion);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(ProblemOf("already-cancelled"), await ProblemTypeAsync(again));
        Assert.Equal(1, await CountNrCancellationsAsync(c.S.Tenant));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    public async Task NR8_a_draft_cannot_be_cancelled_a_cancelled_request_is_listed_as_cancelled_and_can_be_cancelled_after_the_examination_finished()
    {
        var c = await TwoNutritionPatientsAsync();
        var (draftId, revision) = await CreateNrOkAsync(c.S.Physician, c.E1, c.P1);
        var draftCancel = await CancelNrAsync(c.S.Physician, draftId, c.P1, c.E1, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Conflict, draftCancel.StatusCode); // 下書きは破棄する
        Assert.Equal(HttpStatusCode.OK, (await DiscardNrAsync(c.S.Physician, draftId, c.P1, c.E1, revision)).StatusCode);

        var (id, versionId) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, "取り消す依頼");
        var (record, recordRevision) = await CreateDraftOkAsync(c.S.Physician, c.E1, c.P1);
        recordRevision = await SaveOkAsync(c.S.Physician, record, c.P1, c.E1, recordRevision, "架空の訴え", "", "", "");
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(c.S.Physician, record, c.P1, c.E1, recordRevision)).StatusCode);
        Assert.Equal("examination_finished", await StatusOfAsync(c.S.Clerk, c.E1));

        Assert.Equal(HttpStatusCode.OK, (await CancelNrAsync(c.S.Physician, id, c.P1, c.E1, versionId)).StatusCode);
        var list = await ListNrOkAsync(c.S.Physician, c.E1);
        Assert.Empty(list["finalized"]!.AsArray()); // 取消した依頼は「今の依頼」に出ない
        Assert.Equal(id, (string)Assert.Single(list["cancelled"]!.AsArray())!["nutritionRequestId"]!);
        Assert.Equal("examination_finished", await StatusOfAsync(c.S.Clerk, c.E1)); // 取消は受付の状態を変えない
    }

    // ---------- 記録の確定・受付の取消との関係（H1） ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    [Trait("Hazard", "HZ-103")]
    public async Task NR_H1_a_request_draft_blocks_the_record_finalize_and_finishes_only_after_it_is_settled_and_a_finished_encounter_takes_no_new_request()
    {
        var c = await TwoNutritionPatientsAsync();
        var (record, recordRevision) = await CreateDraftOkAsync(c.S.Physician, c.E1, c.P1);
        recordRevision = await SaveOkAsync(c.S.Physician, record, c.P1, c.E1, recordRevision, "架空の訴え", "", "", "");
        var (id, revision) = await CreateNrOkAsync(c.S.Physician, c.E1, c.P1);
        revision = await SaveNrOkAsync(c.S.Physician, id, NrSaveBody(c.P1, c.E1, revision, "下書きの目的"));

        var blocked = await FinalizeAsync(c.S.Physician, record, c.P1, c.E1, recordRevision);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal(ProblemOf("open-order-drafts"), await ProblemTypeAsync(blocked));
        Assert.DoesNotContain("下書きの目的", await blocked.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal); // 中身は返さない
        Assert.Equal("accepted", await StatusOfAsync(c.S.Clerk, c.E1));

        // 破棄すれば通る
        Assert.Equal(HttpStatusCode.OK, (await DiscardNrAsync(c.S.Physician, id, c.P1, c.E1, revision)).StatusCode);
        var (id2, revision2) = await CreateNrOkAsync(c.S.Physician, c.E1, c.P1);
        Assert.Equal(HttpStatusCode.Conflict, (await FinalizeAsync(c.S.Physician, record, c.P1, c.E1, recordRevision)).StatusCode); // 新しい下書きがまた止める
        revision2 = await SaveNrOkAsync(c.S.Physician, id2, NrSaveBody(c.P1, c.E1, revision2, "確定する目的"));
        await FinalizeNrOkAsync(c.S.Physician, id2, c.P1, c.E1, revision2);
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(c.S.Physician, record, c.P1, c.E1, recordRevision)).StatusCode);
        Assert.Equal("examination_finished", await StatusOfAsync(c.S.Clerk, c.E1));

        var after = await CreateNrAsync(c.S.Physician, c.E1, c.P1);
        Assert.Equal(HttpStatusCode.Conflict, after.StatusCode);
        Assert.Equal(ProblemOf("encounter-examination-finished"), await ProblemTypeAsync(after));
        Assert.Equal(2, await CountNrAsync(c.S.Tenant));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    public async Task NR_an_encounter_with_a_live_request_cannot_be_cancelled_until_the_request_is_discarded_or_cancelled()
    {
        var c = await TwoNutritionPatientsAsync();
        var (id, revision) = await CreateNrOkAsync(c.S.Physician, c.E1, c.P1);
        var withDraft = await CancelAsync(c.S.Clerk, c.E1, c.P1, "誤って受付");
        Assert.Equal(HttpStatusCode.Conflict, withDraft.StatusCode);
        Assert.Equal(ProblemOf("encounter-has-records"), await ProblemTypeAsync(withDraft));
        revision = await SaveNrOkAsync(c.S.Physician, id, NrSaveBody(c.P1, c.E1, revision, "目的"));
        var versionId = await FinalizeNrOkAsync(c.S.Physician, id, c.P1, c.E1, revision);
        Assert.Equal(HttpStatusCode.Conflict, (await CancelAsync(c.S.Clerk, c.E1, c.P1, "誤って受付")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CancelNrAsync(c.S.Physician, id, c.P1, c.E1, versionId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(c.S.Clerk, c.E1, c.P1, "誤って受付")).StatusCode);
    }

    // ---------- 監査（8節） ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    public async Task NR_each_step_is_audited_with_the_patient_and_the_free_text_is_not_in_the_audit_rows()
    {
        var c = await TwoNutritionPatientsAsync();
        const string Secret = "秘密のしるし架空の注意点";
        var (id, revision) = await CreateNrOkAsync(c.S.Physician, c.E1, c.P1);
        revision = await SaveNrOkAsync(c.S.Physician, id, NrSaveBody(c.P1, c.E1, revision, "目的の文字", "指導の文字", Secret));
        var versionId = await FinalizeNrOkAsync(c.S.Physician, id, c.P1, c.E1, revision);
        var (id2, revision2) = await CreateNrOkAsync(c.S.Physician, c.E1, c.P1);
        Assert.Equal(HttpStatusCode.OK, (await DiscardNrAsync(c.S.Physician, id2, c.P1, c.E1, revision2)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CancelNrAsync(c.S.Physician, id, c.P1, c.E1, versionId)).StatusCode);

        foreach (var action in new[] { "draft_created", "draft_saved", "finalized", "draft_discarded", "cancelled" })
        {
            Assert.True(await CountAuditAsync(c.S.Tenant, $"nutrition_request.{action}", c.P1, "succeeded") >= 1, $"監査に nutrition_request.{action} がない");
        }

        Assert.Equal(0, await CountAuditAsync(c.S.Tenant, "nutrition_request.finalized", c.P2));
        foreach (var text in new[] { "目的の文字", "指導の文字", Secret, "別の患者の依頼だった" })
        {
            Assert.False(await AuditRowsContainAsync(c.S.Tenant, text), $"監査に自由記述が入っている：{text}");
        }

        AssertLogsDoNotContain("目的の文字", "指導の文字", Secret);
    }
}
