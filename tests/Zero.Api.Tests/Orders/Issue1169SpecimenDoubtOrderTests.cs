using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1169（リスクA、HZ-572）の LF-26：A の取消と X の対応済みが同時に届いたときと、操作の順番を乱数（種を固定）で入れ替えても、
/// 注意・件数・並び・完了の止めが食い違わず、止めを外せる医師が必ずいること（design-and-verification.md の 3.5）。実装より先に qa が書いた。
/// </summary>
[Trait("Issue", "1169")]
[Trait("Hazard", "HZ-572")]
public sealed class Issue1169SpecimenDoubtOrderTests : Issue1169SpecimenDoubtTestBase
{
    // ---------- 同時 ----------

    /// <summary>どちらが先になるかは決めない（両方の順は、1つずつの LF-22・LF-24 が確かめる）。ここでは、どちらでも 500 にならず、漏れない終わり方だけになることを見る。</summary>
    [Fact]
    [Trait("Req", "REQ-605-2")]
    [Trait("Req", "REQ-605-3")]
    public async Task LF26_when_the_undo_meets_the_completion_it_ends_either_not_completed_or_completed_and_listed_with_the_doubt()
    {
        var x = await SdSetupAsync();
        for (var i = 0; i < 6; i++)
        {
            // 前の回の報告に当たらないよう、回ごとに新しい指示と別の採取日を使う
            var (order, _) = await FinalizedLabAsync(x.S, x.C.M, x.P1, x.C.E1);
            var (accA, accX) = (Inv($"SPA-{i}"), Inv($"SPX-{i}"));
            var a = await ImportOneAsync(x, accA, Row1(x, accA, orderRef: order, day: i % 6));
            var resent = await ImportOneAsync(x, accX, Row1(x, accX, orderRef: order, day: i % 6));
            var id = await ReviewAndInstructAsync(x, x.F.DoctorB, resent);

            var undo = UnlinkAsync(x.Clerk2, a, 1, x.P1, UnlinkReason);
            var complete = CompleteAsync(x.F.Nurse, id, x.P1);
            await Task.WhenAll(undo, complete);
            AssertSuccess(await undo);
            var response = await complete;
            if (response.StatusCode != HttpStatusCode.Created) await AssertProblemAsync(response, HttpStatusCode.Conflict, DoubtProblem);

            Assert.Equal(response.StatusCode == HttpStatusCode.Created ? StateCompleted : StatePending, await StateOfAsync(x.F.Nurse, x.P1, id));
            await AssertDoubtEverywhereAsync(x, resent, id, false);
            await AssertOpenListAsync(x.F.Nurse, 1, id);
            await AckAsync(x, x.F.DoctorB, a);
            if (response.StatusCode != HttpStatusCode.Created) await AssertCreatedAsync(await CompleteAsync(x.F.Nurse, id, x.P1));
            await AssertOpenListAsync(x.F.Nurse, 0);
        }
    }

    // ---------- 順番 ----------

    private sealed class Rep
    {
        public required string Accession { get; init; }
        public required string Id { get; init; }
        public required int Person { get; init; }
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

        /// <summary>この結び付けで確認したか、対応を指示した医師（0＝医師B、1＝医師C）。</summary>
        public HashSet<int> Involved { get; } = [];

        /// <summary>この取消を既読にした医師。</summary>
        public HashSet<int> Acked { get; } = [];
    }

    private sealed record Task1(Guid Id, Rep Report, Lnk Link, bool ForClerk)
    {
        public Guid? LiveCompletion { get; set; }
        public Guid? LastAttempt { get; set; }
    }

    /// <summary>6.6b の1を、試験の側の記録だけで当てる：X の今の結び付けに当たる、別の報告の取り消した結び付け。</summary>
    private static (Rep Report, Lnk Link)[] Matching(IEnumerable<Rep> all, Rep x, Lnk live) =>
        all.Where(a => a != x).SelectMany(a => a.Links
            .Where(l => l.Undone && l.Person == live.Person && (a.Day == x.Day || (x.FileOrder.Length > 0 && (x.FileOrder == a.FileOrder || x.FileOrder == l.OrderId))))
            .Select(l => (a, l))).ToArray();

    private static (Rep Report, Lnk Link)[] Unconfirmed(IEnumerable<Rep> all, Task1 t) =>
        t.Link.Undone ? [] : Matching(all, t.Report, t.Link).Where(m => !m.Link.Acked.Overlaps(t.Link.Involved)).ToArray();

    private static bool? ExpectedDoubt(IReadOnlyCollection<Rep> all, Task1 t)
    {
        if (t.Link.Undone) return null;
        var matching = Matching(all, t.Report, t.Link);
        if (Unconfirmed(all, t).Length > 0) return false;
        return matching.Any(m => m.Report.Live?.Person != m.Link.Person) ? true : null;
    }

    private enum Op { Import, Undo, LinkBack, LinkAnywhere, Review, Instruct, Attempt, Complete, CompleteAgain, Retract, Withdraw, Ack, AckAgain, Correct, AckCorrection }

    /// <summary>
    /// 操作ごとに、試験の側の記録から求めた疑いと照らす：
    ///  D1 7.2・7.3・7.4 の specimenDoubt が、どの指示でも期待どおり。
    ///  D2 担当の一覧（看護師・医事職員）の並びと specimenDoubtCount：開いた指示・訂正の印・確かめ待ちの疑い（完了を含み、取り下げを除く）だけが、印のあるものを先に、指示の古い順。
    ///  D3 完了が 201 なら、その時点で疑いは「確かめ待ち」でなかった。「確かめ待ち」で、ほかに止める理由がなければ、断る理由は疑い。
    ///  D4 「確かめ待ち」の指示には、その取消の知らせが未読で出ていて、concernsMe が真の医師が必ずいる（止めを外せる）。
    /// 乱数の前に、どの結果も必ず1回は起きる決まった並びを流す（空振りを防ぐ）。
    /// </summary>
    [Theory]
    [Trait("Req", "REQ-605-2")]
    [Trait("Req", "REQ-605-3")]
    [Trait("Req", "REQ-604-7")]
    [InlineData(1169)]
    [InlineData(11691)]
    [InlineData(116911)]
    public async Task LF26_in_any_order_the_doubts_the_list_the_count_and_the_stop_agree_and_some_doctor_can_always_release_it(int seed)
    {
        var x = await SdSetupAsync();
        var random = new Random(seed);
        var log = new StringBuilder().AppendLine(Inv($"種 {seed}"));
        var reps = new List<Rep>();
        var tasks = new List<Task1>();
        var orders = new Dictionary<int, string[]> { [1] = [x.C.O1, x.O1b], [2] = [x.C.O2] };
        Browser[] doctors = [x.F.DoctorB, x.F.DoctorC];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var corrections = 0;
        string Patient(int person) => person == 1 ? x.P1 : x.P2;
        string RowFor(string acc, int person, string orderRef, int day, string value) =>
            R(acc, orderRef, person == 1 ? x.C.N1 : x.C.N2, x.C.Today, person: person, value: value, collected: x.Day(day));

        async Task ImportStep(int person, string orderRef, int day)
        {
            var acc = Inv($"SQ-{reps.Count:D3}");
            log.AppendLine(Inv($"取り込み {acc} 患者{person} 指示{Array.IndexOf(orders[person], orderRef)} 日{day}"));
            await ImportOkAsync(x.S.Clerk, Batch(RowFor(acc, person, orderRef, day, "7.40")));
            var rep = new Rep { Accession = acc, Id = await ReportIdAsync(x.C, acc), Person = person, FileOrder = orderRef, Day = day };
            // 自動で結び付くかは #1133 の試験（LR-22）が確かめる。ここでは結果を記録に写す
            if (await LiveLinksAsync(x.S.Tenant, rep.Id) == 1) rep.Links.Add(new Lnk { No = 1, Person = person, OrderId = orderRef });
            reps.Add(rep);
        }

        async Task UndoStep(Rep? rep)
        {
            if (rep?.Live is not { } live) return;
            log.AppendLine(Inv($"取消 {rep.Accession} 番号{live.No} 患者{live.Person}"));
            AssertSuccess(await UnlinkAsync(x.Clerk2, rep.Id, live.No, Patient(live.Person), "試験の取消"));
            live.Undone = true;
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
            if (rep?.Live is not { } live) return;
            var response = await ReviewCurrentAsync(doctors[doctor], rep.Id, Patient(live.Person));
            log.AppendLine(Inv($"確認 {rep.Accession} 医師{doctor} → {(int)response.StatusCode}"));
            AssertStatusIn(response, HttpStatusCode.Created, HttpStatusCode.Conflict);
            if (response.StatusCode == HttpStatusCode.Created) live.Involved.Add(doctor);
        }

        async Task InstructStep(Rep? rep, int doctor, int kind)
        {
            if (rep?.Live is not { } live) return;
            var requestId = Guid.NewGuid();
            var response = await InstructCurrentAsync(doctors[doctor], rep.Id, Patient(live.Person), new[] { x.F.KindPhone, x.F.KindGuide, x.F.KindClerk }[kind], requestId: requestId);
            log.AppendLine(Inv($"指示 {rep.Accession} 医師{doctor} 種類{kind} → {(int)response.StatusCode}"));
            AssertStatusIn(response, HttpStatusCode.Created, HttpStatusCode.Conflict); // まだ確認していない・同じ種類が開いている
            if (response.StatusCode != HttpStatusCode.Created) return;
            tasks.Add(new Task1(await FollowUpIdByRequestAsync(requestId), rep, live, kind == 2));
            live.Involved.Add(doctor);
        }

        Browser Assignee(Task1 t) => t.ForClerk ? x.F.Clerk : x.F.Nurse;

        async Task AttemptStep(Task1? t, bool reached)
        {
            if (t is null) return;
            var requestId = Guid.NewGuid();
            var response = await AttemptAsync(Assignee(t), t.Id, Patient(t.Link.Person), reached ? "reached" : "not_reached", requestId: requestId);
            log.AppendLine(Inv($"試み {tasks.IndexOf(t)} → {(int)response.StatusCode}"));
            AssertStatusIn(response, HttpStatusCode.Created, HttpStatusCode.Conflict);
            if (response.StatusCode != HttpStatusCode.Created) return;
            t.LastAttempt = await ActionIdByRequestAsync(requestId);
            if (ExpectedDoubt(reps, t) == false) seen.Add("attempt-while-stopped");
        }

        async Task CompleteStep(Task1? t)
        {
            if (t is null) return;
            var doubt = ExpectedDoubt(reps, t);
            var before = await FollowUpDetailOkAsync(x.F.Nurse, Patient(t.Link.Person), t.Id);
            var onlyTheDoubt = (string)before["state"]! is StatePending or StateUnreached && before["correctionMark"] is null && (string?)before["reportReviewState"] == Reviewed;
            var requestId = Guid.NewGuid();
            var response = await CompleteAsync(Assignee(t), t.Id, Patient(t.Link.Person), requestId: requestId);
            log.AppendLine(Inv($"完了 {tasks.IndexOf(t)}（疑い {Show(doubt)}） → {(int)response.StatusCode}"));
            if (response.StatusCode == HttpStatusCode.Created)
            {
                Assert.True(doubt != false, "D3：医師が確かめていないのに対応済みにできた");
                t.LiveCompletion = await ActionIdByRequestAsync(requestId);
                seen.Add("completed-" + Show(doubt));
                return;
            }

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            if (!onlyTheDoubt) return;
            Assert.True(doubt == false, "D3：止める理由がないのに断られた");
            await AssertProblemAsync(response, HttpStatusCode.Conflict, DoubtProblem);
            seen.Add("refused");
        }

        async Task RetractStep(Task1? t)
        {
            if (t is null || (t.LiveCompletion ?? t.LastAttempt) is not { } action) return;
            log.AppendLine(Inv($"誤記の印 {tasks.IndexOf(t)}"));
            await AssertCreatedAsync(await RetractAsync(Assignee(t), t.Id, Patient(t.Link.Person), action));
            if (t.LiveCompletion is null) t.LastAttempt = null;
            t.LiveCompletion = null;
        }

        async Task WithdrawStep(Task1? t, int doctor)
        {
            if (t is null) return;
            var response = await WithdrawAsync(doctors[doctor], t.Id, Patient(t.Link.Person));
            log.AppendLine(Inv($"取り下げ {tasks.IndexOf(t)} → {(int)response.StatusCode}"));
            AssertStatusIn(response, HttpStatusCode.Created, HttpStatusCode.Conflict);
        }

        async Task AckStep(int doctor)
        {
            var notices = await NoticesAsync(doctors[doctor]);
            if (notices.Length == 0) return;
            var notice = notices[random.Next(notices.Length)];
            var rep = reps.Single(r => r.Id == (string)notice["reportId"]!);
            var link = rep.Links.Single(l => l.No == (int)notice["linkNo"]!);
            log.AppendLine(Inv($"既読 {rep.Accession} 番号{link.No} 医師{doctor}"));
            AssertSuccess(await UnlinkAckAsync(doctors[doctor], rep.Id, link.No, Patient(link.Person)));
            link.Acked.Add(doctor);
        }

        async Task CorrectStep(Rep rep)
        {
            log.AppendLine(Inv($"訂正 {rep.Accession}"));
            await ImportOkAsync(x.S.Clerk, Batch(RowFor(rep.Accession, rep.Person, rep.FileOrder, rep.Day, Inv($"8.{++corrections:D2}"))));
        }

        async Task AckCorrectionStep(Task1? t)
        {
            if (t is null) return;
            var response = await CorrectionAckAsync(doctors[0], t.Id, Patient(t.Link.Person), t.Report.Id);
            log.AppendLine(Inv($"訂正の確かめ {tasks.IndexOf(t)} → {(int)response.StatusCode}"));
            AssertStatusIn(response, HttpStatusCode.Created, HttpStatusCode.OK, HttpStatusCode.Conflict);
        }

        async Task CheckAsync()
        {
            var (open, closed) = (await ListOkAsync(x.F.Nurse, "all"), await ListOkAsync(x.F.Nurse, "all", "closed"));
            var byPatient = new Dictionary<int, JsonNode> { [1] = await PatientFollowUpsOkAsync(x.F.Clerk, x.P1), [2] = await PatientFollowUpsOkAsync(x.F.Clerk, x.P2) };
            var expectedOpen = new List<(Task1 Task, bool Marked)>();
            var doubtful = new HashSet<Guid>();
            foreach (var t in tasks)
            {
                var expected = ExpectedDoubt(reps, t);
                var detail = await FollowUpDetailOkAsync(x.F.Nurse, Patient(t.Link.Person), t.Id);
                var nodes = new List<(string Where, JsonNode? Node)> { ("7.4", detail), ("7.2", FollowUpIn(byPatient[t.Link.Person], t.Id)) };
                nodes.AddRange(new[] { ("7.3 open", RowOf(open, t.Id)), ("7.3 closed", RowOf(closed, t.Id)) }.Where(n => n.Item2 is not null).Select(n => (n.Item1, n.Item2)));
                foreach (var (where, node) in nodes)
                {
                    var actual = DoubtOf(node, where);
                    Assert.True(expected == actual, Inv($"D1 指示{tasks.IndexOf(t)}（{t.Report.Accession}）の {where}：期待 {Show(expected)}、応答 {Show(actual)}"));
                }

                var state = (string)detail["state"]!;
                seen.Add(Show(expected));
                if (state == StateCompleted) seen.Add("completed+" + Show(expected));
                var waiting = expected == false && state != StateWithdrawn;
                if (waiting) doubtful.Add(t.Id);
                var marked = waiting || (detail["correctionMark"] is not null && state != StateWithdrawn);
                if (marked || state is StatePending or StateUnreached) expectedOpen.Add((t, marked));
            }

            foreach (var (name, browser, forClerk) in new[] { ("看護師", x.F.Nurse, false), ("医事職員", x.F.Clerk, true) })
            {
                var list = await ListOkAsync(browser);
                var expected = expectedOpen.Where(e => e.Task.ForClerk == forClerk).OrderBy(e => e.Marked ? 0 : 1).Select(e => e.Task.Id).ToArray(); // tasks は指示の古い順
                Assert.True(Ids(expected).SequenceEqual(FollowUpIdsOf(list)), Inv($"D2 {name}の一覧の並び：期待 [{Names(expected)}]、応答 [{Names(FollowUpIdsOf(list).Select(Guid.Parse))}]"));
                Assert.True(expected.Count(doubtful.Contains) == DoubtCountOf(list), Inv($"D2 {name}の確かめ待ちの件数：期待 {expected.Count(doubtful.Contains)}、応答 {DoubtCountOf(list)}"));
            }

            var notices = new List<JsonNode[]>();
            foreach (var doctor in doctors) notices.Add(await NoticesAsync(doctor));
            foreach (var t in tasks.Where(t => ExpectedDoubt(reps, t) == false))
            {
                foreach (var (report, link) in Unconfirmed(reps, t))
                {
                    var canRelease = notices.SelectMany(n => n).Any(n => (string)n["reportId"]! == report.Id && (int)n["linkNo"]! == link.No
                        && ArrayOf(n, "remaining").Any(r => (string)r["reportId"]! == t.Report.Id && FlagOf(r, "concernsMe")));
                    Assert.True(canRelease, Inv($"D4 指示{tasks.IndexOf(t)}：{report.Accession} 番号{link.No} の取消を確かめられる医師に、知らせが出ていない"));
                }
            }
        }

        string Names(IEnumerable<Guid> ids) => string.Join(',', ids.Select(id => tasks.FindIndex(t => t.Id == id)));

        try
        {
            // 決まった並び：A・X が自動で結び付く → 医師B が X を確認して指示 → 看護師が完了 → A を取り消す → 完了に誤記の印 → 完了は断られる → 既読 → 完了
            //   → A を戻す → もう一度外す → 取り下げの指示 → X を取り消す
            await ImportStep(1, x.C.O1, 0);
            await ImportStep(1, x.C.O1, 0);
            await ReviewStep(reps[1], 0);
            await InstructStep(reps[1], 0, 0);
            await CheckAsync();
            await CompleteStep(tasks[0]);
            await UndoStep(reps[0]);
            await CheckAsync();
            await RetractStep(tasks[0]);
            await CompleteStep(tasks[0]);
            await AttemptStep(tasks[0], reached: true);
            await InstructStep(reps[1], 1, 2);
            await CheckAsync();
            await AckStep(0);
            await CheckAsync();
            await CompleteStep(tasks[0]);
            await CheckAsync(); // 対応済みで、医師が確かめた（この後 A を結び付け直すと、疑いは消える）
            await LinkStep(reps[0], 1, null);
            await CheckAsync();
            await UndoStep(reps[0]);
            await WithdrawStep(tasks[1], 1);
            await CheckAsync();
            await UndoStep(reps[1]);
            await CheckAsync();
            Assert.Superset(new HashSet<string>
            {
                Show(null), Show(false), Show(true), "completed+" + Show(false), "completed+" + Show(true), "completed+" + Show(null),
                "completed-" + Show(null), "completed-" + Show(true), "refused", "attempt-while-stopped",
            }, seen);

            // 乱数で壊しやすいよう、もう1組を結び付けておく
            await ImportStep(1, x.O1b, 1);
            await ImportStep(1, x.O1b, 1);
            for (var step = 0; step < 30; step++)
            {
                var op = Enum.GetValues<Op>()[random.Next(Enum.GetValues<Op>().Length)];
                var person = random.Next(5) == 0 ? 2 : 1;
                var doctor = random.Next(doctors.Length);
                var live = reps.Where(r => r.Live is not null).ToList();
                var free = reps.Where(r => r.Live is null).ToList();
                var picked = live.Count > 0 ? live[random.Next(live.Count)] : null;
                var waiting = free.Count > 0 ? free[random.Next(free.Count)] : null;
                var task = tasks.Count > 0 ? tasks[random.Next(tasks.Count)] : null;
                switch (op)
                {
                    case Op.Import when reps.Count < 9:
                        await ImportStep(person, orders[person][random.Next(orders[person].Length)], random.Next(3));
                        break;
                    case Op.Undo:
                        await UndoStep(picked);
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
                        await ReviewStep(picked, random.Next(doctors.Length)); // 未確認なら先に確認する（確認済みなら 409 で何も変わらない）
                        await InstructStep(picked, doctor, random.Next(3));
                        break;
                    case Op.Attempt:
                        await AttemptStep(task, random.Next(2) == 0);
                        break;
                    case Op.Complete or Op.CompleteAgain:
                        await CompleteStep(task);
                        break;
                    case Op.Retract:
                        await RetractStep(task);
                        break;
                    case Op.Withdraw:
                        await WithdrawStep(task, doctor);
                        break;
                    case Op.Ack or Op.AckAgain:
                        await AckStep(doctor);
                        break;
                    case Op.Correct when picked is not null && corrections < 20:
                        await CorrectStep(picked);
                        break;
                    case Op.AckCorrection:
                        await AckCorrectionStep(task);
                        break;
                }

                await CheckAsync();
            }
        }
        catch (Exception e)
        {
            throw new Xunit.Sdk.XunitException($"{log}{e}");
        }
    }
}
