using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Orders;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 診察画面の「本日と前回」「前回まで」のための読みの口 GET /api/encounters/{encounterId}/previous-visits（#1364、リスクA。REQ-302・REQ-704）の受入試験の共通部分。
/// 実装より先に、実装者とは別に qa が書いた。設計は docs/specs/record-history.md の6・7節（試験の番号 PV-x は 6.11 と 7.11 の表）。
/// 新しい型（IVisitPrescriptions）は参照せず、HTTP の形と DB の表だけを使う（実装前でも全体がコンパイルできるように。型の試験は <see cref="VisitPrescriptionsProbe"/> が名前で探す）。
///
/// 受診の日の項目（serviceDate・acceptedAt・department）は、#1397（PR #1401）の過去の記録の行と同じ名前・同じ意味（受付の値）で照らす（設計メモ 7.9）。
/// #1397 の部品（Issue1397Support）はまだ main にないので、同じ手の準備をここに持つ。両方が main に入ったら1つにまとめてよい。
///
/// 設計メモが決めていなくて推測した点（食い違えば、試験か設計メモのどちらかを直す）：
/// W1 409・403 の問題の type は、今の口と同じ「urn:zero:problem:&lt;符号&gt;」。400 は errors に欄の名前（before・accessReason）がある形（ValidationProblem）。
/// W2 author・finalizedBy・attendingPhysician は {staffId, displayName}。下書きの行は {author, mine} だけ。
/// </summary>
public abstract class Issue1364TestBase : Issue540Base
{
    /// <summary>試験の目印。応答の時刻・ID・ほかの架空の値に現れない文字だけを使う（漏れの照らしが偶然に当たらないように）。</summary>
    protected const string PlanMark = "前回計画の目印";

    // ---------- 準備：時間を進める・受診を作る ----------

    /// <summary>
    /// 医療機関の受付・記録・処方を days 日だけ過去にずらす（＝時計を days 日進めたのと同じ）。受付・確定の時刻は DB の now() で決まり、API から過去に作れないため（#541・#1397 と同じ手）。
    /// </summary>
    protected async Task AgeAsync(TestTenant tenant, int days)
    {
        await InReplicaAsync(
            [
                "UPDATE reception.encounter SET service_date = service_date - @d, accepted_at = accepted_at - make_interval(days => @d) WHERE tenant_id = @t",
                "UPDATE orders.prescription SET created_at = created_at - make_interval(days => @d) WHERE tenant_id = @t",
                "UPDATE orders.prescription_version SET finalized_at = finalized_at - make_interval(days => @d) WHERE tenant_id = @t",
                "UPDATE orders.prescription_cancellation SET cancelled_at = cancelled_at - make_interval(days => @d) WHERE tenant_id = @t",
                "UPDATE records.clinical_record SET created_at = created_at - make_interval(days => @d) WHERE tenant_id = @t",
                "UPDATE records.record_draft SET clinical_at = clinical_at - make_interval(days => @d) WHERE tenant_id = @t",
                "UPDATE records.record_version SET clinical_at = clinical_at - make_interval(days => @d), finalized_at = finalized_at - make_interval(days => @d) WHERE tenant_id = @t",
                "UPDATE records.record_voiding SET voided_at = voided_at - make_interval(days => @d) WHERE tenant_id = @t",
            ],
            ("t", tenant.Id), ("d", days));
    }

    /// <summary>確定版・追記だけの表の行を、時間がたった形にする（試験の準備だけ。管理用の接続）。</summary>
    protected async Task InReplicaAsync(string[] statements, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var replica = new NpgsqlCommand("SET LOCAL session_replication_role = replica", connection, tx)) await replica.ExecuteNonQueryAsync(Ct);
        foreach (var sql in statements)
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters.Where(p => sql.Contains("@" + p.Name, StringComparison.Ordinal))) command.Parameters.AddWithValue(name, value);
            await command.ExecuteNonQueryAsync(Ct);
        }

        await tx.CommitAsync(Ct);
    }

    /// <summary>1人の患者（Person(1)）と試験のマスタ。受付はまだない。</summary>
    protected async Task<(Setup S, MasterIds M, string P)> OnePatientAsync(string code = "kakuu-01", string name = "架空第一クリニック")
    {
        var s = await SetUpReceptionAsync(code, name);
        var m = await SeedMastersAsync(s.Tenant);
        return (s, m, (await RegisterOkAsync(s.Clerk, Person(1))).Id);
    }

    /// <summary>受付の時刻（診療の日時の既定の値）。</summary>
    protected async Task<DateTimeOffset> AcceptedAtAsync(string encounterId) =>
        (DateTimeOffset)(DateTime)(await ScalarAdminAsync("SELECT accepted_at FROM reception.encounter WHERE id = @i", ("i", Guid.Parse(encounterId))))!;

    protected static Task<string> VisitAsync(Setup s, string patientId, bool diabetes = false) =>
        CreateOkAsync(s.Clerk, CreateBody(patientId, s, diabetes ? s.Diabetes : s.Internal));

    protected static Task CancelVisitAsync(Setup s, string encounterId, string patientId) => OkAsync(CancelAsync(s.Clerk, encounterId, patientId, "架空の理由：受付の誤り"));

    protected static async Task<JsonNode> OkAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri?.OriginalString} が {(int)response.StatusCode}：{body}");
        return body.Length == 0 ? new JsonObject() : JsonNode.Parse(body)!;
    }

    // ---------- 準備：医師の記録と追記 ----------

    protected sealed record Soap(string RecordId, string VersionId, string PatientId, string EncounterId);

    /// <summary>医師の SOAP を1件書いて確定する（版1）。</summary>
    protected static async Task<Soap> SoapAsync(Browser physician, string patientId, string encounterId, string plan = PlanMark, string s = "架空の訴え")
    {
        var (recordId, revision) = await SoapDraftAsync(physician, patientId, encounterId, plan, s);
        var json = await OkAsync(FinalizeAsync(physician, recordId, patientId, encounterId, revision));
        return new Soap(recordId, (string)json["versionId"]!, patientId, encounterId);
    }

    /// <summary>医師の SOAP の下書き（まだ確定していない）。</summary>
    protected static async Task<(string RecordId, int Revision)> SoapDraftAsync(Browser physician, string patientId, string encounterId, string plan, string s = "架空の訴え")
    {
        var (recordId, revision) = await CreateDraftOkAsync(physician, encounterId, patientId);
        return (recordId, await SaveOkAsync(physician, recordId, patientId, encounterId, revision, s, "架空の所見", "架空の評価", plan));
    }

    /// <summary>訂正の下書きを作って保存する（確定しない）。revision を返す。</summary>
    protected async Task<(int VersionNumber, int Revision)> StartSoapCorrectionAsync(Browser physician, Soap soap, string plan)
    {
        var started = await OkAsync(physician.PostAsync($"{Rec}/{soap.RecordId}/corrections", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = soap.PatientId, ["encounterId"] = soap.EncounterId, ["baseVersionId"] = soap.VersionId,
        }));
        var version = (int)started["versionNumber"]!;
        var body = SaveBody(soap.PatientId, soap.EncounterId, (int)started["revision"]!, "架空の訴え", "架空の所見", "架空の評価", plan, await AcceptedAtAsync(soap.EncounterId), version);
        body["correctionReason"] = "架空の理由：計画の書き誤り";
        return (version, (int)(await OkAsync(SaveAsync(physician, soap.RecordId, body)))["revision"]!);
    }

    /// <summary>訂正して確定し、新しい版を指す Soap を返す。</summary>
    protected async Task<Soap> CorrectSoapAsync(Browser physician, Soap soap, string plan)
    {
        var (version, revision) = await StartSoapCorrectionAsync(physician, soap, plan);
        var json = await OkAsync(FinalizeAsync(physician, soap.RecordId, soap.PatientId, soap.EncounterId, revision, versionNumber: version));
        return soap with { VersionId = (string)json["versionId"]! };
    }

    protected static Task<JsonNode> VoidRecordAsync(Browser physician, Soap soap, string reason = "架空の理由：別の患者の受付に書いた") =>
        OkAsync(physician.PostAsync($"{Rec}/{soap.RecordId}/void", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = soap.PatientId, ["encounterId"] = soap.EncounterId, ["versionId"] = soap.VersionId, ["reason"] = reason,
        }));

    /// <summary>追記を書く。finalize が偽なら下書きのまま残す。</summary>
    protected static async Task<Soap> AddendumAsync(Browser physician, Soap original, string text, bool finalize = true)
    {
        var created = await OkAsync(physician.PostAsync($"{Rec}/{original.RecordId}/addenda", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = original.PatientId, ["encounterId"] = original.EncounterId, ["baseVersionId"] = original.VersionId,
        }));
        var id = (string)created["recordId"]!;
        var saved = await OkAsync(SaveAsync(physician, id, new JsonObject
        {
            ["patientId"] = original.PatientId, ["encounterId"] = original.EncounterId, ["versionNumber"] = 1, ["attemptNumber"] = 1, ["expectedRevision"] = (int)created["revision"]!,
            ["subjective"] = text, ["objective"] = "", ["assessment"] = "", ["plan"] = "",
        }));
        if (!finalize) return new Soap(id, "", original.PatientId, original.EncounterId);
        var version = await OkAsync(FinalizeAsync(physician, id, original.PatientId, original.EncounterId, (int)saved["revision"]!));
        return new Soap(id, (string)version["versionId"]!, original.PatientId, original.EncounterId);
    }

    /// <summary>
    /// 「診察終了」の受付を「診察中」に戻す。記録を確定した受付には処方を作れない（409）が、状態を戻した受付や、2件目の記録を書く受付では、記録の確定の後にも処方が作られるため。
    /// 状態の戻しの API は今日の受付だけなので、管理用の接続で今の状態だけを変える（遷移の履歴は足さない。前の受診の読みは受付の状態のうち取消だけを見る。7.3）。
    /// </summary>
    protected Task ReopenAsync(string encounterId) =>
        InReplicaAsync(["UPDATE reception.encounter_state SET status = 'in_examination' WHERE encounter_id = @e AND status = 'examination_finished'"], ("e", Guid.Parse(encounterId)));

    /// <summary>処方を1件確定する。記録を確定した後の受付でも作れるように、先に受付の状態を戻す。</summary>
    protected new async Task<(string PrescriptionId, string VersionId)> FinalizedRxAsync(Setup s, MasterIds m, string patientId, string encounterId, string amount = "1.5")
    {
        await ReopenAsync(encounterId);
        return await OrdersTestBase.FinalizedRxAsync(s, m, patientId, encounterId, amount);
    }

    /// <summary>処方の下書き（1行、補足つき。確定しない）。</summary>
    protected async Task<(string Rx, int Revision)> RxDraftAsync(Browser physician, MasterIds m, string patientId, string encounterId, string note = "")
    {
        await ReopenAsync(encounterId);
        var (rx, revision) = await CreateRxOkAsync(physician, encounterId, patientId);
        return (rx, await SaveRxOkAsync(physician, rx, patientId, encounterId, revision, StandardLine(m, 1, "1.5", note)));
    }

    // ---------- 口を呼ぶ ----------

    protected static Task<HttpResponseMessage> PreviousAsync(Browser browser, string encounterId, string query = "") =>
        browser.GetAsync($"{Enc}/{encounterId}/previous-visits{query}");

    /// <summary>200 を確かめ、生の本文と、読んだ本文を返す。先頭の受付・患者がパスの受付のものかも、いつも照らす。</summary>
    protected static async Task<(string Raw, JsonNode Json)> PreviousRawAsync(Browser browser, string encounterId, string patientId, string query = "")
    {
        using var response = await PreviousAsync(browser, encounterId, query);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"前の受診の読みが {(int)response.StatusCode}: {raw}");
        var json = JsonNode.Parse(raw)!;
        Assert.Equal(encounterId, (string)json["encounterId"]!);
        Assert.Equal(patientId, (string)json["patientId"]!);
        return (raw, json);
    }

    protected static async Task<JsonNode> PreviousOkAsync(Browser browser, string encounterId, string patientId, string query = "") =>
        (await PreviousRawAsync(browser, encounterId, patientId, query)).Json;

    // ---------- 応答を読む ----------

    protected static JsonNode[] Arr(JsonNode node, string name)
    {
        Assert.True(node[name] is JsonArray, $"応答に {name} の配列がない");
        return node[name]!.AsArray().Select(x => x!).ToArray();
    }

    protected static string[] VisitIds(JsonNode json, string array = "visits") => Arr(json, array).Select(v => (string)v["encounterId"]!).ToArray();

    protected static JsonNode VisitOf(JsonNode json, string encounterId, string array = "visits") => Arr(json, array).Single(v => (string)v["encounterId"]! == encounterId);

    protected static string[] RecordIds(JsonNode visit) => Arr(visit, "records").Select(r => (string)r["recordId"]!).ToArray();

    protected static string[] RxIds(JsonNode visit) => Arr(visit, "prescriptions").Select(r => (string)r["prescriptionId"]!).ToArray();

    /// <summary>previous の1つ（visit・records・prescriptions）が、その日とその受付（順は問わない）を指していること。日が null なら、当たる受付がない。</summary>
    protected static void AssertPrevious(JsonNode json, string part, string? serviceDate, params string[] encounterIds)
    {
        var node = json["previous"]?[part];
        Assert.True(node is not null, $"previous.{part} がない");
        Assert.Equal(serviceDate, (string?)node["serviceDate"]);
        Assert.Equal(encounterIds.Order(StringComparer.Ordinal), Arr(node, "encounterIds").Select(x => (string)x!).Order(StringComparer.Ordinal));
    }

    protected static int Skipped(JsonNode json, string part) => (int)json["previous"]![part]!["skippedEncounterCount"]!;

    /// <summary>
    /// 行が、受付1件の応答（GET /api/encounters/{id}）と同じ受診のものと分かること。受診の日・受付の時刻・診療科は受付の値（#1397 の過去の記録の行と同じ名前・同じ意味）。
    /// </summary>
    protected static void AssertVisitFacts(JsonNode encounter, JsonNode visit)
    {
        Assert.Equal((string)encounter["encounterId"]!, (string?)visit["encounterId"]);
        Assert.Equal((string)encounter["patientId"]!, (string?)visit["patientId"]);
        Assert.Equal((string)encounter["serviceDate"]!, (string?)visit["serviceDate"]);
        Assert.Equal(encounter["acceptedAt"]!.GetValue<DateTimeOffset>(), visit["acceptedAt"]?.GetValue<DateTimeOffset>());
        Assert.Equal((string)encounter["department"]!["id"]!, (string?)visit["department"]?["id"]);
        Assert.Equal((string)encounter["department"]!["name"]!, (string?)visit["department"]?["name"]);
        Assert.Equal((string)encounter["attendingPhysician"]!["staffId"]!, (string?)visit["attendingPhysician"]?["staffId"]);
        Assert.Equal((string)encounter["attendingPhysician"]!["displayName"]!, (string?)visit["attendingPhysician"]?["displayName"]);
        Assert.Equal((string)encounter["visitKind"]!, (string?)visit["visitKind"]);
    }

    /// <summary>まだ確定していない下書きの行：書き手と、読んだ職員のものか、だけ（中身・ID・revision・時刻を返さない）。</summary>
    protected static void AssertDraftRow(JsonNode row, string author, bool mine)
    {
        Assert.Equal(["author", "mine"], row.AsObject().Select(kv => kv.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(author, (string)row["author"]!["displayName"]!);
        Assert.Equal(mine, (bool)row["mine"]!);
    }

    /// <summary>前の受診が1件もない・何も書かれていない側の、件数と下書きがすべて空であること。</summary>
    protected static void AssertNothingHidden(JsonNode visit)
    {
        Assert.Equal(0, (int)visit["voidedRecordCount"]!);
        Assert.Equal(0, (int)visit["cancelledPrescriptionCount"]!);
        Assert.Empty(Arr(visit, "recordDrafts"));
        Assert.Empty(Arr(visit, "prescriptionDrafts"));
    }

    /// <summary>応答のどの患者 ID の項目も、開いている患者のもの（受診・記録・追記・処方の行）。</summary>
    protected static void AssertEveryPatientIs(JsonNode node, string patientId)
    {
        if (node is JsonArray array)
        {
            foreach (var item in array) if (item is not null) AssertEveryPatientIs(item, patientId);
            return;
        }

        if (node is not JsonObject obj) return;
        foreach (var (key, value) in obj)
        {
            if (key == "patientId") Assert.Equal(patientId, (string)value!);
            else if (value is not null) AssertEveryPatientIs(value, patientId);
        }
    }

    protected static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    protected static string TokyoDay(DateTimeOffset at) => Iso(DateOnly.FromDateTime(at.ToOffset(TimeSpan.FromHours(9)).DateTime));

    /// <summary>今の診療日（DB の now() の東京の日付。受付の診療日と同じ決まり）から days 日前。</summary>
    protected async Task<string> DayAsync(int daysAgo = 0) =>
        (string)(await ScalarAdminAsync("SELECT to_char((now() AT TIME ZONE 'Asia/Tokyo')::date - @d, 'YYYY-MM-DD')", ("d", daysAgo)))!;

    // ---------- 監査 ----------

    /// <summary>この医療機関の閲覧の記録の数：受付ありの閲覧・受付なしの閲覧の成功・受付なしの閲覧の拒否。</summary>
    protected async Task<(long Viewed, long WithoutVisit, long WithoutVisitDenied)> ViewsAsync(TestTenant tenant) =>
        (await CountAuditAsync(tenant, "patient.viewed", null, "succeeded"),
            await CountAuditAsync(tenant, "patient.viewed_without_appointment", null, "succeeded"),
            await CountAuditAsync(tenant, "patient.viewed_without_appointment", null, "denied"));

    /// <summary>認可の拒否の記録の数（操作の権限がない要求で1件ずつ増える）。</summary>
    protected Task<long> AuthorizationDenialsAsync() => CountAsync("SELECT count(*) FROM access.authorization_denial");
}
