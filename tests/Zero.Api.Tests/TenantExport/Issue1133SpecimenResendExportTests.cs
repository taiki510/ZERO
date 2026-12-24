using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Identifiers;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// #1133（リスクA、HZ-528）の受入試験：取り消した検体の送り直しの報告を含む医療機関の、書き出しと取り込みの往復（LR-24。lab-results-import.md 6.2.1 の「書き出し」）。
/// 取り込みは「同じ検体の取消がある」こと（6.2 の12）を照らさない：先に両方が自動で結び付き、後から片方を取り消した正しい記録を拒まないため。
/// 実装より先に qa が書いた。実装の型は使わず、HTTP の API・DB の表・書き出しのファイルだけを使う。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "1133")]
public sealed class Issue1133SpecimenResendExportTests : TenantExportTestBase
{
    private const string LabMasterResource = "Zero.Modules.Orders.Masters.zero-fictional-lab-master-2026.12.1.json";
    private const string SourceCode = "LABX";
    private const string ReportFile = "orders/lab_report.ndjson";

    private static readonly string[] Tables =
    [
        "orders.lab_result_import", "orders.lab_report", "orders.lab_result", "orders.lab_result_link", "orders.lab_result_unlink",
    ];

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Hazard", "HZ-528")]
    [Trait("Hazard", "HZ-308")]
    public async Task LR24_a_held_back_resend_one_linked_by_hand_with_a_reason_and_a_pair_whose_first_was_undone_later_all_survive_export_and_import()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var (setup, db, t) = (s.Setup, Root.Database, s.Tenant.Id);
        using (var stream = typeof(Zero.Modules.Orders.OrdersModule).Assembly.GetManifestResourceStream(LabMasterResource)!)
        using (var reader = new StreamReader(stream))
            await Zero.Modules.Orders.OrdersModule.LoadMasterAsync(db.OwnerConnectionString, new TenantId(t), await reader.ReadToEndAsync(Ct), Ct);
        await OkJsonAsync(await s.Admin1.PostAsync("/api/admin/lab-result-sources", new JsonObject
        { ["code"] = SourceCode, ["name"] = "架空検査センター", ["format"] = "zero-fictional-v1", ["active"] = true }));
        var (p1, p2) = (s.PatientIds[0], s.PatientIds[1]);
        var o1 = await OrderAsync(s, p1);
        var o2 = await OrderAsync(s, p2);

        // P1：A を取り消した後に、送り直しが2件。1件は一覧に残し、1件は知らせた取消の ID と理由つきで手で結び付ける
        await ImportLabAsync(setup, await RowAsync(db, "A-1", o1, p1), linked: 1);
        await UnlinkAsync(setup, await ReportIdAsync(t, "A-1"), p1);
        await ImportLabAsync(setup, await RowAsync(db, "X-1", o1, p1), linked: 0);
        await ImportLabAsync(setup, await RowAsync(db, "X-2", o1, p1), linked: 0);
        var x2 = await ReportIdAsync(t, "X-2");
        var preview = await OkJsonAsync(await setup.Clerk.GetAsync($"/api/lab-reports/{x2}/link-preview?patientId={p1}"));
        await OkJsonAsync(await setup.Clerk.PostAsync($"/api/lab-reports/{x2}/links", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p1, ["expectedDemographicsVersionId"] = (string)preview["demographicsVersionId"]!, ["expectedLinkNo"] = 1,
            ["labOrderId"] = o1, ["reason"] = "検査会社に確かめた（試験）",
            ["sameSpecimenUnlinkIds"] = new JsonArray(preview["sameSpecimenUnlinks"]!.AsArray().Select(u => (JsonNode?)JsonValue.Create((string)u!["linkId"]!)).ToArray()),
        }));

        // P2：同じ指示・同じ採取日の2件がどちらも自動で結び付いた後に、1件目を取り消す（正しい操作の順。2件目は結び付いたまま）
        await ImportLabAsync(setup, await RowAsync(db, "B-1", o2, p2), linked: 1);
        await ImportLabAsync(setup, await RowAsync(db, "B-2", o2, p2), linked: 1);
        await UnlinkAsync(setup, await ReportIdAsync(t, "B-1"), p2);

        // 場面がそろったこと
        Assert.Equal(["A-1 auto undone", "B-1 auto undone", "B-2 auto live", "X-1 previously-unlinked -", "X-2 previously-unlinked manual live"], await StatesAsync(db, t));

        var before = await SnapshotOfAsync(db, t);
        var (target, folder) = await RoundTripAsync(s.Tenant);
        Assert.Equal(["X-1", "X-2"], RowsOf(folder, ReportFile).Where(r => (string?)r["unmatchedReason"] == "previously-unlinked").Select(r => (string)r["accessionNo"]!).Order(StringComparer.Ordinal));
        Assert.Equal(before, await SnapshotOfAsync(target.Database, t));
        Assert.Equal(await StatesAsync(db, t), await StatesAsync(target.Database, t));
    }

    // ---------- 部品 ----------

    private static async Task<JsonNode> OkJsonAsync(HttpResponseMessage response)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage?.RequestUri}：{(int)response.StatusCode} {text}");
            return text.Length == 0 ? new JsonObject() : JsonNode.Parse(text)!;
        }
    }

    /// <summary>本日の受付を作り、HbA1c の指示を1件確定する。</summary>
    private async Task<string> OrderAsync(Scenario s, string patientId)
    {
        var (setup, doctor) = (s.Setup, s.Setup.Physician);
        var encounter = await CreateOkAsync(setup.Clerk, CreateBody(patientId, setup, department: setup.Diabetes, visitKind: "return", sameDayReason: "別の診療科の受診（試験）",
            acknowledged: patientId == s.PatientIds[1]));
        var release = (await TextsAsync(Root.Database, "SELECT id::text FROM orders.master_release WHERE tenant_id = @t AND kind = 'lab' AND version = '2026.12.1'", ("t", s.Tenant.Id))).Single();
        var created = await OkJsonAsync(await doctor.PostAsync($"{Enc}/{encounter}/lab-orders", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId }));
        var id = (string)created["labOrderId"]!;
        var saved = await OkJsonAsync(await doctor.SendAsync(HttpMethod.Put, $"/api/lab-orders/{id}/draft", new JsonObject
        {
            ["patientId"] = patientId, ["encounterId"] = encounter, ["expectedRevision"] = (int)created["revision"]!, ["timing"] = "same_day", ["destination"] = "outside",
            ["items"] = new JsonArray(new JsonObject { ["itemNo"] = 1, ["testReleaseId"] = release, ["testCode"] = "ZL0001" }),
        }));
        await OkJsonAsync(await doctor.PostAsync($"/api/lab-orders/{id}/finalize", new JsonObject
        { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounter, ["expectedRevision"] = (int)saved["revision"]! }));
        return id;
    }

    private static async Task<string> RowAsync(TestDatabase db, string accession, string orderId, string patientId)
    {
        var number = (await TextsAsync(db, "SELECT patient_number::text FROM patients.patient WHERE id = @p", ("p", Guid.Parse(patientId)))).Single();
        var birth = (await TextsAsync(db, "SELECT birth_date::text FROM patients.demographics_version WHERE patient_id = @p ORDER BY version DESC LIMIT 1", ("p", Guid.Parse(patientId)))).Single();
        var today = (await TextsAsync(db, "SELECT (now() AT TIME ZONE 'Asia/Tokyo')::date::text")).Single();
        return string.Join(',', "R", accession, orderId, number, "架空　太郎", "カクウ　タロウ", birth, "M", today, today, "HBA1C", "HbA1c", "N", "7.40", "%", "4.6", "6.2", "", "");
    }

    private int _batch;

    private async Task ImportLabAsync(Setup setup, string row, int linked)
    {
        var batch = ++_batch;
        var content = new MultipartFormDataContent { { new StringContent(Guid.NewGuid().ToString()), "requestId" } };
        var part = new ByteArrayContent(new UTF8Encoding(false).GetBytes(string.Create(CultureInfo.InvariantCulture, $"H,ZLR,1,{SourceCode},B-{batch:D4},2026-12-12T09:00:00+09:00\n{row}\nT,1\n")));
        part.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        content.Add(part, "file", string.Create(CultureInfo.InvariantCulture, $"result-{batch:D4}.csv"));
        var body = await OkJsonAsync(await setup.Clerk.SendAsync(HttpMethod.Post, "/api/lab-result-imports", content));
        Assert.Equal((linked, 1 - linked), ((int)body["linkedCount"]!, (int)body["unmatchedCount"]!));
    }

    private static async Task UnlinkAsync(Setup setup, string reportId, string patientId) =>
        await OkJsonAsync(await setup.Clerk.PostAsync($"/api/lab-reports/{reportId}/links/1/unlink", new JsonObject
        { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["reason"] = "架空：検体の取り違えと検査会社から連絡" }));

    private async Task<string> ReportIdAsync(Guid tenantId, string accession) =>
        (await TextsAsync(Root.Database, "SELECT id::text FROM orders.lab_report WHERE tenant_id = @t AND accession_no = @a", ("t", tenantId), ("a", accession))).Single();

    /// <summary>報告ごとの「受付番号 照合できない理由 方法 状態」。</summary>
    private static Task<List<string>> StatesAsync(TestDatabase db, Guid tenantId) => TextsAsync(db, """
        SELECT concat_ws(' ', r.accession_no, r.unmatched_reason, coalesce(l.method, '-'),
                         CASE WHEN l.id IS NULL THEN NULL WHEN EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id) THEN 'undone' ELSE 'live' END)
        FROM orders.lab_report r LEFT JOIN orders.lab_result_link l ON l.tenant_id = r.tenant_id AND l.report_id = r.id
        WHERE r.tenant_id = @t ORDER BY 1
        """, ("t", tenantId));

    private static async Task<List<string>> SnapshotOfAsync(TestDatabase db, Guid tenantId)
    {
        var rows = new List<string>();
        foreach (var table in Tables)
            rows.AddRange((await TextsAsync(db, $"SELECT (to_jsonb(t) - 'tenant_id')::text FROM {table} t WHERE t.tenant_id = @t ORDER BY 1", ("t", tenantId))).Select(r => $"{table} {r}"));
        return rows;
    }
}
