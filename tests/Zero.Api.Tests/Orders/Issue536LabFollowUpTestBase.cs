using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 検査結果への対応の指示と記録（#536、M3-07、リスクA）の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた（実装前の受入テスト）。
/// 設計は docs/specs/lab-result-followups.md（5節の表、6節の規則、7節の API、8節の監査、9節、10.1 の LF-1〜LF-19）と ADR-0057。
/// Orders の型は参照せず、HTTP の形と DB の表（設計メモ 5節の名前）だけを使う（実装前でも全体がコンパイルできるように）。
///
/// 設計メモが決めていなくて推測した点（食い違えば、試験か設計メモのどちらかを直す。合わせ込みはこのファイルの定数と関数だけで済むようにした）：
/// F1 409・400・403・422 の type は「urn:zero:problem:&lt;符号&gt;」（#533・#534 と同じ）。403 の符号は、設計メモが符号を書いたもの
///    （not-assignee・cannot-read-values）だけ照らし、ほかは状態だけを見る。
/// F2 書き込みの応答の本文から ID を読まない。指示・記録の行は DB の request_id で引く（応答の項目名を推測しない）。
///    指示の応答（201）は 7.1 の state を持つ。記録の応答（201）は 6.3 の6 の「新しい状態・attemptCount」を 7.1 と同じ名前 state・attemptCount で持つ。
/// F3 一覧（7.3）の行は items[]（#534 の V3 と同じ。各行は 7.1 の followUpId・state・correctionMark・blockedCorrection・reportReviewState と、
///    患者を見分ける組 patientId・patientNumber・name・nameKana・birthDate）。取消の知らせは unlinkNotices[]（followUpId・patientId・contactedPatient）。
/// F4 患者ごとの読み（7.2）の「報告ごとにまとめた」形は決まっていないので、本文の中の followUpId を持つ物をすべて指示として拾う（FollowUpsIn）。
///    先頭の patientId・openCount・openExplainAtVisitCount は 6.9 の名前どおり。確認メモ 7.1 の reports[] の followUps[] も同じ関数で拾う。
/// F5 対応の記録の全件（7.4）と値の並べの項目名は決まっていないので、生の本文（ReadAsStringAsync）に値の文字・値の ID が含まれるかで見る。
/// F6 時刻は ISO 8601（オフセットつき）。occurredAt は DB の now() から数分前にする（未来の日時は 400。5.3）。
/// F7 種類の一覧（GET /api/lab-followup-kinds）の行の名前は 7.1 の種類の項目（kindId・code・name・handling・assigneeRole）。
///    管理の登録（POST /api/admin/lab-followup-kinds）の本文は 5.1 の列の lowerCamelCase（code・name・handling・assigneeRole・active・displayOrder）。
/// F8 職種の符号は 5.1 の nurse・clerk・physician。報告の確認の状態（reportReviewState）は #534 の V1 の pending・pending-corrected・reviewed。
/// F9 種類は所有者の接続で orders.lab_followup_kind に直接入れる（管理者の API の形は LF-14 で最小限だけ確かめる。#533 の R6 と同じ）。
/// </summary>
public abstract class Issue536LabFollowUpTestBase : Issue534LabReviewTestBase
{
    protected const string FollowUps = "/api/lab-followups";
    protected const string GuardSqlState = "ZR007"; // 5節：OrdersModule.LabFollowUpGuardSqlState（今の main の次の空き）

    protected const string StatePending = "pending";
    protected const string StateUnreached = "unreached";
    protected const string StateCompleted = "completed";
    protected const string StateWithdrawn = "withdrawn";
    protected const string StateStopped = "stopped_by_unlink";

    /// <summary>
    /// #534 の準備（医師A・医師B・看護師・管理栄養士・管理者、医事職員は S.Clerk）に、医師C・医師D と種類4つを足したもの。
    /// 医師C は「確認していない医師が指示する」場面、医師D は「確認も指示もしていない医師」に使う。
    /// </summary>
    protected sealed record LfCtx(LvCtx V, Browser DoctorC, TestStaff DoctorCStaff, Browser DoctorD, Guid KindExplain, Guid KindPhone, Guid KindGuide, Guid KindClerk)
    {
        public LrCtx C => V.C;
        public Setup S => V.C.S;
        public Browser DoctorA => V.DoctorA;
        public Browser DoctorB => V.DoctorB;
        public Browser Nurse => V.Nurse;
        public Browser Clerk => V.C.S.Clerk;
        public Browser Dietitian => V.Dietitian;
        public Browser Admin => V.Admin;
    }

    protected async Task<LfCtx> LfSetupAsync(string tenantCode = "kakuu-01", string tenantName = "架空第一クリニック")
    {
        var v = await LvSetupAsync(tenantCode, tenantName);
        var (doctorC, doctorCStaff) = await StaffOfAsync(v.S.Tenant, Role.Physician, 45);
        var (doctorD, _) = await StaffOfAsync(v.S.Tenant, Role.Physician, 46);
        // 5.1 の開発の種まきと同じ3つ（受診時に説明・電話で連絡・受診の案内）に、担当が医事職員の種類を1つ足す
        var explain = await SeedKindAsync(v.S.Tenant, "explain_at_visit", "受診時に説明", "explain_at_visit", "physician", 1);
        var phone = await SeedKindAsync(v.S.Tenant, "phone", "電話で連絡", "contact", "nurse", 2);
        var guide = await SeedKindAsync(v.S.Tenant, "visit_guidance", "受診の案内", "contact", "nurse", 3);
        var clerk = await SeedKindAsync(v.S.Tenant, "clerk_phone", "受付から電話", "contact", "clerk", 4);
        return new LfCtx(v, doctorC, doctorCStaff, doctorD, explain, phone, guide, clerk);
    }

    protected async Task<Guid> SeedKindAsync(TestTenant tenant, string code, string name, string handling, string assigneeRole, int displayOrder, bool active = true)
    {
        var id = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(Root.Database.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
        {
            set.Parameters.AddWithValue("t", tenant.Id.ToString());
            await set.ExecuteScalarAsync(Ct);
        }

        await using (var insert = new NpgsqlCommand("""
            INSERT INTO orders.lab_followup_kind (tenant_id, id, code, name, handling, assignee_role, active, display_order, updated_at, updated_by)
            VALUES (@t, @id, @c, @n, @h, @r, @a, @o, now(), (SELECT id FROM access.staff WHERE tenant_id = @t LIMIT 1))
            """, connection, tx))
        {
            insert.Parameters.AddWithValue("t", tenant.Id);
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("c", code);
            insert.Parameters.AddWithValue("n", name);
            insert.Parameters.AddWithValue("h", handling);
            insert.Parameters.AddWithValue("r", assigneeRole);
            insert.Parameters.AddWithValue("a", active);
            insert.Parameters.AddWithValue("o", (short)displayOrder);
            await insert.ExecuteNonQueryAsync(Ct);
        }

        await tx.CommitAsync(Ct);
        return id;
    }

    /// <summary>P1 に自動で結び付いた2項目の報告を作り、医師B（指示を書いた医師Aとは別）が確認済みにする。報告 ID を返す。</summary>
    protected async Task<string> ReviewedReportAsync(LfCtx f, string accession, int person = 1, Browser? reviewer = null)
    {
        var reportId = await LinkedReportAsync(f.V, accession, person);
        await ReviewCurrentOkAsync(reviewer ?? f.DoctorB, reportId, person == 1 ? f.C.P1 : f.C.P2);
        return reportId;
    }

    // ---------- 指示（6.2） ----------

    protected static Task<HttpResponseMessage> InstructAsync(Browser browser, string reportId, string patientId, int linkNo, string reviewId, IEnumerable<string> resultIds,
        Guid kindId, string? memo = null, string? encounterId = null, bool completeAtVisit = false, DateTimeOffset? occurredAt = null, string? note = null, Guid? requestId = null) =>
        browser.PostAsync($"{Reports}/{reportId}/follow-ups", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["linkNo"] = linkNo,
            ["reviewId"] = reviewId,
            ["resultIds"] = new JsonArray(resultIds.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
            ["kindId"] = kindId.ToString(),
            ["memo"] = memo,
            ["encounterId"] = encounterId,
            ["completeAtVisit"] = completeAtVisit,
            ["occurredAt"] = occurredAt?.ToString("o", CultureInfo.InvariantCulture),
            ["note"] = note,
        });

    /// <summary>画面が今の値と今の確認を出した状態で指示を送る（linkNo・reviewId・resultIds は DB の今から作る）。</summary>
    protected async Task<HttpResponseMessage> InstructCurrentAsync(Browser browser, string reportId, string patientId, Guid kindId, string? memo = null,
        string? encounterId = null, bool completeAtVisit = false, Guid? requestId = null, string? note = null) =>
        await InstructAsync(browser, reportId, patientId, await LiveLinkNoAsync(reportId), await LatestReviewIdAsync(reportId), await CurrentResultIdsAsync(reportId),
            kindId, memo, encounterId, completeAtVisit, null, note, requestId);

    /// <summary>指示して 201 を確かめ、指示の ID を返す（ID は DB の request_id で引く。F2）。</summary>
    protected async Task<Guid> InstructOkAsync(Browser browser, string reportId, string patientId, Guid kindId, string? memo = null, string? encounterId = null, bool completeAtVisit = false)
    {
        var requestId = Guid.NewGuid();
        var response = await InstructCurrentAsync(browser, reportId, patientId, kindId, memo, encounterId, completeAtVisit, requestId);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await FollowUpIdByRequestAsync(requestId);
    }

    protected async Task<Guid> FollowUpIdByRequestAsync(Guid requestId) =>
        (Guid)(await ScalarAdminAsync("SELECT id FROM orders.lab_followup WHERE request_id = @q", ("q", requestId)))!;

    // ---------- 対応の記録（6.3・6.4・6.5） ----------

    protected static DateTimeOffset MinutesAgo(int minutes) => DateTimeOffset.UtcNow.AddMinutes(-minutes);

    protected static Task<HttpResponseMessage> ActionAsync(Browser browser, Guid followUpId, string patientId, string entryKind, DateTimeOffset? occurredAt = null,
        string? method = null, string? result = null, string? note = null, string? encounterId = null, Guid? retractsActionId = null, Guid? requestId = null) =>
        browser.PostAsync($"{FollowUps}/{followUpId}/actions", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["entryKind"] = entryKind,
            ["occurredAt"] = occurredAt?.ToString("o", CultureInfo.InvariantCulture),
            ["method"] = method,
            ["result"] = result,
            ["note"] = note,
            ["encounterId"] = encounterId,
            ["retractsActionId"] = retractsActionId?.ToString(),
        });

    protected static Task<HttpResponseMessage> AttemptAsync(Browser browser, Guid followUpId, string patientId, string result, int minutesAgo = 10, Guid? requestId = null) =>
        ActionAsync(browser, followUpId, patientId, "attempt", MinutesAgo(minutesAgo), "phone", result, requestId: requestId);

    protected static Task<HttpResponseMessage> CompleteAsync(Browser browser, Guid followUpId, string patientId, string method = "phone", int minutesAgo = 5,
        string? encounterId = null, Guid? requestId = null) =>
        ActionAsync(browser, followUpId, patientId, "completion", MinutesAgo(minutesAgo), method, null, null, encounterId, null, requestId);

    protected static Task<HttpResponseMessage> RetractAsync(Browser browser, Guid followUpId, string patientId, Guid actionId, string note = "別の行に記録した誤り", Guid? requestId = null) =>
        ActionAsync(browser, followUpId, patientId, "retraction", note: note, retractsActionId: actionId, requestId: requestId);

    protected static Task<HttpResponseMessage> WithdrawAsync(Browser browser, Guid followUpId, string patientId, string reason = "種類の選び誤り", Guid? requestId = null) =>
        browser.PostAsync($"{FollowUps}/{followUpId}/withdrawal", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["reason"] = reason,
        });

    /// <summary>6.6 の4。correctionId・resultIds を省くと、DB の「値を変えた最新の訂正」と今の値から作る（画面が今を出した状態）。</summary>
    protected async Task<HttpResponseMessage> CorrectionAckAsync(Browser browser, Guid followUpId, string patientId, string reportId, Guid? correctionId = null,
        IEnumerable<string>? resultIds = null, Guid? requestId = null) =>
        await browser.PostAsync($"{FollowUps}/{followUpId}/correction-acks", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["correctionId"] = (correctionId ?? await LatestValueCorrectionIdAsync(reportId) ?? Guid.NewGuid()).ToString(),
            ["resultIds"] = new JsonArray((resultIds ?? await CurrentResultIdsAsync(reportId)).Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
        });

    /// <summary>6.6a の5。rejectionId を省くと、DB のその報告の当てはまる拒否のうち最も新しいもの。</summary>
    protected async Task<HttpResponseMessage> FollowUpBlockedAckAsync(Browser browser, Guid followUpId, string patientId, string reportId, Guid? rejectionId = null, Guid? requestId = null) =>
        await browser.PostAsync($"{FollowUps}/{followUpId}/blocked-correction-acks", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["rejectionId"] = (rejectionId ?? await LatestRejectionIdAsync(reportId) ?? Guid.NewGuid()).ToString(),
        });

    protected static Task<HttpResponseMessage> FollowUpUnlinkAckAsync(Browser browser, Guid followUpId, string patientId, string? note = null, Guid? requestId = null) =>
        browser.PostAsync($"{FollowUps}/{followUpId}/unlink-acks", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["note"] = note,
        });

    // ---------- 読み（7.2〜7.4） ----------

    protected static Task<HttpResponseMessage> ListRawAsync(Browser browser, string scope = "role", string include = "open", int? limit = null) =>
        browser.GetAsync($"{FollowUps}?scope={scope}&include={include}{(limit is null ? "" : string.Create(CultureInfo.InvariantCulture, $"&limit={limit}"))}");

    protected static async Task<JsonNode> ListOkAsync(Browser browser, string scope = "role", string include = "open", int? limit = null)
    {
        var response = await ListRawAsync(browser, scope, include, limit);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    protected static async Task<string[]> ListIdsAsync(Browser browser, string scope = "role", string include = "open") =>
        Items(await ListOkAsync(browser, scope, include)).Select(i => (string)i["followUpId"]!).ToArray();

    protected static JsonNode? RowOf(JsonNode list, Guid followUpId) =>
        Items(list).SingleOrDefault(i => (string)i["followUpId"]! == followUpId.ToString());

    protected static async Task<JsonNode> CountOkAsync(Browser browser)
    {
        var response = await browser.GetAsync($"{FollowUps}/count");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    protected static Task<HttpResponseMessage> PatientFollowUpsRawAsync(Browser browser, string patientId, string include = "") =>
        browser.GetAsync($"/api/patients/{patientId}/lab-followups{(include.Length == 0 ? "" : $"?include={include}")}");

    protected static async Task<JsonNode> PatientFollowUpsOkAsync(Browser browser, string patientId, string include = "")
    {
        var response = await PatientFollowUpsRawAsync(browser, patientId, include);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = (await JsonOf(response))!;
        Assert.Equal(patientId, (string)json["patientId"]!); // 先頭に patientId（7.0 の注）
        return json;
    }

    protected static Task<HttpResponseMessage> FollowUpDetailRawAsync(Browser browser, string patientId, Guid followUpId) =>
        browser.GetAsync($"/api/patients/{patientId}/lab-followups/{followUpId}");

    protected static async Task<JsonNode> FollowUpDetailOkAsync(Browser browser, string patientId, Guid followUpId)
    {
        var response = await FollowUpDetailRawAsync(browser, patientId, followUpId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = (await JsonOf(response))!;
        Assert.Equal(patientId, (string)json["patientId"]!);
        return json;
    }

    protected static async Task<string> StateOfAsync(Browser browser, string patientId, Guid followUpId) =>
        (string)(await FollowUpDetailOkAsync(browser, patientId, followUpId))["state"]!;

    /// <summary>本文の中の followUpId を持つ物をすべて拾う（F4）。</summary>
    protected static JsonObject[] FollowUpsIn(JsonNode? node) => node switch
    {
        JsonObject o when o.ContainsKey("followUpId") => [o, .. o.Where(kv => kv.Key != "followUpId").SelectMany(kv => FollowUpsIn(kv.Value))],
        JsonObject o => o.SelectMany(kv => FollowUpsIn(kv.Value)).ToArray(),
        JsonArray a => a.SelectMany(FollowUpsIn).ToArray(),
        _ => [],
    };

    protected static JsonObject? FollowUpIn(JsonNode? node, Guid followUpId) =>
        FollowUpsIn(node).FirstOrDefault(o => (string?)o["followUpId"] == followUpId.ToString());

    // ---------- DB ----------

    /// <summary>今の生きている結び付けの、最も新しい確認の ID。</summary>
    protected async Task<string> LatestReviewIdAsync(string reportId) =>
        ((Guid?)await ScalarAdminAsync("""
            SELECT r.id FROM orders.lab_result_review r JOIN orders.lab_result_link l ON l.tenant_id = r.tenant_id AND l.id = r.link_id
            WHERE l.report_id = @r AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)
            ORDER BY r.reviewed_at DESC LIMIT 1
            """, ("r", Guid.Parse(reportId))))?.ToString() ?? Guid.NewGuid().ToString();

    /// <summary>6.6 の1 の「値を変えた最新の訂正」。</summary>
    protected async Task<Guid?> LatestValueCorrectionIdAsync(string reportId) =>
        (Guid?)await ScalarAdminAsync("""
            SELECT id FROM orders.lab_report_correction WHERE report_id = @r AND changed_item_count + added_item_count > 0 ORDER BY revision_no DESC LIMIT 1
            """, ("r", Guid.Parse(reportId)));

    /// <summary>その報告の拒んだ訂正の子の行のうち、最も新しいもの（6.6a の5 の rejectionId）。</summary>
    protected async Task<Guid?> LatestRejectionIdAsync(string reportId) =>
        (Guid?)await ScalarAdminAsync("""
            SELECT rr.rejection_id FROM orders.lab_result_import_rejection_report rr
            JOIN orders.lab_result_import_rejection j ON j.tenant_id = rr.tenant_id AND j.id = rr.rejection_id
            WHERE rr.report_id = @r ORDER BY j.rejected_at DESC LIMIT 1
            """, ("r", Guid.Parse(reportId)));

    protected async Task<Guid> ActionIdByRequestAsync(Guid requestId) =>
        (Guid)(await ScalarAdminAsync("SELECT id FROM orders.lab_followup_action WHERE request_id = @q", ("q", requestId)))!;

    /// <summary>記録して 201 を確かめ、記録の ID を返す。</summary>
    protected async Task<Guid> RecordOkAsync(Func<Guid, Task<HttpResponseMessage>> send)
    {
        var requestId = Guid.NewGuid();
        var response = await send(requestId);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await ActionIdByRequestAsync(requestId);
    }

    protected sealed record LfRows(long FollowUps, long Actions, long Withdrawals, long CorrectionAcks, long UnlinkAcks, long BlockedAcks);

    protected async Task<LfRows> LfRowsAsync(TestTenant tenant)
    {
        async Task<long> N(string table) => await CountAsync($"SELECT count(*) FROM orders.{table} WHERE tenant_id = @t", ("t", tenant.Id));
        return new LfRows(await N("lab_followup"), await N("lab_followup_action"), await N("lab_followup_withdrawal"),
            await N("lab_followup_correction_ack"), await N("lab_followup_unlink_ack"), await N("lab_followup_blocked_ack"));
    }

    /// <summary>
    /// 6.1 の表を、DB の行だけから SQL で当てはめた状態（試験の側の写し。API の state と比べる）。
    /// 打ち消されていない＝その行を指す retraction の行がない。
    /// </summary>
    protected async Task<string> ExpectedStateAsync(Guid followUpId) =>
        (string)(await ScalarAdminAsync("""
            WITH f AS (SELECT * FROM orders.lab_followup WHERE id = @f),
            live AS (
              SELECT a.* FROM orders.lab_followup_action a, f
              WHERE a.tenant_id = f.tenant_id AND a.followup_id = f.id AND a.entry_kind IN ('attempt', 'completion')
                AND NOT EXISTS (SELECT 1 FROM orders.lab_followup_action x WHERE x.tenant_id = a.tenant_id AND x.retracts_action_id = a.id))
            SELECT CASE
              WHEN EXISTS (SELECT 1 FROM live WHERE entry_kind = 'completion') THEN 'completed'
              WHEN EXISTS (SELECT 1 FROM orders.lab_followup_withdrawal w, f WHERE w.tenant_id = f.tenant_id AND w.followup_id = f.id) THEN 'withdrawn'
              WHEN EXISTS (SELECT 1 FROM orders.lab_result_unlink u, f WHERE u.tenant_id = f.tenant_id AND u.link_id = f.link_id) THEN 'stopped_by_unlink'
              WHEN (SELECT result FROM live WHERE entry_kind = 'attempt' ORDER BY occurred_at DESC, recorded_at DESC LIMIT 1) IN ('not_reached', 'message_left', 'wrong_number') THEN 'unreached'
              ELSE 'pending' END
            """, ("f", followUpId)))!;

    /// <summary>報告の今の値の文字（値の漏れを生の本文で探すため）。</summary>
    protected async Task<string[]> ValueTextsAsync(string reportId) =>
        ((string?)await ScalarAdminAsync("SELECT string_agg(DISTINCT value_text, ',') FROM orders.lab_result WHERE report_id = @r", ("r", Guid.Parse(reportId))) ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries);

    protected async Task<string[]> AllResultIdsAsync(string reportId) =>
        ((string?)await ScalarAdminAsync("SELECT string_agg(id::text, ',') FROM orders.lab_result WHERE report_id = @r", ("r", Guid.Parse(reportId))) ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries);

    protected static async Task<string> RawAsync(HttpResponseMessage response) => await response.Content.ReadAsStringAsync(Ct);

    protected async Task<long> LfAuditCountAsync(TestTenant tenant, string action, string outcome = "succeeded") =>
        await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = @a AND outcome = @o",
            ("t", tenant.Id), ("a", action), ("o", outcome));

    /// <summary>受付の診療日を days 日だけ過去にずらす（encounter-not-today を作る。#422 の HZ108 と同じ手）。</summary>
    protected async Task ShiftEncounterDateAsync(string encounterId, int days) =>
        Assert.Equal(1L, Convert.ToInt64(await ScalarAdminAsync(
            "WITH u AS (UPDATE reception.encounter SET service_date = service_date - @d WHERE id = @i RETURNING 1) SELECT count(*) FROM u",
            ("d", days), ("i", Guid.Parse(encounterId))), CultureInfo.InvariantCulture));

    /// <summary>生きている結び付けを医事職員が取り消す。</summary>
    protected async Task UnlinkLiveAsync(LfCtx f, string reportId, string patientId) =>
        AssertSuccess(await UnlinkAsync(f.Clerk, reportId, await LiveLinkNoAsync(reportId), patientId));

    /// <summary>取り消した報告を別の患者に手で結び付け直す（理由つき）。</summary>
    protected async Task RelinkAsync(LfCtx f, string reportId, string patientId)
    {
        var next = (int)await CountAsync("SELECT count(*) FROM orders.lab_result_link WHERE report_id = @r", ("r", Guid.Parse(reportId))) + 1;
        AssertSuccess(await LinkSeeingUnlinksAsync(f.Clerk, reportId, patientId, await DemographicsVersionOfAsync(f.Clerk, patientId), next, null, f.V.DoctorAId, reason: "検査会社に確かめた"));
    }
}
