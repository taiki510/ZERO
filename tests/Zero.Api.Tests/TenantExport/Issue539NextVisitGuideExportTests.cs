using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 次回の目安の書き出し・取り込み（#539 の 12.1 の NV-17、作る順 NV-d、リスクA）の受入試験。書き出しの実装（NV-d）より先に、PR #887 の上でテスト担当が書いた。
/// 根拠は docs/specs/next-visit-guide.md の 5.5（範囲に入れる2表、書き出しの形の版を1つ上げる、取り込みで確かめること・拒む符号、入れる順）と 5.3 の1・2、12.1 の NV-17。
/// 書いた時点では NV-d がなかったので Status=Pending を付けていた。NV-d を同じ PR #887 に入れたので外した。
///
/// 実装の型はまだないので、運用者の手順（--export-tenant / --import-tenant）・HTTP の API・DB の表・書き出しのファイルだけを使う。
/// 設計メモにない点で推測したもの（NV-d で食い違えば、試験か設計メモのどちらかを直す）：
/// <list type="bullet">
/// <item>N1 ファイルは既存の Orders の表と同じ形で orders/next_visit_guide.ndjson・orders/next_visit_guide_version.ndjson、項目名は列名のキャメルケース
///    （patientId・encounterId・serviceDate・guideId・baseDate・versionNumber・kind）。</item>
/// <item>N2 形の版：この試験を書いた時点の main の版は17（#470）。目安を入れた版は 17 + 1（<see cref="PreviousFormatVersion"/>）。先にほかの PR が版を上げたら、NV-d の PR でこの定数を合わせる。</item>
/// <item>N3 拒んだときの出力に規則の符号（5.5 の orders.next_visit_guide_encounter_mismatch・orders.next_visit_guide_on_cancelled_encounter）がそのまま出る（Issue531・Issue733 と同じ形）。
///    受付の診療日と目安の行の診療日の違いも、患者の違いと同じ encounter_mismatch とした（5.5 は「患者と診療日が目安の行と同じ」を1つの確かめとして書いている）。</item>
/// </list>
/// 架空のデータだけを使う。
/// </summary>
[Trait("Issue", "539")]
public sealed class Issue539NextVisitGuideExportTests : TenantExportTestBase
{
    /// <summary>
    /// NV-d を取り込む時点の main の書き出しの形の版（この試験を書いた時点は #470 の版17。#534 が先に取り込まれて main は版18になったので、N2 のとおり実装の PR で合わせた）。
    /// 目安を入れた版はこれの次（5.5 の「1つ上げる」）。
    /// </summary>
    private const int PreviousFormatVersion = 18;

    private const string GuideFile = "orders/next_visit_guide.ndjson";
    private const string VersionFile = "orders/next_visit_guide_version.ndjson";
    private static readonly string[] GuideTables = ["orders.next_visit_guide", "orders.next_visit_guide_version"];

    /// <summary>
    /// 場面の中の ID。
    /// eA（P1）：日付の目安を記録（メモつき）し、日付を変えた（版2。どちらも basis = date）。
    /// eB（P2）：2か月後の目安 → 取り違えで取り除き（mixup、版2）→ 4週後で記録し直し（版3）。
    /// eC（P2 の同じ日の2件目）：日付の目安 → 出さない（withdrawn、版2）→ 受付を取消（5.3 の2 で、取り除いた目安の受付は取り消せる）。
    /// </summary>
    private sealed record GuideScenario(TestTenant Tenant, string P1, string P2, string EA, string EB, string EC, string Today);

    private static JsonObject Patient(string name, string kana, string birthDate, string phone) => new()
    {
        ["name"] = name, ["nameKana"] = kana, ["birthDate"] = birthDate, ["sex"] = "female", ["postalCode"] = "1000001",
        ["address"] = "架空県架空市5-5-5", ["phone"] = phone, ["duplicateDecision"] = null,
    };

    private static async Task<int> PutAsync(Browser physician, string encounterId, string patientId, int? expected, string basis, string? targetDate, int? intervalCount, string? memo)
    {
        var body = new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["expectedVersionNumber"] = expected, ["basis"] = basis,
        };
        if (targetDate is not null) body["targetDate"] = targetDate;
        if (intervalCount is not null) body["intervalCount"] = intervalCount;
        if (memo is not null) body["memo"] = memo;
        var response = await physician.SendAsync(HttpMethod.Put, $"{Enc}/{encounterId}/next-visit-guide", body);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"目安の記録が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return (expected ?? 0) + 1;
    }

    private static async Task<int> RemoveAsync(Browser physician, string encounterId, string patientId, int expected, string cause)
    {
        var response = await physician.PostAsync($"{Enc}/{encounterId}/next-visit-guide/remove", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["expectedVersionNumber"] = expected, ["cause"] = cause, ["reason"] = "架空の理由：試験",
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"目安の取り除きが {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return expected + 1;
    }

    private async Task<GuideScenario> SeedAsync()
    {
        var s = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        // 取り込みは管理者のいない医療機関を拒む（access.no_admin）。往復が通らず、拒む試験が Orders の規則より先に別の理由で止まらないよう、
        // 管理者を1人置く（Issue548ExportTests・Issue447PrescriptionExportTests と同じ形。PR #887 でテスト担当が足した）。
        await CreateStaffAsync(s.Tenant, "test-admin-01", "試験 管理者一", Zero.Api.Tests.Authorization.Role.Admin);
        // サーバーの今日（予約の一覧の serverToday。受付の診療日と同じ時計）
        var today = DateOnly.ParseExact((string)(await JsonOf(await s.Clerk.GetAsync("/api/appointments")))!["serverToday"]!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        string Day(int days) => today.AddDays(days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var p1 = (await RegisterOkAsync(s.Clerk, Patient("試験　春子", "シケン　ハルコ", "1961-03-03", "000-5555-0001"))).Id;
        var p2 = (await RegisterOkAsync(s.Clerk, Patient("試験　秋子", "シケン　アキコ", "1973-10-10", "000-5555-0002"))).Id;

        var eA = await CreateOkAsync(s.Clerk, CreateBody(p1, s));
        var v = await PutAsync(s.Physician, eA, p1, null, "date", Day(30), null, "架空のメモ：次回 栄養指導");
        await PutAsync(s.Physician, eA, p1, v, "date", Day(28), null, "架空のメモ：次回 栄養指導");

        var eB = await CreateOkAsync(s.Clerk, CreateBody(p2, s));
        v = await PutAsync(s.Physician, eB, p2, null, "months", null, 2, null);
        v = await RemoveAsync(s.Physician, eB, p2, v, "mixup");
        await PutAsync(s.Physician, eB, p2, v, "weeks", null, 4, null);

        var eC = await CreateOkAsync(s.Clerk, CreateBody(p2, s, department: s.Diabetes, sameDayReason: "別の診療科の受診（試験）"));
        v = await PutAsync(s.Physician, eC, p2, null, "date", Day(14), null, null);
        await RemoveAsync(s.Physician, eC, p2, v, "withdrawn");
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, eC, p2, "架空の理由：受付の取り違え")).StatusCode);

        return new GuideScenario(s.Tenant, p1, p2, eA, eB, eC, Day(0));
    }

    private static async Task<SortedDictionary<string, List<string>>> GuideSnapshotAsync(TestDatabase db, Guid tenantId)
    {
        var result = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var table in GuideTables)
        {
            result[table] = await TextsAsync(db, $"SELECT (to_jsonb(t) - 'tenant_id')::text FROM {table} t WHERE t.tenant_id = @t ORDER BY 1", ("t", tenantId));
        }

        return result;
    }

    private async Task AssertRefusedAsync(GuideScenario sc, string folder, string rule)
    {
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit != 0, $"細工した書き出しを受け入れた（規則 {rule}）：{output}");
        Assert.Contains(rule, output, StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM reception.encounter WHERE tenant_id = @t", ("t", sc.Tenant.Id)));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM orders.next_visit_guide WHERE tenant_id = @t", ("t", sc.Tenant.Id)));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM orders.next_visit_guide_version WHERE tenant_id = @t", ("t", sc.Tenant.Id)));
    }

    private static void Set(string folder, string file, Func<JsonObject, bool> where, string field, JsonNode? value) =>
        Rewrite(folder, file, rows =>
        {
            foreach (var row in rows.Where(where)) row[field] = value?.DeepClone();
            return rows;
        });

    private async Task<string> GuideIdOfAsync(string encounterId) =>
        (await TextsAsync(Root.Database, "SELECT id::text FROM orders.next_visit_guide WHERE encounter_id = @e", ("e", Guid.Parse(encounterId)))).Single();

    // ======================= 往復 =======================

    [Fact]
    [Trait("Req", "NV-17")]
    [Trait("Req", "#274-8.1")]
    public async Task NV17_guides_and_all_versions_round_trip_unchanged_and_the_format_version_is_raised_by_one()
    {
        var sc = await SeedAsync();
        var before = await GuideSnapshotAsync(Root.Database, sc.Tenant.Id);
        // 場面に、目安3つと版7つ（日付・週・月、mixup・withdrawn、取り消した受付の目安）がある（場面の作り方の誤りを先に落とす）
        Assert.Equal(3, before["orders.next_visit_guide"].Count);
        Assert.Equal(7, before["orders.next_visit_guide_version"].Count);
        Assert.Equal(1, await CountAsync(Root.Database, "SELECT count(*) FROM orders.next_visit_guide_version WHERE tenant_id = @t AND removal_cause = 'mixup'", ("t", sc.Tenant.Id)));
        Assert.Equal(1, await CountAsync(Root.Database, "SELECT count(*) FROM orders.next_visit_guide_version WHERE tenant_id = @t AND removal_cause = 'withdrawn'", ("t", sc.Tenant.Id)));

        var (target, folder) = await RoundTripAsync(sc.Tenant);

        AssertSnapshotsEqual(before, await GuideSnapshotAsync(target.Database, sc.Tenant.Id), "次回の目安の往復：");
        Assert.Equal(PreviousFormatVersion + 23, (int?)ManifestOf(folder)["formatVersion"]); // 目安は版19で足し、#910（医療機関の届け出た情報）が版20に、#545（手での戻しと受付の設定）が版21に、#538（栄養指導の記録）が版22に、#911（処方の行の投与総量）が版23に、#546（問診）が版24に、#543（会計連携の検査・栄養指導の明細）が版25に、#949（検査結果への対応）が版26に、#541（処方箋の発行・交付・始末）が版27に、#547（記録のひな形）が版28に、#535（O欄への引用）が版29に、#562（検査漏れの列）が版30に、#609（患者の背景）が版31に、#557（台帳の登録の確かめと主担当の履歴）が版32に、#561（次回の目安による抽出の列）が版33に、#550（文書と様式）が版34に、#550 の C（印刷・交付・渡し方・設定）が版35に、#84（利用状態と変更の履歴）が版36に、#550 の D（記録の版の印刷）が版37に、#84 の実装B（権限の変更の申請と承認）が版38に、#84 の実装C（職員を登録した人）が版39に、#1635（診療科の版番号と変更の記録）が版40に、#1629（検査の依頼番号）が版41に上げた（それぞれの PR で合わせた）
        Assert.Equal(3, RowsOf(folder, GuideFile).Count);
        Assert.Equal(7, RowsOf(folder, VersionFile).Count);
        // 取り込んだ後も、目安の患者・診療日は受付の患者・診療日と同じ（5.3 の1）
        Assert.Equal(0, await CountAsync(target.Database, """
            SELECT count(*) FROM orders.next_visit_guide g JOIN reception.encounter e ON e.tenant_id = g.tenant_id AND e.id = g.encounter_id
            WHERE g.tenant_id = @t AND (g.patient_id <> e.patient_id OR g.service_date <> e.service_date)
            """, ("t", sc.Tenant.Id)));
        Assert.Equal(3, await CountAsync(target.Database, """
            SELECT count(*) FROM orders.next_visit_guide g JOIN reception.encounter e ON e.tenant_id = g.tenant_id AND e.id = g.encounter_id WHERE g.tenant_id = @t
            """, ("t", sc.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "NV-17")]
    public async Task NV17_every_column_of_the_two_guide_tables_is_written_to_the_export()
    {
        var sc = await SeedAsync();
        var folder = await ExportOkAsync(sc.Tenant);
        foreach (var table in GuideTables)
        {
            var parts = table.Split('.');
            var columns = await TextsAsync(Root.Database, "SELECT column_name FROM information_schema.columns WHERE table_schema = @s AND table_name = @n", ("s", parts[0]), ("n", parts[1]));
            var row = RowsOf(folder, $"orders/{parts[1]}.ndjson").First();
            var exported = row.Select(p => System.Text.RegularExpressions.Regex.Replace(p.Key, "([A-Z])", m => "_" + m.Value.ToLowerInvariant())).ToList();
            var unassigned = columns.Where(c => c != "tenant_id" && !exported.Contains(c)).ToList();
            Assert.True(unassigned.Count == 0, $"{table} の列 {string.Join(",", unassigned)} が書き出しにない");
            Assert.DoesNotContain("tenant_id", exported);
        }
    }

    // ======================= 細工の拒否（5.5。件数とハッシュ値は書き直して目録の確かめを通す） =======================

    [Fact]
    [Trait("Req", "NV-17")]
    [Trait("Hazard", "HZ-202")]
    public async Task NV17_a_file_where_a_cancelled_encounter_still_has_a_set_guide_is_refused_whole()
    {
        // eC の取り除きの版（版2）を消すと、取り消した受付に今の版が「記録」の目安が残る形になる（5.3 の2 に反する。元の DB では起きない）
        var sc = await SeedAsync();
        var guideC = await GuideIdOfAsync(sc.EC);
        var folder = Clone(await ExportOkAsync(sc.Tenant));
        Rewrite(folder, VersionFile, rows => [.. rows.Where(r => !((string?)r["guideId"] == guideC && (int?)r["versionNumber"] == 2))]);
        await AssertRefusedAsync(sc, folder, "orders.next_visit_guide_on_cancelled_encounter");
    }

    [Fact]
    [Trait("Req", "NV-17")]
    [Trait("Hazard", "HZ-202")]
    public async Task NV17_a_guide_moved_to_another_patient_than_its_encounter_is_refused_whole()
    {
        // eA（P1 の受付）の目安と版の患者を P2 にそろえて書き換える（版から目安への複合の外部キーは通り、受付の患者との違いだけが残る）
        var sc = await SeedAsync();
        var guideA = await GuideIdOfAsync(sc.EA);
        var folder = Clone(await ExportOkAsync(sc.Tenant));
        Set(folder, GuideFile, r => (string?)r["id"] == guideA, "patientId", sc.P2);
        Set(folder, VersionFile, r => (string?)r["guideId"] == guideA, "patientId", sc.P2);
        await AssertRefusedAsync(sc, folder, "orders.next_visit_guide_encounter_mismatch");
    }

    [Fact]
    [Trait("Req", "NV-17")]
    public async Task NV17_a_guide_whose_service_date_differs_from_its_encounter_is_refused_whole()
    {
        // eA の目安と版の基準の日を1日前にそろえて書き換える（eA の版はどちらも basis = date なので、目安の日の CHECK は通る）
        var sc = await SeedAsync();
        var guideA = await GuideIdOfAsync(sc.EA);
        var earlier = DateOnly.ParseExact(sc.Today, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var folder = Clone(await ExportOkAsync(sc.Tenant));
        Set(folder, GuideFile, r => (string?)r["id"] == guideA, "serviceDate", earlier);
        Set(folder, VersionFile, r => (string?)r["guideId"] == guideA, "baseDate", earlier);
        await AssertRefusedAsync(sc, folder, "orders.next_visit_guide_encounter_mismatch");
    }
}
