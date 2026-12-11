using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 処方の訂正・取消（#540、M3-11、リスクA。REQ-405）の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた。実装前なので Status=Pending。
/// 設計は docs/specs/prescriptions.md の15節（15.5 の表、15.6 の手順、15.7 の API、15.8 の会計連携、15.15 の確かめ方）と ADR-0041。
/// Orders の型は参照せず、HTTP の形と DB の表（15.5 の名前）だけを使う（実装前でも部品全体がコンパイルできるように）。
///
/// 設計メモが決めていなくて推測した点（実装のときに食い違えば、設計メモか試験のどちらかを直す）：
/// Q1 409・403・400 の問題の type は、今の処方と同じ「urn:zero:problem:&lt;符号&gt;」の形。
/// Q2 版の一覧（GET /api/prescriptions/{id}/versions）の versions は版の番号の昇順。cancellation は無ければ JSON の null。
/// Q3 受付の処方の一覧の cancelled・finalized の各件は prescriptionId を持つ。correctionInProgress は無ければ null か偽の値（真のときだけ値がある、で読む）。
/// Q4 時系列（GET /api/record-history/{patientId}）の取消の条件は ?includeVoided=true（記録の #424 と同じ）。行の prescriptionId で見る。
/// Q5 open-corrections の応答は配列そのものか、items の包み。
/// Q6 訂正の下書きの作成の 201 は versionNumber・attemptNumber・revision（15.6.1）。確定の応答は今のとおり versionId を持つ。
/// </summary>
public abstract class Issue540Base : OrdersTestBase
{
    protected const string ReasonOk = "架空の理由：量の入力の誤り";

    protected static Task<HttpResponseMessage> StartCorrectionAsync(Browser browser, string prescriptionId, string patientId, string encounterId, string baseVersionId, Guid? requestId = null) =>
        browser.PostAsync($"{Rx}/{prescriptionId}/corrections", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["baseVersionId"] = baseVersionId,
        });

    protected sealed record Correction(int VersionNumber, int AttemptNumber, int Revision);

    protected static async Task<Correction> StartCorrectionOkAsync(Browser browser, string prescriptionId, string patientId, string encounterId, string baseVersionId)
    {
        var response = await StartCorrectionAsync(browser, prescriptionId, patientId, encounterId, baseVersionId);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"訂正の作成が {(int)response.StatusCode}: {text}");
        var json = JsonNode.Parse(text)!;
        Assert.Equal(prescriptionId, (string)json["prescriptionId"]!);
        return new Correction((int)json["versionNumber"]!, (int?)json["attemptNumber"] ?? 1, (int)json["revision"]!);
    }

    protected static JsonObject CorrectionSaveBody(string patientId, string encounterId, int expectedRevision, string? reason, params JsonObject[] lines)
    {
        var body = RxSaveBody(patientId, encounterId, expectedRevision, lines);
        if (reason is not null) body["correctionReason"] = reason;
        return body;
    }

    /// <summary>訂正の下書きを作り、量を amount に変えて理由つきで保存する。(版の番号, 試み, revision)。</summary>
    protected static async Task<Correction> StartAndSaveCorrectionAsync(Setup s, MasterIds m, string rx, string patientId, string encounterId, string baseVersionId,
        string amount = "3", string? reason = ReasonOk)
    {
        var started = await StartCorrectionOkAsync(s.Physician, rx, patientId, encounterId, baseVersionId);
        var saved = await SaveRxAsync(s.Physician, rx, CorrectionSaveBody(patientId, encounterId, started.Revision, reason, StandardLine(m, 1, amount)));
        Assert.True(saved.StatusCode == HttpStatusCode.OK, $"訂正の保存が {(int)saved.StatusCode}: {await saved.Content.ReadAsStringAsync(Ct)}");
        return started with { Revision = (int)(await JsonOf(saved))!["revision"]! };
    }

    /// <summary>訂正して確定し、新しい版の ID を返す。</summary>
    protected static async Task<string> CorrectOkAsync(Setup s, MasterIds m, string rx, string patientId, string encounterId, string baseVersionId, string amount = "3", string reason = ReasonOk)
    {
        var c = await StartAndSaveCorrectionAsync(s, m, rx, patientId, encounterId, baseVersionId, amount, reason);
        var response = await FinalizeRxAsync(s.Physician, rx, patientId, encounterId, c.Revision);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"訂正の確定が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return (string)(await JsonOf(response))!["versionId"]!;
    }

    protected static Task<HttpResponseMessage> CancelRxAsync(Browser browser, string prescriptionId, string patientId, string encounterId, string versionId,
        string cause = "other", string? reason = "架空の理由：重複して確定した", Guid? requestId = null)
    {
        var body = new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["versionId"] = versionId,
            ["cause"] = cause,
        };
        if (reason is not null) body["reason"] = reason;
        return browser.PostAsync($"{Rx}/{prescriptionId}/cancel", body);
    }

    protected static async Task<JsonNode> CancelRxOkAsync(Browser browser, string prescriptionId, string patientId, string encounterId, string versionId, string cause = "other")
    {
        var response = await CancelRxAsync(browser, prescriptionId, patientId, encounterId, versionId, cause);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"取消が {(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    /// <summary>訂正の下書き（版2以降）の破棄。本文に版の番号・試みが要る（15.6.4）。</summary>
    protected static Task<HttpResponseMessage> DiscardCorrectionAsync(Browser browser, string prescriptionId, string patientId, string encounterId, Correction c) =>
        browser.PostAsync($"{Rx}/{prescriptionId}/discard", new JsonObject
        {
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["versionNumber"] = c.VersionNumber,
            ["attemptNumber"] = c.AttemptNumber,
            ["expectedRevision"] = c.Revision,
        });

    protected static Task<HttpResponseMessage> VersionsAsync(Browser browser, string prescriptionId) => browser.GetAsync($"{Rx}/{prescriptionId}/versions");

    protected static async Task<JsonNode> VersionsOkAsync(Browser browser, string prescriptionId)
    {
        var response = await VersionsAsync(browser, prescriptionId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    protected static Task<HttpResponseMessage> HistoryRxAsync(Browser browser, string patientId, string query = "") =>
        browser.GetAsync($"/api/record-history/{patientId}{query}");

    protected static async Task<string[]> HistoryRxIdsAsync(Browser browser, string patientId, string query = "")
    {
        var response = await HistoryRxAsync(browser, patientId, query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!["otherItems"]!.AsArray()
            .Where(i => (string?)i!["recordType"] == "prescription").Select(i => (string)i!["prescriptionId"]!).ToArray();
    }

    protected static string[] FinalizedIds(JsonNode list) => list["finalized"]!.AsArray().Select(i => (string)i!["prescriptionId"]!).ToArray();

    protected static string[] CancelledIds(JsonNode list) => list["cancelled"]!.AsArray().Select(i => (string)i!["prescriptionId"]!).ToArray();

    protected static string[] SourceIds(JsonNode sources) => SourceItems(sources).Select(i => (string)i!["prescriptionId"]!).ToArray();

    protected static async Task<JsonArray> OpenCorrectionsAsync(Browser browser)
    {
        var response = await browser.GetAsync($"{Rx}/open-corrections");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = (await JsonOf(response))!;
        return json as JsonArray ?? json["items"]!.AsArray();
    }

    protected async Task<long> CancellationRowsAsync(TestTenant tenant) =>
        await CountAsync("SELECT count(*) FROM orders.prescription_cancellation WHERE tenant_id = @t", ("t", tenant.Id));

    protected async Task<long> DraftRowsAsync(TestTenant tenant) =>
        await CountAsync("SELECT count(*) FROM orders.prescription_draft WHERE tenant_id = @t", ("t", tenant.Id));

    /// <summary>1人の患者の受付で、処方を確定する（受付は受付済みのまま）。</summary>
    protected async Task<(Setup S, MasterIds M, string P, string E, string Rx, string V1)> OneFinalizedAsync(string amount = "1.5")
    {
        var (s, m, p, e) = await OneEncounterAsync();
        var (rx, v1) = await FinalizedRxAsync(s, m, p, e, amount);
        return (s, m, p, e, rx, v1);
    }

    /// <summary>診察を始め、記録を確定して受付を examination_finished にする（処方の下書きがないこと）。</summary>
    protected static async Task<(string RecordId, string VersionId)> FinishExaminationAsync(Setup s, string patientId, string encounterId)
    {
        Assert.Equal(HttpStatusCode.OK, (await StartAsync(s.Physician, encounterId, patientId)).StatusCode);
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, encounterId, patientId);
        revision = await SaveOkAsync(s.Physician, recordId, patientId, encounterId, revision, "架空の訴え", "", "", "");
        var finalize = await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision);
        Assert.True(finalize.StatusCode == HttpStatusCode.OK, $"記録の確定が {(int)finalize.StatusCode}: {await finalize.Content.ReadAsStringAsync(Ct)}");
        Assert.Equal("examination_finished", await StatusOfAsync(s.Clerk, encounterId));
        return (recordId, (string)(await JsonOf(finalize))!["versionId"]!);
    }
}
