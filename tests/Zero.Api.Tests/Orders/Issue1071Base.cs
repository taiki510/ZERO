using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 処方の訂正・取消の画面（#1071、U-4、リスクA。REQ-405）が使う API の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた。
/// 設計は docs/specs/prescriptions-ui.md 14節（14.15 の構造への頼み）と docs/specs/prescriptions.md 15節、#1071 のコメント（PR #1077 の申し送り E1・R1）。
///
/// 設計が決めていなくて推測した点（実装のときに食い違えば、設計メモか試験のどちらかを直す）：
/// S1 保存（PUT draft）・確定（finalize）の本文に足す番号の名前は、破棄（15.6.4）と同じ versionNumber・attemptNumber。
/// S2 番号が合わないときの 409 の符号は決まっていないので照らさない（409 であること・何も書かれないことだけを見る）。
/// S3 番号を送らない古い本文を断るか受けるかは決まっていないので、試験にしない。
/// S4 open-corrections の「同じ読みの患者あり」の印の名前は、受付一覧・ほかの一覧と同じ hasSameKana。
/// </summary>
public abstract class Issue1071Base : Issue540Base
{
    /// <summary>版と試みの番号つきの保存（E1）。</summary>
    protected static Task<HttpResponseMessage> SaveNumberedAsync(Browser browser, MasterIds m, string rx, string patientId, string encounterId, Correction c, string amount, string? reason = ReasonOk)
    {
        var body = CorrectionSaveBody(patientId, encounterId, c.Revision, reason, StandardLine(m, 1, amount));
        body["versionNumber"] = c.VersionNumber;
        body["attemptNumber"] = c.AttemptNumber;
        return SaveRxAsync(browser, rx, body);
    }

    protected static async Task<Correction> SaveNumberedOkAsync(Browser browser, MasterIds m, string rx, string patientId, string encounterId, Correction c, string amount, string? reason = ReasonOk)
    {
        var response = await SaveNumberedAsync(browser, m, rx, patientId, encounterId, c, amount, reason);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"番号つきの保存が {(int)response.StatusCode}: {text}");
        return c with { Revision = (int)JsonNode.Parse(text)!["revision"]! };
    }

    protected static JsonObject NumberedFinalizeBody(string patientId, string encounterId, Correction c, Guid? requestId = null) => new()
    {
        ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
        ["patientId"] = patientId,
        ["encounterId"] = encounterId,
        ["versionNumber"] = c.VersionNumber,
        ["attemptNumber"] = c.AttemptNumber,
        ["expectedRevision"] = c.Revision,
        ["acknowledgedNoteLines"] = new JsonArray(),
    };

    /// <summary>版と試みの番号つきの確定（E1）。</summary>
    protected static Task<HttpResponseMessage> FinalizeNumberedAsync(Browser browser, string rx, string patientId, string encounterId, Correction c, Guid? requestId = null) =>
        browser.PostAsync($"{Rx}/{rx}/finalize", NumberedFinalizeBody(patientId, encounterId, c, requestId));

    protected static async Task<string> FinalizeNumberedOkAsync(Browser browser, string rx, string patientId, string encounterId, Correction c)
    {
        var response = await FinalizeNumberedAsync(browser, rx, patientId, encounterId, c);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"番号つきの確定が {(int)response.StatusCode}: {text}");
        return (string)JsonNode.Parse(text)!["versionId"]!;
    }

    /// <summary>処方の行の数と、下書きの revision・中身の指紋（断られた操作で何も変わらないことを見る）。</summary>
    protected async Task<string> StateOfAsync(Setup s, params string[] prescriptions)
    {
        var parts = new List<string>
        {
            $"{await CountPrescriptionsAsync(s.Tenant)}/{await CountRxVersionsAsync(s.Tenant)}/{await DraftRowsAsync(s.Tenant)}/{await CancellationRowsAsync(s.Tenant)}/{await CountRxContentsAsync(s.Tenant)}",
        };
        foreach (var rx in prescriptions)
        {
            parts.Add((string?)await ScalarAdminAsync("""
                SELECT coalesce(string_agg(d.version_number || ':' || d.attempt_number || ':' || d.revision || ':' || d.content_id || ':' ||
                    (d.finalized_version_id IS NOT NULL) || ':' || (d.discarded_at IS NOT NULL) || ':' || coalesce(d.correction_reason, '-'), ';' ORDER BY d.version_number, d.attempt_number), '')
                FROM orders.prescription_draft d WHERE d.prescription_id = @r
                """, ("r", Guid.Parse(rx))) ?? "");
            parts.Add(await ContentLinesFingerprintAsync(await DraftContentIdAsync(rx)));
        }

        return string.Join("|", parts);
    }
}
