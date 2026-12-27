using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 受診中断の抽出の C2（最終受診からの期間）で、今日の予約がありまだ来院していない患者を拾わない（#1177、リスクA）の受入試験。
/// 実装より先に、実装者とは独立に qa が書いた（チケットの受入条件、REQ-803、care-followup.md 6.3、next-visit-follow-up.md 5.4・5.6・5.7、報告 care-followup-through-report.md 2.3）。
/// 実装の PR で Status=Pending を外す。Pending のない試験は、今の作りでも通る守り（直しすぎで壊れないことの確かめ）。
///
/// 設計メモが決めていなくて、この試験で決めた扱い（理由は PR の本文）：
/// D1 「今日の予約」は、開始の日（日本時間）が今日の「数える予定」（care-followup.md 6.2）のうち、来院せず（noshow）でないもの。1つでもあれば C2 に当たらない。
///    来院・受付済み・受診済み（arrived・checked-in・fulfilled）で受診の記録がまだないものも含む。予定の時刻を過ぎても、その日のうちは拾わない。
/// D2 取り消し・誤登録・仮（proposed）・空き待ち（waitlist）は「今日の予約」に数えない。その日のうちに拾う（今と同じ）。
/// D3 開いた作業の C2 の理由は、今日の予約があるだけでは消えない。印は matching のまま、「受診を確かめた」では閉じられない（C1 の 5.7 の18 と同じ）。
///    いまの条件には当たらないので、抽出の件数は「当たらない」に数える。
/// D4 対応済みで閉じた作業の理由も同じで、予約の当日は 5.6 の表の3行目のとおり「閉じた後も」の欄に出る（作業は作らない）。来院しなければ翌日に作る。
///
/// 日付：最後の受診は 11/01、C2 は42日、今日は 12/16（45日たち、予約がなければ当たる）。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "1177")]
[Trait("Req", "REQ-803")]
public sealed class Issue1177TodaysAppointmentTests : Issue561Base
{
    private const int Days = 42;
    private const string LastVisitCondition = "since_last_visit";
    private static readonly DateOnly LastVisit = new(2026, 11, 1);

    private static VisitReason ReasonOn(DateOnly day, int n = 1) =>
        new(LastVisitCondition, "last_visit", $"ENC-enc-{n}-base", D(LastVisit), Days, day.DayNumber - LastVisit.DayNumber);

    private Task AddLapsedAsync(Ctx c, int n, params JsonObject[] more) => AddAsync(c, n, [VisitResource($"enc-{n}-base", n, LastVisit), .. more]);

    private static JsonObject ApptAt(string id, int n, DateOnly day, string time, string status)
    {
        var resource = Appt(id, n, day, status);
        resource["start"] = $"{D(day)}T{time}:00+09:00";
        resource["end"] = $"{D(day)}T{time}:59+09:00";
        return resource;
    }

    private static void AssertCounts(JsonNode run, int created, int alreadyOpen, int suppressed, int notMatching) =>
        Assert.Equal((created, alreadyOpen, suppressed, notMatching),
            ((int)run["createdCount"]!, (int)run["alreadyOpenCount"]!, (int)run["suppressedCount"]!, (int)run["notMatchingCount"]!));

    private async Task<Ctx> StartAsync(DateOnly? day = null)
    {
        var c = await SetUpCareAsync();
        GoTo(day ?? PickDay);
        await UseSinceLastVisitAsync(c, Days);
        return c;
    }

    // ======================= 受入条件1：今日の予約があり、まだ来院していない患者を拾わない =======================

    [Fact]
    [Trait("Hazard", "HZ-218")]
    public async Task AC1_a_patient_with_an_appointment_today_and_no_visit_yet_is_not_picked_by_C2_while_a_patient_without_one_is()
    {
        var c = await StartAsync();
        string[] statuses = ["booked", "pending", "arrived", "checked-in", "fulfilled"]; // D1：受診の記録がまだないもの
        for (var i = 0; i < statuses.Length; i++) await AddLapsedAsync(c, i + 1, Appt($"ap-{i + 1}", i + 1, PickDay, statuses[i]));
        await AddLapsedAsync(c, 9); // 対照：予約がない

        AssertCounts(await RunAsync(c), 1, 0, 0, 5);
        Assert.Equal([No(9)], await OpenNumbersAsync(c, VisitKind));

        AssertCounts(await RunAsync(c), 0, 1, 0, 5); // 同じ日に何度開いても同じ
        Assert.Equal([No(9)], await OpenNumbersAsync(c, VisitKind));
        for (var n = 1; n <= statuses.Length; n++) Assert.Null(await StillMatchingVisitAsync(c, n)); // 前に拾っていない患者は、欄にも出ない
    }

    /// <summary>遡る期間（400日）に受診がない患者も同じ（C2 の「すぐに拾う」の側）。来院しなければ翌日に「400日以内に受診なし」で拾う。</summary>
    [Fact]
    [Trait("Hazard", "HZ-202")]
    [Trait("Hazard", "HZ-218")]
    public async Task AC1_AC2_a_patient_with_no_visit_in_the_lookback_is_not_picked_on_the_day_of_the_appointment_but_on_the_next_day()
    {
        var c = await StartAsync();
        await AddAsync(c, 1, Appt("ap-1", 1, PickDay)); // 初めての受診の前に登録した
        await AssertNotPickedAsync(c, 1, null);

        GoTo(Dec(17));
        var reason = Assert.Single(await VisitReasonsAsync(await AssertPickedAsync(c, 1)));
        Assert.Equal((LastVisitCondition, "no_visit_in_lookback", (string?)null, 400), (reason.Condition, reason.Basis, reason.Ref, reason.Elapsed));
    }

    // ======================= 受入条件2：来院しなかった患者を、翌日から拾える =======================

    /// <summary>翌日の予約の状態が何であっても（予約済みのまま・来院せず・取り消し・誤登録・来院の印だけで受診がない）、受診がなければ拾う。</summary>
    [Fact]
    [Trait("Hazard", "HZ-202")]
    public async Task AC2_a_patient_who_did_not_come_is_picked_on_the_next_day_whatever_the_appointment_became()
    {
        var c = await StartAsync();
        string[] becomes = ["booked", "noshow", "cancelled", "entered-in-error", "arrived", "checked-in", "fulfilled", "pending"];
        for (var n = 1; n <= becomes.Length; n++) await AddLapsedAsync(c, n, Appt($"ap-{n}", n, PickDay));
        await AddLapsedAsync(c, 9, Appt("ap-9", 9, PickDay)); // 対照：来院した
        AssertCounts(await RunAsync(c), 0, 0, 0, 9);
        Assert.Empty(await OpenNumbersAsync(c, VisitKind));
        await PutSourceAsync(c, Appt("ap-9", 9, PickDay, "fulfilled"), EncounterResource("enc-9-v", Pt(9), "finished", PickDay, appointmentId: "ap-9"));

        GoTo(Dec(17));
        for (var n = 1; n <= becomes.Length; n++) await PutSourceAsync(c, Appt($"ap-{n}", n, PickDay, becomes[n - 1]));
        AssertCounts(await RunAsync(c), 8, 0, 0, 1);

        Assert.Equal(Enumerable.Range(1, 8).Select(No), await OpenNumbersAsync(c, VisitKind));
        for (var n = 1; n <= becomes.Length; n++) Assert.Equal([ReasonOn(Dec(17), n)], await VisitReasonsAsync(await OpenVisitTaskAsync(c, n))); // 日数は最後の受診から数えたまま
    }

    /// <summary>予約の当日に誰も一覧を開かなくても、後で開いた日に拾う（抽出は数日おきのことがある。REQ-803 の利用場面）。</summary>
    [Theory]
    [InlineData(17)]
    [InlineData(19)]
    [Trait("Hazard", "HZ-202")]
    public async Task AC2_a_patient_who_did_not_come_is_picked_even_if_nobody_opened_the_list_on_the_day(int day)
    {
        var c = await StartAsync();
        await AddLapsedAsync(c, 1, Appt("ap-1", 1, PickDay));
        GoTo(Dec(day));
        Assert.Equal([ReasonOn(Dec(day))], await VisitReasonsAsync(await AssertPickedAsync(c, 1)));
    }

    /// <summary>
    /// 「今日」は日本時間の日付で決まる。患者1 は 12/16 10:00 の予約（時刻を過ぎても、12/16 の終わりまでは拾わず、12/17 の0時から拾う。世界標準時では、どちらも 12/16）。
    /// 患者2 は 12/17 00:15 の予約（世界標準時では 12/16）で、どちらの時点でも拾わない。
    /// </summary>
    [Fact]
    [Trait("Hazard", "HZ-202")]
    [Trait("Hazard", "HZ-218")]
    public async Task AC1_AC2_today_ends_at_midnight_in_japan_time()
    {
        var c = await SetUpCareAsync();
        Clock.Advance(new DateTimeOffset(2026, 12, 16, 23, 57, 0, TimeSpan.FromHours(9)) - Clock.GetUtcNow());
        await UseSinceLastVisitAsync(c, Days);
        await AddLapsedAsync(c, 1, Appt("ap-1", 1, Dec(16)));
        await AddLapsedAsync(c, 2, ApptAt("ap-2", 2, Dec(17), "00:15", "booked"));
        AssertCounts(await RunAsync(c), 0, 0, 0, 2);
        Assert.Equal(Dec(16), Today());

        Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(Dec(17), Today());
        AssertCounts(await RunAsync(c), 1, 0, 0, 1);
        Assert.Equal([No(1)], await OpenNumbersAsync(c, VisitKind));

        GoTo(Dec(18));
        await RunAsync(c);
        Assert.Equal([No(1), No(2)], await OpenNumbersAsync(c, VisitKind)); // 患者2 も、来なければ翌日
    }

    // ======================= 受入条件3：来院せず・取り消し・誤登録は「今日の予約」に数えない =======================

    [Fact]
    [Trait("Hazard", "HZ-202")]
    public async Task AC3_a_no_show_cancelled_or_mistaken_appointment_today_does_not_hide_the_patient_on_that_day()
    {
        var c = await StartAsync();
        string[] statuses = ["noshow", "cancelled", "entered-in-error", "proposed", "waitlist"];
        for (var n = 1; n <= statuses.Length; n++) await AddLapsedAsync(c, n, Appt($"ap-{n}", n, PickDay, statuses[n - 1]));

        AssertCounts(await RunAsync(c), 5, 0, 0, 0);

        Assert.Equal(Enumerable.Range(1, 5).Select(No), await OpenNumbersAsync(c, VisitKind));
        for (var n = 1; n <= statuses.Length; n++) Assert.Equal([ReasonOn(PickDay, n)], await VisitReasonsAsync(await OpenVisitTaskAsync(c, n)));
    }

    /// <summary>朝は予約済みで拾わなかった患者も、その日のうちに来院せず・取り消し・誤登録になれば、その日の次の抽出で拾う。</summary>
    [Fact]
    [Trait("Hazard", "HZ-202")]
    public async Task AC3_a_patient_held_in_the_morning_is_picked_on_the_same_day_once_the_appointment_is_no_show_cancelled_or_mistaken()
    {
        var c = await StartAsync();
        string[] becomes = ["noshow", "cancelled", "entered-in-error", "booked"];
        for (var n = 1; n <= becomes.Length; n++) await AddLapsedAsync(c, n, Appt($"ap-{n}", n, PickDay));
        AssertCounts(await RunAsync(c), 0, 0, 0, 4);

        for (var n = 1; n <= becomes.Length; n++) await PutSourceAsync(c, Appt($"ap-{n}", n, PickDay, becomes[n - 1]));
        AssertCounts(await RunAsync(c), 3, 0, 0, 1);
        Assert.Equal([No(1), No(2), No(3)], await OpenNumbersAsync(c, VisitKind)); // 患者4（予約済みのまま）は拾わない
    }

    /// <summary>今日の予約が2つあるとき、来るはずの予約が1つでも残っていれば拾わない（最後の1つだけで決めない）。残らなければ拾う。</summary>
    [Fact]
    [Trait("Hazard", "HZ-202")]
    [Trait("Hazard", "HZ-218")]
    public async Task AC3_with_two_appointments_today_the_patient_is_held_only_while_one_of_them_is_still_expected()
    {
        var c = await StartAsync();
        (string Early, string Late)[] pairs = [("noshow", "booked"), ("booked", "noshow"), ("cancelled", "booked"), ("booked", "entered-in-error"), ("noshow", "cancelled"), ("noshow", "noshow")];
        for (var n = 1; n <= pairs.Length; n++)
        {
            await AddLapsedAsync(c, n, ApptAt($"ap-{n}-a", n, PickDay, "09:00", pairs[n - 1].Early), ApptAt($"ap-{n}-b", n, PickDay, "16:00", pairs[n - 1].Late));
        }

        AssertCounts(await RunAsync(c), 2, 0, 0, 4);
        Assert.Equal([No(5), No(6)], await OpenNumbersAsync(c, VisitKind));
    }

    // ======================= 受入条件4：開いている作業の印（D3） =======================

    /// <summary>12/16 に C2 で拾って連絡し、12/18 の予約を取ったところ。</summary>
    private async Task<Scene> PickedThenBookedAsync(string status = "booked")
    {
        var c = await StartAsync();
        await AddLapsedAsync(c, 1);
        var task = await AssertPickedAsync(c, 1);
        await PutSourceAsync(c, Appt("ap-1", 1, Dec(18), status));
        await RunAsync(c);
        await AssertMarksAsync(c, task, "no_longer_matching", true, true); // 先の予約がある（今のまま）
        return new Scene(c, task);
    }

    /// <summary>
    /// 取り直した予約の当日：来院するまでは、印は matching、「受診を確かめた」では閉じられない（患者はまだ来ていない）。件数は「当たらない」。
    /// その後、来院したら外れて閉じられる。その日のうちに来院せず・取り消しになるか、来ないまま翌日になれば、条件に当たり続ける。
    /// </summary>
    [Theory]
    [InlineData("visit")]
    [InlineData("noshow")]
    [InlineData("cancelled")]
    [InlineData("next-day")]
    [Trait("Req", "REQ-809")]
    [Trait("Hazard", "HZ-219")]
    public async Task AC4_on_the_day_of_the_new_appointment_the_open_task_keeps_its_mark_and_cannot_be_closed_as_visited_until_the_patient_comes(string then)
    {
        var (c, task) = await PickedThenBookedAsync();
        var reasons = await VisitReasonsAsync(task);

        GoTo(Dec(18));
        AssertCounts(await RunAsync(c), 0, 0, 0, 1);
        await AssertMarksAsync(c, task, "matching", false, false);
        await AssertCannotConfirmVisitAsync(c, task, 1);

        switch (then)
        {
            case "visit":
                await PutSourceAsync(c, Appt("ap-1", 1, Dec(18), "fulfilled"), EncounterResource("enc-1-v", Pt(1), "in-progress", Dec(18), appointmentId: "ap-1"));
                break;
            case "next-day":
                GoTo(Dec(19));
                break;
            default:
                await PutSourceAsync(c, Appt("ap-1", 1, Dec(18), then));
                break;
        }

        var came = then == "visit";
        AssertCounts(await RunAsync(c), 0, came ? 0 : 1, 0, came ? 1 : 0);
        Assert.Equal(task, await OpenVisitTaskAsync(c, 1)); // 作業は1つのまま
        Assert.Equal(1, await VisitTaskCountAsync(c, 1));
        Assert.Equal(reasons, await VisitReasonsAsync(task));
        await AssertMarksAsync(c, task, came ? "no_longer_matching" : "matching", came, came);
        if (!came) await AssertCannotConfirmVisitAsync(c, task, 1);
    }

    /// <summary>来院・受付済みの印だけで、受診の記録がまだないときも、受診を確かめたことにしない（未確定の予約も同じ）。</summary>
    [Theory]
    [InlineData("pending")]
    [InlineData("arrived")]
    [InlineData("checked-in")]
    [InlineData("fulfilled")]
    [Trait("Req", "REQ-809")]
    [Trait("Hazard", "HZ-219")]
    public async Task AC4_an_appointment_marked_as_arrived_without_a_visit_record_does_not_clear_the_open_task(string status)
    {
        var (c, task) = await PickedThenBookedAsync();
        GoTo(Dec(18));
        await PutSourceAsync(c, Appt("ap-1", 1, Dec(18), status));
        AssertCounts(await RunAsync(c), 0, 0, 0, 1);
        await AssertMarksAsync(c, task, "matching", false, false);
        await AssertCannotConfirmVisitAsync(c, task, 1);
    }

    // ======================= 閉じた作業の後（D4。REQ-804） =======================

    /// <summary>
    /// 予約を取って閉じた（または当日の朝に閉じた）後、予約の当日は作業を作らず「閉じた後も」に出す。来院しなければ、翌日か、来院せずになったその日に、新しい作業を作る。
    /// 取り消した作業の後は欄に出さず、同じ日に作る。
    /// </summary>
    [Theory]
    [InlineData("appointment_booked", false)]
    [InlineData("appointment_booked", true)]
    [InlineData("visit_confirmed", false)]
    [InlineData("visit_confirmed", true)]
    [InlineData("other-in-the-morning", false)]
    [InlineData("other-in-the-morning", true)]
    [InlineData("cancelled-task", false)]
    [InlineData("cancelled-task", true)]
    [Trait("Req", "REQ-804")]
    [Trait("Hazard", "HZ-202")]
    [Trait("Hazard", "HZ-203")]
    public async Task AC2_after_the_task_was_closed_the_patient_is_not_picked_on_the_day_and_is_picked_again_when_she_does_not_come(string closedBy, bool noShowOnTheDay)
    {
        var (c, task) = await PickedThenBookedAsync();
        if (closedBy == "cancelled-task")
        {
            Clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(HttpStatusCode.OK, (await CancelTaskAsync(c, task, No(1), c.NurseA)).StatusCode);
        }
        else if (closedBy != "other-in-the-morning")
        {
            await CloseOkAsync(c, task, 1, closedBy, closedBy == "appointment_booked" ? ApptRef("ap-1") : null);
        }

        GoTo(Dec(18));
        if (closedBy == "other-in-the-morning")
        {
            await RunAsync(c);
            await CloseOkAsync(c, task, 1);
        }

        await AssertNotPickedAsync(c, 1, closedBy == "cancelled-task" ? null : task);

        if (noShowOnTheDay) await PutSourceAsync(c, Appt("ap-1", 1, Dec(18), "noshow"));
        else GoTo(Dec(19));
        var second = await AssertPickedAsync(c, 1, task);
        Assert.Equal([ReasonOn(noShowOnTheDay ? Dec(18) : Dec(19))], await VisitReasonsAsync(second));
    }

    [Fact]
    [Trait("Req", "REQ-804")]
    [Trait("Hazard", "HZ-203")]
    public async Task AC2_after_the_task_was_closed_a_patient_who_came_on_the_day_leaves_the_closed_list_and_is_not_picked()
    {
        var (c, task) = await PickedThenBookedAsync();
        await CloseOkAsync(c, task, 1, "appointment_booked", ApptRef("ap-1"));
        GoTo(Dec(18));
        await AssertNotPickedAsync(c, 1, task);
        await PutSourceAsync(c, Appt("ap-1", 1, Dec(18), "fulfilled"), EncounterResource("enc-1-v", Pt(1), "finished", Dec(18), appointmentId: "ap-1"));
        await AssertNotPickedAsync(c, 1, null);
        GoTo(Dec(19));
        await AssertNotPickedAsync(c, 1, null);
    }

    /// <summary>
    /// 5.7 の35：C2 の理由がない作業（C1 か C4 で拾った）を、作業の後の受診で閉じた後、その受診からまた C2 の日数がたった日に予約がある。当日は作らない。
    /// C4 で拾った作業は「閉じた後も」の欄に出て、C1 で拾った作業は欄にも出ない（作業の後の受診で理由が消えている）。来なければ、どちらも翌日に作る。
    /// </summary>
    [Theory]
    [InlineData("C1")]
    [InlineData("C4")]
    [Trait("Req", "REQ-804")]
    [Trait("Hazard", "HZ-202")]
    [Trait("Hazard", "HZ-218")]
    public async Task S35_a_task_without_a_C2_reason_closed_after_a_visit_is_held_on_the_day_and_picked_on_the_next_day(string pickedBy)
    {
        Ctx c;
        Guid task;
        DateOnly visit;
        int days;
        if (pickedBy == "C4")
        {
            (c, task) = await PickedByGuideAsync();
            days = 60; // 作業を作った日（12/16。最後の受診から43日）には C2 に当たらない長さ
            await UseSinceLastVisitAsync(c, days);
            visit = Dec(18);
        }
        else
        {
            c = await SetUpCareAsync();
            GoTo(Dec(1)); // 11/01 の受診から30日（C2 の42日より前）。11/16 の予定に来なかった（C1 の14日）
            await UseC1Async(c);
            await UseSinceLastVisitAsync(c, Days);
            days = Days;
            await AddLapsedAsync(c, 1, Appt("ap-0", 1, new DateOnly(2026, 11, 16), "noshow"));
            task = await AssertPickedAsync(c, 1);
            visit = Dec(3);
        }

        Assert.DoesNotContain(LastVisitCondition, (await VisitReasonsAsync(task)).Select(r => r.Condition));
        var due = visit.AddDays(days);
        GoTo(visit);
        await PutSourceAsync(c, VisitResource("enc-1-after", 1, visit), Appt("ap-next", 1, due));
        await RunAsync(c);
        await CloseOkAsync(c, task, 1);

        GoTo(due);
        await AssertNotPickedAsync(c, 1, pickedBy == "C4" ? task : null);

        GoTo(due.AddDays(1));
        var second = await AssertPickedAsync(c, 1, task);
        Assert.Equal([LastVisitCondition], (await VisitReasonsAsync(second)).Select(r => r.Condition));
    }

    // ======================= 受入条件5：直すのは C2 だけ =======================

    /// <summary>C4（次回の目安）だけを使うときの、今日の予約の状態ごとの答えは今のまま（next-visit-follow-up.md 5.1 の3。来院・受診済みは数えない）。</summary>
    [Fact]
    [Trait("Req", "REQ-813")]
    [Trait("Hazard", "HZ-202")]
    public async Task AC5_the_guide_condition_alone_gives_the_same_answer_as_before_for_every_state_of_an_appointment_today()
    {
        var c = await SetUpCareAsync();
        GoTo(PickDay);
        await UseC4Async(c);
        (string Status, bool Picked)[] rows =
        [
            ("booked", false), ("pending", false), ("noshow", false), ("arrived", true), ("checked-in", true), ("fulfilled", true), ("cancelled", true), ("entered-in-error", true),
        ];
        for (var n = 1; n <= rows.Length; n++)
        {
            await AddWithGuideAsync(c, n);
            await PutSourceAsync(c, Appt($"ap-{n}", n, PickDay, rows[n - 1].Status));
        }

        AssertCounts(await RunAsync(c), 5, 0, 0, 3);
        Assert.Equal(rows.Select((r, i) => (r.Picked, Number: No(i + 1))).Where(x => x.Picked).Select(x => x.Number), await OpenNumbersAsync(c, VisitKind));
    }

    /// <summary>C4 で拾った作業の印は、予約の当日も今のまま（先の予約が今日の予約に変わると matching に戻る）。C2 を一緒に使っても同じ。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Req", "REQ-813")]
    [Trait("Req", "REQ-809")]
    [Trait("Hazard", "HZ-219")]
    public async Task AC5_the_mark_of_a_task_picked_by_the_guide_on_the_day_of_an_appointment_is_unchanged(bool withC2)
    {
        var (c, task) = await PickedByGuideAsync();
        await PutSourceAsync(c, Appt("ap-1", 1, Dec(18)));
        if (withC2) await UseSinceLastVisitAsync(c, Days);
        await RunAsync(c);
        await AssertMarksAsync(c, task, "no_longer_matching", true, true);
        GoTo(Dec(18));
        await RunAsync(c);
        await AssertMarksAsync(c, task, "matching", false, false);
        await AssertCannotConfirmVisitAsync(c, task, 1);
    }

    /// <summary>C2 と C4 の両方を使う：今日の予約が予約済みなら、どちらでも拾わない。来院の印だけなら、C4 だけが今のとおり拾う。来なければ翌日、C2 の理由で拾う。</summary>
    [Fact]
    [Trait("Req", "REQ-813")]
    [Trait("Hazard", "HZ-202")]
    [Trait("Hazard", "HZ-218")]
    public async Task AC5_with_both_conditions_an_appointment_today_holds_only_the_C2_reason()
    {
        var c = await StartAsync();
        await UseC4Async(c);
        foreach (var n in new[] { 1, 2, 3 }) await AddWithGuideAsync(c, n); // 最後の受診は 11/03（43日前）、目安の日は 12/01（15日前）
        await PutSourceAsync(c, Appt("ap-1", 1, PickDay), Appt("ap-2", 2, PickDay, "arrived"));

        AssertCounts(await RunAsync(c), 2, 0, 0, 1);
        Assert.Null(await OpenTaskOrNullAsync(c, 1, VisitKind));
        Assert.Equal([GuideCondition], (await VisitReasonsAsync(await OpenVisitTaskAsync(c, 2))).Select(r => r.Condition));
        Assert.Equal([GuideCondition, LastVisitCondition], (await VisitReasonsAsync(await OpenVisitTaskAsync(c, 3))).Select(r => r.Condition)); // 対照：予約がない

        GoTo(Dec(17));
        await RunAsync(c);
        Assert.Equal([LastVisitCondition], (await VisitReasonsAsync(await OpenVisitTaskAsync(c, 1))).Select(r => r.Condition)); // 来なかった予約は、C4 では「予約あり」（5.1 の3）
    }

    /// <summary>C1（予定の超過）は今のまま：前の予定に来なかった患者は、今日の予約が予約済み・来院せずなら日数が数え直しになり、取り消しなら前の予定で拾う。</summary>
    [Fact]
    [Trait("Hazard", "HZ-202")]
    public async Task AC5_the_overdue_condition_alone_gives_the_same_answer_as_before_for_an_appointment_today()
    {
        var c = await SetUpCareAsync();
        GoTo(PickDay);
        await UseC1Async(c);
        string[] statuses = ["booked", "noshow", "cancelled"];
        for (var n = 1; n <= statuses.Length; n++) await AddLapsedAsync(c, n, Appt($"ap-{n}-old", n, PickDay.AddDays(-20), "noshow"), Appt($"ap-{n}", n, PickDay, statuses[n - 1]));
        AssertCounts(await RunAsync(c), 1, 0, 0, 2);
        Assert.Equal([No(3)], await OpenNumbersAsync(c, VisitKind));
    }

    /// <summary>C1 と C2 を組で使う（標準の使い方）：前の予定に来ず、取り直した予約が今日の患者を、どちらでも拾わない。また来なければ、C1 の日数を待たずに翌日 C2 で拾う。</summary>
    [Fact]
    [Trait("Hazard", "HZ-202")]
    [Trait("Hazard", "HZ-218")]
    public async Task AC1_AC2_with_the_overdue_condition_in_use_the_patient_is_held_on_the_day_and_picked_by_C2_on_the_next_day()
    {
        var c = await StartAsync();
        await UseC1Async(c);
        await AddLapsedAsync(c, 1, Appt("ap-1-old", 1, PickDay.AddDays(-20), "noshow"), Appt("ap-1", 1, PickDay));
        await AssertNotPickedAsync(c, 1, null);
        GoTo(Dec(17));
        Assert.Equal([ReasonOn(Dec(17))], await VisitReasonsAsync(await AssertPickedAsync(c, 1)));
    }

    // ======================= 患者の識別・医療機関の分離 =======================

    /// <summary>氏名・生年月日が同じ別の患者の今日の予約、別の医療機関の同じ番号の患者の今日の予約は、この患者を隠さない。</summary>
    [Fact]
    [Trait("Hazard", "HZ-001")]
    [Trait("Hazard", "HZ-202")]
    public async Task SAFETY_an_appointment_today_of_a_namesake_or_of_the_same_number_in_another_clinic_does_not_hide_the_patient()
    {
        var a = await StartAsync();
        var b = await SetUpCareAsync(TenantCode2, "架空第二クリニック", "b");
        await UseSinceLastVisitAsync(b, Days);
        async Task AddNamesakeAsync(Ctx c, int n, params JsonObject[] more)
        {
            await PutSourceAsync(c, [PatientResource(Pt(n), No(n), "架空　同姓同名"), VisitResource($"enc-{n}-base", n, LastVisit), .. more]);
            await EnrollOkAsync(c, No(n));
        }

        await AddNamesakeAsync(a, 1, Appt("ap-1", 1, PickDay)); // 予約があるのは、第一の患者1 だけ
        await AddNamesakeAsync(a, 2);
        await AddNamesakeAsync(b, 1);

        AssertCounts(await RunAsync(a), 1, 0, 0, 1);
        AssertCounts(await RunAsync(b), 1, 0, 0, 0);
        Assert.Equal([No(2)], await OpenNumbersAsync(a, VisitKind));
        Assert.Equal([No(1)], await OpenNumbersAsync(b, VisitKind));
    }

    // ======================= 途中の失敗・二重の操作 =======================

    /// <summary>翌日の抽出が連携元の失敗で止まっても、何も書かず、読めた次の抽出で拾う。続けて2回押しても作業は1つ。</summary>
    [Fact]
    [Trait("Hazard", "HZ-202")]
    public async Task FAILURE_when_the_source_fails_on_the_next_day_nothing_is_written_and_the_patient_is_picked_once_it_recovers()
    {
        var c = await StartAsync();
        await AddLapsedAsync(c, 1, Appt("ap-1", 1, PickDay));
        await AssertNotPickedAsync(c, 1, null);

        GoTo(Dec(17));
        var before = await SnapshotAsync(c);
        async Task AvailableAsync(bool available) => Assert.True((await (await As(c.NurseA)).SendAsync(HttpMethod.Put, DevSourceAvailability,
            new JsonObject { ["available"] = available })).IsSuccessStatusCode);
        await AvailableAsync(false);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await ExtractAsync(c)).StatusCode);
        Assert.Equal(before, await SnapshotAsync(c));

        await AvailableAsync(true);
        AssertCounts(await RunAsync(c), 1, 0, 0, 0);
        AssertCounts(await RunAsync(c), 0, 1, 0, 0);
        Assert.Equal(1, await VisitTaskCountAsync(c, 1));
    }
}
