using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 代表症例 CASE-01-v2 の療養計画書の場面（#550。docs/requirements/representative-cases.md の足す場面、docs/specs/documents.md 13.1 の DOC-24・25）を、API で通す受入試験。実装より先に qa が書いた。
/// 症例と違うところ：HbA1c の採取日は D-27 でなく昨日（取り込みの補助の日付のまま）、主病は様式が1つを選ぶ形なので糖尿病だけ、P1' の重点は様式にある「服薬」。処方箋と会計は通さない。
/// </summary>
[Trait("Issue", "550")]
[Trait("Status", "Pending")]
[Trait("Case", "CASE-01-v2")]
public sealed class Issue550CaseTests : Issue550PrintBase
{
    private const string OurGoal = "体重 56 kg、HbA1c 7.0%未満";
    private const string OurBehavior = "間食は週3回まで。1日30分歩く";
    private const string TheirGoal = "体重 50 kg にする";
    private const string TheirBehavior = "禁煙する";

    private static readonly string[] TheirMarks = [TheirGoal, TheirBehavior];

    /// <summary>目標との比較・提案を表す項目の名前（CASE-01-S6）。欄の役割 achievement（医師が書く達成の状況）は当たらない。</summary>
    private static readonly Regex JudgingNames = new("target|suggest|recommend|propos|referenceComparison|labFlag|abnormal|achieved|goalMet|judg", RegexOptions.IgnoreCase);

    /// <summary>過去の回に、計画を書いて確定し、窓口で渡す（その日のうちに渡したことにする）。</summary>
    private async Task<(Doc Doc, string Version)> EarlierPlanAsync(World w, string patient, string encounter, int daysAgo, string goal, string behavior, string focus)
    {
        var draft = await PlanAsync(w, null, encounter, patient, goal);
        var version = await FinalizeDocAsync(w.Doctor, await SaveDocAsync(w.Doctor, draft.Text("behavior", behavior).Text("achievement", "").Select("focus", focus)));
        await PrintAndHandOverAsync(w, draft, version, encounter);
        await ShiftServiceDateAsync(encounter, -daysAgo);
        await SetHandedAtAsync(version, TokyoTime(DaysFrom(w.Today, -daysAgo), 11));
        return (draft, version);
    }

    /// <summary>その版の、印刷と交付の行の全列。</summary>
    private async Task<string> OutputsAsync(string version) =>
        string.Join("\n", (await PrintRowsAsync(version)).Concat(await HandoverRowsAsync(version)).Select(r => r.ToJsonString()));

    private static void AssertNoJudgement(string place, JsonNode json)
    {
        var names = Objects(json).SelectMany(o => o.Select(p => p.Key)).Distinct(StringComparer.Ordinal).Where(n => JudgingNames.IsMatch(n)).ToArray();
        Assert.True(names.Length == 0, $"{place} に、比較・提案の項目がある：{string.Join("・", names)}");
        var text = json.ToJsonString(Plain);
        foreach (var word in new[] { "未達成", "達成済", "達成しました", "おすすめ", "推奨" }) Assert.False(text.Contains(word, StringComparison.Ordinal), $"{place} に「{word}」がある");
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Req", "REQ-332")]
    [Trait("Req", "REQ-333")]
    [Trait("Hazard", "HZ-001")]
    [Trait("Hazard", "HZ-583")]
    [Trait("Hazard", "HZ-584")]
    [Trait("Hazard", "HZ-594")]
    public async Task DOC24_DOC25_CASE01_v2_the_second_plan_is_written_from_the_patients_own_records_finalized_printed_and_handed_over_and_the_other_patients_plan_never_mixes_in()
    {
        var w = await WorldAsync();
        // D-112：P1 の予診（身長・体重）と初回の計画。D-60：P1' の計画と値
        var e112 = await SecondEncounterAsync(w.Q, w.P1);
        var pre112 = await PreinterviewAsync(w.Q, w.P1, e112, (Height, "152.0"), (Weight, "59.6"));
        await ExecAdminAsync("SET session_replication_role = replica; UPDATE records.preinterview_version SET measured_at = measured_at - interval '112 days' WHERE id = @v", ("v", Guid.Parse(pre112.VersionId)));
        var (first, firstVersion) = await EarlierPlanAsync(w, w.P1, e112, 112, OurGoal, OurBehavior, "diet");
        var e60 = await SecondEncounterAsync(w.Q, w.P2);
        var theirPre = await PreinterviewAsync(w.Q, w.P2, e60, (Weight, "61.3"));
        var theirLab = await LabAsync(await ReviewedLabAsync(w, "CASE-B", 2, "8.3", "188"));
        var (theirs, theirVersion) = await EarlierPlanAsync(w, w.P2, e60, 60, TheirGoal, TheirBehavior, "drug");
        var theirsBefore = (await VersionPrintAsync(theirVersion), await OutputsAsync(theirVersion));
        // D0：今日の予診（身長は測らない）と、医師が確認した検査結果
        var pre0 = await PreinterviewAsync(w.Q, w.P1, w.E1, (Weight, "58.4"), (Sbp, "138"), (Dbp, "82"));
        var hba1c = await LabAsync(await ReviewedLabAsync(w, "CASE-A", 1, "7.4", "130"));
        var theirWeight = await PreAsync(theirPre, Weight);

        // 4a：直前の交付からの経過
        var review = (await PatientDocsAsync(w.Doctor, w.P1))[ReviewName]!;
        Assert.True((int)review["months"]! == 3, $"D-112 の交付から {(int)review["months"]!} か月と出た");
        Assert.False((bool)review["highlight"]!); // 目立たせる設定は使わない

        // 5a：新しい計画。欄はどれも空で始まり、ソフトは目標を入れない
        var doc = await NewDocAsync(w.Doctor, w.E1, w.P1, w.Care);
        foreach (var key in new[] { "goal", "behavior", "guidance", "achievement" }) Assert.Equal("", (string)doc[key]["text"]!);
        foreach (var key in new[] { "focus", "main_disease" }) Assert.Empty(doc[key]["selected"]!.AsArray());
        var candidates = await CandidatesOfAsync(w.Doctor, doc);
        var copies = await ReadAsync(await w.Doctor.GetAsync(At(doc, "/copy-sources")));
        foreach (var (place, json) in new[] { ("差し込みの候補", candidates), ("写す元の候補", copies) })
        {
            var text = json.ToJsonString(Plain);
            foreach (var hidden in TheirMarks.Concat([theirs.Id, theirVersion, theirLab.Id, theirWeight.Id, w.P2])) Assert.False(text.Contains(hidden, StringComparison.OrdinalIgnoreCase), $"P1 の{place}に、P1' の記録がある");
            Assert.DoesNotContain(Objects(json), o => o["value"] is JsonValue v && v.ToString() is "8.3" or "61.3");
            AssertNoJudgement(place, json);
        }

        foreach (var id in new[] { hba1c.Id, (await PreAsync(pre0, Weight)).Id, (await PreAsync(pre112, Height)).Id }) Assert.Contains(id, candidates.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(firstVersion, copies.ToJsonString(), StringComparison.OrdinalIgnoreCase);

        // S5：P1' の値・計画を送ると拒む
        await RefusedAsync(w, doc, 1, HttpStatusCode.Conflict, "copy-source-not-of-patient", () => CopyRawAsync(w.Doctor, doc, theirVersion, ["goal"]));
        foreach (var (key, source) in new[] { ("hba1c", theirLab), ("weight", theirWeight) })
            await RefusedAsync(w, doc, 1, HttpStatusCode.Conflict, "document-source-not-of-patient", async () => await SaveRawAsync(w.Doctor, (await LoadAsync(doc.Id)).Source(key, source)));

        doc = await CopyAsync(w.Doctor, doc, firstVersion, ["goal", "behavior", "focus", "guidance"]);
        (doc.EntryDate, doc.Round) = (w.Today, new JsonObject { ["kind"] = "continuation", ["number"] = 2 });
        doc.Source("height", await PreAsync(pre112, Height)).Source("weight", await PreAsync(pre0, Weight)).Source("bp", await PreAsync(pre0, Sbp), (await PreAsync(pre0, Dbp)).Id).Source("hba1c", hba1c)
            .Value("bmi", "25.3", w.Today).Text("achievement", "体重は 1.2 kg 減。HbA1c は横ばい").Text("behavior", "間食は週2回まで。1日30分歩く").Select("main_disease", "t2dm").Check("understood");
        doc = await SaveDocAsync(w.Doctor, doc);

        // 7：確定。10a：医事職員が刷って渡す
        var version = await FinalizeDocAsync(w.Doctor, doc);
        var printed = await PrintOkAsync(w.Clerk, doc, version);
        await HandOverOkAsync(w, w.Clerk, doc, version);

        // R14：差し込んだ値の参照先はどれも P1 自身の記録で、BMI は手で入れた値
        var final = await GetVersionAsync(w.Doctor, doc, version);
        foreach (var (key, source, value) in new[]
                 {
                     ("height", await PreAsync(pre112, Height), "152.0"), ("weight", await PreAsync(pre0, Weight), "58.4"), ("bp", await PreAsync(pre0, Sbp), "138"), ("hba1c", hba1c, "7.4"),
                 })
        {
            var field = FieldIn(final, key);
            Assert.Equal((value, "inserted"), ((string)field["value"]!, (string)field["origin"]!));
            Assert.True(1 == await CountAsync("SELECT count(*) FROM documents.version_source WHERE version_id = @v AND source_id = @s AND patient_id = @p", ("v", Guid.Parse(version)), ("s", Guid.Parse(source.Id)), ("p", Guid.Parse(w.P1))),
                $"{key} の参照先が違う");
        }

        Assert.Equal(("25.3", "manual"), ((string)FieldIn(final, "bmi")["value"]!, (string)FieldIn(final, "bmi")["origin"]!));
        // R15：写した元は P1 の D-112 の計画の今の版。書き直した行動の目標も、写した元をたどれる
        foreach (var key in new[] { "goal", "behavior" }) Assert.Equal(firstVersion, (string)(await VersionFieldAsync(version, key))["copied_from_version_id"]!);
        Assert.Equal((OurGoal, "間食は週2回まで。1日30分歩く"), ((string)(await VersionFieldAsync(version, "goal"))["text"]!, (string)(await VersionFieldAsync(version, "behavior"))["text"]!));
        // R16：交付が D0 の受付・医事職員・窓口で手渡しで残り、2件とも渡した。直前の交付日は D0
        var handed = Assert.Single(await HandoverRowsAsync(version));
        Assert.Equal((w.E1, w.Q.S.ClerkStaffId.ToString()), ((string)handed["encounter_id"]!, (string)handed["handed_by"]!));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM documents.handover_method WHERE id = @m AND code = 'in_person'", ("m", Guid.Parse((string)handed["method_id"]!))));
        foreach (var (target, id) in new[] { (first, firstVersion), (doc, version) }) Assert.Equal("handed", (string)(await RowAsync(w.Clerk, target, id))[HandoverStateName]!);
        review = (await PatientDocsAsync(w.Doctor, w.P1))[ReviewName]!;
        Assert.Equal((0, 0), ((int)review["months"]!, (int)review["days"]!));

        // 紙：P1 の値と文だけ。P1' のものはない。S6：比較の印がない
        var body = BodyOf(printed);
        foreach (var word in new[] { "152.0", "58.4", "138/82", "7.4", "25.3", "体重は 1.2 kg 減" }) Assert.Contains(word, body, StringComparison.Ordinal);
        foreach (var word in TheirMarks.Append("61.3")) Assert.DoesNotContain(word, body, StringComparison.Ordinal);
        foreach (var (place, json) in new[] { ("文書", await GetDocAsync(w.Doctor, doc)), ("版", final), ("紙", printed) }) AssertNoJudgement(place, json);
        // S5：P1' の計画と交付は、始めと終わりで同じ
        Assert.Equal(theirsBefore, (await VersionPrintAsync(theirVersion), await OutputsAsync(theirVersion)));
    }
}
