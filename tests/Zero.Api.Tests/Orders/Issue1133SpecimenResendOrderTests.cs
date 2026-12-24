using System.Net;
using System.Text;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1133（リスクA、HZ-528）の受入試験：操作の順番を乱数（種を固定）で入れ替えても成り立つこと（LR-22。design-and-verification.md の 3.5）と、
/// 取消と取り込み・取消と手の結び付けが同時に届いたとき（LR-23）。実装より先に qa が書いた。
/// </summary>
public sealed class Issue1133SpecimenResendOrderTests : Issue1133SpecimenResendTestBase
{
    // ---------- LR-22 ----------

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
        public required string Id { get; init; }
        public required int Person { get; init; }
        public required string? OrderId { get; init; }
        public bool Undone { get; set; }
    }

    /// <summary>試験の側の記録だけで求めた、報告（採取日・ファイルの指示）と患者に当たる、別の報告の取り消した結び付け（6.2.1 の条件）。</summary>
    private static string[] Applicable(IEnumerable<Rep> all, string accession, int person, string fileOrder, int day) =>
        all.Where(r => r.Accession != accession)
            .SelectMany(r => r.Links.Where(l => l.Undone && l.Person == person
                && (r.Day == day || (fileOrder.Length > 0 && (fileOrder == l.OrderId || fileOrder == r.FileOrder)))))
            .Select(l => l.Id).Order(StringComparer.Ordinal).ToArray();

    private enum Op { Import, ImportNoRef, ImportWrongBirth, Unlink, LinkSeen, LinkSeenWithoutReason, LinkWithUndoBetween }

    /// <summary>
    /// 取り込み・取消・結び付け直し・送り直しを並べる。取り込みのたびに、
    ///  I1 自動で結び付いた報告には、その時点で、同じ患者・同じ採取日か同じ指示の取り消した結び付けがない。当たる報告は previously-unlinked で、結び付けの行がない。
    ///  I2 当たらない正しい報告は、自動で結び付く。
    /// 手の結び付けのたびに、
    ///  I3 7.4 の並びは、その時点で当たる取消の集合と同じ。
    ///  I4 201 になった手の結び付けは、送った ID の集合がその時点で当たる取消の集合と同じ。違えば 409 で、行が増えない。当たる取消があり理由がなければ 400。
    /// 乱数の前に、どの結果（自動・previously-unlinked・409・400・知らせつきの 201）も必ず1回は起きる決まった並びを流す（空振りを防ぐ）。
    /// </summary>
    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1133")]
    [Trait("Req", "REQ-601-3")]
    [Trait("Req", "REQ-602-2")]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-528")]
    [InlineData(1133)]
    [InlineData(11331)]
    [InlineData(113311)]
    public async Task LR22_in_any_order_no_report_links_over_an_undone_link_that_was_not_shown_and_unrelated_reports_still_link(int seed)
    {
        var x = await SrSetupAsync();
        var random = new Random(seed);
        var log = new StringBuilder().AppendLine(Inv($"種 {seed}"));
        var reps = new List<Rep>();
        var seen = new HashSet<string>();
        var orders = new Dictionary<int, string[]> { [1] = [x.C.O1, x.O1b], [2] = [x.C.O2] };
        var serial = 0;
        string Patient(int person) => person == 1 ? x.P1 : x.P2;

        async Task ImportStep(int person, string orderRef, int day, bool wrongBirth)
        {
            var acc = Inv($"SQ-{serial++:D3}");
            log.AppendLine(Inv($"取り込み {acc} 患者{person} 指示{Array.IndexOf(orders[person], orderRef)} 日{day} 生年月日の誤り={wrongBirth}"));
            var row = R(acc, orderRef, person == 1 ? x.C.N1 : x.C.N2, x.C.Today, person: person, collected: x.Day(day), birth: wrongBirth ? WrongBirth : null);
            await ImportOkAsync(x.S.Clerk, Batch(row));
            var rep = new Rep { Accession = acc, Id = await ReportIdAsync(x.C, acc), Person = person, FileOrder = orderRef, Day = day };
            var expected = orderRef.Length == 0 ? "no-order-ref"
                : wrongBirth ? "demographics-mismatch"
                : Applicable(reps, acc, person, orderRef, day).Length > 0 ? PreviouslyUnlinked : null;
            Assert.Equal(expected, await ReasonOfAsync(x.C, acc)); // I1・I2
            Assert.Equal(expected is null ? 1 : 0, await LinkCountAsync(rep.Id));
            if (expected is null) rep.Links.Add(new Lnk { Id = await LinkIdAsync(rep.Id, 1), Person = person, OrderId = orderRef });
            seen.Add(expected ?? "auto");
            reps.Add(rep);
        }

        async Task UnlinkStep(Rep rep)
        {
            log.AppendLine(Inv($"取消 {rep.Accession} 番号{rep.Links.Count}"));
            AssertSuccess(await UnlinkAsync(x.Nurse, rep.Id, rep.Links.Count, Patient(rep.Live!.Person), "試験の取消"));
            rep.Live!.Undone = true;
        }

        async Task LinkStep(Rep rep, int person, string? orderId, bool withReason, Rep? undoBetween)
        {
            log.AppendLine(Inv($"手の結び付け {rep.Accession} → 患者{person} 指示{(orderId is null ? "なし" : Array.IndexOf(orders[person], orderId))} 理由={withReason} 間の取消={undoBetween?.Accession ?? "なし"}"));
            var shown = await SameSpecimenIdsAsync(x.S.Clerk, rep.Id, Patient(person));
            Assert.Equal(Applicable(reps, rep.Accession, person, rep.FileOrder, rep.Day), shown.Order(StringComparer.Ordinal)); // I3
            if (undoBetween is not null) await UnlinkStep(undoBetween);
            var now = Applicable(reps, rep.Accession, person, rep.FileOrder, rep.Day);
            var before = await LinkCountAsync(rep.Id);
            var response = await LinkSentAsync(x, rep.Id, Patient(person), withReason ? "試験：確かめた" : null, shown, rep.Links.Count + 1, orderId);
            // I4
            if (!now.SequenceEqual(shown.Order(StringComparer.Ordinal)))
            {
                await AssertProblemAsync(response, HttpStatusCode.Conflict, UnlinksChanged);
                seen.Add("409");
            }
            else if (!withReason && now.Length > 0)
            {
                await AssertProblemAsync(response, HttpStatusCode.BadRequest, "link-reason-required");
                seen.Add("400");
            }
            else if (!withReason && response.StatusCode == HttpStatusCode.BadRequest)
            {
                Assert.Equal(ProblemOf("link-reason-required"), await ProblemTypeAsync(response)); // 欄の違いで理由が要る（今までの決まり）
            }
            else
            {
                AssertSuccess(response);
                rep.Links.Add(new Lnk { Id = await LinkIdAsync(rep.Id, rep.Links.Count + 1), Person = person, OrderId = orderId });
                seen.Add(now.Length > 0 ? "201-shown" : "201");
                return;
            }

            Assert.Equal(before, await LinkCountAsync(rep.Id));
        }

        try
        {
            // 決まった並び：自動 → 並べの間の取消で 409 → 理由なしで 400 → 知らせつきの 201 → 送り直しが previously-unlinked → 当たらない報告は自動
            await ImportStep(1, x.C.O1, 0, wrongBirth: false);
            await ImportStep(1, x.C.O1, 0, wrongBirth: true);
            await LinkStep(reps[1], 1, x.C.O1, withReason: true, undoBetween: reps[0]);
            await LinkStep(reps[1], 1, x.C.O1, withReason: false, undoBetween: null);
            await LinkStep(reps[1], 1, x.C.O1, withReason: true, undoBetween: null);
            await ImportStep(1, x.C.O1, 3, wrongBirth: false);
            await ImportStep(1, x.O1b, 4, wrongBirth: false);
            Assert.Superset(new HashSet<string> { "auto", "409", "400", "201-shown", PreviouslyUnlinked }, seen);

            for (var step = 0; step < 30; step++)
            {
                var op = Enum.GetValues<Op>()[random.Next(Enum.GetValues<Op>().Length)];
                var person = random.Next(2) + 1;
                var order = orders[person][random.Next(orders[person].Length)];
                var live = reps.Where(r => r.Live is not null).ToList();
                var open = reps.Where(r => r.Live is null).ToList();
                switch (op)
                {
                    case Op.Import or Op.ImportNoRef or Op.ImportWrongBirth:
                        await ImportStep(person, op == Op.ImportNoRef ? "" : order, random.Next(5), op == Op.ImportWrongBirth);
                        break;
                    case Op.Unlink when live.Count > 0:
                        await UnlinkStep(live[random.Next(live.Count)]);
                        break;
                    case Op.LinkSeen or Op.LinkSeenWithoutReason or Op.LinkWithUndoBetween when open.Count > 0:
                        await LinkStep(open[random.Next(open.Count)], person, random.Next(2) == 0 ? order : null, op != Op.LinkSeenWithoutReason,
                            op == Op.LinkWithUndoBetween && live.Count > 0 ? live[random.Next(live.Count)] : null);
                        break;
                }
            }
        }
        catch (Exception e)
        {
            throw new Xunit.Sdk.XunitException($"{log}{e}");
        }
    }

    // ---------- LR-23 同時 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1133")]
    [Trait("Req", "REQ-601-3")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR23_undoing_the_original_and_importing_the_resend_at_the_same_time_ends_as_one_of_the_two_orders_without_an_error()
    {
        var x = await SrSetupAsync();
        for (var i = 0; i < 4; i++)
        {
            // 前の回の取消に当たらないよう、回ごとに新しい指示と別の採取日を使う
            var (order, _) = await FinalizedLabAsync(x.S, x.C.M, x.P1, x.C.E1);
            var (accession, resend) = (Inv($"RC-A{i}"), Inv($"RC-X{i}"));
            var a = await ImportOneAsync(x, accession, P1Row(x, accession, orderRef: order, collected: x.Day(i)), linked: true);
            var undo = UnlinkAsync(x.Nurse, a, 1, x.P1, UnlinkReason);
            var import = ImportAsync(x.S.Clerk, Batch(P1Row(x, resend, orderRef: order, collected: x.Day(i))));
            await Task.WhenAll(undo, import);
            AssertSuccess(await undo);
            Assert.Equal(HttpStatusCode.Created, (await import).Status);
            Assert.Equal(0, await LiveLinksAsync(x.S.Tenant, a));
            var live = await LiveLinksAsync(x.S.Tenant, await ReportIdAsync(x.C, resend));
            var reason = await ReasonOfAsync(x.C, resend);
            Assert.True((reason, live) is (PreviouslyUnlinked, 0) or (null, 1), $"{i} 回目：理由 {reason ?? "なし"}、生きている結び付け {live}");

            // 取消が確定した後に届いた送り直しは、必ず手に回る
            var later = Inv($"RC-Y{i}");
            await ImportOneAsync(x, later, P1Row(x, later, orderRef: order, collected: x.Day(i)), linked: false);
            Assert.Equal(PreviouslyUnlinked, await ReasonOfAsync(x.C, later));
        }
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1133")]
    [Trait("Req", "REQ-602-2")]
    [Trait("Hazard", "HZ-528")]
    public async Task LR23_undoing_the_original_and_linking_the_resend_by_hand_at_the_same_time_ends_as_409_or_as_linked_first_without_an_error()
    {
        var x = await SrSetupAsync();
        for (var i = 0; i < 4; i++)
        {
            var (order, _) = await FinalizedLabAsync(x.S, x.C.M, x.P1, x.C.E1);
            var (accession, resend) = (Inv($"RL-A{i}"), Inv($"RL-X{i}"));
            var a = await ImportOneAsync(x, accession, P1Row(x, accession, orderRef: order, collected: x.Day(i)), linked: true);
            var report = await ImportOneAsync(x, resend, P1Row(x, resend, orderRef: order, collected: x.Day(i), birth: WrongBirth), linked: false);
            Assert.Empty(await SameSpecimenAsync(x.S.Clerk, report, x.P1));
            var body = await LinkBodyAsync(x, x.P1, "生年月日は検査会社の誤記", [], labOrderId: order);
            var undo = UnlinkAsync(x.Nurse, a, 1, x.P1, UnlinkReason);
            var link = PostLinkAsync(x.S.Clerk, report, body);
            await Task.WhenAll(undo, link);
            AssertSuccess(await undo);
            Assert.Equal(0, await LiveLinksAsync(x.S.Tenant, a));
            var response = await link;
            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                Assert.Equal(ProblemOf(UnlinksChanged), await ProblemTypeAsync(response));
                Assert.Equal(0, await LinkCountAsync(report));
            }
            else
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                Assert.Equal(1, await LiveLinksAsync(x.S.Tenant, report));
            }
        }
    }
}
