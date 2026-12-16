using System.Globalization;
using System.Net;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 未確認の一覧と知らせ（#534、リスクA）：自分の未確認と全部の未確認（REQ-604 の1・5、HZ-527）／取消で確認が外れ確認した医師に知らせる（REQ-602 の4・6、REQ-604 の7）／
/// いつから残っているか（設定の既定は目立たせない）／一覧と知らせの患者の組（HZ-010・LS-7）／医療機関の分離（HZ-011）。
/// 設計メモ 10.1 の LV-9・LV-10・LV-11・LV-19・LV-22。実装より先に qa が書いた（実装前の受入テスト）。
/// </summary>
public sealed class Issue534PendingListAcceptanceTests : Issue534LabReviewTestBase
{
    private static readonly string[] AdminOnly = ["admin"];

    // ---------- LV-9 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-602-4")]
    [Trait("Req", "REQ-604-7")]
    [Trait("Hazard", "HZ-528")]
    public async Task LV9_unlinking_a_reviewed_report_removes_it_from_the_previous_patient_and_notifies_each_reviewer_until_acked_and_others_cannot_ack()
    {
        var v = await LvSetupAsync();
        var reportId = await LinkedReportAsync(v, "V9-1");
        await ReviewCurrentOkAsync(v.DoctorB, reportId, v.C.P1);
        AssertSuccess(await UnlinkAsync(v.S.Clerk, reportId, 1, v.C.P1, reason: "検体の取り違えと検査会社から連絡"));

        // 前の患者の 7.1・時系列・一覧から消える
        Assert.Null(ReportOf(await LabResultsOkAsync(v.DoctorA, v.C.P1), reportId));
        Assert.DoesNotContain(PointsOf(await LabResultsOkAsync(v.DoctorA, v.C.P1)), p => (string)p["reportId"]! == reportId);
        Assert.DoesNotContain(reportId, await (await HistoryRawAsync(v.DoctorA, v.C.P1, "?includeVoided=true")).Content.ReadAsStringAsync(Ct));
        Assert.DoesNotContain(reportId, await PendingReportIdsAsync(v.DoctorA));
        Assert.DoesNotContain(reportId, await PendingReportIdsAsync(v.DoctorA, "all"));

        // 確認した医師Bにだけ知らせが出る（前の患者の組、linkNo つき）
        var notices = Items(await PendingOkAsync(v.DoctorB), "unlinkNotices");
        var notice = Assert.Single(notices, n => (string)n["reportId"]! == reportId);
        Assert.Equal(v.C.P1, (string)notice["patientId"]!);
        Assert.Equal(v.C.N1, (string)notice["patientNumber"]!);
        Assert.Equal(1, (int)notice["linkNo"]!);
        Assert.Empty(Items(await PendingOkAsync(v.DoctorA), "unlinkNotices")); // 医師Aは確認していない
        Assert.Equal(1, (int)(await PendingCountOkAsync(v.DoctorB))["unlinkNotices"]!);
        Assert.True(await CountAuditAsync(v.S.Tenant, "patient.viewed", v.C.P1) >= 1); // 知らせに出た患者の閲覧の記録

        // 確認していない医師は既読にできない（403 not-reviewer）。別の患者を名乗ると 409（拒否の記録、書かない）
        await AssertProblemAsync(await UnlinkAckAsync(v.DoctorA, reportId, 1, v.C.P1), HttpStatusCode.Forbidden, "not-reviewer");
        var denied = await DeniedCountAsync(v.S.Tenant);
        await AssertProblemAsync(await UnlinkAckAsync(v.DoctorB, reportId, 1, v.C.P2), HttpStatusCode.Conflict, "lab-result-context-mismatch");
        Assert.True(await DeniedCountAsync(v.S.Tenant) > denied);
        Assert.Equal(0, (await ReviewRowsAsync(v.S.Tenant)).UnlinkAcks);
        // 取消の行がない番号は 404
        Assert.Equal(HttpStatusCode.NotFound, (await UnlinkAckAsync(v.DoctorB, reportId, 2, v.C.P1)).StatusCode);

        // 知らせは既読にするまで残り（読み直しても出る）、既読で消える。二重の既読は 200 で行は1つ
        Assert.Single(Items(await PendingOkAsync(v.DoctorB), "unlinkNotices"), n => (string)n["reportId"]! == reportId);
        var ack = Guid.NewGuid();
        AssertSuccess(await UnlinkAckAsync(v.DoctorB, reportId, 1, v.C.P1, ack));
        Assert.Equal(HttpStatusCode.OK, (await UnlinkAckAsync(v.DoctorB, reportId, 1, v.C.P1, ack)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await UnlinkAckAsync(v.DoctorB, reportId, 1, v.C.P1)).StatusCode);
        Assert.Equal(1, (await ReviewRowsAsync(v.S.Tenant)).UnlinkAcks);
        Assert.Equal(1, await AuditCountAsync(v.S.Tenant, "lab_report.unlink_notice_acked"));
        Assert.Empty(Items(await PendingOkAsync(v.DoctorB), "unlinkNotices"));
        Assert.Equal(0, (int)(await PendingCountOkAsync(v.DoctorB))["unlinkNotices"]!);
        // 同じ requestId を別の操作に使い回すと 409
        var other = await LinkedReportAsync(v, "V9-2");
        await ReviewCurrentOkAsync(v.DoctorB, other, v.C.P1);
        AssertSuccess(await UnlinkAsync(v.S.Clerk, other, 1, v.C.P1));
        await AssertProblemAsync(await UnlinkAckAsync(v.DoctorB, other, 1, v.C.P1, ack), HttpStatusCode.Conflict, "request-id-reused");
        Assert.Single(Items(await PendingOkAsync(v.DoctorB), "unlinkNotices"), n => (string)n["reportId"]! == other);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-602-6")]
    [Trait("Hazard", "HZ-528")]
    public async Task LV9_relinking_to_another_patient_starts_unreviewed_for_the_new_reviewer_and_the_previous_review_does_not_count()
    {
        var v = await LvSetupAsync();
        var reportId = await LinkedReportAsync(v, "V9-RELINK");
        await ReviewCurrentOkAsync(v.DoctorA, reportId, v.C.P1);
        AssertSuccess(await UnlinkAsync(v.S.Clerk, reportId, 1, v.C.P1));
        // P1' に、確認する医師を医師Bとして結び付け直す
        AssertSuccess(await LinkAsync(v.S.Clerk, reportId, v.C.P2, await DemographicsVersionOfAsync(v.S.Clerk, v.C.P2), 2, null, v.DoctorBStaff.StaffId, reason: "検査会社に確かめた"));

        var table = await LabResultsOkAsync(v.DoctorB, v.C.P2);
        Assert.Equal(Pending, (string)ReportOf(table, reportId)!["reviewState"]!);
        Assert.Equal(1, (int)table["pendingCount"]!);
        Assert.Contains(reportId, await PendingReportIdsAsync(v.DoctorB));
        Assert.DoesNotContain(reportId, await PendingReportIdsAsync(v.DoctorA)); // 前の結び付けで確認した医師の一覧には、新しい結び付けの確認の対象として出ない
        var row = Assert.Single(Items(await PendingOkAsync(v.DoctorB, "all")), i => (string)i["reportId"]! == reportId);
        Assert.Equal(v.C.P2, (string)row["patientId"]!);
        // 医師Aには前の患者（P1）の取消の知らせが出る
        var notice = Assert.Single(Items(await PendingOkAsync(v.DoctorA), "unlinkNotices"), n => (string)n["reportId"]! == reportId);
        Assert.Equal(v.C.P1, (string)notice["patientId"]!);
        // 新しい結び付けを確認すると、新しい確認の行は P1' を指す
        await ReviewCurrentOkAsync(v.DoctorB, reportId, v.C.P2);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_result_review WHERE report_id = @r AND patient_id = @p", ("r", Guid.Parse(reportId)), ("p", Guid.Parse(v.C.P2))));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_result_review WHERE report_id = @r AND patient_id = @p", ("r", Guid.Parse(reportId)), ("p", Guid.Parse(v.C.P1))));
    }

    // ---------- LV-10 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-604-1")]
    [Trait("Req", "REQ-604-6")]
    [Trait("Hazard", "HZ-527")]
    public async Task LV10_mine_lists_only_reports_I_review_or_previously_reviewed_and_all_lists_every_pending_report_that_any_physician_can_review()
    {
        var v = await LvSetupAsync();
        var mineA = await LinkedReportAsync(v, "V10-A"); // 確認する医師は医師A（指示の書き手）
        var forB = await ManualLinkedReportAsync(v, "V10-B");
        // forB の確認する医師を医師Bにするため、取り消して医師Bで結び付け直す
        AssertSuccess(await UnlinkAsync(v.S.Clerk, forB, 1, v.C.P1));
        AssertSuccess(await LinkAsync(v.S.Clerk, forB, v.C.P1, await DemographicsVersionOfAsync(v.S.Clerk, v.C.P1), 2, null, v.DoctorBStaff.StaffId));

        Assert.Contains(mineA, await PendingReportIdsAsync(v.DoctorA));
        Assert.DoesNotContain(forB, await PendingReportIdsAsync(v.DoctorA));
        Assert.Contains(forB, await PendingReportIdsAsync(v.DoctorB));
        Assert.DoesNotContain(mineA, await PendingReportIdsAsync(v.DoctorB));
        var all = await PendingReportIdsAsync(v.DoctorA, "all");
        Assert.Contains(mineA, all);
        Assert.Contains(forB, all);
        Assert.Equal(1, (int)(await PendingCountOkAsync(v.DoctorA))["mine"]!);
        Assert.Equal(2, (int)(await PendingCountOkAsync(v.DoctorA))["all"]!);

        // 医師Aが医師Bの報告を確認できる（HZ-527）。両方の一覧から消える
        await ReviewCurrentOkAsync(v.DoctorA, forB, v.C.P1);
        Assert.DoesNotContain(forB, await PendingReportIdsAsync(v.DoctorB));
        Assert.DoesNotContain(forB, await PendingReportIdsAsync(v.DoctorA, "all"));
        // 訂正で戻ると、確認する医師（B）と前に確認した医師（A）の mine に出る（前に自分が確認した印つき）
        await ImportOkAsync(v.S.Clerk, Batch(TwoItems(v.C, "V10-B", collected: Yesterday(v.C), reported: v.C.Today, hba1c: "7.90", viaOrder: false)));
        Assert.Contains(forB, await PendingReportIdsAsync(v.DoctorB));
        Assert.Contains(forB, await PendingReportIdsAsync(v.DoctorA));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-604-1")]
    [Trait("Hazard", "HZ-527")]
    public async Task LV10_a_report_whose_reviewer_lost_the_physician_role_is_reviewer_active_false_listed_first_counted_and_reviewable_by_another_physician()
    {
        var v = await LvSetupAsync();
        var active = await LinkedReportAsync(v, "V10-ACT");
        await ShiftLinkedAtAsync(active, 3); // 古いほうを先に並べる条件より、使っていない医師を先にする
        var inactive = await ManualLinkedReportAsync(v, "V10-INACT");
        AssertSuccess(await UnlinkAsync(v.S.Clerk, inactive, 1, v.C.P1));
        AssertSuccess(await LinkAsync(v.S.Clerk, inactive, v.C.P1, await DemographicsVersionOfAsync(v.S.Clerk, v.C.P1), 2, null, v.DoctorBStaff.StaffId));
        // 医師Bの職種を医師から管理者に変える（access.staff_role_change を書く既存の口）
        var change = await v.Admin.SendAsync(HttpMethod.Put, AuthzApi.StaffRoles(v.DoctorBStaff.StaffId), new { roles = AdminOnly, reason = "試験のため" });
        Assert.Equal(HttpStatusCode.OK, change.StatusCode);

        var list = await PendingOkAsync(v.DoctorA, "all");
        var items = Items(list);
        Assert.Equal(inactive, (string)items[0]["reportId"]!); // reviewerActive = false が先
        Assert.False((bool)items.Single(i => (string)i["reportId"]! == inactive)["reviewerActive"]!);
        Assert.True((bool)items.Single(i => (string)i["reportId"]! == active)["reviewerActive"]!);
        Assert.Equal(1, (int)list["reviewerInactiveCount"]!);
        Assert.Equal(1, (int)(await PendingCountOkAsync(v.DoctorA))["reviewerInactive"]!);
        await ReviewCurrentOkAsync(v.DoctorA, inactive, v.C.P1);
        Assert.Equal(0, (int)(await PendingOkAsync(v.DoctorA, "all"))["reviewerInactiveCount"]!);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-604-1")]
    [Trait("Req", "REQ-604-5")]
    public async Task LV10_order_is_urgent_flag_first_then_oldest_pending_since_and_total_and_urgent_counts_are_correct_beyond_the_limit()
    {
        var v = await LvSetupAsync();
        var old = await LinkedReportAsync(v, "V10-OLD");
        await ShiftLinkedAtAsync(old, 5);
        var middle = await LinkedReportAsync(v, "V10-MID");
        await ShiftLinkedAtAsync(middle, 2);
        await ImportOkAsync(v.S.Clerk, Batch(TwoItems(v.C, "V10-URG", hba1cFlag: "HH")));
        var urgent = await ReportIdAsync(v.C, "V10-URG");

        var full = Items(await PendingOkAsync(v.DoctorA)).Select(i => (string)i["reportId"]!).ToArray();
        Assert.Equal([urgent, old, middle], full);
        var limited = await PendingOkAsync(v.DoctorA, limit: 1);
        Assert.Single(Items(limited));
        Assert.Equal(3, (int)limited["totalCount"]!);
        Assert.Equal(1, (int)limited["urgentCount"]!);
    }

    // ---------- LV-11 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-604-5")]
    public async Task LV11_pending_since_is_the_link_time_and_moves_to_the_correction_import_time_and_overdue_is_always_false_without_the_setting()
    {
        var v = await LvSetupAsync();
        var reportId = await ManualLinkedReportAsync(v, "V11-1");
        await ShiftLinkedAtAsync(reportId, 30);
        var linkedAt = (DateTime)(await ScalarAdminAsync("SELECT linked_at FROM orders.lab_result_link WHERE report_id = @r", ("r", Guid.Parse(reportId))))!;
        var row = Items(await PendingOkAsync(v.DoctorA)).Single(i => (string)i["reportId"]! == reportId);
        Assert.Equal(new DateTimeOffset(linkedAt, TimeSpan.Zero).ToUnixTimeMilliseconds(), DateTimeOffset.Parse((string)row["pendingSince"]!, CultureInfo.InvariantCulture).ToUnixTimeMilliseconds());
        Assert.Equal(30, (int)row["pendingDays"]!);
        Assert.False((bool)row["overdue"]!); // 設定なし＝目立たせない（既定は使わない）
        Assert.Null((await PendingOkAsync(v.DoctorA))["highlightAfterDays"]);

        // 値の版が増えた訂正の後は、訂正の取り込みの日時から数え直す
        await ImportOkAsync(v.S.Clerk, Batch(TwoItems(v.C, "V11-1", collected: Yesterday(v.C), reported: v.C.Today, fpg: "150", viaOrder: false)));
        var importedAt = (DateTime)(await ScalarAdminAsync("""
            SELECT i.imported_at FROM orders.lab_report_correction c JOIN orders.lab_result_import i ON i.tenant_id = c.tenant_id AND i.id = c.import_id WHERE c.report_id = @r
            """, ("r", Guid.Parse(reportId))))!;
        row = Items(await PendingOkAsync(v.DoctorA)).Single(i => (string)i["reportId"]! == reportId);
        Assert.Equal(new DateTimeOffset(importedAt, TimeSpan.Zero).ToUnixTimeMilliseconds(), DateTimeOffset.Parse((string)row["pendingSince"]!, CultureInfo.InvariantCulture).ToUnixTimeMilliseconds());
        Assert.Equal(0, (int)row["pendingDays"]!);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-604-5")]
    public async Task LV11_with_the_setting_7_a_report_becomes_overdue_on_day_7_and_not_on_day_6()
    {
        var v = await LvSetupAsync();
        var day6 = await LinkedReportAsync(v, "V11-D6");
        await ShiftLinkedAtAsync(day6, 6);
        var day7 = await LinkedReportAsync(v, "V11-D7");
        await ShiftLinkedAtAsync(day7, 7);
        Assert.Equal(HttpStatusCode.OK, (await SetHighlightDaysAsync(v.Admin, 7)).StatusCode);

        var list = await PendingOkAsync(v.DoctorA);
        Assert.Equal(7, (int)list["highlightAfterDays"]!);
        var rows = Items(list);
        Assert.False((bool)rows.Single(i => (string)i["reportId"]! == day6)["overdue"]!);
        Assert.True((bool)rows.Single(i => (string)i["reportId"]! == day7)["overdue"]!);
        // 範囲の外の値は設定が 400 で受け付けない（1〜90）
        Assert.Equal(HttpStatusCode.BadRequest, (await v.Admin.SendAsync(HttpMethod.Put, AuthzApi.Setting(HighlightKey), new { value = 0, useDefault = false, expectedRevision = 1, reason = "試験のため" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await v.Admin.SendAsync(HttpMethod.Put, AuthzApi.Setting(HighlightKey), new { value = 91, useDefault = false, expectedRevision = 1, reason = "試験のため" })).StatusCode);
    }

    // ---------- LV-19・LV-22 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-604-1")]
    [Trait("Hazard", "HZ-010")]
    public async Task LV22_each_pending_row_and_notice_carries_the_identity_set_of_its_own_patient_P1_and_P1prime_with_same_kana_and_different_birth_dates()
    {
        var v = await LvSetupAsync();
        var r1 = await LinkedReportAsync(v, "V22-P1", person: 1);
        var r2 = await LinkedReportAsync(v, "V22-P2", person: 2);
        // 取消の知らせ（前の患者 P1'）を作る：P1' の別の報告を医師Aが確認してから取り消す
        var gone = await LinkedReportAsync(v, "V22-GONE", person: 2);
        await ReviewCurrentOkAsync(v.DoctorA, gone, v.C.P2);
        AssertSuccess(await UnlinkAsync(v.S.Clerk, gone, 1, v.C.P2));
        // P1 の患者の基本情報を直して版をずらす（一覧は今の版の値を出す）
        var opened = await OpenAsync(v.S.Clerk, v.C.P1);
        Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(v.S.Clerk, v.C.P1, opened, phone: "000-0000-8888", reason: "電話番号の訂正")).StatusCode);

        var expected = new Dictionary<string, (string Number, string Birth)>
        {
            [v.C.P1] = (v.C.N1, new DateOnly(1980, 4, 2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            [v.C.P2] = (v.C.N2, new DateOnly(1980, 4, 3).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        };
        void AssertIdentity(System.Text.Json.Nodes.JsonNode row)
        {
            var patientId = (string)row["patientId"]!;
            var (number, birth) = expected[patientId];
            Assert.Equal(number, (string)row["patientNumber"]!);
            Assert.Equal("架空　太郎", (string)row["name"]!);
            Assert.Equal("カクウ　タロウ", (string)row["nameKana"]!);
            Assert.Equal(birth, (string)row["birthDate"]!);
            Assert.Equal(AgeOn(DateOnly.ParseExact(birth, "yyyy-MM-dd", CultureInfo.InvariantCulture), ServerClockTokyoToday()), (int)row["age"]!);
            Assert.Equal("male", (string)row["sex"]!);
            Assert.True((bool)row["hasSameKana"]!);
            Assert.NotNull(row["hasActiveIdentityLink"]);
        }

        foreach (var scope in new[] { "mine", "all" })
        {
            var rows = Items(await PendingOkAsync(v.DoctorA, scope));
            Assert.Equal(v.C.P1, (string)rows.Single(i => (string)i["reportId"]! == r1)["patientId"]!); // 報告と患者の組が結び付けの組と同じ
            Assert.Equal(v.C.P2, (string)rows.Single(i => (string)i["reportId"]! == r2)["patientId"]!);
            foreach (var row in rows) AssertIdentity(row);
        }

        var notice = Assert.Single(Items(await PendingOkAsync(v.DoctorA), "unlinkNotices"));
        Assert.Equal(v.C.P2, (string)notice["patientId"]!);
        AssertIdentity(notice);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-604-1")]
    [Trait("Hazard", "HZ-011")]
    public async Task LV19_another_tenants_reports_reviews_and_notices_never_appear_and_review_ack_and_reads_across_tenants_are_404()
    {
        var v = await LvSetupAsync();
        var mine = await LinkedReportAsync(v, "V19-SAME");
        // 別の医療機関：同じ受付番号・同じ医師の表示名の報告と、取消の知らせ
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var otherM = await SeedLabMasterAsync(other.Tenant);
        var op = await RegisterOkAsync(other.Clerk, Person(1));
        var oe = await CreateOkAsync(other.Clerk, CreateBody(op.Id, other));
        await SeedSourceAsync(other.Tenant, SourceCode);
        var (oo, _) = await FinalizedLabAsync(other, otherM, op.Id, oe);
        var today = await TodayAsync();
        await ImportOkAsync(other.Clerk, File([R("V19-SAME", oo, op.Number, today)], batch: "B-OTHER-1"));
        var otherReport = (await ScalarAdminAsync("SELECT id::text FROM orders.lab_report WHERE tenant_id = @t AND accession_no = 'V19-SAME'", ("t", other.Tenant.Id)))!.ToString()!;
        await ImportOkAsync(other.Clerk, File([R("V19-GONE", oo, op.Number, today)], batch: "B-OTHER-2"));
        var otherGone = (await ScalarAdminAsync("SELECT id::text FROM orders.lab_report WHERE tenant_id = @t AND accession_no = 'V19-GONE'", ("t", other.Tenant.Id)))!.ToString()!;
        var otherIds = await CurrentResultIdsAsync(otherGone);
        Assert.Equal(HttpStatusCode.Created, (await ReviewAsync(other.Physician, otherGone, op.Id, 1, otherIds)).StatusCode);
        AssertSuccess(await UnlinkAsync(other.Clerk, otherGone, 1, op.Id));

        foreach (var scope in new[] { "mine", "all" })
        {
            var raw = await (await PendingRawAsync(v.DoctorA, scope)).Content.ReadAsStringAsync(Ct);
            Assert.Contains(mine, raw);
            Assert.DoesNotContain(otherReport, raw);
            Assert.DoesNotContain(otherGone, raw);
            Assert.DoesNotContain(op.Id, raw);
        }

        var count = await PendingCountOkAsync(v.DoctorA);
        Assert.Equal(1, (int)count["mine"]!);
        Assert.Equal(0, (int)count["unlinkNotices"]!);
        var before = await ReviewRowsAsync(other.Tenant);
        Assert.Equal(HttpStatusCode.NotFound, (await ReviewAsync(v.DoctorA, otherReport, op.Id, 1, await CurrentResultIdsAsync(otherReport))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await UnlinkAckAsync(v.DoctorA, otherGone, 1, op.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await BlockedAckAsync(v.DoctorA, otherReport, Guid.NewGuid().ToString(), op.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await DetailAsync(v.DoctorA, otherReport)).StatusCode);
        AssertStatusIn(await LabResultsAsync(v.DoctorA, op.Id), HttpStatusCode.NotFound);
        Assert.Equal(before, await ReviewRowsAsync(other.Tenant));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-604-1")]
    [Trait("Hazard", "HZ-007")]
    public async Task LV19_the_detail_patient_id_is_the_current_live_link_patient_and_null_after_unlinking()
    {
        var v = await LvSetupAsync();
        var reportId = await LinkedReportAsync(v, "V19-HEAD");
        Assert.Equal(v.C.P1, (string)(await DetailOkAsync(v.DoctorA, reportId))["patientId"]!);
        AssertSuccess(await UnlinkAsync(v.S.Clerk, reportId, 1, v.C.P1));
        var detail = await DetailOkAsync(v.DoctorA, reportId);
        Assert.True(detail.AsObject().ContainsKey("patientId"));
        Assert.Null(detail["patientId"]);
        AssertSuccess(await LinkNoOrderAsync(v.C, reportId, v.C.P2, expectedLinkNo: 2, reason: "検査会社に確かめた"));
        Assert.Equal(v.C.P2, (string)(await DetailOkAsync(v.DoctorA, reportId))["patientId"]!);
    }
}
