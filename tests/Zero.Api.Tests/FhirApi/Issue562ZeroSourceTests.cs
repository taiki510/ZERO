using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 検査漏れの抽出（#562、リスクA）を、本体の指示・結果（連携元の種類 zero）で通して動かす受入試験：
/// 本体の行から拾い、結果の結び付けと取消に従うこと、読まない条件（LM-8・LM-9・LM-10）、別の患者の混入（LM-10）、片方の読みの失敗（LM-12）、目印（LM-4 の(2)）、
/// 遠い日付の指示と早めに採った結果の2段の読み（LM-1・4.4）。LM-10 と LM-12 は、抽出と、作業の詳細（その場で読み直す別の道）の両方で見る。
/// 設計メモ docs/specs/missed-lab-follow-up.md 4.4・5・7.2・10.1。規則の細かい境目は架空の連携元の試験（CareSupport/Issue562*.cs）が確かめる。
/// </summary>
[Trait("Issue", "562")]
public sealed class Issue562ZeroSourceTests : Issue562ZeroTestBase
{
    private static JsonArray? EntriesOf(JsonNode entry) => entry["resource"]?["entry"] as JsonArray;

    /// <summary>患者の引きの応答で、この番号の患者だけを書き換える。</summary>
    private static Action<Zero.Contracts.FhirRead.FhirReadRequest, JsonNode> PatientRewrite(string patientId, Action<JsonObject> change) => (request, entry) =>
    {
        if (request.ResourceType != "Patient") return;
        var direct = entry["resource"] as JsonObject;
        var found = (string?)direct?["resourceType"] == "Patient" ? [direct!] : (EntriesOf(entry) ?? []).Select(e => e!["resource"]!.AsObject()).ToList();
        foreach (var patient in found.Where(p => (string?)p["id"] == patientId)) change(patient);
    };

    // ---------- 本体の指示・結果で拾い、結び付けと取消に従う ----------

    [Fact]
    [Trait("Req", "LM-1")]
    [Trait("Req", "LM-9")]
    public async Task LM1_LM9_a_real_order_without_a_result_is_picked_up_after_14_days_and_the_marks_follow_linking_and_unlinking_of_the_result()
    {
        var o = await OverdueSetupAsync();
        var c = o.C;

        await ExtractOkAsync(c);

        var task1 = await OpenTaskAsync(c, c.N1);
        var task2 = await OpenTaskAsync(c, c.N2);
        Assert.True(task1 is not null && task2 is not null, "本体の14日前の指示が拾われていない");
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM care.task_trigger WHERE task_id = @i", ("i", task1.Value))); // 次回の受診時の O1 は理由に入らない
        Assert.EndsWith(o.Order1, (string)(await ScalarAdminAsync("SELECT reference_ref FROM care.task_trigger WHERE task_id = @i", ("i", task1.Value)))!, StringComparison.Ordinal);

        // P1 の指示に結果が結び付く → P1 だけ「当たらなくなった」
        await ImportOkAsync(c.S.Clerk, File([R("LR-1", o.Order1, c.N1, c.Today)]));
        await ExtractOkAsync(c);
        Assert.Equal("no_longer_matching", await TaskColumnAsync(task1.Value, "last_match_state"));
        Assert.Equal("true", await TaskColumnAsync(task1.Value, "lab_reasons_resolved"));
        Assert.Equal("matching", await TaskColumnAsync(task2.Value, "last_match_state"));

        // 結び付けを取り消す（別の患者の結果だった）→ また結果なしに戻る
        AssertSuccess(await UnlinkAsync(c.S.Clerk, await ReportIdAsync(c, "LR-1"), 1, c.P1));
        await ExtractOkAsync(c);
        Assert.Equal("matching", await TaskColumnAsync(task1.Value, "last_match_state"));
        Assert.Equal("false", await TaskColumnAsync(task1.Value, "lab_reasons_resolved"));
    }

    [Fact]
    [Trait("Req", "LM-9")]
    public async Task LM9_cancelling_the_real_order_resolves_the_reason_and_the_other_patient_is_unchanged()
    {
        var o = await OverdueSetupAsync();
        var c = o.C;
        await ExtractOkAsync(c);
        var task1 = (await OpenTaskAsync(c, c.N1))!.Value;
        var task2 = (await OpenTaskAsync(c, c.N2))!.Value;

        AssertSuccess(await CancelLabAsync(c.S.Physician, o.Order1, c.P1, c.E1, o.Version1));
        await ExtractOkAsync(c);

        Assert.Equal("no_longer_matching", await TaskColumnAsync(task1, "last_match_state"));
        Assert.Equal("true", await TaskColumnAsync(task1, "lab_reasons_resolved")); // 指示が終わった
        Assert.Equal("matching", await TaskColumnAsync(task2, "last_match_state"));
    }

    [Fact]
    [Trait("Req", "LM-5")]
    public async Task LM5_the_extraction_reads_labs_by_the_two_searches_only_and_reports_only_for_patients_with_an_active_order()
    {
        var o = await OverdueSetupAsync();
        var c = o.C;
        // P2 の指示をすべて取り消す → P2 は有効な指示がないので、結果を読まない（4.4 の2）
        AssertSuccess(await CancelLabAsync(c.S.Physician, c.O2, c.P2, c.E2, c.V2));
        var version2 = (Guid)(await ScalarAdminAsync("SELECT id FROM orders.lab_order_version WHERE lab_order_id = @o", ("o", Guid.Parse(o.Order2))))!;
        AssertSuccess(await CancelLabAsync(c.S.Physician, o.Order2, c.P2, c.E2, version2.ToString()));

        await ExtractOkAsync(c);

        Assert.Equal([c.P1, c.P2], Sorted(Spy.LabPatients("ServiceRequest"), c.P1));
        Assert.Equal([c.P1], Spy.LabPatients("DiagnosticReport"));
        Assert.All(Spy.LabReads, r =>
        {
            Assert.Null(r.Id);
            Assert.Contains(r.Parameters, p => p.Key == "category" && p.Value == LabCategory);
        });
        Assert.Equal(2, Spy.LabReads.Count(r => r.ResourceType == "ServiceRequest" && r.Parameters.Any(p => p.Key == "authored")));
        Assert.Equal(2, Spy.LabReads.Count(r => r.ResourceType == "ServiceRequest" && r.Parameters.Any(p => p.Key == "occurrence")));
        Assert.Null(await OpenTaskAsync(c, c.N2));
        Assert.NotNull(await OpenTaskAsync(c, c.N1));
    }

    private static List<string> Sorted(IEnumerable<string> patients, string first) => patients.OrderBy(p => p == first ? 0 : 1).ToList();

    // ---------- LM-1：遠い日付の指示と、早めに採った結果（4.4 の2段の読み） ----------

    /// <summary>試験の時計での今日（D0）の、days 日後の日付。</summary>
    private string Day(int days) =>
        DateOnly.FromDateTime(Clock.GetUtcNow().ToOffset(TimeSpan.FromHours(9)).DateTime).AddDays(days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>指示の確定した日（日本の日付）。</summary>
    private async Task<string> FinalizedOnAsync(string order) =>
        (string)(await ScalarAdminAsync("SELECT (finalized_at AT TIME ZONE 'Asia/Tokyo')::date::text FROM orders.lab_order_version WHERE lab_order_id = @o", ("o", Guid.Parse(order))))!;

    /// <summary>試験の時計を450日進めて、2人を登録する。本体の指示はどれも D-450 に確定したことになる。O1・O2（次回の受診時）は400日の外で、読まれない。</summary>
    private async Task<(LrCtx C, Browser Admin)> FarSetupAsync()
    {
        AdvanceClockPastNow(450);
        var c = await LrSetupAsync();
        var (admin, _) = await StaffOfAsync(c.S.Tenant, Role.Admin, 91);
        await EnrollAsync(c.S.Physician, c.N1, 1);
        await EnrollAsync(c.S.Physician, c.N2, 2);
        return (c, admin);
    }

    /// <summary>作業の理由の指示の参照が、この指示1件だけであること。</summary>
    private async Task AssertOnlyReasonAsync(Guid task, string order)
    {
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM care.task_trigger WHERE task_id = @i", ("i", task)));
        Assert.EndsWith(order, (string)(await ScalarAdminAsync("SELECT reference_ref FROM care.task_trigger WHERE task_id = @i", ("i", task)))!, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "LM-1")]
    [Trait("Hazard", "HZ-223")]
    public async Task LM1_a_real_order_finalized_450_days_ago_for_a_day_within_400_days_is_picked_up_without_a_result_and_not_with_a_result_collected_before_400_days()
    {
        var (c, admin) = await FarSetupAsync();
        var (order1, _) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1, "date", Day(-36));
        var (order2, _) = await FinalizedLabAsync(c.S, c.M, c.P2, c.E2, "date", Day(-36));
        await ImportOkAsync(c.S.Clerk, File([R("LR-1", order1, c.N1, c.Today)])); // P1 だけ、指示を出した日（D-450）に早めに採った
        Assert.Equal(1, await LiveLinksAsync(c.S.Tenant));
        Assert.True(string.CompareOrdinal(await FinalizedOnAsync(order1), Day(-400)) < 0, "確定した日が400日より前になっていない（試験の前提）");
        await SetDaysAsync(admin, "care.extraction.lab_overdue_days", 14);

        await ExtractOkAsync(c);

        Assert.True(await OpenTaskAsync(c, c.N1) is null, "採血が済んで結果もある患者を「結果なし」と拾っている（400日より前の結果を読み落とした）");
        var task2 = await OpenTaskAsync(c, c.N2);
        Assert.True(task2 is not null, "検査の日だけが400日の中にある、結果のない指示が拾われていない");
        await AssertOnlyReasonAsync(task2.Value, order2);

        // 対照：その結果の結び付けを取り消すと、P1 も拾われる（拾われなかったのは、結果があったから）
        AssertSuccess(await UnlinkAsync(c.S.Clerk, await ReportIdAsync(c, "LR-1"), 1, c.P1));
        await ExtractOkAsync(c);
        var task1 = await OpenTaskAsync(c, c.N1);
        Assert.True(task1 is not null, "結び付けを取り消した指示が拾われていない");
        await AssertOnlyReasonAsync(task1.Value, order1);
    }

    [Fact]
    [Trait("Req", "LM-1")]
    [Trait("Req", "LM-5")]
    [Trait("Hazard", "HZ-223")]
    public async Task LM1_LM5_reports_are_read_from_each_patients_earliest_finalized_active_order_when_it_is_before_400_days()
    {
        var (c, admin) = await FarSetupAsync();
        // P1：D-460 の受付で確定した指示と、D-450 に確定した指示。早いほうの結果は、その間の D-455 に採った
        var earlier = await CreateOkAsync(c.S.Clerk, CreateBody(c.P1, c.S, c.S.Diabetes)); // 今日に作ってからずらすので、E1 と別の診療科にする（same-day-encounter-exists を避ける）
        await ShiftServiceDateAsync(earlier, -10);
        var (early, _) = await FinalizedLabAsync(c.S, c.M, c.P1, earlier, "date", Day(-36));
        await ShiftFinalizedAtAsync(early, 10);
        var (late, _) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1, "date", Day(-37));
        var (order2, _) = await FinalizedLabAsync(c.S, c.M, c.P2, c.E2, "date", Day(-36));
        await ImportOkAsync(c.S.Clerk, File([R("LR-1", early, c.N1, c.Today, collected: Iso(c.Today, -5)), R("LR-2", late, c.N1, c.Today)]));
        Assert.Equal(2, await LiveLinksAsync(c.S.Tenant));
        var from1 = await FinalizedOnAsync(early);
        var from2 = await FinalizedOnAsync(order2);
        Assert.True(string.CompareOrdinal(from1, from2) < 0, "2人の最も早い確定日が違っていない（試験の前提）");
        await SetDaysAsync(admin, "care.extraction.lab_overdue_days", 14);
        Spy.Clear();

        await ExtractOkAsync(c);

        Assert.True(await OpenTaskAsync(c, c.N1) is null, "早いほうの指示の結果（遅いほうの確定日より前に採った）を読み落として、P1 を拾っている");
        var task2 = await OpenTaskAsync(c, c.N2);
        Assert.True(task2 is not null, "P2 の結果のない指示が拾われていない");
        await AssertOnlyReasonAsync(task2.Value, order2);
        Assert.Equal([$"ge{from1}"], ReportDatesOf(c.P1)); // 患者ごとに、その患者の最も早い確定日から（4.4 の2）
        Assert.Equal([$"ge{from2}"], ReportDatesOf(c.P2));
    }

    /// <summary>この患者の報告の読みに付いた date の値。</summary>
    private List<string> ReportDatesOf(string patient) => Spy.LabReads
        .Where(r => r.ResourceType == "DiagnosticReport" && r.Parameters.Any(p => p.Key == "patient" && p.Value == patient))
        .SelectMany(r => r.Parameters.Where(p => p.Key == "date").Select(p => p.Value)).ToList();

    /// <summary>指示の確定した日時を days 日前へずらす（確定した版は追記だけなので、この接続だけトリガーを動かさない。Issue534LabReviewTestBase の V9 と同じ手）。</summary>
    private async Task ShiftFinalizedAtAsync(string order, int days)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var replica = new NpgsqlCommand("SET LOCAL session_replication_role = replica", connection, tx)) await replica.ExecuteNonQueryAsync(Ct);
        await using (var update = new NpgsqlCommand("UPDATE orders.lab_order_version SET finalized_at = finalized_at - make_interval(days => @d) WHERE lab_order_id = @o", connection, tx))
        {
            update.Parameters.AddWithValue("d", days);
            update.Parameters.AddWithValue("o", Guid.Parse(order));
            Assert.Equal(1, await update.ExecuteNonQueryAsync(Ct));
        }

        await tx.CommitAsync(Ct);
    }

    // ---------- LM-8：使っていないときは読まない ----------

    [Fact]
    [Trait("Req", "LM-8")]
    public async Task LM8_with_only_the_visit_condition_no_lab_read_is_sent_by_the_extraction_or_by_opening_a_task()
    {
        var o = await OverdueSetupAsync(useLab: false);
        var c = o.C;
        await SetDaysAsync(o.Admin, "care.extraction.since_last_visit_days", 14); // 最後の受診から14日：受診中断として拾われる

        await ExtractOkAsync(c);

        Assert.Empty(Spy.LabReads);
        Assert.NotEmpty(Spy.Requests); // 対照：読みそのものは包みを通っている
        var visit = await OpenTaskAsync(c, c.N1, "missed_visit_follow_up");
        Assert.True(visit is not null, "受診中断の作業がない");
        Assert.Null(await OpenTaskAsync(c, c.N1));
        Spy.Clear();
        await TaskDetailAsync(c.S.Clerk, visit.Value);
        Assert.Empty(Spy.LabReads);
    }

    [Fact]
    [Trait("Req", "LM-8")]
    public async Task LM8_after_the_lab_condition_is_turned_off_or_its_setting_becomes_unreadable_the_remaining_task_is_opened_without_reading_labs()
    {
        var o = await OverdueSetupAsync();
        var c = o.C;
        await ExtractOkAsync(c);
        var task = (await OpenTaskAsync(c, c.N1))!.Value;
        Spy.Clear();
        var used = await TaskDetailAsync(c.S.Clerk, task);
        Assert.True((bool)used["labReadable"]!);
        Assert.Contains(c.P1, Spy.LabPatients("ServiceRequest")); // 対照：使っている間は読む
        Assert.DoesNotContain(c.P2, Spy.LabPatients("ServiceRequest")); // 開いた作業の患者だけ

        await SetDaysAsync(o.Admin, "care.extraction.lab_overdue_days", null, 1);
        Spy.Clear();
        var off = await TaskDetailAsync(c.S.Clerk, task);
        Assert.Empty(Spy.LabReads);
        AssertLabUnreadable(off, "condition-not-in-use");

        // 設定の値を、読めない形に壊す（管理用の接続。業務の道では入らない）
        var broken = await CountAsync("WITH u AS (UPDATE care.setting SET value = '{\"days\": 99999}'::jsonb WHERE tenant_id = @t AND key = 'care.extraction.lab_overdue_days' RETURNING 1) SELECT count(*) FROM u",
            ("t", c.S.Tenant.Id));
        Assert.True(broken > 0, "設定の行を壊せていない（試験の前提）");
        Spy.Clear();
        var unreadable = await TaskDetailAsync(c.S.Clerk, task);
        Assert.Empty(Spy.LabReads);
        AssertLabUnreadable(unreadable, "setting-unreadable");
    }

    private static void AssertLabUnreadable(JsonNode detail, string? reason)
    {
        Assert.False((bool)detail["labReadable"]!);
        if (reason is not null) Assert.Equal(reason, (string?)detail["labUnreadableReason"]);
        foreach (var field in new[] { "labOrders", "resultsWithoutOrderCount" })
        {
            Assert.True(detail.AsObject().ContainsKey(field), $"項目 {field} がない");
            Assert.True(detail[field] is null, $"{field} が null でない（読んでいないのに数や一覧が出ている）");
        }
    }

    // ---------- LM-10：読んではいけない患者の検査は読まない ----------

    public static TheoryData<string> UnreadablePatients => ["死亡", "使われていない記録", "生年月日が違う"];

    private static Action<JsonObject> ChangeOf(string scene) => patient =>
    {
        switch (scene)
        {
            case "死亡": patient["deceasedBoolean"] = true; break;
            case "使われていない記録": patient["active"] = false; break;
            default: patient["birthDate"] = "1955-02-03"; break;
        }
    };

    [Theory]
    [MemberData(nameof(UnreadablePatients))]
    [Trait("Req", "LM-10")]
    public async Task LM10_no_lab_read_is_sent_for_a_patient_who_is_deceased_inactive_or_whose_birth_date_differs(string scene)
    {
        var o = await OverdueSetupAsync();
        var c = o.C;
        await ExtractOkAsync(c); // 作業のある状態を先に作る
        var task = (await OpenTaskAsync(c, c.N1))!.Value;
        Spy.Rewrite = PatientRewrite(c.P1, ChangeOf(scene));

        Spy.Clear();
        await ExtractOkAsync(c);
        Assert.Equal([c.P2], Spy.LabPatients("ServiceRequest")); // P1 の検査は読まず、P2 は読む
        Assert.Equal([c.P2], Spy.LabPatients("DiagnosticReport"));
        Assert.Equal(scene == "生年月日が違う" ? "unreadable" : "out_of_scope", await TaskColumnAsync(task, "last_match_state")); // 5.4（受診中断と同じ）

        Spy.Clear();
        var detail = await TaskDetailAsync(c.S.Clerk, task);
        Assert.NotEmpty(Spy.Requests); // 対照：患者の引きは送っている
        Assert.Empty(Spy.LabReads);
        AssertLabUnreadable(detail, scene == "生年月日が違う" ? null : "source-state");
    }

    [Theory]
    [MemberData(nameof(UnreadablePatients))]
    [Trait("Req", "LM-9")]
    [Trait("Req", "LM-10")]
    public async Task LM9_LM10_after_the_enrollment_ended_the_remaining_task_of_such_a_patient_is_still_opened_without_reading_labs(string scene)
    {
        var o = await OverdueSetupAsync();
        var c = o.C;
        await ExtractOkAsync(c);
        var task = (await OpenTaskAsync(c, c.N1))!.Value;
        await EndEnrollmentAsync(c, c.N1);

        // 対照：登録が終わっただけなら、理由の指示を読んで出す（7.2・12.8 の5）
        Spy.Clear();
        var ended = await TaskDetailAsync(c.S.Clerk, task);
        Assert.True((bool)ended["labReadable"]!);
        Assert.Contains(c.P1, Spy.LabPatients("ServiceRequest"));

        Spy.Rewrite = PatientRewrite(c.P1, ChangeOf(scene));
        Spy.Clear();
        var detail = await TaskDetailAsync(c.S.Clerk, task);
        Assert.Empty(Spy.LabReads);
        AssertLabUnreadable(detail, null);
    }

    private async Task EndEnrollmentAsync(LrCtx c, string number)
    {
        var id = (Guid)(await ScalarAdminAsync("SELECT id FROM care.enrollment WHERE tenant_id = @t AND patient_key_value = @n AND status = 'active'", ("t", c.S.Tenant.Id), ("n", number)))!;
        var version = (int)await CountAsync("SELECT version FROM care.enrollment WHERE id = @i", ("i", id));
        var response = await c.S.Physician.PostAsync($"{Care}/enrollments/{id}/end", new JsonObject
        {
            ["patientKey"] = CareKey(number), ["expectedVersion"] = version, ["reason"] = "transferred", ["note"] = "試験",
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ---------- LM-10：別の患者のリソースが束の応答に混ざる ----------

    [Theory]
    [InlineData("ServiceRequest", "患者の参照が別の患者")]
    [InlineData("DiagnosticReport", "患者の参照が別の患者")]
    [InlineData("ServiceRequest", "患者の参照がない")]
    [InlineData("DiagnosticReport", "患者の参照がない")]
    [Trait("Req", "LM-10")]
    public async Task LM10_an_order_or_report_of_another_patient_in_the_batch_fails_the_whole_extraction_and_changes_nothing(string type, string scene)
    {
        var o = await OverdueSetupAsync();
        var c = o.C;
        await ImportOkAsync(c.S.Clerk, File([R("LR-1", c.O1, c.N1, c.Today), R("LR-2", c.O2, c.N2, c.Today, person: 2)])); // どちらの患者にも報告が1件ある
        var before = await CareSnapshotAsync(c);
        var replaced = 0;
        Spy.Rewrite = LabRewrite(type, c.P1, resource =>
        {
            ReplaceSubject(resource, scene, c.P2);
            replaced++;
        });

        var response = await ExtractAsync(c);

        Assert.True(replaced > 0, "応答を差し替えていない（試験の前提）");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(1, await RunCountAsync(c, "source_failed"));
        Assert.Equal(before, await CareSnapshotAsync(c));

        Spy.Rewrite = null; // 対照：混ざらなければ拾う
        await ExtractOkAsync(c);
        Assert.NotEqual(before, await CareSnapshotAsync(c));
    }

    /// <summary>この患者の検査の読みの応答で、この種類のリソースだけを書き換える。</summary>
    private static Action<Zero.Contracts.FhirRead.FhirReadRequest, JsonNode> LabRewrite(string type, string patientId, Action<JsonObject> change) => (request, entry) =>
    {
        if (request.ResourceType != type || !request.Parameters.Any(p => p.Key == "patient" && p.Value == patientId)) return;
        foreach (var item in EntriesOf(entry) ?? []) change(item!["resource"]!.AsObject());
    };

    private static void ReplaceSubject(JsonObject resource, string scene, string otherPatient)
    {
        if (scene == "患者の参照がない") resource.Remove("subject");
        else resource["subject"] = new JsonObject { ["reference"] = $"Patient/{otherPatient}" };
    }

    [Theory]
    [InlineData("ServiceRequest", "患者の参照が別の患者")]
    [InlineData("DiagnosticReport", "患者の参照が別の患者")]
    [InlineData("ServiceRequest", "患者の参照がない")]
    [InlineData("DiagnosticReport", "患者の参照がない")]
    [Trait("Req", "LM-10")]
    [Trait("Hazard", "HZ-226")]
    public async Task LM10_opening_a_task_never_shows_an_order_or_result_when_the_read_contains_another_patients_order_or_report(string type, string scene)
    {
        var (c, task) = await OpenedTaskWithResultAsync();
        var normal = await TaskDetailAsync(c.S.Clerk, task);
        AssertResultShown(normal); // 対照：混ざらなければ、結果があると出る
        var before = await CareSnapshotAsync(c);
        var replaced = 0;
        Spy.Rewrite = LabRewrite(type, c.P1, resource =>
        {
            ReplaceSubject(resource, scene, c.P2);
            replaced++;
        });

        var mixed = await TaskDetailAsync(c.S.Clerk, task);

        Assert.True(replaced > 0, "応答を差し替えていない（試験の前提）");
        AssertLabUnreadable(mixed, "source-unavailable"); // 混ざった応答は、連携元が読めないのと同じ（fhir-read-batch.md 8.2 の5）
        AssertOnlyLabIsMissing(normal, mixed);
        Assert.Equal(before, await CareSnapshotAsync(c));

        Spy.Rewrite = null;
        AssertResultShown(await TaskDetailAsync(c.S.Clerk, task));
    }

    // ---------- 詳細を開いたとき（LM-10・LM-12）の共通の部品 ----------

    /// <summary>P1 の検査漏れの作業を開いた後に、理由の指示へ結果を1件結び付けた場面（指示の読みも報告の読みも1件以上を返す）。</summary>
    private async Task<(LrCtx C, Guid Task)> OpenedTaskWithResultAsync()
    {
        var o = await OverdueSetupAsync();
        var c = o.C;
        await ExtractOkAsync(c);
        var task = (await OpenTaskAsync(c, c.N1))!.Value;
        await ImportOkAsync(c.S.Clerk, File([R("LR-1", o.Order1, c.N1, c.Today)]));
        Assert.Equal(1, await LiveLinksAsync(c.S.Tenant));
        return (c, task);
    }

    private static void AssertResultShown(JsonNode detail)
    {
        Assert.True((bool)detail["labReadable"]!);
        Assert.Equal("result_linked", (string?)Assert.Single(detail["labOrders"]!.AsArray())!["state"]);
        Assert.Equal(0, (int)detail["resultsWithoutOrderCount"]!);
    }

    /// <summary>検査だけが読めないとき、患者の項目と、保存した理由・印は、読めたときと同じに出る（7.2 の「ほかの項目は出す」）。</summary>
    private static void AssertOnlyLabIsMissing(JsonNode normal, JsonNode detail)
    {
        Assert.True((bool)detail["patient"]!["readable"]!);
        Assert.False(string.IsNullOrEmpty((string?)detail["patient"]!["name"]), "患者の氏名が出ていない");
        foreach (var field in new[] { "patient", "phone", "triggers", "lastVisitDate", "matchState", "matchStateAsOf", "uncoveredOrderCount", "labReasonsResolved", "enrollment" })
        {
            Assert.True(detail.AsObject().ContainsKey(field), $"項目 {field} がない");
            Assert.True(JsonNode.DeepEquals(normal[field], detail[field]), $"検査だけが読めないのに、項目 {field} が読めたときと違う");
        }
    }

    // ---------- LM-12：片方の読みだけの失敗 ----------

    [Theory]
    [InlineData("ServiceRequest", "authored")]
    [InlineData("ServiceRequest", "occurrence")]
    [InlineData("DiagnosticReport", "date")]
    [Trait("Req", "LM-12")]
    public async Task LM12_when_only_one_of_the_lab_reads_fails_nothing_changes_including_missed_visit_tasks_and_one_failed_run_remains(string type, string parameter)
    {
        var o = await OverdueSetupAsync();
        var c = o.C;
        await SetDaysAsync(o.Admin, "care.extraction.since_last_visit_days", 14);
        var before = await CareSnapshotAsync(c);
        Spy.Fail = r => r.ResourceType == type && r.Parameters.Any(p => p.Key == parameter);

        var response = await ExtractAsync(c);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(1, await RunCountAsync(c, "source_failed"));
        Assert.Equal(0, await RunCountAsync(c, "completed"));
        Assert.Equal(before, await CareSnapshotAsync(c));

        Spy.Fail = null; // 対照：失敗させなければ、受診中断と検査漏れの両方の作業ができる
        await ExtractOkAsync(c);
        Assert.NotNull(await OpenTaskAsync(c, c.N1, "missed_visit_follow_up"));
        Assert.NotNull(await OpenTaskAsync(c, c.N1));
    }

    [Theory]
    [InlineData("ServiceRequest", "authored")]
    [InlineData("ServiceRequest", "occurrence")]
    [InlineData("DiagnosticReport", "date")]
    [Trait("Req", "LM-12")]
    public async Task LM12_opening_a_task_while_only_one_of_the_lab_reads_fails_says_source_unavailable_and_still_shows_the_patient(string type, string parameter)
    {
        var (c, task) = await OpenedTaskWithResultAsync();
        var normal = await TaskDetailAsync(c.S.Clerk, task);
        AssertResultShown(normal);
        var failed = 0;
        Spy.Fail = r =>
        {
            if (r.ResourceType != type || !r.Parameters.Any(p => p.Key == parameter)) return false;
            failed++;
            return true;
        };

        var detail = await TaskDetailAsync(c.S.Clerk, task);

        Assert.True(failed > 0, "検査の読みを失敗させていない（試験の前提）");
        AssertLabUnreadable(detail, "source-unavailable"); // 空の一覧（結果のない指示がない）と読ませない
        AssertOnlyLabIsMissing(normal, detail);

        Spy.Fail = null; // 対照：読めるようになれば、また出る
        AssertResultShown(await TaskDetailAsync(c.S.Clerk, task));
    }

    [Fact]
    [Trait("Req", "LM-12")]
    public async Task LM12_opening_a_task_whose_patients_lab_record_is_malformed_says_malformed_and_still_shows_the_patient()
    {
        var (c, task) = await OpenedTaskWithResultAsync();
        var normal = await TaskDetailAsync(c.S.Clerk, task);
        AssertResultShown(normal);
        var broken = 0;
        Spy.Rewrite = LabRewrite("ServiceRequest", c.P1, resource =>
        {
            if (!resource.Remove("occurrenceDateTime")) return;
            resource["occurrencePeriod"] = new JsonObject { ["start"] = c.Today }; // 日時以外の形（4.4。抽出の側の試験と同じ崩し方）
            broken++;
        });

        var detail = await TaskDetailAsync(c.S.Clerk, task);

        Assert.True(broken > 0, "記録の形を崩していない（試験の前提）");
        AssertLabUnreadable(detail, "malformed");
        AssertOnlyLabIsMissing(normal, detail);

        Spy.Rewrite = null;
        AssertResultShown(await TaskDetailAsync(c.S.Clerk, task));
    }

    // ---------- LM-4 の(2)：目印 ----------

    [Fact]
    [Trait("Req", "LM-4")]
    public async Task LM4_marked_test_names_codes_values_units_laboratory_accession_and_physician_never_appear_in_the_searches_care_responses_logs_or_care_tables()
    {
        // 緊急の印・検体は、目印の文字を入れられる欄がない（決まった値の列）ので、LM-4 の(1) の要素の一覧で確かめる。
        // 台帳に登録した職員の ID は care の表に残るのが正しい（care-followup.md 5.2 の started_by）。指示した医師が検査の側から流れ込まないことを見分けるため、
        // 登録・設定・抽出・閲覧は、指示した医師とは別の職員が行う。職員の候補（GET /staff-candidates）は職員の一覧そのものなので、ここでは見ない。
        AdvanceClockPastNow(14);
        var c = await LrSetupAsync();
        await MarkMastersAsync(c);
        var (order, _) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1, "same_day");
        await ImportOkAsync(c.S.Clerk, File([R("ACC-MEJIRUSHI", c.O1, c.N1, c.Today, itemName: "メジルシ結果名", value: "97.53", unit: "mejirushi/L")]));
        var (admin, _) = await StaffOfAsync(c.S.Tenant, Role.Admin, 91);
        var (nurse, nurseStaff) = await StaffOfAsync(c.S.Tenant, Role.Nurse, 92);
        await EnrollAsync(nurse, c.N1, 1);
        await SetDaysAsync(admin, "care.extraction.lab_overdue_days", 14);
        var logsBefore = Logs.Lines.Count;

        await ExtractOkAsync(c);
        var task = (await OpenTaskAsync(c, c.N1))!.Value;
        var bodies = new List<(string Where, string Text)>
        {
            ("指示の検索", (await OrdersAsync(c.S.Clerk, c.P1)).Json),
            ("報告の検索", (await ReportsAsync(c.S.Clerk, c.P1)).Json),
        };
        foreach (var path in new[] { "/conditions", "/tasks?state=open", "/tasks?state=closed", $"/tasks/{task}", $"/tasks/{task}/fhir", "/extraction-runs/latest" })
        {
            var response = await c.S.Clerk.GetAsync(Care + path);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path} が {(int)response.StatusCode}");
            bodies.Add((path, await response.Content.ReadAsStringAsync(Ct)));
        }

        // 台帳の読みは、患者の鍵を URL に出さない検索の口だけ（care-followup.md 8.1）
        var search = await c.S.Clerk.PostAsync($"{Care}/enrollments/search", new JsonObject { ["patientKey"] = CareKey(c.N1) });
        Assert.True(search.StatusCode == HttpStatusCode.OK, $"台帳の検索が {(int)search.StatusCode}");
        var ledger = await search.Content.ReadAsStringAsync(Ct);
        Assert.Contains("diabetes", ledger, StringComparison.Ordinal); // 対照：台帳の行が返っている
        bodies.Add(("台帳の検索", ledger));

        var extraction = await ExtractAsync(c);
        Assert.True(extraction.StatusCode == HttpStatusCode.OK, $"抽出が {(int)extraction.StatusCode}");
        bodies.Add(("抽出の応答", await extraction.Content.ReadAsStringAsync(Ct)));
        foreach (var table in await CareTablesAsync()) bodies.Add(($"care.{table}", await ValueColumnsTextAsync($"care.{table}", "true")));
        bodies.Add(("ログ", string.Join('\n', Logs.Lines.Skip(logsBefore))));

        Assert.Contains(order, bodies[0].Text, StringComparison.Ordinal); // 対照：目印の付いた指示そのものは返っている
        var physician = c.S.PhysicianStaff.StaffId.ToString();
        string[] marks = ["メジルシ", "ACC-MEJIRUSHI", "mejirushi", "97.53", Hba1c, Fpg, physician, c.S.PhysicianStaff.User.DisplayName];
        foreach (var (where, text) in bodies)
            foreach (var mark in marks)
                Assert.False(text.Contains(mark, StringComparison.OrdinalIgnoreCase), $"{where} に、検査の中身か人の目印 {mark} が出ている");

        // 職員の ID は uuid の列に入り、上の ValueColumnsTextAsync は uuid の列を外す（#726）。医師の ID は、行の全部の列で見る。
        Assert.Equal(physician, (string?)await ScalarAdminAsync("SELECT finalized_by::text FROM orders.lab_order_version WHERE lab_order_id = @o", ("o", Guid.Parse(order)))); // 対照：指示した医師
        var rows = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var table in await CareTablesAsync())
            rows[table] = (string)(await ScalarAdminAsync($"SELECT coalesce(string_agg(to_jsonb(x)::text, ' '), '') FROM care.{table} x"))!;
        Assert.Contains(nurseStaff.StaffId.ToString(), rows["enrollment"], StringComparison.Ordinal); // 対照：uuid の列の職員の ID が見えている
        Assert.Contains(order, rows["task_trigger"], StringComparison.Ordinal); // 対照：指示の参照は入っている
        foreach (var (table, text) in rows)
            Assert.False(text.Contains(physician, StringComparison.OrdinalIgnoreCase), $"care.{table} に、指示した医師の職員 ID が入っている");
    }

    /// <summary>マスタの検査の名前と検査会社の名前を目印にする。目印が本当に入ったことも確かめる。</summary>
    private async Task MarkMastersAsync(LrCtx c)
    {
        Assert.True(await CountAsync("WITH u AS (UPDATE orders.lab_result_source SET name = 'メジルシ検査センター' WHERE tenant_id = @t RETURNING 1) SELECT count(*) FROM u", ("t", c.S.Tenant.Id)) == 1);
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        // 配布版は追記だけ（トリガーが止める）なので、この試験のDBのこの接続だけ、トリガーを動かさない設定で書き換える
        foreach (var sql in new[] { "SET LOCAL session_replication_role = replica", "UPDATE orders.lab_test SET name = 'メジルシ' || code WHERE tenant_id = @t" })
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            if (sql.Contains("@t", StringComparison.Ordinal)) command.Parameters.AddWithValue("t", c.S.Tenant.Id);
            var rows = await command.ExecuteNonQueryAsync(Ct);
            if (sql.StartsWith("UPDATE", StringComparison.Ordinal)) Assert.True(rows > 0, "検査の名前に目印が入っていない（試験の前提）");
        }

        await tx.CommitAsync(Ct);
    }

    private async Task<string[]> CareTablesAsync() =>
        ((string)(await ScalarAdminAsync("SELECT string_agg(tablename, ',' ORDER BY tablename) FROM pg_tables WHERE schemaname = 'care' AND tablename NOT LIKE '\\_\\_%'"))!).Split(',');
}
