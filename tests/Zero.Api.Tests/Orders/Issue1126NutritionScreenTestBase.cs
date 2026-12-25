using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 栄養指導の記録の画面（#1126、M3-09b、リスクA）が要る API の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた（実装前の受入テスト。Status=Pending は実装の PR で外した）。
/// 設計は docs/specs/nutrition-records.md の 6.7・7.2・7.4〜7.7・11.1（NG-17〜NG-24）・15.13（頼み A1〜A8）。Records・Orders の型は参照せず、HTTP の形と DB の表だけを使う。
/// 「返してはいけないもの」の照らし方（PR #1136 のコード R1・セキュリティ R1）：正しい応答にも出る組（同僚の下書きが訂正のときの recordId、14日以内の受付）は、生の本文でなく
/// 行の有無と要素のキーで照らし、それ以外（版1だけの下書きの recordId、応答に出る理由のない受付、別の患者のもの）は生の本文の全体で照らす。
/// 設計メモが決めていなくて推測した点（合わせ込みはここだけで済むようにした）：
/// U1 日時の項目は ISO 8601 の文字列で、DB の値と同じ時刻（細かさはマイクロ秒まで）。
/// </summary>
public abstract class Issue1126NutritionScreenTestBase : Issue538NutritionRecordTestBase
{
    protected const string UnreadCountApi = $"{NRec}/unread/count";

    protected static readonly TimeSpan Jst = TimeSpan.FromHours(9);

    /// <summary>この形の項目だけ（7.7「ここにない項目を足さない」）。</summary>
    protected static readonly string[] EncounterKeys = ["acceptedAt", "attendingPhysician", "departmentName", "encounterId", "serviceDate", "status"];
    protected static readonly string[] StaffKeys = ["displayName", "staffId"];
    protected static readonly string[] RequestKeys = ["finalizedAt", "nutritionRequestId", "requestedBy"];
    protected static readonly string[] MyDraftKeys = ["encounterId", "recordId", "serviceDate", "versionNumber"];
    protected static readonly string[] OpenDraftKeys = ["draftStartedAt", "encounter", "lastDraftedAt", "nutritionRequest", "recordId", "versionNumber"];
    protected static readonly string[] VoidedKeys = ["author", "readStateForViewer", "recordId", "versionNumber", "voidedAt"];

    protected static async Task<(JsonNode Json, string Raw)> ReadOkAsync(Task<HttpResponseMessage> sending)
    {
        var response = await sending;
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"期待 200、実際 {(int)response.StatusCode}: {raw}");
        return (JsonNode.Parse(raw)!, raw);
    }

    /// <summary>項目があること（値が null でもよい）を確かめて返す。「項目がない」を null と読まない。</summary>
    protected static JsonNode? Field(JsonNode? node, string name, string where)
    {
        Assert.True(node is JsonObject, $"{where}：オブジェクトがない（{name}）");
        Assert.True(node!.AsObject().ContainsKey(name), $"{where}：項目 {name} がない");
        return node[name];
    }

    protected static JsonArray Rows(JsonNode? node, string name, string where)
    {
        var value = Field(node, name, where);
        Assert.True(value is JsonArray, $"{where}：{name} が並びでない");
        return value!.AsArray();
    }

    protected static void AssertKeys(IEnumerable<string> expected, JsonNode? node, string where)
    {
        Assert.True(node is JsonObject, $"{where}：オブジェクトがない");
        Assert.True(expected.Order(StringComparer.Ordinal).SequenceEqual(node!.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal)),
            $"{where}：項目が決めた形と違う（{string.Join("・", node.AsObject().Select(p => p.Key))}）");
    }

    /// <summary>応答の生の本文のどこにも現れない（ID は大文字・小文字を問わない）。</summary>
    protected static void AssertAbsent(string raw, string value, string what) =>
        Assert.True(!raw.Contains(value, StringComparison.OrdinalIgnoreCase), $"応答に{what}が現れた");

    protected static string[] Values(JsonArray rows, string field) => rows.Select(r => (string)r![field]!).ToArray();

    protected static DateTimeOffset Time(JsonNode? node, string where)
    {
        Assert.True(DateTimeOffset.TryParse((string?)node, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at), $"{where}：日時でない（{node}）");
        return at;
    }

    protected async Task<DateTimeOffset> DbTimeAsync(string sql, params (string Name, object Value)[] parameters) =>
        (DateTimeOffset)(DateTime)(await ScalarAdminAsync(sql, parameters))!;

    protected Task<DateTimeOffset> DbNowAsync() => DbTimeAsync("SELECT clock_timestamp()");

    /// <summary>依頼の確定の日時（版の行の値）。</summary>
    protected Task<DateTimeOffset> RequestFinalizedAtAsync(string requestVersionId) =>
        DbTimeAsync("SELECT finalized_at FROM orders.nutrition_request_version WHERE id = @v", ("v", Guid.Parse(requestVersionId)));

    protected static void AssertRequest(JsonNode? request, string id, string physicianStaffId, DateTimeOffset finalizedAt, string where)
    {
        AssertKeys(RequestKeys, request, $"{where}の nutritionRequest");
        Assert.Equal(id, (string)request!["nutritionRequestId"]!);
        Assert.Equal(physicianStaffId, (string)request["requestedBy"]!["staffId"]!);
        Assert.Equal(finalizedAt, Time(request["finalizedAt"], $"{where}の依頼の finalizedAt"));
    }

    /// <summary>同じ患者の、days 日ずらした日の受付（負なら前の日）。</summary>
    protected async Task<string> OtherDayAsync(Setup s, string patientId, int days)
    {
        var id = await SameDayEncounterAsync(s, patientId);
        await ShiftServiceDateAsync(id, days);
        return id;
    }

    /// <summary>
    /// 別の日の受付に書く記録の保存の本文。指導の日時は受付の診療日の正午（日本時間）にする（受付時刻 accepted_at はずらしていないので、使うと診療日の外になる）。
    /// </summary>
    protected async Task<JsonObject> SaveBodyOnAsync(string patientId, string encounterId, int revision, string s, string? correctionReason = null, int versionNumber = 1)
    {
        var date = DateOnly.FromDateTime((DateTime)(await ScalarAdminAsync("SELECT service_date::timestamp FROM reception.encounter WHERE id = @e", ("e", Guid.Parse(encounterId))))!);
        var noon = new DateTimeOffset(date.ToDateTime(new TimeOnly(12, 0)), Jst);
        var accepted = await EncounterAcceptedAtAsync(encounterId);
        var at = DateOnly.FromDateTime(accepted.ToOffset(Jst).DateTime) == date ? accepted : noon;
        return NgSaveBody(patientId, encounterId, revision, at, s: s, correctionReason: correctionReason, versionNumber: versionNumber);
    }

    /// <summary>記録を作り、書いて確定する（別の日の受付でもよい）。</summary>
    protected async Task<(string RecordId, string VersionId)> FinalizedOnAsync(Browser dietitian, string encounterId, string patientId, string? requestId, string s = "架空の聞き取り：間食が多い")
    {
        var (recordId, revision) = await CreateNgOkAsync(dietitian, encounterId, patientId, requestId);
        revision = await SaveNgOkAsync(dietitian, recordId, await SaveBodyOnAsync(patientId, encounterId, revision, s));
        return (recordId, await FinalizeNgOkAsync(dietitian, recordId, patientId, encounterId, revision));
    }

    /// <summary>訂正の下書きを始めて、revision を返す（確定しない）。</summary>
    protected static async Task<int> StartedCorrectionAsync(Browser dietitian, string recordId, string patientId, string encounterId, string versionId) =>
        (int)(await OkJsonAsync(await StartNgCorrectionAsync(dietitian, recordId, patientId, encounterId, versionId), HttpStatusCode.Created))["revision"]!;

    protected static async Task ReadOkByAsync(Browser physician, string recordId, string patientId, string versionId) =>
        Assert.Equal(HttpStatusCode.OK, (await MarkReadAsync(physician, recordId, patientId, versionId)).StatusCode);

    protected static async Task CancelRequestOkAsync(Browser physician, string id, string patientId, string encounterId, string versionId, string reason = "架空の理由") =>
        await OkJsonAsync(await CancelNrAsync(physician, id, patientId, encounterId, versionId, cause: "other", reason: reason));

    protected static async Task<int> UnreadCountAsync(Browser browser)
    {
        var (json, _) = await ReadOkAsync(browser.GetAsync(UnreadCountApi));
        AssertKeys(["count"], json, "未読の件数の口");
        return (int)json["count"]!;
    }
}
