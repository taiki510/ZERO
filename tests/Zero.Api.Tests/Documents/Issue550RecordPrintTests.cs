using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 記録の版の印刷の口・紙・引用の状態（#550 の D。docs/specs/documents.md 7.4.1〜7.4.3、13.1 の DOC-28）の受入試験。実装より先に qa が書いた。
/// 取消の疑いの後の未確認（23.2 の R1・R3〜R7・R10・R14〜R16・R18）は <see cref="Issue550RecordPrintSuspicionTests"/>、職種・患者の照合・監査は <see cref="Issue550RecordPrintRoleAuditTests"/>。
/// </summary>
[Trait("Issue", "550")]
[Trait("Status", "Pending")]
public sealed class Issue550RecordPrintTests : Issue550RecordPrintBase
{
    private const string Soap = "診察の記録";
    private const string Addendum = "追記";
    private const string Guidance = "栄養指導の記録";
    private const string ReasonLine = "訂正の理由あり（この紙には入っていません）";

    public static TheoryData<string> Kinds => [Soap, Addendum, Guidance];

    private static string TitleOf(string kind) => kind switch
    {
        Soap => "診察の記録（医師）", Addendum => "診察の記録の追記（医師）", Guidance => "栄養指導の記録（管理栄養士）", _ => throw new ArgumentException(kind),
    };

    /// <summary>その種類の記録の第1版。s は S 欄の文。</summary>
    private async Task<Rv> FirstAsync(World w, string kind, string s) => kind switch
    {
        Soap => await WrittenAsync(w.Doctor, w.P1, w.E1, s),
        Addendum => await AddendumAsync(w.Doctor, await WrittenAsync(w.Doctor, w.P1, w.E1, "架空の元の訴え"), s),
        _ => await NutritionAsync(w, s: s),
    };

    private async Task<Rv> NextAsync(World w, string kind, Rv from, string reason) => kind switch
    {
        Soap => await CorrectedAsync(w.Doctor, from, reason: reason), Addendum => await CorrectedAddendumAsync(w.Doctor, from, reason), _ => await CorrectedNutritionAsync(w, from, reason),
    };

    /// <summary>日付（区切りは問わない）。</summary>
    private static string DatePattern(string day)
    {
        var d = DateOnly.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        return string.Create(CultureInfo.InvariantCulture, $@"{d.Year}\D+0?{d.Month}\D+0?{d.Day}(\D|$)");
    }

    private static int LineOf(PaperLine[] lines, string text)
    {
        var at = Array.FindIndex(lines, l => l.Text.Contains(text, StringComparison.Ordinal) || l.Label.Contains(text, StringComparison.Ordinal));
        Assert.True(at >= 0, $"紙に「{text}」の段がない");
        return at;
    }

    // ---------- 紙 ----------

    [Theory]
    [MemberData(nameof(Kinds))]
    [Trait("Req", "REQ-324")]
    [Trait("Hazard", "HZ-519")]
    public async Task DOC28_HZ519_every_page_of_a_three_page_record_has_the_kind_with_the_profession_the_patient_the_version_the_state_the_number_the_time_and_the_page(string kind)
    {
        var w = await WorldAsync();
        var texts = Enumerable.Range(1, 90).Select(i => string.Create(CultureInfo.InvariantCulture, $"架空の行その{i:000}")).ToArray();
        var version = await FirstAsync(w, kind, string.Join('\n', texts));

        var printed = await RecordPrintOkAsync(w.Doctor, version, "disclosure_request");

        Assert.False(printed.AsObject().ContainsKey("printNumber"));
        var pages = PagesOf(printed);
        Assert.Equal(3, pages.Length);
        Assert.Equal(3, (int)printed["paper"]!["pageCount"]!);
        Assert.True((int)printed["paper"]!["layoutVersion"]! >= 1);
        for (var i = 0; i < pages.Length; i++)
        {
            var page = pages[i];
            Assert.Equal(TitleOf(kind), (string)page["title"]!);
            Assert.Equal("第1版", (string)page["versionText"]!);
            Assert.Equal("写し　最新", (string)page["copyText"]!);
            Assert.Contains("架空　太郎", string.Concat(page["patientNameLines"]!.AsArray().Select(l => (string)l!)), StringComparison.Ordinal);
            Assert.Matches(@"1980\D+0?4\D+0?2(\D|$)", (string)page["birthDateText"]!);
            Assert.Matches($@"^患者番号\D*0*{w.Q.C.N1.TrimStart('0')}$", (string)page["referenceText"]!);
            Assert.Matches(@"\d{4}\D\d{1,2}\D\d{1,2}\D+\d{1,2}:\d{2}", (string)page["issuedText"]!);
            Assert.Equal($"3枚中{i + 1}枚目", (string)page["pageText"]!);
            foreach (var absent in new[] { "registrationChangeText", "correctionText" }) Assert.True(page.ContainsKey(absent) && page[absent] is null, $"{i + 1}枚目の {absent} が null でない");
            Assert.InRange(page["lines"]!.AsArray().Count, 1, PageLines);
        }

        // 1行も欠けず、書いた順に並び、値の列からはみ出さない
        var lines = LinesOf(printed);
        Assert.Equal(texts, lines.Where(l => l.Text.Contains("架空の行その", StringComparison.Ordinal)).Select(l => l.Text));
        Assert.All(lines, l => Assert.True(!l.IsState && WidthOf(l.Text) <= ValueWidth + 0.001 && WidthOf(l.Label) <= LabelWidth + 0.001, $"段の幅か状態の印が違う：{l.Label}／{l.Text}"));

        var row = Assert.Single(await RecordPrintRowsAsync(version.VersionId));
        Assert.Equal((version.RecordId, w.P1, "disclosure_request", 3, w.DoctorId), ((string)row["record_id"]!, (string)row["patient_id"]!, (string)row["purpose"]!, (int)row["page_count"]!, (string)row["printed_by"]!));
        Assert.Equal((string)printed["printId"]!, (string)row["id"]!);
        Assert.Equal((int)printed["paper"]!["layoutVersion"]!, (int)row["layout_version"]!);
    }

    /// <summary>
    /// 最新・訂正済み・取消・取消した記録の古い版が刷れて、状態が全ページの頭に出る。訂正・取消の理由の文は、3種類の記録・3つの目的のどれでも、201 の生の本文に出ない（理由があることだけが出る）。
    /// </summary>
    [Theory]
    [MemberData(nameof(Kinds))]
    [Trait("Req", "REQ-324")]
    [Trait("Hazard", "HZ-596")]
    public async Task DOC28_a_latest_a_replaced_a_voided_and_an_old_version_of_a_voided_record_say_their_state_and_never_the_text_of_a_reason(string kind)
    {
        var w = await WorldAsync();
        var v1 = await FirstAsync(w, kind, string.Join('\n', Enumerable.Repeat("架空の行", 45)));
        var v2 = await NextAsync(w, kind, v1, "目印訂正理由甲");
        var v3 = await NextAsync(w, kind, v2, "目印訂正理由乙");

        async Task Check(Rv version, string number, string state)
        {
            foreach (var purpose in new[] { "disclosure_request", "referral", "other" })
            {
                using var response = await RecordPrintRawAsync(w.Doctor, version, purpose);
                var raw = await response.Content.ReadAsStringAsync(Ct);
                Assert.True(response.StatusCode == HttpStatusCode.Created, $"{kind} の{number}（{purpose}）：{(int)response.StatusCode}：{raw}");
                foreach (var mark in new[] { "目印訂正理由", "目印取消理由" }) Assert.False(Regex.Unescape(raw).Contains(mark, StringComparison.Ordinal), $"{kind} の{number}（{purpose}）に理由の文が出た");
                var json = JsonNode.Parse(raw)!;
                Assert.All(PagesOf(json), p => Assert.Equal((TitleOf(kind), number, state), ((string)p["title"]!, (string)p["versionText"]!, (string)p["copyText"]!)));
                Assert.All(PagesOf(json), p => Assert.Null(p["correctionText"]));
                Assert.Equal(number == "第1版" ? 0 : 1, LinesOf(json).Count(l => (l.Label + l.Text).Contains(ReasonLine, StringComparison.Ordinal)));
            }
        }

        await Check(v1, "第1版", "写し　訂正済み（第3版に置き換え）");
        await Check(v2, "第2版", "写し　訂正済み（第3版に置き換え）");
        await Check(v3, "第3版", "写し　最新");
        await VoidWithReasonAsync(w, v3, "目印取消理由");
        await Check(v3, "第3版", $"写し　取消（{SlashDate(w.Today)}）");
        await Check(v1, "第1版", $"写し　取消（{SlashDate(w.Today)}。この版は第3版に置き換え）");
    }

    [Fact]
    [Trait("Req", "REQ-324")]
    public async Task DOC28_the_lines_are_in_the_order_of_the_design_and_an_empty_field_is_left_empty()
    {
        var w = await WorldAsync();
        var report = await LabAsync(w.Q, "RP-1", hba1c: "7.45");
        var first = await QuotedAsync(w, w.Doctor, await ValueAsync(report));
        var second = await CorrectedAsync(w.Doctor, first, reason: "架空の理由", s: "架空の訴え丙", o: "架空の所見丙");
        await AddendumAsync(w.DoctorB, second);

        var lines = LinesOf(await RecordPrintOkAsync(w.Doctor, second));

        // 診療日時 → 確定した職員と日時 → 訂正の理由あり → 追記の件数 → S → O → 引用 → A → P
        var order = new[] { "架空 医師一", ReasonLine, "追記 1件あり（この紙には入っていません）", "架空の訴え丙", "架空の所見丙", "7.45 %", "架空の評価", "架空の計画" }.Select(t => LineOf(lines, t)).ToArray();
        Assert.Equal(order.Order(), order);
        Assert.Matches(DatePattern(w.Today), lines[0].Text); // 診療日時が先頭
        Assert.True(order[0] >= 1, "確定した職員が診療日時より前にある");
        // 引用の段：項目・値・単位・採取の日付
        var quote = lines[LineOf(lines, "7.45 %")];
        Assert.Contains("HbA1c", string.Concat(lines.Select(l => l.Label + l.Text)), StringComparison.Ordinal);
        Assert.Matches(DatePattern(Yesterday(w.Q.C)), string.Concat(lines.SkipWhile(l => l != quote).Take(2).Select(l => l.Text)));

        // 追記は S だけに書いた：空の欄に「なし」などの言葉を足さない
        var empty = LinesOf(await RecordPrintOkAsync(w.Doctor, await AddendumAsync(w.Doctor, second, "架空の追記丁")));
        Assert.DoesNotContain(empty, l => new[] { "なし", "未記録", "未記入", "空欄", "ー", "-" }.Contains(l.Text.Trim(), StringComparer.Ordinal));
    }

    /// <summary>元の記録には、取消していない確定した追記の数だけが出る（取消した追記・下書きの追記・訂正の版を数えない）。追記の文は出ない。</summary>
    [Fact]
    [Trait("Req", "REQ-324")]
    [Trait("Hazard", "HZ-148")]
    public async Task DOC28_HZ148_the_original_says_how_many_finalized_addenda_that_are_not_voided_exist_and_says_nothing_when_there_is_none()
    {
        var w = await WorldAsync();
        var original = await WrittenAsync(w.Doctor, w.P1, w.E1, "架空の訴え");
        async Task<string[]> Lines(Rv v) => [.. LinesOf(await RecordPrintOkAsync(w.Doctor, v)).Select(l => l.Label + l.Text).Where(l => l.Contains("追記", StringComparison.Ordinal))];
        Assert.Empty(await Lines(original));

        await AddendumDraftAsync(w.DoctorB, original, "目印の下書きの追記");
        Assert.Empty(await Lines(original));
        var one = await AddendumAsync(w.Doctor, original, "目印の追記甲");
        await CorrectedAddendumAsync(w.Doctor, one, "架空の理由");
        var gone = await AddendumAsync(w.Doctor, original, "目印の追記乙");
        await VoidWithReasonAsync(w, gone, "架空の理由");
        var two = await AddendumAsync(w.Doctor, original, "目印の追記丙");

        Assert.Equal(["追記 2件あり（この紙には入っていません）"], await Lines(original));
        Assert.DoesNotContain("目印", BodyOf(await RecordPrintOkAsync(w.Doctor, original)), StringComparison.Ordinal);
        await VoidWithReasonAsync(w, two, "架空の理由");
        Assert.Equal(["追記 1件あり（この紙には入っていません）"], await Lines(original));
    }

    [Fact]
    [Trait("Req", "REQ-324")]
    [Trait("Hazard", "HZ-519")]
    public async Task DOC28_an_addendum_says_the_date_and_version_of_the_original_and_a_guidance_says_the_minutes_and_the_form_of_that_version()
    {
        var w = await WorldAsync();
        var first = await WrittenAsync(w.Doctor, w.P1, w.E1, "目印の元の訴え");
        var second = await CorrectedAsync(w.Doctor, first, reason: "架空の理由", s: "目印の元の訴え");
        var addendum = await RecordPrintOkAsync(w.Doctor, await AddendumAsync(w.Doctor, second));
        var origin = Assert.Single(LinesOf(addendum), l => l.Text.Contains("第2版", StringComparison.Ordinal)); // 追記そのものは第1版（頭に出る）
        Assert.Matches(DatePattern(w.Today), origin.Text);
        Assert.DoesNotContain("目印の元の訴え", BodyOf(addendum), StringComparison.Ordinal);
        Assert.DoesNotContain(LinesOf(addendum), l => l.Text.Contains("件あり", StringComparison.Ordinal));

        var guidance = await NutritionAsync(w, 35);
        var corrected = await CorrectedNutritionAsync(w, guidance, "架空の理由", 50, "group");
        foreach (var (version, minutes, form, other) in new[] { (guidance, "35", "個別", "集団"), (corrected, "50", "集団", "個別") })
        {
            var body = BodyOf(await RecordPrintOkAsync(w.Doctor, version));
            Assert.Matches($@"{minutes}\s*分", body);
            Assert.Contains(form, body, StringComparison.Ordinal);
            Assert.DoesNotContain(other, body, StringComparison.Ordinal);
        }
    }

    [Theory]
    [Trait("Req", "REQ-324")]
    [Trait("Hazard", "HZ-590")]
    [InlineData("架空　花太郎", null, "※確定の後に、氏名の登録が変わった")]
    [InlineData(null, "1980-04-20", "※確定の後に、生年月日の登録が変わった")]
    [InlineData("架空　花太郎", "1980-04-20", "※確定の後に、氏名と生年月日の登録が変わった")]
    public async Task DOC28_HZ590_a_change_of_registration_after_the_finalization_is_said_on_every_page_without_the_new_value(string? name, string? birthDate, string text)
    {
        var w = await WorldAsync();
        var version = await WrittenAsync(w.Doctor, w.P1, w.E1, string.Join('\n', Enumerable.Repeat("架空の行", 45)));
        await ChangePatientAsync(w, address: "東京都架空区一丁目"); // 住所だけの変化では出ない
        Assert.All(PagesOf(await RecordPrintOkAsync(w.Doctor, version)), p => Assert.Null(p["registrationChangeText"]));

        await ChangePatientAsync(w, name, birthDate);

        using var response = await RecordPrintRawAsync(w.Doctor, version);
        var raw = Regex.Unescape(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.DoesNotContain("花太郎", raw, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"1980\D+0?4\D+20(\D|$)", raw);
        var pages = PagesOf(await RecordPrintOkAsync(w.Doctor, version));
        Assert.True(pages.Length >= 2, "場面の誤り：2枚にならない");
        foreach (var page in pages)
        {
            Assert.Equal(text, (string)page["registrationChangeText"]!);
            Assert.Contains("架空　太郎", string.Concat(page["patientNameLines"]!.AsArray().Select(l => (string)l!)), StringComparison.Ordinal);
            Assert.Matches(@"1980\D+0?4\D+0?2(\D|$)", (string)page["birthDateText"]!);
        }

        // 刷る前の窓でも分かるよう、版の読みが変わった項目の符号だけを返す（20.18 の6）
        var changed = (await ReadVersionAsync(w.Doctor, version))["patientDemographicsChanged"]!.AsArray().Select(x => (string)x!).Order(StringComparer.Ordinal);
        Assert.Equal(new[] { birthDate is null ? null : "birth_date", name is null ? null : "name" }.OfType<string>(), changed);
    }

    // ---------- 引用の状態 ----------

    [Fact]
    [Trait("Req", "REQ-324")]
    [Trait("Hazard", "HZ-522")]
    [Trait("Hazard", "HZ-540")]
    public async Task DOC28_HZ522_the_state_of_a_quotation_is_printed_under_that_quotation_only()
    {
        var w = await WorldAsync();
        var corrected = await LabAsync(w.Q, "ST-1", hba1c: "7.45", fpg: "131");
        var blocked = await LabAsync(w.Q, "ST-2", hba1c: "6.91", fpg: "122");
        var weight = await PreinterviewAsync(w.Q, w.P1, w.E1, (Weight, "72.5"));
        var pulse = await PreinterviewAsync(w.Q, w.P1, await SecondEncounterAsync(w.Q, w.P1), (Pulse, "88"));
        var version = await QuotedAsync(w, w.Doctor, await ValueAsync(corrected), await ValueAsync(corrected, "FPG"), await ValueAsync(blocked), await MeasuredAsync(weight, Weight), await MeasuredAsync(pulse, Pulse));
        Assert.Empty(StatesOf(await RecordPrintOkAsync(w.Doctor, version)));

        await CorrectLabAsync(w.Q, "ST-1", hba1c: "8.10", fpg: "131");
        await BlockedCorrectionAsync(w, "ST-2", "9.90");
        await CorrectPreAsync(w.Q, weight, (Weight, "71.0"));
        await VoidPreAsync(w.Q, pulse);

        var printed = await RecordPrintOkAsync(w.Doctor, version);
        Assert.Equal(4, StatesOf(printed).Length);
        Assert.Equal(SourceCorrected, StateAfter(printed, "7.45 %"));
        Assert.Null(StateAfter(printed, "131 mg/dL"));
        Assert.Equal(BlockedState, StateAfter(printed, "6.91 %"));
        Assert.Equal(SourceCorrected, StateAfter(printed, "72.5 kg"));
        Assert.Equal(SourceVoided, StateAfter(printed, "88"));
        foreach (var now in new[] { "8.10", "9.90", "71.0" }) Assert.DoesNotContain(now, BodyOf(printed), StringComparison.Ordinal); // 今の値は刷らない
    }

    [Fact]
    [Trait("Req", "REQ-324")]
    [Trait("Hazard", "HZ-589")]
    [Trait("Hazard", "HZ-596")]
    public async Task DOC28_HZ589_values_that_belong_to_another_patient_are_printed_only_with_exactly_those_quotations_acknowledged()
    {
        var w = await WorldAsync();
        var (one, two) = (await LabAsync(w.Q, "WD-1", hba1c: "7.45"), await LabAsync(w.Q, "WD-2", hba1c: "6.91"));
        var pre = await PreinterviewAsync(w.Q, w.P1, w.E1, (Weight, "72.5"));
        var (a, b, weight) = (await ValueAsync(one), await ValueAsync(two), await MeasuredAsync(pre, Weight));
        var version = await QuotedAsync(w, w.Doctor, a, b, weight);
        var (idA, idB, idWeight) = (await QuotationIdAsync(version, a), await QuotationIdAsync(version, b), await QuotationIdAsync(version, weight));
        await StopsAsync(w, CopyUnlinked, () => RecordPrintRawAsync(w.Doctor, version, unlinked: [idA])); // 別の患者の値がないのに送った
        await RecordPrintOkAsync(w.Doctor, version, unlinked: []);
        await ReviewCurrentOkAsync(w.DoctorB, two, w.P1); // 2つ目は、同じ採取日の1つ目の取消で疑いが出る。確認して、確かめの一覧だけを見る場面にする

        await UnlinkOkAsync(w.Q, one, w.P1);
        foreach (var wrong in new[] { null, Array.Empty<string>(), [idB], [idA, idB], [idA, idWeight], [a.Id], [Guid.NewGuid().ToString()] })
            await StopsAsync(w, CopyUnlinked, () => RecordPrintRawAsync(w.Doctor, version, unlinked: wrong));
        var printed = await RecordPrintOkAsync(w.Doctor, version, unlinked: [idA]);
        Assert.Equal([AnotherPatient], StatesOf(printed));
        Assert.Equal(AnotherPatient, StateAfter(printed, "7.45 %")); // 元の値は伏せない
        Assert.Equal(LinkRows((two, await LiveLinkIdAsync(two))), await PrintedLinksAsync(printed)); // 取り消されていた報告は、行がない

        // 確かめた後に、もう1つも別の患者の値になった：前の一覧では通らない
        await UnlinkOkAsync(w.Q, two, w.P1);
        await StopsAsync(w, CopyUnlinked, () => RecordPrintRawAsync(w.Doctor, version, unlinked: [idA]));
        Assert.Equal([AnotherPatient, AnotherPatient], StatesOf(await RecordPrintOkAsync(w.Doctor, version, unlinked: [idB, idA])));
        Assert.Equal(("withdrawn", false), await QuoteStateAsync(w.Doctor, version, a));
    }

    /// <summary>予診が取消された引用だけの版は、確かめなしに刷れる。その引用の ID を送ると、余分として止まる。</summary>
    [Fact]
    [Trait("Req", "REQ-324")]
    [Trait("Hazard", "HZ-589")]
    public async Task DOC28_HZ589_a_voided_preinterview_needs_no_acknowledgement_and_naming_it_is_refused()
    {
        var w = await WorldAsync();
        var pre = await PreinterviewAsync(w.Q, w.P1, w.E1, (Weight, "72.5"));
        var weight = await MeasuredAsync(pre, Weight);
        var version = await QuotedAsync(w, w.Doctor, weight);
        await VoidPreAsync(w.Q, pre);
        var quotation = await QuotationIdAsync(version, weight);

        await StopsAsync(w, CopyUnlinked, () => RecordPrintRawAsync(w.Doctor, version, unlinked: [quotation]));

        Assert.Equal([SourceVoided], StatesOf(await RecordPrintOkAsync(w.Doctor, version)));
    }

    [Fact]
    [Trait("Req", "REQ-324")]
    [Trait("Hazard", "HZ-589")]
    public async Task DOC28_HZ589_while_the_lab_results_cannot_be_read_only_a_version_that_quotes_one_is_stopped_and_it_can_still_be_read()
    {
        var w = await WorldAsync();
        var source = await ValueAsync(await LabAsync(w.Q, "UR-1"));
        var pre = await PreinterviewAsync(w.Q, w.P1, w.E1, (Weight, "72.5"));
        var version = await QuotedAsync(w, w.Doctor, source);
        var measured = await QuotedAsync(w, w.Doctor, await MeasuredAsync(pre, Weight));
        var plain = await WrittenAsync(w.Doctor, w.P1, w.E1, "架空の訴え");
        var quotation = await QuotationIdAsync(version, source);
        await BreakLabReadsAsync();

        await StopsAsync(w, QuotationUnreadable, () => RecordPrintRawAsync(w.Doctor, version));
        await StopsAsync(w, QuotationUnreadable, () => RecordPrintRawAsync(w.Doctor, version, unlinked: [quotation]));
        Assert.Equal(("unknown", false), await QuoteStateAsync(w.Doctor, version, source)); // 読みは 200 のまま
        await RecordPrintOkAsync(w.Doctor, plain);
        await RecordPrintOkAsync(w.Doctor, measured);

        await RestoreLabReadsAsync();
        await RecordPrintOkAsync(w.Doctor, version);
    }

    // ---------- 確かめる順（7.4.1） ----------

    /// <summary>目的・ID の形は、患者・受付の照らしより前に見る。目的がなく患者も違う本文は 400 で、拒否の記録も残さない。</summary>
    [Fact]
    [Trait("Req", "REQ-324")]
    [Trait("Hazard", "HZ-583")]
    public async Task DOC28_the_purpose_and_the_shape_of_the_body_are_checked_first_and_leave_no_denial()
    {
        var w = await WorldAsync();
        var version = await WrittenAsync(w.Doctor, w.P1, w.E1, "架空の訴え");
        async Task BadAsync(string what, Action<JsonObject> edit)
        {
            var body = PrintBodyOf(version);
            edit(body);
            var (rows, denied, done) = (await RecordPrintsAsync(w), await RecordPrintDeniedAsync(w, version), await DoneAsync(w, "output.printed"));
            using var response = await w.Doctor.PostAsync(PrintUrl(version), body);
            var raw = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{what}：{(int)response.StatusCode}：{raw}");
            Assert.DoesNotContain("\"paper\"", raw, StringComparison.Ordinal);
            Assert.Equal((rows, denied, done), (await RecordPrintsAsync(w), await RecordPrintDeniedAsync(w, version), await DoneAsync(w, "output.printed")));
        }

        await BadAsync("目的がない", b => b.Remove("purpose"));
        await BadAsync("目的が null", b => b["purpose"] = null);
        await BadAsync("目的が空", b => b["purpose"] = "");
        await BadAsync("知らない目的", b => b["purpose"] = "handout");
        await BadAsync("目的がなく、患者も受付も違う", b => { b.Remove("purpose"); b["patientId"] = w.P2; b["encounterId"] = w.E2; });
        await BadAsync("患者がない", b => b.Remove("patientId"));
        await BadAsync("受付がない", b => b.Remove("encounterId"));
        await BadAsync("患者が null", b => b["patientId"] = null);
        await BadAsync("患者の書式が違う", b => b["patientId"] = "0000101");
        await BadAsync("確かめの一覧が文字", b => b["acknowledgedUnlinkedQuotationIds"] = "all");
        await BadAsync("確かめの一覧の書式が違う", b => b["acknowledgedUnlinkedQuotationIds"] = new JsonArray("all"));
        await BadAsync("知らない項目", b => b["reason"] = "架空の理由");
        await RecordPrintOkAsync(w.Doctor, version); // 対照
    }

    /// <summary>別の記録の版・別の患者の記録の版・見つからない版と記録・確定していない記録は、どれも同じ 404。版と記録の組が違えば、それぞれが実在しても刷らない。</summary>
    [Fact]
    [Trait("Req", "REQ-324")]
    [Trait("Hazard", "HZ-583")]
    public async Task DOC28_HZ583_a_version_of_another_record_an_unknown_version_and_a_draft_are_the_same_404()
    {
        var w = await WorldAsync();
        var version = await WrittenAsync(w.Doctor, w.P1, w.E1, "目印の開いた記録");
        var same = await WrittenAsync(w.Doctor, w.P1, w.E1, "目印の別の記録");
        var theirs = await WrittenAsync(w.Doctor, w.P2, w.E2, "目印の別の患者の記録");
        var draft = await NewDraftAsync(w.DoctorB, w.P1, w.E1);
        var unknown = Guid.NewGuid().ToString();
        var bodies = new List<string>();
        foreach (var (what, target) in new[]
                 {
                     ("見つからない版", version with { VersionId = unknown }), ("同じ患者の別の記録の版", version with { VersionId = same.VersionId }), ("別の患者の記録の版", version with { VersionId = theirs.VersionId }),
                     ("見つからない記録", version with { Draft = version.Draft with { RecordId = unknown } }), ("下書きだけの記録", new Rv(draft, unknown)), ("下書きだけの記録に別の記録の版", new Rv(draft, version.VersionId)),
                 })
        {
            var (rows, denied, done) = (await RecordPrintsAsync(w), await RecordPrintDeniedAsync(w, target), await DoneAsync(w, "output.printed"));
            using var response = await RecordPrintRawAsync(w.Doctor, target);
            var raw = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{what}：{(int)response.StatusCode}：{raw}");
            bodies.Add(raw);
            Assert.Equal((rows, denied, done), (await RecordPrintsAsync(w), await RecordPrintDeniedAsync(w, target), await DoneAsync(w, "output.printed")));
        }

        Assert.All(bodies, b => Assert.True(TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(bodies[0], b), "404 の本文が場合によって違う"));
        foreach (var own in new[] { version, same, theirs }) await RecordPrintOkAsync(w.Doctor, own); // 対照：それ自身の記録でなら刷れる
    }

    /// <summary>冪等キーはない：同じ本文を2回送ると、印刷の行も監査も2件になる（どちらも同じ患者・同じ版）。</summary>
    [Fact]
    [Trait("Req", "REQ-324")]
    public async Task DOC28_sending_the_same_print_twice_makes_two_prints_and_two_entries()
    {
        var w = await WorldAsync();
        var version = await WrittenAsync(w.Doctor, w.P1, w.E1, "架空の訴え");
        var (first, second) = (await RecordPrintOkAsync(w.Doctor, version), await RecordPrintOkAsync(w.Doctor, version));
        Assert.NotEqual((string)first["printId"]!, (string)second["printId"]!);
        Assert.Equal(2, (await RecordPrintRowsAsync(version.VersionId)).Length);
        Assert.Equal(2, await DoneAsync(w, "output.printed", w.P1));
    }
}
