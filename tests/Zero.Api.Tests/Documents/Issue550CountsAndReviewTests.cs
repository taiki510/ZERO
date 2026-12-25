using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 渡し忘れの件数・needsAttention・見直しの時期（#550 の C。docs/specs/documents.md 6.10・7.1、13.1 の DOC-22・36）の受入試験。実装より先に qa が書いた。
/// 一覧の handoutBlock と印刷・交付の符号の一致（DOC-36 の最後）は <see cref="Issue550PrintTests"/>。
/// </summary>
[Trait("Issue", "550")]
[Trait("Status", "Pending")]
public sealed class Issue550CountsAndReviewTests : Issue550PrintBase
{
    private sealed record Counts(int Undelivered, int Previous, int InProgress);

    private static Counts CountsIn(JsonNode json) =>
        new((int)json["counts"]!["undelivered"]!, (int)json["counts"]!["undeliveredPreviousEncounters"]!, (int)json["counts"]!["inProgress"]!);

    /// <summary>患者の一覧（種類で絞っても同じ）と、件数だけの口が、どの職種でも同じ件数を返す。</summary>
    private static async Task<Counts> CountsAsync(World w)
    {
        var found = new HashSet<Counts>();
        foreach (var browser in new[] { w.Clerk, w.Nurse, w.Doctor })
        {
            foreach (var query in new[] { "", "?kind=care_plan", "?kind=referral" }) found.Add(CountsIn(await ReadAsync(await browser.GetAsync($"{Api}/{w.P1}/documents{query}"))));
            var only = await ReadAsync(await browser.GetAsync($"{Api}/{w.P1}/document-counts"));
            Assert.Equal(w.P1, (string)only["patientId"]!);
            found.Add(CountsIn(only));
            foreach (var counts in new[] { only["counts"]!, (await PatientDocsAsync(browser, w.P1))["counts"]! })
                Assert.Equal(browser == w.Doctor, counts.AsObject().ContainsKey("needsAttention")); // 医師にだけ返す（null のときも項目はある）
        }

        return Assert.Single(found);
    }

    /// <summary>件数の needsAttention（null は「分からない」）。一覧と、件数だけの口で同じ。</summary>
    private static async Task<int?> AttentionAsync(World w)
    {
        var list = (await PatientDocsAsync(w.Doctor, w.P1))["counts"]!["needsAttention"];
        var only = (await ReadAsync(await w.Doctor.GetAsync($"{Api}/{w.P1}/document-counts")))["counts"]!["needsAttention"];
        Assert.Equal((int?)list, (int?)only);
        return (int?)list;
    }

    private static async Task<bool?> AttentionOfAsync(World w, Doc doc)
    {
        var row = DocRowIn(await PatientDocsAsync(w.Doctor, w.P1), doc.Id);
        Assert.True(row.ContainsKey("needsAttention"), "医師の一覧の文書の行に needsAttention がない");
        return (bool?)row["needsAttention"];
    }

    // ---------- DOC-36：件数 ----------

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-599")]
    public async Task DOC36_HZ599_each_document_is_counted_once_from_the_draft_to_the_handover_and_through_a_correction()
    {
        var w = await WorldAsync();
        Assert.Equal(new Counts(0, 0, 0), await CountsAsync(w));

        // 書きかけだけ → 確定 → 訂正中（未交付のまま） → 訂正の版 → 交付
        var doc = await PlanAsync(w);
        Assert.Equal(new Counts(0, 0, 1), await CountsAsync(w));
        var v1 = await FinalizeDocAsync(w.Doctor, doc);
        Assert.Equal(new Counts(1, 0, 0), await CountsAsync(w));
        var correction = await CorrectAsync(w.Doctor, doc, v1);
        Assert.Equal(new Counts(1, 0, 0), await CountsAsync(w)); // 未交付の版の訂正中は、未交付だけに数える
        Assert.Equal("correction-in-progress", await BlockAsync(w, doc, v1));
        correction.CorrectionReason = "架空の理由：直し";
        var v2 = await FinalizeDocAsync(w.Doctor, await SaveDocAsync(w.Doctor, correction));
        Assert.Equal(new Counts(1, 0, 0), await CountsAsync(w)); // 置き換えられた第1版は数えない
        await PrintAndHandOverAsync(w, doc, v2);
        Assert.Equal(new Counts(0, 0, 0), await CountsAsync(w));

        // 渡した版の訂正を始めると「書いている途中」が増え、破棄すると戻る
        var again = await CorrectAsync(w.Doctor, doc, v2);
        Assert.Equal(new Counts(0, 0, 1), await CountsAsync(w));
        await DiscardDocAsync(w.Doctor, again);
        Assert.Equal(new Counts(0, 0, 0), await CountsAsync(w));

        // 同じ受付の紹介状は別に数える。取消した文書・破棄した下書きは残らない
        var letter = await LetterAsync(w);
        await DiscardDocAsync(w.DoctorB, letter);
        Assert.Equal(new Counts(0, 0, 0), await CountsAsync(w));
        letter = await LetterAsync(w);
        var letterVersion = await FinalizeDocAsync(w.Doctor, letter);
        var (other, otherVersion) = await FinalPlanAsync(w, goal: "架空の別の目標");
        Assert.Equal(new Counts(2, 0, 0), await CountsAsync(w));
        await CancelDocAsync(w.Doctor, letter, letterVersion);
        Assert.Equal(new Counts(1, 0, 0), await CountsAsync(w));

        // 前の受付の未交付
        await ShiftServiceDateAsync(w.E1, -1);
        Assert.Equal(new Counts(1, 1, 0), await CountsAsync(w));
        Assert.False((bool)DocRowIn(await PatientDocsAsync(w.Clerk, w.P1), other.Id)["encounter"]!["isToday"]!);
        // 渡せない版も、未交付から落とさない
        await ChangePatientAsync(w, birthDate: "1980-04-20");
        Assert.Equal(BirthChanged, await BlockAsync(w, other, otherVersion));
        Assert.Equal(new Counts(1, 1, 0), await CountsAsync(w));
        Assert.Equal(new Counts(0, 0, 0), CountsIn(await ReadAsync(await w.Clerk.GetAsync($"{Api}/{w.P2}/document-counts")))); // P1' には数えない
    }

    // ---------- DOC-36：needsAttention ----------

    /// <summary>6.10 の表：未交付・交付済みの版ごとに、何が起きると「対応が要る」か。</summary>
    [Theory]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-588")]
    [Trait("Hazard", "HZ-589")]
    [InlineData("病名の転帰", true, false)]
    [InlineData("生年月日", true, false)]
    [InlineData("病名の転帰＋生年月日", true, false)]
    [InlineData("病名の訂正", true, true)]
    [InlineData("病名の訂正の後の転帰", true, true)]
    [InlineData("病名の取消", true, true)]
    [InlineData("処方の訂正", true, true)]
    [InlineData("予診の訂正", true, true)]
    [InlineData("検査結果の訂正", true, true)]
    [InlineData("結び付けの取消", true, true)]
    [InlineData("結び直しの未確認", true, true)]
    [InlineData("確かめていない知らせ", true, true)]
    [InlineData("病名の転帰＋確かめていない知らせ", true, true)]
    [InlineData("病名の転帰＋結び付けの取消", true, true)]
    [InlineData("生年月日＋結び付けの取消", true, true)]
    [InlineData("生年月日＋結び直しの未確認", true, true)]
    [InlineData("氏名だけ", false, false)]
    public async Task DOC36_HZ589_which_changes_need_attention_before_and_after_the_handover(string changes, bool undelivered, bool delivered)
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        async Task<(Doc Doc, string Version)> LetterOf()
        {
            var letter = await SaveDocAsync(w.Doctor, WithLists(await LetterAsync(w), s));
            return (letter, await FinalizeDocAsync(w.Doctor, letter));
        }

        var (waiting, waitingVersion) = await LetterOf();
        var (handed, handedVersion) = await LetterOf();
        await PrintAndHandOverAsync(w, handed, handedVersion);
        Assert.Equal((false, false, 0), (await AttentionOfAsync(w, waiting), await AttentionOfAsync(w, handed), await AttentionAsync(w)));

        foreach (var change in changes.Split('＋'))
            switch (change)
            {
                case "病名の転帰": await ChangeDiseaseAsync(w, w.E1, w.P1, s.DiseaseId, s.Disease.Id, "outcome", DiseaseOf("架空の病名甲", outcome: "cured", on: w.Today)); break;
                case "病名の訂正の後の転帰":
                    var corrected = await ChangeDiseaseAsync(w, w.E1, w.P1, s.DiseaseId, s.Disease.Id, "corrected", DiseaseOf("架空の病名丙"));
                    await ChangeDiseaseAsync(w, w.E1, w.P1, s.DiseaseId, corrected.Id, "outcome", DiseaseOf("架空の病名丙", outcome: "cured", on: w.Today));
                    break;
                case "生年月日": await ChangePatientAsync(w, birthDate: "1980-04-20"); break;
                case "氏名だけ": await ChangePatientAsync(w, name: "架空　花太郎"); break;
                case "結び直しの未確認": await RelinkUnreviewedAsync(w, s.Report); break;
                case "確かめていない知らせ": await BlockedCorrectionAsync(w, s.Accession, "9.90"); break;
                default: await ChangeAsync(w, s, change); break;
            }

        Assert.Equal((undelivered, delivered), (await AttentionOfAsync(w, waiting), await AttentionOfAsync(w, handed)));
        Assert.Equal((undelivered ? 1 : 0) + (delivered ? 1 : 0), await AttentionAsync(w));
        if (changes == "結び直しの未確認")
        {
            await ReviewCurrentOkAsync(w.DoctorB, s.Report, w.P1);
            Assert.Equal((false, false, 0), (await AttentionOfAsync(w, waiting), await AttentionOfAsync(w, handed), await AttentionAsync(w)));
        }

        // 訂正を始めると消え（書いている途中に移る）、破棄すると戻る。取消した文書は数えない
        var correction = await CorrectAsync(w.Doctor, waiting, waitingVersion);
        Assert.False(await AttentionOfAsync(w, waiting));
        await DiscardDocAsync(w.Doctor, correction);
        if (changes != "結び直しの未確認") Assert.Equal(undelivered, await AttentionOfAsync(w, waiting));
        await CancelDocAsync(w.Doctor, waiting, waitingVersion);
        Assert.False(await AttentionOfAsync(w, waiting));
    }

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-589")]
    [Trait("Hazard", "HZ-599")]
    public async Task DOC36_HZ589_while_the_lab_results_cannot_be_read_needs_attention_is_unknown_and_never_zero()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (withLab, _) = await LabPlanAsync(w, ("hba1c", s.Hba1c));
        var letter = await SaveDocAsync(w.Doctor, (await LetterAsync(w)).List("diseases", s.Disease));
        var letterVersion = await FinalizeDocAsync(w.Doctor, letter);
        await ChangeAsync(w, s, "病名の訂正");
        await UnlinkOkAsync(w.Q, s.Report, w.P1);
        Assert.Equal(2, await AttentionAsync(w));
        var counts = await CountsAsync(w);

        await BreakLabReadsAsync();

        Assert.Null(await AttentionOfAsync(w, withLab));
        Assert.True(await AttentionOfAsync(w, letter)); // 検査結果のない文書は、今までどおり
        Assert.Null(await AttentionAsync(w));
        Assert.Equal(counts, await CountsAsync(w));
        Assert.Equal(SourceChanged, await BlockAsync(w, letter, letterVersion));

        await RestoreLabReadsAsync();
        Assert.Equal(2, await AttentionAsync(w));
    }

    // ---------- DOC-22：見直しの時期 ----------

    private static async Task<JsonObject?> ReviewAsync(World w, Browser? browser = null)
    {
        var list = await PatientDocsAsync(browser ?? w.Clerk, w.P1);
        Assert.True(list.AsObject().ContainsKey(ReviewName), $"患者の一覧に見直しの時期（{ReviewName}）がない");
        return list[ReviewName]?.AsObject();
    }

    private static DateOnly Day(string day) => DateOnly.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>6.10 の決まり：交付日に N か月を足した日（月末は暦の足し算）が今日以前になる最大の N と、残りの日数。</summary>
    private static (int Months, int Days) ElapsedOf(DateOnly handed, DateOnly today)
    {
        var months = 0;
        while (handed.AddMonths(months + 1) <= today) months++;
        return (months, today.DayNumber - handed.AddMonths(months).DayNumber);
    }

    private static (int Months, int Days, bool Highlight) Read(JsonObject? review) =>
        review is null ? throw new Xunit.Sdk.XunitException("見直しの時期が null") : ((int)review["months"]!, (int)review["days"]!, (bool)review["highlight"]!);

    [Fact]
    [Trait("Req", "REQ-333")]
    [Trait("Hazard", "HZ-595")]
    public async Task DOC22_REQ333_the_time_since_the_plan_is_not_known_until_it_is_handed_over_and_is_never_highlighted_without_the_setting()
    {
        var w = await WorldAsync();
        Assert.Null(await ReviewAsync(w));
        var (doc, version) = await FinalPlanAsync(w);
        await PrintOkAsync(w.Clerk, doc, version);
        Assert.Null(await ReviewAsync(w)); // 刷っただけ
        // 紹介状の交付は数えない
        var letter = await LetterAsync(w);
        await PrintAndHandOverAsync(w, letter, await FinalizeDocAsync(w.Doctor, letter));
        Assert.Null(await ReviewAsync(w));

        await HandOverOkAsync(w, w.Clerk, doc, version);
        foreach (var browser in new[] { w.Doctor, w.Nurse, w.Clerk }) Assert.Equal((0, 0, false), Read(await ReviewAsync(w, browser)));
        await SetHandedAtAsync(version, TokyoTime(Iso(Day(w.Today).AddMonths(-20))));
        Assert.False(Read(await ReviewAsync(w)).Highlight); // 設定がなければ、何か月たっても強調しない
    }

    [Fact]
    [Trait("Req", "REQ-333")]
    [Trait("Hazard", "HZ-595")]
    public async Task DOC22_REQ333_with_the_setting_the_highlight_starts_on_the_day_and_the_elapsed_time_follows_the_calendar_and_the_date_in_japan()
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w);
        await PrintAndHandOverAsync(w, doc, version);
        AssertSuccess(await PutSettingAsync(w.Admin, ReviewSetting, 4));
        var today = Day(w.Today);

        async Task Check(DateOnly handed, int hour, int minute)
        {
            await SetHandedAtAsync(version, TokyoTime(Iso(handed), hour, minute));
            var (months, days) = ElapsedOf(handed, today);
            var expected = (months, days, handed.AddMonths(4) <= today);
            var actual = Read(await ReviewAsync(w));
            Assert.True(expected == actual, $"交付 {Iso(handed)} {hour:00}:{minute:00}・今日 {w.Today}：{actual}（{expected} のはず）");
        }

        // 4か月の前日・当日・翌日の前後
        var border = Enumerable.Range(-4, 9).Select(d => today.AddMonths(-4).AddDays(d)).ToArray();
        Assert.Contains(border, d => d.AddMonths(4) <= today);
        Assert.Contains(border, d => d.AddMonths(4) > today);
        foreach (var handed in border) await Check(handed, 12, 0);
        // 日本時間の0〜9時（世界時では前の日）と、日の終わり
        foreach (var (hour, minute) in new[] { (0, 0), (0, 30), (8, 59), (23, 59) })
            foreach (var handed in border.Skip(3).Take(3)) await Check(handed, hour, minute);
        // 月末：過去2年の、29日から31日のすべて（短い月への足し算を含む。10-31 → 2月末のような組は、今日の日付によっては現れない）
        for (var day = today.AddMonths(-24); day < today; day = day.AddDays(1))
            if (day.Day >= 29) await Check(day, 12, 0);
    }

    [Fact]
    [Trait("Req", "REQ-333")]
    [Trait("Hazard", "HZ-595")]
    public async Task DOC22_REQ333_handing_over_again_or_a_corrected_version_does_not_restart_the_time_and_a_cancelled_document_is_not_counted()
    {
        var w = await WorldAsync();
        var today = Day(w.Today);
        var (doc, version) = await FinalPlanAsync(w);
        await PrintAndHandOverAsync(w, doc, version);
        await SetHandedAtAsync(version, TokyoTime(Iso(today.AddDays(-100))));
        var hundred = (ElapsedOf(today.AddDays(-100), today).Months, ElapsedOf(today.AddDays(-100), today).Days, false);
        Assert.Equal(hundred, Read(await ReviewAsync(w)));

        await HandOverOkAsync(w, w.Clerk, doc, version); // 同じ版をもう一度
        Assert.Equal(hundred, Read(await ReviewAsync(w)));
        var v2 = await NextVersionAsync(w, doc, version);
        await PrintAndHandOverAsync(w, doc, v2); // 訂正の版
        Assert.Equal(hundred, Read(await ReviewAsync(w)));

        // 新しい計画を渡すと、その計画から数える。取消すと、前の計画に戻る
        var (next, nextVersion) = await FinalPlanAsync(w, goal: "架空の見直した目標");
        await PrintAndHandOverAsync(w, next, nextVersion);
        Assert.Equal((0, 0, false), Read(await ReviewAsync(w)));
        await CancelDocAsync(w.Doctor, next, nextVersion);
        Assert.Equal(hundred, Read(await ReviewAsync(w)));
        await CancelDocAsync(w.Doctor, doc, v2);
        Assert.Null(await ReviewAsync(w));
    }

    [Fact]
    [Trait("Req", "REQ-333")]
    [Trait("Hazard", "HZ-595")]
    public async Task DOC22_REQ333_an_unreadable_setting_is_told_and_does_not_highlight_and_the_setting_takes_only_1_to_24_months()
    {
        var w = await WorldAsync();
        foreach (var wrong in new object[] { 0, 25, -1, 1.5, "4" })
            Assert.Equal(HttpStatusCode.BadRequest, (await PutSettingAsync(w.Admin, ReviewSetting, wrong)).StatusCode);
        foreach (var browser in new[] { w.Doctor, w.Nurse, w.Clerk, w.Dietitian })
            Assert.Equal(HttpStatusCode.Forbidden, (await PutSettingAsync(browser, ReviewSetting, 4)).StatusCode);
        var (doc, version) = await FinalPlanAsync(w);
        await PrintAndHandOverAsync(w, doc, version);
        await SetHandedAtAsync(version, TokyoTime(Iso(Day(w.Today).AddMonths(-10))));
        AssertSuccess(await PutSettingAsync(w.Admin, ReviewSetting, 4));
        Assert.Equal((10, true), (Read(await ReviewAsync(w)).Months, Read(await ReviewAsync(w)).Highlight));

        await ExecAdminAsync("REVOKE SELECT ON documents.setting FROM zero_app");

        var review = await ReviewAsync(w) ?? throw new Xunit.Sdk.XunitException("設定が読めないだけで、経過まで返さなくなった");
        Assert.False((bool)review["highlight"]!);
        Assert.True((bool?)review["settingUnreadable"]);
        Assert.Equal(10, (int)review["months"]!);
    }
}
