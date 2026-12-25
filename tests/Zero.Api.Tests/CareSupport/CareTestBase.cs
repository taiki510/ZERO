using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 継続管理の通し（#273、リスクA）の受入試験の共通部分。実装より先に qa が書いた（設計メモ docs/specs/care-followup.md v0.3、ADR-0027）。
/// 診療支援層のモジュール（Zero.Modules.CareSupport）はまだないので、HTTP（/api/care）と DB の表（care.*）の形だけを使う。
/// 状態の確かめは、列名が設計メモ 5.2 で決まっている DB の表（管理用の接続。行単位のセキュリティを越える）を主にし、
/// 応答の項目名は設計メモが決めていない所だけ推測する。
///
/// 設計メモが決めていなくて推測した点（実装のときに食い違えば、設計メモか試験のどちらかを直す。ここだけを直せば済むように定数にまとめた）：
/// G1 連携元の構成のキーは CareSupport:Sources:&lt;医療機関コード&gt;:Kind（値 fixture）と :PatientIdentifierSystem（4.3 は「種類」「患者番号の識別子の system」とだけ書く）。
/// G2 e2e の口 POST /api/dev/care-source/bundles の本文は FHIR の Bundle をそのまま送る。同じ resourceType と id のリソースは差し替え、なければ足す（4.3 の「追加・差し替え」）。
/// G3 patientKey の JSON は { "system": …, "value": … }。
/// G4 一覧 GET /api/care/tasks の応答は items（taskId を持つ）、閉じた後も当たり続ける欄 stillMatchingAfterClose、台帳の要確認の欄 enrollmentsToCheck
///    （行は patientKey{system,value}・state・sinceDate）。GET /conditions は limitations（文字列の配列）を持つ。
/// G5 JSON の列挙の値は、DB の列の値（open・done・cancelled、appointment_booked、phone、reached など。5.1・5.2）と同じ文字列。
/// G6 問題の本文の type は、末尾が設計メモ 8.5 の符号と一致する（本体は urn:zero:problem:&lt;符号&gt;）。
/// G8 連携元を「読めない」状態にする口 PUT /api/dev/care-source/availability（本文 { available: false }）。設計メモ 9.2 は「連携元が読めない日」を試すとだけ書き、方法を決めていない。
///    抽出の途中で読めなくなる場合（6.1 の4）は、本文 { available: true, failAfterReads: n } で、その医療機関の連携元の口（4.2 の3つの読み）の呼び出しが
///    n 回成功した後、以降の呼び出しが失敗する（接続できないのと同じ扱い）と推測した。数は PUT のたびに 0 から数え直す。{ available: true } だけなら失敗させない。
/// G7 設定の値は { "days": n }、使わないは { "off": true }（tenant-settings.md 6節の表）。ClinicalRule の変更は管理者が行う（同 11節の未決のまま）。
/// 試験の中の「今日」は DI の TimeProvider（FakeClock。AuthTestBase）を進めて動かす。時計は 2026-12-02 18:00（日本時間）から始まる。
/// 日を進めたら職員はログインし直す（設計メモ 9.2）。同じ日の同じ職員は同じブラウザを使い回す（同じ時刻の二度目のログインの二要素コードの再利用を避ける）。
/// </summary>
public abstract class CareTestBase : AuthzTestBase
{
    protected const string Care = "/api/care";
    protected const string DevBundles = "/api/dev/care-source/bundles";
    protected const string DevSourceAvailability = "/api/dev/care-source/availability";
    protected const string PatientSystem = "https://example.invalid/fhir/sid/kakuu-patient-number";
    protected const string AppointmentSystem = "https://example.invalid/fhir/sid/kakuu-appointment";
    protected const string EncounterSystem = "https://example.invalid/fhir/sid/kakuu-encounter";
    protected const string TenantCode1 = "kakuu-01";
    protected const string TenantCode2 = "kakuu-02";
    protected const string UnconfiguredTenantCode = "kakuu-03";

    // 応答の項目名の推測（G4）。食い違えばここだけを直す。
    protected const string ItemsField = "items";
    protected const string StillMatchingField = "stillMatchingAfterClose";
    protected const string NeedsCheckField = "enrollmentsToCheck";

    private readonly Dictionary<string, Browser> _sessions = [];
    private readonly Dictionary<string, int> _settingRevisions = [];

    protected override void ConfigureHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        foreach (var code in new[] { TenantCode1, TenantCode2 })
        {
            builder.UseSetting($"CareSupport:Sources:{code}:Kind", "fixture");
            builder.UseSetting($"CareSupport:Sources:{code}:PatientIdentifierSystem", PatientSystem);
        }
        // UnconfiguredTenantCode には構成を置かない（診療支援層の API は care-source-not-configured を返す）。
    }

    protected sealed record Ctx(
        TestTenant Tenant, TestStaff Admin, TestStaff NurseA, TestStaff NurseB, TestStaff Clerk, TestStaff Dietitian, TestStaff Physician);

    /// <summary>架空の医療機関に、管理者・看護師2人・医事職員・管理栄養士・医師を用意する。</summary>
    protected async Task<Ctx> SetUpCareAsync(string code = TenantCode1, string name = "架空第一クリニック", string prefix = "a")
    {
        var tenant = await CreateTenantAsync(code, name);
        return new Ctx(
            tenant,
            await CreateStaffAsync(tenant, $"test-{prefix}-admin", "試験 管理者", Role.Admin),
            await CreateStaffAsync(tenant, $"test-{prefix}-nurse-a", "試験 看護師A", Role.Nurse),
            await CreateStaffAsync(tenant, $"test-{prefix}-nurse-b", "試験 看護師B", Role.Nurse),
            await CreateStaffAsync(tenant, $"test-{prefix}-clerk", "試験 事務", Role.Clerk),
            await CreateStaffAsync(tenant, $"test-{prefix}-dietitian", "試験 栄養士", Role.Dietitian),
            await CreateStaffAsync(tenant, $"test-{prefix}-physician", "試験 医師", Role.Physician));
    }

    /// <summary>今日（サーバーの時計の、日本時間の日付）。</summary>
    protected DateOnly Today() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Clock.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo")).DateTime);

    /// <summary>日を進める（ちょうど24時間ずつ）。</summary>
    protected void AdvanceDays(int days) => Clock.Advance(TimeSpan.FromDays(days));

    /// <summary>その職員の、今日のログイン済みのブラウザ（日が替わればログインし直す）。</summary>
    protected async Task<Browser> As(TestStaff staff)
    {
        var key = $"{staff.User.Tenant.Code}/{staff.User.UserId}/{D(Today())}";
        if (_sessions.TryGetValue(key, out var existing)) return existing;
        var browser = NewBrowser();
        var login = await browser.LoginAsync(staff.User, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        _sessions[key] = browser;
        return browser;
    }

    protected static string D(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    protected static JsonObject Key(string value, string system = PatientSystem) => new() { ["system"] = system, ["value"] = value };

    // ---- 架空の連携元（FHIR R4 の Bundle） ----

    protected static JsonObject PatientResource(string id, string number, string name = "架空　患者S02",
        string birth = "1975-06-15", bool active = true, bool deceased = false, string? system = null)
    {
        var resource = new JsonObject
        {
            ["resourceType"] = "Patient",
            ["id"] = id,
            ["identifier"] = new JsonArray(new JsonObject { ["system"] = system ?? PatientSystem, ["value"] = number }),
            ["active"] = active,
            ["name"] = new JsonArray(new JsonObject { ["text"] = name }),
            ["gender"] = "male",
            ["birthDate"] = birth,
            ["telecom"] = new JsonArray(new JsonObject { ["system"] = "phone", ["value"] = "000-0000-0002" }),
        };
        if (deceased) resource["deceasedBoolean"] = true;
        return resource;
    }

    protected static JsonObject AppointmentResource(string id, string patientId, string status, DateOnly day, string? identifier = null, string? cancelReason = null)
    {
        var resource = new JsonObject
        {
            ["resourceType"] = "Appointment",
            ["id"] = id,
            ["identifier"] = new JsonArray(new JsonObject { ["system"] = AppointmentSystem, ["value"] = identifier ?? $"APPT-{id}" }),
            ["status"] = status,
            ["start"] = $"{D(day)}T10:00:00+09:00",
            ["end"] = $"{D(day)}T10:15:00+09:00",
            ["participant"] = new JsonArray(new JsonObject { ["actor"] = new JsonObject { ["reference"] = $"Patient/{patientId}" }, ["status"] = "accepted" }),
        };
        if (cancelReason is not null) resource["cancelationReason"] = new JsonObject { ["text"] = cancelReason };
        return resource;
    }

    protected static JsonObject EncounterResource(string id, string patientId, string status, DateOnly day, string cls = "AMB", string? appointmentId = null)
    {
        var resource = new JsonObject
        {
            ["resourceType"] = "Encounter",
            ["id"] = id,
            ["identifier"] = new JsonArray(new JsonObject { ["system"] = EncounterSystem, ["value"] = $"ENC-{id}" }),
            ["status"] = status,
            ["class"] = new JsonObject { ["system"] = "http://terminology.hl7.org/CodeSystem/v3-ActCode", ["code"] = cls },
            ["subject"] = new JsonObject { ["reference"] = $"Patient/{patientId}" },
            ["period"] = new JsonObject { ["start"] = $"{D(day)}T09:30:00+09:00" },
        };
        if (appointmentId is not null) resource["appointment"] = new JsonArray(new JsonObject { ["reference"] = $"Appointment/{appointmentId}" });
        return resource;
    }

    protected static JsonObject BundleOf(params JsonObject[] resources) => new()
    {
        ["resourceType"] = "Bundle",
        ["type"] = "collection",
        ["entry"] = new JsonArray(resources.Select(r => (JsonNode?)new JsonObject { ["resource"] = r }).ToArray()),
    };

    /// <summary>連携元（架空）にリソースを入れる・差し替える。看護師（care.enrollment.manage）で呼ぶ。</summary>
    protected async Task PutSourceAsync(Ctx c, params JsonObject[] resources)
    {
        var response = await (await As(c.NurseA)).PostAsync(DevBundles, BundleOf(resources));
        Assert.True(response.IsSuccessStatusCode, $"連携元（架空）への投入が {(int)response.StatusCode}");
    }

    // ---- 設定 ----

    protected async Task SetDaysAsync(Ctx c, string key, int? days)
    {
        var browser = await As(c.Admin);
        _settingRevisions.TryGetValue($"{c.Tenant.Code}/{key}", out var revision);
        var response = await browser.SendAsync(HttpMethod.Put, $"/api/settings/{key}", new JsonObject
        {
            ["value"] = days is null ? new JsonObject { ["off"] = true } : new JsonObject { ["days"] = days },
            ["useDefault"] = false,
            ["expectedRevision"] = revision,
            ["reason"] = "試験の設定",
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        _settingRevisions[$"{c.Tenant.Code}/{key}"] = revision + 1;
    }

    protected Task UseC2Async(Ctx c, int days = 42) => SetDaysAsync(c, "care.extraction.since_last_visit_days", days);

    // ---- 操作 ----

    /// <summary>
    /// 確かめてから台帳に登録する（care-enrollment.md 6.1・6.2。#557）。送る値は確かめの応答に出たもので、生年月日だけを <paramref name="birth"/> にする。
    /// 確かめが使えない（読めない・権限がない・見つからない）ときは、ない lookupId で登録を送り、登録の口の答えを返す。
    /// </summary>
    protected async Task<HttpResponseMessage> EnrollAsync(Ctx c, string number, string birth = "1975-06-15", Guid? primaryStaff = null, TestStaff? by = null)
    {
        var browser = await As(by ?? c.NurseA);
        return await EnrollmentSteps.SendEnrollAsync(browser, await EnrollBodyAsync(browser, number, birth, primaryStaff));
    }

    /// <summary>確かめをして、登録の本文を作る（送らない）。</summary>
    protected static async Task<JsonObject> EnrollBodyAsync(Browser browser, string number, string birth = "1975-06-15", Guid? primaryStaff = null)
    {
        var response = await browser.PostAsync(EnrollmentSteps.LookupPath, new JsonObject { ["patientKey"] = Key(number) });
        var lookup = response.StatusCode == HttpStatusCode.OK ? JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))! : null;
        var body = lookup?["patient"] is null ? new JsonObject
        {
            ["patientKey"] = Key(number), ["confirmedName"] = null, ["confirmedKana"] = null, ["confirmedGender"] = null, ["similarAcknowledged"] = true, ["program"] = "diabetes",
            ["primaryStaffId"] = primaryStaff?.ToString(),
        } : EnrollmentSteps.BodyOf(lookup, primaryStaff: primaryStaff);
        body["lookupId"] ??= Guid.NewGuid().ToString();
        body["confirmedBirthDate"] = birth;
        return body;
    }

    protected async Task EnrollOkAsync(Ctx c, string number, string birth = "1975-06-15", Guid? primaryStaff = null)
    {
        var response = await EnrollAsync(c, number, birth, primaryStaff);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    protected async Task<HttpResponseMessage> ExtractAsync(Ctx c, TestStaff? by = null) =>
        await (await As(by ?? c.NurseA)).PostAsync($"{Care}/extraction-runs");

    protected async Task ExtractOkAsync(Ctx c)
    {
        var response = await ExtractAsync(c);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    protected async Task<HttpResponseMessage> AssignAsync(Ctx c, Guid taskId, string number, TestStaff to, TestStaff by, int? expectedVersion = null, string? memo = null) =>
        await (await As(by)).PostAsync($"{Care}/tasks/{taskId}/assignment", new JsonObject
        {
            ["patientKey"] = Key(number),
            ["expectedVersion"] = expectedVersion ?? await TaskVersionAsync(c, taskId),
            ["toStaffId"] = to.StaffId.ToString(),
            ["memo"] = memo,
        });

    protected async Task<HttpResponseMessage> ContactAsync(Ctx c, Guid taskId, string number, TestStaff by, string result = "not_reached",
        Guid? clientRequestId = null, string? note = "折り返しを依頼", DateTimeOffset? attemptedAt = null) =>
        await (await As(by)).PostAsync($"{Care}/tasks/{taskId}/contacts", new JsonObject
        {
            ["patientKey"] = Key(number),
            ["clientRequestId"] = (clientRequestId ?? Guid.NewGuid()).ToString(),
            ["attemptedAt"] = (attemptedAt ?? Clock.GetUtcNow().AddMinutes(-5)).ToString("o", CultureInfo.InvariantCulture),
            ["method"] = "phone",
            ["result"] = result,
            ["note"] = note,
        });

    protected async Task<HttpResponseMessage> CloseAsync(Ctx c, Guid taskId, string number, TestStaff by, string outcome = "other",
        string? appointmentRef = null, int? expectedVersion = null, string? note = "確かめて閉じた") =>
        await (await As(by)).PostAsync($"{Care}/tasks/{taskId}/close", new JsonObject
        {
            ["patientKey"] = Key(number),
            ["expectedVersion"] = expectedVersion ?? await TaskVersionAsync(c, taskId),
            ["outcome"] = outcome,
            ["appointmentRef"] = appointmentRef,
            ["note"] = note,
        });

    protected async Task<HttpResponseMessage> CancelTaskAsync(Ctx c, Guid taskId, string number, TestStaff by, string reason = "created_in_error", int? expectedVersion = null) =>
        await (await As(by)).PostAsync($"{Care}/tasks/{taskId}/cancel", new JsonObject
        {
            ["patientKey"] = Key(number),
            ["expectedVersion"] = expectedVersion ?? await TaskVersionAsync(c, taskId),
            ["reason"] = reason,
            ["note"] = "試験",
        });

    protected async Task<JsonNode> ListTasksAsync(Ctx c, TestStaff by, string query = "state=open")
    {
        var response = await (await As(by)).GetAsync($"{Care}/tasks?{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    protected static bool ListHasTask(JsonNode list, Guid taskId) =>
        list[ItemsField]!.AsArray().Any(r => string.Equals((string?)r!["taskId"], taskId.ToString(), StringComparison.OrdinalIgnoreCase));

    private static readonly System.Text.Json.JsonSerializerOptions RawTextOptions = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// 応答の JSON を、日本語を \uXXXX に書き換えずに文字列にする（既定の ToJsonString() は書き換えるので、日本語の文を Contains で探すと必ず見つからず、
    /// DoesNotContain は必ず通ってしまう。RecordsTestBase の注記と同じ落とし穴）。
    /// </summary>
    protected static string RawText(JsonNode node) => node.ToJsonString(RawTextOptions);

    protected static async Task<string> ProblemCodeAsync(HttpResponseMessage response) => (string?)(await JsonOf(response))?["type"] ?? "";

    // ---- DB（管理用の接続。行単位のセキュリティを越える） ----

    protected async Task<object?> Db(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        var result = await command.ExecuteScalarAsync(Ct);
        return result is DBNull ? null : result;
    }

    protected async Task<long> Count(string sql, params (string Name, object? Value)[] parameters) =>
        Convert.ToInt64(await Db(sql, parameters) ?? 0L, CultureInfo.InvariantCulture);

    protected async Task<long> OpenTaskCountAsync(Ctx c, string number) =>
        await Count("SELECT count(*) FROM care.task WHERE tenant_id=@t AND patient_key_value=@v AND status='open'", ("t", c.Tenant.Id), ("v", number));

    protected async Task<long> TaskCountAsync(Ctx c, string number) =>
        await Count("SELECT count(*) FROM care.task WHERE tenant_id=@t AND patient_key_value=@v", ("t", c.Tenant.Id), ("v", number));

    protected async Task<Guid> OpenTaskIdAsync(Ctx c, string number)
    {
        var id = await Db("SELECT id FROM care.task WHERE tenant_id=@t AND patient_key_value=@v AND status='open'", ("t", c.Tenant.Id), ("v", number));
        Assert.NotNull(id);
        return (Guid)id!;
    }

    protected async Task<int> TaskVersionAsync(Ctx c, Guid taskId) =>
        Convert.ToInt32(await Db("SELECT version FROM care.task WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", taskId)), CultureInfo.InvariantCulture);

    protected async Task<string> TaskStatusAsync(Ctx c, Guid taskId) =>
        (string)(await Db("SELECT status FROM care.task WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", taskId)))!;

    /// <summary>この医療機関の継続管理の表の行数の合計（拒まれた書き込みが何も増やさないことの確かめ）。</summary>
    protected async Task<long> TablesRowCountAsync(Ctx c) =>
        await Count("""
            SELECT (SELECT count(*) FROM care.task WHERE tenant_id=@t)
                 + (SELECT count(*) FROM care.task_trigger WHERE tenant_id=@t)
                 + (SELECT count(*) FROM care.task_assignment WHERE tenant_id=@t)
                 + (SELECT count(*) FROM care.contact_attempt WHERE tenant_id=@t)
                 + (SELECT count(*) FROM care.enrollment WHERE tenant_id=@t)
            """, ("t", c.Tenant.Id));

    /// <summary>
    /// CASE-02 の準備：D0 に P2（番号 P-0002）と、同じ読みの別の患者 P2'（P-0003）、P2 の D0 の受診、D0+28 の予約（booked）を連携元に入れ、
    /// C2=42日（ほかは使わない）にして、P2 を台帳に登録する。D0 は今日。
    /// </summary>
    protected async Task SetUpCase02Async(Ctx c, Guid? primaryStaff = null)
    {
        var d0 = Today();
        await PutSourceAsync(c,
            PatientResource("pt-2", "P-0002"),
            PatientResource("pt-3", "P-0003"),
            EncounterResource("enc-2-0", "pt-2", "finished", d0),
            AppointmentResource("ap-2-28", "pt-2", "booked", d0.AddDays(28)));
        await UseC2Async(c);
        await EnrollOkAsync(c, "P-0002", primaryStaff: primaryStaff);
    }

    /// <summary>CASE-02 を D+42 まで進めて抽出し、P2 の開いた作業の ID を返す（D+21 に予約を取り消す）。</summary>
    protected async Task<Guid> OpenCase02TaskAsync(Ctx c, Guid? primaryStaff = null)
    {
        await SetUpCase02Async(c, primaryStaff);
        var d0 = Today();
        AdvanceDays(21);
        await PutSourceAsync(c, AppointmentResource("ap-2-28", "pt-2", "cancelled", d0.AddDays(28), cancelReason: "患者の都合"));
        AdvanceDays(21);
        await ExtractOkAsync(c);
        return await OpenTaskIdAsync(c, "P-0002");
    }
}
