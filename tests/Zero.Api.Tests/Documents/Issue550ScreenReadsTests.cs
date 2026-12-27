using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 文書を書く画面（#550 の E2a）のために読みの応答へ足す3つの項目（docs/specs/documents.md 26.2。13.1 の DOC-22・32・36 に足す分）の受入試験。実装より先に qa が書いた。
/// 件数の口と一覧の counts の draftsByEncounter、件数の口の carePlanReview、検査結果の差し込みの source の reportId。どれも医師にだけ返す。
/// </summary>
[Trait("Issue", "550")]
[Trait("Status", "Pending")]
public sealed class Issue550ScreenReadsTests : Issue550PrintBase
{
    private const string DraftsName = "draftsByEncounter";
    private const string ReportName = "reportId";

    private static async Task<JsonObject> CountsBodyAsync(Browser browser, string patientId) =>
        (await ReadAsync(await browser.GetAsync($"{Api}/{patientId}/document-counts"))).AsObject();

    /// <summary>受付ごとの下書きの数。件数の口と一覧の counts で同じこと、0件の受付の行がないことも確かめる。</summary>
    private static async Task<Dictionary<string, int>> DraftsAsync(World w, string? patientId = null, Browser? browser = null)
    {
        static Dictionary<string, int> Of(JsonNode body, string place)
        {
            var rows = body["counts"]![DraftsName] as JsonArray ?? throw new Xunit.Sdk.XunitException($"{place}の counts に {DraftsName} の並びがない");
            return rows.ToDictionary(r => (string)r!["encounterId"]!, r => (int)r!["drafts"]!);
        }

        var patient = patientId ?? w.P1;
        var only = Of(await CountsBodyAsync(browser ?? w.Doctor, patient), "件数の口");
        var list = Of(await PatientDocsAsync(browser ?? w.Doctor, patient), "一覧");
        Assert.Equal(list.OrderBy(x => x.Key, StringComparer.Ordinal), only.OrderBy(x => x.Key, StringComparer.Ordinal));
        Assert.DoesNotContain(only.Values, n => n <= 0);
        return only;
    }

    private static async Task<int> InProgressAsync(World w) => (int)(await CountsBodyAsync(w.Doctor, w.P1))["counts"]!["inProgress"]!;

    /// <summary>件数の口の見直しの時期。一覧の同じ項目と、同じ値であることも確かめる。</summary>
    private static async Task<JsonObject?> ReviewAsync(World w)
    {
        var body = await CountsBodyAsync(w.Doctor, w.P1);
        Assert.True(body.ContainsKey(ReviewName), $"件数の口に {ReviewName} がない（記録がないときも null で返す）");
        var list = await PatientDocsAsync(w.Doctor, w.P1);
        Assert.True(JsonNode.DeepEquals(list[ReviewName], body[ReviewName]), $"一覧 {list[ReviewName]?.ToJsonString(Plain)} と件数の口 {body[ReviewName]?.ToJsonString(Plain)} が違う");
        return body[ReviewName]?.AsObject();
    }

    // ---------- DOC-36：受付ごとの下書き ----------

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-599")]
    public async Task DOC36_HZ599_the_live_drafts_are_counted_by_encounter_including_a_correction_of_an_undelivered_version_and_drafts_by_a_colleague()
    {
        var w = await WorldAsync();
        Assert.Empty(await DraftsAsync(w));

        // 第1版の下書き。同僚の医師が読んでも同じ
        var doc = await PlanAsync(w);
        Assert.Equal(new() { [w.E1] = 1 }, await DraftsAsync(w));
        Assert.Equal(new() { [w.E1] = 1 }, await DraftsAsync(w, browser: w.DoctorB));

        // 同僚の書いた紹介状も数える。破棄すると戻る
        var letter = await NewDocAsync(w.DoctorB, w.E1, w.P1, w.Referral);
        Assert.Equal(new() { [w.E1] = 2 }, await DraftsAsync(w));
        await DiscardDocAsync(w.DoctorB, letter);
        Assert.Equal(new() { [w.E1] = 1 }, await DraftsAsync(w));

        // 確定で消え、未交付の版の訂正中は、inProgress が0でもこちらは1
        var v1 = await FinalizeDocAsync(w.Doctor, doc);
        Assert.Empty(await DraftsAsync(w));
        var correction = await CorrectAsync(w.Doctor, doc, v1);
        Assert.Equal((0, 1), (await InProgressAsync(w), (await DraftsAsync(w))[w.E1]));
        await DiscardDocAsync(w.Doctor, correction);
        Assert.Empty(await DraftsAsync(w));

        // 渡した版の訂正中
        await PrintAndHandOverAsync(w, doc, v1);
        correction = await CorrectAsync(w.Doctor, doc, v1);
        Assert.Equal((1, 1), (await InProgressAsync(w), (await DraftsAsync(w))[w.E1]));
        await DiscardDocAsync(w.Doctor, correction);
        Assert.Empty(await DraftsAsync(w));
    }

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-006")]
    [Trait("Hazard", "HZ-599")]
    public async Task DOC36_HZ006_the_drafts_of_an_earlier_encounter_stay_apart_from_todays_and_the_patient_with_the_same_reading_is_not_counted()
    {
        var w = await WorldAsync();
        await PlanAsync(w);
        await ShiftServiceDateAsync(w.E1, -1);
        var today = await SecondEncounterAsync(w.Q, w.P1);
        Assert.Equal(new() { [w.E1] = 1 }, await DraftsAsync(w)); // 前の受付にだけある

        await LetterAsync(w, today);
        await PlanAsync(w, encounterId: today);
        Assert.Equal(new() { [w.E1] = 1, [today] = 2 }, await DraftsAsync(w));

        // 同じ読みの別の患者には、その患者の下書きだけ
        Assert.Empty(await DraftsAsync(w, w.P2));
        await PlanAsync(w, encounterId: w.E2, patientId: w.P2);
        Assert.Equal(new() { [w.E2] = 1 }, await DraftsAsync(w, w.P2));
        Assert.Equal(new() { [w.E1] = 1, [today] = 2 }, await DraftsAsync(w));
    }

    // ---------- DOC-22：見直しの時期 ----------

    [Fact]
    [Trait("Req", "REQ-333")]
    [Trait("Hazard", "HZ-595")]
    public async Task DOC22_REQ333_the_counts_answer_carries_the_same_care_plan_review_as_the_list_through_handover_setting_correction_unreadable_setting_and_cancellation()
    {
        var w = await WorldAsync();
        Assert.Null(await ReviewAsync(w));
        var (doc, version) = await FinalPlanAsync(w);
        await PrintOkAsync(w.Clerk, doc, version);
        Assert.Null(await ReviewAsync(w)); // 刷っただけ

        await HandOverOkAsync(w, w.Clerk, doc, version);
        var handed = DateOnly.ParseExact(w.Today, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddMonths(-10).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        await SetHandedAtAsync(version, TokyoTime(handed));
        var review = (await ReviewAsync(w))!;
        Assert.Equal((handed, 10, false), ((string)review["handedOverOn"]!, (int)review["months"]!, (bool)review["highlight"]!));

        AssertSuccess(await PutSettingAsync(w.Admin, ReviewSetting, 4));
        review = (await ReviewAsync(w))!;
        Assert.Equal((true, 4), ((bool)review["highlight"]!, (int)review["highlightAfterMonths"]!));

        // 訂正した版を今日渡しても、経過は戻らない
        var v2 = await NextVersionAsync(w, doc, version);
        await PrintAndHandOverAsync(w, doc, v2);
        Assert.Equal(handed, (string)(await ReviewAsync(w))!["handedOverOn"]!);

        await ExecAdminAsync("REVOKE SELECT ON documents.setting FROM zero_app");
        review = (await ReviewAsync(w))!;
        Assert.Equal((true, false, 10), ((bool?)review["settingUnreadable"], (bool)review["highlight"]!, (int)review["months"]!));
        await ExecAdminAsync("GRANT SELECT ON documents.setting TO zero_app");

        await CancelDocAsync(w.Doctor, doc, v2);
        Assert.Null(await ReviewAsync(w));
    }

    // ---------- 検査結果の差し込みの報告 ----------

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-585")]
    public async Task DOC03_HZ585_an_inserted_lab_result_tells_the_physician_its_report_in_the_draft_and_the_version_and_a_preinterview_value_does_not()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var doc = await SaveDocAsync(w.Doctor, (await PlanAsync(w)).Source("hba1c", s.Hba1c).Source("weight", s.Weight));

        static JsonObject SourceIn(JsonNode json, string field) => FieldIn(json, field)["source"]?.AsObject() ?? throw new Xunit.Sdk.XunitException($"{field} に source がない");
        void Check(JsonNode json, string place)
        {
            Assert.True(SourceIn(json, "hba1c").ContainsKey(ReportName), $"{place}の検査結果の source に {ReportName} がない");
            Assert.Equal(s.Report, (string?)SourceIn(json, "hba1c")[ReportName]);
            Assert.False(SourceIn(json, "weight").ContainsKey(ReportName), $"{place}の予診の値に {ReportName} がある");
        }

        Check(await GetDocAsync(w.Doctor, doc), "下書き");
        var version = await FinalizeDocAsync(w.Doctor, doc);
        Check(await GetVersionAsync(w.Doctor, doc, version), "版");
    }

    // ---------- DOC-32：医師にだけ ----------

    /// <summary>医師でない職員の生の本文に、足した項目が現れない。同じ場面を医師が読むと現れることも確かめる。</summary>
    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-600")]
    public async Task DOC32_REQ701_HZ600_the_items_added_for_the_physicians_screen_are_absent_from_the_raw_answers_to_the_nurse_and_the_clerk()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (doc, version) = await LabPlanAsync(w, ("hba1c", s.Hba1c));
        await PrintAndHandOverAsync(w, doc, version);
        await CorrectAsync(w.Doctor, doc, version);

        static async Task<string> RawAsync(Browser browser, string url)
        {
            var response = await browser.GetAsync(url);
            var raw = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}：{(int)response.StatusCode}");
            return raw;
        }

        var counts = $"{Api}/{w.P1}/document-counts";
        var list = $"{Api}/{w.P1}/documents";
        // 一覧の carePlanReview は、どの職種にも返す（7.1）。件数の口では医師だけ
        (string Url, string[] Words)[] places =
        [
            (counts, [ReviewName, DraftsName, "handedOverOn"]),
            (list, [DraftsName]),
            (At(doc), [ReportName, s.Report]),
        ];
        foreach (var (url, words) in places)
        {
            var physician = await RawAsync(w.Doctor, url);
            foreach (var word in words) Assert.True(physician.Contains(word, StringComparison.OrdinalIgnoreCase), $"医師の {url} に {word} がない");
            foreach (var (role, browser) in new[] { ("看護師", w.Nurse), ("医事職員", w.Clerk) })
            {
                var raw = await RawAsync(browser, url);
                foreach (var word in words) Assert.False(raw.Contains(word, StringComparison.OrdinalIgnoreCase), $"{role} の {url} に {word} が現れた");
            }
        }

        // 一覧と版の一覧にも、報告の ID は出ない
        foreach (var browser in new[] { w.Nurse, w.Clerk })
            foreach (var url in new[] { list, At(doc, "/versions") }) Assert.DoesNotContain(s.Report, await RawAsync(browser, url), StringComparison.OrdinalIgnoreCase);
        foreach (var browser in new[] { w.Dietitian, w.Admin }) Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync(counts)).StatusCode);
    }

    /// <summary>受付のない患者の件数は、理由がなければ、足した項目を含めて何も返さない。別の医療機関の医師には患者がない。</summary>
    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-600")]
    public async Task DOC33_REQ701_the_counts_with_the_added_items_need_a_reason_without_a_visit_today_and_are_hidden_from_another_clinic()
    {
        var w = await WorldAsync();
        var other = await WorldAsync("kakuu-02", "架空第二クリニック", 1);
        await PlanAsync(w);
        await EnableAccessReasonRequiredAsync(w.Q.S.Tenant);
        await ShiftServiceDateAsync(w.E1, -1);

        var refused = await w.Doctor.GetAsync($"{Api}/{w.P1}/document-counts");
        var raw = await refused.Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        foreach (var word in new[] { DraftsName, ReviewName, w.E1 }) Assert.DoesNotContain(word, raw, StringComparison.OrdinalIgnoreCase);
        var told = await ReadAsync(await w.Doctor.GetAsync($"{Api}/{w.P1}/document-counts?accessReason=result_followup"));
        Assert.True(told["counts"]![DraftsName] is JsonArray, $"理由を付けた件数の口の counts に {DraftsName} の並びがない");
        Assert.Equal((w.E1, 1), ((string)told["counts"]![DraftsName]![0]!["encounterId"]!, (int)told["counts"]![DraftsName]![0]!["drafts"]!)); // 理由があれば、前の受付の下書きが分かる

        var outside = await other.Doctor.GetAsync($"{Api}/{w.P1}/document-counts");
        Assert.Equal(HttpStatusCode.NotFound, outside.StatusCode);
        Assert.DoesNotContain(w.E1, await outside.Content.ReadAsStringAsync(Ct), StringComparison.OrdinalIgnoreCase);
    }
}
