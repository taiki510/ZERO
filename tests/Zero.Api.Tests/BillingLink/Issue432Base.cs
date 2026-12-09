using System.Net;
using System.Text.Json.Nodes;

using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Identifiers;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 会計連携 BL-6：台帳とレセコンの照合（#432、REQ-504、リスクA）の受入試験の共通部分。
/// 実装より先に、実装者とは別に qa が書いた（実装前なので Status=Pending の試験は落ちる）。
/// 設計メモ：docs/specs/billing-link-m3.md 9節（BL-6）・6.2（encounter_already_linked）、docs/specs/visit-flow.md 10.6、ADR-0035。危険事象：HZ-107。
/// <para>
/// 設計メモは照合の口（API の形）と表の列を決めていない（着手前の計画で決める。受入条件1）。推測した点（実装のときに食い違えば、このファイルだけを直す。PR 本文にも挙げた）：
/// (1) 実行は <c>POST /api/billing/reconciliations</c>（本文 {serviceDate}）、権限は billing.operate（受付の一覧と同じ）。受け付けたら 200 か 201。
///     結果の取り出しは <c>GET /api/billing/reconciliations/{runId}</c>。応答は {runId, serviceDate, outcome, items:[…]}。
/// (2) outcome は <c>completed</c>（照合できた）か <c>could_not_reconcile</c>（相手が止まっていて照合できなかった。items は空）。
/// (3) 行の <c>kind</c> は <c>match</c>（一致）・<c>mismatch</c>（食い違い）・<c>zero_only</c>（ZERO にだけある）・<c>receipt_only</c>（レセコンにだけある）。
///     行の項目は encounterId・submissionId（ZERO の側がない行は null）、externalVisitRef（レセコンの側がない行は null）。
///     「レセコンの側で取り消された」受付は mismatch か zero_only のどちらでもよい（設計メモ 6.4 の表は「食い違い」と書く。一致でも、レセコンにだけでもないことだけを見る）。
/// (4) 印は行の真偽値：<c>ownerSplitSign</c>（持ち主が zero の医療機関の receipt_only 行。ORCA の受付画面でも受け付けた兆し）、
///     <c>encounterAlreadyLinkedUnknown</c>（原因 encounter_already_linked の「不明」の受付の行）。
/// (5) 表は billing_link.reconciliation_run・reconciliation_item。列名は決まっていないので、行の中身は「行を文字列にしたもの」に値が含まれることで見る。
/// (6) 受付の「記録・指示を開ける」は、行の encounterId で GET /api/encounters/{id}/billing-submissions が開けること（既存の口）で見る。
/// </para>
/// 架空の値：患者は「試験　n番」、レセコンの患者番号は R で始まる英数字、医師コード D0001・D0002、診療科 01。
/// </summary>
public abstract class Issue432Base : Issue431Base
{
    protected const string Recon = "/api/billing/reconciliations";
    protected const string RunTable = "billing_link.reconciliation_run";
    protected const string ItemTable = "billing_link.reconciliation_item";

    /// <summary>レセコンの側で取り消された受付の行の種類（推測 (3)：食い違いか ZERO にだけある。一致でもレセコンにだけでもない）。</summary>
    protected static readonly string[] NotMatchOrReceiptOnly = ["mismatch", "zero_only"];

    protected static Task<HttpResponseMessage> RunAsync(Browser browser, DateOnly date) =>
        browser.PostAsync(Recon, new JsonObject { ["serviceDate"] = D(date) });

    protected static async Task<JsonNode> RunOkAsync(Browser browser, DateOnly date)
    {
        var response = await RunAsync(browser, date);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"照合の実行が {(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    protected static JsonArray ItemsOf(JsonNode run) =>
        (run["items"] as JsonArray) ?? throw new Xunit.Sdk.XunitException($"応答に items の配列がない（推測 (1)）：{run.ToJsonString()}");

    protected static string KindOf(JsonNode item) => (string)item["kind"]!;

    protected static JsonNode? ItemOfEncounter(JsonNode run, string encounterId) =>
        ItemsOf(run).FirstOrDefault(i => (string?)i!["encounterId"] == encounterId);

    protected static JsonNode? ItemOfVisit(JsonNode run, string visitRef) =>
        ItemsOf(run).FirstOrDefault(i => (string?)i!["externalVisitRef"] == visitRef);

    protected static bool Flag(JsonNode? item, string name) => item?[name]?.GetValue<bool>() == true;

    protected Task<long> RunsAsync(TestTenant tenant) => CountAsync("reconciliation_run", tenant);

    protected Task<long> ItemRowsAsync(TestTenant tenant) => CountAsync("reconciliation_item", tenant);

    /// <summary>照合が書いてはいけない表（台帳・試行・結果・結び付け）の行の数。</summary>
    protected async Task<long[]> LedgerAsync432(TestTenant tenant) =>
        [await SubmissionsAsync(tenant), await AttemptsAsync(tenant), await ResultsAsync(tenant), await VisitLinksAsync(tenant)];

    /// <summary>ZERO の受付を作って送る（受理まで）。同じ医療機関に何人でも。</summary>
    protected Task<Ready431> SentAsync(Setup s, int person) => Ready431Async(setup: s, person: person);

    /// <summary>送信が「不明」で終わり、レセコンに受付ができていない受付（ZERO の台帳にだけある）。</summary>
    protected async Task<Ready431> UnsentUnknownAsync(Setup s, int person)
    {
        var r = await Ready431Async(setup: s, person: person, link: false);
        Respond("SubmitVisitAsync", "Unknown", "Timeout", null);
        var state = await StateAsync(await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK);
        Assert.Equal("unknown", Status(state));
        return r;
    }

    protected async Task<string> VisitRefOfAsync(Ready431 r) => (string)(await VisitLinkRowAsync(r.EncounterId))!["external_visit_ref"]!;
}
