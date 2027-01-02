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
/// 検査結果の訂正・医師の確認・既読・拒んだ訂正を、医療機関の書き出し・取り込みの範囲に入れる（#534、lab-results-review.md 12節、tenant-export.md 20.2 の A）。
/// 6つの表（lab_report_correction・lab_result_review・lab_result_review_item・lab_result_unlink_ack・lab_result_import_rejection_report・
/// lab_result_blocked_correction_ack）と、足した列（lab_result.correction_id・lab_result_import.corrected_report_count）を形の版18で書き出し、
/// 取り込みで 12節の確かめ（訂正の番号の続き方、訂正の値の importId、確認の時刻と結び付け、確認の項目の版、時点の職種、既読の職員、件数）をかける。
/// 実装の PR（開発担当）が書いた。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "534")]
public sealed class Issue534LabReviewExportTests : TenantExportTestBase
{
    private const string LabMasterResource = "Zero.Modules.Orders.Masters.zero-fictional-lab-master-2026.12.1.json";
    private const string LabMasterVersion = "2026.12.1";
    private const string Hba1c = "ZL0001";
    private const string Fpg = "ZL0002";
    private const string SourceCode = "LABX";
    private const string Ts = "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'";

    private const string ImportFile = "orders/lab_result_import.ndjson";
    private const string ResultFile = "orders/lab_result.ndjson";
    private const string RejectionFile = "orders/lab_result_import_rejection.ndjson";
    private const string CorrectionFile = "orders/lab_report_correction.ndjson";
    private const string ReviewFile = "orders/lab_result_review.ndjson";
    private const string ReviewItemFile = "orders/lab_result_review_item.ndjson";
    private const string UnlinkAckFile = "orders/lab_result_unlink_ack.ndjson";
    private const string RejectionReportFile = "orders/lab_result_import_rejection_report.ndjson";
    private const string BlockedAckFile = "orders/lab_result_blocked_correction_ack.ndjson";

    /// <summary>形の版18で足した6つの表（項目の種類は表の名前と同じ）と、値・取り込みの表（足した列の比較のため）。</summary>
    private static readonly string[] ReviewTables =
    [
        "orders.lab_result_import", "orders.lab_result", "orders.lab_report_correction", "orders.lab_result_review", "orders.lab_result_review_item",
        "orders.lab_result_unlink_ack", "orders.lab_result_import_rejection_report", "orders.lab_result_blocked_correction_ack",
    ];

    private static readonly string[] NewTables = ReviewTables[2..];

    /// <summary>
    /// 場面。O1（p1）に報告 A-1 が自動で結び付き、医師が確認（確認1）→ 訂正（HbA1c の値が変わり、項目 CRE が足される。改訂2）→ 医師が確認（確認2）
    /// → 識別の欄（カナ）が変わった訂正が届いて拒まれる（拒んだ訂正の報告）→ 医師が取り込めていない訂正の知らせを既読にする。
    /// O2（p2）に報告 E-5 が自動で結び付き、医師が確認 → 医事職員が結び付けを取り消す → 医師が取消の知らせを既読にする。
    /// </summary>
    private sealed record RvScenario(Scenario S, string R1, string R5, string Review1, string Review2, string Review5, string RejectionId, Guid ClerkId,
        Guid PhysicianId);

    private static async Task<JsonNode> OkJsonAsync(HttpResponseMessage response)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage?.RequestUri}：{(int)response.StatusCode} {text}");
            return text.Length == 0 ? new JsonObject() : JsonNode.Parse(text)!;
        }
    }

    private static string Row(string accession, string orderRef, string patientNumber, string birth, string collected, string item, string itemName, string value,
        string unit, string low, string high, string kana = "カクウ　タロウ") =>
        string.Join(',', "R", accession, orderRef, patientNumber, "架空　太郎", kana, birth, "M", collected, collected, item, itemName, "N", value, unit, low, high, "", "");

    private static byte[] LabFile(string batch, params string[] rows)
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"H,ZLR,1,{SourceCode},{batch},2026-12-12T09:00:00+09:00\n");
        foreach (var row in rows) sb.Append(row).Append('\n');
        sb.Append(CultureInfo.InvariantCulture, $"T,{rows.Length}\n");
        return new UTF8Encoding(false).GetBytes(sb.ToString());
    }

    private static async Task<HttpResponseMessage> PostLabFileAsync(Browser browser, byte[] file, string fileName)
    {
        var content = new MultipartFormDataContent();
        content.Add(new StringContent(Guid.NewGuid().ToString()), "requestId");
        var part = new ByteArrayContent(file);
        part.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        content.Add(part, "file", fileName);
        return await browser.SendAsync(HttpMethod.Post, "/api/lab-result-imports", content);
    }

    private static async Task<string> FinalizedLabAsync(Browser doctor, Guid release, string encounterId, string patientId)
    {
        var created = await OkJsonAsync(await doctor.PostAsync($"{Enc}/{encounterId}/lab-orders", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId }));
        var id = (string)created["labOrderId"]!;
        var items = new JsonArray(
            new JsonObject { ["itemNo"] = 1, ["testReleaseId"] = release.ToString(), ["testCode"] = Hba1c },
            new JsonObject { ["itemNo"] = 2, ["testReleaseId"] = release.ToString(), ["testCode"] = Fpg });
        var saved = await OkJsonAsync(await doctor.SendAsync(HttpMethod.Put, $"/api/lab-orders/{id}/draft", new JsonObject
        {
            ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedRevision"] = (int)created["revision"]!, ["timing"] = "same_day", ["destination"] = "outside",
            ["items"] = items,
        }));
        await OkJsonAsync(await doctor.PostAsync($"/api/lab-orders/{id}/finalize", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedRevision"] = (int)saved["revision"]!,
        }));
        return id;
    }

    private static async Task<(string Number, string Birth)> IdentityOfAsync(TestDatabase db, string patientId)
    {
        var number = (await TextsAsync(db, "SELECT patient_number::text FROM patients.patient WHERE id = @p", ("p", Guid.Parse(patientId)))).Single();
        var birth = (await TextsAsync(db, "SELECT birth_date::text FROM patients.demographics_version WHERE patient_id = @p ORDER BY version DESC LIMIT 1", ("p", Guid.Parse(patientId)))).Single();
        return (number, birth);
    }

    private static async Task<string> ReportIdAsync(TestDatabase db, Guid tenantId, string accession) =>
        (await TextsAsync(db, "SELECT id::text FROM orders.lab_report WHERE tenant_id = @t AND accession_no = @a", ("t", tenantId), ("a", accession))).Single();

    /// <summary>画面が今の値を出した状態で確認する（報告の今の値の ID と生きている結び付けの番号は DB から読む）。確認の ID を返す。</summary>
    private static async Task<string> ReviewAsync(TestDatabase db, Browser doctor, string reportId, string patientId)
    {
        var resultIds = await TextsAsync(db, """
            SELECT DISTINCT ON (item_code) id::text FROM orders.lab_result WHERE report_id = @r ORDER BY item_code, version_number DESC
            """, ("r", Guid.Parse(reportId)));
        var linkNo = int.Parse((await TextsAsync(db, """
            SELECT l.link_no::text FROM orders.lab_result_link l
            WHERE l.report_id = @r AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)
            """, ("r", Guid.Parse(reportId)))).Single(), CultureInfo.InvariantCulture);
        var body = await OkJsonAsync(await doctor.PostAsync($"/api/lab-reports/{reportId}/reviews", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["linkNo"] = linkNo,
            ["resultIds"] = new JsonArray(resultIds.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
        }));
        return (string)body["reviewId"]!;
    }

    private async Task<RvScenario> SeedRvScenarioAsync(bool firstImportOnly = false)
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var setup = s.Setup;
        var doc = setup.Physician;
        var db = Root.Database;
        var t = s.Tenant.Id;
        using (var stream = typeof(Zero.Modules.Orders.OrdersModule).Assembly.GetManifestResourceStream(LabMasterResource)!)
        using (var reader = new StreamReader(stream))
            await Zero.Modules.Orders.OrdersModule.LoadMasterAsync(db.OwnerConnectionString, new TenantId(t), await reader.ReadToEndAsync(Ct), Ct);
        var release = Guid.Parse((await TextsAsync(db, "SELECT id::text FROM orders.master_release WHERE tenant_id = @t AND kind = 'lab' AND version = @v",
            ("t", t), ("v", LabMasterVersion))).Single());
        await OkJsonAsync(await s.Admin1.PostAsync("/api/admin/lab-result-sources", new JsonObject
        { ["code"] = SourceCode, ["name"] = "架空検査センター", ["format"] = "zero-fictional-v1", ["active"] = true }));
        var (p1, p2) = (s.PatientIds[0], s.PatientIds[1]);
        var today = (await TextsAsync(db, "SELECT (now() AT TIME ZONE 'Asia/Tokyo')::date::text")).Single();
        var eA = await CreateOkAsync(setup.Clerk, CreateBody(p1, setup, department: setup.Diabetes, visitKind: "return", sameDayReason: "別の診療科の受診（試験）"));
        var eB = await CreateOkAsync(setup.Clerk, CreateBody(p2, setup, department: setup.Diabetes, visitKind: "return", sameDayReason: "別の診療科の受診（試験）",
            acknowledged: true));
        var o1 = await FinalizedLabAsync(doc, release, eA, p1);
        var o2 = await FinalizedLabAsync(doc, release, eB, p2);
        var (n1, b1) = await IdentityOfAsync(db, p1);
        var (n2, b2) = await IdentityOfAsync(db, p2);

        // A-1（O1）と E-5（O2）が自動で結び付く
        await OkJsonAsync(await PostLabFileAsync(setup.Clerk, LabFile("B-0001",
            Row("A-1", o1, n1, b1, today, "HBA1C", "HbA1c", "7.40", "%", "4.6", "6.2"),
            Row("A-1", o1, n1, b1, today, "FPG", "空腹時血糖", "130", "mg/dL", "70", "109"),
            Row("E-5", o2, n2, b2, today, "HBA1C", "HbA1c", "5.90", "%", "4.6", "6.2")), "result-0001.csv"));
        var r1 = await ReportIdAsync(db, t, "A-1");
        var r5 = await ReportIdAsync(db, t, "E-5");
        if (firstImportOnly) return new RvScenario(s, r1, r5, "", "", "", "", setup.ClerkStaffId, setup.PhysicianStaff.StaffId);
        var review1 = await ReviewAsync(db, doc, r1, p1);

        // 訂正（改訂2）：HbA1c の値が変わり（版2）、CRE が足される（訂正で初めて現れた項目は版1）
        await OkJsonAsync(await PostLabFileAsync(setup.Clerk, LabFile("B-0002",
            Row("A-1", o1, n1, b1, today, "HBA1C", "HbA1c", "7.10", "%", "4.6", "6.2"),
            Row("A-1", o1, n1, b1, today, "FPG", "空腹時血糖", "130", "mg/dL", "70", "109"),
            Row("A-1", o1, n1, b1, today, "CRE", "クレアチニン", "0.80", "mg/dL", "0.6", "1.1")), "result-0002.csv"));
        var review2 = await ReviewAsync(db, doc, r1, p1);

        // 識別の欄（カナ）が変わった訂正は拒まれ、拒んだ訂正の報告の行が残る
        using (var rejected = await PostLabFileAsync(setup.Clerk, LabFile("B-0003",
            Row("A-1", o1, n1, b1, today, "HBA1C", "HbA1c", "7.20", "%", "4.6", "6.2", kana: "カクウ　ジロウ"),
            Row("A-1", o1, n1, b1, today, "FPG", "空腹時血糖", "130", "mg/dL", "70", "109", kana: "カクウ　ジロウ"),
            Row("A-1", o1, n1, b1, today, "CRE", "クレアチニン", "0.80", "mg/dL", "0.6", "1.1", kana: "カクウ　ジロウ")), "result-0003.csv"))
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var rejectionId = (await TextsAsync(db, "SELECT rejection_id::text FROM orders.lab_result_import_rejection_report WHERE tenant_id = @t AND report_id = @r",
            ("t", t), ("r", Guid.Parse(r1)))).Single();
        await OkJsonAsync(await doc.PostAsync($"/api/lab-reports/{r1}/blocked-corrections/{rejectionId}/ack", new JsonObject
        { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p1 }));

        // E-5：確認 → 結び付けの取消 → 取消の知らせの既読
        var review5 = await ReviewAsync(db, doc, r5, p2);
        await OkJsonAsync(await setup.Clerk.PostAsync($"/api/lab-reports/{r5}/links/1/unlink", new JsonObject
        { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p2, ["reason"] = "別の受診の検体だった（試験）" }));
        await OkJsonAsync(await doc.PostAsync($"/api/lab-reports/{r5}/links/1/unlink-notices/ack", new JsonObject
        { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p2 }));

        return new RvScenario(s, r1, r5, review1, review2, review5, rejectionId, setup.ClerkStaffId, setup.PhysicianStaff.StaffId);
    }

    private static async Task<SortedDictionary<string, List<string>>> ReviewSnapshotAsync(TestDatabase db, Guid tenantId)
    {
        var result = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var table in ReviewTables)
            result[table] = await TextsAsync(db, $"SELECT (to_jsonb(t) - 'tenant_id')::text FROM {table} t WHERE t.tenant_id = @t ORDER BY 1", ("t", tenantId));
        return result;
    }

    private static int Edit(string folder, string file, Func<JsonObject, bool> when, Action<JsonObject> edit)
    {
        var line = 0;
        Rewrite(folder, file, rows =>
        {
            var hits = rows.Select((r, i) => (r, i)).Where(p => when(p.r)).ToList();
            Assert.True(hits.Count > 0, $"{file} に細工の対象の行がない");
            foreach (var (r, _) in hits) edit(r);
            line = hits[0].i + 1;
            return rows;
        });
        return line;
    }

    private static string Shift(JsonNode? timestamp, TimeSpan by) =>
        DateTime.ParseExact((string)timestamp!, Ts, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal).Add(by)
            .ToString(Ts, CultureInfo.InvariantCulture);

    /// <summary>何も書かれていない（医療機関を作った後の手順5で拒んだので、医療機関の行は無効のまま残る）。</summary>
    private static async Task AssertNothingWrittenAsync(TargetSite target, TestTenant tenant)
    {
        foreach (var table in ReviewTables.Append("orders.lab_report").Append("patients.patient"))
            Assert.True(await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", tenant.Id)) == 0, $"{table} に行が入った");
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t AND status = 'active'", ("t", tenant.Id)));
    }

    // ======================= 往復 =======================

    [Fact]
    [Trait("Req", "#534-12")]
    [Trait("Hazard", "HZ-308")]
    public async Task LabReview_RoundTrip_CorrectionsReviewsAcksAndRejectedCorrectionsSurviveExportAndImport()
    {
        var x = await SeedRvScenarioAsync();
        var db = Root.Database;
        var t = x.S.Tenant.Id;

        // 場面がそろったこと（6つの表がどれも1行以上。版2の値・訂正で足された項目・取り込みの訂正の件数がある）
        foreach (var table in NewTables)
            Assert.True(await CountAsync(db, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", t)) > 0, $"場面に {table} の行がない");
        Assert.True(await CountAsync(db, "SELECT count(*) FROM orders.lab_result WHERE tenant_id = @t AND version_number = 2", ("t", t)) > 0, "版2の値がない");
        Assert.True(await CountAsync(db, "SELECT count(*) FROM orders.lab_result WHERE tenant_id = @t AND version_number = 1 AND correction_id IS NOT NULL", ("t", t)) > 0,
            "訂正で足された項目がない");
        Assert.True(await CountAsync(db, "SELECT count(*) FROM orders.lab_result_import WHERE tenant_id = @t AND corrected_report_count = 1", ("t", t)) > 0, "訂正の件数がない");

        var original = await ReviewSnapshotAsync(db, t);
        var (target, folder) = await RoundTripAsync(x.S.Tenant);

        // 行の比較：6つの表と、足した列を含む値・取り込みの表のすべての列が元と同じ
        var imported = await ReviewSnapshotAsync(target.Database, t);
        foreach (var (table, rows) in original)
            Assert.True(rows.SequenceEqual(imported[table]), $"表 {table} の行が元と違う（元 {rows.Count} 行、取り込み先 {imported[table].Count} 行）");

        // 6つのファイルがあり、目録の files に項目の種類つきで載る。形の版は18で足し、今の書き出しは #539（次回の目安）が上げた版19、#910（医療機関の届け出た情報）が上げた版20、
        // #545（手での戻しと受付の設定）が上げた版21の後、#538（栄養指導の記録）が上げた版22、#911（処方の行の投与総量）が上げた版23、#546（問診）が上げた版24の後、#543（会計連携の検査・栄養指導の明細）が上げた版25、#949（検査結果への対応）が上げた版26の後、#541（処方箋の発行）が上げた版27の後、#547（記録のひな形）が上げた版28（#539・#910・#545・#538・#911・#546・#543・#949・#547 の PR で合わせた）
        var manifest = ManifestOf(folder);
        Assert.Equal(41, (int)manifest["formatVersion"]!); // #1629（検査の依頼番号）で版41、#1635（診療科の版番号と変更の記録）で版40、#84 の実装C（職員を登録した人）で版39、#84 の実装B（申請と決定、承認）で版38、#550 の D（記録の版の印刷）で版37、#84（利用状態と変更の履歴）で版36、#550 の C（文書の印刷・交付・渡し方・設定）で版35、#550（文書と様式）で版34、#561（次回の目安による抽出の列）で版33、#557（台帳の登録の確かめと主担当の履歴）で版32、#609（患者の背景）で版31、#562（検査漏れの列）で版30、#949 で版26（検査結果への対応）、#541 で版27（処方箋の発行・交付・始末・出さないの記録）、#547 で版28（記録のひな形）、#535 で版29（O欄への引用）
        var listed = manifest["files"]!.AsArray().ToDictionary(f => (string)f!["path"]!, f => (string?)f!["itemType"]);
        foreach (var table in NewTables)
        {
            var file = "orders/" + table["orders.".Length..] + ".ndjson";
            Assert.Equal(await CountAsync(db, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", t)), RowsOf(folder, file).Count);
            Assert.Equal(table, listed[file]);
            var d = TenantExportTableCatalog.Tables[table];
            Assert.True(d.Kind == TenantExportTableCatalog.Kind.Exported && d.Detail == table, $"{table} が試験の目録で Exported になっていない：{d.Kind} {d.Detail}");
        }

        Assert.All(RowsOf(folder, ResultFile), r => Assert.True(r.ContainsKey("correctionId") && r.ContainsKey("itemNo")));
        // 項目の順（item_no。設計担当の判断 #874）：版1はファイルの行の順、訂正で足された CRE は最後、版2は版1と同じ番号
        Assert.Equal("HBA1C:1:1,HBA1C:2:1,FPG:1:2,CRE:1:3",
            await ItemNosAsync(target.Database, "SELECT item_code || ':' || version_number || ':' || item_no FROM orders.lab_result WHERE tenant_id = @t AND report_id = @r ORDER BY item_no, version_number",
                ("t", t), ("r", Guid.Parse(x.R1))));
        Assert.All(RowsOf(folder, ImportFile), r => Assert.True(r.ContainsKey("correctedReportCount")));

        // 書き出し直しのバイト一致
        var again = await ExportOkAsync(x.S.Tenant, target.Database);
        foreach (var table in ReviewTables)
        {
            var file = "orders/" + table["orders.".Length..] + ".ndjson";
            Assert.True(File.ReadAllBytes(Path.Combine(folder, file)).SequenceEqual(File.ReadAllBytes(Path.Combine(again, file))), $"{file} を書き出し直すと、バイト列が元と違う");
        }
    }

    [Fact]
    [Trait("Req", "#534-12")]
    public async Task LabReview_Import_AVersion17ExportThatCarriesTheNewFilesIsRefused()
    {
        var x = await SeedRvScenarioAsync();
        var folder = await ExportOkAsync(x.S.Tenant);
        var lying = Clone(folder);
        RewriteManifest(lying, m => m["formatVersion"] = 17);
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, lying);
        Assert.True(exit != 0, "版17を名乗って版18のファイル・項目を持つ書き出しが取り込まれた");
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t", ("t", x.S.Tenant.Id)));
        Assert.DoesNotContain(x.R1, output, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Req", "#534-12")]
    public async Task LabReview_Import_AVersion17ExportWithoutItemNoNumbersTheItemsByItemCode()
    {
        // 版17以前の書き出しには項目の順がない。取り込みでは、報告ごとに項目の符号の順（序数の比べ）で1から振る（設計担当の判断 #874、tenant-export.md 20.12）
        var x = await SeedRvScenarioAsync(firstImportOnly: true);
        var folder = Clone(await ExportOkAsync(x.S.Tenant));
        Issue345FormatVersionTests.MakeVersion17(folder);
        Assert.All(RowsOf(folder, ResultFile), r => Assert.False(r.ContainsKey("itemNo")));
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit == 0, $"版17の書き出しが取り込めない：{output}");
        Assert.Equal("FPG:1,HBA1C:2",
            await ItemNosAsync(target.Database, "SELECT item_code || ':' || item_no FROM orders.lab_result WHERE tenant_id = @t AND report_id = @r ORDER BY item_no",
                ("t", x.S.Tenant.Id), ("r", Guid.Parse(x.R1))));
        Assert.Equal("HBA1C:1",
            await ItemNosAsync(target.Database, "SELECT item_code || ':' || item_no FROM orders.lab_result WHERE tenant_id = @t AND report_id = @r ORDER BY item_no",
                ("t", x.S.Tenant.Id), ("r", Guid.Parse(x.R5))));
    }

    // ======================= 細工を拒む（12節の取り込みの確かめ） =======================

    [Theory]
    [Trait("Req", "#534-12")]
    [Trait("Hazard", "HZ-308")]
    [InlineData("c1_correction_revision_skipped", "orders.lab_report_correction_sequence_broken")]
    [InlineData("c2_corrected_value_import_differs_from_its_correction", "orders.lab_result_import_mismatch")]
    [InlineData("c3_correction_changed_item_count_wrong", "orders.lab_report_correction_count_mismatch")]
    [InlineData("c4_import_corrected_report_count_wrong", "orders.lab_result_import_count_mismatch")]
    [InlineData("c5_version_2_without_correction", "value.required")]
    [InlineData("c6_correction_content_same_as_the_first_revision", "value.duplicate")]
    [InlineData("c7_value_points_to_a_correction_of_another_report", "reference.missing")]
    [InlineData("v1_review_patient_rewritten", "reference.patient_mismatch")]
    [InlineData("v2_review_before_the_link", "orders.time_out_of_order")]
    [InlineData("v3_review_after_the_unlink", "orders.time_out_of_order")]
    [InlineData("v4_review_item_count_wrong", "orders.lab_result_review_item_count_mismatch")]
    [InlineData("v5_first_review_claims_the_corrected_version", "orders.lab_result_review_item_not_current")]
    [InlineData("v6_review_by_a_clerk", "role.not_held_at_time")]
    [InlineData("v7_review_item_of_another_report", "reference.missing")]
    [InlineData("v8_review_report_differs_from_its_link", "orders.lab_result_review_link_mismatch")]
    [InlineData("k1_unlink_ack_by_a_staff_who_did_not_review", "orders.lab_result_ack_not_reviewer")]
    [InlineData("k2_blocked_ack_by_a_staff_who_is_neither_reviewer", "orders.lab_result_ack_not_reviewer")]
    [InlineData("k3_unlink_ack_patient_rewritten", "reference.patient_mismatch")]
    [InlineData("k4_blocked_ack_patient_rewritten", "reference.patient_mismatch")]
    [InlineData("j1_rejection_report_reason_unknown", "value.invalid")]
    [InlineData("j2_rejection_report_content_sha_short", "value.invalid")]
    [InlineData("j3_rejection_report_report_not_in_export", "reference.missing")]
    [InlineData("i1_item_no_missing", "field.missing")] // 項目がない行は、どの項目とも同じ共通の規則で拒む（tenant-export.md 20.8）
    [InlineData("i2_item_no_zero", "value.invalid")]
    [InlineData("i3_item_no_duplicated_within_a_report", "value.duplicate")]
    [InlineData("i4_corrected_value_item_no_differs_from_version_1", "orders.lab_result_item_no_mismatch")]
    public async Task LabReview_Import_RejectsEachTamperForTheIntendedRule(string tamper, string rule)
    {
        var x = await SeedRvScenarioAsync();
        var folder = await ExportOkAsync(x.S.Tenant);
        var tampered = Clone(folder);
        var (file, line, field) = Tamper(tamper, x, tampered);

        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, tampered);

        Assert.True(exit != 0, $"{tamper}：拒まれなかった");
        Assert.True(output.Contains($"規則 {rule} ", StringComparison.Ordinal), $"{tamper}：規則 {rule} で拒まれなかった（出力：{output}）");
        Assert.True(output.Contains($"{file} の {line} 行目", StringComparison.Ordinal), $"{tamper}：ファイル {file} の行の番号 {line} が出ない（出力：{output}）");
        Assert.True(output.Contains($"項目 {field} ", StringComparison.Ordinal), $"{tamper}：項目 {field} が出ない（出力：{output}）");
        Assert.DoesNotContain("PostgresException", output, StringComparison.Ordinal); // DB の制約より先に、アプリの確かめが止める
        await AssertNothingWrittenAsync(target, x.S.Tenant);
        // 出力に値（ID・氏名・検査の値）を出さない（20.8）
        foreach (var value in new[] { x.R1, x.R5, x.Review1, x.Review2, x.Review5, x.RejectionId, x.ClerkId.ToString(), x.PhysicianId.ToString(), "7.10", "太郎", "A-1" }
                     .Concat(x.S.PatientIds))
            Assert.True(!IdentifierNoise.StripTimingFractions(output).Contains(value, StringComparison.OrdinalIgnoreCase), $"{tamper}：出力に値が出た：{value}");
    }

    private static async Task<string> ItemNosAsync(TestDatabase db, string sql, params (string, object)[] parameters) =>
        string.Join(',', await TextsAsync(db, sql, parameters));

    private static bool IsV1(JsonObject r, string reportId, string itemCode) =>
        (string?)r["reportId"] == reportId && (int?)r["versionNumber"] == 1 && (string?)r["itemCode"] == itemCode;

    private static (string File, int Line, string Field) Tamper(string tamper, RvScenario x, string f)
    {
        JsonObject One(string file, Func<JsonObject, bool> when) => RowsOf(f, file).Single(when);
        var correction = One(CorrectionFile, r => (string?)r["reportId"] == x.R1);
        var p2 = x.S.PatientIds[1];
        switch (tamper)
        {
            case "c1_correction_revision_skipped":
                return (CorrectionFile, Edit(f, CorrectionFile, r => (string?)r["reportId"] == x.R1, r => r["revisionNo"] = 3), "revisionNo");
            case "c2_corrected_value_import_differs_from_its_correction":
                {
                    var firstImport = (string)One(ResultFile, r => (string?)r["reportId"] == x.R1 && (int?)r["versionNumber"] == 1 && r["correctionId"] is null && (string?)r["itemCode"] == "HBA1C")["importId"]!;
                    return (ResultFile, Edit(f, ResultFile, r => (string?)r["reportId"] == x.R1 && (int?)r["versionNumber"] == 2, r => r["importId"] = firstImport), "importId");
                }

            case "c3_correction_changed_item_count_wrong":
                return (CorrectionFile, Edit(f, CorrectionFile, r => (string?)r["reportId"] == x.R1, r => r["changedItemCount"] = 2), "changedItemCount");
            case "c4_import_corrected_report_count_wrong":
                // 件数の足し算の CHECK（report_count）も合わせて書き換え、DB でなくアプリの確かめが止めることを見る
                return (ImportFile, Edit(f, ImportFile, r => (string?)r["id"] == (string?)correction["importId"], r =>
                {
                    r["correctedReportCount"] = 0;
                    r["duplicateReportCount"] = (int)r["duplicateReportCount"]! + 1;
                }), "correctedReportCount");
            case "c5_version_2_without_correction":
                {
                    // 訂正を外し、取り込みも報告の取り込みにそろえる（取り込みの食い違いの規則より後の「版2以降は訂正から」の規則に当てる）
                    var firstImport = (string)One("orders/lab_report.ndjson", r => (string?)r["id"] == x.R1)["importId"]!;
                    return (ResultFile, Edit(f, ResultFile, r => (string?)r["reportId"] == x.R1 && (int?)r["versionNumber"] == 2, r =>
                    {
                        r["correctionId"] = null;
                        r["importId"] = firstImport;
                    }), "correctionId");
                }
            case "c6_correction_content_same_as_the_first_revision":
                {
                    var first = (string)One("orders/lab_report.ndjson", r => (string?)r["id"] == x.R1)["contentSha256"]!;
                    return (CorrectionFile, Edit(f, CorrectionFile, r => (string?)r["reportId"] == x.R1, r => r["contentSha256"] = first), "contentSha256");
                }

            case "c7_value_points_to_a_correction_of_another_report":
                // E-5 の値が A-1 の訂正を指す（DB の複合の外部キーと同じ縛り）
                return (ResultFile, Edit(f, ResultFile, r => (string?)r["reportId"] == x.R5, r => r["correctionId"] = (string?)correction["id"]), "correctionId");
            case "v1_review_patient_rewritten":
                return (ReviewFile, Edit(f, ReviewFile, r => (string?)r["id"] == x.Review1, r => r["patientId"] = p2), "patientId");
            case "v2_review_before_the_link":
                return (ReviewFile, Edit(f, ReviewFile, r => (string?)r["id"] == x.Review1, r => r["reviewedAt"] = Shift(r["reviewedAt"], TimeSpan.FromDays(-1))), "reviewedAt");
            case "v3_review_after_the_unlink":
                return (ReviewFile, Edit(f, ReviewFile, r => (string?)r["id"] == x.Review5, r => r["reviewedAt"] = Shift(r["reviewedAt"], TimeSpan.FromDays(1))), "reviewedAt");
            case "v4_review_item_count_wrong":
                return (ReviewFile, Edit(f, ReviewFile, r => (string?)r["id"] == x.Review2, r => r["itemCount"] = 2), "itemCount");
            case "v5_first_review_claims_the_corrected_version":
                {
                    var v2 = (string)One(ResultFile, r => (string?)r["reportId"] == x.R1 && (int?)r["versionNumber"] == 2)["id"]!;
                    var v1 = (string)One(ResultFile, r => (string?)r["reportId"] == x.R1 && (int?)r["versionNumber"] == 1 && (string?)r["itemCode"] == "HBA1C")["id"]!;
                    return (ReviewItemFile, Edit(f, ReviewItemFile, r => (string?)r["reviewId"] == x.Review1 && (string?)r["resultId"] == v1, r => r["resultId"] = v2), "resultId");
                }

            case "v6_review_by_a_clerk":
                return (ReviewFile, Edit(f, ReviewFile, r => (string?)r["id"] == x.Review1, r => r["reviewedBy"] = x.ClerkId.ToString()), "reviewedBy");
            case "v7_review_item_of_another_report":
                {
                    var other = (string)One(ResultFile, r => (string?)r["reportId"] == x.R5)["id"]!;
                    var fpg = (string)One(ResultFile, r => (string?)r["reportId"] == x.R1 && (string?)r["itemCode"] == "FPG")["id"]!;
                    return (ReviewItemFile, Edit(f, ReviewItemFile, r => (string?)r["reviewId"] == x.Review1 && (string?)r["resultId"] == fpg, r => r["resultId"] = other),
                        "resultId");
                }

            case "v8_review_report_differs_from_its_link":
                return (ReviewFile, Edit(f, ReviewFile, r => (string?)r["id"] == x.Review5, r => r["reportId"] = x.R1), "reportId");
            case "k1_unlink_ack_by_a_staff_who_did_not_review":
                return (UnlinkAckFile, Edit(f, UnlinkAckFile, _ => true, r => r["staffId"] = x.ClerkId.ToString()), "staffId");
            case "k2_blocked_ack_by_a_staff_who_is_neither_reviewer":
                return (BlockedAckFile, Edit(f, BlockedAckFile, _ => true, r => r["staffId"] = x.ClerkId.ToString()), "staffId");
            case "k3_unlink_ack_patient_rewritten":
                return (UnlinkAckFile, Edit(f, UnlinkAckFile, _ => true, r => r["patientId"] = x.S.PatientIds[0]), "patientId");
            case "k4_blocked_ack_patient_rewritten":
                return (BlockedAckFile, Edit(f, BlockedAckFile, _ => true, r => r["patientId"] = p2), "patientId");
            case "j1_rejection_report_reason_unknown":
                return (RejectionReportFile, Edit(f, RejectionReportFile, _ => true, r => r["reason"] = "other"), "reason");
            case "j2_rejection_report_content_sha_short":
                return (RejectionReportFile, Edit(f, RejectionReportFile, _ => true, r => r["contentSha256"] = "00ff"), "contentSha256");
            case "j3_rejection_report_report_not_in_export":
                return (RejectionReportFile, Edit(f, RejectionReportFile, _ => true, r => r["reportId"] = Guid.NewGuid().ToString()), "reportId");
            case "i1_item_no_missing":
                return (ResultFile, Edit(f, ResultFile, r => IsV1(r, x.R1, "FPG"), r => r.Remove("itemNo")), "itemNo");
            case "i2_item_no_zero":
                return (ResultFile, Edit(f, ResultFile, r => IsV1(r, x.R1, "FPG"), r => r["itemNo"] = 0), "itemNo");
            case "i3_item_no_duplicated_within_a_report":
                {
                    // 同じ報告の版1の2つの値が同じ番号を持つ。後に読まれた行で拒む
                    var rows = RowsOf(f, ResultFile);
                    var later = Math.Max(rows.FindIndex(r => IsV1(r, x.R1, "FPG")), rows.FindIndex(r => IsV1(r, x.R1, "HBA1C"))) + 1;
                    Edit(f, ResultFile, r => IsV1(r, x.R1, "FPG"), r => r["itemNo"] = (int)rows.Single(r => IsV1(r, x.R1, "HBA1C"))["itemNo"]!);
                    return (ResultFile, later, "itemNo");
                }
            case "i4_corrected_value_item_no_differs_from_version_1":
                return (ResultFile, Edit(f, ResultFile, r => (string?)r["reportId"] == x.R1 && (int?)r["versionNumber"] == 2, r => r["itemNo"] = (int)r["itemNo"]! + 1), "itemNo");
            default:
                throw new InvalidOperationException(tamper);
        }
    }

    // ======================= PR #766 の推奨（拒んだ取り込みの記録の細工・検査会社の符号・セットの名前の重なり） =======================

    [Theory]
    [Trait("Req", "#534-12")]
    [InlineData("code", "zz-‮架空の符号")]
    [InlineData("fieldName", "架空の欄​名")]
    [InlineData("accessionNo", "X-‮1234")]
    public async Task LabReview_Import_ATamperedRejectionRecordIsRefusedWithoutShowingTheValue(string field, string value)
    {
        var x = await SeedRvScenarioAsync();
        var folder = await ExportOkAsync(x.S.Tenant);
        var tampered = Clone(folder);
        Edit(tampered, RejectionFile, _ => true, r => r[field] = value);
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, tampered);

        Assert.True(exit != 0, $"拒んだ取り込みの記録の {field} を細工した書き出しが取り込まれた");
        await AssertNothingWrittenAsync(target, x.S.Tenant);
        foreach (var fragment in new[] { value, "架空の符号", "架空の欄", "1234" })
            Assert.True(!output.Contains(fragment, StringComparison.Ordinal), $"出力に細工した値が出た：{fragment}（出力：{output}）");
    }

    [Fact]
    [Trait("Req", "#534-12")]
    public async Task LabReview_Import_ADuplicatedSourceCodeIsReportedOnCodeAndADuplicatedSetNameOnName()
    {
        var x = await SeedRvScenarioAsync();
        var folder = await ExportOkAsync(x.S.Tenant);

        // 検査会社の行を複製し、ID だけを変える（符号が重なる）
        var sourceDup = Clone(folder);
        Rewrite(sourceDup, "orders/lab_result_source.ndjson", rows =>
        {
            var copy = rows[0].DeepClone().AsObject();
            copy["id"] = Guid.NewGuid().ToString();
            rows.Add(copy);
            return rows;
        });
        var (exit1, output1) = await ImportAsync(await NewTargetAsync(), sourceDup);
        Assert.True(exit1 != 0);
        Assert.True(output1.Contains("orders/lab_result_source.ndjson の 2 行目", StringComparison.Ordinal) && output1.Contains("項目 code ", StringComparison.Ordinal)
            && output1.Contains("規則 value.duplicate ", StringComparison.Ordinal), $"検査会社の符号の重なりが code の value.duplicate で出ない：{output1}");

        // 検査のセットを2つ作り、2つ目の名前を1つ目と同じにする（DB の ak_lab_set_name 任せにしない）
        var setDup = Clone(folder);
        Rewrite(setDup, "orders/lab_set.ndjson", _ =>
        [
            new JsonObject { ["id"] = "00000000-0000-4000-8000-000000000001", ["name"] = "糖尿病の定期", ["displayOrder"] = 1, ["active"] = true,
                ["updatedAt"] = "2026-12-01T00:00:00.000000Z", ["updatedBy"] = x.S.AdminStaff1.StaffId.ToString() },
            new JsonObject { ["id"] = "00000000-0000-4000-8000-000000000002", ["name"] = "糖尿病の定期", ["displayOrder"] = 2, ["active"] = true,
                ["updatedAt"] = "2026-12-01T00:00:00.000000Z", ["updatedBy"] = x.S.AdminStaff1.StaffId.ToString() },
        ]);
        var (exit2, output2) = await ImportAsync(await NewTargetAsync(), setDup);
        Assert.True(exit2 != 0);
        Assert.True(output2.Contains("orders/lab_set.ndjson の 2 行目", StringComparison.Ordinal) && output2.Contains("項目 name ", StringComparison.Ordinal)
            && output2.Contains("規則 value.duplicate ", StringComparison.Ordinal), $"セットの名前の重なりが name の value.duplicate で出ない：{output2}");
        Assert.DoesNotContain("糖尿病の定期", output2, StringComparison.Ordinal);
    }
}
