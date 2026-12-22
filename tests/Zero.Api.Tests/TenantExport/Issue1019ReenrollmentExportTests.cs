using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Modules.CareSupport;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 台帳を終えて登録し直した患者がいても、医療機関の書き出しを取り込めること（#1019、リスクA）の受入試験。実装より先に、実装者とは独立に qa が書いた。
/// 決め方：docs/specs/missed-lab-follow-up.md 5.3・6節（片付きの判定・「閉じた後も」の列・取り込みの規則の3つを「同じ台帳の登録の作業」にそろえ、DB の外部キーでも守る）、
/// docs/specs/tenant-export.md 17.5 の (P)、チケットのコメント（取り込みの規則は緩めない）。危険事象 HZ-203（閉じた作業の後の拾い直し）・HZ-313（取り込みで別の患者に結び付く）。
///
/// 受入条件（チケットの順）：AC1 指摘の操作の再現、AC2 その操作の後の書き出しを取り込める、AC3 直す前に作られた同じ状態のデータがあっても戻せる、
/// AC4 取り込みの検査が別の医療機関・別の患者の作業を指す参照を拒むことは変わらない。
///
/// 場面は、連携元を種類 zero（本体そのもの）にして通常の API で作る。受診も予約もない患者なので、抽出の条件（最終受診からの期間）にいつも当たり、事実の指紋も変わらない。
/// 直した後の操作では作れない「直す前の状態」（AC3）と、DB の守りの確かめだけ、管理用の接続で書く。
/// 架空のデータだけを使う。
/// </summary>
[Trait("Issue", "1019")]
public sealed class Issue1019ReenrollmentExportTests : TenantExportTestBase
{
    private const string Care = "/api/care";
    private const string CodeA = "kakuu-01";
    private const string CodeB = "kakuu-02";
    private const string ZeroSystem = Zero.Kernel.Fhir.ZeroFhirCanonical.SidBase + "patient-number";
    private const string Rule = "care.still_matching_task_mismatch";
    private const string EnrollmentFile = "care/enrollment.ndjson";

    /// <summary>この変更より前の、care の最後の移行。</summary>
    private const string PreviousCareMigration = "20261211020728_CareScreenOutcomesAndNotes";

    private static readonly Dictionary<string, string?> Sources = new()
    {
        [$"CareSupport:Sources:{CodeA}:Kind"] = "zero",
        [$"CareSupport:Sources:{CodeB}:Kind"] = "zero",
    };

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        foreach (var (name, value) in Sources) builder.UseSetting(name, value);
    }

    // ======================= 場面 =======================

    private sealed record Clinic(TestTenant Tenant, TestStaff Staff, Browser Browser, Browser Clerk);

    private sealed record Patient(string Number, string BirthDate);

    private static string G(Guid id) => id.ToString("D");

    private static JsonObject KeyOf(Patient p) => new() { ["system"] = ZeroSystem, ["value"] = p.Number };

    private static async Task<JsonNode> OkAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == expected, $"{response.RequestMessage?.RequestUri?.AbsolutePath}：{(int)response.StatusCode} {text}");
            return JsonNode.Parse(text)!;
        }
    }

    /// <summary>医療機関と、設定・台帳・抽出・作業のすべてを行える職員（管理者と医師の職種）を作り、「最終受診から30日以上」の条件を使う。</summary>
    private async Task<Clinic> ClinicAsync(string code = CodeA, string name = "架空第一クリニック", int slot = 0)
    {
        var tenant = await CreateTenantAsync(code, name);
        var staff = await CreateStaffAsync(tenant, $"test-admin-{slot + 1:D2}", "試験 管理者一", Role.Admin, Role.Physician);
        var clerkStaff = await CreateStaffAsync(tenant, $"test-user-{slot + 1:D2}", "架空 事務一", Role.Clerk);
        var browser = NewBrowser();
        var clerk = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await browser.LoginAsync(staff.User, Clock.GetUtcNow())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await clerk.LoginAsync(clerkStaff.User, Clock.GetUtcNow())).StatusCode);
        await OkAsync(await browser.SendAsync(HttpMethod.Put, "/api/settings/care.extraction.since_last_visit_days", new JsonObject
        {
            ["value"] = new JsonObject { ["days"] = 30 }, ["useDefault"] = false, ["expectedRevision"] = 0, ["reason"] = "試験の設定（架空）",
        }));
        return new Clinic(tenant, staff, browser, clerk);
    }

    private static async Task<Patient> RegisterAsync(Clinic c, int index)
    {
        var person = Person(index);
        person["name"] = $"架空　再登録{index}";
        return new Patient((await RegisterOkAsync(c.Clerk, person)).Number, (string)person["birthDate"]!);
    }

    private static async Task<Guid> EnrollAsync(Clinic c, Patient p) =>
        Guid.Parse((string)(await OkAsync(await c.Browser.PostAsync($"{Care}/enrollments", new JsonObject
        {
            ["patientKey"] = KeyOf(p), ["confirmedBirthDate"] = p.BirthDate, ["program"] = "diabetes", ["primaryStaffId"] = c.Staff.StaffId.ToString(),
        }), HttpStatusCode.Created))["enrollmentId"]!);

    private async Task EndAsync(Clinic c, Patient p, Guid enrollment)
    {
        var version = await CountAsync(Root.Database, "SELECT version FROM care.enrollment WHERE id = @e", ("e", enrollment));
        await OkAsync(await c.Browser.PostAsync($"{Care}/enrollments/{G(enrollment)}/end", new JsonObject
        {
            ["patientKey"] = KeyOf(p), ["expectedVersion"] = version, ["reason"] = "transferred", ["note"] = "他院へ移った（架空）",
        }));
    }

    /// <summary>抽出する。前の操作と同じ時刻にならないよう、先に時計を1秒進める。</summary>
    private async Task<JsonNode> ExtractAsync(Clinic c)
    {
        Clock.Advance(TimeSpan.FromSeconds(1));
        return await OkAsync(await c.Browser.PostAsync($"{Care}/extraction-runs"));
    }

    private async Task<Guid> OpenTaskAsync(Clinic c, Patient p) =>
        Guid.Parse((await TextsAsync(Root.Database, "SELECT id::text FROM care.task WHERE tenant_id = @t AND patient_key_value = @n AND status = 'open'",
            ("t", c.Tenant.Id), ("n", p.Number))).Single());

    /// <summary>開いた作業を閉じる（<paramref name="cancel"/> なら取り消す）。</summary>
    private async Task CloseAsync(Clinic c, Patient p, Guid task, bool cancel = false)
    {
        Clock.Advance(TimeSpan.FromSeconds(1));
        var version = await CountAsync(Root.Database, "SELECT version FROM care.task WHERE id = @k", ("k", task));
        var body = new JsonObject { ["patientKey"] = KeyOf(p), ["expectedVersion"] = version, ["note"] = "確かめて閉じた（架空）" };
        body[cancel ? "reason" : "outcome"] = cancel ? "created_in_error" : "other";
        await OkAsync(await c.Browser.PostAsync($"{Care}/tasks/{G(task)}/{(cancel ? "cancel" : "close")}", body));
    }

    private sealed record Reenrolled(Patient P, Guid First, Guid ClosedTask, Guid Second);

    /// <summary>指摘の操作の前半：登録 → 抽出 → 作業を閉じる → 台帳を終える → 台帳に登録し直す（この後の抽出は呼ぶ側）。</summary>
    private async Task<Reenrolled> CloseEndAndReenrollAsync(Clinic c, int index)
    {
        var p = await RegisterAsync(c, index);
        var first = await EnrollAsync(c, p);
        await ExtractAsync(c);
        var task = await OpenTaskAsync(c, p);
        await CloseAsync(c, p, task);
        await EndAsync(c, p, first);
        Clock.Advance(TimeSpan.FromSeconds(1));
        return new Reenrolled(p, first, task, await EnrollAsync(c, p));
    }

    // ======================= 比べる =======================

    private static Task<List<string>> RowsAsync(TestDatabase db, string table, Guid tenant, string except = "tenant_id") =>
        TextsAsync(db, $"SELECT (to_jsonb(r) - 'tenant_id' - '{except}')::text FROM care.{table} r WHERE tenant_id = @t ORDER BY id", ("t", tenant));

    /// <summary>「閉じた後も」の列が、同じ登録の対応済みの作業でないものを指す登録の数（正しければ 0）。</summary>
    private static Task<long> MismatchedAsync(TestDatabase db, Guid tenant) => CountAsync(db, """
        SELECT count(*) FROM care.enrollment e LEFT JOIN care.task t ON t.tenant_id = e.tenant_id AND t.id = e.still_matching_closed_task_id
        WHERE e.tenant_id = @t AND e.still_matching_closed_task_id IS NOT NULL AND (t.id IS NULL OR t.enrollment_id <> e.id OR t.status <> 'done')
        """, ("t", tenant));

    private static async Task<string> StillMatchingAsync(TestDatabase db, Guid enrollment) =>
        (await TextsAsync(db, "SELECT coalesce(still_matching_closed_task_id::text, '-') FROM care.enrollment WHERE id = @e", ("e", enrollment))).Single();

    /// <summary>書き出して空の取り込み先に取り込み、成功と、台帳・作業の全部の列が元と同じことを確かめる。</summary>
    private async Task<TargetSite> AssertRestorableAsync(Clinic c, string because = "")
    {
        var folder = await ExportOkAsync(c.Tenant);
        var target = await NewTargetAsync(Sources);
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit == 0, $"書き出しを取り込めない。{because} 出力：{output}");
        foreach (var table in new[] { "enrollment", "task" })
            Assert.True((await RowsAsync(Root.Database, table, c.Tenant.Id)).SequenceEqual(await RowsAsync(target.Database, table, c.Tenant.Id)), $"care.{table} の行が元と違う。{because}");
        return target;
    }

    // ======================= AC1・AC2 指摘の操作 =======================

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "#1019-2")]
    [Trait("Hazard", "HZ-313")]
    public async Task AC1_AC2_export_can_be_imported_after_the_task_was_closed_the_enrollment_ended_and_the_patient_was_enrolled_again()
    {
        var c = await ClinicAsync();
        var x = await CloseEndAndReenrollAsync(c, 1);
        await ExtractAsync(c);

        var target = await AssertRestorableAsync(c);

        Assert.Equal(0, await MismatchedAsync(target.Database, c.Tenant.Id));
        // 台帳の2つの登録と、前の登録の閉じた作業が、欠けずに同じ登録に付いて移っている
        Assert.Equal(2, await CountAsync(target.Database, "SELECT count(*) FROM care.enrollment WHERE id IN (@a, @b)", ("a", x.First), ("b", x.Second)));
        Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM care.task WHERE id = @k AND enrollment_id = @e AND status = 'done'", ("k", x.ClosedTask), ("e", x.First)));
    }

    /// <summary>登録し直した患者は、前の登録で対応済みにしていて事実の指紋が同じでも、一度は拾い直す（戻ってきた患者を漏らさない。missed-lab-follow-up.md 5.3 と同じ決め方）。</summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "#1019-2")]
    [Trait("Hazard", "HZ-203")]
    public async Task AC2_HZ203_reenrolled_patient_gets_a_task_of_the_new_enrollment_and_is_not_suppressed_by_the_task_of_the_previous_enrollment()
    {
        var c = await ClinicAsync();
        var x = await CloseEndAndReenrollAsync(c, 1);
        const string ClosedRow = "SELECT to_jsonb(t)::text FROM care.task t WHERE id = @k";
        var closedBefore = await TextsAsync(Root.Database, ClosedRow, ("k", x.ClosedTask));

        var run = await ExtractAsync(c);

        Assert.Equal(0, (int)run["suppressedCount"]!);
        Assert.Equal(1, (int)run["createdCount"]!);
        Assert.Equal([$"{G(x.Second)}|open"], await TextsAsync(Root.Database,
            "SELECT enrollment_id || '|' || status FROM care.task WHERE tenant_id = @t AND id <> @k", ("t", c.Tenant.Id), ("k", x.ClosedTask)));
        Assert.Equal("-", await StillMatchingAsync(Root.Database, x.Second));
        var list = JsonNode.Parse(await BodyOkAsync(c.Browser, $"{Care}/tasks?state=open"))!;
        Assert.Empty(list["stillMatchingAfterClose"]!.AsArray()); // 前の登録の閉じた作業を、いまの登録の「閉じた後も」に出さない
        Assert.Equal(x.P.Number, (string?)Assert.Single(list["items"]!.AsArray())!["patient"]!["patientKey"]!["value"]);
        Assert.Equal(closedBefore, await TextsAsync(Root.Database, ClosedRow, ("k", x.ClosedTask))); // 閉じた作業は変わらない

        // もう一度抽出しても、2つ目は作らない
        var again = await ExtractAsync(c);
        Assert.Equal(0, (int)again["createdCount"]!);
        Assert.Equal(1, (int)again["alreadyOpenCount"]!);
    }

    /// <summary>登録し直した後の自分の作業を閉じたら、今までどおり抑えて「閉じた後も」に出す（登録で絞っても S27 の欄が消えない）。</summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "#1019-2")]
    [Trait("Hazard", "HZ-203")]
    public async Task AC2_HZ203_closing_the_task_of_the_new_enrollment_suppresses_it_and_points_to_its_own_task_and_the_export_can_be_imported()
    {
        var c = await ClinicAsync();
        var x = await CloseEndAndReenrollAsync(c, 1);
        await ExtractAsync(c);
        var own = await OpenTaskAsync(c, x.P); // 今の実装ではここで落ちる（新しい登録の作業ができない）
        await CloseAsync(c, x.P, own);

        var run = await ExtractAsync(c);

        Assert.Equal(1, (int)run["suppressedCount"]!);
        Assert.Equal(0, (int)run["createdCount"]!);
        Assert.Equal(G(own), await StillMatchingAsync(Root.Database, x.Second));
        var still = Assert.Single(JsonNode.Parse(await BodyOkAsync(c.Browser, $"{Care}/tasks?state=open"))!["stillMatchingAfterClose"]!.AsArray())!;
        Assert.Equal(G(x.Second), (string?)still["enrollmentId"]);
        Assert.Equal(G(own), (string?)still["closedTaskId"]);
        var target = await AssertRestorableAsync(c);
        Assert.Equal(G(own), await StillMatchingAsync(target.Database, x.Second));
    }

    /// <summary>もう1つの道：前の登録の作業を開いたまま登録し直し、その後で閉じる（missed-lab-follow-up.md 5.3 の「登録し直した後に残っていた前の登録の開いた作業を閉じたときも同じ」）。</summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "#1019-2")]
    [Trait("Hazard", "HZ-203")]
    [Trait("Hazard", "HZ-313")]
    public async Task AC2_export_can_be_imported_when_the_open_task_of_the_previous_enrollment_is_closed_after_the_patient_was_enrolled_again()
    {
        var c = await ClinicAsync();
        var p = await RegisterAsync(c, 1);
        var first = await EnrollAsync(c, p);
        await ExtractAsync(c);
        var left = await OpenTaskAsync(c, p);
        await EndAsync(c, p, first);
        var second = await EnrollAsync(c, p);

        // 開いた作業が残っている間は、2つ目を作らない（患者・種類ごとに開いた作業は1つ）
        var run = await ExtractAsync(c);
        Assert.Equal(0, (int)run["createdCount"]!);
        Assert.Equal(1, (int)run["alreadyOpenCount"]!);
        Assert.Equal(left, await OpenTaskAsync(c, p));

        await CloseAsync(c, p, left);
        run = await ExtractAsync(c);

        await AssertRestorableAsync(c);
        Assert.Equal(1, (int)run["createdCount"]!);
        Assert.Equal(1, await CountAsync(Root.Database, "SELECT count(*) FROM care.task WHERE enrollment_id = @e AND status = 'open'", ("e", second)));
    }

    // ======================= AC3 直す前に作られた同じ状態のデータ =======================

    private async Task MigrateCareToPreviousAsync()
    {
        var options = new DbContextOptionsBuilder<CareSupportDbContext>();
        CareSupportDbContext.Configure(options, Root.Database.OwnerConnectionString);
        await using var db = new CareSupportDbContext(options.Options);
        await db.GetService<IMigrator>().MigrateAsync(PreviousCareMigration, cancellationToken: Ct);
    }

    private static async Task<string?> SqlStateAsync(TestDatabase db, string sql, params (string Name, object Value)[] parameters)
    {
        try
        {
            await ExecAsync(db, sql, parameters);
            return null;
        }
        catch (PostgresException e)
        {
            return e.SqlState;
        }
    }

    /// <summary>
    /// 直す前の版で、登録し直した患者の「閉じた後も」の列に前の登録の作業が入ったデータを作り、版を上げて（--migrate）書き出し、取り込む。
    /// 直し方（移行で直す・書き出すときに直す）は問わない。登録が終わっていると、次の抽出では直らず、終えた登録の書き換えは DB のトリガーが拒む（ended の場合）。
    /// 正しい「閉じた後も」（自分の登録の作業を指すもの）は消えないこと、ほかの列と作業は変わらないこと、終えた登録の書き換えの禁止が移行の後も効くことも確かめる。
    /// </summary>
    [Theory]
    [InlineData("active")]
    [InlineData("ended")]
    [Trait("Status", "Pending")]
    [Trait("Req", "#1019-3")]
    [Trait("Hazard", "HZ-203")]
    [Trait("Hazard", "HZ-313")]
    public async Task AC3_data_left_by_the_version_before_the_fix_can_be_exported_and_imported_after_the_upgrade(string secondStatus)
    {
        var c = await ClinicAsync();
        // 患者2：自分の登録の作業を閉じ、「閉じた後も」に正しく出ている
        var kept = await RegisterAsync(c, 2);
        var keptEnrollment = await EnrollAsync(c, kept);
        await ExtractAsync(c);
        var keptTask = await OpenTaskAsync(c, kept);
        await CloseAsync(c, kept, keptTask);
        await ExtractAsync(c);
        Assert.Equal(G(keptTask), await StillMatchingAsync(Root.Database, keptEnrollment));
        // 患者1：登録し直した（この後の抽出は、直す前の版が書いた結果を SQL で作る）
        var x = await CloseEndAndReenrollAsync(c, 1);
        await MigrateCareToPreviousAsync();
        Assert.Equal(1, await ExecAsync(Root.Database, """
            UPDATE care.enrollment e SET still_matching_closed_task_id = @k, last_source_state = 'readable', last_run_id = r.id, source_state_since_run_id = r.id
            FROM (SELECT id FROM care.extraction_run WHERE tenant_id = @t ORDER BY run_at DESC LIMIT 1) r WHERE e.id = @e
            """, ("k", x.ClosedTask), ("t", c.Tenant.Id), ("e", x.Second)));
        if (secondStatus == "ended")
        {
            await ExecAsync(Root.Database, """
                UPDATE care.enrollment SET status = 'ended', ended_at = @at, ended_by = @s, end_reason = 'transferred', end_note = '他院へ移った（架空）', version = version + 1 WHERE id = @e
                """, ("at", Clock.GetUtcNow().UtcDateTime), ("s", c.Staff.StaffId), ("e", x.Second));
        }

        Assert.Equal(1, await MismatchedAsync(Root.Database, c.Tenant.Id)); // 直す前の状態ができている
        var tasks = await RowsAsync(Root.Database, "task", c.Tenant.Id);
        var enrollments = await RowsAsync(Root.Database, "enrollment", c.Tenant.Id, "still_matching_closed_task_id");

        var (migrated, migration) = await RunAsync(Root.Database, "", "--migrate");
        Assert.True(migrated == 0, $"版を上げられない：{migration}");
        var folder = await ExportOkAsync(c.Tenant);
        var target = await NewTargetAsync(Sources);
        var (exit, output) = await ImportAsync(target, folder);

        Assert.True(exit == 0, $"直す前のデータの書き出しを取り込めない：{output}");
        Assert.Equal(0, await MismatchedAsync(target.Database, c.Tenant.Id));
        Assert.Equal(G(keptTask), await StillMatchingAsync(target.Database, keptEnrollment)); // 正しい「閉じた後も」は消さない
        Assert.Equal(2, tasks.Count); // 空の一致でない
        Assert.Equal(3, enrollments.Count);
        AssertContainsEveryColumn(tasks, await RowsAsync(target.Database, "task", c.Tenant.Id));
        AssertContainsEveryColumn(enrollments, await RowsAsync(target.Database, "enrollment", c.Tenant.Id, "still_matching_closed_task_id"));
        // 終えた登録は、移行の後も所有者でさえ書き換えられない（トリガー enrollment_guard。移行の中で一時的に止めたなら、戻してあること）
        Assert.Equal("ZC003", await SqlStateAsync(Root.Database, "UPDATE care.enrollment SET end_note = '書き換え（架空）' WHERE id = @e", ("e", x.First)));

        if (secondStatus == "active")
        {
            // 取り込み先の最初の抽出で、登録し直した患者は拾い直される（「閉じた後も」の印を外したまま、どこにも出なくならない）
            var (staff, _) = await ReissueAndLoginAsync(target, c.Tenant, c.Staff.User.UserId, c.Staff.User.DisplayName);
            var run = await OkAsync(await staff.PostAsync($"{Care}/extraction-runs"));
            Assert.Equal(1, (int)run["createdCount"]!);
            Assert.Equal(1, (int)run["suppressedCount"]!); // 患者2
            Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM care.task WHERE enrollment_id = @e AND status = 'open'", ("e", x.Second)));
        }
    }

    /// <summary>前の版の行の列が、同じ順の行にすべて同じ値で残っていること（後の版で足した列は数えない）。</summary>
    private static void AssertContainsEveryColumn(List<string> before, List<string> after)
    {
        Assert.Equal(before.Count, after.Count);
        for (var i = 0; i < before.Count; i++)
        {
            var (b, a) = (JsonNode.Parse(before[i])!.AsObject(), JsonNode.Parse(after[i])!.AsObject());
            foreach (var (name, value) in b) Assert.True(a.ContainsKey(name) && JsonNode.DeepEquals(value, a[name]), $"{i + 1} 行目の {name} が変わった");
        }
    }

    // ======================= AC4 取り込みの検査は緩めない =======================

    /// <summary>
    /// 「閉じた後も」の列が、別の患者・別の医療機関（取り込み先に実在する）・同じ患者の前の登録・同じ登録の取り消した作業を指す書き出しは、今までどおり規則の符号で全体を拒む。
    /// 今の実装でも通る（変わらないことの確かめ）。
    /// </summary>
    [Theory]
    [InlineData("another-patient")]
    [InlineData("another-tenant")]
    [InlineData("previous-enrollment")]
    [InlineData("own-cancelled")]
    [Trait("Req", "#1019-4")]
    [Trait("Hazard", "HZ-313")]
    [Trait("Hazard", "HZ-302")]
    public async Task AC4_import_still_refuses_a_still_matching_reference_that_is_not_a_done_task_of_the_same_enrollment(string kind)
    {
        var c = await ClinicAsync();
        var x = await CloseEndAndReenrollAsync(c, 1); // 登録し直した後は抽出しない（「閉じた後も」は空のまま）
        var other = await RegisterAsync(c, 2);
        await EnrollAsync(c, other);
        var cancelled = await RegisterAsync(c, 3);
        var cancelledEnrollment = await EnrollAsync(c, cancelled);
        // 患者1をいったん終えて、患者2・3だけを抽出する（患者1の結果に左右されないように）
        await EndAsync(c, x.P, x.Second);
        await ExtractAsync(c);
        var otherTask = await OpenTaskAsync(c, other);
        await CloseAsync(c, other, otherTask);
        var cancelledTask = await OpenTaskAsync(c, cancelled);
        await CloseAsync(c, cancelled, cancelledTask, cancel: true);
        var third = await EnrollAsync(c, x.P);

        var target = await NewTargetAsync(Sources);
        var b = await ClinicAsync(CodeB, "架空第二クリニック", 20);
        var bPatient = await RegisterAsync(b, 1);
        await EnrollAsync(b, bPatient);
        await ExtractAsync(b);
        var bTask = await OpenTaskAsync(b, bPatient);
        await CloseAsync(b, bPatient, bTask);
        await ImportOkAsync(target, await ExportOkAsync(b.Tenant));
        var bBefore = await RowsAsync(target.Database, "task", b.Tenant.Id);
        Assert.Single(bBefore);

        var (enrollment, task) = kind switch
        {
            "another-patient" => (third, otherTask),
            "another-tenant" => (third, bTask),
            "previous-enrollment" => (third, x.ClosedTask),
            _ => (cancelledEnrollment, cancelledTask),
        };
        var folder = await ExportOkAsync(c.Tenant);
        var line = RowsOf(folder, EnrollmentFile).FindIndex(r => (string?)r["id"] == G(enrollment)) + 1;
        Rewrite(folder, EnrollmentFile, rows =>
        {
            var row = rows.Single(r => (string?)r["id"] == G(enrollment));
            Assert.Null(row["stillMatchingClosedTaskId"]);
            row["stillMatchingClosedTaskId"] = G(task);
            return rows;
        });

        var (exit, output) = await ImportAsync(target, folder);

        Assert.NotEqual(0, exit);
        Assert.Contains($"規則 {Rule} ", output, StringComparison.Ordinal);
        Assert.Contains($"{EnrollmentFile} の {line} 行目", output, StringComparison.Ordinal);
        foreach (var fragment in new[] { G(task), G(enrollment), "23503", "violates", "架空　再登録" }) Assert.DoesNotContain(fragment, output, StringComparison.Ordinal);
        foreach (var table in new[] { "enrollment", "task", "extraction_run" })
            Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM care.{table} WHERE tenant_id = @t", ("t", c.Tenant.Id)));
        Assert.Equal(bBefore, await RowsAsync(target.Database, "task", b.Tenant.Id));
    }

    /// <summary>同じ登録の作業しか指せないことを、アプリを通さない書き込み（管理用の接続）でも DB の外部キーが拒む（missed-lab-follow-up.md 6節と同じ形）。</summary>
    [Theory]
    [InlineData("previous-enrollment")]
    [InlineData("another-patient")]
    [Trait("Status", "Pending")]
    [Trait("Req", "#1019-4")]
    [Trait("Hazard", "HZ-313")]
    public async Task AC4_database_refuses_a_still_matching_reference_to_a_task_of_another_enrollment(string kind)
    {
        var c = await ClinicAsync();
        var x = await CloseEndAndReenrollAsync(c, 1);
        var other = await RegisterAsync(c, 2);
        var otherEnrollment = await EnrollAsync(c, other);
        await EndAsync(c, x.P, x.Second);
        await ExtractAsync(c);
        var otherTask = await OpenTaskAsync(c, other);
        await CloseAsync(c, other, otherTask);
        var third = await EnrollAsync(c, x.P);
        const string Point = "UPDATE care.enrollment SET still_matching_closed_task_id = @k WHERE id = @e";

        Assert.Null(await SqlStateAsync(Root.Database, Point, ("k", otherTask), ("e", otherEnrollment))); // 自分の登録の作業なら書ける（空振りでない）
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation,
            await SqlStateAsync(Root.Database, Point, ("k", kind == "another-patient" ? otherTask : x.ClosedTask), ("e", third)));
        Assert.Equal("-", await StillMatchingAsync(Root.Database, third));
    }

    // ======================= 操作の順番を変えても成り立つか（design-and-verification.md 3.5） =======================

    /// <summary>
    /// 患者3人の台帳の登録・登録を終える・抽出・閉じる・取り消すを、種を固定した乱数で並べる。毎手の後に「閉じた後も」が同じ登録の対応済みの作業だけを指すこと、
    /// 抽出の後に有効な登録の患者が必ず「開いた作業」か「閉じた後も」のどちらかに出ること（どこにも出ずに漏れない。どの患者もいつも条件に当たる）を確かめ、最後に書き出して取り込む。
    /// 失敗の文には、種と操作の列（操作の種類と患者の番号 1〜3）だけを出す。
    /// </summary>
    [Theory]
    [InlineData(1019_001)]
    [InlineData(1019_002)]
    [InlineData(1019_003)]
    [Trait("Status", "Pending")]
    [Trait("Req", "#1019-2")]
    [Trait("Hazard", "HZ-203")]
    [Trait("Hazard", "HZ-313")]
    public async Task AC2_any_order_of_enroll_end_extract_close_and_cancel_keeps_references_in_the_same_enrollment_and_the_export_importable(int seed)
    {
        var random = new Random(seed);
        var c = await ClinicAsync();
        var patients = new[] { await RegisterAsync(c, 1), await RegisterAsync(c, 2), await RegisterAsync(c, 3) };
        var active = new Guid?[3];
        var closedBefore = new bool[3]; // 前の登録で対応済みにした作業がある
        var steps = new List<string>();
        var reenrolledAndExtracted = 0;
        string Because() => $"種 {seed}、操作の列：{string.Join(" ", steps)}";

        async Task ExtractAndCheckAsync()
        {
            steps.Add("extract");
            await ExtractAsync(c);
            reenrolledAndExtracted += Enumerable.Range(0, 3).Count(i => active[i] is not null && closedBefore[i]);
            for (var i = 0; i < 3; i++)
            {
                if (active[i] is not { } e) continue;
                var seen = await CountAsync(Root.Database, """
                    SELECT (SELECT count(*) FROM care.task WHERE tenant_id = @t AND patient_key_value = @n AND status = 'open')
                         + (SELECT count(*) FROM care.enrollment WHERE id = @e AND still_matching_closed_task_id IS NOT NULL)
                    """, ("t", c.Tenant.Id), ("n", patients[i].Number), ("e", e));
                Assert.True(seen == 1, $"患者{i + 1} が「開いた作業」と「閉じた後も」のちょうど一方に出ていない（{seen}）。{Because()}");
            }
        }

        for (var step = 0; step < 36; step++)
        {
            var i = random.Next(3);
            var open = await TextsAsync(Root.Database, "SELECT id::text FROM care.task WHERE tenant_id = @t AND patient_key_value = @n AND status = 'open'", ("t", c.Tenant.Id), ("n", patients[i].Number));
            switch (random.Next(6))
            {
                case 0 or 1:
                    await ExtractAndCheckAsync();
                    break;
                case 2 when open.Count == 1:
                    steps.Add($"cancel{i + 1}");
                    await CloseAsync(c, patients[i], Guid.Parse(open[0]), cancel: true);
                    break;
                case 3 or 4 when open.Count == 1:
                    steps.Add($"close{i + 1}");
                    await CloseAsync(c, patients[i], Guid.Parse(open[0]));
                    break;
                default:
                    if (active[i] is { } enrolled)
                    {
                        steps.Add($"end{i + 1}");
                        await EndAsync(c, patients[i], enrolled);
                        active[i] = null;
                        closedBefore[i] |= await CountAsync(Root.Database, "SELECT count(*) FROM care.task WHERE enrollment_id = @e AND status = 'done'", ("e", enrolled)) > 0;
                    }
                    else
                    {
                        steps.Add($"enroll{i + 1}");
                        active[i] = await EnrollAsync(c, patients[i]);
                    }

                    break;
            }

            Assert.True(await MismatchedAsync(Root.Database, c.Tenant.Id) == 0, $"「閉じた後も」が別の登録の作業を指した。{Because()}");
        }

        await ExtractAndCheckAsync();
        Assert.True(await MismatchedAsync(Root.Database, c.Tenant.Id) == 0, $"「閉じた後も」が別の登録の作業を指した。{Because()}");
        Assert.True(reenrolledAndExtracted > 0, $"登録し直した患者の抽出が一度もない（空振り）。{Because()}");
        await AssertRestorableAsync(c, Because());
    }
}
