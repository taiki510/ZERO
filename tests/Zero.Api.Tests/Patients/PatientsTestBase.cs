using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Patients;

/// <summary>
/// 患者の API（docs/specs/patients.md 5節）の受入試験の共通部分（#87）。患者のモジュールの型は参照せず、HTTP の形だけを使う。
/// 患者のモジュールのテーブル（patients.*）は、管理用の接続（行単位のセキュリティを越える）で数える。
/// </summary>
public abstract class PatientsTestBase : AuthzTestBase
{
    protected const string Api = "/api/patients";

    protected readonly record struct Registered(string Id, string Number);

    /// <summary>架空の医療機関と、医事職員（事務一）でログインしたブラウザを用意する。</summary>
    protected async Task<(TestTenant Tenant, Browser Clerk)> SetUpAsync()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var clerk = await LoginAsync(tenant, "test-user-01", "架空 事務一", Role.Clerk);
        return (tenant, clerk);
    }

    protected async Task<Browser> LoginAsync(TestTenant tenant, string userId, string displayName, params Role[] roles)
    {
        var staff = await CreateStaffAsync(tenant, userId, displayName, roles);
        var browser = NewBrowser();
        var response = await browser.LoginAsync(staff.User, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return browser;
    }

    /// <summary>i 番目の架空の患者。カナはみな同じ（生年月日と電話番号で見分ける）。i=1 は 1980-04-02。</summary>
    protected static JsonObject Person(int i) => new()
    {
        ["name"] = "架空　太郎",
        ["nameKana"] = "カクウ　タロウ",
        ["birthDate"] = new DateOnly(1980, 4, 1).AddDays(i).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        ["sex"] = "male",
        ["postalCode"] = "1000001",
        ["address"] = "架空県架空市1-2-3",
        ["phone"] = $"000-0000-{i:D4}",
        ["duplicateDecision"] = null,
    };

    /// <summary>Person(i) と同じ人（同じカナ・生年月日）を、別の入力として送るための新しい本文。</summary>
    protected static JsonObject SamePerson(int i) => Person(i);

    protected static JsonObject Decision(params string[] candidatePatientIds) => new()
    {
        ["kind"] = "register_as_distinct",
        ["candidatePatientIds"] = new JsonArray(candidatePatientIds.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
    };

    protected static Task<HttpResponseMessage> RegisterAsync(Browser browser, JsonObject body, Guid? requestId = null)
    {
        body["requestId"] = (requestId ?? Guid.NewGuid()).ToString();
        return browser.PostAsync(Api, body);
    }

    protected static async Task<Registered> RegisterOkAsync(Browser browser, JsonObject body, JsonObject? decision = null, Guid? requestId = null)
    {
        if (decision is not null) body["duplicateDecision"] = decision;
        var response = await RegisterAsync(browser, body, requestId);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = (await JsonOf(response))!;
        return new Registered((string)json["patientId"]!, (string)json["patientNumber"]!);
    }

    /// <summary>患者を開く（200 を確かめる）。応答は詳細の本文。</summary>
    protected static async Task<JsonNode> OpenAsync(Browser browser, string patientId, string? include = null)
    {
        var response = await browser.GetAsync($"{Api}/{patientId}" + (include is null ? "" : $"?include={include}"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    /// <summary>
    /// 訂正を送る。変えない項目は、開いたときの値（opened）のまま送る（5.5節）。引数で渡した項目だけ差し替える。
    /// expectedVersionId を渡さなければ opened の今の版を使う。
    /// </summary>
    protected static Task<HttpResponseMessage> CorrectAsync(
        Browser browser, string patientId, JsonNode opened, string? expectedVersionId = null,
        string? name = null, string? nameKana = null, string? birthDate = null, string? sex = null, string? postalCode = null,
        string? address = null, string? phone = null, string? reason = null) =>
        browser.PostAsync($"{Api}/{patientId}/demographics-versions",
            CorrectionBody(opened, expectedVersionId, name, nameKana, birthDate, sex, postalCode, address, phone, reason));

    protected static JsonObject CorrectionBody(
        JsonNode opened, string? expectedVersionId = null,
        string? name = null, string? nameKana = null, string? birthDate = null, string? sex = null, string? postalCode = null,
        string? address = null, string? phone = null, string? reason = null) => new()
    {
        ["expectedVersionId"] = expectedVersionId ?? (string)opened["demographicsVersion"]!["versionId"]!,
        ["name"] = name ?? (string)opened["name"]!,
        ["nameKana"] = nameKana ?? (string)opened["nameKana"]!,
        ["birthDate"] = birthDate ?? (string)opened["birthDate"]!,
        ["sex"] = sex ?? (string)opened["sex"]!,
        ["postalCode"] = postalCode ?? (string?)opened["postalCode"],
        ["address"] = address ?? (string?)opened["address"],
        ["phone"] = phone ?? (string?)opened["phone"],
        ["reason"] = reason,
    };

    protected static Task<HttpResponseMessage> SearchAsync(Browser browser, JsonObject condition) => browser.PostAsync($"{Api}/search", condition);

    protected static async Task<JsonNode> SearchOkAsync(Browser browser, JsonObject condition)
    {
        var response = await SearchAsync(browser, condition);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    protected static Task<HttpResponseMessage> LinkAsync(Browser browser, string patientId, string otherPatientId, string? reason) =>
        browser.PostAsync($"{Api}/{patientId}/identity-links", new JsonObject { ["otherPatientId"] = otherPatientId, ["reason"] = reason });

    protected static async Task<int> ReviewCountAsync(Browser browser)
    {
        var response = await browser.GetAsync($"{Api}/correction-reviews/count");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (int)(await JsonOf(response))!["count"]!;
    }

    // ---- DB の読み出し（管理用の接続。行単位のセキュリティを越える） ----

    private async Task<long> ScalarAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    protected Task<long> CountRowsAsync(string table, TestTenant tenant) =>
        ScalarAsync($"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", tenant.Id));

    protected Task<long> CountDistinctAsync(string table, string column, TestTenant tenant) =>
        ScalarAsync($"SELECT count(DISTINCT {column}) FROM {table} WHERE tenant_id = @t", ("t", tenant.Id));

    /// <summary>監査ログ（audit 連鎖）の、操作の種類ごとの件数。patientId を渡すと、その患者の分だけ。</summary>
    /// <summary>監査ログ（audit 連鎖）の、操作の種類と成否ごとの件数。</summary>
    protected Task<long> CountAuditAsync(TestTenant tenant, string action, string? patientId, string outcome) =>
        patientId is null
            ? ScalarAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = @a AND outcome = @o", ("t", tenant.Id), ("a", action), ("o", outcome))
            : ScalarAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = @a AND outcome = @o AND patient_id = @p", ("t", tenant.Id), ("a", action), ("o", outcome), ("p", Guid.Parse(patientId)));

    protected Task<long> CountAuditAsync(TestTenant tenant, string action, string? patientId) =>
        patientId is null
            ? ScalarAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = @a", ("t", tenant.Id), ("a", action))
            : ScalarAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = @a AND patient_id = @p", ("t", tenant.Id), ("a", action), ("p", Guid.Parse(patientId)));

    /// <summary>
    /// その医療機関の監査の行のどれかの列の値に、text が部分一致で現れるか。
    /// ID（uuid）・時刻（timestamp）・ハッシュ（bytea）の列は、ふつうは探さない。これらの列は型の上で文字を持てない（任意の文字列は入らない）一方、
    /// 16進の数字や秒の小数部が偶然に並ぶので、短い数字（保険の番号やレセコンの患者番号など）を探すと、漏れていなくても見つかってしまう（#628）。
    /// ただし text が UUID として読めるとき（レセコン側の識別子 dataRef など）は、uuid の列も探す。uuid の列に入りうるのは UUID の形の値だけで、
    /// 36文字の一致は偶然では起きないため。大文字小文字は区別しない（uuid の列は小文字で表される）。
    /// それ以外の列（text・jsonb・数値など。今後増える列を含む）は、すべて探す。列の名前（JSON のキー）は探さない。
    /// jsonb などの中に書かれた時刻の秒の小数部は、取り除いてから探す（<c>8.31</c> が時刻に当たらないように。#1225）。text に <c>:</c> があれば取り除かない。
    /// </summary>
    protected async Task<bool> AuditRowsContainAsync(TestTenant tenant, string text) =>
        await ScalarAsync(AuditRowsContainSql, ("t", tenant.Id), ("s", text), ("u", Guid.TryParse(text, out _))) > 0;

    private const string AuditRowsContainSql = """
        SELECT count(*)
        FROM audit.audit_entry e
        CROSS JOIN LATERAL jsonb_each_text(to_jsonb(e)) AS c(name, value)
        WHERE e.tenant_id = @t
          AND (regexp_replace(
                  CASE WHEN strpos(@s, ':') > 0 THEN c.value ELSE regexp_replace(c.value, '(\d\d:\d\d:\d\d)\.\d+', '\1', 'g') END,
                  '[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}', ' ', 'g') LIKE '%' || @s || '%' OR (@u AND lower(c.value) LIKE '%' || lower(@s) || '%'))
          AND c.name NOT IN (
            SELECT a.attname FROM pg_attribute a
            WHERE a.attrelid = 'audit.audit_entry'::regclass AND a.attnum > 0 AND NOT a.attisdropped
              AND (a.atttypid IN ('timestamptz'::regtype, 'timestamp'::regtype, 'bytea'::regtype)
                OR (a.atttypid = 'uuid'::regtype AND NOT @u)))
        """;

    protected void AssertLogsDoNotContain(params string[] fragments)
    {
        foreach (var line in Logs.Lines)
            foreach (var fragment in fragments)
                Assert.False(IdentifierNoise.ContainsOutsideIds(line, fragment), $"ログに {fragment} が出ている：{line}"); // GUID の中の偶然の一致は除く（#673）
    }

    /// <summary>応答の本文に患者の情報が現れないこと。identityRowAllowed が true なら、氏名・カナ（識別情報の行）は許し、住所・電話番号・理由だけを禁じる（検索・候補・一覧。設計メモ 5節の表）。</summary>
    protected static void AssertNoPatientData(string text, bool identityRowAllowed = false)
    {
        string[] forbidden = identityRowAllowed
            ? ["架空県", "000-0000-", "0000000000", "秘匿理由"]
            : ["太郎", "カクウ", "架空県", "000-0000-", "0000000000", "秘匿理由"];
        foreach (var fragment in forbidden)
            IdentifierNoise.AssertDoesNotContainOutsideIds(fragment, text); // GUID の中の偶然の一致は除く（#673）
    }

    /// <summary>患者の今の版（version が最大の行）の ID。管理用の接続で読む（医療機関の分離だけが 404 の理由になる試験で、別の医療機関の「実在する版」を指すため）。</summary>
    protected async Task<string> CurrentVersionIdAsync(TestTenant tenant, string patientId)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT id FROM patients.demographics_version WHERE tenant_id = @t AND patient_id = @p ORDER BY version DESC LIMIT 1", connection);
        command.Parameters.AddWithValue("t", tenant.Id);
        command.Parameters.AddWithValue("p", Guid.Parse(patientId));
        return ((Guid)(await command.ExecuteScalarAsync(Ct))!).ToString();
    }

    /// <summary>患者に関わる印（新しい世代）の ID。管理用の接続で読む。</summary>
    protected async Task<string> LinkIdOfAsync(TestTenant tenant, string patientId)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT id FROM patients.identity_link WHERE tenant_id = @t AND (patient_low = @p OR patient_high = @p) ORDER BY generation DESC LIMIT 1", connection);
        command.Parameters.AddWithValue("t", tenant.Id);
        command.Parameters.AddWithValue("p", Guid.Parse(patientId));
        return ((Guid)(await command.ExecuteScalarAsync(Ct))!).ToString();
    }

    /// <summary>「閲覧の理由を選ばせる」設定（audit.access_reason_required）を入れる。管理者でログインして保存する（AuditSettingTests と同じ方法）。</summary>
    protected async Task EnableAccessReasonRequiredAsync(TestTenant tenant)
    {
        var admin = await LoginAsync(tenant, "test-admin-90", "架空 管理九十", Role.Admin);
        using var response = await PutSettingAsync(admin, Audit.AuditApi.AccessReasonRequiredSetting, true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>監査の連鎖の錠を別の接続で握る。握っている間は監査に書けず 503 になる（Audit/AuditOperationTests と同じ方法）。</summary>
    protected async Task<AuditLockHolder> HoldAuditLockAsync(TestTenant tenant)
    {
        var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@k1, @k2)", connection, transaction);
        command.Parameters.AddWithValue("k1", Audit.ReferenceChain.LockKey1("audit"));
        command.Parameters.AddWithValue("k2", Audit.ReferenceChain.LockKey2(tenant.Id));
        await command.ExecuteNonQueryAsync(Ct);
        return new AuditLockHolder(connection, transaction);
    }

    protected sealed class AuditLockHolder(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await transaction.RollbackAsync();
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    // ---- 口ごとの表（権限・未認証・偽造リクエスト対策の試験が共有する。設計メモ 5節の10の口） ----

    /// <summary>口に渡す対象。A・B・C は医事職員が登録した患者、VersionId は A の今の版（識別情報の訂正で確かめ待ち）、LinkId は A と B の印。</summary>
    protected sealed record EndpointContext(string A, string B, string C, string VersionId, string LinkId, JsonNode OpenedA);

    protected sealed record Endpoint(
        string Name, HttpMethod Method, Func<EndpointContext, string, string> Url, Func<EndpointContext, JsonObject?> Body, bool IsWrite);

    protected static Endpoint EndpointOf(string name) => name switch
    {
        "register" => new(name, HttpMethod.Post, (_, _) => Api, _ => WithRequestId(Person(50)), true),
        "search" => new(name, HttpMethod.Post, (_, _) => $"{Api}/search", _ => new JsonObject { ["nameKanaPrefix"] = "カクウ" }, true),
        "detail" => new(name, HttpMethod.Get, (_, pid) => $"{Api}/{pid}", _ => null, false),
        "correct" => new(name, HttpMethod.Post, (_, pid) => $"{Api}/{pid}/demographics-versions",
            c => CorrectionBody(c.OpenedA, address: "架空県架空市8-8-8"), true),
        "acknowledge" => new(name, HttpMethod.Post, (c, pid) => $"{Api}/{pid}/demographics-versions/{c.VersionId}/review-acknowledgement", _ => new JsonObject(), true),
        "reviews" => new(name, HttpMethod.Get, (_, _) => $"{Api}/correction-reviews", _ => null, false),
        "reviews-count" => new(name, HttpMethod.Get, (_, _) => $"{Api}/correction-reviews/count", _ => null, false),
        "link" => new(name, HttpMethod.Post, (_, pid) => $"{Api}/{pid}/identity-links",
            c => new JsonObject { ["otherPatientId"] = c.C, ["reason"] = "試験用の別の印" }, true),
        "unlink" => new(name, HttpMethod.Post, (c, pid) => $"{Api}/{pid}/identity-links/{c.LinkId}/removal",
            _ => new JsonObject { ["reason"] = "試験用の取り外し" }, true),
        "links-list" => new(name, HttpMethod.Get, (_, _) => $"{Api}/identity-links?offset=0&limit=100", _ => null, false),
        _ => throw new ArgumentException(name),
    };

    private static JsonObject WithRequestId(JsonObject body)
    {
        body["requestId"] = Guid.NewGuid().ToString();
        return body;
    }

    /// <summary>口を呼ぶ。pid は、パスに入れる患者（存在しない患者で呼ぶときに差し替える）。</summary>
    protected static Task<HttpResponseMessage> CallAsync(Browser browser, Endpoint endpoint, EndpointContext context, string? pid = null, bool withAntiforgery = true) =>
        browser.SendAsync(endpoint.Method, endpoint.Url(context, pid ?? context.A), endpoint.Body(context), withAntiforgery);

    /// <summary>A・B・C を登録し、A に識別情報の訂正（確かめ待ち）、A と B に印を付けた状態を作る。</summary>
    protected async Task<EndpointContext> PrepareEndpointContextAsync(TestTenant tenant, Browser clerk)
    {
        var a = await RegisterOkAsync(clerk, Person(1));
        var b = await RegisterOkAsync(clerk, Person(2));
        var c = await RegisterOkAsync(clerk, Person(3));
        var opened = await OpenAsync(clerk, a.Id);
        Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(clerk, a.Id, opened, nameKana: "カクウ　ジロウ", reason: "試験用の訂正")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await LinkAsync(clerk, a.Id, b.Id, "試験用の印")).StatusCode);
        var reopened = await OpenAsync(clerk, a.Id);
        return new EndpointContext(a.Id, b.Id, c.Id, (string)reopened["demographicsVersion"]!["versionId"]!, await LinkIdOfAsync(tenant, a.Id), reopened);
    }

    /// <summary>書き込みの結果の行数・閲覧と検索の監査の件数（拒まれた要求で増えていないことの確かめ用）。</summary>
    protected async Task<long[]> WriteCountsAsync(TestTenant tenant) =>
    [
        await CountRowsAsync("patients.patient", tenant),
        await CountRowsAsync("patients.demographics_version", tenant),
        await CountRowsAsync("patients.correction_review_acknowledgement", tenant),
        await CountRowsAsync("patients.identity_link", tenant),
        await CountRowsAsync("patients.identity_link_removal", tenant),
        await CountRowsAsync("patients.registration_dismissed_candidate", tenant),
        await CountAuditAsync(tenant, "patient.viewed", null),
        await CountAuditAsync(tenant, "patient.viewed_without_appointment", null),
        await CountAuditAsync(tenant, "patient.searched", null),
    ];
}
