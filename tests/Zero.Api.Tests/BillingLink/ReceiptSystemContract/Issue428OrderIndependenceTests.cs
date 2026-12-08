namespace Zero.Api.Tests.BillingLink.ReceiptSystemContract;

/// <summary>
/// #428（BL-2）の、操作の順番を乱数（種を固定）で入れ替えても成り立つべきことの試験（docs/process/design-and-verification.md の 3.5）。
/// 守るもの：(1) 一覧は問い合わせた医療機関の受付だけを返す（HZ-108・REQ-703）、(2) 一覧は取り消した受付を返さず、生きている受付をすべて返す（5節の約束。欠けた一覧を Listed にしない）、
/// (3) 同じ鍵に生きている受付があれば送信は受理にならず、なければ受理になる（HZ-107）、(4) 相手の識別子で照会すると、その医療機関のその受付を指す。
/// 種は 428・4280・42800 の3つ。失敗したときは種と操作の並びを出す。実装前なので Status=Pending。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue428OrderIndependenceTests
{
    private static int _counter;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateOnly Day = new(2026, 12, 8);

    private enum Op { SendZero, CreateReceiptSide, Cancel, SendUnknownDepartment }

    private sealed record Live(Guid Tenant, string Patient, string Department, string Ref, TimeOnly Time, string Physician);

    [Theory]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-108")]
    [InlineData(428)]
    [InlineData(4280)]
    [InlineData(42800)]
    public async Task HZ108_HZ107_in_any_order_of_sends_receipt_side_visits_and_cancels_across_two_clinics_the_lists_stay_separate_and_exact(int seed)
    {
        var random = new Random(seed);
        var adapter = MockFactory.Create();
        var means = new MockTestMeans(adapter);
        var a = new Guid(Interlocked.Increment(ref _counter), 0x428, 0, [0, 0, 0, 0, 0, 0, 0, 5]);
        var b = new Guid(Interlocked.Increment(ref _counter), 0x428, 0, [0, 0, 0, 0, 0, 0, 0, 6]);
        means.Know(a, ["D0001", "D0002"], ["01", "03"]);
        means.Know(b, ["D0001", "D0002"], ["01", "03"]);
        var tenants = new[] { a, b };
        var patients = new[] { "OI0001", "OI0002", "OI0003" }; // 両方の医療機関で同じ患者番号を使う（番号は医療機関の中でだけ意味を持つ）
        var departments = new[] { "01", "03" };
        var live = new List<Live>();
        var trail = new List<string>();

        for (var step = 0; step < 40; step++)
        {
            var op = (Op)random.Next(4);
            var tenant = tenants[random.Next(2)];
            var patient = patients[random.Next(patients.Length)];
            var department = departments[random.Next(2)];
            var time = new TimeOnly(9 + random.Next(8), random.Next(60), 0);
            var physician = random.Next(2) == 0 ? "D0001" : "D0002";
            var keyTaken = live.Any(v => v.Tenant == tenant && v.Patient == patient && v.Department == department);
            trail.Add($"{step}:{op}:{(tenant == a ? "A" : "B")}:{patient}:{department}");
            var where = $"種 {seed}、操作 {string.Join(" ", trail)}";

            switch (op)
            {
                case Op.SendZero:
                {
                    var outcome = await M3Port.SubmitAsync(adapter, M3Port.MakeSubmission(tenant, patient, Day, department, time, physician, attemptNumber: step + 1), Ct);
                    if (keyTaken)
                    {
                        Assert.False(outcome.IsAccepted, $"同じ鍵に生きている受付があるのに受理された（{where}）：{outcome}");
                    }
                    else
                    {
                        Assert.True(outcome.IsAccepted, $"同じ鍵に生きている受付がないのに受理されなかった（{where}）：{outcome}");
                        live.Add(new Live(tenant, patient, department, outcome.VisitRef!, time, physician));
                    }

                    break;
                }

                case Op.CreateReceiptSide when !keyTaken:
                {
                    var visitRef = means.CreateReceiptSideVisit(tenant, new ReceiptSideVisit(patient, Day, department, time, physician, "シケン タロウ", new DateOnly(1960, 4, 1)));
                    live.Add(new Live(tenant, patient, department, visitRef, time, physician));
                    break;
                }

                case Op.Cancel when live.Any(v => v.Tenant == tenant):
                {
                    var mine = live.Where(v => v.Tenant == tenant).ToList();
                    var target = mine[random.Next(mine.Count)];
                    means.CancelReceiptSide(tenant, target.Ref);
                    live.Remove(target);
                    break;
                }

                case Op.SendUnknownDepartment:
                {
                    var outcome = await M3Port.SubmitAsync(adapter, M3Port.MakeSubmission(tenant, patient, Day, "99", time, physician, attemptNumber: step + 1), Ct);
                    Assert.False(outcome.IsAccepted, $"知らない診療科の送信が受理された（{where}）：{outcome}");
                    break;
                }
            }

            foreach (var t in tenants)
            {
                var list = await M3Port.ListAsync(adapter, t, Day, Ct);
                Assert.True(list.IsListed, $"一覧が Listed でない（{where}）");
                var expected = live.Where(v => v.Tenant == t).Select(v => (v.Ref, v.Patient, v.Department)).Order().ToList();
                var actual = list.Items.Select(i => (i.Ref, i.Patient, i.Department)).Order().ToList();
                Assert.True(expected.SequenceEqual(actual),
                    $"医療機関 {(t == a ? "A" : "B")} の一覧が、その医療機関の生きている受付と一致しない（{where}）。期待 {expected.Count} 件、実際 {actual.Count} 件");
            }
        }

        foreach (var v in live)
        {
            var found = await M3Port.FindAsync(adapter, M3Port.MakeQuery(v.Tenant, v.Patient, Day, v.Department, v.Time, v.Ref), Ct);
            Assert.True(found.IsFound, $"種 {seed}：生きている受付が識別子で見つからない：{found}");
            Assert.Equal(v.Ref, found.VisitRef);
            Assert.Equal(new FactsView(v.Physician, v.Department, v.Time), found.Facts);
        }
    }
}
