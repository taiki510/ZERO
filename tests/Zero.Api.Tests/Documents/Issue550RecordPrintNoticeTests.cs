using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 記録の版を刷った医師への、結び付けの取消の知らせ（#550 の D。docs/specs/documents.md 7.4.4、13.1 の DOC-37、23.2 の R2・R8・R9・R11〜R20、PR #1237 の申し送り1・3）の受入試験。実装より先に qa が書いた。
/// 医師 C は P1 のどの報告にも確認も対応の指示もしていない（1つでもしていると、取消の候補の絞りに C が入り、刷っただけの医師の抜けを見逃す。23.2）。医師 D は関わりがない。
/// 操作の順番を入れ替えて確かめる試験は <see cref="Issue550RecordPrintOrderTests"/>。
/// </summary>
[Trait("Issue", "550")]
[Trait("Req", "REQ-324")]
[Trait("Hazard", "HZ-528")]
public sealed class Issue550RecordPrintNoticeTests : Issue550RecordPrintBase
{
    private const string Followups = "/api/lab-followups";

    [Fact]
    public async Task R2_HZ528_the_doctor_who_only_printed_gets_the_notice_with_the_version_the_purpose_and_the_day_until_it_is_read()
    {
        var w = await WorldAsync();
        var ((c, _), (d, _)) = (await AnotherDoctorAsync(w, 71), await AnotherDoctorAsync(w, 72));
        var a = await LabAsync(w.Q, "N2-A");
        var version = await QuotedAsync(w, w.Doctor, await ValueAsync(a));
        await RecordPrintOkAsync(c, version);
        var before = await NoticeCountAsync(c);
        await UnlinkOkAsync(w.Q, a, w.P1);

        var notice = await NoticeOkAsync(c, a);
        AssertOnlyPrinted(notice);
        Assert.Equal("this-report", (string)notice["basis"]!);
        Assert.Empty(notice["remaining"]!.AsArray());
        var row = Assert.Single(VersionsOf(notice));
        Assert.Equal((version.RecordId, version.VersionId, 1, "physician_soap", w.Today, true, false),
            ((string)row["recordId"]!, (string)row["versionId"]!, (int)row["versionNumber"]!, (string)row["recordType"]!, (string)row["serviceDate"]!, (bool)row["isCurrent"]!, (bool)row["voided"]!));
        Assert.Equal(w.DoctorId, (string)row["finalizedBy"]!["staffId"]!);
        Assert.Equal([("referral", w.Today, (string?)w.Today)], CopiesOf(row));
        foreach (var value in new[] { "架空の訴え", "架空の所見", "架空の評価", "架空の計画", "7.40" }) Assert.DoesNotContain(value, IdentifierNoise.StripTimingFractions(notice.ToJsonString(Plain)), StringComparison.Ordinal); // 値・4欄は返さない。時刻の小数部（…:47.40…）は除いて探す（#1553）
        Assert.Equal(before + 1, await NoticeCountAsync(c));

        await AssertNotConcernedAsync(w, d, a);
        Assert.Equal(0, await NoticeCountAsync(d));
        AssertSuccess(await UnlinkAckAsync(c, a, 1, w.P1));
        Assert.Null(await NoticeAsync(c, a));
        Assert.Equal(before, await NoticeCountAsync(c));
    }

    [Fact]
    [Trait("Hazard", "HZ-589")]
    public async Task R8_a_print_made_with_the_acknowledgement_while_the_link_was_removed_raises_no_notice_and_is_not_counted_as_a_copy()
    {
        var w = await WorldAsync();
        var (c, _) = await AnotherDoctorAsync(w, 71);
        var a = await LabAsync(w.Q, "N8-A");
        var value = await ValueAsync(a);
        var version = await QuotedAsync(w, w.Doctor, value);
        await UnlinkOkAsync(w.Q, a, w.P1);
        var printed = await RecordPrintOkAsync(c, version, unlinked: [await QuotationIdAsync(version, value)]);
        Assert.Equal([AnotherPatient], StatesOf(printed));
        Assert.Empty(await PrintedLinksAsync(printed));

        await AssertNotConcernedAsync(w, c, a);
        await LinkAgainAsync(w, a, 2);
        await ReviewCurrentOkAsync(w.DoctorB, a, w.P1);
        await UnlinkOkAsync(w.Q, a, w.P1);

        foreach (var link in new[] { 1, 2 }) await AssertNotConcernedAsync(w, c, a, link);
        var notice = await NoticeOkAsync(w.DoctorB, a, 2);
        Assert.Equal([ByReview], InvolvementOf(notice));
        Assert.Empty(CopiesOf(VersionRowOf(notice, version)));
    }

    [Fact]
    public async Task R9_HZ528_two_unlinks_of_the_same_report_are_two_notices_and_reading_one_leaves_the_other()
    {
        var w = await WorldAsync();
        var (c, _) = await AnotherDoctorAsync(w, 71);
        var a = await LabAsync(w.Q, "N9-A");
        var version = await QuotedAsync(w, w.Doctor, await ValueAsync(a));
        await RecordPrintOkAsync(c, version);
        await RelinkUnreviewedAsync(w, a, acknowledge: false);
        await UnlinkOkAsync(w.Q, a, w.P1);

        foreach (var link in new[] { 1, 2 })
        {
            var notice = await NoticeOkAsync(c, a, link);
            AssertOnlyPrinted(notice);
            Assert.Equal([("referral", w.Today, (string?)w.Today)], CopiesOf(VersionRowOf(notice, version)));
        }

        AssertSuccess(await UnlinkAckAsync(c, a, 1, w.P1));
        Assert.Null(await NoticeAsync(c, a, 1));
        await NoticeOkAsync(c, a, 2);
    }

    /// <summary>
    /// 印刷が結び付けを読んだ後、行を書く前に、取消が確定する。印刷の表を別の接続で、読めるが書けない強さでロックして待たせ、印刷が待っていることを DB で確かめてから取り消す。
    /// 混んで印刷の側が lock_timeout（5秒）で先に終わったら、その回は順番を作れていないので、新しい報告でやり直す（3回まで）。
    /// </summary>
    [Fact]
    public async Task R11_HZ528_an_unlink_that_commits_while_the_print_is_waiting_to_write_still_reaches_the_doctor_who_printed()
    {
        var w = await WorldAsync();
        var (c, _) = await AnotherDoctorAsync(w, 71);
        for (var attempt = 1; ; attempt++)
        {
            var a = await OtherSpecimenAsync(w, $"N11-{attempt}");
            var version = await QuotedAsync(w, w.Doctor, await ValueAsync(a));
            if (attempt > 1) await ReviewCurrentOkAsync(w.DoctorB, a, w.P1); // 前の回に取り消した報告と同じ採取日なので、確認がないと疑いで止まる
            var link = await LiveLinkIdAsync(a);
            await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
            await connection.OpenAsync(Ct);
            await using var transaction = await connection.BeginTransactionAsync(Ct);
            await using (var hold = new NpgsqlCommand($"LOCK TABLE {PrintTable} IN SHARE MODE", connection, transaction)) await hold.ExecuteNonQueryAsync(Ct);

            var printing = RecordPrintRawAsync(c, version);
            async Task<bool> WaitingAsync() => await CountAsync($"SELECT count(*) FROM pg_locks WHERE relation = '{PrintTable}'::regclass AND NOT granted") > 0;
            while (!await WaitingAsync() && !printing.IsCompleted) await Task.Delay(20, Ct);
            Assert.False(printing.IsCompletedSuccessfully && (await printing).StatusCode == HttpStatusCode.Created, "ロックで待たずに刷れた（印刷の行を書いていない）");
            await UnlinkOkAsync(w.Q, a, w.P1);
            var ordered = await WaitingAsync(); // 取消が確定した後も、印刷はまだ書いていない
            await transaction.RollbackAsync(Ct);
            var response = await printing;
            if (!ordered && response.StatusCode != HttpStatusCode.Created)
            {
                response.Dispose();
                Assert.True(attempt < 3, "印刷を待たせている間に取り消す順番を、3回とも作れなかった");
                continue;
            }

            var printed = await RecordPrintedAsync(response);
            Assert.True(ordered, "取消が確定する前に、印刷が終わっていた");
            Assert.Equal(LinkRows((a, link)), await PrintedLinksAsync(printed));
            var notice = await NoticeOkAsync(c, a);
            AssertOnlyPrinted(notice);
            Assert.Equal([("referral", w.Today, (string?)w.Today)], CopiesOf(VersionRowOf(notice, version)));
            return;
        }
    }

    [Fact]
    public async Task R12_old_versions_voided_records_and_versions_never_printed_are_listed_and_a_version_without_the_quotation_is_not()
    {
        var w = await WorldAsync();
        var (c, _) = await AnotherDoctorAsync(w, 71);
        var a = await LabAsync(w.Q, "N12-A");
        var value = await ValueAsync(a);
        var first = await QuotedAsync(w, w.Doctor, value);
        var second = await CorrectedAsync(w.Doctor, first, []);
        var voided = await QuotedAsync(w, w.Doctor, value);
        await VoidAsync(w.Doctor, voided);
        var never = await QuotedAsync(w, w.Doctor, value);
        foreach (var version in new[] { first, second, voided }) await RecordPrintOkAsync(c, version);
        await UnlinkOkAsync(w.Q, a, w.P1);

        var notice = await NoticeOkAsync(c, a);
        Assert.Equal(new[] { first.VersionId, voided.VersionId, never.VersionId }.Order(StringComparer.Ordinal), VersionsOf(notice).Select(v => (string)v["versionId"]!).Order(StringComparer.Ordinal));
        var (old, gone, unprinted) = (VersionRowOf(notice, first), VersionRowOf(notice, voided), VersionRowOf(notice, never));
        Assert.Equal((false, false, 1), ((bool)old["isCurrent"]!, (bool)old["voided"]!, CopiesOf(old).Length));
        Assert.Equal((true, 1), ((bool)gone["voided"]!, CopiesOf(gone).Length));
        Assert.Equal((true, false, 0), ((bool)unprinted["isCurrent"]!, (bool)unprinted["voided"]!, CopiesOf(unprinted).Length));
    }

    [Fact]
    public async Task R13_R17_HZ528_a_print_of_the_resend_that_remains_is_shown_at_the_side_of_the_resend_and_follows_it_when_it_is_unlinked_too()
    {
        var w = await WorldAsync();
        var ((c, _), (d, _)) = (await AnotherDoctorAsync(w, 71), await AnotherDoctorAsync(w, 72));
        var (a, x) = (await LabAsync(w.Q, "N13-A"), await LabAsync(w.Q, "N13-X"));
        var version = await QuotedAsync(w, w.Doctor, await ValueAsync(x));
        await RecordPrintOkAsync(c, version);
        await UnlinkOkAsync(w.Q, a, w.P1);

        async Task RemainingSideAsync()
        {
            var notice = await NoticeOkAsync(c, a);
            AssertOnlyPrinted(notice);
            Assert.Equal("remaining-report", (string)notice["basis"]!);
            Assert.Empty(VersionsOf(notice)); // A を引用した記録はない
            var row = Assert.Single(VersionsOf(RemainingOf(notice, x)));
            Assert.Equal((version.RecordId, version.VersionId, true), ((string)row["recordId"]!, (string)row["versionId"]!, (bool)row["isCurrent"]!));
            Assert.Equal([("referral", w.Today, (string?)w.Today)], CopiesOf(row));
        }

        // R13
        await RemainingSideAsync();
        await AssertNotConcernedAsync(w, d, a);
        await LinkAgainAsync(w, a, 2);
        await RemainingSideAsync(); // 結び付け直しても、既読にするまで残る

        // R17：X も取り消すと、A の知らせは X の知らせに替わり、X を結び付け直すと A の知らせも戻る
        await UnlinkOkAsync(w.Q, x, w.P1);
        Assert.Null(await NoticeAsync(c, a));
        var own = await NoticeOkAsync(c, x);
        Assert.Equal([ByPrint], InvolvementOf(own));
        Assert.Equal([("referral", w.Today, (string?)w.Today)], CopiesOf(VersionRowOf(own, version)));
        await LinkAgainAsync(w, x, 2);
        await RemainingSideAsync();
        await NoticeOkAsync(c, x);

        AssertSuccess(await UnlinkAckAsync(c, a, 1, w.P1));
        Assert.Null(await NoticeAsync(c, a));
    }

    [Fact]
    public async Task R15_HZ528_the_reviewer_and_the_printer_get_the_same_notice_with_their_own_involvement_and_their_own_day()
    {
        var w = await WorldAsync();
        var (c, _) = await AnotherDoctorAsync(w, 71);
        var (a, x) = (await LabAsync(w.Q, "N15-A"), await LabAsync(w.Q, "N15-X"));
        var version = await QuotedAsync(w, w.Doctor, await ValueAsync(x));
        await ReviewCurrentOkAsync(w.DoctorB, x, w.P1);
        await UnlinkOkAsync(w.Q, a, w.P1);
        await RecordPrintOkAsync(c, version);

        var reviewer = await NoticeOkAsync(w.DoctorB, a);
        Assert.Equal([ByReview], InvolvementOf(reviewer));
        Assert.True((bool)RemainingOf(reviewer, x)["reviewedByMe"]!);
        Assert.Equal([("referral", w.Today, null)], CopiesOf(VersionRowOf(RemainingOf(reviewer, x), version)));
        var printer = await NoticeOkAsync(c, a);
        AssertOnlyPrinted(printer);
        Assert.Equal([("referral", w.Today, (string?)w.Today)], CopiesOf(VersionRowOf(RemainingOf(printer, x), version)));
    }

    /// <summary>R19：同じ版を2人の医師が別の日に刷る。日は、誰かの最後の日と、読んでいる医師の最後の日を分けて出す。目的ごとに1行。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task R19_HZ528_the_last_day_and_my_last_day_are_separate_and_both_reasons_are_listed_for_a_doctor_who_also_reviewed(bool alsoReviewed)
    {
        var w = await WorldAsync();
        var ((c, _), (e, _)) = (await AnotherDoctorAsync(w, 71), await AnotherDoctorAsync(w, 73));
        var (a, x) = (await LabAsync(w.Q, "N19-A"), await LabAsync(w.Q, "N19-X"));
        var version = await QuotedAsync(w, w.Doctor, await ValueAsync(x));
        var (early, dayC, dayE) = (DaysFrom(w.Today, -9), DaysFrom(w.Today, -3), DaysFrom(w.Today, -1));
        await SetPrintedAtAsync(await RecordPrintOkAsync(c, version), TokyoTime(early));
        await SetPrintedAtAsync(await RecordPrintOkAsync(c, version), TokyoTime(dayC, 0, 5)); // 日本の日付の境目（UTC では前の日）
        await SetPrintedAtAsync(await RecordPrintOkAsync(e, version), TokyoTime(dayE));
        await RecordPrintOkAsync(e, version, "other");
        if (alsoReviewed) await ReviewCurrentOkAsync(c, a, w.P1);
        await UnlinkOkAsync(w.Q, a, w.P1);

        var mine = await NoticeOkAsync(c, a);
        Assert.Equal([("other", w.Today, null), ("referral", dayE, (string?)dayC)], CopiesOf(VersionRowOf(RemainingOf(mine, x), version)));
        Assert.Equal(alsoReviewed ? [ByPrint, ByReview] : [ByPrint], InvolvementOf(mine));
        Assert.Equal(alsoReviewed ? "this-report" : "remaining-report", (string)mine["basis"]!);
        var theirs = await NoticeOkAsync(e, a);
        Assert.Equal([("other", w.Today, (string?)w.Today), ("referral", dayE, (string?)dayE)], CopiesOf(VersionRowOf(RemainingOf(theirs, x), version)));
        Assert.Equal([ByPrint], InvolvementOf(theirs));
    }

    [Fact]
    [Trait("Hazard", "HZ-589")]
    public async Task R20_HZ589_a_document_with_the_resend_that_was_handed_over_is_shown_at_the_side_of_the_resend()
    {
        var w = await WorldAsync();
        var (a, x) = (await LabAsync(w.Q, "N20-A"), await LabAsync(w.Q, "N20-X"));
        await ReviewCurrentOkAsync(w.DoctorB, x, w.P1);
        var (doc, version) = await LabPlanAsync(w, ("hba1c", await LabAsync(x)));
        await PrintAndHandOverAsync(w, doc, version);
        await CopyPrintOkAsync(w.Doctor, doc, version, "disclosure_request");
        await UnlinkOkAsync(w.Q, a, w.P1);

        var notice = await NoticeOkAsync(w.DoctorB, a);
        Assert.Empty(notice["documentVersions"]!.AsArray());
        var row = Assert.Single((RemainingOf(notice, x)["documentVersions"] as JsonArray ?? throw new Xunit.Sdk.XunitException("remaining の行に documentVersions がない")).Select(v => v!.AsObject()));
        Assert.Equal((doc.Id, 1, true, true, w.Today), ((string)row["documentId"]!, (int)row["versionNumber"]!, (bool)row["isCurrent"]!, (bool)row["handedOver"]!, (string)row["lastHandedOverOn"]!));
        var copy = Assert.Single(row["copies"]!.AsArray());
        Assert.Equal(("disclosure_request", w.Today), ((string)copy!["purpose"]!, (string)copy["lastPrintedOn"]!));
    }

    /// <summary>
    /// PR #1237 の申し送り1：「記録を刷った」は、その取消の結び付けか、それより前の結び付けで刷ったときだけ。後の結び付けで刷った医師の、前の取消の知らせに付けると、
    /// 知らせのどこにも自分の刷った日がないのに「記録を刷った」と出る（7.4.4 の「record-printed があれば myLastPrintedOn の入った行が必ずある」に反する）。
    /// </summary>
    [Fact]
    public async Task R2_HZ528_a_print_made_under_a_later_link_is_not_a_reason_of_the_notice_of_an_earlier_link()
    {
        var w = await WorldAsync();
        var (c, _) = await AnotherDoctorAsync(w, 71);
        var a = await LabAsync(w.Q, "N1-A");
        var version = await QuotedAsync(w, w.Doctor, await ValueAsync(a));
        await ReviewCurrentOkAsync(c, a, w.P1);
        await RelinkUnreviewedAsync(w, a, acknowledge: false); // C は既読にしていない
        await ReviewCurrentOkAsync(w.DoctorB, a, w.P1);
        await RecordPrintOkAsync(c, version);

        var first = await NoticeOkAsync(c, a, 1);
        Assert.Equal([ByReview], InvolvementOf(first));
        Assert.Empty(CopiesOf(VersionRowOf(first, version)));

        await UnlinkOkAsync(w.Q, a, w.P1);
        var second = await NoticeOkAsync(c, a, 2);
        Assert.Equal([ByPrint, ByReview], InvolvementOf(second));
        Assert.Equal([("referral", w.Today, (string?)w.Today)], CopiesOf(VersionRowOf(second, version)));
        Assert.Equal([ByReview], InvolvementOf(await NoticeOkAsync(c, a, 1)));
    }

    /// <summary>同じ報告が、先に P1' に、後で P1 に結び付いた。どちらの患者の知らせにも、もう片方の患者の記録の版・刷ったことが出ない。</summary>
    [Fact]
    [Trait("Hazard", "HZ-001")]
    public async Task DOC37_HZ001_the_notice_of_one_patient_never_lists_a_version_of_the_other_patient()
    {
        var w = await WorldAsync();
        var (c, _) = await AnotherDoctorAsync(w, 71);
        await ImportOkAsync(w.Clerk, Batch(TwoItems(w.Q.C, "NP-A", 1, collected: Yesterday(w.Q.C), reported: Yesterday(w.Q.C), viaOrder: false)));
        var a = await ReportIdAsync(w.Q.C, "NP-A");
        AssertSuccess(await LinkSeeingUnlinksAsync(w.Clerk, a, w.P2, await DemographicsVersionOfAsync(w.Clerk, w.P2), reviewer: w.Q.C.S.PhysicianStaff.StaffId, reason: "架空の理由：受付の控えと合った"));
        var value = await ValueAsync(a);
        var theirs = await QuotedAtAsync(w.Doctor, w.P2, w.E2, value);
        await RecordPrintOkAsync(c, theirs);
        await UnlinkOkAsync(w.Q, a, w.P2);
        await LinkAgainAsync(w, a, 2);
        var x = await LabAsync(w.Q, "NP-X");
        var own = await QuotedAsync(w, w.Doctor, value);
        var ownX = await QuotedAsync(w, w.Doctor, await ValueAsync(x));
        await RecordPrintOkAsync(c, own);
        await RecordPrintOkAsync(c, ownX);
        await UnlinkOkAsync(w.Q, a, w.P1);

        var (former, latter) = (await NoticeOkAsync(c, a, 1), await NoticeOkAsync(c, a, 2));
        Assert.Equal((w.P2, w.P1), ((string)former["patientId"]!, (string)latter["patientId"]!));
        Assert.Equal([theirs.VersionId], VersionsOf(former).Select(v => (string)v["versionId"]!));
        Assert.Equal([own.VersionId], VersionsOf(latter).Select(v => (string)v["versionId"]!));
        Assert.Equal([ownX.VersionId], VersionsOf(RemainingOf(latter, x)).Select(v => (string)v["versionId"]!));
        foreach (var id in new[] { own.VersionId, own.RecordId, ownX.VersionId }) Assert.DoesNotContain(id, former.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        foreach (var id in new[] { theirs.VersionId, theirs.RecordId }) Assert.DoesNotContain(id, latter.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>足した項目は、医師だけが読む取消の知らせにだけ出る。対応の一覧・報告の詳細（同じ「残っている報告」の行を使う）・検査結果の読みには、どの職種の応答にも出ない（PR #1237 の申し送り3）。</summary>
    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-600")]
    public async Task DOC37_HZ600_the_added_items_are_only_in_the_notice_of_the_doctor_and_in_no_other_answer()
    {
        var w = await WorldAsync();
        var (c, _) = await AnotherDoctorAsync(w, 71);
        var (a, x) = (await LabAsync(w.Q, "NL-A"), await LabAsync(w.Q, "NL-X"));
        var version = await QuotedAsync(w, w.Doctor, await ValueAsync(a), await ValueAsync(x));
        await RecordPrintOkAsync(c, version);
        // 対応の一覧に、残っている X の対応（items）と、取り消した A の対応の知らせ（unlinkNotices）の両方が出る場面にする。
        var kind = await ReviewAndInstructAsync(w, c, x);
        await ReviewAndInstructAsync(w, c, a, kind);
        await UnlinkOkAsync(w.Q, a, w.P1);
        var notices = (await PendingOkAsync(c)).ToJsonString();
        string[] added = ["recordVersions", "documentVersions", "myInvolvement", "myLastPrintedOn", version.VersionId, version.RecordId];
        foreach (var word in added) Assert.Contains(word, notices, StringComparison.OrdinalIgnoreCase); // 対照

        async Task<string?> WithoutAddedAsync(string role, Browser browser, string url)
        {
            using var response = await browser.GetAsync(url);
            var raw = await response.Content.ReadAsStringAsync(Ct);
            foreach (var word in added) Assert.False(raw.Contains(word, StringComparison.OrdinalIgnoreCase), $"{role} の {url} に {word} が出た");
            return response.IsSuccessStatusCode ? raw : null;
        }

        // 対応の一覧。範囲の既定は「自分の職種の分」（lab-result-followups.md 6.8）で、この対応の担当は看護師なので、ほかの職種には範囲を指定して出させる。
        foreach (var (role, browser, scope) in new[]
                 {
                     ("医師", c, "?scope=instructed"), ("医師", c, "?scope=all"), ("看護師", w.Nurse, ""), ("看護師", w.Nurse, "?scope=all"),
                     ("管理栄養士", w.Dietitian, "?scope=all"), ("医事職員", w.Clerk, "?scope=all"),
                 })
        {
            var list = JsonNode.Parse(await WithoutAddedAsync(role, browser, Followups + scope) ?? throw new Xunit.Sdk.XunitException($"{role} が {Followups}{scope} を読めない"))!;
            Assert.Equal((x, a), ((string)Assert.Single(Items(list))["reportId"]!, (string)Assert.Single(Items(list, "unlinkNotices"))["reportId"]!)); // 対照
        }

        var read = 0;
        foreach (var (role, browser) in new[] { ("医師", c), ("看護師", w.Nurse), ("管理栄養士", w.Dietitian), ("医事職員", w.Clerk) })
            foreach (var url in new[] { Followups, $"{Followups}?scope=all&include=closed", $"{Reports}/{a}", $"{Reports}/{x}", $"/api/patients/{w.P1}/lab-results", $"/api/patients/{w.P1}/lab-followups", "/api/lab-reviews/pending?scope=all" })
                if (await WithoutAddedAsync(role, browser, url) is not null) read++;

        Assert.True(read >= 20, $"読めた応答が {read} 件しかない（場面の誤り）");
    }
}
