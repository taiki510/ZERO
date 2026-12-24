using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 検査結果の表示と医師の確認（#534、M3-05、リスクA）の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた。
/// 設計は docs/specs/lab-results-review.md（5節の表、6節の規則、7節の API、8節の監査、9節、10.1 の LV-1〜LV-23）と ADR-0050。
/// Orders の型は参照せず、HTTP の形と DB の表（設計メモ 5節の名前）だけを使う（実装前でも全体がコンパイルできるように）。
///
/// 設計メモが決めていなくて推測した点（食い違えば、試験か設計メモのどちらかを直す。合わせ込みはこのファイルだけで済むようにした）：
/// V1 確認の状態の符号（7.1 の reports[]・7.3 の行）は項目 reviewState に入り、未確認＝"pending"、未確認（訂正あり）＝"pending-corrected"、確認済み＝"reviewed"。
///    状態の符号に頼らずに済む確かめ（一覧に出るか、DB の確認の行）を主にし、符号はこの3つの定数だけで照らす。
/// V2 7.1 の系列は series[]、点は series[].points[]、各点は 6.3 の項目名（resultId・versionNumber・reportId・valueText・valueNumeric・referenceComparison・labFlag・correctionState・blockedCorrection）。
///    報告は reports[]（reportId・reviewState・correctionState・blockedCorrection・hasOutOfReference、結び付けは link{linkNo,method,differingFields}）。
/// V3 7.3 の行は items[]（reportId と「患者を見分ける組」の各欄、pendingSince（ISO 8601 の時刻）・pendingDays・overdue・reviewerActive・blockedCorrection）。
///    取消の知らせ unlinkNotices[] は reportId・linkNo、取り込めていない訂正の知らせ blockedCorrectionNotices[] は reportId・rejectionId を持つ
///    （linkNo・rejectionId は既読の API の道に要る ID。設計メモ 6.7・6.10 の3 に書かれていない抜けとして #534 に申し送られている。PR #835 のコードのレビュー）。
/// V4 確認（7.5）の 201 の本文は reviewId・reviewedBy（職員 ID の文字）・reviewedAt。確認した医師と日時は DB の確認の行で照らす（本文の名前に頼りすぎない）。
/// V5 確認の本文の resultIds は「報告の今の値の ID」。試験では DB の今の版から作る（画面は 7.2 の応答から取る。LS-3 は画面の試験の約束）。linkNo も DB の生きている結び付けから取る。
/// V6 409・403・404 の type は「urn:zero:problem:&lt;符号&gt;」（#533 と同じ）。403 の符号は問わず状態だけを照らす（not-reviewer だけは符号まで照らす）。
/// V7 時系列は GET /api/record-history/{patientId}（#532 の G3 と同じ口）。項目の形は決まっていないので、報告 ID の文字が本文に出るかで見る。
/// V8 設定は PUT /api/settings/orders.lab_review.highlight_after_days（本文 { value, useDefault, expectedRevision, reason }。管理者）。
/// V9 結び付けの日時（pendingSince の元）を過去にずらすときは、管理用の接続で session_replication_role = replica にして追記だけのトリガーを止める（Issue345 と同じ手）。
/// </summary>
public abstract class Issue534LabReviewTestBase : Issue533LabResultTestBase
{
    protected const string Pending = "pending";
    protected const string PendingCorrected = "pending-corrected";
    protected const string Reviewed = "reviewed";
    protected const string HighlightKey = "orders.lab_review.highlight_after_days";
    protected const string PendingApi = "/api/lab-reviews/pending";

    /// <summary>#533 の準備に、2人目の医師（医師B）・看護師・管理栄養士・管理者を足したもの。医師A は c.S.Physician（指示の書き手＝確認する医師）。</summary>
    protected sealed record LvCtx(LrCtx C, Browser DoctorB, TestStaff DoctorBStaff, Browser Nurse, Browser Dietitian, Browser Admin, TestStaff AdminStaff)
    {
        public Setup S => C.S;
        public Browser DoctorA => C.S.Physician;
        public Guid DoctorAId => C.S.PhysicianStaff.StaffId;
    }

    protected async Task<LvCtx> LvSetupAsync(string tenantCode = "kakuu-01", string tenantName = "架空第一クリニック")
    {
        var c = await LrSetupAsync(tenantCode, tenantName);
        var (doctorB, doctorBStaff) = await StaffOfAsync(c.S.Tenant, Role.Physician, 41);
        var (nurse, _) = await StaffOfAsync(c.S.Tenant, Role.Nurse, 42);
        var (dietitian, _) = await StaffOfAsync(c.S.Tenant, Role.Dietitian, 43);
        var (admin, adminStaff) = await StaffOfAsync(c.S.Tenant, Role.Admin, 44);
        return new LvCtx(c, doctorB, doctorBStaff, nurse, dietitian, admin, adminStaff);
    }

    private int _batch;

    /// <summary>ファイルごとに別の送付番号を付ける（同じ中身のファイルは「取り込み済み」になるため）。</summary>
    protected byte[] Batch(params string[] rows) => File(rows, batch: $"B-{534_000 + Interlocked.Increment(ref _batch)}");

    /// <summary>P1（person=1）か P1'（person=2）の指示に自動で結び付く2項目（HbA1c・空腹時血糖）の報告の行。値と報告日を変えて訂正を作る。</summary>
    protected static string[] TwoItems(LrCtx c, string accession, int person = 1, string hba1c = "7.40", string fpg = "130", string? reported = null, string? collected = null,
        string hba1cFlag = "H", string? number = null, bool viaOrder = true)
    {
        var order = viaOrder ? (person == 1 ? c.O1 : c.O2) : "";
        var no = number ?? (viaOrder ? (person == 1 ? c.N1 : c.N2) : "");
        return
        [
            R(accession, order, no, c.Today, person: person, item: "HBA1C", itemName: "HbA1c", value: hba1c, unit: "%", low: "4.6", high: "6.2", flag: hba1cFlag, reported: reported, collected: collected),
            R(accession, order, no, c.Today, person: person, item: "FPG", itemName: "空腹時血糖", value: fpg, unit: "mg/dL", low: "70", high: "109", flag: "", reported: reported, collected: collected),
        ];
    }

    /// <summary>
    /// 自動で結び付いた2項目の報告を1件作り、報告 ID を返す。同じ患者の前の報告の結び付けがその場面で取り消されているときは、
    /// 自動では結び付かない（#1133。同じ採取日・同じ指示）ので、同じ指示に手で結び付ける。取消が1件もなければ、自動で結び付いたことを今までどおり確かめる。
    /// </summary>
    protected async Task<string> LinkedReportAsync(LvCtx v, string accession, int person = 1)
    {
        var body = await ImportOkAsync(v.S.Clerk, Batch(TwoItems(v.C, accession, person)));
        var reportId = await ReportIdAsync(v.C, accession);
        var patient = person == 1 ? v.C.P1 : v.C.P2;
        var undone = await CountAsync("""
            SELECT count(*) FROM orders.lab_result_unlink u JOIN orders.lab_result_link l ON l.tenant_id = u.tenant_id AND l.id = u.link_id
            WHERE l.patient_id = @p AND l.report_id <> @r
            """, ("p", Guid.Parse(patient)), ("r", Guid.Parse(reportId)));
        if (undone > 0 && (int)body["linkedCount"]! == 0)
            AssertSuccess(await LinkSeeingUnlinksAsync(v.S.Clerk, reportId, patient, await DemographicsVersionOfAsync(v.S.Clerk, patient), labOrderId: person == 1 ? v.C.O1 : v.C.O2));
        else
            Assert.Equal(1, (int)body["linkedCount"]!);
        return reportId;
    }

    /// <summary>
    /// 昨日の採取・昨日の報告日の2項目の報告を、指示なしで手で P{person} に結び付ける（確認する医師は医師A）。
    /// 報告日を今日にした「再報告」・訂正を作れるようにするため（報告日は取り込む日より後にできない。取り込みメモ 4.3 の10）。
    /// 指示の識別子と患者番号が空で、ほかの欄が一致するので理由は要らない（#533 の LR-6）。
    /// </summary>
    protected async Task<string> ManualLinkedReportAsync(LvCtx v, string accession, int person = 1)
    {
        var yesterday = Yesterday(v.C);
        await ImportOkAsync(v.S.Clerk, Batch(TwoItems(v.C, accession, person, collected: yesterday, reported: yesterday, viaOrder: false)));
        var reportId = await ReportIdAsync(v.C, accession);
        var patient = person == 1 ? v.C.P1 : v.C.P2;
        AssertSuccess(await LinkSeeingUnlinksAsync(v.S.Clerk, reportId, patient, await DemographicsVersionOfAsync(v.S.Clerk, patient), reviewer: v.S.PhysicianStaff.StaffId));
        return reportId;
    }

    protected static string Yesterday(LrCtx c) =>
        DateOnly.ParseExact(c.Today, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ---------- API ----------

    protected static Task<HttpResponseMessage> LabResultsAsync(Browser browser, string patientId, string query = "") =>
        browser.GetAsync($"/api/patients/{patientId}/lab-results{query}");

    protected static async Task<JsonNode> LabResultsOkAsync(Browser browser, string patientId, string query = "")
    {
        var response = await LabResultsAsync(browser, patientId, query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = (await JsonOf(response))!;
        Assert.Equal(patientId, (string)json["patientId"]!); // 応答の先頭に patientId（共通の【患者の照合】の読み出し側）
        return json;
    }

    protected static Task<HttpResponseMessage> DetailAsync(Browser browser, string reportId) => browser.GetAsync($"{Reports}/{reportId}");

    protected static async Task<JsonNode> DetailOkAsync(Browser browser, string reportId)
    {
        var response = await DetailAsync(browser, reportId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    protected static Task<HttpResponseMessage> PendingRawAsync(Browser browser, string scope = "mine", int? limit = null) =>
        browser.GetAsync($"{PendingApi}?scope={scope}{(limit is null ? "" : string.Create(CultureInfo.InvariantCulture, $"&limit={limit}"))}");

    protected static async Task<JsonNode> PendingOkAsync(Browser browser, string scope = "mine", int? limit = null)
    {
        var response = await PendingRawAsync(browser, scope, limit);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    protected static async Task<string[]> PendingReportIdsAsync(Browser browser, string scope = "mine") =>
        Items(await PendingOkAsync(browser, scope)).Select(i => (string)i["reportId"]!).ToArray();

    protected static async Task<JsonNode> PendingCountOkAsync(Browser browser)
    {
        var response = await browser.GetAsync($"{PendingApi}/count");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    protected static JsonNode[] Items(JsonNode list, string name = "items") => (list[name] as JsonArray ?? []).Select(n => n!).ToArray();

    protected static JsonNode? ReportOf(JsonNode labResults, string reportId) =>
        Items(labResults, "reports").SingleOrDefault(r => (string)r["reportId"]! == reportId);

    /// <summary>7.1 の全系列の点を並べる。</summary>
    protected static JsonNode[] PointsOf(JsonNode labResults) =>
        Items(labResults, "series").SelectMany(s => Items(s, "points")).ToArray();

    protected static Task<HttpResponseMessage> ReviewAsync(Browser browser, string reportId, string patientId, int linkNo, IEnumerable<string> resultIds, Guid? requestId = null) =>
        browser.PostAsync($"{Reports}/{reportId}/reviews", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["linkNo"] = linkNo,
            ["resultIds"] = new JsonArray(resultIds.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
        });

    /// <summary>画面が今の値を出した状態（V5）で確認を送る。</summary>
    protected async Task<HttpResponseMessage> ReviewCurrentAsync(Browser browser, string reportId, string patientId, Guid? requestId = null) =>
        await ReviewAsync(browser, reportId, patientId, await LiveLinkNoAsync(reportId), await CurrentResultIdsAsync(reportId), requestId);

    protected async Task ReviewCurrentOkAsync(Browser browser, string reportId, string patientId)
    {
        var response = await ReviewCurrentAsync(browser, reportId, patientId);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    protected static Task<HttpResponseMessage> UnlinkAckAsync(Browser browser, string reportId, int linkNo, string patientId, Guid? requestId = null) =>
        browser.PostAsync($"{Reports}/{reportId}/links/{linkNo}/unlink-notices/ack", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
        });

    protected static Task<HttpResponseMessage> BlockedAckAsync(Browser browser, string reportId, string rejectionId, string patientId, Guid? requestId = null) =>
        browser.PostAsync($"{Reports}/{reportId}/blocked-corrections/{rejectionId}/ack", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
        });

    protected static Task<HttpResponseMessage> SetHighlightDaysAsync(Browser admin, int days) =>
        admin.SendAsync(HttpMethod.Put, AuthzApi.Setting(HighlightKey), new { value = days, useDefault = false, expectedRevision = 0, reason = "試験のため" });

    protected static Task<HttpResponseMessage> HistoryRawAsync(Browser browser, string patientId, string query = "") =>
        browser.GetAsync($"/api/record-history/{patientId}{query}");

    // ---------- DB ----------

    /// <summary>報告の今の値（項目ごとの最大の版）の ID。</summary>
    protected async Task<string[]> CurrentResultIdsAsync(string reportId)
    {
        var text = (string?)await ScalarAdminAsync("""
            SELECT string_agg(id::text, ',' ORDER BY item_code) FROM (
              SELECT DISTINCT ON (item_code) id, item_code FROM orders.lab_result WHERE report_id = @r ORDER BY item_code, version_number DESC) x
            """, ("r", Guid.Parse(reportId)));
        return (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
    }

    protected async Task<string> ResultIdAsync(string reportId, string itemCode, int version) =>
        ((Guid)(await ScalarAdminAsync("SELECT id FROM orders.lab_result WHERE report_id = @r AND item_code = @i AND version_number = @v",
            ("r", Guid.Parse(reportId)), ("i", itemCode), ("v", version)))!).ToString();

    protected async Task<int> LiveLinkNoAsync(string reportId) =>
        Convert.ToInt32(await ScalarAdminAsync("""
            SELECT l.link_no FROM orders.lab_result_link l
            WHERE l.report_id = @r AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)
            """, ("r", Guid.Parse(reportId))) ?? 0, CultureInfo.InvariantCulture);

    protected async Task<Guid> LiveLinkIdAsync(string reportId) =>
        (Guid)(await ScalarAdminAsync("""
            SELECT l.id FROM orders.lab_result_link l
            WHERE l.report_id = @r AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)
            """, ("r", Guid.Parse(reportId))))!;

    protected sealed record ReviewRows(long Reviews, long Items, long UnlinkAcks, long BlockedAcks, long Corrections, long Results, long RejectionReports);

    protected async Task<ReviewRows> ReviewRowsAsync(TestTenant tenant)
    {
        async Task<long> N(string table) => await CountAsync($"SELECT count(*) FROM orders.{table} WHERE tenant_id = @t", ("t", tenant.Id));
        return new ReviewRows(await N("lab_result_review"), await N("lab_result_review_item"), await N("lab_result_unlink_ack"), await N("lab_result_blocked_correction_ack"),
            await N("lab_report_correction"), await N("lab_result"), await N("lab_result_import_rejection_report"));
    }

    /// <summary>値の表の指紋（確認しても値が変わらないこと。REQ-604 の4）。</summary>
    protected async Task<string> ResultsFingerprintAsync(string reportId) =>
        (string?)await ScalarAdminAsync("""
            SELECT string_agg(to_jsonb(x)::text, '|' ORDER BY x.item_code, x.version_number) FROM orders.lab_result x WHERE x.report_id = @r
            """, ("r", Guid.Parse(reportId))) ?? "";

    /// <summary>結び付けの日時を days 日だけ過去へずらす（V9。pendingSince の境界を作る）。</summary>
    protected async Task ShiftLinkedAtAsync(string reportId, int daysBack)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var replica = new NpgsqlCommand("SET LOCAL session_replication_role = replica", connection, tx))
        {
            await replica.ExecuteNonQueryAsync(Ct);
        }

        await using (var update = new NpgsqlCommand("UPDATE orders.lab_result_link SET linked_at = linked_at - make_interval(days => @d) WHERE report_id = @r", connection, tx))
        {
            update.Parameters.AddWithValue("d", daysBack);
            update.Parameters.AddWithValue("r", Guid.Parse(reportId));
            Assert.Equal(1, await update.ExecuteNonQueryAsync(Ct));
        }

        await tx.CommitAsync(Ct);
    }

    protected static void AssertStatusIn(HttpResponseMessage response, params HttpStatusCode[] allowed) =>
        Assert.True(allowed.Contains(response.StatusCode), $"{(int)response.StatusCode} は {string.Join("・", allowed.Select(a => (int)a))} のどれでもない");
}
