using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 検査結果の取り込みと照合（#533、リスクA）の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた。
/// 設計は docs/specs/lab-results-import.md（4節の形式、5節の表、6節の手順、7節の API、8節の監査、9節、10.1 の LR-1〜LR-18）と ADR-0045。
/// Orders の型・Zero.LabResultFiles の型は参照せず、HTTP の形と DB の表（設計メモ 5節の名前）だけを使う（実装前でも全体がコンパイルできるように）。
///
/// 設計メモが決めていなくて推測した点（食い違えば、試験か設計メモのどちらかを直す。合わせ込みはここだけで済むようにした）：
/// R1 409・400・403 の type は「urn:zero:problem:&lt;符号&gt;」（処方・検査の指示と同じ）。取り込みの拒否（7.2）の本文は設計メモのとおり { code, line?, field? } で、code は符号そのもの（urn にしない）。
/// R2 取り込みの 201 と 200 の本文：importId、resultRowCount・reportCount・newReportCount・linkedCount・unmatchedCount・duplicateReportCount（5.2 の列名の camelCase）。200 には alreadyImported = true。
/// R3 照合できなかった一覧（7.3）：totalCount・urgentCount と items（reportId・accessionNo・hasUrgentFlag・hasAbnormalFlag）。理由の符号は DB の lab_report.unmatched_reason で確かめる（API の項目名を推測しない）。
/// R4 手の結び付け（7.5）の成功は 200 か 201（初回と送り直しで違ってよい）。取消（7.6）も同じ。応答の本文の形は問わない（DB と一覧で確かめる）。
/// R5 報告の詳細（7.7）は、今結び付いていれば先頭に patientId。一覧の読みは「items」。取り込み時の指示の進み具合は 7.3 の finalized[].progress（検査の指示メモ）で見る。
/// R6 検査会社は、所有者の接続で orders.lab_result_source に直接入れる（管理者の API の形（7.8）は別の試験で最小限だけ確かめる）。
/// R7 結果の側の氏名・カナ・生年月日・性別は、既定では患者 Person(i) と同じ値を書く（架空　太郎／カクウ　タロウ／1980-04-01+i 日／M）。
/// R8 拒否・失敗の監査は audit.audit_entry の action で数える（8節の符号）。照合の拒否の記録（denied）は action を問わず outcome = 'denied' の増加で見る。
/// R9 部品の資源の上限（1 MiB・5,000 行・1 行 2,000 バイト・1,000 報告）は 4.1 のとおり。
/// </summary>
public abstract class Issue533LabResultTestBase : Issue532LabTestBase
{
    protected const string Imports = "/api/lab-result-imports";
    protected const string Reports = "/api/lab-reports";
    protected const string SourceCode = "LABX";

    protected sealed record LrCtx(Setup S, LabMaster M, string P1, string N1, string E1, string P2, string N2, string E2, Guid SourceId,
        string Today, string O1, string V1, string O2, string V2);

    /// <summary>DB の now() の、日本の日付（取り込む日。3.2）。</summary>
    protected async Task<string> TodayAsync() =>
        (string)(await ScalarAdminAsync("SELECT (now() AT TIME ZONE 'Asia/Tokyo')::date::text"))!;

    /// <summary>
    /// P1・P1' の2人（Person(1)・Person(2)。同じカナ）、それぞれの受付と確定した指示、検査会社 LABX を用意する。
    /// 医療機関コードは一意（ix_tenant_code）なので、同じ試験で2つ目の医療機関を作るときは別のコードを渡す（#536 の LF-13）。
    /// </summary>
    protected async Task<LrCtx> LrSetupAsync(string tenantCode = "kakuu-01", string tenantName = "架空第一クリニック")
    {
        var s = await SetUpReceptionAsync(tenantCode, tenantName);
        var m = await SeedLabMasterAsync(s.Tenant);
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s));
        var source = await SeedSourceAsync(s.Tenant, SourceCode);
        var (o1, v1) = await FinalizedLabAsync(s, m, p1.Id, e1);
        var (o2, v2) = await FinalizedLabAsync(s, m, p2.Id, e2);
        return new LrCtx(s, m, p1.Id, p1.Number, e1, p2.Id, p2.Number, e2, source, await TodayAsync(), o1, v1, o2, v2);
    }

    protected async Task<Guid> SeedSourceAsync(TestTenant tenant, string code, bool active = true)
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
            INSERT INTO orders.lab_result_source (tenant_id, id, code, name, format, active, updated_at, updated_by)
            VALUES (@t, @id, @c, '架空検査センター', 'zero-fictional-v1', @a, now(), (SELECT id FROM access.staff WHERE tenant_id = @t LIMIT 1))
            """, connection, tx))
        {
            insert.Parameters.AddWithValue("t", tenant.Id);
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("c", code);
            insert.Parameters.AddWithValue("a", active);
            await insert.ExecuteNonQueryAsync(Ct);
        }

        await tx.CommitAsync(Ct);
        return id;
    }

    // ---------- ファイルの組み立て（4節の形式 zero-fictional-v1） ----------

    /// <summary>結果の行 R（19欄）。既定は P{person} 本人の値（R7）。</summary>
    protected static string R(string accession, string orderRef, string patientNumber, string today, int person = 1,
        string item = "HBA1C", string itemName = "HbA1c", string kind = "N", string value = "7.40", string unit = "%", string low = "4.6", string high = "6.2",
        string refText = "", string flag = "", string? collected = null, string? reported = null, string? birth = null, string sex = "M",
        string name = "架空　太郎", string kana = "カクウ　タロウ") =>
        string.Join(',', "R", accession, orderRef, patientNumber, name, kana,
            birth ?? new DateOnly(1980, 4, 1).AddDays(person).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), sex,
            collected ?? today, reported ?? today, item, itemName, kind, value, unit, low, high, refText, flag);

    protected static byte[] File(string[] rows, int? trailer = null, string source = SourceCode, string batch = "B-0001", string lineEnd = "\n", bool trailerLine = true)
    {
        var sb = new StringBuilder();
        sb.Append(string.Create(CultureInfo.InvariantCulture, $"H,ZLR,1,{source},{batch},2026-12-12T09:00:00+09:00")).Append(lineEnd);
        foreach (var row in rows) sb.Append(row).Append(lineEnd);
        if (trailerLine) sb.Append(string.Create(CultureInfo.InvariantCulture, $"T,{trailer ?? rows.Length}")).Append(lineEnd);
        return new UTF8Encoding(false).GetBytes(sb.ToString());
    }

    protected sealed record ImportResult(HttpStatusCode Status, JsonNode? Body);

    protected static Task<HttpResponseMessage> ImportRawAsync(Browser browser, byte[] file, Guid? requestId = null, string fileName = "result-0001.csv")
    {
        var content = new MultipartFormDataContent();
        content.Add(new StringContent((requestId ?? Guid.NewGuid()).ToString()), "requestId");
        var part = new ByteArrayContent(file);
        part.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        content.Add(part, "file", fileName);
        return browser.SendAsync(HttpMethod.Post, Imports, content);
    }

    protected static async Task<ImportResult> ImportAsync(Browser browser, byte[] file, Guid? requestId = null)
    {
        var response = await ImportRawAsync(browser, file, requestId);
        return new ImportResult(response.StatusCode, await JsonOf(response));
    }

    protected static async Task<JsonNode> ImportOkAsync(Browser browser, byte[] file, Guid? requestId = null)
    {
        var r = await ImportAsync(browser, file, requestId);
        Assert.Equal(HttpStatusCode.Created, r.Status);
        return r.Body!;
    }

    protected static string CodeOf(ImportResult r) => (string?)r.Body?["code"] ?? "";

    // ---------- 照合できなかった一覧・結び付け ----------

    protected static async Task<JsonNode> UnmatchedAsync(Browser browser)
    {
        var response = await browser.GetAsync($"{Reports}/unmatched");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    protected async Task<string> ReportIdAsync(LrCtx c, string accession) =>
        (await ScalarAdminAsync("SELECT id::text FROM orders.lab_report WHERE tenant_id = @t AND accession_no = @a", ("t", c.S.Tenant.Id), ("a", accession)))?.ToString()
        ?? throw new InvalidOperationException($"報告 {accession} がない");

    protected async Task<string?> ReasonOfAsync(LrCtx c, string accession) =>
        (string?)await ScalarAdminAsync("SELECT unmatched_reason FROM orders.lab_report WHERE tenant_id = @t AND accession_no = @a", ("t", c.S.Tenant.Id), ("a", accession));

    protected static async Task<string> DemographicsVersionOfAsync(Browser browser, string patientId) =>
        (string)(await OpenAsync(browser, patientId))["demographicsVersion"]!["versionId"]!;

    protected static async Task<HttpResponseMessage> LinkAsync(Browser browser, string reportId, string patientId, string versionId, int expectedLinkNo = 1,
        string? labOrderId = null, Guid? reviewer = null, string? reason = null, Guid? requestId = null)
    {
        var body = new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["expectedDemographicsVersionId"] = versionId,
            ["expectedLinkNo"] = expectedLinkNo,
        };
        body["labOrderId"] = labOrderId;
        if (reviewer is not null) body["reviewerStaffId"] = reviewer.Value.ToString();
        body["reason"] = reason;
        return await browser.PostAsync($"{Reports}/{reportId}/links", body);
    }

    /// <summary>
    /// 画面と同じ手順で結び付ける（#1133）。同じ検体と見なせる別の報告の取消を知らせずに送って 409 same-specimen-unlinks-changed になったら、
    /// 並べ（7.4）を読み直し、出た取消の ID を付けて（理由がなければ書いて）1回だけ送り直す。ほかの応答はそのまま返す。
    /// 取り消した報告のある患者に、別の報告を結び付ける場面のある試験（操作の順番を入れ替える試験など）で使う。守りそのものは Issue1133 の試験が確かめる。
    /// </summary>
    protected static async Task<HttpResponseMessage> LinkSeeingUnlinksAsync(Browser browser, string reportId, string patientId, string versionId, int expectedLinkNo = 1,
        string? labOrderId = null, Guid? reviewer = null, string? reason = null, Guid? requestId = null, bool fillReason = true)
    {
        var first = await LinkAsync(browser, reportId, patientId, versionId, expectedLinkNo, labOrderId, reviewer, reason, requestId);
        if (first.StatusCode != HttpStatusCode.Conflict || await ProblemTypeAsync(first) != ProblemOf("same-specimen-unlinks-changed")) return first;
        var preview = (await JsonOf(await browser.GetAsync($"{Reports}/{reportId}/link-preview?patientId={patientId}")))!;
        var unlinks = preview["sameSpecimenUnlinks"]!.AsArray();
        Assert.NotEmpty(unlinks); // 知らせる取消がないのに 409 を返してはならない
        var body = new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["expectedDemographicsVersionId"] = versionId,
            ["expectedLinkNo"] = expectedLinkNo,
            ["labOrderId"] = labOrderId,
            ["reason"] = reason ?? (fillReason ? "前の取消を読み、検査会社に確かめた（試験）" : null),
            ["sameSpecimenUnlinkIds"] = new JsonArray(unlinks.Select(u => (JsonNode?)JsonValue.Create((string)u!["linkId"]!)).ToArray()),
        };
        if (reviewer is not null) body["reviewerStaffId"] = reviewer.Value.ToString();
        return await browser.PostAsync($"{Reports}/{reportId}/links", body);
    }

    protected static async Task<HttpResponseMessage> LinkOrderAsync(LrCtx c, string reportId, string patientId, string labOrderId, int expectedLinkNo = 1, string? reason = null, Guid? requestId = null) =>
        await LinkAsync(c.S.Clerk, reportId, patientId, await DemographicsVersionOfAsync(c.S.Clerk, patientId), expectedLinkNo, labOrderId, null, reason, requestId);

    protected static async Task<HttpResponseMessage> LinkNoOrderAsync(LrCtx c, string reportId, string patientId, int expectedLinkNo = 1, string? reason = null, Guid? requestId = null) =>
        await LinkAsync(c.S.Clerk, reportId, patientId, await DemographicsVersionOfAsync(c.S.Clerk, patientId), expectedLinkNo, null, c.S.PhysicianStaff.StaffId, reason, requestId);

    protected static Task<HttpResponseMessage> UnlinkAsync(Browser browser, string reportId, int linkNo, string patientId, string reason = "別の患者の結果だった", Guid? requestId = null) =>
        browser.PostAsync($"{Reports}/{reportId}/links/{linkNo}/unlink", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["reason"] = reason,
        });

    protected static void AssertSuccess(HttpResponseMessage response) =>
        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"成功のはずが {(int)response.StatusCode}");

    protected static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(ProblemOf(code), await ProblemTypeAsync(response));
    }

    // ---------- DB を数える ----------

    protected sealed record Rows(long Imports, long Reports, long Results, long Links, long Unlinks);

    protected async Task<Rows> RowsAsync(TestTenant tenant)
    {
        async Task<long> N(string table) => await CountAsync($"SELECT count(*) FROM orders.{table} WHERE tenant_id = @t", ("t", tenant.Id));
        return new Rows(await N("lab_result_import"), await N("lab_report"), await N("lab_result"), await N("lab_result_link"), await N("lab_result_unlink"));
    }

    protected async Task<long> AuditCountAsync(TestTenant tenant, string action) =>
        await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = @a", ("t", tenant.Id), ("a", action));

    protected async Task<long> DeniedCountAsync(TestTenant tenant) =>
        await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND outcome = 'denied'", ("t", tenant.Id));

    /// <summary>
    /// 表の行のうち、氏名・値・ファイルの名前を書きうる列の値を、空白で区切って1つの文字列にする（「入っていない」ことを部分一致で確かめるため）。
    /// 時刻（timestamp・timestamptz）、UUID、bytea の列は外す。これらの列は文字の値を持てず、その文字の形（時刻の小数の秒、16進の並び）が
    /// 確かめたい値（8.15、1e3 など）と偶然重なって、取り込みが正しくても落ちた（行の全体を ::text にしていたとき。#726）。
    /// 外す列は型で選ぶので、後から足した文字・数・JSON の列は自動で確かめる対象に入る。
    /// <paramref name="table"/> と <paramref name="where"/> は試験に書いた定数だけを渡す（行の別名は x）。
    /// </summary>
    protected async Task<string> ValueColumnsTextAsync(string table, string where, params (string Name, object Value)[] parameters) =>
        (string?)await ScalarAdminAsync($"""
            SELECT coalesce(string_agg(j.value, ' '), '')
            FROM {table} x
            CROSS JOIN LATERAL jsonb_each_text(to_jsonb(x)) j
            WHERE ({where})
              AND j.key NOT IN (
                SELECT a.attname FROM pg_attribute a
                WHERE a.attrelid = '{table}'::regclass AND a.attnum > 0 AND NOT a.attisdropped
                  AND a.atttypid IN ('timestamp'::regtype, 'timestamptz'::regtype, 'uuid'::regtype, 'bytea'::regtype))
            """, parameters) ?? "";

    /// <summary>生きている結び付け（取消のないもの）の数。</summary>
    protected async Task<long> LiveLinksAsync(TestTenant tenant, string? reportId = null) =>
        await CountAsync("""
            SELECT count(*) FROM orders.lab_result_link l
            WHERE l.tenant_id = @t AND (@r::uuid IS NULL OR l.report_id = @r::uuid)
              AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)
            """, ("t", tenant.Id), ("r", reportId is null ? DBNull.Value : Guid.Parse(reportId)));

    protected static async Task<string> ProgressOfAsync(Browser browser, string encounterId, string labOrderId)
    {
        var list = await ListLabOkAsync(browser, encounterId);
        var row = list["finalized"]!.AsArray().First(o => (string)o!["labOrderId"]! == labOrderId)!;
        return (string)row["progress"]!;
    }
}
