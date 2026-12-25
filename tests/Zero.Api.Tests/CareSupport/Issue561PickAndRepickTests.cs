using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 「次回の目安」による抽出（#561）の受入試験：日数の境目（NB-2）、遡る期間（NB-6 のうち判定）、理由と種類（NB-8）、拾い直し（NB-9）、条件の切り替え（NB-16）、
/// 記録の形の崩れと途中の失敗（NB-12 のうち架空の連携元）、日を進める通し（NB-15）。実装前の受入テスト。土台と推測は <see cref="Issue561Base"/>。
/// </summary>
[Trait("Issue", "561")]
public sealed class Issue561PickAndRepickTests : Issue561Base
{
    // ======================= NB-2 日数の境目 =======================

    /// <summary>目安の日 12/01、N=14：日本時間の 12/14 の終わりまでは当たらず、12/15 の0時から当たる（0時〜9時は、世界標準時ではまだ 12/14）。</summary>
    [Theory]
    [InlineData("2026-12-14T09:00:00+09:00", false)]
    [InlineData("2026-12-14T23:59:00+09:00", false)]
    [InlineData("2026-12-15T00:01:00+09:00", true)]
    [InlineData("2026-12-15T08:59:00+09:00", true)]
    [InlineData("2026-12-15T09:01:00+09:00", true)]
    [Trait("Req", "NB-2")]
    [Trait("Req", "REQ-813")]
    [Trait("Hazard", "HZ-202")]
    public async Task NB2_the_guide_is_picked_on_the_nth_day_in_japan_time_and_not_on_the_day_before(string now, bool picked)
    {
        var c = await SetUpCareAsync();
        Clock.Advance(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture) - Clock.GetUtcNow());
        await UseC4Async(c);
        await AddWithGuideAsync(c, 1);
        var run = await RunAsync(c);

        Assert.Equal(picked ? [No(1)] : [], await OpenNumbersAsync(c, VisitKind));
        Assert.Equal(picked ? (1, 0) : (0, 1), ((int)run["createdCount"]!, (int)run["notMatchingCount"]!));
        if (picked) Assert.Equal([new VisitReason(GuideCondition, GuideBasis, "nv-1", D(Target), N, N)], await VisitReasonsAsync(await OpenVisitTaskAsync(c, 1)));
    }

    // ======================= NB-6 遡る期間（判定。FHIR の口を通すものは FhirApi/Issue561ZeroSourceTests） =======================

    [Fact]
    [Trait("Req", "NB-6")]
    [Trait("Hazard", "HZ-202")]
    public async Task NB6_a_guide_731_days_ahead_with_the_longest_threshold_is_still_picked()
    {
        var c = await SetUpCareAsync();
        await UseC4Async(c, 365);
        var day = Today();
        await AddWithGuideAsync(c, 1, day, day.AddDays(731));
        GoTo(day.AddDays(731 + 364));
        await AssertNotPickedAsync(c, 1, null);
        GoTo(day.AddDays(731 + 365));
        await AssertPickedAsync(c, 1);
    }

    [Theory]
    [InlineData("booked", false)]
    [InlineData("noshow", false)]
    [InlineData("pending", false)]
    [InlineData("cancelled", true)]
    [InlineData("entered-in-error", true)]
    [InlineData("fulfilled", true)]
    [InlineData("arrived", true)]
    [InlineData("checked-in", true)]
    [Trait("Req", "NB-6")]
    [Trait("Req", "REQ-813")]
    [Trait("Hazard", "HZ-202")]
    public async Task NB6_an_appointment_older_than_400_days_after_an_old_guide_is_counted_as_for_a_recent_one(string status, bool picked)
    {
        foreach (var old in new[] { true, false })
        {
            var c = old ? await SetUpCareAsync() : await SetUpCareAsync(TenantCode2, "架空第二クリニック", "b");
            await UseC4Async(c);
            var day = Today().AddDays(old ? -500 : -100);
            await AddWithGuideAsync(c, 1, day, day.AddDays(28));
            await PutSourceAsync(c, Appt("ap-1", 1, day.AddDays(40), status)); // 460日前と60日前
            await RunAsync(c);
            Assert.True(picked == await OpenTaskOrNullAsync(c, 1, VisitKind) is not null, $"基準の日が{(old ? "500" : "100")}日前で、後の予定が {status}");
        }
    }

    [Theory]
    [InlineData("visit")]
    [InlineData("same-day")]
    [InlineData("before")]
    [Trait("Req", "NB-6")]
    [Trait("Req", "REQ-813")]
    [Trait("Hazard", "HZ-202")]
    public async Task NB6_an_appointment_on_or_before_the_day_of_the_guide_and_a_later_visit_do_not_hide_the_missed_guide(string what)
    {
        var c = await SetUpCareAsync();
        GoTo(PickDay);
        await UseC4Async(c);
        await AddWithGuideAsync(c, 1);
        await PutSourceAsync(c, what switch
        {
            "visit" => VisitResource("enc-1-v", 1, Base.AddDays(10)),
            "same-day" => Appt("ap-1", 1, Base),
            _ => Appt("ap-1", 1, Base.AddDays(-1), "noshow"),
        });
        await AssertPickedAsync(c, 1);
    }

    /// <summary>基準の日が400日より前の患者で予定をもう一度読んでも、C1・C2 の答えと事実の指紋は変わらない（4.5）。</summary>
    [Fact]
    [Trait("Req", "NB-6")]
    [Trait("Hazard", "HZ-203")]
    public async Task NB6_the_extra_appointments_read_for_an_old_guide_change_neither_the_other_conditions_nor_the_fingerprint()
    {
        var results = new List<string>();
        foreach (var withGuide in new[] { false, true })
        {
            var c = withGuide ? await SetUpCareAsync(TenantCode2, "架空第二クリニック", "b") : await SetUpCareAsync();
            await UseC1Async(c);
            await UseSinceLastVisitAsync(c, 42);
            if (withGuide) await UseC4Async(c);
            var day = Today().AddDays(-500);
            await AddWithGuideAsync(c, 1, day, day.AddDays(28));
            await PutSourceAsync(c, Appt("ap-1", 1, day.AddDays(40), "cancelled"), Appt("ap-2", 1, day.AddDays(30), "fulfilled"));
            await RunAsync(c);
            var task = await OpenVisitTaskAsync(c, 1);
            var reasons = await VisitReasonsAsync(task);
            Assert.Equal(withGuide, reasons.Any(r => r.Condition == GuideCondition)); // 追加の読みが起きる場面になっている（対照）
            results.Add($"{(string?)JsonNode.Parse(await TaskRowAsync(task))!["fact_fingerprint"]}|{string.Join(";", reasons.Where(r => r.Condition != GuideCondition))}");
        }

        Assert.Equal(results[0], results[1]);
        Assert.DoesNotContain("appointment_overdue", results[1], StringComparison.Ordinal); // 460日前の予定を C1 が拾わない
    }

    // ======================= NB-8 理由と種類 =======================

    [Fact]
    [Trait("Req", "NB-8")]
    [Trait("Req", "REQ-803")]
    [Trait("Hazard", "HZ-203")]
    public async Task NB8_a_patient_who_meets_all_three_missed_visit_conditions_gets_one_task_with_three_reasons()
    {
        var c = await SetUpCareAsync();
        GoTo(PickDay);
        await UseC1Async(c);
        await UseSinceLastVisitAsync(c, 42);
        await UseC4Async(c);
        await AddWithGuideAsync(c, 1);
        // 受診済みとされているが受診のない予定：C1 は「果たされていない」、C4 は「予約があると数えない」（5.1 の3）
        await PutSourceAsync(c, Appt("ap-1", 1, new DateOnly(2026, 11, 20), "fulfilled"));

        var run = await RunAsync(c);

        Assert.Equal(1, (int)run["createdCount"]!);
        Assert.Equal(1, await VisitTaskCountAsync(c, 1));
        var reasons = await VisitReasonsAsync(await OpenVisitTaskAsync(c, 1));
        Assert.Equal(["appointment_overdue", GuideCondition, "since_last_visit"], reasons.Select(r => r.Condition));
        Assert.Equal(["2026-11-20", "2026-12-01", "2026-11-03"], reasons.Select(r => r.Date));
        await RunAsync(c); // もう一度押しても増えない
        Assert.Equal(1, await VisitTaskCountAsync(c, 1));
    }

    [Fact]
    [Trait("Req", "NB-8")]
    [Trait("Hazard", "HZ-225")]
    public async Task NB8_an_extraction_that_only_uses_the_guide_does_not_touch_the_missed_lab_tasks_nor_their_counts()
    {
        var c = await SetUpCareAsync();
        GoTo(PickDay);
        await UseLabAsync(c);
        await AddWithOverdueOrderAsync(c, 1, 20);
        await AddWithOverdueOrderAsync(c, 2, 20);
        await RunAsync(c);
        var open = await OpenLabTaskAsync(c, 1);
        var closed = await OpenLabTaskAsync(c, 2);
        await CloseOkAsync(c, closed, 2);
        await RunAsync(c);
        Assert.Equal(closed, await StillMatchingLabAsync(c, 2));
        await PutSourceAsync(c, ReportResource("dr-1", 1, "so-1a", Dec(10)), GuideResource("nv-1", 1, Base, Target, encounterId: "enc-1a")); // 結果が付いても、使わない間は印を変えない
        var before = await TaskRowAsync(open);

        await UseLabAsync(c, null);
        await UseC4Async(c);
        var run = await RunAsync(c);

        Assert.Equal(before, await TaskRowAsync(open));
        Assert.Equal(closed, await StillMatchingLabAsync(c, 2));
        foreach (var count in new[] { "labCreatedCount", "labAlreadyOpenCount", "labSuppressedCount", "labNotMatchingCount" }) Assert.Equal(0, (int)run[count]!);
        Assert.Equal(1, (int)run["createdCount"]!); // 患者1 は、目安で受診中断の作業もできる（種類ごとに1つ）
        await OpenVisitTaskAsync(c, 1);
    }

    // ======================= NB-9 拾い直し =======================

    [Fact]
    [Trait("Req", "NB-9")]
    [Trait("Req", "REQ-804")]
    [Trait("Hazard", "HZ-203")]
    public async Task NB9_a_task_closed_as_too_early_does_not_hide_the_patient_once_the_guide_is_really_overdue()
    {
        var c = await SetUpCareAsync();
        GoTo(Dec(1));
        await UseSinceLastVisitAsync(c, 28);
        await UseC4Async(c);
        await AddWithGuideAsync(c, 1, target: Dec(29)); // 8週後の目安
        await RunAsync(c);
        var early = await OpenVisitTaskAsync(c, 1);
        Assert.Equal(["since_last_visit"], (await VisitReasonsAsync(early)).Select(r => r.Condition));
        await CloseOkAsync(c, early, 1); // 「まだ早い」

        GoTo(Jan(11)); // 目安の日から13日。受診も予約も変わらない
        await AssertNotPickedAsync(c, 1, early);
        GoTo(Jan(12));
        var second = await AssertPickedAsync(c, 1, early);
        Assert.Equal([GuideCondition, "since_last_visit"], (await VisitReasonsAsync(second)).Select(r => r.Condition));

        // C4 で対応済みにした同じ組では、何日たっても作らず「閉じた後も」に出す
        await CloseOkAsync(c, second, 1);
        await AssertNotPickedAsync(c, 1, second);
        GoTo(Jan(12).AddDays(60));
        await AssertNotPickedAsync(c, 1, second);
    }

    /// <summary>C4 で対応済みにした後で、片付いていないに戻る場合（5.3 の1〜6 と、組の変更・登録し直し）。戻る前は作らないことを、同じ試験の中で確かめる。</summary>
    [Theory]
    [InlineData("target-changed")]
    [InlineData("new-guide")]
    [InlineData("cancelled-task")] // 5.3 の1
    [InlineData("retraction")] // 5.3 の2
    [InlineData("repick-days")] // 5.3 の3
    [InlineData("booking-cancelled")] // 5.3 の4。より先の日付の取り消し済みの予定がある
    [InlineData("booking-in-error")]
    [InlineData("confirmed-booking-cancelled")] // 5.3 の5。より先の日付の取り消し済みの予定がある
    [InlineData("confirmed-visit-cancelled")] // 5.3 の5
    [InlineData("later-booking-cancelled")] // 5.3 の6。「その他」で閉じた後に、作業の後に取った予約が取り消された
    [InlineData("re-enrolled")]
    [Trait("Req", "NB-9")]
    [Trait("Req", "REQ-804")]
    [Trait("Hazard", "HZ-203")]
    public async Task NB9_a_guide_that_was_dealt_with_is_picked_again_only_after_something_undoes_it(string how)
    {
        // より先の日付の取り消し済みの予定は、最初の抽出より前からある（#1175 のコードレビュー R2。後から入れると、最初の抽出が見ていない予定になり、確かめたい形と違う）
        var (c, task) = await PickedByGuideAsync(how is "booking-cancelled" or "confirmed-booking-cancelled" ? [Appt("ap-late", 1, new DateOnly(2027, 3, 1), "cancelled")] : []);
        switch (how)
        {
            case "cancelled-task":
                Assert.Equal(HttpStatusCode.OK, (await CancelTaskAsync(c, task, No(1), c.NurseA)).StatusCode);
                break;
            case "booking-cancelled" or "booking-in-error" or "confirmed-booking-cancelled" or "later-booking-cancelled":
                await PutSourceAsync(c, Appt("ap-1", 1, Dec(25)));
                await RunAsync(c);
                await CloseOkAsync(c, task, 1, how switch { "confirmed-booking-cancelled" => "visit_confirmed", "later-booking-cancelled" => "other", _ => "appointment_booked" },
                    how.StartsWith("booking", StringComparison.Ordinal) ? ApptRef("ap-1") : null);
                await AssertNotPickedAsync(c, 1, null); // 予約がある間は当たらない
                break;
            case "confirmed-visit-cancelled":
                GoTo(Dec(18));
                await PutSourceAsync(c, VisitResource("enc-1-v", 1, Dec(18)));
                await RunAsync(c);
                await CloseOkAsync(c, task, 1, "visit_confirmed");
                await AssertNotPickedAsync(c, 1, task);
                break;
            case "retraction":
                Assert.Equal(HttpStatusCode.Created, (await ContactAsync(c, task, No(1), c.NurseA)).StatusCode);
                await CloseOkAsync(c, task, 1);
                await AssertNotPickedAsync(c, 1, task);
                break;
            case "re-enrolled":
                await CloseOkAsync(c, task, 1);
                await AssertNotPickedAsync(c, 1, task);
                await EndEnrollmentOkAsync(c, 1);
                Clock.Advance(TimeSpan.FromSeconds(1));
                break;
            default:
                await CloseOkAsync(c, task, 1);
                await AssertNotPickedAsync(c, 1, task);
                break;
        }

        switch (how)
        {
            case "target-changed":
                await PutSourceAsync(c, GuideResource("nv-1", 1, Base, Dec(8)));
                GoTo(Dec(21));
                await AssertNotPickedAsync(c, 1, null); // 新しい組は、まだ N 日たっていない
                GoTo(Dec(22));
                break;
            case "new-guide": // 後の受診で新しい目安
                await PutSourceAsync(c, VisitResource("enc-1-v", 1, Dec(16)), GuideResource("nv-1b", 1, Dec(16), Dec(20), encounterId: "enc-1-v"));
                GoTo(Jan(2));
                await AssertNotPickedAsync(c, 1, null);
                GoTo(Jan(3));
                break;
            case "retraction":
            {
                Clock.Advance(TimeSpan.FromSeconds(1));
                var attempt = (Guid)(await Db("SELECT id FROM care.contact_attempt WHERE task_id=@i AND entry_kind='attempt'", ("i", task)))!;
                var response = await (await As(c.NurseA)).PostAsync($"{Care}/tasks/{task}/contacts/{attempt}/retraction", new JsonObject
                {
                    ["patientKey"] = Key(No(1)), ["clientRequestId"] = Guid.NewGuid().ToString(), ["reason"] = "別の患者に電話していた",
                });
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                break;
            }

            case "repick-days":
                await SetDaysAsync(c, RepickDays, 7);
                GoTo(Dec(22));
                await AssertNotPickedAsync(c, 1, task);
                GoTo(Dec(23));
                break;
            case "booking-cancelled" or "confirmed-booking-cancelled" or "later-booking-cancelled":
                await PutSourceAsync(c, Appt("ap-1", 1, Dec(25), "cancelled"));
                break;
            case "booking-in-error":
                await PutSourceAsync(c, Appt("ap-1", 1, Dec(25), "entered-in-error"));
                break;
            case "confirmed-visit-cancelled":
                await PutSourceAsync(c, VisitResource("enc-1-v", 1, Dec(18), "cancelled"));
                break;
            case "re-enrolled":
                await EnrollOkAsync(c, No(1));
                break;
        }

        var second = await AssertPickedAsync(c, 1, task);
        var reason = Assert.Single(await VisitReasonsAsync(second));
        Assert.Equal((GuideCondition, how == "new-guide" ? "nv-1b" : "nv-1"), (reason.Condition, reason.Ref));
    }

    // ======================= NB-16 条件の切り替え =======================

    /// <summary>
    /// 目安・受診・先の予約がない2人（患者1 は作業が開いたまま、患者2 は対応済みにして「閉じた後も」に出ている）。設定を変えただけでは、印も欄も消えない。
    /// 受診すると、外れて閉じられ、欄からも消える。
    /// </summary>
    [Theory]
    [InlineData("c2", "only-c4")]
    [InlineData("c2", "only-c1")]
    [InlineData("c2", "longer")]
    [InlineData("c2", "unreadable")]
    [InlineData("c1", "only-c4")]
    [InlineData("c1", "only-c2")]
    [InlineData("c1", "longer")]
    [InlineData("c1", "unreadable")]
    [Trait("Req", "NB-16")]
    [Trait("Req", "REQ-804")]
    [Trait("Req", "REQ-809")]
    [Trait("Hazard", "HZ-218")]
    [Trait("Hazard", "HZ-225")]
    public async Task NB16_changing_the_conditions_alone_never_clears_the_mark_nor_the_closed_list(string pickedBy, string change)
    {
        var c = await SetUpCareAsync();
        GoTo(PickDay);
        var (own, other) = pickedBy == "c2" ? (SinceLastVisitDays, OverdueDays) : (OverdueDays, SinceLastVisitDays);
        await SetDaysAsync(c, own, pickedBy == "c2" ? 42 : 14);
        foreach (var n in new[] { 1, 2 })
        {
            // C2：最後の受診から45日。C1：来院しなかった予定から16日（最後の受診からは26日で、C2 の42日には当たらない）
            if (pickedBy == "c2") await AddAsync(c, n, VisitResource($"enc-{n}-base", n, PickDay.AddDays(-45)));
            else await AddAsync(c, n, VisitResource($"enc-{n}-base", n, PickDay.AddDays(-26)), Appt($"ap-{n}", n, PickDay.AddDays(-16), "noshow"));
        }

        await RunAsync(c);
        var open = await OpenVisitTaskAsync(c, 1);
        var closed = await OpenVisitTaskAsync(c, 2);
        await CloseOkAsync(c, closed, 2);
        await AssertNotPickedAsync(c, 2, closed);

        if (change == "longer") await SetDaysAsync(c, own, 90);
        else if (change == "unreadable")
        {
            await UseC4Async(c); // 受診中断の判定が動くように、別の条件を使う
            await BreakSettingAsync(c, own);
        }
        else
        {
            await SetDaysAsync(c, own, null);
            await SetDaysAsync(c, change == "only-c4" ? GuideDays : other, change == "only-c2" ? 42 : 14);
        }

        foreach (var again in new[] { 1, 2 })
        {
            var run = await RunAsync(c);
            Assert.Equal((0, 0, 2), ((int)run["createdCount"]!, (int)run["alreadyOpenCount"]!, (int)run["notMatchingCount"]!)); // どちらも、いまの条件には当たらない
            await AssertMarksAsync(c, open, "matching", false, false);
            await AssertCannotConfirmVisitAsync(c, open, 1);
            Assert.True(closed == await StillMatchingVisitAsync(c, 2), $"{again}回目の抽出で「閉じた後も」から消えた");
        }

        GoTo(Dec(18));
        await PutSourceAsync(c, VisitResource("enc-1-v", 1, Dec(18)), VisitResource("enc-2-v", 2, Dec(18)));
        await RunAsync(c);
        await AssertMarksAsync(c, open, "no_longer_matching", true, true);
        await CloseOkAsync(c, open, 1, "visit_confirmed");
        Assert.Null(await StillMatchingVisitAsync(c, 2));
        await AssertNotPickedAsync(c, 1, null);
    }

    // ======================= NB-12 形の崩れ・途中の失敗（架空の連携元） =======================

    [Theory]
    [InlineData("unknown-status")]
    [InlineData("no-target")]
    [InlineData("no-base")]
    [Trait("Req", "NB-12")]
    [Trait("Req", "REQ-803")]
    [Trait("Hazard", "HZ-202")]
    public async Task NB12_a_broken_guide_puts_only_that_patient_on_the_list_to_check(string how)
    {
        var c = await SetUpCareAsync();
        GoTo(PickDay);
        await UseC4Async(c);
        await UseLabAsync(c);
        await AddWithGuideAsync(c, 1);
        await AddWithGuideAsync(c, 2);
        var broken = how == "unknown-status" ? GuideResource("nv-1", 1, Base, Target, "on-hold") : GuideResource("nv-1", 1, Base, how == "no-target" ? null : Target);
        if (how == "no-base") broken.Remove("authoredOn");
        await PutSourceAsync(c, broken, OrderResource("so-1", 1, Dec(1), Dec(1)));

        var run = await RunAsync(c);

        Assert.Equal((1, 1, 0), ((int)run["unreadableCount"]!, (int)run["createdCount"]!, (int)run["labCreatedCount"]!)); // 患者1 は、検査漏れも判定しない
        Assert.Equal([No(2)], await OpenNumbersAsync(c, VisitKind));
        var row = Assert.Single((await ListTasksAsync(c, c.NurseA))[NeedsCheckField]!.AsArray())!;
        Assert.Equal((No(1), "malformed"), ((string)row["patientKey"]!["value"]!, (string)row["state"]!));
    }

    [Fact]
    [Trait("Req", "NB-12")]
    [Trait("Req", "REQ-803")]
    [Trait("Hazard", "HZ-202")]
    public async Task NB12_an_extraction_that_loses_the_source_at_any_read_changes_no_task_of_any_kind()
    {
        var (c, _) = await PickedByGuideAsync();
        await UseC1Async(c);
        await UseLabAsync(c);
        await AddWithGuideAsync(c, 2, PickDay.AddDays(-500), PickDay.AddDays(-450)); // 予定の追加の読みが起きる患者
        await AddWithOverdueOrderAsync(c, 3, 20);
        await PutSourceAsync(c, Appt("ap-1", 1, Dec(25))); // 読めれば、患者1 の印が変わる
        var before = await SnapshotAsync(c);

        var failures = 0;
        for (var reads = 0; ; reads++)
        {
            Assert.True(reads < 60, "読みの数が多すぎる（failAfterReads が効いていない）");
            var put = await (await As(c.NurseA)).SendAsync(HttpMethod.Put, DevSourceAvailability, new JsonObject { ["available"] = true, ["failAfterReads"] = reads });
            Assert.True(put.IsSuccessStatusCode);
            Clock.Advance(TimeSpan.FromSeconds(1));
            var response = await ExtractAsync(c);
            if (response.StatusCode == HttpStatusCode.OK) break;
            failures++;
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal(before, await SnapshotAsync(c));
        }

        Assert.True(failures > 0);
        Assert.Equal(failures, await Count("SELECT count(*) FROM care.extraction_run WHERE tenant_id=@t AND outcome='source_failed' AND next_visit_overdue_days=14", ("t", c.Tenant.Id)));
        Assert.Equal([No(1), No(2)], await OpenNumbersAsync(c, VisitKind)); // 読めた回は、全部書く
        Assert.Equal([No(3)], await OpenNumbersAsync(c));
    }

    // ======================= NB-15 日を進める通し =======================

    /// <summary>
    /// 間隔が4・8・12週の患者に目安を入れ、予約を取らずに日を進める。C4 は全員を目安の日からちょうど N 日後に拾い、C2（42日）だけだと 8週・12週の患者を早く拾う。
    /// 日数の差は、H7 の報告の材料（設計メモ 11節）。
    /// </summary>
    [Fact]
    [Trait("Req", "NB-15")]
    [Trait("Req", "REQ-813")]
    [Trait("Hazard", "HZ-202")]
    public async Task NB15_with_4_8_and_12_week_intervals_everyone_is_picked_n_days_after_the_guide_while_the_last_visit_alone_picks_too_early()
    {
        var guided = await SetUpCareAsync();
        var byVisit = await SetUpCareAsync(TenantCode2, "架空第二クリニック", "b");
        await UseC4Async(guided);
        await UseSinceLastVisitAsync(byVisit, 42);
        var d0 = Today();
        int[] weeks = [4, 8, 12];
        for (var n = 1; n <= weeks.Length; n++)
        {
            foreach (var c in new[] { guided, byVisit }) await AddWithGuideAsync(c, n, d0, d0.AddDays(weeks[n - 1] * 7));
        }

        var picked = new Dictionary<(bool Guided, string Number), int>();
        foreach (var day in new[] { 28, 41, 42, 55, 56, 69, 70, 84, 97, 98 }) // どの拾う日も、その前の日とともに抽出する
        {
            GoTo(d0.AddDays(day));
            foreach (var c in new[] { guided, byVisit })
            {
                await RunAsync(c);
                foreach (var number in await OpenNumbersAsync(c, VisitKind)) picked.TryAdd((c == guided, number), day);
            }
        }

        var early = weeks.Select((w, i) => (Target: w * 7 + N, Guided: picked[(true, No(i + 1))], Last: picked[(false, No(i + 1))])).ToList();
        Assert.All(early, x => Assert.Equal(x.Target, x.Guided));
        Assert.Equal([0, 28, 56], early.Select(x => x.Target - x.Last)); // C2 だけのときの早すぎの日数
    }
}
