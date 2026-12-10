using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 診療支援層（care）の書き出し・取り込み（#560、リスクA）の受入試験のうち、取り込み先に連携元の構成（CareSupport:Sources）を置いて、
/// 職員が使う形（継続管理の API）で確かめるもの（tenant-export.md 17.9 の4・5・11、10 の key_system_differs）。
/// qa の受入テストの PR #599 が「足場が要る」として残したもので、実装の PR で、取り込み先に構成を渡す足場（<see cref="TenantExportTestBase.NewTargetAsync"/> の settings）と一緒に足した。
/// 危険事象 HZ-313（取り込みで作業・連絡・割当が別の患者に結び付く）・HZ-203（閉じた作業の後の拾い直し）・HZ-213（台帳に載った患者が読めない）。
///
/// 元の継続管理のデータは、通常の API（設定・登録・抽出・割当・連絡・誤記の印・閉じる・取り消す）で作る。
/// 連携元は、kakuu-01 が本体そのもの（種類 zero。患者は本体の患者の API で登録する）、kakuu-02 が架空の連携元（種類 fixture）。
/// 取り込み先では、取り込んだ管理者（医師の職種も持つ）を運用者の口で戻してログインし、同じ API を呼ぶ。試験の時計は元と取り込み先で同じ。
/// 架空のデータだけを使う。
/// </summary>
[Trait("Issue", "560")]
public sealed class Issue560CareExportUseTests : TenantExportTestBase
{
    private const string Care = "/api/care";
    private const string ZeroCode = "kakuu-01";
    private const string FixtureCode = "kakuu-02";
    private const string ZeroSystem = Zero.Kernel.Fhir.ZeroFhirCanonical.SidBase + "patient-number";
    private const string FixtureSystem = "https://example.invalid/fhir/sid/kakuu-patient-number";
    private const string OtherSystem = "https://example.invalid/fhir/sid/other-patient-number";

    private static readonly string[] RunFields =
        ["outcome", "asOfDate", "enrolledCount", "createdCount", "alreadyOpenCount", "suppressedCount", "unreadableCount", "outOfScopeCount", "notMatchingCount"];

    private static readonly Dictionary<string, string?> ZeroSource = new() { [$"CareSupport:Sources:{ZeroCode}:Kind"] = "zero" };

    private static readonly Dictionary<string, string?> FixtureSource = new()
    {
        [$"CareSupport:Sources:{FixtureCode}:Kind"] = "fixture",
        [$"CareSupport:Sources:{FixtureCode}:PatientIdentifierSystem"] = FixtureSystem,
    };

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        foreach (var (name, value) in ZeroSource.Concat(FixtureSource)) builder.UseSetting(name, value);
    }

    private sealed record Clinic(TestTenant Tenant, TestStaff Admin, TestStaff Nurse, Browser AdminBrowser);

    private async Task<Clinic> ClinicAsync(string code, string name, int slot)
    {
        var tenant = await CreateTenantAsync(code, name);
        var admin = await CreateStaffAsync(tenant, $"test-admin-{slot + 1:D2}", "試験 管理者一", Role.Admin, Role.Physician);
        var nurse = await CreateStaffAsync(tenant, $"test-user-{slot + 21:D2}", "架空 看護師一", Role.Nurse);
        var browser = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await browser.LoginAsync(admin.User, Clock.GetUtcNow())).StatusCode);
        return new Clinic(tenant, admin, nurse, browser);
    }

    private static JsonObject Key(string system, string value) => new() { ["system"] = system, ["value"] = value };

    private static async Task<JsonNode> OkJsonAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}：{text}");
        return JsonNode.Parse(text)!;
    }

    private static async Task SetSinceLastVisitDaysAsync(Browser admin, int days) =>
        await OkJsonAsync(await admin.SendAsync(HttpMethod.Put, "/api/settings/care.extraction.since_last_visit_days", new JsonObject
        {
            ["value"] = new JsonObject { ["days"] = days }, ["useDefault"] = false, ["expectedRevision"] = 0, ["reason"] = "試験の設定（架空）",
        }));

    /// <summary>登録の前の確かめ（連携元の表示を見る）をして、見た生年月日で台帳に登録する（care-followup.md 6.5）。</summary>
    private static async Task EnrollAsync(Browser browser, JsonObject key, Guid? primaryStaff)
    {
        var lookup = await OkJsonAsync(await browser.PostAsync($"{Care}/source-patients/lookup", new JsonObject { ["patientKey"] = key.DeepClone() }));
        Assert.Equal("readable", (string?)lookup["state"]);
        await OkJsonAsync(await browser.PostAsync($"{Care}/enrollments", new JsonObject
        {
            ["patientKey"] = key.DeepClone(), ["confirmedBirthDate"] = (string?)lookup["patient"]!["birthDate"], ["program"] = "diabetes",
            ["primaryStaffId"] = primaryStaff?.ToString(),
        }), HttpStatusCode.Created);
    }

    private static async Task<JsonNode> ExtractAsync(Browser browser) => await OkJsonAsync(await browser.PostAsync($"{Care}/extraction-runs"));

    private static async Task<(Guid Id, int Version)> OpenTaskAsync(TestDatabase db, Guid tenant, string number)
    {
        var row = (await TextsAsync(db, "SELECT id || '|' || version FROM care.task WHERE tenant_id = @t AND patient_key_value = @v AND status = 'open'", ("t", tenant), ("v", number))).Single();
        return (Guid.Parse(row.Split('|')[0]), int.Parse(row.Split('|')[1], System.Globalization.CultureInfo.InvariantCulture));
    }

    private async Task<Guid> ContactAsync(Browser browser, Guid task, JsonObject key, string result, string note)
    {
        var body = await OkJsonAsync(await browser.PostAsync($"{Care}/tasks/{task}/contacts", new JsonObject
        {
            ["patientKey"] = key.DeepClone(), ["clientRequestId"] = Guid.NewGuid().ToString(),
            ["attemptedAt"] = Clock.GetUtcNow().AddMinutes(-5).ToString("o", System.Globalization.CultureInfo.InvariantCulture),
            ["method"] = "phone", ["result"] = result, ["note"] = note,
        }), HttpStatusCode.Created);
        return Guid.Parse((string)body["attemptId"]!);
    }

    private static readonly System.Text.Json.JsonSerializerOptions RawTextOptions = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// 応答の本文を、日本語を \uXXXX に書き換えずに文字列にする（応答はそのまま書き換えているので、日本語を Contains で探すと必ず見つからず、
    /// DoesNotContain は必ず通ってしまう。CareTestBase.RawText と同じ落とし穴）。
    /// </summary>
    private static string Raw(string body) => JsonNode.Parse(body)!.ToJsonString(RawTextOptions);

    /// <summary>応答の本文（トレースIDと DB の時刻を伏せる）。</summary>
    private static async Task<string> PostBodyAsync(Browser browser, string path, JsonObject body)
    {
        using var response = await browser.PostAsync(path, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WithoutServerNow(WithoutTrace(await response.Content.ReadAsStringAsync(Ct)));
    }

    // ======================= 連携元 zero の場面 =======================

    private sealed record ZeroScene(Clinic C, string[] Numbers, string[] Names, Guid[] Tasks);

    /// <summary>
    /// 本体の患者3人を登録し、台帳に載せ、抽出で作業を作る（受診がないので「400日以内に受診なし」で拾われる）。
    /// 患者1：連絡（つながらない）→ 看護師へ引継ぎ → 連絡（つながった）→ 対応済み（その他）。患者2：連絡 → 誤記の印 → 取り消し。患者3：連絡して開いたまま。
    /// </summary>
    private async Task<ZeroScene> SeedZeroSceneAsync()
    {
        var c = await ClinicAsync(ZeroCode, "架空第一クリニック", 0);
        var clerkStaff = await CreateStaffAsync(c.Tenant, "test-user-01", "架空 事務一", Role.Clerk);
        var clerk = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await clerk.LoginAsync(clerkStaff.User, Clock.GetUtcNow())).StatusCode);
        var numbers = new List<string>();
        var names = new List<string>();
        for (var i = 1; i <= 3; i++)
        {
            var person = Person(i);
            person["name"] = $"架空　継続{i}";
            numbers.Add((await RegisterOkAsync(clerk, person)).Number);
            names.Add($"架空　継続{i}");
        }

        await SetSinceLastVisitDaysAsync(c.AdminBrowser, 30);
        foreach (var n in numbers) await EnrollAsync(c.AdminBrowser, Key(ZeroSystem, n), c.Nurse.StaffId);
        var run = await ExtractAsync(c.AdminBrowser);
        Assert.Equal(3, (int)run["createdCount"]!);
        var tasks = new Guid[3];
        for (var i = 0; i < 3; i++) tasks[i] = (await OpenTaskAsync(Root.Database, c.Tenant.Id, numbers[i])).Id;

        // 患者1：連絡 → 引継ぎ → 連絡 → 対応済み
        var k1 = Key(ZeroSystem, numbers[0]);
        await ContactAsync(c.AdminBrowser, tasks[0], k1, "not_reached", "留守番電話なし（架空）");
        var v = (await OpenTaskAsync(Root.Database, c.Tenant.Id, numbers[0])).Version;
        await OkJsonAsync(await c.AdminBrowser.PostAsync($"{Care}/tasks/{tasks[0]}/assignment", new JsonObject
        {
            ["patientKey"] = k1.DeepClone(), ["expectedVersion"] = v, ["toStaffId"] = c.Admin.StaffId.ToString(), ["memo"] = "夕方にかけ直す（架空）",
        }));
        await ContactAsync(c.AdminBrowser, tasks[0], k1, "reached", "来週受診すると話した（架空）");
        v = (await OpenTaskAsync(Root.Database, c.Tenant.Id, numbers[0])).Version;
        await OkJsonAsync(await c.AdminBrowser.PostAsync($"{Care}/tasks/{tasks[0]}/close", new JsonObject
        {
            ["patientKey"] = k1.DeepClone(), ["expectedVersion"] = v, ["outcome"] = "other", ["appointmentRef"] = null, ["note"] = "受診すると確かめた（架空）",
        }));

        // 患者2：連絡 → 誤記の印 → 取り消し
        var k2 = Key(ZeroSystem, numbers[1]);
        var attempt = await ContactAsync(c.AdminBrowser, tasks[1], k2, "wrong_number", "番号違い（架空）");
        await OkJsonAsync(await c.AdminBrowser.PostAsync($"{Care}/tasks/{tasks[1]}/contacts/{attempt}/retraction", new JsonObject
        {
            ["patientKey"] = k2.DeepClone(), ["clientRequestId"] = Guid.NewGuid().ToString(), ["reason"] = "別の患者の記録だった（架空）",
        }), HttpStatusCode.Created);
        v = (await OpenTaskAsync(Root.Database, c.Tenant.Id, numbers[1])).Version;
        await OkJsonAsync(await c.AdminBrowser.PostAsync($"{Care}/tasks/{tasks[1]}/cancel", new JsonObject
        {
            ["patientKey"] = k2.DeepClone(), ["expectedVersion"] = v, ["reason"] = "created_in_error", ["note"] = "試験（架空）",
        }));

        // 患者3：連絡して開いたまま
        await ContactAsync(c.AdminBrowser, tasks[2], Key(ZeroSystem, numbers[2]), "message_left", "伝言を残した（架空）");
        return new ZeroScene(c, [.. numbers], [.. names], tasks);
    }

    /// <summary>利用者に見える継続管理の画面の元になる本文（一覧・詳細・台帳の検索）。</summary>
    private static async Task<List<string>> CareViewsAsync(Browser browser, ZeroScene x)
    {
        var views = new List<string>
        {
            await BodyOkAsync(browser, $"{Care}/tasks?state=open"),
            await BodyOkAsync(browser, $"{Care}/tasks?state=closed"),
        };
        foreach (var task in x.Tasks) views.Add(await BodyOkAsync(browser, $"{Care}/tasks/{task}"));
        foreach (var n in x.Numbers) views.Add(await PostBodyAsync(browser, $"{Care}/enrollments/search", new JsonObject { ["patientKey"] = Key(ZeroSystem, n) }));
        return views;
    }

    // ======================= 4. 使う形での確かめ（17.9 の4） =======================

    [Fact]
    [Trait("Req", "#560-2")]
    [Trait("Hazard", "HZ-313")]
    public async Task Care_AfterImport_TaskDetailShowsTheSamePatientFromTheZeroSource()
    {
        var x = await SeedZeroSceneAsync();
        var before = await CareViewsAsync(x.C.AdminBrowser, x);
        // 元の詳細に、本体から読んだ患者の表示（氏名・患者番号）と連絡・割当・閉じた理由が出ていること（比べる値が空でない）
        for (var i = 0; i < 3; i++)
        {
            var patient = JsonNode.Parse(before[2 + i])!["patient"]!;
            Assert.Equal(x.Names[i], (string?)patient["name"]);
            Assert.Equal(x.Numbers[i], (string?)patient["patientKey"]!["value"]);
            Assert.True((bool)patient["readable"]!);
        }

        Assert.Contains("夕方にかけ直す（架空）", Raw(before[2]), StringComparison.Ordinal);
        Assert.Contains("受診すると確かめた（架空）", Raw(before[2]), StringComparison.Ordinal);
        Assert.Contains("別の患者の記録だった（架空）", Raw(before[3]), StringComparison.Ordinal);

        var folder = await ExportOkAsync(x.C.Tenant);
        var target = await NewTargetAsync(ZeroSource);
        await ImportOkAsync(target, folder);
        var (admin, _) = await ReissueAndLoginAsync(target, x.C.Tenant, x.C.Admin.User.UserId, x.C.Admin.User.DisplayName);

        // 同じ患者（本体の患者番号と台帳の鍵が同じ時点で運ばれ、同じ人を指す）・同じ連絡の経過・同じ割当の履歴・同じ閉じた理由に見える
        var after = await CareViewsAsync(admin, x);
        for (var i = 0; i < before.Count; i++) Assert.Equal(before[i], after[i]);
    }

    // ======================= 5. 移した後の最初の抽出（17.9 の5） =======================

    [Fact]
    [Trait("Req", "#560-2")]
    [Trait("Hazard", "HZ-203")]
    public async Task Care_AfterImport_FirstExtractionDoesNotRecreateClosedTasksWithUnchangedFacts()
    {
        var x = await SeedZeroSceneAsync();
        var folder = await ExportOkAsync(x.C.Tenant);
        var target = await NewTargetAsync(ZeroSource);
        await ImportOkAsync(target, folder);
        var (admin, _) = await ReissueAndLoginAsync(target, x.C.Tenant, x.C.Admin.User.UserId, x.C.Admin.User.DisplayName);

        // 元と取り込み先で、同じ日（同じ試験の時計）に抽出する
        var sourceRun = await ExtractAsync(x.C.AdminBrowser);
        var targetRun = await ExtractAsync(admin);

        static string Counts(JsonNode run) => string.Join(",", RunFields.Select(f => run[f]?.ToJsonString() ?? "null"));
        Assert.Equal(Counts(sourceRun), Counts(targetRun));

        // 対応済みにした患者1に、同じ事実のまま新しい作業ができない（2人目の電話を生まない。HZ-203）。元でもできないことを先に確かめる
        foreach (var db in new[] { Root.Database, target.Database })
            Assert.Equal(0, await CountAsync(db, "SELECT count(*) FROM care.task WHERE tenant_id = @t AND patient_key_value = @v AND status = 'open'", ("t", x.C.Tenant.Id), ("v", x.Numbers[0])));

        // 作られた作業・「閉じた後も条件に当たり続けている」・「台帳の要確認」が、件数と鍵まで同じ
        const string Tasks = "SELECT patient_key_value || '|' || kind || '|' || status || '|' || fact_fingerprint || '|' || (created_by_run_id = (SELECT id FROM care.extraction_run WHERE tenant_id = @t ORDER BY run_at DESC, id DESC LIMIT 1)) FROM care.task WHERE tenant_id = @t ORDER BY 1";
        const string Enrollments = "SELECT e.patient_key_value || '|' || coalesce(e.last_source_state, '-') || '|' || coalesce(t.patient_key_value, '-') FROM care.enrollment e LEFT JOIN care.task t ON t.tenant_id = e.tenant_id AND t.id = e.still_matching_closed_task_id WHERE e.tenant_id = @t ORDER BY 1";
        Assert.Equal(await TextsAsync(Root.Database, Tasks, ("t", x.C.Tenant.Id)), await TextsAsync(target.Database, Tasks, ("t", x.C.Tenant.Id)));
        Assert.Equal(await TextsAsync(Root.Database, Enrollments, ("t", x.C.Tenant.Id)), await TextsAsync(target.Database, Enrollments, ("t", x.C.Tenant.Id)));
        static string Lists(JsonNode list) => string.Join(";",
            (list["stillMatchingAfterClose"]?.AsArray() ?? []).Select(r => (string?)r!["taskId"]).Order(StringComparer.Ordinal)
            .Concat((list["enrollmentsToCheck"]?.AsArray() ?? []).Select(r => (string?)r!["patientKey"]!["value"] + "|" + (string?)r!["state"]).Order(StringComparer.Ordinal)));
        Assert.Equal(Lists(JsonNode.Parse(await BodyOkAsync(x.C.AdminBrowser, $"{Care}/tasks?state=open"))!),
            Lists(JsonNode.Parse(await BodyOkAsync(admin, $"{Care}/tasks?state=open"))!));
    }

    // ======================= 架空の連携元の場面 =======================

    private static JsonObject FixturePatient(string id, string number, string name, string birth, string phone) => new()
    {
        ["resourceType"] = "Patient",
        ["id"] = id,
        ["identifier"] = new JsonArray(new JsonObject { ["system"] = FixtureSystem, ["value"] = number }),
        ["active"] = true,
        ["name"] = new JsonArray(new JsonObject { ["text"] = name }),
        ["gender"] = "female",
        ["birthDate"] = birth,
        ["telecom"] = new JsonArray(new JsonObject { ["system"] = "phone", ["value"] = phone }),
    };

    private static JsonObject BundleOf(params JsonObject[] resources) => new()
    {
        ["resourceType"] = "Bundle",
        ["type"] = "collection",
        ["entry"] = new JsonArray([.. resources.Select(r => (JsonNode?)new JsonObject { ["resource"] = r })]),
    };

    /// <summary>架空の連携元 X に患者1人を置き、台帳に載せ、抽出で作業を作る（受診がないので拾われる）。</summary>
    private async Task<(Clinic C, Guid Task)> SeedFixtureSceneAsync(string number)
    {
        var c = await ClinicAsync(FixtureCode, "架空第二クリニック", 20);
        await OkJsonAsync(await c.AdminBrowser.PostAsync("/api/dev/care-source/bundles", BundleOf(FixturePatient("px-1", number, "架空　元の患者X", "1975-06-15", "000-0000-1111"))));
        await SetSinceLastVisitDaysAsync(c.AdminBrowser, 30);
        await EnrollAsync(c.AdminBrowser, Key(FixtureSystem, number), c.Nurse.StaffId);
        Assert.Equal(1, (int)(await ExtractAsync(c.AdminBrowser))["createdCount"]!);
        return (c, (await OpenTaskAsync(Root.Database, c.Tenant.Id, number)).Id);
    }

    // ======================= 10. 知らせ：鍵の system が違う（17.9 の10） =======================

    [Fact]
    [Trait("Req", "#560-2")]
    [Trait("Hazard", "HZ-213")]
    public async Task Care_Import_ReportsKeySystemDifferencesAndTheFirstExtractionListsThemForReview()
    {
        const string Number = "K560-01";
        var (c, task) = await SeedFixtureSceneAsync(Number);
        var settings = new Dictionary<string, string?>
        {
            [$"CareSupport:Sources:{FixtureCode}:Kind"] = "fixture",
            [$"CareSupport:Sources:{FixtureCode}:PatientIdentifierSystem"] = OtherSystem, // 取り込み先の構成の system が元と違う
        };
        var target = await NewTargetAsync(settings);

        var (exit, output) = await ImportAsync(target, await ExportOkAsync(c.Tenant));

        Assert.True(exit == 0, output); // 拒まない
        Assert.Contains("規則 care.key_system_differs に当たります（1 件）", output, StringComparison.Ordinal);
        Assert.Contains("care.source_identity_not_verified", output, StringComparison.Ordinal);
        Assert.DoesNotContain("care.source_not_configured", output, StringComparison.Ordinal);
        foreach (var fragment in new[] { Number, FixtureSystem, OtherSystem }) Assert.DoesNotContain(fragment, output, StringComparison.Ordinal); // 鍵の値・system を出さない

        // 最初の抽出で、該当の登録が「台帳の要確認」に出て、作業は増えない
        var (admin, _) = await ReissueAndLoginAsync(target, c.Tenant, c.Admin.User.UserId, c.Admin.User.DisplayName);
        await ExtractAsync(admin);
        var list = JsonNode.Parse(await BodyOkAsync(admin, $"{Care}/tasks?state=open"))!;
        Assert.Contains(list["enrollmentsToCheck"]!.AsArray(), r => (string?)r!["patientKey"]!["value"] == Number && (string?)r["state"] == "key_system_mismatch");
        Assert.Equal([task.ToString()], await TextsAsync(target.Database, "SELECT id::text FROM care.task WHERE tenant_id = @t", ("t", c.Tenant.Id)));
    }

    // ======================= 11. 取り込み先の構成が別の実体を指す（17.9 の11） =======================

    [Fact]
    [Trait("Req", "#560-2")]
    [Trait("Hazard", "HZ-313")]
    public async Task Care_AfterImport_SourcePointingToAnotherEntityShowsNoOtherPersonAndListsForReview()
    {
        const string Number = "K560-02";
        var (c, task) = await SeedFixtureSceneAsync(Number);
        var target = await NewTargetAsync(FixtureSource); // system は元と同じ。中身は別の実体 Y

        var (exit, output) = await ImportAsync(target, await ExportOkAsync(c.Tenant));

        // 取り込みでは確かめられない（連携元を読まない）。知らせは「確かめていない」だけ
        Assert.True(exit == 0, output);
        Assert.Contains("care.source_identity_not_verified", output, StringComparison.Ordinal);
        Assert.DoesNotContain("care.source_not_configured", output, StringComparison.Ordinal);
        Assert.DoesNotContain("care.key_system_differs", output, StringComparison.Ordinal);

        // 取り込み先の連携元 Y：同じ患者番号に、生年月日の違う別の架空の患者
        var (admin, _) = await ReissueAndLoginAsync(target, c.Tenant, c.Admin.User.UserId, c.Admin.User.DisplayName);
        const string OtherName = "架空　別人Y";
        const string OtherPhone = "000-0000-9876";
        await OkJsonAsync(await admin.PostAsync("/api/dev/care-source/bundles", BundleOf(FixturePatient("py-1", Number, OtherName, "1990-02-03", OtherPhone))));

        // 最初の抽出の前に詳細を読んでも、Y の氏名・電話番号は出ず、読めない理由は本人の照らしの不一致
        var detail = Raw(await BodyOkAsync(admin, $"{Care}/tasks/{task}"));
        Assert.DoesNotContain(OtherName, detail, StringComparison.Ordinal);
        Assert.DoesNotContain(OtherPhone, detail, StringComparison.Ordinal);
        Assert.DoesNotContain("1990-02-03", detail, StringComparison.Ordinal);
        Assert.Equal("identity-mismatch", (string?)JsonNode.Parse(detail)!["patient"]!["unreadableReason"]);

        // 最初の抽出で「台帳の要確認」（identity_mismatch）に出て、作業は作られない
        var run = await ExtractAsync(admin);
        Assert.Equal(0, (int)run["createdCount"]!);
        var list = Raw(await BodyOkAsync(admin, $"{Care}/tasks?state=open"));
        Assert.Contains(JsonNode.Parse(list)!["enrollmentsToCheck"]!.AsArray(), r => (string?)r!["patientKey"]!["value"] == Number && (string?)r["state"] == "identity_mismatch");
        Assert.DoesNotContain(OtherName, list, StringComparison.Ordinal);
        Assert.DoesNotContain(OtherPhone, list, StringComparison.Ordinal);
        Assert.Equal([task.ToString()], await TextsAsync(target.Database, "SELECT id::text FROM care.task WHERE tenant_id = @t", ("t", c.Tenant.Id)));
    }
}
