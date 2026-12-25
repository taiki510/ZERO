using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 確定した記録の訂正・取消・下書きの破棄・書き直し・版の閲覧（#422、リスクA）の受入試験の共通部分。実装より先に、実装者とは別に qa が書いた。
/// 設計メモ：docs/specs/record-corrections.md（PR #441。5〜9節・12.1）、ADR-0037。危険事象：docs/requirements/hazards.md の HZ-101・103・104・105・108・111。
/// API の形は設計メモ 7節のとおり。設計メモが決めていなくて推測した点（実装のときに食い違えば、設計メモか試験のどちらかを直す。PR 本文にも挙げた）：
/// (1) 書き直しの候補（GET /api/records/rewrite-sources）の応答の配列名は items。応答は {encounterId, patientId, items}、行の患者は patient{patientNumber,name,birthDate} だけ（内部の患者 ID は返さない。7.1）。
/// (2) 版の一覧（7.3）の書き手・確定した職員は {staffId, displayName}（#245 の一覧の author と同じ形）。voiding は {voidedBy{staffId,displayName}, voidedAt, reason}。rewriteOf は {recordId}。
/// (3) 受付ごとの記録の一覧（7.2）の myDrafts の行は attemptNumber・rewriteOf を返す（7.1・7.2、PR #446 の16節）。破棄の本文の attemptNumber は、筋書きで分かっている値か myDrafts の値を送る。
/// (4) 過去の記録の一覧（GET /api/record-history/{patientId}。#424、PR #437 で入る）の取消の条件は ?includeVoided=true。行の voiding・rewriteOf は版の一覧と同じ形。
/// (5) 問題の本文の種類は urn:zero:problem:&lt;符号&gt;（visit-flow.md 7節）。
/// 実装の PR で Status=Pending を外す。
/// </summary>
public abstract class Issue422TestBase : RecordsTestBase
{
    protected const string Hist = "/api/record-history";

    protected static string Problem(string code) => $"urn:zero:problem:{code}";

    protected static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(status == response.StatusCode, $"期待 {(int)status} {code}、実際 {(int)response.StatusCode}: {body}");
        Assert.Equal(Problem(code), (string?)JsonNode.Parse(body)?["type"] ?? "");
    }

    // ---------- 準備 ----------

    /// <summary>確定した記録1件（版1）。</summary>
    protected sealed record Finalized(Setup S, string PatientId, string EncounterId, string RecordId, string VersionId);

    /// <summary>受付を作り、医師が記録を書いて確定する（版1）。受付は「診察終了」になる。</summary>
    protected static async Task<(string EncounterId, string RecordId, string VersionId)> FinalizedRecordOnNewEncounterAsync(
        Setup s, string patientId, string text = "架空の訴え", Guid? department = null)
    {
        var encounterId = await CreateOkAsync(s.Clerk, CreateBody(patientId, s, department));
        var (recordId, versionId) = await FinalizedRecordAsync(s.Physician, encounterId, patientId, text);
        return (encounterId, recordId, versionId);
    }

    /// <summary>既にある受付に、医師が記録を書いて確定する（版1）。</summary>
    protected static async Task<(string RecordId, string VersionId)> FinalizedRecordAsync(Browser physician, string encounterId, string patientId, string text = "架空の訴え",
        string o = "架空の所見", string a = "架空の評価", string p = "架空の計画")
    {
        var (recordId, revision) = await CreateDraftOkAsync(physician, encounterId, patientId);
        revision = await SaveOkAsync(physician, recordId, patientId, encounterId, revision, text, o, a, p);
        var response = await FinalizeAsync(physician, recordId, patientId, encounterId, revision);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (recordId, (string)(await JsonOf(response))!["versionId"]!);
    }

    /// <summary>1人の患者と受付、確定した記録1件まで用意する。</summary>
    protected async Task<Finalized> OneFinalizedAsync(string text = "架空の訴え")
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var (encounterId, recordId, versionId) = await FinalizedRecordOnNewEncounterAsync(s, patient.Id, text);
        return new Finalized(s, patient.Id, encounterId, recordId, versionId);
    }

    /// <summary>同じ医療機関の2人目の医師（書き手でない医師）。</summary>
    protected async Task<(Browser Browser, TestStaff Staff)> SecondPhysicianAsync(Setup s) =>
        await LoginStaffAsync(s.Tenant, "test-user-12", "架空 医師二", Role.Physician);

    // ---------- 訂正（6.1・6.2） ----------

    protected static Task<HttpResponseMessage> StartCorrectionAsync(Browser browser, string recordId, string patientId, string encounterId, string baseVersionId, Guid? requestId = null) =>
        browser.PostAsync($"{Rec}/{recordId}/corrections", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["baseVersionId"] = baseVersionId,
        });

    /// <summary>訂正の下書きを作り、版の番号と revision を返す。</summary>
    protected static async Task<(int VersionNumber, int Revision)> StartCorrectionOkAsync(Browser browser, string recordId, string patientId, string encounterId, string baseVersionId)
    {
        var response = await StartCorrectionAsync(browser, recordId, patientId, encounterId, baseVersionId);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"訂正の作成が {(int)response.StatusCode}: {body}");
        var json = JsonNode.Parse(body)!;
        Assert.Equal(recordId, (string)json["recordId"]!);
        return ((int)json["versionNumber"]!, (int)json["revision"]!);
    }

    /// <summary>訂正の下書きの保存の本文（今の保存の本文 + correctionReason）。名指しする下書きは、最初の訂正（第2版の試み1）が既定（#1183）。clinicalAt は受付時刻（覚えていなければ DB から読む）。</summary>
    protected async Task<JsonObject> CorrectionSaveBodyAsync(string patientId, string encounterId, int expectedRevision, string? reason,
        string s = "訂正した訴え", string o = "架空の所見", string a = "架空の評価", string p = "架空の計画", DateTimeOffset? clinicalAt = null,
        int versionNumber = 2, int attemptNumber = 1)
    {
        var at = clinicalAt ?? await AcceptedAtInDbAsync(encounterId);
        var body = SaveBody(patientId, encounterId, expectedRevision, s, o, a, p, at, versionNumber, attemptNumber);
        body["correctionReason"] = reason;
        return body;
    }

    protected async Task<int> SaveCorrectionOkAsync(Browser browser, string recordId, string patientId, string encounterId, int expectedRevision, string reason,
        string s = "訂正した訴え", int versionNumber = 2, int attemptNumber = 1)
    {
        var response = await SaveAsync(browser, recordId, await CorrectionSaveBodyAsync(patientId, encounterId, expectedRevision, reason, s,
            versionNumber: versionNumber, attemptNumber: attemptNumber));
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"訂正の保存が {(int)response.StatusCode}: {body}");
        return (int)JsonNode.Parse(body)!["revision"]!;
    }

    /// <summary>訂正を作って理由と中身を保存し、確定して新しい版の ID を返す。前にやめた訂正があれば attemptNumber を渡す（#1183）。</summary>
    protected async Task<string> CorrectOkAsync(Browser browser, string recordId, string patientId, string encounterId, string baseVersionId,
        string reason = "架空の理由：数値の誤記", string s = "訂正した訴え", int attemptNumber = 1)
    {
        var (versionNumber, revision) = await StartCorrectionOkAsync(browser, recordId, patientId, encounterId, baseVersionId);
        revision = await SaveCorrectionOkAsync(browser, recordId, patientId, encounterId, revision, reason, s, versionNumber, attemptNumber);
        var response = await FinalizeAsync(browser, recordId, patientId, encounterId, revision, versionNumber: versionNumber, attemptNumber: attemptNumber);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"訂正の確定が {(int)response.StatusCode}: {body}");
        return (string)JsonNode.Parse(body)!["versionId"]!;
    }

    /// <summary>訂正を作り、4欄と診療の日時を全部変えて確定し、新しい版の ID を返す（最新の版の写しを確かめる試験用）。</summary>
    protected async Task<string> CorrectAllFieldsOkAsync(Browser browser, string recordId, string patientId, string encounterId, string baseVersionId,
        string reason, string s, string o, string a, string p, DateTimeOffset clinicalAt)
    {
        var (versionNumber, revision) = await StartCorrectionOkAsync(browser, recordId, patientId, encounterId, baseVersionId);
        var save = await SaveAsync(browser, recordId, await CorrectionSaveBodyAsync(patientId, encounterId, revision, reason, s, o, a, p, clinicalAt, versionNumber));
        var saved = await save.Content.ReadAsStringAsync(Ct);
        Assert.True(save.StatusCode == HttpStatusCode.OK, $"訂正の保存が {(int)save.StatusCode}: {saved}");
        revision = (int)JsonNode.Parse(saved)!["revision"]!;
        var response = await FinalizeAsync(browser, recordId, patientId, encounterId, revision, versionNumber: versionNumber);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"訂正の確定が {(int)response.StatusCode}: {body}");
        return (string)JsonNode.Parse(body)!["versionId"]!;
    }

    // ---------- 取消（6.3） ----------

    protected static Task<HttpResponseMessage> VoidAsync(Browser browser, string recordId, string patientId, string encounterId, string versionId, string? reason,
        Guid? requestId = null) =>
        browser.PostAsync($"{Rec}/{recordId}/void", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["versionId"] = versionId,
            ["reason"] = reason,
        });

    protected static async Task<JsonNode> VoidOkAsync(Browser browser, string recordId, string patientId, string encounterId, string versionId,
        string reason = "架空の理由：別の患者の受付に書いた")
    {
        var response = await VoidAsync(browser, recordId, patientId, encounterId, versionId, reason);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"取消が {(int)response.StatusCode}: {body}");
        return JsonNode.Parse(body)!;
    }

    // ---------- 破棄（6.5） ----------

    protected static Task<HttpResponseMessage> DiscardAsync(Browser browser, string recordId, string patientId, string encounterId, int versionNumber, int attemptNumber,
        int expectedRevision, string? reason) =>
        browser.PostAsync($"{Rec}/{recordId}/discard", new JsonObject
        {
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["versionNumber"] = versionNumber,
            ["attemptNumber"] = attemptNumber,
            ["expectedRevision"] = expectedRevision,
            ["reason"] = reason,
        });

    protected static async Task<JsonNode> DiscardOkAsync(Browser browser, string recordId, string patientId, string encounterId, int versionNumber, int attemptNumber,
        int expectedRevision, string reason = "架空の理由：誤った受付で書き始めた")
    {
        var response = await DiscardAsync(browser, recordId, patientId, encounterId, versionNumber, attemptNumber, expectedRevision, reason);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"破棄が {(int)response.StatusCode}: {body}");
        return JsonNode.Parse(body)!;
    }

    // ---------- 書き直し（6.4） ----------

    protected static Task<HttpResponseMessage> RewriteAsync(Browser browser, string encounterId, string patientId, string rewriteOfRecordId, Guid? requestId = null) =>
        browser.PostAsync($"{Enc}/{encounterId}/records", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["recordType"] = "physician_soap",
            ["rewriteOfRecordId"] = rewriteOfRecordId,
        });

    protected static async Task<(string RecordId, int Revision)> RewriteOkAsync(Browser browser, string encounterId, string patientId, string rewriteOfRecordId)
    {
        var response = await RewriteAsync(browser, encounterId, patientId, rewriteOfRecordId);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"書き直しが {(int)response.StatusCode}: {body}");
        var json = JsonNode.Parse(body)!;
        return ((string)json["recordId"]!, (int)json["revision"]!);
    }

    protected static Task<HttpResponseMessage> RewriteSourcesAsync(Browser browser, string encounterId) =>
        browser.GetAsync($"{Rec}/rewrite-sources?encounterId={encounterId}");

    /// <summary>書き直しの候補の記録IDの一覧（推測(1)：配列名は items）。</summary>
    protected static async Task<string[]> RewriteSourceIdsAsync(Browser browser, string encounterId)
    {
        var response = await RewriteSourcesAsync(browser, encounterId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!["items"]!.AsArray().Select(r => (string)r!["recordId"]!).ToArray();
    }

    // ---------- 版の閲覧（7.3）と過去の記録（7.4） ----------

    protected static Task<HttpResponseMessage> VersionsAsync(Browser browser, string recordId) => browser.GetAsync($"{Rec}/{recordId}/versions");

    protected static async Task<JsonNode> VersionsOkAsync(Browser browser, string recordId)
    {
        var response = await VersionsAsync(browser, recordId);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"版の一覧が {(int)response.StatusCode}: {body}");
        return JsonNode.Parse(body)!;
    }

    protected static Task<HttpResponseMessage> VersionAsync(Browser browser, string recordId, string versionId) =>
        browser.GetAsync($"{Rec}/{recordId}/versions/{versionId}");

    protected static Task<HttpResponseMessage> HistoryAsync(Browser browser, string patientId, string query = "") => browser.GetAsync($"{Hist}/{patientId}{query}");

    protected static async Task<JsonNode> HistoryOkAsync(Browser browser, string patientId, string query = "")
    {
        var response = await HistoryAsync(browser, patientId, query);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"過去の記録が {(int)response.StatusCode}: {body}");
        return JsonNode.Parse(body)!;
    }

    // ---------- DB を読む（管理用の接続。行単位のセキュリティを越える） ----------

    protected async Task<DateTimeOffset> AcceptedAtInDbAsync(string encounterId) =>
        (DateTimeOffset)(DateTime)(await ScalarAdminAsync("SELECT accepted_at FROM reception.encounter WHERE id = @i", ("i", Guid.Parse(encounterId))))!;

    protected async Task<long> CountAdminAsync(string sql, params (string Name, object Value)[] parameters) =>
        Convert.ToInt64(await ScalarAdminAsync(sql, parameters), System.Globalization.CultureInfo.InvariantCulture);

    protected Task<long> CountVoidingsAsync(TestTenant tenant) =>
        CountAdminAsync("SELECT count(*) FROM records.record_voiding WHERE tenant_id = @t", ("t", tenant.Id));

    protected Task<long> CountDiscardsAsync(TestTenant tenant) =>
        CountAdminAsync("SELECT count(*) FROM records.record_draft_discard WHERE tenant_id = @t", ("t", tenant.Id));

    protected Task<long> CountDraftsAsync(TestTenant tenant) =>
        CountAdminAsync("SELECT count(*) FROM records.record_draft WHERE tenant_id = @t", ("t", tenant.Id));

    /// <summary>
    /// 記録の表（記録・下書き・版・取消・破棄）の、その医療機関の全行を全部の列で文字列にしたもの。「何も書かれない」「書き換わらない」を、行の数だけでなく中身で比べる。
    /// </summary>
    protected async Task<string> RecordTablesFingerprintAsync(TestTenant tenant)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        var parts = new List<string>();
        foreach (var table in new[] { "clinical_record", "record_draft", "record_version", "record_voiding", "record_draft_discard" })
        {
            await using var command = new NpgsqlCommand(
                $"SELECT coalesce(string_agg(row_to_json(x)::text, E'\\n' ORDER BY row_to_json(x)::text), '') FROM records.{table} x WHERE tenant_id = @t", connection);
            command.Parameters.AddWithValue("t", tenant.Id);
            parts.Add(table + ":\n" + (string)(await command.ExecuteScalarAsync(Ct))!);
        }

        return string.Join("\n", parts);
    }

    /// <summary>確定した版の行（全列）。版が書き換わらないことを、前後で比べる。</summary>
    protected async Task<string> VersionRowAsync(string versionId) =>
        (string)(await ScalarAdminAsync("SELECT row_to_json(v)::text FROM records.record_version v WHERE id = @i", ("i", Guid.Parse(versionId))))!;

    /// <summary>
    /// 拒否の記録の数（8節：書き手でない・下書きの書き手でない拒否は拒否の記録に残す）。置き場所は監査の outcome = denied か access.authorization_denial のどちらか
    /// （設計メモは「拒否の記録（denied）」とだけ書くので、両方を数える）。
    /// </summary>
    protected async Task<long> DenialsAsync(TestTenant tenant) =>
        await CountAdminAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND outcome = 'denied'", ("t", tenant.Id))
        + await CountAdminAsync("SELECT count(*) FROM access.authorization_denial");

    /// <summary>業務の監査（拒否を除く）の行の数。拒否の記録（outcome = denied）は別に数える。</summary>
    protected Task<long> CountSucceededAuditAsync(TestTenant tenant, string action) =>
        CountAdminAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = @a AND outcome <> 'denied'",
            ("t", tenant.Id), ("a", action));
}
