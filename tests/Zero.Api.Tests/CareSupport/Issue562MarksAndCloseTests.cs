using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 検査漏れの抽出（#562）の受入試験：作業の印と閉じ方（LM-9）、患者の照合（LM-10 のうち書き込みと詳細）、開示と設定（LM-11）、
/// 「閉じた後」の画面の文が実際と合うこと（設計メモ 12.11 の API の試験）。実装前の受入テスト。土台と推測は <see cref="Issue562Base"/>。
/// </summary>
[Trait("Issue", "562")]
[Trait("Status", "Pending")]
public sealed class Issue562MarksAndCloseTests : Issue562Base
{
    // ======================= LM-9 印 =======================

    [Fact]
    [Trait("Req", "LM-9")]
    public async Task LM9_a_task_with_two_orders_stays_matching_until_both_are_resolved_and_then_can_be_closed_as_resolved()
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        var d0 = Today();
        await AddAsync(c, 1,
            OrderResource("so-1", 1, d0.AddDays(-20), d0.AddDays(-20)),
            OrderResource("so-2", 1, d0.AddDays(-30), d0.AddDays(-30)));
        await RunAsync(c);
        var task = await OpenLabTaskAsync(c, 1);
        await AssertReasonOrdersAsync(task, "so-2", "so-1"); // 基準の日の古い順
        Assert.Equal(new Marks("matching", false, 0), await MarksAsync(task));

        await PutSourceAsync(c, ReportResource("dr-1", 1, "so-1", d0.AddDays(-20)));
        await RunAsync(c);
        Assert.Equal(new Marks("matching", false, 0), await MarksAsync(task));
        await AssertOutcomeNotAllowedAsync(await CloseAsync(c, task, No(1), c.NurseA, "lab_resolved"));
        var detail = await DetailAsync(c, task);
        var linked = OrderByBasis(detail, d0.AddDays(-20));
        Assert.Equal(("result_linked", "in_task", D(d0.AddDays(-20))), ((string)linked["state"]!, (string)linked["coverage"]!, (string)linked["linkedCollectedOn"]!));
        var open = OrderByBasis(detail, d0.AddDays(-30));
        Assert.Equal(("no_result", "in_task", D(d0.AddDays(-30)), "dated", 30), ((string)open["state"]!, (string)open["coverage"]!, (string)open["orderedOn"]!, (string)open["due"]!, (int)open["elapsedDays"]!));
        AssertNullField(open, "linkedCollectedOn");

        // もう1つは指示が取り消された。「結果がある」と「指示が終わった」が混ざっても、すべて済んだ
        await PutSourceAsync(c, OrderResource("so-2", 1, d0.AddDays(-30), d0.AddDays(-30), status: "revoked"));
        await RunAsync(c);
        Assert.Equal(new Marks("no_longer_matching", true, 0), await MarksAsync(task));
        Assert.Equal("order_ended", (string?)OrderByBasis(await DetailAsync(c, task), d0.AddDays(-30))["state"]);
        await CloseOkAsync(c, task, 1, "lab_resolved");
        var row = JsonNode.Parse(await TaskRowAsync(task))!;
        Assert.Equal(("done", "lab_resolved", true), ((string)row["status"]!, (string)row["outcome"]!, (bool)row["lab_reasons_resolved"]!)); // 確かめた印が閉じた行に残る
    }

    [Theory]
    [InlineData("basis-visit-cancelled")]
    [InlineData("threshold-extended")]
    [Trait("Req", "LM-9")]
    [Trait("Hazard", "HZ-223")]
    public async Task LM9_a_task_that_dropped_out_of_the_condition_without_a_result_cannot_be_closed_as_resolved_and_is_picked_again_after_cancelling(string how)
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        var d0 = Today();
        await AddAsync(c, 1, VisitResource("enc-1", 1, d0.AddDays(-30)), OrderResource("so-1", 1, d0.AddDays(-30), null, "enc-1"), VisitResource("enc-1b", 1, d0.AddDays(-20)));
        await RunAsync(c);
        var task = await OpenLabTaskAsync(c, 1);

        if (how == "basis-visit-cancelled") await PutSourceAsync(c, VisitResource("enc-1b", 1, d0.AddDays(-20), "cancelled"));
        else await UseLabAsync(c, 30);
        await RunAsync(c);

        Assert.Equal(new Marks("no_longer_matching", false, 0), await MarksAsync(task));
        var detail = await DetailAsync(c, task);
        Assert.False((bool)detail["labReasonsResolved"]!);
        Assert.Contains("結果のないものがある", (string?)detail["matchStateText"] ?? "", StringComparison.Ordinal);
        var order = Assert.Single(LabOrdersOf(detail));
        Assert.Equal("no_result", (string?)order["state"]);
        if (how == "basis-visit-cancelled") AssertNullField(order, "basisDate"); // 指示の後に受診が1つもなくなった
        else Assert.Equal(D(d0.AddDays(-20)), (string?)order["basisDate"]);

        await AssertOutcomeNotAllowedAsync(await CloseAsync(c, task, No(1), c.NurseA, "lab_resolved"));
        Assert.Equal("open", await TaskStatusAsync(c, task));
        Assert.Equal(HttpStatusCode.OK, (await CancelTaskAsync(c, task, No(1), c.NurseA)).StatusCode);
        await RunAsync(c);
        Assert.Empty(await OpenNumbersAsync(c));

        // また当たれば、取り消した作業の指示も拾い直す
        if (how == "basis-visit-cancelled") await PutSourceAsync(c, VisitResource("enc-1c", 1, d0.AddDays(-18)));
        else await UseLabAsync(c, 14);
        await RunAsync(c);
        await AssertReasonOrdersAsync(await OpenLabTaskAsync(c, 1), "so-1");
    }

    [Fact]
    [Trait("Req", "LM-9")]
    [Trait("Hazard", "HZ-223")]
    public async Task LM9_one_order_with_a_result_and_one_that_dropped_out_without_a_result_is_not_resolved()
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        var d0 = Today();
        await AddAsync(c, 1, OrderResource("so-1", 1, d0.AddDays(-40), d0.AddDays(-40)), OrderResource("so-2", 1, d0.AddDays(-20), d0.AddDays(-20)));
        await RunAsync(c);
        var task = await OpenLabTaskAsync(c, 1);
        await PutSourceAsync(c, ReportResource("dr-1", 1, "so-1", d0));
        await UseLabAsync(c, 30);
        await RunAsync(c);
        Assert.Equal(new Marks("no_longer_matching", false, 0), await MarksAsync(task));
        await AssertOutcomeNotAllowedAsync(await CloseAsync(c, task, No(1), c.NurseA, "lab_resolved"));
    }

    /// <summary>「読めない」と「結果がある」を取り違えないこと：遡る期間の外に出た理由の指示は、読めても読めなくても「確かめられない」（5.4。臨床安全の申し送り R3）。</summary>
    [Theory]
    [InlineData(400, "読めた中にない")] // 確定も検査の日も400日前。翌日は、どちらの読みにも入らない
    [InlineData(398, "確定した日は中なので読める")] // 検査の日だけが400日前。翌日も、確定した日の読みには入る
    [Trait("Req", "LM-9")]
    [Trait("Hazard", "HZ-223")]
    public async Task LM9_a_reason_order_that_left_the_400_days_is_shown_as_unknown_and_never_as_no_longer_matching(int finalizedDaysAgo, string why)
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        var d0 = Today();
        await AddAsync(c, 1, OrderResource("so-1", 1, d0.AddDays(-finalizedDaysAgo), d0.AddDays(-400)));
        await RunAsync(c);
        var task = await OpenLabTaskAsync(c, 1);

        AdvanceDays(1);
        await RunAsync(c);

        Assert.True(new Marks("matching", false, 0) == await MarksAsync(task), $"{why}：{await MarksAsync(task)}");
        var order = Assert.Single(LabOrdersOf(await DetailAsync(c, task)));
        Assert.Equal(("unknown", "in_task", D(d0.AddDays(-400))), ((string)order["state"]!, (string)order["coverage"]!, (string)order["basisDate"]!)); // 基準の日は、拾った理由に保存した日
        foreach (var field in new[] { "orderedOn", "due", "elapsedDays" }) AssertNullField(order, field);
        await AssertOutcomeNotAllowedAsync(await CloseAsync(c, task, No(1), c.NurseA, "lab_resolved"));
        await CloseOkAsync(c, task, 1, "other"); // 本体で確かめてから、その他とメモで閉じる
    }

    // ======================= LM-9 理由の外の漏れ =======================

    [Fact]
    [Trait("Req", "LM-9")]
    [Trait("Hazard", "HZ-224")]
    public async Task LM9_an_order_that_became_overdue_after_the_task_is_counted_and_shown_and_is_picked_after_the_task_is_closed()
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        var d0 = Today();
        await AddAsync(c, 1, OrderResource("so-1", 1, d0.AddDays(-20), d0.AddDays(-20)), OrderResource("so-2", 1, d0.AddDays(-10), d0.AddDays(-10)));
        await RunAsync(c);
        var task = await OpenLabTaskAsync(c, 1);
        await AssertReasonOrdersAsync(task, "so-1");
        Assert.Equal(0, (await MarksAsync(task)).Uncovered);

        await PutSourceAsync(c, ReportResource("dr-1", 1, "so-1", d0));
        AdvanceDays(4);
        await RunAsync(c);

        Assert.Equal(new Marks("no_longer_matching", true, 1), await MarksAsync(task));
        await AssertReasonOrdersAsync(task, "so-1"); // 理由には足さない
        foreach (var body in new[] { RowOf(await ListTasksAsync(c, c.NurseA), task), await DetailAsync(c, task) })
        {
            Assert.Equal(1, (int)body["uncoveredOrderCount"]!);
            Assert.True((bool)body["labReasonsResolved"]!);
            var text = Squeeze((string?)body["matchStateText"]);
            Assert.Contains("すべて結果が結び付いたか、取り消された", text, StringComparison.Ordinal);
            Assert.Contains("この作業の理由にない、結果のない指示がほかに1件ある", text, StringComparison.Ordinal);
        }

        Assert.Equal("uncovered", (string?)OrderByBasis(await DetailAsync(c, task), d0.AddDays(-10))["coverage"]);

        // 読めない抽出では、最後に確かめた数を残し、そうと分かる文にする
        await PutSourceAsync(c, PatientResource("pt-1b", No(1), "架空　別人"));
        await RunAsync(c);
        Assert.Equal(new Marks("unreadable", false, 1), await MarksAsync(task));
        Assert.Contains("最後に確かめたときは、この作業の理由にない、結果のない指示がほかに1件あった",
            Squeeze((string?)RowOf(await ListTasksAsync(c, c.NurseA), task)["matchStateText"]), StringComparison.Ordinal);
        await PutSourceAsync(c, PatientResource("pt-1b", "P-9999", "架空　別人"));
        await RunAsync(c);

        await CloseOkAsync(c, task, 1, "lab_resolved");
        await RunAsync(c);
        await AssertReasonOrdersAsync(await OpenLabTaskAsync(c, 1), "so-2");
    }

    /// <summary>空白（全角も）を除く。文の言い回しは決まっているが、数の前後の空白は決まっていないため。</summary>
    private static string Squeeze(string? text) => string.Concat((text ?? "").Where(ch => !char.IsWhiteSpace(ch)));

    /// <summary>「片付いている」は、作業の登録でなく、患者のいま有効な登録で決める（5.2。臨床安全の申し送り R1）。</summary>
    [Fact]
    [Trait("Req", "LM-9")]
    [Trait("Hazard", "HZ-224")]
    public async Task LM9_an_order_settled_in_the_previous_enrollment_is_counted_outside_the_task_that_stayed_open_after_enrolling_again()
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        var d0 = Today();
        await AddAsync(c, 1, OrderResource("so-2", 1, d0.AddDays(-30), d0.AddDays(-30)), OrderResource("so-1", 1, d0.AddDays(-13), d0.AddDays(-13)));
        await RunAsync(c);
        await CloseOkAsync(c, await OpenLabTaskAsync(c, 1), 1); // so-2 を、前の登録で「その他」で片付ける
        AdvanceDays(1);
        await RunAsync(c);
        var kept = await OpenLabTaskAsync(c, 1);
        await AssertReasonOrdersAsync(kept, "so-1");
        Assert.Equal(0, (await MarksAsync(kept)).Uncovered); // 同じ登録の間は片付いている

        await EndEnrollmentOkAsync(c, 1);
        Clock.Advance(TimeSpan.FromSeconds(1));
        await EnrollOkAsync(c, No(1));
        await RunAsync(c);

        Assert.Equal(kept, await OpenLabTaskAsync(c, 1)); // 開いた作業は2つにならない
        Assert.Equal(1, (await MarksAsync(kept)).Uncovered);
        Assert.Equal("uncovered", (string?)OrderByBasis(await DetailAsync(c, kept), d0.AddDays(-30))["coverage"]);

        await CloseOkAsync(c, kept, 1);
        await RunAsync(c);
        var next = await OpenLabTaskAsync(c, 1);
        await AssertReasonOrdersAsync(next, "so-2", "so-1"); // 新しい登録では、前の登録で対応済みにした2つとも一度は拾い直す（5.3）
        Assert.Null(await StillMatchingLabAsync(c, 1));
    }

    [Fact]
    [Trait("Req", "LM-9")]
    [Trait("Hazard", "HZ-231")]
    public async Task LM9_after_the_enrollment_ended_the_detail_of_the_open_task_still_shows_the_orders_of_the_task_and_the_orders_outside_it()
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        var d0 = Today();
        await AddAsync(c, 1, OrderResource("so-1", 1, d0.AddDays(-20), d0.AddDays(-20)));
        await RunAsync(c);
        var task = await OpenLabTaskAsync(c, 1);
        await PutSourceAsync(c, OrderResource("so-2", 1, d0.AddDays(-16), d0.AddDays(-16)));
        await EndEnrollmentOkAsync(c, 1);
        await RunAsync(c);

        var detail = await DetailAsync(c, task);
        Assert.NotEqual("active", (string?)detail["enrollment"]!["status"]);
        Assert.True((bool)detail["labReadable"]!);
        Assert.Equal("in_task", (string?)OrderByBasis(detail, d0.AddDays(-20))["coverage"]);
        Assert.Equal("uncovered", (string?)OrderByBasis(detail, d0.AddDays(-16))["coverage"]);

        // 閉じた作業では、理由の指示だけを載せる
        await CloseOkAsync(c, task, 1);
        Assert.Equal(D(d0.AddDays(-20)), (string?)Assert.Single(LabOrdersOf(await DetailAsync(c, task)))["basisDate"]);
    }

    // ======================= LM-9 閉じ方 =======================

    [Fact]
    [Trait("Req", "LM-9")]
    [Trait("Hazard", "HZ-230")]
    public async Task LM9_an_outcome_of_the_other_kind_is_rejected_with_422_and_changes_nothing()
    {
        var c = await SetUpCareAsync();
        await UseC2Async(c, 42);
        await UseLabAsync(c);
        var order = await AddWithOverdueOrderAsync(c, 1, 50);
        await RunAsync(c);
        var lab = await OpenLabTaskAsync(c, 1);
        var visit = (await OpenTaskOrNullAsync(c, 1, VisitKind))!.Value;
        // 両方の作業を「当たらなくなった」にする（印が付いていても、種類の違う閉じ方は通さない）
        await PutSourceAsync(c, ReportResource("dr-1", 1, order, Today()), VisitResource("enc-now", 1, Today()));
        await RunAsync(c);
        Assert.Equal("no_longer_matching", (await MarksAsync(lab)).State);
        Assert.Equal("no_longer_matching", (await MarksAsync(visit)).State);
        var before = await SnapshotAsync(c);

        await AssertOutcomeNotAllowedAsync(await CloseAsync(c, lab, No(1), c.NurseA, "visit_confirmed"));
        await AssertOutcomeNotAllowedAsync(await CloseAsync(c, visit, No(1), c.NurseA, "lab_resolved"));

        Assert.Equal(before, await SnapshotAsync(c));
        await CloseOkAsync(c, visit, 1, "visit_confirmed"); // 今までの閉じ方は変わらない
        await CloseOkAsync(c, lab, 1, "lab_resolved");
    }

    [Fact]
    [Trait("Req", "LM-9")]
    public async Task Closing_the_same_task_twice_or_with_an_old_version_is_rejected_and_keeps_the_first_close()
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        await AddWithOverdueOrderAsync(c, 1, 20);
        await RunAsync(c);
        var task = await OpenLabTaskAsync(c, 1);
        var version = await TaskVersionAsync(c, task);
        Assert.Equal(HttpStatusCode.Created, (await ContactAsync(c, task, No(1), c.NurseB)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await AssignAsync(c, task, No(1), c.NurseB, c.NurseB)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await CloseAsync(c, task, No(1), c.NurseA, "other", expectedVersion: version)).StatusCode);
        await CloseOkAsync(c, task, 1, "unreachable");
        var closed = await TaskRowAsync(task);
        Assert.Equal(HttpStatusCode.Conflict, (await CloseAsync(c, task, No(1), c.NurseA, "other")).StatusCode);
        await RunAsync(c);
        Assert.Equal(closed, await TaskRowAsync(task)); // 抽出も、閉じた作業を書き換えない
    }

    // ======================= LM-10 患者の照合 =======================

    [Fact]
    [Trait("Req", "LM-10")]
    [Trait("Hazard", "HZ-001")]
    public async Task LM10_every_write_to_a_missed_lab_task_with_another_patients_key_is_rejected_with_patient_mismatch_and_writes_nothing()
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        await AddWithOverdueOrderAsync(c, 1, 20);
        await AddWithOverdueOrderAsync(c, 2, 20);
        await RunAsync(c);
        var task = await OpenLabTaskAsync(c, 1);
        var version = await TaskVersionAsync(c, task);
        var before = await SnapshotAsync(c);
        const string Denied = "SELECT count(*) FROM audit.audit_entry WHERE tenant_id=@t AND outcome='denied'";
        var writes = new Func<Task<HttpResponseMessage>>[]
        {
            () => AssignAsync(c, task, No(2), c.NurseB, c.NurseA, version),
            () => ContactAsync(c, task, No(2), c.NurseA),
            () => CloseAsync(c, task, No(2), c.NurseA, expectedVersion: version),
            () => CancelTaskAsync(c, task, No(2), c.NurseA, expectedVersion: version),
        };
        foreach (var write in writes)
        {
            var denied = await Count(Denied, ("t", c.Tenant.Id));
            var response = await write();
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.EndsWith("patient-mismatch", await ProblemCodeAsync(response), StringComparison.Ordinal);
            Assert.True(await Count(Denied, ("t", c.Tenant.Id)) > denied, "拒否が監査に残っていない");
        }

        Assert.Equal(before, await SnapshotAsync(c));
    }

    [Fact]
    [Trait("Req", "LM-10")]
    [Trait("Hazard", "HZ-226")]
    public async Task LM10_a_report_of_another_patient_that_points_to_the_order_does_not_count_as_its_result()
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        var order = await AddWithOverdueOrderAsync(c, 1, 20);
        await AddWithOverdueOrderAsync(c, 2, 20);
        await PutSourceAsync(c, ReportResource("dr-2", 2, order, Today())); // 患者2の報告が、患者1の指示を指す
        await RunAsync(c);
        Assert.Equal([No(1), No(2)], await OpenNumbersAsync(c));
        Assert.Equal("no_result", (string?)Assert.Single(LabOrdersOf(await DetailAsync(c, await OpenLabTaskAsync(c, 1))))["state"]);
    }

    [Theory]
    [InlineData("deceased", "source-state")]
    [InlineData("inactive", "source-state")]
    [InlineData("identity-mismatch", "identity-mismatch")]
    [InlineData("source-unavailable", "source-unavailable")]
    [InlineData("deceased-and-condition-off", "condition-not-in-use")]
    [Trait("Req", "LM-10")]
    [Trait("Req", "LM-9")]
    public async Task LM10_the_detail_does_not_show_orders_of_a_patient_who_cannot_be_read_even_after_the_enrollment_ended(string how, string reason)
    {
        foreach (var ended in new[] { false, true })
        {
            var c = ended ? await SetUpCareAsync(TenantCode2, "架空第二クリニック", "b") : await SetUpCareAsync();
            await UseLabAsync(c);
            await AddWithOverdueOrderAsync(c, 1, 20);
            await RunAsync(c);
            var task = await OpenLabTaskAsync(c, 1);
            if (ended) await EndEnrollmentOkAsync(c, 1);
            switch (how)
            {
                case "deceased": await PutSourceAsync(c, PatientResource(Pt(1), No(1), deceased: true)); break;
                case "inactive": await PutSourceAsync(c, PatientResource(Pt(1), No(1), active: false)); break;
                case "identity-mismatch": await PutSourceAsync(c, PatientResource(Pt(1), No(1), "架空　別人", birth: "1990-01-01")); break;
                case "source-unavailable":
                    Assert.True((await (await As(c.NurseA)).SendAsync(HttpMethod.Put, DevSourceAvailability, new JsonObject { ["available"] = false })).IsSuccessStatusCode);
                    break;
                default:
                    await PutSourceAsync(c, PatientResource(Pt(1), No(1), deceased: true));
                    await UseLabAsync(c, null);
                    break;
            }

            var detail = await DetailAsync(c, task);
            Assert.False((bool)detail["labReadable"]!);
            Assert.True(reason == (string?)detail["labUnreadableReason"], $"登録{(ended ? "終了" : "中")}：理由が {(string?)detail["labUnreadableReason"]}");
            AssertNullField(detail, "labOrders");
            AssertNullField(detail, "resultsWithoutOrderCount");
            Assert.NotEmpty(detail["triggers"]!.AsArray()); // 拾った理由（保存した行）は出す
        }
    }

    [Fact]
    [Trait("Req", "LM-9")]
    [Trait("Hazard", "HZ-223")]
    public async Task LM9_reports_linked_to_the_patient_without_an_order_are_counted_separately_and_never_as_a_result_of_the_order()
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        await AddWithOverdueOrderAsync(c, 1, 20);
        await AddWithOverdueOrderAsync(c, 2, 20);
        await PutSourceAsync(c,
            ReportResource("dr-1", 1, null, Today().AddDays(-20)), // 確定した日に採った → 数える
            ReportResource("dr-1b", 1, null, Today().AddDays(-21))); // 指示より前 → 数えない
        await RunAsync(c);
        var detail = await DetailAsync(c, await OpenLabTaskAsync(c, 1));
        Assert.Equal("no_result", (string?)Assert.Single(LabOrdersOf(detail))["state"]);
        Assert.Equal(1, (int)detail["resultsWithoutOrderCount"]!);
        Assert.Equal(0, (int)(await DetailAsync(c, await OpenLabTaskAsync(c, 2)))["resultsWithoutOrderCount"]!); // 0件は 0。null（分からない）と分ける

        // 生きている指示がなければ報告を読まないので、数は分からない
        await PutSourceAsync(c, OrderResource("so-1a", 1, Today().AddDays(-20), Today().AddDays(-20), "enc-1a", "revoked"));
        AssertNullField(await DetailAsync(c, await OpenLabTaskAsync(c, 1)), "resultsWithoutOrderCount");
    }

    // ======================= 医療機関の分離・権限 =======================

    [Fact]
    [Trait("Req", "LM-10")]
    public async Task Another_tenant_cannot_see_or_change_a_missed_lab_task_and_gets_the_same_answer_as_for_a_task_that_does_not_exist()
    {
        var a = await SetUpCareAsync();
        var b = await SetUpCareAsync(TenantCode2, "架空第二クリニック", "b");
        await UseLabAsync(a);
        await UseLabAsync(b);
        await AddWithOverdueOrderAsync(a, 1, 20);
        await RunAsync(a);
        await RunAsync(b);
        var task = await OpenLabTaskAsync(a, 1);
        var before = await SnapshotAsync(a);
        var nurse = await As(b.NurseA);
        Assert.Equal(HttpStatusCode.NotFound, (await nurse.GetAsync($"{Care}/tasks/{task}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await nurse.GetAsync($"{Care}/tasks/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CloseAsync(b, task, No(1), b.NurseA, "lab_resolved", expectedVersion: 1)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CancelTaskAsync(b, task, No(1), b.NurseA, expectedVersion: 1)).StatusCode);
        Assert.DoesNotContain(No(1), RawText(await ListTasksAsync(b, b.NurseA)), StringComparison.Ordinal);
        Assert.Equal(before, await SnapshotAsync(a));
        Assert.Equal(0, await Count("SELECT count(*) FROM care.task WHERE tenant_id=@t", ("t", b.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "LM-11")]
    public async Task LM11_only_staff_who_may_change_clinical_rules_can_set_the_days_and_only_from_1_to_180()
    {
        var c = await SetUpCareAsync();
        static JsonObject Body(JsonNode value) => new() { ["value"] = value, ["useDefault"] = false, ["expectedRevision"] = 0, ["reason"] = "試験の設定" };
        var url = $"/api/settings/{LabDays}";
        foreach (var staff in new[] { c.NurseA, c.Clerk, c.Dietitian })
            Assert.Equal(HttpStatusCode.Forbidden, (await (await As(staff)).SendAsync(HttpMethod.Put, url, Body(new JsonObject { ["days"] = 14 }))).StatusCode);
        var admin = await As(c.Admin);
        foreach (var value in new[] { """{"days":0}""", """{"days":181}""", """{"days":-1}""", """{"days":14.5}""", """{"days":"14"}""", """{"days":null}""", """{}""", """{"off":false}""", """{"days":14,"off":true}""" })
        {
            var response = await admin.SendAsync(HttpMethod.Put, url, Body(JsonNode.Parse(value)!));
            Assert.True((int)response.StatusCode is 400 or 422, $"{value} が {(int)response.StatusCode}");
        }

        Assert.Equal(0, await Count("SELECT count(*) FROM care.setting WHERE tenant_id=@t AND key=@k", ("t", c.Tenant.Id), ("k", LabDays)));
        await UseLabAsync(c, 180);
        await UseLabAsync(c, 1);
        await UseLabAsync(c, null);
    }

    // ======================= LM-11 開示 =======================

    private async Task<(JsonNode Condition, List<string> Limitations)> ConditionsAsync(Ctx c)
    {
        var response = await (await As(c.NurseA)).GetAsync($"{Care}/conditions");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = (await JsonOf(response))!;
        var lab = body["conditions"]!.AsArray().SingleOrDefault(x => (string?)x!["kind"] == LabCondition);
        Assert.True(lab is not null, "条件の一覧に検査の結果なしがない");
        return (lab!, body["limitations"]!.AsArray().Select(l => Squeeze((string)l!)).ToList());
    }

    [Fact]
    [Trait("Req", "LM-11")]
    [Trait("Hazard", "HZ-227")]
    public async Task LM11_the_conditions_say_when_missed_labs_are_not_picked_and_list_every_kind_of_miss_that_cannot_be_picked()
    {
        var c = await SetUpCareAsync();
        await AddWithOverdueOrderAsync(c, 1, 20);

        // 既定：何も拾わない
        var (unused, off) = await ConditionsAsync(c);
        Assert.False((bool)unused["inUse"]!);
        Assert.Contains(off, l => l.Contains("検査の結果がない指示は拾っていない", StringComparison.Ordinal));
        Assert.Contains(off, l => l.Contains("何も拾わない", StringComparison.Ordinal)); // 3つとも使っていない
        await RunAsync(c);
        Assert.Empty(await OpenNumbersAsync(c));

        // 受診中断だけを使う：検査漏れを拾っていないことだけが出る
        await UseC2Async(c, 42);
        var (_, visitOnly) = await ConditionsAsync(c);
        Assert.Contains(visitOnly, l => l.Contains("検査の結果がない指示は拾っていない", StringComparison.Ordinal));
        Assert.DoesNotContain(visitOnly, l => l.Contains("何も拾わない", StringComparison.Ordinal));

        foreach (var (days, gap) in new[] { (14, 386), (180, 220) })
        {
            await UseLabAsync(c, days);
            var (used, on) = await ConditionsAsync(c);
            Assert.True((bool)used["inUse"]!);
            Assert.Equal(days, (int)used["days"]!);
            Assert.Contains($"検査の日から{days}日以上たっても、指示に結び付いた結果がない", Squeeze((string?)used["text"]), StringComparison.Ordinal);
            string[][] expected =
            [
                ["台帳に登録していない患者"],
                ["院内で行う検査"],
                ["次回の受診時", $"{gap}日"],
                ["一部の結果"],
                ["照合できなかった結果"],
                ["400日を過ぎた指示"],
                ["より前に採った"],
            ];
            foreach (var words in expected)
                Assert.True(on.Any(l => words.All(w => l.Contains(w, StringComparison.Ordinal))), $"{days}日：限界の文「{string.Join("・", words)}」がない");
            Assert.DoesNotContain(on, l => l.Contains("検査の結果がない指示は拾っていない", StringComparison.Ordinal));
        }

        // 設定が読めない：使っていないときとは別の文
        await Db("UPDATE care.setting SET value='{\"days\": 99999}'::jsonb WHERE tenant_id=@t AND key=@k", ("t", c.Tenant.Id), ("k", LabDays));
        var (broken, _) = await ConditionsAsync(c);
        Assert.False((bool)broken["inUse"]!);
        Assert.Contains("設定が読めない", (string?)broken["text"] ?? "", StringComparison.Ordinal);
        Assert.NotEqual((string?)unused["text"], (string?)broken["text"]);
        await RunAsync(c);
        Assert.Empty(await OpenNumbersAsync(c));
    }

    [Fact]
    [Trait("Req", "LM-11")]
    [Trait("Hazard", "HZ-223")]
    public async Task LM11_the_texts_of_a_missed_lab_task_never_use_the_words_of_a_missed_visit_and_the_stored_reason_does_not_change_with_the_setting()
    {
        var c = await SetUpCareAsync();
        await UseC2Async(c, 42);
        await UseLabAsync(c);
        await AddWithOverdueOrderAsync(c, 1, 50);
        await RunAsync(c);
        var lab = await OpenLabTaskAsync(c, 1);
        var visit = (await OpenTaskOrNullAsync(c, 1, VisitKind))!.Value;
        var visitTriggers = RawText((await DetailAsync(c, visit))["triggers"]!);

        await UseLabAsync(c, 20);
        await RunAsync(c);

        var reason = Assert.Single(await ReasonsAsync(lab));
        Assert.Equal((D(Today().AddDays(-50)), 14, 50), (reason.Basis, reason.Threshold, reason.Elapsed));
        var list = await ListTasksAsync(c, c.NurseA);
        foreach (var body in new[] { RowOf(list, lab), await DetailAsync(c, lab) })
        {
            var trigger = Squeeze(RawText(body["triggers"]!));
            Assert.Contains("50日たって、結び付いた結果がない（14日以上の条件）", trigger, StringComparison.Ordinal);
            var texts = trigger + Squeeze((string?)body["matchStateText"]);
            foreach (var word in new[] { "予定の日", "先の予定", "先の予約", "最後の受診", "検査をしていない", "検査を受けてください", "推奨" })
                Assert.DoesNotContain(word, texts, StringComparison.Ordinal);
        }

        Assert.Equal(visitTriggers, RawText((await DetailAsync(c, visit))["triggers"]!)); // 受診中断の文は変わらない
        foreach (var field in new[] { "uncoveredOrderCount", "labReasonsResolved" }) AssertNullField(RowOf(list, visit), field);

        await CloseOkAsync(c, lab, 1);
        await RunAsync(c);
        var still = Assert.Single((await ListTasksAsync(c, c.NurseA))[StillMatchingField]!.AsArray())!;
        Assert.Contains("対応済みにした指示に、まだ結び付いた結果がない", Squeeze((string?)still["text"]), StringComparison.Ordinal);

        var fhir = await (await As(c.NurseA)).GetAsync($"{Care}/tasks/{lab}/fhir");
        Assert.Equal(HttpStatusCode.OK, fhir.StatusCode);
        var fhirText = await fhir.Content.ReadAsStringAsync(Ct);
        Assert.Contains("missed-lab-follow-up", fhirText, StringComparison.Ordinal);
        Assert.DoesNotContain("missed-visit-follow-up", fhirText, StringComparison.Ordinal);
    }

    // ======================= 「閉じた後」の文が実際と合う（12.6・12.11。HZ-231） =======================

    [Theory]
    [InlineData("transferred-and-end", false)] // (1) 他院へ移った＋台帳も終える
    [InlineData("ended-then-other", false)] // (2) 台帳を先に終えてから、その他
    [InlineData("condition-off-then-other", false)] // (3) 条件を「使わない」に戻してから、その他
    [InlineData("other-while-enrolled", true)] // (4) 登録中のまま、その他
    [Trait("Req", "12.11")]
    [Trait("Hazard", "HZ-231")]
    public async Task HZ231_after_closing_the_remaining_order_is_picked_only_while_the_patient_is_enrolled_and_the_condition_is_in_use(string how, bool picked)
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        var d0 = Today();
        await AddAsync(c, 1, OrderResource("so-1", 1, d0.AddDays(-20), d0.AddDays(-20)), OrderResource("so-2", 1, d0.AddDays(-13), d0.AddDays(-13)));
        await RunAsync(c);
        var task = await OpenLabTaskAsync(c, 1);
        AdvanceDays(1);
        await RunAsync(c);
        Assert.Equal(1, (await MarksAsync(task)).Uncovered);

        switch (how)
        {
            case "transferred-and-end":
                await CloseAndEndOkAsync(c, task, 1);
                break;
            case "ended-then-other":
                await EndEnrollmentOkAsync(c, 1);
                await CloseOkAsync(c, task, 1);
                break;
            case "condition-off-then-other":
                await UseLabAsync(c, null);
                await CloseOkAsync(c, task, 1);
                break;
            default:
                await CloseOkAsync(c, task, 1);
                break;
        }

        await RunAsync(c);

        var still = (await ListTasksAsync(c, c.NurseA))[StillMatchingField]!.AsArray();
        Assert.Empty(still); // どの場合も「閉じた後も」には出ない
        if (!picked)
        {
            Assert.Empty(await OpenNumbersAsync(c));
            return;
        }

        var next = await OpenLabTaskAsync(c, 1);
        await AssertReasonOrdersAsync(next, "so-2");
        Assert.Equal("settled", (string?)OrderByBasis(await DetailAsync(c, next), d0.AddDays(-20))["coverage"]);
    }

    /// <summary>
    /// まだ受診がない指示だけの作業を閉じた後（12.6 の表）。「予約あり」なら、次の受診から設定の日数がたつと拾う。
    /// 対応済みのほかの閉じ方（その他）では、受診の後に条件に当たっても新しい作業にならず「閉じた後も」に出る（PR #1025 の臨床安全の R10）。
    /// </summary>
    [Theory]
    [InlineData("appointment_booked", true)]
    [InlineData("other", false)]
    [Trait("Req", "12.11")]
    [Trait("Hazard", "HZ-231")]
    public async Task HZ231_an_order_waiting_for_the_next_visit_is_picked_after_that_visit_only_when_the_task_was_closed_with_a_booking(string outcome, bool picked)
    {
        var c = await SetUpCareAsync();
        await UseLabAsync(c);
        var d0 = Today();
        await AddAsync(c, 1, VisitResource("enc-1", 1, d0.AddDays(-30)), OrderResource("so-1", 1, d0.AddDays(-30), null, "enc-1"), VisitResource("enc-1b", 1, d0.AddDays(-20)),
            AppointmentResource("ap-1", Pt(1), "booked", d0.AddDays(3)));
        await RunAsync(c);
        var task = await OpenLabTaskAsync(c, 1);
        await PutSourceAsync(c, VisitResource("enc-1b", 1, d0.AddDays(-20), "cancelled")); // 基準にした受付が取り消され、まだ受診がない指示になる
        await RunAsync(c);
        var detail = await DetailAsync(c, task);
        AssertNullField(Assert.Single(LabOrdersOf(detail)), "basisDate");
        var reference = (string)detail["appointments"]!.AsArray().Single()!["appointmentRef"]!;
        await CloseOkAsync(c, task, 1, outcome, outcome == "appointment_booked" ? reference : null);

        // 患者は来院しない。予約の日から14日たっても、作業も「閉じた後も」の行もできない
        AdvanceDays(3 + 14);
        await RunAsync(c);
        Assert.Empty(await OpenNumbersAsync(c));
        Assert.Null(await StillMatchingLabAsync(c, 1));

        // その後に受診し、結果のないまま14日たつ
        await PutSourceAsync(c, VisitResource("enc-1c", 1, Today()));
        AdvanceDays(14);
        await RunAsync(c);
        if (picked)
        {
            await AssertReasonOrdersAsync(await OpenLabTaskAsync(c, 1), "so-1");
            Assert.Null(await StillMatchingLabAsync(c, 1));
        }
        else
        {
            Assert.Empty(await OpenNumbersAsync(c));
            Assert.Equal(task, await StillMatchingLabAsync(c, 1));
        }
    }
}
