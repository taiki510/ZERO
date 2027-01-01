using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 確定していない記録の一覧（#1599、REQ-325、リスクA）の受入試験の共通部分。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト。実装の PR で Status=Pending を外す）。
/// 設計メモ：docs/specs/unfinalized-records.md（4節の範囲、6節の API、7節の認可、8節の監査、11節の UL-1〜UL-16）。
/// HTTP の形と DB の表だけを使い、まだない型は使わない（実装前でも試験の全体がコンパイルできるように）。画面（12節）の試験は実装の PR で書く。
/// 行の期待値は、一覧の口や受付ごとの読みからではなく、管理用の接続で読んだ DB の行（<see cref="LiveDraftsInDbAsync"/>）と、登録したときの患者・職員から作る。
///
/// 設計メモが決めていなくて推測した点（食い違えば、設計メモか試験のどちらかを直す）：
/// V1 監査を書けないとき（監査の連鎖の錠の待ちが切れたとき）の番号は、ほかの口と同じ 503。
/// V2 患者・受付・書き手を引けないときの 500 の本文の形は決めていないので、番号と、行の中身が出ないことだけを見る。
/// V3 <c>sex</c> の符号は、患者の登録で送る値（male・female）と同じ。
/// 架空のデータだけを使う。
/// </summary>
public abstract class Issue1599TestBase : Issue548TestBase
{
    /// <summary>自分の分（6.1）・自分の分の件数（6.2）・全職員の分（6.3）。</summary>
    protected const string Mine = "/api/unfinalized-records";
    protected const string MineCount = "/api/unfinalized-records/count";
    protected const string All = "/api/admin/unfinalized-records";

    /// <summary>一覧を読んだ監査の符号（8節）。</summary>
    protected const string MineViewed = "record.unfinalized_viewed";
    protected const string AllViewed = "record.unfinalized_all_viewed";

    protected const string Soap = "physician_soap";
    protected const string Addendum = "physician_addendum";
    protected const string Nutrition = "nutrition_guidance";

    protected const string NRec = "/api/nutrition-records";

    // ---------- 登場する人 ----------

    /// <summary>登録した患者（番号・ID と、登録で送った値）。</summary>
    protected sealed record Patient(string Id, string Number, string Name, string Kana, string BirthDate, string Sex);

    /// <summary>ログインした職員。</summary>
    protected sealed record Person1599(Browser Browser, TestStaff Staff);

    /// <summary>
    /// 医療機関1つ。P1 と P1b は読みが同じ別の人（漢字・生年月日・性別が違う）。P2 は読みの違う人。
    /// A と B は表示の氏名が同じ別の医師（利用者IDだけが違う）。D は管理栄養士、Admin は管理者だけの職員、Chief は医師と管理者の兼務。
    /// </summary>
    protected sealed record World(Setup S, Patient P1, Patient P1b, Patient P2, Person1599 A, Person1599 B, Person1599 D, Person1599 Admin, Person1599 Chief)
    {
        public TestTenant Tenant => S.Tenant;
    }

    protected async Task<World> WorldAsync(string code = "kakuu-01", string name = "架空第一クリニック")
    {
        var s = await SetUpReceptionAsync(code, name);
        var p1 = await RegisterPatientAsync(s, "架空　花子", "カクウ　ハナコ", "1960-04-01", "female");
        var p1b = await RegisterPatientAsync(s, "架空　華子", "カクウ　ハナコ", "1972-09-12", "male");
        var p2 = await RegisterPatientAsync(s, "架空　次江", "カクウ　ツギエ", "1985-07-07", "female");
        return new World(s, p1, p1b, p2,
            new Person1599(s.Physician, s.PhysicianStaff),
            await PersonAsync(s.Tenant, "test-user-12", s.PhysicianStaff.User.DisplayName, Role.Physician),
            await PersonAsync(s.Tenant, "test-user-21", "架空 栄養一", Role.Dietitian),
            await PersonAsync(s.Tenant, "test-admin-01", "架空 管理一", Role.Admin),
            await PersonAsync(s.Tenant, "test-chief-01", "架空 院長一", Role.Physician, Role.Admin));
    }

    protected async Task<Person1599> PersonAsync(TestTenant tenant, string userId, string displayName, params Role[] roles)
    {
        var (browser, staff) = await LoginStaffAsync(tenant, userId, displayName, roles);
        return new Person1599(browser, staff);
    }

    protected static async Task<Patient> RegisterPatientAsync(Setup s, string name, string kana, string birthDate, string sex)
    {
        var registered = await RegisterOkAsync(s.Clerk, new JsonObject
        {
            ["name"] = name, ["nameKana"] = kana, ["birthDate"] = birthDate, ["sex"] = sex, ["duplicateDecision"] = null,
        });
        return new Patient(registered.Id, registered.Number, name, kana, birthDate, sex);
    }

    // ---------- 書きかけを作る ----------

    /// <summary>新しい受付を作る（2つ目以降の同じ日の受付のために、理由をいつも送る）。</summary>
    protected static Task<string> EncounterAsync(World w, Patient patient) =>
        CreateOkAsync(w.S.Clerk, CreateBody(patient.Id, w.S, sameDayReason: "架空の理由：同じ日の別の受付"));

    /// <summary>
    /// 受付を、日数だけ前の日のものにする（診療日と受付時刻。管理用の接続）。受付の API は今日の受付しか作れないので、「前の日の書きかけ」を作るために使う。
    /// </summary>
    protected async Task MoveToPastAsync(string encounterId, int daysAgo)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "UPDATE reception.encounter SET service_date = service_date - @d, accepted_at = accepted_at - make_interval(days => @d) WHERE id = @e", connection);
        command.Parameters.AddWithValue("d", daysAgo);
        command.Parameters.AddWithValue("e", Guid.Parse(encounterId));
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
    }

    /// <summary>医師の記録の版1の書きかけ。<paramref name="clinicalAt"/> を渡すと、4欄と診療の日時を保存する。渡さなければ作っただけ（4欄は空）。</summary>
    protected static async Task<(string RecordId, string EncounterId)> SoapDraftAsync(World w, Person1599 author, Patient patient, DateTimeOffset? clinicalAt = null, string text = "架空の書きかけ")
    {
        var encounter = await EncounterAsync(w, patient);
        var (record, revision) = await CreateDraftOkAsync(author.Browser, encounter, patient.Id);
        if (clinicalAt is { } at) await SaveOkAsync(author.Browser, record, patient.Id, encounter, revision, text, clinicalAt: at);
        return (record, encounter);
    }

    /// <summary>版1を確定した医師の記録（受付は「診察終了」になる）。</summary>
    protected static async Task<(string RecordId, string EncounterId, string VersionId)> FinalizedSoapAsync(World w, Person1599 author, Patient patient)
    {
        var encounter = await EncounterAsync(w, patient);
        var (record, version) = await FinalizedRecordAsync(author.Browser, encounter, patient.Id);
        return (record, encounter, version);
    }

    /// <summary>訂正の書きかけ（版2）。</summary>
    protected static async Task<(string RecordId, string EncounterId)> CorrectionDraftAsync(World w, Person1599 author, Patient patient)
    {
        var (record, encounter, version) = await FinalizedSoapAsync(w, author, patient);
        await StartCorrectionOkAsync(author.Browser, record, patient.Id, encounter, version);
        return (record, encounter);
    }

    // ---------- 栄養指導の記録（nutrition-records.md 7.1。依頼なし） ----------

    protected static async Task<(string RecordId, int Revision)> NutritionDraftAsync(Browser dietitian, string encounterId, string patientId)
    {
        var json = await OkAsync(await dietitian.PostAsync($"{Enc}/{encounterId}/nutrition-records", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["nutritionRequestId"] = null,
        }), HttpStatusCode.Created);
        return ((string)json["recordId"]!, (int)json["revision"]!);
    }

    protected async Task<JsonObject> NutritionSaveBodyAsync(string patientId, string encounterId, int revision, int version = 1, int attempt = 1,
        string text = "架空の聞き取り", int minutes = 30, string? reason = null)
    {
        var body = new JsonObject
        {
            ["patientId"] = patientId, ["encounterId"] = encounterId, ["versionNumber"] = version, ["attemptNumber"] = attempt, ["expectedRevision"] = revision,
            ["clinicalAt"] = (await AcceptedAtInDbAsync(encounterId)).ToString("O", CultureInfo.InvariantCulture),
            ["guidanceMinutes"] = minutes, ["guidanceForm"] = "individual",
            ["subjective"] = text, ["objective"] = text, ["assessment"] = text, ["plan"] = text,
        };
        if (reason is not null) body["correctionReason"] = reason;
        return body;
    }

    protected static Task<HttpResponseMessage> SaveNutritionAsync(Browser dietitian, string recordId, JsonObject body) =>
        dietitian.SendAsync(HttpMethod.Put, $"{NRec}/{recordId}/draft", body);

    /// <summary>栄養指導の記録を確定し、訂正を始める（版2の書きかけ）。</summary>
    protected async Task<(string RecordId, string EncounterId, int Revision)> NutritionCorrectionDraftAsync(World w, Person1599 dietitian, Patient patient)
    {
        var encounter = await EncounterAsync(w, patient);
        var (record, revision) = await NutritionDraftAsync(dietitian.Browser, encounter, patient.Id);
        revision = (int)(await OkAsync(await SaveNutritionAsync(dietitian.Browser, record, await NutritionSaveBodyAsync(patient.Id, encounter, revision))))["revision"]!;
        var version = (string)(await OkAsync(await dietitian.Browser.PostAsync($"{NRec}/{record}/finalize", OnDraft(patient.Id, encounter, revision))))["versionId"]!;
        var correction = await OkAsync(await dietitian.Browser.PostAsync($"{NRec}/{record}/corrections", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patient.Id, ["encounterId"] = encounter, ["baseVersionId"] = version,
        }), HttpStatusCode.Created);
        return (record, encounter, (int)correction["revision"]!);
    }

    /// <summary>下書きを名指しする本文（確定・破棄）。</summary>
    protected static JsonObject OnDraft(string patientId, string encounterId, int revision, int version = 1, int attempt = 1) => new()
    {
        ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId,
        ["versionNumber"] = version, ["attemptNumber"] = attempt, ["expectedRevision"] = revision,
    };

    // ---------- 一覧を読む ----------

    protected static async Task<JsonNode> OkAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(status == response.StatusCode, $"期待 {(int)status}、実際 {(int)response.StatusCode}: {body}");
        return JsonNode.Parse(body)!;
    }

    /// <summary>一覧を読む（200）。生の本文も返す（日本語の照らしは生の本文で行う）。</summary>
    protected static async Task<(JsonNode Json, string Raw)> ReadListAsync(Browser browser, string path)
    {
        using var response = await browser.GetAsync(path);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path} が {(int)response.StatusCode}");
        return (JsonNode.Parse(raw)!, raw);
    }

    protected static async Task<int> CountOfAsync(Browser browser)
    {
        var json = (await ReadListAsync(browser, MineCount)).Json;
        Assert.Equal(["count"], Keys(json)); // 件数だけ（6.2）
        return (int)json["count"]!;
    }

    protected static JsonNode RowOfRecord(JsonNode list, string recordId) => list["items"]!.AsArray().Single(r => (string?)r!["recordId"] == recordId)!;

    protected static string[] Ids(JsonNode list) => list["items"]!.AsArray().Select(r => (string)r!["recordId"]!).ToArray();

    protected static string[] Keys(JsonNode node) => node.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal).ToArray();

    /// <summary>「記録ID・種類・版」の並び（並び順によらない）。</summary>
    protected static string[] Kinds(JsonNode list) =>
        list["items"]!.AsArray().Select(r => $"{r!["recordId"]} {r["recordType"]} v{r["versionNumber"]}").Order(StringComparer.Ordinal).ToArray();

    protected static string[] Kinds(params (string RecordId, string Type, int Version)[] expected) =>
        expected.Select(e => $"{e.RecordId} {e.Type} v{e.Version}").Order(StringComparer.Ordinal).ToArray();

    /// <summary>自分の分の一覧が、この記録だけを、この種類・版で出す。全部の件数・切れていない印・件数の口も同じ集まりを指す（6.1・6.2・6.4）。</summary>
    protected static async Task AssertMineAsync(Browser browser, params (string RecordId, string Type, int Version)[] expected)
    {
        var (json, _) = await ReadListAsync(browser, Mine);
        Assert.Equal(Kinds(expected), Kinds(json));
        Assert.Equal(expected.Length, (int)json["total"]!);
        Assert.False((bool)json["truncated"]!);
        Assert.Equal(expected.Length, await CountOfAsync(browser));
    }

    protected static async Task AssertAllAsync(Browser browser, params (string RecordId, string Type, int Version)[] expected)
    {
        var (json, _) = await ReadListAsync(browser, All);
        Assert.Equal(Kinds(expected), Kinds(json));
        Assert.Equal(expected.Length, (int)json["total"]!);
        Assert.False((bool)json["truncated"]!);
    }

    // ---------- DB を読む（管理用の接続。行単位のセキュリティを越える） ----------

    /// <summary>生きている下書き（確定した版がなく、破棄の行もない）の、記録・受付と結び付けた1行。</summary>
    protected sealed record LiveDraft(
        string RecordId, string Type, int Version, int Attempt, int Revision, string PatientId, string EncounterId, string ServiceDate, DateTimeOffset ClinicalAt, DateTimeOffset LastDraftedAt, Guid Author);

    /// <summary>医療機関の生きている下書きを、診療の日時の古い順、同じなら記録IDの順で読む（4.1・6.4 の並び）。実装の問い合わせとは別に書いた。</summary>
    protected async Task<List<LiveDraft>> LiveDraftsInDbAsync(TestTenant tenant)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT r.id::text, r.record_type, d.version_number, d.attempt_number::int, d.revision, r.patient_id::text, r.encounter_id::text, e.service_date::text, d.clinical_at, d.last_drafted_at, d.author
            FROM records.record_draft d
            JOIN records.clinical_record r ON r.tenant_id = d.tenant_id AND r.id = d.record_id
            JOIN reception.encounter e ON e.tenant_id = r.tenant_id AND e.id = r.encounter_id
            LEFT JOIN records.record_draft_discard x ON x.tenant_id = d.tenant_id AND x.record_id = d.record_id AND x.version_number = d.version_number AND x.attempt_number = d.attempt_number
            WHERE d.tenant_id = @t AND d.finalized_version_id IS NULL AND x.record_id IS NULL
            ORDER BY d.clinical_at, r.id
            """, connection);
        command.Parameters.AddWithValue("t", tenant.Id);
        var rows = new List<LiveDraft>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(new LiveDraft(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4), reader.GetString(5), reader.GetString(6), reader.GetString(7),
                reader.GetFieldValue<DateTimeOffset>(8), reader.GetFieldValue<DateTimeOffset>(9), reader.GetGuid(10)));
        }

        return rows;
    }

    protected async Task<DateTimeOffset> DbNowAsync() => (DateTimeOffset)(DateTime)(await ScalarAdminAsync("SELECT now()"))!;

    /// <summary>今日（Asia/Tokyo）の候補。年齢を数える「今日」がサーバーの時計か DB の時計かは設計メモにないので、どちらでもよいとする。</summary>
    protected async Task<int[]> AgesOfAsync(Patient patient)
    {
        var birth = DateOnly.ParseExact(patient.BirthDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var dbToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(await DbNowAsync(), TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo")).DateTime);
        return [AgeOn(birth, ServerClockTokyoToday()), AgeOn(birth, dbToday)];
    }

    /// <summary>行の患者の識別情報（6.1）が、この患者のものである。</summary>
    protected async Task AssertPatientAsync(JsonNode? patient, Patient expected, bool sameKana, bool identityLink)
    {
        Assert.NotNull(patient);
        Assert.Equal(expected.Id, (string?)patient["patientId"]);
        Assert.Equal(expected.Number, (string?)patient["patientNumber"]);
        Assert.Equal(expected.Name, (string?)patient["name"]);
        Assert.Equal(expected.Kana, (string?)patient["nameKana"]);
        Assert.Equal(expected.BirthDate, (string?)patient["birthDate"]);
        Assert.Equal(expected.Sex, (string?)patient["sex"]);
        Assert.Contains((int)patient["age"]!, await AgesOfAsync(expected));
        Assert.Equal(sameKana, (bool)patient["hasSameKana"]!);
        Assert.Equal(identityLink, (bool)patient["hasActiveIdentityLink"]!);
    }
}
