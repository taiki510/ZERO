using System.Net;
using System.Text.Json.Nodes;

using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 確定した記録への追記（#548、M3-19、リスクA。REQ-322）の受入試験の共通部分。実装より先に、実装者とは別に qa が書いた。実装前に書いた受入テスト（実装は #548 の実装の PR。Pending を外した）。
/// 設計メモ：docs/specs/record-addenda.md（PR #648。6節の手順、7節の API、11.1 の試験の一覧）。危険事象：11.4 の案（番号は実装の PR で決まる）と HZ-101・HZ-103・HZ-108。
/// 設計メモが決めていなくて推測した点（実装のときに食い違えば、設計メモか試験のどちらかを直す。PR 本文にも挙げた）：
/// (1) 追記の作成の応答は 201 の {recordId, revision}（7.1）。冪等の再送は 200 で同じ形。
/// (2) 一覧の追記の項目名は 7.2〜7.4 の表のとおり（addenda・addendumOf・addendumOfRecordId・voidedAddendumCount・voiding）。書き手は author{staffId,displayName}。
/// (3) 版の一覧の addenda の状態の項目名は status（値は current・voided）。
/// (4) 409 の応答の本文の種類は urn:zero:problem:&lt;符号&gt;。record-has-live-addenda の応答の追記の配列名は addenda（件数は count）。設計メモは「件数と、追記ごとの…」とだけ書く。
/// (5) 追記の保存の本文は、今の本文から clinicalAt を除いたもの（6.2）。
/// </summary>
public abstract class Issue548TestBase : Issue422TestBase
{
    protected static Task<HttpResponseMessage> CreateAddendumAsync(Browser browser, string originalRecordId, string patientId, string encounterId, string baseVersionId, Guid? requestId = null) =>
        browser.PostAsync($"{Rec}/{originalRecordId}/addenda", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["baseVersionId"] = baseVersionId,
        });

    /// <summary>追記の下書きを作り、追記の recordId と revision を返す。</summary>
    protected static async Task<(string RecordId, int Revision)> CreateAddendumOkAsync(Browser browser, string originalRecordId, string patientId, string encounterId, string baseVersionId)
    {
        var response = await CreateAddendumAsync(browser, originalRecordId, patientId, encounterId, baseVersionId);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"追記の作成が {(int)response.StatusCode}: {body}");
        var json = JsonNode.Parse(body)!;
        return ((string)json["recordId"]!, (int)json["revision"]!);
    }

    /// <summary>追記の保存の本文（clinicalAt を送らない。6.2）。</summary>
    protected static JsonObject AddendumSaveBody(string patientId, string encounterId, int expectedRevision, string s = "追記：電話で聞いた追加の情報", string o = "", string a = "", string p = "",
        int versionNumber = 1, int attemptNumber = 1) =>
        new()
        {
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["versionNumber"] = versionNumber,
            ["attemptNumber"] = attemptNumber,
            ["expectedRevision"] = expectedRevision,
            ["subjective"] = s,
            ["objective"] = o,
            ["assessment"] = a,
            ["plan"] = p,
        };

    protected static async Task<int> SaveAddendumOkAsync(Browser browser, string addendumId, string patientId, string encounterId, int expectedRevision, string s = "追記：電話で聞いた追加の情報")
    {
        var response = await SaveAsync(browser, addendumId, AddendumSaveBody(patientId, encounterId, expectedRevision, s));
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"追記の保存が {(int)response.StatusCode}: {body}");
        return (int)JsonNode.Parse(body)!["revision"]!;
    }

    /// <summary>追記を作って保存し、確定する。追記の recordId と確定した版の ID を返す。</summary>
    protected static async Task<(string RecordId, string VersionId)> FinalizedAddendumAsync(Browser browser, string originalRecordId, string patientId, string encounterId, string baseVersionId,
        string s = "追記：電話で聞いた追加の情報")
    {
        var (addendumId, revision) = await CreateAddendumOkAsync(browser, originalRecordId, patientId, encounterId, baseVersionId);
        revision = await SaveAddendumOkAsync(browser, addendumId, patientId, encounterId, revision, s);
        var response = await FinalizeAsync(browser, addendumId, patientId, encounterId, revision);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"追記の確定が {(int)response.StatusCode}: {body}");
        return (addendumId, (string)JsonNode.Parse(body)!["versionId"]!);
    }

    /// <summary>
    /// 追記を訂正して確定し、新しい版の ID を返す。訂正の保存も clinicalAt を送らない（追記の日時は作成の時刻のまま。6.2・6.3）。
    /// 医師の SOAP の訂正の補助（CorrectOkAsync）は clinicalAt を送るので、追記には使えない（実装の PR で足した）。
    /// </summary>
    protected static async Task<string> CorrectAddendumOkAsync(Browser browser, string addendumId, string patientId, string encounterId, string baseVersionId,
        string reason, string s)
    {
        var (versionNumber, revision) = await StartCorrectionOkAsync(browser, addendumId, patientId, encounterId, baseVersionId);
        var body = AddendumSaveBody(patientId, encounterId, revision, s, versionNumber: versionNumber);
        body["correctionReason"] = reason;
        var saved = await SaveAsync(browser, addendumId, body);
        var savedBody = await saved.Content.ReadAsStringAsync(Ct);
        Assert.True(saved.StatusCode == HttpStatusCode.OK, $"追記の訂正の保存が {(int)saved.StatusCode}: {savedBody}");
        var response = await FinalizeAsync(browser, addendumId, patientId, encounterId, (int)JsonNode.Parse(savedBody)!["revision"]!, versionNumber: versionNumber);
        var finalized = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"追記の訂正の確定が {(int)response.StatusCode}: {finalized}");
        return (string)JsonNode.Parse(finalized)!["versionId"]!;
    }

    /// <summary>追記の1行（受付ごとの一覧の finalizedVersions の元の行の addenda）を、元の recordId で探す。</summary>
    protected static JsonArray AddendaOfOriginal(JsonNode list, string originalRecordId) =>
        list["finalizedVersions"]!.AsArray().Single(r => (string)r!["recordId"]! == originalRecordId)!["addenda"]!.AsArray();

    protected Task<long> CountAddendaAsync(TestTenant tenant) =>
        CountAdminAsync("SELECT count(*) FROM records.clinical_record WHERE tenant_id = @t AND record_type = 'physician_addendum'", ("t", tenant.Id));

    /// <summary>元の記録の行・版・下書きの全列（追記の足す前後で比べる。REQ-322 の3）。</summary>
    protected async Task<string> OriginalRowsAsync(string recordId)
    {
        var id = Guid.Parse(recordId);
        var parts = new List<string>();
        foreach (var table in new[] { "clinical_record", "record_draft", "record_version" })
        {
            var column = table == "clinical_record" ? "id" : "record_id";
            parts.Add((string)(await ScalarAdminAsync(
                $"SELECT coalesce(string_agg(row_to_json(x)::text, E'\\n' ORDER BY row_to_json(x)::text), '') FROM records.{table} x WHERE x.{column} = @r", ("r", id)))!);
        }

        return string.Join("\n--\n", parts);
    }
}