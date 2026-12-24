using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 「次回の目安」による抽出（#561）の受入試験：設計メモ 5.7 の表の1〜28 を、1行ずつ独立した場面として作る（NB-10 と、NB-9 のうち「閉じた後の抽出」の列）。
/// 実装前の受入テスト。土台と推測は <see cref="Issue561Base"/>。
/// 24b・24c は、設計のレビュー（PR #1162 のコード R1。#561 の申し送り）で足すとされた場面：理由の予定が400日の外に出た後に、先の予約・受診ができた。
/// </summary>
[Trait("Issue", "561")]
[Trait("Status", "Pending")]
public sealed class Issue561ScenarioTests : Issue561Base
{
    /// <summary>閉じた後の抽出：作らず欄にも出ない・作らず欄に出る・作る。</summary>
    public enum After
    {
        Nothing,
        Shown,
        Created,
    }

    private static readonly DateOnly OutOfLookback = new(2027, 12, 7); // 11/01 の予定から401日

    private async Task NoShowAgainAsync(Ctx c, string finalStatus = "noshow")
    {
        GoTo(Dec(18));
        await PutSourceAsync(c, Appt("ap-1", 1, Dec(18)));
        await RunAsync(c);
        GoTo(Dec(19));
        if (finalStatus != "booked") await PutSourceAsync(c, Appt("ap-1", 1, Dec(18), finalStatus));
    }

    /// <summary>C2（42日）だけの作業が、12/16 にできたところ（5.7 の1・2・23 の始まり。最後の受診は 11/01、目安なし）。</summary>
    private async Task<Scene> PickedByLastVisitAsync()
    {
        var c = await SetUpCareAsync();
        GoTo(PickDay);
        await UseSinceLastVisitAsync(c, 42);
        await AddAsync(c, 1, VisitResource("enc-1-base", 1, new DateOnly(2026, 11, 1)));
        await RunAsync(c);
        return new Scene(c, await OpenVisitTaskAsync(c, 1));
    }

    private async Task<Scene> ArrangeAsync(string row)
    {
        Scene s;
        switch (row)
        {
            case "1": // C2 だけの作業。C2 を使わず C4 だけにする
            case "2": // 1 の後に受診した
                s = await PickedByLastVisitAsync();
                await UseSinceLastVisitAsync(s.C, null);
                await UseC4Async(s.C);
                if (row == "2")
                {
                    await RunAsync(s.C);
                    GoTo(Dec(18));
                    await PutSourceAsync(s.C, VisitResource("enc-1-v", 1, Dec(18)));
                }

                return s;
            case "3": // 12/18 に予約なしで受診し、新しい目安がない
            case "3-other":
                s = await PickedByGuideAsync();
                GoTo(Dec(18));
                await PutSourceAsync(s.C, VisitResource("enc-1-v", 1, Dec(18)));
                return s;
            case "5": // C2 だけの理由の作業が開いている間に C4 にも当たり、その後に受診だけがあった
            {
                var c = await SetUpCareAsync();
                GoTo(Dec(10));
                await UseC4Async(c);
                await UseSinceLastVisitAsync(c, 30);
                await AddWithGuideAsync(c, 1);
                await RunAsync(c);
                s = new Scene(c, await OpenVisitTaskAsync(c, 1));
                GoTo(PickDay);
                await RunAsync(c);
                Assert.Equal(s.Task, await OpenVisitTaskAsync(c, 1));
                Assert.Equal(["since_last_visit"], (await VisitReasonsAsync(s.Task)).Select(r => r.Condition)); // C4 は理由に足されない
                Assert.Equal(new VisitMarks("matching", false), await VisitMarksAsync(s.Task));
                GoTo(Dec(18));
                await PutSourceAsync(c, VisitResource("enc-1-v", 1, Dec(18)));
                return s;
            }

            case "6": // 先の予約ができた
                s = await PickedByGuideAsync();
                await PutSourceAsync(s.C, Appt("ap-1", 1, Dec(25)));
                return s;
            case "9": // 予約を取ったが来院しなかった
            case "26": // 9 の後に取り直し、また来院しなかった
                s = await PickedByGuideAsync();
                await PutSourceAsync(s.C, Appt("ap-1", 1, Dec(20)));
                await RunAsync(s.C);
                GoTo(Dec(21));
                await PutSourceAsync(s.C, Appt("ap-1", 1, Dec(20), "noshow"));
                if (row == "26")
                {
                    await RunAsync(s.C);
                    await PutSourceAsync(s.C, Appt("ap-2", 1, Dec(24)));
                    await RunAsync(s.C);
                    GoTo(Dec(25));
                    await PutSourceAsync(s.C, Appt("ap-2", 1, Dec(24), "noshow"));
                }

                return s;
            case "10": // 12/18 に受診し、その後の予約に来院しなかった
                s = await PickedByGuideAsync();
                GoTo(Dec(18));
                await PutSourceAsync(s.C, VisitResource("enc-1-v", 1, Dec(18)), Appt("ap-1", 1, Dec(20)));
                await RunAsync(s.C);
                GoTo(Dec(21));
                await PutSourceAsync(s.C, Appt("ap-1", 1, Dec(20), "noshow"));
                return s;
            case "11-withdrawn": // 医師が「次回を出さない」にした
                s = await PickedByGuideAsync();
                await PutSourceAsync(s.C, GuideResource("nv-1", 1, Base, null, "revoked"));
                return s;
            case "11-later": // 医師が目安の日を延ばした
                s = await PickedByGuideAsync();
                await PutSourceAsync(s.C, GuideResource("nv-1", 1, Base, Jan(5)));
                return s;
            case "12": // N を大きくした
                s = await PickedByGuideAsync();
                await UseC4Async(s.C, 60);
                return s;
            case "13-off": // C4 を使わなくした（C1 は使う）
            case "13-unreadable": // C4 の設定が読めない
            case "14": // 13 の後に受診した
                s = await PickedByGuideAsync();
                await UseC1Async(s.C);
                if (row == "13-unreadable") await BreakSettingAsync(s.C, GuideDays);
                else await UseC4Async(s.C, null);
                if (row == "14")
                {
                    await RunAsync(s.C);
                    GoTo(Dec(18));
                    await PutSourceAsync(s.C, VisitResource("enc-1-v", 1, Dec(18)));
                }

                return s;
            case "15": // 理由の目安が 1,200日の外に出た（作ったのは 1,195日前の目安。6日たつ）
            {
                var c = await SetUpCareAsync();
                GoTo(PickDay);
                await UseC4Async(c);
                var day = PickDay.AddDays(-1195);
                await AddWithGuideAsync(c, 1, day, day.AddDays(28));
                await RunAsync(c);
                s = new Scene(c, await OpenVisitTaskAsync(c, 1));
                GoTo(Dec(22));
                return s;
            }

            case "25": // 理由の目安が取り違えか受付の取り消しで entered-in-error になった
                s = await PickedByGuideAsync();
                await PutSourceAsync(s.C, GuideResource("nv-1", 1, Base, null, "entered-in-error"));
                return s;
            case "18": // C1 だけ。12/18 に予約を取り直した当日で、まだ来ていない
                s = await PickedByNoShowAsync();
                GoTo(Dec(18));
                await PutSourceAsync(s.C, Appt("ap-1", 1, Dec(18)));
                return s;
            case "19-noshow": // 18 の予約にも来院せず
            case "19-booked": // 来院せずと記録されず、予約済みのまま
                s = await PickedByNoShowAsync();
                await NoShowAgainAsync(s.C, row == "19-booked" ? "booked" : "noshow");
                return s;
            case "20": // 19 の後に、また先の予約を取った
            case "22": // 19 の後に、予約なしで受診した
                s = await PickedByNoShowAsync();
                await NoShowAgainAsync(s.C);
                await RunAsync(s.C);
                GoTo(Dec(20));
                await PutSourceAsync(s.C, row == "20" ? Appt("ap-2", 1, Dec(28)) : VisitResource("enc-1-v", 1, Dec(20)));
                return s;
            case "21": // 11/20 に受診し、その後の 12/18 の予定に来院せず
                s = await PickedByNoShowAsync();
                GoTo(new DateOnly(2026, 11, 20));
                await PutSourceAsync(s.C, VisitResource("enc-1-v", 1, new DateOnly(2026, 11, 20)));
                await RunAsync(s.C);
                await NoShowAgainAsync(s.C);
                return s;
            case "23": // C2 だけの作業の後に 12/18 に受診し、その後の 01/10 の予定に来院せず
                s = await PickedByLastVisitAsync();
                GoTo(Dec(18));
                await PutSourceAsync(s.C, VisitResource("enc-1-v", 1, Dec(18)), Appt("ap-1", 1, Jan(10)));
                await RunAsync(s.C);
                GoTo(Jan(11));
                await PutSourceAsync(s.C, Appt("ap-1", 1, Jan(10), "noshow"));
                return s;
            case "24": // 理由の予定が400日の外に出た
            case "24b": // その後に、先の予約を取った
            case "24c": // その後に、予約なしで受診した
                s = await PickedByNoShowAsync();
                GoTo(OutOfLookback);
                if (row != "24") await RunAsync(s.C);
                if (row == "24b") await PutSourceAsync(s.C, Appt("ap-2", 1, OutOfLookback.AddDays(7)));
                if (row == "24c") await PutSourceAsync(s.C, VisitResource("enc-1-v", 1, OutOfLookback));
                return s;
            default:
                throw new ArgumentOutOfRangeException(nameof(row), row, "知らない場面です");
        }
    }

    /// <summary>5.7 の表の「いまの条件」「印」「確」「受診を…」「閉じた後の抽出」（4・7・8・16・17・27・28 は、開いた作業の印がない行なので下の別の試験）。</summary>
    [Theory]
    [InlineData("1", false, "matching", false, false, After.Shown)]
    [InlineData("2", false, "no_longer_matching", true, true, After.Nothing)]
    [InlineData("3", true, "matching", true, true, After.Shown)]
    [InlineData("5", true, "matching", true, true, After.Created)]
    [InlineData("6", false, "no_longer_matching", true, true, After.Nothing)]
    [InlineData("9", false, "matching", false, false, After.Shown)]
    [InlineData("10", false, "matching", false, false, After.Shown)]
    [InlineData("11-withdrawn", false, "no_longer_matching", false, false, After.Nothing)]
    [InlineData("11-later", false, "no_longer_matching", false, false, After.Nothing)]
    [InlineData("12", false, "matching", false, false, After.Shown)]
    [InlineData("13-off", false, "matching", false, false, After.Shown)]
    [InlineData("13-unreadable", false, "matching", false, false, After.Shown)]
    [InlineData("14", false, "no_longer_matching", true, true, After.Nothing)]
    [InlineData("15", false, "matching", false, false, After.Shown)]
    [InlineData("18", false, "matching", false, false, After.Shown)]
    [InlineData("19-noshow", false, "matching", false, false, After.Shown)]
    [InlineData("19-booked", false, "matching", false, false, After.Shown)]
    [InlineData("20", false, "no_longer_matching", true, true, After.Nothing)]
    [InlineData("21", false, "matching", false, false, After.Shown)]
    [InlineData("22", false, "no_longer_matching", true, true, After.Nothing)]
    [InlineData("23", false, "no_longer_matching", false, true, After.Nothing)]
    [InlineData("24", false, "matching", false, false, After.Shown)]
    [InlineData("24b", false, "no_longer_matching", true, true, After.Nothing)]
    [InlineData("24c", false, "no_longer_matching", true, true, After.Nothing)]
    [InlineData("25", false, "no_longer_matching", false, false, After.Nothing)]
    [InlineData("26", false, "matching", false, false, After.Shown)]
    [Trait("Req", "NB-10")]
    [Trait("Req", "NB-9")]
    [Trait("Req", "REQ-809")]
    [Trait("Hazard", "HZ-219")]
    public async Task NB10_each_scene_of_the_table_gives_its_mark_its_way_to_close_and_what_the_next_extraction_does(
        string row, bool matchesNow, string mark, bool found, bool confirmable, After after)
    {
        var (c, task) = await ArrangeAsync(row);
        var reasons = await VisitReasonsAsync(task);

        var run = await RunAsync(c);

        Assert.Equal(task, await OpenVisitTaskAsync(c, 1)); // 1人の開いた作業は1つのまま
        Assert.Equal(reasons, await VisitReasonsAsync(task)); // 理由の行は後から変わらない
        Assert.Equal(matchesNow ? (1, 0) : (0, 1), ((int)run["alreadyOpenCount"]!, (int)run["notMatchingCount"]!)); // 理由が残るだけの患者は「当たらない」に数える（5.4）
        Assert.Null(await StillMatchingVisitAsync(c, 1));
        await AssertMarksAsync(c, task, mark, found, confirmable);

        await CloseByConfirmableAsync(c, task, 1, confirmable);
        if (after == After.Created) await AssertPickedAsync(c, 1, task);
        else await AssertNotPickedAsync(c, 1, after == After.Shown ? task : null);
    }

    /// <summary>5.7 の19・21・23 の「日数がたてば作る」と、11 の「延ばした日から N 日たてば作る」。前の日までは作らない。</summary>
    [Theory]
    [InlineData("19-noshow", "2027-01-01")] // 12/18 から14日
    [InlineData("19-booked", "2027-01-01")]
    [InlineData("21", "2027-01-01")]
    [InlineData("23", "2027-01-29")] // 12/18 から42日
    [InlineData("11-later", "2027-01-19")] // 01/05 から14日
    [Trait("Req", "NB-9")]
    [Trait("Req", "REQ-804")]
    [Trait("Hazard", "HZ-203")]
    public async Task NB9_a_closed_scene_is_picked_again_exactly_when_the_days_have_passed(string row, string pickedOn)
    {
        var (c, task) = await ArrangeAsync(row);
        await RunAsync(c);
        await CloseByConfirmableAsync(c, task, 1, row == "23");
        var day = DateOnly.ParseExact(pickedOn, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        GoTo(day.AddDays(-1));
        await AssertNotPickedAsync(c, 1, row is "23" or "11-later" ? null : task);
        GoTo(day);
        await AssertPickedAsync(c, 1, task);
    }

    [Fact]
    [Trait("Req", "NB-10")]
    [Trait("Req", "NB-9")]
    [Trait("Hazard", "HZ-203")]
    public async Task NB10_scene_3_closed_as_other_is_also_shown_after_closing_and_not_picked_again()
    {
        var (c, task) = await ArrangeAsync("3-other");
        await RunAsync(c);
        await CloseOkAsync(c, task, 1);
        await AssertNotPickedAsync(c, 1, task);

        // 27：その後、また予約なしで受診し、新しい目安がない（2回目の受診）
        GoTo(Dec(22));
        await PutSourceAsync(c, VisitResource("enc-1-w", 1, Dec(22)));
        await AssertNotPickedAsync(c, 1, task);
    }

    [Fact]
    [Trait("Req", "NB-9")]
    [Trait("Hazard", "HZ-203")]
    public async Task NB9_scene_27_a_second_walk_in_visit_after_confirming_the_first_does_not_pick_the_same_guide_again()
    {
        var (c, task) = await ArrangeAsync("3");
        await RunAsync(c);
        await CloseOkAsync(c, task, 1, "visit_confirmed");
        GoTo(Dec(22));
        await PutSourceAsync(c, VisitResource("enc-1-w", 1, Dec(22)));
        await AssertNotPickedAsync(c, 1, task);
    }

    [Fact]
    [Trait("Req", "NB-9")]
    [Trait("Hazard", "HZ-203")]
    public async Task NB9_scene_4_after_confirming_the_visit_the_patient_is_picked_again_when_the_days_since_the_last_visit_pass()
    {
        var (c, task) = await ArrangeAsync("3");
        await RunAsync(c);
        await CloseOkAsync(c, task, 1, "visit_confirmed");
        await UseSinceLastVisitAsync(c, 42);

        GoTo(Jan(28)); // 12/18 から41日
        await AssertNotPickedAsync(c, 1, task);
        GoTo(Jan(29));
        var second = await AssertPickedAsync(c, 1, task);
        Assert.Equal([GuideCondition, "since_last_visit"], (await VisitReasonsAsync(second)).Select(r => r.Condition)); // いま当たっている理由を全部入れる（5.3）
    }

    [Theory]
    [InlineData("visit_confirmed")]
    [InlineData("appointment_booked")]
    [Trait("Req", "NB-9")]
    [Trait("Hazard", "HZ-203")]
    public async Task NB9_scenes_7_and_28_every_time_the_booking_that_closed_the_task_is_cancelled_the_patient_is_picked_again(string outcome)
    {
        var (c, first) = await ArrangeAsync("6");
        await RunAsync(c);
        await CloseOkAsync(c, first, 1, outcome, outcome == "appointment_booked" ? ApptRef("ap-1") : null);
        await AssertNotPickedAsync(c, 1, null);

        await PutSourceAsync(c, Appt("ap-1", 1, Dec(25), "cancelled"));
        var second = await AssertPickedAsync(c, 1, first);
        Assert.Equal([new VisitReason(GuideCondition, GuideBasis, "nv-1", D(Target), N, 15)], await VisitReasonsAsync(second));

        // 28：新しい予約を根拠にまた閉じ、その予約もまた取り消した
        await PutSourceAsync(c, Appt("ap-2", 1, Dec(26)));
        await RunAsync(c);
        await CloseOkAsync(c, second, 1, outcome, outcome == "appointment_booked" ? ApptRef("ap-2") : null);
        await AssertNotPickedAsync(c, 1, null);
        await PutSourceAsync(c, Appt("ap-2", 1, Dec(26), "cancelled"));
        await AssertPickedAsync(c, 1, first, second);
    }

    [Theory]
    [InlineData("visit_confirmed")]
    [InlineData("appointment_booked")]
    [Trait("Req", "NB-9")]
    [Trait("Hazard", "HZ-203")]
    public async Task NB9_scene_8_after_the_booked_visit_happened_without_a_new_guide_the_patient_is_shown_and_not_picked(string outcome)
    {
        var (c, task) = await ArrangeAsync("6");
        await RunAsync(c);
        await CloseOkAsync(c, task, 1, outcome, outcome == "appointment_booked" ? ApptRef("ap-1") : null);

        GoTo(Dec(26));
        await PutSourceAsync(c, Appt("ap-1", 1, Dec(25), "fulfilled"), EncounterResource("enc-1-v", Pt(1), "finished", Dec(25), appointmentId: "ap-1"));
        await AssertNotPickedAsync(c, 1, task);
    }

    /// <summary>20 の「その予約にも来なければ 19 と同じ」。</summary>
    [Fact]
    [Trait("Req", "NB-9")]
    [Trait("Hazard", "HZ-203")]
    public async Task NB9_scene_20_when_the_booking_that_closed_a_no_show_task_is_also_missed_the_patient_is_shown_and_then_picked()
    {
        var (c, task) = await ArrangeAsync("20");
        await RunAsync(c);
        await CloseOkAsync(c, task, 1, "visit_confirmed");
        GoTo(Dec(29));
        await PutSourceAsync(c, Appt("ap-2", 1, Dec(28), "noshow"));
        await AssertNotPickedAsync(c, 1, task);
        GoTo(Jan(11)); // 12/28 から14日
        await AssertPickedAsync(c, 1, task);
    }

    /// <summary>25 の「前の受診の目安が残っていれば、それを新しい組として判定する」。</summary>
    [Fact]
    [Trait("Req", "NB-10")]
    [Trait("Req", "NB-9")]
    [Trait("Hazard", "HZ-001")]
    public async Task NB10_scene_25_when_a_mistaken_guide_is_removed_the_previous_guide_is_judged_as_a_new_pair()
    {
        var c = await SetUpCareAsync();
        GoTo(PickDay);
        await UseC4Async(c);
        var before = new DateOnly(2026, 10, 6);
        await AddWithGuideAsync(c, 1);
        await PutSourceAsync(c, VisitResource("enc-1-old", 1, before), GuideResource("nv-old", 1, before, before.AddDays(28), encounterId: "enc-1-old"));
        await RunAsync(c);
        var task = await OpenVisitTaskAsync(c, 1);
        Assert.Equal("nv-1", Assert.Single(await VisitReasonsAsync(task)).Ref); // 新しい日の目安だけを使う

        await PutSourceAsync(c, GuideResource("nv-1", 1, Base, null, "entered-in-error"));
        var run = await RunAsync(c);
        Assert.Equal(1, (int)run["alreadyOpenCount"]!);
        await AssertMarksAsync(c, task, "matching", false, false); // 前の目安で、いまの条件に当たる
        await CloseByConfirmableAsync(c, task, 1, false);

        var second = await AssertPickedAsync(c, 1, task);
        Assert.Equal([new VisitReason(GuideCondition, GuideBasis, "nv-old", D(before.AddDays(28)), N, 43)], await VisitReasonsAsync(second));
    }

    // ======================= 16・17 判定しない =======================

    [Theory]
    [InlineData("identity-mismatch", "unreadable")]
    [InlineData("deceased", "out_of_scope")]
    [InlineData("inactive", "out_of_scope")]
    [InlineData("guide-malformed", "unreadable")]
    [InlineData("enrollment-ended", "out_of_scope")]
    [Trait("Req", "NB-10")]
    [Trait("Req", "REQ-809")]
    [Trait("Hazard", "HZ-219")]
    public async Task NB10_scene_16_a_task_that_could_be_confirmed_loses_that_when_the_patient_cannot_be_judged_and_the_others_are_still_written(string how, string mark)
    {
        var (c, task) = await ArrangeAsync("3");
        await RunAsync(c);
        await AssertMarksAsync(c, task, "matching", true, true);
        await AddWithGuideAsync(c, 2);

        switch (how)
        {
            case "identity-mismatch": await PutSourceAsync(c, PatientResource(Pt(1), No(1), "架空　別人", birth: "1990-01-01")); break;
            case "deceased": await PutSourceAsync(c, PatientResource(Pt(1), No(1), deceased: true)); break;
            case "inactive": await PutSourceAsync(c, PatientResource(Pt(1), No(1), active: false)); break;
            case "guide-malformed": await PutSourceAsync(c, GuideResource("nv-1", 1, Base, null)); break; // active で目安の日がない
            default: await EndEnrollmentOkAsync(c, 1); break;
        }

        await RunAsync(c); // 真のまま残すと DB の CHECK に反し、医療機関の抽出が全部止まる（6.1）

        Assert.Equal(new VisitMarks(mark, false), await VisitMarksAsync(task));
        Assert.NotNull(await OpenTaskOrNullAsync(c, 2, VisitKind)); // ほかの患者は拾う
        await AssertCannotConfirmVisitAsync(c, task, 1);
        await CloseOkAsync(c, task, 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Req", "NB-8")]
    [Trait("Req", "NB-10")]
    [Trait("Hazard", "HZ-225")]
    public async Task NB8_scene_17_an_extraction_that_only_uses_missed_labs_does_not_touch_the_missed_visit_task_nor_the_closed_list(bool closed)
    {
        var (c, task) = await ArrangeAsync("3");
        await RunAsync(c);
        if (closed)
        {
            await CloseOkAsync(c, task, 1, "visit_confirmed");
            await AssertNotPickedAsync(c, 1, task);
        }

        await UseC4Async(c, null);
        await UseLabAsync(c);
        await PutSourceAsync(c, Appt("ap-1", 1, Dec(25)), OrderResource("so-1", 1, Dec(1), Dec(1))); // 先の予約ができていても触らない
        var before = await TaskRowAsync(task);
        var run = await RunAsync(c);

        Assert.Equal(1, (int)run["labCreatedCount"]!); // 検査漏れの判定は動いた（対照）
        Assert.Equal(before, await TaskRowAsync(task));
        Assert.Equal(closed ? task : null, await StillMatchingVisitAsync(c, 1));
        foreach (var count in new[] { "createdCount", "alreadyOpenCount", "suppressedCount", "notMatchingCount" }) Assert.Equal(0, (int)run[count]!);
    }

    // ======================= 3：1人の受診のために、医療機関の抽出が止まらない =======================

    [Fact]
    [Trait("Req", "NB-10")]
    [Trait("Req", "REQ-809")]
    [Trait("Hazard", "HZ-202")]
    public async Task NB10_scene_3_one_patient_who_only_visited_does_not_stop_the_tasks_of_the_others_nor_the_missed_labs()
    {
        var (c, task) = await ArrangeAsync("3");
        await UseLabAsync(c);
        await AddWithGuideAsync(c, 2);
        await AddWithOverdueOrderAsync(c, 3, 20);

        var run = await RunAsync(c);

        await AssertMarksAsync(c, task, "matching", true, true);
        Assert.Equal((1, 1), ((int)run["createdCount"]!, (int)run["labCreatedCount"]!));
        Assert.Equal([No(1), No(2)], await OpenNumbersAsync(c, VisitKind));
        Assert.Equal([No(3)], await OpenNumbersAsync(c));
    }

    // ======================= 今と閉じ方が変わらない場面（C4 を使わず、設定も変えない） =======================

    /// <summary>
    /// C1・C2 だけで拾い、設定を変えないときの、受診・先の予約・作業より前の日の受診の後からの記録は、今と同じく「条件に当たらなくなった」になり「受診を確かめた」で閉じられる。
    /// 変わるのは 5.7 の18・19・21・24 だけ（上の表の試験）。この試験は、列 visit_or_booking_found を見る所のほかは、今の作りでも通る値にしてある。
    /// </summary>
    [Theory]
    [InlineData("c1", "visit", true)]
    [InlineData("c1", "booking", true)]
    [InlineData("c1", "earlier-visit", false)]
    [InlineData("c1", "reason-cancelled", false)]
    [InlineData("c2", "visit", true)]
    [InlineData("c2", "booking", true)]
    [InlineData("c2", "earlier-visit", false)]
    [Trait("Req", "NB-10")]
    [Trait("Req", "REQ-809")]
    public async Task NB10_without_the_guide_condition_a_visit_or_a_booking_still_clears_the_task_as_before(string condition, string what, bool found)
    {
        var (c, task) = condition == "c1" ? await PickedByNoShowAsync() : await PickedByLastVisitAsync();
        var today = Today();
        await PutSourceAsync(c, what switch
        {
            "visit" => VisitResource("enc-1-v", 1, today),
            "booking" => Appt("ap-1", 1, today.AddDays(10)),
            "earlier-visit" => VisitResource("enc-1-v", 1, today.AddDays(-5)), // 作業より前の日の受診が、後から記録された
            _ => Appt("ap-0", 1, new DateOnly(2026, 11, 1), "cancelled"), // 残すもの（14節の1）
        });
        await RunAsync(c);
        await AssertMarksAsync(c, task, "no_longer_matching", found, true);
        await CloseOkAsync(c, task, 1, "visit_confirmed");
        await AssertNotPickedAsync(c, 1, null);
    }
}
