using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using static Zero.Api.Tests.CareSupport.Issue562Resources;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 検査漏れの作業の書き出し・取り込み（#562、リスクA）の受入試験（LM-13）と、順番によらないことの書き出しの部分（LM-14 の最後）。実装前の受入テスト。
/// 決め方：docs/specs/missed-lab-follow-up.md 6.1・5.3、docs/specs/tenant-export.md 17節。危険事象 HZ-203（拾い直し）・HZ-313（取り込みで別の患者・別の登録に結び付く）。
/// 元の側と取り込み先の連携元は、どちらも架空の連携元（fixture）にする。取り込んだ後の読み（API）は、この変更で変わらないので確かめない。
/// 推測した点：
/// E1 足した項目の名前は、列名の camelCase（labOverdueDays・labCreatedCount・labAlreadyOpenCount・labSuppressedCount・labNotMatchingCount・stillMatchingClosedLabTaskId・labUncoveredCount・labReasonsResolved）。
///    6.1 に名前があるのは stillMatchingClosedLabTaskId・labUncoveredCount・labReasonsResolved の3つだけ。
/// E2 この試験を書いた時点の main の形の版は 28。先にほかの PR が版を上げたら、実装の PR で <see cref="PreviousFormatVersion"/> を合わせる。
/// 架空のデータだけを使う。
/// </summary>
[Trait("Issue", "562")]
public sealed class Issue562LabFollowUpExportTests : TenantExportTestBase
{
    private const string Care = "/api/care";
    private const string CodeA = "kakuu-01";
    private const string LabKind = "missed_lab_follow_up";
    private const string VisitKind = "missed_visit_follow_up";
    private const string EnrollmentFile = "care/enrollment.ndjson";
    private const string TaskFile = "care/task.ndjson";
    private const string TriggerFile = "care/task_trigger.ndjson";
    private const string RunFile = "care/extraction_run.ndjson";
    private const int PreviousFormatVersion = 29; // 実装の PR で合わせた：#535（O欄への引用）が先に取り込まれて main は版29になった
    private static readonly string[] CareTables = ["enrollment", "task", "task_trigger", "extraction_run", "contact_attempt", "task_assignment"];
    private static readonly string[] AddedToRun = ["labOverdueDays", "labCreatedCount", "labAlreadyOpenCount", "labSuppressedCount", "labNotMatchingCount"];
    private static readonly string[] AddedToTask = ["labUncoveredCount", "labReasonsResolved"];
    private const string AddedToEnrollment = "stillMatchingClosedLabTaskId";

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

    private sealed class Clinic(TestTenant tenant, TestStaff staff)
    {
        public TestTenant Tenant { get; } = tenant;

        public TestStaff Staff { get; } = staff;

        public Browser Browser { get; set; } = null!;
    }

    // ======================= 操作（通常の API だけ） =======================

    private static string G(Guid id) => id.ToString("D");

    private DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Clock.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo")).DateTime);

    private static async Task<JsonNode> OkAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == expected, $"{response.RequestMessage?.RequestUri?.AbsolutePath}：{(int)response.StatusCode} {text}");
            return string.IsNullOrEmpty(text) ? new JsonObject() : JsonNode.Parse(text)!;
        }
    }

    private async Task LoginAsync(Clinic c)
    {
        c.Browser = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await c.Browser.LoginAsync(c.Staff.User, Clock.GetUtcNow())).StatusCode);
    }

    private async Task<Clinic> ClinicAsync(int? visitDays = 42)
    {
        var tenant = await CreateTenantAsync(CodeA, "架空第一クリニック");
        var c = new Clinic(tenant, await CreateStaffAsync(tenant, "test-admin-01", "試験 管理者一", Role.Admin, Role.Physician));
        await LoginAsync(c);
        if (visitDays is { } days) await SetDaysAsync(c, "care.extraction.since_last_visit_days", days);
        await SetDaysAsync(c, DaysKey, 14);
        return c;
    }

    private static async Task SetDaysAsync(Clinic c, string key, int days) =>
        await OkAsync(await c.Browser.SendAsync(HttpMethod.Put, $"/api/settings/{key}", new JsonObject
        {
            ["value"] = new JsonObject { ["days"] = days }, ["useDefault"] = false, ["expectedRevision"] = 0, ["reason"] = "試験の設定（架空）",
        }));

    private async Task AdvanceAsync(Clinic c, int days)
    {
        Clock.Advance(TimeSpan.FromDays(days));
        await LoginAsync(c); // 日が替わったら入り直す
    }

    private static async Task PutAsync(Clinic c, params JsonObject[] resources)
    {
        var response = await c.Browser.PostAsync(SourceBundles, Bundle(resources));
        Assert.True(response.IsSuccessStatusCode, $"連携元（架空）への投入が {(int)response.StatusCode}");
    }

    private static JsonObject KeyOf(int patient) => new() { ["system"] = PatientIdentifierSystem, ["value"] = Number(patient) };

    private async Task<Guid> EnrollAsync(Clinic c, int patient)
    {
        Clock.Advance(TimeSpan.FromSeconds(1));
        return Guid.Parse((string)(await OkAsync(await c.Browser.PostAsync($"{Care}/enrollments", new JsonObject
        {
            ["patientKey"] = KeyOf(patient), ["confirmedBirthDate"] = "1975-06-15", ["program"] = "diabetes", ["primaryStaffId"] = c.Staff.StaffId.ToString(),
        }), HttpStatusCode.Created))["enrollmentId"]!);
    }

    private async Task EndAsync(Clinic c, int patient, Guid enrollment)
    {
        Clock.Advance(TimeSpan.FromSeconds(1));
        var version = await CountAsync(Root.Database, "SELECT version FROM care.enrollment WHERE id = @e", ("e", enrollment));
        await OkAsync(await c.Browser.PostAsync($"{Care}/enrollments/{G(enrollment)}/end", new JsonObject
        {
            ["patientKey"] = KeyOf(patient), ["expectedVersion"] = version, ["reason"] = "transferred", ["note"] = "他院へ移った（架空）",
        }));
    }

    private async Task<JsonNode> ExtractAsync(Clinic c)
    {
        Clock.Advance(TimeSpan.FromSeconds(1));
        return await OkAsync(await c.Browser.PostAsync($"{Care}/extraction-runs"));
    }

    private async Task<Guid?> OpenOrNullAsync(Clinic c, int patient, string kind = LabKind)
    {
        var rows = await TextsAsync(Root.Database, "SELECT id::text FROM care.task WHERE tenant_id = @t AND patient_key_value = @n AND kind = @k AND status = 'open'",
            ("t", c.Tenant.Id), ("n", Number(patient)), ("k", kind));
        return rows.Count == 0 ? null : Guid.Parse(rows.Single());
    }

    private async Task<Guid> OpenAsync(Clinic c, int patient, string kind = LabKind) =>
        await OpenOrNullAsync(c, patient, kind) ?? throw new Xunit.Sdk.XunitException($"患者{patient} に開いた {kind} の作業がない");

    private async Task CloseAsync(Clinic c, int patient, Guid task, string outcome = "other", bool cancel = false)
    {
        Clock.Advance(TimeSpan.FromSeconds(1));
        var version = await CountAsync(Root.Database, "SELECT version FROM care.task WHERE id = @k", ("k", task));
        var body = new JsonObject { ["patientKey"] = KeyOf(patient), ["expectedVersion"] = version, ["note"] = "確かめて閉じた（架空）" };
        body[cancel ? "reason" : "outcome"] = cancel ? "created_in_error" : outcome;
        await OkAsync(await c.Browser.PostAsync($"{Care}/tasks/{G(task)}/{(cancel ? "cancel" : "close")}", body));
    }

    // ======================= 場面 =======================

    private sealed record Scene(Clinic C, Guid Resolved, Guid Visit, Guid Still, Guid StillEnrollment, Guid Open, Guid OpenEnrollment, Guid PreviousDone, Guid CancelledTask);

    /// <summary>
    /// 患者1：「結果を確かめた」で閉じた検査漏れと、その他で閉じた受診中断。患者2：「閉じた後も」に出ている検査漏れ。
    /// 患者3：前の登録で閉じた検査漏れと、登録し直した後の開いた検査漏れ（理由の外の漏れが1件）、取り消した受診中断。
    /// </summary>
    private async Task<Scene> SeedAsync()
    {
        var c = await ClinicAsync();
        var d0 = Today();
        foreach (var n in new[] { 1, 2, 3 })
        {
            await PutAsync(c, Patient(n), Visit($"enc-{n}", n, d0.AddDays(-50)), Order($"so-{n}", n, d0.AddDays(-50), d0.AddDays(-50), $"enc-{n}"));
            await EnrollAsync(c, n);
        }

        await PutAsync(c, Order("so-3b", 3, d0.AddDays(-13), d0.AddDays(-13)));
        await ExtractAsync(c);
        var (resolved, visit) = (await OpenAsync(c, 1), await OpenAsync(c, 1, VisitKind));
        var (still, previousDone, cancelled) = (await OpenAsync(c, 2), await OpenAsync(c, 3), await OpenAsync(c, 3, VisitKind));
        await PutAsync(c, Report("dr-1", 1, "so-1", d0));
        await ExtractAsync(c);
        await CloseAsync(c, 1, resolved, "lab_resolved");
        await CloseAsync(c, 1, visit);
        await CloseAsync(c, 2, still);
        await CloseAsync(c, 3, previousDone);
        await CloseAsync(c, 3, cancelled, cancel: true);
        var firstEnrollment = Guid.Parse((await TextsAsync(Root.Database, "SELECT enrollment_id::text FROM care.task WHERE id = @k", ("k", previousDone))).Single());
        await EndAsync(c, 3, firstEnrollment);
        var openEnrollment = await EnrollAsync(c, 3);
        await ExtractAsync(c);
        await AdvanceAsync(c, 1);
        await ExtractAsync(c); // so-3b が14日になり、開いた作業の理由の外の漏れになる
        var open = await OpenAsync(c, 3);
        var stillEnrollment = Guid.Parse((await TextsAsync(Root.Database, "SELECT enrollment_id::text FROM care.task WHERE id = @k", ("k", still))).Single());
        Assert.Equal([$"{G(still)}"], await TextsAsync(Root.Database, "SELECT still_matching_closed_lab_task_id::text FROM care.enrollment WHERE id = @e", ("e", stillEnrollment)));
        Assert.Equal(1, await CountAsync(Root.Database, "SELECT lab_uncovered_count FROM care.task WHERE id = @k", ("k", open)));
        return new Scene(c, resolved, visit, still, stillEnrollment, open, openEnrollment, previousDone, cancelled);
    }

    private static Task<List<string>> RowsAsync(TestDatabase db, string table, Guid tenant) =>
        TextsAsync(db, $"SELECT (to_jsonb(r) - 'tenant_id')::text AS x FROM care.{table} r WHERE tenant_id = @t ORDER BY x", ("t", tenant));

    private async Task AssertRestorableAsync(Clinic c, string because = "")
    {
        var folder = await ExportOkAsync(c.Tenant);
        var target = await NewTargetAsync(Sources);
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit == 0, $"書き出しを取り込めない。{because} 出力：{output}");
        foreach (var table in CareTables)
            Assert.True((await RowsAsync(Root.Database, table, c.Tenant.Id)).SequenceEqual(await RowsAsync(target.Database, table, c.Tenant.Id)), $"care.{table} の行が元と違う。{because}");
    }

    // ======================= LM-13 往復 =======================

    [Fact]
    [Trait("Req", "LM-13")]
    [Trait("Hazard", "HZ-313")]
    public async Task LM13_open_closed_and_reenrolled_missed_lab_tasks_round_trip_with_every_column()
    {
        var x = await SeedAsync();
        await AssertRestorableAsync(x.C);
        var folder = await ExportOkAsync(x.C.Tenant);
        Assert.True((int)ManifestOf(folder)["formatVersion"]! > PreviousFormatVersion, "形の版が上がっていない");
        // 足した項目がファイルに書かれている（往復で両側とも欠けていて一致する、を防ぐ）
        var open = RowsOf(folder, TaskFile).Single(r => (string?)r["id"] == G(x.Open));
        Assert.Equal((1, false), ((int)open["labUncoveredCount"]!, (bool)open["labReasonsResolved"]!));
        Assert.True((bool)RowsOf(folder, TaskFile).Single(r => (string?)r["id"] == G(x.Resolved))["labReasonsResolved"]!);
        Assert.Equal(G(x.Still), (string?)RowsOf(folder, EnrollmentFile).Single(r => (string?)r["id"] == G(x.StillEnrollment))[AddedToEnrollment]);
        Assert.All(RowsOf(folder, RunFile), r => Assert.All(AddedToRun, f => Assert.True(r.ContainsKey(f), $"抽出の実行の {f} がない")));
    }

    // ======================= LM-13 細工 =======================

    /// <summary>
    /// 6.1 の規則に反する書き出しを、規則の符号とファイル・行を示して全体で拒み、何も入れない。出力に、細工した行の ID・書き込んだ値・患者の番号を出さない。
    /// </summary>
    [Theory]
    [InlineData("lab-task-with-visit-reason", "care.trigger_mismatch")]
    [InlineData("visit-task-with-lab-reason", "care.trigger_mismatch")]
    [InlineData("still-lab-previous-enrollment", "care.still_matching_task_mismatch")]
    [InlineData("still-lab-another-patient", "care.still_matching_task_mismatch")]
    [InlineData("still-lab-open-task", "care.still_matching_task_mismatch")]
    [InlineData("still-lab-visit-task", "care.still_matching_task_mismatch")]
    [InlineData("still-visit-lab-task", "care.still_matching_task_mismatch")]
    [InlineData("lab-with-visit-confirmed", "value.invalid")]
    [InlineData("visit-with-lab-resolved", "value.invalid")]
    [InlineData("lab-with-fingerprint", "value.invalid")]
    [InlineData("negative-uncovered", "value.invalid")]
    [InlineData("visit-with-uncovered", "value.invalid")]
    [InlineData("lab-resolved-without-the-mark", "value.invalid")]
    [InlineData("resolved-while-matching", "value.invalid")]
    [Trait("Req", "LM-13")]
    [Trait("Hazard", "HZ-313")]
    [Trait("Hazard", "HZ-203")]
    public async Task LM13_import_refuses_a_tampered_missed_lab_row_as_a_whole_and_does_not_show_its_values(string how, string rule)
    {
        var x = await SeedAsync();
        var folder = await ExportOkAsync(x.C.Tenant);
        var target = await NewTargetAsync(Sources);
        var (file, id) = how switch
        {
            "lab-task-with-visit-reason" => (TriggerFile, x.Open),
            "visit-task-with-lab-reason" => (TriggerFile, x.Visit),
            "still-lab-previous-enrollment" or "still-lab-another-patient" or "still-lab-open-task" => (EnrollmentFile, x.OpenEnrollment),
            "still-lab-visit-task" or "still-visit-lab-task" => (EnrollmentFile, x.StillEnrollment),
            "lab-with-visit-confirmed" or "lab-with-fingerprint" or "lab-resolved-without-the-mark" => (TaskFile, x.Resolved),
            "negative-uncovered" or "resolved-while-matching" => (TaskFile, x.Open),
            _ => (TaskFile, x.Visit),
        };
        var column = file == TriggerFile ? "taskId" : "id";
        var line = RowsOf(folder, file).FindIndex(r => (string?)r[column] == G(id)) + 1;
        Assert.True(line > 0);
        var visitOfStill = Guid.Parse((await TextsAsync(Root.Database, "SELECT id::text FROM care.task WHERE enrollment_id = @e AND kind = @k", ("e", x.StillEnrollment), ("k", VisitKind))).Single());
        Rewrite(folder, file, rows =>
        {
            var row = rows[line - 1];
            switch (how)
            {
                case "lab-task-with-visit-reason":
                    (row["conditionKind"], row["referenceBasis"], row["referenceRef"]) = ("since_last_visit", "last_visit", "ENC-enc-3");
                    break;
                case "visit-task-with-lab-reason":
                    (row["conditionKind"], row["referenceBasis"], row["referenceRef"]) = ("lab_order_without_result", "lab_order", "so-1");
                    break;
                case "still-lab-previous-enrollment": row[AddedToEnrollment] = G(x.PreviousDone); break;
                case "still-lab-another-patient": row[AddedToEnrollment] = G(x.Still); break;
                case "still-lab-open-task": row[AddedToEnrollment] = G(x.Open); break;
                case "still-lab-visit-task": row[AddedToEnrollment] = G(visitOfStill); break;
                case "still-visit-lab-task": row["stillMatchingClosedTaskId"] = G(x.Still); break;
                case "lab-with-visit-confirmed": row["outcome"] = "visit_confirmed"; break;
                case "visit-with-lab-resolved": row["outcome"] = "lab_resolved"; break;
                case "lab-with-fingerprint": row["factFingerprint"] = "目印の指紋"; break;
                case "negative-uncovered": row["labUncoveredCount"] = -1; break;
                case "visit-with-uncovered": row["labUncoveredCount"] = 1; break;
                case "lab-resolved-without-the-mark": row["labReasonsResolved"] = false; break;
                case "resolved-while-matching": row["labReasonsResolved"] = true; break;
            }

            return rows;
        });

        var (exit, output) = await ImportAsync(target, folder);

        Assert.NotEqual(0, exit);
        Assert.Contains($"規則 {rule} ", output, StringComparison.Ordinal);
        Assert.Contains($"{file} の {line} 行目", output, StringComparison.Ordinal);
        foreach (var fragment in new[] { G(id), G(x.Still), G(x.Open), G(x.PreviousDone), "目印の指紋", "so-1", "ENC-enc-3", Number(1), Number(2), Number(3), "23514", "23503", "violates" })
            Assert.DoesNotContain(fragment, output, StringComparison.Ordinal);
        foreach (var table in CareTables)
            Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM care.{table} WHERE tenant_id = @t", ("t", x.C.Tenant.Id)));
    }

    /// <summary>件数の決まり（使っていなければ0・失敗なら0・日数は180まで）に反する抽出の実行も拒む。符号は 6.1 に書かれていないので、拒むことだけを確かめる。</summary>
    [Theory]
    [InlineData("labOverdueDays", 181)]
    [InlineData("labOverdueDays", null)]
    [InlineData("labCreatedCount", -1)]
    [Trait("Req", "LM-13")]
    public async Task LM13_import_refuses_a_run_whose_lab_values_break_the_rules(string field, int? value)
    {
        var x = await SeedAsync();
        var folder = await ExportOkAsync(x.C.Tenant);
        var target = await NewTargetAsync(Sources);
        Rewrite(folder, RunFile, rows =>
        {
            rows.First(r => (int)r["labCreatedCount"]! > 0)[field] = value;
            return rows;
        });
        var (exit, output) = await ImportAsync(target, folder);
        Assert.NotEqual(0, exit);
        Assert.Contains($"{RunFile} の ", output, StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM care.extraction_run WHERE tenant_id = @t", ("t", x.C.Tenant.Id)));
    }

    // ======================= LM-13 前の版 =======================

    [Fact]
    [Trait("Req", "LM-13")]
    public async Task LM13_an_export_of_the_previous_version_is_read_with_empty_lab_values_and_one_that_carries_lab_fields_under_the_old_version_is_refused()
    {
        var c = await ClinicAsync();
        await PutAsync(c, Patient(1), Visit("enc-1", 1, Today().AddDays(-50)));
        await EnrollAsync(c, 1);
        await ExtractAsync(c);
        var folder = await ExportOkAsync(c.Tenant);
        Issue345FormatVersionTests.MakeVersion30(folder); // 後の版で足した患者の背景のファイル（#609、版31）を先に除き、検査漏れの列だけの違いにする（#609 の PR で足した）
        var lying = Clone(folder);
        RewriteManifest(lying, m => m["formatVersion"] = PreviousFormatVersion);

        foreach (var (file, fields) in new[] { (RunFile, AddedToRun), (TaskFile, AddedToTask), (EnrollmentFile, [AddedToEnrollment]) })
        {
            Rewrite(folder, file, rows =>
            {
                foreach (var row in rows)
                    foreach (var field in fields) Assert.True(row.Remove(field), $"{file} に {field} がない");
                return rows;
            });
        }

        RewriteManifest(folder, m => m["formatVersion"] = PreviousFormatVersion);
        var target = await NewTargetAsync(Sources);
        await ImportOkAsync(target, folder);
        Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM care.task WHERE tenant_id = @t AND lab_uncovered_count = 0 AND NOT lab_reasons_resolved", ("t", c.Tenant.Id)));
        Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM care.enrollment WHERE tenant_id = @t AND still_matching_closed_lab_task_id IS NULL", ("t", c.Tenant.Id)));
        Assert.Equal(1, await CountAsync(target.Database, """
            SELECT count(*) FROM care.extraction_run WHERE tenant_id = @t AND lab_overdue_days IS NULL AND lab_created_count + lab_already_open_count + lab_suppressed_count + lab_not_matching_count = 0
            """, ("t", c.Tenant.Id)));

        var (exit, _) = await ImportAsync(await NewTargetAsync(Sources), lying);
        Assert.NotEqual(0, exit);
    }

    // ======================= LM-14 の最後：どの順番の操作の後でも書き出しを戻せる =======================

    /// <summary>
    /// 患者2人の、指示・結果の結び付けと取消・抽出・閉じる・取り消す・台帳を終える・登録し直す・日を進めるを、種を固定した乱数で並べ、最後に書き出して取り込む。
    /// 途中で守られることは CareSupport/Issue562OrderIndependenceTests.cs で確かめる。失敗の文には、種と操作の列だけを出す。
    /// </summary>
    [Theory]
    [InlineData(562_101)]
    [InlineData(562_102)]
    [Trait("Req", "LM-14")]
    [Trait("Req", "LM-13")]
    [Trait("Hazard", "HZ-313")]
    public async Task LM14_the_export_can_be_imported_after_any_order_of_operations(int seed)
    {
        var random = new Random(seed);
        var c = await ClinicAsync();
        var active = new Guid?[3];
        var orders = new List<(string Id, int Patient, DateOnly Day)>();
        var steps = new List<string>();
        var reenrolled = 0;
        foreach (var n in new[] { 1, 2 })
        {
            await PutAsync(c, Patient(n), Visit($"enc-{n}", n, Today().AddDays(-50)));
            active[n] = await EnrollAsync(c, n);
        }

        for (var step = 0; step < 40; step++)
        {
            var n = random.Next(1, 3);
            var kind = random.Next(2) == 0 ? LabKind : VisitKind;
            switch (random.Next(9))
            {
                case 0:
                    var day = Today().AddDays(-random.Next(10, 30));
                    orders.Add(($"so-{step}", n, day));
                    await PutAsync(c, Order($"so-{step}", n, day, day));
                    steps.Add($"order{n}");
                    break;
                case 1 when orders.Count > 0:
                    var target = orders[random.Next(orders.Count)];
                    var linked = random.Next(3) > 0;
                    await PutAsync(c, Report($"dr-{target.Id}", target.Patient, linked ? target.Id : null, Today()));
                    steps.Add($"{(linked ? "link" : "unlink")}{target.Patient}");
                    break;
                case 2 or 3:
                    await ExtractAsync(c);
                    steps.Add("extract");
                    break;
                case 4 or 5 when await OpenOrNullAsync(c, n, kind) is { } open:
                    await CloseAsync(c, n, open);
                    steps.Add($"close{n}:{kind}");
                    break;
                case 6 when await OpenOrNullAsync(c, n, kind) is { } open:
                    await CloseAsync(c, n, open, cancel: true);
                    steps.Add($"cancel{n}:{kind}");
                    break;
                case 7:
                    await AdvanceAsync(c, random.Next(1, 6));
                    steps.Add("advance");
                    break;
                case 8 when active[n] is { } enrollment:
                    await EndAsync(c, n, enrollment);
                    active[n] = null;
                    steps.Add($"end{n}");
                    break;
                case 8:
                    active[n] = await EnrollAsync(c, n);
                    reenrolled++;
                    steps.Add($"enroll{n}");
                    break;
            }
        }

        // 登録し直した患者の抽出が必ず1回は入るようにする
        if (active[1] is { } last) await EndAsync(c, 1, last);
        await EnrollAsync(c, 1);
        await ExtractAsync(c);
        steps.Add("reenroll1 extract");
        await AssertRestorableAsync(c, $"種 {seed}、登録し直し {reenrolled} 回、操作の列：{string.Join(" ", steps)}");
        Assert.True(await CountAsync(Root.Database, "SELECT count(*) FROM care.task WHERE tenant_id = @t AND kind = @k", ("t", c.Tenant.Id), ("k", LabKind)) > 0, $"検査漏れの作業が1つもできなかった（空振り）。種 {seed}");
    }
}
