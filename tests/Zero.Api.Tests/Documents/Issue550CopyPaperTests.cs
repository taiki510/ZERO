using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 写しの窓が見せる紙（版の読みの copyPaper。#550、リスクA）の受入試験。実装より先に qa が書いた。
/// 設計は #550 のコメント「【画面の設計】写しの窓の追補」の5・7と「【相談への答え】architect：写しの窓の copyPaper の形」の1・2・4節。
/// 画面は、窓で見せた copyPaper と届いた写しの紙がちょうど同じときだけ刷る。ここでは、間に何も変わらなければサーバーの2つの口が同じ紙を返すこと、止まる版でも紙の中身を返すこと、医師の版の読みのほかには出さないことを見る。
/// 別の医療機関・別の文書の版の 404 と、読み1回に閲覧の記録1件は、この口を含む DOC-26（分離）と DOC-33（監査）の試験が見る。
/// </summary>
[Trait("Issue", "550")]
public sealed class Issue550CopyPaperTests : Issue550PrintBase
{
    private static JsonNode CopyPaperOf(JsonNode read) => read["copyPaper"] ?? throw new Xunit.Sdk.XunitException("版の読みの応答の一番上に copyPaper がない");

    /// <summary>紙の補助関数（PagesOf・StatesOf など）に渡せるように、印刷の応答と同じ入れ物に入れる。</summary>
    private static JsonObject AsPrinted(JsonNode copyPaper) => new JsonObject { ["paper"] = copyPaper.DeepClone() };

    /// <summary>写しの印刷の紙から、刷るたびに変わる2つ（文書の番号・出力日時）を null にしたもの。</summary>
    private static JsonNode Unissued(JsonNode printed)
    {
        var paper = printed["paper"]!.DeepClone();
        foreach (var page in paper["pages"]!.AsArray())
            foreach (var name in new[] { "referenceText", "issuedText" })
            {
                Assert.False(string.IsNullOrEmpty((string?)page![name]), $"場面の誤り：写しの紙に {name} がない");
                page[name] = null;
            }

        return paper;
    }

    /// <summary>
    /// 窓を開いてから写しを刷る：版の読みは文書・患者・版の ID と copyPaper を返し、その紙は、続けて刷った写しと、文書の番号・出力日時のほか、ちょうど同じ。戻り値は copyPaper（印刷の応答と同じ入れ物）。
    /// </summary>
    private static async Task<JsonNode> SameAsPrintedAsync(World w, Doc doc, string version, params string[] unlinked)
    {
        var read = await GetVersionAsync(w.Doctor, doc, version);
        Assert.Equal((doc.Id, doc.PatientId, version), ((string?)read["documentId"], (string?)read["patientId"], (string?)VersionIn(read, version)["versionId"]));
        var paper = CopyPaperOf(read);
        foreach (var page in paper["pages"]!.AsArray().Select(p => p!.AsObject()))
        {
            Assert.True(page.ContainsKey("referenceText") && page["referenceText"] is null && page.ContainsKey("issuedText") && page["issuedText"] is null, "刷っていない紙に、文書の番号か出力日時がある（項目がないのも誤り）");
            Assert.StartsWith("写し　", (string?)page["copyText"], StringComparison.Ordinal);
            // 行に項目を足すと、前に刷った写しの送り直しが、中身は同じなのに 409 になる（要約値は紙の全項目から作る）
            Assert.All(page["lines"]!.AsArray(), l => Assert.Equal(["isState", "label", "text"], l!.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal)));
        }

        var printed = Unissued(await CopyPrintOkAsync(w.Doctor, doc, version, unlinked: unlinked.Length == 0 ? null : unlinked));
        Assert.True(JsonNode.DeepEquals(printed, paper), $"版の読みの紙が、写しの紙と違う\n刷った紙：{printed.ToJsonString(Plain)}\n読みの紙：{paper.ToJsonString(Plain)}");
        return AsPrinted(paper);
    }

    // ---------- 「※」の種類ごと ----------

    [Theory]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-588")]
    [Trait("Hazard", "HZ-589")]
    [InlineData("予診の訂正", "※出所が訂正された")]
    [InlineData("予診の取消", "※出所が取消された")]
    [InlineData("検査結果の訂正", "※出所が訂正された")]
    [InlineData("結び付けの取消", "※別の患者の値だった")]
    [InlineData("病名の訂正", "※出所が訂正された")]
    [InlineData("病名の取消", "※出所が取消された")]
    [InlineData("処方の訂正", "※出所が訂正された")]
    [InlineData("処方の取消", "※出所が取消された")]
    public async Task DOC19_the_paper_of_the_version_read_is_the_paper_of_a_copy_before_and_after_a_source_changes(string change, string stateText)
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var isPlan = change[0] is '予' or '検' or '結';
        var doc = isPlan ? await PlanAsync(w) : await LetterAsync(w);
        // 変わらない出所も1つ入れる（状態が、変わった欄にだけ付くこと）
        if (isPlan) doc.Source("hba1c", s.Hba1c).Source("weight", s.Weight);
        else doc.List(change[0] == '病' ? "diseases" : "drugs", change[0] == '病' ? s.Disease : s.Rx).List("labs", s.Hba1c);
        doc = await SaveDocAsync(w.Doctor, doc);
        var version = await FinalizeDocAsync(w.Doctor, doc);
        Assert.Empty(StatesOf(await SameAsPrintedAsync(w, doc, version)));

        await ChangeAsync(w, s, change);

        // 前に読んだ紙を返し続けない：今の状態で組み立てた紙
        Assert.Equal([stateText], StatesOf(await SameAsPrintedAsync(w, doc, version, change == "結び付けの取消" ? [await SourceRowAsync(version, s.Hba1c.Id)] : [])));
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-588")]
    public async Task DOC19_HZ588_the_paper_of_the_version_read_says_that_a_disease_was_updated_and_not_corrected()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var letter = await SaveDocAsync(w.Doctor, (await LetterAsync(w)).List("diseases", s.Disease));
        var version = await FinalizeDocAsync(w.Doctor, letter);
        await ChangeDiseaseAsync(w, w.E1, w.P1, s.DiseaseId, s.Disease.Id, "outcome", DiseaseOf("架空の病名甲", outcome: "cured", on: w.Today));

        Assert.Equal(["※新しい版に変わった"], StatesOf(await SameAsPrintedAsync(w, letter, version)));
    }

    [Fact]
    [Trait("Req", "REQ-602")]
    [Trait("Hazard", "HZ-540")]
    public async Task DOC19_HZ540_the_paper_of_the_version_read_shows_a_blocked_correction_without_its_value()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (doc, version) = await LabPlanAsync(w, ("hba1c", s.Hba1c), ("weight", s.Weight));
        await BlockedCorrectionAsync(w, s.Accession, "9.90");

        var paper = await SameAsPrintedAsync(w, doc, version);

        Assert.Equal(["※取り込めていない訂正あり"], StatesOf(paper));
        Assert.DoesNotContain("9.90", BodyOf(paper), StringComparison.Ordinal);
    }

    /// <summary>確かめ終えた知らせの分も紙に載る。画面が、確かめた履歴から紙の印を作らなくてよいことの元。</summary>
    [Theory]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-584")]
    [InlineData("取消", "※写した元が取消された")]
    [InlineData("訂正", "※写した元が訂正された")]
    public async Task DOC19_HZ584_the_paper_of_the_version_read_shows_a_change_of_the_plan_copied_from_even_after_it_was_acknowledged(string change, string stateText)
    {
        var w = await WorldAsync();
        var (sourceDoc, source) = await FinalPlanAsync(w, goal: "架空の前回の目標");
        var (doc, version) = await CopiedPlanAsync(w, source);
        Assert.Empty(StatesOf(await SameAsPrintedAsync(w, doc, version)));
        if (change == "取消") await CancelDocAsync(w.Doctor, sourceDoc, source);
        else await NextVersionAsync(w, sourceDoc, source, d => d.Text("goal", "架空の直した目標"));
        Assert.Equal([stateText], StatesOf(await SameAsPrintedAsync(w, doc, version)));

        await ReadAsync(await AcknowledgeRawAsync(w.Doctor, doc, version, NoticesOf(await RowAsync(w.Doctor, doc, version))));

        Assert.Equal([stateText], StatesOf(await SameAsPrintedAsync(w, doc, version)));
    }

    // ---------- 版の状態・登録の変化・2枚以上 ----------

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-590")]
    [Trait("Hazard", "HZ-596")]
    public async Task DOC19_HZ590_HZ596_every_page_of_an_old_a_latest_and_a_cancelled_version_is_the_same_as_the_copy_also_after_the_name_changed()
    {
        var w = await WorldAsync();
        // 2枚以上になる紹介状
        var template = await CreateTemplateOkAsync(w.Admin, "referral", "架空の長い紹介状", F("identity", "patient_identity", "患者"), F("t1", "text", "経過", "general"), F("t2", "text", "所見", "general"));
        var doc = await NewDocAsync(w.Doctor, w.E1, w.P1, template);
        doc = await SaveDocAsync(w.Doctor, doc.Text("t1", new string('経', 28 * ValueWidth)).Text("t2", new string('所', 28 * ValueWidth)));
        var v1 = await FinalizeDocAsync(w.Doctor, doc);

        async Task Check(string version, string copyText, bool correction, string? registration)
        {
            var pages = PagesOf(await SameAsPrintedAsync(w, doc, version));
            Assert.True(pages.Length >= 2, "場面の誤り：2枚にならない");
            foreach (var page in pages)
            {
                Assert.StartsWith(copyText, (string)page["copyText"]!, StringComparison.Ordinal);
                Assert.Equal(correction, page["correctionText"] is not null);
                Assert.Equal(registration, (string?)page["registrationChangeText"]);
            }
        }

        await Check(v1, "写し　最新", false, null);
        var v2 = await NextVersionAsync(w, doc, v1);
        await Check(v1, "写し　訂正済み（第2版に置き換え）", false, null);
        await Check(v2, "写し　最新", true, null);

        const string changed = "※確定の後に、氏名の登録が変わった";
        await ChangePatientAsync(w, "架空　花太郎");
        await Check(v1, "写し　訂正済み（第2版に置き換え）", false, changed);
        await Check(v2, "写し　最新", true, changed);
        Assert.DoesNotContain("花太郎", (await GetVersionAsync(w.Doctor, doc, v2))["copyPaper"]!.ToJsonString(Plain), StringComparison.Ordinal);

        await CorrectAsync(w.Doctor, doc, v2); // 訂正中（下書きがある）でも、確定した版の紙は変わらない
        await Check(v2, "写し　最新", true, changed);

        var (other, only) = await FinalPlanAsync(w);
        await CancelDocAsync(w.Doctor, other, only);
        Assert.All(PagesOf(await SameAsPrintedAsync(w, other, only)), p => Assert.StartsWith("写し　取消（", (string)p["copyText"]!, StringComparison.Ordinal));
    }

    // ---------- 刷れない版でも、紙の中身は返す。止めるのは印刷の口 ----------

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-585")]
    [Trait("Hazard", "HZ-589")]
    public async Task DOC19_a_version_with_an_unreviewed_result_still_returns_the_paper_while_the_copy_stays_stopped()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (doc, version) = await LabPlanAsync(w, ("hba1c", s.Hba1c), ("weight", s.Weight));
        await RelinkUnreviewedAsync(w, s.Report);

        var read = await GetVersionAsync(w.Doctor, doc, version);

        Assert.Contains(Objects(read), o => (string?)o["sourceId"] == s.Hba1c.Id && (bool?)o["linkReviewMissing"] == true); // 刷れないことは、欄の出所で分かる
        Assert.Contains("7.45 %", BodyOf(AsPrinted(CopyPaperOf(read))), StringComparison.Ordinal);
        await StoppedAsync(w, Unreviewed, () => CopyPrintRawAsync(w.Doctor, doc, version));

        await ReviewCurrentOkAsync(w.DoctorB, s.Report, w.P1); // 確認すれば、見せた紙と同じ紙が刷れる
        Assert.True(JsonNode.DeepEquals(CopyPaperOf(read), CopyPaperOf(await GetVersionAsync(w.Doctor, doc, version))), "確認の前後で、紙の中身が違う");
        await SameAsPrintedAsync(w, doc, version);
    }

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-589")]
    public async Task DOC19_a_version_whose_sources_cannot_be_read_still_returns_the_paper_while_the_copy_stays_stopped()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (doc, version) = await LabPlanAsync(w, ("hba1c", s.Hba1c));
        await BreakLabReadsAsync();

        var read = await GetVersionAsync(w.Doctor, doc, version);

        Assert.Equal("unknown", StateIn(read, s.Hba1c.Id)); // 刷れないことは、欄の出所で分かる
        Assert.Contains("7.45 %", BodyOf(AsPrinted(CopyPaperOf(read))), StringComparison.Ordinal);
        await StoppedAsync(w, Unreadable, () => CopyPrintRawAsync(w.Doctor, doc, version));

        await RestoreLabReadsAsync();
        Assert.Empty(StatesOf(await SameAsPrintedAsync(w, doc, version)));
    }

    // ---------- 誰に・どの口で返すか、何を残すか ----------

    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Req", "REQ-801")]
    [Trait("Hazard", "HZ-600")]
    public async Task DOC32_REQ701_only_the_version_read_of_a_physician_returns_the_paper_and_reading_it_is_not_a_print()
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w, goal: "目印写しの目標");
        await CopyPrintOkAsync(w.Doctor, doc, version);
        var digest = (string)Assert.Single(await PrintRowsAsync(version))["composed_sha256"]!;
        var (rows, audits) = (await DocumentsFingerprintAsync(w.Tenant, OutputTables), await OutputAuditsAsync(w));

        foreach (var browser in new[] { w.Doctor, w.DoctorB })
        {
            using var response = await browser.GetAsync(At(doc, $"/versions/{version}"));
            var raw = Regex.Unescape(await response.Content.ReadAsStringAsync(Ct));
            Assert.True(response.StatusCode == HttpStatusCode.OK, raw);
            foreach (var word in new[] { "\"copyPaper\"", "目印写しの目標" }) Assert.Contains(word, raw, StringComparison.Ordinal);
            // 紙の要約値は、患者の値から作るので出さない（9.2）。DB の値は \x に続く16進
            var bytes = Convert.FromHexString(digest[^64..]);
            foreach (var hidden in new[] { "sha256", digest[^64..], Convert.ToBase64String(bytes) }) Assert.DoesNotContain(hidden, raw, StringComparison.OrdinalIgnoreCase);
        }

        foreach (var url in new[] { At(doc), At(doc, "/versions"), $"{Api}/{w.P1}/documents" })
        {
            using var response = await w.Doctor.GetAsync(url);
            var raw = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, raw);
            Assert.False(raw.Contains("copyPaper", StringComparison.OrdinalIgnoreCase), $"医師の {url} に写しの紙がある");
        }

        foreach (var (role, browser) in new[] { ("看護師", w.Nurse), ("医事職員", w.Clerk), ("管理栄養士", w.Dietitian), ("管理者", w.Admin) })
        {
            using var response = await browser.GetAsync(At(doc, $"/versions/{version}"));
            var raw = Regex.Unescape(await response.Content.ReadAsStringAsync(Ct));
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{role}：{(int)response.StatusCode}");
            foreach (var hidden in new[] { "copyPaper", "\"pages\"", "目印" }) Assert.False(raw.Contains(hidden, StringComparison.OrdinalIgnoreCase), $"{role} の応答に {hidden} がある");
        }

        Assert.Equal((rows, audits), (await DocumentsFingerprintAsync(w.Tenant, OutputTables), await OutputAuditsAsync(w)));
    }

    /// <summary>刷る前に読んだ紙は、間に変わったことが何でも、刷った紙との違いに現れる（画面が「印が変わった」と気づける元）。</summary>
    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-588")]
    [Trait("Hazard", "HZ-590")]
    public async Task DOC19_HZ588_HZ590_a_paper_read_before_a_change_differs_from_the_copy_printed_after_it_even_when_the_same_request_is_sent_again()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (doc, version) = await LabPlanAsync(w, ("hba1c", s.Hba1c), ("weight", s.Weight));
        var seen = CopyPaperOf(await GetVersionAsync(w.Doctor, doc, version));

        await ChangeAsync(w, s, "予診の訂正");
        var request = Guid.NewGuid();
        var first = await CopyPrintOkAsync(w.Doctor, doc, version, requestId: request);
        var again = await CopyPrintRawAsync(w.Doctor, doc, version, requestId: request);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        foreach (var printed in new[] { first, await PrintedAsync(again) }) Assert.False(JsonNode.DeepEquals(seen, Unissued(printed)), "印が付いたのに、前に読んだ紙と同じ");

        seen = CopyPaperOf(await GetVersionAsync(w.Doctor, doc, version));
        Assert.True(JsonNode.DeepEquals(seen, Unissued(first)), "読み直した紙が、刷った紙と違う");
        await ChangePatientAsync(w, birthDate: "1980-04-20");
        Assert.False(JsonNode.DeepEquals(seen, Unissued(await CopyPrintOkAsync(w.Doctor, doc, version))), "登録が変わったのに、前に読んだ紙と同じ");
    }
}
