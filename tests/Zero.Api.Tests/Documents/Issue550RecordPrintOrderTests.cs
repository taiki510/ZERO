using System.Globalization;
using Zero.Api.Tests.Auth;
using Model = Zero.Api.Tests.Documents.Issue550RecordPrintModel;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 記録の版の印刷と、刷った医師への取消の知らせを、操作の順番を入れ替えても成り立つかで確かめる（#550 の D。docs/specs/documents.md 13.1 の DOC-37、design-and-verification.md の3.5）。実装より先に qa が書いた。
/// 種を固定した乱数で、確認・結び付けの取消・同じ患者への結び直し・別の患者への結び付け・値の訂正・記録の訂正と取消・印刷（2人の医師）・既読を並べ、操作のたびに
/// (1) 印刷が通るか・止まる理由と引用、(2) 4人の医師に出る知らせとその理由、(3) 「記録を刷った」の知らせには自分の刷った日の行があること、を <see cref="Issue550RecordPrintModel"/> の期待と比べる。
/// 落ちたら、種と操作の列（値・氏名は出さない）を文に出す。
/// </summary>
[Trait("Issue", "550")]
[Trait("Req", "REQ-324")]
[Trait("Hazard", "HZ-528")]
public sealed class Issue550RecordPrintOrderTests : Issue550RecordPrintBase
{
    private const int Steps = 45;

    public static TheoryData<int> Seeds => [550, 1145, 1199, 2026];

    /// <summary>どの種でも、必要な場面が（種の全体で）1回以上起きる。起きなければ、下の試験は何も確かめずに通りうる。DB を使わないので、実装の前から流れる。</summary>
    [Fact]
    public void DOC37_the_seeds_reach_every_scene_that_the_order_test_must_check()
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var seed in Seeds)
        {
            var (model, random) = (new Model(), new Random(seed.Data));
            for (var i = 0; i < Steps; i++) model.Apply(model.Next(random));
            foreach (var (scene, count) in model.Seen) seen[scene] = seen.GetValueOrDefault(scene) + count;
        }

        var missing = Model.Required.Where(s => !seen.ContainsKey(s)).ToArray();
        Assert.True(missing.Length == 0, $"起きなかった場面：{string.Join('、', missing)}（起きた数：{string.Join('、', seen.Select(s => $"{s.Key} {s.Value}"))}）");
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    [Trait("Status", "Pending")]
    public async Task DOC37_HZ528_in_any_order_no_suspected_value_is_printed_without_a_review_and_every_doctor_who_printed_is_told(int seed)
    {
        var w = await WorldAsync();
        var browsers = new Dictionary<string, Browser>(StringComparer.Ordinal)
        {
            [Model.Reviewer] = w.DoctorB, [Model.Printer] = (await AnotherDoctorAsync(w, 71)).Browser, [Model.Outsider] = (await AnotherDoctorAsync(w, 72)).Browser, [Model.OtherPrinter] = (await AnotherDoctorAsync(w, 73)).Browser,
        };
        var (model, random, history) = (new Model(), new Random(seed), new List<string>());
        var ids = new Dictionary<string, string>(StringComparer.Ordinal) { ["A"] = await LabAsync(w.Q, "OR-A"), ["X"] = await LabAsync(w.Q, "OR-X"), ["Y"] = await OtherSpecimenAsync(w, "OR-Y") };
        var versions = new Dictionary<Model.Version, Rv>();

        for (var i = 0; i < Steps; i++)
        {
            var step = model.Next(random);
            history.Add(step.ToString());
            try
            {
                await RunAsync(w, model, step, browsers, ids, versions);
                foreach (var (name, browser) in browsers) await SameNoticesAsync(name, browser, model.NoticesOf(name), ids);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new Xunit.Sdk.XunitException($"種 {seed} の {i + 1} 番目で落ちた：{ex.Message}\n操作の列：{string.Join(" → ", history)}");
            }
        }
    }

    private async Task RunAsync(World w, Model model, Model.Step step, Dictionary<string, Browser> browsers, Dictionary<string, string> ids, Dictionary<Model.Version, Rv> versions)
    {
        var report = step.Report is { } r ? ids[r.Key] : "";
        async Task<Src[]> SourcesOf(IReadOnlyList<Model.Quote> quotes)
        {
            var result = new List<Src>();
            foreach (var quote in quotes) result.Add(await ValueAsync(ids[quote.Report.Key], version: quote.Value));
            return [.. result];
        }

        switch (step.Kind)
        {
            case "記録":
                var written = await QuotedAsync(w, w.Doctor, await SourcesOf(step.Quotes!));
                model.Apply(step);
                versions[model.Records[^1].Versions[^1]] = written;
                return;
            case "記録の訂正":
                var corrected = await CorrectedAsync(w.Doctor, versions[step.Version!], await SourcesOf(step.Quotes!));
                model.Apply(step);
                versions[model.Records[step.Version!.Record - 1].Versions[^1]] = corrected;
                return;
            case "記録の取消":
                await VoidAsync(w.Doctor, versions[step.Version!]);
                break;
            case "確認":
                await ReviewCurrentOkAsync(browsers[step.Doctor!], report, w.P1);
                break;
            case "結び付けの取消":
                await UnlinkOkAsync(w.Q, report, step.Report!.Live!.OfP1 ? w.P1 : w.P2);
                break;
            case "結び直し" or "別の患者へ":
                await LinkAgainAsync(w, report, step.Report!.Links.Count + 1, step.Kind == "結び直し" ? w.P1 : w.P2);
                break;
            case "値の訂正":
                await CorrectValueAsync(w, step.Report!.Key, step.Report.Value + 1);
                break;
            case "既読":
                AssertSuccess(await UnlinkAckAsync(browsers[step.Doctor!], report, step.LinkNo, w.P1));
                break;
            case "印刷":
                await PrintAsync(w, model, step, browsers[step.Doctor!], ids, versions[step.Version!]);
                break;
            default:
                throw new ArgumentException(step.Kind);
        }

        model.Apply(step);
    }

    /// <summary>印刷の結果が期待と同じか。止まれば、行も監査も紙もなく（StopsAsync）、通れば、刷ったときの結び付けがちょうど残り、疑いのある結び付けには DB に確認の行がある。</summary>
    private async Task PrintAsync(World w, Model model, Model.Step step, Browser doctor, Dictionary<string, string> ids, Rv version)
    {
        var expected = model.Predict(step);
        async Task<string[]> QuotationsAsync(IReadOnlyList<Model.Quote> quotes)
        {
            var result = new List<string>();
            foreach (var quote in quotes) result.Add(await QuotationIdAsync(version, await ValueAsync(ids[quote.Report.Key], version: quote.Value)));
            return [.. result];
        }

        var acknowledged = expected.Acknowledged ? await QuotationsAsync(expected.Unlinked) : null;
        Task<HttpResponseMessage> Send() => RecordPrintRawAsync(doctor, version, unlinked: acknowledged);
        if (expected.Unreviewed.Count > 0)
        {
            await StopsAsync(w, Unreviewed, Send, await QuotationsAsync(expected.Unreviewed));
            return;
        }

        if (!expected.Ok)
        {
            await StopsAsync(w, CopyUnlinked, Send);
            return;
        }

        var printed = await RecordPrintedAsync(await Send());
        Assert.Equal(expected.Unlinked.Count, StatesOf(printed).Count(s => s == AnotherPatient));
        var links = await PrintedLinksAsync(printed);
        var live = new List<(string, string)>();
        foreach (var report in step.Version!.Quotes.Select(q => q.Report).Distinct().Where(r => r.LiveOfP1 is not null)) live.Add((ids[report.Key], await LinkIdAsync(ids[report.Key], report.LiveOfP1!.No)));
        Assert.Equal(live.Order(), links.Order());
        Assert.Equal(0, await CountAsync($"""
            SELECT count(*) FROM {PrintLinkTable} k JOIN orders.lab_report r ON r.tenant_id = k.tenant_id AND r.id = k.lab_report_id
            WHERE k.print_id = @p AND NOT EXISTS (SELECT 1 FROM orders.lab_result_review v WHERE v.tenant_id = k.tenant_id AND v.link_id = k.lab_link_id)
              AND EXISTS (SELECT 1 FROM orders.lab_result_unlink u JOIN orders.lab_result_link l ON l.tenant_id = u.tenant_id AND l.id = u.link_id JOIN orders.lab_report o ON o.tenant_id = l.tenant_id AND o.id = l.report_id
                          WHERE u.tenant_id = k.tenant_id AND l.patient_id = k.patient_id AND o.collected_on = r.collected_on)
            """, ("p", Guid.Parse((string)printed["printId"]!))));
    }

    private static async Task SameNoticesAsync(string name, Browser browser, IReadOnlyList<Model.Notice> expected, Dictionary<string, string> ids)
    {
        var notices = Items(await PendingOkAsync(browser), "unlinkNotices");
        string KeyOf(string reportId) => ids.Single(p => p.Value == reportId).Key;
        var actual = notices.Select(n => $"{KeyOf((string)n["reportId"]!)}#{(int)n["linkNo"]!} {string.Join('+', InvolvementOf(n))}").Order(StringComparer.Ordinal);
        var wanted = expected.Select(n => $"{n.Report.Key}#{n.LinkNo} {string.Join('+', new[] { n.Printed ? ByPrint : null, n.Reviewed ? ByReview : null }.OfType<string>().Order(StringComparer.Ordinal))}").Order(StringComparer.Ordinal);
        Assert.True(wanted.SequenceEqual(actual, StringComparer.Ordinal), $"医師{name} の知らせ：期待 [{string.Join('、', wanted)}]、実際 [{string.Join('、', actual)}]");
        foreach (var notice in notices)
        {
            var mine = VersionsOf(notice).Concat(notice["remaining"]!.AsArray().SelectMany(r => VersionsOf(r!))).SelectMany(CopiesOf).Any(c => c.Mine is not null);
            Assert.True(mine == InvolvementOf(notice).Contains(ByPrint, StringComparer.Ordinal), $"医師{name} の {KeyOf((string)notice["reportId"]!)}#{(int)notice["linkNo"]!}：「記録を刷った」と、自分の刷った日の行が合わない");
        }
    }

    /// <summary>HbA1c だけを変えた検査会社の訂正。値は版ごとに違う。</summary>
    private async Task CorrectValueAsync(World w, string key, int version)
    {
        var value = string.Create(CultureInfo.InvariantCulture, $"{7.4m + version / 10m:0.00}");
        var collected = key == "Y" ? DaysFrom(w.Today, -2) : Yesterday(w.Q.C);
        await ImportOkAsync(w.Clerk, Batch(TwoItems(w.Q.C, $"OR-{key}", 1, value, collected: collected, reported: Yesterday(w.Q.C), viaOrder: false)));
    }
}
