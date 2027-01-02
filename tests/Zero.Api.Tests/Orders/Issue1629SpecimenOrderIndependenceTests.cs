using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1629（リスクA）の受入試験：採取・無効・取り違え・結び付けの主な防御が、操作の順番を乱数（種を固定）で入れ替えても成り立つこと（SC-16。設計メモ 11.1、design-and-verification.md 3.5）。実装より先に qa が書いた。
/// 2人の患者の指示に、確定・採取・無効・取り違え（生きている採取・無効にした採取・採り直した後の前の採取・採取の記録なし）・指示の取消・番号での取り込み・手の結び付け・結び付けの取消を、どれも3回ずつ、順番だけを乱数で決めて流す。
/// 操作ごとに確かめること：
///  C1 採取・無効・取り違えの患者は、指示の患者と同じ。採取した受付もその患者のもの。
///  C2 生きている採取は、指示 × 検体ごとに多くて1つ。前に見た行は変わらない。
///  C3 取り違えの記録より後に、その指示への自動の結び付けが増えない。
///  C4 取り違えの記録ができた時点で、その指示（番号が指すものを含む）の生きた結び付けが、同じ患者にない。
///  C5 取り違えの記録で無効になるのは、指した採取だけ。
/// 要る前提がなければその場で作るので、どの操作も飛ばされない。落ちたら種と操作の列を出す（値は出さない）。
/// </summary>
[Trait("Issue", "1629")]
[Trait("Status", "Pending")]
public sealed class Issue1629SpecimenOrderIndependenceTests : Issue1629SpecimenTestBase
{
    private enum Op { Finalize, Collect, CollectTwice, VoidUnusable, MixupLive, MixupVoided, MixupEarlier, MixupUnrecorded, CancelOrder, Import, LinkByHand, Unlink, CollectForOtherPatient }

    private const int Repeats = 3;

    /// <summary>1つの指示の、試験の側の控え（検体は血液だけを動かす）。Attempts は採取の順。</summary>
    private sealed class State(LabOrder order)
    {
        public LabOrder Order { get; } = order;
        public List<string> Attempts { get; } = [];
        public HashSet<string> Voided { get; } = [];
        public HashSet<string> MixedUp { get; } = [];
        public bool UnrecordedMixup { get; set; }
        public bool Cancelled { get; set; }
        public List<(string Report, int LinkNo)> Linked { get; } = [];
        public string? Live => Attempts.Count > 0 && !Voided.Contains(Attempts[^1]) ? Attempts[^1] : null;
        public bool HasMixup => UnrecordedMixup || MixedUp.Count > 0;
    }

    [Theory]
    [Trait("Req", "REQ-411-1")]
    [Trait("Req", "REQ-411-3")]
    [Trait("Hazard", "HZ-001")]
    [InlineData(16290)]
    [InlineData(162902)]
    [InlineData(162903)]
    public async Task SC16_collections_mixups_and_links_keep_the_patient_and_never_link_a_mixed_up_specimen_silently_in_any_order(int seed)
    {
        var x = await ScSetupAsync();
        var random = new Random(seed);
        var log = new StringBuilder().AppendLine(CultureInfo.InvariantCulture, $"種 {seed}");
        var ops = Enumerable.Repeat(Enum.GetValues<Op>(), Repeats).SelectMany(o => o).ToArray();
        random.Shuffle(ops);
        var states = new List<State> { new(x.O1), new(x.O2) };
        var seen = new Dictionary<string, string>();
        var done = new Dictionary<Op, int>();
        var (serial, mixups) = (0, 0);

        async Task<State> FinalizeAsync()
        {
            var (p, e) = random.Next(2) == 0 ? (x.P1, x.E1) : (x.P2, x.E2);
            var state = new State(await OrderAsync(x, p, e));
            states.Add(state);
            return state;
        }

        // 条件に合う指示を1つ選ぶ。なければ新しい指示を作り、make で条件に合わせる
        async Task<State> PickAsync(Func<State, bool> fits, Func<State, Task>? make = null)
        {
            var candidates = states.Where(fits).ToList();
            if (candidates.Count > 0) return candidates[random.Next(candidates.Count)];
            var state = await FinalizeAsync();
            if (make is not null) await make(state);
            Assert.True(fits(state), "試験の準備が条件に合っていない");
            return state;
        }

        async Task CollectAsyncOf(State s, int times = 1)
        {
            var body = CollectBody(s.Order, s.Order.E, Blood);
            var browser = random.Next(2) == 0 ? x.Nurse : x.Nurse2;
            var sent = await Task.WhenAll(Enumerable.Range(0, times).Select(_ => CollectAsync(browser, s.Order.Id, (JsonObject)body.DeepClone())));
            Assert.Equal((1, times - 1), (sent.Count(r => r.StatusCode == HttpStatusCode.Created), sent.Count(r => r.StatusCode == HttpStatusCode.OK)));
            s.Attempts.Add(LiveOf((await JsonOf(sent[0]))!, Blood)!);
        }

        async Task VoidAsyncOf(State s)
        {
            var live = s.Live!;
            await VoidOkAsync(x.Nurse, s.Order, live, random.Next(2) == 0 ? "unusable" : "record_error");
            s.Voided.Add(live);
        }

        async Task UnlinkAllAsync(State s)
        {
            foreach (var (report, linkNo) in s.Linked) AssertSuccess(await UnlinkAsync(x.Nurse, report, linkNo, s.Order.P));
            s.Linked.Clear();
        }

        // 結び付いた結果があれば、先に 409 で止まることを見てから、取り消して記録する
        async Task MixupAsyncOf(State s, string? collection)
        {
            var body = MixupBody(s.Order, Blood, collection, s.Attempts.LastOrDefault());
            if (s.Linked.Count > 0)
            {
                await AssertNothingWrittenAsync(x, () => MixupAsync(x.Nurse, s.Order.Id, (JsonObject)body.DeepClone()), HttpStatusCode.Conflict, "lab-order-has-results");
                await UnlinkAllAsync(s);
            }

            var live = s.Live;
            var after = await CreatedJsonAsync(await MixupAsync(x.Nurse, s.Order.Id, body));
            mixups++;
            if (collection is null) s.UnrecordedMixup = true;
            else
            {
                s.MixedUp.Add(collection);
                s.Voided.Add(collection);
            }

            Assert.Equal(live == collection ? null : live, LiveOf(after, Blood)); // C5
            Assert.Equal(0, await CountAsync($"SELECT count(*) FROM ({LiveResultsOfMixedUpOrders}) v WHERE v.order_id = @o", ("t", x.S.Tenant.Id), ("o", Guid.Parse(s.Order.Id)))); // C4
        }

        async Task<(string Report, string? Reason)> ImportOfAsync(State s)
        {
            var accession = $"RS{serial++:D3}";
            await ImportOkAsync(x.Clerk, Batch(ResultRow(x, accession, s.Order)));
            var reason = await ReasonOfAsync(x.C, accession);
            var report = await ReportIdAsync(x.C, accession);
            if (s.Cancelled) Assert.Equal("order-cancelled", reason);
            else if (s.HasMixup) Assert.Contains(reason, new[] { MixupReason, "previously-unlinked" }); // 先に当たる規則が前の取消のことがある。どちらでも結び付かない
            else Assert.True(reason is null or "previously-unlinked", $"理由が {reason}");
            if (reason is null) s.Linked.Add((report, 1));
            return (report, reason);
        }

        // 一覧に残った結果を、出た知らせ（前の取消・取り違え）を読んで、理由を書いて手で結び付ける。取り違えの後でも、知らせを読めば結び付けられる
        async Task LinkOfAsync(State s)
        {
            var (report, reason) = await ImportOfAsync(s);
            if (reason is null) return;
            var order = s.Cancelled ? null : s.Order.Id;
            var preview = await LinkPreviewAsync(x.Clerk, report, s.Order.P);
            var shown = ShownMixups(preview, order);
            Assert.Equal(s.MixedUp.Count + (s.UnrecordedMixup ? 1 : 0), shown.Length);
            var body = new JsonObject
            {
                ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = s.Order.P, ["expectedDemographicsVersionId"] = await DemographicsVersionOfAsync(x.Clerk, s.Order.P), ["expectedLinkNo"] = 1,
                ["labOrderId"] = order, ["reason"] = "検査会社に確かめた（試験）",
                ["sameSpecimenUnlinkIds"] = Texts(ArrayOf(preview, "sameSpecimenUnlinks").Select(u => (string)u["linkId"]!).ToArray()), ["specimenMixupIds"] = Texts(shown),
            };
            if (order is null) body["reviewerStaffId"] = x.S.PhysicianStaff.StaffId.ToString();
            AssertSuccess(await x.Clerk.PostAsync($"{Reports}/{report}/links", body));
            s.Linked.Add((report, 1));
        }

        try
        {
            foreach (var op in ops)
            {
                log.AppendLine(op.ToString());
                switch (op)
                {
                    case Op.Finalize:
                        await FinalizeAsync();
                        break;
                    case Op.Collect:
                        await CollectAsyncOf(await PickAsync(s => s is { Cancelled: false, Live: null }));
                        break;
                    case Op.CollectTwice:
                        await CollectAsyncOf(await PickAsync(s => s is { Cancelled: false, Live: null }), 2);
                        break;
                    case Op.VoidUnusable:
                        await VoidAsyncOf(await PickAsync(s => s.Live is not null, s => CollectAsyncOf(s)));
                        break;
                    case Op.MixupLive:
                        var live = await PickAsync(s => s.Live is not null, s => CollectAsyncOf(s));
                        await MixupAsyncOf(live, live.Live);
                        break;
                    case Op.MixupVoided:
                        bool LastVoided(State s) => s.Live is null && s.Attempts.Count > 0 && !s.MixedUp.Contains(s.Attempts[^1]);
                        var voided = await PickAsync(LastVoided, async s =>
                        {
                            await CollectAsyncOf(s);
                            await VoidAsyncOf(s);
                        });
                        await MixupAsyncOf(voided, voided.Attempts[^1]);
                        break;
                    case Op.MixupEarlier:
                        bool EarlierVoided(State s) => s.Live is not null && s.Attempts.SkipLast(1).Any(a => !s.MixedUp.Contains(a));
                        var earlier = await PickAsync(EarlierVoided, async s =>
                        {
                            await CollectAsyncOf(s);
                            await VoidAsyncOf(s);
                            await CollectAsyncOf(s);
                        });
                        await MixupAsyncOf(earlier, earlier.Attempts.SkipLast(1).First(a => !earlier.MixedUp.Contains(a)));
                        break;
                    case Op.MixupUnrecorded:
                        await MixupAsyncOf(await PickAsync(s => !s.UnrecordedMixup), null);
                        break;
                    case Op.CancelOrder:
                        var target = await PickAsync(s => s is { Cancelled: false, Linked.Count: 0 });
                        Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(x.Doctor, target.Order.Id, target.Order.P, target.Order.E, target.Order.Version)).StatusCode);
                        target.Cancelled = true;
                        break;
                    case Op.Import:
                        await ImportOfAsync(states[random.Next(states.Count)]);
                        break;
                    case Op.LinkByHand:
                        await LinkOfAsync(states[random.Next(states.Count)]);
                        break;
                    case Op.Unlink:
                        await UnlinkAllAsync(await PickAsync(s => s.Linked.Count > 0, LinkOfAsync));
                        break;
                    case Op.CollectForOtherPatient:
                        var mine = await PickAsync(s => s is { Cancelled: false, Live: null });
                        var (otherPatient, otherVisit) = mine.Order.P == x.P1 ? (x.P2, x.E2) : (x.P1, x.E1);
                        await AssertNothingWrittenAsync(x, () => CollectAsync(x.Nurse, mine.Order.Id, With(CollectBody(mine.Order, otherVisit, Blood), "patientId", otherPatient)),
                            HttpStatusCode.Conflict, "lab-order-context-mismatch", denied: true);
                        break;
                }

                done[op] = done.GetValueOrDefault(op) + 1;
                await CheckAsync(x, seen);
                foreach (var s in states.Where(s => !s.Cancelled)) Assert.Equal(s.Live, LiveOf(await ListedOrderAsync(x.Nurse, s.Order), Blood));
                Assert.Equal(mixups, (await ScRowsAsync(x)).Mixups);
            }

            Assert.All(Enum.GetValues<Op>(), op => Assert.Equal(Repeats, done.GetValueOrDefault(op)));
            Assert.Equal(4 * Repeats, mixups);
        }
        catch (Exception e)
        {
            throw new InvalidOperationException(log.ToString(), e);
        }
    }

    /// <summary>取り違えのある指示と、その指示（選んだ指示か、ファイルの番号が指す指示）の、同じ患者への生きた結び付け。</summary>
    private const string LiveResultsOfMixedUpOrders = """
        SELECT m.lab_order_id AS order_id, l.id, l.linked_at, m.reported_at, l.method
        FROM orders.lab_order_specimen_mixup m
        JOIN orders.lab_order_number n ON n.tenant_id = m.tenant_id AND n.lab_order_id = m.lab_order_id
        JOIN orders.lab_result_link l ON l.tenant_id = m.tenant_id AND l.patient_id = m.patient_id
        JOIN orders.lab_report r ON r.tenant_id = l.tenant_id AND r.id = l.report_id
        WHERE m.tenant_id = @t AND (l.lab_order_id = m.lab_order_id OR r.order_ref_text = 'K' || lpad(n.number::text, 7, '0'))
          AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)
        """;

    private async Task CheckAsync(ScCtx x, Dictionary<string, string> seen)
    {
        var t = ("t", (object)x.S.Tenant.Id);
        foreach (var table in new[] { "lab_specimen_collection", "lab_specimen_collection_void", "lab_order_specimen_mixup" })
        {
            Assert.Equal(0, await CountAsync($"SELECT count(*) FROM orders.{table} c JOIN orders.lab_order o ON o.tenant_id = c.tenant_id AND o.id = c.lab_order_id WHERE c.tenant_id = @t AND o.patient_id <> c.patient_id", t)); // C1
            // C2：前に見た行は、全部の列が同じ
            var key = table == "lab_specimen_collection_void" ? "collection_id" : "id";
            foreach (var row in (string[])(await ScalarAdminAsync($"SELECT coalesce(array_agg({key}::text || ' ' || to_jsonb(c)::text), ARRAY[]::text[]) FROM orders.{table} c WHERE tenant_id = @t", t))!)
            {
                var id = table + row[..36];
                if (seen.TryGetValue(id, out var before)) Assert.Equal(before, row);
                else seen[id] = row;
            }
        }

        Assert.Equal(0, await CountAsync("SELECT count(*) FROM orders.lab_specimen_collection c JOIN reception.encounter e ON e.tenant_id = c.tenant_id AND e.id = c.encounter_id WHERE c.tenant_id = @t AND e.patient_id <> c.patient_id", t)); // C1
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM (
              SELECT 1 FROM orders.lab_specimen_collection c
              WHERE c.tenant_id = @t AND NOT EXISTS (SELECT 1 FROM orders.lab_specimen_collection_void v WHERE v.tenant_id = c.tenant_id AND v.collection_id = c.id)
              GROUP BY c.lab_order_id, c.specimen HAVING count(*) > 1) d
            """, t)); // C2
        // C3：取り違えの記録がある指示に、記録より後の自動の結び付けがない（取り消したものも数える）
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM orders.lab_result_link l JOIN orders.lab_order_specimen_mixup m ON m.tenant_id = l.tenant_id AND m.lab_order_id = l.lab_order_id
            WHERE l.tenant_id = @t AND l.method = 'auto' AND l.linked_at > m.reported_at
            """, t));
    }
}
