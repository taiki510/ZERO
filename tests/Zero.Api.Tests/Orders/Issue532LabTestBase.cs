using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 検査の指示と架空の検査マスタ（#532、リスクA）の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた。
/// 設計は docs/specs/lab-orders-and-nutrition-requests.md（3.2 の当たる受付の規則、5節の表、6節の手順、7節の API、9節、11.1 の LO-1〜LO-10）と ADR-0042。
/// Orders の型は参照せず、HTTP の形と DB の表（設計メモ 5節の名前）だけを使う（実装前でも全体がコンパイルできるように）。
///
/// 架空の検査マスタは所有者の接続で orders.master_release・lab_test・master_current に入れる（出典「ZERO試験マスタ」。種まきの「ZERO架空マスタ」とぶつからない）。
/// 診療日は受付の作成のときに DB の now() で決まるので、過去・未来の受付は、作ったあとに管理用の接続で reception.encounter.service_date をずらして作る
/// （ずらすのは指示を作る前。指示は作成のときの診療日を写す。5.4）。
///
/// 設計メモが決めていなくて推測した点（食い違えば、試験か設計メモのどちらかを直す。合わせ込みはここだけで済むようにした）：
/// G1 409・400・403 の type は「urn:zero:problem:&lt;符号&gt;」（処方と同じ）。
/// G2 受付1件の応答（GET /api/encounters/{id}）と受付一覧の行の labDueCount は整数。
/// G3 時系列は GET /api/record-history/{patientId} の otherItems（処方と同じ口）に出る。項目の形は決まっていないので、labOrderId・versionId の文字が本文に出ているかで見る。
/// G4 7.3 の一覧の finalized・cancelled・myDrafts・otherDrafts・due は配列。7.4 の応答は items（指示の配列）の中の items に検査（name・specimen）。
/// G5 GET /api/lab-sets の応答は配列か、sets の包み。各セットは name・items（code・name・availability）を持つ。管理者の POST・PUT の本文は name・displayOrder・active・items（符号の文字列の配列）。
/// G6 セットの作成の 201 の本文は setId。
/// </summary>
public abstract class Issue532LabTestBase : OrdersTestBase
{
    protected const string Lab = "/api/lab-orders";
    protected const string LabSource = "ZERO試験マスタ";
    protected const string Hba1c = "ZL9001";
    protected const string Fpg = "ZL9002";
    protected const string Urine = "ZL9003";
    protected const string Retired = "ZL9004"; // available = false で入れる

    protected sealed record LabMaster(Guid Release);

    protected sealed record LabCtx(Setup S, LabMaster M, string P1, string E1, string P2, string E2);

    protected async Task<LabMaster> SeedLabMasterAsync(TestTenant tenant, string version = "2026.12.1", params string[] unavailable)
    {
        var release = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(Root.Database.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        async Task Exec(string sql, params (string Name, object? Value)[] parameters)
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(Ct);
        }

        await Exec("SELECT set_config('zero.tenant_id', @t, true)", ("t", tenant.Id.ToString()));
        await Exec("""
            INSERT INTO orders.master_release (id, tenant_id, kind, source, version, published_on, content_sha256)
            VALUES (@id, @t, 'lab', @s, @v, DATE '2026-12-01', @sha)
            """, ("id", release), ("t", tenant.Id), ("s", LabSource), ("v", version), ("sha", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(release.ToByteArray()))));
        var tests = new[]
        {
            (Hba1c, "HbA1c", "エイチビーエーワンシー", "blood"),
            (Fpg, "空腹時血糖", "クウフクジケットウ", "blood"),
            (Urine, "尿一般", "ニョウイッパン", "urine"),
            (Retired, "使わない検査", "ツカワナイケンサ", "other"),
        };
        foreach (var (code, name, kana, specimen) in tests)
        {
            await Exec("""
                INSERT INTO orders.lab_test (tenant_id, release_id, release_kind, code, name, name_kana, specimen, available)
                VALUES (@t, @r, 'lab', @c, @n, @k, @sp, @av)
                """, ("t", tenant.Id), ("r", release), ("c", code), ("n", name), ("k", kana), ("sp", specimen), ("av", !unavailable.Contains(code) && code != Retired));
        }

        await Exec("""
            INSERT INTO orders.master_current (tenant_id, kind, release_id) VALUES (@t, 'lab', @r)
            ON CONFLICT (tenant_id, kind) DO UPDATE SET release_id = EXCLUDED.release_id
            """, ("t", tenant.Id), ("r", release));
        await tx.CommitAsync(Ct);
        return new LabMaster(release);
    }

    // ---------- 本文の部品と呼び出し（7.2〜7.4） ----------

    protected static JsonObject LabItem(LabMaster m, int itemNo, string code, Guid? release = null) => new()
    {
        ["itemNo"] = itemNo,
        ["testReleaseId"] = (release ?? m.Release).ToString(),
        ["testCode"] = code,
    };

    /// <summary>timing: same_day / next_visit / date。destination: outside / inside。null は省く（まだ選んでいない）。</summary>
    protected static JsonObject LabSaveBody(string patientId, string encounterId, int expectedRevision, string? timing, string? destination, string? scheduledOn, params JsonObject[] items)
    {
        var body = new JsonObject
        {
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["expectedRevision"] = expectedRevision,
            ["items"] = new JsonArray(items.Select(i => (JsonNode?)i).ToArray()),
        };
        if (timing is not null) body["timing"] = timing;
        if (destination is not null) body["destination"] = destination;
        if (scheduledOn is not null) body["scheduledOn"] = scheduledOn;
        return body;
    }

    protected static Task<HttpResponseMessage> CreateLabAsync(Browser browser, string encounterId, string patientId, Guid? requestId = null) =>
        browser.PostAsync($"{Enc}/{encounterId}/lab-orders", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
        });

    protected static async Task<(string LabOrderId, int Revision)> CreateLabOkAsync(Browser browser, string encounterId, string patientId)
    {
        var response = await CreateLabAsync(browser, encounterId, patientId);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = (await JsonOf(response))!;
        return ((string)json["labOrderId"]!, (int)json["revision"]!);
    }

    protected static Task<HttpResponseMessage> SaveLabAsync(Browser browser, string labOrderId, JsonObject body) =>
        browser.SendAsync(HttpMethod.Put, $"{Lab}/{labOrderId}/draft", body);

    protected static async Task<int> SaveLabOkAsync(Browser browser, string labOrderId, JsonObject body)
    {
        var response = await SaveLabAsync(browser, labOrderId, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (int)(await JsonOf(response))!["revision"]!;
    }

    protected static Task<HttpResponseMessage> FinalizeLabAsync(Browser browser, string labOrderId, string patientId, string encounterId, int expectedRevision, Guid? requestId = null) =>
        browser.PostAsync($"{Lab}/{labOrderId}/finalize", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["expectedRevision"] = expectedRevision,
        });

    protected static async Task<string> FinalizeLabOkAsync(Browser browser, string labOrderId, string patientId, string encounterId, int expectedRevision)
    {
        var response = await FinalizeLabAsync(browser, labOrderId, patientId, encounterId, expectedRevision);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (string)(await JsonOf(response))!["versionId"]!;
    }

    protected static Task<HttpResponseMessage> DiscardLabAsync(Browser browser, string labOrderId, string patientId, string encounterId, int expectedRevision) =>
        browser.PostAsync($"{Lab}/{labOrderId}/discard", new JsonObject
        {
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["expectedRevision"] = expectedRevision,
        });

    protected static Task<HttpResponseMessage> CancelLabAsync(Browser browser, string labOrderId, string patientId, string encounterId, string expectedVersionId,
        Guid? requestId = null, string cause = "mixup", string reason = "別の患者の指示だった")
        => browser.PostAsync($"{Lab}/{labOrderId}/cancel", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["expectedVersionId"] = expectedVersionId,
            ["cause"] = cause,
            ["reason"] = reason,
        });

    protected static Task<HttpResponseMessage> ListLabAsync(Browser browser, string encounterId) => browser.GetAsync($"{Enc}/{encounterId}/lab-orders");

    protected static async Task<JsonNode> ListLabOkAsync(Browser browser, string encounterId)
    {
        var response = await ListLabAsync(browser, encounterId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    protected static Task<HttpResponseMessage> DueAsync(Browser browser, string encounterId) => browser.GetAsync($"{Enc}/{encounterId}/lab-orders/due");

    /// <summary>7.4 の応答の、当たる検査の名前（指示をまたいで並べる）。</summary>
    protected static async Task<string[]> DueTestNamesAsync(Browser browser, string encounterId)
    {
        var response = await DueAsync(browser, encounterId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = (await JsonOf(response))!;
        var orders = json["items"] as JsonArray ?? [];
        return orders.SelectMany(o => (o!["items"] as JsonArray ?? []).Select(i => (string)i!["name"]!)).Order(StringComparer.Ordinal).ToArray();
    }

    protected static async Task<int> LabDueCountAsync(Browser browser, string encounterId) =>
        (int)(await GetEncounterAsync(browser, encounterId))["labDueCount"]!;

    // ---------- 準備 ----------

    protected async Task<LabCtx> TwoLabPatientsAsync()
    {
        var s = await SetUpReceptionAsync();
        var m = await SeedLabMasterAsync(s.Tenant);
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s));
        return new LabCtx(s, m, p1.Id, e1, p2.Id, e2);
    }

    protected async Task<(Browser Browser, TestStaff Staff)> StaffOfAsync(TestTenant tenant, Role role, int n = 30) =>
        await LoginStaffAsync(tenant, $"test-user-{n}", $"試験 職員{n}", role);

    /// <summary>受付の診療日を日数だけずらす（作ったあと、指示を作る前に使う）。</summary>
    protected async Task ShiftServiceDateAsync(string encounterId, int days) =>
        Assert.Equal(1, await CountAsync("WITH u AS (UPDATE reception.encounter SET service_date = service_date + @d WHERE id = @e RETURNING 1) SELECT count(*) FROM u",
            ("d", days), ("e", Guid.Parse(encounterId))));

    protected static async Task<string> ServiceDateOfAsync(Browser browser, string encounterId) =>
        (string)(await GetEncounterAsync(browser, encounterId))["serviceDate"]!;

    protected static string Iso(string serviceDate, int plusDays) =>
        DateOnly.ParseExact(serviceDate, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(plusDays).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>HbA1c と空腹時血糖、次回の受診時、外注の揃った1件を作って確定し、(指示ID, 版ID) を返す。</summary>
    protected static async Task<(string LabOrderId, string VersionId)> FinalizedLabAsync(Setup s, LabMaster m, string patientId, string encounterId,
        string timing = "next_visit", string? scheduledOn = null, string destination = "outside")
    {
        var (id, revision) = await CreateLabOkAsync(s.Physician, encounterId, patientId);
        revision = await SaveLabOkAsync(s.Physician, id, LabSaveBody(patientId, encounterId, revision, timing, destination, scheduledOn, LabItem(m, 1, Hba1c), LabItem(m, 2, Fpg)));
        return (id, await FinalizeLabOkAsync(s.Physician, id, patientId, encounterId, revision));
    }

    // ---------- DB を数える ----------

    protected Task<long> CountLabOrdersAsync(TestTenant tenant) => CountAsync("SELECT count(*) FROM orders.lab_order WHERE tenant_id = @t", ("t", tenant.Id));

    protected Task<long> CountLabVersionsAsync(TestTenant tenant) => CountAsync("SELECT count(*) FROM orders.lab_order_version WHERE tenant_id = @t", ("t", tenant.Id));

    protected Task<long> CountLabCancellationsAsync(TestTenant tenant) => CountAsync("SELECT count(*) FROM orders.lab_order_cancellation WHERE tenant_id = @t", ("t", tenant.Id));

    protected async Task<(long Orders, long Contents, long Drafts, long Versions, long Cancellations)> LabRowsOfPatientAsync(string patientId)
    {
        var p = Guid.Parse(patientId);
        return (
            await CountAsync("SELECT count(*) FROM orders.lab_order WHERE patient_id = @p", ("p", p)),
            await CountAsync("SELECT count(*) FROM orders.lab_order_content WHERE patient_id = @p", ("p", p)),
            await CountAsync("SELECT count(*) FROM orders.lab_order_draft WHERE patient_id = @p", ("p", p)),
            await CountAsync("SELECT count(*) FROM orders.lab_order_version WHERE patient_id = @p", ("p", p)),
            await CountAsync("SELECT count(*) FROM orders.lab_order_cancellation WHERE patient_id = @p", ("p", p)));
    }

    /// <summary>確定した版の指紋：版の行と、中身（日・外注か院内か）と、検査の行（出典の版・符号・名前の写し）。確定した版が変わらないこと（I3）を見る。</summary>
    protected async Task<string> LabVersionFingerprintAsync(string versionId) =>
        (string?)await ScalarAdminAsync("""
            SELECT v.content_id::text || '|' || v.version_number || '|' || v.finalized_by || '|' || v.finalized_at::text || '|' || v.finalized_from_revision || '|' ||
                   coalesce(c.timing, '-') || '|' || coalesce(c.scheduled_on::text, '-') || '|' || coalesce(c.destination, '-') || '|' ||
                   coalesce((SELECT string_agg(i.item_no || ':' || i.test_release_id || ':' || i.test_code || ':' || i.test_name, ',' ORDER BY i.item_no)
                             FROM orders.lab_order_item i WHERE i.tenant_id = v.tenant_id AND i.content_id = v.content_id), '')
            FROM orders.lab_order_version v JOIN orders.lab_order_content c ON c.tenant_id = v.tenant_id AND c.id = v.content_id
            WHERE v.id = @v
            """, ("v", Guid.Parse(versionId))) ?? throw new InvalidOperationException("版がない");
}
