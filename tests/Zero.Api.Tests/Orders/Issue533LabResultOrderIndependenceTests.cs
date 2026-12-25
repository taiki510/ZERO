using System.Net;
using System.Text;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 検査結果の主な防御（患者の取り違えの防止、全部か無しか、取消した指示・結果の付いた指示の扱い）が、操作の順番を乱数（種を固定）で入れ替えても成り立つことの試験
/// （docs/process/design-and-verification.md の 3.5、設計メモ 10.1 の LR-15）。#533、リスクA。実装より先に qa が書いた。
/// 取り込み（正しい・壊れた・重なる）、手の結び付け、取消、指示の確定・取消、別の患者を名乗る操作を固定の種で並べて流す。毎回の操作の後に確かめる不変条件：
///  I1 生きている結び付けは報告ごとに多くて1つ。
///  I2 指示のある結び付けは、結び付けの患者＝指示の患者。
///  I3 拒まれた取り込み・拒まれた操作の前後で、取り込み・報告・結果・結び付け・取消の行の数が同じ。
///  I4 取消した指示に生きている結び付けがない。
///  I5 報告の結果の行は、取り込みの後に変わらない（行の指紋が同じ）。
/// 落ちたら種と操作の列を出す。
/// </summary>
public sealed class Issue533LabResultOrderIndependenceTests : Issue533LabResultTestBase
{
    private enum Op
    {
        ImportGood, ImportBroken, ImportOverlap, ImportChanged, LinkOwn, LinkCrossPatientOrder, LinkWithoutReason, Unlink, UnlinkAsOtherPatient, FinalizeOrder, CancelOrder, ReuseRequestId,
    }

    [Theory]
    [Trait("Req", "REQ-601-3")]
    [Trait("Req", "REQ-602-2")]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-001")]
    [InlineData(533)]
    [InlineData(5331)]
    [InlineData(53311)]
    public async Task ORDER_results_never_attach_to_the_wrong_patient_rejected_imports_change_nothing_and_cancelled_orders_have_no_live_results_in_any_order(int seed)
    {
        var c = await LrSetupAsync();
        var random = new Random(seed);
        var log = new StringBuilder().AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"種 {seed}");
        var rowsOf = new Dictionary<string, Func<string, string>>(); // 受付番号 → (値 → 行)
        var accessions = new List<string>();
        var orders = new List<(string Id, string Version, string Patient, string Encounter, string Number)> { (c.O1, c.V1, c.P1, c.E1, c.N1), (c.O2, c.V2, c.P2, c.E2, c.N2) };
        var linked = new List<(string ReportId, int LinkNo, string Patient)>();
        var fingerprints = new Dictionary<string, string>();
        var serial = 0;
        try
        {
            for (var step = 0; step < 40; step++)
            {
                var op = Enum.GetValues<Op>()[random.Next(Enum.GetValues<Op>().Length)];
                log.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"{step}: {op}");
                var before = await RowsAsync(c.S.Tenant);
                var expectNoChange = false;
                var pick = orders[random.Next(orders.Count)];
                switch (op)
                {
                    case Op.ImportGood:
                    {
                        var acc = $"OI{serial++:D3}";
                        var person = pick.Patient == c.P1 ? 1 : 2;
                        var withOrder = random.Next(2) == 0;
                        var orderRef = withOrder ? pick.Id : "";
                        string Row(string value) => R(acc, orderRef, pick.Number, c.Today, person: person, value: value);
                        var r = await ImportAsync(c.S.Clerk, File([Row("7.40")]));
                        Assert.Equal(HttpStatusCode.Created, r.Status);
                        rowsOf[acc] = Row;
                        accessions.Add(acc);
                        break;
                    }

                    case Op.ImportBroken:
                    {
                        var r = await ImportAsync(c.S.Clerk, File([R($"OB{serial++:D3}", pick.Id, pick.Number, c.Today)], trailer: 2));
                        Assert.Equal(HttpStatusCode.BadRequest, r.Status);
                        expectNoChange = true;
                        break;
                    }

                    case Op.ImportOverlap:
                    {
                        if (accessions.Count == 0) break;
                        var existing = accessions[random.Next(accessions.Count)];
                        var newAcc = $"OO{serial++:D3}";
                        var r = await ImportAsync(c.S.Clerk, File([rowsOf[existing]("7.40"), R(newAcc, "", pick.Number, c.Today, person: pick.Patient == c.P1 ? 1 : 2)]));
                        Assert.Equal(HttpStatusCode.Created, r.Status);
                        Assert.Equal(1, (int)r.Body!["duplicateReportCount"]!);
                        var np = pick.Patient == c.P1 ? 1 : 2;
                        rowsOf[newAcc] = v => R(newAcc, "", pick.Number, c.Today, person: np, value: v);
                        accessions.Add(newAcc);
                        break;
                    }

                    case Op.ImportChanged:
                    {
                        if (accessions.Count == 0) break;
                        var existing = accessions[random.Next(accessions.Count)];
                        // 識別の欄（性別）を変えた訂正は拒む（#534 の lab-results-review.md 6.4。値だけの訂正は受けるようになった）
                        var changed = (await ImportAsync(c.S.Clerk, File([R($"OC{serial++:D3}", "", "", c.Today),
                            rowsOf[existing]("9.99").Replace(",M,", ",F,", StringComparison.Ordinal)])));
                        Assert.Equal("report-identity-changed", CodeOf(changed));
                        expectNoChange = true;
                        break;
                    }

                    case Op.LinkOwn:
                    {
                        var open = await FirstUnmatchedAsync(c);
                        if (open is null) break;
                        var (reportId, number) = open.Value;
                        var response = await LinkSeeingUnlinksAsync(c.S.Clerk, reportId, pick.Patient, await DemographicsVersionOfAsync(c.S.Clerk, pick.Patient), await NextLinkNoAsync(reportId), pick.Id, null,
                            "試験：同じ患者として確かめた");
                        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"{(int)response.StatusCode} {number}");
                        linked.Add((reportId, await NextLinkNoAsync(reportId) - 1, pick.Patient));
                        break;
                    }

                    case Op.LinkCrossPatientOrder:
                    {
                        var open = await FirstUnmatchedAsync(c);
                        if (open is null) break;
                        var other = orders.First(o => o.Patient != pick.Patient);
                        var response = await LinkAsync(c.S.Clerk, open.Value.ReportId, pick.Patient, await DemographicsVersionOfAsync(c.S.Clerk, pick.Patient), await NextLinkNoAsync(open.Value.ReportId), other.Id, null, "取り違え");
                        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                        expectNoChange = true;
                        break;
                    }

                    case Op.LinkWithoutReason:
                    {
                        var open = await FirstUnmatchedAsync(c);
                        if (open is null) break;
                        // ファイルの番号が選んだ患者の番号と違う報告（P1' の番号の報告を P1 に）は、理由なしでは結び付かない
                        var wrongPatient = pick.Patient == c.P1 ? c.P2 : c.P1;
                        if (open.Value.Number == (wrongPatient == c.P1 ? c.N1 : c.N2))
                        {
                            var response = await LinkSeeingUnlinksAsync(c.S.Clerk, open.Value.ReportId, pick.Patient, await DemographicsVersionOfAsync(c.S.Clerk, pick.Patient), await NextLinkNoAsync(open.Value.ReportId), pick.Id, null, null, fillReason: false);
                            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                            expectNoChange = true;
                        }

                        break;
                    }

                    case Op.Unlink:
                    {
                        if (linked.Count == 0) break;
                        var i = random.Next(linked.Count);
                        var (reportId, _, _) = linked[i];
                        // 記録した結び付けは、あとで取り消されたり別の患者に付け直されたりしている。いま生きている結び付けの番号と患者で取り消す
                        var live = await LiveLinkOfReportAsync(reportId);
                        if (live is null) break;
                        AssertSuccess(await UnlinkAsync(c.S.Clerk, reportId, live.Value.LinkNo, live.Value.Patient));
                        break;
                    }

                    case Op.UnlinkAsOtherPatient:
                    {
                        var live = await AnyLiveLinkAsync(c);
                        if (live is null) break;
                        var other = live.Value.Patient == c.P1 ? c.P2 : c.P1;
                        var response = await UnlinkAsync(c.S.Clerk, live.Value.ReportId, live.Value.LinkNo, other);
                        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                        expectNoChange = true;
                        break;
                    }

                    case Op.FinalizeOrder:
                    {
                        var (id, version) = await FinalizedLabAsync(c.S, c.M, pick.Patient, pick.Encounter);
                        orders.Add((id, version, pick.Patient, pick.Encounter, pick.Number));
                        break;
                    }

                    case Op.CancelOrder:
                    {
                        var response = await CancelLabAsync(c.S.Physician, pick.Id, pick.Patient, pick.Encounter, pick.Version);
                        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict, $"{(int)response.StatusCode}");
                        if (response.StatusCode == HttpStatusCode.OK)
                        {
                            orders.Remove(pick); // 取消した指示は以後使わない。その患者の指示がなくなったら、新しく確定する
                            if (!orders.Any(o => o.Patient == pick.Patient))
                            {
                                var (id, version) = await FinalizedLabAsync(c.S, c.M, pick.Patient, pick.Encounter);
                                orders.Add((id, version, pick.Patient, pick.Encounter, pick.Number));
                            }
                        }
                        break;
                    }

                    case Op.ReuseRequestId:
                    {
                        var open = await FirstUnmatchedAsync(c);
                        if (open is null) break;
                        var r = Guid.NewGuid();
                        AssertSuccess(await LinkSeeingUnlinksAsync(c.S.Clerk, open.Value.ReportId, pick.Patient, await DemographicsVersionOfAsync(c.S.Clerk, pick.Patient), await NextLinkNoAsync(open.Value.ReportId), pick.Id, null, "試験：確かめた", r));
                        var other = await FirstUnmatchedAsync(c);
                        if (other is not null)
                        {
                            // 取消の後に一覧へ戻った報告には前の結び付けの行が残るので、「0行」ではなく「2回目の前後で増えない」ことを見る
                            const string CountLinks = "SELECT count(*) FROM orders.lab_result_link WHERE tenant_id = @t AND report_id = @r";
                            var linksBefore = await CountAsync(CountLinks, ("t", c.S.Tenant.Id), ("r", Guid.Parse(other.Value.ReportId)));
                            var response = await LinkAsync(c.S.Clerk, other.Value.ReportId, pick.Patient, await DemographicsVersionOfAsync(c.S.Clerk, pick.Patient), await NextLinkNoAsync(other.Value.ReportId), pick.Id, null, "試験", r);
                            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                            expectNoChange = false; // 最初の結び付けで行は増えている。2回目だけが増えないことを数える
                            Assert.Equal(linksBefore, await CountAsync(CountLinks, ("t", c.S.Tenant.Id), ("r", Guid.Parse(other.Value.ReportId))));
                        }

                        break;
                    }
                }

                if (expectNoChange) Assert.Equal(before, await RowsAsync(c.S.Tenant));
                await CheckInvariantsAsync(c, fingerprints);
            }
        }
        catch (Exception e)
        {
            throw new InvalidOperationException(log.ToString(), e);
        }
    }

    private async Task<(string ReportId, string Number)?> FirstUnmatchedAsync(LrCtx c)
    {
        var row = await ScalarAdminAsync("""
            SELECT r.id::text || '|' || coalesce(r.patient_number_text, '') FROM orders.lab_report r
            WHERE r.tenant_id = @t AND NOT EXISTS (SELECT 1 FROM orders.lab_result_link l WHERE l.tenant_id = r.tenant_id AND l.report_id = r.id
                                                    AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id))
            ORDER BY r.accession_no LIMIT 1
            """, ("t", c.S.Tenant.Id));
        if (row is not string s) return null;
        var parts = s.Split('|');
        return (parts[0], parts[1]);
    }

    private async Task<(string ReportId, int LinkNo, string Patient)?> AnyLiveLinkAsync(LrCtx c)
    {
        var row = await ScalarAdminAsync("""
            SELECT l.report_id::text || '|' || l.link_no || '|' || l.patient_id::text FROM orders.lab_result_link l
            WHERE l.tenant_id = @t AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)
            ORDER BY l.linked_at, l.id LIMIT 1
            """, ("t", c.S.Tenant.Id));
        if (row is not string s) return null;
        var p = s.Split('|');
        return (p[0], int.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture), p[2]);
    }

    private async Task<(int LinkNo, string Patient)?> LiveLinkOfReportAsync(string reportId)
    {
        var row = await ScalarAdminAsync("""
            SELECT l.link_no || '|' || l.patient_id::text FROM orders.lab_result_link l
            WHERE l.report_id = @r AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)
            ORDER BY l.link_no DESC LIMIT 1
            """, ("r", Guid.Parse(reportId)));
        if (row is not string s) return null;
        var p = s.Split('|');
        return (int.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture), p[1]);
    }

    private async Task<int> NextLinkNoAsync(string reportId) =>
        (int)await CountAsync("SELECT coalesce(max(link_no), 0) + 1 FROM orders.lab_result_link WHERE report_id = @r", ("r", Guid.Parse(reportId)));

    private async Task CheckInvariantsAsync(LrCtx c, Dictionary<string, string> fingerprints)
    {
        var t = ("t", (object)c.S.Tenant.Id);
        // I1
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM (SELECT l.report_id FROM orders.lab_result_link l
              WHERE l.tenant_id = @t AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)
              GROUP BY l.report_id HAVING count(*) > 1) x
            """, t));
        // I2
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM orders.lab_result_link l JOIN orders.lab_order o ON o.tenant_id = l.tenant_id AND o.id = l.lab_order_id
            WHERE l.tenant_id = @t AND o.patient_id <> l.patient_id
            """, t));
        // I4
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM orders.lab_result_link l JOIN orders.lab_order_cancellation x ON x.tenant_id = l.tenant_id AND x.lab_order_id = l.lab_order_id
            WHERE l.tenant_id = @t AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)
            """, t));
        // I5：一度見た報告の結果の行は、あとで変わらない（報告ごとの指紋）
        await using var connection = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand("""
            SELECT r.id::text, string_agg(x.item_code || ':' || x.value_text || ':' || x.unit, ',' ORDER BY x.item_code)
            FROM orders.lab_report r JOIN orders.lab_result x ON x.tenant_id = r.tenant_id AND x.report_id = r.id WHERE r.tenant_id = @t GROUP BY r.id
            """, connection);
        command.Parameters.AddWithValue("t", c.S.Tenant.Id);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            var (id, print) = (reader.GetString(0), reader.GetString(1));
            if (fingerprints.TryGetValue(id, out var seen)) Assert.Equal(seen, print);
            else fingerprints[id] = print;
        }
    }
}
