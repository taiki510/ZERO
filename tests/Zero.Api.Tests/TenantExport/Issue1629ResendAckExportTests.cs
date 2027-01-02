using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using N = Zero.Api.Tests.Orders.Issue1629OrderNumbers;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// #1629（リスクA）の試験：依頼番号で返った結果の「取消の知らせ」の既読が、書き出しから戻せること（SC-14 と SC-8 の重なり）。
/// 取り込みは、既読の職員がその取消に関わるかを、既読の口と同じ「同じ検体かもしれない」の決まりで照らす（lab-results-import.md 6.4.1）。取り込みの側だけが番号を指示に読まないと、
/// 口を通った正しい既読が拒まれ、医療機関の書き出し全体が戻せなくなる。守りを1か所ずつ外す確かめで、この照らしを外しても落ちる試験がなかったので、実装の後に qa が足した。
/// 関わりのない職員の既読を拒むことは、<see cref="Issue1145RemainingResendExportTests"/>（指示の ID で返った結果）だけで確かめている。
/// </summary>
[Trait("Issue", "1629")]
public sealed class Issue1629ResendAckExportTests : Issue949FollowUpExportTestBase
{
    /// <summary>
    /// 取り消した報告と残る報告は、採取日が違い、同じ指示を指すことだけが根拠になる。医師は残る報告だけを確認し、取り消した報告の知らせを確かめたと記録する。
    /// undone・remaining は、それぞれのファイルの指示の書き方（依頼番号か指示の ID）。byHand の側は、指示の前の日に採った検体として手に回り、指示を選ばずに結び付ける
    /// （どの指示のものかは、ファイルの識別子だけから分かる）。もう一方は指示に自動で結び付く。
    /// </summary>
    [Theory]
    [Trait("Req", "REQ-602-4")]
    [Trait("Hazard", "HZ-308")]
    [InlineData("number", "number", "remaining")]
    [InlineData("uuid", "number", "remaining")]
    [InlineData("number", "number", "undone")]
    [InlineData("number", "uuid", "undone")]
    public async Task SC14_an_ack_of_an_undone_result_by_the_doctor_who_reviewed_only_the_other_result_of_the_same_order_number_survives_export_and_import(string undone, string remaining, string byHand)
    {
        var g = await SeedGroundAsync();
        var a = await LinkedReportOfOrderAAsync(g, "SPC-4101", undone, byHand == "undone");
        var x = await LinkedReportOfOrderAAsync(g, "SPC-7302", remaining, byHand == "remaining");
        Assert.Equal(2, await CountAsync(Root.Database, "SELECT count(DISTINCT collected_on) FROM orders.lab_report WHERE tenant_id = @t", ("t", g.Tenant))); // 採取日は根拠にならない
        await OkJsonAsync(await ReviewRawAsync(g.Instructor, x));
        await UnlinkAsync(g, a);
        await OkJsonAsync(await g.Instructor.PostAsync($"/api/lab-reports/{a}/links/1/unlink-notices/ack", new JsonObject
        { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = g.P1 }));

        const string Acks = "SELECT (to_jsonb(k) - 'tenant_id')::text FROM orders.lab_result_unlink_ack k WHERE k.tenant_id = @t ORDER BY 1";
        var before = Assert.Single(await TextsAsync(Root.Database, Acks, ("t", g.Tenant))); // 場面がそろったこと
        var (target, _) = await RoundTripAsync(g.S.Tenant);
        Assert.Equal(before, Assert.Single(await TextsAsync(target.Database, Acks, ("t", g.Tenant))));
    }

    /// <summary>患者1と指示 A の報告を取り込み、患者1に結び付いた報告の ID を返す。</summary>
    private async Task<string> LinkedReportOfOrderAAsync(Ground g, string accession, string form, bool byHand)
    {
        var db = Root.Database;
        var orderRef = form == "number" ? await N.TextOfAsync(db, g.OrderA) : g.OrderA;
        var number = (await TextsAsync(db, "SELECT patient_number::text FROM patients.patient WHERE id = @p", ("p", Guid.Parse(g.P1)))).Single();
        var birth = (await TextsAsync(db, "SELECT birth_date::text FROM patients.demographics_version WHERE patient_id = @p ORDER BY version DESC LIMIT 1", ("p", Guid.Parse(g.P1)))).Single();
        var collected = (await TextsAsync(db, "SELECT (service_date - @d)::text FROM orders.lab_order WHERE id = @o", ("d", byHand ? 1 : 0), ("o", Guid.Parse(g.OrderA)))).Single();
        var row = string.Join(',', "R", accession, orderRef, number, "架空　太郎", "カクウ　タロウ", birth, "M", collected, collected, "HBA1C", "HbA1c", "N", "7.40", "%", "4.6", "6.2", "", "");
        using var content = new MultipartFormDataContent { { new StringContent(Guid.NewGuid().ToString()), "requestId" } };
        var part = new ByteArrayContent(new UTF8Encoding(false).GetBytes(string.Create(CultureInfo.InvariantCulture, $"H,ZLR,1,LABX,B-{accession},2026-12-12T09:00:00+09:00\n{row}\nT,1\n")));
        part.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        content.Add(part, "file", $"result-{accession}.csv");
        await OkJsonAsync(await g.Clerk.SendAsync(HttpMethod.Post, "/api/lab-result-imports", content));

        var report = await ReportIdAsync(g, accession);
        Assert.Equal(!byHand, await LiveLinkAsync(report) is not null);
        if (byHand) await RelinkAsync(g, report, g.P1);
        Assert.Equal(byHand ? 0 : 1, await CountAsync(db, "SELECT count(*) FROM orders.lab_result_link WHERE report_id = @r AND patient_id = @p AND lab_order_id = @o",
            ("r", Guid.Parse(report)), ("p", Guid.Parse(g.P1)), ("o", Guid.Parse(g.OrderA))));
        Assert.Equal((1, g.P1), (await LiveLinkAsync(report))!.Value);
        return report;
    }
}
