using System.Globalization;
using System.Net;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 検査漏れの抽出（#562）の受入試験：操作の順番を乱数（種を固定）で入れ替えても成り立つこと（LM-14。design-and-verification.md 3.5）。実装前の受入テスト。
/// 受診・指示・取消・結果の結び付けと取消・抽出・閉じる・作業の取消・台帳を終える・登録し直す・日を進める、を並べる。
/// 条件に当たる指示は、設計メモ 5.1・2.2 の文だけから、この試験の中で数え直す（実装の判定は使わない）。抽出が成功した直後に、いつも次が成り立つ：
///  (1) 有効な登録の患者の、条件に当たる指示はどれも、開いた作業の理由にあるか、理由の外として数えられているか、いま有効な登録の対応済みの作業の理由にある（漏れがどこにも出ない、が起きない）
///  (2) 開いた作業の「理由の外の漏れ」の数が、数え直した数とちょうど同じ
///  (3) 開いた作業がなく、当たる指示が全部片付いているときは「閉じた後も」に出て、その列は同じ登録の対応済みの検査漏れの作業を指す
///  (4) 「すべて済んだ」の印が真なら、理由の指示はどれも結果があるか終わっている
///  (5) 開いた作業は患者・種類ごとに1つ以下で、作業の理由は作った後に変わらない
/// 書き出しを戻せることは TenantExport/Issue562LabFollowUpExportTests.cs の LM-14 で確かめる。
/// 失敗の文には、種と操作の列（操作の種類と患者の番号）だけを出す。
/// </summary>
[Trait("Issue", "562")]
[Trait("Status", "Pending")]
public sealed class Issue562OrderIndependenceTests : Issue562Base
{
    private const int Threshold = 14;
    private const int Lookback = 400;

    private sealed class Order
    {
        public required string Id { get; init; }

        public required int Patient { get; init; }

        public required DateOnly Ordered { get; init; }

        /// <summary>null は「次回の受診時」。</summary>
        public required DateOnly? Occurrence { get; init; }

        public bool Active { get; set; } = true;

        public bool HasResult { get; set; }
    }

    private sealed class Visit
    {
        public required string Id { get; init; }

        public required int Patient { get; init; }

        public required DateOnly Day { get; init; }

        public bool Counted { get; set; } = true;
    }

    private readonly List<Order> _orders = [];
    private readonly List<Visit> _visits = [];
    private readonly Dictionary<Guid, string> _reasons = [];
    private readonly List<string> _steps = [];
    private int _seed;

    private string Because(string what) => $"{what}。種 {_seed}、操作の列：{string.Join(" ", _steps)}";

    /// <summary>設計メモ 2.2・5.1 のとおりに、いま条件に当たるかを数え直す。</summary>
    private bool Matches(Order o)
    {
        if (!o.Active || o.HasResult) return false;
        var today = Today();
        if ((o.Occurrence ?? o.Ordered) < today.AddDays(-Lookback)) return false;
        var basis = o.Occurrence ?? _visits.Where(v => v.Patient == o.Patient && v.Counted && v.Day > o.Ordered).Select(v => (DateOnly?)v.Day).Min();
        return basis is { } day && today.DayNumber - day.DayNumber >= Threshold;
    }

    private Order OrderOfRef(string reference) => _orders.Single(o => reference.EndsWith(o.Id, StringComparison.Ordinal));

    private async Task<string?> ActiveEnrollmentAsync(Ctx c, int n) =>
        (await QueryAsync("SELECT id::text FROM care.enrollment WHERE tenant_id=@t AND patient_key_value=@v AND status='active'", ("t", c.Tenant.Id), ("v", No(n)))).SingleOrDefault();

    private async Task CheckAfterExtractionAsync(Ctx c, int[] patients)
    {
        foreach (var n in patients)
        {
            if (await ActiveEnrollmentAsync(c, n) is not { } enrollment) continue;
            var matched = _orders.Where(o => o.Patient == n && Matches(o)).ToHashSet();
            var settled = (await QueryAsync("""
                SELECT r.reference_ref FROM care.task_trigger r JOIN care.task t ON t.tenant_id = r.tenant_id AND t.id = r.task_id
                WHERE t.enrollment_id = @e::uuid AND t.kind = 'missed_lab_follow_up' AND t.status = 'done' AND t.outcome <> 'lab_resolved'
                """, ("e", enrollment))).Select(OrderOfRef).ToHashSet();
            var still = await StillMatchingLabAsync(c, n);
            if (await OpenTaskOrNullAsync(c, n) is { } open)
            {
                var reasons = (await ReasonsAsync(open)).Select(r => OrderOfRef(r.Ref)).ToHashSet();
                var outside = matched.Where(o => !reasons.Contains(o) && !settled.Contains(o)).ToList();
                var marks = await MarksAsync(open);
                Assert.True(marks.Uncovered == outside.Count, Because($"患者{n}：理由の外の漏れが {marks.Uncovered} 件と数えられ、実際は {outside.Count} 件"));
                Assert.True(!marks.Resolved || reasons.All(o => o.HasResult || !o.Active), Because($"患者{n}：結果のない指示があるのに、すべて済んだと印が付いた"));
                Assert.True(marks.State == "matching" == reasons.Any(o => Matches(o) || (o.Occurrence ?? o.Ordered) < Today().AddDays(-Lookback)), Because($"患者{n}：印が {marks.State}"));
                Assert.True(still is null, Because($"患者{n}：開いた作業があるのに「閉じた後も」にも出ている"));
                continue;
            }

            Assert.True(matched.All(settled.Contains), Because($"患者{n}：条件に当たる指示が、開いた作業にも「閉じた後も」にも出ていない"));
            if (matched.Count == 0)
            {
                Assert.True(still is null, Because($"患者{n}：当たる指示がないのに「閉じた後も」に出ている"));
                continue;
            }

            Assert.True(still is not null, Because($"患者{n}：片付けた指示が当たり続けているのに「閉じた後も」に出ていない"));
            Assert.True(await Count("SELECT count(*) FROM care.task WHERE id=@i AND enrollment_id=@e::uuid AND kind='missed_lab_follow_up' AND status='done'", ("i", still), ("e", enrollment)) == 1,
                Because($"患者{n}：「閉じた後も」が、同じ登録の対応済みの検査漏れの作業でないものを指した"));
        }
    }

    private async Task CheckAlwaysAsync(Ctx c)
    {
        Assert.True(await Count("SELECT count(*) FROM (SELECT 1 FROM care.task WHERE tenant_id=@t AND status='open' GROUP BY patient_key_value, kind HAVING count(*) > 1) x", ("t", c.Tenant.Id)) == 0,
            Because("開いた作業が2つになった"));
        var rows = await QueryAsync("""
            SELECT task_id::text || '=' || string_agg(concat_ws('/', seq, condition_kind, reference_ref, reference_date, threshold_days, elapsed_days, as_of_date), ',' ORDER BY seq)
            FROM care.task_trigger WHERE tenant_id=@t GROUP BY task_id
            """, ("t", c.Tenant.Id));
        foreach (var row in rows)
        {
            var id = Guid.Parse(row[..36]);
            if (_reasons.TryGetValue(id, out var before)) Assert.True(before == row, Because("作業の理由が、作った後に変わった"));
            else _reasons[id] = row;
        }
    }

    [Theory]
    [InlineData(562_001)]
    [InlineData(562_002)]
    [InlineData(562_003)]
    [InlineData(562_004)]
    [Trait("Req", "LM-14")]
    [Trait("Hazard", "HZ-224")]
    [Trait("Hazard", "HZ-203")]
    public async Task LM14_after_every_extraction_each_overdue_order_is_in_the_open_task_or_counted_outside_it_or_settled_in_the_current_enrollment(int seed)
    {
        _seed = seed;
        var random = new Random(seed);
        var c = await SetUpCareAsync();
        await UseLabAsync(c, Threshold);
        int[] patients = [1, 2];
        foreach (var n in patients)
        {
            var visit = new Visit { Id = $"enc-{n}-0", Patient = n, Day = Today().AddDays(-30) };
            _visits.Add(visit);
            await AddAsync(c, n, VisitResource(visit.Id, n, visit.Day));
        }

        var (extractions, picked) = (0, 0);
        for (var step = 0; step < 60; step++)
        {
            Clock.Advance(TimeSpan.FromSeconds(1));
            var n = random.Next(1, 3);
            var open = await OpenTaskOrNullAsync(c, n);
            var mine = _orders.Where(o => o.Patient == n).ToList();
            switch (random.Next(14))
            {
                case 0 or 1: // 指示（受診つき。検査の日は、さかのぼった日・先の日・次回の受診時）
                {
                    var back = random.Next(0, 25);
                    var visit = new Visit { Id = $"enc-{n}-{step}", Patient = n, Day = Today().AddDays(-back) };
                    DateOnly? occurrence = random.Next(3) switch { 0 => visit.Day, 1 => visit.Day.AddDays(random.Next(1, 10)), _ => null };
                    var order = new Order { Id = $"so-{n}-{step}", Patient = n, Ordered = visit.Day, Occurrence = occurrence };
                    _visits.Add(visit);
                    _orders.Add(order);
                    await PutSourceAsync(c, VisitResource(visit.Id, n, visit.Day), OrderResource(order.Id, n, order.Ordered, occurrence, visit.Id));
                    _steps.Add($"order{n}(-{back.ToString(CultureInfo.InvariantCulture)},{(occurrence is null ? "next" : "date")})");
                    break;
                }

                case 2 when _visits.Where(v => v.Patient == n && v.Counted).ToList() is { Count: > 1 } counted: // 受付の取り消し
                {
                    // 指示を出した受診は取り消さない（指示の受診の日の数え方が変わる場面は LM-2 で確かめる）
                    var visit = counted[random.Next(counted.Count)];
                    if (_orders.Any(o => o.Patient == n && o.Ordered == visit.Day)) break;
                    visit.Counted = false;
                    await PutSourceAsync(c, VisitResource(visit.Id, n, visit.Day, "cancelled"));
                    _steps.Add($"cancelVisit{n}");
                    break;
                }

                case 3: // 別の用件の受診
                {
                    var visit = new Visit { Id = $"enc-{n}-{step}", Patient = n, Day = Today().AddDays(-random.Next(0, 16)) };
                    _visits.Add(visit);
                    await PutSourceAsync(c, VisitResource(visit.Id, n, visit.Day));
                    _steps.Add($"visit{n}");
                    break;
                }

                case 4 when mine.Count > 0: // 指示の取消
                {
                    var order = mine[random.Next(mine.Count)];
                    order.Active = false;
                    var visitId = _visits.First(v => v.Id.EndsWith(order.Id["so-".Length..], StringComparison.Ordinal)).Id;
                    await PutSourceAsync(c, OrderResource(order.Id, n, order.Ordered, order.Occurrence, visitId, "revoked"));
                    _steps.Add($"revoke{n}");
                    break;
                }

                case 5 or 6 when mine.Count > 0: // 結果の結び付けと、結び付けの取消
                {
                    var order = mine[random.Next(mine.Count)];
                    order.HasResult = !order.HasResult;
                    await PutSourceAsync(c, ReportResource($"dr-{order.Id}", n, order.HasResult ? order.Id : null, Today()));
                    _steps.Add($"{(order.HasResult ? "link" : "unlink")}{n}");
                    break;
                }

                case 7 when open is { } task: // 閉じる（済んだ印があれば「結果を確かめた」、なければ「その他」）
                {
                    var outcome = (await MarksAsync(task)).Resolved ? "lab_resolved" : "other";
                    await CloseOkAsync(c, task, n, outcome);
                    _steps.Add($"close{n}({outcome})");
                    break;
                }

                case 8 when open is { } task:
                    Assert.Equal(HttpStatusCode.OK, (await CancelTaskAsync(c, task, No(n), c.NurseA)).StatusCode);
                    _steps.Add($"cancelTask{n}");
                    break;
                case 9: // 台帳を終える・登録し直す（開いた作業は残ったままになりうる）
                    if (await ActiveEnrollmentAsync(c, n) is null)
                    {
                        await EnrollOkAsync(c, No(n));
                        _steps.Add($"enroll{n}");
                    }
                    else
                    {
                        await EndEnrollmentOkAsync(c, n);
                        _steps.Add($"end{n}");
                    }

                    break;
                case 10:
                    AdvanceDays(random.Next(1, 8));
                    _steps.Add("advance");
                    break;
                default:
                    _steps.Add("extract");
                    picked += (int)(await RunAsync(c))["labCreatedCount"]!;
                    extractions++;
                    await CheckAfterExtractionAsync(c, patients);
                    break;
            }

            await CheckAlwaysAsync(c);
        }

        Assert.True(extractions > 0 && picked > 0, Because("抽出で作業が1つもできなかった（空振り）"));
        await ReenrollWithAnOpenTaskAsync(c);
    }

    /// <summary>
    /// 並びの最後に必ず入れる場面（5.2。臨床安全の申し送り R1）：前の登録で片付けた指示があり、前の登録の開いた作業が残ったまま登録し直した患者。
    /// 乱数だけに任せると、この組み合わせが出ない種がある。
    /// </summary>
    private async Task ReenrollWithAnOpenTaskAsync(Ctx c)
    {
        const int n = 3;
        var (first, second) = (Today().AddDays(-40), Today().AddDays(-Threshold + 1));
        _orders.Add(new Order { Id = "so-3-a", Patient = n, Ordered = first, Occurrence = first });
        _orders.Add(new Order { Id = "so-3-b", Patient = n, Ordered = second, Occurrence = second });
        await AddAsync(c, n, OrderResource("so-3-a", n, first, first), OrderResource("so-3-b", n, second, second));
        await ExtractAndCheckAsync(c, n);
        await CloseOkAsync(c, await OpenLabTaskAsync(c, n), n);
        AdvanceDays(1);
        await ExtractAndCheckAsync(c, n);
        var kept = await OpenLabTaskAsync(c, n);
        await EndEnrollmentOkAsync(c, n);
        Clock.Advance(TimeSpan.FromSeconds(1));
        await EnrollOkAsync(c, No(n));
        _steps.Add("reenroll3");
        await ExtractAndCheckAsync(c, n);
        Assert.Equal(kept, await OpenLabTaskAsync(c, n));
        Assert.Equal(1, (await MarksAsync(kept)).Uncovered);
        await CloseOkAsync(c, kept, n);
        await ExtractAndCheckAsync(c, n);
        await AssertReasonOrdersAsync(await OpenLabTaskAsync(c, n), "so-3-a", "so-3-b");
    }

    private async Task ExtractAndCheckAsync(Ctx c, int n)
    {
        _steps.Add("extract");
        await RunAsync(c);
        await CheckAfterExtractionAsync(c, [1, 2, n]);
        await CheckAlwaysAsync(c);
    }
}
