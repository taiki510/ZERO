using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 栄養指導の依頼（#537）の5表を、検査と一緒に医療機関の書き出し・取り込みの範囲に入れる（#733、M3-25、リスクA）の受入試験。
/// #537（PR #743）が範囲の外（目録の scope.excluded の orders_lab）のまま #733 より先に main に入ったので、tenant-export.md 20節（「#537 の表が範囲の外のまま
/// #733 より先に main に入っていたら、それも #733 で一緒に入れる」）と #733 の受入条件1のとおり、#733 で入れる（PR #766 の【PMの回答】）。
/// 根拠は docs/specs/tenant-export.md 20節（20.2・20.5・20.6・20.8・20.9）、lab-orders-and-nutrition-requests.md 5.5・6.7・6.9・13節。危険事象は HZ-308（依頼が別の患者・別の受付・別の医療機関に結び付く）、HZ-302。
/// 実装より先に、実装者とは独立に qa が書いた。実装の前なので、ほとんどの試験は落ちる（実装の PR で Status=Pending を外す）。
///
/// 実装の型は使わず、運用者の手順（--export-tenant / --import-tenant）・HTTP の API・DB の表・書き出しのファイルだけを使う。
/// 設計メモ（20節）は依頼の表の項目の種類・取り込みの確かめをまだ書いていない（実装の PR が 20節・4.2・HZ-308 に足す）。推測した点（食い違えば、試験か設計メモのどちらかを直す）：
/// <list type="bullet">
/// <item>NQ1 項目の種類は表の名前と同じ（orders.nutrition_request など。検査の15の表と同じ決め方。20.4）、ファイルは orders/&lt;表の名前から orders. を除いたもの&gt;.ndjson。
///    すべての列を書き、項目の名前は列の名前のキャメルケース（nutritionRequestId・requestedGuidance・lastDraftedAt・acceptedVersionId など）。</item>
/// <item>NQ2 取り込みの確かめは、検査の指示（20.5 の (A)(O)）を依頼に当てたもの。処方・検査と共通の符号（reference.missing・reference.patient_mismatch・role.not_held_at_time・
///    orders.writer_not_author・orders.open_draft_on_finished_encounter・orders.version_without_draft・orders.version_differs_from_draft・orders.cancellation_not_latest・
///    orders.time_out_of_order・orders.demographics_after_finalized・value.invalid）は、その符号で拒むことを照らす。依頼に固有の規則（取り消した受付の生きている依頼、
///    受け付けた版が別の依頼の版）は符号が設計メモにないので、拒むことと、ファイルだけを照らす（符号は空。実装の PR が 20節に符号を足したら、ここに書き足す）。
///    → 実装の PR（#766）で 20.11 に足し、na8 は reference.missing、no2 は orders.nutrition_request_on_cancelled_encounter を照らすようにした。</item>
/// <item>NQ3 時点の職種：依頼の作成・下書きの破棄・取消は order.nutrition_request.confirm（医師だけ）、受け付けは record.nutrition.write（管理栄養士だけ）を、その時点で持つ。
///    版（finalizedBy）と取消（cancelledBy）は DB の CHECK で依頼の作成者に縛られる。時点の職種は「その時点より後の最初の変更の変更前。なければいまの職種」（3.3 の (B)）なので、
///    場面の最後に医師・管理栄養士の職種を外して戻した間（<see cref="NrScenario.RoleGapAt"/>）に行の日時をずらして作る（Issue733LabExportTests の RoleGapAt と同じ形）。</item>
/// <item>NQ4 文字の値（purpose・requestedGuidance・cautions、取消の reason）は、入口（6.7：長さ、改行・タブを除く制御文字を拒む。取消の理由は検査の指示と同じ関数）と同じ検査を当て、
///    通らなければ value.invalid（20.5 の (V) と同じ決まり）。往復の場面に入口の境界の値（1000文字の欄、改行・タブを含む目的、改行を含む500文字の取消の理由）を置く。</item>
/// <item>NQ5 古い版（main の版）の書き出しは依頼を0件として読む。知らせの符号は設計メモにないので照らさない。古い版を名乗って依頼のファイルを持つ書き出しは拒む（20.6 と同じ）。
///    → 実装の PR（#766）で 20.11 に知らせ orders.nutrition_request_not_in_export を決め、照らすようにした（PR #757 の臨床安全の申し送り）。</item>
/// </list>
/// 架空のデータだけを使う。
/// </summary>
[Trait("Issue", "733")]
public sealed class Issue733NutritionExportTests : TenantExportTestBase
{
    private const string Ts = "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'";
    private const string Nr = "/api/nutrition-requests";

    private const string RequestFile = "orders/nutrition_request.ndjson";
    private const string DraftFile = "orders/nutrition_request_draft.ndjson";
    private const string VersionFile = "orders/nutrition_request_version.ndjson";
    private const string CancellationFile = "orders/nutrition_request_cancellation.ndjson";
    private const string AcceptanceFile = "orders/nutrition_request_acceptance.ndjson";

    /// <summary>依頼の5表（lab-orders-and-nutrition-requests.md 5.5。項目の種類は表の名前と同じ。NQ1）。</summary>
    internal static readonly string[] NutritionTables =
    [
        "orders.nutrition_request", "orders.nutrition_request_draft", "orders.nutrition_request_version",
        "orders.nutrition_request_cancellation", "orders.nutrition_request_acceptance",
    ];

    internal static readonly string[] NutritionFiles = NutritionTables.Select(t => "orders/" + t["orders.".Length..] + ".ndjson").ToArray();

    // ======================= 場面（通常の API で作る） =======================

    /// <summary>
    /// 依頼の場面の中の ID。
    /// N1（p1、eA）：途中の保存を2回して確定（目的に改行・タブ、指導してほしいことは入口の上限の1000文字）。管理栄養士が受け付けた。
    /// N2（p2、eB）：確定。受け付けていない。N3（p1、eA）：確定して、受け付ける前に取り消した（理由は改行を含む500文字）。
    /// N4（p2、eB）：確定して受け付けた後に取り消した（受け付けた後の取消は許す。5.5・6.9）。N5（p3、eC）：保存だけの下書き。N6（p3、eC）：破棄した下書き。
    /// 最後に p1 の連絡先を訂正し（版 LaterDemographicsVersion）、医師と管理栄養士の職種を外して戻す（RoleGapAt はその間の時刻。NQ3）。
    /// </summary>
    private sealed record NrScenario(
        Scenario S, TestStaff Dietitian, Browser DietitianBrowser, string EA, string EB, string EC,
        string N1, string V1, string N2, string V2, string N3, string V3, string N4, string V4, string N5, string N6,
        int LaterDemographicsVersion, string RoleGapAt)
    {
        public string P1 => S.PatientIds[0];

        public string P2 => S.PatientIds[1];

        public string P3 => S.PatientIds[2];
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

    private static JsonObject SaveBody(string patientId, string encounterId, int revision, string purpose, string guidance = "", string cautions = "") => new()
    {
        ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedRevision"] = revision,
        ["purpose"] = purpose, ["requestedGuidance"] = guidance, ["cautions"] = cautions,
    };

    private static async Task<(string Id, int Revision)> CreateNrAsync(Browser doctor, string encounterId, string patientId)
    {
        var json = await OkJsonAsync(await doctor.PostAsync($"{Enc}/{encounterId}/nutrition-requests", new JsonObject
        { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId }));
        return ((string)json["nutritionRequestId"]!, (int)json["revision"]!);
    }

    private static async Task<int> SaveNrAsync(Browser doctor, string id, JsonObject body) =>
        (int)(await OkJsonAsync(await doctor.SendAsync(HttpMethod.Put, $"{Nr}/{id}/draft", body)))["revision"]!;

    private static Task<HttpResponseMessage> FinalizeNrAsync(Browser doctor, string id, string patientId, string encounterId, int revision) =>
        doctor.PostAsync($"{Nr}/{id}/finalize", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedRevision"] = revision,
        });

    private static async Task<(string Id, string VersionId)> FinalizedNrAsync(Browser doctor, string encounterId, string patientId, string purpose = "架空の依頼の目的：食事の量の見直し")
    {
        var (id, revision) = await CreateNrAsync(doctor, encounterId, patientId);
        revision = await SaveNrAsync(doctor, id, SaveBody(patientId, encounterId, revision, purpose, "架空の指導してほしいこと", "架空の注意点"));
        return (id, (string)(await OkJsonAsync(await FinalizeNrAsync(doctor, id, patientId, encounterId, revision)))["versionId"]!);
    }

    private static async Task CancelNrAsync(Browser doctor, string id, string patientId, string encounterId, string versionId, string reason) =>
        await OkJsonAsync(await doctor.PostAsync($"{Nr}/{id}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedVersionId"] = versionId,
            ["cause"] = "mixup", ["reason"] = reason,
        }));

    private static Task<HttpResponseMessage> AcceptNrAsync(Browser dietitian, string id, string patientId, string versionId) =>
        dietitian.PostAsync($"{Nr}/{id}/accept", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["expectedVersionId"] = versionId,
        });

    private static async Task<string> NewEncounterAsync(Setup setup, string patientId, Scenario s) =>
        await CreateOkAsync(setup.Clerk, CreateBody(patientId, setup, department: setup.Diabetes, visitKind: "return", sameDayReason: "別の診療科の受診（試験）",
            acknowledged: patientId == s.PatientIds[1] || patientId == s.PatientIds[3]));

    private async Task<NrScenario> SeedNrScenarioAsync(string code = "kakuu-01", string name = "架空第一クリニック", string marker = "", int slot = 0)
    {
        var s = await SeedScenarioAsync(code, name, marker, slot);
        var setup = s.Setup;
        var doc = setup.Physician;
        var db = Root.Database;
        var (p1, p2, p3) = (s.PatientIds[0], s.PatientIds[1], s.PatientIds[2]);

        var dietitian = await CreateStaffAsync(s.Tenant, $"test-user-{slot + 21:D2}", $"架空 栄養士{marker}", Role.Dietitian);
        var dietitianBrowser = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await dietitianBrowser.LoginAsync(dietitian.User, Clock.GetUtcNow())).StatusCode);

        var eA = await NewEncounterAsync(setup, p1, s);
        var eB = await NewEncounterAsync(setup, p2, s);
        var eC = await NewEncounterAsync(setup, p3, s);

        // N1：途中の保存を2回して確定（入口の境界の値。NQ4）、受け付ける
        var (n1, rev1) = await CreateNrAsync(doc, eA, p1);
        rev1 = await SaveNrAsync(doc, n1, SaveBody(p1, eA, rev1, "架空の依頼の目的（途中）"));
        rev1 = await SaveNrAsync(doc, n1, SaveBody(p1, eA, rev1, $"架空の依頼の目的{marker}\n\t体重の推移を見て食事の量を見直す",
            string.Concat(Enumerable.Repeat("指", 1000)), "架空の注意点：腎機能に注意\n全角　空白つき"));
        var v1 = (string)(await OkJsonAsync(await FinalizeNrAsync(doc, n1, p1, eA, rev1)))["versionId"]!;
        await OkJsonAsync(await AcceptNrAsync(dietitianBrowser, n1, p1, v1));

        var (n2, v2) = await FinalizedNrAsync(doc, eB, p2);
        var (n3, v3) = await FinalizedNrAsync(doc, eA, p1);
        await CancelNrAsync(doc, n3, p1, eA, v3, "架空の取消の理由\n" + string.Concat(Enumerable.Repeat("あ", 500 - 9)));
        var (n4, v4) = await FinalizedNrAsync(doc, eB, p2);
        await OkJsonAsync(await AcceptNrAsync(dietitianBrowser, n4, p2, v4));
        await CancelNrAsync(doc, n4, p2, eB, v4, "受け付けた後に、別の受診の依頼と分かった（試験）");

        var (n5, rev5) = await CreateNrAsync(doc, eC, p3);
        await SaveNrAsync(doc, n5, SaveBody(p3, eC, rev5, "架空の下書きの目的", "", ""));
        var (n6, rev6) = await CreateNrAsync(doc, eC, p3);
        rev6 = await SaveNrAsync(doc, n6, SaveBody(p3, eC, rev6, "架空の破棄する下書き"));
        await OkJsonAsync(await doc.PostAsync($"{Nr}/{n6}/discard", new JsonObject { ["patientId"] = p3, ["encounterId"] = eC, ["expectedRevision"] = rev6 }));

        // 確定の後に p1 の基本情報を直す（版の基本情報の版の時刻の前後の細工に使う）
        var opened = await OpenAsync(setup.Clerk, p1);
        using (var corrected = await CorrectAsync(setup.Clerk, p1, opened, phone: "000-0000-7334"))
            Assert.Equal(HttpStatusCode.Created, corrected.StatusCode);
        var later = int.Parse((await TextsAsync(db, "SELECT max(version)::text FROM patients.demographics_version WHERE patient_id = @p", ("p", Guid.Parse(p1)))).Single(), CultureInfo.InvariantCulture);

        // 時点の職種の細工のため、医師と管理栄養士が職種を持たなかった間を変更の履歴に作る（NQ3。変更は管理者二。管理者二は履歴がなく、どの時点でも管理者）
        Clock.Advance(TimeSpan.FromMinutes(1));
        var gapStart = Clock.GetUtcNow();
        await PutRolesAsync(s.Admin2, setup.PhysicianStaff.StaffId, "試験のため（医師の職種を外す）", Role.Clerk);   // order.nutrition_request.confirm を持たない
        await PutRolesAsync(s.Admin2, dietitian.StaffId, "試験のため（管理栄養士の職種を外す）", Role.Clerk);          // record.nutrition.write を持たない
        Clock.Advance(TimeSpan.FromMinutes(1));
        await PutRolesAsync(s.Admin2, setup.PhysicianStaff.StaffId, "試験のため（医師の職種を戻す）", Role.Physician);
        await PutRolesAsync(s.Admin2, dietitian.StaffId, "試験のため（管理栄養士の職種を戻す）", Role.Dietitian);
        var roleGapAt = gapStart.AddSeconds(30).UtcDateTime.ToString(Ts, CultureInfo.InvariantCulture);

        return new NrScenario(s, dietitian, dietitianBrowser, eA, eB, eC, n1, v1, n2, v2, n3, v3, n4, v4, n5, n6, later, roleGapAt);
    }

    /// <summary>依頼の5表の全行を、全部の列で比べられる文字列にして読む。</summary>
    private static async Task<SortedDictionary<string, List<string>>> NrSnapshotAsync(TestDatabase db, Guid tenantId)
    {
        var result = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var table in NutritionTables)
            result[table] = await TextsAsync(db, $"SELECT (to_jsonb(t) - 'tenant_id')::text FROM {table} t WHERE t.tenant_id = @t ORDER BY 1", ("t", tenantId));
        return result;
    }

    private static void AssertNrSnapshotsEqual(SortedDictionary<string, List<string>> expected, SortedDictionary<string, List<string>> actual, string because)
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

    private static string Shift(JsonNode? timestamp, long ticks) =>
        DateTime.ParseExact((string)timestamp!, Ts, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal).AddTicks(ticks).ToString(Ts, CultureInfo.InvariantCulture);

    /// <summary>その医療機関の依頼の行・患者の行がなく、医療機関は有効でない。tenantCreated が false なら、医療機関の行もない。</summary>
    private static async Task AssertNothingWrittenAsync(TargetSite target, TestTenant tenant, bool tenantCreated)
    {
        foreach (var table in NutritionTables.Append("patients.patient").Append("orders.prescription").Append("orders.lab_order"))
            Assert.True(await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", tenant.Id)) == 0, $"{table} に行が入った");
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t AND status = 'active'", ("t", tenant.Id)));
        if (!tenantCreated)
            Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t", ("t", tenant.Id)));
    }

    /// <summary>場面の中の ID（出力に出してはならない値。20.8）。</summary>
    private static IEnumerable<string> IdsOf(NrScenario x) =>
        new[]
        {
            x.EA, x.EB, x.EC, x.N1, x.V1, x.N2, x.V2, x.N3, x.V3, x.N4, x.V4, x.N5, x.N6,
            x.Dietitian.StaffId.ToString(), x.S.Setup.ClerkStaffId.ToString(), x.S.Setup.PhysicianStaff.StaffId.ToString(),
            x.S.AdminStaff1.StaffId.ToString(), x.S.AdminStaff2.StaffId.ToString(),
        }.Concat(x.S.PatientIds).Concat(x.S.EncounterIds);

    /// <summary>拒んだときの出力に、氏名・依頼の文字・場面の ID・細工で書き換えた値を出さない（20.8）。</summary>
    private static void AssertNoValues(string output, NrScenario x, NrScenario? cx, IEnumerable<string> tampered)
    {
        foreach (var fragment in new[] { "太郎", "架空の依頼の目的", "架空の指導してほしいこと", "架空の注意点", "架空の取消の理由", "架空の下書き", "指指指指" })
            Assert.True(!output.Contains(fragment, StringComparison.Ordinal), $"出力に値が出た：{fragment}");
        foreach (var id in IdsOf(x))
            Assert.True(!output.Contains(id, StringComparison.OrdinalIgnoreCase), $"出力に場面の ID が出た：{id}");
        if (cx is not null)
            foreach (var id in IdsOf(cx))
                Assert.True(!output.Contains(id, StringComparison.OrdinalIgnoreCase), $"出力に別の医療機関の場面の ID が出た：{id}");
        foreach (var value in tampered.Where(v => v.Length >= 4))
            Assert.True(!output.Contains(value, StringComparison.Ordinal), $"出力に細工で書き換えた値が出た：{value}");
    }

    /// <summary>取り込み先で、管理者2人を戻し、指定の職員（医師・管理栄養士）を使える状態にする（tenant-export.md 6.3節。管理者が仮のパスワードと二要素認証の鍵を出す）。</summary>
    private async Task<Browser[]> ReissueStaffAsync(TargetSite target, Scenario s, params TestStaff[] staff)
    {
        var (admin1, _) = await ReissueAndLoginAsync(target, s.Tenant, s.AdminStaff1.User.UserId, s.AdminStaff1.User.DisplayName);
        var (admin2, _) = await ReissueAndLoginAsync(target, s.Tenant, s.AdminStaff2.User.UserId, s.AdminStaff2.User.DisplayName);
        var browsers = new List<Browser>();
        foreach (var one in staff)
        {
            var userId = one.User.UserId;
            using var reset = await admin1.PostAsync(AuthApi.AdminResetPassword(userId), new { identityVerificationMethod = "窓口で確認（試験）" });
            Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
            var resetCode = (await JsonOf(reset))!["resetCode"]!.GetValue<string>();
            using var enrol = await admin2.SendAsync(HttpMethod.Put, AuthApi.EnrollSecondFactor + "/" + userId, AuthApi.EnrollSecondFactorBody);
            Assert.Equal(HttpStatusCode.OK, enrol.StatusCode);
            var user = one.User with { SecondFactorSecret = Base32Decode((string)(await JsonOf(enrol))!["secret"]!) };
            var browser = target.NewBrowser();
            using (var first = await browser.LoginAsync(user, Clock.GetUtcNow(), password: resetCode))
                Assert.Equal(HttpStatusCode.Forbidden, first.StatusCode);
            using (var choose = await browser.PostAsync(AuthApi.ChangePassword, new { currentPassword = resetCode, newPassword = NewOne }))
                Assert.Equal(HttpStatusCode.NoContent, choose.StatusCode);
            browsers.Add(browser);
        }

        return [.. browsers];
    }

    // ======================= 1. 目録と往復（受入条件1・4・7） =======================

    [Fact]
    [Trait("Req", "#733-1")]
    [Trait("Req", "#733-7")]
    public async Task Nutrition_Export_TheFiveRequestTablesAreInScopeInTheManifestAndTheTableCatalog()
    {
        // 試験の目録（TenantExportTableCatalog）で依頼の5表が Exported（項目の種類は表の名前）。orders_lab の除外は1つも残らない（20.2・受入条件1・7）
        foreach (var table in NutritionTables)
        {
            var d = TenantExportTableCatalog.Tables[table];
            Assert.True(d.Kind == TenantExportTableCatalog.Kind.Exported && d.Detail == table, $"{table} が試験の目録で Exported（{table}）になっていない：{d.Kind} {d.Detail}");
        }

        Assert.DoesNotContain(TenantExportTableCatalog.Tables.Values, d => d.Kind == TenantExportTableCatalog.Kind.Excluded && d.Detail == "orders_lab");

        // 実際の書き出しの目録：5つのファイルが files にあり、scope.excluded に orders_lab がない（新しい区分に逃がさない。20.2）
        var x = await SeedNrScenarioAsync();
        var folder = await ExportOkAsync(x.S.Tenant);
        var manifest = ManifestOf(folder);
        var excluded = manifest["scope"]!["excluded"]!.AsArray().Select(a => (string?)a!["area"]).ToArray();
        Assert.DoesNotContain("orders_lab", excluded);
        Assert.DoesNotContain(excluded, a => a is not null && a.Contains("nutrition", StringComparison.Ordinal));
        var listed = manifest["files"]!.AsArray().ToDictionary(f => (string)f!["path"]!, f => (string?)f!["itemType"]);
        foreach (var (table, file) in NutritionTables.Zip(NutritionFiles))
        {
            Assert.True(listed.ContainsKey(file), $"目録の files に {file} がない");
            Assert.Equal(table, listed[file]);
        }
    }

    [Fact]
    [Trait("Req", "#733-1")]
    [Trait("Req", "#733-4")]
    [Trait("Hazard", "HZ-308")]
    public async Task Nutrition_RoundTrip_AllFiveRequestTablesSurviveExportAndImportWithEveryColumn()
    {
        var x = await SeedNrScenarioAsync();
        var db = Root.Database;
        var t = x.S.Tenant.Id;

        // 場面がそろったこと（5表がどれも1行以上。開いた下書き・破棄した下書き・受け付けの後の取消がある）
        foreach (var table in NutritionTables)
            Assert.True(await CountAsync(db, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", t)) > 0, $"場面に {table} の行がない");
        Assert.True(await CountAsync(db, "SELECT count(*) FROM orders.nutrition_request_draft WHERE tenant_id = @t AND discarded_at IS NOT NULL", ("t", t)) > 0, "破棄した下書きがない");
        Assert.True(await CountAsync(db, "SELECT count(*) FROM orders.nutrition_request_draft WHERE tenant_id = @t AND discarded_at IS NULL AND finalized_version_id IS NULL", ("t", t)) > 0, "開いた下書きがない");
        Assert.True(await CountAsync(db, """
            SELECT count(*) FROM orders.nutrition_request_acceptance a
            JOIN orders.nutrition_request_cancellation c ON c.tenant_id = a.tenant_id AND c.nutrition_request_id = a.nutrition_request_id
            WHERE a.tenant_id = @t
            """, ("t", t)) > 0, "受け付けた後に取り消した依頼がない");

        var original = await NrSnapshotAsync(db, t);
        var originalAll = await SnapshotAsync(db, t);
        var (target, folder) = await RoundTripAsync(x.S.Tenant);

        // (1) 5表のすべての列（ID・患者・受付・書き手・時刻・文字・版の番号・基本情報の版・受け付けた版）が元と同じ
        AssertNrSnapshotsEqual(original, await NrSnapshotAsync(target.Database, t), "取り込み先");
        AssertSnapshotsEqual(originalAll, await SnapshotAsync(target.Database, t), "取り込み先（範囲の全部）");

        // (2) 5つのファイルがあり、行の数が元と同じ。入口の境界の値（1000文字の欄、改行・タブ、改行を含む500文字の理由）が1字も変わらない
        foreach (var (table, file) in NutritionTables.Zip(NutritionFiles))
            Assert.Equal(await CountAsync(db, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", t)), RowsOf(folder, file).Count);
        Assert.Equal(
            await TextsAsync(db, "SELECT purpose || '|' || requested_guidance || '|' || cautions FROM orders.nutrition_request_version WHERE tenant_id = @t ORDER BY 1", ("t", t)),
            await TextsAsync(target.Database, "SELECT purpose || '|' || requested_guidance || '|' || cautions FROM orders.nutrition_request_version WHERE tenant_id = @t ORDER BY 1", ("t", t)));

        // (3) 書き出し直しのバイト一致
        var again = await ExportOkAsync(x.S.Tenant, target.Database);
        foreach (var file in NutritionFiles)
            Assert.True(File.ReadAllBytes(Path.Combine(folder, file)).SequenceEqual(File.ReadAllBytes(Path.Combine(again, file))), $"{file} を書き出し直すと、バイト列が元の書き出しと違う");
    }

    [Fact]
    [Trait("Req", "#733-4")]
    [Trait("Hazard", "HZ-308")]
    public async Task Nutrition_RoundTrip_TheEncounterListsTheWorklistAndTheOpenedRequestLookTheSameInTheTarget()
    {
        var x = await SeedNrScenarioAsync();
        var adminUser = x.S.AdminStaff1.User; // 管理者一は医師の職種も持つ（依頼の一覧・管理栄養士の一覧を読める）
        static string Normalize(string body) => WithoutServerNow(WithoutTrace(body));

        var paths = new List<string>();
        foreach (var e in new[] { x.EA, x.EB, x.EC })
            paths.Add($"{Enc}/{e}/nutrition-requests");          // 受付の依頼の一覧（確定・取消・下書き・受け付け）
        paths.Add("/api/nutrition-worklist");                     // 管理栄養士の一覧（受け付けていない依頼・今日受け付けた依頼・取消の印）
        paths.Add($"{Nr}/{x.N1}");                               // 依頼を開く（受け付けの印）
        paths.Add($"{Nr}/{x.N4}");                               // 受け付けた後に取り消した依頼
        var before = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in paths)
            before[path] = Normalize(await BodyOkAsync(x.S.Admin1, path));

        var (target, _) = await RoundTripAsync(x.S.Tenant);
        var (admin, _) = await ReissueAndLoginAsync(target, x.S.Tenant, adminUser.UserId, adminUser.DisplayName);
        foreach (var (path, body) in before)
            Assert.Equal(body, Normalize(await BodyOkAsync(admin, path)));
    }

    [Fact]
    [Trait("Req", "#733-4")]
    [Trait("Hazard", "HZ-308")]
    public async Task Nutrition_RoundTrip_TheAuthorFinalizesTheImportedDraftAndTheDietitianAcceptsOnlyTheCurrentUnacceptedRequest()
    {
        // 状態の移り変わりが取り込み先で続く：取り込んだ下書きを書き手が確定でき、受け付けていない依頼を受け付けられ、
        // 受け付け済み・取り消した依頼は今までどおり 409 で止まる（二重に受け付けない、取り消した依頼を受け付けない。6.9 の4・5）
        var x = await SeedNrScenarioAsync();
        var (target, _) = await RoundTripAsync(x.S.Tenant);
        var browsers = await ReissueStaffAsync(target, x.S, x.S.Setup.PhysicianStaff, x.Dietitian);
        var (doctor, dietitian) = (browsers[0], browsers[1]);

        var revision = int.Parse((await TextsAsync(target.Database, "SELECT revision::text FROM orders.nutrition_request_draft WHERE nutrition_request_id = @n", ("n", Guid.Parse(x.N5)))).Single(), CultureInfo.InvariantCulture);
        var v5 = (string)(await OkJsonAsync(await FinalizeNrAsync(doctor, x.N5, x.P3, x.EC, revision)))["versionId"]!;
        Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM orders.nutrition_request_version WHERE id = @v AND patient_id = @p",
            ("v", Guid.Parse(v5)), ("p", Guid.Parse(x.P3))));

        await OkJsonAsync(await AcceptNrAsync(dietitian, x.N2, x.P2, x.V2));
        Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM orders.nutrition_request_acceptance WHERE nutrition_request_id = @n AND accepted_version_id = @v AND patient_id = @p",
            ("n", Guid.Parse(x.N2)), ("v", Guid.Parse(x.V2)), ("p", Guid.Parse(x.P2))));

        static async Task ConflictAsync(HttpResponseMessage response, string problem)
        {
            using (response)
            {
                var text = await response.Content.ReadAsStringAsync(Ct);
                Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{problem}：{(int)response.StatusCode} {text}");
                Assert.Contains($"urn:zero:problem:{problem}", text, StringComparison.Ordinal);
            }
        }

        await ConflictAsync(await AcceptNrAsync(dietitian, x.N1, x.P1, x.V1), "nutrition-request-already-accepted");
        await ConflictAsync(await AcceptNrAsync(dietitian, x.N3, x.P1, x.V3), "nutrition-request-not-current");
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM orders.nutrition_request_acceptance WHERE nutrition_request_id = @n", ("n", Guid.Parse(x.N3))));
    }

    // ======================= 2. 細工を拒む（受入条件5。20.5 に相当する確かめ。HZ-308） =======================

    [Theory]
    [Trait("Req", "#733-5")]
    [Trait("Hazard", "HZ-308")]
    // (A) 受付・患者・基本情報の版・職員の実在と組み合わせ
    [InlineData("na1_request_and_children_patient_rewritten_together", "reference.patient_mismatch")]
    [InlineData("na2_request_encounter_missing", "reference.missing")]
    [InlineData("na3_version_demographics_version_missing", "reference.missing")]
    [InlineData("na4_version_demographics_recorded_after_finalized", "orders.demographics_after_finalized")]
    [InlineData("na5_request_author_unknown_staff", "reference.missing")]
    [InlineData("na6_acceptance_by_unknown_staff", "reference.missing")]
    [InlineData("na7_acceptance_patient_differs_from_request", "reference.patient_mismatch")]
    [InlineData("na8_acceptance_points_to_a_version_of_another_request", "reference.missing")] // 実装の PR で符号を 20.11 に足した（NQ2）
    // 時点の職種（NQ3）
    [InlineData("nr1_request_created_by_a_clerk", "role.not_held_at_time")]
    [InlineData("nr2_acceptance_by_a_physician_who_is_not_a_dietitian", "role.not_held_at_time")]
    [InlineData("nr3_request_created_while_the_author_did_not_hold_the_role", "role.not_held_at_time")]
    [InlineData("nr4_draft_discarded_while_the_author_did_not_hold_the_role", "role.not_held_at_time")]
    [InlineData("nr5_cancelled_while_the_author_did_not_hold_the_role", "role.not_held_at_time")]
    [InlineData("nr6_accepted_while_the_dietitian_did_not_hold_the_role", "role.not_held_at_time")]
    // (O) 下書き・版・取消・受け付け
    [InlineData("no1_draft_discarded_by_another_doctor", "orders.writer_not_author")]
    [InlineData("no2_open_request_on_a_cancelled_encounter", "orders.nutrition_request_on_cancelled_encounter")] // 実装の PR で符号を 20.11 に足した（NQ2）
    [InlineData("no3_open_draft_on_a_finished_encounter", "orders.open_draft_on_finished_encounter")]
    [InlineData("no4_version_without_draft", "orders.version_without_draft")]
    [InlineData("no5_version_differs_from_draft", "orders.version_differs_from_draft")]
    [InlineData("no6_cancellation_does_not_point_to_the_current_version", "orders.cancellation_not_latest|orders.version_without_draft")]
    [InlineData("no7_draft_discarded_before_last_saved", "orders.time_out_of_order")]
    [InlineData("no8_cancelled_before_the_request_was_created", "orders.time_out_of_order")]
    [InlineData("no9_accepted_before_the_request_was_created", "orders.time_out_of_order")]
    [InlineData("no10_version_finalized_before_the_request_was_created", "orders.time_out_of_order")]
    [InlineData("no11_version_2_added_to_an_uncancelled_request_without_a_draft", "orders.version_without_draft")]
    [InlineData("no12_draft_left_open_while_its_version_exists", "orders.version_without_draft")]
    // (V) 値の形（NQ4）
    [InlineData("nv1_version_purpose_with_control_character", "value.invalid")]
    [InlineData("nv2_draft_cautions_1001_characters", "value.invalid")]
    [InlineData("nv3_cancellation_reason_with_control_character", "value.invalid")]
    // 別の医療機関の ID
    [InlineData("nt1_request_patient_and_encounter_of_another_tenant", "reference.missing")]
    [InlineData("nt2_acceptance_by_a_dietitian_of_another_tenant", "reference.missing")]
    [InlineData("nt3_draft_points_to_a_request_of_another_tenant", "reference.missing")] // 実装の PR で足した（検査の t4 に当たる細工。PR #757 の臨床安全の申し送り）
    public async Task Nutrition_Import_RejectsEachTamperForTheIntendedRule(string tamper, string rule)
    {
        var x = await SeedNrScenarioAsync();
        var folder = await ExportOkAsync(x.S.Tenant);
        var target = await NewTargetAsync();
        var tampered = Clone(folder);
        NrScenario? cx = null;
        if (tamper.StartsWith("nt", StringComparison.Ordinal))
        {
            cx = await SeedNrScenarioAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);
            await ImportOkAsync(target, await ExportOkAsync(cx.S.Tenant));
        }

        var cBefore = cx is null ? null : await NrSnapshotAsync(target.Database, cx.S.Tenant.Id);
        var (files, line, field, values) = Tamper(tamper, x, tampered, cx);

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.True(exit != 0, $"{tamper}：拒まれなかった");
        if (rule.Length == 0)
            Assert.True(output.Contains("規則 ", StringComparison.Ordinal), $"{tamper}：規則の符号を挙げて拒まれなかった（出力：{output}）"); // 符号は設計メモにない（NQ2）
        else
            Assert.True(rule.Split('|').Any(r => output.Contains($"規則 {r} ", StringComparison.Ordinal)), $"{tamper}：規則 {rule} で拒まれなかった（出力：{output}）");
        if (line is not null)
            Assert.True(output.Contains($"{files[0]} の {line} 行目", StringComparison.Ordinal), $"{tamper}：ファイル {files[0]} の行の番号 {line} が出ない（出力：{output}）");
        else
            Assert.True(files.Any(file => output.Contains($"{file} の ", StringComparison.Ordinal)), $"{tamper}：ファイル {string.Join("・", files)} のどれも出ない（出力：{output}）");
        if (field is not null) Assert.True(output.Contains($"項目 {field} ", StringComparison.Ordinal), $"{tamper}：項目 {field} が出ない（出力：{output}）");
        Assert.DoesNotContain("PostgresException", output, StringComparison.Ordinal); // DB の外部キー・CHECK より先に、アプリの確かめが止める（20.8）
        await AssertNothingWrittenAsync(target, x.S.Tenant, tenantCreated: true);
        AssertNoValues(output, x, cx, values);
        if (cx is not null)
            AssertNrSnapshotsEqual(cBefore!, await NrSnapshotAsync(target.Database, cx.S.Tenant.Id), "拒んだ取り込みの後の C");
    }

    /// <summary>細工を当て、(報告されるファイルの候補, 行の番号（決まっていなければ null）, 項目, 出力に出てはならない書き換えた値) を返す。</summary>
    private static (string[] Files, int? Line, string? Field, string[] Values) Tamper(string tamper, NrScenario x, string f, NrScenario? cx)
    {
        var gap = x.RoleGapAt;
        var clerk = x.S.Setup.ClerkStaffId.ToString();
        var physician = x.S.Setup.PhysicianStaff.StaffId.ToString();
        var otherDoctor = x.S.AdminStaff2.StaffId.ToString(); // 医師の職種も持つが、依頼の作成者ではない
        JsonObject RequestOf(string id) => RowsOf(f, RequestFile).Single(r => (string?)r["id"] == id);
        JsonObject DraftOf(string id) => RowsOf(f, DraftFile).Single(r => (string?)r["nutritionRequestId"] == id);

        // 依頼とその子の行（下書き・版・取消・受け付け）の患者・受付を、そろえて書き換える（DB の複合の外部キーは通る形）
        int MoveRequest(string id, string patientId, string? encounterId = null)
        {
            var line = Edit(f, RequestFile, r => (string?)r["id"] == id, r =>
            {
                r["patientId"] = patientId;
                if (encounterId is not null) r["encounterId"] = encounterId;
            });
            foreach (var child in new[] { DraftFile, VersionFile, CancellationFile, AcceptanceFile })
                if (RowsOf(f, child).Any(r => (string?)r["nutritionRequestId"] == id))
                    Edit(f, child, r => (string?)r["nutritionRequestId"] == id, r => r["patientId"] = patientId);
            return line;
        }

        // 依頼の作成者を、子の行もそろえて書き換える（DB の外部キー (依頼, 患者, 作成者) と CHECK を通す形）
        int ReAuthor(string id, string staff)
        {
            var line = Edit(f, RequestFile, r => (string?)r["id"] == id, r => r["author"] = staff);
            Edit(f, DraftFile, r => (string?)r["nutritionRequestId"] == id, r => r["author"] = staff);
            return line;
        }

        switch (tamper)
        {
            case "na1_request_and_children_patient_rewritten_together":
                // N5（p3 の受付 eC の下書き）と子の行の患者を、そろえて p1 にした（受付の患者と違う）
                return ([RequestFile], MoveRequest(x.N5, x.P1), "patientId", []);
            case "na2_request_encounter_missing":
                return ([RequestFile], Edit(f, RequestFile, r => (string?)r["id"] == x.N5, r => r["encounterId"] = Guid.NewGuid().ToString()), "encounterId", []);
            case "na3_version_demographics_version_missing":
                return ([VersionFile], Edit(f, VersionFile, r => (string?)r["id"] == x.V1, r => r["patientDemographicsVersion"] = 99), "patientDemographicsVersion", []);
            case "na4_version_demographics_recorded_after_finalized":
                // N1 の版が、確定の後に記録した p1 の基本情報の版（場面の最後の連絡先の訂正）を指す
                return ([VersionFile], Edit(f, VersionFile, r => (string?)r["id"] == x.V1, r => r["patientDemographicsVersion"] = x.LaterDemographicsVersion), "patientDemographicsVersion", []);
            case "na5_request_author_unknown_staff":
                {
                    var unknown = Guid.NewGuid().ToString();
                    return ([RequestFile], ReAuthor(x.N5, unknown), "author", [unknown]);
                }

            case "na6_acceptance_by_unknown_staff":
                {
                    var unknown = Guid.NewGuid().ToString();
                    return ([AcceptanceFile], Edit(f, AcceptanceFile, r => (string?)r["nutritionRequestId"] == x.N1, r => r["acceptedBy"] = unknown), "acceptedBy", [unknown]);
                }

            case "na7_acceptance_patient_differs_from_request":
                // N1（p1）の受け付けの患者を p2 にした（受け付けた版は p1 の版のまま。DB の複合の外部キーでも止まるが、アプリが先に止める）
                return ([AcceptanceFile], Edit(f, AcceptanceFile, r => (string?)r["nutritionRequestId"] == x.N1, r => r["patientId"] = x.P2), "patientId", []);
            case "na8_acceptance_points_to_a_version_of_another_request":
                // N1 の受け付けが、同じ患者 p1 の別の依頼 N3 の版を指す（DB の外部キー (版, 依頼) でも止まる。符号は設計メモにない）
                return ([AcceptanceFile], Edit(f, AcceptanceFile, r => (string?)r["nutritionRequestId"] == x.N1, r => r["acceptedVersionId"] = x.V3), null, []);

            case "nr1_request_created_by_a_clerk":
                // N5（下書き）の作成者を、下書きもそろえて医事職員にした（order.nutrition_request.confirm を持たない）
                return ([RequestFile], ReAuthor(x.N5, clerk), "author", []);
            case "nr2_acceptance_by_a_physician_who_is_not_a_dietitian":
                // N1 の受け付けを医師がしたことにした（医師は record.nutrition.write を持たない。見るだけ）
                return ([AcceptanceFile], Edit(f, AcceptanceFile, r => (string?)r["nutritionRequestId"] == x.N1, r => r["acceptedBy"] = physician), "acceptedBy", []);
            case "nr3_request_created_while_the_author_did_not_hold_the_role":
                return ([RequestFile], Edit(f, RequestFile, r => (string?)r["id"] == x.N5, r => r["createdAt"] = gap), "author", []);
            case "nr4_draft_discarded_while_the_author_did_not_hold_the_role":
                return ([DraftFile], Edit(f, DraftFile, r => (string?)r["nutritionRequestId"] == x.N6, r => r["discardedAt"] = gap), "discardedBy", []);
            case "nr5_cancelled_while_the_author_did_not_hold_the_role":
                return ([CancellationFile], Edit(f, CancellationFile, r => (string?)r["nutritionRequestId"] == x.N3, r => r["cancelledAt"] = gap), "cancelledBy", []);
            case "nr6_accepted_while_the_dietitian_did_not_hold_the_role":
                return ([AcceptanceFile], Edit(f, AcceptanceFile, r => (string?)r["nutritionRequestId"] == x.N1, r => r["acceptedAt"] = gap), "acceptedBy", []);

            case "no1_draft_discarded_by_another_doctor":
                return ([DraftFile], Edit(f, DraftFile, r => (string?)r["nutritionRequestId"] == x.N6, r => r["discardedBy"] = otherDoctor), "discardedBy", []);
            case "no2_open_request_on_a_cancelled_encounter":
                // N5（開いた下書き）を、患者もそろえて p2 の取り消した受付に移した（依頼のある受付は取り消せない。6.5）
                return ([RequestFile], MoveRequest(x.N5, x.P2, x.S.EncounterIds[4]), null, []);
            case "no3_open_draft_on_a_finished_encounter":
                // N5（開いた下書き）を、患者もそろえて p1 の診察終了の受付に移した
                MoveRequest(x.N5, x.P1, x.S.EncounterIds[0]);
                return ([DraftFile, RequestFile], null, null, []);
            case "no4_version_without_draft":
                Rewrite(f, DraftFile, rows => rows.Where(r => (string?)r["nutritionRequestId"] != x.N2).ToList());
                return ([VersionFile, DraftFile], null, null, []);
            case "no5_version_differs_from_draft":
                // N1 の版の目的を、下書きの最後の文字と違う文字にした（目的は空でなく、入口の検査は通る）
                return ([VersionFile], Edit(f, VersionFile, r => (string?)r["id"] == x.V1, r => r["purpose"] = "架空の依頼の目的（書き換え）"), null, ["架空の依頼の目的（書き換え）"]);
            case "no6_cancellation_does_not_point_to_the_current_version":
                {
                    // N3 に版2（版1を置き換える訂正の版。DB の CHECK は通る形）を足し、取消は版1を指したまま
                    var v1 = RowsOf(f, VersionFile).Single(r => (string?)r["id"] == x.V3);
                    var v2Id = Guid.NewGuid().ToString();
                    Rewrite(f, VersionFile, rows =>
                    {
                        var v2 = v1.DeepClone().AsObject();
                        v2["id"] = v2Id;
                        v2["versionNumber"] = 2;
                        v2["supersedesVersionId"] = x.V3;
                        v2["correctionReason"] = "架空の訂正の理由";
                        v2["finalizeRequestId"] = Guid.NewGuid().ToString();
                        v2["finalizedAt"] = Shift(v1["finalizedAt"], 10);
                        rows.Add(v2);
                        return rows;
                    });
                    return ([CancellationFile, VersionFile], null, null, [v2Id]);
                }

            case "no7_draft_discarded_before_last_saved":
                {
                    var saved = DraftOf(x.N6)["lastDraftedAt"];
                    return ([DraftFile], Edit(f, DraftFile, r => (string?)r["nutritionRequestId"] == x.N6, r => r["discardedAt"] = Shift(saved, -10)), "discardedAt", []);
                }

            case "no8_cancelled_before_the_request_was_created":
                {
                    var created = RequestOf(x.N3)["createdAt"];
                    return ([CancellationFile], Edit(f, CancellationFile, r => (string?)r["nutritionRequestId"] == x.N3, r => r["cancelledAt"] = Shift(created, -10)), "cancelledAt", []);
                }

            case "no9_accepted_before_the_request_was_created":
                {
                    var created = RequestOf(x.N1)["createdAt"];
                    return ([AcceptanceFile], Edit(f, AcceptanceFile, r => (string?)r["nutritionRequestId"] == x.N1, r => r["acceptedAt"] = Shift(created, -10)), "acceptedAt", []);
                }

            case "no10_version_finalized_before_the_request_was_created":
                {
                    var created = RequestOf(x.N2)["createdAt"];
                    return ([VersionFile], Edit(f, VersionFile, r => (string?)r["id"] == x.V2, r => r["finalizedAt"] = Shift(created, -10)), "finalizedAt", []);
                }

            case "no11_version_2_added_to_an_uncancelled_request_without_a_draft":
                {
                    // 取り消していない N2（確定・受け付けていない）に、版1を置き換える版2（訂正の版の形。DB の CHECK・外部キーは通る形）を足し、取消は足さない。
                    // 依頼には訂正の流れがなく（lab-orders-and-nutrition-requests.md 3.5）、下書きは CHECK (version_number = 1) なので、版2を指す下書きはありえない。
                    // 入れば取り込み先で版2が「今の確定版」になり、医師が確定していない目的が管理栄養士の一覧と依頼を開いた画面に出る（HZ-304 の依頼版。no6 は取り消した依頼だけ）
                    var v1 = RowsOf(f, VersionFile).Single(r => (string?)r["id"] == x.V2);
                    var v2Id = Guid.NewGuid().ToString();
                    const string purpose = "架空の依頼の目的（確定していない版2）";
                    var line = 0;
                    Rewrite(f, VersionFile, rows =>
                    {
                        var v2 = v1.DeepClone().AsObject();
                        v2["id"] = v2Id;
                        v2["versionNumber"] = 2;
                        v2["supersedesVersionId"] = x.V2;
                        v2["correctionReason"] = "架空の訂正の理由";
                        v2["purpose"] = purpose;
                        v2["finalizeRequestId"] = Guid.NewGuid().ToString();
                        v2["finalizedAt"] = Shift(v1["finalizedAt"], 10);
                        rows.Add(v2);
                        line = rows.Count;
                        return rows;
                    });
                    return ([VersionFile], line, null, [v2Id, purpose]);
                }

            case "no12_draft_left_open_while_its_version_exists":
                // N2 の版はそのままで、その版を指す下書きの finalizedVersionId を空にした（開いた下書きのまま。受付 eB は診察終了でない）。
                // 下書きの行があるかだけを見る実装を落とす（no4 は下書きの行を消す形だけ）。入れば、確定済みとして一覧に出る依頼に開いた下書きが残る
                Edit(f, DraftFile, r => (string?)r["nutritionRequestId"] == x.N2, r => r["finalizedVersionId"] = null);
                return ([VersionFile, DraftFile], null, null, []);

            case "nv1_version_purpose_with_control_character":
                {
                    // 版と下書きの両方に同じ文字を入れる（下書きとの食い違いでなく、値の形で拒まれる）
                    var purpose = "架空の依頼の目的\u0007ベル";
                    var line = Edit(f, VersionFile, r => (string?)r["id"] == x.V2, r => r["purpose"] = purpose);
                    Edit(f, DraftFile, r => (string?)r["nutritionRequestId"] == x.N2, r => r["purpose"] = purpose);
                    return ([VersionFile, DraftFile], null, "purpose", [purpose]);
                }

            case "nv2_draft_cautions_1001_characters":
                {
                    var cautions = string.Concat(Enumerable.Repeat("注", 1001));
                    return ([DraftFile], Edit(f, DraftFile, r => (string?)r["nutritionRequestId"] == x.N5, r => r["cautions"] = cautions), "cautions", [cautions[..20]]);
                }

            case "nv3_cancellation_reason_with_control_character":
                {
                    var reason = "架空の取消の理由\u001B書き換え";
                    return ([CancellationFile], Edit(f, CancellationFile, r => (string?)r["nutritionRequestId"] == x.N4, r => r["reason"] = reason), "reason", [reason]);
                }

            case "nt1_request_patient_and_encounter_of_another_tenant":
                // N5 と子の行を、C の p3 と C の受付 eC に移した（C は取り込み先にいる。A の取り込みからは見えない）
                return ([RequestFile], MoveRequest(x.N5, cx!.P3, cx.EC), null, []);
            case "nt2_acceptance_by_a_dietitian_of_another_tenant":
                return ([AcceptanceFile], Edit(f, AcceptanceFile, r => (string?)r["nutritionRequestId"] == x.N1, r => r["acceptedBy"] = cx!.Dietitian.StaffId.ToString()), "acceptedBy", []);
            case "nt3_draft_points_to_a_request_of_another_tenant":
                // N5 の下書きが、取り込み先にいる C の依頼 N5（同じ患者 C の p3）を指す。DB の外部キーは tenant_id を含むので止まるが、アプリが先に止める
                return ([DraftFile], Edit(f, DraftFile, r => (string?)r["nutritionRequestId"] == x.N5, r =>
                {
                    r["nutritionRequestId"] = cx!.N5;
                    r["patientId"] = cx.P3;
                }), "nutritionRequestId", []);
            default:
                throw new ArgumentOutOfRangeException(nameof(tamper), tamper, null);
        }
    }

    // ======================= 3. DB の守り（20.9 の5 に相当） =======================

    [Fact]
    [Trait("Req", "#733-5")]
    [Trait("Hazard", "HZ-308")]
    public async Task Nutrition_Database_InTheImportedTenantForeignKeysStillRefuseAnAcceptanceOfAnotherPatientOrAnotherRequestsVersion()
    {
        // 取り込み先の医療機関で、別の患者の受け付け・別の依頼の版を指す受け付け・別の依頼の版を指す取消を所有者の接続で直接入れると、DB の外部キーが拒む
        var x = await SeedNrScenarioAsync();
        var (target, _) = await RoundTripAsync(x.S.Tenant);
        var t = x.S.Tenant.Id;

        async Task RefusedAsync(string sql, params (string, object)[] parameters)
        {
            await using var connection = new NpgsqlConnection(target.Database.OwnerConnectionString);
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
            {
                set.Parameters.AddWithValue("t", t.ToString());
                await set.ExecuteScalarAsync(Ct);
            }

            await using var command = new NpgsqlCommand(sql, connection, tx);
            command.Parameters.AddWithValue("t", t);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
            await Assert.ThrowsAsync<PostgresException>(async () => await command.ExecuteNonQueryAsync(Ct));
        }

        const string InsertAcceptance = """
            INSERT INTO orders.nutrition_request_acceptance (tenant_id, nutrition_request_id, patient_id, accepted_version_id, accepted_by, accepted_at, accept_request_id)
            VALUES (@t, @n, @p, @v, @s, now(), gen_random_uuid())
            """;
        // N2（p2）を p1 として受け付ける
        await RefusedAsync(InsertAcceptance, ("n", Guid.Parse(x.N2)), ("p", Guid.Parse(x.P1)), ("v", Guid.Parse(x.V2)), ("s", x.Dietitian.StaffId));
        // N2 の受け付けが、p2 の別の依頼 N4 の版を指す
        await RefusedAsync(InsertAcceptance, ("n", Guid.Parse(x.N2)), ("p", Guid.Parse(x.P2)), ("v", Guid.Parse(x.V4)), ("s", x.Dietitian.StaffId));
        // N2 の取消が、別の依頼 N4 の版を指す
        await RefusedAsync("""
            INSERT INTO orders.nutrition_request_cancellation (tenant_id, nutrition_request_id, patient_id, author, cancelled_version_id, cancelled_version_number, cause, reason, cancelled_by, cancelled_at, cancel_request_id)
            VALUES (@t, @n, @p, @a, @v, 1, 'mixup', '試験の理由', @a, now(), gen_random_uuid())
            """, ("n", Guid.Parse(x.N2)), ("p", Guid.Parse(x.P2)), ("a", x.S.Setup.PhysicianStaff.StaffId), ("v", Guid.Parse(x.V4)));
    }

    // ======================= 4. 医療機関の分離（20.9 の6 に相当。HZ-302） =======================

    [Fact]
    [Trait("Req", "#733-5")]
    [Trait("Hazard", "HZ-302")]
    [Trait("Hazard", "HZ-308")]
    public async Task Nutrition_Export_ContainsNoRequestRowOfOtherTenantAndImportDoesNotTouchOtherTenants()
    {
        var a = await SeedNrScenarioAsync();
        var b = await SeedNrScenarioAsync("kakuu-02", "架空第二クリニック", MarkerB, 20);
        var folder = await ExportOkAsync(a.S.Tenant);

        var raw = RawOf(folder);
        foreach (var id in new[] { b.N1, b.N2, b.N3, b.N4, b.N5, b.N6, b.V1, b.V2, b.V3, b.V4, b.P1, b.P2, b.P3, b.Dietitian.StaffId.ToString() })
            Assert.DoesNotContain(id, raw, StringComparison.Ordinal);
        Assert.DoesNotContain(MarkerB, raw, StringComparison.Ordinal);
        foreach (var (table, file) in NutritionTables.Zip(NutritionFiles))
            Assert.Equal(await CountAsync(Root.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", a.S.Tenant.Id)), RowsOf(folder, file).Count);

        // B の入った DB に A を取り込んでも、B の依頼の行は変わらない
        var target = await NewTargetAsync();
        await ImportOkAsync(target, await ExportOkAsync(b.S.Tenant));
        var bBefore = await NrSnapshotAsync(target.Database, b.S.Tenant.Id);
        await ImportOkAsync(target, folder);
        AssertNrSnapshotsEqual(bBefore, await NrSnapshotAsync(target.Database, b.S.Tenant.Id), "A を取り込んだ後の B");
        AssertNrSnapshotsEqual(await NrSnapshotAsync(Root.Database, a.S.Tenant.Id), await NrSnapshotAsync(target.Database, a.S.Tenant.Id), "取り込み先の A");
    }

    // ======================= 5. 古い版（受入条件6。20.6。NQ5） =======================

    [Fact]
    [Trait("Req", "#733-6")]
    [Trait("Hazard", "HZ-310")]
    public async Task Nutrition_Import_AnOldFormatExportIsReadAsWithoutRequestsAndAnOldFormatExportWithRequestFilesIsRefused()
    {
        var x = await SeedNrScenarioAsync();
        var folder = await ExportOkAsync(x.S.Tenant);

        // (i) 古い版（検査も依頼も範囲の外だった版）の書き出しは、依頼0件で取り込める
        var old = Clone(folder);
        Issue733LabExportTests.MakeVersionWithoutLab(old);
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, old);
        Assert.True(exit == 0, $"古い版の書き出しが取り込めない：{output}");
        foreach (var table in NutritionTables)
            Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", x.S.Tenant.Id)));
        // 依頼が欠けることを、検査の知らせと別の知らせで名指しする（実装の PR で 20.11 に決めた。NQ5。PR #757 の臨床安全の申し送り。HZ-512）
        Assert.True(output.Contains("orders.nutrition_request が規則 orders.nutrition_request_not_in_export に当たります", StringComparison.Ordinal),
            $"「栄養指導の依頼は書き出しにない」の知らせが出ない（20.11）：{output}");
        AssertNoValues(output, x, null, []);

        // (ii) 古い版を名乗り、検査のファイルは除いたが依頼のファイルを持つ書き出しは拒む（何も書かない）
        var lying = Clone(old);
        foreach (var file in NutritionFiles)
            File.Copy(Path.Combine(folder, file), Path.Combine(lying, file), overwrite: true);
        RewriteManifest(lying, m =>
        {
            var files = m["files"]!.AsArray();
            foreach (var entry in ManifestOf(folder)["files"]!.AsArray().Where(e => NutritionFiles.Contains((string?)e!["path"])))
                if (!files.Any(e => (string?)e!["path"] == (string?)entry!["path"]))
                    files.Add(entry!.DeepClone());
        });
        var refused = await NewTargetAsync();
        var (refusedExit, refusedOutput) = await ImportAsync(refused, lying);
        Assert.True(refusedExit != 0, "古い版を名乗って依頼のファイルを持つ書き出しが取り込まれた");
        await AssertNothingWrittenAsync(refused, x.S.Tenant, tenantCreated: false);
        AssertNoValues(refusedOutput, x, null, []);
    }

    // ======================= 6. 乱数で操作の順番を入れ替えても成り立つ（design-and-verification.md の3.5） =======================

    [Theory]
    [Trait("Req", "#733-5")]
    [Trait("Hazard", "HZ-308")]
    [InlineData(7371)]
    [InlineData(7372)]
    public async Task Nutrition_RoundTrip_RandomOperationOrderNeverMovesARequestVersionCancellationOrAcceptanceToAnotherPatient(int seed)
    {
        var random = new Random(seed);
        var trail = new List<string>();
        string Trail() => $"種 {seed}、操作 {string.Join(",", trail)}";

        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var db = Root.Database;
        var t = s.Tenant.Id;
        var doc = s.Setup.Physician;
        var dietitian = await CreateStaffAsync(s.Tenant, "test-user-21", "架空 栄養士", Role.Dietitian);
        var diet = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await diet.LoginAsync(dietitian.User, Clock.GetUtcNow())).StatusCode);
        var patients = new[] { s.PatientIds[0], s.PatientIds[1] };
        var encounters = new Dictionary<string, string>();
        foreach (var p in patients) encounters[p] = await NewEncounterAsync(s.Setup, p, s);
        var finalized = new List<(string Id, string Version, string Patient)>();
        var accepted = new HashSet<string>();
        var cancelled = new HashSet<string>();

        for (var step = 0; step < 12; step++)
        {
            var p = patients[random.Next(patients.Length)];
            switch (random.Next(3))
            {
                case 0:
                    {
                        var (id, version) = await FinalizedNrAsync(doc, encounters[p], p, $"架空の依頼の目的 {step}");
                        finalized.Add((id, version, p));
                        trail.Add($"依頼({Array.IndexOf(patients, p)})");
                        break;
                    }

                case 1 when finalized.Count > 0:
                    {
                        var (id, version, owner) = finalized[random.Next(finalized.Count)];
                        if (accepted.Contains(id) || cancelled.Contains(id)) break;
                        await OkJsonAsync(await AcceptNrAsync(diet, id, owner, version));
                        accepted.Add(id);
                        trail.Add($"受け付け({finalized.FindIndex(n => n.Id == id)})");
                        break;
                    }

                case 2 when finalized.Count > 0:
                    {
                        var (id, version, owner) = finalized[random.Next(finalized.Count)];
                        if (cancelled.Contains(id)) break;
                        await CancelNrAsync(doc, id, owner, encounters[owner], version, "試験の取消");
                        cancelled.Add(id);
                        trail.Add($"取消({finalized.FindIndex(n => n.Id == id)})");
                        break;
                    }
            }
        }

        var original = await NrSnapshotAsync(db, t);
        var (target, _) = await RoundTripAsync(s.Tenant);
        AssertNrSnapshotsEqual(original, await NrSnapshotAsync(target.Database, t), Trail());

        // 取り込み先のどの版・取消・受け付けも、依頼の患者と同じ患者で、受け付けた版は同じ依頼の版。依頼の患者は受付の患者と同じ
        Assert.True(await CountAsync(target.Database, """
            SELECT count(*) FROM orders.nutrition_request n
            WHERE n.tenant_id = @t AND (
                EXISTS (SELECT 1 FROM orders.nutrition_request_version v WHERE v.nutrition_request_id = n.id AND v.patient_id <> n.patient_id)
                OR EXISTS (SELECT 1 FROM orders.nutrition_request_cancellation c WHERE c.nutrition_request_id = n.id AND c.patient_id <> n.patient_id)
                OR EXISTS (SELECT 1 FROM orders.nutrition_request_acceptance a JOIN orders.nutrition_request_version v ON v.id = a.accepted_version_id
                           WHERE a.nutrition_request_id = n.id AND (a.patient_id <> n.patient_id OR v.nutrition_request_id <> n.id))
                OR EXISTS (SELECT 1 FROM reception.encounter e WHERE e.id = n.encounter_id AND e.patient_id <> n.patient_id))
            """, ("t", t)) == 0, $"別の患者・別の依頼に結び付いた依頼の行がある：{Trail()}");
    }
}
