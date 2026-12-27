using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 「次回の目安」による抽出（#561）の「画面の残り」の受入試験のうち、API の側：
/// 閉じる窓の「閉じた後：」の文（#561 の【画面の設計】第2版 4.2 の2段落目）が、実際に閉じて次の抽出を動かした結果と合うか、
/// 印の文（第1版 3節）、抽出の限界の文（第1版 5節）。実装より先に、実装者とは独立に qa が書いた（実装前の受入テスト）。
/// 窓の文そのものは web/src/care/nextVisitClose.acceptance.test.tsx。土台と推測は <see cref="Issue561Base"/>。
/// 今の実装で通る見込みの試験（閉じた後の抽出）には Pending を付けない。文を直すまで落ちるものだけに付ける。
/// </summary>
[Trait("Issue", "561")]
public sealed class Issue561ScreenTextTests : Issue561Base
{
    // ======================= 4.2 の2段落目と、実際の抽出 =======================

    /// <summary>閉じる直前の詳細が、窓に「閉じた後：」が出る状態（unbooked・overdue）であること。そうでないと、下の試験は空振りで通る。</summary>
    private async Task<JsonNode> AssertNoticeShownAsync(Ctx c, Guid task, bool confirmable, string? visit, string enrollment = "active")
    {
        var detail = await DetailAsync(c, task);
        var guide = detail["nextVisitGuide"]!;
        Assert.Equal(("open", enrollment), ((string?)detail["status"], (string?)detail["enrollment"]!["status"]));
        Assert.Equal((true, "unbooked", true), ((bool)guide["readable"]!, (string?)guide["state"], (bool?)guide["overdue"]));
        Assert.Equal((confirmable, visit), ((bool)detail["visitConfirmable"]!, (string?)guide["latestVisitAfterBase"]));
        return detail;
    }

    /// <summary>一覧の「閉じた後も残っている患者」の、患者の行の閉じた作業（受診中断）。</summary>
    private async Task<List<Guid>> ListedAsync(Ctx c, int n) =>
        (await ListTasksAsync(c, c.NurseA))["stillMatchingAfterClose"]!.AsArray()
            .Where(r => (string?)r!["kind"] == VisitKind && (string?)r["patientKey"]!["value"] == No(n)).Select(r => Guid.Parse((string)r!["closedTaskId"]!)).ToList();

    /// <summary>作らず、欄に出る。欄に担当は付かない（開いた作業がないので、担当のある作業もない）。</summary>
    private async Task AssertOnlyListedAsync(Ctx c, int n, Guid closed)
    {
        await AssertNotPickedAsync(c, n, closed);
        Assert.Equal([closed], await ListedAsync(c, n));
    }

    private async Task<Scene> VisitedWithoutBookingAsync()
    {
        var s = await PickedByGuideAsync();
        GoTo(Dec(18));
        await PutSourceAsync(s.C, VisitResource("enc-1-v", 1, Dec(18)));
        await RunAsync(s.C);
        return s;
    }

    [Theory]
    [InlineData("visit_confirmed", false)]
    [InlineData("other", false)]
    [InlineData("visit_confirmed", true)] // 5.7 の27：閉じた後に2回目の受診
    [InlineData("other", true)]
    [Trait("Req", "NB-10")]
    [Trait("Req", "REQ-804")]
    [Trait("Hazard", "HZ-244")]
    public async Task After_a_visit_without_a_booking_closing_the_task_creates_nothing_and_leaves_the_patient_on_the_list_without_an_assignee(string outcome, bool visitsAgain)
    {
        var (c, task) = await VisitedWithoutBookingAsync();
        await AssertNoticeShownAsync(c, task, confirmable: true, visit: "2026-12-18"); // 1段落目は1
        await CloseOkAsync(c, task, 1, outcome);
        await AssertOnlyListedAsync(c, 1, task);
        if (!visitsAgain) return;

        GoTo(Dec(22));
        await PutSourceAsync(c, VisitResource("enc-1-v2", 1, Dec(22)));
        await AssertOnlyListedAsync(c, 1, task);
    }

    /// <summary>5.7 の5：最終受診からの期間だけで拾った作業で、同じ目安を「次回の目安」では拾ったことがない。</summary>
    [Fact]
    [Trait("Req", "NB-10")]
    [Trait("Req", "REQ-804")]
    [Trait("Hazard", "HZ-203")]
    public async Task Closing_a_task_that_was_picked_only_by_the_last_visit_lets_the_guide_create_a_new_one()
    {
        var c = await SetUpCareAsync();
        GoTo(Dec(10));
        await UseC4Async(c);
        await UseSinceLastVisitAsync(c, 30);
        await AddWithGuideAsync(c, 1);
        await RunAsync(c);
        var task = await OpenVisitTaskAsync(c, 1);
        Assert.Equal(["since_last_visit"], (await VisitReasonsAsync(task)).Select(r => r.Condition));
        GoTo(Dec(18));
        await PutSourceAsync(c, VisitResource("enc-1-v", 1, Dec(18)));
        await RunAsync(c);

        await AssertNoticeShownAsync(c, task, confirmable: true, visit: "2026-12-18");
        await CloseOkAsync(c, task, 1, "visit_confirmed");
        var second = await AssertPickedAsync(c, 1, task);
        Assert.Equal([GuideCondition], (await VisitReasonsAsync(second)).Select(r => r.Condition));
        Assert.Empty(await ListedAsync(c, 1));
    }

    /// <summary>S2-1：理由に次回の目安がない作業を閉じても、前に同じ目安で閉じた作業があれば、新しい作業にはならない。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Req", "NB-9")]
    [Trait("Req", "REQ-804")]
    [Trait("Hazard", "HZ-244")]
    public async Task S2_1_a_guide_that_was_dealt_with_before_the_conditions_were_switched_only_leaves_the_patient_on_the_list(bool keepsLastVisit)
    {
        var (c, first) = await PickedByGuideAsync();
        await CloseOkAsync(c, first, 1);
        await UseC4Async(c, null);
        await UseSinceLastVisitAsync(c, 42); // 最後の受診 11/03 から43日
        var second = await AssertPickedAsync(c, 1, first);
        Assert.Equal(["since_last_visit"], (await VisitReasonsAsync(second)).Select(r => r.Condition));
        await UseC4Async(c);
        if (!keepsLastVisit) await UseSinceLastVisitAsync(c, null);

        await AssertNoticeShownAsync(c, second, confirmable: false, visit: null); // 1段落目は5
        await CloseOkAsync(c, second, 1);
        await RunAsync(c);
        Assert.Null(await OpenTaskOrNullAsync(c, 1, VisitKind));
        Assert.Single(await ListedAsync(c, 1)); // どちらの閉じた作業を指すかは、文が言っていないので見ない
    }

    /// <summary>S2-2（S1 と同じ場面）：作業の後に取った予約が、抽出の後で取り消された。「受診を確かめた」を選べるが、受診はない。</summary>
    [Theory]
    [InlineData("visit_confirmed")]
    [InlineData("other")]
    [Trait("Req", "NB-10")]
    [Trait("Req", "REQ-809")]
    [Trait("Hazard", "HZ-219")]
    public async Task S2_2_a_booking_cancelled_after_the_last_extraction_leaves_the_visit_confirmable_without_any_visit_and_a_new_task_is_created(string outcome)
    {
        var (c, task) = await PickedByGuideAsync();
        await PutSourceAsync(c, Appt("ap-1", 1, Dec(25)));
        await RunAsync(c);
        await PutSourceAsync(c, Appt("ap-1", 1, Dec(25), "cancelled"));

        var detail = await AssertNoticeShownAsync(c, task, confirmable: true, visit: null); // 1段落目の3 が、実際に起きる
        Assert.Equal(("cancelled", D(Base)), ((string?)detail["nextVisitGuide"]!["category"], (string?)detail["nextVisitGuide"]!["baseDate"]));
        await CloseOkAsync(c, task, 1, outcome);
        await AssertPickedAsync(c, 1, task);
        Assert.Empty(await ListedAsync(c, 1));
    }

    /// <summary>S2-3：次回の目安だけで拾った作業が開いている間に、最終受診からの期間の日数もたった。</summary>
    [Fact]
    [Trait("Req", "NB-9")]
    [Trait("Req", "REQ-804")]
    [Trait("Hazard", "HZ-203")]
    public async Task S2_3_when_the_last_visit_also_became_too_old_while_the_task_was_open_a_new_task_is_created()
    {
        var (c, task) = await PickedByGuideAsync();
        await UseSinceLastVisitAsync(c, 45); // 12/18 で45日
        await RunAsync(c);
        GoTo(Dec(18));
        await RunAsync(c);
        Assert.Equal([GuideCondition], (await VisitReasonsAsync(task)).Select(r => r.Condition));

        await AssertNoticeShownAsync(c, task, confirmable: false, visit: null);
        await CloseOkAsync(c, task, 1);
        await AssertPickedAsync(c, 1, task);
    }

    /// <summary>「もう拾いません。一覧の欄にも出ません」：登録を終えた後に閉じる、閉じるのと一緒に終える。登録が有効な患者2（対照）は、同じ閉じ方で欄に出る。</summary>
    [Theory]
    [InlineData("ended-before")]
    [InlineData("ended-with-close")]
    [Trait("Req", "NB-9")]
    [Trait("Req", "REQ-804")]
    [Trait("Hazard", "HZ-231")]
    public async Task When_the_enrollment_has_ended_nothing_is_picked_nor_listed_after_the_close_even_after_the_repick_days(string how)
    {
        var (c, task) = await PickedByGuideAsync();
        await SetDaysAsync(c, RepickDays, 7);
        await AddWithGuideAsync(c, 2);
        await RunAsync(c);
        var control = await OpenVisitTaskAsync(c, 2);
        if (how == "ended-before") await EndEnrollmentOkAsync(c, 1);

        await AssertNoticeShownAsync(c, task, confirmable: false, visit: null, enrollment: how == "ended-before" ? "ended" : "active");
        if (how == "ended-before") await CloseOkAsync(c, task, 1);
        else await CloseAndEndOkAsync(c, task, 1);
        await CloseOkAsync(c, control, 2);

        await RunAsync(c);
        Assert.Equal([control], await ListedAsync(c, 2));
        Assert.Empty(await ListedAsync(c, 1));
        Assert.Null(await OpenTaskOrNullAsync(c, 1, VisitKind));

        GoTo(Dec(23)); // 拾い直しの日数がたった。登録が有効な患者だけを、もう一度拾う（エの「新しい作業になるか」。日数の文は出さない。第3版の差し替え1）
        await RunAsync(c);
        Assert.NotNull(await OpenTaskOrNullAsync(c, 2, VisitKind));
        Assert.Null(await OpenTaskOrNullAsync(c, 1, VisitKind));
        Assert.Empty(await ListedAsync(c, 1));
        Assert.Equal(1, await VisitTaskCountAsync(c, 1));
    }

    // ======================= #1058：取り消す窓・誤記の印の窓の「拾う」の文と、実際の抽出 =======================

    /// <summary>
    /// 窓の文が「できません・拾い直しません」の場面（登録を終えた・受診中断の条件なし）では、作業ができず欄にも出ない。
    /// 登録中で条件に当たる場面（「できます・拾い直すことがあります」）では、できる。窓の文そのものは web/src/care/visitWindowText.test.tsx。
    /// </summary>
    [Theory]
    [InlineData("cancel", "ended")]
    [InlineData("cancel", "condition-off")]
    [InlineData("cancel", "active")]
    [InlineData("retract", "ended")]
    [InlineData("retract", "condition-off")]
    [InlineData("retract", "active")]
    [Trait("Req", "REQ-804")]
    [Trait("Req", "REQ-809")]
    [Trait("Hazard", "HZ-231")]
    public async Task After_cancelling_or_retracting_the_next_extraction_does_what_the_dialog_said(string action, string state)
    {
        var (c, task) = await PickedByGuideAsync();
        Assert.Equal(HttpStatusCode.Created, (await ContactAsync(c, task, No(1), c.NurseA)).StatusCode);
        if (action == "retract") await CloseOkAsync(c, task, 1);
        if (state == "ended") await EndEnrollmentOkAsync(c, 1);
        if (state == "condition-off") await UseC4Async(c, null);

        Clock.Advance(TimeSpan.FromSeconds(1));
        if (action == "cancel")
        {
            Assert.Equal(HttpStatusCode.OK, (await CancelTaskAsync(c, task, No(1), c.NurseA)).StatusCode);
        }
        else
        {
            var attempt = (Guid)(await Db("SELECT id FROM care.contact_attempt WHERE task_id=@i AND entry_kind='attempt'", ("i", task)))!;
            var response = await (await As(c.NurseA)).PostAsync($"{Care}/tasks/{task}/contacts/{attempt}/retraction", new JsonObject
            {
                ["patientKey"] = Key(No(1)), ["clientRequestId"] = Guid.NewGuid().ToString(), ["reason"] = "別の患者に電話していた",
            });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }

        GoTo(Dec(18));
        if (state == "active")
        {
            await AssertPickedAsync(c, 1, task);
        }
        else
        {
            await RunAsync(c);
            Assert.Null(await OpenTaskOrNullAsync(c, 1, VisitKind));
            Assert.Empty(await ListedAsync(c, 1));
            Assert.Equal(1, await VisitTaskCountAsync(c, 1));
        }
    }

    // ======================= 3節 印の文（一覧と詳細で同じ） =======================

    private async Task<string?> MarkTextAsync(Ctx c, Guid task)
    {
        var text = (string?)(await DetailAsync(c, task))["matchStateText"];
        Assert.Equal(text, (string?)RowOf(await ListTasksAsync(c, c.NurseA), task)["matchStateText"]);
        return text;
    }

    [Theory]
    [InlineData("guide-removed", "次回の目安が変わったか、取り除かれた。先の予約がなく、受診が戻ったことも確かめられていない")]
    [InlineData("visited", "作業の後に受診があるが、先の予約がない（次回の目安の日は過ぎたまま）")]
    [InlineData("visited-and-new-guide-overdue", "作業の後に受診があるが、先の予約がない（次回の目安の日は過ぎたまま）")]
    [InlineData("loosened", "いまの条件には当たらないが、拾った理由が残っている。先の予約がなく、受診が戻ったことも確かめられていない")]
    [InlineData("visited-then-noshow", "いまの条件には当たらないが、拾った理由が残っている。先の予約がなく、受診が戻ったことも確かめられていない")]
    [Trait("Req", "NB-10")]
    [Trait("Req", "REQ-809")]
    [Trait("Hazard", "HZ-219")]
    public async Task The_text_of_the_mark_only_says_what_was_confirmed(string how, string expected)
    {
        var (c, task) = await PickedByGuideAsync();
        switch (how)
        {
            case "guide-removed":
                await PutSourceAsync(c, GuideResource("nv-1", 1, Base, null, "revoked"));
                break;
            case "visited":
                GoTo(Dec(18));
                await PutSourceAsync(c, VisitResource("enc-1-v", 1, Dec(18)));
                break;
            case "visited-and-new-guide-overdue": // 新しい目安も過ぎてから抽出した：「新しい目安もない」と言うと事実と違う
                GoTo(Jan(10));
                await PutSourceAsync(c, VisitResource("enc-1-v", 1, Dec(18)), GuideResource("nv-1b", 1, Dec(18), Dec(25), encounterId: "enc-1-v"));
                break;
            case "loosened":
                await UseC4Async(c, 200);
                break;
            default: // 受診した後の予約に、また来なかった（5.7 の10）：「受診も確かめられていない」と言うと事実と違う
                GoTo(Dec(18));
                await PutSourceAsync(c, VisitResource("enc-1-v", 1, Dec(18)), Appt("ap-1", 1, Dec(20)));
                await RunAsync(c);
                GoTo(Dec(21));
                await PutSourceAsync(c, Appt("ap-1", 1, Dec(20), "noshow"));
                break;
        }

        await RunAsync(c);
        Assert.Equal(expected, await MarkTextAsync(c, task));
    }

    /// <summary>設計が「今の文のまま」とした2つ。</summary>
    [Theory]
    [InlineData("booked", "条件に当たらなくなった（先の予約か、作業の後の受診がある）。確かめて閉じてください")]
    [InlineData("reason-cancelled", "条件に当たらなくなった（受診があったか、予定が直された）。どちらかを確かめてから閉じてください")]
    [Trait("Req", "NB-10")]
    [Trait("Req", "REQ-809")]
    public async Task The_two_texts_that_the_design_keeps_do_not_change(string how, string expected)
    {
        var (c, task) = how == "booked" ? await PickedByGuideAsync() : await PickedByNoShowAsync();
        await PutSourceAsync(c, how == "booked" ? Appt("ap-1", 1, Dec(25)) : Appt("ap-0", 1, new DateOnly(2026, 11, 1), "cancelled"));
        await RunAsync(c);
        Assert.Equal(expected, await MarkTextAsync(c, task));
    }

    // ======================= 5節 抽出の限界の文 =======================

    [Fact]
    [Trait("Req", "NB-11")]
    [Trait("Req", "REQ-803")]
    [Trait("Hazard", "HZ-202")]
    public async Task The_limitations_do_not_contradict_the_guide_condition_and_call_the_list_by_the_name_on_the_screen()
    {
        var c = await SetUpCareAsync();
        async Task<List<string>> LimitationsAsync()
        {
            var response = await (await As(c.NurseA)).GetAsync($"{Care}/conditions");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await JsonOf(response))!["limitations"]!.AsArray().Select(l => (string)l!).ToList();
        }

        foreach (var days in new int?[] { null, N })
        {
            await UseC4Async(c, days);
            var limitations = await LimitationsAsync();
            // 目安の条件は受診していても拾うので、「別の用件で受診した患者は拾えない」とだけ書くと食い違う
            Assert.Contains("診療科で絞っていないので、予定の日に来院せず、その後に別の用件で受診した患者は拾えない", limitations);
            Assert.DoesNotContain("診療科で絞っていないので、予定の日の後に別の用件で受診した患者は拾えない", limitations);
            const string list = "本体の「次回の目安・予約なし」の一覧";
            if (days is null)
            {
                Assert.DoesNotContain(limitations, l => l.Contains(list, StringComparison.Ordinal));
                continue;
            }

            Assert.Contains(limitations, l => l.Contains($"{list}（目安はあるが予約がない患者。医師・看護師・医事職員が見られる）", StringComparison.Ordinal));
            Assert.DoesNotContain(limitations, l => l.Contains("「目安はあるが予約がない」の一覧", StringComparison.Ordinal)); // 画面にない名前で呼ばない
        }
    }
}
