using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 検査漏れの抽出（#562）の受入試験：何を拾うか（LM-1・LM-2）、受診中断と並ぶこと（LM-6）、拾い直し（LM-7）、使っていない種類に触らないこと（LM-8 のうち、連携元の種類によらない部分）、
/// 失敗（LM-12 のうち、読みの種類を分けない部分）。実装前の受入テスト。土台と推測は <see cref="Issue562Base"/>。
/// 1つの試験に、日付だけが違う患者を並べ、拾う・拾わないを1回の抽出で比べる（境目の片側だけが通る形にしない）。
/// </summary>
[Trait("Issue", "562")]
[Trait("Status", "Pending")]
public sealed class Issue562ExtractionTests : Issue562Base
{
    // ======================= LM-1 境目 =======================

    [Fact]
    [Trait("Req", "LM-1")]
    [Trait("Hazard", "HZ-227")]
    public async Task LM1_orders_with_a_date_are_picked_from_the_14th_day_and_only_while_the_test_day_is_within_400_days()
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        var d0 = Today();
        await AddWithOverdueOrderAsync(c, 1, 14); // 当日の指示、14日 → 拾う
        await AddWithOverdueOrderAsync(c, 2, 13); // 13日 → まだ
        await AddAsync(c, 3, VisitResource("enc-3", 3, d0.AddDays(-30)), OrderResource("so-3", 3, d0.AddDays(-30), d0.AddDays(-14), "enc-3")); // 日付の指定。その日に受付がない → 拾う
        await AddAsync(c, 4, VisitResource("enc-4", 4, d0.AddDays(-30)), OrderResource("so-4", 4, d0.AddDays(-30), d0.AddDays(-13), "enc-4")); // 日付の指定、13日 → まだ
        await AddWithOverdueOrderAsync(c, 5, 400); // 検査の日が400日前 → 拾う
        await AddWithOverdueOrderAsync(c, 6, 401); // 401日前 → 拾わない
        // 確定は400日より前でも、検査の日が中なら拾う。遠い日付の指示を早めに採った結果（420日前）が結び付いていれば拾わない
        await AddAsync(c, 7, OrderResource("so-7", 7, d0.AddDays(-450), d0.AddDays(-36), "enc-none"));
        await AddAsync(c, 8, OrderResource("so-8", 8, d0.AddDays(-450), d0.AddDays(-36), "enc-none"), ReportResource("dr-8", 8, "so-8", d0.AddDays(-420)));
        await AddAsync(c, 9, OrderResource("so-9", 9, d0, d0.AddDays(30))); // 先の日付 → 拾わない

        var run = await RunAsync(c);

        Assert.Equal([No(1), No(3), No(5), No(7)], await OpenNumbersAsync(c));
        Assert.Equal(14, (int)run["labOverdueDays"]!);
        Assert.Equal(4, (int)run["labCreatedCount"]!);
        Assert.Equal(5, (int)run["labNotMatchingCount"]!);
        Assert.Equal(0, (int)run["labAlreadyOpenCount"]!);
        Assert.Equal(0, (int)run["labSuppressedCount"]!);
        Assert.Equal(0, (int)run["createdCount"]!); // 受診中断の件数に混ぜない
        var reason = Assert.Single(await ReasonsAsync(await OpenLabTaskAsync(c, 3)));
        Assert.Equal((D(d0.AddDays(-14)), 14, 14), (reason.Basis, reason.Threshold, reason.Elapsed)); // 基準は指定の日で、確定した日（30日前）ではない
    }

    [Fact]
    [Trait("Req", "LM-1")]
    public async Task LM1_an_order_finalized_401_days_ago_for_a_day_36_days_ago_is_picked_at_36_days_and_not_at_37_days()
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c, 37);
        var d0 = Today();
        await AddAsync(c, 1, OrderResource("so-1", 1, d0.AddDays(-401), d0.AddDays(-36), "enc-none"));

        await RunAsync(c);
        Assert.Empty(await OpenNumbersAsync(c));

        await UseLabAsync(c, 36);
        await RunAsync(c);
        Assert.Equal([No(1)], await OpenNumbersAsync(c));
    }

    [Fact]
    [Trait("Req", "LM-1")]
    public async Task LM1_an_order_for_the_next_visit_is_counted_from_the_finalized_day_for_the_400_days_limit()
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        var d0 = Today();
        await AddAsync(c, 1, OrderResource("so-1", 1, d0.AddDays(-400), null, "enc-none"), VisitResource("enc-1n", 1, d0.AddDays(-20)));
        await AddAsync(c, 2, OrderResource("so-2", 2, d0.AddDays(-401), null, "enc-none"), VisitResource("enc-2n", 2, d0.AddDays(-20)));

        await RunAsync(c);

        Assert.Equal([No(1)], await OpenNumbersAsync(c));
    }

    // ======================= 状態の意味（4.4） =======================

    [Fact]
    [Trait("Req", "LM-1")]
    [Trait("Hazard", "HZ-223")]
    public async Task LM1_only_active_orders_are_judged_and_only_reports_that_carry_a_result_count_as_a_result()
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        var day = Today().AddDays(-20);
        string[] counted = ["partial", "preliminary", "final", "amended", "corrected", "appended"];
        string[] notCounted = ["registered", "cancelled", "entered-in-error", "unknown"];
        string[] ended = ["revoked", "completed", "entered-in-error"];
        var n = 0;
        var expected = new List<string>();
        foreach (var status in counted.Concat(notCounted))
        {
            n++;
            await AddAsync(c, n, OrderResource($"so-{n}", n, day, day), ReportResource($"dr-{n}", n, $"so-{n}", day, status));
            if (notCounted.Contains(status)) expected.Add(No(n));
        }

        foreach (var status in ended)
        {
            n++;
            await AddAsync(c, n, OrderResource($"so-{n}", n, day, day, status: status));
        }

        await RunAsync(c);

        Assert.Equal(expected, await OpenNumbersAsync(c));
    }

    // ======================= LM-2 次回の受診時 =======================

    [Fact]
    [Trait("Req", "LM-2")]
    [Trait("Hazard", "HZ-227")]
    public async Task LM2_an_order_for_the_next_visit_is_counted_from_the_first_counted_visit_after_the_ordering_visit()
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        var today = Today();
        var ordered = today.AddDays(-27);
        // 患者1：別の用件の受診が13日前（明日で14日）
        await AddAsync(c, 1, VisitResource("enc-1", 1, ordered), OrderResource("so-1", 1, ordered, null, "enc-1"), VisitResource("enc-1b", 1, today.AddDays(-13)), VisitResource("enc-1c", 1, today.AddDays(-5)));
        // 患者2：指示の後に受診がない。患者3：同じ日の2つ目の受付だけ。患者4：数えない受診（取消・外来でない）だけ
        await AddAsync(c, 2, VisitResource("enc-2", 2, ordered), OrderResource("so-2", 2, ordered, null, "enc-2"));
        await AddAsync(c, 3, VisitResource("enc-3", 3, ordered), VisitResource("enc-3b", 3, ordered), OrderResource("so-3", 3, ordered, null, "enc-3"));
        await AddAsync(c, 4, VisitResource("enc-4", 4, ordered), OrderResource("so-4", 4, ordered, null, "enc-4"),
            VisitResource("enc-4b", 4, today.AddDays(-20), "cancelled"), VisitResource("enc-4c", 4, today.AddDays(-20), cls: "IMP"));
        // 患者5：指示を出した受診を読めない → 確定した日（日本時間）を使う。確定の日の受診は「次回」にしない
        await AddAsync(c, 5, OrderResource("so-5", 5, ordered, null, "enc-none"), VisitResource("enc-5", 5, ordered));
        // 患者6：受診の翌日に確定した指示。基準は受診の日の後なので、確定の日の受診は「次回」になる
        await AddAsync(c, 6, VisitResource("enc-6", 6, ordered.AddDays(-1)), OrderResource("so-6", 6, ordered, null, "enc-6"), VisitResource("enc-6b", 6, ordered));

        await RunAsync(c);
        Assert.Equal([No(6)], await OpenNumbersAsync(c)); // 患者1はまだ13日

        AdvanceDays(1);
        await RunAsync(c);
        Assert.Equal([No(1), No(6)], await OpenNumbersAsync(c));
        var first = Assert.Single(await ReasonsAsync(await OpenLabTaskAsync(c, 1)));
        Assert.Equal((D(today.AddDays(-13)), 14), (first.Basis, first.Elapsed));
        Assert.Equal(D(ordered), Assert.Single(await ReasonsAsync(await OpenLabTaskAsync(c, 6))).Basis);
    }

    [Fact]
    [Trait("Req", "LM-2")]
    public async Task LM2_when_the_visit_used_as_the_basis_is_cancelled_the_basis_moves_to_the_following_visit()
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        var today = Today();
        await AddAsync(c, 1, VisitResource("enc-1", 1, today.AddDays(-40)), OrderResource("so-1", 1, today.AddDays(-40), null, "enc-1"),
            VisitResource("enc-1b", 1, today.AddDays(-20)), VisitResource("enc-1c", 1, today.AddDays(-5)));
        await RunAsync(c);
        var task = await OpenLabTaskAsync(c, 1);

        await PutSourceAsync(c, VisitResource("enc-1b", 1, today.AddDays(-20), "cancelled"));
        await RunAsync(c);

        var order = Assert.Single(LabOrdersOf(await DetailAsync(c, task)));
        Assert.Equal((D(today.AddDays(-5)), 5, "next_visit", "no_result"), ((string)order["basisDate"]!, (int)order["elapsedDays"]!, (string)order["due"]!, (string)order["state"]!));
        Assert.Equal(new Marks("no_longer_matching", false, 0), await MarksAsync(task)); // まだ5日なので当たらないが、結果はない
        Assert.Equal(D(today.AddDays(-20)), Assert.Single(await ReasonsAsync(task)).Basis); // 拾った理由は書き換えない
    }

    // ======================= LM-6 受診中断と並ぶ =======================

    [Fact]
    [Trait("Req", "LM-6")]
    [Trait("Hazard", "HZ-224")]
    [Trait("Hazard", "HZ-230")]
    public async Task LM6_a_missed_lab_task_is_opened_next_to_a_missed_visit_task_and_closing_one_does_not_change_the_other()
    {
        var c = await SetUpCareAsync();
        await UseC2Async(c, 42);
        await UseLabAsync(c);
        await AddWithOverdueOrderAsync(c, 1, 50); // 受診も50日前なので、両方に当たる
        await AddWithOverdueOrderAsync(c, 2, 50);
        await PutSourceAsync(c, AppointmentResource("ap-2", Pt(2), "booked", Today().AddDays(7))); // 先の予約があっても検査漏れは拾う

        await RunAsync(c);

        Assert.Equal([No(1), No(2)], await OpenNumbersAsync(c));
        Assert.Equal([No(1)], await OpenNumbersAsync(c, VisitKind));
        var lab = await OpenLabTaskAsync(c, 1);
        var visit = (await OpenTaskOrNullAsync(c, 1, VisitKind))!.Value;

        var list = await ListTasksAsync(c, c.NurseA);
        foreach (var (task, other, otherKind) in new[] { (lab, visit, VisitKind), (visit, lab, LabKind) })
        {
            foreach (var body in new[] { RowOf(list, task), await DetailAsync(c, task) })
            {
                var o = Assert.Single(body["otherOpenTasks"]!.AsArray())!;
                Assert.Equal(other, Guid.Parse((string)o["taskId"]!));
                Assert.Equal(otherKind, (string?)o["kind"]);
            }
        }

        Assert.Empty(RowOf(list, await OpenLabTaskAsync(c, 2))["otherOpenTasks"]!.AsArray());
        // 種類の絞り込み（7.2 の kind=）
        var labOnly = (await ListTasksAsync(c, c.NurseA, $"state=open&kind={LabKind}"))[ItemsField]!.AsArray();
        Assert.Equal(2, labOnly.Count);
        Assert.All(labOnly, r => Assert.Equal(LabKind, (string?)r!["kind"]));

        var visitBefore = await TaskRowAsync(visit);
        await CloseOkAsync(c, lab, 1);
        Assert.Equal(visitBefore, await TaskRowAsync(visit));
        Assert.Equal([No(1)], await OpenNumbersAsync(c, VisitKind));
    }

    [Fact]
    [Trait("Req", "LM-6")]
    [Trait("Hazard", "HZ-230")]
    public async Task LM6_when_a_patient_with_both_tasks_becomes_unreadable_the_list_still_works_and_shows_both_tasks_with_their_kinds()
    {
        var c = await SetUpCareAsync();
        await UseC2Async(c, 42);
        await UseLabAsync(c);
        await AddWithOverdueOrderAsync(c, 1, 50);
        await RunAsync(c);
        var lab = await OpenLabTaskAsync(c, 1);
        var visit = (await OpenTaskOrNullAsync(c, 1, VisitKind))!.Value;

        await PutSourceAsync(c, PatientResource("pt-1b", No(1), "架空　別人")); // 同じ番号の患者が2人になり、どちらか決められない
        await RunAsync(c);

        var list = await ListTasksAsync(c, c.NurseA);
        var row = Assert.Single(list[NeedsCheckField]!.AsArray())!;
        Assert.Equal(No(1), (string?)row["patientKey"]!["value"]);
        var open = row["openTasks"]!.AsArray().Select(t => ((string)t!["kind"]!, Guid.Parse((string)t["taskId"]!))).Order().ToList();
        Assert.Equal([(LabKind, lab), (VisitKind, visit)], open);
        Assert.False(row.AsObject().ContainsKey("openTaskId"), "1つしか指せない古い項目が残っている（もう一方の作業が見えなくなる）");
        Assert.Equal("unreadable", (await MarksAsync(lab)).State);
        Assert.Equal("unreadable", (await MarksAsync(visit)).State);
        Assert.Equal(1, await Count("SELECT unreadable_count FROM care.extraction_run WHERE tenant_id=@t ORDER BY run_at DESC LIMIT 1", ("t", c.Tenant.Id))); // 種類で分けず1回だけ数える
    }

    // ======================= LM-7 拾い直し =======================

    [Fact]
    [Trait("Req", "LM-7")]
    [Trait("Hazard", "HZ-224")]
    public async Task LM7_a_task_closed_as_done_suppresses_the_same_order_shows_it_as_still_matching_and_lets_another_order_through()
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        await AddWithOverdueOrderAsync(c, 1, 20);
        var later = Today().AddDays(-10);
        await PutSourceAsync(c, OrderResource("so-1b", 1, later, later)); // あと4日で当たる別の指示
        await RunAsync(c);
        var first = await OpenLabTaskAsync(c, 1);
        await AssertReasonOrdersAsync(first, "so-1a");
        await CloseOkAsync(c, first, 1, "other");

        var run = await RunAsync(c);

        Assert.Empty(await OpenNumbersAsync(c));
        Assert.Equal(1, (int)run["labSuppressedCount"]!);
        Assert.Equal(first, await StillMatchingLabAsync(c, 1));
        var still = Assert.Single((await ListTasksAsync(c, c.NurseA))[StillMatchingField]!.AsArray())!;
        Assert.Equal((LabKind, first), ((string)still["kind"]!, Guid.Parse((string)still["closedTaskId"]!)));

        AdvanceDays(4);
        await RunAsync(c);
        var second = await OpenLabTaskAsync(c, 1);
        await AssertReasonOrdersAsync(second, "so-1b"); // 片付いた指示は理由に入れない
        Assert.Null(await StillMatchingLabAsync(c, 1)); // 開いた作業ができたら「閉じた後も」には出ない
        Assert.Equal(0, (await MarksAsync(second)).Uncovered); // 片付いた指示は「理由の外の漏れ」に数えない
        Assert.Equal("settled", (string?)OrderByBasis(await DetailAsync(c, second), Today().AddDays(-24))["coverage"]);
    }

    [Theory]
    [InlineData("cancelled-task")]
    [InlineData("retraction-after-close")]
    [InlineData("result-unlinked-after-lab-resolved")]
    [Trait("Req", "LM-7")]
    [Trait("Hazard", "HZ-203")]
    public async Task LM7_the_same_order_is_picked_again_when_the_close_no_longer_settles_it(string how)
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        var order = await AddWithOverdueOrderAsync(c, 1, 20);
        await RunAsync(c);
        var first = await OpenLabTaskAsync(c, 1);
        Assert.Equal(HttpStatusCode.Created, (await ContactAsync(c, first, No(1), c.NurseA)).StatusCode);
        switch (how)
        {
            case "cancelled-task":
                Assert.Equal(HttpStatusCode.OK, (await CancelTaskAsync(c, first, No(1), c.NurseA)).StatusCode);
                break;
            case "retraction-after-close":
                await CloseOkAsync(c, first, 1);
                await RunAsync(c);
                Assert.Empty(await OpenNumbersAsync(c)); // 印の前は片付いたまま
                await RetractAsync(c, first, 1);
                break;
            default:
                await PutSourceAsync(c, ReportResource("dr-1", 1, order, Today()));
                await RunAsync(c);
                await CloseOkAsync(c, first, 1, "lab_resolved");
                await RunAsync(c);
                Assert.Empty(await OpenNumbersAsync(c));
                Assert.Null(await StillMatchingLabAsync(c, 1)); // 結果があるので当たっていない
                await PutSourceAsync(c, ReportResource("dr-1", 1, null, Today())); // 指示への結び付けが取り消された
                break;
        }

        await RunAsync(c);

        var second = await OpenLabTaskAsync(c, 1);
        Assert.NotEqual(first, second);
        await AssertReasonOrdersAsync(second, order);
    }

    private async Task RetractAsync(Ctx c, Guid task, int n)
    {
        Clock.Advance(TimeSpan.FromSeconds(1));
        var attempt = (Guid)(await Db("SELECT id FROM care.contact_attempt WHERE task_id=@i AND entry_kind='attempt'", ("i", task)))!;
        var response = await (await As(c.NurseA)).PostAsync($"{Care}/tasks/{task}/contacts/{attempt}/retraction", new JsonObject
        {
            ["patientKey"] = Key(No(n)), ["clientRequestId"] = Guid.NewGuid().ToString(), ["reason"] = "別の患者に電話していた",
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Theory]
    [InlineData("cancelled", 1)]
    [InlineData("noshow", 1)]
    [InlineData("entered-in-error", 1)]
    [InlineData(null, 5 + 14)]
    [Trait("Req", "LM-7")]
    [Trait("Hazard", "HZ-203")]
    public async Task LM7_an_order_closed_with_a_booking_is_picked_again_when_the_booking_is_lost_or_14_days_after_its_day_without_a_result(string? lostAs, int pickedAfterDays)
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        var order = await AddWithOverdueOrderAsync(c, 1, 20);
        var booked = Today().AddDays(5);
        await PutSourceAsync(c, AppointmentResource("ap-1", Pt(1), "booked", booked));
        await RunAsync(c);
        var first = await OpenLabTaskAsync(c, 1);
        var reference = (string)Assert.Single((await DetailAsync(c, first))["appointments"]!.AsArray())!["appointmentRef"]!;
        await CloseOkAsync(c, first, 1, "appointment_booked", reference);

        AdvanceDays(pickedAfterDays - 1);
        await RunAsync(c);
        Assert.Empty(await OpenNumbersAsync(c)); // 予約が生きていて、予約の日から14日たっていない間は片付いている
        Assert.Equal(first, await StillMatchingLabAsync(c, 1));

        AdvanceDays(1);
        if (lostAs is not null) await PutSourceAsync(c, AppointmentResource("ap-1", Pt(1), lostAs, booked, cancelReason: lostAs == "cancelled" ? "患者の都合" : null));
        await RunAsync(c);
        await AssertReasonOrdersAsync(await OpenLabTaskAsync(c, 1), order);
        Assert.Null(await StillMatchingLabAsync(c, 1));
    }

    [Fact]
    [Trait("Req", "LM-7")]
    public async Task LM7_the_repick_days_setting_reopens_a_done_order_on_that_day_and_not_before()
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        await SetDaysAsync(c, "care.extraction.repick_after_close_days", 10);
        await AddWithOverdueOrderAsync(c, 1, 20);
        await RunAsync(c);
        await CloseOkAsync(c, await OpenLabTaskAsync(c, 1), 1);
        AdvanceDays(9);
        await RunAsync(c);
        Assert.Empty(await OpenNumbersAsync(c));
        AdvanceDays(1);
        await RunAsync(c);
        Assert.Equal([No(1)], await OpenNumbersAsync(c));
    }

    [Fact]
    [Trait("Req", "LM-7")]
    [Trait("Hazard", "HZ-224")]
    public async Task LM7_a_patient_enrolled_again_is_picked_again_and_the_still_matching_mark_never_points_to_the_previous_enrollment()
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        var order = await AddWithOverdueOrderAsync(c, 1, 20);
        await RunAsync(c);
        var first = await OpenLabTaskAsync(c, 1);
        await CloseAndEndOkAsync(c, first, 1);
        await RunAsync(c);
        Assert.Empty(await OpenNumbersAsync(c)); // 登録が終わっている間は拾わない

        Clock.Advance(TimeSpan.FromSeconds(1));
        await EnrollOkAsync(c, No(1));
        await RunAsync(c);
        var second = await OpenLabTaskAsync(c, 1);
        await AssertReasonOrdersAsync(second, order);
        Assert.Null(await StillMatchingLabAsync(c, 1));

        await CloseOkAsync(c, second, 1);
        await RunAsync(c);
        Assert.Equal(second, await StillMatchingLabAsync(c, 1)); // 前の登録の作業（first）ではない
        Assert.Equal(0, await Count("""
            SELECT count(*) FROM care.enrollment e JOIN care.task t ON t.tenant_id = e.tenant_id AND t.id = e.still_matching_closed_lab_task_id
            WHERE e.tenant_id=@t AND (t.enrollment_id <> e.id OR t.kind <> 'missed_lab_follow_up' OR t.status <> 'done')
            """, ("t", c.Tenant.Id)));
    }

    // ======================= LM-8 使っていない種類に触らない =======================

    [Fact]
    [Trait("Req", "LM-8")]
    [Trait("Hazard", "HZ-225")]
    public async Task LM8_an_extraction_that_uses_only_one_kind_leaves_the_tasks_and_still_matching_marks_of_the_other_kind_untouched()
    {
        var c = await SetUpCareAsync();
        await UseC2Async(c, 42);
        await UseLabAsync(c);
        await AddWithOverdueOrderAsync(c, 1, 50); // 両方の作業を開いたままにする
        await AddWithOverdueOrderAsync(c, 2, 50); // 両方の作業を閉じて「閉じた後も」に出す
        await RunAsync(c);
        await CloseOkAsync(c, await OpenLabTaskAsync(c, 2), 2);
        await CloseOkAsync(c, (await OpenTaskOrNullAsync(c, 2, VisitKind))!.Value, 2);
        await RunAsync(c);
        var lab = await OpenLabTaskAsync(c, 1);
        var visit = (await OpenTaskOrNullAsync(c, 1, VisitKind))!.Value;
        const string VisitStill = "SELECT coalesce(still_matching_closed_task_id::text,'-') FROM care.enrollment WHERE tenant_id=@t ORDER BY patient_key_value";
        const string LabStill = "SELECT coalesce(still_matching_closed_lab_task_id::text,'-') FROM care.enrollment WHERE tenant_id=@t ORDER BY patient_key_value";
        var (visitRow, labRow) = (await TaskRowAsync(visit), await TaskRowAsync(lab));
        var visitStill = await QueryAsync(VisitStill, ("t", c.Tenant.Id));
        var labStill = await QueryAsync(LabStill, ("t", c.Tenant.Id));
        Assert.NotEqual("-", visitStill[1]);
        Assert.NotEqual("-", labStill[1]);

        // 検査漏れだけを使う
        await SetDaysAsync(c, "care.extraction.since_last_visit_days", null);
        AdvanceDays(1);
        var labOnly = await RunAsync(c);
        Assert.Equal(visitRow, await TaskRowAsync(visit));
        Assert.Equal(visitStill, await QueryAsync(VisitStill, ("t", c.Tenant.Id)));
        Assert.Equal((0, 0, 0, 0), ((int)labOnly["createdCount"]!, (int)labOnly["alreadyOpenCount"]!, (int)labOnly["suppressedCount"]!, (int)labOnly["notMatchingCount"]!));
        Assert.Equal((1, 1), ((int)labOnly["labAlreadyOpenCount"]!, (int)labOnly["labSuppressedCount"]!));
        // 受診中断の作業を「受診を確かめた」で閉じられるようになっていない（HZ-225）
        await AssertOutcomeNotAllowedAsync(await CloseAsync(c, visit, No(1), c.NurseA, "visit_confirmed"));

        // 受診中断だけを使う
        labRow = await TaskRowAsync(lab);
        labStill = await QueryAsync(LabStill, ("t", c.Tenant.Id));
        await SetDaysAsync(c, "care.extraction.since_last_visit_days", 42);
        await UseLabAsync(c, null);
        AdvanceDays(1);
        var visitOnly = await RunAsync(c);
        Assert.Equal(labRow, await TaskRowAsync(lab));
        Assert.Equal(labStill, await QueryAsync(LabStill, ("t", c.Tenant.Id)));
        AssertNullField(visitOnly, "labOverdueDays");
        Assert.Equal((0, 0, 0, 0), ((int)visitOnly["labCreatedCount"]!, (int)visitOnly["labAlreadyOpenCount"]!, (int)visitOnly["labSuppressedCount"]!, (int)visitOnly["labNotMatchingCount"]!));
        Assert.Equal((1, 1), ((int)visitOnly["alreadyOpenCount"]!, (int)visitOnly["suppressedCount"]!));

        // 台帳の登録が終わった患者の印だけは、種類によらず付ける
        await EndEnrollmentOkAsync(c, 1);
        await RunAsync(c);
        Assert.Equal("out_of_scope", (await MarksAsync(lab)).State);
        Assert.Equal("out_of_scope", (await MarksAsync(visit)).State);
    }

    [Theory]
    [InlineData(false, "condition-not-in-use")]
    [InlineData(true, "setting-unreadable")]
    [Trait("Req", "LM-8")]
    public async Task LM8_when_the_condition_is_turned_off_or_unreadable_the_remaining_task_says_so_and_cannot_be_closed_as_resolved(bool broken, string reason)
    {
        var c = await SetUpCareAsync();
        await UseC2Async(c, 42);
        await UseLabAsync(c);
        var order = await AddWithOverdueOrderAsync(c, 1, 20);
        await RunAsync(c);
        var task = await OpenLabTaskAsync(c, 1);
        await PutSourceAsync(c, ReportResource("dr-1", 1, order, Today()));
        await RunAsync(c);
        Assert.Equal(new Marks("no_longer_matching", true, 0), await MarksAsync(task));
        var markedOn = Today();

        if (broken) await Db("UPDATE care.setting SET value='{\"days\": 99999}'::jsonb WHERE tenant_id=@t AND key=@k", ("t", c.Tenant.Id), ("k", LabDays));
        else await UseLabAsync(c, null);
        AdvanceDays(3);
        await RunAsync(c);

        var detail = await DetailAsync(c, task);
        Assert.False((bool)detail["labReadable"]!);
        Assert.Equal(reason, (string?)detail["labUnreadableReason"]);
        AssertNullField(detail, "labOrders");
        AssertNullField(detail, "resultsWithoutOrderCount");
        Assert.Equal(D(markedOn), (string?)detail["matchStateAsOf"]); // 印は、付けた抽出の日のまま
        Assert.Equal(D(markedOn), (string?)RowOf(await ListTasksAsync(c, c.NurseA), task)["matchStateAsOf"]);
        Assert.True((bool)detail["labReasonsResolved"]!);

        await AssertOutcomeNotAllowedAsync(await CloseAsync(c, task, No(1), c.NurseA, "lab_resolved"));
        Assert.Equal("open", await TaskStatusAsync(c, task));
        await CloseOkAsync(c, task, 1, "other"); // その他とメモでは閉じられる（5.5）
    }

    // ======================= LM-12 失敗 =======================

    [Fact]
    [Trait("Req", "LM-12")]
    [Trait("Hazard", "HZ-229")]
    public async Task LM12_when_the_source_fails_at_any_point_of_the_reads_nothing_changes_for_either_kind_and_one_failed_run_is_kept()
    {
        var c = await SetUpCareAsync();
        await UseC2Async(c, 42);
        await UseLabAsync(c);
        var order = await AddWithOverdueOrderAsync(c, 1, 50);
        await AddWithOverdueOrderAsync(c, 2, 50);
        await RunAsync(c);
        // 成功すれば、作業の印（1）と新しい作業（3）で必ず変わる状態にしておく
        await PutSourceAsync(c, ReportResource("dr-1", 1, order, Today()));
        await AddWithOverdueOrderAsync(c, 3, 50);
        var before = await SnapshotAsync(c);

        var failed = 0;
        for (var n = 0; ; n++)
        {
            Assert.True(n < 200, "200回読んでも抽出が終わらない");
            await SetFailAfterAsync(c, n);
            Clock.Advance(TimeSpan.FromSeconds(1));
            var response = await ExtractAsync(c);
            if (response.StatusCode == HttpStatusCode.OK) break;
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            failed++;
            Assert.True(before == await SnapshotAsync(c), $"{n} 回目の読みの後の失敗で、行が変わった");
            Assert.Equal("source_failed", await Db("SELECT outcome FROM care.extraction_run WHERE tenant_id=@t ORDER BY run_at DESC LIMIT 1", ("t", c.Tenant.Id)));
            Assert.Equal(0, await Count("SELECT lab_created_count + lab_already_open_count + lab_suppressed_count + lab_not_matching_count FROM care.extraction_run WHERE tenant_id=@t ORDER BY run_at DESC LIMIT 1", ("t", c.Tenant.Id)));
        }

        Assert.Equal(failed, await Count("SELECT count(*) FROM care.extraction_run WHERE tenant_id=@t AND outcome='source_failed'", ("t", c.Tenant.Id)));
        Assert.NotEqual(before, await SnapshotAsync(c)); // 対照：失敗しなければ変わる

        // 検査の読みの失敗も上の繰り返しに含まれていたことの確かめ：検査漏れを使わなければ、必要な読みの回数が減る
        await UseLabAsync(c, null);
        await SetFailAfterAsync(c, failed - 1);
        await RunAsync(c);
    }

    private async Task SetFailAfterAsync(Ctx c, int reads) =>
        Assert.True((await (await As(c.NurseA)).SendAsync(HttpMethod.Put, DevSourceAvailability, new JsonObject { ["available"] = true, ["failAfterReads"] = reads })).IsSuccessStatusCode);

    [Fact]
    [Trait("Req", "LM-12")]
    public async Task LM12_a_malformed_lab_record_of_one_patient_is_listed_for_checking_and_does_not_stop_the_other_patients()
    {
        var c = await SetUpCareAsync();
        await UseC2Async(c, 42);
        await UseLabAsync(c);
        await AddWithOverdueOrderAsync(c, 1, 50);
        var broken = OrderResource("so-2", 2, Today().AddDays(-50), null, "enc-2");
        broken["occurrencePeriod"] = new JsonObject { ["start"] = D(Today().AddDays(-50)) }; // 日時以外の形（4.4）
        await AddAsync(c, 2, VisitResource("enc-2", 2, Today().AddDays(-50)), broken);

        await RunAsync(c);

        Assert.Equal([No(1)], await OpenNumbersAsync(c));
        Assert.Equal([No(1)], await OpenNumbersAsync(c, VisitKind)); // 崩れた患者は、両方の種類とも判定しない
        var row = Assert.Single((await ListTasksAsync(c, c.NurseA))[NeedsCheckField]!.AsArray())!;
        Assert.Equal((No(2), "malformed"), ((string)row["patientKey"]!["value"]!, (string)row["state"]!));
    }

    // ======================= 二重に動かしたとき（失敗の場合の5項目） =======================

    [Fact]
    [Trait("Req", "LM-6")]
    public async Task Two_extractions_in_a_row_or_at_the_same_time_never_open_a_second_missed_lab_task()
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        await AddWithOverdueOrderAsync(c, 1, 20);
        _ = await As(c.NurseB); // 先にログインしておく（同時に動かすのは抽出だけ）
        var both = await Task.WhenAll(ExtractAsync(c, c.NurseA), ExtractAsync(c, c.NurseB));
        Assert.Contains(both, r => r.StatusCode == HttpStatusCode.OK);
        Assert.All(both, r => Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict, ((int)r.StatusCode).ToString(CultureInfo.InvariantCulture)));
        await RunAsync(c);
        Assert.Equal(1, await LabTaskCountAsync(c, 1));
    }
}
