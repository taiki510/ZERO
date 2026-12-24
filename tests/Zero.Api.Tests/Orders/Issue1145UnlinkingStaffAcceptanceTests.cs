using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1145（リスクA、HZ-528）の受入試験：結び付けを取り消す職員に、同じ検体かもしれない別の報告が前の患者に残ることを知らせる（LR-26）、
/// なければ今と同じ（LR-27）、照合できなかった一覧での並び（LR-35）。設計メモ 6.4.1・7.6・7.7。実装より先に qa が書いた。
/// </summary>
public sealed class Issue1145UnlinkingStaffAcceptanceTests : Issue1145RemainingResendTestBase
{
    // ---------- LR-26 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1145")]
    [Trait("Req", "REQ-602-4")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR26_before_and_after_the_undo_the_report_lists_the_resend_that_stays_on_the_patient_without_values_or_file_names()
    {
        var x = await RlSetupAsync();
        const string fileName = "架空　別表記目印";
        const string value = "陽性の目印";
        const string itemName = "尿蛋白の目印";
        var a = await ImportOneAsync(x, AccA, Row1(x, AccA));
        var resent = await ImportOneAsync(x, AccX, Row1(x, AccX, item: "UPRO", itemName: itemName, kind: "T", value: value, name: fileName));

        async Task CheckAsync(string when)
        {
            var row = Assert.Single(ArrayOf(LinkOf(await DetailOkAsync(x.Clerk2, a), 1), "sameSpecimenLinks"));
            AssertFields(SameSpecimenLinkFields, row, when);
            Assert.Equal((resent, 1), ((string)row["reportId"]!, (int)row["linkNo"]!));
            Assert.Equal(("架空検査センター", AccX, x.D), ((string)row["sourceName"]!, (string)row["accessionNo"]!, (string)row["collectedOn"]!));
            Assert.True((bool)row["sameCollectedOn"]!);
            Assert.True((bool)row["sameOrder"]!);
            Assert.Equal(("auto", Pending), ((string)row["method"]!, (string)row["reviewState"]!));
            Assert.Equal(x.S.ClerkStaffId.ToString(), (string)row["linkedBy"]!["staffId"]!);
            var linkedAt = (DateTime)(await ScalarAdminAsync("SELECT linked_at FROM orders.lab_result_link WHERE report_id = @r", ("r", Guid.Parse(resent))))!;
            Assert.Equal(linkedAt, DateTimeOffset.Parse((string)row["linkedAt"]!, System.Globalization.CultureInfo.InvariantCulture).UtcDateTime);

            // 医事職員の応答に、残る報告の値・項目の名前・ファイルに書かれた氏名がない（取り込んだ医事職員1が読んでも、自動の結び付けは自分の操作でない）
            var response = await DetailAsync(x.S.Clerk, a);
            var raw = await response.Content.ReadAsStringAsync(Ct);
            Assert.Contains("架空検査センター", raw, StringComparison.Ordinal); // 日本語がそのまま出る本文を見ていること
            foreach (var secret in new[] { fileName, "別表記", value, itemName }) Assert.DoesNotContain(secret, raw, StringComparison.Ordinal);
            Assert.False((bool)Assert.Single(ArrayOf(LinkOf(JsonNode.Parse(raw)!, 1), "sameSpecimenLinks"))["byMe"]!);
        }

        await CheckAsync("取り消す前");
        await UndoAsync(x, a, x.P1);
        await CheckAsync("取り消した後");
        // 医師・看護師にも同じ並びが出る（取り消せる職員）
        Assert.Equal([resent], await RemainingIdsAsync(x.F.DoctorB, a, 1));
        Assert.Equal([resent], await RemainingIdsAsync(x.F.Nurse, a, 1));

        // 残っていた報告も取り消すと、並びから消える
        await UndoAsync(x, resent, x.P1);
        Assert.Empty(await RemainingIdsAsync(x.Clerk2, a, 1));
        Assert.Empty(await RemainingIdsAsync(x.Clerk2, resent, 1));
    }

    /// <summary>何が同じか・どう結び付いたかの場面ごとに、取り消す前と後の両方で、残る報告が出る。条件は 6.2.1 と同じ1か所（LR-19 の (b)(c)(i)(j) に当たる）。</summary>
    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1145")]
    [Trait("Req", "REQ-602-4")]
    [Trait("Hazard", "HZ-528")]
    [InlineData("day-only", true, false, "auto")]
    [InlineData("order-only", false, true, "auto")]
    [InlineData("linked-order-of-a", false, true, "auto")] // A のファイルに指示がなく、手で O1 に結び付けていた
    [InlineData("file-order-of-a", false, true, "auto")] // A のファイルは O1 を指すが、指示なしで手で結び付けていた
    [InlineData("x-by-hand", true, true, "manual")]
    public async Task LR26_the_resend_is_listed_when_only_the_day_or_only_the_order_matches_and_when_it_was_linked_by_hand(string scene, bool sameDay, bool sameOrder, string method)
    {
        var x = await RlSetupAsync();
        string a;
        switch (scene)
        {
            case "linked-order-of-a":
                a = await ImportOneAsync(x, AccA, Row1(x, AccA, orderRef: ""), linked: false);
                await LinkByHandAsync(x, a, x.P1, x.C.O1);
                break;
            case "file-order-of-a":
                a = await ImportOneAsync(x, AccA, Row1(x, AccA, birth: "1979-01-01"), linked: false);
                await LinkByHandAsync(x, a, x.P1);
                break;
            default:
                a = await ImportOneAsync(x, AccA, Row1(x, AccA));
                break;
        }

        string resent;
        if (scene == "x-by-hand")
        {
            resent = await ImportOneAsync(x, AccX, Row1(x, AccX, birth: "1979-01-01"), linked: false);
            await LinkByHandAsync(x, resent, x.P1, x.C.O1);
        }
        else
        {
            resent = await ImportOneAsync(x, AccX, scene == "day-only" ? Row1(x, AccX, orderRef: x.O1b) : Row1(x, AccX, day: 1));
        }

        for (var undone = 0; undone < 2; undone++)
        {
            var row = Assert.Single(ArrayOf(LinkOf(await DetailOkAsync(x.S.Clerk, a), 1), "sameSpecimenLinks"));
            Assert.Equal(resent, (string)row["reportId"]!);
            Assert.Equal((sameDay, sameOrder), ((bool)row["sameCollectedOn"]!, (bool)row["sameOrder"]!));
            Assert.Equal(method, (string)row["method"]!);
            Assert.Equal(method == "manual", (bool)row["byMe"]!); // 手で結び付けた医事職員1が読んでいる
            if (undone == 0) await UndoAsync(x, a, x.P1);
        }

        // 別の職員が読むと、自分の操作ではない
        Assert.False((bool)Assert.Single(ArrayOf(LinkOf(await DetailOkAsync(x.Clerk2, a), 1), "sameSpecimenLinks"))["byMe"]!);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1145")]
    [Trait("Req", "REQ-602-4")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR26_two_resends_are_listed_newest_collection_first_with_the_review_state_of_each()
    {
        var x = await RlSetupAsync();
        var a = await ImportOneAsync(x, AccA, Row1(x, AccA));
        var older = await ImportOneAsync(x, AccX, Row1(x, AccX, reported: x.D));
        var newer = await ImportOneAsync(x, "SPC-8888", Row1(x, "SPC-8888", day: 2));
        await UndoAsync(x, a, x.P1);
        async Task<(string, string)[]> StatesAsync() =>
            ArrayOf(LinkOf(await DetailOkAsync(x.Clerk2, a), 1), "sameSpecimenLinks").Select(r => ((string)r["reportId"]!, (string)r["reviewState"]!)).ToArray();

        Assert.Equal([(newer, Pending), (older, Pending)], await StatesAsync());
        await ReviewCurrentOkAsync(x.F.DoctorB, older, x.P1);
        Assert.Equal([(newer, Pending), (older, Reviewed)], await StatesAsync());
        await ImportOkAsync(x.S.Clerk, Batch(Row1(x, AccX, value: "8.80"))); // 報告日が今日の訂正
        Assert.Equal([(newer, Pending), (older, PendingCorrected)], await StatesAsync());
    }

    /// <summary>A が今どこに結び付いているかで、取り消した結び付けの並びが変わる。P1 に戻れば、同じ X は生きている結び付けの側に1度だけ出る。</summary>
    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1145")]
    [Trait("Req", "REQ-602-6")]
    [Trait("Hazard", "HZ-528")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LR26_relinking_the_undone_report_moves_the_list_to_the_live_link_only_when_it_returns_to_the_same_patient(bool samePatient)
    {
        var x = await RlSetupAsync();
        var (a, resent) = await PairAsync(x);
        await UndoAsync(x, a, x.P1);
        await LinkByHandAsync(x, a, samePatient ? x.P1 : x.P2);
        Assert.Equal(samePatient ? [] : [resent], await RemainingIdsAsync(x.Clerk2, a, 1));
        Assert.Equal(samePatient ? [resent] : [], await RemainingIdsAsync(x.Clerk2, a, 2));

        // もう一度取り消すと、P1 の取消なら両方の行に、P1' の取消なら P1 の行だけに残りが出る（P1' には同じ検体の報告がない）
        await UndoAsync(x, a, samePatient ? x.P1 : x.P2);
        Assert.Equal([resent], await RemainingIdsAsync(x.Clerk2, a, 1));
        Assert.Equal(samePatient ? [resent] : [], await RemainingIdsAsync(x.Clerk2, a, 2));
    }

    // ---------- LR-27 ----------

    /// <summary>
    /// 当たる報告がなければ、取り消す職員にも、読む職員にも、確認した医師にも、何も足さない。
    /// 別の医療機関の場面は、同じ受付番号・同じ採取日の報告が、向こうの患者に結び付いていて確認済み。
    /// </summary>
    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1145")]
    [Trait("Req", "REQ-602-4")]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-528")]
    [InlineData("alone")]
    [InlineData("other-day-and-order")]
    [InlineData("other-patient-same-day")]
    [InlineData("other-tenant")]
    public async Task LR27_without_a_matching_report_nothing_is_added_for_anyone(string scene)
    {
        var x = await RlSetupAsync();
        var other = scene == "other-tenant" ? await RlSetupAsync("kakuu-02", "架空第二クリニック") : null;
        var a = await ImportOneAsync(x, AccA, Row1(x, AccA));
        (RlCtx Site, string Report, string Patient)? near = scene switch
        {
            "other-day-and-order" => (x, await ImportOneAsync(x, AccX, Row1(x, AccX, orderRef: x.O1b, day: 2)), x.P1),
            "other-patient-same-day" => (x, await ImportOneAsync(x, AccX, Row2(x, AccX)), x.P2),
            "other-tenant" => (other!, await ImportOneAsync(other!, AccX, Row1(other!, AccX)), other!.P1),
            _ => null,
        };
        if (near is { } n) await ReviewCurrentOkAsync(n.Site.F.DoctorB, n.Report, n.Patient);

        Assert.Empty(await RemainingIdsAsync(x.Clerk2, a, 1));
        await UndoAsync(x, a, x.P1);
        Assert.Empty(await RemainingIdsAsync(x.Clerk2, a, 1));
        if (near is not { } still) return;
        await AssertMarkEverywhereAsync(still.Site.F.DoctorA, still.Report, still.Patient, expected: false, pendingList: false);
        Assert.Empty(await PreviousAsync(still.Site.F.DoctorA, still.Report));
        Assert.Empty(await NoticesAsync(still.Site.F.DoctorB));
        // 当たらない報告だけを確認した医師は、既読にもできない（同じ医療機関なら 403、別の医療機関からは見えない）
        var refused = await UnlinkAckAsync(still.Site.F.DoctorB, a, 1, x.P1);
        if (scene == "other-tenant") Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        else await AssertProblemAsync(refused, HttpStatusCode.Forbidden, "not-reviewer");
        Assert.Equal(0, await AckRowsAsync(x));
    }

    /// <summary>当たる報告があっても、取消そのもの（7.6 の本文・応答・監査・書く行）は今のまま。止めず、残りの報告を外さず、応答に残りを入れない。今の実装でも通る（回帰）。</summary>
    [Theory]
    [Trait("Issue", "1145")]
    [Trait("Req", "REQ-602-4")]
    [Trait("Hazard", "HZ-528")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LR27_the_undo_itself_keeps_its_body_response_rows_and_audit_whether_or_not_a_resend_stays(bool withResend)
    {
        var x = await RlSetupAsync();
        var a = await ImportOneAsync(x, AccA, Row1(x, AccA));
        var resent = withResend ? await ImportOneAsync(x, AccX, Row1(x, AccX)) : null;
        Task<long> AuditAsync() => CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit'", ("t", x.S.Tenant.Id));
        var (rows, audits, unlinked) = (await RowsAsync(x.S.Tenant), await AuditAsync(), await AuditCountAsync(x.S.Tenant, "lab_report.unlinked"));

        var response = await UnlinkAsync(x.Clerk2, a, 1, x.P1, UnlinkReason);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.Equal(["linkNo", "reportId"], JsonNode.Parse(raw)!.AsObject().Select(kv => kv.Key).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(AccX, raw, StringComparison.Ordinal);
        Assert.Equal(rows with { Unlinks = rows.Unlinks + 1 }, await RowsAsync(x.S.Tenant));
        Assert.Equal((audits + 1, unlinked + 1), (await AuditAsync(), await AuditCountAsync(x.S.Tenant, "lab_report.unlinked")));
        if (resent is not null) Assert.Equal(1, await LiveLinksAsync(x.S.Tenant, resent)); // 残りの報告を自動で外さない
    }

    /// <summary>7.7 に項目を足しても、閲覧の記録は増えない（足す項目は、既に開いた患者の情報だけ。8節）。</summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1145")]
    [Trait("Req", "REQ-702")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR27_reading_a_report_with_a_remaining_resend_records_one_view_of_the_patient_as_before()
    {
        var x = await RlSetupAsync();
        var (a, resent) = await PairAsync(x);
        await UndoAsync(x, a, x.P1);
        async Task<long> ViewsAsync(string patient) =>
            await CountAuditAsync(x.S.Tenant, "patient.viewed", patient, "succeeded") + await CountAuditAsync(x.S.Tenant, "patient.viewed_without_appointment", patient, "succeeded");
        foreach (var report in new[] { a, resent })
        {
            var (p1, p2) = (await ViewsAsync(x.P1), await ViewsAsync(x.P2));
            var detail = await DetailOkAsync(x.Clerk2, report);
            Assert.NotEmpty(report == a ? ArrayOf(LinkOf(detail, 1), "sameSpecimenLinks") : ArrayOf(LiveLinkOf(detail), "previousUnlinks"));
            Assert.Equal((p1 + 1, p2), (await ViewsAsync(x.P1), await ViewsAsync(x.P2)));
        }
    }

    // ---------- LR-35 ----------

    /// <summary>前に取り消した検体として一覧に回った緊急の報告が、印のない古い報告より先に並ぶ（6.2.1 の残る危険の5 が頼る並び）。今の実装でも通る（PR #1163 の申し送り）。</summary>
    [Fact]
    [Trait("Issue", "1145")]
    [Trait("Req", "REQ-601-3")]
    [Trait("Hazard", "HZ-524")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR35_an_urgent_resend_held_back_as_previously_unlinked_is_listed_before_older_reports_without_a_flag_and_counted_as_urgent()
    {
        var x = await RlSetupAsync();
        var a = await ImportOneAsync(x, AccA, Row1(x, AccA));
        await UndoAsync(x, a, x.P1); // A も「結び付けの取消」として一覧に入る（印なし）
        var old = await ImportOneAsync(x, "SPC-0001", Row1(x, "SPC-0001", orderRef: ""), linked: false);
        var urgent = await ImportOneAsync(x, AccX, Row1(x, AccX, flag: "P"), linked: false);
        Assert.Equal(PreviouslyUnlinked, await ReasonOfAsync(x.C, AccX));

        var list = await UnmatchedAsync(x.S.Clerk);
        Assert.Equal((3, 1), ((int)list["totalCount"]!, (int)list["urgentCount"]!));
        var ids = IdsOf(Items(list));
        Assert.Equal(urgent, ids[0]);
        Assert.Equal(new[] { a, old }.Order(StringComparer.Ordinal), ids.Skip(1).Order(StringComparer.Ordinal));
        var row = Items(list)[0];
        Assert.True((bool)row["hasUrgentFlag"]!);
        Assert.Equal(PreviouslyUnlinked, (string)row["reason"]!);
    }
}
