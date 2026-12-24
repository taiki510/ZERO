using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 「次回の目安」による抽出（#561）の受入試験：設定と開示（NB-11。目安の検索が0回であることは FhirApi/Issue561ZeroSourceTests）、詳細に出すいまの目安（7.3）、
/// 別の患者の鍵で閉じる（NB-7 のうち）。実装前の受入テスト。土台と推測は <see cref="Issue561Base"/>。
/// </summary>
[Trait("Issue", "561")]
[Trait("Status", "Pending")]
public sealed class Issue561DisclosureTests : Issue561Base
{
    /// <summary>空白・区切りを除き、全角の数字を半角にした文（文言の細部に左右されないように、語で照らす）。</summary>
    private static string Plain(string? text) =>
        string.Concat((text ?? "").Normalize(NormalizationForm.FormKC).Where(ch => !char.IsWhiteSpace(ch) && ch is not (',' or '、' or '。' or '「' or '」')));

    private async Task<(JsonNode Guide, List<string> Limitations)> ConditionsAsync(Ctx c)
    {
        var response = await (await As(c.NurseA)).GetAsync($"{Care}/conditions");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = (await JsonOf(response))!;
        var guide = body["conditions"]!.AsArray().SingleOrDefault(x => (string?)x!["kind"] == GuideCondition);
        Assert.True(guide is not null, "条件の一覧に次回の目安がない");
        return (guide!, body["limitations"]!.AsArray().Select(l => Plain((string)l!)).ToList());
    }

    private static bool Has(List<string> sentences, params string[][] words) =>
        sentences.Any(s => words.All(any => any.Any(w => s.Contains(w, StringComparison.Ordinal))));

    // ======================= NB-11 設定 =======================

    [Fact]
    [Trait("Req", "NB-11")]
    [Trait("Req", "REQ-803")]
    public async Task NB11_the_days_must_be_1_to_365_and_only_those_who_may_change_the_other_days_can_change_them()
    {
        var c = await SetUpCareAsync();
        var url = $"/api/settings/{GuideDays}";
        static JsonObject Body(JsonNode value) => new() { ["value"] = value, ["useDefault"] = false, ["expectedRevision"] = 0, ["reason"] = "試験の設定" };
        foreach (var staff in new[] { c.NurseA, c.Clerk, c.Dietitian })
            Assert.Equal(HttpStatusCode.Forbidden, (await (await As(staff)).SendAsync(HttpMethod.Put, url, Body(new JsonObject { ["days"] = 14 }))).StatusCode);
        var admin = await As(c.Admin);
        foreach (var value in new[] { """{"days":0}""", """{"days":366}""", """{"days":-1}""", """{"days":14.5}""", """{"days":"14"}""", """{"days":null}""", """{}""", """{"off":false}""", """{"days":14,"off":true}""" })
            Assert.True(HttpStatusCode.BadRequest == (await admin.SendAsync(HttpMethod.Put, url, Body(JsonNode.Parse(value)!))).StatusCode, $"{value} を拒まない");
        Assert.Equal(0, await Count("SELECT count(*) FROM care.setting WHERE tenant_id=@t AND key=@k", ("t", c.Tenant.Id), ("k", GuideDays)));

        await UseC4Async(c, 365);
        await UseC4Async(c, 1);
        await UseC4Async(c, null);
    }

    // ======================= NB-11 開示 =======================

    [Fact]
    [Trait("Req", "NB-11")]
    [Trait("Req", "REQ-803")]
    [Trait("Req", "REQ-813")]
    [Trait("Hazard", "HZ-202")]
    public async Task NB11_the_conditions_say_whether_guides_are_used_and_list_every_kind_of_miss_that_cannot_be_picked()
    {
        var c = await SetUpCareAsync();
        GoTo(PickDay);
        await AddWithGuideAsync(c, 1);
        string[][][] whenUsed =
        [
            [["目安を記録していない"], ["次回を出さない"]],
            [["来院しなかった", "来院せず"], ["予定の超過"]],
            [["目安の後", "目安を記録した受診の後", "目安より後"], ["別の用件"]],
            [["1200日"]],
            [["台帳にいない", "台帳に登録していない", "台帳にない"], ["目安", "本体"]],
            [["受診していても"], ["新しい目安"], ["拾う", "拾います"]], // 拾いすぎの側
            [["目安はあるが予約がない"], ["同じ患者", "予約が取られ"]], // 本体の一覧との二重の連絡
        ];

        // 既定：使わない。目安を過ぎた患者がいても拾わない
        var (unused, off) = await ConditionsAsync(c);
        Assert.False((bool)unused["inUse"]!);
        Assert.Null(unused["days"]);
        Assert.True(Has(off, [["何も拾わない"]]));
        await RunAsync(c);
        Assert.Empty(await OpenNumbersAsync(c, VisitKind));

        // 使っている：N と、拾えないもの・拾いすぎ・本体の一覧との関係が全部出る
        await UseC4Async(c, 21);
        var (used, on) = await ConditionsAsync(c);
        Assert.True((bool)used["inUse"]!);
        Assert.Equal(21, (int)used["days"]!);
        Assert.Contains("21日", Plain((string?)used["text"]), StringComparison.Ordinal);
        foreach (var words in whenUsed)
        {
            Assert.True(Has(on, words), $"限界の文「{string.Join("・", words.Select(w => w[0]))}」がない");
            if (words[0][0] != "台帳にいない") Assert.False(Has(off, words), $"使っていないのに「{string.Join("・", words.Select(w => w[0]))}」が出ている");
        }

        Assert.False(Has(on, [["何も拾わない"]]));

        // C2 を使っていないときの「予約を取り消して取り直していない患者は拾えない」は、目安を使うかどうかで分かれる
        const string withoutC2 = "最終受診からの期間の条件を使っていない";
        var plainText = Assert.Single(off, s => s.Contains(withoutC2, StringComparison.Ordinal));
        var guideText = Assert.Single(on, s => s.Contains(withoutC2, StringComparison.Ordinal));
        Assert.NotEqual(plainText, guideText);
        Assert.Contains("目安", guideText, StringComparison.Ordinal);

        // 設定が読めない：使っていないときとは別の文で、拾わない
        await BreakSettingAsync(c, GuideDays);
        var (broken, brokenLimits) = await ConditionsAsync(c);
        Assert.False((bool)broken["inUse"]!);
        Assert.Contains("設定が読めない", (string?)broken["text"] ?? "", StringComparison.Ordinal);
        Assert.NotEqual((string?)unused["text"], (string?)broken["text"]);
        Assert.True(Has(brokenLimits, [["設定が読めない"], ["目安"]]));
        await RunAsync(c);
        Assert.Empty(await OpenNumbersAsync(c, VisitKind));
    }

    [Fact]
    [Trait("Req", "NB-11")]
    [Trait("Req", "REQ-803")]
    public async Task NB11_each_run_records_the_days_it_used_or_that_the_setting_was_not_used_or_could_not_be_read()
    {
        var c = await SetUpCareAsync();
        async Task<(string? Column, string Failsafe)> LastRunAsync()
        {
            var row = JsonNode.Parse((await QueryAsync("SELECT to_jsonb(r)::text FROM care.extraction_run r WHERE tenant_id=@t ORDER BY run_at DESC LIMIT 1", ("t", c.Tenant.Id))).Single())!;
            Assert.True(row.AsObject().ContainsKey("next_visit_overdue_days"));
            return (row["next_visit_overdue_days"]?.ToString(), row["failsafe_setting_keys"]!.ToJsonString());
        }

        var run = await RunAsync(c);
        AssertNullField(run, "nextVisitOverdueDays");
        Assert.Equal((null, "[]"), await LastRunAsync());

        await UseC4Async(c, 21);
        run = await RunAsync(c);
        Assert.Equal(21, (int)run["nextVisitOverdueDays"]!);
        Assert.Equal(("21", "[]"), await LastRunAsync());

        await BreakSettingAsync(c, GuideDays);
        run = await RunAsync(c);
        AssertNullField(run, "nextVisitOverdueDays");
        Assert.Equal((null, $"[\"{GuideDays}\"]"), await LastRunAsync());
    }

    // ======================= 7.3 印の文 =======================

    /// <summary>受診も先の予約もないのに「先の予定か受診がある」と言わない（文言の細部は画面の設計で決めるので、言ってはいけないことだけを見る）。</summary>
    [Fact]
    [Trait("Req", "REQ-809")]
    [Trait("Hazard", "HZ-219")]
    public async Task The_text_of_the_mark_does_not_claim_a_visit_or_a_booking_when_only_the_guide_was_removed()
    {
        var texts = new List<string>();
        foreach (var how in new[] { "removed", "booked" })
        {
            var c = how == "removed" ? await SetUpCareAsync() : await SetUpCareAsync(TenantCode2, "架空第二クリニック", "b");
            GoTo(PickDay);
            await UseC4Async(c);
            await AddWithGuideAsync(c, 1);
            await RunAsync(c);
            var task = await OpenVisitTaskAsync(c, 1);
            await PutSourceAsync(c, how == "removed" ? GuideResource("nv-1", 1, Base, null, "revoked") : Appt("ap-1", 1, Dec(25)));
            await RunAsync(c);
            texts.Add(Plain((string?)(await DetailAsync(c, task))["matchStateText"]));
        }

        Assert.NotEqual(texts[0], texts[1]);
        Assert.DoesNotContain("先の予定か受診がある", texts[0], StringComparison.Ordinal);
        Assert.Contains("目安", texts[0], StringComparison.Ordinal);
    }

    // ======================= 7.3 詳細のいまの目安 =======================

    private static readonly string[] GuideFields = ["readable", "unreadableReason", "state", "overdue", "baseDate", "targetDate", "category", "latestVisitAfterBase"];

    private static JsonNode GuideOf(JsonNode detail)
    {
        Assert.True(detail["nextVisitGuide"] is JsonObject, $"nextVisitGuide がない：{RawText(detail)}");
        return detail["nextVisitGuide"]!;
    }

    /// <summary>詳細は、抽出の時点でなく、その場で読んだ目安・予約・受診を出す。C2 だけで拾った作業でも出す。</summary>
    [Theory]
    [InlineData("unbooked", "unbooked")]
    [InlineData("unbooked-cancelled", "unbooked")]
    [InlineData("booked", "booked")]
    [InlineData("noshow", "noshow_only")]
    [InlineData("withdrawn", "withdrawn")]
    [InlineData("none", "none")]
    [Trait("Req", "REQ-813")]
    [Trait("Req", "NB-4")]
    [Trait("Hazard", "HZ-202")]
    public async Task The_detail_of_a_missed_visit_task_shows_the_current_guide_even_when_it_was_picked_by_the_last_visit(string how, string state)
    {
        var c = await SetUpCareAsync();
        GoTo(PickDay);
        await UseC4Async(c);
        await UseSinceLastVisitAsync(c, 42);
        await AddAsync(c, 1, VisitResource("enc-1-base", 1, Base)); // まだ目安を記録していない（C2 だけで拾う）
        await RunAsync(c);
        var task = await OpenVisitTaskAsync(c, 1);
        Assert.Equal(["since_last_visit"], (await VisitReasonsAsync(task)).Select(r => r.Condition));

        if (how == "withdrawn") await PutSourceAsync(c, GuideResource("nv-1", 1, Base, null, "revoked"));
        else if (how != "none") await PutSourceAsync(c, GuideResource("nv-1", 1, Base, Dec(4)), VisitResource("enc-1-v", 1, Dec(14)));
        if (how == "booked") await PutSourceAsync(c, Appt("ap-1", 1, Dec(25)), Appt("ap-2", 1, Dec(10), "noshow"));
        if (how == "noshow") await PutSourceAsync(c, Appt("ap-1", 1, Dec(10), "noshow"));
        if (how == "unbooked-cancelled") await PutSourceAsync(c, Appt("ap-1", 1, Dec(10), "cancelled"));

        var guide = GuideOf(await DetailAsync(c, task));
        Assert.True((bool)guide["readable"]!);
        AssertNullField(guide, "unreadableReason");
        Assert.Equal(state, (string?)guide["state"]);
        Assert.Equal(how == "none" ? null : D(Base), (string?)guide["baseDate"]);
        Assert.Equal(how is "none" or "withdrawn" ? null : "2026-12-04", (string?)guide["targetDate"]);
        if (state == "unbooked")
        {
            Assert.Equal(how == "unbooked" ? "not_booked" : "cancelled", (string?)guide["category"]);
            Assert.False((bool)guide["overdue"]!); // 目安の日から12日。N=14
            Assert.Equal("2026-12-14", (string?)guide["latestVisitAfterBase"]);
        }

        Assert.Empty(guide.AsObject().Select(p => p.Key).Except(GuideFields)); // メモ・医師・記録の時刻など、ほかの項目は出ない

        GoTo(Dec(18)); // 14日目
        if (state == "unbooked") Assert.True((bool)GuideOf(await DetailAsync(c, task))["overdue"]!);
    }

    [Fact]
    [Trait("Req", "REQ-813")]
    [Trait("Req", "NB-7")]
    [Trait("Hazard", "HZ-001")]
    [Trait("Hazard", "HZ-202")]
    public async Task The_detail_says_why_the_guide_cannot_be_read_and_never_shows_dates_then()
    {
        var (c, task) = await PickedByGuideAsync();
        Assert.Equal(D(Target), (string?)GuideOf(await DetailAsync(c, task))["targetDate"]); // 対照

        async Task<string> UnreadableAsync(string how)
        {
            var guide = GuideOf(await DetailAsync(c, task));
            Assert.False((bool)guide["readable"]!, how);
            foreach (var field in new[] { "state", "overdue", "baseDate", "targetDate", "category", "latestVisitAfterBase" }) Assert.True(guide[field] is null, $"{how}：読めないのに {field} を出した");
            return (string?)guide["unreadableReason"] ?? throw new Xunit.Sdk.XunitException($"{how}：読めない理由がない");
        }

        var reasons = new List<string>();
        await PutSourceAsync(c, GuideResource("nv-1", 1, Base, null)); // active で目安の日がない
        reasons.Add(await UnreadableAsync("形の崩れ"));
        await PutSourceAsync(c, GuideResource("nv-1", 1, Base, Target));

        await PutSourceAsync(c, PatientResource(Pt(1), No(1), "架空　別人", birth: "1990-01-01"));
        await UnreadableAsync("本人の照らしが合わない");
        await PutSourceAsync(c, PatientResource(Pt(1), No(1), "架空　患者1"));

        Assert.True((await (await As(c.NurseA)).SendAsync(HttpMethod.Put, DevSourceAvailability, new JsonObject { ["available"] = false })).IsSuccessStatusCode);
        reasons.Add(await UnreadableAsync("連携元が読めない"));
        Assert.True((await (await As(c.NurseA)).SendAsync(HttpMethod.Put, DevSourceAvailability, new JsonObject { ["available"] = true })).IsSuccessStatusCode);

        await UseC4Async(c, null);
        reasons.Add(await UnreadableAsync("使っていない"));
        await BreakSettingAsync(c, GuideDays);
        reasons.Add(await UnreadableAsync("設定が読めない"));
        Assert.Equal(4, reasons.Distinct().Count());
    }

    [Fact]
    [Trait("Req", "NB-7")]
    [Trait("Hazard", "HZ-001")]
    public async Task NB7_a_task_picked_by_a_guide_cannot_be_closed_with_the_key_of_another_patient_nor_with_an_old_version()
    {
        var (c, task) = await PickedByGuideAsync();
        await PutSourceAsync(c, Appt("ap-1", 1, Dec(25)));
        await AddWithGuideAsync(c, 2);
        await RunAsync(c);
        var before = await TaskRowAsync(task);
        var version = await TaskVersionAsync(c, task);

        foreach (var outcome in new[] { "visit_confirmed", "other" })
        {
            Assert.Equal(HttpStatusCode.Conflict, (await CloseAsync(c, task, No(2), c.NurseA, outcome)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await CloseAsync(c, task, No(1), c.NurseA, outcome, expectedVersion: version - 1)).StatusCode);
        }

        Assert.Equal(before, await TaskRowAsync(task));
        await CloseOkAsync(c, task, 1, "visit_confirmed");
    }
}
