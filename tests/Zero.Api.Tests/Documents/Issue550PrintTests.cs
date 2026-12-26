using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npgsql;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 渡すための印刷（#550 の C。docs/specs/documents.md 6.8、13.1 の DOC-18・36（handoutBlock と印刷・交付の符号の一致）、22.3 の K1・K4、22.4）の受入試験。実装より先に qa が書いた。
/// 結び付け直した後の未確認（22.2 の J1〜J8）は <see cref="Issue550RelinkedPrintTests"/>、写しの印刷は <see cref="Issue550CopyPrintTests"/>、交付だけの決まりは <see cref="Issue550HandoverTests"/>。
/// </summary>
[Trait("Issue", "550")]
public sealed class Issue550PrintTests : Issue550PrintBase
{
    /// <summary>長い文が3つあり、紙で3枚になる様式（1つの文が28段。22.4 の数から作る）。</summary>
    private static async Task<Doc> LongLetterAsync(World w, Func<string, Task<Doc>> load, int texts, int linesEach)
    {
        var fields = new List<JsonObject> { F("identity", "patient_identity", "患者") };
        for (var i = 1; i <= texts; i++) fields.Add(F($"t{i}", "text", $"架空の長い欄{i}", "general"));
        fields.Add(F("physician", "physician", "医師"));
        var template = await CreateTemplateOkAsync(w.Admin, "referral", "架空の長い紹介状", [.. fields]);
        var json = await ReadAsync(await CreateDocRawAsync(w.Doctor, w.E1, w.P1, template));
        var doc = await load((string)json["documentId"]!);
        for (var i = 1; i <= texts; i++) doc.Text($"t{i}", LongText(i, linesEach));
        return doc;
    }

    /// <summary>欄ごとに違う、linesEach 段になる全角の文（どこかの段が落ちれば、つないだ文字が合わない）。</summary>
    private static string LongText(int field, int linesEach) =>
        string.Concat(Enumerable.Range(0, linesEach * ValueWidth).Select(i => (char)('一' + ((field * 1009 + i * 7) % 2000))));

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-590")]
    public async Task DOC18_REQ332_every_page_of_a_three_page_document_has_the_name_birth_date_version_print_time_and_page_number_and_no_line_is_lost()
    {
        var w = await WorldAsync();
        var doc = await SaveDocAsync(w.Doctor, await LongLetterAsync(w, LoadAsync, 3, 28));
        var version = await FinalizeDocAsync(w.Doctor, doc);

        var printed = await PrintOkAsync(w.Clerk, doc, version);

        var pages = PagesOf(printed);
        Assert.Equal(3, pages.Length);
        Assert.Equal(3, (int)printed["paper"]!["pageCount"]!);
        Assert.True((int)printed["paper"]!["layoutVersion"]! >= 1);
        for (var i = 0; i < pages.Length; i++)
        {
            var page = pages[i];
            Assert.Equal("架空の長い紹介状", (string)page["title"]!);
            Assert.Equal("第1版", (string)page["versionText"]!);
            Assert.Contains("架空　太郎", string.Concat(page["patientNameLines"]!.AsArray().Select(l => (string)l!)), StringComparison.Ordinal);
            Assert.Matches(@"1980\D+0?4\D+0?2(\D|$)", (string)page["birthDateText"]!);
            Assert.Equal($"3枚中{i + 1}枚目", (string)page["pageText"]!);
            Assert.Matches(@"\d{4}\D\d{1,2}\D\d{1,2}\D+\d{1,2}:\d{2}", (string)page["issuedText"]!);
            Assert.StartsWith(doc.Id[..8], (string)page["referenceText"]!, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith(((int)printed["printNumber"]!).ToString(System.Globalization.CultureInfo.InvariantCulture), (string)page["referenceText"]!, StringComparison.Ordinal);
            foreach (var absent in new[] { "copyText", "registrationChangeText", "correctionText" })
                Assert.True(page.ContainsKey(absent) && page[absent] is null, $"{i + 1}枚目の {absent} が null でない");
            Assert.InRange(page["lines"]!.AsArray().Count, 1, PageLines);
            // 続きの欄は、次のページで名前に「（続き）」が付く
            if (i > 0) Assert.Contains("（続き）", string.Concat(page["lines"]!.AsArray().Select(l => (string)l!["label"]!)), StringComparison.Ordinal);
        }

        var body = BodyOf(printed);
        foreach (var i in Enumerable.Range(1, 3)) Assert.Contains(LongText(i, 28), body, StringComparison.Ordinal);
        foreach (var line in LinesOf(printed))
        {
            Assert.False(line.IsState);
            Assert.True(WidthOf(line.Text) <= ValueWidth + 0.001, $"値の段が {ValueWidth} 字を超える（右の端が切れる）：{WidthOf(line.Text)}");
            Assert.True(WidthOf(line.Label) <= LabelWidth + 0.001, $"欄の名前の段が {LabelWidth} 字を超える：{line.Label}");
        }

        // 行に残ること
        var row = Assert.Single(await PrintRowsAsync(version));
        Assert.Equal(("handout", 1, 3, w.P1), ((string)row["print_kind"]!, (int)row["print_number"]!, (int)row["page_count"]!, (string)row["patient_id"]!));
        Assert.Null(row["purpose"]);
        Assert.Null(row["acknowledged_demographics_version"]);
        Assert.False((bool)row["unlinked_sources_acknowledged"]!);
        // 印刷の番号は文書ごとに1から
        Assert.Equal(2, (int)(await PrintOkAsync(w.Nurse, doc, version))["printNumber"]!);
    }

    [Theory]
    [Trait("Req", "REQ-332")]
    [InlineData("handout")]
    [InlineData("copy")]
    public async Task DOC18_a_finalized_document_that_became_longer_than_ten_pages_is_still_printed_to_the_last_page(string kind)
    {
        var w = await WorldAsync();
        var doc = await SaveDocAsync(w.Doctor, await LongLetterAsync(w, LoadAsync, 16, 1));
        var version = await FinalizeDocAsync(w.Doctor, doc);
        // B の数え方でだけ通った版の代わり：確定した行の文を、管理用の接続で長くする（16×28段＝448段。API では作れない。設計メモ 22.4）
        foreach (var i in Enumerable.Range(1, 16))
            await ExecAdminAsync("""
                SET session_replication_role = replica;
                UPDATE documents.version_field f SET text = @x FROM documents.document_version v, documents.template_field t
                WHERE f.version_id = @v AND v.id = f.version_id AND t.version_id = v.template_version_id AND t.field_no = f.field_no AND t.field_key = @k
                """, ("x", LongText(i, 28)), ("v", Guid.Parse(version)), ("k", $"t{i}"));

        var printed = kind == "handout" ? await PrintOkAsync(w.Clerk, doc, version) : await CopyPrintOkAsync(w.Doctor, doc, version);

        var pages = PagesOf(printed);
        Assert.True(pages.Length > 10, $"{pages.Length} 枚（場面の誤り：10枚を超えるはず）");
        Assert.Equal([.. Enumerable.Range(1, pages.Length).Select(i => $"{pages.Length}枚中{i}枚目")], pages.Select(p => (string)p["pageText"]!).ToArray());
        var body = BodyOf(printed);
        foreach (var i in Enumerable.Range(1, 16)) Assert.Contains(LongText(i, 28), body, StringComparison.Ordinal);
    }

    // ---------- 渡せる状態の表（6.8）。一覧の符号と、印刷・交付の符号が一致する（DOC-36 の最後） ----------

    /// <summary>結び直しと知らせ・出所の変化が、互いに打ち消さない順。</summary>
    private static readonly string[] StateOrder = ["結び直しの未確認", "確かめていない知らせ", "出所の変化", "古い版", "訂正中", "取消", "生年月日", "読めない"];

    [Theory]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-591")]
    [Trait("Hazard", "HZ-599")]
    [InlineData("取消", "document-cancelled")]
    [InlineData("古い版", "version-not-latest")]
    [InlineData("訂正中", "correction-in-progress")]
    [InlineData("生年月日", BirthChanged)]
    [InlineData("読めない", Unreadable)]
    [InlineData("出所の変化", SourceChanged)]
    [InlineData("結び直しの未確認", Unreviewed)]
    [InlineData("確かめていない知らせ", NoticesOpen)]
    // 2つ重なったら、表の順で先のほう
    [InlineData("生年月日＋出所の変化", BirthChanged)]
    [InlineData("訂正中＋生年月日", "correction-in-progress")]
    [InlineData("取消＋生年月日＋出所の変化", "document-cancelled")]
    [InlineData("出所の変化＋確かめていない知らせ", SourceChanged)]
    [InlineData("結び直しの未確認＋確かめていない知らせ", Unreviewed)]
    [InlineData("生年月日＋読めない", BirthChanged)]
    public async Task DOC18_DOC20_DOC36_a_version_that_must_not_be_handed_over_stops_the_list_the_print_and_the_handover_with_the_same_code(string states, string code)
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (doc, version) = await LabPlanAsync(w, ("hba1c", s.Hba1c), ("weight", s.Weight));
        await PrintOkAsync(w.Clerk, doc, version); // 変わる前は渡せる
        Assert.Null(await BlockAsync(w, doc, version));
        var all = states.Split('＋');
        foreach (var state in StateOrder.Where(all.Contains))
        {
            switch (state)
            {
                case "結び直しの未確認": await RelinkUnreviewedAsync(w, s.Report); break;
                case "確かめていない知らせ": await BlockedCorrectionAsync(w, s.Accession, "9.90"); break;
                case "出所の変化": await ChangeAsync(w, s, "予診の訂正"); break;
                case "古い版": await NextVersionAsync(w, doc, version); break;
                case "訂正中": await CorrectAsync(w.Doctor, doc, version); break;
                case "取消": await CancelDocAsync(w.Doctor, doc, version); break;
                case "生年月日": await ChangePatientAsync(w, birthDate: "1980-04-20"); break;
                case "読めない": await BreakLabReadsAsync(); break;
                default: throw new ArgumentException(state);
            }
        }

        var block = await BlockAsync(w, doc, version);
        Assert.True(code == block, $"一覧の符号が {block}（{code} のはず）");
        await StoppedAsync(w, code, () => PrintRawAsync(w.Clerk, doc, version));
        await StoppedAsync(w, code, () => HandOverRawAsync(w, w.Clerk, doc, version));
        await StoppedAsync(w, code, () => PrintRawAsync(w.Doctor, doc, version)); // 医師が押しても符号だけ
        if (code != "version-not-latest") AssertNoPaper(await GetDocAsync(w.Clerk, doc));
    }

    [Fact]
    [Trait("Req", "REQ-332")]
    public async Task DOC18_a_draft_that_was_never_finalized_cannot_be_printed_or_handed_over()
    {
        var w = await WorldAsync();
        var draft = await PlanAsync(w);
        foreach (var act in new Func<Task<HttpResponseMessage>>[]
                 {
                     () => PrintRawAsync(w.Doctor, draft, Guid.NewGuid().ToString()), () => PrintRawAsync(w.Doctor, draft, draft.Id),
                     () => HandOverRawAsync(w, w.Doctor, draft, Guid.NewGuid().ToString(), notPrinted: true),
                 })
        {
            var response = await act();
            Assert.True(response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound, $"下書きの印刷・交付が {(int)response.StatusCode}");
        }

        Assert.Equal(0, await CountAsync("SELECT (SELECT count(*) FROM documents.document_print WHERE document_id = @d) + (SELECT count(*) FROM documents.document_handover WHERE document_id = @d)", ("d", Guid.Parse(draft.Id))));
        AssertNoPaper(await GetDocAsync(w.Clerk, draft));
    }

    // ---------- 渡す直前の確かめ：出所の変化の種類ごとに、新しい印刷・送り直し・交付が止まり、写しの紙にその欄の状態が出る ----------

    [Theory]
    [Trait("Req", "REQ-331")]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-588")]
    [Trait("Hazard", "HZ-589")]
    [InlineData("予診の訂正", "73.1", "72.5 kg", "※出所が訂正された")]
    [InlineData("予診の取消", "", "72.5 kg", "※出所が取消された")]
    [InlineData("検査結果の訂正", "7.95", "7.45 %", "※出所が訂正された")]
    [InlineData("結び付けの取消", "", "7.45 %", "※別の患者の値だった")]
    [InlineData("病名の訂正", "架空の病名丙", "架空の病名甲", "※出所が訂正された")]
    [InlineData("病名の取消", "", "架空の病名甲", "※出所が取消された")]
    [InlineData("処方の訂正", "", "", "※出所が訂正された")]
    [InlineData("処方の取消", "", "", "※出所が取消された")]
    public async Task DOC18_DOC19_DOC20_HZ589_when_a_source_changes_after_the_print_the_new_print_the_same_print_again_and_the_handover_stop_and_the_copy_shows_the_state(
        string change, string newValue, string printedValue, string stateText)
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var isPlan = change.StartsWith("予診", StringComparison.Ordinal) || change.StartsWith("検査", StringComparison.Ordinal) || change.StartsWith("結び", StringComparison.Ordinal);
        // 変わる出所を1つだけ差し込む（状態の段が1つだけになるように）。変わらない欄には状態が出ないことも見るため、変わらない出所も1つ入れる
        var doc = isPlan ? await PlanAsync(w) : await LetterAsync(w);
        if (isPlan) doc.Source("hba1c", s.Hba1c).Source("weight", s.Weight);
        else if (change.StartsWith("病名", StringComparison.Ordinal)) doc.List("diseases", s.Disease).List("labs", s.Hba1c);
        else doc.List("drugs", s.Rx).List("labs", s.Hba1c);
        doc = await SaveDocAsync(w.Doctor, doc);
        var version = await FinalizeDocAsync(w.Doctor, doc);
        var (handout, copy) = (Guid.NewGuid(), Guid.NewGuid());
        var before = await PrintOkAsync(w.Clerk, doc, version, requestId: handout);
        Assert.Empty(StatesOf(before));
        Assert.Empty(StatesOf(await CopyPrintOkAsync(w.Doctor, doc, version, requestId: copy)));
        // 対照：何も変わらなければ、送り直しは同じ中身で、行は増えない
        var again = await PrintRawAsync(w.Clerk, doc, version, requestId: handout);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.True(JsonNode.DeepEquals(before, await PrintedAsync(again)), "送り直しの中身・時刻が最初と違う");
        Assert.Equal(2, (await PrintRowsAsync(version)).Length);

        await ChangeAsync(w, s, change);

        await StoppedAsync(w, SourceChanged, () => PrintRawAsync(w.Clerk, doc, version));
        await StoppedAsync(w, SourceChanged, () => PrintRawAsync(w.Clerk, doc, version, requestId: handout));
        await StoppedAsync(w, SourceChanged, () => HandOverRawAsync(w, w.Clerk, doc, version));
        AssertNoPaper(await GetDocAsync(w.Clerk, doc));

        // 写し：状態の文がその欄の値の次の段に1つだけ出る。今の値は刷らない
        var unlinked = change == "結び付けの取消" ? new[] { await SourceRowAsync(version, s.Hba1c.Id) } : null;
        var copied = await CopyPrintOkAsync(w.Doctor, doc, version, unlinked: unlinked);
        Assert.Equal([stateText], StatesOf(copied));
        if (printedValue.Length > 0) Assert.Equal(stateText, StateAfter(copied, printedValue));
        if (newValue.Length > 0) Assert.DoesNotContain(newValue, BodyOf(copied), StringComparison.Ordinal);
        Assert.Null(StateAfter(copied, change.StartsWith("予診", StringComparison.Ordinal) || !isPlan ? "7.45 %" : "72.5 kg"));
        // 写しの送り直しは、状態の段が増えて中身が変わるので返さない
        await StoppedAsync(w, unlinked is null ? "print-content-changed" : CopyUnlinked, () => CopyPrintRawAsync(w.Doctor, doc, version, requestId: copy));
        if (unlinked is not null) await StoppedAsync(w, "print-content-changed", () => CopyPrintRawAsync(w.Doctor, doc, version, unlinked: unlinked, requestId: copy));
    }

    [Theory]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-591")]
    [InlineData("取消", "document-cancelled")]
    [InlineData("訂正中", "correction-in-progress")]
    [InlineData("古い版", "version-not-latest")]
    [InlineData("生年月日", BirthChanged)]
    [InlineData("読めない", Unreadable)]
    [InlineData("確かめていない知らせ", NoticesOpen)]
    public async Task DOC18_DOC23_sending_the_same_print_again_does_not_give_the_paper_once_the_version_must_not_be_handed_over(string state, string code)
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (doc, version) = await LabPlanAsync(w, ("hba1c", s.Hba1c));
        var request = Guid.NewGuid();
        await PrintOkAsync(w.Clerk, doc, version, requestId: request);
        switch (state)
        {
            case "取消": await CancelDocAsync(w.Doctor, doc, version); break;
            case "訂正中": await CorrectAsync(w.Doctor, doc, version); break;
            case "古い版": await NextVersionAsync(w, doc, version); break;
            case "生年月日": await ChangePatientAsync(w, birthDate: "1980-04-20"); break;
            case "読めない": await BreakLabReadsAsync(); break;
            default: await BlockedCorrectionAsync(w, s.Accession, "9.90"); break;
        }

        await StoppedAsync(w, code, () => PrintRawAsync(w.Clerk, doc, version, requestId: request));
        Assert.Single(await PrintRowsAsync(version));
    }

    // ---------- 二度押し：同じ要求の印刷を同時に2回 ----------

    /// <summary>
    /// 同じ requestId の印刷が同時に2つ届いても、印刷の行・番号・操作の記録は1つで、2つの応答は同じ紙（同じ番号・同じ出力日時）。
    /// 2つを確かに重ねるため、文書の受付のロックを先に持ち、2つの要求が待ったことを見てから放す（続けて送った場合は、出所の変化の試験の対照で見ている）。
    /// </summary>
    [Theory]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-104")]
    [InlineData("handout")]
    [InlineData("copy")]
    public async Task DOC23_HZ104_the_same_print_request_arriving_twice_at_the_same_time_makes_one_row_and_both_answers_are_the_same_paper(string kind)
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w);
        var (request, before) = (Guid.NewGuid(), await OutputAuditsAsync(w));
        Task<HttpResponseMessage> Send() => Task.Run(() => kind == "copy" ? CopyPrintRawAsync(w.Doctor, doc, version, requestId: request) : PrintRawAsync(w.Clerk, doc, version, requestId: request), Ct);

        Task<HttpResponseMessage>[] sent;
        await using (var connection = new NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using var transaction = await connection.BeginTransactionAsync(Ct);
            await using var hold = new NpgsqlCommand("SELECT 1 FROM reception.encounter_state WHERE encounter_id = @e FOR UPDATE", connection, transaction);
            hold.Parameters.AddWithValue("e", Guid.Parse(doc.EncounterId));
            Assert.Equal(1, await hold.ExecuteScalarAsync(Ct));
            sent = [Send(), Send()];
            var until = DateTime.UtcNow.AddSeconds(15);
            while (!sent.Any(t => t.IsCompleted) && await CountAsync("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") < 2)
            {
                Assert.True(DateTime.UtcNow < until, "2つの印刷の要求が、受付のロックを待たない");
                await Task.Delay(20, Ct);
            }
        }

        var answers = await Task.WhenAll(sent);

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Created], answers.Select(a => a.StatusCode).Order());
        var papers = new[] { await PrintedAsync(answers[0]), await PrintedAsync(answers[1]) };
        Assert.True(JsonNode.DeepEquals(papers[0], papers[1]), "同時に送った2つの応答の紙が違う");
        var row = Assert.Single(await PrintRowsAsync(version));
        Assert.Equal((kind, 1, (string)papers[0]["printId"]!), ((string)row["print_kind"]!, (int)row["print_number"]!, (string)row["id"]!));
        Assert.Equal(kind == "copy" ? (before.Handout, before.Copy + 1, before.Handover) : (before.Handout + 1, before.Copy, before.Handover), await OutputAuditsAsync(w));
    }

    // ---------- 氏名の確かめ ----------

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-590")]
    public async Task DOC18_HZ590_after_a_change_of_name_the_clerk_must_acknowledge_the_registration_seen_and_the_paper_keeps_the_name_of_the_finalization()
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w);
        var first = Guid.NewGuid();
        await PrintOkAsync(w.Clerk, doc, version, requestId: first);

        // 住所だけの直しでは止まらない。要らなかった確かめの ID を送っても、行には残らない
        var addressOnly = await ChangePatientAsync(w, address: "架空県架空市7-7-7");
        await PrintOkAsync(w.Clerk, doc, version, addressOnly);
        Assert.All(await PrintRowsAsync(version), r => Assert.Null(r["acknowledged_demographics_version"]));

        var renamed = await ChangePatientAsync(w, name: "架空　花太郎");
        foreach (var browser in new[] { w.Doctor, w.Nurse, w.Clerk })
        {
            foreach (var (place, json) in new[] { ("一覧", await RowAsync(browser, doc, version)), ("文書", VersionIn(await GetDocAsync(browser, doc), version)) })
            {
                Assert.True(json["patientDemographicsChanged"]!.AsArray().Select(x => (string)x!).SequenceEqual(["name"]), $"{place}：氏名の変化の印がない");
                Assert.Equal(renamed, (string)json["currentDemographicsVersionId"]!, ignoreCase: true);
            }

            Assert.Null(await BlockAsync(w, doc, version, browser)); // 氏名は渡せる状態の表に入らない
        }

        // 医師でない職員が開いても、紙の中身は返る（渡す職員が照らすため）
        Assert.Contains(Objects(await GetDocAsync(w.Clerk, doc)), o => o["pages"] is JsonArray);
        await StoppedAsync(w, NameChanged, () => PrintRawAsync(w.Clerk, doc, version));
        await StoppedAsync(w, NameChanged, () => PrintRawAsync(w.Clerk, doc, version, requestId: first));
        // 別の患者の版・住所だけ直した前の版（氏名が今と違う）・見つからない版の ID では通らない
        foreach (var wrong in new[] { await CurrentVersionIdAsync(w.Q.S.Tenant, w.P2), addressOnly, Guid.NewGuid().ToString() })
            await StoppedAsync(w, NameChanged, () => PrintRawAsync(w.Clerk, doc, version, wrong));

        var second = Guid.NewGuid();
        var printed = await PrintOkAsync(w.Clerk, doc, version, renamed, second);
        foreach (var page in PagesOf(printed))
        {
            var name = string.Concat(page["patientNameLines"]!.AsArray().Select(l => (string)l!));
            Assert.Contains("架空　太郎", name, StringComparison.Ordinal);
            Assert.DoesNotContain("花太郎", name, StringComparison.Ordinal);
            Assert.Null(page["registrationChangeText"]); // 渡すための紙には刷らない（確かめた職員がいる）
        }

        var number = await DemographicsNumberAsync(renamed);
        Assert.Equal(number, (int)(await PrintRowsAsync(version))[^1]["acknowledged_demographics_version"]!);
        // 行に確かめた版が残っているので、氏名が変わらなければ印なしの送り直しも通る
        Assert.Equal(HttpStatusCode.OK, (await PrintRawAsync(w.Clerk, doc, version, requestId: second)).StatusCode);

        // 最初の印刷（確かめの要らなかった行）は、今の ID を付けて送り直しても通らない。新しい要求なら通る
        await StoppedAsync(w, NameChanged, () => PrintRawAsync(w.Clerk, doc, version, renamed, first));
        var changedAgain = await ChangePatientAsync(w, name: "架空　三太郎");
        await StoppedAsync(w, NameChanged, () => PrintRawAsync(w.Clerk, doc, version, renamed));
        await StoppedAsync(w, NameChanged, () => PrintRawAsync(w.Clerk, doc, version, changedAgain, second));
        await PrintOkAsync(w.Clerk, doc, version, changedAgain);

        // 訂正の版は、新しい氏名で確定され、印も確かめも要らない
        var v2 = await NextVersionAsync(w, doc, version);
        Assert.Empty((await RowAsync(w.Clerk, doc, v2))["patientDemographicsChanged"]?.AsArray() ?? []);
        var fresh = PagesOf(await PrintOkAsync(w.Clerk, doc, v2))[0];
        Assert.Contains("三太郎", string.Concat(fresh["patientNameLines"]!.AsArray().Select(l => (string)l!)), StringComparison.Ordinal);
        Assert.Equal("第2版", (string)fresh["versionText"]!);
        Assert.Equal("訂正版。この文書の前の版（第1版まで）は使用しないでください", ((string)fresh["correctionText"]!).TrimEnd('。'));
    }

    /// <summary>確定が「氏名 A・生年月日 X」、第2版が「氏名 B・生年月日 Y（誤り）」、第3版が「氏名 B・生年月日 X」。第2版の ID を、今の登録を確かめた印にさせない（印刷と交付）。</summary>
    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-590")]
    public async Task DOC18_DOC20_HZ590_the_registration_in_between_with_a_wrong_birth_date_is_not_accepted_as_the_one_seen_for_the_print_nor_the_handover()
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w);
        await PrintOkAsync(w.Clerk, doc, version);
        var between = await ChangePatientAsync(w, name: "架空　花太郎", birthDate: "1980-04-20");
        var now = await ChangePatientAsync(w, birthDate: "1980-04-02");

        await StoppedAsync(w, NameChanged, () => PrintRawAsync(w.Clerk, doc, version, between));
        await StoppedAsync(w, NameChanged, () => HandOverRawAsync(w, w.Clerk, doc, version, demographics: between));
        Assert.Empty(await HandoverRowsAsync(version));

        await PrintOkAsync(w.Clerk, doc, version, now);
        await HandOverOkAsync(w, w.Clerk, doc, version, demographics: now);
        var number = await DemographicsNumberAsync(now);
        Assert.Equal(number, (int)(await PrintRowsAsync(version))[^1]["acknowledged_demographics_version"]!);
        Assert.Equal(number, (int)Assert.Single(await HandoverRowsAsync(version))["acknowledged_demographics_version"]!);
    }

    [Theory]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-590")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DOC18_HZ590_a_corrected_birth_date_cannot_be_acknowledged_away_and_needs_a_correction_by_a_physician(bool nameToo)
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w);
        var request = Guid.NewGuid();
        await PrintOkAsync(w.Clerk, doc, version, requestId: request);
        var changed = await ChangePatientAsync(w, name: nameToo ? "架空　花太郎" : null, birthDate: "1975-11-30");

        var row = await RowAsync(w.Clerk, doc, version);
        Assert.Contains("birth_date", row["patientDemographicsChanged"]!.AsArray().Select(x => (string)x!));
        Assert.Equal(BirthChanged, BlockOf(row));
        foreach (var (demographics, id) in new (string?, Guid?)[] { (null, null), (changed, null), (null, request), (changed, request) })
            await StoppedAsync(w, BirthChanged, () => PrintRawAsync(w.Clerk, doc, version, demographics, id));
        await StoppedAsync(w, BirthChanged, () => HandOverRawAsync(w, w.Clerk, doc, version, demographics: changed));
        AssertNoPaper(await GetDocAsync(w.Clerk, doc));
        AssertNoPaper(await GetDocAsync(w.Nurse, doc));

        // 元の値に戻れば通る（比べるのは版の番号でなく値）
        var back = await ChangePatientAsync(w, name: "架空　太郎", birthDate: "1980-04-02");
        Assert.NotEqual(changed, back);
        await PrintOkAsync(w.Clerk, doc, version);

        // 訂正の版は新しい生年月日で確定され、通る
        await ChangePatientAsync(w, birthDate: "1975-11-30");
        var v2 = await NextVersionAsync(w, doc, version);
        var page = PagesOf(await PrintOkAsync(w.Clerk, doc, v2))[0];
        Assert.Matches(@"1975\D+11\D+30(\D|$)", (string)page["birthDateText"]!);
    }

    // ---------- 知らせの確かめ（K4） ----------

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Req", "REQ-602")]
    [Trait("Hazard", "HZ-540")]
    public async Task DOC18_K4_HZ540_a_blocked_correction_stops_the_print_until_a_physician_acknowledges_it_and_only_a_different_one_stops_it_again()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (doc, version) = await LabPlanAsync(w, ("hba1c", s.Hba1c));
        await PrintOkAsync(w.Clerk, doc, version);
        async Task<JsonArray> OpenAsync() => NoticesOf(await RowAsync(w.Doctor, doc, version));

        await BlockedCorrectionAsync(w, s.Accession, "9.90");
        await CannotHandOutAsync(w, doc, version, NoticesOpen);
        var notices = await OpenAsync();
        // 医師でない職員は確かめを記録できない
        foreach (var browser in new[] { w.Clerk, w.Nurse, w.Dietitian, w.Admin })
            Assert.Equal(HttpStatusCode.Forbidden, (await AcknowledgeRawAsync(browser, doc, version, notices)).StatusCode);
        Assert.Equal(NoticesOpen, await BlockAsync(w, doc, version));

        await ReadAsync(await AcknowledgeRawAsync(w.DoctorB, doc, version, notices)); // 医師なら誰でも
        Assert.Null(await BlockAsync(w, doc, version));
        await PrintAndHandOverAsync(w, doc, version);

        await BlockedCorrectionAsync(w, s.Accession, "9.90"); // 同じ中身
        Assert.Null(await BlockAsync(w, doc, version));
        await PrintAndHandOverAsync(w, doc, version);

        await BlockedCorrectionAsync(w, s.Accession, "9.80"); // 違う中身
        await CannotHandOutAsync(w, doc, version, NoticesOpen);
        await ReadAsync(await AcknowledgeRawAsync(w.Doctor, doc, version, await OpenAsync()));
        await PrintAndHandOverAsync(w, doc, version);
    }

    [Theory]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-584")]
    [InlineData("取消", "※写した元が取消された")]
    [InlineData("訂正", "※写した元が訂正された")]
    public async Task DOC18_DOC19_HZ584_a_change_of_the_plan_copied_from_stops_the_print_until_a_physician_acknowledges_it_and_the_copy_shows_it(string change, string stateText)
    {
        var w = await WorldAsync();
        var (sourceDoc, source) = await FinalPlanAsync(w, goal: "架空の前回の目標");
        var (doc, version) = await CopiedPlanAsync(w, source);
        await PrintOkAsync(w.Clerk, doc, version);
        if (change == "取消") await CancelDocAsync(w.Doctor, sourceDoc, source);
        else await NextVersionAsync(w, sourceDoc, source, d => d.Text("goal", "架空の直した目標"));

        await CannotHandOutAsync(w, doc, version, NoticesOpen);
        var copied = await CopyPrintOkAsync(w.Doctor, doc, version);
        Assert.Equal([stateText], StatesOf(copied));
        Assert.Equal(stateText, StateAfter(copied, "架空の前回の目標"));

        await ReadAsync(await AcknowledgeRawAsync(w.Doctor, doc, version, NoticesOf(await RowAsync(w.Doctor, doc, version))));
        Assert.Empty(StatesOf(await PrintOkAsync(w.Clerk, doc, version))); // 渡すための紙には状態を刷らない
        await HandOverOkAsync(w, w.Clerk, doc, version);
    }

    // ---------- 値の日付・紙の文 ----------

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-597")]
    [Trait("Hazard", "HZ-587")]
    public async Task DOC18_HZ597_HZ587_the_value_is_printed_with_its_own_date_and_a_value_changed_by_hand_never_with_the_date_of_the_source()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (yesterday, today, other) = (SlashDate(Yesterday(w.Q.C)), SlashDate(w.Today), DaysFrom(w.Today, -9));
        var doc = await SaveDocAsync(w.Doctor, WithValues(await PlanAsync(w), s));
        // 血糖は手で直して日付なし、身長は手で直して医師が入れた日付、BMI は手で入れて日付なし
        doc = await SaveDocAsync(w.Doctor, doc.Value("fpg", "131").Value("height", "165.4", other).Value("bmi", "26.5"));
        var version = await FinalizeDocAsync(w.Doctor, doc);

        var printed = await PrintOkAsync(w.Clerk, doc, version);

        var body = BodyOf(printed);
        foreach (var expected in new[]
                 {
                     $"7.45 %（{yesterday} 採取）", $"72.5 kg（{today} 測定）", $"152/94 mmHg（{today} 測定）", "131 mg/dL（日付なし）", "26.5 kg/m2（日付なし）",
                 })
            Assert.Contains(expected, body, StringComparison.Ordinal);
        Assert.Matches($@"165\.4 cm（{Regex.Escape(SlashDate(other))}[^）]*）", body);
        // 手で直した・手で入れたという院内の印は、紙に出さない
        foreach (var hidden in new[] { "手で", "差し込み", "未確認" }) Assert.DoesNotContain(hidden, body, StringComparison.Ordinal);
    }

    // ---------- 文書の読みの paper ----------

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Req", "REQ-701")]
    public async Task DOC18_DOC32_the_document_read_gives_the_same_paper_as_the_print_to_the_physician_and_the_clerk_without_number_and_print_time()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (doc, version) = await LabPlanAsync(w, ("hba1c", s.Hba1c));
        var before = (await PrintRowsAsync(version)).Length;
        var printed = (await PrintOkAsync(w.Clerk, doc, version))["paper"]!.DeepClone();
        foreach (var page in printed["pages"]!.AsArray()) (page!["referenceText"], page["issuedText"]) = (null, null);

        foreach (var browser in new[] { w.Doctor, w.DoctorB, w.Nurse, w.Clerk })
        {
            var read = (await GetDocAsync(browser, doc))["paper"] ?? throw new Xunit.Sdk.XunitException("渡せる版の読みに paper がない");
            Assert.True(JsonNode.DeepEquals(printed, read), "読みの紙が、刷った紙と違う");
        }

        Assert.Equal(before + 1, (await PrintRowsAsync(version)).Length); // 読んだだけでは、刷った記録にならない
    }

    // ---------- K1：今の基本情報を1回だけ読む ----------

    /// <summary>
    /// 印刷（交付）の依頼を、検査結果の表のロックで途中に待たせ、その間に生年月日を誤った値に訂正する。どう終わるかは決めない（訂正の前の登録で通ってもよい）。
    /// 決まっているのは、行ができたなら、残った確かめの版が「氏名は確定の時点と違い、生年月日は同じ」（X8）で、その医療機関の書き出しが取り込めることだけ。
    /// </summary>
    [Theory]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-590")]
    [InlineData("印刷", true)]
    [InlineData("印刷", false)]
    [InlineData("交付", true)]
    [InlineData("交付", false)]
    public async Task DOC18_K1_HZ590_a_birth_date_corrected_while_the_request_waits_never_leaves_a_row_that_acknowledges_a_wrong_registration(string operation, bool acknowledged)
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        // 503（待つ時間が作業の単位の上限を超えた）なら、場面を初めからやり直す
        for (var attempt = 1; ; attempt++)
        {
            var (doc, version) = await LabPlanAsync(w, ("hba1c", s.Hba1c));
            await PrintOkAsync(w.Clerk, doc, version);
            var seen = await ChangePatientAsync(w, name: $"架空　改姓{(char)('甲' + attempt)}");
            var method = await MethodIdAsync(w.Clerk);
            var opened = await OpenAsync(w.Clerk, w.P1);

            await using var holder = new NpgsqlConnection(Root.Database.AdminConnectionString);
            await holder.OpenAsync(Ct);
            await using var tx = await holder.BeginTransactionAsync(Ct);
            await using (var command = new NpgsqlCommand("LOCK TABLE orders.lab_result IN ACCESS EXCLUSIVE MODE", holder, tx)) await command.ExecuteNonQueryAsync(Ct);
            var sending = Task.Run(() => operation == "印刷"
                ? PrintRawAsync(w.Clerk, doc, version, acknowledged ? seen : null)
                : w.Clerk.PostAsync($"{Docs}/{doc.Id}/handovers", HandoverBody(doc, version, method, w.E1, demographics: acknowledged ? seen : null)), Ct);
            while (!sending.IsCompleted && await CountAsync("SELECT count(*) FROM pg_stat_activity a WHERE a.datname = current_database() AND cardinality(pg_blocking_pids(a.pid)) > 0") == 0) await Task.Delay(10, Ct);
            Assert.False(sending.IsCompleted, "依頼が、検査結果の表の手前で待たなかった（場面が作れていない）");
            AssertSuccess(await CorrectAsync(w.Clerk, w.P1, opened, birthDate: "1980-04-20", reason: "架空の理由：誤った直し"));
            await tx.RollbackAsync(Ct);
            var response = await sending;

            if (response.StatusCode == HttpStatusCode.ServiceUnavailable && attempt < 5)
            {
                await ChangePatientAsync(w, name: "架空　太郎", birthDate: "1980-04-02");
                await CancelDocAsync(w.Doctor, doc, version);
                continue;
            }

            var made = operation == "印刷" ? (await PrintRowsAsync(version)).Skip(1).ToArray() : await HandoverRowsAsync(version);
            Assert.True(response.IsSuccessStatusCode ? made.Length == 1 : response.StatusCode == HttpStatusCode.Conflict && made.Length == 0, $"応答 {(int)response.StatusCode} と、できた行 {made.Length} が合わない");
            if (!acknowledged) Assert.Empty(made); // 氏名の確かめがない依頼は、どの読み方でも通らない
            foreach (var row in made)
                Assert.True(await RegistrationHoldsAsync(version, (int?)row["acknowledged_demographics_version"]), "残った確かめの版が、氏名が違い生年月日が同じ版でない（取り込めない書き出しになる）");
            return;
        }
    }
}
