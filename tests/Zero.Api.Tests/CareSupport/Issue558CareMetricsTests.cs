using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 継続管理の指標の集計の口（#558、REQ-811・REQ-703・REQ-701。docs/specs/care-metrics.md 6・8節）。
/// 架空のデータを API で作り、時計を進めて、数・数から降りた一覧・認可と監査・医療機関の分離を確かめる。
/// </summary>
[Trait("Req", "REQ-811")]
public sealed class Issue558CareMetricsTests : Issue562Base
{
    private const string Metrics = $"{Care}/metrics";
    private const string MemoMark = "目印メモQ7ZK";

    private static readonly string[] ResponsePaths =
    [
        "period.from", "period.to", "period.endsToday", "computedAt",
        "enrollments.activeAtEnd", "enrollments.started", "enrollments.ended.total", "enrollments.ended.byReason[].reason",
        "enrollments.ended.byReason[].count", "enrollments.toCheckAtLastRun.count", "enrollments.toCheckAtLastRun.asOfDate",
        "runs.completed", "runs.noCondition", "runs.sourceFailed", "runs.daysCompleted", "runs.lastRunAt", "runs.lastCompletedAt",
        "conditions.before",
        .. ValuePaths("conditions.changes[]"), .. ValuePaths("conditions.atEnd"),
        "tasks[].kind", "tasks[].search.completed", "tasks[].search.daysCompleted", "tasks[].search.settingUnreadable",
        "tasks[].search.notInUse", "tasks[].search.lastCompletedAt", "tasks[].created.total",
        "tasks[].created.byConditions[].conditions[]", "tasks[].created.byConditions[].count",
        "tasks[].openAtEnd", "tasks[].neverAssignedAtEnd", "tasks[].neverContactedAtEnd",
        "tasks[].openAgeDays.count", "tasks[].openAgeDays.median", "tasks[].openAgeDays.max",
        "tasks[].done.total", "tasks[].done.byOutcome[].outcome", "tasks[].done.byOutcome[].count",
        "tasks[].cancelled.total", "tasks[].cancelled.byReason[].reason", "tasks[].cancelled.byReason[].count",
        "tasks[].daysToFirstAssignment.count", "tasks[].daysToFirstAssignment.none", "tasks[].daysToFirstAssignment.median", "tasks[].daysToFirstAssignment.max",
        "tasks[].daysToFirstContact.count", "tasks[].daysToFirstContact.none", "tasks[].daysToFirstContact.median", "tasks[].daysToFirstContact.max",
        "tasks[].daysToClose.count", "tasks[].daysToClose.median", "tasks[].daysToClose.max",
        "now.lastRun.runAt", "now.lastRun.result", "now.tasks[].kind", "now.tasks[].open", "now.tasks[].unassigned",
        "now.tasks[].stillMatchingAfterClose", "now.tasks[].lastCompletedAt",
        "now.byAssignee[].staffId", "now.byAssignee[].displayName", "now.byAssignee[].isCurrentUser",
        "now.byAssignee[].tasks[].kind", "now.byAssignee[].tasks[].open",
        "now.enrollmentsToCheck.count", "now.enrollmentsToCheck.lastCompletedAt",
    ];

    private static string[] ValuePaths(string prefix) =>
    [
        $"{prefix}.runAt", $"{prefix}.asOfDate",
        $"{prefix}.values.overdueDays", $"{prefix}.values.sinceLastVisitDays", $"{prefix}.values.labOverdueDays",
        $"{prefix}.values.nextVisitOverdueDays", $"{prefix}.values.earlyWindowDays", $"{prefix}.values.repickAfterCloseDays",
        $"{prefix}.values.visitClasses[]", $"{prefix}.values.failsafeSettingKeys[]",
    ];

    private static void Walk(JsonNode? node, string path, ISet<string> found)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (name, child) in o) Walk(child, path.Length == 0 ? name : $"{path}.{name}", found);
                break;
            case JsonArray a:
                // 空の並びは「path[]」だけを残す（同じ並びの中身がどこかにあれば、後で除く）。
                if (a.Count == 0) found.Add($"{path}[]");
                foreach (var child in a) Walk(child, $"{path}[]", found);
                break;
            default:
                found.Add(path);
                break;
        }
    }

    private async Task<JsonNode> MetricsAsync(Ctx c, string query = "", TestStaff? by = null)
    {
        var response = await (await As(by ?? c.NurseA)).GetAsync(query.Length == 0 ? Metrics : $"{Metrics}?{query}");
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"集計が {(int)response.StatusCode}：{await response.Content.ReadAsStringAsync(Ct)}");
        return (await JsonOf(response))!;
    }

    private static JsonNode TasksOf(JsonNode metrics, string kind) => metrics["tasks"]!.AsArray().Single(t => (string?)t!["kind"] == kind)!;

    private static JsonNode NowOf(JsonNode metrics, string kind) => metrics["now"]!["tasks"]!.AsArray().Single(t => (string?)t!["kind"] == kind)!;

    private static int N(JsonNode? node) => (int)node!;

    private static int CountOf(JsonNode list, string name, string value, string field) =>
        N(list.AsArray().Single(r => (string?)r![name] == value)![field]);

    private async Task<Guid> AttemptIdAsync(Ctx c, Guid task) =>
        (Guid)(await Db("SELECT id FROM care.contact_attempt WHERE tenant_id=@t AND task_id=@i ORDER BY recorded_at DESC LIMIT 1", ("t", c.Tenant.Id), ("i", task)))!;

    private static async Task SucceedAsync(Task<HttpResponseMessage> request)
    {
        var response = await request;
        Assert.True(response.IsSuccessStatusCode, $"操作が {(int)response.StatusCode}：{await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
    }

    private sealed record Month(Ctx C, Guid[] Tasks);

    /// <summary>
    /// 12月の架空の1か月を作る。受診中断の患者1〜4（1は担当つき）、検査の患者5・6、問題のない患者7（終える）、死亡の患者8（要確認）。
    /// 2 は誤記の印の付いた連絡の後に割当・連絡して閉じる、4 は取り消す、5 は閉じる。戻り値の作業は 1〜6 の順。
    /// </summary>
    private async Task<Month> BuildDecemberAsync()
    {
        var c = await SetUpCareAsync();
        await UseC2Async(c);
        await UseLabAsync(c);
        var old = Today().AddDays(-50);
        for (var n = 1; n <= 4; n++)
        {
            await PutSourceAsync(c, PatientResource(Pt(n), No(n), $"架空　患者{n}"), VisitResource($"enc-{n}", n, old));
            await EnrollOkAsync(c, No(n), primaryStaff: n == 1 ? c.NurseA.StaffId : null);
        }

        await AddWithOverdueOrderAsync(c, 5);
        await AddWithOverdueOrderAsync(c, 6);
        await AddAsync(c, 7, VisitResource("enc-7", 7, Today()));
        await AddAsync(c, 8, VisitResource("enc-8", 8, Today()));
        await PutSourceAsync(c, PatientResource(Pt(8), No(8), $"架空　患者8", deceased: true));
        await RunAsync(c);

        var tasks = new Guid[6];
        for (var n = 1; n <= 4; n++) tasks[n - 1] = (await OpenTaskOrNullAsync(c, n, VisitKind))!.Value;
        tasks[4] = await OpenLabTaskAsync(c, 5);
        tasks[5] = await OpenLabTaskAsync(c, 6);
        var created = Clock.GetUtcNow();

        AdvanceDays(1);
        await SucceedAsync(ContactAsync(c, tasks[1], No(2), c.NurseA, note: MemoMark));
        await SucceedAsync((await As(c.NurseA)).PostAsync($"{Care}/tasks/{tasks[1]}/contacts/{await AttemptIdAsync(c, tasks[1])}/retraction",
            new JsonObject { ["patientKey"] = Key(No(2)), ["clientRequestId"] = Guid.NewGuid().ToString(), ["reason"] = "別の患者の分（試験）" }));
        await SucceedAsync(CancelTaskAsync(c, tasks[3], No(4), c.NurseA));

        AdvanceDays(1);
        await SucceedAsync(AssignAsync(c, tasks[1], No(2), c.NurseB, c.NurseA, memo: MemoMark));
        await SucceedAsync(ContactAsync(c, tasks[1], No(2), c.NurseA, note: MemoMark));
        await SucceedAsync(ContactAsync(c, tasks[0], No(1), c.NurseA, attemptedAt: created.AddDays(-1), note: MemoMark));
        await CloseOkAsync(c, tasks[1], 2);
        await CloseOkAsync(c, tasks[4], 5);
        await EndEnrollmentOkAsync(c, 7);

        // 2027年1月5日。
        AdvanceDays(32);
        return new Month(c, tasks);
    }

    [Fact]
    [Trait("Hazard", "HZ-212")]
    public async Task MT1_MT10_架空の1か月の数が手で数えた値と一致し_患者も作業も出ない()
    {
        var (c, tasks) = await BuildDecemberAsync();
        var metrics = await MetricsAsync(c);

        Assert.Equal("2026-12-01", (string?)metrics["period"]!["from"]);
        Assert.Equal("2026-12-31", (string?)metrics["period"]!["to"]);
        Assert.False((bool)metrics["period"]!["endsToday"]!);
        Assert.Equal(7, N(metrics["enrollments"]!["activeAtEnd"]));
        Assert.Equal(8, N(metrics["enrollments"]!["started"]));
        Assert.Equal(1, N(metrics["enrollments"]!["ended"]!["total"]));
        Assert.Equal(1, CountOf(metrics["enrollments"]!["ended"]!["byReason"]!, "reason", "transferred", "count"));
        Assert.Equal(1, N(metrics["enrollments"]!["toCheckAtLastRun"]!["count"]));
        Assert.Equal("2026-12-02", (string?)metrics["enrollments"]!["toCheckAtLastRun"]!["asOfDate"]);
        Assert.Equal(1, N(metrics["runs"]!["completed"]));
        Assert.Equal(1, N(metrics["runs"]!["daysCompleted"]));

        var visit = TasksOf(metrics, VisitKind);
        Assert.Equal(4, N(visit["created"]!["total"]));
        var group = Assert.Single(visit["created"]!["byConditions"]!.AsArray())!;
        Assert.Equal("since_last_visit", (string?)group["conditions"]![0]);
        Assert.Equal(4, N(group["count"]));
        Assert.Equal(2, N(visit["openAtEnd"]));
        Assert.Equal(1, N(visit["neverAssignedAtEnd"]));
        Assert.Equal(1, N(visit["neverContactedAtEnd"]));
        Assert.Equal(29, (decimal)visit["openAgeDays"]!["median"]!);
        Assert.Equal(1, N(visit["done"]!["total"]));
        Assert.Equal(1, CountOf(visit["done"]!["byOutcome"]!, "outcome", "other", "count"));
        Assert.Equal(1, N(visit["cancelled"]!["total"]));
        Assert.Equal(1, CountOf(visit["cancelled"]!["byReason"]!, "reason", "created_in_error", "count"));
        // 閉じた作業（患者2）だけ：割当は2日後。誤記の印の付いた1日後の連絡は飛ばして2日後。
        foreach (var name in new[] { "daysToFirstAssignment", "daysToFirstContact", "daysToClose" })
        {
            Assert.Equal(1, N(visit[name]!["count"]));
            Assert.Equal(2, (decimal)visit[name]!["median"]!);
        }

        var lab = TasksOf(metrics, LabKind);
        Assert.Equal(2, N(lab["created"]!["total"]));
        Assert.Equal(1, N(lab["openAtEnd"]));
        Assert.Equal(1, N(lab["neverAssignedAtEnd"]));
        Assert.Equal(1, N(lab["neverContactedAtEnd"]));
        Assert.Equal(1, N(lab["done"]!["total"]));
        Assert.Equal(1, N(lab["daysToFirstAssignment"]!["none"]));
        Assert.Equal(1, N(lab["daysToFirstContact"]!["none"]));
        Assert.Null(lab["daysToFirstContact"]!["median"]);

        Assert.Equal(2, N(NowOf(metrics, VisitKind)["open"]));
        Assert.Equal(1, N(NowOf(metrics, VisitKind)["unassigned"]));
        Assert.Equal(1, N(NowOf(metrics, LabKind)["open"]));
        var assignee = Assert.Single(metrics["now"]!["byAssignee"]!.AsArray())!;
        Assert.Equal(c.NurseA.StaffId.ToString(),(string?)assignee["staffId"]);

        // 応答の項目はこの一覧のとおりで、患者・作業・登録・実行の目印とIDが出ない。
        var found = new SortedSet<string>(StringComparer.Ordinal);
        Walk(metrics, "", found);
        found.RemoveWhere(p => p.EndsWith("[]", StringComparison.Ordinal) && found.Any(q => q.StartsWith($"{p}.", StringComparison.Ordinal)));
        Assert.Equal(new SortedSet<string>(ResponsePaths, StringComparer.Ordinal), found);
        var text = RawText(metrics);
        Assert.DoesNotContain("患者", text, StringComparison.Ordinal);
        Assert.DoesNotContain("P-000", text, StringComparison.Ordinal);
        Assert.DoesNotContain(MemoMark, text, StringComparison.Ordinal);
        var ids = await QueryAsync("""
            SELECT id::text FROM care.task WHERE tenant_id=@t UNION ALL SELECT id::text FROM care.enrollment WHERE tenant_id=@t
            UNION ALL SELECT id::text FROM care.extraction_run WHERE tenant_id=@t
            """, ("t", c.Tenant.Id));
        Assert.True(ids.Count > tasks.Length);
        Assert.All(ids, id => Assert.DoesNotContain(id, text, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task MT3_過ぎた期間の数は_後の抽出や操作で変わらない()
    {
        var (c, tasks) = await BuildDecemberAsync();
        const string December = "from=2026-12-01&to=2026-12-31";
        var before = await MetricsAsync(c, December);
        await RunAsync(c);
        await SucceedAsync(AssignAsync(c, tasks[2], No(3), c.NurseA, c.NurseA));
        await SucceedAsync(ContactAsync(c, tasks[2], No(3), c.NurseA));
        await CloseOkAsync(c, tasks[0], 1);
        var after = await MetricsAsync(c, December);
        foreach (var name in new[] { "enrollments", "runs", "conditions", "tasks" })
        {
            Assert.Equal(RawText(before[name]!), RawText(after[name]!));
        }

        Assert.NotEqual(RawText(before["now"]!), RawText(after["now"]!));
    }

    private static IEnumerable<(string Metric, string? Breakdown, int Count)> DrillsOf(JsonNode kind)
    {
        yield return ("created", null, N(kind["created"]!["total"]));
        foreach (var g in kind["created"]!["byConditions"]!.AsArray())
            yield return ("created", string.Join(",", g!["conditions"]!.AsArray().Select(x => (string)x!)), N(g["count"]));
        yield return ("open_at_end", null, N(kind["openAtEnd"]));
        yield return ("never_assigned_at_end", null, N(kind["neverAssignedAtEnd"]));
        yield return ("never_contacted_at_end", null, N(kind["neverContactedAtEnd"]));
        yield return ("done", null, N(kind["done"]!["total"]));
        foreach (var o in kind["done"]!["byOutcome"]!.AsArray()) yield return ("done", (string)o!["outcome"]!, N(o["count"]));
        yield return ("cancelled", null, N(kind["cancelled"]!["total"]));
        foreach (var r in kind["cancelled"]!["byReason"]!.AsArray()) yield return ("cancelled", (string)r!["reason"]!, N(r["count"]));
    }

    [Fact]
    public async Task MT8_期間のすべての数から降りた一覧の行の数が一致し_件数と行の形は変わらない()
    {
        var (c, _) = await BuildDecemberAsync();
        var metrics = await MetricsAsync(c);
        var all = new JsonArray();
        foreach (var state in new[] { "open", "closed" })
        {
            foreach (var row in (await ListTasksAsync(c, c.NurseA, $"state={state}"))[ItemsField]!.AsArray()) all.Add(row!.DeepClone());
        }

        var openCount = N((await ListTasksAsync(c, c.NurseA))["counts"]!["all"]);
        var listed = await Count("SELECT count(*) FROM audit.audit_entry WHERE tenant_id=@t AND action='care.tasks_listed'", ("t", c.Tenant.Id));
        var drills = 0;
        foreach (var kind in new[] { VisitKind, LabKind })
        {
            foreach (var (metric, breakdown, count) in DrillsOf(TasksOf(metrics, kind)))
            {
                var query = $"metric={metric}&kind={kind}&from=2026-12-01&to=2026-12-31" + (breakdown is null ? "" : $"&breakdown={breakdown}");
                var response = await (await As(c.NurseA)).GetAsync($"{Care}/tasks?{query}");
                Assert.True(response.StatusCode == HttpStatusCode.OK, $"{query}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
                var list = (await JsonOf(response))!;
                drills++;
                Assert.True(count == list[ItemsField]!.AsArray().Count, $"{query}: 集計 {count}、一覧 {list[ItemsField]!.AsArray().Count}");
                Assert.Equal(openCount, N(list["counts"]!["all"]));
                Assert.Equal(metric, (string?)list["metric"]!["code"]);
                Assert.Equal(breakdown, (string?)list["metric"]!["breakdown"]);
                foreach (var row in list[ItemsField]!.AsArray())
                {
                    var same = all.Single(r => (string?)r!["taskId"] == (string?)row!["taskId"]);
                    Assert.Equal(RawText(same!), RawText(row!));
                }
            }
        }

        Assert.Equal(listed + drills, await Count("SELECT count(*) FROM audit.audit_entry WHERE tenant_id=@t AND action='care.tasks_listed'", ("t", c.Tenant.Id)));
        var denied = await (await As(c.Admin)).GetAsync($"{Care}/tasks?metric=done&kind={VisitKind}&from=2026-12-01&to=2026-12-31");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    [Trait("Hazard", "HZ-258")]
    public async Task MT8_MT7_いまのすべての数から降りた行の数が一致する()
    {
        var (c, tasks) = await BuildDecemberAsync();
        // 閉じた患者2・5は次の抽出で「閉じた後も」に出る。患者3の担当は、割り当てた後に作業を扱えない職種にする（担当が無効）。
        await RunAsync(c);
        await SucceedAsync(AssignAsync(c, tasks[2], No(3), c.NurseB, c.NurseA));
        await Db("UPDATE access.staff SET roles = (SELECT roles FROM access.staff WHERE id=@a) WHERE id=@i", ("a", c.Admin.StaffId), ("i", c.NurseB.StaffId));

        var metrics = await MetricsAsync(c);
        var list = await ListTasksAsync(c, c.NurseA);
        async Task<int> RowsAsync(string query) => (await ListTasksAsync(c, c.NurseA, query))[ItemsField]!.AsArray().Count;
        var assignees = metrics["now"]!["byAssignee"]!.AsArray();
        Assert.Equal(c.NurseA.StaffId.ToString(), (string?)Assert.Single(assignees)!["staffId"]);

        foreach (var kind in new[] { VisitKind, LabKind })
        {
            var now = NowOf(metrics, kind);
            Assert.Equal(N(now["open"]), await RowsAsync($"state=open&kind={kind}"));
            Assert.Equal(N(now["unassigned"]), await RowsAsync($"state=open&kind={kind}&assignee=none"));
            foreach (var a in assignees)
            {
                var open = N(a!["tasks"]!.AsArray().Single(t => (string?)t!["kind"] == kind)!["open"]);
                Assert.Equal(open, await RowsAsync($"state=open&kind={kind}&assignee={(string)a["staffId"]!}"));
            }

            var still = list["stillMatchingAfterClose"]!.AsArray().Count(r => (string?)r!["kind"] == kind);
            Assert.Equal(1, N(now["stillMatchingAfterClose"]));
            Assert.Equal(1, still);
        }

        // 担当が無効の作業は「担当なし・担当が無効」に入り、担当ごとの表には入らない。
        Assert.True(N(NowOf(metrics, VisitKind)["unassigned"]) >= 1);
        Assert.Contains((await ListTasksAsync(c, c.NurseA, $"state=open&kind={VisitKind}&assignee=none"))[ItemsField]!.AsArray(),
            r => (string?)r!["taskId"] == tasks[2].ToString());

        var toCheck = list["enrollmentsToCheck"]!.AsArray().Count;
        Assert.Equal(1, toCheck);
        Assert.Equal(toCheck, N(metrics["now"]!["enrollmentsToCheck"]!["count"]));

        // MT-7：有効な抽出の直後の toCheckAtLastRun は「要確認」の行の数。条件を使わない抽出の後も、前の数と日付のまま。
        var today = $"from={D(Today())}&to={D(Today())}";
        var checkedAtRun = (await MetricsAsync(c, today))["enrollments"]!["toCheckAtLastRun"]!;
        Assert.Equal(toCheck, N(checkedAtRun["count"]));
        foreach (var key in new[] { "care.extraction.since_last_visit_days", LabDays })
        {
            await SetDaysAsync(c, key, null);
        }

        await RunAsync(c);
        var after = await MetricsAsync(c, today);
        Assert.Equal("no_condition", (string?)after["now"]!["lastRun"]!["result"]);
        Assert.Equal(RawText(checkedAtRun), RawText(after["enrollments"]!["toCheckAtLastRun"]!));
    }

    [Theory]
    [Trait("Hazard", "HZ-259")]
    [InlineData("care.extraction.overdue_days", VisitKind, "overdueDays")]
    [InlineData("care.extraction.since_last_visit_days", VisitKind, "sinceLastVisitDays")]
    [InlineData("care.extraction.next_visit_overdue_days", VisitKind, "nextVisitOverdueDays")]
    [InlineData(LabDays, LabKind, "labOverdueDays")]
    public async Task MT6_MT15_設定が読めない実行は_その条件の種類の読めない回に数える(string key, string kind, string field)
    {
        var c = await SetUpCareAsync();
        var other = kind == VisitKind ? LabKind : VisitKind;
        // もう一方の種類は使える設定にして、実行そのものは有効にする。
        await SetDaysAsync(c, other == LabKind ? LabDays : "care.extraction.since_last_visit_days", 14);
        await SetDaysAsync(c, key, 14);
        await Db("UPDATE care.setting SET value='{\"days\": 99999}'::jsonb WHERE tenant_id=@t AND key=@k", ("t", c.Tenant.Id), ("k", key));
        await RunAsync(c);

        var metrics = await MetricsAsync(c, $"from={D(Today())}&to={D(Today())}");
        var search = TasksOf(metrics, kind)["search"]!;
        Assert.Equal((0, 1, 0), (N(search["completed"]), N(search["settingUnreadable"]), N(search["notInUse"])));
        Assert.Equal(1, N(TasksOf(metrics, other)["search"]!["completed"]));
        var values = metrics["conditions"]!["changes"]!.AsArray().Single()!["values"]!;
        Assert.Null(values[field]);
        Assert.Equal(key, (string?)Assert.Single(values["failsafeSettingKeys"]!.AsArray()));
    }

    [Fact]
    [Trait("Hazard", "HZ-254")]
    public async Task MT16_閉じた後もと要確認がある組は_失敗_条件なし_片方だけの抽出で_更新した数だけ日時が進む()
    {
        var c = await SetUpCareAsync();
        await UseC2Async(c);
        await UseLabAsync(c);
        await AddAsync(c, 1, VisitResource("enc-1", 1, Today().AddDays(-50)));
        await AddWithOverdueOrderAsync(c, 5);
        await AddAsync(c, 8, VisitResource("enc-8", 8, Today()));
        await PutSourceAsync(c, PatientResource(Pt(8), No(8), "架空　患者8", deceased: true));
        await RunAsync(c);
        await CloseOkAsync(c, (await OpenTaskOrNullAsync(c, 1, VisitKind))!.Value, 1);
        await CloseOkAsync(c, await OpenLabTaskAsync(c, 5), 5);

        async Task SetAvailableAsync(bool available) => Assert.True(
            (await (await As(c.NurseA)).SendAsync(HttpMethod.Put, DevSourceAvailability, new JsonObject { ["available"] = available })).IsSuccessStatusCode);
        static (int, string?, int, string?, int, string?) Numbers(JsonNode m) => (
            N(NowOf(m, VisitKind)["stillMatchingAfterClose"]), (string?)NowOf(m, VisitKind)["lastCompletedAt"],
            N(NowOf(m, LabKind)["stillMatchingAfterClose"]), (string?)NowOf(m, LabKind)["lastCompletedAt"],
            N(m["now"]!["enrollmentsToCheck"]!["count"]), (string?)m["now"]!["enrollmentsToCheck"]!["lastCompletedAt"]);

        AdvanceDays(1);
        await RunAsync(c);
        var tenth = Numbers(await MetricsAsync(c));
        Assert.Equal((1, 1, 1), (tenth.Item1, tenth.Item3, tenth.Item5));

        AdvanceDays(10);
        await SetAvailableAsync(false);
        await ExtractAsync(c);
        var failed = await MetricsAsync(c);
        Assert.Equal("source_failed", (string?)failed["now"]!["lastRun"]!["result"]);
        Assert.Equal(tenth, Numbers(failed));
        await SetAvailableAsync(true);

        foreach (var key in new[] { "care.extraction.since_last_visit_days", LabDays })
        {
            await SetDaysAsync(c, key, null);
        }

        await RunAsync(c);
        var off = await MetricsAsync(c);
        Assert.Equal("no_condition", (string?)off["now"]!["lastRun"]!["result"]);
        Assert.Equal(tenth, Numbers(off));

        await UseC2Async(c);
        await RunAsync(c);
        var visitOnly = Numbers(await MetricsAsync(c));
        Assert.Equal((1, 1, 1), (visitOnly.Item1, visitOnly.Item3, visitOnly.Item5));
        Assert.NotEqual(tenth.Item2, visitOnly.Item2);
        Assert.Equal(tenth.Item4, visitOnly.Item4);
        Assert.Equal(visitOnly.Item2, visitOnly.Item6);
    }

    [Fact]
    public async Task MT9_誤った絞り込みは400で_絞り込みのない一覧の応答は変わらない()
    {
        var c = await SetUpCareAsync();
        const string Range = "from=2026-11-01&to=2026-11-30";
        var visit = $"kind={VisitKind}&{Range}";
        var bad = new[]
        {
            $"metric=nothing&{visit}",
            $"metric=created&{Range}",
            $"metric=created&kind={VisitKind}",
            $"metric=created&kind={VisitKind}&from=2026-11-01",
            $"metric=created&{visit}&state=open",
            $"metric=created&{visit}&assignee=me",
            "breakdown=transferred",
            $"metric=open_at_end&{visit}&breakdown=since_last_visit",
            $"metric=never_contacted_at_end&{visit}&breakdown=since_last_visit",
            $"metric=created&{visit}&breakdown=since_last_visit,appointment_overdue",
            $"metric=created&{visit}&breakdown=since_last_visit,since_last_visit",
            $"metric=created&{visit}&breakdown=lab_order_without_result",
            $"metric=done&{visit}&breakdown=lab_resolved",
            $"metric=done&{visit}&breakdown=",
            $"metric=cancelled&{visit}&breakdown=other_person",
        };
        var browser = await As(c.NurseA);
        foreach (var query in bad)
        {
            var response = await browser.GetAsync($"{Care}/tasks?{query}");
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{query} が {(int)response.StatusCode}");
        }

        foreach (var query in new[]
        {
            "from=2026-11-01", "to=2026-11-30", "from=2026-11-02&to=2026-11-01", "from=2026-12-01&to=2026-12-03",
            "from=1999-12-31&to=2000-01-31", "from=2025-01-01&to=2026-01-02", "from=2026/11/01&to=2026-11-30",
        })
        {
            var response = await browser.GetAsync($"{Metrics}?{query}");
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"集計の {query} が {(int)response.StatusCode}");
        }

        var list = await ListTasksAsync(c, c.NurseA);
        Assert.True(list.AsObject().ContainsKey("metric"));
        Assert.Null(list["metric"]);
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task MT11_MT13_4職種は見られて監査が残り_管理者は403_連携元を読まず_何も書き換えない()
    {
        var c = await SetUpCareAsync();
        await AddAsync(c, 1, VisitResource("enc-1", 1, Today().AddDays(-50)));
        await UseC2Async(c);
        await RunAsync(c);
        Assert.True((await (await As(c.NurseA)).SendAsync(HttpMethod.Put, DevSourceAvailability, new JsonObject { ["available"] = false })).IsSuccessStatusCode);
        var rows = await SnapshotAsync(c);
        var runs = await Count("SELECT count(*) FROM care.extraction_run WHERE tenant_id=@t", ("t", c.Tenant.Id));
        const string Viewed = "SELECT count(*) FROM audit.audit_entry WHERE tenant_id=@t AND action='care.metrics_viewed'";
        var viewed = 0;
        foreach (var staff in new[] { c.NurseA, c.Clerk, c.Dietitian, c.Physician })
        {
            await MetricsAsync(c, by: staff);
            viewed++;
            Assert.Equal(viewed, await Count(Viewed, ("t", c.Tenant.Id)));
        }

        const string Denied = "SELECT count(*) FROM audit.audit_entry WHERE tenant_id=@t AND outcome='denied'";
        var denied = await Count(Denied, ("t", c.Tenant.Id));
        Assert.Equal(HttpStatusCode.Forbidden, (await (await As(c.Admin)).GetAsync(Metrics)).StatusCode);
        Assert.Equal(denied + 1, await Count(Denied, ("t", c.Tenant.Id)));
        Assert.Equal(HttpStatusCode.BadRequest, (await (await As(c.NurseA)).GetAsync($"{Metrics}?from=2026-11-01")).StatusCode);
        Assert.Equal(viewed, await Count(Viewed, ("t", c.Tenant.Id)));
        Assert.Equal(rows, await SnapshotAsync(c));
        Assert.Equal(runs, await Count("SELECT count(*) FROM care.extraction_run WHERE tenant_id=@t", ("t", c.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task MT12_別の医療機関の作業と登録は数にも一覧にも入らない()
    {
        var a = await SetUpCareAsync();
        var b = await SetUpCareAsync(TenantCode2, "架空第二クリニック", "b");
        await UseC2Async(a);
        await UseC2Async(b);
        await AddAsync(a, 1, VisitResource("enc-1", 1, Today().AddDays(-50)));
        await RunAsync(a);
        const string Range = "from=2026-12-01&to=2026-12-02";

        static string Numbers(JsonNode m) => RawText(m["enrollments"]!) + RawText(m["tasks"]!) + RawText(m["now"]!["tasks"]!) + RawText(m["now"]!["byAssignee"]!);
        var before = Numbers(await MetricsAsync(a, Range));
        for (var n = 2; n <= 4; n++) await AddAsync(b, n, VisitResource($"enc-{n}", n, Today().AddDays(-50)));
        await RunAsync(b);

        Assert.Equal(before, Numbers(await MetricsAsync(a, Range)));
        Assert.Equal(3, N(TasksOf(await MetricsAsync(b, Range, b.NurseA), VisitKind)["created"]!["total"]));
        var list = await ListTasksAsync(a, a.NurseA, $"metric=created&kind={VisitKind}&{Range}");
        Assert.Single(list[ItemsField]!.AsArray());
    }

    [Fact]
    [Trait("Hazard", "HZ-202")]
    public async Task MT16_いまの数の日時は_その数を更新した抽出の日時で_確かめていなければnull()
    {
        var c = await SetUpCareAsync();
        await UseC2Async(c);
        await AddAsync(c, 1, VisitResource("enc-1", 1, Today().AddDays(-50)));

        static void AssertNotChecked(JsonNode metrics)
        {
            Assert.Null(metrics["now"]!["enrollmentsToCheck"]);
            foreach (var kind in new[] { VisitKind, LabKind })
            {
                Assert.Null(NowOf(metrics, kind)["stillMatchingAfterClose"]);
                Assert.Null(NowOf(metrics, kind)["lastCompletedAt"]);
            }
        }

        async Task SetAvailableAsync(bool available) => Assert.True(
            (await (await As(c.NurseA)).SendAsync(HttpMethod.Put, DevSourceAvailability, new JsonObject { ["available"] = available })).IsSuccessStatusCode);

        var never = await MetricsAsync(c);
        AssertNotChecked(never);
        Assert.Null(never["now"]!["lastRun"]);

        await SetAvailableAsync(false);
        await ExtractAsync(c);
        var failedOnly = await MetricsAsync(c);
        AssertNotChecked(failedOnly);
        Assert.Equal("source_failed", (string?)failedOnly["now"]!["lastRun"]!["result"]);
        await SetAvailableAsync(true);

        AdvanceDays(1);
        await RunAsync(c);
        var good = await MetricsAsync(c);
        var checkedAt = (string?)NowOf(good, VisitKind)["lastCompletedAt"];
        Assert.NotNull(checkedAt);
        Assert.Equal(0, N(good["now"]!["enrollmentsToCheck"]!["count"]));
        // 受診中断だけを使っているので、検査の側は確かめていない。
        Assert.Null(NowOf(good, LabKind)["stillMatchingAfterClose"]);
        Assert.Null(NowOf(good, LabKind)["lastCompletedAt"]);

        AdvanceDays(1);
        await SetAvailableAsync(false);
        await ExtractAsync(c);
        var failed = await MetricsAsync(c);
        Assert.Equal("source_failed", (string?)failed["now"]!["lastRun"]!["result"]);
        Assert.Equal(checkedAt, (string?)NowOf(failed, VisitKind)["lastCompletedAt"]);
        Assert.Equal(checkedAt, (string?)failed["now"]!["enrollmentsToCheck"]!["lastCompletedAt"]);
        await SetAvailableAsync(true);

        AdvanceDays(1);
        foreach (var key in new[] { "care.extraction.overdue_days", "care.extraction.since_last_visit_days", "care.extraction.next_visit_overdue_days" })
        {
            await SetDaysAsync(c, key, null);
        }

        await RunAsync(c);
        var off = await MetricsAsync(c);
        Assert.Equal("no_condition", (string?)off["now"]!["lastRun"]!["result"]);
        Assert.Equal(checkedAt, (string?)NowOf(off, VisitKind)["lastCompletedAt"]);
        Assert.Equal(checkedAt, (string?)off["now"]!["enrollmentsToCheck"]!["lastCompletedAt"]);
    }

    [Theory]
    [InlineData(558)]
    [InlineData(5581)]
    public async Task MT14_操作の順番を乱数で入れ替えても_開いている数と登録の数が前の日とつながる(int seed)
    {
        var c = await SetUpCareAsync();
        await UseC2Async(c);
        var random = new Random(seed);
        var log = new List<string>();
        var patients = 0;
        var ended = new HashSet<int>();
        var start = Today();
        // 過ぎた日の数（最初に見たとき）。誤記の印で変わる2つは除く（care-metrics.md 5.2）。
        var seen = new Dictionary<DateOnly, string>();
        static string Past(JsonNode m)
        {
            var copy = m.DeepClone();
            foreach (var kind in copy["tasks"]!.AsArray())
            {
                kind!.AsObject().Remove("daysToFirstContact");
                kind.AsObject().Remove("neverContactedAtEnd");
            }

            return RawText(copy["enrollments"]!) + RawText(copy["runs"]!) + RawText(copy["conditions"]!) + RawText(copy["tasks"]!);
        }

        // 決まった並びの患者（90〜92）。乱数の操作はこの3人に触れない。登録し直し・割当・連絡・誤記の印・閉じる・取り消すが、
        // どの種でも必ず1回は通り、誤記の印は連絡した日より後の日に付く（care-metrics.md 5.2の例外）。
        const int Retracted = 90, Closed = 91, Cancelled = 92;
        string[] fixedNumbers = [No(Retracted), No(Closed), No(Cancelled)];
        async Task<Guid> FixedTaskAsync(int n) => (await OpenTaskOrNullAsync(c, n, VisitKind))!.Value;
        async Task<HttpResponseMessage> RetractAsync(Guid task, string number, Guid attempt) =>
            await (await As(c.NurseA)).PostAsync($"{Care}/tasks/{task}/contacts/{attempt}/retraction",
                new JsonObject { ["patientKey"] = Key(number), ["clientRequestId"] = Guid.NewGuid().ToString(), ["reason"] = "別の患者の分（試験）" });
        async Task<int> NeverContactedAsync(DateOnly on) => N(TasksOf(await MetricsAsync(c, $"from={D(on)}&to={D(on)}"), VisitKind)["neverContactedAtEnd"]);

        async Task FixedStepsAsync(int day)
        {
            if (day == 0)
            {
                foreach (var n in new[] { Retracted, Closed, Cancelled })
                {
                    await AddAsync(c, n, VisitResource($"enc-{n}", n, Today().AddDays(-50)));
                }

                await RunAsync(c);
                await SucceedAsync(AssignAsync(c, await FixedTaskAsync(Retracted), No(Retracted), c.NurseB, c.NurseA));
                await SucceedAsync(ContactAsync(c, await FixedTaskAsync(Retracted), No(Retracted), c.NurseA));
            }
            else if (day == 1)
            {
                var task = await FixedTaskAsync(Retracted);
                var before = await NeverContactedAsync(start);
                await SucceedAsync(RetractAsync(task, No(Retracted), await AttemptIdAsync(c, task)));
                // 前の日の例外の数が実際に動いた（印が過ぎた日に効いている）。ほかの数は下の照らしで変わらないことを見る。
                Assert.Equal(before + 1, await NeverContactedAsync(start));
                await SucceedAsync(CloseAsync(c, await FixedTaskAsync(Closed), No(Closed), c.NurseA));
                await SucceedAsync(EndEnrollmentAsync(c, Closed));
            }
            else if (day == 2)
            {
                await SucceedAsync(EnrollAsync(c, No(Closed)));
                await SucceedAsync(CancelTaskAsync(c, await FixedTaskAsync(Cancelled), No(Cancelled), c.NurseA));
            }
        }

        for (var day = 0; day < 4; day++)
        {
            await FixedStepsAsync(day);
            for (var step = 0; step < 6; step++)
            {
                var open = (await QueryAsync("SELECT concat_ws('|', id::text, patient_key_value) FROM care.task WHERE tenant_id=@t AND status='open' ORDER BY patient_key_value", ("t", c.Tenant.Id)))
                    .Where(row => !fixedNumbers.Contains(row.Split('|')[1])).ToList();
                // 0 登録、1 抽出、2 登録を終える、3 登録し直す、4 割当、5 連絡、6 閉じる、7 取り消す、8 誤記の印。
                var op = random.Next(open.Count == 0 ? 4 : 9);
                log.Add($"{day}:{op}");
                if (op == 0 || (op < 4 && patients == 0))
                {
                    patients++;
                    await AddAsync(c, patients, VisitResource($"enc-{patients}", patients, Today().AddDays(-50)));
                }
                else if (op == 1)
                {
                    await RunAsync(c);
                }
                else if (op == 2)
                {
                    var n = random.Next(patients) + 1;
                    if (ended.Add(n)) Assert.True((int)(await EndEnrollmentAsync(c, n)).StatusCode < 500);
                }
                else if (op == 3)
                {
                    if (ended.Count > 0)
                    {
                        var n = ended.Order().ElementAt(random.Next(ended.Count));
                        var again = await EnrollAsync(c, No(n));
                        Assert.True((int)again.StatusCode < 500, $"種 {seed} {string.Join(" ", log)}：{(int)again.StatusCode}");
                        if (again.StatusCode == HttpStatusCode.Created) ended.Remove(n);
                    }
                }
                else if (op == 8)
                {
                    // 誤記の印は、印のない連絡がある開いた作業から選ぶ。
                    var marked = (await QueryAsync(
                            "SELECT concat_ws('|', t.id::text, t.patient_key_value, a.id::text) FROM care.task t JOIN care.contact_attempt a ON a.tenant_id=t.tenant_id AND a.task_id=t.id AND a.entry_kind='attempt' "
                            + "WHERE t.tenant_id=@t AND t.status='open' AND NOT EXISTS (SELECT 1 FROM care.contact_attempt r WHERE r.tenant_id=a.tenant_id AND r.entered_in_error_of=a.id) "
                            + "ORDER BY t.patient_key_value, a.recorded_at", ("t", c.Tenant.Id)))
                        .Select(row => row.Split('|')).Where(parts => !fixedNumbers.Contains(parts[1])).ToList();
                    if (marked.Count > 0)
                    {
                        var parts = marked[random.Next(marked.Count)];
                        await SucceedAsync(RetractAsync(Guid.Parse(parts[0]), parts[1], Guid.Parse(parts[2])));
                    }
                }
                else
                {
                    var parts = open[random.Next(open.Count)].Split('|');
                    var (task, number) = (Guid.Parse(parts[0]), parts[1]);
                    var response = op switch
                    {
                        4 => await AssignAsync(c, task, number, c.NurseB, c.NurseA),
                        5 => await ContactAsync(c, task, number, c.NurseA),
                        6 => await CloseAsync(c, task, number, c.NurseA),
                        _ => await CancelTaskAsync(c, task, number, c.NurseA),
                    };
                    Assert.True((int)response.StatusCode < 500, $"種 {seed} {string.Join(" ", log)}：{(int)response.StatusCode}");
                }
            }

            AdvanceDays(1);
            var message = $"種 {seed}、操作 {string.Join(" ", log)}";
            var d = Today().AddDays(-1);
            var now = await MetricsAsync(c, $"from={D(d)}&to={D(d)}");
            var earlier = await MetricsAsync(c, $"from={D(d.AddDays(-1))}&to={D(d.AddDays(-1))}");
            seen[d] = Past(now);
            foreach (var (past, numbers) in seen)
            {
                var again = Past(await MetricsAsync(c, $"from={D(past)}&to={D(past)}"));
                Assert.True(numbers == again, $"{message}：{D(past)} の数が後の操作で変わった");
            }

            foreach (var kind in new[] { VisitKind, LabKind })
            {
                var today = TasksOf(now, kind);
                var yesterday = TasksOf(earlier, kind);
                Assert.True(N(today["openAtEnd"]) == N(yesterday["openAtEnd"]) + N(today["created"]!["total"]) - N(today["done"]!["total"]) - N(today["cancelled"]!["total"]), message);
                Assert.True(N(today["created"]!["total"]) == today["created"]!["byConditions"]!.AsArray().Sum(g => N(g!["count"])), message);
                Assert.True(N(today["done"]!["total"]) == today["done"]!["byOutcome"]!.AsArray().Sum(o => N(o!["count"])), message);
            }

            Assert.True(N(now["enrollments"]!["activeAtEnd"]) == N(earlier["enrollments"]!["activeAtEnd"]) + N(now["enrollments"]!["started"]) - N(now["enrollments"]!["ended"]!["total"]), message);
        }

        Assert.True(Today() > start);
        Assert.True(patients > 0, string.Join(" ", log));
        Assert.True((await Count("SELECT count(*) FROM care.task WHERE tenant_id=@t", ("t", c.Tenant.Id))) > 0, $"種 {seed} では作業ができていない：{string.Join(" ", log)}");
    }
}
