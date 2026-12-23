using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1092 の主な防御（閲覧の監査・値の返し方・結び付けの患者の見せ方）が、操作の順番を乱数（種を固定）で入れ替えても成り立つこと
/// （docs/process/design-and-verification.md 3.5）。実装前の受入テスト。取り込み・訂正・結び付け（P1・P1'・P3）・取消・医師の確認を並べ、
/// 1つ行うごとに、乱数で選んだ報告を乱数で選んだ職員が 7.7 で読んで確かめる。どの順番でも成り立つべきこと：
///  I1 200 で返したとき、生きている結び付けがなければ unlinked_viewed がちょうど1件、あれば0件増える。200 でなければ0件。
///  I2 応答に出た結び付けの患者ごとに、患者の閲覧の記録がちょうど1件増える。出ていない患者には増えない。
///  I3 応答の結び付けの患者の情報は、その行の patientId の患者の今の版。
///  I4 医事職員の応答に、値の並べ・欄・値の ID がない。看護師・医師・管理栄養士の応答には値の並べがある。
///  I5 件数の口は、生きている結び付けのない報告の数と同じ。
/// 落ちたら種と操作の列を出す（氏名・値は出さない）。
/// </summary>
[Trait("Issue", "1092")]
[Trait("Status", "Pending")]
public sealed class Issue1092OrderIndependenceTests : Issue1092LabReadsTestBase
{
    private enum Op
    {
        Import, Correct, Link, LinkAgain, Unlink, Review,
    }

    private sealed class Tracked(string accession, string reportId)
    {
        public string Accession { get; } = accession;
        public string ReportId { get; } = reportId;
        public List<Known> History { get; } = [];
        public bool Live { get; set; }
    }

    [Theory]
    [InlineData(1092)]
    [InlineData(10921)]
    [InlineData(109211)]
    [Trait("Req", "REQ-701")]
    [Trait("Req", "REQ-702-1")]
    public async Task A2_A4_A5_in_any_order_every_unlinked_read_is_recorded_once_no_value_reaches_the_clerk_and_each_link_shows_its_own_patient(int seed)
    {
        var w = await WorldAsync();
        var random = new Random(seed);
        var log = new StringBuilder().AppendLine(CultureInfo.InvariantCulture, $"種 {seed}");
        var reports = new List<Tracked>();
        var patients = new[] { w.P1, w.P2, w.P3 };
        var correction = 0;
        try
        {
            for (var step = 0; step < 32; step++)
            {
                var op = reports.Count == 0 ? Op.Import : Enum.GetValues<Op>()[random.Next(Enum.GetValues<Op>().Length)];
                var pick = reports.Count == 0 ? null : reports[random.Next(reports.Count)];
                log.AppendLine(CultureInfo.InvariantCulture, $"{step}: {op} {pick?.Accession}");
                switch (op)
                {
                    case Op.Import:
                        var accession = $"ZQOI-{reports.Count}";
                        reports.Add(new Tracked(accession, await NeverLinkedAsync(w, accession)));
                        break;
                    case Op.Correct:
                        await ImportOkAsync(w.Clerk, Batch(ThreeItems(w.C, pick!.Accession, hba1c: string.Create(CultureInfo.InvariantCulture, $"11.{10 + ++correction}"), viaOrder: false)));
                        break;
                    case Op.Link or Op.LinkAgain when !pick!.Live:
                        var patient = patients[random.Next(3)];
                        await LinkToAsync(w, random.Next(2) == 0 ? w.Clerk : w.Nurse, pick.ReportId, patient, pick.History.Count + 1);
                        pick.History.Add(patient);
                        pick.Live = true;
                        break;
                    case Op.Unlink when pick!.Live:
                        AssertSuccess(await UnlinkAsync(random.Next(2) == 0 ? w.Clerk : w.Nurse, pick.ReportId, pick.History.Count, pick.History[^1].Id));
                        pick.Live = false;
                        break;
                    case Op.Review when pick!.Live:
                        AssertStatusIn(await ReviewCurrentAsync(w.DoctorA, pick.ReportId, pick.History[^1].Id), HttpStatusCode.Created, HttpStatusCode.OK, HttpStatusCode.Conflict);
                        break;
                }

                await ReadAndCheckAsync(w, reports[random.Next(reports.Count)], random.Next(4), log);
                Assert.Equal(reports.Count(r => !r.Live), (await CountOkAsync(w.Clerk)).Total); // I5
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Assert.Fail($"{ex.Message}\n{log}");
        }
    }

    private async Task ReadAndCheckAsync(World w, Tracked report, int reader, StringBuilder log)
    {
        var (name, browser) = new[] { ("医事職員", w.Clerk), ("看護師", w.Nurse), ("医師", w.DoctorB), ("管理栄養士", w.Dietitian) }[reader];
        var dietitian = reader == 3;
        log.AppendLine(CultureInfo.InvariantCulture, $"    読む：{name} {report.Accession}（結び付け {report.History.Count}、生きている {report.Live}）");
        var patients = new[] { w.P1, w.P2, w.P3 };
        var unlinked = await UnlinkedViewsAsync(w.Tenant);
        var views = new Dictionary<string, long>();
        foreach (var p in patients) views[p.Id] = await ViewsAsync(w, p.Id);

        var response = await DetailAsync(browser, report.ReportId);
        var refused = dietitian && !report.Live;
        Assert.Equal(refused ? HttpStatusCode.Forbidden : HttpStatusCode.OK, response.StatusCode);
        var visible = refused ? [] : dietitian ? [report.History[^1]] : report.History;

        Assert.Equal(unlinked + (!refused && !report.Live ? 1 : 0), await UnlinkedViewsAsync(w.Tenant)); // I1
        foreach (var p in patients) Assert.Equal(views[p.Id] + (visible.Contains(p) ? 1 : 0), await ViewsAsync(w, p.Id)); // I2
        if (refused) return;

        var raw = await response.Content.ReadAsStringAsync(Ct);
        var detail = JsonNode.Parse(raw)!;
        Assert.Equal(report.Live ? report.History[^1].Id : null, (string?)detail["patientId"]);
        var links = Items(detail, "links");
        Assert.Equal(visible.Select(p => p.Id), links.OrderBy(l => (int)l["linkNo"]!).Select(l => (string)l["patientId"]!));
        foreach (var link in links) AssertIdentity(link["patient"], w.Of((string)link["patientId"]!), $"{name}・番号{(int)link["linkNo"]!}"); // I3

        if (reader == 0) AssertValuesWithheld(raw, ThreeItemNames, await AllResultIdsAsync(report.ReportId), name, ThreeItemSecrets); // I4
        else AssertValuesReturned(raw, 3, name);
    }
}
