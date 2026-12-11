using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 病名の画面（#544、リスクA）のために Orders の API に足したもの（docs/specs/diseases-ui.md 11.1、diseases.md 6.3 の6・6.4）。
/// 1 修飾語の版（releaseId・source・version）、2 一覧の lastCorrectedVersionNumber、3 availability を今のマスタの版で同じ符号を引いて決める、
/// 4 転帰を継続（none）に戻すときの重なりの確かめ（DZ-12 の続き）。架空のマスタと架空の患者だけを使う。
/// </summary>
public sealed class Issue544DiseaseListApiTests : DiseasesTestBase
{
    private static JsonNode Row(JsonNode list, string diseaseId) =>
        list["current"]!.AsArray().Single(r => (string)r!["diseaseId"]! == diseaseId)!;

    // ---------- 1：修飾語の版（変えない修飾語を一覧の行の値のまま送るため。diseases-ui.md 5節） ----------

    [Fact]
    [Trait("Req", "REQ-401")]
    public async Task DU11_1_list_and_history_modifiers_carry_release_id_source_and_version_and_an_outcome_can_be_sent_back_unchanged_after_a_release_change()
    {
        var s = await SetUpReceptionAsync();
        var old = await SeedDiseaseMasterAsync(s.Tenant, "2026.12.1");
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var encounterId = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        var (diseaseId, v1) = await AddDiseaseOkAsync(s.Physician, encounterId, patient.Id, Disease(Coded(old, T2dm), [Mod(old, ModAcute), Mod(old, ModPostOp)]));
        await SeedDiseaseMasterAsync(s.Tenant, "2026.12.2");

        var row = Row(await ListDiseasesOkAsync(s.Physician, encounterId), diseaseId);
        var modifiers = row["modifiers"]!.AsArray();
        Assert.Equal(2, modifiers.Count);
        Assert.All(modifiers, m =>
        {
            Assert.Equal(old.Release.ToString(), (string)m!["releaseId"]!);
            Assert.Equal(MasterSource, (string)m["source"]!);
            Assert.Equal("2026.12.1", (string)m["version"]!);
        });
        Assert.Equal(ModAcute, (string)modifiers[0]!["code"]!);
        Assert.Equal(ModPostOp, (string)modifiers[1]!["code"]!);

        // 画面と同じく、一覧の行の値（病名・修飾語の releaseId・code と並び）をそのまま送ると、転帰を付けられる（400 にならない）
        var name = new JsonObject { ["coded"] = true, ["releaseId"] = (string)row["name"]!["releaseId"]!, ["code"] = (string)row["name"]!["code"]! };
        var sentModifiers = modifiers.Select(m => new JsonObject { ["releaseId"] = (string)m!["releaseId"]!, ["code"] = (string)m["code"]! }).ToArray();
        await ChangeDiseaseOkAsync(s.Physician, diseaseId, patient.Id, encounterId, v1, "outcome",
            Disease(name, sentModifiers, startedOn: (string)row["startedOn"]!, outcome: Outcome("cured", OutcomeDay)));

        var history = await HistoryAsync(s.Physician, diseaseId, encounterId);
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        var first = (await JsonOf(history))!["versions"]!.AsArray()[0]!;
        Assert.Equal(old.Release.ToString(), (string)first["modifiers"]![0]!["releaseId"]!);
        Assert.Null(first["lastCorrectedVersionNumber"]); // 版の履歴には足さない（11節の問い1）
    }

    // ---------- 2：lastCorrectedVersionNumber（「訂正あり（第M版）」。diseases-ui.md 4.1） ----------

    [Fact]
    [Trait("Req", "REQ-321")]
    public async Task DU4_1_last_corrected_version_number_stays_after_an_outcome_on_top_of_a_correction_and_is_null_without_a_correction()
    {
        var (s, m, patientId, encounterId) = await OneDiseaseEncounterAsync();
        var (corrected, c1) = await AddDiseaseOkAsync(s.Physician, encounterId, patientId, Disease(Coded(m, T2dm)));
        var c2 = await ChangeDiseaseOkAsync(s.Physician, corrected, patientId, encounterId, c1, "corrected", Disease(Coded(m, T2dm), startedOn: "2025-03-01"), "架空の訂正理由：開始日の誤り");
        await ChangeDiseaseOkAsync(s.Physician, corrected, patientId, encounterId, c2, "outcome", Disease(Coded(m, T2dm), startedOn: "2025-03-01", outcome: Outcome("cured", OutcomeDay)));
        var (plain, p1) = await AddDiseaseOkAsync(s.Physician, encounterId, patientId, Disease(Coded(m, Htn)));
        await ChangeDiseaseOkAsync(s.Physician, plain, patientId, encounterId, p1, "updated", Disease(Coded(m, Htn), primary: true));

        var list = await ListDiseasesOkAsync(s.Physician, encounterId);
        var correctedRow = Row(list, corrected);
        Assert.Equal("outcome", (string)correctedRow["changeKind"]!); // 今の版は転帰。changeKind からは決まらない
        Assert.Equal(3, (int)correctedRow["versionNumber"]!);
        Assert.Equal(2, (int)correctedRow["lastCorrectedVersionNumber"]!);
        var plainRow = Row(list, plain);
        Assert.True(plainRow.AsObject().ContainsKey("lastCorrectedVersionNumber"));
        Assert.Null(plainRow["lastCorrectedVersionNumber"]);
    }

    // ---------- 3：availability（今のマスタの版で同じ符号を引く。diseases-ui.md 11.1 の3） ----------

    [Fact]
    [Trait("Req", "REQ-401")]
    public async Task DU11_3_availability_is_decided_by_the_same_code_in_the_current_release()
    {
        var s = await SetUpReceptionAsync();
        var old = await SeedDiseaseMasterAsync(s.Tenant, "2026.12.1");
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var encounterId = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        var (outdated, _) = await AddDiseaseOkAsync(s.Physician, encounterId, patient.Id, Disease(Coded(old, T2dm), [Mod(old, ModRight)]));
        var (diseaseGone, _) = await AddDiseaseOkAsync(s.Physician, encounterId, patient.Id, Disease(Coded(old, Htn), [Mod(old, ModAcute)]));
        var (modifierGone, _) = await AddDiseaseOkAsync(s.Physician, encounterId, patient.Id, Disease(Coded(old, Dyslipidemia), [Mod(old, ModAcute)]));
        var (uncodedPlain, _) = await AddDiseaseOkAsync(s.Physician, encounterId, patient.Id, Disease(Uncoded("架空の自由記述の病名")));
        var (uncodedModifierGone, _) = await AddDiseaseOkAsync(s.Physician, encounterId, patient.Id, Disease(Uncoded("架空の別の病名"), [Mod(old, ModAcute)]));

        // 版が今の版のままの間は、どれも ok
        var before = await ListDiseasesOkAsync(s.Physician, encounterId);
        Assert.All(before["current"]!.AsArray(), r => Assert.Equal("ok", (string)r!["availability"]!));

        var current = await SeedDiseaseMasterAsync(s.Tenant, "2026.12.2", null, Htn, ModAcute); // 今の版で 本態性高血圧症・急性 を廃止
        var (fresh, _) = await AddDiseaseOkAsync(s.Physician, encounterId, patient.Id, Disease(Coded(current, Uri), [Mod(current, ModRight)]));

        var list = await ListDiseasesOkAsync(s.Physician, encounterId);
        Assert.Equal("release-outdated", (string)Row(list, outdated)["availability"]!);       // 同じ符号が今の版で使える（修飾語も）
        Assert.Equal("disease-unavailable", (string)Row(list, diseaseGone)["availability"]!); // 病名を先に見る
        Assert.Equal("modifier-unavailable", (string)Row(list, modifierGone)["availability"]!);
        Assert.Equal("ok", (string)Row(list, uncodedPlain)["availability"]!);
        Assert.Equal("modifier-unavailable", (string)Row(list, uncodedModifierGone)["availability"]!);
        Assert.Equal("ok", (string)Row(list, fresh)["availability"]!);
    }

    // ---------- 4：転帰を継続に戻すときの重なり（diseases-ui.md 11.1 の4、diseases.md 6.3 の6・DZ-12） ----------

    [Fact]
    [Trait("Req", "REQ-401-4")]
    public async Task DZ12_reopening_a_closed_disease_while_the_same_disease_is_open_is_409_disease_duplicate_until_acknowledged_and_never_lists_itself()
    {
        var (s, m, patientId, encounterId) = await OneDiseaseEncounterAsync();
        var (closed, c1) = await AddDiseaseOkAsync(s.Physician, encounterId, patientId, Disease(Coded(m, T2dm)));
        var c2 = await ChangeDiseaseOkAsync(s.Physician, closed, patientId, encounterId, c1, "outcome", Disease(Coded(m, T2dm), outcome: Outcome("discontinued", OutcomeDay)));
        var (open, _) = await AddDiseaseOkAsync(s.Physician, encounterId, patientId, Disease(Coded(m, T2dm))); // 前の病名は転帰済みなので重ならない
        var before = await DiseaseRowsOfPatientAsync(patientId);

        foreach (var (kind, reason) in new[] { ("outcome", (string?)null), ("corrected", "架空の訂正理由：転帰の誤り") })
        {
            var response = await ChangeDiseaseAsync(s.Physician, closed, ChangeBody(patientId, encounterId, c2, kind, Disease(Coded(m, T2dm)), reason));
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(ProblemOf("disease-duplicate"), await ProblemTypeAsync(response));
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.Contains(open, text, StringComparison.Ordinal);
            Assert.DoesNotContain(closed, text, StringComparison.Ordinal); // 直している病名自身は挙げない
            Assert.Equal(before, await DiseaseRowsOfPatientAsync(patientId));
        }

        var acknowledged = ChangeBody(patientId, encounterId, c2, "outcome", Disease(Coded(m, T2dm)));
        acknowledged["acknowledgedDuplicateOf"] = new JsonArray(open);
        Assert.Equal(HttpStatusCode.Created, (await ChangeDiseaseAsync(s.Physician, closed, acknowledged)).StatusCode);

        // 継続中の病名に転帰を付ける（継続から外す）ときは重なりを見ない
        var list = await ListDiseasesOkAsync(s.Physician, encounterId);
        var openVersion = (string)Row(list, open)["versionId"]!;
        await ChangeDiseaseOkAsync(s.Physician, open, patientId, encounterId, openVersion, "outcome", Disease(Coded(m, T2dm), outcome: Outcome("cured", OutcomeDay)));
    }

    [Fact]
    [Trait("Req", "REQ-401-4")]
    public async Task DZ12_reopening_a_closed_disease_without_another_open_same_disease_needs_no_acknowledgement()
    {
        var (s, m, patientId, encounterId) = await OneDiseaseEncounterAsync();
        var (closed, c1) = await AddDiseaseOkAsync(s.Physician, encounterId, patientId, Disease(Uncoded("架空の自由記述の病名")));
        var c2 = await ChangeDiseaseOkAsync(s.Physician, closed, patientId, encounterId, c1, "outcome", Disease(Uncoded("架空の自由記述の病名"), outcome: Outcome("cured", OutcomeDay)));
        await AddDiseaseOkAsync(s.Physician, encounterId, patientId, Disease(Coded(m, T2dm)));

        await ChangeDiseaseOkAsync(s.Physician, closed, patientId, encounterId, c2, "outcome", Disease(Uncoded("架空の自由記述の病名")));
    }
}
