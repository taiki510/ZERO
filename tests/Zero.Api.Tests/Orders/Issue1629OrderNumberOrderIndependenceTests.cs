using System.Globalization;
using System.Net;
using System.Text;
using N = Zero.Api.Tests.Orders.Issue1629OrderNumbers;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1629（リスクA）の受入試験：依頼番号の主な防御が、操作の順番を乱数（種を固定）で入れ替えても成り立つこと（SC-16 のうち番号の部分。採取・取り違え・手の結び付けの操作は分け方の2つ目で足す。
/// docs/process/design-and-verification.md の 3.5）。実装より先に qa が書いた。
/// 下書き・確定（二度押しを含む）・破棄・取消・番号や UUID での取り込み・別の患者の番号の取り込み・結び付けの取消を、どれも3回ずつ、順番だけを乱数で決めて流す。操作ごとに確かめること：
///  J1 番号の本体が1から欠けずに続き、連番が最大と同じで、番号があるのは確定した版のある指示だけ（取消を含む）。
///  J2 一度付いた番号は変わらない。
///  J3 自動の結び付けの患者＝指示の患者で、番号で返った結果の指示＝その番号の指示。
///  J4 取消した指示に生きている結び付けがない。
/// 要る前提（下書き・結び付いた結果など）がなければその場で作るので、どの操作も飛ばされない。落ちたら種と操作の列を出す。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "1629")]
public sealed class Issue1629OrderNumberOrderIndependenceTests : Issue533LabResultTestBase
{
    private enum Op { Draft, Finalize, FinalizeTwice, Discard, Cancel, ImportByNumber, ImportByUuid, ImportOfCancelled, ImportOtherPatientsNumber, Unlink }

    private const int Repeats = 3;

    private sealed record Person1(string Id, string Encounter, string Number, int Index);

    private sealed record Order(string Id, string Version, Person1 Owner);

    [Theory]
    [Trait("Req", "REQ-411-2")]
    [Trait("Req", "REQ-602-1")]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-001")]
    [Trait("Hazard", "HZ-520")]
    [InlineData(1629)]
    [InlineData(16291)]
    [InlineData(162911)]
    public async Task SC16_numbers_stay_contiguous_and_unchanged_and_results_by_number_stay_with_the_patient_of_the_order_in_any_order(int seed)
    {
        var c = await LrSetupAsync();
        var random = new Random(seed);
        var log = new StringBuilder().AppendLine(CultureInfo.InvariantCulture, $"種 {seed}");
        var ops = Enumerable.Repeat(Enum.GetValues<Op>(), Repeats).SelectMany(o => o).ToArray();
        random.Shuffle(ops);
        var people = new[] { new Person1(c.P1, c.E1, c.N1, 1), new Person1(c.P2, c.E2, c.N2, 2) };
        var drafts = new List<(string Id, int Revision, Person1 Owner)>();
        var live = new List<Order> { new(c.O1, c.V1, people[0]), new(c.O2, c.V2, people[1]) };
        var cancelled = new List<Order>();
        var linked = new List<(string Report, Order Order)>();
        var numbers = new Dictionary<string, string>();
        var done = new Dictionary<Op, int>();
        var serial = 0;
        T Take<T>(List<T> from)
        {
            var i = random.Next(from.Count);
            var item = from[i];
            from.RemoveAt(i);
            return item;
        }

        async Task DraftAsync()
        {
            var owner = people[random.Next(2)];
            var (id, revision) = await CreateLabOkAsync(c.S.Physician, owner.Encounter, owner.Id);
            revision = await SaveLabOkAsync(c.S.Physician, id, LabSaveBody(owner.Id, owner.Encounter, revision, "next_visit", "outside", null, LabItem(c.M, 1, Hba1c)));
            drafts.Add((id, revision, owner));
        }

        async Task FinalizeAsync(int times)
        {
            if (drafts.Count == 0) await DraftAsync();
            var (id, revision, owner) = Take(drafts);
            var request = Guid.NewGuid();
            var sent = await Task.WhenAll(Enumerable.Range(0, times).Select(_ => FinalizeLabAsync(c.S.Physician, id, owner.Id, owner.Encounter, revision, request)));
            Assert.All(sent, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
            live.Add(new Order(id, (string)(await JsonOf(sent[0]))!["versionId"]!, owner));
        }

        async Task<(string Report, string? Reason)> ImportAsyncOf(string orderRef, string patientNumber, int person)
        {
            var accession = $"RN{serial++:D3}";
            var result = await ImportOkAsync(c.S.Clerk, File([R(accession, orderRef, patientNumber, c.Today, person: person)], batch: $"B-RN{serial:D3}"));
            var reason = await ReasonOfAsync(c, accession);
            Assert.Equal(reason is null ? 1 : 0, (int)result["linkedCount"]!);
            return (await ReportIdAsync(c, accession), reason);
        }

        async Task CancelAsync()
        {
            var free = live.Where(o => linked.All(l => l.Order.Id != o.Id)).ToList();
            if (free.Count == 0)
            {
                await FinalizeAsync(1);
                free = [live[^1]];
            }

            var order = free[random.Next(free.Count)];
            Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(c.S.Physician, order.Id, order.Owner.Id, order.Owner.Encounter, order.Version)).StatusCode);
            live.Remove(order);
            cancelled.Add(order);
        }

        // 同じ患者に取り消した結び付けがなければ結び付き、あれば（同じ採取日なので）止まる。どちらでも、別の指示・別の患者には結び付かない（J3）
        async Task ImportOwnAsync(bool byNumber)
        {
            if (live.Count == 0) await FinalizeAsync(1);
            var order = live[random.Next(live.Count)];
            var orderRef = byNumber ? await N.TextOfAsync(Root.Database, order.Id) : order.Id;
            var (report, reason) = await ImportAsyncOf(orderRef, order.Owner.Number, order.Owner.Index);
            Assert.True(reason is null or "previously-unlinked", $"理由が {reason}");
            if (reason is null) linked.Add((report, order));
        }

        try
        {
            // 結び付けの取消の前に、番号で必ず1件結び付くことを先に通しておく（以後の取り込みが全部止まる順番でも、空振りにしない）
            await ImportOwnAsync(byNumber: true);
            Assert.Single(linked);
            foreach (var op in ops)
            {
                log.AppendLine(op.ToString());
                switch (op)
                {
                    case Op.Draft:
                        await DraftAsync();
                        break;
                    case Op.Finalize:
                        await FinalizeAsync(1);
                        break;
                    case Op.FinalizeTwice:
                        await FinalizeAsync(2);
                        break;
                    case Op.Discard:
                        if (drafts.Count == 0) await DraftAsync();
                        var (id, revision, owner) = Take(drafts);
                        Assert.Equal(HttpStatusCode.OK, (await DiscardLabAsync(c.S.Physician, id, owner.Id, owner.Encounter, revision)).StatusCode);
                        break;
                    case Op.Cancel:
                        await CancelAsync();
                        break;
                    case Op.ImportByNumber:
                        await ImportOwnAsync(byNumber: true);
                        break;
                    case Op.ImportByUuid:
                        await ImportOwnAsync(byNumber: false);
                        break;
                    case Op.ImportOfCancelled:
                        if (cancelled.Count == 0) await CancelAsync();
                        var gone = cancelled[random.Next(cancelled.Count)];
                        Assert.Equal("order-cancelled", (await ImportAsyncOf(await N.TextOfAsync(Root.Database, gone.Id), gone.Owner.Number, gone.Owner.Index)).Reason);
                        break;
                    case Op.ImportOtherPatientsNumber:
                        if (live.Count == 0) await FinalizeAsync(1);
                        var wrong = live[random.Next(live.Count)];
                        var other = people.Single(p => p != wrong.Owner);
                        Assert.Equal("patient-order-mismatch", (await ImportAsyncOf(await N.TextOfAsync(Root.Database, wrong.Id), other.Number, other.Index)).Reason);
                        break;
                    case Op.Unlink:
                        if (linked.Count == 0)
                        {
                            // 取り消した後の同じ検体は自動で結び付かないので、番号が手の結び付けでも同じ指示を指すことを使って結び付ける
                            if (live.Count == 0) await FinalizeAsync(1);
                            var order = live[random.Next(live.Count)];
                            var (report, reason) = await ImportAsyncOf(await N.TextOfAsync(Root.Database, order.Id), order.Owner.Number, order.Owner.Index);
                            if (reason is not null)
                                AssertSuccess(await LinkSeeingUnlinksAsync(c.S.Clerk, report, order.Owner.Id, await DemographicsVersionOfAsync(c.S.Clerk, order.Owner.Id), 1, order.Id, null, "検査会社に確かめた（試験）"));
                            linked.Add((report, order));
                        }

                        var (undone, of) = Take(linked);
                        AssertSuccess(await UnlinkAsync(c.S.Clerk, undone, 1, of.Owner.Id));
                        break;
                }

                done[op] = done.GetValueOrDefault(op) + 1;
                await CheckAsync(c, numbers, live.Count + cancelled.Count);
            }

            Assert.All(Enum.GetValues<Op>(), op => Assert.Equal(Repeats, done.GetValueOrDefault(op)));
        }
        catch (Exception e)
        {
            throw new InvalidOperationException(log.ToString(), e);
        }
    }

    private async Task CheckAsync(LrCtx c, Dictionary<string, string> numbers, int finalized)
    {
        var t = ("t", (object)c.S.Tenant.Id);
        await N.AssertContiguousAsync(Root.Database, c.S.Tenant.Id, finalized); // J1

        // J2：見たことのある指示の番号の行は、全部の列が同じ
        var rows = (string[])(await ScalarAdminAsync("SELECT array_agg(lab_order_id::text || ' ' || to_jsonb(n)::text) FROM orders.lab_order_number n WHERE tenant_id = @t", t))!;
        foreach (var row in rows)
        {
            if (numbers.TryGetValue(row[..36], out var seen)) Assert.Equal(seen, row);
            else numbers[row[..36]] = row;
        }

        // J3
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM orders.lab_result_link l
            JOIN orders.lab_report r ON r.tenant_id = l.tenant_id AND r.id = l.report_id
            LEFT JOIN orders.lab_order o ON o.tenant_id = l.tenant_id AND o.id = l.lab_order_id
            LEFT JOIN orders.lab_order_number n ON n.tenant_id = l.tenant_id AND n.lab_order_id = l.lab_order_id
            WHERE l.tenant_id = @t AND (o.patient_id IS DISTINCT FROM l.patient_id
              OR (r.order_ref_text LIKE 'K%' AND r.order_ref_text IS DISTINCT FROM 'K' || lpad(n.number::text, 7, '0')))
            """, t));

        // J4
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM orders.lab_result_link l JOIN orders.lab_order_cancellation x ON x.tenant_id = l.tenant_id AND x.lab_order_id = l.lab_order_id
            WHERE l.tenant_id = @t AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)
            """, t));
    }
}
