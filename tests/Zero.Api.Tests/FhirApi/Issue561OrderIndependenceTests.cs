using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 「次回の目安」による抽出（#561、リスクA）の主な防御が、操作の順番を乱数（種を固定）で入れ替えても成り立つことの受入試験（NB-13、docs/process/design-and-verification.md 3.5）。
/// 本体の業務の API で目安・受付・予約を動かし、標準の読みを通して抽出する。抽出のたびに次を確かめる。
///   O1 抽出が失敗しない（5.7 の3 のような患者がいても、全体が止まらない）。
///   O2 C4 の答え（詳細の目安、新しい作業の理由、件数）が、本体の「目安はあるが予約がない」の一覧と一致する。同じ日・同じ目安の日の2つの受付だけは、受付を比べない（5.1）。
///   O3 当たっている患者は「開いた作業がある」か「閉じた後も」のどちらか一方に必ずいる。後者なら、いまの組を拾って閉じた作業が、同じ登録にある（拾い漏れがない）。
///   O4 先の予定も「作業の後の受診」もない患者の作業は、「受診を確かめた」で閉じられない（422）。
///      除くもの（14節の1、#561 の申し送り コード R2・臨床安全 R9）：C4 の理由がない作業のうち、作業より前の日の受診が後から記録されたもの、
///      C1 の理由の予定が取り消されたもの、C2 の理由があって作業を作った日以後の受診があるもの（5.7 の23）。
/// どの患者にも、「取り直して、また来院しない」が2回続く列を必ず1度は入れる（5.7 の18・19・26）。
///
/// 時計：継続管理の「今日」（試験の時計）を DB の今日より前から始めて進める。本体の来院せず・受付は DB の今日までの日しか扱えないので、最後まで DB の今日を越えない。
/// 本体の一覧の「印」は DB の今日で決まるので使わず、行の目安の日と継続管理の今日から日数を数える。
/// 含めていないもの：「予約あり」で閉じる、連絡の誤記の印、拾い直しの日数（NB-9 が1つずつ確かめる）、読めない・対象外（NB-10 の16）。
/// 落ちたら種と操作の列（操作・患者の番号・日付・応答の番号。氏名などの値は出さない）を出す。実装前の受入テスト。架空のデータだけ。
/// </summary>
[Trait("Issue", "561")]
[Trait("Status", "Pending")]
public sealed class Issue561OrderIndependenceTests : Issue561ZeroTestBase
{
    private const int Patients = 3;
    private const int Steps = 45;
    private const int DaysBeforeToday = 175;

    private sealed class Visited(string id, DateOnly date, int seq, bool arrived)
    {
        public string Id { get; } = id;
        public DateOnly Date { get; } = date;
        public int Seq { get; } = seq;          // 記録した順
        public bool Arrived { get; } = arrived; // 予約からの来院
        public bool Cancelled { get; set; }
        public string Guide { get; set; } = "none"; // none・set・mixup・withdrawn
        public DateOnly Target { get; set; }
    }

    private sealed class Booking(string id, DateOnly date)
    {
        public string Id { get; } = id;
        public DateOnly Date { get; } = date;
        public string Status { get; set; } = "booked"; // booked・cancelled・noshow・visited
    }

    private sealed class Subject(Pat pat)
    {
        public Pat Pat { get; } = pat;
        public List<Visited> Encounters { get; } = [];
        public List<Booking> Bookings { get; } = [];
        public Dictionary<Guid, (DateOnly Day, int Seq)> Tasks { get; } = []; // 作業 → 作った日と順
    }

    private sealed class Run(Zc c, TestStaff clerk, TestStaff physician, TestStaff admin, int seed)
    {
        public Zc C { get; set; } = c;
        public TestStaff Clerk { get; } = clerk;
        public TestStaff Physician { get; } = physician;
        public TestStaff Admin { get; } = admin;
        public Random Random { get; } = new(seed);
        public StringBuilder Log { get; } = new StringBuilder().AppendLine(CultureInfo.InvariantCulture, $"種 {seed}");
        public List<Subject> People { get; } = [];
        public DateOnly Today { get; set; }
        public int Seq { get; set; }
        public int? C1 { get; set; }
        public int? C2 { get; set; }
        public int? C4 { get; set; }
        public int Hits { get; set; }        // C4 に当たった回数
        public int Suppressed { get; set; }  // 当たっていて「閉じた後も」に出た回数
        public int Refused { get; set; }     // 「受診を確かめた」を 422 で拒んだ回数

        public Subject Pick() => People[Random.Next(People.Count)];
    }

    /// <summary>日を進めるたびに職員が入り直すので、ログインの回数の制限（実時間の1分ごと。この試験の対象でない）を設定の範囲の上まで緩める。</summary>
    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.UseSetting("Zero:LoginProtection:PerSourcePermitLimit", "1000");
        builder.UseSetting("Zero:LoginProtection:PerLoginIdPermitLimit", "1000");
    }

    private DateOnly CareToday() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Clock.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo")).DateTime);

    private async Task<Browser> LoginAsync(TestStaff staff)
    {
        var browser = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await browser.LoginAsync(staff.User, Clock.GetUtcNow())).StatusCode);
        return browser;
    }

    /// <summary>継続管理の日を進め、職員はログインし直す。</summary>
    private async Task AdvanceAsync(Run r, int days)
    {
        Clock.Advance(TimeSpan.FromDays(days));
        r.Today = CareToday();
        Assert.True(r.Today < r.C.Today, "継続管理の今日が、本体の今日を越えた（試験の組み立ての誤り）");
        r.C = r.C with { S = r.C.S with { Clerk = await LoginAsync(r.Clerk), Physician = await LoginAsync(r.Physician) }, Admin = await LoginAsync(r.Admin) };
    }

    private async Task<Run> StartAsync(int seed)
    {
        Clock.Advance(DateTimeOffset.UtcNow.AddDays(-DaysBeforeToday) - Clock.GetUtcNow());
        var (s, today) = await NvAsync();
        var (clerkBrowser, clerk) = await RoleAsync(s, Role.Clerk, 51);
        var (physicianBrowser, physician) = await RoleAsync(s, Role.Physician, 52);
        var (adminBrowser, admin) = await RoleAsync(s, Role.Admin, 53);
        var r = new Run(new Zc(s with { Clerk = clerkBrowser, Physician = physicianBrowser }, today, adminBrowser), clerk, physician, admin, seed) { Today = CareToday() };
        for (var i = 1; i <= Patients; i++)
        {
            var person = new Subject(await PatAsync(r.C, i));
            r.People.Add(person);
            await VisitNowAsync(r, person, -50); // 取り消さない最初の受診
        }

        await SetConditionAsync(r, 4, N);
        await SetConditionAsync(r, 1, N);
        await SetConditionAsync(r, 2, 42); // 最初の抽出で、全員が最後の受診（50日前）で拾われる
        return r;
    }

    // ---------- 操作 ----------

    private async Task VisitNowAsync(Run r, Subject p, int offset)
    {
        var day = r.Today.AddDays(offset);
        if (p.Encounters.Any(e => e.Date == day)) return;
        var serverToday = await TodayAsync(r.C.S.Clerk);
        p.Encounters.Add(new Visited(await VisitAsync(r.C, p.Pat, day.DayNumber - serverToday.DayNumber), day, ++r.Seq, arrived: false));
    }

    private async Task ArriveNowAsync(Run r, Subject p)
    {
        if (p.Encounters.Any(e => e.Date == r.Today)) return;
        var serverToday = await TodayAsync(r.C.S.Clerk);
        var appointment = await SeedBookedAsync(r.C.S, p.Pat.Id, serverToday, "00:00");
        var encounter = await ArriveOkAsync(r.C.S, p.Pat.Id, appointment);
        await MoveVisitedAppointmentAsync(appointment, encounter, r.Today.DayNumber - serverToday.DayNumber);
        p.Encounters.Add(new Visited(encounter, r.Today, ++r.Seq, arrived: true));
        p.Bookings.Add(new Booking(appointment, r.Today) { Status = "visited" });
    }

    private async Task<Booking> BookAsync(Run r, Subject p, int daysAhead)
    {
        var day = r.Today.AddDays(daysAhead);
        while (p.Bookings.Any(b => b.Date == day)) day = day.AddDays(1);
        var booking = new Booking(await SeedBookedAsync(r.C.S, p.Pat.Id, day), day);
        p.Bookings.Add(booking);
        return booking;
    }

    private async Task NoShowAsync(Run r, Subject p, Booking booking)
    {
        await NoShowOkAsync(r.C.S, booking.Id, p.Pat.Id);
        booking.Status = "noshow";
    }

    /// <summary>使う条件の日数を変える（number は 1・2・4）。</summary>
    private async Task SetConditionAsync(Run r, int number, int? days)
    {
        await SetDaysAsync(r.C.Admin, number switch { 1 => OverdueDays, 2 => SinceLastVisitDays, _ => GuideDays }, days);
        if (number == 1) r.C1 = days;
        else if (number == 2) r.C2 = days;
        else r.C4 = days;
    }

    private async Task<string> CloseAsync(Run r, Subject p, bool cancel)
    {
        if (await OpenTaskAsync(r.C, p.Pat) is not { } task) return "（開いた作業なし）";
        var confirmable = (bool)(await TaskDetailAsync(r.C.S.Physician, task))["visitConfirmable"]!;
        var outcome = cancel ? "created_in_error" : confirmable ? "visit_confirmed" : "other";
        Assert.Equal(HttpStatusCode.OK, (await CloseRawAsync(r, p, task, outcome, cancel)).StatusCode);
        return outcome;
    }

    private async Task<HttpResponseMessage> CloseRawAsync(Run r, Subject p, Guid task, string outcome, bool cancel = false)
    {
        Clock.Advance(TimeSpan.FromSeconds(1));
        var body = new JsonObject
        {
            ["patientKey"] = CareKey(p.Pat.Number),
            ["expectedVersion"] = await CountAsync("SELECT version FROM care.task WHERE id = @i", ("i", task)),
            [cancel ? "reason" : "outcome"] = outcome,
            ["note"] = "確かめて閉じた（架空）",
        };
        return await r.C.S.Physician.PostAsync($"{Care}/tasks/{task}/{(cancel ? "cancel" : "close")}", body);
    }

    private async Task<Guid> EnrollmentAsync(Run r, Subject p) =>
        (Guid)(await ScalarAdminAsync("SELECT id FROM care.enrollment WHERE tenant_id = @t AND patient_key_value = @n AND status = 'active'", ("t", r.C.S.Tenant.Id), ("n", p.Pat.Number)))!;

    private async Task ReenrollAsync(Run r, Subject p)
    {
        var enrollment = await EnrollmentAsync(r, p);
        Clock.Advance(TimeSpan.FromSeconds(1));
        var response = await r.C.S.Physician.PostAsync($"{Care}/enrollments/{enrollment}/end", new JsonObject
        {
            ["patientKey"] = CareKey(p.Pat.Number),
            ["expectedVersion"] = await CountAsync("SELECT version FROM care.enrollment WHERE id = @i", ("i", enrollment)),
            ["reason"] = "transferred",
            ["note"] = "他院へ移った（架空）",
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Clock.Advance(TimeSpan.FromSeconds(1));
        await EnrollAsync(r.C.S.Physician, p.Pat);
    }

    private async Task<string> StepAsync(Run r, Subject p)
    {
        var random = r.Random;
        var s = r.C.S;
        var visits = p.Encounters.Where(e => !e.Cancelled).ToList();
        var encounter = visits[random.Next(visits.Count)];
        switch (random.Next(24))
        {
            case 0 or 1 or 2 or 3: // 記録・変更（目安の日は、過ぎた日にも先の日にもなる）
            {
                var latest = visits.MaxBy(e => e.Date)!;
                var e = random.Next(4) == 0 ? encounter : latest;
                e.Target = e.Date.AddDays(random.Next(1, 40));
                await SetDateGuideOkAsync(s.Physician, e.Id, p.Pat.Id, e.Target);
                e.Guide = "set";
                return $"目安 {D(e.Date)}→{D(e.Target)}";
            }

            case 4 or 5 when visits.LastOrDefault(e => e.Guide == "set") is { } e:
                e.Guide = random.Next(2) == 0 ? "mixup" : "withdrawn";
                await RemoveGuideOkAsync(s.Physician, e.Id, p.Pat.Id, e.Guide);
                return $"{e.Guide} {D(e.Date)}";
            case 6 when visits.Skip(1).LastOrDefault(e => !e.Arrived && e.Guide != "set") is { } e:
                await CancelEncounterOkAsync(s, e.Id, p.Pat.Id);
                e.Cancelled = true;
                return $"受付の取消 {D(e.Date)}";
            case 7 or 8:
                return $"予約 {D((await BookAsync(r, p, random.Next(1, 15))).Date)}";
            case 9 or 10 when p.Bookings.LastOrDefault(b => b.Status == "booked") is { } b:
                await CancelApptOkAsync(s, b.Id, p.Pat.Id);
                b.Status = "cancelled";
                return $"予約の取消 {D(b.Date)}";
            case 11 or 12 when p.Bookings.FirstOrDefault(b => b.Status == "booked" && b.Date <= r.Today) is { } b:
                await NoShowAsync(r, p, b);
                return $"来院せず {D(b.Date)}";
            case 13:
                await VisitNowAsync(r, p, 0);
                return "受診";
            case 14:
                await ArriveNowAsync(r, p);
                return "予約どおりの受診";
            case 15:
            {
                var offset = -random.Next(1, 9);
                await VisitNowAsync(r, p, offset);
                return $"後から記録した受診 {offset}";
            }

            case 16 or 22 or 23:
            {
                var number = new[] { 1, 2, 4 }[random.Next(3)];
                int?[] days = number == 2 ? [null, 20, 42] : [null, 7, N, 30];
                var chosen = days[random.Next(days.Length)];
                await SetConditionAsync(r, number, chosen);
                return $"C{number}={chosen?.ToString(CultureInfo.InvariantCulture) ?? "使わない"}";
            }

            case 17 or 18 or 19:
                return $"閉じる {await CloseAsync(r, p, cancel: random.Next(4) == 0)}";
            case 20:
                await ReenrollAsync(r, p);
                return "登録し直し";
            default:
                await AdvanceAsync(r, random.Next(2, 8));
                return $"日を進める {D(r.Today)}";
        }
    }

    /// <summary>取り直して、また来院しない、を2回続ける。1回目と2回目の後だけでなく、当日の抽出も確かめる（5.7 の18・19・26）。</summary>
    private async Task RebookAndNoShowTwiceAsync(Run r, Subject p)
    {
        for (var round = 1; round <= 2; round++)
        {
            foreach (var other in p.Bookings.Where(b => b.Status == "booked" && b.Date > r.Today).ToList())
            {
                await CancelApptOkAsync(r.C.S, other.Id, p.Pat.Id); // 先の予定を1つにする
                other.Status = "cancelled";
            }

            var booking = await BookAsync(r, p, 2);
            r.Log.AppendLine(CultureInfo.InvariantCulture, $"患者{p.Pat.Index} 取り直し{round} {D(booking.Date)}");
            await ExtractAndCheckAsync(r);
            await AdvanceAsync(r, booking.Date.DayNumber - r.Today.DayNumber);
            await ExtractAndCheckAsync(r);
            await AdvanceAsync(r, 1);
            await NoShowAsync(r, p, booking);
            r.Log.AppendLine(CultureInfo.InvariantCulture, $"患者{p.Pat.Index} 来院せず{round}");
            await ExtractAndCheckAsync(r);
        }
    }

    // ---------- 抽出のたびの確かめ ----------

    private async Task ExtractAndCheckAsync(Run r)
    {
        var run = await ExtractOkAsync(r.C.S.Clerk); // O1
        r.Log.AppendLine(CultureInfo.InvariantCulture, $"抽出 {D(r.Today)} C1={r.C1} C2={r.C2} C4={r.C4}");
        Assert.Equal(0, (int)run["unreadableCount"]!);
        var list = await UnbookedOkAsync(r.C.S.Clerk);
        var hits = 0;
        foreach (var p in r.People)
        {
            var row = UnbookedRow(list, p.Pat.Id);
            var hit = r.C4 is { } n && row is not null && r.Today.DayNumber - ParseD((string)row["targetDate"]!).DayNumber >= n;
            if (hit) hits++;
            await CheckAsync(r, p, row, hit);
        }

        r.Hits += hits;
        if (r.C4 is not null && r.C1 is null && r.C2 is null)
            Assert.Equal(hits, (int)run["createdCount"]! + (int)run["alreadyOpenCount"]! + (int)run["suppressedCount"]!); // O2
    }

    private async Task CheckAsync(Run r, Subject p, JsonNode? row, bool hit)
    {
        var who = $"患者{p.Pat.Index}";
        var enrollment = await EnrollmentAsync(r, p);
        var still = await ScalarAdminAsync("SELECT still_matching_closed_task_id FROM care.enrollment WHERE id = @i", ("i", enrollment)) as Guid?;
        var open = await OpenTaskAsync(r.C, p.Pat);
        // いまの組の候補（同じ日・同じ目安の日の2つのときだけ2つ）
        var candidates = row is null ? [] : p.Encounters.Where(e => !e.Cancelled && e.Guide == "set" && D(e.Date) == (string?)row["baseDate"] && D(e.Target) == (string?)row["targetDate"]).Select(e => e.Id).ToList();
        if (row is not null) Assert.Contains((string)row["encounterId"]!, candidates);

        // O3
        Assert.False(open is not null && still is not null, $"{who}：開いた作業と「閉じた後も」の両方にいる");
        if (hit) Assert.True(open is not null || still is not null, $"{who}：目安を過ぎているのに、開いた作業にも「閉じた後も」にもいない");
        if (hit && open is null)
        {
            r.Suppressed++;
            var settled = await CountAsync("""
                SELECT count(*) FROM care.task k JOIN care.task_trigger g ON g.task_id = k.id AND g.condition_kind = 'next_visit_unbooked'
                WHERE k.enrollment_id = @e AND k.status = 'done' AND g.reference_date = @d AND right(g.reference_ref, 36) IN
                      (SELECT id::text FROM orders.next_visit_guide WHERE encounter_id = ANY(@c))
                """, ("e", enrollment), ("d", ParseD((string)row!["targetDate"]!)), ("c", candidates.Select(Guid.Parse).ToArray()));
            Assert.True(settled > 0, $"{who}：いまの目安を拾って閉じた作業がないのに、作業を作らなかった");
        }

        if (open is not { } task) return;
        var reason = await GuideReasonAsync(task);
        if (!p.Tasks.ContainsKey(task))
        {
            // この抽出で作った作業：理由は、いま当たっている条件の全部（O2）
            p.Tasks[task] = (r.Today, r.Seq);
            Assert.True(hit == reason is not null, $"{who}：本体の一覧では{(hit ? "目安を過ぎている" : "過ぎていない")}が、作業の目安の理由が{(reason is null ? "ない" : "ある")}");
            if (reason is not null)
            {
                Assert.Equal(((string?)row!["targetDate"], r.C4), (D(reason.Target), reason.Threshold));
                Assert.Contains(await EncounterOfGuideAsync(reason.GuideId), candidates);
            }
        }

        // 前の登録の作業は、いまの登録の判定の対象でないので、目安と印は比べない
        if ((Guid)(await ScalarAdminAsync("SELECT enrollment_id FROM care.task WHERE id = @i", ("i", task)))! != enrollment) return;
        var detail = await TaskDetailAsync(r.C.S.Physician, task);
        CheckGuide(r, who, detail["nextVisitGuide"]!, row, hit);
        if (r.C1 is null && r.C2 is null && r.C4 is null) return; // 受診中断を判定しない抽出は、印に触らない（5.6）
        await CheckCannotConfirmAsync(r, p, task, reason is not null, (bool)detail["visitConfirmable"]!);
    }

    /// <summary>O2：詳細の目安が、本体の一覧の行と同じ。</summary>
    private static void CheckGuide(Run r, string who, JsonNode guide, JsonNode? row, bool hit)
    {
        Assert.Equal(r.C4 is not null, (bool)guide["readable"]!);
        if (r.C4 is null) return;
        Assert.True(row is not null == ((string?)guide["state"] == "unbooked"), $"{who}：本体の一覧は{(row is null ? "載せない" : "載せる")}が、詳細の目安は {(string?)guide["state"]}");
        if (row is null) return;
        Assert.Equal(
            ((string?)row["baseDate"], (string?)row["targetDate"], (string?)row["category"], (string?)row["latestVisitAfterGuide"], hit),
            ((string?)guide["baseDate"], (string?)guide["targetDate"], (string?)guide["category"], (string?)guide["latestVisitAfterBase"], (bool)guide["overdue"]!));
    }

    /// <summary>O4：先の予定も「作業の後の受診」もなければ、「受診を確かめた」で閉じられない。</summary>
    private async Task CheckCannotConfirmAsync(Run r, Subject p, Guid task, bool pickedByGuide, bool confirmable)
    {
        var (day, seq) = p.Tasks[task];
        var visits = p.Encounters.Where(e => !e.Cancelled && e.Date <= r.Today).ToList();
        var last = visits.Max(e => e.Date);
        if (p.Bookings.Any(b => b.Status == "booked" && b.Date > r.Today)) return;
        var visitedSince = visits.Any(e => e.Date >= day);
        var missedSince = p.Bookings.Any(b => b.Date > last && (b.Status == "noshow" || (b.Status == "booked" && b.Date < r.Today)));
        if (visitedSince && !missedSince) return;
        if (!pickedByGuide)
        {
            if (visits.Any(e => e.Date < day && e.Seq > seq)) return; // 作業より前の日の受診が、後から記録された
            var reasons = (string)(await ScalarAdminAsync("SELECT string_agg(condition_kind || '=' || coalesce(reference_ref, ''), ' ') FROM care.task_trigger WHERE task_id = @i", ("i", task)))!;
            if (reasons.Contains("since_last_visit", StringComparison.Ordinal) && visitedSince) return; // 5.7 の23
            if (p.Bookings.Any(b => b.Status == "cancelled" && reasons.Contains(b.Id, StringComparison.OrdinalIgnoreCase))) return; // 理由の予定が取り消された
        }

        Assert.False(confirmable, $"患者{p.Pat.Index}：先の予定も作業の後の受診もないのに、「受診を確かめた」を使える");
        var before = await CountAsync("SELECT version FROM care.task WHERE id = @i", ("i", task));
        await AssertProblemAsync(await CloseRawAsync(r, p, task, "visit_confirmed"), HttpStatusCode.UnprocessableEntity, "outcome-not-allowed");
        Assert.Equal((task, before), (await OpenTaskAsync(r.C, p.Pat), await CountAsync("SELECT version FROM care.task WHERE id = @i", ("i", task))));
        r.Refused++;
    }

    [Theory]
    [Trait("Req", "NB-13")]
    [Trait("Req", "REQ-813")]
    [Trait("Req", "REQ-809")]
    [Trait("Hazard", "HZ-202")]
    [Trait("Hazard", "HZ-203")]
    [Trait("Hazard", "HZ-219")]
    [InlineData(561)]
    [InlineData(5611)]
    [InlineData(56111)]
    public async Task NB13_after_every_extraction_in_any_order_the_answers_match_the_main_system_no_overdue_patient_is_lost_and_nobody_absent_can_be_closed_as_visited(int seed)
    {
        var r = await StartAsync(seed);
        // どの患者にも1度ずつ、決まった列を乱数で選んだ位置に入れる
        var forced = r.People.Select((p, i) => (Subject: p, At: (i * Steps / Patients) + r.Random.Next(Steps / Patients))).ToList();
        try
        {
            await ExtractAndCheckAsync(r);
            for (var step = 0; step < Steps; step++)
            {
                foreach (var (person, _) in forced.Where(f => f.At == step)) await RebookAndNoShowTwiceAsync(r, person);
                var p = r.Pick();
                r.Log.Append(CultureInfo.InvariantCulture, $"{step}: 患者{p.Pat.Index} ");
                r.Log.AppendLine(await StepAsync(r, p));
                if (r.Random.Next(3) > 0) await ExtractAndCheckAsync(r);
            }

            // 最後に、C4 だけにして件数も一覧と比べる。患者1 は必ず目安を過ぎた形にする（列の偏りで空振りしないように）
            foreach (var number in new[] { 1, 2 }) await SetConditionAsync(r, number, null);
            await SetConditionAsync(r, 4, N);
            await AdvanceAsync(r, 1);
            var first = r.People[0];
            foreach (var b in first.Bookings.Where(b => b.Status == "booked").ToList())
            {
                await CancelApptOkAsync(r.C.S, b.Id, first.Pat.Id);
                b.Status = "cancelled";
            }

            await VisitNowAsync(r, first, 0);
            var latest = first.Encounters[^1];
            (latest.Target, latest.Guide) = (r.Today.AddDays(1), "set");
            await SetDateGuideOkAsync(r.C.S.Physician, latest.Id, first.Pat.Id, latest.Target);
            await AdvanceAsync(r, 1 + N);
            r.Log.AppendLine("最後：C4=14 だけ。患者1 は予約なしで目安を過ぎた");
            await ExtractAndCheckAsync(r);
            Assert.True(r.Hits > 0 && r.Refused > 0, $"空振り：当たり {r.Hits}、閉じた後も {r.Suppressed}、422 {r.Refused}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new Xunit.Sdk.XunitException($"{r.Log}\n{ex}");
        }
    }
}
