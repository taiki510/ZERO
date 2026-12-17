using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 栄養指導の記録（#538、M3-09、リスクA）の受入試験：記録の作成・保存・確定（NG-2・NG-3・NG-11）、認可（NG-4）、患者の照合（NG-5）、
/// 結び付けられる依頼の状態（NG-6）、訂正・取消・破棄・版（NG-10）、時系列（NG-13）、冪等キー（NG-16）。実装より先に qa が書いた。
/// 設計：docs/specs/nutrition-records.md の 6.0〜6.4・7.1〜7.4・7.6・8・9節・11.1、ADR-0053。要求：REQ-306 の1〜5、REQ-701、CASE-01-R8・S4。
/// </summary>
public sealed class Issue538NutritionRecordAcceptanceTests : Issue538NutritionRecordTestBase
{
    // ---------- NG-2：依頼に結び付けて記録を書いて確定する（REQ-306 の1〜3、CASE-01-R8） ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-306-1")]
    [Trait("Req", "REQ-306-2")]
    [Trait("Req", "REQ-306-3")]
    [Trait("Case", "CASE-01-R8")]
    public async Task NG2_R8_a_dietitian_links_a_record_to_an_accepted_request_and_finalizes_it_with_time_minutes_form_and_content_and_the_version_keeps_them()
    {
        var c = await NgSetUpAsync();
        var (requestId, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1, "架空の試験：血糖の食事指導");
        var clinicalAt = await EncounterAcceptedAtAsync(c.E1);

        var (recordId, revision) = await CreateNgOkAsync(c.Dietitian, c.E1, c.P1, requestId);
        revision = await SaveNgOkAsync(c.Dietitian, recordId, NgSaveBody(c.P1, c.E1, revision, clinicalAt, 30, "individual",
            "架空の聞き取り：夕食が遅い", "架空の所見：体重 70.0kg", "架空の評価：夜の炭水化物が多い", "架空の計画：夕食の主食を半分にする"));
        var finalized = await OkJsonAsync(await FinalizeNgAsync(c.Dietitian, recordId, c.P1, c.E1, revision));

        Assert.Equal(recordId, (string)finalized["recordId"]!);
        Assert.Equal(1, (int)finalized["versionNumber"]!);
        Assert.NotNull(finalized["finalizedAt"]);
        Assert.Null(finalized["encounterStatus"]); // 受付の状態を変えないので返さない（6.3）
        var versionId = (string)finalized["versionId"]!;

        // 版の行に、指導の日時・時間・形・4欄・書き手・確定した職員が残る（CASE-01-R8）
        var row = JsonNode.Parse(await NgVersionRowAsync(versionId))!;
        Assert.Equal(30, (int)row["guidance_minutes"]!);
        Assert.Equal("individual", (string)row["guidance_form"]!);
        Assert.Equal(clinicalAt, row["clinical_at"]!.GetValue<DateTimeOffset>());
        Assert.Equal("架空の聞き取り：夕食が遅い", (string)row["subjective"]!);
        Assert.Equal("架空の所見：体重 70.0kg", (string)row["objective"]!);
        Assert.Equal("架空の評価：夜の炭水化物が多い", (string)row["assessment"]!);
        Assert.Equal("架空の計画：夕食の主食を半分にする", (string)row["plan"]!);
        Assert.Equal(c.DietitianStaff.StaffId.ToString(), (string)row["author"]!);
        Assert.Equal(c.DietitianStaff.StaffId.ToString(), (string)row["finalized_by"]!);
        Assert.Equal(c.P1, (string)row["patient_id"]!);

        // 記録の行に依頼と依頼した医師が残る（5.2）
        Assert.Equal(requestId, (await ScalarAdminAsync("SELECT nutrition_request_id::text FROM records.clinical_record WHERE id = @r", ("r", Guid.Parse(recordId)))) as string);
        Assert.Equal(c.S.PhysicianStaff.StaffId.ToString(),
            (await ScalarAdminAsync("SELECT nutrition_requested_by::text FROM records.clinical_record WHERE id = @r", ("r", Guid.Parse(recordId)))) as string);

        // 受付の状態は変わらない（accepted のまま。4.3）
        Assert.Equal("accepted", await StatusOfAsync(c.S.Clerk, c.E1));

        // 時系列・版の読みに依頼（依頼した医師）が出る
        var history = HistoryRow(await OkJsonAsync(await HistoryOfAsync(c.S.Physician, c.P1)), recordId)!;
        Assert.Equal(requestId, (string)history["nutritionRequest"]!["nutritionRequestId"]!);
        Assert.Equal(c.S.PhysicianStaff.StaffId.ToString(), (string)history["nutritionRequest"]!["requestedBy"]!["staffId"]!);
        Assert.Equal(30, (int)history["guidanceMinutes"]!);
        Assert.Equal("individual", (string)history["guidanceForm"]!);
        var versions = await OkJsonAsync(await VersionsOfAsync(c.S.Physician, recordId));
        Assert.Equal("nutrition_guidance", (string)versions["recordType"]!);
        Assert.Equal(requestId, (string)versions["nutritionRequest"]!["nutritionRequestId"]!);
        var version = await OkJsonAsync(await VersionOfAsync(c.S.Physician, recordId, versionId));
        Assert.Equal(30, (int)version["guidanceMinutes"]!);
        Assert.Equal("individual", (string)version["guidanceForm"]!);
        Assert.Equal("架空の計画：夕食の主食を半分にする", (string)version["plan"]!);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-306-3")]
    public async Task NG2_finalizing_a_nutrition_record_on_an_examination_finished_encounter_leaves_the_encounter_status_as_it_is()
    {
        var c = await NgSetUpAsync();
        var (requestId, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        var (soapId, soapRevision) = await CreateDraftOkAsync(c.S.Physician, c.E1, c.P1);
        soapRevision = await SaveOkAsync(c.S.Physician, soapId, c.P1, c.E1, soapRevision, "架空の訴え", "", "", "");
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(c.S.Physician, soapId, c.P1, c.E1, soapRevision)).StatusCode);
        Assert.Equal("examination_finished", await StatusOfAsync(c.S.Clerk, c.E1));

        await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, requestId);

        Assert.Equal("examination_finished", await StatusOfAsync(c.S.Clerk, c.E1));
    }

    // ---------- NG-3：依頼なしの記録（REQ-306 の1） ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-306-1")]
    public async Task NG3_a_record_without_a_request_can_be_finalized_shows_null_request_everywhere_is_nobodys_unread_and_cannot_be_marked_read()
    {
        var c = await NgSetUpAsync();
        var (recordId, versionId) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, null);

        Assert.Equal(1, await CountAsync("SELECT count(*) FROM records.clinical_record WHERE id = @r AND nutrition_request_id IS NULL AND nutrition_requested_by IS NULL",
            ("r", Guid.Parse(recordId))));
        // 時系列・受付ごとの読み・版の読みで nutritionRequest が null（項目はあって値が null。画面は「依頼なし」と出す）
        var history = HistoryRow(await OkJsonAsync(await HistoryOfAsync(c.S.Physician, c.P1)), recordId)!;
        Assert.True(history.AsObject().ContainsKey("nutritionRequest"));
        Assert.Null(history["nutritionRequest"]);
        var list = await ListNgOkAsync(c.Dietitian, c.E1);
        var row = list["finalizedVersions"]!.AsArray().Single(r => (string?)r!["recordId"] == recordId)!;
        Assert.True(row.AsObject().ContainsKey("nutritionRequest"));
        Assert.Null(row["nutritionRequest"]);
        var versions = await OkJsonAsync(await VersionsOfAsync(c.S.Physician, recordId));
        Assert.True(versions.AsObject().ContainsKey("nutritionRequest"));
        Assert.Null(versions["nutritionRequest"]);

        // 誰の未読にも出ない
        foreach (var browser in new[] { c.S.Physician, c.Physician2, c.Nurse, c.Dietitian })
            Assert.Null(UnreadRow(await UnreadItemsAsync(browser), recordId));

        // 既読の API は 403 not-requesting-physician で行が増えない
        var denialsBefore = await DenialsOfAsync(c.S.Tenant);
        await AssertProblemAsync(await MarkReadAsync(c.S.Physician, recordId, c.P1, versionId), HttpStatusCode.Forbidden, "not-requesting-physician");
        Assert.Equal(0, await CountReadsAsync(c.S.Tenant));
        Assert.True(await DenialsOfAsync(c.S.Tenant) > denialsBefore);
    }

    // ---------- NG-4：職種と記録の種類（REQ-701） ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-701")]
    public async Task NG4_a_dietitian_cannot_create_save_finalize_correct_void_or_discard_a_physician_soap_and_each_refusal_is_recorded()
    {
        var c = await NgSetUpAsync();
        // 医師の下書きと確定した記録（別の受付）
        var (draftId, draftRevision) = await CreateDraftOkAsync(c.S.Physician, c.E2, c.P2);
        var (soapId, soapRevision) = await CreateDraftOkAsync(c.S.Physician, c.E1, c.P1);
        soapRevision = await SaveOkAsync(c.S.Physician, soapId, c.P1, c.E1, soapRevision, "架空の訴え", "", "", "");
        var soapVersion = (string)(await JsonOf(await FinalizeAsync(c.S.Physician, soapId, c.P1, c.E1, soapRevision)))!["versionId"]!;
        var before = await NgTablesFingerprintAsync(c.S.Tenant);
        var denials = await DenialsOfAsync(c.S.Tenant);
        var at = await EncounterAcceptedAtAsync(c.E2);

        var calls = new (string Name, Func<Task<HttpResponseMessage>> Call)[]
        {
            ("作成", () => CreateRecordAsync(c.Dietitian, c.E1, c.P1)),
            ("保存", () => SaveAsync(c.Dietitian, draftId, SaveBody(c.P2, c.E2, draftRevision, "管理栄養士が書いた", "", "", "", at))),
            ("確定", () => FinalizeAsync(c.Dietitian, draftId, c.P2, c.E2, draftRevision)),
            ("訂正", () => c.Dietitian.PostAsync($"{Rec}/{soapId}/corrections", new JsonObject
            {
                ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = c.P1, ["encounterId"] = c.E1, ["baseVersionId"] = soapVersion,
            })),
            ("取消", () => c.Dietitian.PostAsync($"{Rec}/{soapId}/void", new JsonObject
            {
                ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = c.P1, ["encounterId"] = c.E1, ["versionId"] = soapVersion, ["reason"] = "架空の理由",
            })),
            ("破棄", () => c.Dietitian.PostAsync($"{Rec}/{draftId}/discard", new JsonObject
            {
                ["patientId"] = c.P2, ["encounterId"] = c.E2, ["versionNumber"] = 1, ["attemptNumber"] = 1, ["expectedRevision"] = draftRevision, ["reason"] = "架空の理由",
            })),
        };
        foreach (var (name, call) in calls)
        {
            var response = await call();
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{name}：管理栄養士の医師の記録の API が {(int)response.StatusCode}");
            var now = await DenialsOfAsync(c.S.Tenant);
            Assert.True(now > denials, $"{name}：拒否の記録が残っていない");
            denials = now;
        }

        Assert.Equal(before, await NgTablesFingerprintAsync(c.S.Tenant));
        Assert.Equal("examination_finished", await StatusOfAsync(c.S.Clerk, c.E1));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-701")]
    public async Task NG4_physicians_nurses_clerks_and_admins_cannot_call_the_nutrition_record_write_apis()
    {
        var c = await NgSetUpAsync();
        var (recordId, revision) = await CreateNgOkAsync(c.Dietitian, c.E1, c.P1, null);
        var (admin, _) = await StaffOfAsync(c.S.Tenant, Role.Admin, 64);
        var at = await EncounterAcceptedAtAsync(c.E1);
        var before = await NgTablesFingerprintAsync(c.S.Tenant);

        foreach (var (who, browser) in new[] { ("医師", c.S.Physician), ("看護師", c.Nurse), ("医事職員", c.S.Clerk), ("管理者", admin) })
        {
            var denials = await DenialsOfAsync(c.S.Tenant);
            var responses = new (string, HttpResponseMessage)[]
            {
                ("作成", await CreateNgAsync(browser, c.E1, c.P1, null)),
                ("保存", await SaveNgAsync(browser, recordId, NgSaveBody(c.P1, c.E1, revision, at))),
                ("確定", await FinalizeNgAsync(browser, recordId, c.P1, c.E1, revision)),
                ("破棄", await DiscardNgAsync(browser, recordId, c.P1, c.E1, 1, 1, revision)),
                ("結び付けられる依頼", await LinkableAsync(browser, c.P1)),
            };
            foreach (var (name, response) in responses)
                Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{who}の{name}が {(int)response.StatusCode}");
            Assert.True(await DenialsOfAsync(c.S.Tenant) > denials, $"{who}：拒否の記録が残っていない");
        }

        Assert.Equal(before, await NgTablesFingerprintAsync(c.S.Tenant));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-701")]
    public async Task NG4_a_physician_record_id_on_the_nutrition_api_and_a_nutrition_record_id_on_the_physician_api_are_404_with_the_same_body_as_a_missing_id()
    {
        var c = await NgSetUpAsync();
        var (soapId, soapRevision) = await CreateDraftOkAsync(c.S.Physician, c.E2, c.P2);
        var (ngId, ngRevision) = await CreateNgOkAsync(c.Dietitian, c.E1, c.P1, null);
        var at1 = await EncounterAcceptedAtAsync(c.E1);
        var at2 = await EncounterAcceptedAtAsync(c.E2);
        var missing = Guid.NewGuid().ToString();
        var before = await NgTablesFingerprintAsync(c.S.Tenant);

        // 管理栄養士が /api/nutrition-records/ に医師の記録の ID
        var wrongKind = await SaveNgAsync(c.Dietitian, soapId, NgSaveBody(c.P2, c.E2, soapRevision, at2));
        var none = await SaveNgAsync(c.Dietitian, missing, NgSaveBody(c.P2, c.E2, soapRevision, at2));
        Assert.Equal(HttpStatusCode.NotFound, wrongKind.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        Assert.Equal(await none.Content.ReadAsStringAsync(Ct), await wrongKind.Content.ReadAsStringAsync(Ct));
        var wrongKindFinalize = await FinalizeNgAsync(c.Dietitian, soapId, c.P2, c.E2, soapRevision);
        Assert.Equal(HttpStatusCode.NotFound, wrongKindFinalize.StatusCode);

        // 医師が /api/records/ に栄養指導の記録の ID
        var wrongKind2 = await SaveAsync(c.S.Physician, ngId, SaveBody(c.P1, c.E1, ngRevision, "医師が書いた", "", "", "", at1));
        var none2 = await SaveAsync(c.S.Physician, missing, SaveBody(c.P1, c.E1, ngRevision, "医師が書いた", "", "", "", at1));
        Assert.Equal(HttpStatusCode.NotFound, wrongKind2.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, none2.StatusCode);
        Assert.Equal(await none2.Content.ReadAsStringAsync(Ct), await wrongKind2.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await FinalizeAsync(c.S.Physician, ngId, c.P1, c.E1, ngRevision)).StatusCode);

        Assert.Equal(before, await NgTablesFingerprintAsync(c.S.Tenant));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-701")]
    public async Task NG4_physicians_and_nurses_can_read_nutrition_records_by_encounter_history_and_versions_and_clerks_cannot()
    {
        var c = await NgSetUpAsync();
        var (recordId, versionId) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, null, s: "架空の聞き取り：読める内容");

        foreach (var (who, browser) in new[] { ("医師", c.S.Physician), ("看護師", c.Nurse), ("管理栄養士", c.Dietitian2) })
        {
            var list = await ListNgOkAsync(browser, c.E1);
            Assert.Equal(c.P1, (string)list["patientId"]!);
            Assert.Equal(c.E1, (string)list["encounterId"]!);
            Assert.Contains(list["finalizedVersions"]!.AsArray(), r => (string?)r!["recordId"] == recordId);
            Assert.Empty(list["myDrafts"]!.AsArray());
            Assert.NotNull(HistoryRow(await OkJsonAsync(await HistoryOfAsync(browser, c.P1)), recordId));
            var version = await OkJsonAsync(await VersionOfAsync(browser, recordId, versionId));
            Assert.True("架空の聞き取り：読める内容" == (string?)version["subjective"], $"{who}が版を読めない");
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await ListNgAsync(c.S.Clerk, c.E1)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await HistoryOfAsync(c.S.Clerk, c.P1)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await VersionOfAsync(c.S.Clerk, recordId, versionId)).StatusCode);
    }

    // ---------- NG-5：患者の照合（共通の【患者の照合】） ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "M3-09")]
    [Trait("Hazard", "HZ-006")]
    [Trait("Hazard", "HZ-007")]
    public async Task NG5_linking_a_record_on_P1s_encounter_to_P1primes_accepted_request_is_409_patient_mismatch_writes_nothing_and_is_recorded_as_a_denial()
    {
        var c = await NgSetUpAsync();
        var (requestOfP2, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P2, c.E2);
        var before = await NgTablesFingerprintAsync(c.S.Tenant);
        var denials = await DenialsOfAsync(c.S.Tenant);

        await AssertProblemAsync(await CreateNgAsync(c.Dietitian, c.E1, c.P1, requestOfP2), HttpStatusCode.Conflict, "nutrition-request-patient-mismatch");

        Assert.Equal(before, await NgTablesFingerprintAsync(c.S.Tenant));
        Assert.Equal(0, await CountNgRecordsAsync(c.S.Tenant));
        Assert.True(await DenialsOfAsync(c.S.Tenant) > denials);

        // 本文の patientId が受付の患者と違う（P1 の受付に P1' と書いた）も 409、何も書かない
        await AssertProblemAsync(await CreateNgAsync(c.Dietitian, c.E1, c.P2, requestOfP2), HttpStatusCode.Conflict, "record-context-mismatch");
        await AssertProblemAsync(await CreateNgAsync(c.Dietitian, c.E1, c.P2, null), HttpStatusCode.Conflict, "record-context-mismatch");
        Assert.Equal(before, await NgTablesFingerprintAsync(c.S.Tenant));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "M3-09")]
    [Trait("Hazard", "HZ-006")]
    public async Task NG5_save_finalize_correct_void_discard_read_and_void_ack_with_another_patient_or_encounter_are_409_and_write_nothing()
    {
        var c = await NgSetUpAsync();
        var (requestId, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        var (finalizedId, finalizedVersion) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, requestId);
        var (draftId, draftRevision) = await CreateNgOkAsync(c.Dietitian2, c.E1, c.P1, requestId);
        var at = await EncounterAcceptedAtAsync(c.E1);
        var before = await NgTablesFingerprintAsync(c.S.Tenant);

        foreach (var (patient, encounter) in new[] { (c.P2, c.E1), (c.P1, c.E2), (c.P2, c.E2) })
        {
            var where = $"患者 {(patient == c.P1 ? "P1" : "P1'")}・受付 {(encounter == c.E1 ? "E1" : "E1'")}";
            await AssertProblemAsync(await SaveNgAsync(c.Dietitian2, draftId, NgSaveBody(patient, encounter, draftRevision, at)), HttpStatusCode.Conflict, "record-context-mismatch");
            await AssertProblemAsync(await FinalizeNgAsync(c.Dietitian2, draftId, patient, encounter, draftRevision), HttpStatusCode.Conflict, "record-context-mismatch");
            await AssertProblemAsync(await DiscardNgAsync(c.Dietitian2, draftId, patient, encounter, 1, 1, draftRevision), HttpStatusCode.Conflict, "record-context-mismatch");
            await AssertProblemAsync(await StartNgCorrectionAsync(c.Dietitian, finalizedId, patient, encounter, finalizedVersion), HttpStatusCode.Conflict, "record-context-mismatch");
            await AssertProblemAsync(await VoidNgAsync(c.Dietitian, finalizedId, patient, encounter, finalizedVersion), HttpStatusCode.Conflict, "record-context-mismatch");
            Assert.True(before == await NgTablesFingerprintAsync(c.S.Tenant), $"{where}：行が変わった");
        }

        // 既読・取消の確かめは本文の patientId だけを照らす（6.0）
        await AssertProblemAsync(await MarkReadAsync(c.S.Physician, finalizedId, c.P2, finalizedVersion), HttpStatusCode.Conflict, "record-context-mismatch");
        await AssertProblemAsync(await AckVoidAsync(c.S.Physician, finalizedId, c.P2), HttpStatusCode.Conflict, "record-context-mismatch");
        Assert.Equal(before, await NgTablesFingerprintAsync(c.S.Tenant));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "M3-09")]
    [Trait("Req", "NFR-020")]
    public async Task NG5_another_clinics_request_id_is_404_request_not_found_with_the_same_body_as_a_missing_id()
    {
        var c = await NgSetUpAsync();
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var otherDietitian = (await StaffOfAsync(other.Tenant, Role.Dietitian, 70)).Browser;
        var otherPatient = await RegisterOkAsync(other.Clerk, Person(1));
        var otherEncounter = await CreateOkAsync(other.Clerk, CreateBody(otherPatient.Id, other));
        var (otherRequest, _) = await AcceptedNrAsync(other.Physician, otherDietitian, otherPatient.Id, otherEncounter);
        var before = await NgTablesFingerprintAsync(c.S.Tenant);

        var foreign = await CreateNgAsync(c.Dietitian, c.E1, c.P1, otherRequest);
        var missing = await CreateNgAsync(c.Dietitian, c.E1, c.P1, Guid.NewGuid().ToString());

        await AssertProblemAsync(foreign, HttpStatusCode.NotFound, "nutrition-request-not-found");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(await missing.Content.ReadAsStringAsync(Ct), await foreign.Content.ReadAsStringAsync(Ct));
        Assert.Equal(before, await NgTablesFingerprintAsync(c.S.Tenant));
        Assert.Equal(0, await CountNgRecordsAsync(other.Tenant));
    }

    /// <summary>
    /// 結び付けられる依頼（7.6 の linkable。HZ-010、lessons.md の PR #860 の項）：同じ読みの P1・P1' の両方に受け付けた依頼を作り、P1 で呼ぶと P1 の依頼だけが返る。
    /// P1' の依頼の ID・目的・注意点は応答の本文のどこにもない。取消した・受け付けていない・下書きだけの依頼は返らない。
    /// </summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "M3-09")]
    [Trait("Hazard", "HZ-010")]
    public async Task NG5_HZ010_linkable_requests_of_P1_return_only_P1s_accepted_uncancelled_requests_and_nothing_of_P1prime()
    {
        var c = await NgSetUpAsync();
        var (mine, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1, "架空の目的：P1の依頼", "架空の注意：P1の注意");
        var (theirs, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P2, c.E2, "架空の目的：Pダッシュの依頼", "架空の注意：Pダッシュの注意");
        var (unaccepted, _) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, "架空の目的：受け付けていない");
        var (cancelled, cancelledVersion) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1, "架空の目的：取消した");
        Assert.Equal(HttpStatusCode.OK, (await CancelNrAsync(c.S.Physician, cancelled, c.P1, c.E1, cancelledVersion)).StatusCode);

        var response = await LinkableAsync(c.Dietitian, c.P1);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, raw);
        var json = JsonNode.Parse(raw)!;

        Assert.Equal(c.P1, (string)json["patientId"]!);
        Assert.Equal([mine], json["items"]!.AsArray().Select(r => (string)r!["nutritionRequestId"]!).ToArray());
        Assert.Equal("架空の目的：P1の依頼", (string)json["items"]![0]!["purpose"]!);
        foreach (var leak in new[] { theirs, "架空の目的：Pダッシュの依頼", "架空の注意：Pダッシュの注意", c.P2, unaccepted, cancelled })
            Assert.DoesNotContain(leak, raw, StringComparison.Ordinal);
    }

    // ---------- NG-6：依頼の状態（取消・受け付け・確定・診療日）と複数の記録 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "M3-09")]
    public async Task NG6_cancelled_unaccepted_draft_only_and_later_requests_are_409_and_write_nothing()
    {
        var c = await NgSetUpAsync();
        var (cancelled, cancelledVersion) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1, "架空の目的：取消");
        Assert.Equal(HttpStatusCode.OK, (await CancelNrAsync(c.S.Physician, cancelled, c.P1, c.E1, cancelledVersion)).StatusCode);
        var (unaccepted, _) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, "架空の目的：受け付け前");
        var (draftOnly, _) = await CreateNrOkAsync(c.S.Physician, c.E1, c.P1);
        // 記録の受付より後の診療日の受付で出た依頼：同じ患者の2つ目の受付で依頼を出し、記録の受付（E1）の診療日を1日前にずらす
        var later = await CreateOkAsync(c.S.Clerk, CreateBody(c.P1, c.S));
        var (laterRequest, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, later, "架空の目的：指導の後の依頼");
        await ShiftServiceDateAsync(c.E1, -1);
        var before = await NgTablesFingerprintAsync(c.S.Tenant);

        await AssertProblemAsync(await CreateNgAsync(c.Dietitian, c.E1, c.P1, cancelled), HttpStatusCode.Conflict, "nutrition-request-cancelled");
        await AssertProblemAsync(await CreateNgAsync(c.Dietitian, c.E1, c.P1, unaccepted), HttpStatusCode.Conflict, "nutrition-request-not-accepted");
        await AssertProblemAsync(await CreateNgAsync(c.Dietitian, c.E1, c.P1, draftOnly), HttpStatusCode.Conflict, "nutrition-request-not-finalized");
        await AssertProblemAsync(await CreateNgAsync(c.Dietitian, c.E1, c.P1, laterRequest), HttpStatusCode.Conflict, "nutrition-request-after-guidance");

        Assert.Equal(before, await NgTablesFingerprintAsync(c.S.Tenant));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "M3-09")]
    [Trait("Req", "REQ-306-1")]
    public async Task NG6_a_dietitian_other_than_the_one_who_accepted_can_link_and_a_request_can_have_a_second_record()
    {
        var c = await NgSetUpAsync();
        var (requestId, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        // 前の受付の依頼に、今日の受付で2回目の記録を結び付ける（同じ日・前の日の受付の依頼は結び付けられる）
        var second = await CreateOkAsync(c.S.Clerk, CreateBody(c.P1, c.S));

        var (first, _) = await FinalizedNgAsync(c.Dietitian2, c.E1, c.P1, requestId); // 受け付けたのは Dietitian、書くのは Dietitian2
        var (secondRecord, _) = await FinalizedNgAsync(c.Dietitian, second, c.P1, requestId);

        Assert.Equal(2, await CountAsync("SELECT count(*) FROM records.clinical_record WHERE nutrition_request_id = @r", ("r", Guid.Parse(requestId))));
        Assert.NotEqual(first, secondRecord);
    }

    // ---------- NG-10：訂正・取消・破棄・版（#422 の形） ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-321")]
    [Trait("Req", "REQ-323")]
    [Trait("Req", "REQ-324")]
    [Trait("Hazard", "HZ-103")]
    public async Task NG10_correction_keeps_every_version_as_finalized_and_does_not_change_the_linked_request()
    {
        var c = await NgSetUpAsync();
        var (requestId, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        var (recordId, v1) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, requestId, 30, "individual", "版1の聞き取り");
        var v1Row = await NgVersionRowAsync(v1);

        // 訂正の下書きは最新の版の時間・形・4欄を写す（6.4）
        var created = await OkJsonAsync(await StartNgCorrectionAsync(c.Dietitian, recordId, c.P1, c.E1, v1), HttpStatusCode.Created);
        Assert.Equal(2, (int)created["versionNumber"]!);
        var draft = (await ListNgOkAsync(c.Dietitian, c.E1))["myDrafts"]!.AsArray().Single(r => (string?)r!["recordId"] == recordId)!;
        Assert.Equal(30, (int)draft["guidanceMinutes"]!);
        Assert.Equal("individual", (string)draft["guidanceForm"]!);
        Assert.Equal("版1の聞き取り", (string)draft["subjective"]!);
        // 理由が空・全角の空白だけなら 400
        var at = await EncounterAcceptedAtAsync(c.E1);
        foreach (var blank in new[] { "", "　　" })
        {
            var refused = await SaveNgAsync(c.Dietitian, recordId, NgSaveBody(c.P1, c.E1, (int)created["revision"]!, at, 60, "group", "版2の聞き取り", correctionReason: blank));
            Assert.True(refused.StatusCode == HttpStatusCode.BadRequest, $"理由「{blank}」の保存が {(int)refused.StatusCode}");
        }

        var revision = await SaveNgOkAsync(c.Dietitian, recordId, NgSaveBody(c.P1, c.E1, (int)created["revision"]!, at, 60, "group", "版2の聞き取り", correctionReason: "架空の理由：時間の誤記"));
        var v2 = await FinalizeNgOkAsync(c.Dietitian, recordId, c.P1, c.E1, revision);

        Assert.Equal(v1Row, await NgVersionRowAsync(v1)); // 版1は変わらない
        var versions = await OkJsonAsync(await VersionsOfAsync(c.Dietitian, recordId));
        Assert.Equal(["current", "superseded"], versions["versions"]!.AsArray().Select(v => (string)v!["status"]!).ToArray());
        var b1 = await OkJsonAsync(await VersionOfAsync(c.Dietitian, recordId, v1));
        var b2 = await OkJsonAsync(await VersionOfAsync(c.Dietitian, recordId, v2));
        Assert.Equal((30, "individual", "版1の聞き取り"), ((int)b1["guidanceMinutes"]!, (string)b1["guidanceForm"]!, (string)b1["subjective"]!));
        Assert.Equal((60, "group", "版2の聞き取り"), ((int)b2["guidanceMinutes"]!, (string)b2["guidanceForm"]!, (string)b2["subjective"]!));
        // 訂正で依頼の結び付けは変わらない（3.2 の D）
        Assert.Equal(requestId, (string)versions["nutritionRequest"]!["nutritionRequestId"]!);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM records.clinical_record WHERE id = @r AND nutrition_request_id = @q",
            ("r", Guid.Parse(recordId)), ("q", Guid.Parse(requestId))));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-321")]
    [Trait("Req", "REQ-323")]
    [Trait("Hazard", "HZ-108")]
    public async Task NG10_only_the_author_corrects_voids_or_discards_and_voided_or_discarded_records_cannot_be_continued()
    {
        var c = await NgSetUpAsync();
        var (recordId, v1) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, null);
        var (draftId, draftRevision) = await CreateNgOkAsync(c.Dietitian, c.E2, c.P2, null);
        var at2 = await EncounterAcceptedAtAsync(c.E2);
        var before = await NgTablesFingerprintAsync(c.S.Tenant);

        // ほかの管理栄養士は 403
        Assert.Equal(HttpStatusCode.Forbidden, (await StartNgCorrectionAsync(c.Dietitian2, recordId, c.P1, c.E1, v1)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await VoidNgAsync(c.Dietitian2, recordId, c.P1, c.E1, v1)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SaveNgAsync(c.Dietitian2, draftId, NgSaveBody(c.P2, c.E2, draftRevision, at2))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await DiscardNgAsync(c.Dietitian2, draftId, c.P2, c.E2, 1, 1, draftRevision)).StatusCode);
        // 取消の理由が空・全角の空白だけなら 400
        Assert.Equal(HttpStatusCode.BadRequest, (await VoidNgAsync(c.Dietitian, recordId, c.P1, c.E1, v1, "")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await VoidNgAsync(c.Dietitian, recordId, c.P1, c.E1, v1, "　")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await DiscardNgAsync(c.Dietitian, draftId, c.P2, c.E2, 1, 1, draftRevision, "　")).StatusCode);
        Assert.Equal(before, await NgTablesFingerprintAsync(c.S.Tenant));

        // 取消の後の訂正は 409
        await VoidNgOkAsync(c.Dietitian, recordId, c.P1, c.E1, v1);
        Assert.Equal(HttpStatusCode.Conflict, (await StartNgCorrectionAsync(c.Dietitian, recordId, c.P1, c.E1, v1)).StatusCode);
        var versions = await OkJsonAsync(await VersionsOfAsync(c.Dietitian, recordId));
        Assert.Equal(["voided"], versions["versions"]!.AsArray().Select(v => (string)v!["status"]!).ToArray());

        // 破棄の後の保存・確定は 409
        Assert.Equal(HttpStatusCode.OK, (await DiscardNgAsync(c.Dietitian, draftId, c.P2, c.E2, 1, 1, draftRevision)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SaveNgAsync(c.Dietitian, draftId, NgSaveBody(c.P2, c.E2, draftRevision, at2))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await FinalizeNgAsync(c.Dietitian, draftId, c.P2, c.E2, draftRevision)).StatusCode);
    }

    // ---------- NG-11：ソフトが中身を作らない（REQ-306 の5、CASE-01-S4） ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-306-5")]
    [Trait("Case", "CASE-01-S4")]
    public async Task NG11_S4_a_new_draft_is_empty_with_no_minutes_or_form_and_nothing_of_the_request_is_copied_into_it()
    {
        var c = await NgSetUpAsync();
        var (requestId, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1, "架空の目的：独自の目的の文", "架空の注意：独自の注意の文");

        var (recordId, revision) = await CreateNgOkAsync(c.Dietitian, c.E1, c.P1, requestId);

        Assert.Equal(1, revision);
        var draft = (await ListNgOkAsync(c.Dietitian, c.E1))["myDrafts"]!.AsArray().Single(r => (string?)r!["recordId"] == recordId)!;
        foreach (var field in new[] { "subjective", "objective", "assessment", "plan" })
            Assert.True((string?)draft[field] == "", $"{field} が空でない");
        Assert.Null(draft["guidanceMinutes"]);
        Assert.Null(draft["guidanceForm"]);
        var row = JsonNode.Parse((string)(await ScalarAdminAsync("SELECT row_to_json(d)::text FROM records.record_draft d WHERE record_id = @r", ("r", Guid.Parse(recordId))))!)!;
        Assert.Null(row["guidance_minutes"]);
        Assert.Null(row["guidance_form"]);
        var rowText = row.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        Assert.DoesNotContain("独自の目的の文", rowText, StringComparison.Ordinal);
        Assert.DoesNotContain("独自の注意の文", rowText, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-306-2")]
    [Trait("Req", "REQ-306-5")]
    public async Task NG11_unknown_fields_out_of_range_minutes_unknown_forms_and_a_finalize_without_minutes_or_form_are_refused()
    {
        var c = await NgSetUpAsync();
        var (recordId, revision) = await CreateNgOkAsync(c.Dietitian, c.E1, c.P1, null);
        var at = await EncounterAcceptedAtAsync(c.E1);

        foreach (var extra in new[] { "quotedLabResults", "targetEnergyKcal", "suggestedPlan" })
        {
            var body = NgSaveBody(c.P1, c.E1, revision, at);
            body[extra] = "架空の値";
            Assert.True((await SaveNgAsync(c.Dietitian, recordId, body)).StatusCode == HttpStatusCode.BadRequest, $"{extra} を受けた");
        }

        foreach (var minutes in new[] { 0, 601, -1 })
            await AssertProblemAsync(await SaveNgAsync(c.Dietitian, recordId, NgSaveBody(c.P1, c.E1, revision, at, minutes)), HttpStatusCode.BadRequest, "guidance-minutes-out-of-range");
        foreach (var form in new[] { "phone", "Individual", "" })
            Assert.Equal(HttpStatusCode.BadRequest, (await SaveNgAsync(c.Dietitian, recordId, NgSaveBody(c.P1, c.E1, revision, at, 30, form))).StatusCode);
        // 医師の記録の API の本文に栄養指導の項目を足すと 400（7.1）
        var (soapId, soapRevision) = await CreateDraftOkAsync(c.S.Physician, c.E2, c.P2);
        var soapBody = SaveBody(c.P2, c.E2, soapRevision, "架空の訴え", "", "", "", await EncounterAcceptedAtAsync(c.E2));
        soapBody["guidanceMinutes"] = 30;
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(c.S.Physician, soapId, soapBody)).StatusCode);

        // 時間・形のどちらかがない確定は 400 nutrition-record-incomplete
        revision = await SaveNgOkAsync(c.Dietitian, recordId, NgSaveBody(c.P1, c.E1, revision, at, null, "individual"));
        await AssertProblemAsync(await FinalizeNgAsync(c.Dietitian, recordId, c.P1, c.E1, revision), HttpStatusCode.BadRequest, "nutrition-record-incomplete");
        revision = await SaveNgOkAsync(c.Dietitian, recordId, NgSaveBody(c.P1, c.E1, revision, at, 30, null));
        await AssertProblemAsync(await FinalizeNgAsync(c.Dietitian, recordId, c.P1, c.E1, revision), HttpStatusCode.BadRequest, "nutrition-record-incomplete");
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM records.record_version WHERE record_id = @r", ("r", Guid.Parse(recordId))));

        // 4欄が空なら all-fields-empty、指導の日時が診療日の外なら clinical-at-outside-service-date（保存は受ける）
        revision = await SaveNgOkAsync(c.Dietitian, recordId, NgSaveBody(c.P1, c.E1, revision, at, 30, "group", "", "", "", ""));
        await AssertProblemAsync(await FinalizeNgAsync(c.Dietitian, recordId, c.P1, c.E1, revision), HttpStatusCode.BadRequest, "all-fields-empty");
        revision = await SaveNgOkAsync(c.Dietitian, recordId, NgSaveBody(c.P1, c.E1, revision, at.AddDays(-2), 30, "group"));
        await AssertProblemAsync(await FinalizeNgAsync(c.Dietitian, recordId, c.P1, c.E1, revision), HttpStatusCode.BadRequest, "clinical-at-outside-service-date");
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM records.record_version WHERE record_id = @r", ("r", Guid.Parse(recordId))));
    }

    // ---------- NG-13：時系列（REQ-302、場面8） ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-302")]
    [Trait("Case", "CASE-01")]
    public async Task NG13_history_shows_nutrition_records_as_dietitian_profession_filters_by_it_and_shows_voided_ones_only_with_includeVoided()
    {
        var c = await NgSetUpAsync();
        var (previous, _) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, null, s: "架空の前回の聞き取り");
        var second = await CreateOkAsync(c.S.Clerk, CreateBody(c.P1, c.S));
        var (voided, voidedVersion) = await FinalizedNgAsync(c.Dietitian, second, c.P1, null, s: "架空の取消す聞き取り");
        await VoidNgOkAsync(c.Dietitian, voided, c.P1, second, voidedVersion);
        var (soapId, soapRevision) = await CreateDraftOkAsync(c.S.Physician, second, c.P1);
        soapRevision = await SaveOkAsync(c.S.Physician, soapId, c.P1, second, soapRevision, "架空の訴え", "", "", "");
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(c.S.Physician, soapId, c.P1, second, soapRevision)).StatusCode);

        // 管理栄養士が前回の栄養指導の記録を読める
        var all = await OkJsonAsync(await HistoryOfAsync(c.Dietitian2, c.P1));
        var row = HistoryRow(all, previous)!;
        Assert.Equal("nutrition_guidance", (string)row["recordType"]!);
        Assert.Equal("dietitian", (string)row["profession"]!);
        Assert.Equal("架空の前回の聞き取り", (string)row["subjective"]!);
        Assert.Null(HistoryRow(all, voided));

        var dietitianOnly = await OkJsonAsync(await HistoryOfAsync(c.S.Physician, c.P1, "?profession=dietitian"));
        Assert.Equal([previous], dietitianOnly["records"]!.AsArray().Select(r => (string)r!["recordId"]!).ToArray());
        var byType = await OkJsonAsync(await HistoryOfAsync(c.S.Physician, c.P1, "?recordType=nutrition_guidance"));
        Assert.Equal([previous], byType["records"]!.AsArray().Select(r => (string)r!["recordId"]!).ToArray());
        var physicianOnly = await OkJsonAsync(await HistoryOfAsync(c.S.Physician, c.P1, "?profession=physician"));
        Assert.Equal([soapId], physicianOnly["records"]!.AsArray().Select(r => (string)r!["recordId"]!).ToArray());

        var withVoided = await OkJsonAsync(await HistoryOfAsync(c.S.Physician, c.P1, "?includeVoided=true&profession=dietitian"));
        Assert.NotNull(HistoryRow(withVoided, voided)!["voiding"]);
    }

    // ---------- NG-16：冪等キー ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "M3-09")]
    public async Task NG16_the_same_request_id_for_another_encounter_or_another_request_is_409_reused_and_the_same_body_returns_the_same_record()
    {
        var c = await NgSetUpAsync();
        var (request1, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1, "架空の目的：一つ目");
        var (request2, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1, "架空の目的：二つ目");
        var (requestP2, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P2, c.E2);
        var r = Guid.NewGuid();

        var first = await OkJsonAsync(await CreateNgAsync(c.Dietitian, c.E1, c.P1, request1, r), HttpStatusCode.Created);
        var again = await OkJsonAsync(await CreateNgAsync(c.Dietitian, c.E1, c.P1, request1, r));
        Assert.Equal((string)first["recordId"]!, (string)again["recordId"]!);
        Assert.Equal((int)first["revision"]!, (int)again["revision"]!);
        Assert.Equal(1, await CountNgRecordsAsync(c.S.Tenant));

        foreach (var (encounter, patient, request, what) in new[]
                 {
                     (c.E2, c.P2, (string?)requestP2, "P1' の受付"), (c.E1, c.P1, (string?)request2, "同じ受付の別の依頼"), (c.E1, c.P1, (string?)null, "依頼なし"),
                 })
        {
            var reused = await CreateNgAsync(c.Dietitian, encounter, patient, request, r);
            var body = await reused.Content.ReadAsStringAsync(Ct);
            Assert.True(reused.StatusCode == HttpStatusCode.Conflict && body.Contains(Problem("request-id-reused"), StringComparison.Ordinal), $"{what}：{(int)reused.StatusCode} {body}");
            Assert.DoesNotContain((string)first["recordId"]!, body, StringComparison.Ordinal); // 前の記録を返さない
        }

        Assert.Equal(1, await CountNgRecordsAsync(c.S.Tenant));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "M3-09")]
    public async Task NG16_read_void_ack_and_cancellation_ack_with_a_reused_request_id_for_another_target_are_409_and_the_same_body_is_200()
    {
        var c = await NgSetUpAsync();
        var (requestA, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        var (recordA, versionA) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, requestA);
        var (recordB, versionB) = await FinalizedNgAsync(c.Dietitian, c.E2, c.P2, (await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P2, c.E2)).Id);

        // 既読
        var r = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.OK, (await MarkReadAsync(c.S.Physician, recordA, c.P1, versionA, r)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await MarkReadAsync(c.S.Physician, recordA, c.P1, versionA, r)).StatusCode);
        await AssertProblemAsync(await MarkReadAsync(c.S.Physician, recordB, c.P2, versionB, r), HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal(1, await CountReadsAsync(c.S.Tenant));

        // 取消の確かめ（読んだ記録を2つとも取消す）
        Assert.Equal(HttpStatusCode.OK, (await MarkReadAsync(c.S.Physician, recordB, c.P2, versionB)).StatusCode);
        await VoidNgOkAsync(c.Dietitian, recordA, c.P1, c.E1, versionA);
        await VoidNgOkAsync(c.Dietitian, recordB, c.P2, c.E2, versionB);
        var a = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.OK, (await AckVoidAsync(c.S.Physician, recordA, c.P1, a)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await AckVoidAsync(c.S.Physician, recordA, c.P1, a)).StatusCode);
        await AssertProblemAsync(await AckVoidAsync(c.S.Physician, recordB, c.P2, a), HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal(1, await CountVoidAcksAsync(c.S.Tenant));

        // 依頼の取消の確かめ（受け付けた後に取消した依頼2つ。記録は取消してあるので依頼を取消せる）
        var (cancel1, cancel1Version) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1, "架空の目的：取消1");
        var (cancel2, cancel2Version) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P2, c.E2, "架空の目的：取消2");
        Assert.Equal(HttpStatusCode.OK, (await CancelNrAsync(c.S.Physician, cancel1, c.P1, c.E1, cancel1Version)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CancelNrAsync(c.S.Physician, cancel2, c.P2, c.E2, cancel2Version)).StatusCode);
        var k = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.OK, (await AckCancellationAsync(c.Dietitian, cancel1, c.P1, k)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await AckCancellationAsync(c.Dietitian, cancel1, c.P1, k)).StatusCode);
        await AssertProblemAsync(await AckCancellationAsync(c.Dietitian, cancel2, c.P2, k), HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal(1, await CountCancellationAcksAsync(c.S.Tenant));
    }
}
