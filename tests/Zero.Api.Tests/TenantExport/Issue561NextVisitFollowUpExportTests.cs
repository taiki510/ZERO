using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.CareSupport;
using static Zero.Api.Tests.CareSupport.Issue562Resources;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 「次回の目安」で拾った作業の書き出し・取り込み（#561、リスクA）の受入試験（NB-14）。実装前の受入テスト。
/// 決め方：docs/specs/next-visit-follow-up.md 6.1・6.2。危険事象 HZ-203（拾い直し）・HZ-313（取り込みで取り違える・壊れた印が入る）。
/// 元の側と取り込み先の連携元は、どちらも架空の連携元（fixture）。目安の参照は本体の目安の表にないので、往復が通れば「目安があるかを照らさない」（6.2）も確かめたことになる。
/// 推測した点：
/// E1 足した項目の名前は、列名の camelCase（nextVisitOverdueDays・visitOrBookingFound）。
/// E2 拒む規則の符号は設計メモにないので、符号は見ず、全体を拒むこと・ファイルの名前が出ること・値が出ないことだけを確かめる。
/// E3 この試験を書いた時点の main の形の版は 32。先にほかの PR が版を上げたら、実装の PR で <see cref="PreviousFormatVersion"/> を合わせる。
/// 架空のデータだけを使う。
/// </summary>
[Trait("Issue", "561")]
public sealed class Issue561NextVisitFollowUpExportTests : TenantExportTestBase
{
    private const string Care = "/api/care";
    private const string CodeA = "kakuu-01";
    private const string VisitKind = "missed_visit_follow_up";
    private const string LabKind = "missed_lab_follow_up";
    private const string GuideCondition = "next_visit_unbooked";
    private const string TaskFile = "care/task.ndjson";
    private const string TriggerFile = "care/task_trigger.ndjson";
    private const string RunFile = "care/extraction_run.ndjson";
    private const string AddedToTask = "visitOrBookingFound";
    private const string AddedToRun = "nextVisitOverdueDays";
    private const int PreviousFormatVersion = 32;
    private static readonly string[] CareTables = ["enrollment", "task", "task_trigger", "extraction_run", "contact_attempt", "task_assignment"];

    private static readonly Dictionary<string, string?> Sources = new()
    {
        [$"CareSupport:Sources:{CodeA}:Kind"] = "fixture",
        [$"CareSupport:Sources:{CodeA}:PatientIdentifierSystem"] = PatientIdentifierSystem,
    };

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        foreach (var (name, value) in Sources) builder.UseSetting(name, value);
    }

    private sealed record Clinic(TestTenant Tenant, TestStaff Staff, Browser Browser);

    // ======================= 操作（通常の API だけ） =======================

    private DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Clock.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo")).DateTime);

    private static async Task OkAsync(HttpResponseMessage response)
    {
        using (response)
            Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage?.RequestUri?.AbsolutePath}：{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
    }

    private async Task<Clinic> ClinicAsync(int? guideDays)
    {
        var tenant = await CreateTenantAsync(CodeA, "架空第一クリニック");
        var staff = await CreateStaffAsync(tenant, "test-admin-01", "試験 管理者一", Role.Admin, Role.Physician);
        var browser = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await browser.LoginAsync(staff.User, Clock.GetUtcNow())).StatusCode);
        var c = new Clinic(tenant, staff, browser);
        await SetDaysAsync(c, "care.extraction.since_last_visit_days", 42);
        await SetDaysAsync(c, DaysKey, 14);
        if (guideDays is { } days) await SetDaysAsync(c, Issue561Resources.GuideDaysKey, days);
        return c;
    }

    private static async Task SetDaysAsync(Clinic c, string key, int days) =>
        await OkAsync(await c.Browser.SendAsync(HttpMethod.Put, $"/api/settings/{key}", new JsonObject
        {
            ["value"] = new JsonObject { ["days"] = days }, ["useDefault"] = false, ["expectedRevision"] = 0, ["reason"] = "試験の設定（架空）",
        }));

    private static async Task PutAsync(Clinic c, params JsonObject[] resources) => await OkAsync(await c.Browser.PostAsync(SourceBundles, Bundle(resources)));

    private static JsonObject KeyOf(int patient) => new() { ["system"] = PatientIdentifierSystem, ["value"] = Number(patient) };

    private async Task<Guid> EnrollAsync(Clinic c, int patient)
    {
        Clock.Advance(TimeSpan.FromSeconds(1));
        return await EnrollmentSteps.ConfirmAndEnrollAsync(c.Browser, KeyOf(patient), c.Staff.StaffId);
    }

    /// <summary>50日前に受診し、その受診で20日前を目安に記録した患者（guide が偽なら目安なし）を台帳に登録する。</summary>
    private async Task<Guid> AddAsync(Clinic c, int patient, bool guide = true)
    {
        await PutAsync(c, Patient(patient), Visit($"enc-{patient}-base", patient, Today().AddDays(-50)));
        if (guide) await PutAsync(c, Issue561Resources.Guide($"nv-{patient}", patient, Today().AddDays(-50), Today().AddDays(-20)));
        return await EnrollAsync(c, patient);
    }

    private async Task EndAsync(Clinic c, int patient, Guid enrollment)
    {
        Clock.Advance(TimeSpan.FromSeconds(1));
        await OkAsync(await c.Browser.PostAsync($"{Care}/enrollments/{enrollment}/end", new JsonObject
        {
            ["patientKey"] = KeyOf(patient),
            ["expectedVersion"] = await CountAsync(Root.Database, "SELECT version FROM care.enrollment WHERE id = @e", ("e", enrollment)),
            ["reason"] = "transferred",
            ["note"] = "他院へ移った（架空）",
        }));
    }

    private async Task ExtractAsync(Clinic c)
    {
        Clock.Advance(TimeSpan.FromSeconds(1));
        await OkAsync(await c.Browser.PostAsync($"{Care}/extraction-runs"));
    }

    private async Task<Guid> OpenAsync(Clinic c, int patient, string kind = VisitKind)
    {
        var rows = await TextsAsync(Root.Database, "SELECT id::text FROM care.task WHERE tenant_id = @t AND patient_key_value = @n AND kind = @k AND status = 'open'",
            ("t", c.Tenant.Id), ("n", Number(patient)), ("k", kind));
        Assert.True(rows.Count == 1, $"患者{patient} の開いた {kind} の作業が {rows.Count} 件");
        return Guid.Parse(rows[0]);
    }

    private async Task CloseAsync(Clinic c, int patient, Guid task, string outcome = "other", bool cancel = false)
    {
        Clock.Advance(TimeSpan.FromSeconds(1));
        await OkAsync(await c.Browser.PostAsync($"{Care}/tasks/{task}/{(cancel ? "cancel" : "close")}", new JsonObject
        {
            ["patientKey"] = KeyOf(patient),
            ["expectedVersion"] = await CountAsync(Root.Database, "SELECT version FROM care.task WHERE id = @k", ("k", task)),
            ["note"] = "確かめて閉じた（架空）",
            [cancel ? "reason" : "outcome"] = cancel ? "created_in_error" : outcome,
        }));
    }

    // ======================= 場面 =======================

    private sealed record Scene(Clinic C, Guid Confirmed, Guid Open, Guid Lab, Guid Reenrolled, Guid Repicked, Guid WithoutGuide);

    /// <summary>
    /// 患者1：受診だけがあり、当たったまま（matching・真）「受診を確かめた」で閉じた（5.7 の3）。患者2：開いた作業（目安と最後の受診の2つの理由）と、開いた検査漏れ。
    /// 患者3：前の登録で閉じ、登録し直して、また拾った。患者4：取り消した後に、また拾った。患者5：目安のない作業を「受診を確かめた」で閉じた。
    /// </summary>
    private async Task<Scene> SeedAsync()
    {
        var c = await ClinicAsync(14);
        foreach (var n in new[] { 1, 2, 4 }) await AddAsync(c, n);
        var firstEnrollment = await AddAsync(c, 3);
        await AddAsync(c, 5, guide: false);
        await PutAsync(c, Order("so-2", 2, Today().AddDays(-50), Today().AddDays(-50), "enc-2-base"));
        await ExtractAsync(c);
        var (confirmed, open, lab, withoutGuide) = (await OpenAsync(c, 1), await OpenAsync(c, 2), await OpenAsync(c, 2, LabKind), await OpenAsync(c, 5));
        var previous = await OpenAsync(c, 3);
        var cancelled = await OpenAsync(c, 4);
        foreach (var n in new[] { 1, 5 }) await PutAsync(c, Visit($"enc-{n}-later", n, Today()));
        await ExtractAsync(c);
        await CloseAsync(c, 1, confirmed, "visit_confirmed");
        await CloseAsync(c, 5, withoutGuide, "visit_confirmed");
        await CloseAsync(c, 3, previous);
        await EndAsync(c, 3, firstEnrollment);
        await EnrollAsync(c, 3);
        await CloseAsync(c, 4, cancelled, cancel: true);
        await ExtractAsync(c);
        var x = new Scene(c, confirmed, open, lab, await OpenAsync(c, 3), await OpenAsync(c, 4), withoutGuide);
        Assert.True(x.Reenrolled != previous && x.Repicked != cancelled);
        Assert.Equal(["matching|true|visit_confirmed"], await TextsAsync(Root.Database, "SELECT last_match_state || '|' || visit_or_booking_found || '|' || outcome FROM care.task WHERE id = @k", ("k", confirmed)));
        Assert.Equal([confirmed.ToString()], await TextsAsync(Root.Database, "SELECT still_matching_closed_task_id::text FROM care.enrollment WHERE tenant_id = @t AND patient_key_value = @n", ("t", c.Tenant.Id), ("n", Number(1))));
        Assert.Equal(6, await CountAsync(Root.Database, "SELECT count(*) FROM care.task_trigger WHERE tenant_id = @t AND condition_kind = @k", ("t", c.Tenant.Id), ("k", GuideCondition)));
        return x;
    }

    private static Task<List<string>> RowsAsync(TestDatabase db, string table, Guid tenant) =>
        TextsAsync(db, $"SELECT (to_jsonb(r) - 'tenant_id')::text AS x FROM care.{table} r WHERE tenant_id = @t ORDER BY x", ("t", tenant));

    // ======================= 往復 =======================

    [Fact]
    [Trait("Req", "NB-14")]
    [Trait("Hazard", "HZ-203")]
    [Trait("Hazard", "HZ-313")]
    public async Task NB14_open_closed_cancelled_and_reenrolled_guide_tasks_round_trip_with_every_column_including_one_closed_while_still_matching()
    {
        var x = await SeedAsync();
        var folder = await ExportOkAsync(x.C.Tenant);
        Assert.Equal(PreviousFormatVersion + 9, (int)ManifestOf(folder)["formatVersion"]!); // 次回の目安の列で版33、その後 #550（文書と様式）が版34に、#550 の C（印刷・交付・渡し方・設定）が版35に、#84（利用状態と変更の履歴）が版36に、#550 の D（記録の版の印刷）が版37に、#84 の実装B（権限の変更の申請と承認）が版38に、#84 の実装C（職員を登録した人）が版39に、#1635（診療科の版番号と変更の記録）が版40に、#1629（検査の依頼番号）が版41に上げた（それぞれの PR で合わせた）
        // 足した項目がファイルに書かれている（往復で両側とも欠けていて一致する、を防ぐ）
        var tasks = RowsOf(folder, TaskFile);
        Assert.True((bool)tasks.Single(r => (string?)r["id"] == x.Confirmed.ToString())[AddedToTask]!);
        Assert.False((bool)tasks.Single(r => (string?)r["id"] == x.Open.ToString())[AddedToTask]!);
        Assert.All(RowsOf(folder, RunFile), r => Assert.Equal(14, (int)r[AddedToRun]!));
        Assert.Equal(6, RowsOf(folder, TriggerFile).Count(r => (string?)r["conditionKind"] == GuideCondition && (string?)r["referenceBasis"] == "next_visit_guide"));

        var target = await NewTargetAsync(Sources);
        var (exit, output) = await ImportAsync(target, folder);

        Assert.True(exit == 0, $"書き出しを取り込めない。出力：{output}");
        foreach (var table in CareTables)
            Assert.True((await RowsAsync(Root.Database, table, x.C.Tenant.Id)).SequenceEqual(await RowsAsync(target.Database, table, x.C.Tenant.Id)), $"care.{table} の行が元と違う");
    }

    // ======================= 細工 =======================

    /// <summary>6.2 の規則に反する書き出しを、ファイルを示して全体で拒み、何も入れない。出力に、細工した行の ID・書き込んだ値・患者の番号・DB の誤りの文を出さない。</summary>
    [Theory]
    [InlineData("guide-without-a-reference")]
    [InlineData("two-guide-reasons-on-one-task")]
    [InlineData("guide-condition-with-the-last-visit-basis")]
    [InlineData("last-visit-condition-with-the-guide-basis")]
    [InlineData("guide-reason-on-a-missed-lab-task")]
    [InlineData("guide-task-confirmed-without-the-mark")]
    [InlineData("mark-while-unreadable")]
    [InlineData("mark-without-a-state")]
    [InlineData("mark-on-a-missed-lab-task")]
    [InlineData("run-days-0")]
    [InlineData("run-days-366")]
    [Trait("Req", "NB-14")]
    [Trait("Hazard", "HZ-203")]
    [Trait("Hazard", "HZ-313")]
    public async Task NB14_import_refuses_a_tampered_guide_row_as_a_whole_and_does_not_show_its_values(string how)
    {
        var x = await SeedAsync();
        var folder = await ExportOkAsync(x.C.Tenant);
        var file = how switch
        {
            "guide-task-confirmed-without-the-mark" or "mark-while-unreadable" or "mark-without-a-state" or "mark-on-a-missed-lab-task" => TaskFile,
            "run-days-0" or "run-days-366" => RunFile,
            _ => TriggerFile,
        };
        var changed = 0;
        Rewrite(folder, file, rows =>
        {
            JsonObject Task(Guid id) => rows.Single(r => (string?)r["id"] == id.ToString());
            JsonObject Reason(Guid task, string condition) => rows.Single(r => (string?)r["taskId"] == task.ToString() && (string?)r["conditionKind"] == condition);
            changed++;
            switch (how)
            {
                case "guide-without-a-reference": Reason(x.Open, GuideCondition)["referenceRef"] = null; break;
                case "two-guide-reasons-on-one-task":
                {
                    var second = Reason(x.Open, "since_last_visit"); // 2行目の理由を、別の目安にする
                    (second["conditionKind"], second["referenceBasis"], second["referenceRef"]) = (GuideCondition, "next_visit_guide", "メジルシ-別の目安");
                    break;
                }

                case "guide-condition-with-the-last-visit-basis": Reason(x.Open, GuideCondition)["referenceBasis"] = "last_visit"; break;
                case "last-visit-condition-with-the-guide-basis": Reason(x.Open, "since_last_visit")["referenceBasis"] = "next_visit_guide"; break;
                case "guide-reason-on-a-missed-lab-task":
                {
                    var reason = Reason(x.Lab, "lab_order_without_result");
                    (reason["conditionKind"], reason["referenceBasis"], reason["referenceRef"]) = (GuideCondition, "next_visit_guide", "メジルシ-検査の作業");
                    break;
                }

                case "guide-task-confirmed-without-the-mark": Task(x.Confirmed)[AddedToTask] = false; break;
                case "mark-while-unreadable": (Task(x.Open)[AddedToTask], Task(x.Open)["lastMatchState"]) = (true, "unreadable"); break;
                case "mark-without-a-state": (Task(x.Open)[AddedToTask], Task(x.Open)["lastMatchState"], Task(x.Open)["lastRunId"]) = (true, null, null); break;
                case "mark-on-a-missed-lab-task": Task(x.Lab)[AddedToTask] = true; break;
                case "run-days-0": rows[0][AddedToRun] = 0; break;
                case "run-days-366": rows[0][AddedToRun] = 366; break;
                default: changed--; break;
            }

            return rows;
        });
        Assert.Equal(1, changed);
        var target = await NewTargetAsync(Sources);

        var (exit, output) = await ImportAsync(target, folder);

        Assert.NotEqual(0, exit);
        Assert.Contains(file, output, StringComparison.Ordinal);
        foreach (var fragment in new[] { x.Open.ToString(), x.Confirmed.ToString(), x.Lab.ToString(), "メジルシ", "nv-2", Number(1), Number(2), "23514", "23505", "violates" })
            Assert.DoesNotContain(fragment, output, StringComparison.Ordinal);
        foreach (var table in CareTables)
            Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM care.{table} WHERE tenant_id = @t", ("t", x.C.Tenant.Id)));
    }

    /// <summary>目安の理由がない作業には、閉じたときの値を確かめない（6.2。前からある正しいデータを拒まない）。</summary>
    [Fact]
    [Trait("Req", "NB-14")]
    public async Task NB14_a_visit_confirmed_task_without_a_guide_reason_is_imported_even_when_its_mark_is_false()
    {
        var x = await SeedAsync();
        var folder = await ExportOkAsync(x.C.Tenant);
        Rewrite(folder, TaskFile, rows =>
        {
            var row = rows.Single(r => (string?)r["id"] == x.WithoutGuide.ToString());
            Assert.True((bool)row[AddedToTask]!);
            row[AddedToTask] = false;
            return rows;
        });
        var target = await NewTargetAsync(Sources);

        await ImportOkAsync(target, folder);

        Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM care.task WHERE id = @i AND outcome = 'visit_confirmed' AND NOT visit_or_booking_found", ("i", x.WithoutGuide)));
    }

    // ======================= 前の版 =======================

    [Fact]
    [Trait("Req", "NB-14")]
    public async Task NB14_an_export_of_the_previous_version_is_read_with_empty_values_and_one_that_carries_the_new_fields_under_the_old_version_is_refused()
    {
        var c = await ClinicAsync(null); // 前の版には、目安で拾った作業はない
        await AddAsync(c, 1, guide: false);
        await ExtractAsync(c);
        var task = await OpenAsync(c, 1);
        await PutAsync(c, Visit("enc-1-later", 1, Today()));
        await ExtractAsync(c);
        await CloseAsync(c, 1, task, "visit_confirmed");
        var folder = await ExportOkAsync(c.Tenant);
        Issue345FormatVersionTests.MakeVersion33(folder); // 後の版で足した文書のファイル（#550、版34）を先に除き、次回の目安の列だけの違いにする（#550 の PR で足した）
        var lying = Clone(folder);
        RewriteManifest(lying, m => m["formatVersion"] = PreviousFormatVersion);
        foreach (var (file, field) in new[] { (RunFile, AddedToRun), (TaskFile, AddedToTask) })
        {
            Rewrite(folder, file, rows =>
            {
                foreach (var row in rows) Assert.True(row.Remove(field), $"{file} に {field} がない");
                return rows;
            });
        }

        RewriteManifest(folder, m => m["formatVersion"] = PreviousFormatVersion);
        var target = await NewTargetAsync(Sources);

        await ImportOkAsync(target, folder);

        Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM care.task WHERE tenant_id = @t AND outcome = 'visit_confirmed' AND NOT visit_or_booking_found", ("t", c.Tenant.Id)));
        Assert.Equal(2, await CountAsync(target.Database, "SELECT count(*) FROM care.extraction_run WHERE tenant_id = @t AND next_visit_overdue_days IS NULL", ("t", c.Tenant.Id)));
        Assert.NotEqual(0, (await ImportAsync(await NewTargetAsync(Sources), lying)).Exit);
    }
}
