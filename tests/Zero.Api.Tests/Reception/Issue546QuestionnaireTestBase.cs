using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.Records;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 問診の取り込みと確認（#546、M3-17、リスクA）の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた。
/// 設計メモ docs/specs/questionnaire-intake.md（5〜9節、12.1 の QI-01〜QI-28）と ADR-0054 に沿う。モジュールの型は参照せず、HTTP の形と DB の表（reception.questionnaire*）だけを使う。
/// 出てくる患者・職員・画像はすべて架空（画像は <see cref="Issue546ImageSamples"/> が組み立てる、画素が 0 の小さな画像）。
///
/// 設計メモが決めていなくて推測した点（実装で食い違えば、ここを合わせる。中身（何を確かめるか）は変えない）：
/// S1 項目の一覧 GET /api/questionnaire-items の応答の配列は items、1行は itemId・code・kind・standardKind（値は chief_complaint など DB と同じ綴り）・name・active・revision。
///    標準の項目を足す POST /api/admin/questionnaire-items/standard は 200 か 201（何度呼んでも同じ）。
/// S2 問題の本文の type は urn:zero:problem:&lt;符号&gt;（visit-flow.md 7節の形）。409 encounter-has-questionnaire の本文の既にある問診の ID は questionnaireId。
///    409 questionnaire-changed の本文の今の番号は changeNumber。
/// S3 7.2 の読みの応答の、取り消した問診の行の項目は設計メモのとおり（unlinkedFromThisEncounter[].questionnaireId など）。履歴（GET …/history）の応答は
///    links（前の結び付け。linkNumber・samePatient など）・images（imageId・removal{reasonKind,…}・transferred・transferredFromAnotherQuestionnaire）・entries・confirmations の配列と推測した。
///    履歴の試験は「相手の患者・受付の ID が生の本文にない」ことだけを中心に見るので、項目の名前に強くは寄らない。
/// S4 7.5 の一覧の配列は items（1行は questionnaireId・disposition…）。7.6 の一覧の配列は items（1行は imageId…）。
/// S5 自動の読み直しの印は見出し X-Zero-Open-Token で送る（patient-background.md の口と同じ見出しの名前）。
/// S6 拒否の記録は、監査の outcome = denied か access.authorization_denial のどちらか（Issue422TestBase と同じく両方を数える）。
/// S7 応答の確かめの状態の値は unconfirmed・confirmed・changed-after-confirmation、確かめの職種は nurse・clerk・physician（設計メモ 7.2・5.6）。
/// S8 受付の取消の 409 の本文の remainingRecordKinds は文字の配列（visit-flow.md の形）。
/// </summary>
public abstract class Issue546QuestionnaireTestBase : RecordsTestBase
{
    protected const string QBase = "/api/questionnaires";

    protected static string Urn(string code) => $"urn:zero:problem:{code}";

    /// <summary>問診の表（5.0 の一覧。questionnaire_state を含む）。件数の指紋に使う。</summary>
    protected static readonly string[] QuestionnaireTables =
    [
        "questionnaire_item", "questionnaire_item_change", "questionnaire", "questionnaire_change", "questionnaire_state", "questionnaire_link",
        "questionnaire_unlink", "questionnaire_entry_version", "questionnaire_answer", "questionnaire_image", "questionnaire_image_content",
        "questionnaire_image_removal", "questionnaire_confirmation",
    ];

    protected sealed record Person546(string PatientId, string EncounterId);

    /// <summary>
    /// 1つの医療機関に、医事職員（Setup の Clerk）・医師（Setup の Physician）・看護師・管理栄養士・管理者と、標準の4項目、患者3人（P1・P2・P3。それぞれ今日の受付1件）を用意する。
    /// </summary>
    protected sealed record World(Setup S, Browser Nurse, TestStaff NurseStaff, Browser Dietitian, Browser Admin, Dictionary<string, string> Item, Person546 P1, Person546 P2, Person546 P3)
    {
        public TestTenant Tenant => S.Tenant;

        public Browser Clerk => S.Clerk;

        public Browser Physician => S.Physician;
    }

    protected async Task<World> WorldAsync(string code = "kakuu-01", string name = "架空第一クリニック")
    {
        var s = await SetUpReceptionAsync(code, name);
        var (nurse, nurseStaff) = await LoginStaffAsync(s.Tenant, "test-user-21", "架空 看護一", Role.Nurse);
        var (dietitian, _) = await LoginStaffAsync(s.Tenant, "test-user-31", "架空 栄養一", Role.Dietitian);
        var (admin, _) = await LoginStaffAsync(s.Tenant, "test-user-91", "架空 管理一", Role.Admin);
        var standard = await admin.PostAsync("/api/admin/questionnaire-items/standard", new JsonObject());
        Assert.True(standard.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"標準の項目を足せない：{(int)standard.StatusCode}");
        var items = await admin.GetAsync("/api/questionnaire-items");
        Assert.Equal(HttpStatusCode.OK, items.StatusCode);
        var item = (await JsonOf(items))!["items"]!.AsArray()
            .Where(i => i!["standardKind"] is not null && (bool?)i["active"] != false)
            .ToDictionary(i => (string)i!["standardKind"]!, i => (string)i!["itemId"]!);
        Assert.Equal(4, item.Count);
        var people = new List<Person546>();
        for (var i = 1; i <= 3; i++)
        {
            var patient = await RegisterOkAsync(s.Clerk, Person(i));
            people.Add(new Person546(patient.Id, await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s))));
        }

        return new World(s, nurse, nurseStaff, dietitian, admin, item, people[0], people[1], people[2]);
    }

    // ---- 呼び出し ----

    protected static Task<HttpResponseMessage> CreateQAsync(Browser b, string encounterId, string patientId, Guid? requestId = null) =>
        b.PostAsync($"{Enc}/{encounterId}/questionnaires", new JsonObject { ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(), ["patientId"] = patientId });

    protected static async Task<string> CreateQOkAsync(Browser b, Person546 p)
    {
        var r = await CreateQAsync(b, p.EncounterId, p.PatientId);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var json = (await JsonOf(r))!;
        Assert.Equal(1, (int)json["changeNumber"]!);
        return (string)json["questionnaireId"]!;
    }

    protected static Task<HttpResponseMessage> AttachAsync(Browser b, string q, string patientId, string encounterId, int expected, byte[] bytes,
        string kind = "questionnaire", Guid? requestId = null, string contentType = "image/jpeg") =>
        b.SendAsync(HttpMethod.Post,
            $"{QBase}/{q}/images?patientId={patientId}&encounterId={encounterId}&expectedChangeNumber={expected.ToString(CultureInfo.InvariantCulture)}&kind={kind}&requestId={requestId ?? Guid.NewGuid()}",
            Raw(bytes, contentType));

    protected static HttpContent Raw(byte[] bytes, string contentType)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return content;
    }

    protected static async Task<(string ImageId, int ChangeNumber)> AttachOkAsync(Browser b, string q, Person546 p, int expected, byte[]? bytes = null, string kind = "questionnaire")
    {
        var r = await AttachAsync(b, q, p.PatientId, p.EncounterId, expected, bytes ?? Issue546ImageSamples.Jpeg(), kind);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var json = (await JsonOf(r))!;
        return ((string)json["imageId"]!, (int)json["changeNumber"]!);
    }

    protected static JsonObject Answer(string itemId, string? presence = null, string? text = null)
    {
        var a = new JsonObject { ["itemId"] = itemId };
        if (presence is not null) a["presence"] = presence;
        if (text is not null) a["text"] = text;
        return a;
    }

    protected static Task<HttpResponseMessage> EntryAsync(Browser b, string q, string patientId, string encounterId, int expected, string? freeText, JsonObject[] answers, Guid? requestId = null,
        string? correctionReason = null)
    {
        var body = new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["expectedChangeNumber"] = expected,
            ["answers"] = new JsonArray([.. answers]),
        };
        if (freeText is not null) body["freeText"] = freeText;
        if (correctionReason is not null) body["correctionReason"] = correctionReason;
        return b.PostAsync($"{QBase}/{q}/entries", body);
    }

    protected static async Task<(int VersionNumber, int ChangeNumber)> EntryOkAsync(Browser b, string q, Person546 p, int expected, string? freeText, params JsonObject[] answers)
    {
        var r = await EntryAsync(b, q, p.PatientId, p.EncounterId, expected, freeText, answers);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var json = (await JsonOf(r))!;
        return ((int)json["versionNumber"]!, (int)json["changeNumber"]!);
    }

    /// <summary>確かめた後の直し（6.4 の5・16節の9の1）：直した理由を付けて入力する。今の結び付けに確かめがある問診では理由が要る（なければ 400 correction-reason-required）。</summary>
    protected const string CorrectionReason = "架空の書き写しの誤りを直した";

    protected static async Task<(int VersionNumber, int ChangeNumber)> CorrectOkAsync(Browser b, string q, Person546 p, int expected, string? freeText, params JsonObject[] answers)
    {
        var r = await EntryAsync(b, q, p.PatientId, p.EncounterId, expected, freeText, answers, correctionReason: CorrectionReason);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var json = (await JsonOf(r))!;
        return ((int)json["versionNumber"]!, (int)json["changeNumber"]!);
    }

    protected static Task<HttpResponseMessage> ConfirmAsync(Browser b, string q, string patientId, string encounterId, int expected, Guid? requestId = null) =>
        b.PostAsync($"{QBase}/{q}/confirmations", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["expectedChangeNumber"] = expected,
        });

    protected static Task<HttpResponseMessage> RemoveAsync(Browser b, string q, string imageId, string patientId, string encounterId, int expected,
        string? reasonKind, string? reason = null, string? disposition = null, Guid? requestId = null)
    {
        var body = new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["expectedChangeNumber"] = expected,
        };
        if (reasonKind is not null) body["reasonKind"] = reasonKind;
        if (reason is not null) body["reason"] = reason;
        if (disposition is not null) body["disposition"] = disposition;
        return b.PostAsync($"{QBase}/{q}/images/{imageId}/removal", body);
    }

    protected static async Task<int> RemoveOkAsync(Browser b, string q, string imageId, Person546 p, int expected, string reasonKind, string? reason = null, string? disposition = null)
    {
        var r = await RemoveAsync(b, q, imageId, p.PatientId, p.EncounterId, expected, reasonKind, reason, disposition ?? (reasonKind == "wrong_patient" ? "awaiting_transfer" : null));
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return (int)(await JsonOf(r))!["changeNumber"]!;
    }

    protected static Task<HttpResponseMessage> UnlinkAsync(Browser b, string q, string patientId, string encounterId, int expected,
        string? reason = "別の患者の受付に添付したため", string? disposition = "awaiting_relink", Guid? requestId = null)
    {
        var body = new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["expectedChangeNumber"] = expected,
        };
        if (reason is not null) body["reason"] = reason;
        if (disposition is not null) body["disposition"] = disposition;
        return b.PostAsync($"{QBase}/{q}/unlink", body);
    }

    protected static async Task<int> UnlinkOkAsync(Browser b, string q, Person546 p, int expected)
    {
        var r = await UnlinkAsync(b, q, p.PatientId, p.EncounterId, expected);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return (int)(await JsonOf(r))!["changeNumber"]!;
    }

    protected static Task<HttpResponseMessage> RelinkAsync(Browser b, string encounterId, string patientId, string q, int expected, Guid? requestId = null) =>
        b.PostAsync($"{Enc}/{encounterId}/questionnaire-links", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["questionnaireId"] = q,
            ["expectedChangeNumber"] = expected,
        });

    protected static async Task<int> RelinkOkAsync(Browser b, Person546 p, string q, int expected)
    {
        var r = await RelinkAsync(b, p.EncounterId, p.PatientId, q, expected);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return (int)(await JsonOf(r))!["changeNumber"]!;
    }

    protected static Task<HttpResponseMessage> TransferAsync(Browser b, string destinationQ, string patientId, string encounterId, int expected, string sourceImageId, Guid? requestId = null) =>
        b.PostAsync($"{QBase}/{destinationQ}/image-transfers", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["expectedChangeNumber"] = expected,
            ["sourceImageId"] = sourceImageId,
        });

    protected static Task<HttpResponseMessage> ReadAsync(Browser b, string encounterId, string patientId) =>
        b.GetAsync($"{Enc}/{encounterId}/questionnaire?patientId={patientId}");

    protected static async Task<(JsonNode Json, string Raw)> ReadOkAsync(Browser b, Person546 p)
    {
        var r = await ReadAsync(b, p.EncounterId, p.PatientId);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var raw = await r.Content.ReadAsStringAsync(Ct);
        return (JsonNode.Parse(raw)!, raw);
    }

    protected static Task<HttpResponseMessage> HistoryAsync(Browser b, string q, string patientId, string encounterId) =>
        b.GetAsync($"{QBase}/{q}/history?patientId={patientId}&encounterId={encounterId}");

    protected static Task<HttpResponseMessage> ContentAsync(Browser b, string q, string imageId, string patientId, string encounterId) =>
        b.GetAsync($"{QBase}/{q}/images/{imageId}/content?patientId={patientId}&encounterId={encounterId}");

    protected static Task<HttpResponseMessage> PatientListAsync(Browser b, string patientId) => b.GetAsync($"/api/patients/{patientId}/questionnaires");

    protected static Task<HttpResponseMessage> UnlinkedListAsync(Browser b, bool includeSetAside = false) =>
        b.GetAsync($"/api/unlinked-questionnaires?includeSetAside={(includeSetAside ? "true" : "false")}");

    protected static Task<HttpResponseMessage> UnlinkedDetailAsync(Browser b, string q) => b.GetAsync($"/api/unlinked-questionnaires/{q}");

    protected static Task<HttpResponseMessage> UnlinkedContentAsync(Browser b, string q, string imageId) => b.GetAsync($"/api/unlinked-questionnaires/{q}/images/{imageId}/content");

    protected static Task<HttpResponseMessage> MisfiledListAsync(Browser b, bool includeSetAside = false) =>
        b.GetAsync($"/api/misfiled-questionnaire-images?includeSetAside={(includeSetAside ? "true" : "false")}");

    protected static Task<HttpResponseMessage> MisfiledContentAsync(Browser b, string imageId) => b.GetAsync($"/api/misfiled-questionnaire-images/{imageId}/content");

    protected static async Task<string> TypeOfAsync(HttpResponseMessage r) => (string?)(await JsonOf(r))?["type"] ?? "";

    protected static async Task AssertProblemAsync(HttpResponseMessage r, HttpStatusCode status, string code)
    {
        Assert.Equal(status, r.StatusCode);
        Assert.Equal(Urn(code), await TypeOfAsync(r));
    }

    protected static byte[] Sha256(byte[] bytes) => SHA256.HashData(bytes);

    // ---- DB（管理用の接続。行単位のセキュリティを越える） ----

    protected async Task<long> CountAdminAsync(string sql, params (string Name, object Value)[] parameters) =>
        Convert.ToInt64(await ScalarAdminAsync(sql, parameters), CultureInfo.InvariantCulture);

    /// <summary>問診の今の変更の番号（questionnaire_state.last_change_number）。</summary>
    protected async Task<int> ChangeNumberAsync(string q) =>
        Convert.ToInt32(await ScalarAdminAsync("SELECT last_change_number FROM reception.questionnaire_state WHERE questionnaire_id = @q", ("q", Guid.Parse(q))), CultureInfo.InvariantCulture);

    /// <summary>その医療機関の問診の表の件数の並び（何も書いていないことの確かめ）。</summary>
    protected async Task<long[]> FingerprintAsync(TestTenant tenant)
    {
        var counts = new long[QuestionnaireTables.Length];
        for (var i = 0; i < counts.Length; i++)
            counts[i] = await CountAdminAsync($"SELECT count(*) FROM reception.{QuestionnaireTables[i]} WHERE tenant_id = @t", ("t", tenant.Id));
        return counts;
    }

    /// <summary>拒否の記録の数（S6）。</summary>
    protected async Task<long> DenialsAsync(TestTenant tenant) =>
        await CountAdminAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND outcome = 'denied'", ("t", tenant.Id))
        + await CountAdminAsync("SELECT count(*) FROM access.authorization_denial");

    protected Task<long> AuditAsync(TestTenant tenant, string action, string? patientId = null) => CountAuditAsync(tenant, action, patientId);

    protected Task<long> AuditAnyOutcomeAsync(TestTenant tenant, string action) =>
        CountAdminAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = @a", ("t", tenant.Id), ("a", action));

    /// <summary>patient.viewed の、対象の種類ごとの数（8節の表）。対象の種類の列は target_type と推測した（S9。食い違えば合わせる）。</summary>
    protected Task<long> ViewedAsync(TestTenant tenant, string patientId, string targetType) =>
        CountAdminAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'patient.viewed' AND patient_id = @p AND target_type = @k",
            ("t", tenant.Id), ("p", Guid.Parse(patientId)), ("k", targetType));

    protected async Task<byte[]> StoredBytesAsync(string imageId) =>
        (byte[])(await ScalarAdminAsync("SELECT content FROM reception.questionnaire_image_content WHERE image_id = @i", ("i", Guid.Parse(imageId))))!;

    protected async Task<(byte[] Sha, byte[] Original)> HashesAsync(string imageId)
    {
        var sha = (byte[])(await ScalarAdminAsync("SELECT sha256 FROM reception.questionnaire_image WHERE id = @i", ("i", Guid.Parse(imageId))))!;
        var original = (byte[])(await ScalarAdminAsync("SELECT original_sha256 FROM reception.questionnaire_image WHERE id = @i", ("i", Guid.Parse(imageId))))!;
        return (sha, original);
    }

    /// <summary>
    /// 管理用の接続で1つの値を読む。Npgsql の ExecuteScalar は timestamptz を DateTime（UTC）で返すので、この部品では DateTimeOffset にして返す
    /// （試験が時刻を DateTimeOffset で比べるため。実装の合わせ込み）。
    /// </summary>
    protected new async Task<object?> ScalarAdminAsync(string sql, params (string Name, object Value)[] parameters)
    {
        var value = await base.ScalarAdminAsync(sql, parameters);
        return value is DateTime { Kind: DateTimeKind.Utc } time ? new DateTimeOffset(time) : value;
    }

    protected async Task<string> EncounterStatusAdminAsync(string encounterId) =>
        (string)(await ScalarAdminAsync("SELECT status FROM reception.encounter_state WHERE encounter_id = @e", ("e", Guid.Parse(encounterId))))!;

    /// <summary>
    /// 実行用の接続（zero_app_login。表の所有者ではない）で、医療機関を設定したトランザクションの中で sql を流し、DB が拒んだときの SQLSTATE を返す（通れば null）。
    /// 終わりに COMMIT を試みる（遅らせた外部キーはコミットで確かめられるため）。通ったときも、試験の DB は試験ごとに使い捨て。
    /// </summary>
    protected async Task<string?> AppSqlStateAsync(Guid tenant, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        try
        {
            await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
            {
                set.Parameters.AddWithValue("t", tenant.ToString());
                await set.ExecuteScalarAsync(Ct);
            }

            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(Ct);
            await tx.CommitAsync(Ct);
            return null;
        }
        catch (PostgresException e)
        {
            return e.SqlState;
        }
    }

    /// <summary>生の本文に、識別子が（GUID の綴りのまま）現れないこと。</summary>
    protected static void AssertNoId(string raw, string id, string what) =>
        Assert.False(raw.Contains(id, StringComparison.OrdinalIgnoreCase), $"{what}（{id}）が応答に出ている");
}
