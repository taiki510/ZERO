using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 栄養指導の記録（#538、M3-09、リスクA）の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた（実装前の受入テスト。実装の PR で Status=Pending を外す）。
/// 設計は docs/specs/nutrition-records.md（5節の表、6節の手順、7節の API、8・9節、11.1 の NG-1〜NG-16）と ADR-0053。
/// Records・Orders の型は参照せず、HTTP の形と DB の表（設計メモ 5節の名前）だけを使う（実装前でも試験の部品全体がコンパイルできるように）。
/// 置き場所：依頼（#537）の補助を使うので Orders の下に置いた（設計メモ 11.1 は Records/・Orders/ のどちらでもよいと書く）。
///
/// 設計メモが決めていなくて推測した点（実装のときに食い違えば、設計メモか試験のどちらかを直す。名前の合わせ込みはここだけで済むようにした）：
/// S1 問題の本文の type は「urn:zero:problem:&lt;符号&gt;」（記録・依頼と同じ）。
/// S2 作成の 201 の本文は recordId・revision（7.1）。冪等の送り直しは 200 で同じ形。
/// S3 保存の本文は 6.2 の項目（clinicalAt は ISO 8601 の文字列、guidanceMinutes は数、guidanceForm は文字列か null）。保存の 200 は revision。
/// S4 確定の 200 は recordId・versionId・versionNumber・finalizedAt（6.3）。
/// S5 受付ごとの読み（7.2）の finalizedVersions・myDrafts の行は recordId・versionId（確定した版のとき）・subjective・objective・assessment・plan・
///    clinicalAt・guidanceMinutes・guidanceForm・nutritionRequest（nutritionRequestId・requestedBy{staffId,displayName} か null）・author{staffId,displayName}。
/// S6 未読の一覧（6.7）の応答は {items, truncated}。行は 6.7 の項目名（patient は patientId・patientNumber・name・birthDate・sex）。
/// S7 医師の依頼の一覧（7.5）の finalized の行の records は {openDraftCount, finalized:[{recordId, versionNumber, author, finalizedAt, clinicalAt, readStateForViewer}]}。
/// S8 管理栄養士の一覧（6.8）の requests の行の record は {state, finalizedCount, lastFinalizedAt}、cancellationAcknowledgement は {ackedBy, ackedAt} か null。
///    ackedBy の形は決まっていないので値の有無だけを見る。
/// S9 結び付けられる依頼（7.6）の応答は {patientId, items}。
/// S10 拒否の記録は監査の outcome = denied か access.authorization_denial のどちらか（#422 の試験と同じく両方を数える）。
/// </summary>
public abstract class Issue538NutritionRecordTestBase : Issue537NutritionTestBase
{
    protected const string NRec = "/api/nutrition-records";

    protected static string Problem(string code) => $"urn:zero:problem:{code}";

    protected static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(status == response.StatusCode, $"期待 {(int)status} {code}、実際 {(int)response.StatusCode}: {body}");
        Assert.Equal(Problem(code), (string?)JsonNode.Parse(body)?["type"] ?? "");
    }

    protected static async Task<JsonNode> OkJsonAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(status == response.StatusCode, $"期待 {(int)status}、実際 {(int)response.StatusCode}: {body}");
        return JsonNode.Parse(body)!;
    }

    // ---------- 準備 ----------

    /// <summary>
    /// 同じ医療機関に、同じ読み（カクウ　タロウ）の P1・P1'（Person(1)・Person(2)）とそれぞれの受付、管理栄養士2人、看護師1人、2人目の医師を用意する。
    /// 医師A（s.Physician）が依頼する医師。
    /// </summary>
    protected sealed record NgCtx(
        Setup S, string P1, string E1, string P2, string E2,
        Browser Dietitian, TestStaff DietitianStaff, Browser Dietitian2, TestStaff Dietitian2Staff,
        Browser Nurse, Browser Physician2, TestStaff Physician2Staff);

    protected async Task<NgCtx> NgSetUpAsync()
    {
        var c = await TwoNutritionPatientsAsync();
        var (d1, d1s) = await StaffOfAsync(c.S.Tenant, Role.Dietitian, 60);
        var (d2, d2s) = await StaffOfAsync(c.S.Tenant, Role.Dietitian, 61);
        var (nurse, _) = await StaffOfAsync(c.S.Tenant, Role.Nurse, 62);
        var (ph2, ph2s) = await StaffOfAsync(c.S.Tenant, Role.Physician, 63);
        return new NgCtx(c.S, c.P1, c.E1, c.P2, c.E2, d1, d1s, d2, d2s, nurse, ph2, ph2s);
    }

    /// <summary>
    /// 同じ日の同じ患者の2つ目以降の受付。受付は同じ日の2件目に理由を求める（#244。理由がなければ 409 same-day-encounter-exists）。
    /// 実装前の受入テスト（26db356）は理由なしで作っていて、準備で落ちた（#538 の実装の PR で、テスト担当が直した）。
    /// </summary>
    protected static Task<string> SameDayEncounterAsync(Setup s, string patientId) =>
        CreateOkAsync(s.Clerk, CreateBody(patientId, s, sameDayReason: "架空の理由：同じ日の栄養指導の受付"));

    /// <summary>医師（既定は医師A）が依頼を作って確定し、管理栄養士が受け付ける。(依頼ID, 版ID) を返す。</summary>
    protected static async Task<(string Id, string VersionId)> AcceptedNrAsync(Browser physician, Browser dietitian, string patientId, string encounterId,
        string purpose = "架空の試験：食事の量の見直しをお願いします", string cautions = "架空の注意：特になし")
    {
        var (id, versionId) = await FinalizedNrAsync(physician, patientId, encounterId, purpose, "", cautions);
        var accepted = await AcceptNrAsync(dietitian, id, patientId, versionId);
        Assert.True(accepted.StatusCode == HttpStatusCode.OK, $"受け付けが {(int)accepted.StatusCode}: {await accepted.Content.ReadAsStringAsync(Ct)}");
        return (id, versionId);
    }

    // ---------- 記録を書く（7.1） ----------

    protected static Task<HttpResponseMessage> CreateNgAsync(Browser browser, string encounterId, string patientId, string? nutritionRequestId, Guid? requestId = null) =>
        browser.PostAsync($"{Enc}/{encounterId}/nutrition-records", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["nutritionRequestId"] = nutritionRequestId,
        });

    protected static async Task<(string RecordId, int Revision)> CreateNgOkAsync(Browser browser, string encounterId, string patientId, string? nutritionRequestId)
    {
        var json = await OkJsonAsync(await CreateNgAsync(browser, encounterId, patientId, nutritionRequestId), HttpStatusCode.Created);
        return ((string)json["recordId"]!, (int)json["revision"]!);
    }

    /// <summary>受付の受付時刻（DB の値）。指導の日時の既定に使う（受付の診療日の中にあるので、確定の clinical-at-outside-service-date に当たらない）。</summary>
    protected async Task<DateTimeOffset> EncounterAcceptedAtAsync(string encounterId) =>
        (DateTimeOffset)(DateTime)(await ScalarAdminAsync("SELECT accepted_at FROM reception.encounter WHERE id = @i", ("i", Guid.Parse(encounterId))))!;

    protected static JsonObject NgSaveBody(string patientId, string encounterId, int expectedRevision, DateTimeOffset clinicalAt,
        int? minutes = 30, string? form = "individual",
        string s = "架空の聞き取り：間食が多い", string o = "架空の所見：体重 70.0kg（予診の値）", string a = "架空の評価：炭水化物が多い", string p = "架空の計画：間食を週3回までにする",
        string? correctionReason = null, int versionNumber = 1, int attemptNumber = 1)
    {
        var body = new JsonObject
        {
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["versionNumber"] = versionNumber,
            ["attemptNumber"] = attemptNumber,
            ["expectedRevision"] = expectedRevision,
            ["clinicalAt"] = clinicalAt.ToString("O", CultureInfo.InvariantCulture),
            ["guidanceMinutes"] = minutes,
            ["guidanceForm"] = form,
            ["subjective"] = s,
            ["objective"] = o,
            ["assessment"] = a,
            ["plan"] = p,
        };
        if (correctionReason is not null) body["correctionReason"] = correctionReason;
        return body;
    }

    protected static Task<HttpResponseMessage> SaveNgAsync(Browser browser, string recordId, JsonObject body) =>
        browser.SendAsync(HttpMethod.Put, $"{NRec}/{recordId}/draft", body);

    protected static async Task<int> SaveNgOkAsync(Browser browser, string recordId, JsonObject body) =>
        (int)(await OkJsonAsync(await SaveNgAsync(browser, recordId, body)))["revision"]!;

    protected static Task<HttpResponseMessage> FinalizeNgAsync(Browser browser, string recordId, string patientId, string encounterId, int expectedRevision, Guid? requestId = null,
        int versionNumber = 1, int attemptNumber = 1) =>
        browser.PostAsync($"{NRec}/{recordId}/finalize", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["versionNumber"] = versionNumber,
            ["attemptNumber"] = attemptNumber,
            ["expectedRevision"] = expectedRevision,
        });

    protected static async Task<string> FinalizeNgOkAsync(Browser browser, string recordId, string patientId, string encounterId, int expectedRevision, int versionNumber = 1) =>
        (string)(await OkJsonAsync(await FinalizeNgAsync(browser, recordId, patientId, encounterId, expectedRevision, versionNumber: versionNumber)))["versionId"]!;

    /// <summary>記録を作り、時間・形・4欄を保存して確定する。(記録ID, 版ID) を返す。</summary>
    protected async Task<(string RecordId, string VersionId)> FinalizedNgAsync(Browser dietitian, string encounterId, string patientId, string? nutritionRequestId,
        int minutes = 30, string form = "individual", string s = "架空の聞き取り：間食が多い")
    {
        var (recordId, revision) = await CreateNgOkAsync(dietitian, encounterId, patientId, nutritionRequestId);
        revision = await SaveNgOkAsync(dietitian, recordId, NgSaveBody(patientId, encounterId, revision, await EncounterAcceptedAtAsync(encounterId), minutes, form, s));
        return (recordId, await FinalizeNgOkAsync(dietitian, recordId, patientId, encounterId, revision));
    }

    protected static Task<HttpResponseMessage> StartNgCorrectionAsync(Browser browser, string recordId, string patientId, string encounterId, string baseVersionId, Guid? requestId = null) =>
        browser.PostAsync($"{NRec}/{recordId}/corrections", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["baseVersionId"] = baseVersionId,
        });

    /// <summary>訂正を作って理由と中身を保存し、確定して新しい版の ID を返す。</summary>
    protected async Task<string> CorrectNgOkAsync(Browser dietitian, string recordId, string patientId, string encounterId, string baseVersionId,
        string reason = "架空の理由：時間の誤記", int minutes = 45, string form = "individual", string s = "訂正した聞き取り")
    {
        var created = await OkJsonAsync(await StartNgCorrectionAsync(dietitian, recordId, patientId, encounterId, baseVersionId), HttpStatusCode.Created);
        var versionNumber = (int)created["versionNumber"]!;
        var revision = await SaveNgOkAsync(dietitian, recordId,
            NgSaveBody(patientId, encounterId, (int)created["revision"]!, await EncounterAcceptedAtAsync(encounterId), minutes, form, s, correctionReason: reason, versionNumber: versionNumber));
        return await FinalizeNgOkAsync(dietitian, recordId, patientId, encounterId, revision, versionNumber);
    }

    protected static Task<HttpResponseMessage> VoidNgAsync(Browser browser, string recordId, string patientId, string encounterId, string versionId,
        string? reason = "架空の理由：別の患者の受付に書いた", Guid? requestId = null) =>
        browser.PostAsync($"{NRec}/{recordId}/void", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["versionId"] = versionId,
            ["reason"] = reason,
        });

    protected static async Task VoidNgOkAsync(Browser browser, string recordId, string patientId, string encounterId, string versionId) =>
        await OkJsonAsync(await VoidNgAsync(browser, recordId, patientId, encounterId, versionId));

    protected static Task<HttpResponseMessage> DiscardNgAsync(Browser browser, string recordId, string patientId, string encounterId, int versionNumber, int attemptNumber,
        int expectedRevision, string? reason = "架空の理由：誤った受付で書き始めた") =>
        browser.PostAsync($"{NRec}/{recordId}/discard", new JsonObject
        {
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["versionNumber"] = versionNumber,
            ["attemptNumber"] = attemptNumber,
            ["expectedRevision"] = expectedRevision,
            ["reason"] = reason,
        });

    // ---------- 読み（7.2〜7.4） ----------

    protected static Task<HttpResponseMessage> ListNgAsync(Browser browser, string encounterId) => browser.GetAsync($"{Enc}/{encounterId}/nutrition-records");

    protected static async Task<JsonNode> ListNgOkAsync(Browser browser, string encounterId) => await OkJsonAsync(await ListNgAsync(browser, encounterId));

    protected static Task<HttpResponseMessage> VersionsOfAsync(Browser browser, string recordId) => browser.GetAsync($"/api/records/{recordId}/versions");

    protected static Task<HttpResponseMessage> VersionOfAsync(Browser browser, string recordId, string versionId) => browser.GetAsync($"/api/records/{recordId}/versions/{versionId}");

    protected static Task<HttpResponseMessage> HistoryOfAsync(Browser browser, string patientId, string query = "") => browser.GetAsync($"/api/record-history/{patientId}{query}");

    protected static JsonNode? HistoryRow(JsonNode history, string recordId) =>
        history["records"]!.AsArray().FirstOrDefault(r => (string?)r!["recordId"] == recordId);

    // ---------- 未読と既読（7.3） ----------

    protected static Task<HttpResponseMessage> UnreadAsync(Browser browser) => browser.GetAsync($"{NRec}/unread");

    protected static async Task<JsonArray> UnreadItemsAsync(Browser browser) => (await OkJsonAsync(await UnreadAsync(browser)))["items"]!.AsArray();

    protected static JsonNode? UnreadRow(JsonArray items, string recordId) => items.FirstOrDefault(r => (string?)r!["recordId"] == recordId);

    protected static Task<HttpResponseMessage> MarkReadAsync(Browser browser, string recordId, string patientId, string versionId, Guid? requestId = null) =>
        browser.PostAsync($"{NRec}/{recordId}/reads", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["versionId"] = versionId,
        });

    protected static Task<HttpResponseMessage> AckVoidAsync(Browser browser, string recordId, string patientId, Guid? requestId = null) =>
        browser.PostAsync($"{NRec}/{recordId}/void-acknowledgements", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
        });

    // ---------- Orders の側（6.5・6.8・7.5・7.6） ----------

    protected static Task<HttpResponseMessage> LinkableAsync(Browser browser, string patientId) => browser.GetAsync($"/api/patients/{patientId}/nutrition-requests/linkable");

    protected static Task<HttpResponseMessage> AckCancellationAsync(Browser browser, string nutritionRequestId, string patientId, Guid? requestId = null) =>
        browser.PostAsync($"{Nr}/{nutritionRequestId}/cancellation-acknowledgements", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
        });

    /// <summary>医師の依頼の一覧（7.5）の finalized の行。</summary>
    protected static async Task<JsonNode?> PhysicianRequestRowAsync(Browser physician, string encounterId, string nutritionRequestId) =>
        (await ListNrOkAsync(physician, encounterId))["finalized"]!.AsArray().FirstOrDefault(r => (string?)r!["nutritionRequestId"] == nutritionRequestId);

    protected static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ---------- DB を数える・読む（管理用の接続） ----------

    protected Task<long> CountNgRecordsAsync(TestTenant tenant) =>
        CountAsync("SELECT count(*) FROM records.clinical_record WHERE tenant_id = @t AND record_type = 'nutrition_guidance'", ("t", tenant.Id));

    protected Task<long> CountReadsAsync(TestTenant tenant) =>
        CountAsync("SELECT count(*) FROM records.nutrition_record_read WHERE tenant_id = @t", ("t", tenant.Id));

    protected Task<long> CountVoidAcksAsync(TestTenant tenant) =>
        CountAsync("SELECT count(*) FROM records.nutrition_record_void_ack WHERE tenant_id = @t", ("t", tenant.Id));

    protected Task<long> CountCancellationAcksAsync(TestTenant tenant) =>
        CountAsync("SELECT count(*) FROM orders.nutrition_request_cancellation_ack WHERE tenant_id = @t", ("t", tenant.Id));

    /// <summary>
    /// 記録の表（記録・下書き・版・取消・破棄・既読・取消の確かめ）と、依頼の取消・受け付け・取消の確かめの表の、その医療機関の全行を全列で並べたもの。
    /// 「何も書かれない」を行の数でなく中身で比べる。
    /// </summary>
    protected async Task<string> NgTablesFingerprintAsync(TestTenant tenant)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        var parts = new List<string>();
        foreach (var table in new[]
                 {
                     "records.clinical_record", "records.record_draft", "records.record_version", "records.record_voiding", "records.record_draft_discard",
                     "records.nutrition_record_read", "records.nutrition_record_void_ack",
                     "orders.nutrition_request_cancellation", "orders.nutrition_request_acceptance", "orders.nutrition_request_cancellation_ack",
                 })
        {
            await using var command = new NpgsqlCommand(
                $"SELECT coalesce(string_agg(row_to_json(x)::text, E'\\n' ORDER BY row_to_json(x)::text), '') FROM {table} x WHERE tenant_id = @t", connection);
            command.Parameters.AddWithValue("t", tenant.Id);
            parts.Add(table + ":\n" + (string)(await command.ExecuteScalarAsync(Ct))!);
        }

        return string.Join("\n", parts);
    }

    /// <summary>確定した版の行（全列）。</summary>
    protected async Task<string> NgVersionRowAsync(string versionId) =>
        (string)(await ScalarAdminAsync("SELECT row_to_json(v)::text FROM records.record_version v WHERE id = @i", ("i", Guid.Parse(versionId))))!;

    /// <summary>拒否の記録の数（S10）。</summary>
    protected async Task<long> DenialsOfAsync(TestTenant tenant) =>
        await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND outcome = 'denied'", ("t", tenant.Id))
        + await CountAsync("SELECT count(*) FROM access.authorization_denial");
}
