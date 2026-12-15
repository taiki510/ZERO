using System.Collections;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Orders;
using static Zero.Api.Tests.TenantExport.OrdersExportCatalog;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 病名を医療機関単位の書き出し・取り込みに入れる（#554、リスクA、M3-24）の受入試験。根拠は docs/specs/tenant-export.md 15.10 の1（病名を範囲に足す）と 15節全体（処方の同じ形）、
/// diseases.md 5節・12節・書き出しの行（「処方メモ 12節の P-5 と同じ形」）、ADR-0039。危険事象は HZ-308（病名版。取り込みで病名・病名の版が別の患者・別の受付・別の職員に結び付く）・
/// HZ-309・HZ-310 の病名版・HZ-302（取り込みで別の医療機関のデータに触れる）。
/// 実装より先に、実装者とは独立に qa が書いた。実装の前なので、ほとんどの試験は落ちた（実装の PR で Status=Pending を外した）。
///
/// 実装の型はまだないので、運用者の手順（--export-tenant / --import-tenant）・HTTP の API・DB の表・書き出しのファイルだけを使う。例外は2つで、設計メモが名前を決めている口
/// <c>Zero.Modules.Orders.IPortableDiseaseCheck</c>（16.3）を名前で探して（リフレクションで）呼ぶことと、今ある公開の読み <c>IEncounterDiseasesForBilling.ListAsync</c> を呼ぶこと（16.9 の4・6）。
/// 病名の書き出しの形・拒む規則の符号・確かめる順は、tenant-export.md 16節（PR #575）に合わせた。最初の版（設計メモに病名の節がなかったとき）の推測 Q1〜Q6 は、
/// Q4 を除いて 16節のとおりだった。Q4（病名固有の規則を符号の族で照らす）はやめ、16.5 の符号で照らす（16.9 の1）：
/// <list type="bullet">
/// <item>ファイルは orders/disease.ndjson・disease_content.ndjson・disease_content_modifier.ndjson・disease_version.ndjson。項目名は列名の lowerCamelCase。
///    版の ID は出典と版の文字で書く（16.4）。マスタの版は orders/master_reference.ndjson の kind = 'disease' の行（版7から）。形の版は8（16.6。実装では #542 が先に8を使ったので9）。</item>
/// <item>拒んだときの出力は、Issue447 の Q1 と同じ形（「ファイル の 行目 の項目 … が規則 … に反しています」）。</item>
/// <item>16.5 の符号のそれぞれに、それで拒まれる細工を1つ以上置く（d1〜d26・p1〜p3。15.9 の4の決まり）。同じ行が2つの規則に当たる細工は、16.5 の確かめる順で先の符号で照らす。</item>
/// </list>
/// 受入条件の「病名・病名の版が別の患者・別の受付に結び付かない」を確かめる試験は、(1) 患者・受付の組の細工、(2) 版の受付の細工、(3) 版の連なりの細工、(4) 別の医療機関の ID の細工、
/// (5) 乱数で操作の順番を入れ替えた往復、(6) Orders の口 IPortableDiseaseCheck を直接呼ぶ、の6つの形で置く。会計連携の明細・「直した」の記録が病名の版を指す参照の取り込みの確かめは
/// Issue554BillingLinkDiseaseExportTests（16.9 の3）。
/// 架空のデータだけを使う。
/// </summary>
[Trait("Issue", "554")]
public sealed class Issue554DiseaseExportTests : TenantExportTestBase
{
    private const string DiseaseFile = "orders/disease.ndjson";
    private const string ContentFile = "orders/disease_content.ndjson";
    private const string ModifierFile = "orders/disease_content_modifier.ndjson";
    private const string VersionFile = "orders/disease_version.ndjson";
    private const string MasterReferenceFile = "orders/master_reference.ndjson";
    private const string DiseaseMasterResource = "Zero.Modules.Orders.Masters.zero-fictional-disease-master-2026.12.1.json";
    private const string DiseaseMasterVersion = "2026.12.1";

    private const string T2dm = "ZD0001";
    private const string Htn = "ZD0002";
    private const string Lipid = "ZD0003";
    private const string Uri = "ZD0004";
    private const string ModAcute = "ZM0001";
    private const string ModPostOp = "ZM0102";
    private const string UnavailableDisease = "ZD0901"; // 埋め込みの目録の 2026.12.1 の available = false の病名
    private const string UnavailableModifier = "ZM0101"; // 同じく available = false の修飾語
    private const string Started = "2025-04-01";
    private const string OutcomeDay = "2025-10-01";

    private static readonly string[] DiseaseTables = ["orders.disease", "orders.disease_content", "orders.disease_content_modifier", "orders.disease_version"];
    private static readonly string[] AllDiseaseFiles = [DiseaseFile, ContentFile, ModifierFile, VersionFile];

    // ======================= 場面（通常の API で作る） =======================

    /// <summary>病名の場面の中の ID（細工の試験が読む）。</summary>
    private sealed record DzScenario(
        Scenario S, Guid Release,
        string D1, string V1a, string V1b, string V1c,      // p1：2型糖尿病（修飾語2つ・主病）。付ける → 疑い・主病を変える（updated）→ 転帰（outcome）
        string D2, string V2a, string V2b,                  // p1：本態性高血圧症（疑い）。付ける → 別の病名に直す（corrected）
        string D3, string V3a,                              // p2：未コード化の病名
        string D4, string V4a,                              // p3：急性上気道炎（修飾語なし）
        string E1a, string E1b, string E1c, string E2, string E3, string E4,
        int LaterDemographicsVersion)
    {
        public string P1 => S.PatientIds[0];

        public string P2 => S.PatientIds[1];

        public string P3 => S.PatientIds[2];
    }

    private async Task LoadDiseaseMasterAsync(TestTenant tenant, TestDatabase? db = null, string version = DiseaseMasterVersion)
    {
        db ??= Root.Database;
        var resource = $"Zero.Modules.Orders.Masters.zero-fictional-disease-master-{version}.json";
        using var stream = typeof(Zero.Modules.Orders.OrdersModule).Assembly.GetManifestResourceStream(resource)
            ?? throw new Xunit.Sdk.XunitException($"埋め込みの病名のマスタ {version} がない（2026.12.1 は #466、2026.12.2 は #554 の実装の PR で入る）");
        using var reader = new StreamReader(stream);
        await Zero.Modules.Orders.OrdersModule.LoadMasterAsync(db.OwnerConnectionString, new TenantId(tenant.Id), await reader.ReadToEndAsync(Ct), Ct);
    }

    private static async Task<Guid> DiseaseReleaseOfAsync(TestDatabase db, Guid tenantId, string version = DiseaseMasterVersion) =>
        Guid.Parse((await TextsAsync(db, "SELECT id::text FROM orders.master_release WHERE tenant_id = @t AND kind = 'disease' AND version = @v", ("t", tenantId), ("v", version))).Single());

    private static JsonObject Coded(Guid release, string code) => new() { ["coded"] = true, ["releaseId"] = release.ToString(), ["code"] = code };

    private static JsonObject Uncoded(string text) => new() { ["coded"] = false, ["text"] = text };

    private static JsonObject Mod(Guid release, string code) => new() { ["releaseId"] = release.ToString(), ["code"] = code };

    private static JsonObject DiseaseBody(JsonObject name, JsonObject[]? modifiers = null, bool suspected = false, bool primary = false, string outcome = "none", string? outcomeOn = null)
    {
        var o = new JsonObject { ["kind"] = outcome };
        if (outcomeOn is not null) o["on"] = outcomeOn;
        return new JsonObject
        {
            ["name"] = name,
            ["modifiers"] = new JsonArray((modifiers ?? []).Select(x => (JsonNode?)x).ToArray()),
            ["startedOn"] = Started,
            ["suspected"] = suspected,
            ["primary"] = primary,
            ["outcome"] = o,
        };
    }

    private static async Task<JsonNode> CreatedAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode} {text}");
        return JsonNode.Parse(text)!;
    }

    private static async Task<(string DiseaseId, string VersionId)> AddAsync(Browser doctor, string encounterId, string patientId, JsonObject disease)
    {
        var json = await CreatedAsync(await doctor.PostAsync($"{Enc}/{encounterId}/diseases", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["disease"] = disease.DeepClone(),
        }));
        return ((string)json["diseaseId"]!, (string)json["versionId"]!);
    }

    private static async Task<string> ChangeAsync(Browser doctor, string diseaseId, string patientId, string encounterId, string expectedVersionId, string kind, JsonObject disease, string? reason = null)
    {
        var body = new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId,
            ["expectedVersionId"] = expectedVersionId, ["changeKind"] = kind, ["disease"] = disease.DeepClone(),
        };
        if (reason is not null) body["correctionReason"] = reason;
        return (string)(await CreatedAsync(await doctor.PostAsync($"/api/diseases/{diseaseId}/versions", body)))["versionId"]!;
    }

    private static async Task<string> NewEncounterAsync(Setup setup, string patientId, Scenario s) =>
        await CreateOkAsync(setup.Clerk, CreateBody(patientId, setup, department: setup.Diabetes, visitKind: "return", sameDayReason: "別の診療科の受診（試験）",
            acknowledged: patientId == s.PatientIds[1] || patientId == s.PatientIds[3]));

    /// <summary>
    /// 7.3節の場面（患者4人。<see cref="TenantExportTestBase.SeedScenarioAsync"/>）に、病名の場面を足す。埋め込みの病名のマスタ 2026.12.1 を読み込み、
    /// 変える操作の4つの種類（added・updated・outcome・corrected）がすべて出るようにする。
    /// D1（p1）：2型糖尿病（急性・術後の修飾語、主病）→ 疑いを付ける（updated。別の受付）→ 治癒の転帰（outcome。さらに別の受付）。
    /// D2（p1）：本態性高血圧症（疑い）→ 脂質異常症に直す（corrected。理由つき）。D3（p2）：未コード化の病名。D4（p3）：急性上気道炎。
    /// 最後に p1 の連絡先を訂正する（病名の確定の後に記録した基本情報の版。細工 d4 で使う）。
    /// </summary>
    private async Task<DzScenario> SeedDzScenarioAsync(string code = "kakuu-01", string name = "架空第一クリニック", string marker = "", int slot = 0)
    {
        var s = await SeedScenarioAsync(code, name, marker, slot);
        var setup = s.Setup;
        var doc = setup.Physician;
        await LoadDiseaseMasterAsync(s.Tenant);
        var release = await DiseaseReleaseOfAsync(Root.Database, s.Tenant.Id);
        var (p1, p2, p3) = (s.PatientIds[0], s.PatientIds[1], s.PatientIds[2]);

        var e1a = await NewEncounterAsync(setup, p1, s);
        var (d1, v1a) = await AddAsync(doc, e1a, p1, DiseaseBody(Coded(release, T2dm), [Mod(release, ModAcute), Mod(release, ModPostOp)], primary: true));
        var (d2, v2a) = await AddAsync(doc, e1a, p1, DiseaseBody(Coded(release, Htn), suspected: true));
        var e1b = await NewEncounterAsync(setup, p1, s);
        var v1b = await ChangeAsync(doc, d1, p1, e1b, v1a, "updated", DiseaseBody(Coded(release, T2dm), [Mod(release, ModAcute), Mod(release, ModPostOp)], suspected: true, primary: true));
        var v2b = await ChangeAsync(doc, d2, p1, e1b, v2a, "corrected", DiseaseBody(Coded(release, Lipid), suspected: true), "病名の入力の誤り（試験）");
        var e1c = await NewEncounterAsync(setup, p1, s);
        var v1c = await ChangeAsync(doc, d1, p1, e1c, v1b, "outcome", DiseaseBody(Coded(release, T2dm), [Mod(release, ModAcute), Mod(release, ModPostOp)], suspected: true, primary: true, outcome: "cured", outcomeOn: OutcomeDay));

        var e2 = await NewEncounterAsync(setup, p2, s);
        var (d3, v3a) = await AddAsync(doc, e2, p2, DiseaseBody(Uncoded("架空の未コード化病名")));
        var e3 = await NewEncounterAsync(setup, p3, s);
        var (d4, v4a) = await AddAsync(doc, e3, p3, DiseaseBody(Coded(release, Uri)));

        var opened = await OpenAsync(setup.Clerk, p1);
        using (var corrected = await CorrectAsync(setup.Clerk, p1, opened, phone: "000-0000-6666"))
            Assert.Equal(HttpStatusCode.Created, corrected.StatusCode);
        var later = int.Parse((await TextsAsync(Root.Database, "SELECT max(version)::text FROM patients.demographics_version WHERE patient_id = @p", ("p", Guid.Parse(p1)))).Single(), CultureInfo.InvariantCulture);

        return new DzScenario(s, release, d1, v1a, v1b, v1c, d2, v2a, v2b, d3, v3a, d4, v4a, e1a, e1b, e1c, e2, e3, e3, later);
    }

    /// <summary>病名の4つの表の全行を、全部の列で比べられる文字列にして読む（版の ID は (種類, 出典, 版) の文字に置き換える）。</summary>
    private static async Task<SortedDictionary<string, List<string>>> DiseaseSnapshotAsync(TestDatabase db, Guid tenantId)
    {
        const string Rel = "(SELECT r.kind || '/' || r.source || '/' || r.version FROM orders.master_release r WHERE r.tenant_id = t.tenant_id AND r.id = {0})";
        var result = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var table in DiseaseTables)
        {
            var drop = table switch
            {
                "orders.disease_content" => " - 'disease_release_id'",
                "orders.disease_content_modifier" => " - 'modifier_release_id'",
                _ => "",
            };
            var extra = table switch
            {
                "orders.disease_content" => " || ' ' || coalesce(" + string.Format(CultureInfo.InvariantCulture, Rel, "t.disease_release_id") + ", '-')",
                "orders.disease_content_modifier" => " || ' ' || " + string.Format(CultureInfo.InvariantCulture, Rel, "t.modifier_release_id"),
                _ => "",
            };
            result[table] = await TextsAsync(db, $"SELECT (to_jsonb(t) - 'tenant_id'{drop})::text{extra} FROM {table} t WHERE t.tenant_id = @t ORDER BY 1", ("t", tenantId));
        }

        return result;
    }

    private static void AssertDiseaseSnapshotsEqual(SortedDictionary<string, List<string>> expected, SortedDictionary<string, List<string>> actual, string because)
    {
        foreach (var (table, rows) in expected)
            Assert.True(rows.SequenceEqual(actual[table]), $"{because} 表 {table} の行が元と違う（元 {rows.Count} 行、取り込み先 {actual[table].Count} 行）");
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

    /// <summary>行を id の順（書き出しの並べ方）の位置に足し、その行の番号を返す。</summary>
    private static int InsertSorted(string folder, string file, JsonObject row)
    {
        var line = 0;
        Rewrite(folder, file, rows =>
        {
            var i = rows.FindIndex(r => string.CompareOrdinal((string?)r["id"], (string?)row["id"]) > 0);
            if (i < 0) i = rows.Count;
            rows.Insert(i, row);
            line = i + 1;
            return rows;
        });
        return line;
    }

    /// <summary>埋め込みの病名のマスタ 2026.12.1 の病名の名前（細工で名前の規則を通すため）。</summary>
    private static string MasterDiseaseName(string code)
    {
        using var stream = typeof(Zero.Modules.Orders.OrdersModule).Assembly.GetManifestResourceStream(DiseaseMasterResource)
            ?? throw new Xunit.Sdk.XunitException("埋め込みの病名のマスタがない");
        var master = JsonNode.Parse(stream)!;
        return (string)master["diseases"]!.AsArray().Single(d => (string?)d!["code"] == code)!["name"]!;
    }

    /// <summary>その医療機関の病名の行がなく、医療機関は有効でない。tenantCreated が false なら、医療機関の行もない。</summary>
    private static async Task AssertNothingWrittenAsync(TargetSite target, TestTenant tenant, bool tenantCreated)
    {
        foreach (var table in DiseaseTables.Append("patients.patient").Append("records.clinical_record"))
            Assert.True(await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", tenant.Id)) == 0, $"{table} に行が入った");
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t AND status = 'active'", ("t", tenant.Id)));
        if (!tenantCreated)
            Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t", ("t", tenant.Id)));
    }

    private static void AssertNoValues(string output, DzScenario x)
    {
        foreach (var fragment in new[] { "太郎", "太朗", "カクウ", "架空県", "糖尿病", "高血圧", "未コード化", "急性", CatalogSource, x.P1, x.P2, x.P3, x.D1, x.V1a })
            Assert.True(!output.Contains(fragment, StringComparison.Ordinal), $"出力に値が出た：{fragment}");
    }

    // ======================= 1. 往復（受入条件：病名が範囲に入る） =======================

    [Fact]
    [Trait("Req", "#554-1")]
    [Trait("Hazard", "HZ-308")]
    public async Task Disease_RoundTrip_AllDiseaseItemTypesSurviveExportAndImport()
    {
        var x = await SeedDzScenarioAsync();
        var db = Root.Database;
        var t = x.S.Tenant.Id;

        // 最初に、場面がそろったことを確かめる（符号が全部出ていなければ、元と比べる試験が見逃す）
        foreach (var table in DiseaseTables)
            Assert.True(await CountAsync(db, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", t)) > 0, $"場面に {table} の行がない");
        Assert.Equal(["added", "corrected", "outcome", "updated"], (await TextsAsync(db, "SELECT DISTINCT change_kind FROM orders.disease_version WHERE tenant_id = @t ORDER BY 1", ("t", t))));
        Assert.Equal(["cured", "none"], (await TextsAsync(db, "SELECT DISTINCT outcome FROM orders.disease_content WHERE tenant_id = @t ORDER BY 1", ("t", t))));
        Assert.True(await CountAsync(db, "SELECT count(*) FROM orders.disease_content WHERE tenant_id = @t AND disease_code IS NULL", ("t", t)) > 0, "未コード化の病名がない");
        Assert.True(await CountAsync(db, "SELECT count(*) FROM orders.disease_content WHERE tenant_id = @t AND disease_code IS NOT NULL", ("t", t)) > 0, "コード化した病名がない");
        Assert.Equal(["prefix", "suffix"], (await TextsAsync(db, """
            SELECT DISTINCT m.position FROM orders.disease_content_modifier c JOIN orders.disease_modifier_master m
              ON m.tenant_id = c.tenant_id AND m.release_id = c.modifier_release_id AND m.code = c.modifier_code WHERE c.tenant_id = @t ORDER BY 1
            """, ("t", t))));
        Assert.True(await CountAsync(db, "SELECT count(*) FROM orders.disease_version WHERE tenant_id = @t AND version_number >= 3", ("t", t)) > 0, "版の連なりの長さ3の病名がない");
        Assert.True(await CountAsync(db, "SELECT count(*) FROM orders.disease_version WHERE tenant_id = @t AND correction_reason IS NOT NULL", ("t", t)) > 0, "訂正の理由つきの版がない");

        var original = await DiseaseSnapshotAsync(db, t);
        var originalAll = await SnapshotAsync(db, t);
        var (target, folder) = await RoundTripAsync(x.S.Tenant);

        // (1) 行の比較（病名の4つの表。ID・版の番号・日時・転帰・修飾語の並び・訂正の理由・確定した職員・基本情報の版）
        AssertDiseaseSnapshotsEqual(original, await DiseaseSnapshotAsync(target.Database, t), "取り込み先");
        AssertSnapshotsEqual(originalAll, await SnapshotAsync(target.Database, t), "取り込み先（範囲の全部）");

        // (2) 書き出すファイルが4つあり、行の数が元と同じ。項目名は表の列に1対1（版の ID の列は出典と版の文字になる）
        foreach (var (table, file) in new[] { ("orders.disease", DiseaseFile), ("orders.disease_content", ContentFile), ("orders.disease_content_modifier", ModifierFile), ("orders.disease_version", VersionFile) })
            Assert.Equal(await CountAsync(db, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", t)), RowsOf(folder, file).Count);
        foreach (var row in RowsOf(folder, ContentFile))
            Assert.True((row["diseaseCode"] is null) == (row["diseaseMasterSource"] is null) && (row["diseaseCode"] is null) == (row["diseaseMasterVersion"] is null), "病名の版が「全部 null か全部ある」になっていない");

        // (3) 書き出し直しのバイト一致
        var again = await ExportOkAsync(x.S.Tenant, target.Database);
        foreach (var file in AllDiseaseFiles.Append(MasterReferenceFile))
            Assert.True(File.ReadAllBytes(Path.Combine(folder, file)).SequenceEqual(File.ReadAllBytes(Path.Combine(again, file))), $"{file} を書き出し直すと、バイト列が元の書き出しと違う");
    }

    [Fact]
    [Trait("Req", "#554-1")]
    [Trait("Hazard", "HZ-309")]
    public async Task Disease_Export_ManifestPutsDiseasesInScopeAndWritesNoMasterRows()
    {
        var x = await SeedDzScenarioAsync();
        var folder = await ExportOkAsync(x.S.Tenant);
        var manifest = ManifestOf(folder);

        // 実装の PR で：#542 が先に版8（会計済み）を使ったので、病名を足した版は9（16.6 の「先に別の変更が版を上げていれば、その次」）。8 のままでは確かめにならないので 9 にした
        Assert.True((int)manifest["formatVersion"]! >= 9, "形の版が上がっていない（15.10 の1。形を変えたら版を上げる）");
        var excluded = manifest["scope"]!["excluded"]!.AsArray().Select(a => (string?)a!["area"]).Order().ToArray();
        Assert.Equal(["auth_history", "settings"], excluded); // 検査（orders_lab）は #733 で範囲に入った。orders_disease は範囲の中になった。care は #560 で、保険の記録（#90）は #612 で範囲に入った（17.6・4.2）。検査の指示（#532）は後続まで範囲の外
        Assert.DoesNotContain("orders_disease", excluded);

        // 病名を指す参照（会計連携の明細・「直した」の記録）は、範囲の中の参照になるので、範囲の外の参照の一覧から外れる（15.10 の1）
        var external = manifest["externalReferences"]!.AsArray();
        Assert.DoesNotContain(external, r => (string?)r!["target"] is "orders.disease" or "orders.disease_version");
        Assert.DoesNotContain(external, r => (string?)r!["field"] is "diseaseId" or "diseaseVersionId" or "diseaseVersions");

        var listed = manifest["files"]!.AsArray().Select(f => (string)f!["path"]!).ToHashSet();
        foreach (var file in AllDiseaseFiles) Assert.Contains(file, listed);

        // マスタの行（病名・修飾語）は書かず、出典と版の文字で参照する
        Assert.DoesNotContain(FilesOf(folder), f => f.Contains("disease_master", StringComparison.Ordinal) || f.Contains("disease_modifier_master", StringComparison.Ordinal));
        var raw = string.Concat(AllDiseaseFiles.Select(f => File.ReadAllText(Path.Combine(folder, f))));
        foreach (var kana in await TextsAsync(Root.Database, "SELECT name_kana FROM orders.disease_master WHERE tenant_id = @t UNION SELECT name_kana FROM orders.disease_modifier_master WHERE tenant_id = @t", ("t", x.S.Tenant.Id)))
            Assert.DoesNotContain(kana, raw, StringComparison.Ordinal); // マスタの行にしかない値（読み）が出ない
        Assert.DoesNotContain(x.Release.ToString(), raw, StringComparison.Ordinal); // 版の ID は書かない（取り込み先で引き直す）
        var disease = RowsOf(folder, MasterReferenceFile).Where(r => (string?)r["kind"] == "disease").ToList();
        var reference = Assert.Single(disease);
        Assert.Equal(CatalogSource, (string?)reference["source"]);
        Assert.Equal(DiseaseMasterVersion, (string?)reference["version"]);
        Assert.True((bool)reference["current"]!);
        Assert.Matches("^[0-9a-f]{64}$", (string?)reference["contentSha256"] ?? "");
    }

    [Fact]
    [Trait("Req", "#554-1")]
    [Trait("Hazard", "HZ-308")]
    public async Task Disease_RoundTrip_ImportedDiseasesAreListedTheSameAndTheVersionChainContinuesInTheTarget()
    {
        // 取り込み先で、病名の一覧が元と同じに見え、版の連なりの続き（今の版を指して変える）が書ける
        var x = await SeedDzScenarioAsync();
        var adminUser = x.S.AdminStaff1.User;
        var before = new Dictionary<string, string>();
        foreach (var e in new[] { x.E1a, x.E2, x.E3 })
            before[$"{Enc}/{e}/diseases"] = Normalize(await BodyOkAsync(x.S.Admin1, $"{Enc}/{e}/diseases"));

        var (target, _) = await RoundTripAsync(x.S.Tenant);
        var (admin, _) = await ReissueAndLoginAsync(target, x.S.Tenant, adminUser.UserId, adminUser.DisplayName);
        foreach (var (path, body) in before)
            Assert.Equal(body, Normalize(await BodyOkAsync(admin, path)));

        // D4（p3。管理者一は医師の職種も持つ）の今の版（取り込んだ版 V4a）に、新しい版を足す。版の番号は2
        var release = await DiseaseReleaseOfAsync(target.Database, x.S.Tenant.Id);
        var next = await ChangeAsync(admin, x.D4, x.P3, x.E4, x.V4a, "updated", DiseaseBody(Coded(release, Uri), suspected: true));
        Assert.Equal("2", (await TextsAsync(target.Database, "SELECT version_number::text FROM orders.disease_version WHERE id = @v", ("v", Guid.Parse(next)))).Single());

        // 古い版（V1a。今の版でない）を指して変えると、取り込み先でも 409 で、何も書かれない（版の連なりが枝分かれしない）
        var count = await CountAsync(target.Database, "SELECT count(*) FROM orders.disease_version WHERE tenant_id = @t", ("t", x.S.Tenant.Id));
        using (var conflict = await admin.PostAsync($"/api/diseases/{x.D1}/versions", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = x.P1, ["encounterId"] = x.E1c, ["expectedVersionId"] = x.V1a, ["changeKind"] = "updated",
            ["disease"] = DiseaseBody(Coded(release, T2dm), [Mod(release, ModAcute), Mod(release, ModPostOp)], primary: true, outcome: "cured", outcomeOn: OutcomeDay),
        }))
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal(count, await CountAsync(target.Database, "SELECT count(*) FROM orders.disease_version WHERE tenant_id = @t", ("t", x.S.Tenant.Id)));

        static string Normalize(string body) => WithoutServerNow(WithoutTrace(body));
    }

    // ======================= 2. マスタ（受入条件：病名のマスタは出典と版で参照する。ADR-0039） =======================

    [Theory]
    [Trait("Req", "#554-2")]
    [Trait("Hazard", "HZ-309")]
    [Trait("Hazard", "HZ-310")]
    [InlineData("hash", "orders.master_content_mismatch")]
    [InlineData("published_on", "orders.master_content_mismatch")]
    [InlineData("unknown_version", "orders.master_release_unavailable")]
    [InlineData("no_current", "orders.master_current_missing")]
    [InlineData("line_version_not_in_reference", "reference.missing")]
    public async Task Disease_Import_StopsBeforeWritingWhenTheDiseaseMasterReferenceIsWrong(string tamper, string rule)
    {
        var x = await SeedDzScenarioAsync();
        var folder = Clone(await ExportOkAsync(x.S.Tenant));
        string file;
        int line;
        switch (tamper)
        {
            case "hash":
                file = MasterReferenceFile;
                line = Edit(folder, file, r => (string?)r["kind"] == "disease", r => r["contentSha256"] = new string('0', 64));
                break;
            case "published_on":
                file = MasterReferenceFile;
                line = Edit(folder, file, r => (string?)r["kind"] == "disease", r => r["publishedOn"] = "2020-01-01");
                break;
            case "unknown_version":
                // master_reference と、コード化した行の版の文字を、取り込み先の目録にない版にした（件数とハッシュ値は直す）
                file = MasterReferenceFile;
                line = Edit(folder, file, r => (string?)r["kind"] == "disease", r => r["version"] = "1999.01.1");
                Edit(folder, ContentFile, r => r["diseaseMasterVersion"] is not null, r => r["diseaseMasterVersion"] = "1999.01.1");
                Edit(folder, ModifierFile, _ => true, r => r["modifierMasterVersion"] = "1999.01.1");
                break;
            case "no_current":
                file = MasterReferenceFile;
                line = Edit(folder, file, r => (string?)r["kind"] == "disease", r => r["current"] = false);
                break;
            default:
                // 行の版が master_reference にない（master_reference の方には元の版を残す）
                file = ContentFile;
                line = Edit(folder, file, r => r["diseaseMasterVersion"] is not null, r => r["diseaseMasterVersion"] = "1999.01.1");
                break;
        }

        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);

        Assert.True(exit != 0, $"{tamper}：拒まれなかった");
        Assert.True(output.Contains($"規則 {rule} ", StringComparison.Ordinal), $"{tamper}：規則 {rule} で拒まれなかった（出力：{output}）");
        Assert.True(output.Contains(file, StringComparison.Ordinal) && output.Contains($"{file} の {line} 行目", StringComparison.Ordinal), $"{tamper}：ファイルと行の番号が出ない（出力：{output}）");
        await AssertNothingWrittenAsync(target, x.S.Tenant, tenantCreated: false); // (M) は何かを書く前（ValidateAsync）に止める（15.7）
        AssertNoValues(output, x);
        Assert.DoesNotContain(DiseaseMasterVersion, output, StringComparison.Ordinal); // 出典・版の文字は出さない（15.5 の (M)）
    }

    // ======================= 3. 細工した書き出しを拒む（HZ-308 の病名版。8節の5に足す） =======================

    [Theory]
    [Trait("Req", "#554-3")]
    [Trait("Hazard", "HZ-308")]
    [InlineData("d1_patient_pair_swapped", "reference.patient_mismatch")]
    [InlineData("d2_version_in_another_patients_encounter", "reference.patient_mismatch")]
    [InlineData("d3_created_in_another_patients_encounter", "reference.patient_mismatch")]
    [InlineData("d4_demographics_version_missing", "reference.missing")]
    [InlineData("d5_demographics_recorded_after_finalized", "orders.demographics_after_finalized")]
    [InlineData("d6_finalized_by_a_clerk", "role.not_held_at_time")]
    [InlineData("d7_created_by_a_clerk", "role.not_held_at_time")]
    [InlineData("d8_finalized_by_an_unknown_staff", "reference.missing")]
    [InlineData("d9_supersedes_a_version_of_another_disease", "orders.disease_chain_broken")]
    [InlineData("d10_supersedes_a_version_of_another_patient", "orders.disease_chain_broken")]
    [InlineData("d11_two_versions_supersede_the_same_version", "orders.disease_chain_broken")]
    [InlineData("d12_first_version_encounter_differs_from_created_encounter", "orders.disease_first_version_mismatch")]
    [InlineData("d13_content_of_another_disease", "orders.disease_content_mismatch")]
    [InlineData("d14_coded_name_differs_from_the_master", "orders.disease_name_mismatch")]
    [InlineData("d15_modifier_row_removed", "orders.disease_modifier_count_mismatch")]
    [InlineData("d16_modifier_code_not_in_the_master", "reference.missing")]
    [InlineData("d17_version_in_a_cancelled_encounter", "orders.disease_on_cancelled_encounter")]
    [InlineData("d18_version_number_skipped", "orders.disease_chain_broken")]
    [InlineData("d19_finalized_before_created", "orders.time_out_of_order")]
    [InlineData("d20_updated_version_changes_the_disease", "orders.disease_change_kind_mismatch")]
    [InlineData("d21_content_written_by_another_doctor", "orders.disease_writer_mismatch")]
    [InlineData("d22_content_points_to_an_unavailable_disease", "orders.disease_entry_unavailable")]
    [InlineData("d22_modifier_points_to_an_unavailable_modifier", "orders.disease_entry_unavailable")]
    [InlineData("d23_content_not_pointed_by_any_version", "orders.disease_content_mismatch")]
    [InlineData("d24_disease_without_versions", "orders.disease_chain_broken")]
    [InlineData("d25_uncoded_name_with_a_control_character", "value.invalid")]
    [InlineData("d25_coded_content_without_master_version", "value.invalid")]
    [InlineData("d25_uncoded_name_too_long", "value.invalid")] // 実装の PR で足した（#575 のセキュリティのレビューの推奨1。長さもアプリで確かめる）
    [InlineData("d25_correction_reason_blank", "value.invalid")]
    [InlineData("d25_correction_reason_too_long", "value.invalid")]
    [InlineData("d26_content_created_before_the_disease", "orders.time_out_of_order")]
    [InlineData("p1_pair_of_another_tenant", "reference.missing")]
    [InlineData("p2_finalized_by_staff_of_another_tenant", "reference.missing")]
    [InlineData("p3_supersedes_a_version_of_another_tenant", "reference.missing")]
    public async Task Disease_Import_RejectsEachTamperForTheIntendedRule(string tamper, string rule)
    {
        var x = await SeedDzScenarioAsync();
        var folder = await ExportOkAsync(x.S.Tenant);
        var target = await NewTargetAsync();
        var tampered = Clone(folder);
        DzScenario? cx = null;
        if (tamper.StartsWith('p'))
        {
            cx = await SeedDzScenarioAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);
            await ImportOkAsync(target, await ExportOkAsync(cx.S.Tenant));
        }

        var c = cx?.S;

        var cBefore = c is null ? null : await DiseaseSnapshotAsync(target.Database, c.Tenant.Id);
        var (file, line, field) = Tamper(tamper, x, tampered, cx);

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.True(exit != 0, $"{tamper}：拒まれなかった");
        Assert.True(output.Contains($"規則 {rule} ", StringComparison.Ordinal), $"{tamper}：規則 {rule} で拒まれなかった（出力：{output}）");
        Assert.True(output.Contains($"{file} の {line} 行目", StringComparison.Ordinal), $"{tamper}：ファイル {file} の行の番号 {line} が出ない（出力：{output}）");
        if (field is not null) Assert.True(output.Contains($"項目 {field} ", StringComparison.Ordinal), $"{tamper}：項目 {field} が出ない（出力：{output}）");
        Assert.DoesNotContain("PostgresException", output, StringComparison.Ordinal); // DB の外部キーより先に、アプリの確かめが止める
        await AssertNothingWrittenAsync(target, x.S.Tenant, tenantCreated: true);
        AssertNoValues(output, x);
        if (c is not null)
            AssertDiseaseSnapshotsEqual(cBefore!, await DiseaseSnapshotAsync(target.Database, c.Tenant.Id), "拒んだ取り込みの後の C");
    }

    /// <summary>細工を当て、(報告されるファイル, 行の番号, 項目) を返す。</summary>
    private static (string File, int Line, string? Field) Tamper(string tamper, DzScenario x, string f, DzScenario? cx)
    {
        JsonObject Version(string id) => RowsOf(f, VersionFile).Single(r => (string?)r["id"] == id);
        string ContentOf(string versionId) => (string)Version(versionId)["contentId"]!;
        string StaffWithRoles(params string[] roles) => (string)RowsOf(f, "access/staff.ndjson")
            .First(s => s["roles"]!.AsArray().Select(r => (string?)r).Order().SequenceEqual(roles.Order()))["id"]!;
        var staffId = Guid.NewGuid().ToString();

        switch (tamper)
        {
            case "d1_patient_pair_swapped":
                {
                    // D3（p2 の未コード化の病名。受付 E2 は p2 の受付）と子の行の患者を、そろえて p3 にした（DB の複合の外部キーは通る形）
                    var line = Edit(f, DiseaseFile, r => (string?)r["id"] == x.D3, r => r["patientId"] = x.P3);
                    Edit(f, ContentFile, r => (string?)r["diseaseId"] == x.D3, r => r["patientId"] = x.P3);
                    Edit(f, VersionFile, r => (string?)r["diseaseId"] == x.D3, r => r["patientId"] = x.P3);
                    return (DiseaseFile, line, null);
                }

            case "d2_version_in_another_patients_encounter":
                // D4 の版（p3）の確定した受付を、p2 の受付にした
                return (VersionFile, Edit(f, VersionFile, r => (string?)r["id"] == x.V4a, r => r["encounterId"] = x.E2), "encounterId");
            case "d3_created_in_another_patients_encounter":
                // D4（p3）の付けた受付を、p2 の受付にした（版1の受付も同じにして、版との照らしでなく病名の組の確かめで当てる）
                Edit(f, VersionFile, r => (string?)r["id"] == x.V4a, r => r["encounterId"] = x.E2);
                return (DiseaseFile, Edit(f, DiseaseFile, r => (string?)r["id"] == x.D4, r => r["createdEncounterId"] = x.E2), "createdEncounterId");
            case "d4_demographics_version_missing":
                return (VersionFile, Edit(f, VersionFile, r => (string?)r["id"] == x.V4a, r => r["patientDemographicsVersion"] = 99), "patientDemographicsVersion");
            case "d5_demographics_recorded_after_finalized":
                // D1 の最初の版が指す p1 の基本情報の版を、確定の後に記録した版にした
                return (VersionFile, Edit(f, VersionFile, r => (string?)r["id"] == x.V1a, r => r["patientDemographicsVersion"] = x.LaterDemographicsVersion), "patientDemographicsVersion");
            case "d6_finalized_by_a_clerk":
                return (VersionFile, Edit(f, VersionFile, r => (string?)r["id"] == x.V4a, r => r["finalizedBy"] = StaffWithRoles("clerk")), "finalizedBy");
            case "d7_created_by_a_clerk":
                return (DiseaseFile, Edit(f, DiseaseFile, r => (string?)r["id"] == x.D4, r => r["createdBy"] = StaffWithRoles("clerk")), "createdBy");
            case "d8_finalized_by_an_unknown_staff":
                return (VersionFile, Edit(f, VersionFile, r => (string?)r["id"] == x.V4a, r => r["finalizedBy"] = staffId), "finalizedBy");
            case "d9_supersedes_a_version_of_another_disease":
                // D1 の2版目が、同じ患者 p1 の別の病名 D2 の最初の版を置き換える
                return (VersionFile, Edit(f, VersionFile, r => (string?)r["id"] == x.V1b, r => r["supersedesVersionId"] = x.V2a), "supersedesVersionId");
            case "d10_supersedes_a_version_of_another_patient":
                // D1 の2版目が、別の患者 p2 の病名 D3 の最初の版を置き換える
                return (VersionFile, Edit(f, VersionFile, r => (string?)r["id"] == x.V1b, r => r["supersedesVersionId"] = x.V3a), "supersedesVersionId");
            case "d11_two_versions_supersede_the_same_version":
                // D1 の3版目が、2版目でなく1版目を置き換える（1版目を2つの版が置き換える。枝分かれ）
                return (VersionFile, Edit(f, VersionFile, r => (string?)r["id"] == x.V1c, r => r["supersedesVersionId"] = x.V1a), "supersedesVersionId");
            case "d12_first_version_encounter_differs_from_created_encounter":
                // D1 の最初の版の受付を、同じ患者 p1 の別の受付にした（病名を付けた受付と違う。同じ患者なので患者の照合は通る）
                return (VersionFile, Edit(f, VersionFile, r => (string?)r["id"] == x.V1a, r => r["encounterId"] = x.E1b), "encounterId");
            case "d13_content_of_another_disease":
                // D2 の2版目の中身を、同じ患者 p1 の別の病名 D1 の中身にした
                return (VersionFile, Edit(f, VersionFile, r => (string?)r["id"] == x.V2b, r => r["contentId"] = ContentOf(x.V1a)), "contentId");
            case "d14_coded_name_differs_from_the_master":
                return (ContentFile, Edit(f, ContentFile, r => (string?)r["id"] == ContentOf(x.V4a), r => r["diseaseName"] = "架空の別名の病名"), "diseaseName");
            case "d15_modifier_row_removed":
                {
                    // D1 の最初の版の中身の修飾語の行を1つ消した（modifierCount は2のまま）
                    var content = ContentOf(x.V1a);
                    Rewrite(f, ModifierFile, rows =>
                    {
                        var i = rows.FindIndex(r => (string?)r["contentId"] == content && (long)r["seq"]! == 2);
                        Assert.True(i >= 0);
                        rows.RemoveAt(i);
                        return rows;
                    });
                    return (ContentFile, RowsOf(f, ContentFile).FindIndex(r => (string?)r["id"] == content) + 1, "modifierCount");
                }

            case "d16_modifier_code_not_in_the_master":
                return (ModifierFile, Edit(f, ModifierFile, r => (string?)r["contentId"] == ContentOf(x.V1a) && (long)r["seq"]! == 1, r => r["modifierCode"] = "ZM9999"), "modifierCode");
            case "d17_version_in_a_cancelled_encounter":
                // D3（p2）の版の受付を、p2 の取消の受付にした
                return (VersionFile, Edit(f, VersionFile, r => (string?)r["id"] == x.V3a, r => r["encounterId"] = x.S.EncounterIds[4]), "encounterId");
            case "d18_version_number_skipped":
                // D1 の3版目の番号を4にした（2版目の番号+1でない）
                return (VersionFile, Edit(f, VersionFile, r => (string?)r["id"] == x.V1c, r => r["versionNumber"] = 4), "versionNumber");
            case "d19_finalized_before_created":
                {
                    // D4 の最初の版の確定の時刻を、病名を付けた時刻の1マイクロ秒前（DB の時刻の精度）にした。幅を大きくすると、版が指す基本情報の版の記録の時刻が
                    // 確定の時刻より後になり、確かめる順で先の (A) の orders.demographics_after_finalized に当たる（tenant-export.md 16.9 の1。処方の o20 と同じ形）
                    var created = DateTime.ParseExact((string)RowsOf(f, DiseaseFile).Single(r => (string?)r["id"] == x.D4)["createdAt"]!, "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'",
                        CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
                    return (VersionFile, Edit(f, VersionFile, r => (string?)r["id"] == x.V4a, r => r["finalizedAt"] = created.AddTicks(-10).ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture)), "finalizedAt");
                }

            case "d20_updated_version_changes_the_disease":
                {
                    // D1 の2版目（changeKind は updated のまま）の中身の病名を、同じ版の別の病名（本態性高血圧症）にした。名前も同じ版のその病名の名前
                    // （D2 の最初の版の中身の名前。マスタの名前の写し）にそろえて、名前の規則を通す（中身の行は版の行より先に確かめる。16.9 の2）
                    var htnName = (string)RowsOf(f, ContentFile).Single(r => (string?)r["id"] == ContentOf(x.V2a))["diseaseName"]!;
                    var content = ContentOf(x.V1b);
                    Edit(f, ContentFile, r => (string?)r["id"] == content, r =>
                    {
                        r["diseaseCode"] = Htn;
                        r["diseaseName"] = htnName;
                    });
                    return (VersionFile, RowsOf(f, VersionFile).FindIndex(r => (string?)r["id"] == x.V1b) + 1, "changeKind");
                }

            case "d21_content_written_by_another_doctor":
                // D4 の中身の書き手を、同じ医療機関の別の医師（管理者一。医師の職種も持つので、時点の職種の確かめは通る）にした
                return (ContentFile, Edit(f, ContentFile, r => (string?)r["id"] == ContentOf(x.V4a), r => r["createdBy"] = x.S.AdminStaff1.StaffId.ToString()), "createdBy");
            case "d22_content_points_to_an_unavailable_disease":
                // D4 の中身の病名を、同じ版 2026.12.1 の使えない病名にした（名前もその行の名前にそろえて、名前の規則を通す）
                return (ContentFile, Edit(f, ContentFile, r => (string?)r["id"] == ContentOf(x.V4a), r =>
                {
                    r["diseaseCode"] = UnavailableDisease;
                    r["diseaseName"] = MasterDiseaseName(UnavailableDisease);
                }), "diseaseCode");
            case "d22_modifier_points_to_an_unavailable_modifier":
                // D1 の最初の版の中身の1つ目の修飾語を、同じ版の使えない修飾語にした
                return (ModifierFile, Edit(f, ModifierFile, r => (string?)r["contentId"] == ContentOf(x.V1a) && (long)r["seq"]! == 1, r => r["modifierCode"] = UnavailableModifier), "modifierCode");
            case "d23_content_not_pointed_by_any_version":
                {
                    // D4 の中身を写し、新しい ID の中身を足した（どの版からも指されない）
                    var copy = RowsOf(f, ContentFile).Single(r => (string?)r["id"] == ContentOf(x.V4a)).DeepClone().AsObject();
                    copy["id"] = Guid.NewGuid().ToString();
                    return (ContentFile, InsertSorted(f, ContentFile, copy), "id");
                }

            case "d24_disease_without_versions":
                {
                    // D4 の病名を写し、新しい ID・要求IDの病名を足した（版がない）
                    var copy = RowsOf(f, DiseaseFile).Single(r => (string?)r["id"] == x.D4).DeepClone().AsObject();
                    copy["id"] = Guid.NewGuid().ToString();
                    copy["createRequestId"] = Guid.NewGuid().ToString();
                    return (DiseaseFile, InsertSorted(f, DiseaseFile, copy), "id");
                }

            case "d25_uncoded_name_with_a_control_character":
                // D3 の中身（未コード化）の名前に制御文字を入れた（API の入力と同じ文字の検査。16.4）
                return (ContentFile, Edit(f, ContentFile, r => (string?)r["id"] == ContentOf(x.V3a), r => r["diseaseName"] = "架空の病名\u0007"), "diseaseName");
            case "d25_coded_content_without_master_version":
                // D4 の中身（コード化）の病名の版の文字だけを null にした（出典・符号は残す。「全部 null か全部ある」に反する。16.4）
                return (ContentFile, Edit(f, ContentFile, r => (string?)r["id"] == ContentOf(x.V4a), r => r["diseaseMasterVersion"] = null), "diseaseMasterVersion");

            case "d25_uncoded_name_too_long":
                // D3 の中身（未コード化）の名前を201文字にした（API と DB の上限は200文字）
                return (ContentFile, Edit(f, ContentFile, r => (string?)r["id"] == ContentOf(x.V3a), r => r["diseaseName"] = new string('架', 201)), "diseaseName");
            case "d25_correction_reason_blank":
                // D2 の訂正の版の理由を、空白だけにした（API は前後の空白を除いて1〜500文字）
                return (VersionFile, Edit(f, VersionFile, r => (string?)r["id"] == x.V2b, r => r["correctionReason"] = "\u3000 "), "correctionReason");
            case "d25_correction_reason_too_long":
                return (VersionFile, Edit(f, VersionFile, r => (string?)r["id"] == x.V2b, r => r["correctionReason"] = new string('理', 501)), "correctionReason");

            case "d26_content_created_before_the_disease":
                {
                    // D4 の中身の作成の時刻を、病名を付けた時刻の1マイクロ秒前（DB の時刻の精度）にした（版の確定の時刻より前なので、版の時刻の規則には当たらない）
                    const string format = "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'";
                    var created = DateTime.ParseExact((string)RowsOf(f, DiseaseFile).Single(r => (string?)r["id"] == x.D4)["createdAt"]!, format, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
                    return (ContentFile, Edit(f, ContentFile, r => (string?)r["id"] == ContentOf(x.V4a), r => r["createdAt"] = created.AddTicks(-10).ToString(format, CultureInfo.InvariantCulture)), "createdAt");
                }

            case "p1_pair_of_another_tenant":
                {
                    // D4 と子の行の (受付, 患者) を、C の受付・患者にした。C の ID は C を作った後に読んだ値
                    var (cEncounter, cPatient) = (cx!.E3, cx.P3);
                    var line = Edit(f, DiseaseFile, r => (string?)r["id"] == x.D4, r =>
                    {
                        r["createdEncounterId"] = cEncounter;
                        r["patientId"] = cPatient;
                    });
                    Edit(f, ContentFile, r => (string?)r["diseaseId"] == x.D4, r => r["patientId"] = cPatient);
                    Edit(f, VersionFile, r => (string?)r["diseaseId"] == x.D4, r =>
                    {
                        r["patientId"] = cPatient;
                        r["encounterId"] = cEncounter;
                    });
                    return (DiseaseFile, line, null);
                }

            case "p2_finalized_by_staff_of_another_tenant":
                return (VersionFile, Edit(f, VersionFile, r => (string?)r["id"] == x.V4a, r => r["finalizedBy"] = cx!.S.Setup.PhysicianStaff.StaffId.ToString()), "finalizedBy");
            case "p3_supersedes_a_version_of_another_tenant":
                // D1 の2版目が置き換える版を、C の病名の最初の版（取り込み先に入っている）にした
                return (VersionFile, Edit(f, VersionFile, r => (string?)r["id"] == x.V1b, r => r["supersedesVersionId"] = cx!.V1a), "supersedesVersionId");

            default:
                throw new InvalidOperationException(tamper);
        }
    }

    // ======================= 3b. マスタの版だけが違う訂正（16.5 の (B) の変わり方。16.9 の2） =======================

    /// <summary>
    /// 2026.12.1 で付けた病名・修飾語を、2026.12.2（実装の PR で埋め込みに足す架空のマスタ。符号と名前は 2026.12.1 と同じ）で選び直す訂正の場面。
    /// 元の API で作った場面と、書き出したフォルダと、版2の行・中身の行を返す。
    /// </summary>
    private async Task<(Scenario S, string Folder, string DiseaseId, string V1, string V2)> SeedReselectScenarioAsync()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var doc = s.Setup.Physician;
        var p1 = s.PatientIds[0];
        await LoadDiseaseMasterAsync(s.Tenant);
        var r1 = await DiseaseReleaseOfAsync(Root.Database, s.Tenant.Id);
        var e1 = await NewEncounterAsync(s.Setup, p1, s);
        var (d, v1) = await AddAsync(doc, e1, p1, DiseaseBody(Coded(r1, T2dm), [Mod(r1, ModAcute)], primary: true));
        await LoadDiseaseMasterAsync(s.Tenant, version: "2026.12.2");
        var r2 = await DiseaseReleaseOfAsync(Root.Database, s.Tenant.Id, "2026.12.2");
        var e2 = await NewEncounterAsync(s.Setup, p1, s);
        var v2 = await ChangeAsync(doc, d, p1, e2, v1, "corrected", DiseaseBody(Coded(r2, T2dm), [Mod(r2, ModAcute)], primary: true), "マスタの新しい版で選び直す（試験）");
        return (s, await ExportOkAsync(s.Tenant), d, v1, v2);
    }

    [Fact]
    [Trait("Req", "#554-3")]
    [Trait("Hazard", "HZ-309")]
    public async Task Disease_Import_AcceptsCorrectionThatOnlyReselectsTheSameEntryFromTheCurrentRelease()
    {
        // 中身の違いがマスタの版だけの訂正（corrected）は、正しい版として取り込める。版2の中身の (出典, 版, 符号) が元と同じ（2026.12.2）
        var (s, folder, _, _, v2) = await SeedReselectScenarioAsync();
        var original = await DiseaseSnapshotAsync(Root.Database, s.Tenant.Id);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);
        AssertDiseaseSnapshotsEqual(original, await DiseaseSnapshotAsync(target.Database, s.Tenant.Id), "取り込み先");

        var content = RowsOf(folder, ContentFile).Single(r => (string?)r["id"] == (string)RowsOf(folder, VersionFile).Single(v => (string?)v["id"] == v2)["contentId"]!);
        Assert.Equal("2026.12.2", (string?)content["diseaseMasterVersion"]);
        Assert.Equal(T2dm, (string?)content["diseaseCode"]);
        Assert.Equal(["2026.12.2"], (await TextsAsync(target.Database, """
            SELECT r.version FROM orders.disease_version v
              JOIN orders.disease_content c ON c.tenant_id = v.tenant_id AND c.id = v.content_id
              JOIN orders.master_release r ON r.tenant_id = c.tenant_id AND r.id = c.disease_release_id
             WHERE v.id = @v
            """, ("v", Guid.Parse(v2)))));
    }

    [Fact]
    [Trait("Req", "#554-3")]
    [Trait("Hazard", "HZ-308")]
    public async Task Disease_Import_RejectsAnUpdatedVersionThatAlsoChangesTheMasterRelease()
    {
        // 同じ形で changeKind を updated にした細工：updated は版まで同じことを求める（アプリも同じ。16.9 の2）
        var (s, folder, _, _, v2) = await SeedReselectScenarioAsync();
        var tampered = Clone(folder);
        var line = Edit(tampered, VersionFile, r => (string?)r["id"] == v2, r =>
        {
            r["changeKind"] = "updated";
            r["correctionReason"] = null;
        });
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, tampered);

        Assert.True(exit != 0, "拒まれなかった");
        Assert.True(output.Contains("規則 orders.disease_change_kind_mismatch ", StringComparison.Ordinal), $"規則 orders.disease_change_kind_mismatch で拒まれなかった（出力：{output}）");
        Assert.True(output.Contains($"{VersionFile} の {line} 行目", StringComparison.Ordinal) && output.Contains("項目 changeKind ", StringComparison.Ordinal), $"ファイル・行・項目が出ない（出力：{output}）");
        Assert.DoesNotContain("PostgresException", output, StringComparison.Ordinal);
        await AssertNothingWrittenAsync(target, s.Tenant, tenantCreated: true);
    }

    // ======================= 4. 医療機関の分離（8節の1〜4に足す） =======================

    [Fact]
    [Trait("Req", "#554-4")]
    [Trait("Hazard", "HZ-308")]
    [Trait("Hazard", "HZ-302")]
    public async Task Disease_Export_ContainsNoDiseaseOfOtherTenantAndImportDoesNotTouchOtherTenants()
    {
        var a = await SeedDzScenarioAsync();
        var b = await SeedDzScenarioAsync("kakuu-02", "架空第二クリニック", MarkerB, 20);
        var c = await SeedDzScenarioAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);
        var folder = await ExportOkAsync(a.S.Tenant);

        // A の書き出しに、B の病名・病名の版・患者・マスタの参照が1つも出ない
        var raw = RawOf(folder);
        foreach (var id in new[] { b.D1, b.D2, b.D3, b.D4, b.V1a, b.V1b, b.V1c, b.V2a, b.V3a, b.V4a, b.P1, b.P2, b.P3 })
            Assert.DoesNotContain(id, raw, StringComparison.Ordinal);
        foreach (var file in AllDiseaseFiles)
            foreach (var row in RowsOf(folder, file))
                Assert.True(!row.ToJsonString().Contains(b.S.Tenant.Id.ToString(), StringComparison.Ordinal), $"{file} に別の医療機関の印が出た");
        Assert.Equal(await CountAsync(Root.Database, "SELECT count(*) FROM orders.disease_version WHERE tenant_id = @t", ("t", a.S.Tenant.Id)), RowsOf(folder, VersionFile).Count);

        // C の入った DB に A を取り込んでも、C の病名・マスタの版・今の版は変わらない（同じ出典・版のマスタが C にもあっても、A の医療機関へ別の行として読み込まれる）
        var target = await NewTargetAsync();
        await ImportOkAsync(target, await ExportOkAsync(c.S.Tenant));
        var cBefore = await DiseaseSnapshotAsync(target.Database, c.S.Tenant.Id);
        var cMasters = await TextsAsync(target.Database, "SELECT to_jsonb(t)::text FROM orders.master_release t WHERE tenant_id = @t ORDER BY 1", ("t", c.S.Tenant.Id));
        var cCurrent = await TextsAsync(target.Database, "SELECT to_jsonb(t)::text FROM orders.master_current t WHERE tenant_id = @t ORDER BY 1", ("t", c.S.Tenant.Id));
        await ImportOkAsync(target, folder);
        AssertDiseaseSnapshotsEqual(cBefore, await DiseaseSnapshotAsync(target.Database, c.S.Tenant.Id), "A を取り込んだ後の C");
        Assert.Equal(cMasters, await TextsAsync(target.Database, "SELECT to_jsonb(t)::text FROM orders.master_release t WHERE tenant_id = @t ORDER BY 1", ("t", c.S.Tenant.Id)));
        Assert.Equal(cCurrent, await TextsAsync(target.Database, "SELECT to_jsonb(t)::text FROM orders.master_current t WHERE tenant_id = @t ORDER BY 1", ("t", c.S.Tenant.Id)));
        AssertDiseaseSnapshotsEqual(await DiseaseSnapshotAsync(Root.Database, a.S.Tenant.Id), await DiseaseSnapshotAsync(target.Database, a.S.Tenant.Id), "取り込み先の A");

        // 取り込み先で、A の医療機関の接続から会計連携の公開の読み ListAsync を呼ぶと、A の受付では元と同じ版（IsCurrent を除く）が返り、
        // C の受付の ID を渡すと空（取り込みの確かめには使わない口だが、送信の続きが元と同じに動くことと、口が医療機関の分離を守ることを見る。16.2・16.9 の6）
        foreach (var e in new[] { a.E1a, a.E1b, a.E1c, a.E2, a.E3 })
        {
            var expected = await ListForBillingAsync(Services, a.S.Tenant.Id, e);
            Assert.NotEmpty(expected); // 場面の受付には、どれも確定した病名の版がある
            Assert.Equal(expected, await ListForBillingAsync(target.App.Services, a.S.Tenant.Id, e));
        }

        foreach (var e in new[] { c.E1a, c.E2, c.E3 })
            Assert.Empty(await ListForBillingAsync(target.App.Services, a.S.Tenant.Id, e));
    }

    /// <summary>医療機関の作業の単位の中で ListAsync(受付) を呼び、版ごとに比べられる文字列にする（マスタの版の ID と IsCurrent を除く。読みだけ。取り消す）。</summary>
    private static async Task<List<string>> ListForBillingAsync(IServiceProvider services, Guid tenantId, string encounterId)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(new TenantId(tenantId), Ct);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(Ct);
        try
        {
            var list = await scope.ServiceProvider.GetRequiredService<IEncounterDiseasesForBilling>().ListAsync(Zero.Modules.Reception.EncounterId.From(Guid.Parse(encounterId)), Ct);
            return [.. list.Select(Describe)];
        }
        finally
        {
            await unitOfWork.RollbackAsync(Ct);
        }

        static string Describe(FinalizedDiseaseForBilling d) => string.Join("|",
            d.VersionId.Value, d.DiseaseId.Value, d.VersionNumber.ToString(CultureInfo.InvariantCulture), d.PatientId.Value, d.ChangeKind,
            d.Name switch
            {
                CodedDiseaseName c => $"coded:{c.Code}:{c.Name}:{c.ClaimCode}",
                UncodedDiseaseName u => $"uncoded:{u.Name}",
                _ => "?",
            },
            string.Join(",", d.Modifiers.Select(m => $"{m.Code}:{m.Name}:{m.ClaimCode}:{m.Position}")),
            d.StartedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), d.Suspected, d.Primary, d.Outcome.Outcome,
            d.Outcome.On?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "-", d.FinalizedAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
    }

    // ======================= 4b. 口を直接呼ぶ（医療機関の分離。ADR-0002。16.9 の4） =======================

    [Fact]
    [Trait("Req", "#554-4")]
    [Trait("Hazard", "HZ-308")]
    [Trait("Hazard", "HZ-302")]
    public async Task PortableDiseaseCheck_ReturnsNothingForAnotherTenantsVersion()
    {
        // 医療機関 A と C に病名の版を作り、A の医療機関の接続で、A の版と C の版を一緒に渡して口を呼ぶ
        var a = await SeedDzScenarioAsync();
        var c = await SeedDzScenarioAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);

        var text = await CallDiseaseCheckAsync(Root.Database, a.S.Tenant.Id, [Guid.Parse(a.V4a), Guid.Parse(c.V4a)]);

        // A の版の事実は返る（空を返すだけの実装では通らない）
        Assert.Contains(a.V4a, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(a.D4, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(a.P3, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(a.E3, text, StringComparison.OrdinalIgnoreCase);
        // C の版については、病名・患者・受付のどれも返らない（見えない版と実在しない版を区別しない）
        foreach (var id in new[] { c.V4a, c.D4, c.P3, c.E3 })
            Assert.DoesNotContain(id, text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Orders の取り込みの口 IPortableDiseaseCheck を、運用者の手順と同じ形（アプリの接続・作業の単位・医療機関を A に設定）で組み立てて呼び、結果を文字列にする
    /// （Issue447PrescriptionExportTests.CallPrescriptionCheckAsync と同じ組み立て。口の形は 16.3）。
    /// </summary>
    private static async Task<string> CallDiseaseCheckAsync(TestDatabase db, Guid tenantId, Guid[] versionIds)
    {
        var orders = typeof(OrdersModule).Assembly;
        var check = orders.GetType("Zero.Modules.Orders.IPortableDiseaseCheck")
            ?? throw new Xunit.Sdk.XunitException("Zero.Modules.Orders.IPortableDiseaseCheck がない（#554 の実装で足す。tenant-export.md 16.3）");
        var register = orders.GetTypes().Where(t => t.IsAbstract && t.IsSealed && t.IsPublic)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .FirstOrDefault(m => m.Name.Contains("Portability", StringComparison.Ordinal) && m.GetParameters() is [{ ParameterType: var p }] && p == typeof(IServiceCollection))
            ?? throw new Xunit.Sdk.XunitException("Orders の取り込みの口を登録する拡張メソッド（Add…Portability）がない");

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Zero"] = db.ConnectionString }).Build();
        var services = new ServiceCollection();
        Zero.Kernel.KernelServiceCollectionExtensions.AddZeroKernel(services, configuration);
        services.AddLogging();
        Zero.Modules.Access.AccessPortability.AddAccessPortability(services);
        Zero.Modules.Patients.PatientsPortability.AddPatientsPortability(services);
        Zero.Modules.Reception.ReceptionPortability.AddReceptionPortability(services);
        Zero.Modules.Records.RecordsPortability.AddRecordsPortability(services);
        register.Invoke(null, [services]);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(new TenantId(tenantId), Ct);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(Ct);
        try
        {
            var instance = scope.ServiceProvider.GetRequiredService(check);
            var method = check.GetMethods().FirstOrDefault(m => m.GetParameters() is [{ ParameterType: var c }, { ParameterType: var ct }]
                                                                  && ct == typeof(CancellationToken) && c != typeof(string) && typeof(IEnumerable).IsAssignableFrom(c))
                ?? throw new Xunit.Sdk.XunitException("IPortableDiseaseCheck に、版の ID の集まりを受けるメソッド（GetVersionsAsync）がない（16.3）");
            var collectionType = method.GetParameters()[0].ParameterType;
            var element = collectionType.IsGenericType ? collectionType.GetGenericArguments()[0] : typeof(Guid);
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element))!;
            foreach (var id in versionIds)
                list.Add(element == typeof(Guid) ? id : Activator.CreateInstance(element, id));
            var task = (Task)method.Invoke(instance, [list, Ct])!;
            await task;
            return DescribeResult(task.GetType().GetProperty("Result")?.GetValue(task), 0);
        }
        finally
        {
            await unitOfWork.RollbackAsync(Ct);
        }
    }

    /// <summary>結果を、辞書の鍵・値と一覧の要素と公開のプロパティをたどって文字列にする（深さ4まで。ID の型は Value をたどる）。</summary>
    private static string DescribeResult(object? value, int depth)
    {
        if (value is null || depth > 4) return "";
        if (value is string or Guid or DateTime or DateTimeOffset or DateOnly || value.GetType().IsPrimitive) return Convert.ToString(value, CultureInfo.InvariantCulture) + ";";
        var sb = new StringBuilder();
        if (value is IDictionary dictionary)
        {
            foreach (DictionaryEntry entry in dictionary) sb.Append(DescribeResult(entry.Key, depth + 1)).Append("=>").Append(DescribeResult(entry.Value, depth + 1));
            return sb.ToString();
        }

        if (value is IEnumerable sequence)
        {
            foreach (var item in sequence) sb.Append(DescribeResult(item, depth + 1));
            return sb.ToString();
        }

        sb.Append(value).Append(';');
        foreach (var property in value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0))
            sb.Append(DescribeResult(property.GetValue(value), depth + 1));
        return sb.ToString();
    }

    // ======================= 5. 古い版（形の版7。病名が範囲の外だった書き出し） =======================

    [Fact]
    [Trait("Req", "#554-5")]
    [Trait("Hazard", "HZ-310")]
    public async Task Disease_Import_FormatVersion7ExportIsReadAsWithoutDiseasesAndAVersion7ExportWithDiseaseFilesIsRefused()
    {
        var x = await SeedDzScenarioAsync();
        var folder = await ExportOkAsync(x.S.Tenant);

        // (i) 版7の書き出し（病名の4つのファイルと目録の行がなく、目録の excluded に orders_disease があり、externalReferences に病名の3行がある。
        //     master_reference の病名の版は版7からあるので残す。16.4）は、病名0件で取り込め、「病名は書き出しにない」を知らせる（16.6）
        var old = Clone(folder);
        MakeVersion7(old);
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, old);
        Assert.True(exit == 0, $"版7の書き出しが取り込めない：{output}");
        foreach (var table in DiseaseTables)
            Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", x.S.Tenant.Id)));
        Assert.True(output.Contains("orders.disease_not_in_export", StringComparison.Ordinal), $"版7の取り込みで「病名は書き出しにない」の知らせが出ない（16.6）：{output}");
        AssertNoValues(output, x);

        // (ii) 版7を名乗りながら病名のファイルを持つ書き出しは、知らない項目の種類として拒む（何も書かない）
        var lying = Clone(folder);
        RewriteManifest(lying, m => m["formatVersion"] = 7);
        var refused = await NewTargetAsync();
        var (refusedExit, refusedOutput) = await ImportAsync(refused, lying);
        Assert.True(refusedExit != 0, "版7を名乗って病名のファイルを持つ書き出しが取り込まれた");
        await AssertNothingWrittenAsync(refused, x.S.Tenant, tenantCreated: false);
        AssertNoValues(refusedOutput, x);
    }

    /// <summary>
    /// 今の書き出しを、版7の形（病名が範囲の外。#554 より前）に直す（tenant-export.md 16.9 の「今ある試験の元と期待」の MakeVersion7 と同じ直し方）：
    /// 病名の4つのファイルと目録の files の行を除き、scope.excluded に orders_disease を戻し、externalReferences を病名の3行にする。master_reference の病名の版は残す（版7から）。
    /// 実装の PR で Issue345FormatVersionTests.MakeVersion7 を作るときは、これと同じ直し方にし、こちらはそれを呼ぶ形にしてよい。
    /// （実装の PR で：#542 が先に版8（会計済み）を使ったので、病名は版9になった。病名を除く直し方は Issue345FormatVersionTests.MakeVersion8 に置き、
    /// MakeVersion7 はそれを呼んでから会計済みのファイルを除く。ここはそれを呼ぶ）
    /// </summary>
    internal static void MakeVersion7(string folder) => Issue345FormatVersionTests.MakeVersion7(folder);

    // ======================= 6. 乱数で操作の順番を入れ替えても成り立つ（design-and-verification.md の3.5） =======================

    [Theory]
    [Trait("Req", "#554-3")]
    [Trait("Hazard", "HZ-308")]
    [InlineData(5541)]
    [InlineData(5542)]
    public async Task Disease_RoundTrip_RandomOperationOrderNeverBindsADiseaseToAnotherPatientOrTenant(int seed)
    {
        var random = new Random(seed);
        var trail = new List<string>();
        string Trail() => $"種 {seed}、操作 {string.Join(",", trail)}";

        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var doc = s.Setup.Physician;
        await LoadDiseaseMasterAsync(s.Tenant);
        var release = await DiseaseReleaseOfAsync(Root.Database, s.Tenant.Id);
        var patients = new[] { s.PatientIds[0], s.PatientIds[1] };
        var encounters = patients.ToDictionary(p => p, _ => new List<string>());
        foreach (var p in patients) encounters[p].Add(await NewEncounterAsync(s.Setup, p, s));
        var diseases = new List<(string Disease, string Patient, string Current, string Code)>();
        var codes = new[] { T2dm, Htn, Lipid, Uri };

        for (var step = 0; step < 14; step++)
        {
            var patient = patients[random.Next(patients.Length)];
            var e = encounters[patient][random.Next(encounters[patient].Count)];
            switch (random.Next(5))
            {
                case 0 when encounters[patient].Count < 3:
                    trail.Add("受付を足す");
                    encounters[patient].Add(await NewEncounterAsync(s.Setup, patient, s));
                    break;
                case 1:
                case 2:
                    {
                        trail.Add("付ける");
                        var code = codes[random.Next(codes.Length)];
                        if (diseases.Any(d => d.Patient == patient && d.Code == code)) break; // 同じ患者の同じ病名の重複は付けない（409 disease-duplicate）
                        var (id, v) = await AddAsync(doc, e, patient, DiseaseBody(Coded(release, code), random.Next(2) == 0 ? [Mod(release, ModAcute)] : [], suspected: random.Next(2) == 0));
                        diseases.Add((id, patient, v, code));
                        break;
                    }

                case 3 when diseases.Any(d => d.Patient == patient):
                    {
                        trail.Add("疑いを変える");
                        var mine = diseases.Select((d, n) => (d, n)).Where(p => p.d.Patient == patient).Select(p => p.n).ToList();
                        var i = mine[random.Next(mine.Count)];
                        var d = diseases[i];
                        var current = JsonNode.Parse(await BodyOkAsync(doc, $"{Enc}/{e}/diseases"))!["current"]!.AsArray()
                            .Single(n => (string?)n!["diseaseId"] == d.Disease)!;
                        var wasSuspected = (bool)current["suspected"]!;
                        var mods = current["modifiers"]!.AsArray().Select(m => (JsonNode?)Mod(release, (string)m!["code"]!)).Select(m => (JsonObject)m!).ToArray();
                        diseases[i] = d with { Current = await ChangeAsync(doc, d.Disease, patient, e, d.Current, "updated", DiseaseBody(Coded(release, d.Code), mods, suspected: !wasSuspected)) };
                        break;
                    }

                case 4 when diseases.Any(d => d.Patient == patient):
                    {
                        trail.Add("転帰を付ける");
                        var i = diseases.FindIndex(d => d.Patient == patient);
                        var d = diseases[i];
                        var current = JsonNode.Parse(await BodyOkAsync(doc, $"{Enc}/{e}/diseases"))!["current"]!.AsArray().Single(n => (string?)n!["diseaseId"] == d.Disease)!;
                        if (current["outcomeOn"] is not null) break; // 転帰済みは変えない
                        var mods = current["modifiers"]!.AsArray().Select(m => Mod(release, (string)m!["code"]!)).ToArray();
                        diseases[i] = d with { Current = await ChangeAsync(doc, d.Disease, patient, e, d.Current, "outcome", DiseaseBody(Coded(release, d.Code), mods, suspected: (bool)current["suspected"]!, outcome: "cured", outcomeOn: OutcomeDay)) };
                        break;
                    }

                default:
                    trail.Add("なし");
                    break;
            }
        }

        // 病名が1つもない列は、取り違えの細工を確かめられないので、最後に1つ付ける
        if (diseases.Count == 0)
        {
            trail.Add("付ける（最後）");
            var (id, v) = await AddAsync(doc, encounters[patients[0]][0], patients[0], DiseaseBody(Coded(release, T2dm)));
            diseases.Add((id, patients[0], v, T2dm));
        }

        var c = await SeedDzScenarioAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, await ExportOkAsync(c.S.Tenant));
        var cBefore = await DiseaseSnapshotAsync(target.Database, c.S.Tenant.Id);
        var folder = await ExportOkAsync(s.Tenant);

        // (4) 乱数で選んだ病名の患者を、もう1人にそろえて書き換えた書き出しは拒まれる（別の取り込み先で）
        // 選ぶのは、この列の2人の患者の病名だけ（基本の場面には、#470 で別の患者 p4 の取消した病名がある。その病名を選ぶと「もう1人」が決まらない）
        var rows = RowsOf(folder, DiseaseFile).Where(r => patients.Contains((string)r["patientId"]!)).ToList();
        var victim = rows[random.Next(rows.Count)];
        var victimId = (string)victim["id"]!;
        var otherPatient = patients.Single(p => p != (string)victim["patientId"]!);
        var tampered = Clone(folder);
        Edit(tampered, DiseaseFile, r => (string?)r["id"] == victimId, r => r["patientId"] = otherPatient);
        foreach (var file in new[] { ContentFile, VersionFile })
            Edit(tampered, file, r => (string?)r["diseaseId"] == victimId, r => r["patientId"] = otherPatient);
        var refusedTarget = await NewTargetAsync();
        var (refusedExit, refusedOutput) = await ImportAsync(refusedTarget, tampered);
        Assert.True(refusedExit != 0, $"患者を書き換えた病名が取り込まれた（{Trail()}）");
        // 病名の受付の患者と違う患者にそろえた細工は、確かめる順で (A) の受付と患者の組が先に当たる（tenant-export.md 16.9 の1）
        Assert.True(refusedOutput.Contains("規則 reference.patient_mismatch ", StringComparison.Ordinal), $"患者を書き換えた病名が、患者の照合の規則で拒まれなかった（{Trail()}）：{refusedOutput}");
        Assert.True(await CountAsync(refusedTarget.Database, "SELECT count(*) FROM orders.disease WHERE tenant_id = @t", ("t", s.Tenant.Id)) == 0, $"拒んだのに病名が入った（{Trail()}）");

        // (1)〜(3) 正しい書き出しは取り込め、元と同じで、受付・版の患者がいつも病名の患者と同じで、C は変わらない
        var original = await DiseaseSnapshotAsync(Root.Database, s.Tenant.Id);
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit == 0, $"正しい書き出しが取り込めない（{Trail()}）：{output}");
        AssertDiseaseSnapshotsEqual(original, await DiseaseSnapshotAsync(target.Database, s.Tenant.Id), Trail());
        Assert.True(await CountAsync(target.Database, """
            SELECT count(*) FROM orders.disease d JOIN reception.encounter e ON e.tenant_id = d.tenant_id AND e.id = d.created_encounter_id
            WHERE d.tenant_id = @t AND e.patient_id <> d.patient_id
            """, ("t", s.Tenant.Id)) == 0, $"受付の患者と違う患者の病名がある（{Trail()}）");
        Assert.True(await CountAsync(target.Database, """
            SELECT count(*) FROM orders.disease_version v JOIN reception.encounter e ON e.tenant_id = v.tenant_id AND e.id = v.encounter_id
            WHERE v.tenant_id = @t AND e.patient_id <> v.patient_id
            """, ("t", s.Tenant.Id)) == 0, $"受付の患者と違う患者の病名の版がある（{Trail()}）");
        Assert.True(await CountAsync(target.Database, """
            SELECT count(*) FROM orders.disease_version v JOIN orders.disease_version n ON n.tenant_id = v.tenant_id AND n.id = v.supersedes_version_id
            WHERE v.tenant_id = @t AND (n.disease_id <> v.disease_id OR n.patient_id <> v.patient_id)
            """, ("t", s.Tenant.Id)) == 0, $"別の病名・別の患者の版を置き換える版がある（{Trail()}）");
        AssertDiseaseSnapshotsEqual(cBefore, await DiseaseSnapshotAsync(target.Database, c.S.Tenant.Id), $"A を取り込んだ後の C（{Trail()}）");
    }
}
