using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 検査結果の取り込みと照合の画面に要る API の追加と、閲覧の監査・値の返し方の直し（#1092、リスクA）の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた。
/// 設計は docs/specs/lab-results-import.md の 13.13（A1〜A7）・7節・8節、確かめは 13.12 の LI-V11・LI-V15。Orders の型は参照せず、HTTP の形と DB の表だけを使う。
///
/// 設計メモが名前・形を決めていない点は、既にある口の名前にそろえて推測した。食い違えば、設計メモかこのファイルのどちらかを直す（合わせ込みはこのファイルだけで済むようにした）：
/// W1 A1 の件数の口は、13.13 の案のとおり GET /api/lab-reports/unmatched/count。応答は totalCount・urgentCount の2つだけ。
/// W2 A2 の結び付けの患者は links[].patient { patientId・patientNumber・name・nameKana・birthDate・age・sex }（7.4 の patient と同じ名前）、
///    指示は links[].order { labOrderId・serviceDate・author{staffId,displayName}・testNames[] }（7.4 の orders[] と同じ名前。指示なしは null）。
///    自分の操作かは links[].byMe（結び付け）と links[].unlink.byMe（取消）。
/// W3 A3 の印は、患者の検索と同じ age・hasSameKana・hasActiveIdentityLink を 7.4 の patient に足す。
/// W4 A4 の監査の対象の種類は 8節のとおり lab_report、target_id は報告の ID。
/// W5 A5 の項目の名前の並びは itemNames（13.13 の案。7.3 と同じ文字の配列）。
/// W6 A6 は POST /api/lab-reports/search、本文 { accessionNo }。13.13 の案は GET の問い合わせの文字だが「案」で、#1092 への PM の申し送り（PR #1091 のセキュリティ R3）が
///    「受付番号を URL に入れず POST の本文で受ける」としているので、それに合わせた（患者の検索 POST /api/patients/search と同じ形）。
///    応答は items[]（reportId・sourceName・collectedOn・linked）。見つからなければ 200 で空の並び。
/// W7 A7 の拒否の行は、13.3 の「同じ並びに出す」に合わせ、7.1 の items に新しい順で混ざる。拒否の行は code を持つことで見分け、
///    rejectedAt・rejectedBy{staffId,displayName}・code・line・field・accessionNo を持つ（行・欄・受付番号がなければ null か項目なし）。
///    取り込みの行の訂正の件数は correctedReportCount（7.2 の応答と同じ名前）。
/// W8 A7 の「前に取り込んだ職員の名前」は、7.2 の 200 の importedBy を 7.1 と同じ { staffId, displayName } にする。
/// </summary>
public abstract class Issue1092LabReadsTestBase : Issue534LabReviewTestBase
{
    protected const string CountApi = Reports + "/unmatched/count";
    protected const string LookupApi = Reports + "/search";
    protected const string UnlinkedViewed = "lab_report.unlinked_viewed";

    /// <summary>試験の準備で作る職員の表示名（<see cref="Reception.ReceptionTestBase.SetUpReceptionAsync"/>・StaffOfAsync の名前）。</summary>
    protected const string ClerkName = "架空 事務一";
    protected const string DoctorAName = "架空 医師一";

    /// <summary>13.13 の A5 が「返さない欄」に挙げた名前と、応答に入れない3つの並べ。</summary>
    protected static readonly string[] WithheldFields =
    [
        "resultId", "value", "valueText", "valueNumeric", "valueKind", "unit", "referenceLow", "referenceHigh", "referenceText", "labFlag", "referenceComparison",
    ];

    protected static readonly string[] WithheldLists = ["items", "results", "history"];

    /// <summary>患者を見分ける情報の期待値（ZERO の患者の今の版）。</summary>
    protected sealed record Known(string Id, string Number, string Name, string Kana, string Birth, string Sex);

    /// <summary>
    /// #534 の準備に、P1・P1'（P2）と氏名・カナ・生年月日・性別・患者番号がすべて違う P3（試験　花子）と、P3 の10日前の受付の指示（医師B が指示）を足したもの。
    /// P1 は氏名の漢字と電話番号を直してあり、今の版が、指示・取り込みのときの版とずれている。
    /// </summary>
    protected sealed record World(LvCtx V, Known P1, Known P2, Known P3, string O3, string O3Date, TestStaff NurseStaff)
    {
        public LrCtx C => V.C;
        public TestTenant Tenant => V.S.Tenant;
        public Browser Clerk => V.S.Clerk;
        public Browser Nurse => V.Nurse;
        public Browser DoctorA => V.DoctorA;
        public Browser DoctorB => V.DoctorB;
        public Browser Dietitian => V.Dietitian;
        public Browser Admin => V.Admin;
        public Known Of(string patientId) => new[] { P1, P2, P3 }.Single(p => p.Id == patientId);
    }

    protected static JsonObject Hanako() => new()
    {
        ["name"] = "試験　花子",
        ["nameKana"] = "シケン　ハナコ",
        ["birthDate"] = "1975-05-23",
        ["sex"] = "female",
        ["postalCode"] = "1000001",
        ["address"] = "架空県架空市4-5-6",
        ["phone"] = "000-0000-0303",
        ["duplicateDecision"] = null,
    };

    protected async Task<World> WorldAsync(string tenantCode = "kakuu-01", string tenantName = "架空第一クリニック")
    {
        var c = await LrSetupAsync(tenantCode, tenantName);
        var (doctorB, doctorBStaff) = await StaffOfAsync(c.S.Tenant, Role.Physician, 41);
        var (nurse, nurseStaff) = await StaffOfAsync(c.S.Tenant, Role.Nurse, 42);
        var (dietitian, _) = await StaffOfAsync(c.S.Tenant, Role.Dietitian, 43);
        var (admin, adminStaff) = await StaffOfAsync(c.S.Tenant, Role.Admin, 44);
        var v = new LvCtx(c, doctorB, doctorBStaff, nurse, dietitian, admin, adminStaff);

        var p3 = await RegisterOkAsync(c.S.Clerk, Hanako());
        var e3 = await CreateOkAsync(c.S.Clerk, CreateBody(p3.Id, c.S));
        await ShiftServiceDateAsync(e3, -10); // 指示の診療日を、取り込む日・ほかの指示の診療日と違う日にする
        var (o3, _) = await FinalizedLabAsync(c.S with { Physician = doctorB, PhysicianStaff = doctorBStaff }, c.M, p3.Id, e3);
        var o3Date = (string)(await ScalarAdminAsync("SELECT service_date::text FROM reception.encounter WHERE id = @e", ("e", Guid.Parse(e3))))!;

        var opened = await OpenAsync(c.S.Clerk, c.P1);
        Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(c.S.Clerk, c.P1, opened, name: "架空　太朗", phone: "000-0000-8888", reason: "氏名の漢字の訂正")).StatusCode);

        return new World(v,
            new Known(c.P1, c.N1, "架空　太朗", "カクウ　タロウ", "1980-04-02", "male"),
            new Known(c.P2, c.N2, "架空　太郎", "カクウ　タロウ", "1980-04-03", "male"),
            new Known(p3.Id, p3.Number, "試験　花子", "シケン　ハナコ", "1975-05-23", "female"),
            o3, o3Date, nurseStaff);
    }

    // ---------- 報告を作る ----------

    /// <summary>
    /// 値の返し方を確かめる3項目の行：基準範囲の上（HbA1c）・下（カリウム。緊急の印）・文字の値（尿蛋白。異常の印）。
    /// 値は、日付・番号・版と重ならない形にする。
    /// </summary>
    protected static string[] ThreeItems(LrCtx c, string accession, string hba1c = "9.87", bool viaOrder = true) =>
    [
        R(accession, viaOrder ? c.O1 : "", viaOrder ? c.N1 : "", c.Today, item: "HBA1C", itemName: "HbA1c", value: hba1c, unit: "%", low: "4.61", high: "6.23", flag: "H"),
        R(accession, viaOrder ? c.O1 : "", viaOrder ? c.N1 : "", c.Today, item: "KALIUM", itemName: "カリウム", value: "2.43", unit: "mEq/L", low: "3.61", high: "4.83", flag: "LL"),
        R(accession, viaOrder ? c.O1 : "", viaOrder ? c.N1 : "", c.Today, item: "UPRO", itemName: "尿蛋白", kind: "T", value: "陽性の疑い", unit: "", low: "", high: "", refText: "陰性であること", flag: "A"),
    ];

    protected static readonly string[] ThreeItemNames = ["HbA1c", "カリウム", "尿蛋白"];

    /// <summary>応答のどこにも出てはならない値・単位・基準範囲の文字（訂正の前後の値を含む）。</summary>
    protected static readonly string[] ThreeItemSecrets = ["9.87", "10.21", "2.43", "陽性の疑い", "陰性であること", "mEq/L", "4.61", "6.23", "3.61", "4.83"];

    /// <summary>どの患者にも結び付いていない報告（指示の番号・患者番号なし。結果の側は P1 本人の値）を1件作る。</summary>
    protected async Task<string> NeverLinkedAsync(World w, string accession)
    {
        var body = await ImportOkAsync(w.Clerk, Batch(ThreeItems(w.C, accession, viaOrder: false)));
        Assert.Equal(1, (int)body["unmatchedCount"]!);
        return await ReportIdAsync(w.C, accession);
    }

    /// <summary>手で結び付ける（指示なしなら確認する医師は医師A）。理由は、違いがあってもなくても通るように必ず付ける。</summary>
    protected static async Task LinkToAsync(World w, Browser by, string reportId, Known patient, int linkNo, string? labOrderId = null, string reason = "架空の検査会社に電話で確かめた") =>
        AssertSuccess(await LinkSeeingUnlinksAsync(by, reportId, patient.Id, await DemographicsVersionOfAsync(w.Clerk, patient.Id), linkNo, labOrderId,
            labOrderId is null ? w.C.S.PhysicianStaff.StaffId : null, reason));

    // ---------- 監査 ----------

    /// <summary>その患者の閲覧の記録（今日の受付あり・なしの両方の符号。成功だけ）の数。null なら医療機関の全部。</summary>
    protected async Task<long> ViewsAsync(World w, string? patientId = null) =>
        await CountAuditAsync(w.Tenant, "patient.viewed", patientId, "succeeded") + await CountAuditAsync(w.Tenant, "patient.viewed_without_appointment", patientId, "succeeded");

    protected Task<long> UnlinkedViewsAsync(TestTenant tenant) => CountAuditAsync(tenant, UnlinkedViewed, null);

    protected Task<long> AuditRowsAsync(TestTenant tenant) =>
        CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit'", ("t", tenant.Id));

    // ---------- 応答を読む ----------

    protected static JsonNode LinkOf(JsonNode detail, int linkNo) => Items(detail, "links").Single(l => (int)l["linkNo"]! == linkNo);

    /// <summary>応答の JSON の中の、すべての項目の名前。</summary>
    protected static HashSet<string> PropertyNames(JsonNode? node)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        void Walk(JsonNode? n)
        {
            if (n is JsonObject o)
            {
                foreach (var (key, child) in o)
                {
                    names.Add(key);
                    Walk(child);
                }
            }
            else if (n is JsonArray a)
            {
                foreach (var child in a) Walk(child);
            }
        }

        Walk(node);
        return names;
    }

    /// <summary>
    /// 応答の JSON の中の、すべての値の文字（数は届いた文字のまま）。ID（UUID）と時刻は外す：16進や秒の小数が、確かめたい値と偶然に重なるため（#628・#726）。
    /// </summary>
    protected static List<string> LeafTexts(JsonNode? node)
    {
        var leaves = new List<string>();
        void Walk(JsonNode? n)
        {
            switch (n)
            {
                case JsonObject o:
                    foreach (var (_, child) in o) Walk(child);
                    break;
                case JsonArray a:
                    foreach (var child in a) Walk(child);
                    break;
                case JsonValue value:
                    var text = value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : value.ToJsonString();
                    var isTime = text.Length > 10 && text.Contains('T', StringComparison.Ordinal) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, out _);
                    if (!Guid.TryParse(text, out _) && !isTime) leaves.Add(text);
                    break;
            }
        }

        Walk(node);
        return leaves;
    }

    /// <summary>応答の本文に、渡した文字（患者の情報・値）がどの値としても部分としても出ていないこと。落ちたときに値そのものは出さず、何番目かを出す。</summary>
    protected static void AssertNoneAppears(string raw, params string[] fragments)
    {
        var leaves = LeafTexts(JsonNode.Parse(raw)).Select(IdentifierNoise.StripTimingFractions).ToArray(); // 時刻の小数部に当たらないように（#1225）
        for (var i = 0; i < fragments.Length; i++)
        {
            Assert.False(leaves.Any(l => l.Contains(fragments[i], StringComparison.OrdinalIgnoreCase)), $"出てはならない文字（{i + 1} 番目）が応答にある");
        }
    }

    protected static async Task<string> OkRawAsync(Task<HttpResponseMessage> send, string where)
    {
        var response = await send;
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{where}：{(int)response.StatusCode}");
        return await response.Content.ReadAsStringAsync(Ct);
    }

    /// <summary>患者を見分ける情報が、期待した患者の今の版と、項目ごとに同じこと（年齢はサーバーの今日で数える）。</summary>
    protected void AssertIdentity(JsonNode? patient, Known expected, string where)
    {
        Assert.True(patient is not null, $"{where}：患者の情報がない");
        Assert.Equal(expected.Number, (string?)patient!["patientNumber"]);
        Assert.Equal(expected.Name, (string?)patient["name"]);
        Assert.Equal(expected.Kana, (string?)patient["nameKana"]);
        Assert.Equal(expected.Birth, (string?)patient["birthDate"]);
        Assert.Equal(AgeOn(DateOnly.ParseExact(expected.Birth, "yyyy-MM-dd", CultureInfo.InvariantCulture), ServerClockTokyoToday()), (int?)patient["age"]);
        Assert.Equal(expected.Sex, (string?)patient["sex"]);
    }

    /// <summary>13.13 の A5：値の並べも、欄の名前も、確認で見た値の並びも、応答のどこにもなく、項目の名前の並びと valuesWithheld = true がある。</summary>
    protected static void AssertValuesWithheld(string raw, IEnumerable<string> itemNames, IEnumerable<string> resultIds, string where, params string[] secrets)
    {
        var json = JsonNode.Parse(raw)!;
        var names = PropertyNames(json);
        foreach (var field in WithheldFields.Concat(WithheldLists)) Assert.False(names.Contains(field), $"{where}：値の欄 {field} が応答にある");
        foreach (var id in resultIds) Assert.False(raw.Contains(id, StringComparison.OrdinalIgnoreCase), $"{where}：値の ID が応答にある");
        AssertNoneAppears(raw, secrets);
        Assert.True((bool?)json["valuesWithheld"], $"{where}：valuesWithheld が真でない");
        Assert.Equal(itemNames.Order(StringComparer.Ordinal), json["itemNames"]!.AsArray().Select(n => (string)n!).Order(StringComparer.Ordinal));
    }

    /// <summary>値を読める職員の応答：値の並べ3つがあり、valuesWithheld = false がある（項目が無いのを偽とみなさない）。</summary>
    protected static void AssertValuesReturned(string raw, int currentItems, string where)
    {
        var json = JsonNode.Parse(raw)!;
        Assert.True((bool?)json["valuesWithheld"] == false, $"{where}：valuesWithheld が偽でない");
        Assert.Equal(currentItems, Items(json).Length);
        Assert.Equal(currentItems, Items(json, "results").Length);
        Assert.True(Items(json, "history").Length >= currentItems, $"{where}：版の履歴がない");
    }

    protected async Task<string[]> AllResultIdsAsync(string reportId) =>
        ((string?)await ScalarAdminAsync("SELECT string_agg(id::text, ',') FROM orders.lab_result WHERE report_id = @r", ("r", Guid.Parse(reportId))) ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries);

    // ---------- A1・A6・A7 の口 ----------

    protected static async Task<(int Total, int Urgent)> CountOkAsync(Browser browser)
    {
        var json = JsonNode.Parse(await OkRawAsync(browser.GetAsync(CountApi), "件数の口"))!;
        return ((int)json["totalCount"]!, (int)json["urgentCount"]!);
    }

    protected static Task<HttpResponseMessage> LookupAsync(Browser browser, string? accessionNo) =>
        browser.PostAsync(LookupApi, new JsonObject { ["accessionNo"] = accessionNo });

    protected static async Task<JsonNode[]> LookupOkAsync(Browser browser, string accessionNo) =>
        Items(JsonNode.Parse(await OkRawAsync(LookupAsync(browser, accessionNo), "受付番号の口"))!);

    protected static Task<HttpResponseMessage> ImportsRawAsync(Browser browser, int? limit = null) =>
        browser.GetAsync(limit is null ? Imports : string.Create(CultureInfo.InvariantCulture, $"{Imports}?limit={limit}"));

    protected static async Task<JsonNode[]> ImportRowsAsync(Browser browser, int? limit = null) =>
        Items(JsonNode.Parse(await OkRawAsync(ImportsRawAsync(browser, limit), "取り込みの一覧"))!);

    /// <summary>7.1 の行が、拒んだ取り込みの行か（W7）。</summary>
    protected static bool IsRejection(JsonNode row) => row["code"] is not null;
}
