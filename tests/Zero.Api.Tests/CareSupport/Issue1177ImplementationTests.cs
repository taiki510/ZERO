using System.Text.Json.Nodes;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 今日の予約がある患者を C2 で拾わない（#1177）ことのうち、受入試験（<see cref="Issue1177TodaysAppointmentTests"/>）にない場面（実装者の試験）：
/// 印の文と条件の表示の文が事実と合うこと（care-followup.md 6.3・8.1、next-visit-follow-up.md 7.3）と、C2 以外の理由で拾った作業が、今日の予約があるだけで閉じられるようにならないこと（5.4・5.5）。
/// 架空のデータだけを使う。
/// </summary>
[Trait("Issue", "1177")]
[Trait("Req", "REQ-803")]
public sealed class Issue1177ImplementationTests : Issue561Base
{
    private const int Days = 42;
    private const string TodayText = "今日の予約があり、いまの条件には当たらない。その予約の受診は、まだ確かめられていない";

    private async Task<string?> MarkTextAsync(Ctx c, Guid task)
    {
        var text = (string?)(await DetailAsync(c, task))["matchStateText"];
        Assert.Equal(text, (string?)RowOf(await ListTasksAsync(c, c.NurseA), task)["matchStateText"]); // 一覧と詳細で同じ
        return text;
    }

    /// <summary>予約の当日は、今日の予約があると書く（「先の予約がない」と読んで、その日に来る患者へ電話しないように）。来院せずになれば、書かない。</summary>
    [Fact]
    [Trait("Req", "REQ-805")]
    [Trait("Hazard", "HZ-218")]
    [Trait("Hazard", "HZ-219")]
    public async Task The_mark_says_there_is_an_appointment_today_only_while_the_patient_is_still_expected()
    {
        var c = await SetUpCareAsync();
        GoTo(PickDay);
        await UseSinceLastVisitAsync(c, Days);
        await AddAsync(c, 1, VisitResource("enc-1-base", 1, new DateOnly(2026, 11, 1)));
        var task = await AssertPickedAsync(c, 1);
        await PutSourceAsync(c, Appt("ap-1", 1, Dec(18)));
        await RunAsync(c);
        Assert.StartsWith("条件に当たらなくなった（先の予約か、作業の後の受診がある）", await MarkTextAsync(c, task), StringComparison.Ordinal);

        GoTo(Dec(18));
        await RunAsync(c);
        Assert.Equal(TodayText, await MarkTextAsync(c, task));

        await PutSourceAsync(c, Appt("ap-1", 1, Dec(18), "arrived")); // 来院の印だけで、受診の記録がまだない
        await RunAsync(c);
        Assert.Equal(TodayText, await MarkTextAsync(c, task));

        await PutSourceAsync(c, Appt("ap-1", 1, Dec(18), "noshow"));
        await RunAsync(c);
        Assert.Null(await MarkTextAsync(c, task)); // また条件に当たる。拾った理由の行だけを出す
    }

    /// <summary>C1 だけを使うとき（5.7 の18）も、取り直した予約の当日は同じ文。当日に来院せずになれば、「先の予約がない」の文に戻る。</summary>
    [Fact]
    [Trait("Req", "REQ-805")]
    [Trait("Hazard", "HZ-219")]
    public async Task The_mark_of_a_task_picked_by_the_overdue_condition_also_says_there_is_an_appointment_today()
    {
        var (c, task) = await PickedByNoShowAsync();
        await PutSourceAsync(c, Appt("ap-1", 1, Dec(18)));
        GoTo(Dec(18));
        await RunAsync(c);
        await AssertMarksAsync(c, task, "matching", false, false);
        Assert.Equal(TodayText, await MarkTextAsync(c, task));

        await PutSourceAsync(c, Appt("ap-1", 1, Dec(18), "noshow"));
        await RunAsync(c);
        Assert.Equal("いまの条件には当たらないが、拾った理由が残っている。先の予約がなく、受診が戻ったことも確かめられていない", await MarkTextAsync(c, task));
    }

    /// <summary>
    /// 作業の後に受診し、その受診からまた C2 の日数がたった患者。前の日まで C2 に当たっていて閉じられなかった作業が、
    /// 今日の予約があるだけで「条件に当たらなくなった」になったり、「受診を確かめた」で閉じられたりしない。来院すれば閉じられる。
    /// </summary>
    [Theory]
    [InlineData("overdue")] // C1 で拾った。拾った理由は受診で消えているので、C2 を見ないと印が外れる
    [InlineData("guide")] // C4 で拾った。拾った理由は残っていて、作業の後の受診もあるので、C2 を見ないと「受診を確かめた」が使える
    [Trait("Req", "REQ-809")]
    [Trait("Hazard", "HZ-219")]
    public async Task A_task_whose_patient_lapsed_again_cannot_be_closed_as_visited_just_because_of_an_appointment_today(string pickedBy)
    {
        var (c, task) = pickedBy == "guide" ? await PickedByGuideAsync() : await PickedByNoShowAsync();
        await UseSinceLastVisitAsync(c, Days);
        await PutSourceAsync(c, VisitResource("enc-1-v", 1, Dec(17)));
        var lapsed = Dec(17).AddDays(Days);

        GoTo(lapsed);
        await RunAsync(c);
        await AssertMarksAsync(c, task, "matching", false, false); // 対照：予約がなければ C2 に当たる

        await PutSourceAsync(c, Appt("ap-1", 1, lapsed));
        await RunAsync(c);
        await AssertMarksAsync(c, task, "matching", false, false);
        await AssertCannotConfirmVisitAsync(c, task, 1);
        Assert.Equal(TodayText, await MarkTextAsync(c, task));

        await PutSourceAsync(c, Appt("ap-1", 1, lapsed, "fulfilled"), EncounterResource("enc-1-w", Pt(1), "finished", lapsed, appointmentId: "ap-1"));
        await RunAsync(c);
        Assert.True((bool)(await DetailAsync(c, task))["visitConfirmable"]!);
    }

    /// <summary>条件の表示の文は、今日の予約がある患者を拾わないことも書く。使っていない条件と、予定の超過の文は変えない。</summary>
    [Fact]
    [Trait("Hazard", "HZ-202")]
    public async Task The_text_of_the_condition_says_that_a_patient_expected_today_is_not_picked()
    {
        var c = await SetUpCareAsync();
        await UseSinceLastVisitAsync(c, Days);
        await UseC1Async(c);
        var conditions = (await JsonOf(await (await As(c.NurseA)).GetAsync($"{Care}/conditions")))!["conditions"]!.AsArray();
        string TextOf(string kind) => (string)conditions.Single(x => (string?)x!["kind"] == kind)!["text"]!;
        Assert.Equal("最後の受診から42日以上たち、先の予定がない（400日以内に受診がなければ、すぐに拾う。今日来る予約があれば拾わない）", TextOf("since_last_visit"));
        Assert.Equal("最後の予定の日から14日以上たっても受診がなく、先の予定がない", TextOf("appointment_overdue"));
    }
}
