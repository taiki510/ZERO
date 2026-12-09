using System.Net;

using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #432（BL-6）の受入試験：主な防御を、操作の順番を乱数で入れ替えても成り立つかで確かめる（design-and-verification.md 3.5）。
/// 守り：
/// D1 照合の分け方は、受付を送る・レセコンの側で取り消す・直す・レセコンにだけ受付ができる、の順に関わらず、今の状態だけで決まる（HZ-107）。
///    期待は試験の中の小さな模型で決める：生きて直っていない受付は一致、直された受付は食い違い、取り消された受付は一致でも「レセコンにだけ」でもない、
///    ZERO の受付に結び付かない受付は「レセコンにだけ」（持ち主が zero なので兆しの印つき）。
/// D2 照合は台帳・試行・結果・結び付けに何も書かず、相手に送信・取消を呼ばない。追記だけの表は照合のたびに1行（と行の分）だけ増える。
/// 乱数の種は 432・4320（D1）、4321・43210（D2）。落ちたら種と操作の列（種類と番号だけ）を出す。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue432OrderTests : Issue432Base
{
    private enum VisitState { Live, Fixed, Cancelled }

    private sealed record Sent(Ready431 R, VisitState State);

    [Theory]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    [InlineData(432)]
    [InlineData(4320)]
    public async Task D1_the_sorting_follows_the_current_state_whatever_the_order_of_operations(int seed)
    {
        var random = new Random(seed);
        var s = await SetUpReceptionAsync();
        var today = await DbTodayAsync();
        var sent = new List<Sent>();
        var onlyRefs = new List<string>();
        var trace = new List<string>();
        var person = 0;

        try
        {
            for (var step = 0; step < 14; step++)
            {
                var op = random.Next(5);
                if (op == 0 && person < 5)
                {
                    trace.Add($"send#{person + 1}");
                    sent.Add(new Sent(await SentAsync(s, ++person), VisitState.Live));
                }
                else if (op == 1 && sent.FindIndex(x => x.State == VisitState.Live) is var c and >= 0)
                {
                    trace.Add($"cancel#{c + 1}");
                    Means().CancelReceiptSide(s.Tenant.Id, await VisitRefOfAsync(sent[c].R));
                    sent[c] = sent[c] with { State = VisitState.Cancelled };
                }
                else if (op == 2 && sent.FindIndex(x => x.State == VisitState.Live) is var f and >= 0)
                {
                    trace.Add($"fix#{f + 1}");
                    Means().FixReceiptSide(s.Tenant.Id, sent[f].R.R.Number, today, "01", new TimeOnly(9, 30, 0), "D0002");
                    sent[f] = sent[f] with { State = VisitState.Fixed };
                }
                else if (op == 3)
                {
                    trace.Add("receipt-only");
                    onlyRefs.Add(ReceiptSide(s.Tenant.Id, NewNumber(), today, "ﾃｽﾄ", new DateOnly(1980, 1, 1), time: new TimeOnly(10, 0, 0).Add(TimeSpan.FromMinutes(onlyRefs.Count))));
                }
                else if (op == 4)
                {
                    trace.Add("run");
                    Check(await RunOkAsync(s.Clerk, today), sent, onlyRefs);
                }
            }

            trace.Add("run(last)");
            Check(await RunOkAsync(s.Clerk, today), sent, onlyRefs);
        }
        catch (Exception ex) when (ex is Xunit.Sdk.XunitException)
        {
            throw new Xunit.Sdk.XunitException($"種 {seed}、操作の列：{string.Join(" → ", trace)}\n{ex.Message}", ex);
        }
    }

    private static void Check(System.Text.Json.Nodes.JsonNode run, List<Sent> sent, List<string> onlyRefs)
    {
        Assert.Equal("completed", (string?)run["outcome"]);
        foreach (var (r, state) in sent.Select(x => (x.R, x.State)))
        {
            var item = ItemOfEncounter(run, r.EncounterId);
            Assert.NotNull(item);
            var kind = KindOf(item!);
            switch (state)
            {
                case VisitState.Live: Assert.Equal("match", kind); break;
                case VisitState.Fixed: Assert.Equal("mismatch", kind); break;
                default: Assert.Contains(kind, NotMatchOrReceiptOnly); break;
            }
        }

        foreach (var visit in onlyRefs)
        {
            var item = ItemOfVisit(run, visit);
            Assert.NotNull(item);
            Assert.Equal("receipt_only", KindOf(item!));
            Assert.True(Flag(item, "ownerSplitSign"));
        }

        Assert.Equal(sent.Count + onlyRefs.Count, ItemsOf(run).Count); // 余計な行も、落ちた行もない（取り消された受付が「レセコンにだけ」に二重に出ない）
    }

    [Theory]
    [Trait("Req", "REQ-504-3")]
    [Trait("Hazard", "HZ-107")]
    [InlineData(4321)]
    [InlineData(43210)]
    public async Task D2_a_run_writes_only_its_own_rows_and_calls_nothing_that_changes_the_receipt_system(int seed)
    {
        var random = new Random(seed);
        var s = await SetUpReceptionAsync();
        var today = await DbTodayAsync();
        var sent = new List<Ready431>();
        var trace = new List<string>();
        var runs = 0L;
        var items = 0L;

        try
        {
            for (var step = 0; step < 12; step++)
            {
                var op = random.Next(4);
                if (op == 0 && sent.Count < 4)
                {
                    trace.Add("send");
                    sent.Add(await SentAsync(s, sent.Count + 1));
                }
                else if (op == 1 && sent.Count > 0)
                {
                    var i = random.Next(sent.Count);
                    trace.Add($"cancel#{i + 1}");
                    try
                    {
                        Means().CancelReceiptSide(s.Tenant.Id, await VisitRefOfAsync(sent[i]));
                    }
                    catch (Exception)
                    {
                        trace.Add("(already)");
                    }
                }
                else if (op == 2)
                {
                    trace.Add("receipt-only");
                    ReceiptSide(s.Tenant.Id, NewNumber(), today, "ﾃｽﾄ", new DateOnly(1980, 1, 1), time: new TimeOnly(10, 0, 0).Add(TimeSpan.FromMinutes(step)));
                }
                else
                {
                    trace.Add("run");
                    var ledger = await LedgerAsync432(s.Tenant);
                    var received = Mock().ReceivedCount(s.Tenant.Id);
                    var submits = CallsOf("SubmitVisitAsync");
                    var cancels = CallsOf("CancelVisitAsync");
                    var runBefore = await RunsAsync(s.Tenant);
                    var itemBefore = await ItemRowsAsync(s.Tenant);

                    var run = await RunOkAsync(s.Clerk, today);

                    Assert.Equal(ledger, await LedgerAsync432(s.Tenant));
                    Assert.Equal(received, Mock().ReceivedCount(s.Tenant.Id));
                    Assert.Equal(submits, CallsOf("SubmitVisitAsync"));
                    Assert.Equal(cancels, CallsOf("CancelVisitAsync"));
                    Assert.Equal(runBefore + 1, await RunsAsync(s.Tenant));
                    Assert.Equal(itemBefore + ItemsOf(run).Count, await ItemRowsAsync(s.Tenant));
                    runs++;
                    items += ItemsOf(run).Count;
                }
            }
        }
        catch (Exception ex) when (ex is Xunit.Sdk.XunitException)
        {
            throw new Xunit.Sdk.XunitException($"種 {seed}、操作の列：{string.Join(" → ", trace)}\n{ex.Message}", ex);
        }

        Assert.Equal(runs, await RunsAsync(s.Tenant));
        Assert.Equal(items, await ItemRowsAsync(s.Tenant));
    }
}
