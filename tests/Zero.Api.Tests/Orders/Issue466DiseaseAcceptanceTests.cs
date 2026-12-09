using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 病名の確定（#466、リスクA）の受入試験のうち、API で確かめるもの（設計メモ docs/specs/diseases.md 11.1 の DZ-07・DZ-10〜DZ-13・DZ-20〜DZ-22・DZ-26 と、
/// 7.2 の入力の検査、途中で止まった場合）。実装より先に qa が書いた。実装前なので Status=Pending（CI では落ちる。実装の PR がこのブランチの上に作られる）。
/// 受入条件（#466）：1 患者に属し医師の確定で版ができる、2 版が encounter_id を持つ、5 版は書き換えず訂正は新しい版、6 患者単位・操作単位の認可と医療機関の分離。
/// 公開の読み（受入条件3・4）は Issue466DiseaseBillingReadTests、DB の守りは Issue466DiseaseDatabaseTests、順番は Issue466DiseaseOrderIndependenceTests。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue466DiseaseAcceptanceTests : DiseasesTestBase
{
    // ---------- DZ-10：付ける（受入条件1・2） ----------

    [Fact]
    [Trait("Req", "REQ-401")]
    [Trait("Req", "REQ-320")]
    public async Task DZ10_AC1_AC2_a_physician_adds_a_disease_and_version_1_is_finalized_on_the_encounter_by_the_physician_and_a_resend_returns_the_same_version()
    {
        var (s, m, patientId, encounterId) = await OneDiseaseEncounterAsync();
        var requestId = Guid.NewGuid();
        var body = Disease(Coded(m, T2dm), [Mod(m, ModAcute)], primary: true);

        var first = await AddDiseaseAsync(s.Physician, encounterId, patientId, body, requestId);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var firstJson = (await JsonOf(first))!;
        var firstText = await first.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(T2dmName, firstText, StringComparison.Ordinal); // 書き込みの応答は中身を返さない（7節）
        var diseaseId = (string)firstJson["diseaseId"]!;
        var versionId = (string)firstJson["versionId"]!;
        Assert.Equal(1, (int)firstJson["versionNumber"]!);

        // 二度押し：同じ requestId で同じ中身なら同じ版（版は1つ、確定日時も同じ。9節）
        var second = await AddDiseaseAsync(s.Physician, encounterId, patientId, body, requestId);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var secondJson = (await JsonOf(second))!;
        Assert.Equal(diseaseId, (string)secondJson["diseaseId"]!);
        Assert.Equal(versionId, (string)secondJson["versionId"]!);
        Assert.Equal(firstJson["finalizedAt"]!.GetValue<DateTimeOffset>(), secondJson["finalizedAt"]!.GetValue<DateTimeOffset>());
        Assert.Equal((1L, 1L, 1L, 1L), await DiseaseRowsOfPatientAsync(patientId));

        // 同じ requestId で中身が違えば 409 request-id-reused（6.2 の2）
        var reused = await AddDiseaseAsync(s.Physician, encounterId, patientId, Disease(Coded(m, Htn)), requestId);
        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);
        Assert.Equal(ProblemOf("request-id-reused"), await ProblemTypeAsync(reused));

        // DB：病名は患者に属し、版1は受付で確定、確定した人は医師（サーバーが入れる）、版1の受付は病名の付けた受付と同じ（5.3）
        var v = Guid.Parse(versionId);
        Assert.Equal(Guid.Parse(patientId), (Guid)(await ScalarAdminAsync("SELECT patient_id FROM orders.disease WHERE id = @d", ("d", Guid.Parse(diseaseId))))!);
        Assert.Equal(Guid.Parse(encounterId), (Guid)(await ScalarAdminAsync("SELECT encounter_id FROM orders.disease_version WHERE id = @v", ("v", v)))!);
        Assert.Equal(Guid.Parse(encounterId), (Guid)(await ScalarAdminAsync("SELECT created_encounter_id FROM orders.disease WHERE id = @d", ("d", Guid.Parse(diseaseId))))!);
        Assert.Equal(s.PhysicianStaff.StaffId, (Guid)(await ScalarAdminAsync("SELECT finalized_by FROM orders.disease_version WHERE id = @v", ("v", v)))!);
        Assert.Equal("added", (string)(await ScalarAdminAsync("SELECT change_kind FROM orders.disease_version WHERE id = @v", ("v", v)))!);
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "disease.added", patientId));

        // 病名は受付の状態を進めない（4.4）
        Assert.Equal("accepted", await StatusOfAsync(s.Clerk, encounterId));

        // 一覧：先頭に受付と患者、今の版に確定した医師・受付・コード化の名前・修飾語・表示名
        var list = await ListDiseasesOkAsync(s.Physician, encounterId);
        Assert.Equal(encounterId, (string)list["encounterId"]!);
        Assert.Equal(patientId, (string)list["patientId"]!);
        var row = Assert.Single(list["current"]!.AsArray())!;
        Assert.Equal(diseaseId, (string)row["diseaseId"]!);
        Assert.Equal(versionId, (string)row["versionId"]!);
        Assert.Equal("added", (string)row["changeKind"]!);
        Assert.True((bool)row["name"]!["coded"]!);
        Assert.Equal(T2dm, (string)row["name"]!["code"]!);
        Assert.Equal("9000001", (string)row["name"]!["claimCode"]!);
        Assert.Equal(T2dmName, (string)row["name"]!["name"]!);
        Assert.Equal(MasterSource, (string)row["name"]!["source"]!);
        Assert.Equal("急性" + T2dmName, (string)row["displayName"]!);
        Assert.Equal("9101", (string)Assert.Single(row["modifiers"]!.AsArray())!["claimCode"]!);
        Assert.Equal(Started, (string)row["startedOn"]!);
        Assert.True((bool)row["primary"]!);
        Assert.False((bool)row["suspected"]!);
        Assert.Equal("none", (string)row["outcome"]!);
        Assert.Equal(s.PhysicianStaff.StaffId.ToString(), (string)row["finalizedBy"]!["staffId"]!);
        Assert.Equal(encounterId, (string)row["encounterId"]!);
        Assert.True((bool)row["changedInThisEncounter"]!);
        Assert.Equal("ok", (string)row["availability"]!);
    }

    [Fact]
    [Trait("Req", "REQ-401-1")]
    public async Task DZ10_AC1_an_uncoded_disease_is_added_with_the_physicians_text_and_is_marked_as_not_from_the_master()
    {
        var (s, _, patientId, encounterId) = await OneDiseaseEncounterAsync();

        var (diseaseId, _) = await AddDiseaseOkAsync(s.Physician, encounterId, patientId, Disease(Uncoded("  架空の未コード化病名  ")));

        Assert.Null(await ScalarAdminAsync("SELECT disease_code FROM orders.disease_content WHERE disease_id = @d", ("d", Guid.Parse(diseaseId))));
        Assert.Null(await ScalarAdminAsync("SELECT disease_release_id FROM orders.disease_content WHERE disease_id = @d", ("d", Guid.Parse(diseaseId))));
        Assert.Equal("架空の未コード化病名", (string)(await ScalarAdminAsync("SELECT disease_name FROM orders.disease_content WHERE disease_id = @d", ("d", Guid.Parse(diseaseId))))!);
        var row = Assert.Single((await ListDiseasesOkAsync(s.Physician, encounterId))["current"]!.AsArray())!;
        Assert.False((bool)row["name"]!["coded"]!);
        Assert.Equal("架空の未コード化病名", (string)row["name"]!["name"]!);
    }

    // ---------- DZ-11：変える（受入条件1・5） ----------

    [Fact]
    [Trait("Req", "REQ-401-3")]
    [Trait("Req", "REQ-321")]
    public async Task DZ11_AC5_outcome_updated_and_corrected_make_versions_2_3_4_and_earlier_versions_and_contents_do_not_change()
    {
        var (s, m, patientId, e1) = await OneDiseaseEncounterAsync();
        var (diseaseId, v1) = await AddDiseaseOkAsync(s.Physician, e1, patientId, Disease(Coded(m, Htn), suspected: true));
        var fp1 = await DiseaseVersionFingerprintAsync(v1);
        var e2 = await NextEncounterAsync(s, patientId);

        // updated：疑いを外す（経過による変更）
        var v2 = await ChangeDiseaseOkAsync(s.Physician, diseaseId, patientId, e2, v1, "updated", Disease(Coded(m, Htn), suspected: false));
        Assert.Equal(fp1, await DiseaseVersionFingerprintAsync(v1));
        var fp2 = await DiseaseVersionFingerprintAsync(v2);

        // outcome：転帰と転帰日
        var v3 = await ChangeDiseaseOkAsync(s.Physician, diseaseId, patientId, e2, v2, "outcome", Disease(Coded(m, Htn), outcome: Outcome("cured", OutcomeDay)));
        Assert.Equal(fp1, await DiseaseVersionFingerprintAsync(v1));
        Assert.Equal(fp2, await DiseaseVersionFingerprintAsync(v2));

        // corrected：開始日を直す（理由が要る）
        var reason = "架空の訂正理由：開始日の誤記";
        var v4 = await ChangeDiseaseOkAsync(s.Physician, diseaseId, patientId, e2, v3, "corrected",
            Disease(Coded(m, Htn), startedOn: "2025-03-01", outcome: Outcome("cured", OutcomeDay)), reason);
        Assert.Equal(fp1, await DiseaseVersionFingerprintAsync(v1));
        Assert.Equal(fp2, await DiseaseVersionFingerprintAsync(v2));

        // 版の連なり：番号 1〜4、前の版を指し、版ごとに中身は別の行（4つ）、病名は1つ
        foreach (var (version, number, previous, kind) in new[] { (v2, 2, v1, "updated"), (v3, 3, v2, "outcome"), (v4, 4, v3, "corrected") })
        {
            var g = Guid.Parse(version);
            Assert.Equal(number, Convert.ToInt32(await ScalarAdminAsync("SELECT version_number FROM orders.disease_version WHERE id = @v", ("v", g)), System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(Guid.Parse(previous), (Guid)(await ScalarAdminAsync("SELECT supersedes_version_id FROM orders.disease_version WHERE id = @v", ("v", g)))!);
            Assert.Equal(kind, (string)(await ScalarAdminAsync("SELECT change_kind FROM orders.disease_version WHERE id = @v", ("v", g)))!);
            Assert.Equal(Guid.Parse(e2), (Guid)(await ScalarAdminAsync("SELECT encounter_id FROM orders.disease_version WHERE id = @v", ("v", g)))!); // 変えた受付（6.3 の8）
        }

        Assert.Equal(reason, (string)(await ScalarAdminAsync("SELECT correction_reason FROM orders.disease_version WHERE id = @v", ("v", Guid.Parse(v4))))!);
        Assert.Equal((1L, 4L, 0L, 4L), await DiseaseRowsOfPatientAsync(patientId));
        Assert.Equal(3, await CountAuditAsync(s.Tenant, "disease.version_finalized", patientId));

        // 一覧の今の版は版4だけ、版の履歴は4つ
        var current = Assert.Single((await ListDiseasesOkAsync(s.Physician, e2))["current"]!.AsArray())!;
        Assert.Equal(v4, (string)current["versionId"]!);
        Assert.Equal(4, (int)current["versionNumber"]!);
        Assert.Equal("cured", (string)current["outcome"]!);
        Assert.Equal(OutcomeDay, (string)current["outcomeOn"]!);
        var history = await HistoryAsync(s.Physician, diseaseId, e2);
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        var historyJson = (await JsonOf(history))!;
        Assert.Equal(patientId, (string)historyJson["patientId"]!);
        Assert.Equal(4, historyJson["versions"]!.AsArray().Count);
    }

    [Fact]
    [Trait("Req", "REQ-401")]
    public async Task DZ11_AC5_a_change_that_touches_fields_its_kind_may_not_change_or_changes_nothing_is_400_and_adds_no_version()
    {
        var (s, m, patientId, encounterId) = await OneDiseaseEncounterAsync();
        var (diseaseId, v1) = await AddDiseaseOkAsync(s.Physician, encounterId, patientId, Disease(Coded(m, Htn), suspected: true));
        var before = await DiseaseRowsOfPatientAsync(patientId);

        async Task Expect400(string kind, JsonObject disease, string code, string? reason = null)
        {
            var response = await ChangeDiseaseAsync(s.Physician, diseaseId, ChangeBody(patientId, encounterId, v1, kind, disease, reason));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains(code, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        // outcome は転帰と転帰日だけ、updated は疑い・主病だけ（4.1）
        await Expect400("outcome", Disease(Coded(m, T2dm), suspected: true, outcome: Outcome("cured", OutcomeDay)), "disease-change-kind-mismatch");
        await Expect400("outcome", Disease(Coded(m, Htn), startedOn: "2025-03-01", suspected: true, outcome: Outcome("cured", OutcomeDay)), "disease-change-kind-mismatch");
        await Expect400("updated", Disease(Coded(m, Htn), [Mod(m, ModAcute)], suspected: false), "disease-change-kind-mismatch");
        await Expect400("updated", Disease(Coded(m, Htn), suspected: true, outcome: Outcome("cured", OutcomeDay)), "disease-change-kind-mismatch");
        // 変化なし
        await Expect400("updated", Disease(Coded(m, Htn), suspected: true), "disease-no-change");
        await Expect400("corrected", Disease(Coded(m, Htn), suspected: true), "disease-no-change", "架空の理由");
        // 訂正の理由がない・空白だけ・501文字
        await Expect400("corrected", Disease(Coded(m, Htn), startedOn: "2025-03-01", suspected: true), "correction-reason-required");
        await Expect400("corrected", Disease(Coded(m, Htn), startedOn: "2025-03-01", suspected: true), "correction-reason-required", "   ");
        var tooLong = await ChangeDiseaseAsync(s.Physician, diseaseId,
            ChangeBody(patientId, encounterId, v1, "corrected", Disease(Coded(m, Htn), startedOn: "2025-03-01", suspected: true), new string('あ', 501)));
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        // 版1の added を変えるときに送る（added は付けるときだけ）
        var added = await ChangeDiseaseAsync(s.Physician, diseaseId, ChangeBody(patientId, encounterId, v1, "added", Disease(Coded(m, Htn), suspected: false)));
        Assert.Equal(HttpStatusCode.BadRequest, added.StatusCode);

        Assert.Equal(before, await DiseaseRowsOfPatientAsync(patientId));
    }

    [Fact]
    [Trait("Req", "REQ-401-3")]
    public async Task DZ11_invalid_input_is_400_and_writes_nothing_dates_outcome_names_modifiers_and_unknown_fields()
    {
        var (s, m, patientId, encounterId) = await OneDiseaseEncounterAsync();
        var serviceDate = DateOnly.Parse((string)(await GetEncounterAsync(s.Clerk, encounterId))["serviceDate"]!, System.Globalization.CultureInfo.InvariantCulture);
        var tomorrow = serviceDate.AddDays(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        var cases = new (string Label, JsonObject Disease, string? Code)[]
        {
            ("転帰日 < 開始日", Disease(Coded(m, T2dm), outcome: Outcome("cured", "2025-03-31")), "outcome-before-start"),
            ("開始日が診療日より後", Disease(Coded(m, T2dm), startedOn: tomorrow), "date-after-service-date"),
            ("転帰日が診療日より後", Disease(Coded(m, T2dm), outcome: Outcome("cured", tomorrow)), "date-after-service-date"),
            ("none で日付あり", Disease(Coded(m, T2dm), outcome: Outcome("none", OutcomeDay)), null),
            ("転帰ありで日付なし", Disease(Coded(m, T2dm), outcome: Outcome("cured")), null),
            ("知らない転帰", Disease(Coded(m, T2dm), outcome: Outcome("recovered", OutcomeDay)), null),
            ("時刻つきの日付", Disease(Coded(m, T2dm), startedOn: "2025-04-01T00:00:00+09:00"), null),
            ("日付でない", Disease(Coded(m, T2dm), startedOn: "2025/04/01"), null),
            ("未コード化の名前が空白だけ", Disease(Uncoded("   ")), null),
            ("未コード化の名前が201文字", Disease(Uncoded(new string('病', 201))), null),
            ("未コード化の名前に制御文字", Disease(Uncoded("架空\u0007病名")), null),
            ("未コード化の名前に向きの上書き", Disease(Uncoded("架空‮病名")), null),
            ("同じ修飾語の重複", Disease(Coded(m, T2dm), [Mod(m, ModAcute), Mod(m, ModAcute)]), null),
            ("修飾語が21個", Disease(Coded(m, T2dm), Enumerable.Range(0, 21).Select(i => Mod(m, TestModifiers[i % 3].Code)).ToArray()), null),
        };

        foreach (var (label, disease, code) in cases)
        {
            var response = await AddDiseaseAsync(s.Physician, encounterId, patientId, disease);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{label}：{(int)response.StatusCode}");
            if (code is not null) Assert.Contains(code, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        // 本文の知らない項目（確定した人・時刻をクライアントから送る）は 400（7節）
        var withUnknown = new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["disease"] = Disease(Coded(m, T2dm)),
            ["finalizedBy"] = Guid.NewGuid().ToString(), ["finalizedAt"] = "2020-01-01T00:00:00Z",
        };
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Physician.PostAsync($"{Enc}/{encounterId}/diseases", withUnknown)).StatusCode);
        // 本文に患者がない
        var withoutPatient = new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["disease"] = Disease(Coded(m, T2dm)) };
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Physician.PostAsync($"{Enc}/{encounterId}/diseases", withoutPatient)).StatusCode);

        Assert.Equal((0L, 0L, 0L, 0L), await DiseaseRowsOfPatientAsync(patientId));
    }

    [Theory]
    [Trait("Req", "REQ-320")]
    [InlineData("finalizedBy")]
    [InlineData("finalizedAt")]
    [InlineData("versionNumber")]
    [InlineData("supersedesVersionId")]
    public async Task DZ11_AC5_a_change_body_with_an_unknown_field_is_400_and_writes_no_version(string field)
    {
        // 本文の知らない項目は 400（7節。付ける口と変える口の両方の約束）。確定した人・時刻・版の番号・前の版をクライアントから偽れない。
        var (s, m, patientId, encounterId) = await OneDiseaseEncounterAsync();
        var (diseaseId, v1) = await AddDiseaseOkAsync(s.Physician, encounterId, patientId, Disease(Coded(m, T2dm)));
        var before = await DiseaseRowsOfPatientAsync(patientId);
        var fp1 = await DiseaseVersionFingerprintAsync(v1);
        var body = ChangeBody(patientId, encounterId, v1, "updated", Disease(Coded(m, T2dm), primary: true));
        body[field] = field switch
        {
            "finalizedAt" => "2020-01-01T00:00:00Z",
            "versionNumber" => 7,
            _ => Guid.NewGuid().ToString(),
        };

        var response = await ChangeDiseaseAsync(s.Physician, diseaseId, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await DiseaseRowsOfPatientAsync(patientId));
        Assert.Equal(fp1, await DiseaseVersionFingerprintAsync(v1));
    }

    [Fact]
    [Trait("Req", "REQ-401")]
    public async Task DZ11_master_an_unavailable_disease_or_modifier_or_an_outdated_release_is_409_master_entry_unavailable_and_an_unchanged_old_entry_is_kept_on_change()
    {
        var s = await SetUpReceptionAsync();
        var old = await SeedDiseaseMasterAsync(s.Tenant, "2026.12.1");
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var encounterId = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        var (diseaseId, v1) = await AddDiseaseOkAsync(s.Physician, encounterId, patient.Id, Disease(Coded(old, T2dm), [Mod(old, ModAcute)]));

        var current = await SeedDiseaseMasterAsync(s.Tenant, "2026.12.2", null, Uri, ModRight);
        var before = await DiseaseRowsOfPatientAsync(patient.Id);

        foreach (var disease in new[]
                 {
                     Disease(Coded(old, Dyslipidemia)),                         // 今の版でない版の病名を新しく選ぶ
                     Disease(Coded(current, Uri)),                              // 使えない病名
                     Disease(Coded(current, T2dm), [Mod(current, ModRight)]),   // 使えない修飾語
                     Disease(Coded(current, "ZD0000")),                        // マスタにない符号
                 })
        {
            var response = await AddDiseaseAsync(s.Physician, encounterId, patient.Id, disease, null, diseaseId);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(ProblemOf("master-entry-unavailable"), await ProblemTypeAsync(response));
        }

        Assert.Equal(before, await DiseaseRowsOfPatientAsync(patient.Id));

        // 変えていない項目は前の版のマスタの行のまま受ける（6.3 の6）。主病の印だけ変える
        var v2 = await ChangeDiseaseOkAsync(s.Physician, diseaseId, patient.Id, encounterId, v1, "updated", Disease(Coded(old, T2dm), [Mod(old, ModAcute)], primary: true));
        Assert.Equal(old.Release, (Guid)(await ScalarAdminAsync(
            "SELECT c.disease_release_id FROM orders.disease_version v JOIN orders.disease_content c ON c.tenant_id = v.tenant_id AND c.id = v.content_id WHERE v.id = @v",
            ("v", Guid.Parse(v2))))!);
    }

    [Fact]
    [Trait("Req", "REQ-401")]
    public async Task DZ11_a_tenant_without_a_loaded_disease_master_can_add_only_uncoded_diseases_and_coded_is_409_master_not_loaded()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var encounterId = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));

        var coded = await AddDiseaseAsync(s.Physician, encounterId, patient.Id, Disease(Coded(new DiseaseMaster(Guid.NewGuid(), "x"), T2dm)));
        Assert.Equal(HttpStatusCode.Conflict, coded.StatusCode);
        Assert.Contains(await ProblemTypeAsync(coded), new[] { ProblemOf("master-not-loaded"), ProblemOf("master-entry-unavailable") });
        var search = await SearchDiseaseMasterAsync(s.Physician, "糖尿");
        Assert.Equal(HttpStatusCode.OK, search.StatusCode);
        Assert.DoesNotContain(T2dmName, await search.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        await AddDiseaseOkAsync(s.Physician, encounterId, patient.Id, Disease(Uncoded("架空の病名甲")));
    }

    // ---------- DZ-12：重複（REQ-401 の4） ----------

    [Fact]
    [Trait("Req", "REQ-401-4")]
    public async Task DZ12_the_same_disease_without_outcome_is_409_disease_duplicate_until_acknowledged_and_an_ended_one_is_not_reported()
    {
        var (s, m, patientId, encounterId) = await OneDiseaseEncounterAsync();
        var (first, v1) = await AddDiseaseOkAsync(s.Physician, encounterId, patientId, Disease(Coded(m, T2dm)));
        var (uncoded, _) = await AddDiseaseOkAsync(s.Physician, encounterId, patientId, Disease(Uncoded("架空の病名乙")));

        var dup = await AddDiseaseAsync(s.Physician, encounterId, patientId, Disease(Coded(m, T2dm), startedOn: "2025-05-01"));
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);
        Assert.Equal(ProblemOf("disease-duplicate"), await ProblemTypeAsync(dup));
        var dupText = await dup.Content.ReadAsStringAsync(Ct);
        Assert.Contains(first, dupText, StringComparison.Ordinal); // 重なる病名の ID と開始日だけ（D6）
        Assert.DoesNotContain(T2dmName, dupText, StringComparison.Ordinal);

        var dupUncoded = await AddDiseaseAsync(s.Physician, encounterId, patientId, Disease(Uncoded(" 架空の病名乙 ")));
        Assert.Equal(ProblemOf("disease-duplicate"), await ProblemTypeAsync(dupUncoded));
        Assert.Equal(2, (await DiseaseRowsOfPatientAsync(patientId)).Diseases);

        // 確かめた ID を付ければ付けられる
        Assert.Equal(HttpStatusCode.Created, (await AddDiseaseAsync(s.Physician, encounterId, patientId, Disease(Coded(m, T2dm), startedOn: "2025-05-01"), null, first)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await AddDiseaseAsync(s.Physician, encounterId, patientId, Disease(Uncoded("架空の病名乙")), null, uncoded)).StatusCode);

        // 転帰済みの同じ病名は知らせない
        var (s2, m2, p2, e2) = (s, m, (await RegisterOkAsync(s.Clerk, Person(3))).Id, (string?)null);
        e2 = await CreateOkAsync(s2.Clerk, CreateBody(p2, s2));
        var (ended, ev1) = await AddDiseaseOkAsync(s2.Physician, e2, p2, Disease(Coded(m2, Htn)));
        await ChangeDiseaseOkAsync(s2.Physician, ended, p2, e2, ev1, "outcome", Disease(Coded(m2, Htn), outcome: Outcome("cured", OutcomeDay)));
        Assert.Equal(HttpStatusCode.Created, (await AddDiseaseAsync(s2.Physician, e2, p2, Disease(Coded(m2, Htn)))).StatusCode);
        _ = v1;
    }

    // ---------- DZ-13：受付の状態（受入条件2、4.4） ----------

    [Theory]
    [Trait("Req", "REQ-501-1")]
    [InlineData("examination_finished")]
    [InlineData("awaiting_billing")]
    [InlineData("cancelled")]
    public async Task DZ13_AC2_adding_or_changing_on_a_finished_awaiting_billing_or_cancelled_encounter_is_409_and_adds_nothing(string status)
    {
        var (s, m, patientId, e1) = await OneDiseaseEncounterAsync();
        var (diseaseId, v1) = await AddDiseaseOkAsync(s.Physician, e1, patientId, Disease(Coded(m, T2dm)));
        var target = e1;
        if (status == "cancelled")
        {
            target = await NextEncounterAsync(s, patientId);
            Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, target, patientId, "架空の取消理由")).StatusCode);
        }
        else
        {
            await FinishExaminationAsync(s, patientId, e1);
            if (status == "awaiting_billing") await ForceAwaitingBillingAsync(s, e1);
        }

        Assert.Equal(status, await StatusOfAsync(s.Clerk, target));
        var before = await DiseaseRowsOfPatientAsync(patientId);
        var expected = status == "cancelled" ? "encounter-cancelled" : "encounter-examination-finished";

        var add = await AddDiseaseAsync(s.Physician, target, patientId, Disease(Coded(m, Htn)));
        Assert.Equal(HttpStatusCode.Conflict, add.StatusCode);
        Assert.Equal(ProblemOf(expected), await ProblemTypeAsync(add));
        var change = await ChangeDiseaseAsync(s.Physician, diseaseId,
            ChangeBody(patientId, target, v1, "outcome", Disease(Coded(m, T2dm), outcome: Outcome("cured", OutcomeDay))));
        Assert.Equal(HttpStatusCode.Conflict, change.StatusCode);
        Assert.Equal(ProblemOf(expected), await ProblemTypeAsync(change));

        Assert.Equal(before, await DiseaseRowsOfPatientAsync(patientId));
        Assert.Equal(status, await StatusOfAsync(s.Clerk, target));
    }

    [Fact]
    [Trait("Req", "REQ-103-5")]
    public async Task DZ13_an_encounter_with_a_finalized_disease_version_cannot_be_cancelled_409_encounter_has_records()
    {
        var (s, m, patientId, e1) = await OneDiseaseEncounterAsync();
        var (diseaseId, v1) = await AddDiseaseOkAsync(s.Physician, e1, patientId, Disease(Coded(m, T2dm)));

        var cancel = await CancelAsync(s.Clerk, e1, patientId, "架空の取消理由");
        Assert.Equal(HttpStatusCode.Conflict, cancel.StatusCode);
        Assert.Equal(ProblemOf("encounter-has-records"), await ProblemTypeAsync(cancel));
        Assert.Equal("accepted", await StatusOfAsync(s.Clerk, e1));

        // 前の受付で付けた病名を後の受付で変えると、後の受付にも版ができ、後の受付も取り消せない（6.5）
        var e2 = await NextEncounterAsync(s, patientId);
        await ChangeDiseaseOkAsync(s.Physician, diseaseId, patientId, e2, v1, "updated", Disease(Coded(m, T2dm), primary: true));
        var cancel2 = await CancelAsync(s.Clerk, e2, patientId, "架空の取消理由");
        Assert.Equal(HttpStatusCode.Conflict, cancel2.StatusCode);
        Assert.Equal(ProblemOf("encounter-has-records"), await ProblemTypeAsync(cancel2));
    }

    [Fact]
    [Trait("Req", "REQ-103-5")]
    public async Task DZ13_a_cancel_and_a_disease_add_sent_at_the_same_time_never_leave_a_cancelled_encounter_with_a_disease_version()
    {
        var (s, m, _, _) = await OneDiseaseEncounterAsync();
        for (var i = 0; i < 5; i++)
        {
            var patientId = (await RegisterOkAsync(s.Clerk, Person(i + 2))).Id;
            var encounterId = await CreateOkAsync(s.Clerk, CreateBody(patientId, s));
            var add = AddDiseaseAsync(s.Physician, encounterId, patientId, Disease(Coded(m, T2dm)));
            var cancel = CancelAsync(s.Clerk, encounterId, patientId, "架空の同時の取消");
            await Task.WhenAll(add, cancel);
            var status = await StatusOfAsync(s.Clerk, encounterId);
            var versions = await CountAsync("SELECT count(*) FROM orders.disease_version WHERE encounter_id = @e", ("e", Guid.Parse(encounterId)));
            Assert.False(status == "cancelled" && versions > 0, $"取消の受付に病名の版が {versions} 件ある（{i} 回目）");
        }
    }

    // ---------- DZ-07：同時の変更（受入条件5） ----------

    [Fact]
    [Trait("Req", "REQ-326")]
    public async Task DZ07_AC5_two_changes_sent_at_the_same_time_from_the_same_version_one_wins_and_the_other_is_409_disease_version_conflict()
    {
        var (s, m, patientId, encounterId) = await OneDiseaseEncounterAsync();
        var (_, second) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 医師二", Role.Physician);
        var other = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await other.LoginAsync(second.User, Clock.GetUtcNow())).StatusCode);

        for (var i = 0; i < 5; i++)
        {
            var (diseaseId, v1) = await AddDiseaseOkAsync(s.Physician, encounterId, patientId, Disease(Uncoded($"架空の病名{i}")));
            var a = ChangeDiseaseAsync(s.Physician, diseaseId, ChangeBody(patientId, encounterId, v1, "updated", Disease(Uncoded($"架空の病名{i}"), primary: true)));
            var b = ChangeDiseaseAsync(other, diseaseId, ChangeBody(patientId, encounterId, v1, "outcome", Disease(Uncoded($"架空の病名{i}"), outcome: Outcome("cured", OutcomeDay))));
            var results = await Task.WhenAll(a, b);

            Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
            var loser = Assert.Single(results, r => r.StatusCode != HttpStatusCode.Created);
            Assert.Equal(HttpStatusCode.Conflict, loser.StatusCode);
            Assert.Equal(ProblemOf("disease-version-conflict"), await ProblemTypeAsync(loser));
            Assert.Equal(2, await CountAsync("SELECT count(*) FROM orders.disease_version WHERE disease_id = @d", ("d", Guid.Parse(diseaseId))));
        }
    }

    [Fact]
    [Trait("Req", "REQ-326")]
    public async Task DZ07_a_change_based_on_a_superseded_version_is_409_disease_version_conflict_and_does_not_overwrite()
    {
        var (s, m, patientId, encounterId) = await OneDiseaseEncounterAsync();
        var (diseaseId, v1) = await AddDiseaseOkAsync(s.Physician, encounterId, patientId, Disease(Coded(m, T2dm)));
        var v2 = await ChangeDiseaseOkAsync(s.Physician, diseaseId, patientId, encounterId, v1, "updated", Disease(Coded(m, T2dm), primary: true));
        var fp2 = await DiseaseVersionFingerprintAsync(v2);

        var stale = await ChangeDiseaseAsync(s.Physician, diseaseId, ChangeBody(patientId, encounterId, v1, "updated", Disease(Coded(m, T2dm), suspected: true)));

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(ProblemOf("disease-version-conflict"), await ProblemTypeAsync(stale));
        Assert.Contains(v2, await stale.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal); // 今の版の ID と番号だけを返す（6.3 の5）
        Assert.Equal(fp2, await DiseaseVersionFingerprintAsync(v2));
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM orders.disease_version WHERE disease_id = @d", ("d", Guid.Parse(diseaseId))));
    }

    [Fact]
    [Trait("Req", "REQ-320")]
    public async Task DZ10_a_change_resent_with_the_same_request_id_returns_the_same_version_and_reusing_the_add_request_id_is_409()
    {
        var (s, m, patientId, encounterId) = await OneDiseaseEncounterAsync();
        var addRequest = Guid.NewGuid();
        var add = await AddDiseaseAsync(s.Physician, encounterId, patientId, Disease(Coded(m, T2dm)), addRequest);
        Assert.Equal(HttpStatusCode.Created, add.StatusCode);
        var addJson = (await JsonOf(add))!;
        var diseaseId = (string)addJson["diseaseId"]!;
        var v1 = (string)addJson["versionId"]!;

        var changeRequest = Guid.NewGuid();
        var body = ChangeBody(patientId, encounterId, v1, "updated", Disease(Coded(m, T2dm), primary: true), requestId: changeRequest);
        var first = await ChangeDiseaseAsync(s.Physician, diseaseId, body);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var again = await ChangeDiseaseAsync(s.Physician, diseaseId, body);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal((string)(await JsonOf(first))!["versionId"]!, (string)(await JsonOf(again))!["versionId"]!);

        // 付けたときと同じ requestId で変える：409 request-id-reused（一意の違反の 500 にしない。6.2 の7）
        var reuse = await ChangeDiseaseAsync(s.Physician, diseaseId,
            ChangeBody(patientId, encounterId, (string)(await JsonOf(first))!["versionId"]!, "updated", Disease(Coded(m, T2dm), suspected: true, primary: true), requestId: addRequest));
        Assert.Equal(HttpStatusCode.Conflict, reuse.StatusCode);
        Assert.Equal(ProblemOf("request-id-reused"), await ProblemTypeAsync(reuse));
        Assert.Equal(2, await CountDiseaseVersionsAsync(s.Tenant));
    }

    // ---------- DZ-10 と DZ-20 の重なり：同じ requestId を別の患者・別の受付・別の病名に使い回す（6.2 の2、6.3 の3） ----------

    [Fact]
    [Trait("Req", "REQ-320")]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-104")]
    public async Task DZ10_DZ20_AC1_AC6_adding_with_a_request_id_already_used_for_another_patient_or_another_encounter_is_409_request_id_reused_without_the_first_ids()
    {
        var (s, m, p1, e1, p2, e2) = await TwoDiseasePatientsAsync();
        var requestId = Guid.NewGuid();
        var body = Disease(Coded(m, T2dm), [Mod(m, ModAcute)]);
        var first = await AddDiseaseAsync(s.Physician, e1, p1, body, requestId);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var firstJson = (await JsonOf(first))!;
        var d1 = (string)firstJson["diseaseId"]!;
        var v1 = (string)firstJson["versionId"]!;
        var p1Before = await DiseaseRowsOfPatientAsync(p1);
        var fp1 = await DiseaseVersionFingerprintAsync(v1);

        async Task Expect409Reused(Task<HttpResponseMessage> call, string label)
        {
            var response = await call;
            Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{label}：{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
            Assert.Equal(ProblemOf("request-id-reused"), await ProblemTypeAsync(response));
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain(d1, text, StringComparison.OrdinalIgnoreCase); // 1回目の病名・版を返さない（別の患者の文脈で P1 の病名を開く入口にしない）
            Assert.DoesNotContain(v1, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(T2dmName, text, StringComparison.Ordinal);
        }

        // 同じ読みの P1' の受付 e2 に、同じ requestId・同じ中身（本文の患者は P1'、受付と合っている）
        await Expect409Reused(AddDiseaseAsync(s.Physician, e2, p2, body, requestId), "別の患者 P1' の受付");
        Assert.Equal((0L, 0L, 0L, 0L), await DiseaseRowsOfPatientAsync(p2));
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "disease.added", p2));

        // 同じ患者 P1 の別の受付に、同じ requestId・同じ中身
        var e1Next = await NextEncounterAsync(s, p1);
        await Expect409Reused(AddDiseaseAsync(s.Physician, e1Next, p1, body, requestId), "同じ患者の別の受付");
        Assert.Equal(p1Before, await DiseaseRowsOfPatientAsync(p1));
        Assert.Equal(fp1, await DiseaseVersionFingerprintAsync(v1));
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "disease.added", p1));
        Assert.Empty((await ListDiseasesOkAsync(s.Physician, e2))["current"]!.AsArray());

        // 元の受付・元の患者・同じ中身なら、今も同じ病名を返す（送り直しは壊れていない）
        var resend = await AddDiseaseAsync(s.Physician, e1, p1, body, requestId);
        Assert.Equal(HttpStatusCode.OK, resend.StatusCode);
        Assert.Equal(d1, (string)(await JsonOf(resend))!["diseaseId"]!);
    }

    [Fact]
    [Trait("Req", "REQ-320")]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-104")]
    public async Task DZ10_DZ20_AC5_AC6_changing_with_a_request_id_already_used_for_another_disease_or_another_patients_disease_is_409_request_id_reused_and_no_version_is_added()
    {
        var (s, m, p1, e1, p2, e2) = await TwoDiseasePatientsAsync();
        var (d1, d1v1) = await AddDiseaseOkAsync(s.Physician, e1, p1, Disease(Coded(m, T2dm)));
        var (d1b, d1bV1) = await AddDiseaseOkAsync(s.Physician, e1, p1, Disease(Coded(m, Dyslipidemia)));
        var (d2, d2v1) = await AddDiseaseOkAsync(s.Physician, e2, p2, Disease(Coded(m, T2dm)));

        // D1 を requestId R で変える（1回目）
        var r = Guid.NewGuid();
        var first = await ChangeDiseaseAsync(s.Physician, d1, ChangeBody(p1, e1, d1v1, "updated", Disease(Coded(m, T2dm), primary: true), requestId: r));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var d1v2 = (string)(await JsonOf(first))!["versionId"]!;
        var p1Before = await DiseaseRowsOfPatientAsync(p1);
        var p2Before = await DiseaseRowsOfPatientAsync(p2);
        var fpD1bV1 = await DiseaseVersionFingerprintAsync(d1bV1);
        var fpD2v1 = await DiseaseVersionFingerprintAsync(d2v1);

        async Task Expect409Reused(Task<HttpResponseMessage> call, string label)
        {
            var response = await call;
            Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{label}：{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
            Assert.Equal(ProblemOf("request-id-reused"), await ProblemTypeAsync(response));
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain(d1v2, text, StringComparison.OrdinalIgnoreCase); // 1回目（D1）の版を返さない
            Assert.DoesNotContain(d1, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(T2dmName, text, StringComparison.Ordinal);
        }

        // 同じ患者の別の病名 D1b に、同じ R（本文の患者・受付・版は D1b に合っている。中身も D1 の変更と同じ「主病名にする」）
        await Expect409Reused(ChangeDiseaseAsync(s.Physician, d1b,
            ChangeBody(p1, e1, d1bV1, "updated", Disease(Coded(m, Dyslipidemia), primary: true), requestId: r)), "同じ患者の別の病名");
        // 別の患者 P1' の病名 D2 に、同じ R・同じ中身（本文は P1' の患者・P1' の受付・D2 の今の版）
        await Expect409Reused(ChangeDiseaseAsync(s.Physician, d2,
            ChangeBody(p2, e2, d2v1, "updated", Disease(Coded(m, T2dm), primary: true), requestId: r)), "別の患者の病名");
        // 同じ病名 D1 でも、expectedVersionId が違えば 409（6.3 の3）
        await Expect409Reused(ChangeDiseaseAsync(s.Physician, d1,
            ChangeBody(p1, e1, d1v2, "updated", Disease(Coded(m, T2dm), primary: true), requestId: r)), "同じ病名で前提の版が違う");

        Assert.Equal(p1Before, await DiseaseRowsOfPatientAsync(p1));
        Assert.Equal(p2Before, await DiseaseRowsOfPatientAsync(p2));
        Assert.Equal(fpD1bV1, await DiseaseVersionFingerprintAsync(d1bV1));
        Assert.Equal(fpD2v1, await DiseaseVersionFingerprintAsync(d2v1));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.disease_version WHERE disease_id = @d", ("d", Guid.Parse(d1b))));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.disease_version WHERE disease_id = @d", ("d", Guid.Parse(d2))));
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "disease.version_finalized", p2));
        var p2Row = Assert.Single((await ListDiseasesOkAsync(s.Physician, e2))["current"]!.AsArray())!;
        Assert.Equal(d2v1, (string)p2Row["versionId"]!);
        Assert.False((bool)p2Row["primary"]!);
    }

    [Fact]
    [Trait("Req", "REQ-320")]
    [Trait("Hazard", "HZ-104")]
    public async Task DZ10_a_request_id_used_by_another_physician_is_not_matched_and_does_not_return_the_other_physicians_disease()
    {
        // 送り直しを探す鍵は「同じ職員の同じ requestId」（6.2 の2）。医師 B が医師 A と同じ値を使っても、A の病名を返さない。
        var (s, m, patientId, encounterId) = await OneDiseaseEncounterAsync();
        var r = Guid.NewGuid();
        var byA = await AddDiseaseAsync(s.Physician, encounterId, patientId, Disease(Coded(m, T2dm)), r);
        Assert.Equal(HttpStatusCode.Created, byA.StatusCode);
        var aJson = (await JsonOf(byA))!;
        var physicianB = await LoginAsync(s.Tenant, "test-user-24", "試験 医師B", Role.Physician);

        var byB = await AddDiseaseAsync(physicianB, encounterId, patientId, Disease(Coded(m, Htn)), r);

        Assert.Equal(HttpStatusCode.Created, byB.StatusCode);
        var bJson = (await JsonOf(byB))!;
        Assert.NotEqual((string)aJson["diseaseId"]!, (string)bJson["diseaseId"]!);
        Assert.NotEqual((string)aJson["versionId"]!, (string)bJson["versionId"]!);
        Assert.Equal(2, await CountDiseaseVersionsAsync(s.Tenant));
        Assert.Equal(s.PhysicianStaff.StaffId, (Guid)(await ScalarAdminAsync("SELECT finalized_by FROM orders.disease_version WHERE id = @v",
            ("v", Guid.Parse((string)aJson["versionId"]!))))!);
    }

    // ---------- DZ-20：患者単位の照合（受入条件6、H2 の形） ----------

    [Fact]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-101")]
    public async Task DZ20_AC6_add_or_change_with_a_body_naming_another_patient_or_encounter_is_409_disease_context_mismatch_and_nothing_is_written()
    {
        var (s, m, p1, e1, p2, e2) = await TwoDiseasePatientsAsync();
        var (d1, v1) = await AddDiseaseOkAsync(s.Physician, e1, p1, Disease(Coded(m, T2dm)));
        var (d2, v2) = await AddDiseaseOkAsync(s.Physician, e2, p2, Disease(Coded(m, Htn)));
        var p1Before = await DiseaseRowsOfPatientAsync(p1);
        var p2Before = await DiseaseRowsOfPatientAsync(p2);
        var fp1 = await DiseaseVersionFingerprintAsync(v1);
        var denials = await CountDenialsAsync();

        static async Task Expect409(Task<HttpResponseMessage> call, string label)
        {
            var response = await call;
            Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{label}：{(int)response.StatusCode}");
            Assert.Equal(ProblemOf("disease-context-mismatch"), await ProblemTypeAsync(response));
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain(T2dmName, text, StringComparison.Ordinal);
            Assert.DoesNotContain(HtnName, text, StringComparison.Ordinal);
            Assert.DoesNotContain("架空", text, StringComparison.Ordinal);
        }

        // 付ける：受付 e1（P1）の URL に P1' の患者 ID
        await Expect409(AddDiseaseAsync(s.Physician, e1, p2, Disease(Coded(m, Dyslipidemia))), "付ける e1+p2");
        // 変える：P1 の病名に、(p2,e1)・(p1,e2)・(p2,e2) の組
        foreach (var (patientId, encounterId) in new[] { (p2, e1), (p1, e2), (p2, e2) })
            await Expect409(ChangeDiseaseAsync(s.Physician, d1, ChangeBody(patientId, encounterId, v1, "updated", Disease(Coded(m, T2dm), primary: true))), $"変える {patientId}/{encounterId}");
        // 別の病名の版を expectedVersionId にする（P1 の病名に P1' の病名の版。同じ患者の別の病名の版も）
        await Expect409(ChangeDiseaseAsync(s.Physician, d1, ChangeBody(p1, e1, v2, "updated", Disease(Coded(m, T2dm), primary: true))), "別の患者の病名の版");
        var (d1b, v1b) = await AddDiseaseOkAsync(s.Physician, e1, p1, Disease(Coded(m, Dyslipidemia)));
        p1Before = await DiseaseRowsOfPatientAsync(p1);
        await Expect409(ChangeDiseaseAsync(s.Physician, d1, ChangeBody(p1, e1, v1b, "updated", Disease(Coded(m, T2dm), primary: true))), "同じ患者の別の病名の版");
        _ = d1b;

        Assert.Equal(p1Before, await DiseaseRowsOfPatientAsync(p1));
        Assert.Equal(p2Before, await DiseaseRowsOfPatientAsync(p2));
        Assert.Equal(fp1, await DiseaseVersionFingerprintAsync(v1));
        Assert.True(await CountDenialsAsync() > denials, "取り違えの未遂の拒否の記録がない（8節）");
        _ = d2;
    }

    [Fact]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-101")]
    public async Task DZ20_AC6_reading_another_patients_disease_history_through_this_encounter_is_409_without_content_and_without_patient_viewed()
    {
        var (s, m, p1, e1, p2, e2) = await TwoDiseasePatientsAsync();
        var (d2, _) = await AddDiseaseOkAsync(s.Physician, e2, p2, Disease(Coded(m, Htn)));
        var (d1, _) = await AddDiseaseOkAsync(s.Physician, e1, p1, Disease(Coded(m, T2dm)));
        var viewedP1 = await CountAuditAsync(s.Tenant, "patient.viewed", p1);
        var viewedP2 = await CountAuditAsync(s.Tenant, "patient.viewed", p2);
        var denials = await CountDenialsAsync();

        var cross = await HistoryAsync(s.Physician, d2, e1);

        Assert.Equal(HttpStatusCode.Conflict, cross.StatusCode);
        Assert.Equal(ProblemOf("disease-context-mismatch"), await ProblemTypeAsync(cross));
        var text = await cross.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(HtnName, text, StringComparison.Ordinal);
        Assert.DoesNotContain("9000002", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Started, text, StringComparison.Ordinal);
        Assert.Equal(viewedP1, await CountAuditAsync(s.Tenant, "patient.viewed", p1));
        Assert.Equal(viewedP2, await CountAuditAsync(s.Tenant, "patient.viewed", p2));
        Assert.Equal(denials + 1, await CountDenialsAsync());

        // 正しく読むと、閲覧の記録は受付の患者に1件ずつ（一覧と版の履歴）
        await ListDiseasesOkAsync(s.Physician, e1);
        Assert.Equal(viewedP1 + 1, await CountAuditAsync(s.Tenant, "patient.viewed", p1));
        Assert.Equal(HttpStatusCode.OK, (await HistoryAsync(s.Physician, d1, e1)).StatusCode);
        Assert.Equal(viewedP1 + 2, await CountAuditAsync(s.Tenant, "patient.viewed", p1));
        Assert.Equal(viewedP2, await CountAuditAsync(s.Tenant, "patient.viewed", p2));

        // P1 の一覧に P1' の病名が出ない
        var list = await ListDiseasesAsync(s.Physician, e1);
        var listText = await list.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(d2, listText, StringComparison.Ordinal);
        Assert.DoesNotContain(HtnName, listText, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-101")]
    [InlineData("")]                        // encounterId を省く
    [InlineData("?encounterId=")]           // 空
    [InlineData("?encounterId=not-a-guid")] // GUID でない形
    [InlineData("?encounterId=00000000-0000-0000-0000-000000000000")]
    public async Task DZ20_AC6_reading_disease_history_without_a_valid_encounter_id_is_400_or_404_without_content_and_without_patient_viewed(string query)
    {
        // 版の履歴の照合（6.4 の手順1〜3）は問い合わせの受付から患者を決めて初めて働く。受付がなければ病名の患者で読む形にしない。
        var (s, m, p1, e1, p2, e2) = await TwoDiseasePatientsAsync();
        var (d2, v2) = await AddDiseaseOkAsync(s.Physician, e2, p2, Disease(Coded(m, Htn)));
        _ = e1;
        var viewedP1 = await CountAuditAsync(s.Tenant, "patient.viewed", p1);
        var viewedP2 = await CountAuditAsync(s.Tenant, "patient.viewed", p2);
        var p2Before = await DiseaseRowsOfPatientAsync(p2);

        var response = await s.Physician.GetAsync($"{Dz}/{d2}/versions{query}");

        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound,
            $"{query}：{(int)response.StatusCode}");
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(HtnName, text, StringComparison.Ordinal);
        Assert.DoesNotContain("9000002", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Started, text, StringComparison.Ordinal);
        Assert.DoesNotContain(v2, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(p2, text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(viewedP1, await CountAuditAsync(s.Tenant, "patient.viewed", p1));
        Assert.Equal(viewedP2, await CountAuditAsync(s.Tenant, "patient.viewed", p2));
        Assert.Equal(p2Before, await DiseaseRowsOfPatientAsync(p2));
    }

    // ---------- DZ-21：操作単位の認可（受入条件6） ----------

    [Theory]
    [Trait("Req", "REQ-701-2")]
    [Trait("Req", "REQ-401-5")]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Clerk)]
    [InlineData(Role.Admin)]
    public async Task DZ21_AC6_only_a_physician_can_add_change_or_read_diseases_other_roles_get_403_nothing_is_written_and_no_view_is_recorded(Role role)
    {
        var (s, m, patientId, encounterId) = await OneDiseaseEncounterAsync();
        var (diseaseId, v1) = await AddDiseaseOkAsync(s.Physician, encounterId, patientId, Disease(Coded(m, T2dm)));
        var user = await LoginAsync(s.Tenant, "test-user-23", "架空 職員", role);
        var before = await DiseaseRowsOfPatientAsync(patientId);
        var viewed = await CountAuditAsync(s.Tenant, "patient.viewed", patientId);
        var denials = await CountDenialsAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await AddDiseaseAsync(user, encounterId, patientId, Disease(Coded(m, Htn)))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ChangeDiseaseAsync(user, diseaseId,
            ChangeBody(patientId, encounterId, v1, "outcome", Disease(Coded(m, T2dm), outcome: Outcome("cured", OutcomeDay))))).StatusCode);
        foreach (var read in new[] { await ListDiseasesAsync(user, encounterId), await HistoryAsync(user, diseaseId, encounterId),
                     await SearchDiseaseMasterAsync(user, "糖尿"), await SearchModifierMasterAsync(user, "急性") })
        {
            Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
            Assert.DoesNotContain(T2dmName, await read.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        Assert.Equal(before, await DiseaseRowsOfPatientAsync(patientId));
        Assert.Equal(viewed, await CountAuditAsync(s.Tenant, "patient.viewed", patientId));
        Assert.True(await CountDenialsAsync() > denials, "拒否の記録がない");
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task DZ21_unauthenticated_or_antiforgery_less_requests_to_the_disease_routes_change_nothing()
    {
        var (s, m, patientId, encounterId) = await OneDiseaseEncounterAsync();
        var (diseaseId, v1) = await AddDiseaseOkAsync(s.Physician, encounterId, patientId, Disease(Coded(m, T2dm)));
        var before = await DiseaseRowsOfPatientAsync(patientId);
        var anonymous = NewBrowser();

        foreach (var response in new[]
                 {
                     await AddDiseaseAsync(anonymous, encounterId, patientId, Disease(Coded(m, Htn))),
                     await ChangeDiseaseAsync(anonymous, diseaseId, ChangeBody(patientId, encounterId, v1, "updated", Disease(Coded(m, T2dm), primary: true))),
                     await ListDiseasesAsync(anonymous, encounterId),
                     await HistoryAsync(anonymous, diseaseId, encounterId),
                     await SearchDiseaseMasterAsync(anonymous, "糖尿"),
                 })
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        // ログインしていても偽造リクエスト対策の札がない書き込みは通らない
        foreach (var response in new[]
                 {
                     await s.Physician.SendAsync(HttpMethod.Post, $"{Enc}/{encounterId}/diseases", new JsonObject
                     {
                         ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["disease"] = Disease(Coded(m, Htn)),
                     }, withAntiforgery: false),
                     await s.Physician.SendAsync(HttpMethod.Post, $"{Dz}/{diseaseId}/versions",
                         ChangeBody(patientId, encounterId, v1, "updated", Disease(Coded(m, T2dm), primary: true)), withAntiforgery: false),
                 })
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        Assert.Equal(before, await DiseaseRowsOfPatientAsync(patientId));
    }

    // ---------- DZ-22：医療機関の分離（受入条件6） ----------

    [Fact]
    [Trait("Req", "NFR-012")]
    public async Task DZ22_AC6_another_clinics_ids_are_404_like_nonexistent_ids_for_every_disease_route_and_record_no_view()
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
        var missingEncounter = Guid.NewGuid().ToString();
        var missingDisease = Guid.NewGuid().ToString();
        var aBefore = await DiseaseRowsOfPatientAsync(patientA.Id);
        var viewedA = await CountAuditAsync(a.Tenant, "patient.viewed", patientA.Id);

        static async Task SameAsMissing(Task<HttpResponseMessage> real, Task<HttpResponseMessage> missing, string realId, string missingId)
        {
            var r = await real;
            var x = await missing;
            Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
            Assert.Equal(x.StatusCode, r.StatusCode);
            Assert.True(TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(
                (await x.Content.ReadAsStringAsync(Ct)).Replace(missingId, "X", StringComparison.Ordinal),
                (await r.Content.ReadAsStringAsync(Ct)).Replace(realId, "X", StringComparison.Ordinal)));
        }

        // B の医師が A の受付・病名を指す
        await SameAsMissing(ListDiseasesAsync(b.Physician, encounterA), ListDiseasesAsync(b.Physician, missingEncounter), encounterA, missingEncounter);
        await SameAsMissing(AddDiseaseAsync(b.Physician, encounterA, patientA.Id, Disease(Coded(mb, Htn))),
            AddDiseaseAsync(b.Physician, missingEncounter, patientA.Id, Disease(Coded(mb, Htn))), encounterA, missingEncounter);
        await SameAsMissing(ChangeDiseaseAsync(b.Physician, diseaseA, ChangeBody(patientB.Id, encounterB, versionA, "updated", Disease(Coded(mb, T2dm), primary: true))),
            ChangeDiseaseAsync(b.Physician, missingDisease, ChangeBody(patientB.Id, encounterB, versionA, "updated", Disease(Coded(mb, T2dm), primary: true))), diseaseA, missingDisease);
        await SameAsMissing(HistoryAsync(b.Physician, diseaseA, encounterB), HistoryAsync(b.Physician, missingDisease, encounterB), diseaseA, missingDisease);
        await SameAsMissing(HistoryAsync(b.Physician, diseaseB, encounterA), HistoryAsync(b.Physician, diseaseB, missingEncounter), encounterA, missingEncounter);
        // B の自分の病名を、A の受付で変える
        await SameAsMissing(ChangeDiseaseAsync(b.Physician, diseaseB, ChangeBody(patientB.Id, encounterA, versionB, "updated", Disease(Coded(mb, T2dm), primary: true))),
            ChangeDiseaseAsync(b.Physician, diseaseB, ChangeBody(patientB.Id, missingEncounter, versionB, "updated", Disease(Coded(mb, T2dm), primary: true))), encounterA, missingEncounter);

        // B の自分の受付に、A のマスタの版の ID で付ける：409 master-entry-unavailable（9節）
        var foreignMaster = await AddDiseaseAsync(b.Physician, encounterB, patientB.Id, Disease(Coded(ma, Htn)));
        Assert.Equal(HttpStatusCode.Conflict, foreignMaster.StatusCode);
        Assert.Equal(ProblemOf("master-entry-unavailable"), await ProblemTypeAsync(foreignMaster));

        Assert.Equal(aBefore, await DiseaseRowsOfPatientAsync(patientA.Id));
        Assert.Equal(viewedA, await CountAuditAsync(a.Tenant, "patient.viewed", patientA.Id));
        Assert.Equal(1, await CountDiseaseVersionsAsync(b.Tenant));
    }

    // ---------- DZ-26：監査とログ（8節） ----------

    [Fact]
    [Trait("Req", "REQ-702")]
    public async Task DZ26_add_change_list_and_409_leave_audit_entries_without_disease_names_or_correction_reasons_and_logs_stay_clean()
    {
        var (s, m, p1, e1, p2, e2) = await TwoDiseasePatientsAsync();
        var (d1, v1) = await AddDiseaseOkAsync(s.Physician, e1, p1, Disease(Uncoded("秘匿架空病名")));
        await ChangeDiseaseOkAsync(s.Physician, d1, p1, e1, v1, "corrected", Disease(Uncoded("秘匿架空病名改")), "秘匿訂正理由");
        await AddDiseaseOkAsync(s.Physician, e1, p1, Disease(Coded(m, T2dm)));
        await ListDiseasesOkAsync(s.Physician, e1);
        await AddDiseaseAsync(s.Physician, e1, p2, Disease(Uncoded("秘匿架空病名二"))); // 409 の取り違えの未遂
        await AddDiseaseAsync(s.Physician, e1, p1, Disease(Coded(m, T2dm)));         // 409 disease-duplicate
        _ = e2;

        Assert.Equal(2, await CountAuditAsync(s.Tenant, "disease.added", p1));
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "disease.version_finalized", p1));
        Assert.True(await CountAuditAsync(s.Tenant, "patient.viewed", p1) >= 1);
        foreach (var marker in new[] { "秘匿架空病名", "秘匿訂正理由", T2dmName, "9000001", Started })
            Assert.False(await AuditRowsContainAsync(s.Tenant, marker), marker);
        AssertLogsDoNotContain("秘匿架空病名", "秘匿訂正理由", T2dmName, "架空　太郎", "カクウ");
    }

    // ---------- 途中で止まった場合（完了の定義） ----------

    [Fact]
    [Trait("Req", "REQ-702")]
    public async Task stopped_midway_when_the_audit_cannot_be_written_no_disease_content_modifier_or_version_is_left()
    {
        var (s, m, patientId, encounterId) = await OneDiseaseEncounterAsync();
        var (diseaseId, v1) = await AddDiseaseOkAsync(s.Physician, encounterId, patientId, Disease(Coded(m, T2dm)));
        var before = await DiseaseRowsOfPatientAsync(patientId);
        await using (var admin = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await admin.OpenAsync(Ct);
            await using var revoke = new Npgsql.NpgsqlCommand("REVOKE INSERT ON audit.audit_entry FROM zero_app", admin);
            await revoke.ExecuteNonQueryAsync(Ct);
        }

        var add = await AddDiseaseAsync(s.Physician, encounterId, patientId, Disease(Coded(m, Htn), [Mod(m, ModAcute)]));
        var change = await ChangeDiseaseAsync(s.Physician, diseaseId, ChangeBody(patientId, encounterId, v1, "updated", Disease(Coded(m, T2dm), primary: true)));

        Assert.All(new[] { add, change }, r => Assert.True((int)r.StatusCode >= 500, $"{(int)r.StatusCode}"));
        Assert.Equal(before, await DiseaseRowsOfPatientAsync(patientId));
    }
}
