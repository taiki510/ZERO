using System.Collections;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using static Zero.Api.Tests.TenantExport.OrdersExportCatalog;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 処方を医療機関単位の書き出し・取り込みに入れる（#447、リスクA）の受入試験。設計メモ docs/specs/tenant-export.md 15節（特に 15.5・15.9）、
/// prescriptions.md 12節の P-5、ADR-0039。危険事象 HZ-308（取り込みで処方が別の患者・受付・職員に結び付く）・HZ-309・HZ-310・HZ-113・HZ-115・HZ-116。
/// 実装より先に、実装者とは独立に qa が書いた。実装の前なので、ほとんどの試験は落ちる（実装の PR で Status=Pending を外す）。
///
/// 実装の型はまだないので、運用者の手順（--export-tenant / --import-tenant）・HTTP の API・DB の表・書き出しのファイルだけを使う。
/// 例外は2つで、設計メモが名前を決めている口を、名前で探して（リフレクションで）呼ぶ：<c>Zero.Modules.Orders.IPortablePrescriptionCheck</c>（15.3・15.9 の4の「口を直接呼ぶ」）と
/// <c>Zero.Modules.Orders.OrderMasterCatalog</c>（15.3・15.9 の7）。見つからなければ、その旨で落ちる。
///
/// 設計メモが決めていなくて推測した点（実装で食い違えば、設計メモか試験のどちらかを直す。PR 本文にも書いた）：
/// Q1 拒んだときの出力は、今の取り込みと同じ「取り込みを拒みました：&lt;ファイル&gt; の &lt;行&gt; 行目 の項目 &lt;項目&gt; が規則 &lt;符号&gt; に反しています。」の形
///    （Kernel の PortableImportException の文）。行の番号は1から。複数の行・ファイルにまたがる細工は、どのファイルで報告するかを決めていないので、候補のどれかで照らす。
/// Q2 Orders の取り込みの口を DI に登録する拡張メソッドは、ほかのモジュールと同じく Orders のアセンブリの public static で、名前に Portability を含む（例 AddOrdersPortability）。
/// Q3 IPortablePrescriptionCheck の、版の事実を引くメソッドは、版の ID の集まり（Guid か Guid を1つ持つ値の型）と CancellationToken を受け、Task で結果を返す。
///    結果は辞書か一覧で、各要素の文字列表現（record の ToString）に、版・処方・患者・受付の ID が出る。
/// Q4 OrderMasterCatalog は、(種類, 出典, 版, 要約値) を持つ要素の一覧を返す public か internal の static なメソッドかプロパティを持つ（項目名は Kind・Source・Version と、
///    名前に Sha か Hash を含むもの）。
/// Q5 古い版の知らせ billing_link.prescription_not_in_export の件数は、その知らせの行に10進の数で出る。
/// Q6 15.9 の4(o6) は「確定した処方の下書きの finalizedVersionId を null にする」と書くが、そうすると版を指す下書きがなくなり orders.version_without_draft にも当たる
///    （規則の照らしが、確かめの順に左右される）。そこで、破棄した下書き（診察終了の受付）の破棄の印を消して「開いた下書き」にする形にした。
/// Q7 15.9 の3の「輪にした」は、2つの処方の輪だと時刻の前後（orders.copy_source_finalized_after_copy・orders.time_out_of_order）にも必ず当たるので、
///    自分の版を写した元にした輪（長さ1）にし、処方・中身の作成の時刻を版の確定の時刻にそろえて、ほかの規則を通る形にした。
/// 架空のデータだけを使う。
/// </summary>
[Trait("Issue", "447")]
public sealed class Issue447PrescriptionExportTests : TenantExportTestBase
{
    private const string Timestamp = "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'";

    private static readonly string[] OrdersTables = [.. Tables.Select(t => t.Table)];

    // ======================= 場面（15.9 の1。通常の API で作る） =======================

    /// <summary>処方の場面の中の ID（細工の試験が読む）。</summary>
    private sealed record RxScenario(
        Scenario S, CatalogRelease R2, CatalogRelease R3, string RenamedDrug, string UnavailableDrug,
        string RxA, string VA, string RxB, string VB, string RxC, string VC, string RxD, string VD, string RxE, string EE,
        string RxF, string EF, string RxG, string VG, string RxH, string EH, string RxJ, string VJ, string EJ, string RxK, string EK,
        int LaterDemographicsVersion)
    {
        public string P1 => S.PatientIds[0];

        public string P2 => S.PatientIds[1];

        public string P3 => S.PatientIds[2];
    }

    /// <summary>
    /// 7.3節の場面（<see cref="TenantExportTestBase.SeedScenarioAsync"/>。患者4人・受付の5つの状態・記録。#447 で処方を2件足した）に、15.9 の1の処方を足す。
    /// 埋め込みの 2026.12.2 と 2026.12.3 を読み込み、今の版を 2026.12.2 にしてから作り、最後に今の版を 2026.12.3 にする。
    /// <list type="bullet">
    /// <item>RxA（p1）：4行（院外。0.5錠の1回量、錠の時点ごとの量（朝・昼・夕）、成分量の1日量で補足に量のある行（確かめて確定）、頓用の回数）を確定。
    /// 時点ごとの量の行は #911 まではインスリンだった。#911 から注射の行は投与総量がないと確定できず、2026.12.2 に投与総量の単位がないので内服の錠にした</item>
    /// <item>RxG（p2。管理者一＝医師も持つ が作る）：2026.12.3 で名前の変わる薬を、2026.12.2 で確定</item>
    /// <item>RxB（p1）：RxA の版を写して確定。RxC（p1、院内）：RxB の版を写して確定（写した元のつながりの長さ2）</item>
    /// <item>RxD（p3）：寝る前の錠の時点ごとの量（#911 まではインスリン）。中身を2回保存してから確定</item>
    /// <item>RxE（p2）：量のない行と用法のない行の下書き（受付済みの受付。確定も破棄もしていない）</item>
    /// <item>RxF（p3）：保存してから破棄した下書き。その後、受付の記録を確定（診察終了）</item>
    /// <item>RxJ（p3）：1行（1.5錠）の確定（細工の的）</item>
    /// <item>今の版を 2026.12.3 にした後、RxH（p2。管理者一）：RxG の版を写す。行は 2026.12.2 を指したまま（release-outdated）</item>
    /// <item>RxK（p3。管理者一）：そろった1行の下書き（取り込み先で続きを書く）</item>
    /// <item>最後に p1 の連絡先を訂正する（処方の確定の後に記録した基本情報の版。細工 (o21) で使う）</item>
    /// </list>
    /// </summary>
    private async Task<RxScenario> SeedRxScenarioAsync(string code = "kakuu-01", string name = "架空第一クリニック", string marker = "", int slot = 0)
    {
        var s = await SeedScenarioAsync(code, name, marker, slot);
        var setup = s.Setup;
        var doc = setup.Physician;
        var admin = s.Admin1; // 管理者一は医師の職種も持つ（取り込み先で管理者だけ戻して処方の続きを書くため）
        var (p1, p2, p3) = (s.PatientIds[0], s.PatientIds[1], s.PatientIds[2]);

        var r2 = await LoadCatalogMasterAsync(s.Tenant, CatalogDrugVersion2);
        var r3 = await LoadCatalogMasterAsync(s.Tenant, CatalogDrugVersion3);
        await SetCurrentReleaseAsync(Root.Database, s.Tenant.Id, r2);
        var (renamed, unavailable) = await CatalogDifferencesAsync(Root.Database, s.Tenant.Id, r2, r3);
        var renamedUnit = await ProductUnitAsync(Root.Database, s.Tenant.Id, r2, renamed);

        async Task<string> Encounter(string patientId) => await CreateOkAsync(setup.Clerk, CreateBody(patientId, setup, department: setup.Diabetes, visitKind: "return",
            sameDayReason: "別の診療科の受診（試験）", acknowledged: patientId == s.PatientIds[1] || patientId == s.PatientIds[3]));

        // RxA
        var ea = await Encounter(p1);
        var (rxA, va) = await FinalizedPrescriptionAsync(doc, ea, p1, [3],
            CatalogLine(r2, 1, CatalogDrugA, CatalogUniform("0.5")),
            CatalogLine(r2, 2, CatalogTimedTablet, CatalogPerTimingIn("tablet", ("morning", "2"), ("noon", "1"), ("evening", "1.5"))),
            CatalogLine(r2, 3, CatalogDrugA, CatalogUniform("250", "mg", "daily", "ingredient"), CatalogQd, "7", note: "朝2錠を追加（架空の補足）"),
            CatalogLine(r2, 4, CatalogDrugA, CatalogUniform("1"), CatalogPrn, "5", "times"));

        // RxG（名前の変わる薬。管理者一）
        var eg = await Encounter(p2);
        var (rxG, vg) = await FinalizedPrescriptionAsync(admin, eg, p2, [], CatalogLine(r2, 1, renamed, CatalogUniform("1", renamedUnit), CatalogTid, "14"));

        // RxB・RxC（写す。つながりの長さ2。RxC は院内）
        var eb = await Encounter(p1);
        var (rxB, revB) = await CreatePrescriptionAsync(doc, eb, p1, va);
        var vb = await FinalizePrescriptionAsync(doc, rxB, eb, p1, revB, 3);
        var ec = await Encounter(p1);
        var (rxC, revC) = await CreatePrescriptionAsync(doc, ec, p1, vb, dispensing: "inside");
        var vc = await FinalizePrescriptionAsync(doc, rxC, ec, p1, revC, 3);

        // RxD（寝る前。中身を2回保存）
        var ed = await Encounter(p3);
        var (rxD, revD) = await CreatePrescriptionAsync(doc, ed, p3);
        revD = await SavePrescriptionAsync(doc, rxD, ed, p3, revD, "outside", CatalogLine(r2, 1, CatalogTimedTablet, CatalogPerTimingIn("tablet", ("bedtime", "1")), CatalogBedtime, "14"));
        revD = await SavePrescriptionAsync(doc, rxD, ed, p3, revD, "outside", CatalogLine(r2, 1, CatalogTimedTablet, CatalogPerTimingIn("tablet", ("bedtime", "1.5")), CatalogBedtime, "14"));
        var vd = await FinalizePrescriptionAsync(doc, rxD, ed, p3, revD);

        // RxE（量のない行・用法のない行の下書き）
        var ee = await Encounter(p2);
        var (rxE, _) = await DraftPrescriptionAsync(doc, ee, p2,
            CatalogLine(r2, 1, CatalogDrugA, null, CatalogTid, "14"),
            CatalogLine(r2, 2, CatalogDrugA, CatalogUniform("1"), null, null));

        // RxF（破棄した下書き。受付は記録を確定して診察終了）
        var ef = await Encounter(p3);
        var (rxF, revF) = await DraftPrescriptionAsync(doc, ef, p3, CatalogLine(r2, 1, CatalogDrugA, CatalogUniform("1"), CatalogTid, "7"));
        await DiscardPrescriptionAsync(doc, rxF, ef, p3, revF);
        var (recordF, recordRevF) = await CreateDraftOkAsync(doc, ef, p3);
        recordRevF = await SaveOkAsync(doc, recordF, p3, ef, recordRevF, "架空の訴え", "架空の所見", "架空の評価", "架空の計画");
        using (var finalized = await FinalizeAsync(doc, recordF, p3, ef, recordRevF))
            Assert.Equal(HttpStatusCode.OK, finalized.StatusCode);

        // RxJ（細工の的）
        var ej = await Encounter(p3);
        var (rxJ, vj) = await FinalizedPrescriptionAsync(doc, ej, p3, [], CatalogLine(r2, 1, CatalogDrugA, CatalogUniform("1.5"), CatalogTid, "7"));

        // 今の版を 2026.12.3 に切り替えてから、RxG の版を写す（行は 2026.12.2 を指したまま）
        await SetCurrentReleaseAsync(Root.Database, s.Tenant.Id, r3);
        var eh = await Encounter(p2);
        var (rxH, revH) = await CreatePrescriptionAsync(admin, eh, p2, vg);
        Assert.Equal(r2.DrugRelease.ToString(), (await TextsAsync(Root.Database,
            "SELECT l.drug_release_id::text FROM orders.prescription_line l JOIN orders.prescription_draft d ON d.tenant_id = l.tenant_id AND d.content_id = l.content_id WHERE d.prescription_id = @r",
            ("r", Guid.Parse(rxH)))).Single());
        Assert.Contains("\"release-outdated\"", await BodyOkAsync(admin, $"/api/encounters/{eh}/prescriptions"), StringComparison.Ordinal);
        using (var refused = await FinalizePrescriptionRawAsync(admin, rxH, eh, p2, revH))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Contains("master-entry-unavailable", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        // RxK（管理者一のそろった下書き）
        var ek = await Encounter(p3);
        var (rxK, _) = await DraftPrescriptionAsync(admin, ek, p3, CatalogLine(r3, 1, CatalogDrugA == renamed || CatalogDrugA == unavailable ? "ZX0005" : CatalogDrugA, CatalogUniform("1"), CatalogTid, "7"));

        // 処方の確定の後に、p1 の基本情報の版を1つ足す
        var opened = await OpenAsync(setup.Clerk, p1);
        using (var corrected = await CorrectAsync(setup.Clerk, p1, opened, phone: "000-0000-6666"))
            Assert.Equal(HttpStatusCode.Created, corrected.StatusCode);
        var later = int.Parse((await TextsAsync(Root.Database, "SELECT max(version)::text FROM patients.demographics_version WHERE patient_id = @p", ("p", Guid.Parse(p1)))).Single(), CultureInfo.InvariantCulture);

        return new RxScenario(s, r2, r3, renamed, unavailable, rxA, va, rxB, vb, rxC, vc, rxD, vd, rxE, ee, rxF, ef, rxG, vg, rxH, eh, rxJ, vj, ej, rxK, ek, later);
    }

    /// <summary>
    /// 2026.12.2 と 2026.12.3 の違い（15.3 の「試験の場面のための架空の版」）：(1) 名前だけ変えた薬（どちらでも使える）、(2) 2026.12.3 で使えなくした薬。
    /// どの薬にするかは実装が ZX0001〜ZX0901 から選ぶので、DB に読み込んだ行から決める。
    /// </summary>
    private static async Task<(string Renamed, string Unavailable)> CatalogDifferencesAsync(TestDatabase db, Guid tenantId, CatalogRelease r2, CatalogRelease r3)
    {
        const string Diff = """
            SELECT a.code FROM orders.drug a JOIN orders.drug b ON b.tenant_id = a.tenant_id AND b.code = a.code AND b.release_id = @r3
            WHERE a.tenant_id = @t AND a.release_id = @r2 AND {0} ORDER BY a.code
            """;
        var renamed = await TextsAsync(db, string.Format(CultureInfo.InvariantCulture, Diff, "a.name <> b.name AND a.available AND b.available"), ("t", tenantId), ("r2", r2.DrugRelease), ("r3", r3.DrugRelease));
        var unavailable = await TextsAsync(db, string.Format(CultureInfo.InvariantCulture, Diff, "a.available AND NOT b.available"), ("t", tenantId), ("r2", r2.DrugRelease), ("r3", r3.DrugRelease));
        Assert.True(renamed.Count >= 1, "2026.12.3 に、名前を変えた薬がない（15.3 の (1)）");
        Assert.True(unavailable.Count >= 1, "2026.12.3 に、使えなくした薬がない（15.3 の (2)）");
        return (renamed[0], unavailable[0]);
    }

    /// <summary>その版の薬の、製剤量の単位の符号。</summary>
    private static async Task<string> ProductUnitAsync(TestDatabase db, Guid tenantId, CatalogRelease release, string drugCode) =>
        (await TextsAsync(db, "SELECT unit_code FROM orders.drug_unit WHERE tenant_id = @t AND release_id = @r AND drug_code = @c AND substance = 'product' ORDER BY unit_code",
            ("t", tenantId), ("r", release.DrugRelease), ("c", drugCode))).First();

    // ======================= 1. 往復（受入条件1） =======================

    [Fact]
    [Trait("Req", "#447-1")]
    [Trait("Hazard", "HZ-116")]
    public async Task Orders_RoundTrip_AllPrescriptionItemTypesSurviveExportAndImport()
    {
        var x = await SeedRxScenarioAsync();
        var db = Root.Database;
        var t = x.S.Tenant.Id;

        // 最初に、場面がそろったことを確かめる（符号が全部出ていなければ、元と比べる試験が見逃す）
        foreach (var table in OrdersTables)
            Assert.True(await CountAsync(db, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", t)) > 0, $"場面に {table} の行がない");
        async Task<string[]> Distinct(string sql) => [.. (await TextsAsync(db, sql, ("t", t))).Order(StringComparer.Ordinal)];
        Assert.Equal(["inside", "outside"], await Distinct("SELECT DISTINCT dispensing FROM orders.prescription_content WHERE tenant_id = @t"));
        Assert.Equal(["per_timing", "uniform"], await Distinct("SELECT DISTINCT dose_mode FROM orders.prescription_line WHERE tenant_id = @t AND dose_mode IS NOT NULL"));
        Assert.Equal(["ingredient", "product"], await Distinct("SELECT DISTINCT dose_substance FROM orders.prescription_line WHERE tenant_id = @t AND dose_substance IS NOT NULL"));
        Assert.Equal(["daily", "once"], await Distinct("SELECT DISTINCT dose_per FROM orders.prescription_line WHERE tenant_id = @t AND dose_per IS NOT NULL"));
        Assert.Equal(["days", "times"], await Distinct("SELECT DISTINCT duration_kind FROM orders.prescription_line WHERE tenant_id = @t AND duration_kind IS NOT NULL"));
        Assert.Equal(["bedtime", "evening", "morning", "noon"], await Distinct("SELECT DISTINCT timing FROM orders.prescription_line_timing_dose WHERE tenant_id = @t"));
        Assert.True(await CountAsync(db, "SELECT count(*) FROM orders.prescription_line WHERE tenant_id = @t AND dose_mode IS NULL", ("t", t)) > 0, "量のない行がない");
        Assert.True(await CountAsync(db, "SELECT count(*) FROM orders.prescription_line WHERE tenant_id = @t AND usage_code IS NULL", ("t", t)) > 0, "用法のない行がない");
        Assert.True(await CountAsync(db, "SELECT count(*) FROM orders.prescription_draft WHERE tenant_id = @t AND discarded_at IS NOT NULL", ("t", t)) > 0, "破棄した下書きがない");
        Assert.True(await CountAsync(db, """
            SELECT count(*) FROM orders.prescription_draft d JOIN orders.prescription p ON p.tenant_id = d.tenant_id AND p.id = d.prescription_id
            JOIN reception.encounter_state s ON s.tenant_id = p.tenant_id AND s.encounter_id = p.encounter_id
            WHERE d.tenant_id = @t AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL AND s.status = 'in_examination'
            """, ("t", t)) > 0, "診察中の受付の、確定も破棄もしていない下書きがない");
        Assert.True(await CountAsync(db, """
            SELECT count(*) FROM orders.prescription c JOIN orders.prescription_version v ON v.id = c.copied_from_version_id
            JOIN orders.prescription b ON b.id = v.prescription_id WHERE c.tenant_id = @t AND b.copied_from_version_id IS NOT NULL
            """, ("t", t)) > 0, "写した元のつながりの長さ2の処方がない");
        Assert.True(await CountAsync(db, "SELECT count(*) FROM orders.prescription_version WHERE tenant_id = @t AND cardinality(acknowledged_note_lines) > 0", ("t", t)) > 0, "補足の量を確かめた行がない");
        Assert.True(await CountAsync(db, "SELECT count(*) FROM orders.prescription_line WHERE tenant_id = @t AND dose_amount = 0.5", ("t", t)) > 0, "小数の量の行がない");
        Assert.True(await CountAsync(db, "SELECT count(*) FROM orders.prescription_line l WHERE l.tenant_id = @t AND l.drug_release_id = @r2 AND l.drug_code = @c AND l.content_id IN (SELECT content_id FROM orders.prescription_draft WHERE prescription_id = @h)",
            ("t", t), ("r2", x.R2.DrugRelease), ("c", x.RenamedDrug), ("h", Guid.Parse(x.RxH))) == 1, "古い版を指したまま写した行がない");

        var original = await SnapshotAsync(db, t);
        var originalVersions = await LineReleasesAsync(db, t);
        var originalMasters = await MasterSnapshotAsync(db, t);

        var (target, folder) = await RoundTripAsync(x.S.Tenant);

        // (1) 行の比較（処方の6つの表。書き出さない列のうち、入れ直す列も元と同じ）と、版の ID を (種類, 出典, 版) に置き換えた行の版、マスタの行
        AssertSnapshotsEqual(original, await SnapshotAsync(target.Database, t), "取り込み先");
        Assert.Equal(originalVersions, await LineReleasesAsync(target.Database, t));
        var targetMasters = await MasterSnapshotAsync(target.Database, t);
        Assert.Equal(originalMasters.Keys, targetMasters.Keys);
        foreach (var (table, rows) in originalMasters)
            Assert.True(rows.SequenceEqual(targetMasters[table]), $"マスタの表 {table} が元と違う（元 {rows.Count} 行、取り込み先 {targetMasters[table].Count} 行）");

        // (2) 目録の網羅：処方の6つの表の全部の列が、書き出す項目か書き出さない列に割り当てられ、ファイルの項目は 15.4 の表のとおり
        foreach (var (table, _, file, notExported) in Tables)
        {
            var parts = table.Split('.');
            var columns = await TextsAsync(db, "SELECT column_name FROM information_schema.columns WHERE table_schema = @s AND table_name = @n", ("s", parts[0]), ("n", parts[1]));
            var exported = Keys[file].Select(Snake).ToHashSet();
            var unassigned = columns.Where(c => c != "tenant_id" && !notExported.Contains(c) && !exported.Contains(c)).ToList();
            Assert.True(unassigned.Count == 0, $"{table} の列 {string.Join(",", unassigned)} が書き出しにも「書き出さない列」にも割り当てられていない");
            foreach (var row in RowsOf(folder, file))
                Assert.Equal(Keys[file].Order(StringComparer.Ordinal), row.Select(p => p.Key).Order(StringComparer.Ordinal));
        }

        // (3) 書き出し直しのバイト一致（処方とマスタの版の参照のファイル）
        var again = await ExportOkAsync(x.S.Tenant, target.Database);
        foreach (var file in Keys.Keys)
            Assert.True(File.ReadAllBytes(Path.Combine(folder, file)).SequenceEqual(File.ReadAllBytes(Path.Combine(again, file))), $"{file} を書き出し直すと、バイト列が元の書き出しと違う");
    }

    [Fact]
    [Trait("Req", "#447-1")]
    [Trait("Req", "REQ-403")]
    [Trait("Hazard", "HZ-115")]
    public async Task Orders_RoundTrip_TheAuthorCanContinueADraftAndTheListsLookTheSameInTheTarget()
    {
        // 15.1 の「取り込み先でも同じ作成者の下書きとして続きを書ける」、15.9 の「実装の後に動かして確かめること」の自動の部分（一覧・写す元の候補が元と同じ）
        var x = await SeedRxScenarioAsync();
        var adminUser = x.S.AdminStaff1.User;
        var before = new Dictionary<string, string>();
        foreach (var e in new[] { x.EH, x.EK, x.EJ })
        {
            before[$"/api/encounters/{e}/prescriptions"] = Normalize(await BodyOkAsync(x.S.Admin1, $"/api/encounters/{e}/prescriptions"));
            before[$"/api/encounters/{e}/prescription-sources"] = Normalize(await BodyOkAsync(x.S.Admin1, $"/api/encounters/{e}/prescription-sources"));
        }

        var (target, _) = await RoundTripAsync(x.S.Tenant);
        var (admin, _) = await ReissueAndLoginAsync(target, x.S.Tenant, adminUser.UserId, adminUser.DisplayName);

        foreach (var (path, body) in before)
            Assert.Equal(body, Normalize(await BodyOkAsync(admin, path)));

        // 管理者一（医師も持つ）が作った下書き RxK の続きを保存して確定できる
        var list = JsonNode.Parse(await BodyOkAsync(admin, $"/api/encounters/{x.EK}/prescriptions"))!;
        var revision = FindRevision(list, x.RxK);
        var p3 = x.P3;
        var r3 = await CatalogReleaseOfAsync(target.Database, x.S.Tenant.Id, CatalogDrugVersion3);
        revision = await SavePrescriptionAsync(admin, x.RxK, x.EK, p3, revision, "outside", CatalogLine(r3, 1, "ZX0005", CatalogUniform("2"), CatalogTid, "14"));
        await FinalizePrescriptionAsync(admin, x.RxK, x.EK, p3, revision);

        static string Normalize(string body) => WithoutServerNow(WithoutTrace(body));
    }

    /// <summary>一覧の本文から、その処方の下書きの revision を探す（項目名は prescriptions.md 7.3。見つからなければ落とす）。</summary>
    private static int FindRevision(JsonNode node, string prescriptionId)
    {
        if (node is JsonObject o)
        {
            if ((string?)(o["prescriptionId"] as JsonValue) == prescriptionId && o["revision"] is JsonValue rev) return rev.GetValue<int>();
            foreach (var (_, child) in o)
                if (child is not null && FindRevisionOrNull(child, prescriptionId) is { } found) return found;
        }

        if (node is JsonArray a)
            foreach (var child in a)
                if (child is not null && FindRevisionOrNull(child, prescriptionId) is { } found) return found;
        throw new Xunit.Sdk.XunitException("一覧に下書きの revision がない");
    }

    private static int? FindRevisionOrNull(JsonNode node, string prescriptionId)
    {
        try { return FindRevision(node, prescriptionId); } catch (Xunit.Sdk.XunitException) { return null; }
    }

    /// <summary>行の版の ID を (種類, 出典, 版) に置き換えた一覧（15.9 の1）。</summary>
    private static Task<List<string>> LineReleasesAsync(TestDatabase db, Guid tenantId) => TextsAsync(db, """
        SELECT l.content_id || '|' || l.line_no || '|' || dr.kind || '/' || dr.source || '/' || dr.version || '|' || coalesce(ur.kind || '/' || ur.source || '/' || ur.version, '-')
        FROM orders.prescription_line l
        JOIN orders.master_release dr ON dr.tenant_id = l.tenant_id AND dr.id = l.drug_release_id
        LEFT JOIN orders.master_release ur ON ur.tenant_id = l.tenant_id AND ur.id = l.usage_release_id
        WHERE l.tenant_id = @t ORDER BY 1
        """, ("t", tenantId));

    /// <summary>マスタの表の、版の ID を (種類, 出典, 版) に置き換えた全行（master_release は id・loaded_at を除く。15.9 の1）。</summary>
    private static async Task<SortedDictionary<string, List<string>>> MasterSnapshotAsync(TestDatabase db, Guid tenantId)
    {
        const string Release = "(SELECT r.kind || '/' || r.source || '/' || r.version FROM orders.master_release r WHERE r.tenant_id = t.tenant_id AND r.id = t.release_id)";
        var result = new SortedDictionary<string, List<string>>(StringComparer.Ordinal)
        {
            ["orders.master_release"] = await TextsAsync(db, "SELECT (to_jsonb(t) - 'tenant_id' - 'id' - 'loaded_at')::text FROM orders.master_release t WHERE t.tenant_id = @t ORDER BY 1", ("t", tenantId)),
        };
        foreach (var table in new[] { "orders.master_current", "orders.drug", "orders.drug_unit", "orders.drug_total_unit", "orders.usage" })
            result[table] = await TextsAsync(db, $"SELECT ((to_jsonb(t) - 'tenant_id' - 'release_id') || jsonb_build_object('release', {Release}))::text FROM {table} t WHERE t.tenant_id = @t ORDER BY 1", ("t", tenantId));
        return result;
    }

    private static string Snake(string camel) => Regex.Replace(camel, "([A-Z])", m => "_" + m.Value.ToLowerInvariant());

    // ======================= 2. マスタ（受入条件2） =======================

    [Fact]
    [Trait("Req", "#447-2")]
    public async Task Orders_Export_WritesNoMasterRowsAndNamesEachLineMasterBySourceAndVersion()
    {
        var x = await SeedRxScenarioAsync();
        var t = x.S.Tenant.Id;
        var folder = await ExportOkAsync(x.S.Tenant);

        // マスタの行（薬・単位・用法・病名）のファイルがない。orders/ にあるのは 15.4 の7つだけ
        Assert.Equal(Keys.Keys.Order(StringComparer.Ordinal), FilesOf(folder).Where(f => f.StartsWith("orders/", StringComparison.Ordinal)));
        var raw = string.Concat(Keys.Keys.Select(f => File.ReadAllText(Path.Combine(folder, f))));
        foreach (var name in await TextsAsync(Root.Database, "SELECT DISTINCT name_kana FROM orders.drug WHERE tenant_id = @t UNION SELECT DISTINCT name FROM orders.usage WHERE tenant_id = @t", ("t", t)))
            Assert.DoesNotContain(name, raw, StringComparison.Ordinal); // 薬の読み・用法の名前（マスタの行にしかない値）が出ない
        foreach (var id in await TextsAsync(Root.Database, "SELECT id::text FROM orders.master_release WHERE tenant_id = @t", ("t", t)))
            Assert.DoesNotContain(id, raw, StringComparison.Ordinal); // 版の ID は書かない（作り直す。15.2）

        // 行の版は出典と版の文字。元の行の版と同じ
        var expected = await TextsAsync(Root.Database, """
            SELECT l.content_id || '|' || l.line_no || '|' || dr.source || '|' || dr.version || '|' || coalesce(ur.source, '-') || '|' || coalesce(ur.version, '-')
            FROM orders.prescription_line l JOIN orders.master_release dr ON dr.id = l.drug_release_id LEFT JOIN orders.master_release ur ON ur.id = l.usage_release_id
            WHERE l.tenant_id = @t ORDER BY 1
            """, ("t", t));
        var written = RowsOf(folder, LineFile)
            .Select(r => $"{(string)r["contentId"]!}|{(long)r["lineNo"]!}|{(string)r["drugMasterSource"]!}|{(string)r["drugMasterVersion"]!}|{(string?)r["usageMasterSource"] ?? "-"}|{(string?)r["usageMasterVersion"] ?? "-"}")
            .Order(StringComparer.Ordinal).ToList();
        Assert.Equal(expected, written);
        foreach (var row in RowsOf(folder, LineFile))
            Assert.True((row["usageCode"] is null) == (row["usageMasterSource"] is null) && (row["usageCode"] is null) == (row["usageMasterVersion"] is null), "用法の版が「全部 null か全部ある」になっていない");

        // master_reference に、元の全部の版がある（種類・出典・版・公開日・要約値・今の版か）
        var references = await TextsAsync(Root.Database, """
            SELECT r.kind || '|' || r.source || '|' || r.version || '|' || to_char(r.published_on, 'YYYY-MM-DD') || '|' || r.content_sha256 || '|' ||
                   (EXISTS (SELECT 1 FROM orders.master_current c WHERE c.tenant_id = r.tenant_id AND c.release_id = r.id))::text
            FROM orders.master_release r WHERE r.tenant_id = @t ORDER BY 1
            """, ("t", t));
        Assert.Equal(references, RowsOf(folder, MasterReferenceFile)
            .Select(r => $"{(string)r["kind"]!}|{(string)r["source"]!}|{(string)r["version"]!}|{(string)r["publishedOn"]!}|{(string)r["contentSha256"]!}|{((bool)r["current"]!).ToString().ToLowerInvariant()}")
            .Order(StringComparer.Ordinal).ToList());

        // 量は小数点以下4桁の10進の文字列（15.4）
        foreach (var (file, field) in new[] { (LineFile, "doseAmount"), (TimingFile, "amount") })
        {
            foreach (var row in RowsOf(folder, file).Where(r => r[field] is not null))
                Assert.Matches(@"^\d+\.\d{4}$", row[field]!.GetValueKind() == System.Text.Json.JsonValueKind.String ? (string)row[field]! : "（数）");
        }

        Assert.Contains(RowsOf(folder, LineFile), r => (string?)r["doseAmount"] == "0.5000");
        AssertSortedBy(folder);
    }

    private static void AssertSortedBy(string folder)
    {
        foreach (var (file, keys) in SortKeys)
        {
            string Key(JsonObject r) => string.Join("|", keys.Select(k => r[k] is JsonValue v && v.TryGetValue<long>(out var n) ? n.ToString("D12", CultureInfo.InvariantCulture) : (string?)r[k]));
            var actual = RowsOf(folder, file).Select(Key).ToList();
            Assert.True(actual.Order(StringComparer.Ordinal).SequenceEqual(actual), $"{file} の行が {string.Join(",", keys)} の順に並んでいない");
        }
    }

    [Fact]
    [Trait("Req", "#447-2")]
    [Trait("Hazard", "HZ-310")]
    public async Task Orders_Import_StopsBeforeWritingWhenTheTargetHasNoMasterOfTheSameSourceAndVersion()
    {
        var x = await SeedRxScenarioAsync();
        var tampered = Clone(await ExportOkAsync(x.S.Tenant));
        const string Missing = "9999.12.9";
        Rewrite(tampered, MasterReferenceFile, rows => { foreach (var r in rows.Where(r => (string?)r["version"] == CatalogDrugVersion2)) r["version"] = Missing; return rows; });
        Rewrite(tampered, LineFile, rows =>
        {
            foreach (var r in rows)
            {
                if ((string?)r["drugMasterVersion"] == CatalogDrugVersion2) r["drugMasterVersion"] = Missing;
                if ((string?)r["usageMasterVersion"] == CatalogDrugVersion2) r["usageMasterVersion"] = Missing;
            }

            return rows;
        });
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.NotEqual(0, exit);
        Assert.Contains("規則 orders.master_release_unavailable ", output, StringComparison.Ordinal);
        Assert.Contains(MasterReferenceFile, output, StringComparison.Ordinal);
        Assert.DoesNotContain(Missing, output, StringComparison.Ordinal); // 種類・出典・版の文字は出さない（15.5 の (M)）
        Assert.DoesNotContain(CatalogSource, output, StringComparison.Ordinal);
        await AssertNothingWrittenAsync(target, x.S.Tenant, tenantCreated: false);
    }

    [Theory]
    [Trait("Req", "#447-2")]
    [Trait("Hazard", "HZ-309")]
    [InlineData("contentSha256")]
    [InlineData("publishedOn")]
    public async Task Orders_Import_StopsBeforeWritingWhenTheMasterContentHashDiffers(string field)
    {
        // 15.9 の2（要約値）と 4(o18) の公開日：同じ出典・版で中身の違うマスタに、確定した処方を結び付けない
        var x = await SeedRxScenarioAsync();
        var tampered = Clone(await ExportOkAsync(x.S.Tenant));
        var line = 0;
        Rewrite(tampered, MasterReferenceFile, rows =>
        {
            var i = rows.FindIndex(r => (string?)r["kind"] == "drug" && (string?)r["version"] == CatalogDrugVersion2);
            Assert.True(i >= 0);
            line = i + 1;
            rows[i][field] = field == "contentSha256" ? new string('0', 64) : "2020-01-01";
            return rows;
        });
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.NotEqual(0, exit);
        Assert.Contains("規則 orders.master_content_mismatch ", output, StringComparison.Ordinal);
        Assert.Contains($"{MasterReferenceFile} の {line} 行目", output, StringComparison.Ordinal);
        Assert.DoesNotContain(CatalogDrugVersion2, output, StringComparison.Ordinal);
        await AssertNothingWrittenAsync(target, x.S.Tenant, tenantCreated: false);
    }

    [Fact]
    [Trait("Req", "#447-2")]
    [Trait("Hazard", "HZ-116")]
    public async Task Orders_Import_KeepsTheCurrentMasterReleaseOfTheSource()
    {
        var x = await SeedRxScenarioAsync();
        var t = x.S.Tenant.Id;
        var adminUser = x.S.AdminStaff1.User;

        // (i) 今の版が 2026.12.3 の元：取り込み先も 2026.12.3。写した行の印（release-outdated）と確定の 409 が元と同じ
        var (target, _) = await RoundTripAsync(x.S.Tenant);
        Assert.Equal([$"drug|{CatalogDrugVersion3}", $"usage|{CatalogDrugVersion3}"], await CurrentVersionsAsync(target.Database, t));
        var (admin, _) = await ReissueAndLoginAsync(target, x.S.Tenant, adminUser.UserId, adminUser.DisplayName);
        Assert.Contains("\"release-outdated\"", await BodyOkAsync(admin, $"/api/encounters/{x.EH}/prescriptions"), StringComparison.Ordinal);
        var revision = FindRevision(JsonNode.Parse(await BodyOkAsync(admin, $"/api/encounters/{x.EH}/prescriptions"))!, x.RxH);
        using (var refused = await FinalizePrescriptionRawAsync(admin, x.RxH, x.EH, x.P2, revision))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Contains("master-entry-unavailable", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        // (ii) 同じ元で今の版を 2026.12.2 に戻して書き出す：取り込み先も 2026.12.2（目録に新しい 2026.12.3 があっても、読み込んだ順でも切り替わらない）
        await SetCurrentReleaseAsync(Root.Database, t, x.R2);
        var (target2, _) = await RoundTripAsync(x.S.Tenant);
        Assert.Equal([$"drug|{CatalogDrugVersion2}", $"usage|{CatalogDrugVersion2}"], await CurrentVersionsAsync(target2.Database, t));
    }

    private static Task<List<string>> CurrentVersionsAsync(TestDatabase db, Guid tenantId) => TextsAsync(db, """
        SELECT c.kind || '|' || r.version FROM orders.master_current c JOIN orders.master_release r ON r.tenant_id = c.tenant_id AND r.id = c.release_id
        WHERE c.tenant_id = @t AND c.kind IN ('drug', 'usage') ORDER BY 1
        """, ("t", tenantId));

    [Fact]
    [Trait("Req", "#447-2")]
    public async Task Orders_Import_TheSameExportTwiceIsRefusedWithoutLoadingTheMastersAgain()
    {
        // 二重に送った：同じ書き出しをもう一度取り込むと、医療機関があるので手順3で止まり（6.2節の3）、マスタの版を読み込み直さない（4b に進まない）
        var x = await SeedRxScenarioAsync();
        var (target, folder) = await RoundTripAsync(x.S.Tenant);
        var before = await MasterSnapshotAsync(target.Database, x.S.Tenant.Id);
        var releases = await TextsAsync(target.Database, "SELECT id::text || loaded_at::text FROM orders.master_release WHERE tenant_id = @t ORDER BY 1", ("t", x.S.Tenant.Id));
        var orders = await SnapshotAsync(target.Database, x.S.Tenant.Id);

        var (exit, output) = await ImportAsync(target, folder);

        Assert.True(exit != 0, output);
        Assert.Contains("規則 tenant.already_exists ", output, StringComparison.Ordinal);
        var after = await MasterSnapshotAsync(target.Database, x.S.Tenant.Id);
        foreach (var (table, rows) in before) Assert.True(rows.SequenceEqual(after[table]), $"二度目の取り込みで {table} が変わった");
        Assert.Equal(releases, await TextsAsync(target.Database, "SELECT id::text || loaded_at::text FROM orders.master_release WHERE tenant_id = @t ORDER BY 1", ("t", x.S.Tenant.Id)));
        AssertSnapshotsEqual(orders, await SnapshotAsync(target.Database, x.S.Tenant.Id), "二度目の取り込みの後");
    }

    // ======================= 3. 写した元（受入条件3。HZ-113） =======================

    [Theory]
    [Trait("Req", "#447-3")]
    [Trait("Hazard", "HZ-113")]
    [Trait("Hazard", "HZ-308")]
    [InlineData("another_patients_version", "orders.copy_source_patient_mismatch")]
    [InlineData("version_not_in_export", "reference.missing")]
    [InlineData("cycle", "orders.copy_cycle")]
    public async Task Orders_Import_RejectsAPrescriptionCopiedFromAnotherPatientsVersion(string tamper, string rule)
    {
        var x = await SeedRxScenarioAsync();
        var tampered = Clone(await ExportOkAsync(x.S.Tenant));
        int line;
        switch (tamper)
        {
            case "another_patients_version":
                // RxB（p1）の写した元を、同じ医療機関の p2 の確定した版 VG（RxB を作る前に確定した版）にした。DB の複合の外部キーと同じ守りを、行の番号つきで先に確かめる
                line = Edit(tampered, PrescriptionFile, r => (string?)r["id"] == x.RxB, r => r["copiedFromVersionId"] = x.VG);
                break;
            case "version_not_in_export":
                line = Edit(tampered, PrescriptionFile, r => (string?)r["id"] == x.RxB, r => r["copiedFromVersionId"] = "d0000000-0000-4000-8000-0000000004a7");
                break;
            case "cycle":
                {
                    // RxJ の写した元を、自分の版にした（長さ1の輪）。処方・中身の作成の時刻を版の確定の時刻にそろえ、時刻の前後の規則は通る形にする（Q7）
                    var finalizedAt = (string)RowsOf(tampered, VersionFile).Single(r => (string?)r["id"] == x.VJ)["finalizedAt"]!;
                    line = Edit(tampered, PrescriptionFile, r => (string?)r["id"] == x.RxJ, r =>
                    {
                        r["copiedFromVersionId"] = x.VJ;
                        r["createdAt"] = finalizedAt;
                    });
                    Edit(tampered, ContentFile, r => (string?)r["prescriptionId"] == x.RxJ, r => r["createdAt"] = finalizedAt);
                    break;
                }

            default:
                throw new InvalidOperationException(tamper);
        }

        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, tampered);

        Assert.True(exit != 0, $"拒まれなかった：{output}");
        Assert.Contains($"規則 {rule} ", output, StringComparison.Ordinal);
        Assert.Contains($"{PrescriptionFile} の {line} 行目", output, StringComparison.Ordinal);
        Assert.Contains("項目 copiedFromVersionId ", output, StringComparison.Ordinal);
        await AssertNothingWrittenAsync(target, x.S.Tenant, tenantCreated: null);
    }

    // ======================= 4. 細工した書き出しを拒む（8節の5に足す） =======================

    /// <summary>
    /// 15.5 の (M)(A)(H)(B) の規則ごとに、それで拒まれる細工を1つ以上置き、規則の符号（とファイル・行の番号）まで照らす（15.9 の4）。
    /// 細工は、目当ての規則のほかに当たらない形にする（作成者・確定者を変える細工は、その処方の全部の書き手の列をそろえて変える、など）。
    /// 件数とハッシュ値は書き直して目録の確かめを通す。どれも、何も書かずに拒み、医療機関は無効のまま。(p1)(p2) は C の入った取り込み先で、C の行が変わらないことも見る。
    /// (o11)(p3) は会計連携の台帳が要るので Issue447BillingLinkPrescriptionExportTests に置いた。(o18) の公開日と (M) の要約値は上の試験。
    /// </summary>
    [Theory]
    [Trait("Req", "#447-3")]
    [Trait("Hazard", "HZ-308")]
    [Trait("Hazard", "HZ-309")]
    [InlineData("o1", "reference.patient_mismatch")]
    [InlineData("o2", "reference.missing")]
    [InlineData("o3", "orders.drug_name_mismatch")]
    [InlineData("o4_unknown", "orders.acknowledged_line_unknown")]
    [InlineData("o4_duplicate", "value.duplicate")]
    [InlineData("o5", "orders.content_complete_mismatch")]
    [InlineData("o6", "orders.open_draft_on_finished_encounter")]
    [InlineData("o7", "orders.prescription_on_cancelled_encounter")]
    [InlineData("o8", "role.not_held_at_time")]
    [InlineData("o9", "orders.version_differs_from_draft")]
    [InlineData("o10", "value.invalid")]
    [InlineData("o12_version", "orders.writer_not_author")]
    [InlineData("o12_discard", "orders.writer_not_author")]
    [InlineData("o13", "orders.version_without_draft")]
    [InlineData("o14", "orders.copy_source_finalized_after_copy")]
    [InlineData("o15", "orders.timing_not_in_usage")]
    [InlineData("o16", "orders.finalized_line_unavailable")]
    [InlineData("o17", "orders.content_complete_mismatch")]
    [InlineData("o18_two_current", "value.duplicate")]
    [InlineData("o18_no_current", "orders.master_current_missing")]
    [InlineData("o18_line_release_not_referenced", "reference.missing")]
    [InlineData("o19", "reference.missing")]
    [InlineData("o20_version", "orders.time_out_of_order")]
    [InlineData("o20_discard", "orders.time_out_of_order")]
    [InlineData("o21", "orders.demographics_after_finalized")]
    [InlineData("p1", "reference.missing")]
    [InlineData("p2", "reference.missing")]
    public async Task Orders_Import_RejectsEachTamperForTheIntendedRule(string tamper, string rule)
    {
        var x = await SeedRxScenarioAsync();
        var folder = await ExportOkAsync(x.S.Tenant);
        var target = await NewTargetAsync();
        var tampered = Clone(folder);
        Scenario? c = null;
        if (tamper is "p1" or "p2")
        {
            c = await SeedScenarioAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);
            await ImportOkAsync(target, await ExportOkAsync(c.Tenant));
        }

        var cBefore = c is null ? null : await SnapshotAsync(target.Database, c.Tenant.Id);
        var cMastersBefore = c is null ? null : await TextsAsync(target.Database, "SELECT to_jsonb(t)::text FROM orders.master_release t WHERE tenant_id = @t ORDER BY 1", ("t", c.Tenant.Id));
        var (files, line, field) = TamperFor(tamper, x, tampered, c);

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.True(exit != 0, $"{tamper}：拒まれなかった");
        Assert.True(output.Contains($"規則 {rule} ", StringComparison.Ordinal), $"{tamper}：規則 {rule} で拒まれなかった（出力：{output}）");
        Assert.True(files.Any(f => output.Contains(f, StringComparison.Ordinal)), $"{tamper}：拒んだファイルが {string.Join("・", files)} でない（出力：{output}）");
        if (line is { } l) Assert.True(output.Contains($"{files[0]} の {l} 行目", StringComparison.Ordinal), $"{tamper}：行の番号 {l} が出ない（出力：{output}）");
        if (field is not null) Assert.True(output.Contains($"項目 {field} ", StringComparison.Ordinal), $"{tamper}：項目 {field} が出ない（出力：{output}）");
        var beforeWriting = tamper.StartsWith("o18", StringComparison.Ordinal); // (M) は何かを書く前（ValidateAsync）。ほかは手順4b でマスタを読み込んだ後の手順5（15.7）
        await AssertNothingWrittenAsync(target, x.S.Tenant, tenantCreated: beforeWriting ? false : null);
        if (!beforeWriting)
        {
            // 4b の後の失敗は、マスタの版の行が残ることを出す（15.7 の「失敗の文言」）。患者のデータは0行
            Assert.True(output.Contains("読み込んだマスタの版は、無効の医療機関に残ります", StringComparison.Ordinal), $"{tamper}：4b の後の失敗の文言がない（出力：{output}）");
        }

        AssertNoValues(output, x);
        if (c is not null)
        {
            AssertSnapshotsEqual(cBefore!, await SnapshotAsync(target.Database, c.Tenant.Id), "拒んだ取り込みの後の C");
            Assert.Equal(cMastersBefore!, await TextsAsync(target.Database, "SELECT to_jsonb(t)::text FROM orders.master_release t WHERE tenant_id = @t ORDER BY 1", ("t", c.Tenant.Id)));
        }
    }

    /// <summary>細工を当て、(報告されうるファイル（先頭が行の番号を照らすファイル）, 行の番号, 項目) を返す。</summary>
    private (string[] Files, int? Line, string? Field) TamperFor(string tamper, RxScenario x, string f, Scenario? c)
    {
        string ContentOf(string versionId) => (string)RowsOf(f, VersionFile).Single(r => (string?)r["id"] == versionId)["contentId"]!;
        JsonObject Version(string versionId) => RowsOf(f, VersionFile).Single(r => (string?)r["id"] == versionId);
        JsonObject Prescription(string id) => RowsOf(f, PrescriptionFile).Single(r => (string?)r["id"] == id);
        string StaffWithRoles(params string[] roles) => (string)RowsOf(f, "access/staff.ndjson")
            .First(s => s["roles"]!.AsArray().Select(r => (string?)r).Order().SequenceEqual(roles.Order()))["id"]!;
        var writerFiles = new[] { PrescriptionFile, ContentFile, DraftFile, VersionFile };

        switch (tamper)
        {
            case "o1":
                {
                    // RxE（p2 の受付の下書き）と子の行の患者を、そろえて p3 にした（DB の外部キーは通る。受付の患者と違う）
                    var line = Edit(f, PrescriptionFile, r => (string?)r["id"] == x.RxE, r => r["patientId"] = x.P3);
                    Edit(f, ContentFile, r => (string?)r["prescriptionId"] == x.RxE, r => r["patientId"] = x.P3);
                    Edit(f, DraftFile, r => (string?)r["prescriptionId"] == x.RxE, r => r["patientId"] = x.P3);
                    return ([PrescriptionFile], line, null);
                }

            case "o2":
                return ([VersionFile], Edit(f, VersionFile, r => (string?)r["id"] == x.VJ, r => r["patientDemographicsVersion"] = 99), "patientDemographicsVersion");
            case "o3":
                {
                    var content = ContentOf(x.VJ);
                    return ([LineFile], Edit(f, LineFile, r => (string?)r["contentId"] == content && (long)r["lineNo"]! == 1, r => r["drugName"] = "架空の別名の薬錠"), "drugName");
                }

            case "o4_unknown":
                return ([VersionFile], Edit(f, VersionFile, r => (string?)r["id"] == x.VJ, r => r["acknowledgedNoteLines"] = new JsonArray(9)), "acknowledgedNoteLines");
            case "o4_duplicate":
                return ([VersionFile], Edit(f, VersionFile, r => (string?)r["id"] == x.VA, r => r["acknowledgedNoteLines"] = new JsonArray(3, 3)), "acknowledgedNoteLines");
            case "o5":
                {
                    // 行のない中身（RxE を作った直後の中身。下書き・版から指されていない）の complete を true にした
                    var withLines = RowsOf(f, LineFile).Select(r => (string)r["contentId"]!).ToHashSet();
                    return ([ContentFile], Edit(f, ContentFile, r => (string?)r["prescriptionId"] == x.RxE && !withLines.Contains((string)r["id"]!), r => r["complete"] = true), "complete");
                }

            case "o6":
                // 診察終了の受付の、破棄した下書き（RxF）の破棄の印を消した＝開いた下書き（Q6）
                return ([DraftFile], Edit(f, DraftFile, r => (string?)r["prescriptionId"] == x.RxF, r =>
                {
                    r["discardedAt"] = null;
                    r["discardedBy"] = null;
                }), null);
            case "o7":
                // RxE の受付を、同じ患者 p2 の取消の受付にした
                return ([PrescriptionFile], Edit(f, PrescriptionFile, r => (string?)r["id"] == x.RxE, r => r["encounterId"] = x.S.EncounterIds[4]), "encounterId");
            case "o8":
                {
                    // RxJ の全部の書き手（処方の作成者、中身の作成者、下書きの作成者、版の作成者・確定者）を、医師でない事務の職員にした
                    SetWriters(f, x.RxJ, StaffWithRoles("clerk"));
                    return (writerFiles, null, null);
                }

            case "o9":
                {
                    // RxD の版の中身を、下書きの中身でない同じ処方のそろった中身（1回目の保存）にした
                    var versionContent = ContentOf(x.VD);
                    var other = (string)RowsOf(f, ContentFile).Single(r => (string?)r["prescriptionId"] == x.RxD && (bool)r["complete"]! && (string?)r["id"] != versionContent)["id"]!;
                    return ([VersionFile], Edit(f, VersionFile, r => (string?)r["id"] == x.VD, r => r["contentId"] = other), null);
                }

            case "o10":
                {
                    var content = ContentOf(x.VJ);
                    return ([LineFile], Edit(f, LineFile, r => (string?)r["contentId"] == content && (long)r["lineNo"]! == 1, r => r["doseAmount"] = 1.5m), "doseAmount");
                }

            case "o12_version":
                {
                    // RxA（医師一の処方）を、同じ医療機関の別の医師（管理者一。その時点で医師）が確定した形。時点の職種の確かめは通る
                    var other = x.S.AdminStaff1.StaffId.ToString();
                    return ([VersionFile], Edit(f, VersionFile, r => (string?)r["id"] == x.VA, r =>
                    {
                        r["author"] = other;
                        r["finalizedBy"] = other;
                    }), null);
                }

            case "o12_discard":
                return ([DraftFile], Edit(f, DraftFile, r => (string?)r["prescriptionId"] == x.RxF, r => r["discardedBy"] = x.S.AdminStaff1.StaffId.ToString()), "discardedBy");
            case "o13":
                Rewrite(f, DraftFile, rows => { Assert.Single(rows, r => (string?)r["prescriptionId"] == x.RxD); return [.. rows.Where(r => (string?)r["prescriptionId"] != x.RxD)]; });
                return ([VersionFile, DraftFile], null, null);
            case "o14":
                {
                    // RxA の版の確定の時刻を、それを写した RxB の作成より後にした
                    var copiedAt = Parse((string)Prescription(x.RxB)["createdAt"]!);
                    Edit(f, VersionFile, r => (string?)r["id"] == x.VA, r => r["finalizedAt"] = Format(copiedAt.AddTicks(10)));
                    var line = RowsOf(f, PrescriptionFile).FindIndex(r => (string?)r["id"] == x.RxB) + 1;
                    return ([PrescriptionFile, VersionFile], line, null);
                }

            case "o15":
                {
                    // RxA の版の中身の、時点ごとの量の行（毎食後＝朝・昼・夕）に、寝る前の量を足した
                    var content = ContentOf(x.VA);
                    Rewrite(f, TimingFile, rows =>
                    {
                        Assert.Contains(rows, r => (string?)r["contentId"] == content && (long)r["lineNo"]! == 2);
                        rows.Add(new JsonObject { ["contentId"] = content, ["lineNo"] = 2L, ["timing"] = "bedtime", ["amount"] = "2.0000" });
                        return [.. rows.OrderBy(r => (string)r["contentId"]!, StringComparer.Ordinal).ThenBy(r => (long)r["lineNo"]!).ThenBy(r => (string)r["timing"]!, StringComparer.Ordinal)];
                    });
                    var line = RowsOf(f, TimingFile).FindIndex(r => (string?)r["contentId"] == content && (string?)r["timing"] == "bedtime") + 1;
                    return ([TimingFile], line, "timing");
                }

            case "o16":
                {
                    // RxJ の確定した版の行の薬を、2026.12.3 で使えない薬にした（行の版も 2026.12.3、名前・単位もその版の行にして、ほかの規則を通す形）
                    var content = ContentOf(x.VJ);
                    var (name, unit, decimals) = UnavailableDrugFacts(x);
                    return ([LineFile], Edit(f, LineFile, r => (string?)r["contentId"] == content && (long)r["lineNo"]! == 1, r =>
                    {
                        r["drugMasterVersion"] = CatalogDrugVersion3;
                        r["drugCode"] = x.UnavailableDrug;
                        r["drugName"] = name;
                        r["doseMode"] = "uniform";
                        r["doseAmount"] = "1.0000";
                        r["doseUnit"] = unit;
                        r["doseSubstance"] = "product";
                        r["doseUnitDecimals"] = decimals;
                        r["dosePer"] = "once";
                    }), null);
                }

            case "o17":
                {
                    // 行がそろった中身のうち、版から指されていない中身（下書き）の complete を false にした
                    var versionContents = RowsOf(f, VersionFile).Select(r => (string)r["contentId"]!).ToHashSet();
                    var withLines = RowsOf(f, LineFile).Select(r => (string)r["contentId"]!).ToHashSet();
                    return ([ContentFile], Edit(f, ContentFile, r => (bool)r["complete"]! && withLines.Contains((string)r["id"]!) && !versionContents.Contains((string)r["id"]!),
                        r => r["complete"] = false, first: true), "complete");
                }

            case "o18_two_current":
                Edit(f, MasterReferenceFile, r => (string?)r["kind"] == "drug", r => r["current"] = true);
                return ([MasterReferenceFile], null, "current");
            case "o18_no_current":
                Edit(f, MasterReferenceFile, r => (string?)r["kind"] == "drug", r => r["current"] = false);
                return ([MasterReferenceFile], null, "current");
            case "o18_line_release_not_referenced":
                {
                    var content = ContentOf(x.VJ);
                    return ([LineFile], Edit(f, LineFile, r => (string?)r["contentId"] == content && (long)r["lineNo"]! == 1, r => r["drugMasterVersion"] = "2026.12.1"), null);
                }

            case "o19":
                SetWriters(f, x.RxJ, "d0000000-0000-4000-8000-0000000004a8");
                return (writerFiles, null, null);
            case "o20_version":
                {
                    var createdAt = Parse((string)Prescription(x.RxJ)["createdAt"]!);
                    return ([VersionFile], Edit(f, VersionFile, r => (string?)r["id"] == x.VJ, r => r["finalizedAt"] = Format(createdAt.AddTicks(-10))), null);
                }

            case "o20_discard":
                return ([DraftFile], Edit(f, DraftFile, r => (string?)r["prescriptionId"] == x.RxF, r => r["discardedAt"] = Format(Parse((string)r["lastDraftedAt"]!).AddTicks(-10))), null);
            case "o21":
                // RxA の版の基本情報の版を、同じ患者の、確定より後に記録した版にした
                Assert.True(x.LaterDemographicsVersion > (long)Version(x.VA)["patientDemographicsVersion"]!);
                return ([VersionFile], Edit(f, VersionFile, r => (string?)r["id"] == x.VA, r => r["patientDemographicsVersion"] = x.LaterDemographicsVersion), "patientDemographicsVersion");
            case "p1":
                {
                    // RxJ（と子の行）の (受付, 患者) を、取り込み先にある別の医療機関 C の受付・患者にした
                    var (ce, cp) = (c!.EncounterIds[0], c.PatientIds[0]);
                    var line = Edit(f, PrescriptionFile, r => (string?)r["id"] == x.RxJ, r =>
                    {
                        r["encounterId"] = ce;
                        r["patientId"] = cp;
                    });
                    foreach (var file in new[] { ContentFile, DraftFile, VersionFile })
                        Edit(f, file, r => (string?)r["prescriptionId"] == x.RxJ, r => r["patientId"] = cp);
                    return ([PrescriptionFile], line, null);
                }

            case "p2":
                SetWriters(f, x.RxJ, c!.Setup.PhysicianStaff.StaffId.ToString());
                return (writerFiles, null, null);
            default:
                throw new InvalidOperationException(tamper);
        }
    }

    /// <summary>処方の全部の書き手の列（処方の author、中身の createdBy、下書きの author、版の author・finalizedBy）を同じ職員にする（ほかの規則に当てないため）。</summary>
    private static void SetWriters(string folder, string prescriptionId, string staffId)
    {
        Edit(folder, PrescriptionFile, r => (string?)r["id"] == prescriptionId, r => r["author"] = staffId);
        Edit(folder, ContentFile, r => (string?)r["prescriptionId"] == prescriptionId, r => r["createdBy"] = staffId);
        Edit(folder, DraftFile, r => (string?)r["prescriptionId"] == prescriptionId, r => r["author"] = staffId);
        Edit(folder, VersionFile, r => (string?)r["prescriptionId"] == prescriptionId, r =>
        {
            r["author"] = staffId;
            r["finalizedBy"] = staffId;
        });
    }

    /// <summary>2026.12.3 で使えない薬の、その版の名前と製剤量の単位・桁（元の DB から読む）。</summary>
    private (string Name, string Unit, int Decimals) UnavailableDrugFacts(RxScenario x)
    {
        var row = TextsAsync(Root.Database, """
            SELECT d.name || '|' || u.unit_code || '|' || u.decimals FROM orders.drug d
            JOIN orders.drug_unit u ON u.tenant_id = d.tenant_id AND u.release_id = d.release_id AND u.drug_code = d.code AND u.substance = 'product'
            WHERE d.tenant_id = @t AND d.release_id = @r AND d.code = @c ORDER BY u.unit_code LIMIT 1
            """, ("t", x.S.Tenant.Id), ("r", x.R3.DrugRelease), ("c", x.UnavailableDrug)).GetAwaiter().GetResult().Single().Split('|');
        return (row[0], row[1], int.Parse(row[2], CultureInfo.InvariantCulture));
    }

    /// <summary>当てはまる行を書き換え、最初の行の番号（1から）を返す。当てはまる行がなければ落とす（場面の作り方の誤り）。</summary>
    private static int Edit(string folder, string file, Func<JsonObject, bool> when, Action<JsonObject> edit, bool first = false)
    {
        var line = 0;
        Rewrite(folder, file, rows =>
        {
            var hits = rows.Select((r, i) => (r, i)).Where(p => when(p.r)).ToList();
            Assert.True(hits.Count > 0, $"{file} に細工の対象の行がない");
            foreach (var (r, _) in first ? hits.Take(1) : hits) edit(r);
            line = hits[0].i + 1;
            return rows;
        });
        return line;
    }

    private static DateTime Parse(string value) => DateTime.ParseExact(value, Timestamp, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);

    private static string Format(DateTime value) => value.ToString(Timestamp, CultureInfo.InvariantCulture);

    /// <summary>取り込み先に、その医療機関の処方・患者の行がなく、医療機関は有効でない（作られていないか、無効のまま）。tenantCreated が false なら、医療機関の行もない。</summary>
    private static async Task AssertNothingWrittenAsync(TargetSite target, TestTenant tenant, bool? tenantCreated)
    {
        foreach (var table in OrdersTables.Append("patients.patient").Append("records.clinical_record"))
            Assert.True(await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", tenant.Id)) == 0, $"{table} に行が入った");
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t AND status = 'active'", ("t", tenant.Id)));
        if (tenantCreated == false)
        {
            Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t", ("t", tenant.Id)));
            Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM orders.master_release WHERE tenant_id = @t", ("t", tenant.Id)));
        }
    }

    /// <summary>出力に値（患者の ID・氏名、薬・用法の名前、出典の文字）が出ない（15.5 の (M) の最後、8節）。</summary>
    private static void AssertNoValues(string output, RxScenario x)
    {
        foreach (var fragment in new[] { "太郎", "太朗", "カクウ", "架空県", "架空薬", "架空インスリン", "毎食後", CatalogSource, x.P1, x.P2, x.P3 })
            Assert.True(!output.Contains(fragment, StringComparison.Ordinal), $"出力に値が出た：{fragment}");
    }

    // ======================= 4. 口を直接呼ぶ（医療機関の分離。ADR-0002） =======================

    [Fact]
    [Trait("Req", "#447-3")]
    [Trait("Hazard", "HZ-308")]
    public async Task PortablePrescriptionCheck_ReturnsNothingForAnotherTenantsVersion()
    {
        // 医療機関 A と C に確定した処方を作り（7.3節の場面に処方がある）、A の医療機関の接続で、A の版と C の版を一緒に渡して口を呼ぶ
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var c = await SeedScenarioAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);
        async Task<(string Version, string Prescription, string Patient, string Encounter)> FinalizedOf(TestTenant tenant) =>
            (await TextsAsync(Root.Database, """
                SELECT v.id || '|' || p.id || '|' || p.patient_id || '|' || p.encounter_id FROM orders.prescription_version v
                JOIN orders.prescription p ON p.tenant_id = v.tenant_id AND p.id = v.prescription_id WHERE v.tenant_id = @t ORDER BY v.id LIMIT 1
                """, ("t", tenant.Id))).Single().Split('|') is var parts ? (parts[0], parts[1], parts[2], parts[3]) : default;
        var va = await FinalizedOf(a.Tenant);
        var vc = await FinalizedOf(c.Tenant);

        var text = await CallPrescriptionCheckAsync(Root.Database, a.Tenant.Id, [Guid.Parse(va.Version), Guid.Parse(vc.Version)]);

        // A の版の事実は返る（空を返すだけの実装では通らない）
        Assert.Contains(va.Version, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(va.Patient, text, StringComparison.OrdinalIgnoreCase);
        // C の版については、処方・患者・受付のどれも返らない（見えない版と実在しない版を区別しない）
        foreach (var id in new[] { vc.Version, vc.Prescription, vc.Patient, vc.Encounter })
            Assert.DoesNotContain(id, text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Orders の取り込みの口を、運用者の手順と同じ形（アプリの接続・作業の単位・医療機関を A に設定）で組み立てて呼び、結果を文字列にする（Q2・Q3）。
    /// </summary>
    private static async Task<string> CallPrescriptionCheckAsync(TestDatabase db, Guid tenantId, Guid[] versionIds)
    {
        var orders = typeof(Zero.Modules.Orders.OrdersModule).Assembly;
        var check = orders.GetType("Zero.Modules.Orders.IPortablePrescriptionCheck")
            ?? throw new Xunit.Sdk.XunitException("Zero.Modules.Orders.IPortablePrescriptionCheck がない（#447 の実装で足す。tenant-export.md 15.3）");
        var register = orders.GetTypes().Where(t => t.IsAbstract && t.IsSealed && t.IsPublic)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .FirstOrDefault(m => m.Name.Contains("Portability", StringComparison.Ordinal) && m.GetParameters() is [{ ParameterType: var p }] && p == typeof(IServiceCollection))
            ?? throw new Xunit.Sdk.XunitException("Orders の取り込みの口を登録する拡張メソッド（Add…Portability）がない（Q2）");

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
                ?? throw new Xunit.Sdk.XunitException("IPortablePrescriptionCheck に、版の ID の集まりを受けるメソッドがない（Q3）");
            var collectionType = method.GetParameters()[0].ParameterType;
            var element = collectionType.IsGenericType ? collectionType.GetGenericArguments()[0] : typeof(Guid);
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element))!;
            foreach (var id in versionIds)
                list.Add(element == typeof(Guid) ? id : Activator.CreateInstance(element, id));
            var task = (Task)method.Invoke(instance, [list, Ct])!;
            await task;
            var result = task.GetType().GetProperty("Result")?.GetValue(task);
            return Describe(result, 0);
        }
        finally
        {
            await unitOfWork.RollbackAsync(Ct);
        }
    }

    /// <summary>結果を、辞書の鍵・値と一覧の要素と公開のプロパティをたどって文字列にする（深さ4まで）。</summary>
    private static string Describe(object? value, int depth)
    {
        if (value is null || depth > 4) return "";
        if (value is string or Guid or DateTime or DateTimeOffset or DateOnly || value.GetType().IsPrimitive) return Convert.ToString(value, CultureInfo.InvariantCulture) + ";";
        var sb = new StringBuilder();
        if (value is IDictionary dictionary)
        {
            foreach (DictionaryEntry entry in dictionary) sb.Append(Describe(entry.Key, depth + 1)).Append("=>").Append(Describe(entry.Value, depth + 1));
            return sb.ToString();
        }

        if (value is IEnumerable sequence)
        {
            foreach (var item in sequence) sb.Append(Describe(item, depth + 1));
            return sb.ToString();
        }

        sb.Append(value).Append(';');
        foreach (var property in value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0))
            sb.Append(Describe(property.GetValue(value), depth + 1));
        return sb.ToString();
    }

    // ======================= 5. 古い版（15.5 の最後） =======================

    [Fact]
    [Trait("Req", "#447-1")]
    [Trait("Hazard", "HZ-310")]
    public async Task Orders_Import_OldFormatReportsPrescriptionsNotInExport()
    {
        // (i) 版6の書き出し（会計連携の明細なし）を取り込むと成功し、出力に orders.not_in_export が出る。処方は0件、マスタも読み込まない。
        // (ii) 会計連携の明細を含む版6は Issue447BillingLinkPrescriptionExportTests が見る
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var old = Clone(await ExportOkAsync(s.Tenant));
        Issue345FormatVersionTests.MakeVersion6(old);
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, old);

        Assert.True(exit == 0, output);
        Assert.Contains("orders.not_in_export", output, StringComparison.Ordinal);
        Assert.DoesNotContain("billing_link.prescription_not_in_export", output, StringComparison.Ordinal);
        foreach (var table in OrdersTables.Concat(MasterTables))
            Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", s.Tenant.Id)));
        Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t AND status = 'active'", ("t", s.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "#447-1")]
    public async Task Orders_Import_RefusesAnOldFormatThatCarriesOrdersFiles()
    {
        // 15.6：古い版を名乗りながら orders/ のファイルを持つ書き出しは、知らない項目の種類として拒む（何も書かない）
        var x = await SeedRxScenarioAsync();
        var old = Clone(await ExportOkAsync(x.S.Tenant));
        RewriteManifest(old, m => m["formatVersion"] = 6);
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, old);

        Assert.True(exit != 0, output);
        await AssertNothingWrittenAsync(target, x.S.Tenant, tenantCreated: false);
    }

    // ======================= 6. 分離（8節の1〜4に足す） =======================

    [Fact]
    [Trait("Req", "#447-1")]
    [Trait("Hazard", "HZ-308")]
    public async Task Orders_Export_ContainsNoPrescriptionOrMasterReferenceOfOtherTenantAndImportDoesNotTouchOtherTenants()
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var b = await SeedScenarioAsync("kakuu-02", "架空第二クリニック", MarkerB, 20);
        await LoadCatalogMasterAsync(b.Tenant, CatalogDrugVersion3); // B だけが持つ版
        var folderA = await ExportOkAsync(a.Tenant);

        var raw = string.Concat(Keys.Keys.Select(f => File.ReadAllText(Path.Combine(folderA, f))));
        var otherIds = new List<string>();
        foreach (var table in new[] { "orders.prescription", "orders.prescription_content", "orders.prescription_version" })
            otherIds.AddRange(await TextsAsync(Root.Database, $"SELECT id::text FROM {table} WHERE tenant_id = @t", ("t", b.Tenant.Id)));
        Assert.NotEmpty(otherIds);
        foreach (var id in otherIds) Assert.DoesNotContain(id, raw, StringComparison.Ordinal);
        Assert.DoesNotContain(RowsOf(folderA, MasterReferenceFile), r => (string?)r["version"] == CatalogDrugVersion3);
        Assert.Equal(await CountAsync(Root.Database, "SELECT count(*) FROM orders.master_release WHERE tenant_id = @t", ("t", a.Tenant.Id)), RowsOf(folderA, MasterReferenceFile).Count);

        // C の入った取り込み先に A を取り込んでも、C のマスタの版・今の版・処方は変わらない。同じ出典・版のマスタが C にあっても、A へ別の行として読み込まれる
        var c = await SeedScenarioAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, await ExportOkAsync(c.Tenant));
        async Task<List<string>> CRowsAsync()
        {
            var rows = new List<string>();
            foreach (var table in MasterTables.Concat(OrdersTables))
                rows.AddRange(await TextsAsync(target.Database, $"SELECT '{table}' || to_jsonb(t)::text FROM {table} t WHERE tenant_id = @t ORDER BY 1", ("t", c.Tenant.Id)));
            return rows;
        }

        var before = await CRowsAsync();
        await ImportOkAsync(target, folderA);
        Assert.Equal(before, await CRowsAsync());
        var cReleases = await TextsAsync(target.Database, "SELECT id::text FROM orders.master_release WHERE tenant_id = @t", ("t", c.Tenant.Id));
        var aReleases = await TextsAsync(target.Database, "SELECT id::text FROM orders.master_release WHERE tenant_id = @t", ("t", a.Tenant.Id));
        Assert.NotEmpty(aReleases);
        Assert.Empty(aReleases.Intersect(cReleases));
        Assert.Equal(0, await CountAsync(target.Database, """
            SELECT count(*) FROM orders.prescription_line l JOIN orders.master_release r ON r.id = l.drug_release_id
            WHERE l.tenant_id = @a AND r.tenant_id <> l.tenant_id
            """, ("a", a.Tenant.Id)));
    }

    // ======================= 7. 埋め込みのマスタを変えない・消さない（15.3、ADR-0039 の決定2。HZ-310） =======================

    /// <summary>
    /// 埋め込みの全部のファイルの (種類, 出典, 版, 要約値)。新しいファイルを足したときは行を足すだけにし、既にある行は変えない（既にある行を変えるのは関門に当たる期待の変更）。
    /// #447 の実装で 2026.12.3 の行（医薬品・用法の2行）を足す（qa の時点ではファイルがなく、要約値を決められない）。要約値は LoadMasterAsync の正規化で計算した値。
    /// </summary>
    private static readonly string[] EmbeddedReleases =
    [
        "disease|ZERO架空マスタ|2026.12.1|d5ce17c2f246bd4e4d47c0df53755528de52f6bbd2bad70f9d126f0698b71ada",
        "disease|ZERO架空マスタ|2026.12.2|8f31e1a46db1a5b312e0098d51c40ef079b9ef8a9052e956f7e06ac63f86e97f", // #554 の実装で足した版（tenant-export.md 16.9 の2）
        "lab|ZERO架空マスタ|2026.12.1|7764e611fd144aa1d1717c92a47d67cb243c51813834683b314a7acf08f0a8c8", // #532 の実装で足した版（架空の検査マスタ）
        "lab|ZERO架空マスタ|2026.12.2|7bfcaadf621a18a56474c1b1a99d72b6666093f282144cc38ebc2f2a9bd0cfb0", // #543 の実装で足した版（請求用コードを持つ架空の検査マスタ。billing-medical-data.md 12.4）
        "drug|ZERO架空マスタ|2026.12.1|4023a27dc041e6bf46669939c93b022c0954d3000262843d0427a09cd8789430",
        "drug|ZERO架空マスタ|2026.12.2|64d38cae2cf7bf7be6c0721b864b550d24ff096e029789108487c1adb03cb036",
        "drug|ZERO架空マスタ|2026.12.3|d22f12aaaf058498b53eaccdc1ab567b15fcea9667e022fb04fdb5449eb967de", // #447 の実装で足した版（15.3）
        "drug|ZERO架空マスタ|2026.12.4|fc62fb104520b1b5a077c0c601e89d91722087ede38954f7461636e277062105", // #911 の実装で足した版（投与総量の単位。prescription-slips.md 3.4）
        "usage|ZERO架空マスタ|2026.12.1|2d5e2b2fa6fe09ca884b11f6e90173c8e367487c4e651dec535f027650d87bf4",
        "usage|ZERO架空マスタ|2026.12.2|ec4a813e9509102f5be466d068268e1a501f296ffa2a0440751b94e39f4ce57d",
        "usage|ZERO架空マスタ|2026.12.3|219a615e70456c73481a84d31e9542dd5400db6f7fcd29d1ec3d80c1cefa76c3", // #447 の実装で足した版（15.3）
        "usage|ZERO架空マスタ|2026.12.4|c502ba8281bc38be4fb91d0add49af60219e347028b75f70a42e52a07ded21e9", // #911 の実装で足した版
    ];

    [Fact]
    [Trait("Req", "#447-2")]
    [Trait("Hazard", "HZ-310")]
    public void OrderMasterCatalog_EmbeddedReleasesAreNeverChangedOrRemoved()
    {
        var catalog = typeof(Zero.Modules.Orders.OrdersModule).Assembly.GetType("Zero.Modules.Orders.OrderMasterCatalog")
            ?? throw new Xunit.Sdk.XunitException("Zero.Modules.Orders.OrderMasterCatalog がない（#447 の実装で足す。tenant-export.md 15.3）");
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        object? entries = null;
        foreach (var member in catalog.GetProperties(Flags).Cast<MemberInfo>().Concat(catalog.GetMethods(Flags).Where(m => m.GetParameters().Length == 0 && !m.IsSpecialName)))
        {
            var type = member is PropertyInfo p ? p.PropertyType : ((MethodInfo)member).ReturnType;
            if (type == typeof(string) || !typeof(IEnumerable).IsAssignableFrom(type)) continue;
            entries = member is PropertyInfo pi ? pi.GetValue(null) : ((MethodInfo)member).Invoke(null, null);
            break;
        }

        Assert.True(entries is IEnumerable, "OrderMasterCatalog に、版の一覧を返す static なメンバーがない（Q4）");
        string Of(object entry, Func<string, bool> name) =>
            Convert.ToString(entry.GetType().GetProperties().First(p => name(p.Name)).GetValue(entry), CultureInfo.InvariantCulture) ?? "";
        var actual = ((IEnumerable)entries!).Cast<object>().Select(e =>
                $"{Of(e, n => n == "Kind")}|{Of(e, n => n == "Source")}|{Of(e, n => n == "Version")}|{Of(e, n => n.Contains("Sha", StringComparison.OrdinalIgnoreCase) || n.Contains("Hash", StringComparison.OrdinalIgnoreCase))}")
            .ToList();

        // 既にある版は、要約値を変えずに残っている
        foreach (var expected in EmbeddedReleases)
            Assert.True(actual.Contains(expected), $"埋め込みの版がなくなったか、中身（要約値）が変わった：{expected.Split('|')[0]} {expected.Split('|')[2]}");
        // 一覧にない版がない（足したときは EmbeddedReleases に行を足す）
        Assert.Equal(EmbeddedReleases.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
    }

    // ======================= 3.5 主な防御を、順番を変えても成り立つかで確かめる =======================

    /// <summary>
    /// 主な防御（取り込みで処方が別の患者・別の医療機関に結び付かない。HZ-308）を、処方の操作の順番を乱数で入れ替えて確かめる（design-and-verification.md 3.5）。
    /// 操作：受付を足す・処方を作る・保存する・確定する・破棄する・同じ患者の確定した版を写す・今の版を切り替える を、2人の患者（同じ読み）に乱数で並べる。
    /// どの順番でも、(1) 書き出して取り込めて、処方の6つの表が元と同じ、(2) 取り込み先のどの処方も、受付の患者＝処方の患者で、写した元は同じ患者の版、
    /// (3) 別の医療機関 C の行が変わらない、(4) 乱数で選んだ1件の処方の患者を、もう1人の患者にそろえて書き換えた書き出しは、何も書かずに拒まれる。
    /// 種は 4471・4472。落ちたときは、種と操作の列（操作の種類と順番だけ。値は出さない）を出す。
    /// </summary>
    [Theory]
    [Trait("Req", "#447-3")]
    [Trait("Hazard", "HZ-308")]
    [InlineData(4471)]
    [InlineData(4472)]
    public async Task Orders_RoundTrip_RandomOperationOrderNeverBindsAPrescriptionToAnotherPatientOrTenant(int seed)
    {
        var random = new Random(seed);
        var trail = new List<string>();
        string Trail() => $"種 {seed}、操作 {string.Join(",", trail)}";

        var s = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        await CreateStaffAsync(s.Tenant, "test-admin-01", "試験 管理者一", Role.Admin);
        await CreateStaffAsync(s.Tenant, "test-admin-02", "試験 管理者二", Role.Admin);
        var r2 = await LoadCatalogMasterAsync(s.Tenant, CatalogDrugVersion2);
        var r3 = await LoadCatalogMasterAsync(s.Tenant, CatalogDrugVersion3);
        await SetCurrentReleaseAsync(Root.Database, s.Tenant.Id, r2);
        var stable = (await TextsAsync(Root.Database, """
            SELECT a.code FROM orders.drug a JOIN orders.drug b ON b.tenant_id = a.tenant_id AND b.code = a.code AND b.release_id = @r3
            WHERE a.tenant_id = @t AND a.release_id = @r2 AND a.name = b.name AND a.available AND b.available AND a.product_unit = 'tablet' ORDER BY a.code
            """, ("t", s.Tenant.Id), ("r2", r2.DrugRelease), ("r3", r3.DrugRelease))).First(); // 2つの版で変わらない薬（写すと今の版へ付け替わる）
        var current = r2;
        var patients = new[] { (await RegisterOkAsync(s.Clerk, Person(1))).Id, (await RegisterOkAsync(s.Clerk, Person(2))).Id };
        var encounters = patients.ToDictionary(p => p, _ => new List<string>());
        var drafts = new List<(string Rx, string Encounter, string Patient, int Revision)>();
        var finalized = new List<(string Version, string Patient)>();
        foreach (var p in patients) encounters[p].Add(await CreateOkAsync(s.Clerk, CreateBody(p, s)));

        JsonObject Lines(int amountStep) => CatalogLine(current, 1, stable, CatalogUniform(((amountStep % 4) + 1).ToString(CultureInfo.InvariantCulture)), CatalogTid, "7");
        for (var step = 0; step < 14; step++)
        {
            var patient = patients[random.Next(patients.Length)];
            var op = random.Next(7);
            switch (op)
            {
                case 0 when encounters[patient].Count < 3:
                    trail.Add("受付を足す");
                    encounters[patient].Add(await CreateOkAsync(s.Clerk, CreateBody(patient, s, department: s.Diabetes, visitKind: "return", sameDayReason: "別の診療科の受診（試験）")));
                    break;
                case 1:
                case 0:
                    {
                        trail.Add("作る");
                        var e = encounters[patient][random.Next(encounters[patient].Count)];
                        var (rx, rev) = await CreatePrescriptionAsync(s.Physician, e, patient);
                        drafts.Add((rx, e, patient, rev));
                        break;
                    }

                case 2 when drafts.Count > 0:
                    {
                        trail.Add("保存する");
                        var i = random.Next(drafts.Count);
                        var d = drafts[i];
                        drafts[i] = d with { Revision = await SavePrescriptionAsync(s.Physician, d.Rx, d.Encounter, d.Patient, d.Revision, "outside", Lines(step)) };
                        break;
                    }

                case 3 when drafts.Count > 0:
                    {
                        trail.Add("確定する");
                        var i = random.Next(drafts.Count);
                        var d = drafts[i];
                        var rev = await SavePrescriptionAsync(s.Physician, d.Rx, d.Encounter, d.Patient, d.Revision, "outside", Lines(step));
                        finalized.Add((await FinalizePrescriptionAsync(s.Physician, d.Rx, d.Encounter, d.Patient, rev), d.Patient));
                        drafts.RemoveAt(i);
                        break;
                    }

                case 4 when drafts.Count > 0:
                    {
                        trail.Add("破棄する");
                        var i = random.Next(drafts.Count);
                        var d = drafts[i];
                        await DiscardPrescriptionAsync(s.Physician, d.Rx, d.Encounter, d.Patient, d.Revision);
                        drafts.RemoveAt(i);
                        break;
                    }

                case 5 when finalized.Any(f => f.Patient == patient):
                    {
                        trail.Add("写す");
                        var source = finalized.Where(f => f.Patient == patient).ElementAt(random.Next(finalized.Count(f => f.Patient == patient)));
                        var e = encounters[patient][random.Next(encounters[patient].Count)];
                        var (rx, rev) = await CreatePrescriptionAsync(s.Physician, e, patient, source.Version);
                        drafts.Add((rx, e, patient, rev));
                        break;
                    }

                case 6:
                    trail.Add("今の版を切り替える");
                    current = current == r2 ? r3 : r2;
                    await SetCurrentReleaseAsync(Root.Database, s.Tenant.Id, current);
                    break;
                default:
                    trail.Add("なし");
                    break;
            }
        }

        // 確定した処方が1つもない列は、写す・取り違えの細工を確かめられないので、最後に1つ確定する
        if (finalized.Count == 0)
        {
            trail.Add("確定する（最後）");
            var (_, v) = await FinalizedPrescriptionAsync(s.Physician, encounters[patients[0]][0], patients[0], [], Lines(0));
            finalized.Add((v, patients[0]));
        }

        var c = await SeedScenarioAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, await ExportOkAsync(c.Tenant));
        var cBefore = await SnapshotAsync(target.Database, c.Tenant.Id);
        var folder = await ExportOkAsync(s.Tenant);

        // (4) 乱数で選んだ処方の患者を、もう1人にそろえて書き換えた書き出しは拒まれる（別の取り込み先で）
        var rows = RowsOf(folder, PrescriptionFile);
        var victim = rows[random.Next(rows.Count)];
        var victimId = (string)victim["id"]!;
        var otherPatient = patients.Single(p => p != (string)victim["patientId"]!);
        var tampered = Clone(folder);
        Edit(tampered, PrescriptionFile, r => (string?)r["id"] == victimId, r => r["patientId"] = otherPatient);
        foreach (var file in new[] { ContentFile, DraftFile, VersionFile })
            if (RowsOf(tampered, file).Any(r => (string?)r["prescriptionId"] == victimId))
                Edit(tampered, file, r => (string?)r["prescriptionId"] == victimId, r => r["patientId"] = otherPatient);
        var refusedTarget = await NewTargetAsync();
        var (refusedExit, refusedOutput) = await ImportAsync(refusedTarget, tampered);
        Assert.True(refusedExit != 0, $"患者を書き換えた処方が取り込まれた（{Trail()}）");
        Assert.True(Regex.IsMatch(refusedOutput, @"規則 (reference\.patient_mismatch|orders\.copy_source_patient_mismatch|reference\.missing) "),
            $"患者を書き換えた処方が、患者の照合の規則で拒まれなかった（{Trail()}）");
        Assert.True(await CountAsync(refusedTarget.Database, "SELECT count(*) FROM orders.prescription WHERE tenant_id = @t", ("t", s.Tenant.Id)) == 0, $"拒んだのに処方が入った（{Trail()}）");

        // (1)〜(3)
        var original = await SnapshotAsync(Root.Database, s.Tenant.Id);
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit == 0, $"正しい書き出しが取り込めない（{Trail()}）：{output}");
        AssertSnapshotsEqual(original, await SnapshotAsync(target.Database, s.Tenant.Id), Trail());
        Assert.True(await CountAsync(target.Database, """
            SELECT count(*) FROM orders.prescription p JOIN reception.encounter e ON e.tenant_id = p.tenant_id AND e.id = p.encounter_id
            WHERE p.tenant_id = @t AND e.patient_id <> p.patient_id
            """, ("t", s.Tenant.Id)) == 0, $"受付の患者と違う患者の処方がある（{Trail()}）");
        Assert.True(await CountAsync(target.Database, """
            SELECT count(*) FROM orders.prescription p JOIN orders.prescription_version v ON v.id = p.copied_from_version_id
            WHERE p.tenant_id = @t AND (v.patient_id <> p.patient_id OR v.tenant_id <> p.tenant_id)
            """, ("t", s.Tenant.Id)) == 0, $"別の患者・別の医療機関の版を写した処方がある（{Trail()}）");
        AssertSnapshotsEqual(cBefore, await SnapshotAsync(target.Database, c.Tenant.Id), $"A を取り込んだ後の C（{Trail()}）");
    }
}
