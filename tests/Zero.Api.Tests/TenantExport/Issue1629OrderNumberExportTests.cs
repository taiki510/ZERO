using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Identifiers;
using N = Zero.Api.Tests.Orders.Issue1629OrderNumbers;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// #1629（リスクA）の受入試験：依頼番号と連番の、書き出しと取り込み（SC-14 のうち番号の部分。採取・無効・取り違えは分け方の2つ目。設計メモ docs/specs/specimen-collection.md 8節）。
/// 実装より先に qa が書いた。実装の型は使わず、HTTP の API・DB の表・書き出しのファイルだけを使う。架空のデータだけを使う。
/// 設計メモにない点：ファイルの名前と項目は今ある表に倣った推測（<see cref="N"/> の N2）。取り込みの新しい規則の名前は決まっていないので照らさず、
/// 「規則と行で示して拒む・DB の例外で落ちない・値を出さない・使える医療機関も行も残らない」を見る。今ある規則（自動の結び付けの照らし）で拒むはずのものは、その名前まで照らす。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "1629")]
[Trait("Hazard", "HZ-308")]
public sealed class Issue1629OrderNumberExportTests : TenantExportTestBase
{
    private const string LabMasterResource = "Zero.Modules.Orders.Masters.zero-fictional-lab-master-2026.12.1.json";
    private const string SourceCode = "LABX";
    private const string NumberFile = "orders/lab_order_number.ndjson";
    private const string CounterFile = "orders/lab_order_number_counter.ndjson";
    private const string ReportFile = "orders/lab_report.ndjson";
    private const string AutoLinkMismatch = "orders.lab_result_auto_link_mismatch";
    private const string OtherKana = "カクウ　ジロウ";

    private static readonly string[] Tables =
    [
        "orders.lab_order_number", "orders.lab_order_number_counter", "orders.lab_report", "orders.lab_result_link", "orders.lab_result_unlink",
    ];

    /// <summary>確定の順は O1（P1）、O2（P2）、Cancelled（P1。取り消した）、Late（P1。いちばん先に作った）。Draft は下書き。</summary>
    private sealed record Scene(Scenario S, string E1, string P1, string P2, string O1, string O2, string Cancelled, string Late, string Draft)
    {
        public Guid Tenant => S.Tenant.Id;
    }

    private async Task<Scene> SceneAsync()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        using (var stream = typeof(Zero.Modules.Orders.OrdersModule).Assembly.GetManifestResourceStream(LabMasterResource)!)
        using (var reader = new StreamReader(stream))
            await Zero.Modules.Orders.OrdersModule.LoadMasterAsync(Root.Database.OwnerConnectionString, new TenantId(s.Tenant.Id), await reader.ReadToEndAsync(Ct), Ct);
        await OkJsonAsync(await s.Admin1.PostAsync("/api/admin/lab-result-sources", new JsonObject
        { ["code"] = SourceCode, ["name"] = "架空検査センター", ["format"] = "zero-fictional-v1", ["active"] = true }));
        var (p1, p2, doctor) = (s.PatientIds[0], s.PatientIds[1], s.Setup.Physician);
        async Task<string> VisitAsync(string patient) => await CreateOkAsync(s.Setup.Clerk, CreateBody(patient, s.Setup, department: s.Setup.Diabetes, visitKind: "return",
            sameDayReason: "別の診療科の受診（試験）", acknowledged: patient == p2));
        var (e1, e2) = (await VisitAsync(p1), await VisitAsync(p2));
        var late = await DraftAsync(doctor, s.Tenant.Id, e1, p1);
        var (o1, o2, cancelled) = (await DraftAsync(doctor, s.Tenant.Id, e1, p1), await DraftAsync(doctor, s.Tenant.Id, e2, p2), await DraftAsync(doctor, s.Tenant.Id, e1, p1));
        await FinalizeOrderAsync(doctor, o1, e1, p1);
        await FinalizeOrderAsync(doctor, o2, e2, p2);
        var version = await FinalizeOrderAsync(doctor, cancelled, e1, p1);
        await OkJsonAsync(await doctor.PostAsync($"/api/lab-orders/{cancelled.Id}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p1, ["encounterId"] = e1, ["expectedVersionId"] = version, ["cause"] = "other", ["reason"] = "架空の理由：出し間違い",
        }));
        await FinalizeOrderAsync(doctor, late, e1, p1);
        var draft = await DraftAsync(doctor, s.Tenant.Id, e1, p1);
        return new Scene(s, e1, p1, p2, o1.Id, o2.Id, cancelled.Id, late.Id, draft.Id);
    }

    /// <summary>番号と UUID で返った結果。自動で結び付いたもの、手で結び付けたもの（違いなし・カナの違いと理由つき）、取り消したもの、その送り直し、取消した指示のもの。</summary>
    private async Task ResultsAsync(Scene x)
    {
        var (k1, k2) = (await N.TextOfAsync(Root.Database, x.O1), await N.TextOfAsync(Root.Database, x.O2));
        await ImportLabAsync(x, "A-1", k1, x.P1);
        await ImportLabAsync(x, "A-2", x.O2, x.P2, kana: OtherKana); // UUID で返った結果は、カナが違っても結び付く
        await ImportLabAsync(x, "B-1", k1, x.P1, reason: "patient-number-missing", withNumber: false);
        await LinkByHandAsync(x, "B-1", x.P1, x.O1, null); // 番号が指す指示を選べば、違う欄はない
        await ImportLabAsync(x, "B-2", k2, x.P2, reason: "demographics-mismatch", kana: OtherKana);
        await LinkByHandAsync(x, "B-2", x.P2, x.O2, "検査会社の誤記と確かめた（試験）");
        await ImportLabAsync(x, "C-1", k1, x.P1);
        await OkJsonAsync(await x.S.Setup.Clerk.PostAsync($"/api/lab-reports/{await ReportIdAsync(x, "C-1")}/links/1/unlink", new JsonObject
        { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = x.P1, ["reason"] = "架空：検体の取り違えと検査会社から連絡" }));
        await ImportLabAsync(x, "C-2", k1, x.P1, reason: "previously-unlinked");
        await ImportLabAsync(x, "D-1", await N.TextOfAsync(Root.Database, x.Cancelled), x.P1, reason: "order-cancelled");
    }

    // ======================= 往復 =======================

    [Fact]
    [Trait("Req", "REQ-411-2")]
    [Trait("Req", "REQ-602-1")]
    public async Task SC14_numbers_the_counter_and_results_linked_by_number_survive_export_import_and_export_and_the_next_order_gets_the_next_number()
    {
        var x = await SceneAsync();
        await ResultsAsync(x);
        foreach (var (order, body) in new[] { (x.O1, 1), (x.O2, 2), (x.Cancelled, 3), (x.Late, 4) }) Assert.Equal(N.OfBody(body), await N.FindAsync(Root.Database, order));
        await N.AssertContiguousAsync(Root.Database, x.Tenant, 4);

        var before = await SnapshotOfAsync(Root.Database, x.Tenant);
        var (target, folder) = await RoundTripAsync(x.S.Tenant);
        Assert.Equal((4, 1), (RowsOf(folder, NumberFile).Count, RowsOf(folder, CounterFile).Count));
        Assert.Equal(before, await SnapshotOfAsync(target.Database, x.Tenant));
        await N.AssertContiguousAsync(target.Database, x.Tenant, 4);

        // 取り込み先からもう一度書き出しても同じ
        var (admin, _) = await ReissueAndLoginAsync(target, x.S.Tenant, x.S.AdminStaff1.User.UserId, x.S.AdminStaff1.User.DisplayName);
        var second = await ExportOkAsync(x.S.Tenant, target.Database);
        foreach (var file in new[] { NumberFile, CounterFile }) Assert.Equal(LinesOf(folder, file).Order(StringComparer.Ordinal), LinesOf(second, file).Order(StringComparer.Ordinal));

        // 取り込んだ後の確定は続きの番号になり、重ならない
        await AssertNextNumberAsync(target, admin, x, 5);
    }

    /// <summary>古い版（番号より前の版39）の書き出しには、移行と同じ決まりで番号を付ける（8節）：最初の確定の順で、取消したものも含み、下書きには付けない。</summary>
    [Fact]
    [Trait("Req", "REQ-411-2")]
    public async Task SC14_an_export_from_before_the_numbers_gets_them_in_the_order_of_finalization_and_the_next_order_continues()
    {
        var x = await SceneAsync();
        await ImportLabAsync(x, "A-2", x.O2, x.P2); // 番号より前の版の結果は、UUID だけで返っている
        var folder = await ExportOkAsync(x.S.Tenant);
        MakeVersion39(folder);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);

        foreach (var (order, body) in new (string, long?)[] { (x.O1, 1), (x.O2, 2), (x.Cancelled, 3), (x.Late, 4), (x.Draft, null) })
            Assert.Equal(body is { } b ? N.OfBody(b) : null, await N.FindAsync(target.Database, order));
        await N.AssertContiguousAsync(target.Database, x.Tenant, 4);
        var (admin, _) = await ReissueAndLoginAsync(target, x.S.Tenant, x.S.AdminStaff1.User.UserId, x.S.AdminStaff1.User.DisplayName);
        await AssertNextNumberAsync(target, admin, x, 5);
    }

    // ======================= 細工 =======================

    /// <summary>1つの場面の書き出しを1か所ずつ書き換える。書き換えないものが入ることを先に確かめ（拒まれた理由が細工であることの対照）、どの細工も何も残さずに拒まれることを見る。</summary>
    [Fact]
    [Trait("Req", "REQ-411-2")]
    [Trait("Req", "REQ-602-1")]
    [Trait("Hazard", "HZ-520")]
    public async Task SC14_exports_with_wrong_missing_skipped_duplicated_or_moved_numbers_or_a_changed_kana_are_refused_and_leave_nothing_behind()
    {
        var x = await SceneAsync();
        await ResultsAsync(x);
        var folder = await ExportOkAsync(x.S.Tenant);
        await ImportOkAsync(await NewTargetAsync(), folder);

        JsonObject Of(List<JsonObject> rows, string order) => rows.Single(r => string.Equals((string?)r["labOrderId"], order, StringComparison.OrdinalIgnoreCase));
        void Numbers(string f, Action<List<JsonObject>> edit) => Rewrite(f, NumberFile, rows => { edit(rows); return rows; });
        void Counter(string f, long last) => Rewrite(f, CounterFile, rows => { Set(Assert.Single(rows), "lastBody", last); return rows; });
        void Add(string f, string order)
        {
            Numbers(f, rows =>
            {
                var extra = (JsonObject)rows[0].DeepClone();
                extra["labOrderId"] = order;
                Set(extra, "number", N.OfBody(5));
                rows.Add(extra);
            });
            Counter(f, 5);
        }

        // (細工の名前, 書き換え, 今ある規則で拒むはずのときの規則の名前)
        var cases = new (string Name, Action<string> Tamper, string? Rule)[]
        {
            ("検査用の数字を変える", f => Numbers(f, r => Set(Of(r, x.Late), "number", N.WrongCheckDigit(N.OfBody(4)))), null),
            ("別の患者の指示と番号を入れ替える", f => Numbers(f, r => { Set(Of(r, x.O1), "number", N.OfBody(2)); Set(Of(r, x.O2), "number", N.OfBody(1)); }), AutoLinkMismatch),
            ("番号を重ねる", f => Numbers(f, r => Set(Of(r, x.Late), "number", N.OfBody(3))), null),
            ("番号を1つ飛ばす", f => { Numbers(f, r => Set(Of(r, x.Late), "number", N.OfBody(5))); Counter(f, 5); }, null),
            ("番号を1つ飛ばす（連番は行の数のまま）", f => Numbers(f, r => Set(Of(r, x.Late), "number", N.OfBody(5))), null),
            ("連番だけを進める", f => Counter(f, 5), null),
            ("連番だけを戻す", f => Counter(f, 3), null),
            ("番号と連番をそろえて上限まで進める", f => { Numbers(f, r => Set(Of(r, x.Late), "number", N.OfBody(N.LastBody))); Counter(f, N.LastBody); }, null),
            ("範囲を超える番号", f => { Numbers(f, r => Set(Of(r, x.Late), "number", N.OfBody(N.LastBody + 1))); Counter(f, N.LastBody + 1); }, null),
            ("確定した指示の番号の行を消す", f => { Numbers(f, r => r.Remove(Of(r, x.Late))); Counter(f, 3); }, null),
            ("取り消した指示の番号の行を消して詰める", f => { Numbers(f, r => { r.Remove(Of(r, x.Cancelled)); Set(Of(r, x.Late), "number", N.OfBody(3)); }); Counter(f, 3); }, null),
            ("連番の行を消す", f => Rewrite(f, CounterFile, _ => []), null),
            ("下書きの指示に番号を付ける", f => Add(f, x.Draft), null),
            ("ない指示に番号を付ける", f => Add(f, Guid.NewGuid().ToString()), null),
            ("1つの指示に2つの番号", f => Add(f, x.O1), null),
            ("番号で結び付いた報告のカナを変える", f => Rewrite(f, ReportFile, rows => { rows.Single(r => (string?)r["accessionNo"] == "A-1")["subjectNameKana"] = OtherKana; return rows; }), AutoLinkMismatch),
            ("結び付いた報告の番号を別の患者の指示の番号にする", f => Rewrite(f, ReportFile, rows => { rows.Single(r => (string?)r["accessionNo"] == "A-1")["orderRefText"] = N.TextOfBody(2); return rows; }), AutoLinkMismatch),
            ("結び付いた報告の番号の検査用の数字を変える", f => Rewrite(f, ReportFile, rows => { rows.Single(r => (string?)r["accessionNo"] == "A-1")["orderRefText"] = N.Text(N.WrongCheckDigit(13)); return rows; }), AutoLinkMismatch),
        };

        foreach (var (name, tamper, rule) in cases)
        {
            var tampered = Clone(folder);
            tamper(tampered);
            var target = await NewTargetAsync();
            var (exit, output) = await ImportAsync(target, tampered);
            Assert.True(exit != 0, $"細工「{name}」が取り込まれた");
            Assert.True(output.Contains(rule is null ? "規則 " : $"規則 {rule} ", StringComparison.Ordinal), $"細工「{name}」が、期待した形で断られていない：{output}");
            Assert.False(output.Contains("PostgresException", StringComparison.Ordinal), $"細工「{name}」が DB の例外で止まった");
            foreach (var value in new[] { x.O1, x.O2, x.Cancelled, x.Late, x.Draft, x.P1, x.P2, "K00000", "9999999", "カクウ", "架空　太" })
                Assert.False(output.Contains(value, StringComparison.OrdinalIgnoreCase), $"細工「{name}」の出力に、書き出しの中の値がある");
            foreach (var table in Tables.Append("patients.patient").Append("orders.lab_order"))
                Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", x.Tenant)));
            Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t AND status = 'active'", ("t", x.Tenant)));
        }
    }

    // ======================= 部品 =======================

    /// <summary>
    /// 今の書き出しを、版39の形（依頼番号と連番のファイルがない。#1629 より前）に直す。実装の PR で Issue345FormatVersionTests の鎖（MakeVersion38 から下）に移して、ほかの版の試験と共有する。
    /// </summary>
    private static void MakeVersion39(string folder)
    {
        string[] files = [NumberFile, CounterFile];
        foreach (var path in files)
        {
            Assert.True(File.Exists(Path.Combine(folder, path)), $"書き出しに {path} がない");
            File.Delete(Path.Combine(folder, path));
        }

        RewriteManifest(folder, m =>
        {
            Assert.Equal(40, (int)m["formatVersion"]!);
            m["formatVersion"] = 39;
            var entries = m["files"]!.AsArray();
            foreach (var entry in entries.Where(f => files.Contains((string?)f!["path"])).ToList()) entries.Remove(entry);
        });
    }

    /// <summary>数の項目を、書き出しと同じ JSON の種類（数か文字）で書き換える。</summary>
    private static void Set(JsonObject row, string field, long value)
    {
        Assert.True(row[field] is not null, $"行に {field} がない");
        row[field] = row[field]!.GetValueKind() == JsonValueKind.String ? value.ToString(CultureInfo.InvariantCulture) : value;
    }

    private async Task AssertNextNumberAsync(TargetSite target, Browser doctor, Scene x, int body)
    {
        var next = await DraftAsync(doctor, x.Tenant, x.E1, x.P1, target.Database);
        await FinalizeOrderAsync(doctor, next, x.E1, x.P1);
        Assert.Equal(N.OfBody(body), await N.FindAsync(target.Database, next.Id));
        await N.AssertContiguousAsync(target.Database, x.Tenant, body);
    }

    private static async Task<JsonNode> OkJsonAsync(HttpResponseMessage response)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage?.RequestUri}：{(int)response.StatusCode} {text}");
            return text.Length == 0 ? new JsonObject() : JsonNode.Parse(text)!;
        }
    }

    private async Task<(string Id, int Revision)> DraftAsync(Browser doctor, Guid tenant, string encounter, string patient, TestDatabase? database = null)
    {
        var release = (await TextsAsync(database ?? Root.Database, "SELECT id::text FROM orders.master_release WHERE tenant_id = @t AND kind = 'lab' AND version = '2026.12.1'", ("t", tenant))).Single();
        var created = await OkJsonAsync(await doctor.PostAsync($"{Enc}/{encounter}/lab-orders", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patient }));
        var id = (string)created["labOrderId"]!;
        var saved = await OkJsonAsync(await doctor.SendAsync(HttpMethod.Put, $"/api/lab-orders/{id}/draft", new JsonObject
        {
            ["patientId"] = patient, ["encounterId"] = encounter, ["expectedRevision"] = (int)created["revision"]!, ["timing"] = "same_day", ["destination"] = "outside",
            ["items"] = new JsonArray(new JsonObject { ["itemNo"] = 1, ["testReleaseId"] = release, ["testCode"] = "ZL0001" }),
        }));
        return (id, (int)saved["revision"]!);
    }

    private static async Task<string> FinalizeOrderAsync(Browser doctor, (string Id, int Revision) draft, string encounter, string patient) =>
        (string)(await OkJsonAsync(await doctor.PostAsync($"/api/lab-orders/{draft.Id}/finalize", new JsonObject
        { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patient, ["encounterId"] = encounter, ["expectedRevision"] = draft.Revision })))["versionId"]!;

    private int _batch;

    /// <summary>1件の結果を取り込み、結び付いた（reason が null）か、その理由で残ったかを確かめる。</summary>
    private async Task ImportLabAsync(Scene x, string accession, string orderRef, string patient, string? reason = null, string kana = "カクウ　タロウ", bool withNumber = true)
    {
        var db = Root.Database;
        var number = withNumber ? (await TextsAsync(db, "SELECT patient_number::text FROM patients.patient WHERE id = @p", ("p", Guid.Parse(patient)))).Single() : "";
        var birth = (await TextsAsync(db, "SELECT birth_date::text FROM patients.demographics_version WHERE patient_id = @p ORDER BY version DESC LIMIT 1", ("p", Guid.Parse(patient)))).Single();
        var today = (await TextsAsync(db, "SELECT (now() AT TIME ZONE 'Asia/Tokyo')::date::text")).Single();
        var row = string.Join(',', "R", accession, orderRef, number, "架空　太郎", kana, birth, "M", today, today, "HBA1C", "HbA1c", "N", "7.40", "%", "4.6", "6.2", "", "");
        var batch = ++_batch;
        var content = new MultipartFormDataContent { { new StringContent(Guid.NewGuid().ToString()), "requestId" } };
        var part = new ByteArrayContent(new UTF8Encoding(false).GetBytes(string.Create(CultureInfo.InvariantCulture, $"H,ZLR,1,{SourceCode},B-{batch:D4},2026-12-12T09:00:00+09:00\n{row}\nT,1\n")));
        part.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        content.Add(part, "file", string.Create(CultureInfo.InvariantCulture, $"result-{batch:D4}.csv"));
        await OkJsonAsync(await x.S.Setup.Clerk.SendAsync(HttpMethod.Post, "/api/lab-result-imports", content));
        Assert.Equal($"{accession} {reason ?? "linked"}", (await TextsAsync(db, "SELECT accession_no || ' ' || coalesce(unmatched_reason, initial_outcome) FROM orders.lab_report WHERE tenant_id = @t AND accession_no = @a",
            ("t", x.Tenant), ("a", accession))).Single());
    }

    private async Task LinkByHandAsync(Scene x, string accession, string patient, string order, string? reason)
    {
        var report = await ReportIdAsync(x, accession);
        var preview = await OkJsonAsync(await x.S.Setup.Clerk.GetAsync($"/api/lab-reports/{report}/link-preview?patientId={patient}"));
        await OkJsonAsync(await x.S.Setup.Clerk.PostAsync($"/api/lab-reports/{report}/links", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patient, ["expectedDemographicsVersionId"] = (string)preview["demographicsVersionId"]!, ["expectedLinkNo"] = 1,
            ["labOrderId"] = order, ["reason"] = reason,
        }));
    }

    private async Task<string> ReportIdAsync(Scene x, string accession) =>
        (await TextsAsync(Root.Database, "SELECT id::text FROM orders.lab_report WHERE tenant_id = @t AND accession_no = @a", ("t", x.Tenant), ("a", accession))).Single();

    private static async Task<List<string>> SnapshotOfAsync(TestDatabase db, Guid tenantId)
    {
        var rows = new List<string>();
        foreach (var table in Tables)
            rows.AddRange((await TextsAsync(db, $"SELECT (to_jsonb(t) - 'tenant_id')::text FROM {table} t WHERE t.tenant_id = @t ORDER BY 1", ("t", tenantId))).Select(r => $"{table} {r}"));
        return rows;
    }
}
