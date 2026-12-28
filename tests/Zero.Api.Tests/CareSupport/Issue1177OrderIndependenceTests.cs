using System.Globalization;
using System.Net;
using System.Text;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 今日の予約がある患者を C2 で拾わない（#1177、リスクA）ことと、来なかった患者を漏らさないことが、操作の順番を乱数（種を固定）で入れ替えても成り立つことの受入試験
/// （docs/process/design-and-verification.md 3.5）。C2（20日）だけを使い、抽出のたびに、試験の中に書いた規則と比べる。
///   O1 当たる人数（作った＋開いている＋閉じた後も）と当たらない人数が、規則と同じ。
///   O2 当たる患者は「開いた作業」か「閉じた後も」のどちらか一方に必ずいる（拾い漏れがない）。
///   O3 当たらない患者に、新しい作業を作らない（今日の予約がある患者を含む）。
///   O4 新しい作業の理由は C2 の1行で、最後の受診の日と経過日数が合う。
///   O5 先の予約も、作業を作った日以後の受診もない患者の作業は、「受診を確かめた」で閉じられない（今日の予約があるだけでは閉じられない）。
/// どの患者にも「予約を取る → 当日の抽出 → 来ない → 翌日の抽出」を必ず1度入れる（空振りしないように）。
/// 落ちたら種と操作の列（操作・患者の番号・日付）を出す。土台と扱いの決め方は <see cref="Issue1177TodaysAppointmentTests"/>。架空のデータだけ。
/// </summary>
[Trait("Issue", "1177")]
[Trait("Req", "REQ-803")]
public sealed class Issue1177OrderIndependenceTests : Issue561Base
{
    private const int Days = 20;
    private const int Patients = 3;
    private const int Steps = 36;

    private sealed class Booking(string id, DateOnly date)
    {
        public string Id { get; } = id;
        public DateOnly Date { get; } = date;
        public string Status { get; set; } = "booked";
        public bool Counted => Status is not ("cancelled" or "entered-in-error");
    }

    private sealed class Person(int number, DateOnly firstVisit)
    {
        public int Number { get; } = number;
        public List<DateOnly> Visits { get; } = [firstVisit];
        public List<Booking> Bookings { get; } = [];
        public Dictionary<Guid, DateOnly> Tasks { get; } = []; // 作業 → 作った日
        public DateOnly LastVisit => Visits.Max();
        public bool Upcoming(DateOnly today) => Bookings.Any(b => b.Counted && b.Date > today);
        public bool ExpectedToday(DateOnly today) => Bookings.Any(b => b.Counted && b.Status != "noshow" && b.Date == today);
        public bool Lapsed(DateOnly today) => today.DayNumber - LastVisit.DayNumber >= Days;
        public bool Hit(DateOnly today) => Lapsed(today) && !Upcoming(today) && !ExpectedToday(today);
    }

    private sealed class Run(Ctx c, int seed)
    {
        public Ctx C { get; } = c;
        public Random Random { get; } = new(seed);
        public StringBuilder Log { get; } = new StringBuilder().AppendLine(CultureInfo.InvariantCulture, $"種 {seed}");
        public List<Person> People { get; } = [];
        public int Serial { get; set; }
        public int Held { get; set; }            // 今日の予約だけが理由で、当たらなかった回数
        public int PickedAfterAbsence { get; set; } // 決まった列の翌日に、当たって作業か欄にいた回数
        public HashSet<string> Done { get; } = []; // 1回以上成功した操作（乱数の列か、足りない分を補う決まった列。DoMissingAsync）
    }

    /// <summary>種ごとに1回以上成功していなければならない操作（当てはまる予約がなく何もしなかったものは数えない）。乱数の列で起きなかったものは DoMissingAsync が決まった列で補う。</summary>
    private static readonly string[] Required = ["受診", "閉じる", "作業の取り消し", "来院せず", "予約の取り消し", "誤登録"];

    private async Task PutAsync(Run r, Person p, Booking b) => await PutSourceAsync(r.C, Appt(b.Id, p.Number, b.Date, b.Status));

    private async Task<Booking> BookAsync(Run r, Person p, int daysAhead)
    {
        var booking = new Booking($"ap-{p.Number}-{++r.Serial}", Today().AddDays(daysAhead));
        p.Bookings.Add(booking);
        await PutAsync(r, p, booking);
        return booking;
    }

    private async Task<string> SetStatusAsync(Run r, Person p, Func<Booking, bool> which, string status, string? operation = null)
    {
        if (p.Bookings.LastOrDefault(which) is not { } booking) return "（当てはまる予約なし）";
        if (operation is not null) r.Done.Add(operation);
        booking.Status = status;
        await PutAsync(r, p, booking);
        return $"{D(booking.Date)} を {status}";
    }

    private async Task<string> StepAsync(Run r, Person p)
    {
        var today = Today();
        switch (r.Random.Next(16))
        {
            case 0 or 1:
                await BookAsync(r, p, 0);
                return "今日の予約";
            case 2 or 3:
                return $"予約 {D((await BookAsync(r, p, r.Random.Next(1, 5))).Date)}";
            case 4 or 5:
                return await SetStatusAsync(r, p, b => b.Date <= today && b.Status == "booked", "noshow", "来院せず");
            case 6:
                return await SetStatusAsync(r, p, b => b.Status == "booked", "cancelled", "予約の取り消し");
            case 7:
                return await SetStatusAsync(r, p, b => b.Counted, "entered-in-error", "誤登録");
            case 8:
                return await SetStatusAsync(r, p, b => b.Date == today && b.Status == "booked", r.Random.Next(2) == 0 ? "arrived" : "fulfilled"); // 受診の記録がまだない
            case 9:
                await VisitAsync(r, p);
                return "受診";
            case 10 or 11 when await OpenTaskOrNullAsync(r.C, p.Number, VisitKind) is { } task:
            {
                if (r.Random.Next(4) == 0)
                {
                    await CancelAsync(r, p, task);
                    return "作業の取り消し";
                }

                return $"閉じる {await CloseTaskAsync(r, p, task)}";
            }

            default:
                AdvanceDays(r.Random.Next(1, 6));
                return $"日を進める {D(Today())}";
        }
    }

    private async Task ExtractAndCheckAsync(Run r)
    {
        var today = Today();
        r.Log.AppendLine(CultureInfo.InvariantCulture, $"抽出 {D(today)}");
        var openBefore = new Dictionary<int, Guid?>();
        foreach (var p in r.People) openBefore[p.Number] = await OpenTaskOrNullAsync(r.C, p.Number, VisitKind);

        var run = await RunAsync(r.C);

        var hits = r.People.Count(p => p.Hit(today));
        Assert.Equal((hits, Patients - hits), ((int)run["createdCount"]! + (int)run["alreadyOpenCount"]! + (int)run["suppressedCount"]!, (int)run["notMatchingCount"]!)); // O1
        foreach (var p in r.People)
        {
            var who = $"患者{p.Number}";
            var hit = p.Hit(today);
            var open = await OpenTaskOrNullAsync(r.C, p.Number, VisitKind);
            var still = await StillMatchingVisitAsync(r.C, p.Number);
            if (!hit && p.Lapsed(today) && !p.Upcoming(today)) r.Held++;
            Assert.False(open is not null && still is not null, $"{who}：開いた作業と「閉じた後も」の両方にいる");
            if (hit) Assert.True(open is not null || still is not null, $"{who}：条件に当たるのに、開いた作業にも「閉じた後も」にもいない"); // O2
            if (!hit) Assert.True(open == openBefore[p.Number], $"{who}：条件に当たらないのに、作業を作った"); // O3
            if (open is not { } task) continue;
            if (p.Tasks.TryAdd(task, today))
            {
                var reason = Assert.Single(await VisitReasonsAsync(task)); // O4
                Assert.Equal(("since_last_visit", D(p.LastVisit), Days, today.DayNumber - p.LastVisit.DayNumber), (reason.Condition, reason.Date, reason.Threshold, reason.Elapsed));
            }

            if (!p.Upcoming(today) && !p.Visits.Any(v => v >= p.Tasks[task]))
            {
                Assert.False((bool)(await DetailAsync(r.C, task))["visitConfirmable"]!, $"{who}：先の予約も受診もないのに、「受診を確かめた」を使える"); // O5
                await AssertCannotConfirmVisitAsync(r.C, task, p.Number);
            }
        }
    }

    /// <summary>予約を取り、当日に抽出し、来ないまま翌日に抽出する。ほかの先の予約は先に取り消す。</summary>
    private async Task BookAndNotComeAsync(Run r, Person p)
    {
        if (!p.Lapsed(Today())) AdvanceDays(Days - (Today().DayNumber - p.LastVisit.DayNumber));
        foreach (var other in p.Bookings.Where(b => b.Status == "booked" && b.Date > Today()).ToList())
        {
            other.Status = "cancelled";
            await PutAsync(r, p, other);
        }

        var booking = await BookAsync(r, p, 2);
        r.Log.AppendLine(CultureInfo.InvariantCulture, $"患者{p.Number} 来ない予約 {D(booking.Date)}");
        await ExtractAndCheckAsync(r);
        GoTo(booking.Date);
        var held = r.Held;
        await ExtractAndCheckAsync(r);
        Assert.True(r.Held > held, $"患者{p.Number}：予約の当日の形になっていない（試験の組み立ての誤り）");
        if (r.Random.Next(2) == 0)
        {
            booking.Status = "noshow";
            await PutAsync(r, p, booking);
            await ExtractAndCheckAsync(r);
        }

        GoTo(booking.Date.AddDays(1));
        await ExtractAndCheckAsync(r);
        Assert.True(p.Hit(Today()), $"患者{p.Number}：翌日に当たる形になっていない（試験の組み立ての誤り）");
        r.PickedAfterAbsence++;
    }

    /// <summary>乱数の列で1回も起きなかった操作を、決まった列で起こす（照らしは緩めない）。起こせなければ、ここか最後の照らしで落ちる。</summary>
    private async Task DoMissingAsync(Run r)
    {
        var p = r.People[0];
        foreach (var operation in Required.Except(r.Done).ToList())
        {
            r.Log.AppendLine(CultureInfo.InvariantCulture, $"決まった列：{operation}");
            switch (operation)
            {
                case "受診":
                    await VisitAsync(r, p);
                    break;
                case "閉じる" or "作業の取り消し":
                    // 受診してから日数がたつと、新しい作業ができる（開いた作業があればそのまま）。
                    await VisitAsync(r, p);
                    foreach (var upcoming in p.Bookings.Where(b => b.Counted && b.Date > Today()).ToList())
                    {
                        upcoming.Status = "cancelled";
                        await PutAsync(r, p, upcoming);
                    }

                    AdvanceDays(Days);
                    await ExtractAndCheckAsync(r);
                    var task = await OpenVisitTaskAsync(r.C, p.Number);
                    if (operation == "閉じる") await CloseTaskAsync(r, p, task);
                    else await CancelAsync(r, p, task);
                    break;
                default:
                    var status = operation switch { "来院せず" => "noshow", "予約の取り消し" => "cancelled", _ => "entered-in-error" };
                    var booking = await BookAsync(r, p, 0);
                    await SetStatusAsync(r, p, b => b == booking, status, operation);
                    break;
            }

            await ExtractAndCheckAsync(r);
        }
    }

    private async Task VisitAsync(Run r, Person p)
    {
        var today = Today();
        await SetStatusAsync(r, p, b => b.Date == today && b.Counted, "fulfilled");
        await PutSourceAsync(r.C, VisitResource($"enc-{p.Number}-{++r.Serial}", p.Number, today));
        p.Visits.Add(today);
        r.Done.Add("受診");
    }

    private async Task CancelAsync(Run r, Person p, Guid task)
    {
        Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.OK, (await CancelTaskAsync(r.C, task, No(p.Number), r.C.NurseA)).StatusCode);
        r.Done.Add("作業の取り消し");
    }

    private async Task<string> CloseTaskAsync(Run r, Person p, Guid task)
    {
        var outcome = (bool)(await DetailAsync(r.C, task))["visitConfirmable"]! ? "visit_confirmed" : "other";
        await CloseOkAsync(r.C, task, p.Number, outcome);
        r.Done.Add("閉じる");
        return outcome;
    }

    [Theory]
    [InlineData(1177)]
    [InlineData(11771)]
    [InlineData(11772)]
    [Trait("Req", "REQ-804")]
    [Trait("Req", "REQ-809")]
    [Trait("Hazard", "HZ-202")]
    [Trait("Hazard", "HZ-218")]
    [Trait("Hazard", "HZ-219")]
    public async Task ORDER_in_any_order_an_expected_patient_gets_no_new_task_and_an_absent_patient_is_never_lost_nor_closed_as_visited(int seed)
    {
        var c = await SetUpCareAsync();
        await UseSinceLastVisitAsync(c, Days);
        var r = new Run(c, seed);
        for (var n = 1; n <= Patients; n++)
        {
            var person = new Person(n, Today().AddDays(-Days - n));
            await AddAsync(c, n, VisitResource($"enc-{n}-base", n, person.LastVisit));
            r.People.Add(person);
        }

        var forced = r.People.Select((p, i) => (Person: p, At: (i * Steps / Patients) + r.Random.Next(Steps / Patients))).ToList();
        try
        {
            await ExtractAndCheckAsync(r);
            for (var step = 0; step < Steps; step++)
            {
                foreach (var (person, _) in forced.Where(f => f.At == step)) await BookAndNotComeAsync(r, person);
                var p = r.People[r.Random.Next(Patients)];
                r.Log.Append(CultureInfo.InvariantCulture, $"{step}: 患者{p.Number} ");
                r.Log.AppendLine(await StepAsync(r, p));
                if (r.Random.Next(3) > 0) await ExtractAndCheckAsync(r);
            }

            await DoMissingAsync(r);
            Assert.Equal(Patients, r.PickedAfterAbsence);
            Assert.Empty(Required.Except(r.Done)); // どの操作も、乱数の列か、補った決まった列で実際に起きた
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new Xunit.Sdk.XunitException($"{r.Log}\n{ex}");
        }
    }
}
