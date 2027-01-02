using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using N = Zero.Api.Tests.Orders.Issue1629OrderNumbers;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 検体の採取の記録・取り違えの記録・検査の紙・番号で探す口（#1629 の分け方の2つ目、リスクA、ADR-0068）の受入試験の共通部分。
/// 実装より先に qa が、実装者とは独立に書いた（実装前の受入テスト）。設計は docs/specs/specimen-collection.md（3.2〜3.5・4・5・6・7・11.1）。
/// Orders の型は参照せず、HTTP の形と DB の表（設計メモ 3節の名前）だけを使う。
///
/// 場面：P1・P1'（P2。同じカナ）が今日の受付を1つずつ持ち、それぞれに「当日」の検査の指示（HbA1c＝血液・尿一般＝尿）がある。看護師は2人。
/// 番号は DB から読む（画面と紙に出た番号だけで往復することは、通し試験 web/e2e/specimen-round-trip.e2e.ts が確かめる）。
///
/// 設計メモが決めていなくて推測した点（食い違えば、設計メモかこのファイルのどちらかを直す）：
/// S1 職員の項目（collectedBy・voidedBy・reportedBy・recordedBy）は、今ある unlinkedBy などと同じ {staffId, displayName}。
/// S2 取り違えの 409（lab-order-has-results）の reportIds は、本文の最上位の文字の配列（受付の取消の remainingRecordKinds と同じ）。
/// S3 番号の形の誤りを、採取を記録する口に送ったときの符号は、4.2 の2（409 lab-order-number-mismatch）と 7節の表（400 lab-order-number-invalid）のどちらにも読めるので、どちらでもよいとする。
///    下書きの指示には番号がないので、記録の口では 4.2 の2（番号の違い）と5（lab-order-not-finalized）のどちらで止まってもよいとする。
/// S4 過去の記録の検査の指示の項目は、labOrderId を持つ物として本文の中から探す（#532 の G3 と同じ）。
/// </summary>
public abstract class Issue1629SpecimenTestBase : Issue1169SpecimenDoubtTestBase
{
    protected const string Blood = "blood";
    protected const string UrineSpecimen = "urine";
    protected const string OtherSpecimen = "other";
    protected const string OtherTest = "ZL9005";
    protected const string Ordered = "Ordered";
    protected const string Collected = "SpecimenCollected";
    protected const string HasResult = "ResultAvailable";
    protected const string MixupReason = "specimen-mixup";

    /// <summary>理由の文の目印。応答・監査・紙・ログに出ないことを照らすので、ほかの架空の値に現れない文字にする。</summary>
    protected const string SecretReason = "架空の理由の目印：管のラベルの貼り違い";

    protected sealed record LabOrder(string Id, string Version, string Number, string P, string E);

    protected sealed record ScCtx(LrCtx C, LabOrder O1, LabOrder O2, Browser Nurse, TestStaff NurseStaff, Browser Nurse2, TestStaff Nurse2Staff)
    {
        public Setup S => C.S;
        public Browser Doctor => C.S.Physician;
        public Browser Clerk => C.S.Clerk;
        public string P1 => C.P1;
        public string P2 => C.P2;
        public string E1 => C.E1;
        public string E2 => C.E2;
    }

    // ---------- 準備 ----------

    protected async Task<ScCtx> ScSetupAsync(string tenantCode = "kakuu-01", string tenantName = "架空第一クリニック")
    {
        var s = await SetUpReceptionAsync(tenantCode, tenantName);
        var m = await SeedLabMasterAsync(s.Tenant);
        // 「その他」の検体の、使える検査（共通のマスタの「その他」は使えない検査だけなので足す）
        await ExecAdminAsync("""
            INSERT INTO orders.lab_test (tenant_id, release_id, release_kind, code, name, name_kana, specimen, available)
            VALUES (@t, @r, 'lab', @c, '便潜血', 'ベンセンケツ', 'other', true)
            """, ("t", s.Tenant.Id), ("r", m.Release), ("c", OtherTest));
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s));
        var source = await SeedSourceAsync(s.Tenant, SourceCode);
        var o1 = await OrderAsync(s, m, p1.Id, e1);
        var o2 = await OrderAsync(s, m, p2.Id, e2);
        var (nurse, nurseStaff) = await LoginStaffAsync(s.Tenant, "test-user-61", "架空 看子", Role.Nurse);
        var (nurse2, nurse2Staff) = await LoginStaffAsync(s.Tenant, "test-user-62", "架空 護", Role.Nurse);
        var c = new LrCtx(s, m, p1.Id, p1.Number, e1, p2.Id, p2.Number, e2, source, await TodayAsync(), o1.Id, o1.Version, o2.Id, o2.Version);
        return new ScCtx(c, o1, o2, nurse, nurseStaff, nurse2, nurse2Staff);
    }

    /// <summary>確定した指示を1件作る。既定は「当日」の HbA1c（血液）と尿一般（尿）。</summary>
    protected async Task<LabOrder> OrderAsync(Setup s, LabMaster m, string patient, string encounter, string[]? codes = null, string timing = "same_day", string? on = null)
    {
        var (id, revision) = await CreateLabOkAsync(s.Physician, encounter, patient);
        var items = (codes ?? [Hba1c, Urine]).Select((code, i) => LabItem(m, i + 1, code)).ToArray();
        revision = await SaveLabOkAsync(s.Physician, id, LabSaveBody(patient, encounter, revision, timing, "outside", on, items));
        var version = await FinalizeLabOkAsync(s.Physician, id, patient, encounter, revision);
        return new LabOrder(id, version, await N.TextOfAsync(Root.Database, id), patient, encounter);
    }

    protected Task<LabOrder> OrderAsync(ScCtx x, string patient, string encounter, string[]? codes = null, string timing = "same_day", string? on = null) =>
        OrderAsync(x.S, x.C.M, patient, encounter, codes, timing, on);

    /// <summary>その患者の、別の診療科の今日の受付（1人に今日の受付を2つ作る）。</summary>
    protected static Task<string> SecondVisitAsync(ScCtx x, string patient) =>
        CreateOkAsync(x.Clerk, CreateBody(patient, x.S, x.S.Diabetes, sameDayReason: "架空の理由：別の診療科の受診"));

    protected async Task<int> ExecAdminAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var replica = new NpgsqlCommand("SET LOCAL session_replication_role = replica", connection, tx)) await replica.ExecuteNonQueryAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection, tx);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        var rows = await command.ExecuteNonQueryAsync(Ct);
        await tx.CommitAsync(Ct);
        return rows;
    }

    /// <summary>
    /// 時計を days 日進めたのと同じ形にする：受付・検査の指示・採取・無効・取り違えの日付と時刻を、その日数だけ過去へずらす（どれも DB の now() で決まり、API から過去に作れないため）。
    /// 結果の報告と結び付けはずらさない（採取日は試験が渡す）。
    /// </summary>
    protected async Task AgeSpecimensAsync(ScCtx x, int days)
    {
        foreach (var set in new[]
                 {
                     "reception.encounter SET service_date = service_date - @d, accepted_at = accepted_at - make_interval(days => @d)",
                     "orders.lab_order SET service_date = service_date - @d, created_at = created_at - make_interval(days => @d)",
                     "orders.lab_order_content SET order_service_date = order_service_date - @d, created_at = created_at - make_interval(days => @d)",
                     "orders.lab_order_version SET finalized_at = finalized_at - make_interval(days => @d)",
                     "orders.lab_specimen_collection SET collected_at = collected_at - make_interval(days => @d)",
                     "orders.lab_specimen_collection_void SET voided_at = voided_at - make_interval(days => @d)",
                     "orders.lab_order_specimen_mixup SET reported_at = reported_at - make_interval(days => @d)",
                 })
            await ExecAdminAsync($"UPDATE {set} WHERE tenant_id = @t", ("d", days), ("t", x.S.Tenant.Id));
    }

    // ---------- 口を呼ぶ（5節） ----------

    protected static JsonArray Texts(params string[] values) => new(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());

    protected static Task<HttpResponseMessage> FindAsync(Browser browser, string encounterId, string orderNumber, string? accessReason = null) =>
        browser.PostAsync($"{Enc}/{encounterId}/lab-orders/find-by-number", new JsonObject { ["orderNumber"] = orderNumber, ["accessReason"] = accessReason });

    protected static JsonObject CollectBody(LabOrder o, string encounterId, params string[] specimens) => new()
    {
        ["requestId"] = Guid.NewGuid().ToString(),
        ["patientId"] = o.P,
        ["encounterId"] = encounterId,
        ["expectedVersionId"] = o.Version,
        ["orderNumber"] = o.Number,
        ["specimens"] = Texts(specimens),
        ["accessReason"] = null,
    };

    protected static Task<HttpResponseMessage> CollectAsync(Browser browser, string labOrderId, JsonObject body) => browser.PostAsync($"{Lab}/{labOrderId}/collections", body);

    /// <summary>採取を記録し（201）、応答を返す。受付を省けば、指示の受付で採る。</summary>
    protected static async Task<JsonNode> CollectOkAsync(Browser browser, LabOrder o, string[] specimens, string? encounterId = null) =>
        await CreatedJsonAsync(await CollectAsync(browser, o.Id, CollectBody(o, encounterId ?? o.E, specimens)));

    /// <summary>1種類の検体の採取を記録し、その採取の ID を返す。</summary>
    protected static async Task<string> CollectOneAsync(Browser browser, LabOrder o, string specimen = Blood, string? encounterId = null) =>
        (string)SpecimenOf(await CollectOkAsync(browser, o, [specimen], encounterId), specimen)["collection"]!["collectionId"]!;

    protected static JsonObject VoidBody(LabOrder o, string cause, string? encounterId = null, string reason = SecretReason) => new()
    {
        ["requestId"] = Guid.NewGuid().ToString(),
        ["patientId"] = o.P,
        ["encounterId"] = encounterId ?? o.E,
        ["cause"] = cause,
        ["reason"] = reason,
        ["accessReason"] = null,
    };

    protected static Task<HttpResponseMessage> VoidAsync(Browser browser, string collectionId, JsonObject body) =>
        browser.PostAsync($"/api/lab-specimen-collections/{collectionId}/void", body);

    protected static async Task<JsonNode> VoidOkAsync(Browser browser, LabOrder o, string collectionId, string cause = "unusable", string? encounterId = null) =>
        await OkJsonAsync(await VoidAsync(browser, collectionId, VoidBody(o, cause, encounterId)));

    /// <summary>取り違えの記録の本文。受付は指示の受付。採取を記録していない検体なら collectionId は null で、latest が「画面に出ている最も新しい採取」。</summary>
    protected static JsonObject MixupBody(LabOrder o, string specimen, string? collectionId, string? latest = null, string reason = SecretReason) => new()
    {
        ["requestId"] = Guid.NewGuid().ToString(),
        ["patientId"] = o.P,
        ["encounterId"] = o.E,
        ["specimen"] = specimen,
        ["collectionId"] = collectionId,
        ["latestCollectionId"] = latest,
        ["reason"] = reason,
        ["accessReason"] = null,
    };

    protected static Task<HttpResponseMessage> MixupAsync(Browser browser, string labOrderId, JsonObject body) => browser.PostAsync($"{Lab}/{labOrderId}/specimen-mixups", body);

    protected static async Task<JsonNode> MixupOkAsync(Browser browser, LabOrder o, string specimen, string? collectionId, string? latest = null) =>
        await CreatedJsonAsync(await MixupAsync(browser, o.Id, MixupBody(o, specimen, collectionId, latest)));

    protected static JsonObject PrintBody(LabOrder o, string? encounterId = null) => new()
    {
        ["patientId"] = o.P,
        ["encounterId"] = encounterId ?? o.E,
        ["expectedVersionId"] = o.Version,
        ["accessReason"] = null,
    };

    protected static Task<HttpResponseMessage> PrintAsync(Browser browser, string labOrderId, JsonObject body) => browser.PostAsync($"{Lab}/{labOrderId}/label-prints", body);

    /// <summary>本文の1項目だけを差し替える。</summary>
    protected static JsonObject With(JsonObject body, string field, JsonNode? value)
    {
        Assert.True(body.ContainsKey(field), $"本文に {field} がない（試験の書き誤り）");
        body[field] = value;
        return body;
    }

    protected static async Task<JsonNode> CreatedJsonAsync(HttpResponseMessage response) => await JsonAsync(response, HttpStatusCode.Created);

    protected static async Task<JsonNode> OkJsonAsync(HttpResponseMessage response) => await JsonAsync(response, HttpStatusCode.OK);

    private static async Task<JsonNode> JsonAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        using (response)
        {
            var raw = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == expected, $"{response.RequestMessage?.RequestUri?.OriginalString} が {(int)expected} でなく {(int)response.StatusCode}：{raw}");
            return JsonNode.Parse(raw)!;
        }
    }

    // ---------- 検体ごとの状態を読む（5.1） ----------

    protected static JsonNode SpecimenOf(JsonNode order, string specimen)
    {
        Assert.True(order["specimens"] is JsonArray, "応答に specimens の配列がない");
        return order["specimens"]!.AsArray().Single(s => (string)s!["specimen"]! == specimen)!;
    }

    protected static string[] SpecimenNames(JsonNode order) => order["specimens"]!.AsArray().Select(s => (string)s!["specimen"]!).Order(StringComparer.Ordinal).ToArray();

    /// <summary>生きている採取の ID。ないときは null（項目がないのを「ない」と読まない）。</summary>
    protected static string? LiveOf(JsonNode order, string specimen)
    {
        var row = SpecimenOf(order, specimen).AsObject();
        Assert.True(row.ContainsKey("collection"), "検体の行に collection の項目がない");
        return (string?)row["collection"]?["collectionId"];
    }

    /// <summary>「本日の検査」の読み（7.4）の、その指示の行。なければ null。</summary>
    protected static async Task<JsonNode?> DueOrderAsync(Browser browser, string encounterId, string labOrderId)
    {
        var due = await OkJsonAsync(await DueAsync(browser, encounterId));
        return due["items"]!.AsArray().SingleOrDefault(o => (string)o!["labOrderId"]! == labOrderId);
    }

    /// <summary>受付の指示の一覧（確定した指示か、取り消した指示）の行。</summary>
    protected static async Task<JsonNode> ListedOrderAsync(Browser browser, LabOrder o, string array = "finalized") =>
        (await ListLabOkAsync(browser, o.E))[array]!.AsArray().Single(r => (string)r!["labOrderId"]! == o.Id)!;

    /// <summary>過去の記録の、その指示の項目（S4）。</summary>
    protected static async Task<JsonObject> HistoryOrderAsync(Browser browser, LabOrder o, string query = "")
    {
        var history = await OkJsonAsync(await HistoryRawAsync(browser, o.P, query));
        var rows = ObjectsWith(history, "labOrderId", o.Id).Where(r => r.ContainsKey("specimens")).ToArray();
        Assert.True(rows.Length == 1, $"過去の記録に、検体ごとの状態を持つその指示の項目が {rows.Length} 件");
        return rows[0];
    }

    /// <summary>本文の中の、name の項目が value である物をすべて拾う（入れ子の中も）。</summary>
    protected static IEnumerable<JsonObject> ObjectsWith(JsonNode? node, string name, string value)
    {
        if (node is JsonObject o)
        {
            if (o[name] is JsonValue v && v.GetValueKind() == JsonValueKind.String && (string)v! == value) yield return o;
            foreach (var found in o.SelectMany(kv => ObjectsWith(kv.Value, name, value))) yield return found;
        }
        else if (node is JsonArray a)
        {
            foreach (var found in a.SelectMany(n => ObjectsWith(n, name, value))) yield return found;
        }
    }

    // ---------- DB を数える ----------

    protected sealed record ScRows(long Collections, long Voids, long Mixups);

    protected async Task<ScRows> ScRowsAsync(ScCtx x)
    {
        async Task<long> Count(string table) => await CountAsync($"SELECT count(*) FROM orders.{table} WHERE tenant_id = @t", ("t", x.S.Tenant.Id));
        return new ScRows(await Count("lab_specimen_collection"), await Count("lab_specimen_collection_void"), await Count("lab_order_specimen_mixup"));
    }

    /// <summary>採取・無効・取り違え・印刷の、成功の監査の数。</summary>
    protected Task<long> ScAuditsAsync(ScCtx x) => CountAsync("""
        SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND outcome = 'succeeded'
          AND action IN ('lab_order.specimen_collected', 'lab_order.specimen_collection_voided', 'lab_order.specimen_mixup_recorded', 'lab_order.label_printed')
        """, ("t", x.S.Tenant.Id));

    /// <summary>断られ、採取・無効・取り違えの行も、成功の監査も増えないこと。denied なら拒否の記録が1件だけ増えること。本文の生の文字を返す。</summary>
    protected async Task<string> AssertNothingWrittenAsync(ScCtx x, Func<Task<HttpResponseMessage>> send, HttpStatusCode status, string[] codes, bool denied = false)
    {
        var (rows, audits, denials) = (await ScRowsAsync(x), await ScAuditsAsync(x), await DeniedCountAsync(x.S.Tenant));
        using var response = await send();
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == status, $"{(int)status} のはずが {(int)response.StatusCode}：{raw}");
        if (codes.Length > 0) Assert.Contains((string?)JsonNode.Parse(raw)?["type"], codes.Select(ProblemOf));
        Assert.Equal(rows, await ScRowsAsync(x));
        Assert.Equal(audits, await ScAuditsAsync(x));
        if (denied) Assert.Equal(denials + 1, await DeniedCountAsync(x.S.Tenant));
        return raw;
    }

    protected Task<string> AssertNothingWrittenAsync(ScCtx x, Func<Task<HttpResponseMessage>> send, HttpStatusCode status, string code, bool denied = false) =>
        AssertNothingWrittenAsync(x, send, status, [code], denied);

    // ---------- 結果の取り込み ----------

    /// <summary>その指示の番号と、その患者の番号・本人の情報を書いた結果の行（紙のとおりに返ってきた結果）。</summary>
    protected static string ResultRow(ScCtx x, string accession, LabOrder o, string? orderRef = null, string? birth = null, string? collected = null, string value = "7.40") =>
        R(accession, orderRef ?? o.Number, o.P == x.P1 ? x.C.N1 : x.C.N2, x.C.Today, person: o.P == x.P1 ? 1 : 2, birth: birth, collected: collected, value: value);

    /// <summary>1件を取り込み、自動で結び付いたか（reason が null）、その理由で一覧に回ったかを確かめて、報告 ID を返す。</summary>
    protected async Task<string> ImportResultAsync(ScCtx x, string accession, string row, string? reason = null)
    {
        await ImportOkAsync(x.Clerk, Batch(row));
        Assert.Equal(reason, await ReasonOfAsync(x.C, accession));
        var report = await ReportIdAsync(x.C, accession);
        Assert.Equal(reason is null ? 1 : 0, await LiveLinksAsync(x.S.Tenant, report));
        return report;
    }

    /// <summary>並べ（7.4）の応答。</summary>
    protected static async Task<JsonNode> LinkPreviewAsync(Browser browser, string reportId, string patientId) =>
        await OkJsonAsync(await browser.GetAsync($"{Reports}/{reportId}/link-preview?patientId={patientId}"));

    /// <summary>並べの応答の specimenMixups[]（4.4.4）。</summary>
    protected static JsonNode[] MixupsOf(JsonNode preview) => ArrayOf(preview, "specimenMixups");

    /// <summary>画面と同じに、選んだ患者の取り違えのうち「ファイルの番号の指示のもの」と「選んだ指示のもの」の mixupId を並べる（4.4.4）。</summary>
    protected static string[] ShownMixups(JsonNode preview, string? labOrderId) =>
        MixupsOf(preview).Where(m => (bool)m["isFileOrder"]! || (string)m["labOrderId"]! == labOrderId).Select(m => (string)m["mixupId"]!).ToArray();

    /// <summary>手で結び付ける。mixupIds が null なら項目を送らない（知らせを出していない画面）。指示がなければ、確認する医師は指示の書き手。</summary>
    protected static async Task<HttpResponseMessage> LinkByHandAsync(ScCtx x, string reportId, string patientId, string? labOrderId, string[]? mixupIds, string? reason)
    {
        var body = new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = patientId,
            ["expectedDemographicsVersionId"] = await DemographicsVersionOfAsync(x.Clerk, patientId),
            ["expectedLinkNo"] = 1,
            ["labOrderId"] = labOrderId,
            ["reason"] = reason,
        };
        if (labOrderId is null) body["reviewerStaffId"] = x.S.PhysicianStaff.StaffId.ToString();
        if (mixupIds is not null) body["specimenMixupIds"] = Texts(mixupIds);
        return await x.Clerk.PostAsync($"{Reports}/{reportId}/links", body);
    }

    /// <summary>取り違えの記録のある指示の結果を、出た知らせを読んで、理由を書いて手で結び付ける。</summary>
    protected static async Task LinkReadingMixupsAsync(ScCtx x, string reportId, string patientId, string? labOrderId) =>
        AssertSuccess(await LinkByHandAsync(x, reportId, patientId, labOrderId, ShownMixups(await LinkPreviewAsync(x.Clerk, reportId, patientId), labOrderId), "検査会社に確かめた（試験）"));

    protected static string Jst(DateTimeOffset at) => at.ToOffset(TimeSpan.FromHours(9)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
