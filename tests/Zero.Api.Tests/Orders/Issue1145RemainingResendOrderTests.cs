using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1145（リスクA、HZ-528）の受入試験：取消と、残る報告の取り込み・手の結び付け・確認が同時に届いたとき（LR-32）と、
/// 操作の順番を乱数（種を固定）で入れ替えても、残りの並び・印・知らせが食い違わないこと（LR-33。design-and-verification.md の 3.5）。実装より先に qa が書いた。
/// </summary>
public sealed class Issue1145RemainingResendOrderTests : Issue1145RemainingResendTestBase
{
    // ---------- LR-32 同時 ----------

    [Theory]
    [Trait("Issue", "1145")]
    [Trait("Req", "REQ-602-4")]
    [Trait("Req", "REQ-604-7")]
    [Trait("Hazard", "HZ-528")]
    [InlineData("import")]
    [InlineData("link-by-hand")]
    [InlineData("review")]
    public async Task LR32_when_the_undo_meets_another_operation_on_the_resend_both_sides_tell_of_each_other_afterwards(string operation)
    {
        var x = await RlSetupAsync();
        for (var i = 0; i < 4; i++)
        {
            // 前の回の報告に当たらないよう、回ごとに新しい指示と別の採取日を使う
            var (order, _) = await FinalizedLabAsync(x.S, x.C.M, x.P1, x.C.E1);
            var (accA, accX) = (Inv($"SPA-{i}"), Inv($"SPX-{i}"));
            var a = await ImportOneAsync(x, accA, Row1(x, accA, orderRef: order, day: i));
            string? resent = null;
            JsonObject? body = null;
            if (operation == "review")
            {
                resent = await ImportOneAsync(x, accX, Row1(x, accX, orderRef: order, day: i));
            }
            else if (operation == "link-by-hand")
            {
                resent = await ImportOneAsync(x, accX, Row1(x, accX, orderRef: order, day: i, birth: "1979-01-01"), linked: false);
                body = new JsonObject
                {
                    ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = x.P1, ["expectedDemographicsVersionId"] = await DemographicsVersionOfAsync(x.S.Clerk, x.P1),
                    ["expectedLinkNo"] = 1, ["labOrderId"] = order, ["reason"] = "架空：生年月日は検査会社の誤記", ["sameSpecimenUnlinkIds"] = new JsonArray(),
                };
            }

            var undo = UnlinkAsync(x.Clerk2, a, 1, x.P1, UnlinkReason);
            var other = operation switch
            {
                "import" => ImportRawAsync(x.S.Clerk, Batch(Row1(x, accX, orderRef: order, day: i))),
                "link-by-hand" => PostLinkAsync(x, resent!, body!),
                _ => ReviewCurrentAsync(x.F.DoctorB, resent!, x.P1),
            };
            await Task.WhenAll(undo, other);
            AssertSuccess(await undo);
            var response = await other;
            if (operation == "link-by-hand" && response.StatusCode == HttpStatusCode.Conflict) Assert.Equal(ProblemOf("same-specimen-unlinks-changed"), await ProblemTypeAsync(response));
            else Assert.Equal(HttpStatusCode.Created, response.StatusCode); // 取り込みと確認は、取消で止まらない（500・409 にならない）
            resent ??= await ReportIdAsync(x.C, accX);

            // 両方が終わった後の読み：X が P1 に生きていれば、A の側にも X の側にも相手が出る。生きていなければ、A の側に残りは出ない
            var live = await LiveLinksAsync(x.S.Tenant, resent) == 1;
            Assert.Equal(live ? [resent] : [], await RemainingIdsAsync(x.Clerk2, a, 1));
            if (live)
            {
                Assert.Equal([accA], (await PreviousAsync(x.F.DoctorA, resent)).Select(r => (string)r["accessionNo"]!));
                Assert.True(FlagOf(LiveLinkOf(await DetailOkAsync(x.F.DoctorA, resent))));
            }

            if (operation != "review") continue;
            Assert.True(live);
            await AssertNoticeAsync(x, x.F.DoctorB, a, ByRemaining, nowLinked: false, resent);
        }
    }

    private static Task<HttpResponseMessage> PostLinkAsync(RlCtx x, string reportId, JsonObject body) => x.S.Clerk.PostAsync($"{Reports}/{reportId}/links", body);

    // ---------- LR-33 順番 ----------

    private sealed class Rep
    {
        public required string Accession { get; init; }
        public required string Id { get; init; }
        public required string FileOrder { get; init; }
        public required int Day { get; init; }
        public List<Lnk> Links { get; } = [];
        public Lnk? Live => Links.SingleOrDefault(l => !l.Undone);
    }

    private sealed class Lnk
    {
        public required int No { get; init; }
        public required int Person { get; init; }
        public required string? OrderId { get; init; }
        public bool Undone { get; set; }
        public bool ReviewedByAnyone { get; set; }
        public bool Instructed { get; set; }

        /// <summary>この結び付けで確認したか、対応を指示した医師（0＝医師B、1＝医師C）。</summary>
        public HashSet<int> Involved { get; } = [];

        /// <summary>この取消を既読にした医師。</summary>
        public HashSet<int> Acked { get; } = [];
    }

    /// <summary>6.2.1 の条件を、試験の側の記録だけで当てる：A の結び付け l を取り消したとすると、X が同じ検体と見なされるか。</summary>
    private static bool Same(Rep a, Lnk l, Rep other) =>
        a != other && other.Live is { } live && live.Person == l.Person
        && (a.Day == other.Day || (other.FileOrder.Length > 0 && (other.FileOrder == l.OrderId || other.FileOrder == a.FileOrder)));

    private static Rep[] StayingWith(IEnumerable<Rep> all, Rep a, Lnk l) => all.Where(o => Same(a, l, o)).ToArray();

    /// <summary>知らせの相手（#1199）：その結び付けか、同じ報告の、同じ患者への前の結び付けで、確認したか対応を指示した医師。別の患者への結び付けと、後の結び付けは数えない。</summary>
    private static bool Concerns(Rep rep, Lnk l, int doctor) => rep.Links.Any(k => k.No <= l.No && k.Person == l.Person && k.Involved.Contains(doctor));

    private sealed record Notice(string ReportId, int LinkNo, string Basis, bool NowLinked, string Remaining);

    private enum Op { Import, ImportNoRef, Undo, UndoAgain, LinkBack, LinkAnywhere, Review, Instruct, Ack }

    /// <summary>
    /// 取り込み・取消・結び付け直し・送り直し・確認・指示・既読を並べ、操作のたびに、試験の側の記録から求めた組と照らす：
    ///  I1 sameSpecimenLinks：生きている結び付けは「取り消したとしたら残る報告」。取り消した結び付けは、その報告が今同じ患者に結び付いていなければ残る報告、結び付いていれば空。
    ///  I2 印：「取り消され、今その患者に結び付いていない」別の報告の結び付けに当たるときだけ真。previousUnlinks は、結び付け直されたものと、同じ報告の前の取消も含む。
    ///  I3 取り消した結び付けに残りとして出た報告には、必ず印が出る（応答どうしで照らす）。
    ///  I4 知らせ：A を確認・指示した医師（残る報告の有無によらない）と、残る報告を確認・指示した医師のうち、既読にしていない人にだけ出る（PR #1166 の R8）。件数も同じ。
    ///     どちらの側も、同じ患者への前の結び付けで確認・指示した医師を含む（#1199）。
    ///  I5 既読にしていない知らせが消えるのは、remaining-report の知らせの、残る報告が取り消されたときだけ。
    /// 乱数の前に、どの結果も必ず1回は起きる決まった並びを流す（空振りを防ぐ）。
    /// </summary>
    [Theory]
    [Trait("Issue", "1145")]
    [Trait("Req", "REQ-602-4")]
    [Trait("Req", "REQ-603")]
    [Trait("Req", "REQ-604-7")]
    [Trait("Hazard", "HZ-528")]
    [Trait("Issue", "1199")]
    [Trait("Hazard", "HZ-589")]
    [Trait("Status", "Pending")]
    [InlineData(1145)]
    [InlineData(11451)]
    [InlineData(114511)]
    public async Task LR33_in_any_order_the_lists_the_marks_and_the_notices_agree_on_the_same_pairs(int seed)
    {
        var x = await RlSetupAsync();
        var random = new Random(seed);
        var log = new StringBuilder().AppendLine(Inv($"種 {seed}"));
        var reps = new List<Rep>();
        var orders = new Dictionary<int, string[]> { [1] = [x.C.O1, x.O1b], [2] = [x.C.O2] };
        Browser[] doctors = [x.F.DoctorB, x.F.DoctorC];
        var before = new List<Notice>[] { [], [] };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string Patient(int person) => person == 1 ? x.P1 : x.P2;

        async Task ImportStep(int person, string orderRef, int day)
        {
            var acc = Inv($"SQ-{reps.Count:D3}");
            log.AppendLine(Inv($"取り込み {acc} 患者{person} 指示{Array.IndexOf(orders[person], orderRef)} 日{day}"));
            await ImportOkAsync(x.S.Clerk, Batch(R(acc, orderRef, person == 1 ? x.C.N1 : x.C.N2, x.C.Today, person: person, collected: x.Day(day))));
            var rep = new Rep { Accession = acc, Id = await ReportIdAsync(x.C, acc), FileOrder = orderRef, Day = day };
            // 自動で結び付くかは #1133 の試験（LR-22）が確かめる。ここでは結果を記録に写す
            if (await LiveLinksAsync(x.S.Tenant, rep.Id) == 1) rep.Links.Add(new Lnk { No = 1, Person = person, OrderId = orderRef });
            reps.Add(rep);
        }

        async Task<Rep?> UndoStep(Rep? rep)
        {
            if (rep?.Live is not { } live) return null;
            log.AppendLine(Inv($"取消 {rep.Accession} 番号{live.No} 患者{live.Person}"));
            AssertSuccess(await UnlinkAsync(x.Clerk2, rep.Id, live.No, Patient(live.Person), "試験の取消"));
            live.Undone = true;
            return rep;
        }

        async Task LinkStep(Rep? rep, int person, string? orderId)
        {
            if (rep is null || rep.Live is not null) return;
            log.AppendLine(Inv($"手の結び付け {rep.Accession} → 患者{person} 指示{(orderId is null ? "なし" : Array.IndexOf(orders[person], orderId))}"));
            await LinkByHandAsync(x, rep.Id, Patient(person), orderId);
            rep.Links.Add(new Lnk { No = rep.Links.Count + 1, Person = person, OrderId = orderId });
        }

        async Task ReviewStep(Rep? rep, int doctor)
        {
            if (rep?.Live is not { ReviewedByAnyone: false } live) return;
            log.AppendLine(Inv($"確認 {rep.Accession} 医師{doctor}"));
            await ReviewCurrentOkAsync(doctors[doctor], rep.Id, Patient(live.Person));
            live.ReviewedByAnyone = true;
            live.Involved.Add(doctor);
        }

        async Task InstructStep(Rep? rep, int doctor)
        {
            if (rep?.Live is not { ReviewedByAnyone: true, Instructed: false } live) return;
            log.AppendLine(Inv($"指示 {rep.Accession} 医師{doctor}"));
            await InstructOkAsync(doctors[doctor], rep.Id, Patient(live.Person), x.F.KindPhone);
            live.Instructed = true;
            live.Involved.Add(doctor);
        }

        async Task<Notice?> AckStep(int doctor)
        {
            if (before[doctor].Count == 0) return null;
            var notice = before[doctor][random.Next(before[doctor].Count)];
            var rep = reps.Single(r => r.Id == notice.ReportId);
            var link = rep.Links.Single(l => l.No == notice.LinkNo);
            log.AppendLine(Inv($"既読 {rep.Accession} 番号{link.No} 医師{doctor}"));
            AssertSuccess(await UnlinkAckAsync(doctors[doctor], rep.Id, link.No, Patient(link.Person)));
            link.Acked.Add(doctor);
            return notice;
        }

        List<Notice> ExpectedNotices(int doctor) =>
            reps.SelectMany(a => a.Links.Where(l => l.Undone && !l.Acked.Contains(doctor)).Select(l =>
                {
                    var stay = StayingWith(reps, a, l);
                    var mine = Concerns(a, l, doctor);
                    if (mine && !l.Involved.Contains(doctor)) seen.Add("earlier-link");
                    var staying = stay.Where(o => Concerns(o, o.Live!, doctor)).ToArray();
                    if (!mine && staying.Length > 0 && !staying.Any(o => o.Live!.Involved.Contains(doctor))) seen.Add("earlier-link-of-the-remaining");
                    return mine || staying.Length > 0
                        ? new Notice(a.Id, l.No, mine ? ByThisReport : ByRemaining, a.Live?.Person == l.Person, string.Join(',', stay.Select(o => o.Id).Order(StringComparer.Ordinal)))
                        : null;
                })).OfType<Notice>().OrderBy(n => n.ReportId, StringComparer.Ordinal).ThenBy(n => n.LinkNo).ToList();

        async Task CheckAsync(Rep? undone, (int Doctor, Notice Notice)? acked)
        {
            var listedAsRemaining = new HashSet<(string, int)>();
            var marked = new HashSet<(string, int)>();
            foreach (var rep in reps)
            {
                var detail = await DetailOkAsync(x.F.DoctorA, rep.Id);
                foreach (var link in rep.Links)
                {
                    var node = LinkOf(detail, link.No);
                    var expected = link.Undone && rep.Live?.Person == link.Person ? [] : StayingWith(reps, rep, link).Select(o => o.Id).Order(StringComparer.Ordinal).ToArray();
                    var listed = IdsOf(ArrayOf(node, "sameSpecimenLinks")).Order(StringComparer.Ordinal).ToArray();
                    Assert.True(expected.SequenceEqual(listed), Inv($"I1 {rep.Accession} 番号{link.No}：期待 {expected.Length} 件、応答 {listed.Length} 件"));
                    if (link.Undone) listedAsRemaining.UnionWith(listed.Select(id => (id, link.Person)));
                    if (link.Undone) continue;

                    var gone = reps.SelectMany(a => a.Links.Where(l => l.Undone && Same(a, l, rep)).Select(l => (Report: a, Link: l))).ToList();
                    var mark = gone.Any(g => g.Report.Live?.Person != g.Link.Person);
                    Assert.True(mark == FlagOf(node), Inv($"I2 {rep.Accession} の印：期待 {mark}"));
                    if (mark) marked.Add((rep.Id, link.Person));
                    var previous = gone.Select(g => Inv($"{g.Report.Accession} False {g.Report.Live?.Person == g.Link.Person}"))
                        .Concat(rep.Links.Where(l => l.Undone && l.Person == link.Person).Select(_ => Inv($"{rep.Accession} True True"))).Order(StringComparer.Ordinal).ToArray();
                    var told = ArrayOf(node, "previousUnlinks").Select(p => Inv($"{(string)p["accessionNo"]!} {(bool)p["sameReport"]!} {(bool)p["nowLinkedToThisPatient"]!}")).Order(StringComparer.Ordinal).ToArray();
                    Assert.True(previous.SequenceEqual(told), Inv($"I2 {rep.Accession} の前の取消：期待 [{string.Join('/', previous)}]、応答 [{string.Join('/', told)}]"));
                }
            }

            Assert.True(listedAsRemaining.IsSubsetOf(marked), "I3：残りとして出たのに、印が出ない報告がある");
            if (marked.Count > 0) seen.Add("mark");

            // 7.1 の印も同じ（一覧・表で読む人と、開いて読む人で食い違わない）
            foreach (var person in new[] { 1, 2 })
            {
                foreach (var report in Items(await LabResultsOkAsync(x.F.DoctorA, Patient(person)), "reports"))
                    Assert.Equal(marked.Contains(((string)report["reportId"]!, person)), FlagOf(report));
            }

            for (var d = 0; d < doctors.Length; d++)
            {
                var actual = (await NoticesAsync(doctors[d]))
                    .Select(n => new Notice((string)n["reportId"]!, (int)n["linkNo"]!, (string)n["basis"]!, (bool)n["nowLinkedToThisPatient"]!, string.Join(',', IdsOf(ArrayOf(n, "remaining")).Order(StringComparer.Ordinal))))
                    .OrderBy(n => n.ReportId, StringComparer.Ordinal).ThenBy(n => n.LinkNo).ToList();
                var expected = ExpectedNotices(d);
                Assert.True(expected.SequenceEqual(actual), Inv($"I4 医師{d}：期待 [{string.Join(" ; ", expected)}]、応答 [{string.Join(" ; ", actual)}]"));
                foreach (var lost in before[d].Where(b => !actual.Any(n => n.ReportId == b.ReportId && n.LinkNo == b.LinkNo)))
                {
                    var byAck = acked is { } k && k.Doctor == d && k.Notice == lost;
                    var byUndo = lost.Basis == ByRemaining && undone is not null && lost.Remaining.Contains(undone.Id, StringComparison.Ordinal);
                    Assert.True(byAck || byUndo, Inv($"I5 医師{d}：既読にしていない知らせが消えた（{lost.Basis}）"));
                    seen.Add(byAck ? "acked" : "replaced");
                }

                foreach (var n in actual) seen.Add(n.Basis + (n.NowLinked ? "+back" : "") + (n.Remaining.Length == 0 ? "+none" : ""));
                before[d] = actual;
            }
        }

        try
        {
            // 決まった並び：A・X が自動で結び付く → 医師C が A を、医師B が X を確認 → A を取り消す → A を P1 に戻す → もう一度外す → X を取り消す → 送り直しを手で結び付けて確認
            await ImportStep(1, x.C.O1, 0);
            await ImportStep(1, x.C.O1, 0);
            await ReviewStep(reps[0], 1);
            await ReviewStep(reps[1], 0);
            await CheckAsync(null, null);
            await CheckAsync(await UndoStep(reps[0]), null);
            await LinkStep(reps[0], 1, x.C.O1);
            await CheckAsync(null, null);
            await CheckAsync(await UndoStep(reps[0]), null);
            await CheckAsync(await UndoStep(reps[1]), null);
            await ImportStep(1, x.C.O1, 0);
            Assert.Null(reps[2].Live); // 送り直しは自動では結び付かない（#1133）
            await LinkStep(reps[2], 1, null);
            await ReviewStep(reps[2], 1);
            await CheckAsync(null, null);
            var firstAck = await AckStep(1);
            await CheckAsync(null, (1, firstAck!));
            // 医師B が前の結び付けでだけ確認した X を P1 に戻し、誰も確認しないうちに、別の送り直しと X を取り消す（#1199）
            await LinkStep(reps[1], 1, null);
            await CheckAsync(null, null);
            await CheckAsync(await UndoStep(reps[2]), null);
            await CheckAsync(await UndoStep(reps[1]), null);
            Assert.Superset(new HashSet<string>
            {
                "mark", ByThisReport, ByRemaining, ByRemaining + "+back", ByThisReport + "+back", ByThisReport + "+none", "acked", "replaced", "earlier-link", "earlier-link-of-the-remaining",
            }, seen);

            for (var step = 0; step < 24; step++)
            {
                var op = Enum.GetValues<Op>()[random.Next(Enum.GetValues<Op>().Length)];
                var person = random.Next(4) == 0 ? 2 : 1;
                var doctor = random.Next(doctors.Length);
                var live = reps.Where(r => r.Live is not null).ToList();
                var open = reps.Where(r => r.Live is null).ToList();
                var picked = live.Count > 0 ? live[random.Next(live.Count)] : null;
                var waiting = open.Count > 0 ? open[random.Next(open.Count)] : null;
                Rep? undone = null;
                Notice? ack = null;
                switch (op)
                {
                    case Op.Import or Op.ImportNoRef when reps.Count < 9:
                        await ImportStep(person, op == Op.ImportNoRef ? "" : orders[person][random.Next(orders[person].Length)], random.Next(3));
                        break;
                    case Op.Undo or Op.UndoAgain:
                        undone = await UndoStep(picked);
                        break;
                    case Op.LinkBack when waiting?.Links.Count > 0:
                        await LinkStep(waiting, waiting.Links[^1].Person, null);
                        break;
                    case Op.LinkAnywhere:
                        await LinkStep(waiting, person, random.Next(2) == 0 ? null : orders[person][random.Next(orders[person].Length)]);
                        break;
                    case Op.Review:
                        await ReviewStep(picked, doctor);
                        break;
                    case Op.Instruct:
                        await InstructStep(picked, doctor);
                        break;
                    case Op.Ack:
                        ack = await AckStep(doctor);
                        break;
                }

                await CheckAsync(undone, ack is null ? null : (doctor, ack));
            }
        }
        catch (Exception e)
        {
            throw new Xunit.Sdk.XunitException($"{log}{e}");
        }
    }
}
