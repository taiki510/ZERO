using System.Globalization;
using System.Net;
using System.Text;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 確認の主な防御が、操作の順番を乱数（種を固定）で入れ替えても成り立つことの試験（docs/process/design-and-verification.md の 3.5、設計メモ 10.1 の LV-16）。
/// #534、リスクA。実装より先に qa が書いた（実装前の受入テスト）。
/// 取り込み（新しい報告・訂正・前の改訂の送り直し・拒まれる訂正）、手の結び付け直し、取消、確認（正しい・古い値・別の患者）、既読を固定の種で並べる。毎回の操作の後に確かめる不変条件：
///  I1 7.1 で「確認済み」の報告は、今の値がすべて、生きている結び付けを指す確認の項目の行にある（見ていない値を確認済みにしない）。
///  I2 確認の行の患者は、その確認が指す結び付けの患者（DB の組）。
///  I3 値の版は、報告・項目ごとに1から欠けずに続く。
///  I4 取り消した結び付けの報告は、どの患者の 7.1 にも出ない。生きている結び付けの報告は、その患者の 7.1 にだけ出る。
///  I5 拒まれた操作（古い値・別の患者の確認、拒まれる訂正）の前後で、確認・値の行の数が変わらない。
/// 落ちたら種と操作の列を出す。
/// </summary>
public sealed class Issue534LabReviewOrderIndependenceTests : Issue534LabReviewTestBase
{
    private enum Op
    {
        ImportNew, ImportCorrection, ImportResendFirst, ImportBlocked, Unlink, Relink, Review, ReviewStale, ReviewWrongPatient, AckUnlink, AckBlocked,
    }

    [Theory]
    [Trait("Req", "REQ-604-2")]
    [Trait("Req", "REQ-604-6")]
    [Trait("Req", "REQ-604-7")]
    [Trait("Hazard", "HZ-528")]
    [Trait("Hazard", "HZ-522")]
    [InlineData(534)]
    [InlineData(5341)]
    [InlineData(53411)]
    public async Task LV16_reviewed_means_every_current_value_was_seen_on_the_live_link_and_unlinked_reports_never_show_in_any_order(int seed)
    {
        var v = await LvSetupAsync();
        var random = new Random(seed);
        var log = new StringBuilder().AppendLine(CultureInfo.InvariantCulture, $"種 {seed}");
        var y = Yesterday(v.C);
        var reports = new List<(string Accession, string ReportId, int Person)>();
        var shown = new Dictionary<string, string[]>(); // 報告 → 前に「画面が出した」値
        // 受付番号 → 検査会社のファイルに書かれた患者（識別の欄）。結び付け直しで結び付けの患者が変わっても、検査会社のファイルの中身は変わらない
        var filePerson = new Dictionary<string, int>(StringComparer.Ordinal);
        var serial = 0;
        var value = 0;
        try
        {
            for (var step = 0; step < 36; step++)
            {
                var op = reports.Count == 0 ? Op.ImportNew : Enum.GetValues<Op>()[random.Next(Enum.GetValues<Op>().Length)];
                var before = await ReviewRowsAsync(v.S.Tenant);
                var expectNoChange = false;
                var pick = reports.Count == 0 ? default : reports[random.Next(reports.Count)];
                log.AppendLine(CultureInfo.InvariantCulture, $"{step}: {op} {pick.Accession}");
                var browser = random.Next(2) == 0 ? v.DoctorA : v.DoctorB;
                switch (op)
                {
                    case Op.ImportNew:
                    {
                        var acc = $"OI{serial++:D3}";
                        var person = random.Next(2) + 1;
                        await ImportOkAsync(v.S.Clerk, Batch(TwoItems(v.C, acc, person, collected: y, reported: y, viaOrder: false)));
                        var id = await ReportIdAsync(v.C, acc);
                        var owner = person == 1 ? v.C.P1 : v.C.P2;
                        AssertSuccess(await LinkSeeingUnlinksAsync(v.S.Clerk, id, owner, await DemographicsVersionOfAsync(v.S.Clerk, owner), reviewer: v.S.PhysicianStaff.StaffId));
                        reports.Add((acc, id, person));
                        filePerson[acc] = person;
                        break;
                    }

                    case Op.ImportCorrection:
                        await ImportOkAsync(v.S.Clerk, Batch(TwoItems(v.C, pick.Accession, filePerson[pick.Accession], collected: y, reported: v.C.Today, viaOrder: false,
                            hba1c: string.Create(CultureInfo.InvariantCulture, $"{8 + (++value % 50) / 10m:0.0}"))));
                        break;
                    case Op.ImportResendFirst: // 改訂1と同じ中身：取り込み済みで、今の値を戻さない
                        await ImportOkAsync(v.S.Clerk, Batch(TwoItems(v.C, pick.Accession, filePerson[pick.Accession], collected: y, reported: y, viaOrder: false)));
                        expectNoChange = true;
                        break;
                    case Op.ImportBlocked: // 患者番号を書いた訂正（識別の欄が変わる）
                    {
                        var r = await ImportAsync(v.S.Clerk, Batch(TwoItems(v.C, pick.Accession, filePerson[pick.Accession], collected: y, reported: v.C.Today, viaOrder: false,
                            number: filePerson[pick.Accession] == 1 ? v.C.N2 : v.C.N1)));
                        Assert.Equal(HttpStatusCode.BadRequest, r.Status);
                        expectNoChange = true;
                        break;
                    }

                    case Op.Unlink:
                    {
                        var no = await LiveLinkNoAsync(pick.ReportId);
                        if (no > 0) AssertSuccess(await UnlinkAsync(v.S.Clerk, pick.ReportId, no, pick.Person == 1 ? v.C.P1 : v.C.P2));
                        break;
                    }

                    case Op.Relink:
                    {
                        if (await LiveLinkNoAsync(pick.ReportId) > 0) break;
                        var next = (int)await CountAsync("SELECT count(*) FROM orders.lab_result_link WHERE report_id = @r", ("r", Guid.Parse(pick.ReportId))) + 1;
                        var person = random.Next(2) + 1;
                        var patient = person == 1 ? v.C.P1 : v.C.P2;
                        AssertSuccess(await LinkSeeingUnlinksAsync(v.S.Clerk, pick.ReportId, patient, await DemographicsVersionOfAsync(v.S.Clerk, patient), next, null,
                            random.Next(2) == 0 ? v.DoctorAId : v.DoctorBStaff.StaffId, reason: person == pick.Person ? null : "検査会社に確かめた"));
                        var i = reports.IndexOf(pick);
                        reports[i] = (pick.Accession, pick.ReportId, person);
                        break;
                    }

                    case Op.Review:
                    {
                        var ids = await CurrentResultIdsAsync(pick.ReportId);
                        shown[pick.ReportId] = ids;
                        var no = await LiveLinkNoAsync(pick.ReportId);
                        var r = await ReviewAsync(browser, pick.ReportId, pick.Person == 1 ? v.C.P1 : v.C.P2, no, ids);
                        AssertStatusIn(r, HttpStatusCode.Created, HttpStatusCode.Conflict); // 取消中・確認済みは 409
                        break;
                    }

                    case Op.ReviewStale:
                    {
                        var currentIds = await CurrentResultIdsAsync(pick.ReportId);
                        if (!shown.TryGetValue(pick.ReportId, out var old) || Enumerable.SequenceEqual(old, currentIds)) break;
                        var r = await ReviewAsync(browser, pick.ReportId, pick.Person == 1 ? v.C.P1 : v.C.P2, await LiveLinkNoAsync(pick.ReportId), old);
                        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
                        expectNoChange = true;
                        break;
                    }

                    case Op.ReviewWrongPatient:
                    {
                        var r = await ReviewCurrentAsync(browser, pick.ReportId, pick.Person == 1 ? v.C.P2 : v.C.P1);
                        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
                        expectNoChange = true;
                        break;
                    }

                    case Op.AckUnlink:
                        foreach (var n in Items(await PendingOkAsync(browser), "unlinkNotices").Take(1))
                            AssertSuccess(await UnlinkAckAsync(browser, (string)n["reportId"]!, (int)n["linkNo"]!, (string)n["patientId"]!));
                        break;
                    case Op.AckBlocked:
                        foreach (var n in Items(await PendingOkAsync(browser), "blockedCorrectionNotices").Take(1))
                            AssertSuccess(await BlockedAckAsync(browser, (string)n["reportId"]!, (string)n["rejectionId"]!, (string)n["patientId"]!));
                        break;
                }

                var after = await ReviewRowsAsync(v.S.Tenant);
                if (expectNoChange) Assert.Equal((before.Reviews, before.Items, before.Results), (after.Reviews, after.Items, after.Results)); // I5
                await AssertInvariantsAsync(v, reports);
            }
        }
        catch (Exception e)
        {
            throw new Xunit.Sdk.XunitException($"{log}{e}");
        }
    }

    private async Task AssertInvariantsAsync(LvCtx v, List<(string Accession, string ReportId, int Person)> reports)
    {
        // I2
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM orders.lab_result_review w JOIN orders.lab_result_link l ON l.tenant_id = w.tenant_id AND l.id = w.link_id
            WHERE w.tenant_id = @t AND (w.patient_id <> l.patient_id OR w.report_id <> l.report_id)
            """, ("t", v.S.Tenant.Id)));
        // I3
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM (SELECT report_id, item_code FROM orders.lab_result WHERE tenant_id = @t GROUP BY report_id, item_code
                                  HAVING max(version_number) <> count(*) OR min(version_number) <> 1) x
            """, ("t", v.S.Tenant.Id)));
        var tables = new Dictionary<string, System.Text.Json.Nodes.JsonNode>
        {
            [v.C.P1] = await LabResultsOkAsync(v.DoctorA, v.C.P1),
            [v.C.P2] = await LabResultsOkAsync(v.DoctorA, v.C.P2),
        };
        foreach (var (_, reportId, person) in reports)
        {
            var live = await LiveLinkNoAsync(reportId) > 0;
            var owner = person == 1 ? v.C.P1 : v.C.P2;
            var other = person == 1 ? v.C.P2 : v.C.P1;
            // I4
            Assert.Null(ReportOf(tables[other], reportId));
            if (!live)
            {
                Assert.Null(ReportOf(tables[owner], reportId));
                continue;
            }

            var report = ReportOf(tables[owner], reportId);
            Assert.NotNull(report);
            // I1
            if ((string)report!["reviewState"]! == Reviewed)
            {
                var uncovered = await CountAsync("""
                    SELECT count(*) FROM (SELECT DISTINCT ON (item_code) id FROM orders.lab_result WHERE report_id = @r ORDER BY item_code, version_number DESC) cur
                    WHERE NOT EXISTS (SELECT 1 FROM orders.lab_result_review_item i JOIN orders.lab_result_review w ON w.tenant_id = i.tenant_id AND w.id = i.review_id
                                      WHERE i.result_id = cur.id AND w.link_id = @l)
                    """, ("r", Guid.Parse(reportId)), ("l", await LiveLinkIdAsync(reportId)));
                Assert.Equal(0, uncovered);
            }
        }
    }
}
