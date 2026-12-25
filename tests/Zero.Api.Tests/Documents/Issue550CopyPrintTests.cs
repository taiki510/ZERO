using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 写しの印刷（#550 の C。docs/specs/documents.md 6.8 の copy、8節、13.1 の DOC-19）の受入試験。実装より先に qa が書いた。
/// 出所の変化の種類ごとの状態の文は <see cref="Issue550PrintTests"/>（渡すための印刷が止まることと同じ場面で見る）、結び付け直した後の未確認は <see cref="Issue550RelinkedPrintTests"/>。
/// </summary>
[Trait("Issue", "550")]
[Trait("Status", "Pending")]
public sealed class Issue550CopyPrintTests : Issue550PrintBase
{
    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Req", "REQ-801")]
    public async Task DOC19_a_copy_needs_a_known_purpose_which_is_kept_in_the_row_and_the_audit_and_a_handout_refuses_the_fields_of_a_copy()
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w);
        var (rows, audits) = (await DocumentsFingerprintAsync(w.Tenant, OutputTables), await OutputAuditsAsync(w));
        foreach (var (what, body) in new[]
                 {
                     ("目的なし", PrintBody(doc, version, "copy")), ("知らない目的", PrintBody(doc, version, "copy", "souvenir")), ("空の目的", PrintBody(doc, version, "copy", "")),
                     ("渡すための印刷に目的", PrintBody(doc, version, "handout", "referral")), ("渡すための印刷に写しの確かめ", PrintBody(doc, version, unlinked: [Guid.NewGuid().ToString()])),
                     ("知らない種類", PrintBody(doc, version, "draft")), ("種類なし", With(PrintBody(doc, version), ("printKind", null))),
                 })
            Assert.True(HttpStatusCode.BadRequest == (await w.Doctor.PostAsync($"{Docs}/{doc.Id}/prints", body)).StatusCode, $"{what}：400 でない");
        Assert.Equal((rows, audits), (await DocumentsFingerprintAsync(w.Tenant, OutputTables), await OutputAuditsAsync(w)));

        foreach (var purpose in new[] { "referral", "disclosure_request", "other" })
        {
            var printed = await CopyPrintOkAsync(w.Doctor, doc, version, purpose);
            var row = (await PrintRowsAsync(version)).Single(r => (string)r["id"]! == (string)printed["printId"]!);
            Assert.Equal(("copy", purpose, false), ((string)row["print_kind"]!, (string)row["purpose"]!, (bool)row["unlinked_sources_acknowledged"]!));
            Assert.Equal(1, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = 'output.printed' AND outcome = 'succeeded' AND patient_id = @p AND to_jsonb(audit_entry)::text LIKE '%\"' || @u || '\"%'",
                ("t", w.Tenant), ("p", Guid.Parse(w.P1)), ("u", purpose)));
        }

        Assert.Equal(0, await DoneAsync(w, "document.printed")); // 写しは output.printed だけ
        foreach (var page in PagesOf(await CopyPrintOkAsync(w.Doctor, doc, version))) Assert.Equal("写し　最新", (string)page["copyText"]!);
    }

    [Theory]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-600")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DOC19_REQ701_only_a_physician_can_print_a_copy_even_of_the_latest_version_that_the_clerk_can_hand_out(bool latest)
    {
        var w = await WorldAsync();
        var (doc, version) = await FinalPlanAsync(w, goal: "目印第一版の目標");
        if (!latest) await NextVersionAsync(w, doc, version);
        var (rows, audits) = (await DocumentsFingerprintAsync(w.Tenant, OutputTables), await OutputAuditsAsync(w));
        foreach (var (role, browser) in new[] { ("看護師", w.Nurse), ("医事職員", w.Clerk), ("管理栄養士", w.Dietitian), ("管理者", w.Admin) })
        {
            var response = await CopyPrintRawAsync(browser, doc, version);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{role}：{(int)response.StatusCode}");
            Assert.DoesNotContain("pages", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        Assert.Equal((rows, audits), (await DocumentsFingerprintAsync(w.Tenant, OutputTables), await OutputAuditsAsync(w)));
        if (latest) await PrintOkAsync(w.Clerk, doc, version); // 対照：渡すための印刷は通る
        await CopyPrintOkAsync(w.DoctorB, doc, version);
    }

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-596")]
    public async Task DOC19_HZ596_every_page_of_a_copy_says_that_it_is_a_copy_and_which_version_replaced_it_or_that_the_document_was_cancelled()
    {
        var w = await WorldAsync();
        // 2枚になる紹介状（1000字まで書ける文の欄を2つ）
        var template = await CreateTemplateOkAsync(w.Admin, "referral", "架空の長い紹介状", F("identity", "patient_identity", "患者"), F("t1", "text", "経過", "general"), F("t2", "text", "所見", "general"));
        var doc = await NewDocAsync(w.Doctor, w.E1, w.P1, template);
        doc = await SaveDocAsync(w.Doctor, doc.Text("t1", new string('経', 28 * ValueWidth)).Text("t2", new string('所', 28 * ValueWidth)));
        var v1 = await FinalizeDocAsync(w.Doctor, doc);
        var v2 = await NextVersionAsync(w, doc, v1);
        var v3 = await NextVersionAsync(w, doc, v2);

        async Task Check(string version, string copyText, string? correctionText)
        {
            var pages = PagesOf(await CopyPrintOkAsync(w.Doctor, doc, version));
            Assert.True(pages.Length >= 2, "場面の誤り：2枚にならない");
            foreach (var page in pages)
            {
                Assert.Equal(copyText, (string)page["copyText"]!);
                Assert.Equal(correctionText, ((string?)page["correctionText"])?.TrimEnd('。'));
            }
        }

        const string second = "訂正版。この文書の前の版（第1版まで）は使用しないでください";
        const string third = "訂正版。この文書の前の版（第2版まで）は使用しないでください";
        await Check(v1, "写し　訂正済み（第3版に置き換え）", null);
        await Check(v2, "写し　訂正済み（第3版に置き換え）", second);
        await Check(v3, "写し　最新", third);
        await CancelDocAsync(w.Doctor, doc, v3);
        var cancelled = PagesOf(await CopyPrintOkAsync(w.Doctor, doc, v3))[0];
        Assert.Matches($@"^写し　取消（.*{System.Text.RegularExpressions.Regex.Escape(SlashDate(w.Today))}.*）$", (string)cancelled["copyText"]!);
    }

    [Theory]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-590")]
    [InlineData("架空　花太郎", null, "※確定の後に、氏名の登録が変わった")]
    [InlineData(null, "1980-04-20", "※確定の後に、生年月日の登録が変わった")]
    [InlineData("架空　花太郎", "1980-04-20", "※確定の後に、氏名と生年月日の登録が変わった")]
    public async Task DOC19_HZ590_a_copy_is_not_stopped_by_a_change_of_registration_but_every_page_says_it_without_the_new_values(string? name, string? birthDate, string text)
    {
        var w = await WorldAsync();
        var template = await CreateTemplateOkAsync(w.Admin, "referral", "架空の長い紹介状", F("identity", "patient_identity", "患者"), F("t1", "text", "経過", "general"), F("t2", "text", "所見", "general"));
        var doc = await NewDocAsync(w.Doctor, w.E1, w.P1, template);
        var (t1, t2) = (new string('経', 28 * ValueWidth), new string('所', 28 * ValueWidth));
        doc = await SaveDocAsync(w.Doctor, doc.Text("t1", t1).Text("t2", t2));
        var version = await FinalizeDocAsync(w.Doctor, doc);
        var request = Guid.NewGuid();
        Assert.All(PagesOf(await CopyPrintOkAsync(w.Doctor, doc, version, requestId: request)), p => Assert.Null(p["registrationChangeText"]));

        await ChangePatientAsync(w, name, birthDate);

        var printed = await CopyPrintOkAsync(w.Doctor, doc, version);
        var pages = PagesOf(printed);
        Assert.True(pages.Length >= 2, "場面の誤り：2枚にならない");
        foreach (var page in pages)
        {
            Assert.Equal(text, (string)page["registrationChangeText"]!);
            var head = string.Concat(page["patientNameLines"]!.AsArray().Select(l => (string)l!)) + (string)page["birthDateText"]!;
            Assert.Contains("架空　太郎", head, StringComparison.Ordinal);
            Assert.Matches(@"1980\D+0?4\D+0?2(\D|$)", head);
        }

        Assert.Contains(t1, BodyOf(printed), StringComparison.Ordinal); // 頭が高くなって段が減っても、文は欠けない
        Assert.Contains(t2, BodyOf(printed), StringComparison.Ordinal);
        Assert.DoesNotContain("花太郎", printed.ToJsonString(Plain), StringComparison.Ordinal);
        await StoppedAsync(w, "print-content-changed", () => CopyPrintRawAsync(w.Doctor, doc, version, requestId: request));
        Assert.All(await PrintRowsAsync(version), r => Assert.Null(r["acknowledged_demographics_version"]));
    }

    [Fact]
    [Trait("Req", "REQ-602")]
    [Trait("Hazard", "HZ-540")]
    public async Task DOC19_HZ540_a_blocked_correction_is_shown_under_the_value_of_a_copy()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (doc, version) = await LabPlanAsync(w, ("hba1c", s.Hba1c), ("weight", s.Weight));
        await BlockedCorrectionAsync(w, s.Accession, "9.90");

        var copied = await CopyPrintOkAsync(w.Doctor, doc, version);

        Assert.Equal(["※取り込めていない訂正あり"], StatesOf(copied));
        Assert.Equal("※取り込めていない訂正あり", StateAfter(copied, "7.45 %"));
        Assert.DoesNotContain("9.90", BodyOf(copied), StringComparison.Ordinal);
    }

    /// <summary>病名の転帰の更新は「訂正された」でなく「新しい版に変わった」と言う（訂正と読むと、紙の病名が誤りだったと読まれる）。</summary>
    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-588")]
    public async Task DOC19_HZ588_an_updated_outcome_of_a_disease_is_shown_as_a_newer_version_and_not_as_a_correction()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var letter = await SaveDocAsync(w.Doctor, (await LetterAsync(w)).List("diseases", s.Disease));
        var version = await FinalizeDocAsync(w.Doctor, letter);
        await ChangeDiseaseAsync(w, w.E1, w.P1, s.DiseaseId, s.Disease.Id, "outcome", DiseaseOf("架空の病名甲", outcome: "cured", on: w.Today));

        Assert.Equal(["※新しい版に変わった"], StatesOf(await CopyPrintOkAsync(w.Doctor, letter, version)));
    }

    // ---------- 別の患者の値 ----------

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-589")]
    [Trait("Hazard", "HZ-596")]
    public async Task DOC19_HZ589_a_copy_with_values_of_another_patient_needs_exactly_the_rows_that_are_of_another_patient_now()
    {
        var w = await WorldAsync();
        var (one, two) = (await ReviewedLabAsync(w, "CP-1"), await ReviewedLabAsync(w, "CP-2", fpg: "133"));
        var (hba1c, fpg) = (await LabAsync(one), await LabAsync(two, "FPG"));
        var pre = await PreinterviewAsync(w.Q, w.P1, w.E1, (Weight, "72.5"));
        var (doc, version) = await LabPlanAsync(w, ("hba1c", hba1c), ("fpg", fpg), ("weight", await PreAsync(pre, Weight)));
        var (rowOne, rowTwo, rowWeight) = (await SourceRowAsync(version, hba1c.Id), await SourceRowAsync(version, fpg.Id), await SourceRowAsync(version, (await PreAsync(pre, Weight)).Id));
        Assert.Contains(rowOne, (await GetVersionAsync(w.Doctor, doc, version)).ToJsonString(), StringComparison.OrdinalIgnoreCase); // 送る ID は、医師の版の中身にある
        var request = Guid.NewGuid();
        await CopyPrintOkAsync(w.Doctor, doc, version, requestId: request);
        // 別の患者の値がないのに一覧を送っても通らない（余分）
        await StoppedAsync(w, CopyUnlinked, () => CopyPrintRawAsync(w.Doctor, doc, version, unlinked: [rowOne]));

        await UnlinkOkAsync(w.Q, one, w.P1);
        foreach (var wrong in new[] { null, Array.Empty<string>(), [rowTwo], [rowOne, rowTwo], [rowOne, rowWeight], [hba1c.Id], [Guid.NewGuid().ToString()] })
            await StoppedAsync(w, CopyUnlinked, () => CopyPrintRawAsync(w.Doctor, doc, version, unlinked: wrong));
        await StoppedAsync(w, CopyUnlinked, () => CopyPrintRawAsync(w.Doctor, doc, version, requestId: request));
        await StoppedAsync(w, "print-content-changed", () => CopyPrintRawAsync(w.Doctor, doc, version, unlinked: [rowOne], requestId: request));

        var second = Guid.NewGuid();
        var printed = await CopyPrintOkAsync(w.Doctor, doc, version, unlinked: [rowOne], requestId: second);
        Assert.Equal(["※別の患者の値だった"], StatesOf(printed));
        Assert.Equal("※別の患者の値だった", StateAfter(printed, "7.40 %")); // 元の値は伏せない
        Assert.True((bool)(await PrintRowsAsync(version)).Single(r => (string)r["id"]! == (string)printed["printId"]!)["unlinked_sources_acknowledged"]!);

        // 確かめた後に、別の行も別の患者の値になった：前の一覧では通らない
        await UnlinkOkAsync(w.Q, two, w.P1);
        await StoppedAsync(w, CopyUnlinked, () => CopyPrintRawAsync(w.Doctor, doc, version, unlinked: [rowOne]));
        await StoppedAsync(w, CopyUnlinked, () => CopyPrintRawAsync(w.Doctor, doc, version, unlinked: [rowOne], requestId: second));
        await StoppedAsync(w, "print-content-changed", () => CopyPrintRawAsync(w.Doctor, doc, version, unlinked: [rowOne, rowTwo], requestId: second));
        Assert.Equal(["※別の患者の値だった", "※別の患者の値だった"], StatesOf(await CopyPrintOkAsync(w.Doctor, doc, version, unlinked: [rowTwo, rowOne])));
    }

    [Fact]
    [Trait("Req", "REQ-332")]
    [Trait("Hazard", "HZ-589")]
    public async Task DOC19_HZ589_a_copy_is_stopped_while_the_sources_cannot_be_read_and_a_version_without_lab_results_is_not()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (doc, version) = await LabPlanAsync(w, ("hba1c", s.Hba1c));
        var letter = await LetterAsync(w);
        var plain = await FinalizeDocAsync(w.Doctor, letter);
        var row = await SourceRowAsync(version, s.Hba1c.Id);
        await BreakLabReadsAsync();

        await StoppedAsync(w, Unreadable, () => CopyPrintRawAsync(w.Doctor, doc, version));
        await StoppedAsync(w, Unreadable, () => CopyPrintRawAsync(w.Doctor, doc, version, unlinked: [row]));
        await CopyPrintOkAsync(w.Doctor, letter, plain);

        await RestoreLabReadsAsync();
        await CopyPrintOkAsync(w.Doctor, doc, version);
    }
}
