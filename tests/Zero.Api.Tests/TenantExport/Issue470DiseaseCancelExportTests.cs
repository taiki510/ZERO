using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Auth;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Orders;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 病名の取消の書き出し・取り込み（#470、リスクA。REQ-406 の16。diseases.md 15.9、15.12 の DZ-43）の受入試験。実装より先に qa が、実装者とは独立に書いた。
/// 取消を書き出さないと、取り込み先で取消した病名が今の病名として戻り、会計連携・重複の知らせ・看護師と管理栄養士の読みに出る（15.9 の冒頭）。
/// 危険事象：HZ-125（別の患者の病名）、HZ-308（取り込みで病名が別の患者・別の受付に結び付く）、HZ-310（古い版の書き出し）。
///
/// 取消の型はまだないので、運用者の手順（--export-tenant / --import-tenant）・HTTP の API・DB の表・書き出しのファイルだけを使う（Issue554DiseaseExportTests と同じ道）。
/// 設計メモが決めていなくて推測した点（食い違えば、設計メモか試験のどちらかを直す）：
/// X1 ファイルは orders/disease_cancellation.ndjson（他の項目の種類と同じ「orders/&lt;表の名前&gt;.ndjson」の形。16.4）。項目は 15.9 の一覧の10個で、それ以外の項目を持たない。
/// X2 「前の版」は、取消のファイルと目録の行を除き、形の版を1つ下げた書き出しとする（15.9 は取消の版を「実装の時点の main の版の次」とし、番号を固定しない。
///    取消のほかに同じ版で変わるものがあれば、実装の PR で Issue345FormatVersionTests に MakeVersion&lt;前の版&gt; を置き、ここはそれを呼ぶ形に直す）。
/// X3 拒んだときの出力の形は Issue554 と同じ（「ファイル の 行目 の項目 … が規則 … に反しています」）。項目は 15.9 の表で括弧に書いたもの（patientId・cancelledVersionId）と、
///    (A)・(B) で照らす項目（encounterId・cancelledBy・cancelledAt）。同じ病名の2行目の取消は、2行目の行の番号で報告する。
/// X4 取消した職員が「取消の時点で医師でない」の細工は、取消の行の cancelledBy を医事職員（場面の事務。医師の職種を持たない）に替えて作る。
/// X5 「取消の後に版がある」は、2版ある病名の取消の行を版1に向け直して作る（取消の後に版2がある形。規則は 15.9 の表の「最新の版」）。
/// 看護師・管理栄養士の読み（GET …/diseases/current）は、取り込み先では管理者一（医師の職種も持つ。15.5.3 で医師も呼べる）で読む（運用者の手順で再発行できるのは管理者だけのため）。
/// 中途データの状態の本文が元と同じこと（15.12 の DZ-43 の一覧の最後）は、会計連携の台帳を作る道具が BillingLink の試験の側にあるので、ここには置かない（PR 本文の残りに書いた）。
/// 架空のデータだけを使う。
/// </summary>
[Trait("Issue", "470")]
public sealed class Issue470DiseaseCancelExportTests : TenantExportTestBase
{
    private const string CancellationFile = "orders/disease_cancellation.ndjson";
    private const string DiseaseFile = "orders/disease.ndjson";
    private const string VersionFile = "orders/disease_version.ndjson";
    private const string DiseaseMasterVersion = "2026.12.1";

    private const string T2dm = "ZD0001";
    private const string Htn = "ZD0002";
    private const string Lipid = "ZD0003";
    private const string Uri = "ZD0004";
    private const string ModAcute = "ZM0001";
    private const string Started = "2025-04-01";
    private const string OutcomeDay = "2025-10-01";
    private const string MixupReason = "架空の取消理由：同じ読みの別の患者の受付に付けた";
    private const string OtherReason = "架空の取消理由：二重に付けた";
    private const string UncodedName = "架空の取消する未コード化病名";

    /// <summary>15.9 の項目の一覧（X1）。</summary>
    private static readonly string[] CancellationKeys =
        ["diseaseId", "patientId", "cancelledVersionId", "cancelledVersionNumber", "encounterId", "cause", "reason", "cancelledBy", "cancelledAt", "cancelRequestId"];

    private static readonly string[] DiseaseTables = ["orders.disease", "orders.disease_content", "orders.disease_content_modifier", "orders.disease_version", "orders.disease_cancellation"];

    // ======================= 場面（通常の API で作る） =======================

    /// <summary>
    /// 取消の場面の中の ID。
    /// p1：D1（2型糖尿病。E1a で付け、E1b で変える。取消しない）、D2（本態性高血圧症の疑い。E1a で付け、E1b から mixup で取消。版1だけ）、
    ///     D4（急性上気道炎。E1a で付け、E1b で転帰。E1b から other で取消。版2つ）。
    /// p2：D6（脂質異常症。E2 で付ける。取消しない）。withCancelledEncounter のとき、さらに E2x で D5（未コード化）を付けて取消し、E2x を取り消す
    ///     （取消した病名の版しかない受付を取り消した医療機関。orders.disease_on_cancelled_encounter の例外。15.9）。
    /// </summary>
    private sealed record CxScenario(
        Scenario S, Guid Release,
        string D1, string V1a, string V1b,
        string D2, string V2a,
        string D4, string V4a, string V4b,
        string D6, string V6a,
        string? D5, string? V5a, string? E2x,
        string E1a, string E1b, string E2)
    {
        public string P1 => S.PatientIds[0];

        public string P2 => S.PatientIds[1];
    }

    private async Task LoadDiseaseMasterAsync(TestTenant tenant)
    {
        using var stream = typeof(OrdersModule).Assembly.GetManifestResourceStream($"Zero.Modules.Orders.Masters.zero-fictional-disease-master-{DiseaseMasterVersion}.json")
            ?? throw new Xunit.Sdk.XunitException("埋め込みの病名のマスタがない");
        using var reader = new StreamReader(stream);
        await OrdersModule.LoadMasterAsync(Root.Database.OwnerConnectionString, new TenantId(tenant.Id), await reader.ReadToEndAsync(Ct), Ct);
    }

    private static async Task<Guid> DiseaseReleaseOfAsync(TestDatabase db, Guid tenantId) =>
        Guid.Parse((await TextsAsync(db, "SELECT id::text FROM orders.master_release WHERE tenant_id = @t AND kind = 'disease' AND version = @v", ("t", tenantId), ("v", DiseaseMasterVersion))).Single());

    private static JsonObject Coded(Guid release, string code) => new() { ["coded"] = true, ["releaseId"] = release.ToString(), ["code"] = code };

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

    private static async Task<JsonNode> StatusAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode} {text}");
        return JsonNode.Parse(text)!;
    }

    private static async Task<(string DiseaseId, string VersionId)> AddAsync(Browser doctor, string encounterId, string patientId, JsonObject disease)
    {
        var json = await StatusAsync(await doctor.PostAsync($"{Enc}/{encounterId}/diseases", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["disease"] = disease.DeepClone(),
        }), HttpStatusCode.Created);
        return ((string)json["diseaseId"]!, (string)json["versionId"]!);
    }

    private static async Task<string> ChangeAsync(Browser doctor, string diseaseId, string patientId, string encounterId, string expectedVersionId, string kind, JsonObject disease) =>
        (string)(await StatusAsync(await doctor.PostAsync($"/api/diseases/{diseaseId}/versions", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId,
            ["expectedVersionId"] = expectedVersionId, ["changeKind"] = kind, ["disease"] = disease.DeepClone(),
        }), HttpStatusCode.Created))["versionId"]!;

    private static async Task<JsonNode> CancelDiseaseAsync(Browser doctor, string diseaseId, string patientId, string encounterId, string versionId, string cause, string reason) =>
        await StatusAsync(await doctor.PostAsync($"/api/diseases/{diseaseId}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["versionId"] = versionId,
            ["cause"] = cause, ["reason"] = reason,
        }), HttpStatusCode.OK);

    private static async Task<string> NewEncounterAsync(Setup setup, string patientId, Scenario s) =>
        await CreateOkAsync(setup.Clerk, CreateBody(patientId, setup, department: setup.Diabetes, visitKind: "return", sameDayReason: "別の診療科の受診（試験）",
            acknowledged: patientId == s.PatientIds[1] || patientId == s.PatientIds[3]));

    private async Task<CxScenario> SeedCancellationScenarioAsync(bool withCancelledEncounter = true)
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var setup = s.Setup;
        var doc = setup.Physician;
        await LoadDiseaseMasterAsync(s.Tenant);
        var release = await DiseaseReleaseOfAsync(Root.Database, s.Tenant.Id);
        var (p1, p2) = (s.PatientIds[0], s.PatientIds[1]);

        var e1a = await NewEncounterAsync(setup, p1, s);
        var (d1, v1a) = await AddAsync(doc, e1a, p1, DiseaseBody(Coded(release, T2dm), [Mod(release, ModAcute)], primary: true));
        var (d2, v2a) = await AddAsync(doc, e1a, p1, DiseaseBody(Coded(release, Htn), suspected: true));
        var (d4, v4a) = await AddAsync(doc, e1a, p1, DiseaseBody(Coded(release, Uri)));
        var e1b = await NewEncounterAsync(setup, p1, s);
        var v1b = await ChangeAsync(doc, d1, p1, e1b, v1a, "updated", DiseaseBody(Coded(release, T2dm), [Mod(release, ModAcute)], suspected: true, primary: true));
        var v4b = await ChangeAsync(doc, d4, p1, e1b, v4a, "outcome", DiseaseBody(Coded(release, Uri), outcome: "cured", outcomeOn: OutcomeDay));
        await CancelDiseaseAsync(doc, d2, p1, e1b, v2a, "mixup", MixupReason); // 付けた受付でない受付から（操作した受付が残る）
        await CancelDiseaseAsync(doc, d4, p1, e1b, v4b, "other", OtherReason); // 版2つの病名（取消した版は版2）

        var e2 = await NewEncounterAsync(setup, p2, s);
        var (d6, v6a) = await AddAsync(doc, e2, p2, DiseaseBody(Coded(release, Lipid)));

        string? d5 = null, v5a = null, e2x = null;
        if (withCancelledEncounter)
        {
            e2x = await NewEncounterAsync(setup, p2, s);
            (d5, v5a) = await AddAsync(doc, e2x, p2, DiseaseBody(new JsonObject { ["coded"] = false, ["text"] = UncodedName }));
            await CancelDiseaseAsync(doc, d5, p2, e2x, v5a, "mixup", MixupReason);
            // 取消した病名の版しかない受付は取り消せる（REQ-406 の12）
            Assert.Equal(HttpStatusCode.OK, (await CancelAsync(setup.Clerk, e2x, p2, "架空の理由：別の患者の受付だった")).StatusCode);
        }

        return new CxScenario(s, release, d1, v1a, v1b, d2, v2a, d4, v4a, v4b, d6, v6a, d5, v5a, e2x, e1a, e1b, e2);
    }

    // ======================= 部品 =======================

    private static Task<List<string>> CancellationRowsAsync(TestDatabase db, Guid tenantId) =>
        TextsAsync(db, "SELECT (to_jsonb(t) - 'tenant_id')::text FROM orders.disease_cancellation t WHERE t.tenant_id = @t ORDER BY 1", ("t", tenantId));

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

    /// <summary>
    /// X2：取消のファイルと目録の行を除き、形の版を取消の版（17）の前の版（16）にする。取消の後に足した版（#534 の版18・#539 の版19）の形を先に外す
    /// （<see cref="Issue345FormatVersionTests.MakeVersion17"/>。#534 の PR で合わせた）。
    /// </summary>
    private static void MakeVersionBeforeCancellation(string folder)
    {
        Issue345FormatVersionTests.MakeVersion17(folder);
        File.Delete(Path.Combine(folder, CancellationFile));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 16;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => (string?)f!["path"] == CancellationFile).ToList())
                files.Remove(entry);
        });
    }

    private static async Task AssertNothingWrittenAsync(TargetSite target, TestTenant tenant, bool tenantCreated)
    {
        foreach (var table in DiseaseTables.Append("patients.patient"))
            Assert.True(await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", tenant.Id)) == 0, $"{table} に行が入った");
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t AND status = 'active'", ("t", tenant.Id)));
        if (!tenantCreated)
            Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t", ("t", tenant.Id)));
    }

    /// <summary>取り込みの出力に、患者の ID・病名の名前・取消の理由が出ない（REQ-406 の17 と同じ考え）。</summary>
    private static void AssertNoValues(string output, CxScenario x)
    {
        foreach (var fragment in new[] { "太郎", "糖尿病", "高血圧", "上気道炎", UncodedName, MixupReason, OtherReason, x.P1, x.P2, x.D2, x.V2a })
            Assert.True(!output.Contains(fragment, StringComparison.Ordinal), $"出力に値が出た：{fragment}");
    }

    /// <summary>医療機関の作業の単位の中で ListAsync(受付) を呼び、版の ID を並べる（読みだけ。取り消す）。</summary>
    private static async Task<List<string>> ListForBillingAsync(IServiceProvider services, Guid tenantId, string encounterId)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(new TenantId(tenantId), Ct);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(Ct);
        try
        {
            var list = await scope.ServiceProvider.GetRequiredService<IEncounterDiseasesForBilling>().ListAsync(Zero.Modules.Reception.EncounterId.From(Guid.Parse(encounterId)), Ct);
            return [.. list.Select(d => $"{d.VersionId.Value}|{d.DiseaseId.Value}|{d.VersionNumber.ToString(CultureInfo.InvariantCulture)}|{d.PatientId.Value}|{d.ChangeKind}")];
        }
        finally
        {
            await unitOfWork.RollbackAsync(Ct);
        }
    }

    private static string Normalize(string body) => WithoutServerNow(WithoutTrace(body));

    /// <summary>医師の一覧・今の病名の読み・版の履歴（取消した病名を含む）の本文（場面の受付ごと）。</summary>
    private static async Task<SortedDictionary<string, string>> ReadsAsync(Browser doctor, CxScenario x)
    {
        var reads = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in new[] { x.E1a, x.E1b, x.E2 })
        {
            reads[$"{Enc}/{e}/diseases"] = Normalize(await BodyOkAsync(doctor, $"{Enc}/{e}/diseases"));
            reads[$"{Enc}/{e}/diseases/current"] = Normalize(await BodyOkAsync(doctor, $"{Enc}/{e}/diseases/current"));
        }

        foreach (var (d, e) in new[] { (x.D1, x.E1b), (x.D2, x.E1b), (x.D4, x.E1b), (x.D6, x.E2) })
            reads[$"/api/diseases/{d}/versions?encounterId={e}"] = Normalize(await BodyOkAsync(doctor, $"/api/diseases/{d}/versions?encounterId={e}"));
        return reads;
    }

    // ======================= 1. 往復（REQ-406 の16） =======================

    [Fact]
    [Trait("Req", "REQ-406-16")]
    [Trait("Hazard", "HZ-308")]
    public async Task DZ43_REQ406_16_a_tenant_with_cancelled_diseases_round_trips_and_the_cancelled_diseases_stay_cancelled_in_every_read()
    {
        var x = await SeedCancellationScenarioAsync();
        var db = Root.Database;
        var t = x.S.Tenant.Id;
        var adminUser = x.S.AdminStaff1.User;

        // 場面がそろったことを確かめる（この場面の取消が3つ（p1 の D2・D4、p2 の D5）、区分が2つ、操作した受付が付けた受付と違うものがある）。
        // 基本の場面（7.3節）も p4 の受付に取消を1つ持つ（#470 の実装の PR で、場面がすべての表の行を持つために足した）ので、医療機関の全体でなく、
        // この場面の患者 p1・p2 の取消に絞り、病名で数える（テスト担当による試験の直し）
        Assert.Equal(new[] { x.D2, x.D4, x.D5! }.Order(StringComparer.Ordinal),
            (await TextsAsync(db, "SELECT disease_id::text FROM orders.disease_cancellation WHERE tenant_id = @t AND patient_id IN (@p1, @p2)",
                ("t", t), ("p1", Guid.Parse(x.P1)), ("p2", Guid.Parse(x.P2)))).Order(StringComparer.Ordinal));
        Assert.Equal(["mixup", "other"], await TextsAsync(db, "SELECT DISTINCT cause FROM orders.disease_cancellation WHERE tenant_id = @t ORDER BY 1", ("t", t)));
        Assert.Equal("cancelled", await StatusOfAsync(x.S.Setup.Clerk, x.E2x!));

        var reads = await ReadsAsync(x.S.Admin1, x);
        var billing = new Dictionary<string, List<string>>();
        foreach (var e in new[] { x.E1a, x.E1b, x.E2 }) billing[e] = await ListForBillingAsync(Services, t, e);
        var original = await CancellationRowsAsync(db, t);
        var originalAll = await SnapshotAsync(db, t);

        var (target, folder) = await RoundTripAsync(x.S.Tenant);

        // (1) 取消の行が、全部の列で元と同じ（取消した職員・時刻・操作した受付・区分・理由・要求の識別子）。範囲の他の表も元と同じ
        Assert.Equal(original, await CancellationRowsAsync(target.Database, t));
        AssertSnapshotsEqual(originalAll, await SnapshotAsync(target.Database, t), "取り込み先（範囲の全部）");

        // (2) 書き出しのファイル（X1）：行が医療機関の取消の行と1対1（病名の ID の並びが同じ。この場面の D2・D4・D5 を含む）で、項目は 15.9 の一覧のとおり。目録に載る
        var rows = RowsOf(folder, CancellationFile);
        var dbCancelled = (await TextsAsync(db, "SELECT disease_id::text FROM orders.disease_cancellation WHERE tenant_id = @t", ("t", t))).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(original.Count, rows.Count);
        Assert.Equal(dbCancelled, rows.Select(r => (string)r["diseaseId"]!).Order(StringComparer.Ordinal));
        Assert.Subset(dbCancelled.ToHashSet(StringComparer.Ordinal), new HashSet<string>([x.D2, x.D4, x.D5!], StringComparer.Ordinal));
        foreach (var row in rows)
            Assert.Equal(CancellationKeys.Order(StringComparer.Ordinal), row.Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.Contains(ManifestOf(folder)["files"]!.AsArray(), f => (string?)f!["path"] == CancellationFile);

        // (3) 取り込み先で、医師の一覧（current・cancelled）・今の病名の読み・版の履歴（cancellation）の本文が元と同じ
        var (admin, _) = await ReissueAndLoginAsync(target, x.S.Tenant, adminUser.UserId, adminUser.DisplayName);
        Assert.Equal(reads, await ReadsAsync(admin, x));

        // (4) 取消した病名は、取り込み先でも今の病名・今の病名の読みに出ず、一覧の cancelled に出る（元と同じであることに加えて、中身でも確かめる）
        var list = JsonNode.Parse(await BodyOkAsync(admin, $"{Enc}/{x.E1b}/diseases"))!;
        var current = list["current"]!.AsArray().Select(n => (string)n!["diseaseId"]!).ToArray();
        Assert.Contains(x.D1, current);
        Assert.DoesNotContain(x.D2, current);
        Assert.DoesNotContain(x.D4, current);
        Assert.Equal(new[] { x.D2, x.D4 }.Order(), list["cancelled"]!.AsArray().Select(n => (string)n!["diseaseId"]!).Order());
        var nurseView = await BodyOkAsync(admin, $"{Enc}/{x.E1b}/diseases/current");
        Assert.DoesNotContain(x.D2, nurseView, StringComparison.Ordinal);
        Assert.DoesNotContain(x.D4, nurseView, StringComparison.Ordinal);

        // (5) 会計連携の公開の読み ListAsync が、受付ごとに元と同じ（取消した病名の版を返さない）
        foreach (var (e, expected) in billing)
            Assert.Equal(expected, await ListForBillingAsync(target.App.Services, t, e));
        Assert.DoesNotContain(await ListForBillingAsync(target.App.Services, t, x.E1a), v => v.StartsWith(x.V2a, StringComparison.Ordinal));

        // (6) 取り込み先でも、取消した病名に版を足せない（409 disease-cancelled。トリガーと手順の確かめが取り込んだ取消に効く）
        var versions = await CountAsync(target.Database, "SELECT count(*) FROM orders.disease_version WHERE tenant_id = @t", ("t", t));
        using (var refused = await admin.PostAsync($"/api/diseases/{x.D2}/versions", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = x.P1, ["encounterId"] = x.E1b, ["expectedVersionId"] = x.V2a, ["changeKind"] = "outcome",
            ["disease"] = DiseaseBody(Coded(await DiseaseReleaseOfAsync(target.Database, t), Htn), suspected: true, outcome: "cured", outcomeOn: OutcomeDay),
        }))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal("urn:zero:problem:disease-cancelled", await ProblemTypeAsync(refused));
        }

        Assert.Equal(versions, await CountAsync(target.Database, "SELECT count(*) FROM orders.disease_version WHERE tenant_id = @t", ("t", t)));

        // (7) 書き出し直しのバイト一致
        var again = await ExportOkAsync(x.S.Tenant, target.Database);
        Assert.True(File.ReadAllBytes(Path.Combine(folder, CancellationFile)).SequenceEqual(File.ReadAllBytes(Path.Combine(again, CancellationFile))),
            $"{CancellationFile} を書き出し直すと、バイト列が元の書き出しと違う");
    }

    [Fact]
    [Trait("Req", "REQ-406-16")]
    [Trait("Req", "REQ-406-12")]
    public async Task DZ43_REQ406_16_a_tenant_whose_cancelled_encounter_has_only_a_cancelled_disease_can_be_imported()
    {
        // 取消した病名の版しかない受付を取り消した医療機関（正しい元の環境）の書き出しは、orders.disease_on_cancelled_encounter で拒まれない（15.9 の「今の確かめの直し」）
        var x = await SeedCancellationScenarioAsync();
        var target = await NewTargetAsync();
        var folder = await ExportOkAsync(x.S.Tenant);

        var (exit, output) = await ImportAsync(target, folder);

        Assert.True(exit == 0, $"取消した病名だけの受付を取り消した医療機関が取り込めない：{output}");
        Assert.DoesNotContain("orders.disease_on_cancelled_encounter", output, StringComparison.Ordinal);
        Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM orders.disease_cancellation WHERE tenant_id = @t AND disease_id = @d",
            ("t", x.S.Tenant.Id), ("d", Guid.Parse(x.D5!))));
    }

    [Fact]
    [Trait("Req", "REQ-406-16")]
    [Trait("Hazard", "HZ-308")]
    public async Task DZ43_REQ406_16_the_cancelled_encounter_exception_applies_only_to_cancelled_diseases()
    {
        // 取消していない病名の版を取消の受付に向けた細工は、今のまま orders.disease_on_cancelled_encounter で拒まれる（例外を「病名に取消の行がある」場合に狭める）
        var x = await SeedCancellationScenarioAsync();
        var tampered = Clone(await ExportOkAsync(x.S.Tenant));
        var line = Edit(tampered, VersionFile, r => (string?)r["id"] == x.V6a, r => r["encounterId"] = x.E2x);
        Edit(tampered, DiseaseFile, r => (string?)r["id"] == x.D6, r => r["createdEncounterId"] = x.E2x);
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.True(exit != 0, "取消していない病名を取消の受付に向けた書き出しが取り込まれた");
        Assert.True(output.Contains("規則 orders.disease_on_cancelled_encounter ", StringComparison.Ordinal), $"規則 orders.disease_on_cancelled_encounter で拒まれなかった（出力：{output}）");
        Assert.True(output.Contains($"{VersionFile} の {line} 行目", StringComparison.Ordinal) || output.Contains(DiseaseFile, StringComparison.Ordinal), $"ファイルと行が出ない（出力：{output}）");
        await AssertNothingWrittenAsync(target, x.S.Tenant, tenantCreated: true);
    }

    // ======================= 2. 細工した書き出しを拒む（15.9 の表） =======================

    [Theory]
    [Trait("Req", "REQ-406-16")]
    [Trait("Hazard", "HZ-308")]
    [Trait("Hazard", "HZ-125")]
    [InlineData("c1_encounter_of_another_patient", "reference.patient_mismatch")]
    [InlineData("c2_encounter_missing", "reference.missing")]
    [InlineData("c3_cancelled_by_an_unknown_staff", "reference.missing")]
    [InlineData("c4_cancellation_patient_differs_from_the_disease_patient", "orders.disease_cancellation_mismatch")]
    [InlineData("c5_cancellation_of_another_patients_disease", "orders.disease_cancellation_mismatch")]
    [InlineData("c6_disease_not_in_the_export", "reference.missing")]
    [InlineData("c7_version_of_another_disease", "orders.disease_cancellation_mismatch")]
    [InlineData("c8_version_number_does_not_match_the_version", "orders.disease_cancellation_mismatch")]
    [InlineData("c9_version_not_in_the_export", "reference.missing")]
    [InlineData("c10_not_the_latest_version_a_version_follows_the_cancellation", "orders.disease_cancellation_not_latest")]
    [InlineData("c11_two_cancellations_of_the_same_disease", "value.duplicate")]
    [InlineData("c12_cancelled_by_a_clerk", "role.not_held_at_time")]
    [InlineData("c13_cancelled_before_the_version_was_finalized", "orders.time_out_of_order")]
    public async Task DZ43_REQ406_16_a_tampered_cancellation_is_refused_by_the_intended_rule_and_nothing_is_written(string tamper, string rule)
    {
        var x = await SeedCancellationScenarioAsync();
        var folder = Clone(await ExportOkAsync(x.S.Tenant));
        var (file, line, field) = Tamper(tamper, x, folder);
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, folder);

        Assert.True(exit != 0, $"{tamper}：拒まれなかった");
        Assert.True(output.Contains($"規則 {rule} ", StringComparison.Ordinal), $"{tamper}：規則 {rule} で拒まれなかった（出力：{output}）");
        Assert.True(output.Contains($"{file} の {line} 行目", StringComparison.Ordinal), $"{tamper}：ファイル {file} の行の番号 {line} が出ない（出力：{output}）");
        if (field is not null) Assert.True(output.Contains($"項目 {field} ", StringComparison.Ordinal), $"{tamper}：項目 {field} が出ない（出力：{output}）");
        Assert.DoesNotContain("PostgresException", output, StringComparison.Ordinal); // DB の外部キー・トリガーより先に、アプリの確かめが止める
        await AssertNothingWrittenAsync(target, x.S.Tenant, tenantCreated: true);
        AssertNoValues(output, x);
    }

    /// <summary>細工を当て、(報告されるファイル, 行の番号, 項目) を返す。D2 の取消（p1、操作した受付 E1b、版1）と D4 の取消（p1、版2）を書き換える。</summary>
    private static (string File, int Line, string? Field) Tamper(string tamper, CxScenario x, string f)
    {
        bool D2(JsonObject r) => (string?)r["diseaseId"] == x.D2;
        bool D4(JsonObject r) => (string?)r["diseaseId"] == x.D4;
        string StaffWithRoles(params string[] roles) => (string)RowsOf(f, "access/staff.ndjson")
            .First(s => s["roles"]!.AsArray().Select(r => (string?)r).Order().SequenceEqual(roles.Order()))["id"]!;
        const string format = "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'";

        switch (tamper)
        {
            case "c1_encounter_of_another_patient":
                // 操作した受付を p2 の受付にした（患者は p1 のまま）
                return (CancellationFile, Edit(f, CancellationFile, D2, r => r["encounterId"] = x.E2), "encounterId");
            case "c2_encounter_missing":
                return (CancellationFile, Edit(f, CancellationFile, D2, r => r["encounterId"] = Guid.NewGuid().ToString()), "encounterId");
            case "c3_cancelled_by_an_unknown_staff":
                return (CancellationFile, Edit(f, CancellationFile, D2, r => r["cancelledBy"] = Guid.NewGuid().ToString()), "cancelledBy");
            case "c4_cancellation_patient_differs_from_the_disease_patient":
                // 取消の患者と操作した受付を、そろえて p2 にした（(A) の受付と患者の組は通る形。病名 D2 の患者 p1 と違う）
                return (CancellationFile, Edit(f, CancellationFile, D2, r =>
                {
                    r["patientId"] = x.P2;
                    r["encounterId"] = x.E2;
                }), "patientId");
            case "c5_cancellation_of_another_patients_disease":
                // p1 の受付・患者のまま、取消す病名と版を p2 の病名 D6 にした（別の患者の病名の取消）
                return (CancellationFile, Edit(f, CancellationFile, D2, r =>
                {
                    r["diseaseId"] = x.D6;
                    r["cancelledVersionId"] = x.V6a;
                    r["cancelledVersionNumber"] = 1;
                }), "patientId");
            case "c6_disease_not_in_the_export":
                return (CancellationFile, Edit(f, CancellationFile, D2, r => r["diseaseId"] = Guid.NewGuid().ToString()), "diseaseId");
            case "c7_version_of_another_disease":
                // D2 の取消の版を、同じ患者 p1 の別の病名 D1 の版1にした
                return (CancellationFile, Edit(f, CancellationFile, D2, r => r["cancelledVersionId"] = x.V1a), "cancelledVersionId");
            case "c8_version_number_does_not_match_the_version":
                // D4 の取消の版の ID（版2）はそのまま、番号を1にした
                return (CancellationFile, Edit(f, CancellationFile, D4, r => r["cancelledVersionNumber"] = 1), "cancelledVersionId");
            case "c9_version_not_in_the_export":
                return (CancellationFile, Edit(f, CancellationFile, D2, r => r["cancelledVersionId"] = Guid.NewGuid().ToString()), "cancelledVersionId");
            case "c10_not_the_latest_version_a_version_follows_the_cancellation":
                // X5：D4 の取消を版1に向け直した（取消の後に版2がある）
                return (CancellationFile, Edit(f, CancellationFile, D4, r =>
                {
                    r["cancelledVersionId"] = x.V4a;
                    r["cancelledVersionNumber"] = 1;
                }), null);
            case "c11_two_cancellations_of_the_same_disease":
                {
                    // D2 の取消を写し、要求の識別子だけを変えて、元の行のすぐ後に足した（X3：2行目の行の番号で報告する）
                    var line = 0;
                    Rewrite(f, CancellationFile, rows =>
                    {
                        var i = rows.FindIndex(D2);
                        Assert.True(i >= 0);
                        var copy = rows[i].DeepClone().AsObject();
                        copy["cancelRequestId"] = Guid.NewGuid().ToString();
                        copy["cause"] = "other";
                        rows.Insert(i + 1, copy);
                        line = i + 2;
                        return rows;
                    });
                    return (CancellationFile, line, null);
                }

            case "c12_cancelled_by_a_clerk":
                // X4：取消した職員を、医師の職種を持たない医事職員にした
                return (CancellationFile, Edit(f, CancellationFile, D2, r => r["cancelledBy"] = StaffWithRoles("clerk")), "cancelledBy");
            case "c13_cancelled_before_the_version_was_finalized":
                {
                    // D4 の取消の時刻を、取消した版（版2）の確定の時刻の1マイクロ秒前にした
                    var finalized = DateTime.ParseExact((string)RowsOf(f, VersionFile).Single(r => (string?)r["id"] == x.V4b)["finalizedAt"]!, format,
                        CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
                    return (CancellationFile, Edit(f, CancellationFile, D4, r => r["cancelledAt"] = finalized.AddTicks(-10).ToString(format, CultureInfo.InvariantCulture)), "cancelledAt");
                }

            default:
                throw new InvalidOperationException(tamper);
        }
    }

    // ======================= 3. 古い版（15.9 の「形の版」「古い版の取り込み」） =======================

    [Fact]
    [Trait("Req", "REQ-406-16")]
    [Trait("Hazard", "HZ-310")]
    public async Task DZ43_REQ406_16_an_export_of_the_version_before_cancellations_is_imported_without_cancellations_and_without_a_notice()
    {
        // 取消のない時代の書き出し（X2）は、取消なしとして入る。取消の受付の例外の場面は、取消のない時代にはないので含めない
        var x = await SeedCancellationScenarioAsync(withCancelledEncounter: false);
        var old = Clone(await ExportOkAsync(x.S.Tenant));
        MakeVersionBeforeCancellation(old);
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, old);

        Assert.True(exit == 0, $"取消の版の前の版の書き出しが取り込めない：{output}");
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM orders.disease_cancellation WHERE tenant_id = @t", ("t", x.S.Tenant.Id)));
        Assert.DoesNotContain("disease_cancellation", output, StringComparison.Ordinal); // 知らせは出さない（取消のなかった時代の書き出しなので、それが正しい）
        Assert.Equal(await CountAsync(Root.Database, "SELECT count(*) FROM orders.disease_version WHERE tenant_id = @t", ("t", x.S.Tenant.Id)),
            await CountAsync(target.Database, "SELECT count(*) FROM orders.disease_version WHERE tenant_id = @t", ("t", x.S.Tenant.Id)));
        AssertNoValues(output, x);
    }

    [Fact]
    [Trait("Req", "REQ-406-16")]
    [Trait("Hazard", "HZ-310")]
    public async Task DZ43_REQ406_16_an_export_claiming_the_version_before_cancellations_but_carrying_the_cancellation_file_is_refused()
    {
        // 古い版を名乗りながら取消のファイルを持つ書き出しは、知らない項目の種類として拒む（15.9。PortableItemType.SinceFormatVersion）
        var x = await SeedCancellationScenarioAsync(withCancelledEncounter: false);
        var lying = Clone(await ExportOkAsync(x.S.Tenant));
        Issue345FormatVersionTests.MakeVersion17(lying); // 取消の後の版（#534 の版18・#539 の版19）の形は外し、取消のファイルだけを持たせる（#534・#539 の PR で合わせた）
        RewriteManifest(lying, m => m["formatVersion"] = 16);
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, lying);

        Assert.True(exit != 0, "前の版を名乗って取消のファイルを持つ書き出しが取り込まれた");
        await AssertNothingWrittenAsync(target, x.S.Tenant, tenantCreated: false);
        AssertNoValues(output, x);
    }
}
