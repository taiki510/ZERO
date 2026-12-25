using System.Globalization;
using Zero.CareSupport.Core;

// 実験 E3（#559、docs/requirements/care.md の前提2の確かめ方）。
// 4週・8週・12週ごとに通う架空の100人（34・33・33人）に、製品の判定 ExtractionRules.Decide を1日ずつ当て、
// 通い続けている人を拾った人数と、来なくなった人を拾うまでの日数を数える。乱数は使わない（何度流しても同じ）。
// 次回の目安（C4。#561）：医師が、受診のたびに、その人の間隔の日を次回の目安として記録するとする。
var day0 = new DateOnly(2026, 1, 5);
int[] intervals = [28, 56, 84];
int[] people = [34, 33, 33];
var classes = new HashSet<string>(StringComparer.Ordinal) { "AMB" };
(string Name, int? C1, int? C2, int? C4)[] settings =
[
    ("C2=42日", null, 42, null), ("C2=90日", null, 90, null), ("C2=180日", null, 180, null),
    ("C1=14日", 14, null, null), ("C1=14日＋C2=42日", 14, 42, null), ("C1=14日＋C2=90日", 14, 90, null), ("C1=14日＋C2=180日", 14, 180, null),
    ("C4=14日", null, null, 14), ("C1=14日＋C4=14日", 14, null, 14), ("C1=14日＋C2=180日＋C4=14日", 14, 180, 14),
];

Console.WriteLine("## 通い続けている人のうち、次の受診より前（または当日の来院前）に拾った人数");
Console.WriteLine();
Console.WriteLine("| 予約 | 一覧を開く時 | 設定 | 4週（34人） | 8週（33人） | 12週（33人） | 計（100人） |");
Console.WriteLine("| --- | --- | --- | --- | --- | --- | --- |");
foreach (var booking in new[] { Booking.Booked, Booking.None })
{
    foreach (var beforeArrival in new[] { true, false })
    {
        foreach (var (name, c1, c2, c4) in settings)
        {
            var counts = new int[3];
            for (var g = 0; g < 3; g++)
            {
                for (var i = 0; i < people[g]; i++)
                {
                    // 予約のない人は、間隔の日の3日前〜7日後に来る（人ごとに決まったずれ）。予約のある人は予約の日に来る。
                    var next = intervals[g] + (booking == Booking.None ? (i * 7 % 11) - 3 : 0);
                    if (FirstPicked(intervals[g], booking, next, beforeArrival, c1, c2, c4, next) is not null)
                    {
                        counts[g]++;
                    }
                }
            }

            Console.WriteLine($"| {Label(booking)} | {(beforeArrival ? "来院の前" : "来院の後")} | {name} | {counts[0]} | {counts[1]} | {counts[2]} | {counts.Sum()} |");
        }
    }
}

Console.WriteLine();
Console.WriteLine("## 来なくなった人を拾うまでの日数（来るはずだった日から。負は、その日より前に拾った）");
Console.WriteLine();
Console.WriteLine("| 予約 | 設定 | 4週 | 8週 | 12週 |");
Console.WriteLine("| --- | --- | --- | --- | --- |");
foreach (var booking in new[] { Booking.Booked, Booking.Cancelled, Booking.None })
{
    foreach (var (name, c1, c2, c4) in settings)
    {
        var cells = intervals.Select(interval => FirstPicked(interval, booking, null, true, c1, c2, c4, 399) is { } day
            ? (day - interval).ToString("+0;-0;0", CultureInfo.InvariantCulture)
            : "拾わない");
        Console.WriteLine($"| {Label(booking)} | {name} | {string.Join(" | ", cells)} |");
    }
}

// 最後の受診（day0）の翌日から until 日目まで、毎日1回判定し、初めて拾った日（day0 からの日数）を返す。
int? FirstPicked(int interval, Booking booking, int? nextVisit, bool beforeArrival, int? c1, int? c2, int? c4, int until)
{
    var rules = new ExtractionSettings(c1, c2, null, null, classes) { NextVisitOverdueDays = c4 };
    for (var day = 1; day <= until; day++)
    {
        var encounters = new List<EncounterFact> { Visit("v0", 0) };
        var guides = new List<NextVisitGuideFact> { Guide("g0", 0, interval) };
        if (nextVisit is { } visit && (day > visit || (day == visit && !beforeArrival)))
        {
            encounters.Add(Visit("v1", visit));
            guides.Add(Guide("g1", visit, interval));
        }

        var appointments = new List<AppointmentFact>();
        if (booking != Booking.None)
        {
            // 取り消しは、予約の日の7日前にした。来なかった予約は、職員が状態を直さず「予約済み」のまま残るとする。
            var state = booking == Booking.Cancelled && day >= interval - 7 ? AppointmentState.Cancelled : AppointmentState.Booked;
            appointments.Add(new AppointmentFact(SourceRef.FromStored("a1"), "a1", state, day0.AddDays(interval), At(interval), null));
        }

        var decision = ExtractionRules.Decide(day0.AddDays(day), rules, new PatientFacts(true, false), appointments, encounters,
            c4 is null ? null : new NextVisitGuideFacts(guides, null), null, []);
        if (decision.Outcome == DecisionOutcome.Create)
        {
            return day;
        }
    }

    return null;
}

EncounterFact Visit(string id, int day) => new(SourceRef.FromStored(id), EncounterState.Finished, "AMB", day0.AddDays(day), At(day), []);

// 受診の日に記録した、間隔の日だけ後の目安。
NextVisitGuideFact Guide(string id, int day, int interval) =>
    new(SourceRef.FromStored(id), NextVisitGuideState.Set, day0.AddDays(day), day0.AddDays(day + interval));

DateTimeOffset At(int day) => new(day0.AddDays(day).ToDateTime(new TimeOnly(10, 0)), TimeSpan.FromHours(9));

static string Label(Booking booking) => booking switch
{
    Booking.Booked => "取ってある",
    Booking.Cancelled => "7日前に取り消し",
    _ => "取っていない",
};

internal enum Booking
{
    Booked,
    Cancelled,
    None,
}
