using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 結び付けを取り消して同じ患者へ結び付け直した検査結果を、医師が確認するまで、渡すための印刷・写しの印刷・それぞれの送り直し・交付を止めること
/// （#550 の C。docs/specs/documents.md 6.7・6.8 の表の7、22.2 の J1〜J8、13.1 の DOC-18・19・20・36）の受入試験。実装より先に qa が書いた。
/// 結び付け1は医師A が確認し、文書は確定済み。結び付け直しは、取り消した後に同じ P1 へ。
/// </summary>
[Trait("Issue", "550")]
[Trait("Req", "REQ-332")]
[Trait("Req", "REQ-602")]
[Trait("Hazard", "HZ-585")]
[Trait("Hazard", "HZ-589")]
public sealed class Issue550RelinkedPrintTests : Issue550PrintBase
{
    /// <summary>医師の読みの、その出所の (sourceState, linkReviewMissing)。文書と患者の一覧の両方で同じこと。</summary>
    private static async Task<(string State, bool Missing)> SourceAsync(World w, Doc doc, string versionId, string sourceId)
    {
        var found = new List<(string, bool)>();
        foreach (var json in new[] { VersionIn(await GetDocAsync(w.Doctor, doc), versionId), await RowAsync(w.Doctor, doc, versionId) })
            found.AddRange(Objects(json).Where(o => o["sourceState"] is JsonValue && (string?)o["sourceId"] == sourceId)
                .Select(o => ((string)o["sourceState"]!, (bool?)o["linkReviewMissing"] ?? throw new Xunit.Sdk.XunitException("医師の読みの差し込みに linkReviewMissing がない"))));
        return Assert.Single(found.Distinct());
    }

    private static async Task<bool?> NeedsAttentionAsync(World w, Doc doc) => (bool?)DocRowIn(await PatientDocsAsync(w.Doctor, doc.PatientId), doc.Id)["needsAttention"];

    // ---------- J1・J3 ----------

    [Fact]
    [Trait("Hazard", "HZ-528")]
    public async Task J1_J3_DOC18_DOC20_the_document_waits_for_a_physician_to_review_the_result_linked_again_and_that_physician_is_told_when_the_link_is_cancelled_again()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (doc, version) = await LabPlanAsync(w, ("hba1c", s.Hba1c));
        Assert.Equal(("current", false), await SourceAsync(w, doc, version, s.Hba1c.Id));

        await RelinkUnreviewedAsync(w, s.Report);

        await CannotHandOutAsync(w, doc, version, Unreviewed);
        Assert.Equal(("current", true), await SourceAsync(w, doc, version, s.Hba1c.Id));
        Assert.True(await NeedsAttentionAsync(w, doc));
        foreach (var browser in new[] { w.Clerk, w.Nurse })
            foreach (var url in new[] { At(doc), At(doc, "/versions"), $"{Api}/{w.P1}/documents" })
            {
                using var response = await browser.GetAsync(url);
                var raw = await response.Content.ReadAsStringAsync(Ct);
                Assert.True(response.IsSuccessStatusCode, raw);
                foreach (var hidden in new[] { "linkReviewMissing", "needsAttention", "sourceState", "\"pages\"" }) Assert.DoesNotContain(hidden, raw, StringComparison.Ordinal);
            }

        // 文書の書き手でない医師が確認すればよい。文書は直さない
        await ReviewCurrentOkAsync(w.DoctorB, s.Report, w.P1);
        Assert.Null(await BlockAsync(w, doc, version));
        Assert.Equal(("current", false), await SourceAsync(w, doc, version, s.Hba1c.Id));
        Assert.False(await NeedsAttentionAsync(w, doc));
        await PrintAndHandOverAsync(w, doc, version);

        // J3：渡した後に、もう一度取り消す。結び付け2を確認した医師B の知らせに出る
        await UnlinkOkAsync(w.Q, s.Report, w.P1);
        var row = Assert.Single(await UnlinkedDocumentsAsync(w.DoctorB, s.Report));
        Assert.Equal((doc.Id, 1, true, true, w.Today), ((string)row["documentId"]!, (int)row["versionNumber"]!, (bool)row["handoutPrinted"]!, (bool)row["handedOver"]!, (string)row["lastHandedOverOn"]!));
        Assert.Equal(SourceChanged, await BlockAsync(w, doc, version));
        Assert.Equal(("unlinked", false), await SourceAsync(w, doc, version, s.Hba1c.Id));
        Assert.True(await NeedsAttentionAsync(w, doc)); // 交付済みでも数える
    }

    // ---------- #1199 と、印刷・交付が重なるとき ----------

    /// <summary>
    /// 結び付け1を医師A が確認 → 文書を渡す・写しを紹介先に出す → 取消（医師A は知らせを既読） → 同じ患者へ結び付け直す → 誰も確認しないうちに、もう一度取消。
    /// 紙は 6.8 の表の7では止まらない（結び付け直す前に外へ出ている）ので、2回目の知らせで気づけることが頼り（documents.md 14節の4、22.2）。
    /// 1回目の知らせを、結び付け直す前に読んでも、「今は同じ患者に結び付け直されている」の印が付いた後に読んでも、2回目は出る。
    /// </summary>
    [Theory]
    [Trait("Issue", "1199")]
    [Trait("Hazard", "HZ-528")]
    [Trait("Hazard", "HZ-596")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DOC17_HZ589_the_second_cancellation_before_anyone_reviews_tells_the_physician_of_the_first_link_what_was_handed_over_and_what_went_out_as_a_copy(bool readBeforeRelinking)
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w); // 医師A が確認
        var (given, givenVersion) = await LabPlanAsync(w, ("hba1c", s.Hba1c));
        await PrintAndHandOverAsync(w, given, givenVersion);
        var (copied, copiedVersion) = await LabPlanAsync(w, ("hba1c", s.Hba1c));
        await CopyPrintOkAsync(w.DoctorB, copied, copiedVersion, "referral");
        var (kept, _) = await LabPlanAsync(w, ("hba1c", s.Hba1c)); // 対照：紙が外に出ていない
        // 渡した日と写しを刷った日を、今日と違う別々の日に置く（知らせの日が、今日や取消の日でなく、それぞれの行の日であること）
        var (handedOn, copiedOn) = (DaysFrom(w.Today, -3), DaysFrom(w.Today, -2));
        await SetHandedAtAsync(givenVersion, TokyoTime(handedOn));
        await ExecAdminAsync("SET session_replication_role = replica; UPDATE documents.document_print SET printed_at = @a WHERE version_id = @v",
            ("a", TokyoTime(copiedOn).ToUniversalTime()), ("v", Guid.Parse(copiedVersion)));
        await RelinkUnreviewedAsync(w, s.Report, acknowledge: readBeforeRelinking);
        if (!readBeforeRelinking) AssertSuccess(await UnlinkAckAsync(w.Doctor, s.Report, 1, w.P1));
        Assert.Empty(Items(await PendingOkAsync(w.Doctor), "unlinkNotices")); // 1回目は既読。結び付け直しただけでは出ない

        await UnlinkOkAsync(w.Q, s.Report, w.P1);

        var notice = Assert.Single(Items(await PendingOkAsync(w.Doctor), "unlinkNotices"));
        Assert.Equal((s.Report, 2, w.P1), ((string)notice["reportId"]!, (int)notice["linkNo"]!, (string)notice["patientId"]!));
        Assert.Equal(
            new[] { $"{given.Id} 1 True True {handedOn} ", $"{copied.Id} 1 False False  referral:{copiedOn}", $"{kept.Id} 1 False False  " }.Order(StringComparer.Ordinal),
            (await UnlinkedDocumentsAsync(w.Doctor, s.Report)).Select(OutsideOf).Order(StringComparer.Ordinal));
        Assert.Empty(Items(await PendingOkAsync(w.DoctorB), "unlinkNotices")); // 写しを刷っただけの医師には、直接は知らせない（14節の4）
    }

    /// <summary>J3：結び付け直した後に医師B が確認して渡した版は、もう一度の取消で、医師B だけでなく、前の結び付けで確認した医師A の知らせにも、同じ中身で出る。</summary>
    [Fact]
    [Trait("Issue", "1199")]
    [Trait("Hazard", "HZ-528")]
    public async Task J3_DOC17_HZ589_the_version_handed_over_after_the_second_review_is_named_the_same_to_the_physician_of_the_first_link_and_of_the_second()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w); // 医師A が確認
        var (doc, version) = await LabPlanAsync(w, ("hba1c", s.Hba1c));
        await RelinkUnreviewedAsync(w, s.Report);
        await ReviewCurrentOkAsync(w.DoctorB, s.Report, w.P1);
        await PrintAndHandOverAsync(w, doc, version);
        var handedOn = DaysFrom(w.Today, -1);
        await SetHandedAtAsync(version, TokyoTime(handedOn));

        await UnlinkOkAsync(w.Q, s.Report, w.P1);

        foreach (var physician in new[] { w.Doctor, w.DoctorB })
        {
            var notice = Assert.Single(Items(await PendingOkAsync(physician), "unlinkNotices"));
            Assert.Equal((s.Report, 2, w.P1), ((string)notice["reportId"]!, (int)notice["linkNo"]!, (string)notice["patientId"]!));
            Assert.Equal($"{doc.Id} 1 True True {handedOn} ", OutsideOf(Assert.Single(await UnlinkedDocumentsAsync(physician, s.Report))));
        }
    }

    /// <summary>知らせの1行の「文書 版 渡すために刷った 渡した 最後に渡した日 写しの目的:日」。</summary>
    private static string OutsideOf(JsonObject row) =>
        $"{(string)row["documentId"]!} {(int)row["versionNumber"]!} {(bool)row["handoutPrinted"]!} {(bool)row["handedOver"]!} {(string?)row["lastHandedOverOn"]} " +
        string.Join(',', row["copies"]!.AsArray().Select(c => $"{(string)c!["purpose"]!}:{(string)c["lastPrintedOn"]!}"));

    // ---------- J2 ----------

    [Fact]
    public async Task J2_DOC18_DOC20_DOC23_the_paper_printed_before_the_link_was_made_again_is_neither_given_again_nor_handed_over_until_the_review()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (doc, version) = await LabPlanAsync(w, ("hba1c", s.Hba1c));
        var request = Guid.NewGuid();
        var first = await PrintOkAsync(w.Clerk, doc, version, requestId: request);

        await RelinkUnreviewedAsync(w, s.Report);

        await StoppedAsync(w, Unreviewed, () => PrintRawAsync(w.Clerk, doc, version, requestId: request));
        await StoppedAsync(w, Unreviewed, () => HandOverRawAsync(w, w.Clerk, doc, version));
        Assert.Empty(await HandoverRowsAsync(version));

        await ReviewCurrentOkAsync(w.DoctorB, s.Report, w.P1);
        var again = await PrintRawAsync(w.Clerk, doc, version, requestId: request);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.True(JsonNode.DeepEquals(first, await PrintedAsync(again)), "確認の後の送り直しの中身が、最初の印刷と違う");
        await HandOverOkAsync(w, w.Clerk, doc, version);
        Assert.Single(await HandoverRowsAsync(version));
    }

    // ---------- J4 ----------

    [Fact]
    public async Task J4a_a_correction_of_another_item_before_the_review_keeps_it_stopped_and_the_review_lets_it_through()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (doc, version) = await LabPlanAsync(w, ("hba1c", s.Hba1c));
        await RelinkUnreviewedAsync(w, s.Report);

        await CorrectLabAsync(w.Q, s.Accession, hba1c: "7.45", fpg: "139");
        await CannotHandOutAsync(w, doc, version, Unreviewed);

        await ReviewCurrentOkAsync(w.DoctorB, s.Report, w.P1);
        await PrintAndHandOverAsync(w, doc, version);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task J4b_a_correction_of_another_item_after_the_review_does_not_stop_it_although_the_report_is_unreviewed_again(bool relinked)
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (doc, version) = await LabPlanAsync(w, ("hba1c", s.Hba1c));
        if (relinked)
        {
            await RelinkUnreviewedAsync(w, s.Report);
            await ReviewCurrentOkAsync(w.DoctorB, s.Report, w.P1);
        }

        await CorrectLabAsync(w.Q, s.Accession, hba1c: "7.45", fpg: "139");

        Assert.Contains(s.Report, await PendingReportIdsAsync(w.Doctor, "all")); // 場面：報告は未確認に戻っている
        Assert.Null(await BlockAsync(w, doc, version));
        Assert.Equal(("current", false), await SourceAsync(w, doc, version, s.Hba1c.Id));
        await PrintAndHandOverAsync(w, doc, version);
    }

    [Fact]
    [Trait("Hazard", "HZ-588")]
    public async Task J4c_a_correction_of_the_inserted_item_stops_it_as_a_changed_source_and_the_review_does_not_let_it_through()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (doc, version) = await LabPlanAsync(w, ("hba1c", s.Hba1c));
        await RelinkUnreviewedAsync(w, s.Report);

        await CorrectLabAsync(w.Q, s.Accession, hba1c: "7.95");
        await CannotHandOutAsync(w, doc, version, SourceChanged);

        await ReviewCurrentOkAsync(w.DoctorB, s.Report, w.P1);
        await CannotHandOutAsync(w, doc, version, SourceChanged);
    }

    // ---------- J5 ----------

    [Fact]
    public async Task J5_nothing_was_printed_or_handed_over_between_the_link_made_again_and_its_cancellation()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (doc, version) = await LabPlanAsync(w, ("hba1c", s.Hba1c));
        await RelinkUnreviewedAsync(w, s.Report);
        await StoppedAsync(w, Unreviewed, () => PrintRawAsync(w.Clerk, doc, version));
        await StoppedAsync(w, Unreviewed, () => HandOverRawAsync(w, w.Clerk, doc, version, notPrinted: true));
        await StoppedAsync(w, Unreviewed, () => CopyPrintRawAsync(w.DoctorB, doc, version));

        await UnlinkOkAsync(w.Q, s.Report, w.P1);

        await CannotHandOutAsync(w, doc, version, SourceChanged);
        Assert.Empty(await PrintRowsAsync(version));
        Assert.Empty(await HandoverRowsAsync(version));
    }

    // ---------- J6・J7：写し ----------

    [Fact]
    [Trait("Hazard", "HZ-596")]
    public async Task J6_DOC19_HZ596_a_copy_is_not_a_way_around_and_the_physician_who_reviewed_the_new_link_is_told_which_copies_went_out()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (doc, version) = await LabPlanAsync(w, ("hba1c", s.Hba1c));
        var early = Guid.NewGuid();
        await CopyPrintOkAsync(w.DoctorB, doc, version, "other", requestId: early);

        await RelinkUnreviewedAsync(w, s.Report);

        await StoppedAsync(w, Unreviewed, () => CopyPrintRawAsync(w.DoctorB, doc, version));
        await StoppedAsync(w, Unreviewed, () => CopyPrintRawAsync(w.DoctorB, doc, version, "other", requestId: early)); // 取消の前に刷った写しの送り直し
        Assert.Single(await PrintRowsAsync(version));

        await ReviewCurrentOkAsync(w.DoctorB, s.Report, w.P1);
        Assert.Empty(StatesOf(await CopyPrintOkAsync(w.DoctorB, doc, version))); // 確認の後の紙に、状態の段は出ない
        Assert.Equal(HttpStatusCode.OK, (await CopyPrintRawAsync(w.DoctorB, doc, version, "other", requestId: early)).StatusCode);

        await UnlinkOkAsync(w.Q, s.Report, w.P1);
        var row = Assert.Single(await UnlinkedDocumentsAsync(w.DoctorB, s.Report));
        Assert.Equal((false, false), ((bool)row["handoutPrinted"]!, (bool)row["handedOver"]!));
        Assert.Contains(("referral", w.Today), row["copies"]!.AsArray().Select(c => ((string)c!["purpose"]!, (string)c["lastPrintedOn"]!)));
    }

    [Theory]
    [InlineData("差し込んだ項目の訂正")]
    [InlineData("第2版で外した文書の第1版")]
    [InlineData("取消した文書")]
    public async Task J7_DOC19_a_copy_of_a_version_that_can_no_longer_be_handed_over_waits_for_the_review_and_is_never_a_dead_end(string scene)
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (doc, version) = await LabPlanAsync(w, ("hba1c", s.Hba1c));
        string? second = null;
        if (scene == "第2版で外した文書の第1版") second = await NextVersionAsync(w, doc, version, d => d.Source("hba1c", null));
        if (scene == "取消した文書") await CancelDocAsync(w.Doctor, doc, version);
        await RelinkUnreviewedAsync(w, s.Report);
        if (scene == "差し込んだ項目の訂正") await CorrectLabAsync(w.Q, s.Accession, hba1c: "7.95");

        await StoppedAsync(w, Unreviewed, () => CopyPrintRawAsync(w.DoctorB, doc, version));
        // 検査結果のない第2版の写しは、確認の前でも刷れる
        if (second is not null) await CopyPrintOkAsync(w.DoctorB, doc, second);

        await ReviewCurrentOkAsync(w.DoctorB, s.Report, w.P1);

        var copied = await CopyPrintOkAsync(w.DoctorB, doc, version);
        Assert.Equal(scene == "差し込んだ項目の訂正" ? ["※出所が訂正された"] : [], StatesOf(copied));
        if (scene == "差し込んだ項目の訂正") await StoppedAsync(w, SourceChanged, () => PrintRawAsync(w.Clerk, doc, version)); // 渡すための紙は、確認しても出ない
    }

    // ---------- J8 ----------

    [Fact]
    public async Task J8_with_two_reports_linked_again_reviewing_only_one_of_them_lets_nothing_through()
    {
        var w = await WorldAsync();
        var (one, two) = (await ReviewedLabAsync(w, "J8-1"), await ReviewedLabAsync(w, "J8-2", fpg: "133"));
        var (hba1c, fpg) = (await LabAsync(one), await LabAsync(two, "FPG"));
        var (doc, version) = await LabPlanAsync(w, ("hba1c", hba1c), ("fpg", fpg));
        await RelinkUnreviewedAsync(w, one);
        await RelinkUnreviewedAsync(w, two);
        Assert.Equal((("current", true), ("current", true)), (await SourceAsync(w, doc, version, hba1c.Id), await SourceAsync(w, doc, version, fpg.Id)));

        await ReviewCurrentOkAsync(w.DoctorB, one, w.P1);

        await CannotHandOutAsync(w, doc, version, Unreviewed);
        await StoppedAsync(w, Unreviewed, () => CopyPrintRawAsync(w.DoctorB, doc, version));
        Assert.Equal((("current", false), ("current", true)), (await SourceAsync(w, doc, version, hba1c.Id), await SourceAsync(w, doc, version, fpg.Id)));

        await ReviewCurrentOkAsync(w.DoctorB, two, w.P1);
        await PrintAndHandOverAsync(w, doc, version);
        await CopyPrintOkAsync(w.DoctorB, doc, version);
    }
}
