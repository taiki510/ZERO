using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Contracts.FhirRead;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 「次回の目安」による抽出（#561、リスクA）を、本体の目安（連携元の種類 zero）で通して動かす受入試験：
/// 出すものを絞る（NB-4。目印と、管理栄養士に見える範囲）、患者の照合と種類の照らし（NB-7）、使わないときは読まない（NB-11）、片方の読みの失敗（NB-12）。
/// 抽出と、作業の詳細（その場で読み直す別の道）の両方で見る。実装前の受入テスト。土台と推測は <see cref="Issue561ZeroTestBase"/>。
/// </summary>
[Trait("Issue", "561")]
[Trait("Status", "Pending")]
public sealed class Issue561ZeroSourceTests : Issue561ZeroTestBase
{
    private sealed record Two(Zc C, Pat P1, Pat P2, string E1, string E2);

    /// <summary>目安を過ぎた2人（どちらも台帳に登録済み。C4 を使う設定）。</summary>
    private async Task<Two> TwoOverdueAsync(string? memo = null)
    {
        var c = await ZeroAsync();
        await UseGuideAsync(c);
        var (p1, p2) = (await PatAsync(c, 1), await PatAsync(c, 2));
        var x = new Two(c, p1, p2, await GuideAtAsync(c, p1, -60, -20, memo: memo), await GuideAtAsync(c, p2, -60, -20));
        Spy.Clear();
        return x;
    }

    private static JsonNode GuideOf(JsonNode detail)
    {
        Assert.True(detail["nextVisitGuide"] is JsonObject, "nextVisitGuide がない");
        return detail["nextVisitGuide"]!;
    }

    private static void AssertGuideHidden(JsonNode detail)
    {
        var guide = GuideOf(detail);
        Assert.False((bool)guide["readable"]!);
        foreach (var field in new[] { "state", "overdue", "baseDate", "targetDate", "category", "latestVisitAfterBase" }) Assert.True(guide[field] is null, $"読めないのに {field} を出した");
    }

    // ======================= NB-4 出すものを絞る =======================

    [Fact]
    [Trait("Req", "NB-4")]
    [Trait("Req", "REQ-813")]
    [Trait("Hazard", "HZ-301")]
    public async Task NB4_the_memo_the_physician_and_the_reason_for_removal_never_appear_in_the_searches_care_responses_logs_or_care_tables()
    {
        var x = await TwoOverdueAsync(memo: "メジルシ次回は眼科の結果を確認");
        var c = x.C;
        // P2 は、理由つきで取り除いた新しい目安もある（取り違え：前の目安で拾う）
        var removed = await GuideAtAsync(c, x.P2, -40, -18, memo: "メジルシ二つ目のメモ");
        await RemoveGuideOkAsync(c.S.Physician, removed, x.P2.Id, "mixup", "メジルシ取り除きの理由");
        Assert.Equal(3, await CountAsync("SELECT count(*) FROM orders.next_visit_guide_version WHERE tenant_id = @t AND (memo LIKE 'メジルシ%' OR removal_reason LIKE 'メジルシ%')", ("t", c.S.Tenant.Id))); // 対照：目印は本体に入っている
        // 台帳の登録・設定・抽出は、目安を記録した医師とは別の職員が行う（医師の ID が目安の側から流れ込まないことを見分ける）
        var logsBefore = Logs.Lines.Count;
        var extraction = await ExtractAsync(c.S.Clerk);
        Assert.Equal(HttpStatusCode.OK, extraction.StatusCode);
        var tasks = new[] { (await OpenTaskAsync(c, x.P1))!.Value, (await OpenTaskAsync(c, x.P2))!.Value };
        var bodies = new List<(string Where, string Text)>
        {
            ("抽出の応答", await extraction.Content.ReadAsStringAsync(Ct)),
            ("目安の検索1", (await GuidesAsync(c.S.Clerk, x.P1.Id)).Json),
            ("目安の検索2", (await GuidesAsync(c.S.Clerk, x.P2.Id)).Json),
        };
        foreach (var path in new[] { "/conditions", "/tasks?state=open", "/tasks?state=closed", $"/tasks/{tasks[0]}", $"/tasks/{tasks[1]}", $"/tasks/{tasks[0]}/fhir", "/extraction-runs/latest" })
        {
            var response = await c.S.Clerk.GetAsync(Care + path);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path} が {(int)response.StatusCode}");
            bodies.Add((path, await response.Content.ReadAsStringAsync(Ct)));
        }

        bodies.Add(("ログ", string.Join('\n', Logs.Lines.Skip(logsBefore))));
        foreach (var table in new[] { "task", "task_trigger", "extraction_run" })
            bodies.Add(($"care.{table}", (string)(await ScalarAdminAsync($"SELECT coalesce(string_agg(to_jsonb(x)::text, ' '), '') FROM care.{table} x"))!));

        var physician = c.S.PhysicianStaff;
        foreach (var (where, text) in bodies)
        {
            foreach (var mark in new[] { "メジルシ", physician.StaffId.ToString(), physician.User.DisplayName })
                Assert.False(text.Contains(mark, StringComparison.OrdinalIgnoreCase), $"{where} に、目安のメモ・理由・医師の目印が出ている");
        }

        Assert.Contains(await GuideIdAsync(x.E1), bodies[1].Text, StringComparison.Ordinal); // 対照：目印の付いた目安そのものは返っている
        Assert.Contains(D(c.Day(-20)), bodies.Single(b => b.Where == $"/tasks/{tasks[0]}").Text, StringComparison.Ordinal);
    }

    /// <summary>7.4：管理栄養士は、継続管理の作業では目安の日と状態が見えるが、本体の目安の読みと一覧は 403 のまま。</summary>
    [Theory]
    [InlineData("unbooked")]
    [InlineData("withdrawn")]
    [Trait("Req", "NB-4")]
    [Trait("Req", "REQ-701")]
    public async Task NB4_a_dietitian_sees_exactly_the_listed_guide_fields_on_a_care_task_and_still_gets_403_from_the_main_system(string how)
    {
        var c = await ZeroAsync();
        await UseGuideAsync(c);
        await SetDaysAsync(c.Admin, SinceLastVisitDays, 42);
        var p = await PatAsync(c, 1);
        var encounter = await GuideAtAsync(c, p, -60, -20, memo: "架空のメモ");
        if (how == "withdrawn") await RemoveGuideOkAsync(c.S.Physician, encounter, p.Id, "withdrawn", "架空の理由"); // C2 だけで拾われる
        await ExtractOkAsync(c.S.Clerk);
        var task = (await OpenTaskAsync(c, p))!.Value;
        var (dietitian, _) = await RoleAsync(c.S, Role.Dietitian, 45);

        var guide = GuideOf(await TaskDetailAsync(dietitian, task)).AsObject();
        Assert.Equal(["baseDate", "category", "latestVisitAfterBase", "overdue", "readable", "state", "targetDate", "unreadableReason"], guide.Select(f => f.Key).Order(StringComparer.Ordinal));
        Assert.Equal((how, D(c.Day(-60))), ((string?)guide["state"], (string?)guide["baseDate"]));
        var list = await dietitian.GetAsync($"{Care}/tasks?state=open");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var row = Assert.Single((await JsonOf(list))!["items"]!.AsArray())!;
        Assert.DoesNotContain(row.AsObject().Select(f => f.Key), k => k.Contains("guide", StringComparison.OrdinalIgnoreCase)); // 一覧の行には、理由のほかに目安の項目を足さない
        string[] triggerFields = ["asOfDate", "basis", "condition", "elapsedDays", "referenceDate", "referenceRef", "text", "thresholdDays"];
        Assert.All(row["triggers"]!.AsArray(), t => Assert.Equal(triggerFields, t!.AsObject().Select(f => f.Key).Order(StringComparer.Ordinal)));
        if (how == "unbooked")
        {
            var trigger = row["triggers"]!.AsArray().Single(t => (string?)t!["condition"] == GuideCondition)!;
            Assert.Equal((D(c.Day(-20)), N, 20), ((string?)trigger["referenceDate"], (int)trigger["thresholdDays"]!, (int)trigger["elapsedDays"]!));
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await ReadGuideAsync(dietitian, encounter, p.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await UnbookedAsync(dietitian)).StatusCode);
    }

    // ======================= NB-7 患者の照合 =======================

    /// <summary>応答に混ぜる誤り。どれも、抽出の全体を止め、何も書かない（4.5・8節）。</summary>
    private static Action<JsonArray> MixUp(string scene, string otherPatient) => entries =>
    {
        foreach (var resource in entries.Select(e => e!["resource"]!.AsObject()))
        {
            switch (scene)
            {
                case "別の患者": resource["subject"] = new JsonObject { ["reference"] = $"Patient/{otherPatient}" }; break;
                case "患者の参照がない": resource.Remove("subject"); break;
                case "検査の指示が混ざる": // 連携元が category の絞りを無視した
                    resource["category"]![0]!["coding"]![0] = new JsonObject { ["system"] = "http://terminology.hl7.org/CodeSystem/v2-0074", ["code"] = "LAB" };
                    resource["intent"] = "order";
                    break;
                case "category がない": resource.Remove("category"); break;
                default: resource["intent"] = "order"; break; // intent が plan でない
            }
        }
    };

    public static TheoryData<string> Mixtures => ["別の患者", "患者の参照がない", "検査の指示が混ざる", "category がない", "intent が plan でない"];

    [Theory]
    [MemberData(nameof(Mixtures))]
    [Trait("Req", "NB-7")]
    [Trait("Hazard", "HZ-001")]
    public async Task NB7_a_guide_of_another_patient_or_a_request_of_another_kind_fails_the_whole_extraction_and_writes_nothing(string scene)
    {
        var x = await TwoOverdueAsync();
        var c = x.C;
        var before = await CareSnapshotAsync(c);
        var replaced = 0;
        var mix = MixUp(scene, x.P2.Id);
        Spy.Rewrite = Rewrite(r => IsGuideRead(r) && IsFor(r, x.P1.Id), entries =>
        {
            mix(entries);
            replaced += entries.Count;
        });

        var response = await ExtractAsync(c.S.Clerk);

        Assert.True(replaced > 0, "応答を差し替えていない（試験の前提）");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal((1, 0), (await RunCountAsync(c, "source_failed"), await RunCountAsync(c, "completed")));
        Assert.Equal(before, await CareSnapshotAsync(c));

        Spy.Rewrite = null; // 対照：混ざらなければ2人とも拾う
        await ExtractOkAsync(c.S.Clerk);
        var task = await OpenTaskAsync(c, x.P1);
        Assert.True(task is not null && await OpenTaskAsync(c, x.P2) is not null);

        // 詳細でも、混ざった目安を出さない
        Assert.Equal(D(c.Day(-20)), (string?)GuideOf(await TaskDetailAsync(c.S.Clerk, task!.Value))["targetDate"]);
        Spy.Rewrite = Rewrite(r => IsGuideRead(r) && IsFor(r, x.P1.Id), mix);
        AssertGuideHidden(await TaskDetailAsync(c.S.Clerk, task.Value));
    }

    /// <summary>検査の読み（LAB）に目安が混ざったときも、抽出の全体を止める（4.5。今ある読みにも当てる）。</summary>
    [Fact]
    [Trait("Req", "NB-7")]
    [Trait("Hazard", "HZ-226")]
    public async Task NB7_a_guide_mixed_into_the_lab_orders_fails_the_whole_extraction_and_writes_nothing()
    {
        var c = await ZeroAsync();
        var m = await SeedLabMasterAsync(c.S.Tenant);
        await SetDaysAsync(c.Admin, LabDays, N);
        var p = await PatAsync(c, 1);
        var encounter = await GuideAtAsync(c, p, -60, -20);
        await FinalizedLabAsync(c.S, m, p.Id, encounter, "same_day");
        var guides = (await GuidesAsync(c.S.Clerk, p.Id)).Resources;
        Assert.Single(guides);
        var before = await CareSnapshotAsync(c);
        var added = 0;
        Spy.Rewrite = Rewrite(r => r.ResourceType == "ServiceRequest" && !IsGuideRead(r) && IsFor(r, p.Id), entries =>
        {
            entries.Add(new JsonObject { ["resource"] = guides[0].DeepClone(), ["search"] = new JsonObject { ["mode"] = "match" } });
            added++;
        });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await ExtractAsync(c.S.Clerk)).StatusCode);
        Assert.True(added > 0, "目安を混ぜていない（試験の前提）");
        Assert.Equal(before, await CareSnapshotAsync(c));

        Spy.Rewrite = null;
        await ExtractOkAsync(c.S.Clerk);
        Assert.NotNull(await OpenTaskAsync(c, p, LabKind)); // 対照
    }

    [Theory]
    [InlineData("死亡")]
    [InlineData("使われていない記録")]
    [InlineData("生年月日が違う")]
    [Trait("Req", "NB-7")]
    [Trait("Hazard", "HZ-001")]
    public async Task NB7_the_guides_of_a_patient_who_is_deceased_inactive_or_whose_birth_date_differs_are_not_read(string scene)
    {
        var x = await TwoOverdueAsync();
        var c = x.C;
        await ExtractOkAsync(c.S.Clerk); // 作業のある状態を先に作る
        var task = (await OpenTaskAsync(c, x.P1))!.Value;
        Spy.Rewrite = (request, entry) =>
        {
            if (request.ResourceType != "Patient") return;
            var direct = entry["resource"] as JsonObject;
            var found = (string?)direct?["resourceType"] == "Patient" ? [direct!] : ((entry["resource"]?["entry"] as JsonArray) ?? []).Select(e => e!["resource"]!.AsObject()).ToList();
            foreach (var patient in found.Where(r => (string?)r["id"] == x.P1.Id))
            {
                if (scene == "死亡") patient["deceasedBoolean"] = true;
                else if (scene == "使われていない記録") patient["active"] = false;
                else patient["birthDate"] = "1955-02-03";
            }
        };

        Spy.Clear();
        await ExtractOkAsync(c.S.Clerk);
        Assert.DoesNotContain(Spy.Requests, r => IsGuideRead(r) && IsFor(r, x.P1.Id));
        Assert.Contains(Spy.Requests, r => IsGuideRead(r) && IsFor(r, x.P2.Id)); // 対照
        Assert.Equal(scene == "生年月日が違う" ? "unreadable" : "out_of_scope", (string?)await ScalarAdminAsync("SELECT last_match_state FROM care.task WHERE id = @i", ("i", task)));

        Spy.Clear();
        var detail = await TaskDetailAsync(c.S.Clerk, task);
        Assert.NotEmpty(Spy.Requests);
        Assert.DoesNotContain(Spy.Requests, IsGuideRead);
        AssertGuideHidden(detail);
    }

    // ======================= NB-11 使わないときは読まない =======================

    [Fact]
    [Trait("Req", "NB-11")]
    [Trait("Req", "REQ-803")]
    public async Task NB11_no_guide_is_searched_by_default_when_turned_off_or_when_the_setting_cannot_be_read_neither_by_an_extraction_nor_by_a_detail()
    {
        var c = await ZeroAsync();
        await SetDaysAsync(c.Admin, SinceLastVisitDays, 42); // 受診中断は別の条件で動いている
        var p = await PatAsync(c, 1);
        await GuideAtAsync(c, p, -60, -20);
        Guid task = default;

        async Task AssertNotSearchedAsync(string label)
        {
            Spy.Clear();
            await ExtractOkAsync(c.S.Clerk);
            task = (await OpenTaskAsync(c, p))!.Value;
            var detail = await TaskDetailAsync(c.S.Clerk, task);
            Assert.True(Spy.CountOf("Encounter") > 0, "読みが包みを通っていない（試験の前提）");
            Assert.True(!Spy.Requests.Any(IsGuideRead), $"{label}：目安を検索した");
            AssertGuideHidden(detail);
        }

        await AssertNotSearchedAsync("既定");
        Assert.Null(await GuideReasonAsync(task));

        await UseGuideAsync(c); // 対照：使えば、抽出でも詳細でも読む
        Spy.Clear();
        await ExtractOkAsync(c.S.Clerk);
        Assert.Contains(Spy.Requests, IsGuideRead);
        Spy.Clear();
        Assert.Equal(D(c.Day(-20)), (string?)GuideOf(await TaskDetailAsync(c.S.Clerk, task))["targetDate"]);
        Assert.Contains(Spy.Requests, IsGuideRead);

        await UseGuideAsync(c, null);
        await AssertNotSearchedAsync("使わないにした");
        Assert.Equal(1, await CountAsync("WITH u AS (UPDATE care.setting SET value = '{\"days\": 99999}'::jsonb WHERE tenant_id = @t AND key = @k RETURNING 1) SELECT count(*) FROM u", ("t", c.S.Tenant.Id), ("k", GuideDays)));
        await AssertNotSearchedAsync("設定が読めない");
    }

    [Fact]
    [Trait("Req", "NB-11")]
    [Trait("Req", "NB-6")]
    public async Task NB11_when_used_guides_are_searched_once_per_readable_patient_after_visits_and_appointments_from_1200_days_ago()
    {
        var x = await TwoOverdueAsync();
        await ExtractOkAsync(x.C.S.Clerk);

        var requests = Spy.Requests.ToList();
        var guides = requests.Where(IsGuideRead).ToList();
        Assert.Equal(new[] { x.P1.Id, x.P2.Id }.Order(StringComparer.Ordinal), guides.SelectMany(r => r.Parameters.Where(p => p.Key == "patient").Select(p => p.Value)).Order(StringComparer.Ordinal));
        Assert.All(guides, r => Assert.Equal([$"ge{D(x.C.Day(-1200))}"], r.Parameters.Where(p => p.Key == "authored").Select(p => p.Value)));
        var firstGuide = requests.FindIndex(IsGuideRead);
        Assert.True(requests.FindLastIndex(r => r.ResourceType == "Encounter") < firstGuide && requests.FindLastIndex(r => r.ResourceType == "Appointment") < firstGuide, "受診・予定を読む前に目安を読んでいる（4.5）");
    }

    // ======================= NB-12 片方の読みだけの失敗 =======================

    [Theory]
    [InlineData("目安の検索")]
    [InlineData("予定の追加の読み")]
    [Trait("Req", "NB-12")]
    [Trait("Req", "REQ-803")]
    [Trait("Hazard", "HZ-202")]
    public async Task NB12_when_only_the_guide_search_or_the_second_appointment_read_fails_nothing_changes_for_any_kind_of_task(string which)
    {
        var x = await TwoOverdueAsync();
        var c = x.C;
        var m = await SeedLabMasterAsync(c.S.Tenant);
        await SetDaysAsync(c.Admin, SinceLastVisitDays, 42);
        await SetDaysAsync(c.Admin, LabDays, N);
        await ExtractOkAsync(c.S.Clerk); // P1・P2 の作業（目安と最後の受診）
        await FinalizedLabAsync(c.S, m, x.P2.Id, x.E2, "same_day"); // 次に読めれば、検査漏れの作業ができる
        await SeedBookedAsync(c.S, x.P1.Id, c.Day(10)); // 次に読めれば、P1 の印が変わる
        var old = await PatAsync(c, 3);
        await GuideAtAsync(c, old, -500, -450); // 次に読めれば、新しい作業ができる。予定をもう一度読む患者
        var before = await CareSnapshotAsync(c);
        var failed = 0;
        var seen = 0;
        Spy.Fail = r =>
        {
            var hit = which == "目安の検索" ? IsGuideRead(r) : r.ResourceType == "Appointment" && IsFor(r, old.Id) && ++seen > 1;
            if (hit) failed++;
            return hit;
        };

        var response = await ExtractAsync(c.S.Clerk);

        Assert.True(failed > 0, "読みを失敗させていない（試験の前提）");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal((1, 1), (await RunCountAsync(c, "source_failed"), await RunCountAsync(c, "completed")));
        Assert.Equal(before, await CareSnapshotAsync(c));

        Spy.Fail = null; // 対照：読めれば、3つとも書く
        await ExtractOkAsync(c.S.Clerk);
        Assert.NotNull(await OpenTaskAsync(c, old));
        Assert.NotNull(await OpenTaskAsync(c, x.P2, LabKind));
        Assert.Equal("no_longer_matching", (string?)await ScalarAdminAsync("SELECT last_match_state FROM care.task WHERE id = @i", ("i", (await OpenTaskAsync(c, x.P1))!.Value)));
    }

    /// <summary>読みの口が 422（1人の目安が500件を超えた）を返したときも、同じ扱い（8節）。実際に501件ある患者の検索は Issue561GuideReadTests の NB-3 が確かめる。</summary>
    [Fact]
    [Trait("Req", "NB-12")]
    [Trait("Hazard", "HZ-202")]
    public async Task NB12_opening_a_task_while_the_guide_search_fails_still_shows_the_patient_and_says_the_guide_cannot_be_read()
    {
        var x = await TwoOverdueAsync();
        var c = x.C;
        await ExtractOkAsync(c.S.Clerk);
        var task = (await OpenTaskAsync(c, x.P1))!.Value;
        var normal = await TaskDetailAsync(c.S.Clerk, task);
        Spy.Fail = IsGuideRead;

        var detail = await TaskDetailAsync(c.S.Clerk, task);

        AssertGuideHidden(detail);
        Assert.False(string.IsNullOrEmpty((string?)GuideOf(detail)["unreadableReason"]));
        Assert.True((bool)detail["patient"]!["readable"]!);
        Assert.Equal((string?)normal["patient"]!["name"], (string?)detail["patient"]!["name"]);
        Assert.Equal(normal["triggers"]!.ToJsonString(), detail["triggers"]!.ToJsonString()); // 拾った理由（保存した行）は出す
    }
}
