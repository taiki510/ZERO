using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Identifiers;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 検査の指示・検査のセット・検査結果を医療機関の書き出し・取り込みの範囲に入れる（#733、M3-25、リスクA）の受入試験。
/// 根拠は docs/specs/tenant-export.md 20節（PR #734）、lab-orders-and-nutrition-requests.md 13節、lab-results-import.md 11節、ADR-0039・0045。
/// 危険事象は HZ-308（検査版。取り込みで指示・結果・結び付けが別の患者・別の受付・別の指示・別の医療機関に結び付く）、HZ-309・HZ-310（検査マスタ）、HZ-302、HZ-529。
/// 実装より先に、実装者とは独立に qa が書いた。実装の前なので、ほとんどの試験は落ちる（実装の PR で Status=Pending を外す）。
///
/// 実装の型はまだないので、運用者の手順（--export-tenant / --import-tenant）・HTTP の API・DB の表・書き出しのファイルだけを使う。
/// 設計メモにない点で推測したもの（食い違えば、試験か設計メモのどちらかを直す）：
/// <list type="bullet">
/// <item>Q1 形の版：設計メモは「14（実装の時点の main の版の次）」。この試験を書いた時点の main はすでに版14（#530）なので、検査の版は「main の版 + 1」、古い版は main の版として書いた
///    （<see cref="PreviousFormatVersion"/>）。#656（#548）が先に取り込まれて main が版15になったら、実装の PR でこの定数を15にする（そのままだと版の試験と古い版の試験が落ちて気づける）。</item>
/// <item>Q2 拒んだときの出力は Issue447・Issue554 と同じ形（「ファイル の N 行目 の項目 X が規則 R に反しています」）。照らすのは「規則 R 」「F の N 行目」「項目 X 」の部分。</item>
/// <item>Q3 古い版の目録の scope.excluded の orders_lab の行は、今の運用者の手順が書いている形（area と reason）に戻す。</item>
/// <item>Q4 時点の職種の細工は、場面の最後に職種を外して戻した間（<c>LbScenario.RoleGapAt</c>）に行の日時をずらして作る。
///    当初は「職員を作る前の時刻ではどの職種も持たない」と推測して 2000-01-01 にずらしていたが、設計メモ 3.3 の (B) は、時点の職種を
///    「その時点より後の最初の変更の変更前。なければいまの職種」と決め、職員の作成の日時より前の行は確かめない（2つの時計のずれで正しい行を拒みうるため）。
///    そのため変更の履歴のない職員では拒まれない（PR #766 でテスト担当が直した）。版（finalizedBy）は DB の CHECK で指示の作成者に縛られ、作成者の職種は指示の作成の時点で先に確かめられるので、
///    版の時点の職種だけに当たる細工は作れない（PR 本文）。</item>
/// </list>
/// 20.9 の4 のうち、今の DB では作れない細工（版2以降の値は CHECK で入らない、指示は版1だけなので取消が今の版を指さない形は作れない、埋め込みの検査マスタに使えない検査がない）は、
/// 置き方を PR 本文に書いた。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "733")]
public sealed class Issue733LabExportTests : TenantExportTestBase
{
    /// <summary>
    /// 実装を取り込む時点の main の書き出しの形の版。この試験を書いた時点は #530 の版14。検査を入れた版はこれの次（20.6 の「1つ上げて」）。
    /// #656（#548、追記）が先に取り込まれて main が版15になったら、実装の PR でこの値を15に直す（古い版に直す <see cref="MakeVersionWithoutLab"/> も、その版の形に合わせる）。
    /// 直し忘れると、版を確かめる試験（版が main の版 + 1）と古い版の試験が落ちる。
    /// </summary>
    private const int PreviousFormatVersion = 15; // 実装の PR で合わせた：#656（#548、追記）が先に取り込まれて main は版15になった

    private const string LabMasterResource = "Zero.Modules.Orders.Masters.zero-fictional-lab-master-2026.12.1.json";
    private const string LabMasterVersion = "2026.12.1";
    private const string Hba1c = "ZL0001";
    private const string Fpg = "ZL0002";
    private const string Ldl = "ZL0006";
    private const string Urine = "ZL0011";
    private const string SourceCode = "LABX";
    private const string OtherSourceCode = "LABY";
    private const string Ts = "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'";

    private const string SetFile = "orders/lab_set.ndjson";
    private const string SetItemFile = "orders/lab_set_item.ndjson";
    private const string OrderFile = "orders/lab_order.ndjson";
    private const string ContentFile = "orders/lab_order_content.ndjson";
    private const string ItemFile = "orders/lab_order_item.ndjson";
    private const string DraftFile = "orders/lab_order_draft.ndjson";
    private const string VersionFile = "orders/lab_order_version.ndjson";
    private const string CancellationFile = "orders/lab_order_cancellation.ndjson";
    private const string SourceFile = "orders/lab_result_source.ndjson";
    private const string ImportFile = "orders/lab_result_import.ndjson";
    private const string ReportFile = "orders/lab_report.ndjson";
    private const string ResultFile = "orders/lab_result.ndjson";
    private const string LinkFile = "orders/lab_result_link.ndjson";
    private const string UnlinkFile = "orders/lab_result_unlink.ndjson";
    private const string RejectionFile = "orders/lab_result_import_rejection.ndjson";
    private const string MasterReferenceFile = "orders/master_reference.ndjson";

    /// <summary>20.4 の15の表（書き出す順。項目の種類は表の名前と同じ）。</summary>
    internal static readonly string[] LabTables =
    [
        "orders.lab_set", "orders.lab_set_item", "orders.lab_order", "orders.lab_order_content", "orders.lab_order_item", "orders.lab_order_draft",
        "orders.lab_order_version", "orders.lab_order_cancellation", "orders.lab_result_source", "orders.lab_result_import", "orders.lab_report",
        "orders.lab_result", "orders.lab_result_link", "orders.lab_result_unlink", "orders.lab_result_import_rejection",
    ];

    internal static readonly string[] LabFiles = LabTables.Select(t => "orders/" + t["orders.".Length..] + ".ndjson").ToArray();

    // ======================= 場面（通常の API で作る） =======================

    /// <summary>
    /// 検査の場面の中の ID。
    /// O1（p1、eA）：途中の保存を2回して確定（中身2つ）。報告 R1 が自動で結び付く（結果のファイルのカナは半角・空白なし。20.9 の4 の拒まないこと (i)）。
    /// O2（p2、eB）：確定。報告 R2 は患者番号違いで照合できず、手で結び付け（番号1）→ 取消 → 結び付け直し（番号2）。
    /// O3（p1、eA）：確定して取消（理由は改行を含む500文字）。O4（p3、eC）：保存だけの下書き。O5（p3、eC）：破棄した下書き。
    /// O6（p2、eB）：確定。報告 R5 が自動で結び付き、手で取り消した後に指示を取り消した（拒まないこと (ii)）。
    /// O7（p3、eC）：確定。報告 R6 は採取日が診療日より前で照合できず、理由つきで手で結び付けた（identityDiffer = true。拒まないこと (iii)）。
    /// R3：照合できなかったまま（氏名に全角空白、カナに半角カナ）。R4：指示のない結び付け（p3、確認する医師つき）。拒んだ取り込み1件。
    /// 最後に p1 の連絡先を訂正する（結び付けの後に基本情報を直した患者。拒まないこと (v)。版 LaterDemographicsVersion）。
    /// その後、医師・医事職員・管理者一の職種を外して戻す（アプリの時計で1分の間。<c>RoleGapAt</c> はその間の時刻。時点の職種の細工 r2〜r8・r10・r11 が使う）。
    /// </summary>
    private sealed record LbScenario(
        Scenario S, string Today, Guid SourceId, Guid OtherSourceId, string SetId, string LongSetId,
        string EA, string EB, string EC,
        string O1, string V1, string O2, string V2, string O3, string V3, string O4, string O5, string O6, string V6, string O7, string V7,
        string R1, string R2, string R3, string R4, string R5, string R6,
        byte[] FileR1, int LaterDemographicsVersion, string RoleGapAt)
    {
        public string P1 => S.PatientIds[0];

        public string P2 => S.PatientIds[1];

        public string P3 => S.PatientIds[2];
    }

    private static async Task LoadLabMasterAsync(TestTenant tenant, TestDatabase db)
    {
        using var stream = typeof(Zero.Modules.Orders.OrdersModule).Assembly.GetManifestResourceStream(LabMasterResource)
            ?? throw new Xunit.Sdk.XunitException("埋め込みの検査マスタがない（#532 で入っているはず）");
        using var reader = new StreamReader(stream);
        await Zero.Modules.Orders.OrdersModule.LoadMasterAsync(db.OwnerConnectionString, new TenantId(tenant.Id), await reader.ReadToEndAsync(Ct), Ct);
    }

    private static async Task<Guid> LabReleaseOfAsync(TestDatabase db, Guid tenantId) =>
        Guid.Parse((await TextsAsync(db, "SELECT id::text FROM orders.master_release WHERE tenant_id = @t AND kind = 'lab' AND version = @v", ("t", tenantId), ("v", LabMasterVersion))).Single());

    private static async Task<JsonNode> OkJsonAsync(HttpResponseMessage response)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage?.RequestUri}：{(int)response.StatusCode} {text}");
            return text.Length == 0 ? new JsonObject() : JsonNode.Parse(text)!;
        }
    }

    private static JsonObject Item(Guid release, int itemNo, string code) => new() { ["itemNo"] = itemNo, ["testReleaseId"] = release.ToString(), ["testCode"] = code };

    private static JsonObject SaveBody(string patientId, string encounterId, int revision, string timing, string destination, params JsonObject[] items) => new()
    {
        ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedRevision"] = revision, ["timing"] = timing, ["destination"] = destination,
        ["items"] = new JsonArray(items.Select(i => (JsonNode?)i).ToArray()),
    };

    private static async Task<(string Id, int Revision)> CreateLabAsync(Browser doctor, string encounterId, string patientId)
    {
        var json = await OkJsonAsync(await doctor.PostAsync($"{Enc}/{encounterId}/lab-orders", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId }));
        return ((string)json["labOrderId"]!, (int)json["revision"]!);
    }

    private static async Task<int> SaveLabAsync(Browser doctor, string id, JsonObject body) =>
        (int)(await OkJsonAsync(await doctor.SendAsync(HttpMethod.Put, $"/api/lab-orders/{id}/draft", body)))["revision"]!;

    private static async Task<string> FinalizeLabAsync(Browser doctor, string id, string patientId, string encounterId, int revision) =>
        (string)(await OkJsonAsync(await doctor.PostAsync($"/api/lab-orders/{id}/finalize", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedRevision"] = revision,
        })))["versionId"]!;

    private static async Task CancelLabAsync(Browser doctor, string id, string patientId, string encounterId, string versionId, string reason) =>
        await OkJsonAsync(await doctor.PostAsync($"/api/lab-orders/{id}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedVersionId"] = versionId,
            ["cause"] = "mixup", ["reason"] = reason,
        }));

    private static async Task<(string Id, string VersionId)> FinalizedLabAsync(Browser doctor, Guid release, string encounterId, string patientId, string timing = "same_day", params string[] codes)
    {
        var (id, revision) = await CreateLabAsync(doctor, encounterId, patientId);
        var items = (codes.Length == 0 ? [Hba1c, Fpg] : codes).Select((c, i) => Item(release, i + 1, c)).ToArray();
        revision = await SaveLabAsync(doctor, id, SaveBody(patientId, encounterId, revision, timing, "outside", items));
        return (id, await FinalizeLabAsync(doctor, id, patientId, encounterId, revision));
    }

    private static async Task<string> NewEncounterAsync(Setup setup, string patientId, Scenario s) =>
        await CreateOkAsync(setup.Clerk, CreateBody(patientId, setup, department: setup.Diabetes, visitKind: "return", sameDayReason: "別の診療科の受診（試験）",
            acknowledged: patientId == s.PatientIds[1] || patientId == s.PatientIds[3]));

    private static async Task<(string Number, string Birth)> IdentityOfAsync(TestDatabase db, string patientId)
    {
        var number = (await TextsAsync(db, "SELECT patient_number::text FROM patients.patient WHERE id = @p", ("p", Guid.Parse(patientId)))).Single();
        var birth = (await TextsAsync(db, "SELECT birth_date::text FROM patients.demographics_version WHERE patient_id = @p ORDER BY version DESC LIMIT 1", ("p", Guid.Parse(patientId)))).Single();
        return (number, birth);
    }

    /// <summary>結果のファイルの行 R（lab-results-import.md 4節の zero-fictional-v1。19欄）。</summary>
    private static string Row(string accession, string orderRef, string patientNumber, string birth, string collected, string item, string itemName, string kind, string value,
        string unit = "", string low = "", string high = "", string refText = "", string flag = "", string name = "架空　太郎", string kana = "カクウ　タロウ", string sex = "M") =>
        string.Join(',', "R", accession, orderRef, patientNumber, name, kana, birth, sex, collected, collected, item, itemName, kind, value, unit, low, high, refText, flag);

    private static byte[] LabFile(string batch, string source, int? trailer, params string[] rows)
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"H,ZLR,1,{source},{batch},2026-12-12T09:00:00+09:00\n");
        foreach (var row in rows) sb.Append(row).Append('\n');
        sb.Append(CultureInfo.InvariantCulture, $"T,{trailer ?? rows.Length}\n");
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

    private static async Task<string> DemographicsVersionIdAsync(Browser browser, string patientId) =>
        (string)(await OpenAsync(browser, patientId))["demographicsVersion"]!["versionId"]!;

    /// <summary>
    /// 手の結び付け。同じ検体と見なせる別の報告の取消を知らせずに 409 same-specimen-unlinks-changed になったら（#1133）、画面と同じに並べを読み直し、
    /// 出た取消の ID を付けて1回だけ送り直す（守りそのものは Issue1133 の試験が確かめる）。
    /// </summary>
    private static async Task<JsonNode> LinkAsync(Browser browser, string reportId, string patientId, int expectedLinkNo, string? labOrderId, Guid? reviewer, string? reason)
    {
        var body = new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["expectedDemographicsVersionId"] = await DemographicsVersionIdAsync(browser, patientId),
            ["expectedLinkNo"] = expectedLinkNo, ["labOrderId"] = labOrderId, ["reviewerStaffId"] = reviewer?.ToString(), ["reason"] = reason,
        };
        var first = await browser.PostAsync($"/api/lab-reports/{reportId}/links", body.DeepClone());
        if (!await IsSameSpecimenConflictAsync(first)) return await OkJsonAsync(first);
        body["reason"] = reason ?? "前の取消を読み、検査会社に確かめた（試験）";
        body["sameSpecimenUnlinkIds"] = await SameSpecimenUnlinkIdsAsync(browser, reportId, patientId);
        return await OkJsonAsync(await browser.PostAsync($"/api/lab-reports/{reportId}/links", body));
    }

    internal static async Task<bool> IsSameSpecimenConflictAsync(HttpResponseMessage response) =>
        response.StatusCode == HttpStatusCode.Conflict && (await response.Content.ReadAsStringAsync(Ct)).Contains("same-specimen-unlinks-changed", StringComparison.Ordinal);

    /// <summary>並べ（7.4）に出た、同じ検体と見なせる別の報告の取消の ID。空なら 409 が誤りなので落とす。</summary>
    internal static async Task<JsonArray> SameSpecimenUnlinkIdsAsync(Browser browser, string reportId, string patientId)
    {
        var unlinks = (await OkJsonAsync(await browser.GetAsync($"/api/lab-reports/{reportId}/link-preview?patientId={patientId}")))["sameSpecimenUnlinks"]!.AsArray();
        Assert.NotEmpty(unlinks);
        return new JsonArray(unlinks.Select(u => (JsonNode?)JsonValue.Create((string)u!["linkId"]!)).ToArray());
    }

    private static async Task<JsonNode> UnlinkAsync(Browser browser, string reportId, int linkNo, string patientId, string reason) =>
        await OkJsonAsync(await browser.PostAsync($"/api/lab-reports/{reportId}/links/{linkNo}/unlink", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["reason"] = reason,
        }));

    private static async Task<string> ReportIdAsync(TestDatabase db, Guid tenantId, string accession) =>
        (await TextsAsync(db, "SELECT id::text FROM orders.lab_report WHERE tenant_id = @t AND accession_no = @a", ("t", tenantId), ("a", accession))).Single();

    private async Task<LbScenario> SeedLbScenarioAsync(string code = "kakuu-01", string name = "架空第一クリニック", string marker = "", int slot = 0)
    {
        var s = await SeedScenarioAsync(code, name, marker, slot);
        var setup = s.Setup;
        var doc = setup.Physician;
        var db = Root.Database;
        var t = s.Tenant.Id;
        await LoadLabMasterAsync(s.Tenant, db);
        var release = await LabReleaseOfAsync(db, t);
        var (p1, p2, p3) = (s.PatientIds[0], s.PatientIds[1], s.PatientIds[2]);
        var today = (await TextsAsync(db, "SELECT (now() AT TIME ZONE 'Asia/Tokyo')::date::text")).Single();
        var yesterday = DateOnly.ParseExact(today, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        // 設定：検査会社2つ（LABY は報告の検査会社の細工に使う）、検査のセット2つ（1つは名前が入口の上限の50文字）。管理者一は settings.update を持つ
        var sourceId = Guid.Parse((string)(await OkJsonAsync(await s.Admin1.PostAsync("/api/admin/lab-result-sources", new JsonObject
        { ["code"] = SourceCode, ["name"] = $"架空検査センター{marker}", ["format"] = "zero-fictional-v1", ["active"] = true })))["sourceId"]!);
        var otherSourceId = Guid.Parse((string)(await OkJsonAsync(await s.Admin1.PostAsync("/api/admin/lab-result-sources", new JsonObject
        { ["code"] = OtherSourceCode, ["name"] = string.Concat(Enumerable.Repeat("検", 60)), ["format"] = "zero-fictional-v1", ["active"] = false })))["sourceId"]!);
        static JsonObject SetBody(string n, int order, params string[] codes) => new()
        { ["name"] = n, ["displayOrder"] = order, ["active"] = true, ["items"] = new JsonArray(codes.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray()) };
        var setId = (string)(await OkJsonAsync(await s.Admin1.PostAsync("/api/admin/lab-sets", SetBody("糖尿病の定期", 1, Hba1c, Fpg, Urine))))["setId"]!;
        var longSetId = (string)(await OkJsonAsync(await s.Admin1.PostAsync("/api/admin/lab-sets", SetBody(string.Concat(Enumerable.Repeat("脂", 50)), 2, Ldl))))["setId"]!;

        var eA = await NewEncounterAsync(setup, p1, s);
        var eB = await NewEncounterAsync(setup, p2, s);
        var eC = await NewEncounterAsync(setup, p3, s);

        // O1：途中の保存を2回（中身が2つ）して確定
        var (o1, rev1) = await CreateLabAsync(doc, eA, p1);
        rev1 = await SaveLabAsync(doc, o1, SaveBody(p1, eA, rev1, "same_day", "outside", Item(release, 1, Hba1c)));
        rev1 = await SaveLabAsync(doc, o1, SaveBody(p1, eA, rev1, "same_day", "outside", Item(release, 1, Hba1c), Item(release, 2, Fpg)));
        var v1 = await FinalizeLabAsync(doc, o1, p1, eA, rev1);
        var (o2, v2) = await FinalizedLabAsync(doc, release, eB, p2);
        var (o3, v3) = await FinalizedLabAsync(doc, release, eA, p1, "next_visit", Ldl);
        await CancelLabAsync(doc, o3, p1, eA, v3, "架空の取消の理由\n" + string.Concat(Enumerable.Repeat("あ", 500 - 9)));
        var (o4, rev4) = await CreateLabAsync(doc, eC, p3);
        await SaveLabAsync(doc, o4, SaveBody(p3, eC, rev4, "next_visit", "inside", Item(release, 1, Urine)));
        var (o5, rev5) = await CreateLabAsync(doc, eC, p3);
        rev5 = await SaveLabAsync(doc, o5, SaveBody(p3, eC, rev5, "same_day", "outside", Item(release, 1, Hba1c)));
        await OkJsonAsync(await doc.PostAsync($"/api/lab-orders/{o5}/discard", new JsonObject { ["patientId"] = p3, ["encounterId"] = eC, ["expectedRevision"] = rev5 }));
        var (o6, v6) = await FinalizedLabAsync(doc, release, eB, p2);
        var (o7, v7) = await FinalizedLabAsync(doc, release, eC, p3);

        var (n1, b1) = await IdentityOfAsync(db, p1);
        var (n2, b2) = await IdentityOfAsync(db, p2);
        var (n3, b3) = await IdentityOfAsync(db, p3);

        // R1：O1 に自動で結び付く。値は末尾の0・負・小数点以下6桁・整数9桁・文字（20.9 の4 の値の数）。カナは半角・空白なし（拒まないこと (i)）
        var fileR1 = LabFile("B-0001", SourceCode, null,
            Row("A-1", o1, n1, b1, today, "HBA1C", "HbA1c", "N", "7.40", "%", "4.6", "6.2", flag: "H", kana: "ｶｸｳﾀﾛｳ"),
            Row("A-1", o1, n1, b1, today, "NEG", "架空の差", "N", "-0.5", kana: "ｶｸｳﾀﾛｳ"),
            Row("A-1", o1, n1, b1, today, "FINE", "架空の細かい値", "N", "0.123456", kana: "ｶｸｳﾀﾛｳ"),
            Row("A-1", o1, n1, b1, today, "BIG", "架空の大きい値", "N", "123456789", kana: "ｶｸｳﾀﾛｳ"),
            Row("A-1", o1, n1, b1, today, "TEXT1", "尿蛋白", "T", "(-)", refText: "(-)", kana: "ｶｸｳﾀﾛｳ"));
        await OkJsonAsync(await PostLabFileAsync(setup.Clerk, fileR1, "result-0001.csv"));
        // R2：O2 の識別子に p1 の患者番号（照合できない）。R3：照合できない（存在しない指示の識別子）。氏名に全角空白、カナに半角カナ
        await OkJsonAsync(await PostLabFileAsync(setup.Clerk, LabFile("B-0002", SourceCode, null,
            Row("B-2", o2, n1, b2, today, "HBA1C", "HbA1c", "N", "6.10", "%", "4.6", "6.2"),
            Row("C-3", "", "", "1970-01-01", today, "HBA1C", "HbA1c", "N", "8.00", "%", "4.6", "6.2", name: "試験　花子", kana: "ｼｹﾝ ﾊﾅｺ", sex: "F")), "架空 結果 0002.csv"));
        // R4：指示のない結び付けにする（p3）。R5：O6 に自動で結び付く。R6：採取日が O7 の診療日より前（照合できない）
        await OkJsonAsync(await PostLabFileAsync(setup.Clerk, LabFile("B-0003", SourceCode, null,
            Row("D-4", "", n3, b3, today, "LDL", "LDLコレステロール", "N", "120", "mg/dL", "70", "139"),
            Row("E-5", o6, n2, b2, today, "HBA1C", "HbA1c", "N", "5.90", "%", "4.6", "6.2"),
            Row("F-6", o7, n3, b3, yesterday, "HBA1C", "HbA1c", "N", "6.60", "%", "4.6", "6.2")), "result-0003.csv"));
        // 拒んだ取り込み（終わりの行の件数が合わない）
        using (var rejected = await PostLabFileAsync(setup.Clerk, LabFile("B-0004", SourceCode, 99, Row("G-7", o1, n1, b1, today, "HBA1C", "HbA1c", "N", "7.00")), "result-0004.csv"))
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);

        var r1 = await ReportIdAsync(db, t, "A-1");
        var r2 = await ReportIdAsync(db, t, "B-2");
        var r3 = await ReportIdAsync(db, t, "C-3");
        var r4 = await ReportIdAsync(db, t, "D-4");
        var r5 = await ReportIdAsync(db, t, "E-5");
        var r6 = await ReportIdAsync(db, t, "F-6");

        // R2：手で結び付け（理由。患者番号の違い）→ 取消 → 結び付け直し（番号2）
        await LinkAsync(setup.Clerk, r2, p2, 1, o2, null, "患者番号の書き誤り（試験）");
        await UnlinkAsync(setup.Clerk, r2, 1, p2, "結び付けの確かめのやり直し（試験）\n改行つき");
        await LinkAsync(setup.Clerk, r2, p2, 2, o2, null, "患者番号の書き誤り（試験。再）");
        // R4：指示のない結び付け（確認する医師）。R5：自動の結び付けを取り消し、その後に O6 を取り消す（拒まないこと (ii)）
        await LinkAsync(setup.Clerk, r4, p3, 1, null, setup.PhysicianStaff.StaffId, null);
        await UnlinkAsync(setup.Clerk, r5, 1, p2, "別の受診の検体だった（試験）");
        await CancelLabAsync(doc, o6, p2, eB, v6, "検体の取り違えの疑い（試験）");
        // R6：採取日が前のまま、理由つきで O7 に結び付ける（identityDiffer = true。拒まないこと (iii)）
        await LinkAsync(setup.Clerk, r6, p3, 1, o7, null, "前日に採った検体を当日の指示に当てる（試験）");

        // 結び付けの後に p1 の基本情報を直す（拒まないこと (v)）
        var opened = await OpenAsync(setup.Clerk, p1);
        using (var corrected = await CorrectAsync(setup.Clerk, p1, opened, phone: "000-0000-7333"))
            Assert.Equal(HttpStatusCode.Created, corrected.StatusCode);
        var later = int.Parse((await TextsAsync(db, "SELECT max(version)::text FROM patients.demographics_version WHERE patient_id = @p", ("p", Guid.Parse(p1)))).Single(), CultureInfo.InvariantCulture);

        // 時点の職種の細工（r2〜r8・r10・r11）のため、職種を持たなかった間を変更の履歴に作る。tenant-export.md 3.3 の (B) では、時点の職種は
        // 「その時点より後の最初の変更の変更前。なければいまの職種」で、職員を作る前の時刻は確かめない。変更の履歴のない職員は、どの時刻でもいまの職種を持つ。
        // 職種の変更の日時はアプリの時計（固定した過去の日時）なので、場面の行（DB の時計）より前になり、場面の行の時点の職種はいまの職種のまま。
        // 変更は管理者二が行う（管理者二は履歴がなく、どの時点でも管理者）。外す前に時計を進め、アプリの時計で書いた場面の行が外した間に入らないようにする。
        Clock.Advance(TimeSpan.FromMinutes(1)); // ログインの無操作の失効（既定10分）より短く進める
        var gapStart = Clock.GetUtcNow();
        await PutRolesAsync(s.Admin2, setup.PhysicianStaff.StaffId, "試験のため（医師の職種を外す）", Role.Clerk);          // order.confirm を持たない
        await PutRolesAsync(s.Admin2, setup.ClerkStaffId, "試験のため（取り込みの操作を外す）", Role.Dietitian);            // lab_result.import を持たない
        await PutRolesApprovedAsync(s.Admin2, s.Admin1, s.AdminStaff1.StaffId, "試験のため（管理者の職種を外す）", Role.Physician); // 管理者を外すので、もう1人の管理者（本人）の承認が要る（#84）。         // settings.update を持たない
        Clock.Advance(TimeSpan.FromMinutes(1));
        await PutRolesAsync(s.Admin2, setup.PhysicianStaff.StaffId, "試験のため（医師の職種を戻す）", Role.Physician);
        await PutRolesAsync(s.Admin2, setup.ClerkStaffId, "試験のため（取り込みの操作を戻す）", Role.Clerk);
        await PutRolesAsync(s.Admin2, s.AdminStaff1.StaffId, "試験のため（管理者の職種を戻す）", Role.Admin, Role.Physician);
        var roleGapAt = gapStart.AddSeconds(30).UtcDateTime.ToString(Ts, CultureInfo.InvariantCulture);

        return new LbScenario(s, today, sourceId, otherSourceId, setId, longSetId, eA, eB, eC, o1, v1, o2, v2, o3, v3, o4, o5, o6, v6, o7, v7, r1, r2, r3, r4, r5, r6, fileR1, later, roleGapAt);
    }

    /// <summary>検査の15の表の全行を、全部の列で比べられる文字列にして読む（版の ID は (種類, 出典, 版) の文字に置き換える）。</summary>
    private static async Task<SortedDictionary<string, List<string>>> LabSnapshotAsync(TestDatabase db, Guid tenantId)
    {
        var result = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var table in LabTables)
        {
            var (drop, extra) = table == "orders.lab_order_item"
                ? (" - 'test_release_id'", " || ' ' || (SELECT r.kind || '/' || r.source || '/' || r.version FROM orders.master_release r WHERE r.tenant_id = t.tenant_id AND r.id = t.test_release_id)")
                : ("", "");
            result[table] = await TextsAsync(db, $"SELECT (to_jsonb(t) - 'tenant_id'{drop})::text{extra} FROM {table} t WHERE t.tenant_id = @t ORDER BY 1", ("t", tenantId));
        }

        return result;
    }

    private static void AssertLabSnapshotsEqual(SortedDictionary<string, List<string>> expected, SortedDictionary<string, List<string>> actual, string because)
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

    private static int LineOf(string folder, string file, Func<JsonObject, bool> when) =>
        RowsOf(folder, file).FindIndex(r => when(r)) + 1;

    private static string Shift(JsonNode? timestamp, long ticks) =>
        DateTime.ParseExact((string)timestamp!, Ts, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal).AddTicks(ticks).ToString(Ts, CultureInfo.InvariantCulture);

    /// <summary>
    /// その医療機関の検査の行・患者の行がなく、医療機関は有効でない。tenantCreated が false なら、医療機関の行とマスタの版の行もない。
    /// tenantCreated が true（医療機関を作った後の手順5で拒む）なら、手順4b で読み込んだマスタの版の行は無効の医療機関に残る（tenant-export.md 15.7 の
    /// 「5 のトランザクションが失敗したときは…4b で読み込んだマスタの版も残る」。版の行は所有者にも消せない）ので、マスタの版は照らさない（Issue447 と同じ）。
    /// </summary>
    private static async Task AssertNothingWrittenAsync(TargetSite target, TestTenant tenant, bool tenantCreated)
    {
        foreach (var table in LabTables.Append("patients.patient").Append("orders.prescription"))
            Assert.True(await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", tenant.Id)) == 0, $"{table} に行が入った");
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t AND status = 'active'", ("t", tenant.Id)));
        if (!tenantCreated)
        {
            Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t", ("t", tenant.Id)));
            Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM orders.master_release WHERE tenant_id = @t", ("t", tenant.Id)));
        }
    }

    /// <summary>出力に値（患者・氏名・検査の値・ファイル名・受付番号・ID）を出さない（20.8）。</summary>
    private static void AssertNoValues(string output, LbScenario x)
    {
        foreach (var fragment in new[] { "太郎", "太朗", "花子", "ｶｸｳ", "カクウ", "架空検査", "7.40", "123456789", "result-0001", "架空 結果", "HbA1c", "A-1", "B-2", x.P1, x.P2, x.P3, x.O1, x.O2, x.R1, x.R2 })
            Assert.True(!IdentifierNoise.StripTimingFractions(output).Contains(fragment, StringComparison.Ordinal), $"出力に値が出た：{fragment}");
    }

    /// <summary>場面の中の ID と受付番号・送付番号（出力に出してはならない値。20.8）。</summary>
    private static IEnumerable<string> IdsOf(LbScenario x) =>
        new[]
        {
            x.EA, x.EB, x.EC, x.O1, x.O2, x.O3, x.O4, x.O5, x.O6, x.O7, x.V1, x.V2, x.V3, x.V6, x.V7, x.R1, x.R2, x.R3, x.R4, x.R5, x.R6,
            x.SetId, x.LongSetId, x.SourceId.ToString(), x.OtherSourceId.ToString(),
            x.S.Setup.ClerkStaffId.ToString(), x.S.Setup.PhysicianStaff.StaffId.ToString(), x.S.AdminStaff1.StaffId.ToString(), x.S.AdminStaff2.StaffId.ToString(),
            "A-1", "B-2", "C-3", "D-4", "E-5", "F-6", "G-7", "B-0001", "B-0002", "B-0003", "B-0004",
        }.Concat(x.S.PatientIds).Concat(x.S.EncounterIds);

    /// <summary>
    /// 拒んだときの出力に、場面のすべての ID と受付番号（<paramref name="x"/>、別の医療機関の場面 <paramref name="cx"/>）と、細工で書き換えた値（<paramref name="tampered"/>）が出ない（20.8）。
    /// 氏名・検査の値・ファイル名は <see cref="AssertNoValues"/> が照らす。
    /// </summary>
    private static void AssertNoIdsOrTamperedValues(string output, LbScenario x, LbScenario? cx, IEnumerable<string> tampered)
    {
        AssertNoValues(output, x);
        foreach (var id in IdsOf(x))
            Assert.True(!output.Contains(id, StringComparison.OrdinalIgnoreCase), $"出力に場面の ID・番号が出た：{id}");
        if (cx is not null)
            foreach (var id in IdsOf(cx).Where(id => id.Length > 8))
                Assert.True(!output.Contains(id, StringComparison.OrdinalIgnoreCase), $"出力に別の医療機関の場面の ID が出た：{id}");
        foreach (var value in tampered)
            Assert.True(!output.Contains(value, StringComparison.Ordinal), $"出力に細工で書き換えた値（または書き換えた行の ID）が出た：{value}");
    }

    /// <summary>
    /// 細工した書き出しを元の書き出しと比べ、出力に出てはならない値を集める（20.8）：書き換えた行の ID（GUID の形の文字。細工の前と後）と、
    /// 書き換えた項目の前と後の文字（4文字以上。制御文字・書式の文字を除いた形も）。数と真偽は行の番号などと紛れるので照らさない。
    /// </summary>
    private static List<string> TamperedValuesOf(string original, string tampered)
    {
        var values = new List<string>();
        void AddText(JsonNode? node)
        {
            if (node is not JsonValue v || v.GetValueKind() != System.Text.Json.JsonValueKind.String) return;
            var text = v.GetValue<string>();
            var visible = new string(text.Where(c => !char.IsControl(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format).ToArray());
            foreach (var candidate in new[] { text, visible })
                if (candidate.Length >= 4) values.Add(candidate);
        }

        void AddIds(JsonObject row)
        {
            foreach (var (_, node) in row)
                if (node is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.String && Guid.TryParse(v.GetValue<string>(), out _))
                    values.Add(v.GetValue<string>());
        }

        foreach (var file in FilesOf(tampered).Where(p => p.EndsWith(".ndjson", StringComparison.Ordinal)))
        {
            var path = Path.Combine(original, file);
            if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(Path.Combine(tampered, file)))) continue;
            var before = File.Exists(path) ? RowsOf(original, file) : [];
            var after = RowsOf(tampered, file);
            for (var i = 0; i < after.Count; i++)
            {
                var row = after[i];
                if (before.Any(b => JsonNode.DeepEquals(b, row))) continue;
                var old = row["id"] is { } id ? before.FirstOrDefault(b => JsonNode.DeepEquals(b["id"], id)) : (i < before.Count ? before[i] : null);
                AddIds(row);
                if (old is not null) AddIds(old);
                foreach (var (name, node) in row)
                {
                    if (old is not null && JsonNode.DeepEquals(old[name], node)) continue;
                    AddText(node);
                    if (old is not null) AddText(old[name]);
                }
            }
        }

        return values;
    }

    /// <summary>
    /// 取り込み先で、指示の作成者の医師を使える状態にする（tenant-export.md 6.3節）。運用者の口 --reissue-imported-admin は管理者だけを戻すので、
    /// 運用者が管理者を2人とも戻し、管理者一が医師のパスワードを再設定し、管理者二が二要素認証の鍵を登録し、医師が仮のパスワードから新しいパスワードを決める
    /// （TenantExportRoundTripTests の ImportedTenant_GivesTheSameApiResponsesAsTheOriginalAfterTheAdminsRestoreAPhysician と同じ手順）。
    /// </summary>
    private async Task<Browser> ReissuePhysicianAsync(TargetSite target, Scenario s)
    {
        var (admin1, _) = await ReissueAndLoginAsync(target, s.Tenant, s.AdminStaff1.User.UserId, s.AdminStaff1.User.DisplayName);
        var (admin2, _) = await ReissueAndLoginAsync(target, s.Tenant, s.AdminStaff2.User.UserId, s.AdminStaff2.User.DisplayName);
        var physicianId = s.Setup.PhysicianStaff.User.UserId;
        using var reset = await admin1.PostAsync(AuthApi.AdminResetPassword(physicianId), new { identityVerificationMethod = "窓口で確認（試験）" });
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        var resetCode = (await JsonOf(reset))!["resetCode"]!.GetValue<string>();
        using var enrol = await admin2.SendAsync(HttpMethod.Put, AuthApi.EnrollSecondFactor + "/" + physicianId, AuthApi.EnrollSecondFactorBody);
        Assert.Equal(HttpStatusCode.OK, enrol.StatusCode);
        var user = s.Setup.PhysicianStaff.User with { SecondFactorSecret = Base32Decode((string)(await JsonOf(enrol))!["secret"]!) };
        var physician = target.NewBrowser();
        using (var first = await physician.LoginAsync(user, Clock.GetUtcNow(), password: resetCode))
            Assert.Equal(HttpStatusCode.Forbidden, first.StatusCode); // 仮のパスワードでは、新しいパスワードを決めるまで使えない
        using (var choose = await physician.PostAsync(AuthApi.ChangePassword, new { currentPassword = resetCode, newPassword = NewOne }))
            Assert.Equal(HttpStatusCode.NoContent, choose.StatusCode);
        return physician;
    }

    // ======================= 1. 往復（受入条件1・4・7） =======================

    [Fact]
    [Trait("Req", "#733-1")]
    [Trait("Req", "#733-4")]
    [Trait("Hazard", "HZ-308")]
    [Trait("Hazard", "HZ-529")]
    public async Task Lab_RoundTrip_AllFifteenLabItemTypesSurviveExportAndImport()
    {
        var x = await SeedLbScenarioAsync();
        var db = Root.Database;
        var t = x.S.Tenant.Id;

        // 場面がそろったこと（15の表がどれも1行以上。符号が出ていなければ、元と比べる試験が見逃す）
        foreach (var table in LabTables)
            Assert.True(await CountAsync(db, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", t)) > 0, $"場面に {table} の行がない");
        Assert.Equal(["linked", "unmatched"], await TextsAsync(db, "SELECT DISTINCT initial_outcome FROM orders.lab_report WHERE tenant_id = @t ORDER BY 1", ("t", t)));
        Assert.Equal(["auto", "manual"], await TextsAsync(db, "SELECT DISTINCT method FROM orders.lab_result_link WHERE tenant_id = @t ORDER BY 1", ("t", t)));
        Assert.True(await CountAsync(db, "SELECT count(*) FROM orders.lab_result_link WHERE tenant_id = @t AND link_no = 2", ("t", t)) > 0, "番号2の結び付けがない");
        Assert.True(await CountAsync(db, "SELECT count(*) FROM orders.lab_result_link WHERE tenant_id = @t AND lab_order_id IS NULL", ("t", t)) > 0, "指示のない結び付けがない");
        Assert.True(await CountAsync(db, "SELECT count(*) FROM orders.lab_order_draft WHERE tenant_id = @t AND discarded_at IS NOT NULL", ("t", t)) > 0, "破棄した下書きがない");
        Assert.True(await CountAsync(db, "SELECT count(*) FROM orders.lab_order_draft WHERE tenant_id = @t AND discarded_at IS NULL AND finalized_version_id IS NULL", ("t", t)) > 0, "開いた下書きがない");
        Assert.True(await CountAsync(db, """
            SELECT count(*) FROM orders.lab_order_content c WHERE c.tenant_id = @t
              AND NOT EXISTS (SELECT 1 FROM orders.lab_order_draft d WHERE d.tenant_id = c.tenant_id AND d.content_id = c.id)
              AND NOT EXISTS (SELECT 1 FROM orders.lab_order_version v WHERE v.tenant_id = c.tenant_id AND v.content_id = c.id)
            """, ("t", t)) > 0, "下書き・版から指されていない途中の中身がない");
        Assert.Equal(["numeric", "text"], await TextsAsync(db, "SELECT DISTINCT value_kind FROM orders.lab_result WHERE tenant_id = @t ORDER BY 1", ("t", t)));

        var original = await LabSnapshotAsync(db, t);
        var originalAll = await SnapshotAsync(db, t);
        var (target, folder) = await RoundTripAsync(x.S.Tenant);

        // (1) 行の比較：値の数（value_numeric。書き出さずに文字から作る）・値の文字・基準範囲・検査会社の印を含め、15の表のすべての列が元と同じ
        AssertLabSnapshotsEqual(original, await LabSnapshotAsync(target.Database, t), "取り込み先");
        AssertSnapshotsEqual(originalAll, await SnapshotAsync(target.Database, t), "取り込み先（範囲の全部）");
        Assert.Equal(
            await TextsAsync(db, "SELECT item_code || ' ' || value_text || ' ' || coalesce(value_numeric::text, '-') FROM orders.lab_result WHERE tenant_id = @t ORDER BY 1", ("t", t)),
            await TextsAsync(target.Database, "SELECT item_code || ' ' || value_text || ' ' || coalesce(value_numeric::text, '-') FROM orders.lab_result WHERE tenant_id = @t ORDER BY 1", ("t", t)));

        // (2) 15のファイルがあり、行の数が元と同じ。書かない列（content_complete、test_release_id、value_numeric）は書かない
        foreach (var (table, file) in LabTables.Zip(LabFiles))
            Assert.Equal(await CountAsync(db, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", t)), RowsOf(folder, file).Count);
        Assert.All(RowsOf(folder, ItemFile), r =>
        {
            Assert.False(r.ContainsKey("contentComplete"));
            Assert.False(r.ContainsKey("testReleaseId"));
            Assert.Equal(CatalogSource, (string?)r["testMasterSource"]);
            Assert.Equal(LabMasterVersion, (string?)r["testMasterVersion"]);
        });
        Assert.All(RowsOf(folder, VersionFile), r => Assert.False(r.ContainsKey("contentComplete")));
        Assert.All(RowsOf(folder, ResultFile), r => Assert.False(r.ContainsKey("valueNumeric")));
        // 基準範囲は小数点以下6桁の10進の文字列（JSON の数にしない。20.4）
        Assert.All(RowsOf(folder, ResultFile).Where(r => r["referenceLow"] is not null), r =>
        {
            Assert.Matches(@"^-?[0-9]{1,9}\.[0-9]{6}$", r["referenceLow"]!.GetValue<string>());
            Assert.Matches(@"^-?[0-9]{1,9}\.[0-9]{6}$", r["referenceHigh"]!.GetValue<string>());
        });

        // (3) 書き出し直しのバイト一致
        var again = await ExportOkAsync(x.S.Tenant, target.Database);
        foreach (var file in LabFiles.Append(MasterReferenceFile))
            Assert.True(File.ReadAllBytes(Path.Combine(folder, file)).SequenceEqual(File.ReadAllBytes(Path.Combine(again, file))), $"{file} を書き出し直すと、バイト列が元の書き出しと違う");
    }

    [Fact]
    [Trait("Req", "#733-1")]
    [Trait("Req", "#733-7")]
    public async Task Lab_Export_ManifestPutsLabInScopeRaisesTheFormatVersionAndTheTableCatalogMarksTheFifteenTablesExported()
    {
        var x = await SeedLbScenarioAsync();
        var folder = await ExportOkAsync(x.S.Tenant);
        var manifest = ManifestOf(folder);

        // 検査は main の版15の次の版16で足した。その後 #470（病名の取消）が版17に、#534（検査結果の訂正・確認）が版18に、#539（次回の目安）が版19に、
        // #910（医療機関の届け出た情報）が版20に、#545（手での戻しと受付の設定）が版21に、#538（栄養指導の記録）が版22に上げたので、今の書き出しは版16の6つ先
        // （#470・#534・#539・#910・#545・#538 の PR で合わせた）。#911（処方の行の投与総量）が版23に上げたので7つ先（#911 の PR で合わせた）、
        // #546（問診）が版24に上げたので8つ先（#546 の PR で合わせた）、#543（会計連携の検査・栄養指導の明細）が版25に上げたので9つ先（#543 の PR で合わせた）。
        // #562（検査漏れの抽出）が版30に上げたので14先（#562 の PR で合わせた）
        Assert.True((int)manifest["formatVersion"]! == PreviousFormatVersion + 26, $"形の版が、検査の版 {PreviousFormatVersion + 1} の25先（#470 の病名の取消、#534 の検査結果の訂正・確認、#539 の次回の目安、#910 の医療機関の届け出た情報、#545 の手での戻しと受付の設定、#538 の栄養指導の記録、#911 の処方の行の投与総量、#546 の問診、#543 の会計連携の検査・栄養指導の明細、#949 の検査結果への対応、#541 の処方箋、#547 の記録のひな形、#535 のO欄への引用、#562 の検査漏れの抽出、#609 の患者の背景、#557 の台帳の登録の確かめと主担当の履歴、#561 の次回の目安による抽出の列、#550 の文書と様式、#550 の C の印刷・交付・渡し方・設定、#84 の利用状態と変更の履歴、#550 の D の記録の版の印刷、#84 の実装Bの職種の変更の申請と承認、#84 の実装Cの職員を登録した人、#1635 の診療科の変更の記録、#1629 の検査の依頼番号の版）になっていない（20.6）：{manifest["formatVersion"]}");
        var excluded = manifest["scope"]!["excluded"]!.AsArray().Select(a => (string?)a!["area"]).ToArray();
        Assert.DoesNotContain("orders_lab", excluded);
        Assert.DoesNotContain(manifest["externalReferences"]!.AsArray(), r => ((string?)r!["target"] ?? "").StartsWith("orders.lab", StringComparison.Ordinal));
        var listed = manifest["files"]!.AsArray().ToDictionary(f => (string)f!["path"]!, f => (string?)f!["itemType"]);
        foreach (var (table, file) in LabTables.Zip(LabFiles))
        {
            Assert.True(listed.ContainsKey(file), $"目録の files に {file} がない");
            Assert.Equal(table, listed[file]);
        }

        // 試験の目録（TenantExportTableCatalog）でも15の表が Exported（項目の種類は表の名前）。検査マスタは書き出さない（order_masters）
        foreach (var table in LabTables)
        {
            var d = TenantExportTableCatalog.Tables[table];
            Assert.True(d.Kind == TenantExportTableCatalog.Kind.Exported && d.Detail == table, $"{table} が試験の目録で Exported（{table}）になっていない：{d.Kind} {d.Detail}");
        }

        Assert.Equal(new TenantExportTableCatalog.Disposition(TenantExportTableCatalog.Kind.NotExported, "order_masters"), TenantExportTableCatalog.Tables["orders.lab_test"]);
        Assert.DoesNotContain(TenantExportTableCatalog.Tables.Values, d => d.Detail == "orders_lab");
    }

    [Fact]
    [Trait("Req", "#733-4")]
    [Trait("Hazard", "HZ-308")]
    [Trait("Hazard", "HZ-525")]
    public async Task Lab_RoundTrip_TheListsDueCountTodaysTestsUnmatchedListAndResultMarksLookTheSameInTheTarget()
    {
        var x = await SeedLbScenarioAsync();
        var adminUser = x.S.AdminStaff1.User;
        static string Normalize(string body) => WithoutServerNow(WithoutTrace(body));

        // 場面の指示は、どれも結果が結び付いたか（O1・O2・O7）、取り消したか（O3・O6）、確定していない（O4・O5）ので、場面だけでは「本日の検査あり」の受付がない
        // （lab-orders-and-nutrition-requests.md 3.2：結果の来た指示は数えない）。結果のない当日の指示を eA に1つ確定して、印のある受付を作る
        await FinalizedLabAsync(x.S.Setup.Physician, await LabReleaseOfAsync(Root.Database, x.S.Tenant.Id), x.EA, x.P1);

        var before = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in new[] { x.EA, x.EB, x.EC })
        {
            before[$"{Enc}/{e}/lab-orders"] = Normalize(await BodyOkAsync(x.S.Admin1, $"{Enc}/{e}/lab-orders"));     // 受付の検査の指示の一覧（指示の「結果あり」を含む）
            before[$"{Enc}/{e}/lab-orders/due"] = Normalize(await BodyOkAsync(x.S.Admin1, $"{Enc}/{e}/lab-orders/due")); // 看護師の本日の検査
        }

        before["/api/lab-reports/unmatched"] = Normalize(await BodyOkAsync(x.S.Admin1, "/api/lab-reports/unmatched")); // 照合できなかった一覧と件数
        var dueCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in (await ListAsync(x.S.Admin1))["items"]!.AsArray())
            dueCounts[(string)row!["encounterId"]!] = (int)row["labDueCount"]!; // 受付一覧の labDueCount
        Assert.Contains(dueCounts.Values, n => n > 0); // 場面に「本日の検査あり」の受付がある

        var (target, _) = await RoundTripAsync(x.S.Tenant);
        var (admin, _) = await ReissueAndLoginAsync(target, x.S.Tenant, adminUser.UserId, adminUser.DisplayName);
        foreach (var (path, body) in before)
            Assert.Equal(body, Normalize(await BodyOkAsync(admin, path)));
        var afterCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in (await ListAsync(admin))["items"]!.AsArray())
            afterCounts[(string)row!["encounterId"]!] = (int)row["labDueCount"]!;
        Assert.Equal(dueCounts.OrderBy(p => p.Key, StringComparer.Ordinal), afterCounts.OrderBy(p => p.Key, StringComparer.Ordinal));
    }

    // ======================= 2. 取り込み先で続ける（受入条件4。20.9 の3） =======================

    [Fact]
    [Trait("Req", "#733-4")]
    [Trait("Hazard", "HZ-308")]
    public async Task Lab_RoundTrip_TheAuthorFinalizesTheImportedDraftManualLinkNumbersContinueAndTheSameResultFileIsRecognized()
    {
        var x = await SeedLbScenarioAsync();
        var t = x.S.Tenant.Id;
        var (target, _) = await RoundTripAsync(x.S.Tenant);
        var doctor = await ReissuePhysicianAsync(target, x.S);

        // 取り込んだ下書き（O4）を書き手が確定できる
        var revision = int.Parse((await TextsAsync(target.Database, "SELECT revision::text FROM orders.lab_order_draft WHERE lab_order_id = @o", ("o", Guid.Parse(x.O4)))).Single(), CultureInfo.InvariantCulture);
        var version = await FinalizeLabAsync(doctor, x.O4, x.P3, x.EC, revision);
        Assert.Equal("1", (await TextsAsync(target.Database, "SELECT version_number::text FROM orders.lab_order_version WHERE id = @v", ("v", Guid.Parse(version)))).Single());

        // R2 の番号2の結び付けを取り消して結び付け直すと、番号3になる（番号が続く）
        await UnlinkAsync(doctor, x.R2, 2, x.P2, "取り込み先での見直し（試験）");
        await LinkAsync(doctor, x.R2, x.P2, 3, x.O2, null, "取り込み先での結び付け直し（試験）");
        Assert.Equal(["1", "2", "3"], await TextsAsync(target.Database, "SELECT link_no::text FROM orders.lab_result_link WHERE tenant_id = @t AND report_id = @r ORDER BY link_no", ("t", t), ("r", Guid.Parse(x.R2))));

        // 照合できなかった R3 を手で結び付けると番号1（ほかの報告の番号に引きずられない）
        await LinkAsync(doctor, x.R3, x.P3, 1, null, x.S.Setup.PhysicianStaff.StaffId, "取り込み先で確かめた（試験）");

        // 元で取り込んだのと同じファイルをもう一度取り込むと、同じファイルとして扱われる（二重に入らない）
        var reports = await CountAsync(target.Database, "SELECT count(*) FROM orders.lab_report WHERE tenant_id = @t", ("t", t));
        var imports = await CountAsync(target.Database, "SELECT count(*) FROM orders.lab_result_import WHERE tenant_id = @t", ("t", t));
        using (var again = await PostLabFileAsync(doctor, x.FileR1, "result-0001.csv"))
        {
            var text = await again.Content.ReadAsStringAsync(Ct);
            Assert.True(again.StatusCode == HttpStatusCode.OK, $"同じファイルの取り込み直しが 200 でない：{(int)again.StatusCode} {text}");
            Assert.True((bool?)JsonNode.Parse(text)!["alreadyImported"] == true, $"同じファイルとして扱われていない：{text}");
        }

        Assert.Equal(reports, await CountAsync(target.Database, "SELECT count(*) FROM orders.lab_report WHERE tenant_id = @t", ("t", t)));
        Assert.Equal(imports, await CountAsync(target.Database, "SELECT count(*) FROM orders.lab_result_import WHERE tenant_id = @t", ("t", t)));
    }

    // ======================= 3. 検査マスタ（受入条件2。ADR-0039、HZ-309・HZ-310） =======================

    [Fact]
    [Trait("Req", "#733-2")]
    [Trait("Hazard", "HZ-309")]
    public async Task Lab_Export_WritesNoLabTestRowsAndTheLabMasterReferenceIsLoadedInTheTargetWithLinesPointingToTheSameSourceAndVersion()
    {
        var x = await SeedLbScenarioAsync();
        var t = x.S.Tenant.Id;
        var (target, folder) = await RoundTripAsync(x.S.Tenant);

        Assert.DoesNotContain(FilesOf(folder), f => f.Contains("lab_test", StringComparison.Ordinal));
        var raw = string.Concat(LabFiles.Select(f => File.ReadAllText(Path.Combine(folder, f))));
        foreach (var kana in await TextsAsync(Root.Database, "SELECT name_kana FROM orders.lab_test WHERE tenant_id = @t", ("t", t)))
            Assert.DoesNotContain(kana, raw, StringComparison.Ordinal); // マスタの行にしかない値（読み）が出ない
        Assert.DoesNotContain((await LabReleaseOfAsync(Root.Database, t)).ToString(), raw, StringComparison.Ordinal); // 版の ID は書かない

        var reference = Assert.Single(RowsOf(folder, MasterReferenceFile), r => (string?)r["kind"] == "lab");
        Assert.Equal(CatalogSource, (string?)reference["source"]);
        Assert.Equal(LabMasterVersion, (string?)reference["version"]);
        Assert.True((bool)reference["current"]!);

        // 取り込み先で kind = 'lab' の版が読み込まれ、今の版になり、指示の行が同じ (出典, 版) の版を指す
        var targetRelease = await LabReleaseOfAsync(target.Database, t);
        Assert.Equal([targetRelease.ToString()], await TextsAsync(target.Database, "SELECT release_id::text FROM orders.master_current WHERE tenant_id = @t AND kind = 'lab'", ("t", t)));
        Assert.Equal(["lab/" + CatalogSource + "/" + LabMasterVersion], await TextsAsync(target.Database, """
            SELECT DISTINCT r.kind || '/' || r.source || '/' || r.version FROM orders.lab_order_item i
            JOIN orders.master_release r ON r.tenant_id = i.tenant_id AND r.id = i.test_release_id WHERE i.tenant_id = @t
            """, ("t", t)));
        Assert.Equal(await CountAsync(Root.Database, "SELECT count(*) FROM orders.lab_test WHERE tenant_id = @t", ("t", t)),
            await CountAsync(target.Database, "SELECT count(*) FROM orders.lab_test WHERE tenant_id = @t AND release_id = @r", ("t", t), ("r", targetRelease)));
    }

    [Theory]
    [Trait("Req", "#733-2")]
    [Trait("Hazard", "HZ-310")]
    [InlineData("unknown_version", "orders.master_release_unavailable")]
    [InlineData("hash", "orders.master_content_mismatch")]
    [InlineData("line_version_not_in_reference", "reference.missing")]
    public async Task Lab_Import_StopsBeforeWritingWhenTheLabMasterReferenceIsWrong(string tamper, string rule)
    {
        var x = await SeedLbScenarioAsync();
        var original = await ExportOkAsync(x.S.Tenant);
        var folder = Clone(original);
        string file;
        int line;
        switch (tamper)
        {
            case "unknown_version":
                // 取り込み先の目録にない版（行も同じ版を指す形にそろえる）
                file = MasterReferenceFile;
                line = Edit(folder, file, r => (string?)r["kind"] == "lab", r => r["version"] = "2099.01.1");
                Edit(folder, ItemFile, _ => true, r => r["testMasterVersion"] = "2099.01.1");
                break;
            case "hash":
                file = MasterReferenceFile;
                line = Edit(folder, file, r => (string?)r["kind"] == "lab", r => r["contentSha256"] = new string('0', 64));
                break;
            default:
                file = ItemFile;
                line = Edit(folder, file, r => (string?)r["testCode"] == Urine, r => r["testMasterVersion"] = "2026.12.9");
                break;
        }

        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit != 0, $"{tamper}：拒まれなかった");
        Assert.True(output.Contains($"規則 {rule} ", StringComparison.Ordinal), $"{tamper}：規則 {rule} で拒まれなかった（出力：{output}）");
        Assert.True(output.Contains($"{file} の {line} 行目", StringComparison.Ordinal), $"{tamper}：{file} の {line} 行目が出ない（出力：{output}）");
        Assert.DoesNotContain("2099.01.1", output, StringComparison.Ordinal); // 出典・版の文字は出さない（20.8）
        await AssertNothingWrittenAsync(target, x.S.Tenant, tenantCreated: false); // (M) は医療機関を作る前に止まる
        AssertNoIdsOrTamperedValues(output, x, null, TamperedValuesOf(original, folder));
    }

    // ======================= 4. 細工（受入条件5。20.5 の規則ごと、HZ-308 の検査の行） =======================

    [Theory]
    [Trait("Req", "#733-5")]
    [Trait("Hazard", "HZ-308")]
    // (A) モジュールをまたぐ参照
    [InlineData("a1_order_and_children_patient_rewritten_together", "reference.patient_mismatch")]
    [InlineData("a2_order_encounter_missing", "reference.missing")]
    [InlineData("a3_order_service_date_differs_from_encounter", "orders.lab_order_service_date_mismatch")]
    [InlineData("a4_version_demographics_version_missing", "reference.missing")]
    [InlineData("a5_version_demographics_recorded_after_finalized", "orders.demographics_after_finalized")]
    [InlineData("a6_link_demographics_version_missing", "reference.missing")]
    [InlineData("a7_order_author_unknown_staff", "reference.missing")]
    [InlineData("a8_item_test_code_not_in_master", "reference.missing")]
    [InlineData("a9_report_import_not_in_export", "reference.missing")]
    [InlineData("a10_result_report_not_in_export", "reference.missing")]
    [InlineData("a11_report_source_not_in_export", "reference.missing")]
    [InlineData("a12_link_order_not_in_export", "reference.missing")]
    // 時点の職種
    [InlineData("r1_order_created_by_a_clerk", "role.not_held_at_time")]
    [InlineData("r2_content_created_before_the_author_held_the_role", "role.not_held_at_time")]
    [InlineData("r3_draft_discarded_before_the_author_held_the_role", "role.not_held_at_time")]
    [InlineData("r4_cancelled_before_the_author_held_the_role", "role.not_held_at_time")]
    [InlineData("r5_set_updated_before_the_staff_held_settings_update", "role.not_held_at_time")]
    [InlineData("r6_source_updated_before_the_staff_held_settings_update", "role.not_held_at_time")]
    [InlineData("r7_import_before_the_staff_held_lab_result_import", "role.not_held_at_time")]
    [InlineData("r8_rejection_before_the_staff_held_lab_result_import", "role.not_held_at_time")]
    [InlineData("r9_link_without_order_reviewed_by_a_clerk", "role.not_held_at_time")]
    [InlineData("r10_manual_link_before_the_staff_held_lab_result_import", "role.not_held_at_time")]
    [InlineData("r11_unlink_before_the_staff_held_lab_result_import", "role.not_held_at_time")]
    // (O) 指示の下書き・版・取消
    [InlineData("o1_content_written_by_another_doctor", "orders.writer_not_author")]
    [InlineData("o2_draft_discarded_by_another_doctor", "orders.writer_not_author")]
    [InlineData("o3_open_order_on_a_cancelled_encounter", "orders.lab_order_on_cancelled_encounter")]
    [InlineData("o4_open_draft_on_a_finished_encounter", "orders.open_draft_on_finished_encounter")]
    [InlineData("o5_version_without_draft", "orders.version_without_draft")]
    [InlineData("o6_version_differs_from_draft", "orders.version_differs_from_draft")]
    [InlineData("o7_test_name_differs_from_master", "orders.lab_test_name_mismatch")]
    [InlineData("o8_content_created_before_the_order", "orders.time_out_of_order")]
    [InlineData("o9_draft_discarded_before_last_saved", "orders.time_out_of_order")]
    [InlineData("o10_content_complete_flag_wrong", "orders.content_complete_mismatch")]
    // (R) 取り込みの記録・報告・値
    [InlineData("q1_report_source_differs_from_its_import", "orders.lab_report_source_mismatch")]
    [InlineData("q2_result_import_differs_from_its_report", "orders.lab_result_import_mismatch")]
    [InlineData("q3_result_version_number_skipped", "orders.lab_result_version_sequence_broken")]
    [InlineData("q4_import_counts_differ_from_reports", "orders.lab_result_import_count_mismatch")]
    // (L) 結び付けとその取消
    [InlineData("l1_link_to_an_order_of_another_patient", "reference.patient_mismatch")]
    [InlineData("l2_unlink_patient_differs_from_link", "reference.patient_mismatch")]
    [InlineData("l3_link_number_skipped", "orders.lab_result_link_sequence_broken")]
    [InlineData("l4_unlink_report_differs_from_link", "orders.lab_result_link_sequence_broken")]
    [InlineData("l5_initial_link_time_differs_from_import", "orders.lab_result_initial_outcome_mismatch")]
    [InlineData("l6_auto_link_moved_to_another_patients_order", "orders.lab_result_auto_link_mismatch")]
    [InlineData("l7_auto_link_report_birth_date_rewritten", "orders.lab_result_auto_link_mismatch")]
    [InlineData("l8_auto_link_report_collected_before_service_date", "orders.lab_result_auto_link_mismatch")]
    [InlineData("l9_manual_link_hides_a_patient_number_difference", "orders.lab_result_identity_differ_mismatch")]
    [InlineData("l10_manual_link_hides_a_collected_date_before_the_order", "orders.lab_result_identity_differ_mismatch")]
    [InlineData("l11_reviewer_is_not_the_order_author", "orders.lab_result_reviewer_mismatch")]
    [InlineData("l12_live_link_on_a_cancelled_order", "orders.lab_order_cancelled_with_results")]
    // (V) 値の形
    [InlineData("v1_unmatched_subject_name_with_rlo", "value.invalid")]
    [InlineData("v2_unmatched_subject_kana_with_rlo", "value.invalid")]
    [InlineData("v3_item_name_with_zero_width_space", "value.invalid")]
    [InlineData("v4_numeric_value_text_with_comma_decimal", "value.invalid")]
    [InlineData("v5_numeric_value_text_with_fullwidth_digits", "value.invalid")]
    [InlineData("v6_file_name_with_control_character", "value.invalid")]
    [InlineData("v7_cancellation_reason_with_control_character", "value.invalid")]
    [InlineData("v8_link_reason_with_control_character", "value.invalid")]
    [InlineData("v9_unlink_reason_with_control_character", "value.invalid")]
    [InlineData("v10_set_name_51_characters", "value.invalid")]
    [InlineData("v11_source_name_61_characters", "value.invalid")]
    [InlineData("v12_subject_birth_date_before_1900", "value.invalid")]
    [InlineData("v13_reference_low_as_a_json_number", "value.invalid")]
    [InlineData("v14_source_with_unknown_format", "value.invalid")]
    [InlineData("v15_report_patient_number_text_empty_string", "value.invalid")]
    [InlineData("v16_import_sender_batch_id_with_rlo_and_control_character", "value.invalid")]
    [InlineData("v17_import_sender_batch_id_33_characters", "value.invalid")]
    // 別の医療機関の ID
    [InlineData("t1_order_patient_and_encounter_of_another_tenant", "reference.missing")]
    [InlineData("t2_link_patient_of_another_tenant", "reference.missing")]
    [InlineData("t3_order_author_of_another_tenant", "reference.missing")]
    [InlineData("t4_link_order_of_another_tenant", "reference.missing")]
    public async Task Lab_Import_RejectsEachTamperForTheIntendedRule(string tamper, string rule)
    {
        var x = await SeedLbScenarioAsync();
        var folder = await ExportOkAsync(x.S.Tenant);
        var target = await NewTargetAsync();
        var tampered = Clone(folder);
        LbScenario? cx = null;
        if (tamper.StartsWith('t'))
        {
            cx = await SeedLbScenarioAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);
            await ImportOkAsync(target, await ExportOkAsync(cx.S.Tenant));
        }

        var cBefore = cx is null ? null : await LabSnapshotAsync(target.Database, cx.S.Tenant.Id);
        var (files, line, field) = Tamper(tamper, x, tampered, cx);

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.True(exit != 0, $"{tamper}：拒まれなかった");
        Assert.True(output.Contains($"規則 {rule} ", StringComparison.Ordinal), $"{tamper}：規則 {rule} で拒まれなかった（出力：{output}）");
        // 規則がどの行で見つけるかを設計メモが決めていない細工は、候補のファイルのどれかが出ることだけを照らす（Issue447 と同じ形）
        if (line is not null)
            Assert.True(output.Contains($"{files[0]} の {line} 行目", StringComparison.Ordinal), $"{tamper}：ファイル {files[0]} の行の番号 {line} が出ない（出力：{output}）");
        else
            Assert.True(files.Any(file => output.Contains($"{file} の ", StringComparison.Ordinal)), $"{tamper}：ファイル {string.Join("・", files)} のどれも出ない（出力：{output}）");
        if (field is not null) Assert.True(output.Contains($"項目 {field} ", StringComparison.Ordinal), $"{tamper}：項目 {field} が出ない（出力：{output}）");
        Assert.DoesNotContain("PostgresException", output, StringComparison.Ordinal); // DB の外部キー・トリガーより先に、アプリの確かめが止める（20.8）
        await AssertNothingWrittenAsync(target, x.S.Tenant, tenantCreated: true);
        // 出力に、場面のすべての ID と受付番号・別の医療機関の場面の ID・細工で書き換えた値と書き換えた行の ID を出さない（20.8）
        AssertNoIdsOrTamperedValues(output, x, cx, TamperedValuesOf(folder, tampered));
        if (cx is not null)
            AssertLabSnapshotsEqual(cBefore!, await LabSnapshotAsync(target.Database, cx.S.Tenant.Id), "拒んだ取り込みの後の C");
    }

    /// <summary>細工を当て、(報告されるファイルの候補, 行の番号（決まっていなければ null）, 項目) を返す。</summary>
    private static (string[] Files, int? Line, string? Field) Tamper(string tamper, LbScenario x, string f, LbScenario? cx)
    {
        var gap = x.RoleGapAt; // 医師・医事職員・管理者一が職種を外されていた間（Q4。場面の最後に作った変更の履歴）
        JsonObject DraftOf(string orderId) => RowsOf(f, DraftFile).Single(r => (string?)r["labOrderId"] == orderId);
        JsonObject LinkOf(string reportId, int no) => RowsOf(f, LinkFile).Single(r => (string?)r["reportId"] == reportId && (int?)r["linkNo"] == no);
        JsonObject Report(string reportId) => RowsOf(f, ReportFile).Single(r => (string?)r["id"] == reportId);
        var clerk = x.S.Setup.ClerkStaffId.ToString();
        var otherDoctor = x.S.AdminStaff2.StaffId.ToString(); // 医師の職種も持つが、指示の作成者ではない

        // 指示とその子の行（中身・下書き・版・取消）の患者・受付を、そろえて書き換える
        int MoveOrder(string orderId, string patientId, string? encounterId = null)
        {
            var line = Edit(f, OrderFile, r => (string?)r["id"] == orderId, r =>
            {
                r["patientId"] = patientId;
                if (encounterId is not null) r["encounterId"] = encounterId;
            });
            foreach (var child in new[] { ContentFile, DraftFile, VersionFile, CancellationFile })
                if (RowsOf(f, child).Any(r => (string?)r["labOrderId"] == orderId))
                    Edit(f, child, r => (string?)r["labOrderId"] == orderId, r => r["patientId"] = patientId);
            return line;
        }

        switch (tamper)
        {
            case "a1_order_and_children_patient_rewritten_together":
                // O4（p3 の受付 eC の下書き）と子の行の患者を、そろえて p1 にした（DB の外部キーは通る。受付の患者と違う）
                return ([OrderFile], MoveOrder(x.O4, x.P1), "patientId");
            case "a2_order_encounter_missing":
                return ([OrderFile], Edit(f, OrderFile, r => (string?)r["id"] == x.O4, r => r["encounterId"] = Guid.NewGuid().ToString()), "encounterId");
            case "a3_order_service_date_differs_from_encounter":
                {
                    var line = Edit(f, OrderFile, r => (string?)r["id"] == x.O4, r => r["serviceDate"] = "2026-01-05");
                    Edit(f, ContentFile, r => (string?)r["labOrderId"] == x.O4, r => r["orderServiceDate"] = "2026-01-05"); // 中身の写しもそろえる（複合の外部キーを通す）
                    return ([OrderFile], line, "serviceDate");
                }

            case "a4_version_demographics_version_missing":
                return ([VersionFile], Edit(f, VersionFile, r => (string?)r["labOrderId"] == x.O1, r => r["patientDemographicsVersion"] = 99), "patientDemographicsVersion");
            case "a5_version_demographics_recorded_after_finalized":
                // O1 の版が、確定の後に記録した p1 の基本情報の版（場面の最後の連絡先の訂正）を指す
                return ([VersionFile], Edit(f, VersionFile, r => (string?)r["labOrderId"] == x.O1, r => r["patientDemographicsVersion"] = x.LaterDemographicsVersion), "patientDemographicsVersion");
            case "a6_link_demographics_version_missing":
                return ([LinkFile], Edit(f, LinkFile, r => (string?)r["reportId"] == x.R4, r => r["demographicsVersion"] = 99), "demographicsVersion");
            case "a7_order_author_unknown_staff":
                {
                    var unknown = Guid.NewGuid().ToString();
                    var line = Edit(f, OrderFile, r => (string?)r["id"] == x.O4, r => r["author"] = unknown);
                    Edit(f, ContentFile, r => (string?)r["labOrderId"] == x.O4, r => r["createdBy"] = unknown);
                    Edit(f, DraftFile, r => (string?)r["labOrderId"] == x.O4, r => r["author"] = unknown);
                    return ([OrderFile], line, "author");
                }

            case "a8_item_test_code_not_in_master":
                return ([ItemFile], Edit(f, ItemFile, r => (string?)r["testCode"] == Urine, r => r["testCode"] = "ZL9999"), "testCode");
            case "a9_report_import_not_in_export":
                return ([ReportFile], Edit(f, ReportFile, r => (string?)r["id"] == x.R3, r => r["importId"] = Guid.NewGuid().ToString()), "importId");
            case "a10_result_report_not_in_export":
                return ([ResultFile], Edit(f, ResultFile, r => (string?)r["reportId"] == x.R3, r => r["reportId"] = Guid.NewGuid().ToString()), "reportId");
            case "a11_report_source_not_in_export":
                return ([ReportFile], Edit(f, ReportFile, r => (string?)r["id"] == x.R3, r => r["sourceId"] = Guid.NewGuid().ToString()), "sourceId");
            case "a12_link_order_not_in_export":
                return ([LinkFile], Edit(f, LinkFile, r => (string?)r["reportId"] == x.R6, r => r["labOrderId"] = Guid.NewGuid().ToString()), "labOrderId");

            case "r1_order_created_by_a_clerk":
                {
                    // O4（下書き）の作成者を、子の行もそろえて医事職員にした（order.confirm を持たない）
                    var line = Edit(f, OrderFile, r => (string?)r["id"] == x.O4, r => r["author"] = clerk);
                    Edit(f, ContentFile, r => (string?)r["labOrderId"] == x.O4, r => r["createdBy"] = clerk);
                    Edit(f, DraftFile, r => (string?)r["labOrderId"] == x.O4, r => r["author"] = clerk);
                    return ([OrderFile], line, "author");
                }

            case "r2_content_created_before_the_author_held_the_role":
                return ([ContentFile], Edit(f, ContentFile, r => (string?)r["labOrderId"] == x.O4, r => r["createdAt"] = gap), "createdBy");
            case "r3_draft_discarded_before_the_author_held_the_role":
                return ([DraftFile], Edit(f, DraftFile, r => (string?)r["labOrderId"] == x.O5, r => r["discardedAt"] = gap), "discardedBy");
            case "r4_cancelled_before_the_author_held_the_role":
                return ([CancellationFile], Edit(f, CancellationFile, r => (string?)r["labOrderId"] == x.O3, r => r["cancelledAt"] = gap), "cancelledBy");
            case "r5_set_updated_before_the_staff_held_settings_update":
                return ([SetFile], Edit(f, SetFile, r => (string?)r["id"] == x.SetId, r => r["updatedAt"] = gap), "updatedBy");
            case "r6_source_updated_before_the_staff_held_settings_update":
                return ([SourceFile], Edit(f, SourceFile, r => (string?)r["id"] == x.SourceId.ToString(), r => r["updatedAt"] = gap), "updatedBy");
            case "r7_import_before_the_staff_held_lab_result_import":
                // R2・R3 の取り込み（自動の結び付けがないので、最初の結び付けの時刻の規則に当たらない）
                return ([ImportFile], Edit(f, ImportFile, r => (string?)r["id"] == (string?)Report(x.R3)["importId"], r => r["importedAt"] = gap), "importedBy");
            case "r8_rejection_before_the_staff_held_lab_result_import":
                return ([RejectionFile], Edit(f, RejectionFile, _ => true, r => r["rejectedAt"] = gap), "rejectedBy");
            case "r9_link_without_order_reviewed_by_a_clerk":
                return ([LinkFile], Edit(f, LinkFile, r => (string?)r["reportId"] == x.R4, r => r["reviewerStaffId"] = clerk), "reviewerStaffId");
            case "r10_manual_link_before_the_staff_held_lab_result_import":
                return ([LinkFile], Edit(f, LinkFile, r => (string?)r["reportId"] == x.R4, r => r["linkedAt"] = gap), "linkedBy");
            case "r11_unlink_before_the_staff_held_lab_result_import":
                return ([UnlinkFile], Edit(f, UnlinkFile, r => (string?)r["reportId"] == x.R2, r => r["unlinkedAt"] = gap), "unlinkedBy");

            case "o1_content_written_by_another_doctor":
                return ([ContentFile], Edit(f, ContentFile, r => (string?)r["labOrderId"] == x.O4, r => r["createdBy"] = otherDoctor), "createdBy");
            case "o2_draft_discarded_by_another_doctor":
                return ([DraftFile], Edit(f, DraftFile, r => (string?)r["labOrderId"] == x.O5, r => r["discardedBy"] = otherDoctor), "discardedBy");
            case "o3_open_order_on_a_cancelled_encounter":
                // O4（開いた下書き）を、患者もそろえて p2 の取り消した受付に移した
                return ([OrderFile], MoveOrder(x.O4, x.P2, x.S.EncounterIds[4]), "encounterId");
            case "o4_open_draft_on_a_finished_encounter":
                // O4（開いた下書き）を、患者もそろえて p1 の診察終了の受付に移した
                MoveOrder(x.O4, x.P1, x.S.EncounterIds[0]);
                return ([DraftFile, OrderFile], null, null);
            case "o5_version_without_draft":
                {
                    Rewrite(f, DraftFile, rows => rows.Where(r => (string?)r["labOrderId"] != x.O1).ToList());
                    return ([VersionFile, DraftFile], null, null);
                }

            case "o6_version_differs_from_draft":
                {
                    // O1 の版が、O1 の最初の途中の保存の中身（行1つ。完成している）を指す。下書きの最後の中身は2回目の保存の中身。
                    // O1 の中身は3つある（作成のときの空の中身（complete = false。lab-orders-and-nutrition-requests.md 6.2 の4）と、保存2回）ので、完成した中身から選ぶ
                    var last = (string)DraftOf(x.O1)["contentId"]!;
                    var first = (string)RowsOf(f, ContentFile).Single(r => (string?)r["labOrderId"] == x.O1 && (string?)r["id"] != last && (bool?)r["complete"] == true)["id"]!;
                    return ([VersionFile], Edit(f, VersionFile, r => (string?)r["labOrderId"] == x.O1, r => r["contentId"] = first), "contentId");
                }

            case "o7_test_name_differs_from_master":
                return ([ItemFile], Edit(f, ItemFile, r => (string?)r["testCode"] == Urine, r => r["testName"] = "架空の別の検査名"), "testName");
            case "o8_content_created_before_the_order":
                {
                    var created = RowsOf(f, OrderFile).Single(r => (string?)r["id"] == x.O4)["createdAt"];
                    return ([ContentFile], Edit(f, ContentFile, r => (string?)r["labOrderId"] == x.O4, r => r["createdAt"] = Shift(created, -10)), "createdAt");
                }

            case "o9_draft_discarded_before_last_saved":
                {
                    var saved = DraftOf(x.O5)["lastDraftedAt"];
                    return ([DraftFile], Edit(f, DraftFile, r => (string?)r["labOrderId"] == x.O5, r => r["discardedAt"] = Shift(saved, -10)), "discardedAt");
                }

            case "o10_content_complete_flag_wrong":
                // O4 の行のそろった中身（保存の中身）の complete を false にした（false の向き）。O4 の作成のときの空の中身は、もともと false なので対象にしない
                return ([ContentFile], Edit(f, ContentFile, r => (string?)r["labOrderId"] == x.O4 && (bool?)r["complete"] == true, r => r["complete"] = false), "complete");

            case "q1_report_source_differs_from_its_import":
                return ([ReportFile], Edit(f, ReportFile, r => (string?)r["id"] == x.R3, r => r["sourceId"] = x.OtherSourceId.ToString()), "sourceId");
            case "q2_result_import_differs_from_its_report":
                {
                    var otherImport = (string)Report(x.R3)["importId"]!;
                    return ([ResultFile], Edit(f, ResultFile, r => (string?)r["reportId"] == x.R1 && (string?)r["itemCode"] == "HBA1C", r => r["importId"] = otherImport), "importId");
                }

            case "q3_result_version_number_skipped":
                return ([ResultFile], Edit(f, ResultFile, r => (string?)r["reportId"] == x.R3, r => r["versionNumber"] = 2), "versionNumber");
            case "q4_import_counts_differ_from_reports":
                // R2・R3 の取り込み（照合できなかった2件）を、結び付いた1件・照合できなかった1件と書いた（足し算は合うので DB の CHECK は通る）
                return ([ImportFile, ReportFile], Edit(f, ImportFile, r => (string?)r["id"] == (string?)Report(x.R3)["importId"], r =>
                {
                    r["linkedCount"] = (int)r["linkedCount"]! + 1;
                    r["unmatchedCount"] = (int)r["unmatchedCount"]! - 1;
                }), null);

            case "l1_link_to_an_order_of_another_patient":
                // R1（p1）の結び付けの指示だけを、p2 の指示 O2 にした
                return ([LinkFile], Edit(f, LinkFile, r => (string?)r["reportId"] == x.R1, r => r["labOrderId"] = x.O2), "labOrderId");
            case "l2_unlink_patient_differs_from_link":
                return ([UnlinkFile], Edit(f, UnlinkFile, r => (string?)r["reportId"] == x.R2, r => r["patientId"] = x.P1), "patientId");
            case "l3_link_number_skipped":
                return ([LinkFile], Edit(f, LinkFile, r => (string?)r["reportId"] == x.R2 && (int?)r["linkNo"] == 2, r => r["linkNo"] = 3), "linkNo");
            case "l4_unlink_report_differs_from_link":
                return ([UnlinkFile], Edit(f, UnlinkFile, r => (string?)r["reportId"] == x.R2, r => r["reportId"] = x.R5), "reportId");
            case "l5_initial_link_time_differs_from_import":
                Edit(f, LinkFile, r => (string?)r["reportId"] == x.R1, r => r["linkedAt"] = Shift(r["linkedAt"], 10));
                return ([LinkFile, ReportFile], null, null);
            case "l6_auto_link_moved_to_another_patients_order":
                // R1 の自動の結び付けを、患者もそろえて p2 の指示 O2 に付け替えた（基本情報の版は p2 の版1。DB の外部キーは通る）。報告の患者番号は p1 のまま
                return ([LinkFile, ReportFile], Edit(f, LinkFile, r => (string?)r["reportId"] == x.R1, r =>
                {
                    r["patientId"] = x.P2;
                    r["labOrderId"] = x.O2;
                    r["demographicsVersion"] = 1;
                }), null);
            case "l7_auto_link_report_birth_date_rewritten":
                {
                    var line = LineOf(f, LinkFile, r => (string?)r["reportId"] == x.R1);
                    Edit(f, ReportFile, r => (string?)r["id"] == x.R1, r => r["subjectBirthDate"] = "1975-05-05");
                    return ([LinkFile, ReportFile], line, null);
                }

            case "l8_auto_link_report_collected_before_service_date":
                {
                    var line = LineOf(f, LinkFile, r => (string?)r["reportId"] == x.R1);
                    var serviceDate = (string)RowsOf(f, OrderFile).Single(r => (string?)r["id"] == x.O1)["serviceDate"]!;
                    var before = DateOnly.ParseExact(serviceDate, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    Edit(f, ReportFile, r => (string?)r["id"] == x.R1, r => r["collectedOn"] = before);
                    return ([LinkFile, ReportFile], line, null);
                }

            case "l9_manual_link_hides_a_patient_number_difference":
                // R2 の番号2（患者番号が違うので identityDiffer = true、理由つき）を、違いなし・理由なしにした
                return ([LinkFile], Edit(f, LinkFile, r => (string?)r["reportId"] == x.R2 && (int?)r["linkNo"] == 2, r =>
                {
                    r["identityDiffer"] = false;
                    r["reason"] = null;
                }), "identityDiffer");
            case "l10_manual_link_hides_a_collected_date_before_the_order":
                // R6（採取日だけが O7 の診療日より前。ほかの欄は合う）の結び付けを、違いなし・理由なしにした
                _ = LinkOf(x.R6, 1);
                return ([LinkFile], Edit(f, LinkFile, r => (string?)r["reportId"] == x.R6, r =>
                {
                    r["identityDiffer"] = false;
                    r["reason"] = null;
                }), "identityDiffer");
            case "l11_reviewer_is_not_the_order_author":
                return ([LinkFile], Edit(f, LinkFile, r => (string?)r["reportId"] == x.R1, r => r["reviewerStaffId"] = otherDoctor), "reviewerStaffId");
            case "l12_live_link_on_a_cancelled_order":
                {
                    // R5 の結び付けの取消を除いた（取り消した O6 に生きている結び付けが残る）
                    Rewrite(f, UnlinkFile, rows => rows.Where(r => (string?)r["reportId"] != x.R5).ToList());
                    return ([LinkFile, CancellationFile], null, null);
                }

            case "v1_unmatched_subject_name_with_rlo":
                return ([ReportFile], Edit(f, ReportFile, r => (string?)r["id"] == x.R3, r => r["subjectName"] = "試験‮花子"), "subjectName");
            case "v2_unmatched_subject_kana_with_rlo":
                return ([ReportFile], Edit(f, ReportFile, r => (string?)r["id"] == x.R3, r => r["subjectNameKana"] = "ｼｹﾝ‮ﾊﾅｺ"), "subjectNameKana");
            case "v3_item_name_with_zero_width_space":
                return ([ResultFile], Edit(f, ResultFile, r => (string?)r["reportId"] == x.R3, r => r["itemName"] = "Hb​A1c"), "itemName");
            case "v4_numeric_value_text_with_comma_decimal":
                return ([ResultFile], Edit(f, ResultFile, r => (string?)r["reportId"] == x.R3, r => r["valueText"] = "7,40"), "valueText");
            case "v5_numeric_value_text_with_fullwidth_digits":
                return ([ResultFile], Edit(f, ResultFile, r => (string?)r["reportId"] == x.R3, r => r["valueText"] = "８.００"), "valueText");
            case "v6_file_name_with_control_character":
                return ([ImportFile], Edit(f, ImportFile, r => (string?)r["id"] == (string?)Report(x.R3)["importId"], r => r["fileName"] = "result\u0001.csv"), "fileName");
            case "v7_cancellation_reason_with_control_character":
                return ([CancellationFile], Edit(f, CancellationFile, r => (string?)r["labOrderId"] == x.O3, r => r["reason"] = "取消\u0007の理由"), "reason");
            case "v8_link_reason_with_control_character":
                return ([LinkFile], Edit(f, LinkFile, r => (string?)r["reportId"] == x.R6, r => r["reason"] = "前日の検体\u001Bを当てた（試験）"), "reason");
            case "v9_unlink_reason_with_control_character":
                return ([UnlinkFile], Edit(f, UnlinkFile, r => (string?)r["reportId"] == x.R2, r => r["reason"] = "見直しの\u0000ため（試験）"), "reason");
            case "v16_import_sender_batch_id_with_rlo_and_control_character":
                // 送付番号は 4.2 の5 の書式（^[A-Za-z0-9-]{1,32}\z）。結果のファイルの入口では拒まれる、向きを変える文字と制御文字を混ぜた（20.5 の (V)）
                return ([ImportFile], Edit(f, ImportFile, r => (string?)r["id"] == (string?)Report(x.R3)["importId"], r => r["senderBatchId"] = "B-00\u202E02\u0007X"), "senderBatchId");
            case "v17_import_sender_batch_id_33_characters":
                return ([ImportFile], Edit(f, ImportFile, r => (string?)r["id"] == (string?)Report(x.R3)["importId"], r => r["senderBatchId"] = "B" + new string('9', 32)), "senderBatchId");
            case "v10_set_name_51_characters":
                return ([SetFile], Edit(f, SetFile, r => (string?)r["id"] == x.LongSetId, r => r["name"] = string.Concat(Enumerable.Repeat("脂", 51))), "name");
            case "v11_source_name_61_characters":
                return ([SourceFile], Edit(f, SourceFile, r => (string?)r["id"] == x.OtherSourceId.ToString(), r => r["name"] = string.Concat(Enumerable.Repeat("検", 61))), "name");
            case "v12_subject_birth_date_before_1900":
                return ([ReportFile], Edit(f, ReportFile, r => (string?)r["id"] == x.R3, r => r["subjectBirthDate"] = "1899-12-31"), "subjectBirthDate");
            case "v13_reference_low_as_a_json_number":
                return ([ResultFile], Edit(f, ResultFile, r => (string?)r["reportId"] == x.R3, r => r["referenceLow"] = 4.6), "referenceLow");
            case "v14_source_with_unknown_format":
                return ([SourceFile], Edit(f, SourceFile, r => (string?)r["id"] == x.OtherSourceId.ToString(), r => r["format"] = "hl7-v2"), "format");
            case "v15_report_patient_number_text_empty_string":
                return ([ReportFile], Edit(f, ReportFile, r => (string?)r["id"] == x.R3, r => r["patientNumberText"] = ""), "patientNumberText");

            case "t1_order_patient_and_encounter_of_another_tenant":
                // O4 と子の行の (受付, 患者) を、C の受付・患者にした（C の ID は C を作った後に読んだ値）
                return ([OrderFile], MoveOrder(x.O4, cx!.P3, cx.EC), null);
            case "t2_link_patient_of_another_tenant":
                return ([LinkFile], Edit(f, LinkFile, r => (string?)r["reportId"] == x.R4, r => r["patientId"] = cx!.P3), "patientId");
            case "t3_order_author_of_another_tenant":
                {
                    var foreign = cx!.S.Setup.PhysicianStaff.StaffId.ToString();
                    var line = Edit(f, OrderFile, r => (string?)r["id"] == x.O4, r => r["author"] = foreign);
                    Edit(f, ContentFile, r => (string?)r["labOrderId"] == x.O4, r => r["createdBy"] = foreign);
                    Edit(f, DraftFile, r => (string?)r["labOrderId"] == x.O4, r => r["author"] = foreign);
                    return ([OrderFile], line, "author");
                }

            case "t4_link_order_of_another_tenant":
                return ([LinkFile], Edit(f, LinkFile, r => (string?)r["reportId"] == x.R6, r => r["labOrderId"] = cx!.O7), "labOrderId");

            default:
                throw new InvalidOperationException(tamper);
        }
    }

    [Fact]
    [Trait("Req", "#733-5")]
    [Trait("Hazard", "HZ-529")]
    public async Task Lab_Import_RefusesAResultRowThatCarriesValueNumeric()
    {
        // 値の数は書き出さない（20.4）。valueNumeric の項目を足した行（文字 7.40 に数 74）は、知らない項目として何も書かずに拒む
        var x = await SeedLbScenarioAsync();
        var original = await ExportOkAsync(x.S.Tenant);
        var folder = Clone(original);
        var line = Edit(folder, ResultFile, r => (string?)r["valueText"] == "7.40", r => r["valueNumeric"] = "74.000000");
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit != 0, "valueNumeric を持つ行が取り込まれた");
        Assert.True(output.Contains($"{ResultFile} の {line} 行目", StringComparison.Ordinal), $"行の番号が出ない（出力：{output}）");
        // 知らない項目は、読み手（Kernel の PortableFolderReader）が規則 field.unknown で、項目の名前を出さずに拒む（ファイルから来た項目の名前は出さない。
        // tenant-export.md 20.4 の「知らない項目として拒む（5.4 の決まりのとおり）」、TenantExportRejectionReasonTests の "b"）
        Assert.True(output.Contains("規則 field.unknown ", StringComparison.Ordinal), $"知らない項目として拒まれなかった（出力：{output}）");
        await AssertNothingWrittenAsync(target, x.S.Tenant, tenantCreated: true);
        AssertNoIdsOrTamperedValues(output, x, null, TamperedValuesOf(original, folder));
    }

    // ======================= 4b. 拒まないこと（20.9 の4 の (iv)。(i)(ii)(iii)(v) は往復の場面にある） =======================

    [Fact]
    [Trait("Req", "#733-5")]
    [Trait("Hazard", "HZ-310")]
    public async Task Lab_Import_AcceptsALinkWhoseDemographicsVersionWasRecordedAfterTheLinkTime()
    {
        // 取り込みの途中で基本情報が直された形：R4 の結び付けの linkedAt を、指す基本情報の版の recordedAt の1マイクロ秒前にした（20.5 の「確かめないもの」の4つ目）
        var x = await SeedLbScenarioAsync();
        var folder = Clone(await ExportOkAsync(x.S.Tenant));
        var link = RowsOf(folder, LinkFile).Single(r => (string?)r["reportId"] == x.R4);
        var recorded = RowsOf(folder, "patients/demographics_version.ndjson")
            .Single(r => (string?)r["patientId"] == x.P3 && (int?)r["version"] == (int?)link["demographicsVersion"])["recordedAt"];
        Edit(folder, LinkFile, r => (string?)r["reportId"] == x.R4, r => r["linkedAt"] = Shift(recorded, -10));

        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit == 0, $"正しい操作で作れる結び付けが拒まれた：{output}");
    }

    // ======================= 4c. 照合の規則の呼ぶ順（PM の申し送り。20.3 の3つの関数） =======================

    [Fact]
    [Trait("Req", "#733-5")]
    [Trait("Hazard", "HZ-308")]
    public async Task Lab_Matching_AReportOnACancelledOrderWithADifferentBirthDateIsStillOrderCancelled()
    {
        // 取り消された指示を指し、生年月日も違う報告は、今と同じ order-cancelled（状態の照らしが本人と検体の照らしより先。20.3、PR #734 のコードの確かめの推奨1）
        var x = await SeedLbScenarioAsync();
        var (number, _) = await IdentityOfAsync(Root.Database, x.P1);
        await OkJsonAsync(await PostLabFileAsync(x.S.Setup.Clerk, LabFile("B-0009", SourceCode, null,
            Row("Z-9", x.O3, number, "1960-01-01", x.Today, "LDL", "LDLコレステロール", "N", "150", "mg/dL", "70", "139")), "result-0009.csv"));
        Assert.Equal(["order-cancelled"], await TextsAsync(Root.Database, "SELECT unmatched_reason FROM orders.lab_report WHERE tenant_id = @t AND accession_no = 'Z-9'", ("t", x.S.Tenant.Id)));

        // 書き出して取り込んでも、照合できなかった理由は変わらない（取り込みは理由を計算し直さない）
        var (target, _) = await RoundTripAsync(x.S.Tenant);
        Assert.Equal(["order-cancelled"], await TextsAsync(target.Database, "SELECT unmatched_reason FROM orders.lab_report WHERE tenant_id = @t AND accession_no = 'Z-9'", ("t", x.S.Tenant.Id)));
    }

    // ======================= 5. DB の守り（20.9 の5） =======================

    [Fact]
    [Trait("Req", "#733-5")]
    [Trait("Hazard", "HZ-308")]
    public async Task Lab_Database_InTheImportedTenantForeignKeysAndTriggersStillRefuseTheTamperedLinkRows()
    {
        // 取り込み先の医療機関で、(L) の1・2・3行目と最後の行に当たる行を、所有者の接続で直接入れると、DB の外部キー・トリガーが拒む
        // （アプリの確かめが外れても2つ目の守りが効く。アプリの確かめを実際に外して試験が DB の例外で落ちることは、実装の PR で壊して確かめる。15.9）
        var x = await SeedLbScenarioAsync();
        var (target, _) = await RoundTripAsync(x.S.Tenant);
        var t = x.S.Tenant.Id;
        var staff = x.S.Setup.ClerkStaffId;
        var doctor = x.S.Setup.PhysicianStaff.StaffId;

        async Task RefusedAsync(string because, string sql, params (string, object)[] parameters)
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
            _ = because;
        }

        const string InsertLink = """
            INSERT INTO orders.lab_result_link (tenant_id, id, report_id, link_no, patient_id, lab_order_id, reviewer_staff_id, method, demographics_version, identity_differ, reason, linked_by, linked_at, request_id)
            VALUES (@t, gen_random_uuid(), @r, @n, @p, @o, @rv, 'manual', 1, true, '試験の理由', @s, now(), gen_random_uuid())
            """;
        // (L) の1行目：R3 を、p1 として p2 の指示 O2 に結び付ける（複合の外部キー）
        await RefusedAsync("別の患者の指示", InsertLink, ("r", Guid.Parse(x.R3)), ("n", (short)1), ("p", Guid.Parse(x.P1)), ("o", Guid.Parse(x.O2)), ("rv", doctor), ("s", staff));
        // (L) の2行目：R2 に番号4（番号3がない）
        await RefusedAsync("番号の欠け", InsertLink, ("r", Guid.Parse(x.R2)), ("n", (short)4), ("p", Guid.Parse(x.P2)), ("o", Guid.Parse(x.O2)), ("rv", doctor), ("s", staff));
        // (L) の3行目：R2 の番号2の結び付けの取消を、p1 として入れる
        var link2 = Guid.Parse((await TextsAsync(target.Database, "SELECT id::text FROM orders.lab_result_link WHERE report_id = @r AND link_no = 2", ("r", Guid.Parse(x.R2)))).Single());
        await RefusedAsync("取消の患者違い", """
            INSERT INTO orders.lab_result_unlink (tenant_id, link_id, report_id, patient_id, reason, unlinked_by, unlinked_at, request_id)
            VALUES (@t, @l, @r, @p, '試験の理由', @s, now(), gen_random_uuid())
            """, ("l", link2), ("r", Guid.Parse(x.R2)), ("p", Guid.Parse(x.P1)), ("s", staff));
        // (L) の最後の行：取り消した O3 に結び付ける
        await RefusedAsync("取り消した指示", InsertLink, ("r", Guid.Parse(x.R3)), ("n", (short)1), ("p", Guid.Parse(x.P1)), ("o", Guid.Parse(x.O3)), ("rv", doctor), ("s", staff));
    }

    // ======================= 6. 医療機関の分離（20.9 の6。HZ-302） =======================

    [Fact]
    [Trait("Req", "#733-5")]
    [Trait("Hazard", "HZ-302")]
    [Trait("Hazard", "HZ-308")]
    public async Task Lab_Export_ContainsNoLabRowOfOtherTenantAndImportDoesNotTouchOtherTenants()
    {
        var a = await SeedLbScenarioAsync();
        var b = await SeedLbScenarioAsync("kakuu-02", "架空第二クリニック", MarkerB, 20);
        var c = await SeedLbScenarioAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);
        var folder = await ExportOkAsync(a.S.Tenant);

        var raw = RawOf(folder);
        foreach (var id in new[] { b.O1, b.O2, b.O3, b.O4, b.O5, b.O6, b.O7, b.V1, b.R1, b.R2, b.R3, b.R4, b.R5, b.R6, b.SetId, b.SourceId.ToString(), b.P1, b.P2, b.P3 })
            Assert.DoesNotContain(id, raw, StringComparison.Ordinal);
        foreach (var file in LabFiles)
            foreach (var row in RowsOf(folder, file))
                Assert.True(!row.ToJsonString().Contains(b.S.Tenant.Id.ToString(), StringComparison.Ordinal), $"{file} に別の医療機関の印が出た");
        foreach (var (table, file) in LabTables.Zip(LabFiles))
            Assert.Equal(await CountAsync(Root.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", a.S.Tenant.Id)), RowsOf(folder, file).Count);

        // C の入った DB に A を取り込んでも、C の検査の行は変わらない（検査会社の符号 LABX が同じでも、A の医療機関の別の行になる）
        var target = await NewTargetAsync();
        await ImportOkAsync(target, await ExportOkAsync(c.S.Tenant));
        var cBefore = await LabSnapshotAsync(target.Database, c.S.Tenant.Id);
        await ImportOkAsync(target, folder);
        AssertLabSnapshotsEqual(cBefore, await LabSnapshotAsync(target.Database, c.S.Tenant.Id), "A を取り込んだ後の C");
        AssertLabSnapshotsEqual(await LabSnapshotAsync(Root.Database, a.S.Tenant.Id), await LabSnapshotAsync(target.Database, a.S.Tenant.Id), "取り込み先の A");
    }

    // ======================= 7. 古い版（受入条件6。20.6） =======================

    /// <summary>今の書き出しを、検査が範囲の外だった版（<see cref="PreviousFormatVersion"/>）の形に直す：検査の15と依頼の5のファイルと目録の行を除き、scope.excluded に orders_lab を戻し、版を下げる。</summary>
    internal static void MakeVersionWithoutLab(string folder)
    {
        // 版17で足した病名の取消のファイル（#470）を先に除く（古い版を名乗りながら取消のファイルを持つ書き出しは拒まれる）
        Issue345FormatVersionTests.MakeVersion16(folder);
        // 栄養指導の依頼の5表（#537）も、検査と同じ版から書き出しに入る（tenant-export.md 20節。Issue733NutritionExportTests）ので、古い版には無い
        var removed = LabFiles.Concat(Issue733NutritionExportTests.NutritionFiles).ToArray();
        foreach (var path in removed)
            File.Delete(Path.Combine(folder, path));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = PreviousFormatVersion;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => removed.Contains((string?)f!["path"])).ToList())
                files.Remove(entry);
            m["scope"]!["excluded"]!.AsArray().Add(new JsonObject
            {
                ["area"] = "orders_lab", ["reason"] = "検査の指示と検査のセット（Orders の lab_order など8表。#532）。範囲に足すのは後続のチケット（lab-orders-and-nutrition-requests.md 13節）",
            });
        });
    }

    [Fact]
    [Trait("Req", "#733-6")]
    [Trait("Hazard", "HZ-310")]
    public async Task Lab_Import_AnOldFormatExportIsReadAsWithoutLabAndAnOldFormatExportWithLabFilesIsRefused()
    {
        var x = await SeedLbScenarioAsync();
        var folder = await ExportOkAsync(x.S.Tenant);

        // (i) 古い版の書き出しは、検査0件で取り込め、「検査の指示・結果は書き出しにない」を知らせる
        var old = Clone(folder);
        MakeVersionWithoutLab(old);
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, old);
        Assert.True(exit == 0, $"古い版の書き出しが取り込めない：{output}");
        foreach (var table in LabTables)
            Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", x.S.Tenant.Id)));
        Assert.True(output.Contains("orders.lab_not_in_export", StringComparison.Ordinal), $"「検査の指示・結果は書き出しにない」の知らせが出ない（20.6）：{output}");
        AssertNoValues(output, x);

        // (ii) 古い版を名乗りながら検査のファイルを持つ書き出しは拒む（何も書かない）
        var lying = Clone(folder);
        RewriteManifest(lying, m => m["formatVersion"] = PreviousFormatVersion);
        var refused = await NewTargetAsync();
        var (refusedExit, refusedOutput) = await ImportAsync(refused, lying);
        Assert.True(refusedExit != 0, "古い版を名乗って検査のファイルを持つ書き出しが取り込まれた");
        await AssertNothingWrittenAsync(refused, x.S.Tenant, tenantCreated: false);
        AssertNoIdsOrTamperedValues(refusedOutput, x, null, []);
    }

    // ======================= 8. 乱数で操作の順番を入れ替えても成り立つ（design-and-verification.md の3.5） =======================

    [Theory]
    [Trait("Req", "#733-5")]
    [Trait("Hazard", "HZ-308")]
    [InlineData(7331)]
    [InlineData(7332)]
    public async Task Lab_RoundTrip_RandomOperationOrderNeverBindsALabResultToAnotherPatientOrOrder(int seed)
    {
        var random = new Random(seed);
        var trail = new List<string>();
        string Trail() => $"種 {seed}、操作 {string.Join(",", trail)}";

        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var db = Root.Database;
        var t = s.Tenant.Id;
        var doc = s.Setup.Physician;
        await LoadLabMasterAsync(s.Tenant, db);
        var release = await LabReleaseOfAsync(db, t);
        await OkJsonAsync(await s.Admin1.PostAsync("/api/admin/lab-result-sources", new JsonObject { ["code"] = SourceCode, ["name"] = "架空検査センター", ["format"] = "zero-fictional-v1", ["active"] = true }));
        var today = (await TextsAsync(db, "SELECT (now() AT TIME ZONE 'Asia/Tokyo')::date::text")).Single();
        var patients = new[] { s.PatientIds[0], s.PatientIds[1] };
        var encounters = new Dictionary<string, string>();
        foreach (var p in patients) encounters[p] = await NewEncounterAsync(s.Setup, p, s);
        var orders = new List<(string Id, string Patient)>();
        var reports = new List<string>();
        var batch = 0;

        for (var step = 0; step < 14; step++)
        {
            var p = patients[random.Next(patients.Length)];
            switch (random.Next(4))
            {
                case 0:
                    {
                        var (id, _) = await FinalizedLabAsync(doc, release, encounters[p], p);
                        orders.Add((id, p));
                        trail.Add($"指示({Array.IndexOf(patients, p)})");
                        break;
                    }

                case 1 when orders.Count > 0:
                    {
                        // 指示の識別子と患者番号を、合う・別の患者の、のどちらかで組んだ報告を取り込む
                        var (orderId, owner) = orders[random.Next(orders.Count)];
                        var claimed = random.Next(2) == 0 ? owner : patients[random.Next(patients.Length)];
                        var (number, birth) = await IdentityOfAsync(db, claimed);
                        var accession = $"RND-{++batch}";
                        await OkJsonAsync(await PostLabFileAsync(s.Setup.Clerk, LabFile($"B-{batch:D4}", SourceCode, null,
                            Row(accession, orderId, number, birth, today, "HBA1C", "HbA1c", "N", "6.50", "%", "4.6", "6.2")), $"result-{batch:D4}.csv"));
                        reports.Add(await ReportIdAsync(db, t, accession));
                        trail.Add($"報告({orders.FindIndex(o => o.Id == orderId)},{Array.IndexOf(patients, claimed)})");
                        break;
                    }

                case 2 when reports.Count > 0 && orders.Count > 0:
                    {
                        // 生きている結び付けのない報告を、手で指示に結び付ける（理由つき）
                        var report = reports[random.Next(reports.Count)];
                        var live = await CountAsync(db, "SELECT count(*) FROM orders.lab_result_link l WHERE l.report_id = @r AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.link_id = l.id)", ("r", Guid.Parse(report)));
                        if (live > 0) break;
                        var next = (int)await CountAsync(db, "SELECT count(*) FROM orders.lab_result_link WHERE report_id = @r", ("r", Guid.Parse(report))) + 1;
                        var (orderId, owner) = orders[random.Next(orders.Count)];
                        await LinkAsync(s.Setup.Clerk, report, owner, next, orderId, null, "試験の手の結び付け");
                        trail.Add($"結び付け({reports.IndexOf(report)})");
                        break;
                    }

                case 3 when reports.Count > 0:
                    {
                        // 生きている結び付けを取り消す
                        var report = reports[random.Next(reports.Count)];
                        var live = await TextsAsync(db, "SELECT l.link_no::text || ' ' || l.patient_id::text FROM orders.lab_result_link l WHERE l.report_id = @r AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.link_id = l.id)", ("r", Guid.Parse(report)));
                        if (live.Count == 0) break;
                        var parts = live[0].Split(' ');
                        await UnlinkAsync(s.Setup.Clerk, report, int.Parse(parts[0], CultureInfo.InvariantCulture), parts[1], "試験の取消");
                        trail.Add($"取消({reports.IndexOf(report)})");
                        break;
                    }
            }
        }

        var original = await LabSnapshotAsync(db, t);
        var (target, _) = await RoundTripAsync(s.Tenant);
        AssertLabSnapshotsEqual(original, await LabSnapshotAsync(target.Database, t), Trail());

        // 取り込み先のどの結び付けも、指示の患者と結び付けの患者が同じで、同じ医療機関の行を指す
        Assert.True(await CountAsync(target.Database, """
            SELECT count(*) FROM orders.lab_result_link l JOIN orders.lab_order o ON o.id = l.lab_order_id
            WHERE l.tenant_id = @t AND (o.patient_id <> l.patient_id OR o.tenant_id <> l.tenant_id)
            """, ("t", t)) == 0, $"別の患者・別の医療機関の指示に結び付いた結果がある：{Trail()}");
        Assert.True(await CountAsync(target.Database, """
            SELECT count(*) FROM orders.lab_result_unlink u JOIN orders.lab_result_link l ON l.id = u.link_id
            WHERE u.tenant_id = @t AND (u.patient_id <> l.patient_id OR u.report_id <> l.report_id)
            """, ("t", t)) == 0, $"結び付けと患者・報告の違う取消がある：{Trail()}");
    }
}
