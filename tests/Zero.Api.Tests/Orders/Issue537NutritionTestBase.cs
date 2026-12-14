using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 栄養指導の依頼と管理栄養士の一覧（#537、リスクA）の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた。
/// 設計は docs/specs/lab-orders-and-nutrition-requests.md（5.5 の表、6.7〜6.9 の手順、7.5・7.6 の API、9節、11.1 の NR-1〜NR-8）と ADR-0042。
/// Orders の型は参照せず、HTTP の形と DB の表（設計メモ 5節の名前）だけを使う（実装前でも全体がコンパイルできるように）。
///
/// 設計メモが決めていなくて推測した点（食い違えば、試験か設計メモのどちらかを直す。合わせ込みはここだけで済むようにした）：
/// N1 409・400・403 の type は「urn:zero:problem:&lt;符号&gt;」（処方・検査と同じ）。
/// N2 作成の 201 の本文は nutritionRequestId・revision。保存の本文は patientId・encounterId・expectedRevision・purpose・requestedGuidance・cautions、確定・破棄は patientId・encounterId・expectedRevision（requestId は確定と作成だけ）、
///    取消は requestId・patientId・encounterId・expectedVersionId・cause・reason（検査の指示と同じ形）。確定の 200 の本文は versionId、保存の 200 は revision。
/// N3 受付の依頼の一覧（7.5）の finalized・cancelled・myDrafts・otherDrafts は配列。各要素は nutritionRequestId・versionId・revision・purpose・requestedGuidance・cautions・
///    acceptance（acceptedBy{staffId,displayName}・acceptedAt か null）。finalized の要素は requestedBy{staffId,displayName}・finalizedAt を持つ。
/// N4 受け付けの本文は requestId・patientId・expectedVersionId。200 の本文の形は問わない（一覧で確かめる）。
/// N5 管理栄養士の一覧は 7.6 のとおり。appointments の要素は appointmentId・startsAt を持ち、kind は返さない（栄養指導の予約だけが並ぶ）。
///    requests の要素の patient は patientId・patientNumber・name・age。
/// N6 依頼を開く読みの応答は patientId・encounterId のほか、versionId・purpose・requestedGuidance・cautions・requestedBy・acceptance・cancelled（一覧の行と同じ名前）。
/// N7 取消した依頼は、受け付ける前なら一覧から消え、受け付けた後なら cancelled = true の印つきで同じ日の一覧に残る（6.8 の2）。
/// </summary>
public abstract class Issue537NutritionTestBase : OrdersTestBase
{
    protected const string Nr = "/api/nutrition-requests";
    protected const string Worklist = "/api/nutrition-worklist";

    protected sealed record NrCtx(Setup S, string P1, string E1, string P2, string E2);

    protected async Task<NrCtx> TwoNutritionPatientsAsync()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s));
        return new NrCtx(s, p1.Id, e1, p2.Id, e2);
    }

    protected async Task<(Browser Browser, TestStaff Staff)> StaffOfAsync(TestTenant tenant, Role role, int n = 50) =>
        await LoginStaffAsync(tenant, $"test-user-{n}", $"試験 職員{n}", role);

    // ---------- 医師の操作（7.5） ----------

    protected static JsonObject NrSaveBody(string patientId, string encounterId, int expectedRevision, string purpose, string guidance = "", string cautions = "") => new()
    {
        ["patientId"] = patientId,
        ["encounterId"] = encounterId,
        ["expectedRevision"] = expectedRevision,
        ["purpose"] = purpose,
        ["requestedGuidance"] = guidance,
        ["cautions"] = cautions,
    };

    protected static Task<HttpResponseMessage> CreateNrAsync(Browser browser, string encounterId, string patientId, Guid? requestId = null) =>
        browser.PostAsync($"{Enc}/{encounterId}/nutrition-requests", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
        });

    protected static async Task<(string Id, int Revision)> CreateNrOkAsync(Browser browser, string encounterId, string patientId)
    {
        var response = await CreateNrAsync(browser, encounterId, patientId);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = (await JsonOf(response))!;
        return ((string)json["nutritionRequestId"]!, (int)json["revision"]!);
    }

    protected static Task<HttpResponseMessage> SaveNrAsync(Browser browser, string id, JsonObject body) =>
        browser.SendAsync(HttpMethod.Put, $"{Nr}/{id}/draft", body);

    protected static async Task<int> SaveNrOkAsync(Browser browser, string id, JsonObject body)
    {
        var response = await SaveNrAsync(browser, id, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (int)(await JsonOf(response))!["revision"]!;
    }

    protected static Task<HttpResponseMessage> FinalizeNrAsync(Browser browser, string id, string patientId, string encounterId, int expectedRevision, Guid? requestId = null) =>
        browser.PostAsync($"{Nr}/{id}/finalize", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["expectedRevision"] = expectedRevision,
        });

    protected static async Task<string> FinalizeNrOkAsync(Browser browser, string id, string patientId, string encounterId, int expectedRevision)
    {
        var response = await FinalizeNrAsync(browser, id, patientId, encounterId, expectedRevision);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (string)(await JsonOf(response))!["versionId"]!;
    }

    protected static Task<HttpResponseMessage> DiscardNrAsync(Browser browser, string id, string patientId, string encounterId, int expectedRevision) =>
        browser.PostAsync($"{Nr}/{id}/discard", new JsonObject
        {
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["expectedRevision"] = expectedRevision,
        });

    protected static Task<HttpResponseMessage> CancelNrAsync(Browser browser, string id, string patientId, string encounterId, string expectedVersionId,
        Guid? requestId = null, string cause = "mixup", string reason = "別の患者の依頼だった") =>
        browser.PostAsync($"{Nr}/{id}/cancel", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["expectedVersionId"] = expectedVersionId,
            ["cause"] = cause,
            ["reason"] = reason,
        });

    protected static Task<HttpResponseMessage> ListNrAsync(Browser browser, string encounterId) => browser.GetAsync($"{Enc}/{encounterId}/nutrition-requests");

    protected static async Task<JsonNode> ListNrOkAsync(Browser browser, string encounterId)
    {
        var response = await ListNrAsync(browser, encounterId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    /// <summary>目的だけ書いた依頼を作って確定し、(依頼ID, 版ID) を返す。</summary>
    protected static async Task<(string Id, string VersionId)> FinalizedNrAsync(Browser physician, string patientId, string encounterId,
        string purpose = "架空の試験：食事の量の見直しをお願いします", string guidance = "", string cautions = "")
    {
        var (id, revision) = await CreateNrOkAsync(physician, encounterId, patientId);
        revision = await SaveNrOkAsync(physician, id, NrSaveBody(patientId, encounterId, revision, purpose, guidance, cautions));
        return (id, await FinalizeNrOkAsync(physician, id, patientId, encounterId, revision));
    }

    // ---------- 管理栄養士の操作（7.6・6.9） ----------

    protected static Task<HttpResponseMessage> WorklistAsync(Browser browser, string? date = null) =>
        browser.GetAsync(date is null ? Worklist : $"{Worklist}?date={date}");

    protected static async Task<JsonNode> WorklistOkAsync(Browser browser, string? date = null)
    {
        var response = await WorklistAsync(browser, date);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    protected static JsonNode? RequestRow(JsonNode worklist, string nutritionRequestId) =>
        worklist["requests"]!.AsArray().FirstOrDefault(r => (string?)r!["nutritionRequestId"] == nutritionRequestId);

    protected static Task<HttpResponseMessage> OpenNrAsync(Browser browser, string id, string? accessReason = null) =>
        browser.GetAsync(accessReason is null ? $"{Nr}/{id}" : $"{Nr}/{id}?accessReason={Uri.EscapeDataString(accessReason)}");

    protected static Task<HttpResponseMessage> AcceptNrAsync(Browser browser, string id, string patientId, string expectedVersionId, Guid? requestId = null) =>
        browser.PostAsync($"{Nr}/{id}/accept", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["expectedVersionId"] = expectedVersionId,
        });

    /// <summary>
    /// 予約済みの栄養指導の予約（kind = nutrition_guidance）を、所有者の接続で入れる。診察の予約を入れるときは kind を変える。
    /// 予約の作成の API は今より前の日時を 422 appointment-in-past で拒む（appointments.md 7.1）ので、今日の固定の時刻で API から作ると、
    /// 実行した時刻しだいで準備が落ちる。予約の作成は #345 の試験が確かめるので、ここは壁の時計によらないよう
    /// AppointmentTestBase.SeedBookedAsync（Issue368Base.TodayAppointmentAsync）と同じ形で、1件目の出来事といまの状態の行とともに入れる。
    /// </summary>
    protected async Task<string> SeedNutritionAppointmentAsync(Setup s, string patientId, DateOnly date, string time = "09:30", string kind = "nutrition_guidance")
    {
        var id = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        async Task Exec(string sql, params (string Name, object? Value)[] parameters)
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        }

        await Exec("INSERT INTO reception.appointment (id, tenant_id, patient_id, created_by, identity_link_acknowledged, create_request_id) VALUES (@i, @t, @p, @by, false, gen_random_uuid())",
            ("i", id), ("t", s.Tenant.Id), ("p", Guid.Parse(patientId)), ("by", s.ClerkStaffId));
        await Exec("INSERT INTO reception.appointment_event (id, tenant_id, appointment_id, sequence, previous_sequence, from_status, to_status, cause, service_date, start_time, " +
                   "duration_minutes, department_id, attending_physician, kind, memo, changed_by) " +
                   "VALUES (gen_random_uuid(), @t, @i, 1, NULL, NULL, 'booked', 'created', @d, @time::time, 30, @dep, @ph, @k, NULL, @by)",
            ("t", s.Tenant.Id), ("i", id), ("d", date), ("time", time), ("dep", s.Diabetes), ("ph", s.PhysicianStaff.StaffId), ("k", kind), ("by", s.ClerkStaffId));
        await Exec("INSERT INTO reception.appointment_state (tenant_id, appointment_id, status, service_date, last_sequence, updated_at) VALUES (@t, @i, 'booked', @d, 1, now())",
            ("t", s.Tenant.Id), ("i", id), ("d", date));
        await tx.CommitAsync(Ct);
        return id.ToString();
    }

    protected static async Task<DateOnly> ServerTodayAsync(Browser browser)
    {
        var response = await browser.GetAsync("/api/appointments");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return DateOnly.ParseExact((string)(await JsonOf(response))!["serverToday"]!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>受付の診療日を日数だけずらす（「今日の受付がない患者」を作るために使う。依頼は診療日を持たないので影響しない）。</summary>
    protected async Task ShiftServiceDateAsync(string encounterId, int days) =>
        Assert.Equal(1, await CountAsync("WITH u AS (UPDATE reception.encounter SET service_date = service_date + @d WHERE id = @e RETURNING 1) SELECT count(*) FROM u",
            ("d", days), ("e", Guid.Parse(encounterId))));

    // ---------- DB を数える ----------

    protected Task<long> CountNrAsync(TestTenant tenant) => CountAsync("SELECT count(*) FROM orders.nutrition_request WHERE tenant_id = @t", ("t", tenant.Id));

    protected Task<long> CountNrVersionsAsync(TestTenant tenant) => CountAsync("SELECT count(*) FROM orders.nutrition_request_version WHERE tenant_id = @t", ("t", tenant.Id));

    protected Task<long> CountNrCancellationsAsync(TestTenant tenant) => CountAsync("SELECT count(*) FROM orders.nutrition_request_cancellation WHERE tenant_id = @t", ("t", tenant.Id));

    protected Task<long> CountNrAcceptancesAsync(TestTenant tenant) => CountAsync("SELECT count(*) FROM orders.nutrition_request_acceptance WHERE tenant_id = @t", ("t", tenant.Id));

    protected async Task<(long Requests, long Drafts, long Versions, long Cancellations, long Acceptances)> NrRowsOfPatientAsync(string patientId)
    {
        var p = Guid.Parse(patientId);
        return (
            await CountAsync("SELECT count(*) FROM orders.nutrition_request WHERE patient_id = @p", ("p", p)),
            await CountAsync("SELECT count(*) FROM orders.nutrition_request_draft WHERE patient_id = @p", ("p", p)),
            await CountAsync("SELECT count(*) FROM orders.nutrition_request_version WHERE patient_id = @p", ("p", p)),
            await CountAsync("SELECT count(*) FROM orders.nutrition_request_cancellation WHERE patient_id = @p", ("p", p)),
            await CountAsync("SELECT count(*) FROM orders.nutrition_request_acceptance WHERE patient_id = @p", ("p", p)));
    }

    /// <summary>確定した版の指紋（版の行の全部の文字と確定の情報）。確定した版が変わらないことを見る。</summary>
    protected async Task<string> NrVersionFingerprintAsync(string versionId) =>
        (string?)await ScalarAdminAsync("""
            SELECT id::text || '|' || version_number || '|' || purpose || '|' || requested_guidance || '|' || cautions || '|' || author || '|' || finalized_by || '|' || finalized_at::text || '|' || finalized_from_revision
            FROM orders.nutrition_request_version WHERE id = @v
            """, ("v", Guid.Parse(versionId))) ?? throw new InvalidOperationException("版がない");

    protected Task<long> CountPatientViewedOfWorklistAsync(TestTenant tenant, string patientId, string action = "patient.viewed") =>
        CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = @a AND target_type = 'nutrition_worklist' AND patient_id = @p",
            ("t", tenant.Id), ("a", action), ("p", Guid.Parse(patientId)));
}
