using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using static Zero.Api.Tests.TenantIsolation.ApiIsolationAssertions;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 患者の照合（#550 の B。docs/specs/documents.md 6節の冒頭・6.3・6.4・7.1、13.1 の DOC-02・03・31、CASE-01-S5）の受入試験。実装より先に qa が書いた。
/// P1 と P1' は同じ読み・違う生年月日の2人。写した元の患者を DB が拒むことは Issue550DatabaseTests、確定の照らし直しは Issue550FinalizeTests、
/// 印刷・交付（C）と記録の版の印刷（D）の照合はその受入試験に置く。
/// </summary>
[Trait("Issue", "550")]
public sealed class Issue550PatientMatchTests : Issue550Base
{
    private const string NotOfPatient = "document-source-not-of-patient";
    private const string Mismatch = "document-context-mismatch";

    // ---------- DOC-02：書く側 ----------

    /// <summary>欄ごとの、差し込みの入れ方。値の欄は療養計画書、一覧の欄は紹介状。</summary>
    private static Doc Put(Doc doc, string field, Src source, string? source2) => field switch
    {
        "weight" or "hba1c" => doc.Source(field, source),
        "bp" => doc.Source(field, source, source2),
        _ => doc.List(field, source),
    };

    private static (Src Source, string? Source2) Pick(Sources s, string field) => field switch
    {
        "weight" or "measurements" => (s.Weight, null),
        "bp" => (s.Sbp, s.Dbp.Id),
        "hba1c" or "labs" => (s.Hba1c, null),
        "diseases" => (s.Disease, null),
        "drugs" => (s.Rx, null),
        _ => throw new ArgumentException(field),
    };

    [Theory]
    [Trait("Req", "REQ-331")]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-583")]
    [InlineData("weight")]
    [InlineData("bp")]
    [InlineData("hba1c")]
    [InlineData("diseases")]
    [InlineData("drugs")]
    [InlineData("labs")]
    [InlineData("measurements")]
    public async Task DOC02_HZ583_a_source_of_another_patient_of_another_clinic_or_unknown_is_the_same_409_and_nothing_is_written(string field)
    {
        var w = await WorldAsync();
        var (ours, theirs) = (await SourcesAsync(w), await SourcesAsync(w, 2));
        var other = await SourcesAsync(await WorldAsync("kakuu-02", "架空第二クリニック", 50));
        var isPlan = field is "weight" or "bp" or "hba1c";
        var text = isPlan ? "goal" : "purpose";
        var doc = isPlan ? await PlanAsync(w) : await LetterAsync(w);
        var (source, second) = Pick(ours, field);
        var (kind, bodies) = (source.Kind, new List<string>());

        foreach (var (wrong, wrong2) in new[] { Pick(theirs, field), Pick(other, field), (new Src(kind, Guid.NewGuid().ToString()), second is null ? null : Guid.NewGuid().ToString()) })
        {
            // 正しい文の変更が混ざっていても、何も書かない
            var bad = Put(await LoadAsync(doc.Id), field, wrong, wrong2).Text(text, "混ざった正しい変更");
            var (raw, _) = await RefusedAsync(w, doc, 1, HttpStatusCode.Conflict, NotOfPatient, () => SaveRawAsync(w.Doctor, bad));
            bodies.Add(raw);
        }

        // どれも同じ本文（別の患者・別の医療機関・見つからない ID を見分けさせない）
        Assert.All(bodies, b => Assert.True(BodiesEqualIgnoringTraceId(bodies[0], b), "別の患者・別の医療機関・見つからない ID で本文が違う"));
        foreach (var id in theirs.Ids.Concat(other.Ids).Append(w.P2)) Assert.DoesNotContain(id, bodies[0], StringComparison.OrdinalIgnoreCase);
        await SaveDocAsync(w.Doctor, Put(await LoadAsync(doc.Id), field, source, second)); // 対照：本人の値なら入る
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-583")]
    [Trait("Hazard", "HZ-586")]
    public async Task DOC02_HZ583_one_wrong_value_among_right_ones_or_one_wrong_half_of_a_blood_pressure_stops_the_whole_save()
    {
        var w = await WorldAsync();
        var (ours, theirs) = (await SourcesAsync(w), await SourcesAsync(w, 2));
        var doc = await PlanAsync(w);

        var mixed = WithValues(await LoadAsync(doc.Id), ours).Source("hba1c", theirs.Hba1c);
        await RefusedAsync(w, doc, 1, HttpStatusCode.Conflict, NotOfPatient, () => SaveRawAsync(w.Doctor, mixed));
        // 上は本人、下は P1' の値（逆も）
        foreach (var (upper, lower) in new[] { (ours.Sbp, theirs.Dbp), (theirs.Sbp, ours.Dbp) })
        {
            var half = (await LoadAsync(doc.Id)).Source("bp", upper, lower.Id);
            await RefusedAsync(w, doc, 1, HttpStatusCode.Conflict, NotOfPatient, () => SaveRawAsync(w.Doctor, half));
        }

        // 一覧の欄の2件目だけが P1' のもの
        var letter = await LetterAsync(w);
        var list = (await LoadAsync(letter.Id)).List("labs", ours.Hba1c, theirs.Hba1c);
        await RefusedAsync(w, letter, 1, HttpStatusCode.Conflict, NotOfPatient, () => SaveRawAsync(w.Doctor, list));
        await SaveDocAsync(w.Doctor, WithValues(await LoadAsync(doc.Id), ours)); // 対照
    }

    // ---------- DOC-03：読む側 ----------

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-583")]
    [Trait("Hazard", "HZ-584")]
    public async Task DOC03_HZ583_the_candidates_the_copy_sources_and_the_patients_list_have_nothing_of_the_other_patient()
    {
        var w = await WorldAsync();
        var (ours, theirs) = (await SourcesAsync(w), await SourcesAsync(w, 2));
        var (myPlan, myVersion) = await FinalPlanAsync(w, goal: "目印甲の目標");
        var (theirPlan, theirVersion) = await FinalPlanAsync(w, w.E2, w.P2, "目印乙の目標");
        var theirOpen = await PlanAsync(w, null, w.E2, w.P2, "目印乙の書きかけ");
        var today2 = await SecondEncounterAsync(w.Q, w.P1);
        var (plan, letter) = (await PlanAsync(w), await LetterAsync(w));
        string[] foreign = [.. theirs.Ids, w.P2, w.E2, theirPlan.Id, theirVersion, theirOpen.Id, "目印乙", "架空の病名乙", "8.31", "87.3"];

        async Task<string> RawAsync(string url)
        {
            using var response = await w.Doctor.GetAsync(url);
            var raw = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.IsSuccessStatusCode, $"{url}：{(int)response.StatusCode} {raw}");
            var searched = IdentifierNoise.StripTimingFractions(raw); // 時刻の秒の小数部が「8.31」に当たらないように（#1225）
            foreach (var mark in foreign) Assert.False(searched.Contains(mark, StringComparison.OrdinalIgnoreCase), $"{url} に P1' のもの（{mark}）が出た");
            return raw;
        }

        // 候補：本人のものは出る（空の応答で通らないように）
        var planCandidates = await RawAsync(At(plan, "/source-candidates"));
        foreach (var source in new[] { ours.Height, ours.Weight, ours.Sbp, ours.Hba1c, ours.Fpg }) Assert.Contains(source.Id, planCandidates, StringComparison.OrdinalIgnoreCase);
        var letterCandidates = await RawAsync(At(letter, "/source-candidates"));
        foreach (var source in new[] { ours.Disease, ours.Rx, ours.Hba1c, ours.Weight }) Assert.Contains(source.Id, letterCandidates, StringComparison.OrdinalIgnoreCase);
        var copySources = await RawAsync(At(plan, "/copy-sources"));
        Assert.Contains(myVersion, copySources, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("目印甲の目標", copySources, StringComparison.Ordinal);

        // 患者の一覧：受付も今日の受付も本人のものだけ
        var raw = await RawAsync($"{Api}/{w.P1}/documents");
        var list = JsonNode.Parse(raw)!;
        Assert.Equal(w.P1, (string)list["patientId"]!);
        Assert.Equal(new[] { myPlan.Id, plan.Id, letter.Id }.Order(StringComparer.Ordinal), list["documents"]!.AsArray().Select(d => (string)d!["documentId"]!).Order(StringComparer.Ordinal));
        Assert.All(list["documents"]!.AsArray(), d => Assert.Equal(w.E1, (string)d!["encounter"]!["encounterId"]!));
        Assert.Equal([w.E1, today2], list["todayEncounters"]!.AsArray().Select(e => (string)e!["encounterId"]!)); // 受付の時刻の順
    }

    [Theory]
    [Trait("Req", "REQ-331")]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-583")]
    [Trait("Hazard", "HZ-001")]
    [InlineData("P1' の患者")]
    [InlineData("P1' の患者と受付")]
    [InlineData("同じ患者の別の受付")]
    [InlineData("別の患者の受付")]
    [InlineData("見つからない患者")]
    public async Task DOC03_HZ583_a_read_with_another_patient_or_encounter_is_a_409_at_every_read_and_a_denial_is_recorded(string wrong)
    {
        var w = await WorldAsync();
        var (_, version) = await FinalPlanAsync(w, goal: "目印甲の目標");
        var (done, doneVersion) = await FinalPlanAsync(w, await SecondEncounterAsync(w.Q, w.P1), goal: "目印丙の目標");
        var open = await PlanAsync(w);
        var (patient, encounter) = wrong switch
        {
            "P1' の患者" => (w.P2, open.EncounterId),
            "P1' の患者と受付" => (w.P2, w.E2),
            "同じ患者の別の受付" => (w.P1, done.EncounterId),
            "別の患者の受付" => (w.P1, w.E2),
            _ => (Guid.NewGuid().ToString(), open.EncounterId),
        };

        foreach (var tail in ReadTails(version))
        {
            // 版を指す読みは確定した文書、ほかは書きかけの文書で確かめる
            var target = tail.StartsWith("/versions", StringComparison.Ordinal) ? done : open;
            var path = tail.Replace(version, doneVersion, StringComparison.Ordinal);
            var asked = target == done && encounter == done.EncounterId ? open.EncounterId : target == done && encounter == open.EncounterId ? done.EncounterId : encounter;
            var (raw, _) = await RefusedAsync(w, target, 1, HttpStatusCode.Conflict, Mismatch, () => w.Doctor.GetAsync($"{Docs}/{target.Id}{path}?patientId={patient}&encounterId={asked}"));
            foreach (var hidden in new[] { "目印", w.P1, target.EncounterId, "架空の指導" }) Assert.False(raw.Contains(hidden, StringComparison.OrdinalIgnoreCase), $"{path} の 409 に {hidden} が出た");
            await ReadAsync(await w.Doctor.GetAsync(At(target, path))); // 対照
        }
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-583")]
    public async Task DOC03_every_read_without_the_patient_or_the_encounter_is_a_400_and_an_unknown_document_is_a_404()
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w, goal: "目印甲の目標");
        var open = await PlanAsync(w);

        foreach (var tail in ReadTails(version))
        {
            var target = tail.StartsWith("/versions", StringComparison.Ordinal) ? doc : open;
            foreach (var query in new[] { "", $"?patientId={target.PatientId}", $"?encounterId={target.EncounterId}", $"?patientId=&encounterId={target.EncounterId}" })
            {
                using var response = await w.Doctor.GetAsync($"{Docs}/{target.Id}{tail}{query}");
                Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{tail}{query} が {(int)response.StatusCode}");
                Assert.DoesNotContain("目印", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
            }

            using var missing = await w.Doctor.GetAsync($"{Docs}/{Guid.NewGuid()}{tail}?patientId={w.P1}&encounterId={w.E1}");
            Assert.True(missing.StatusCode == HttpStatusCode.NotFound, $"見つからない文書の {tail} が {(int)missing.StatusCode}");
        }

        // 別の文書の版は 404
        using var others = await w.Doctor.GetAsync(At(open, $"/versions/{version}"));
        Assert.Equal(HttpStatusCode.NotFound, others.StatusCode);
    }

    // ---------- DOC-31：書き込みの患者の照合 ----------

    [Theory]
    [MemberData(nameof(AllWriteOps))]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-583")]
    [Trait("Hazard", "HZ-001")]
    public async Task DOC31_HZ583_a_write_with_another_patient_or_another_encounter_is_a_409_changes_nothing_and_a_denial_is_recorded(string op)
    {
        var w = await WorldAsync();
        var elsewhere = await SecondEncounterAsync(w.Q, w.P1);
        var stage = await StageAsync(w, op);

        // revision・版の ID・知らせの一覧は合っている（画面が別の患者を開いたまま送った形）
        foreach (var (patient, encounter) in new[] { (w.P2, w.E1), (w.P2, w.E2), (w.P1, w.E2), (w.P1, elsewhere), (Guid.NewGuid().ToString(), w.E1) })
        {
            await RefusedAsync(w, stage.Doc, 1, HttpStatusCode.Conflict, Mismatch, () => SendOpAsync(w.Doctor, stage, body => (body["patientId"], body["encounterId"]) = (patient, encounter)));
        }

        await ReadAsync(await SendOpAsync(w.Doctor, stage)); // 対照：開いている患者と受付が合えば通る
    }

    [Theory]
    [MemberData(nameof(AllWriteOps))]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-583")]
    public async Task DOC31_a_write_without_the_patient_or_the_encounter_or_with_an_unknown_item_is_a_400_and_changes_nothing(string op)
    {
        var w = await WorldAsync();
        var stage = await StageAsync(w, op);
        var before = await DocumentsFingerprintAsync(w.Tenant);

        foreach (var (what, edit) in new (string, Action<JsonObject>)[]
                 {
                     ("patientId がない", b => b.Remove("patientId")), ("encounterId がない", b => b.Remove("encounterId")),
                     ("patientId が null", b => b["patientId"] = null), ("知らない項目", b => b["targetValue"] = "7.0"),
                 })
        {
            using var response = await SendOpAsync(w.Doctor, stage, edit);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{op} で {what}：{(int)response.StatusCode}");
        }

        Assert.Equal(before, await DocumentsFingerprintAsync(w.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-583")]
    [Trait("Hazard", "HZ-001")]
    public async Task DOC31_HZ583_creating_a_document_checks_the_patient_against_the_encounter_of_the_path()
    {
        var w = await WorldAsync();
        var before = await DocumentsFingerprintAsync(w.Tenant);
        var denied = await SourceDeniedAsync(w);

        await FailAsync(await CreateDocRawAsync(w.Doctor, w.E1, w.P2, w.Care), HttpStatusCode.Conflict, Mismatch);
        await FailAsync(await CreateDocRawAsync(w.Doctor, w.E2, w.P1, w.Care), HttpStatusCode.Conflict, Mismatch);
        Assert.Equal(denied + 2, await SourceDeniedAsync(w));
        using (var missing = await w.Doctor.PostAsync($"{Enc}/{w.E1}/documents", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["templateId"] = w.Care }))
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        using (var unknown = await CreateDocRawAsync(w.Doctor, Guid.NewGuid().ToString(), w.P1, w.Care))
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        Assert.Equal(before, await DocumentsFingerprintAsync(w.Tenant));
        var doc = await NewDocAsync(w.Doctor, w.E1, w.P1, w.Care); // 対照
        Assert.Equal((w.P1, w.E1), (doc.PatientId, doc.EncounterId));
    }
}
