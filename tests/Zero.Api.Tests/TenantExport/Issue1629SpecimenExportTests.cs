using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Kernel.Identifiers;
using N = Zero.Api.Tests.Orders.Issue1629OrderNumbers;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// #1629（リスクA）の受入試験：採取・無効・取り違えの書き出しと取り込み（SC-14。番号の部分は <see cref="Issue1629OrderNumberExportTests"/>。設計メモ docs/specs/specimen-collection.md 8節）。
/// 実装より先に qa が書いた。HTTP の API・DB の表・書き出しのファイルだけを使う。架空のデータだけを使う。
/// 設計メモにない点：ファイルの名前と項目は今ある表に倣った推測（orders/表の名前.ndjson、列の camelCase）。新しい規則の名前は決まっていないので、
/// 「規則と行で示して拒む・DB の例外で落ちない・値を出さない・何も残らない」を見る。古い版（採取のない版）の書き出しは、形の版の試験（MakeVersionNN）を実装の PR が足すときに確かめる。
/// </summary>
[Trait("Issue", "1629")]
[Trait("Hazard", "HZ-308")]
[Trait("Status", "Pending")]
public sealed class Issue1629SpecimenExportTests : TenantExportTestBase
{
    private const string LabMasterResource = "Zero.Modules.Orders.Masters.zero-fictional-lab-master-2026.12.1.json";
    private const string SourceCode = "LABX";
    private const string CollectionFile = "orders/lab_specimen_collection.ndjson";
    private const string VoidFile = "orders/lab_specimen_collection_void.ndjson";
    private const string MixupFile = "orders/lab_order_specimen_mixup.ndjson";
    private const string ReasonText = "架空の理由の目印：管の貼り違い";

    private static readonly string[] Files = [CollectionFile, VoidFile, MixupFile];
    private static readonly string[] Tables = ["orders.lab_specimen_collection", "orders.lab_specimen_collection_void", "orders.lab_order_specimen_mixup"];

    private sealed record Order(string Id, string Version, string Number, string Patient, string Encounter);

    private sealed record Scene(Scenario S, string P1, string P2, string E1, string E2, IReadOnlyDictionary<string, Order> Orders, string Draft, IReadOnlyDictionary<string, string> Collections)
    {
        public Guid Tenant => S.Tenant.Id;
    }

    // ---------- 場面 ----------

    /// <summary>
    /// 設計メモ SC-14 の1件ずつ。指示（どれも血液と尿）ごとに：
    /// redo＝記録の誤りで無効 → 採り直し（尿も採った）、live＝取り違え（採取から）→ 採り直し、none＝採取の記録なしの取り違え → 採取、late＝採取 → 採取の記録なしの取り違え、
    /// first＝使えない → 採り直し → 1回目の取り違え、after＝使えない → 同じ採取の取り違え、cancelled＝採取と取り違えのある取消した指示、
    /// linked＝自動で結び付き → 取消 → 取り違え → 理由つきの手の結び付け、other＝別の患者の採取。
    /// </summary>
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
        var orders = new Dictionary<string, Order>();
        foreach (var name in new[] { "redo", "live", "none", "late", "first", "after", "cancelled", "linked", "other" })
        {
            var (p, e) = name == "other" ? (p2, e2) : (p1, e1);
            var (id, revision) = await DraftAsync(doctor, s.Tenant.Id, e, p);
            var version = (string)(await OkJsonAsync(await doctor.PostAsync($"/api/lab-orders/{id}/finalize", new JsonObject
            { ["requestId"] = NewId(), ["patientId"] = p, ["encounterId"] = e, ["expectedRevision"] = revision })))["versionId"]!;
            orders[name] = new Order(id, version, await N.TextOfAsync(Root.Database, id), p, e);
        }

        var ids = new Dictionary<string, string>();
        async Task CollectAsync(string name, string key, string specimen = "blood")
        {
            var o = orders[name];
            var body = await OkJsonAsync(await doctor.PostAsync($"/api/lab-orders/{o.Id}/collections", new JsonObject
            {
                ["requestId"] = NewId(), ["patientId"] = o.Patient, ["encounterId"] = o.Encounter, ["expectedVersionId"] = o.Version, ["orderNumber"] = o.Number,
                ["specimens"] = new JsonArray(specimen), ["accessReason"] = null,
            }));
            ids[key] = (string)body["specimens"]!.AsArray().Single(x => (string)x!["specimen"]! == specimen)!["collection"]!["collectionId"]!;
        }

        async Task VoidAsync(string name, string key, string cause) => await OkJsonAsync(await doctor.PostAsync($"/api/lab-specimen-collections/{ids[key]}/void", new JsonObject
        {
            ["requestId"] = NewId(), ["patientId"] = orders[name].Patient, ["encounterId"] = orders[name].Encounter, ["cause"] = cause, ["reason"] = ReasonText, ["accessReason"] = null,
        }));

        async Task MixupAsync(string name, string? key, string? latest = null) => await OkJsonAsync(await doctor.PostAsync($"/api/lab-orders/{orders[name].Id}/specimen-mixups", new JsonObject
        {
            ["requestId"] = NewId(), ["patientId"] = orders[name].Patient, ["encounterId"] = orders[name].Encounter, ["specimen"] = "blood", ["collectionId"] = key is null ? null : ids[key],
            ["latestCollectionId"] = latest is null ? null : ids[latest], ["reason"] = ReasonText, ["accessReason"] = null,
        }));

        await CollectAsync("redo", "redo1");
        await VoidAsync("redo", "redo1", "record_error");
        await CollectAsync("redo", "redo2");
        await CollectAsync("redo", "redoU", "urine");
        await CollectAsync("live", "live1");
        await MixupAsync("live", "live1");
        await CollectAsync("live", "live2");
        await MixupAsync("none", null);
        await CollectAsync("none", "none1");
        await CollectAsync("late", "late1");
        await MixupAsync("late", null, "late1");
        await CollectAsync("first", "first1");
        await VoidAsync("first", "first1", "unusable");
        await CollectAsync("first", "first2");
        await MixupAsync("first", "first1");
        await CollectAsync("after", "after1");
        await VoidAsync("after", "after1", "unusable");
        await MixupAsync("after", "after1");
        await CollectAsync("cancelled", "cancelled1");
        await MixupAsync("cancelled", "cancelled1");
        await OkJsonAsync(await doctor.PostAsync($"/api/lab-orders/{orders["cancelled"].Id}/cancel", new JsonObject
        {
            ["requestId"] = NewId(), ["patientId"] = p1, ["encounterId"] = e1, ["expectedVersionId"] = orders["cancelled"].Version, ["cause"] = "other", ["reason"] = "架空の理由：出し間違い",
        }));
        await CollectAsync("other", "other1");

        var clerk = s.Setup.Clerk;
        await ImportLabAsync(s, "L-1", orders["linked"]);
        var report = await ReportIdAsync(s.Tenant.Id, "L-1");
        await OkJsonAsync(await clerk.PostAsync($"/api/lab-reports/{report}/links/1/unlink", new JsonObject { ["requestId"] = NewId(), ["patientId"] = p1, ["reason"] = "架空：検体の取り違えと連絡" }));
        await CollectAsync("linked", "linked1");
        await MixupAsync("linked", "linked1");
        var preview = await OkJsonAsync(await clerk.GetAsync($"/api/lab-reports/{report}/link-preview?patientId={p1}"));
        await OkJsonAsync(await clerk.PostAsync($"/api/lab-reports/{report}/links", new JsonObject
        {
            ["requestId"] = NewId(), ["patientId"] = p1, ["expectedDemographicsVersionId"] = (string)preview["demographicsVersionId"]!, ["expectedLinkNo"] = 2, ["labOrderId"] = orders["linked"].Id,
            ["reason"] = "検査会社に確かめた（試験）",
            ["sameSpecimenUnlinkIds"] = new JsonArray(preview["sameSpecimenUnlinks"]!.AsArray().Select(u => (JsonNode?)JsonValue.Create((string)u!["linkId"]!)).ToArray()),
            ["specimenMixupIds"] = new JsonArray(preview["specimenMixups"]!.AsArray().Where(m => (string)m!["labOrderId"]! == orders["linked"].Id).Select(m => (JsonNode?)JsonValue.Create((string)m!["mixupId"]!)).ToArray()),
        }));
        var (draft, _) = await DraftAsync(doctor, s.Tenant.Id, e1, p1);
        return new Scene(s, p1, p2, e1, e2, orders, draft, ids);
    }

    // ======================= 往復 =======================

    [Fact]
    [Trait("Req", "REQ-411-1")]
    [Trait("Req", "REQ-602-1")]
    public async Task SC14_collections_voids_and_mixups_in_every_order_of_recording_survive_export_import_and_export()
    {
        var x = await SceneAsync();
        var before = await SpecimenRowsAsync(Root.Database, x.Tenant);
        // 場面に、設計メモが挙げた形が1件ずつある（前提）
        Assert.Equal((13, 6, 7), (before.Count(r => r.StartsWith(Tables[0] + " ", StringComparison.Ordinal)), before.Count(r => r.StartsWith(Tables[1] + " ", StringComparison.Ordinal)), before.Count(r => r.StartsWith(Tables[2] + " ", StringComparison.Ordinal))));
        var (target, folder) = await RoundTripAsync(x.S.Tenant);
        Assert.Equal([13, 6, 7], Files.Select(f => RowsOf(folder, f).Count));
        Assert.Equal(before, await SpecimenRowsAsync(target.Database, x.Tenant));

        var (doctor, _) = await ReissueAndLoginAsync(target, x.S.Tenant, x.S.AdminStaff1.User.UserId, x.S.AdminStaff1.User.DisplayName);
        var second = await ExportOkAsync(x.S.Tenant, target.Database);
        foreach (var file in Files) Assert.Equal(LinesOf(folder, file).Order(StringComparer.Ordinal), LinesOf(second, file).Order(StringComparer.Ordinal));

        // 取り込んだ先で、続きの操作ができる：生きている採取を無効にして、3回目を採る
        var o = x.Orders["redo"];
        await OkJsonAsync(await doctor.PostAsync($"/api/lab-specimen-collections/{x.Collections["redo2"]}/void", new JsonObject
        { ["requestId"] = NewId(), ["patientId"] = o.Patient, ["encounterId"] = o.Encounter, ["cause"] = "unusable", ["reason"] = ReasonText, ["accessReason"] = null }));
        await OkJsonAsync(await doctor.PostAsync($"/api/lab-orders/{o.Id}/collections", new JsonObject
        {
            ["requestId"] = NewId(), ["patientId"] = o.Patient, ["encounterId"] = o.Encounter, ["expectedVersionId"] = o.Version, ["orderNumber"] = o.Number, ["specimens"] = new JsonArray("blood"), ["accessReason"] = null,
        }));
        Assert.Equal(3, await CountAsync(target.Database, "SELECT max(attempt_no) FROM orders.lab_specimen_collection WHERE lab_order_id = @o", ("o", Guid.Parse(o.Id))));
    }

    // ======================= 細工 =======================

    [Fact]
    [Trait("Req", "REQ-411-1")]
    [Trait("Req", "REQ-602-1")]
    [Trait("Hazard", "HZ-001")]
    public async Task SC14_exports_whose_collections_voids_or_mixups_point_at_the_wrong_patient_order_specimen_or_turn_are_refused_and_leave_nothing_behind()
    {
        var x = await SceneAsync();
        var folder = await ExportOkAsync(x.S.Tenant);
        await ImportOkAsync(await NewTargetAsync(), folder); // 対照：書き換えなければ入る
        var c = x.Collections;
        var o = x.Orders;

        Action<string> Edit(string file, string key, string id, params (string Field, JsonNode? Value)[] changes) => f => Rewrite(f, file, rows =>
        {
            var row = rows.Single(r => (string?)r[key] == id);
            foreach (var (field, value) in changes)
            {
                Assert.True(row.ContainsKey(field), $"{file} に {field} がない");
                row[field] = value?.DeepClone();
            }

            return rows;
        });
        Action<string> Drop(string file, string key, string id) => f => Rewrite(f, file, rows =>
        {
            Assert.Equal(1, rows.RemoveAll(r => (string?)r[key] == id));
            return rows;
        });
        Action<string> Twice(string file, string key, string id, params string[] fresh) => f => Rewrite(f, file, rows =>
        {
            var extra = (JsonObject)rows.Single(r => (string?)r[key] == id).DeepClone();
            foreach (var field in fresh) extra[field] = NewId();
            rows.Add(extra);
            return rows;
        });

        var nullMixup = RowsOf(folder, MixupFile).Single(r => (string?)r["labOrderId"] == o["none"].Id);
        var cases = new (string Name, Action<string> Tamper)[]
        {
            ("採取の患者を変える", Edit(CollectionFile, "id", c["redoU"], ("patientId", x.P2))),
            ("採取の指示を同じ患者の別の指示にする", Edit(CollectionFile, "id", c["redoU"], ("labOrderId", o["after"].Id), ("specimen", "blood"), ("attemptNo", 1))),
            ("採取を別の患者の指示と患者にそろえて移す（受付は元のまま）", Edit(CollectionFile, "id", c["redoU"], ("labOrderId", o["other"].Id), ("patientId", x.P2))),
            ("採取の受付を別の患者の受付にする", Edit(CollectionFile, "id", c["redoU"], ("encounterId", x.E2))),
            ("採取の検体を指示にない種類にする", Edit(CollectionFile, "id", c["redoU"], ("specimen", "other"))),
            ("採取の検体を知らない種類にする", Edit(CollectionFile, "id", c["redoU"], ("specimen", "serum"))),
            ("採取の順の番号を飛ばす", Edit(CollectionFile, "id", c["redo2"], ("attemptNo", 3))),
            ("無効の行を消して、生きている採取を2つにする", Drop(VoidFile, "collectionId", c["redo1"])),
            ("下書きの指示に採取を付ける", Edit(CollectionFile, "id", c["redoU"], ("labOrderId", x.Draft))),
            ("無効の行がある採取を消す", Drop(CollectionFile, "id", c["redo1"])),
            ("取り違えの患者を変える", Edit(MixupFile, "collectionId", c["live1"], ("patientId", x.P2))),
            ("取り違えが指す採取を、別の患者の採取にする", Edit(MixupFile, "id", (string)nullMixup["id"]!, ("collectionId", c["other1"]))),
            ("取り違えが指す採取を、別の指示の採取にする", Edit(MixupFile, "id", (string)nullMixup["id"]!, ("collectionId", c["redo1"]))),
            ("取り違えが、無効になっていない採取を指す", Edit(MixupFile, "id", (string)nullMixup["id"]!, ("collectionId", c["none1"]))),
            ("取り違えの検体を指示にない種類にする", Edit(MixupFile, "id", (string)nullMixup["id"]!, ("specimen", "other"))),
            ("取り違えの理由を空白にする", Edit(MixupFile, "id", (string)nullMixup["id"]!, ("reason", " 　 "))),
            ("「採取の記録なし」の取り違えを2行にする", Twice(MixupFile, "id", (string)nullMixup["id"]!, "id", "requestId")),
            ("同じ採取の取り違えを2行にする", Twice(MixupFile, "collectionId", c["after1"], "id", "requestId")),
            ("取り違えの行を消して、区分だけを残す", Drop(MixupFile, "collectionId", c["live1"])),
            ("無効の患者を変える", Edit(VoidFile, "collectionId", c["redo1"], ("patientId", x.P2))),
            ("無効の区分を、取り違えの行のないまま取り違えにする", Edit(VoidFile, "collectionId", c["redo1"], ("cause", "patient_mixup"))),
            ("無効の理由を消す", Edit(VoidFile, "collectionId", c["redo1"], ("reason", null))),
            ("取り違えの無効を、別の採取の取り違えに付け替える", Edit(VoidFile, "collectionId", c["live1"], ("mixupId", (string)nullMixup["id"]!))),
        };
        foreach (var (name, tamper) in cases)
        {
            var tampered = Clone(folder);
            tamper(tampered);
            var target = await NewTargetAsync();
            var (exit, output) = await ImportAsync(target, tampered);
            Assert.True(exit != 0, $"細工「{name}」が取り込まれた");
            Assert.True(output.Contains("規則 ", StringComparison.Ordinal), $"細工「{name}」が、規則の名前で断られていない：{output}");
            Assert.False(output.Contains("PostgresException", StringComparison.Ordinal), $"細工「{name}」が DB の例外で止まった");
            foreach (var value in c.Values.Concat(o.Values.Select(v => v.Id)).Concat([x.Draft, x.P1, x.P2, x.E1, x.E2, (string)nullMixup["id"]!, ReasonText, "serum", "K00000", "架空　太"]))
                Assert.False(output.Contains(value, StringComparison.OrdinalIgnoreCase), $"細工「{name}」の出力に、書き出しの中の値がある");
            foreach (var table in Tables.Append("patients.patient").Append("orders.lab_order"))
                Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", x.Tenant)));
            Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t AND status = 'active'", ("t", x.Tenant)));
        }
    }

    // ======================= 部品 =======================

    private static string NewId() => Guid.NewGuid().ToString();

    private static async Task<JsonNode> OkJsonAsync(HttpResponseMessage response)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage?.RequestUri}：{(int)response.StatusCode} {text}");
            return text.Length == 0 ? new JsonObject() : JsonNode.Parse(text)!;
        }
    }

    /// <summary>HbA1c（血液）と尿中アルブミン（尿）の下書き。</summary>
    private async Task<(string Id, int Revision)> DraftAsync(Browser doctor, Guid tenant, string encounter, string patient)
    {
        var release = (await TextsAsync(Root.Database, "SELECT id::text FROM orders.master_release WHERE tenant_id = @t AND kind = 'lab' AND version = '2026.12.1'", ("t", tenant))).Single();
        var created = await OkJsonAsync(await doctor.PostAsync($"{Enc}/{encounter}/lab-orders", new JsonObject { ["requestId"] = NewId(), ["patientId"] = patient }));
        var id = (string)created["labOrderId"]!;
        JsonObject Item(int no, string code) => new() { ["itemNo"] = no, ["testReleaseId"] = release, ["testCode"] = code };
        var saved = await OkJsonAsync(await doctor.SendAsync(HttpMethod.Put, $"/api/lab-orders/{id}/draft", new JsonObject
        {
            ["patientId"] = patient, ["encounterId"] = encounter, ["expectedRevision"] = (int)created["revision"]!, ["timing"] = "same_day", ["destination"] = "outside",
            ["items"] = new JsonArray(Item(1, "ZL0001"), Item(2, "ZL0012")),
        }));
        return (id, (int)saved["revision"]!);
    }

    /// <summary>その指示の番号で返った結果を1件取り込み、自動で結び付いたことを確かめる。</summary>
    private async Task ImportLabAsync(Scenario s, string accession, Order o)
    {
        var db = Root.Database;
        var number = (await TextsAsync(db, "SELECT patient_number::text FROM patients.patient WHERE id = @p", ("p", Guid.Parse(o.Patient)))).Single();
        var birth = (await TextsAsync(db, "SELECT birth_date::text FROM patients.demographics_version WHERE patient_id = @p ORDER BY version DESC LIMIT 1", ("p", Guid.Parse(o.Patient)))).Single();
        var today = (await TextsAsync(db, "SELECT (now() AT TIME ZONE 'Asia/Tokyo')::date::text")).Single();
        var row = string.Join(',', "R", accession, o.Number, number, "架空　太郎", "カクウ　タロウ", birth, "M", today, today, "HBA1C", "HbA1c", "N", "7.40", "%", "4.6", "6.2", "", "");
        var content = new MultipartFormDataContent { { new StringContent(NewId()), "requestId" } };
        var part = new ByteArrayContent(new UTF8Encoding(false).GetBytes(string.Create(CultureInfo.InvariantCulture, $"H,ZLR,1,{SourceCode},B-{accession},2026-12-12T09:00:00+09:00\n{row}\nT,1\n")));
        part.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        content.Add(part, "file", "result.csv");
        await OkJsonAsync(await s.Setup.Clerk.SendAsync(HttpMethod.Post, "/api/lab-result-imports", content));
        Assert.Equal("linked", (await TextsAsync(db, "SELECT coalesce(unmatched_reason, initial_outcome) FROM orders.lab_report WHERE tenant_id = @t AND accession_no = @a", ("t", s.Tenant.Id), ("a", accession))).Single());
    }

    private async Task<string> ReportIdAsync(Guid tenant, string accession) =>
        (await TextsAsync(Root.Database, "SELECT id::text FROM orders.lab_report WHERE tenant_id = @t AND accession_no = @a", ("t", tenant), ("a", accession))).Single();

    private static async Task<List<string>> SpecimenRowsAsync(TestDatabase db, Guid tenantId)
    {
        var rows = new List<string>();
        foreach (var table in Tables)
            rows.AddRange((await TextsAsync(db, $"SELECT (to_jsonb(t) - 'tenant_id')::text FROM {table} t WHERE t.tenant_id = @t ORDER BY 1", ("t", tenantId))).Select(r => $"{table} {r}"));
        return rows;
    }
}
