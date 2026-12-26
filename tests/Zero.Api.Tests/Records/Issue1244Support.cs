using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 測定の項目の名前を、作った後に変えない（#1244、リスクA）の受入試験の共通の部品。実装より先に qa が、実装者とは独立に書いた。
/// 設計は docs/specs/preinterview.md 17節（17.6 の PI-20〜PI-26）と ADR-0066。HTTP の形と DB の表だけを使う（実装の型は参照しない）。
/// 出てくる患者・職員・値はすべて架空。
/// </summary>
internal static class Issue1244Support
{
    public const string AdminItems = "/api/admin/measurement-items";
    public const string ImmutableField = "urn:zero:problem:measurement-item-immutable-field";
    public const string NameExists = "urn:zero:problem:measurement-item-name-exists";
    public const string CodeExists = "urn:zero:problem:measurement-item-code-exists";

    /// <summary>見えない文字（幅のない空白。分類は Cf）。</summary>
    public const string Invisible = "\u200b";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---------- 応答 ----------

    /// <summary>決まった状態であることを確かめて本文を返す。落ちたら状態と本文を出す（架空のデータだけ）。</summary>
    public static async Task<JsonNode> ExpectAsync(HttpResponseMessage response, HttpStatusCode status, string what = "")
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == status,
                $"{what} {response.RequestMessage?.Method} {response.RequestMessage?.RequestUri?.AbsolutePath}：{(int)status} のはずが {(int)response.StatusCode}：{text}");
            return text.Length == 0 ? new JsonObject() : JsonNode.Parse(text)!;
        }
    }

    public static async Task<JsonNode> ExpectProblemAsync(HttpResponseMessage response, HttpStatusCode status, string type, string what = "")
    {
        var json = await ExpectAsync(response, status, what);
        Assert.True((string?)json["type"] == type, $"{what}：{type} のはずが {json["type"]}");
        return json;
    }

    // ---------- 測定の項目 ----------

    /// <summary>項目を足す本文。符号は毎回新しい（符号の重なりを試すときだけ渡す）。</summary>
    public static JsonObject ItemBody(string name, string? code = null, string unit = "cm", int places = 1, string? kind = null)
    {
        var body = new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["code"] = code ?? $"kakuu_{Guid.NewGuid():N}", ["name"] = name, ["unit"] = unit, ["decimalPlaces"] = places, ["displayOrder"] = 90,
        };
        if (kind is not null) body["standardKind"] = kind;
        return body;
    }

    public static async Task<string> AddItemAsync(Browser admin, string name, string unit = "cm", int places = 1) =>
        (string)(await ExpectAsync(await admin.PostAsync(AdminItems, ItemBody(name, unit: unit, places: places)), HttpStatusCode.Created, $"項目「{name}」を足す"))["itemId"]!;

    /// <summary>標準の7つの項目を足し、標準の種類 → 項目の ID を返す。</summary>
    public static async Task<Dictionary<string, string>> AddStandardAsync(Browser admin) =>
        (await ExpectAsync(await admin.PostAsync($"{AdminItems}/standard", new JsonObject()), HttpStatusCode.OK))["items"]!.AsArray()
            .Where(i => i!["standardKind"] is not null).ToDictionary(i => (string)i!["standardKind"]!, i => (string)i!["itemId"]!, StringComparer.Ordinal);

    /// <summary>項目の今の中身（画面が読む一覧から。使わない項目も含む）。</summary>
    public static async Task<JsonObject> ReadItemAsync(Browser admin, string itemId) =>
        (await ExpectAsync(await admin.GetAsync("/api/measurement-items?includeInactive=true"), HttpStatusCode.OK))["items"]!.AsArray()
            .Single(i => (string)i!["itemId"]! == itemId)!.AsObject();

    /// <summary>画面が送る変更の本文：読んだ中身をそのまま（名前も読んだとおりに）送る。</summary>
    public static JsonObject PutBodyOf(JsonObject item) => new()
    {
        ["name"] = item["name"]!.DeepClone(), ["displayOrder"] = item["displayOrder"]!.DeepClone(), ["active"] = item["active"]!.DeepClone(),
        ["rangeLow"] = item["rangeLow"] is { } low ? JsonNode.Parse((string)low!) : null, ["rangeHigh"] = item["rangeHigh"] is { } high ? JsonNode.Parse((string)high!) : null,
        ["expectedRevision"] = item["revision"]!.DeepClone(),
    };

    public static Task<HttpResponseMessage> PutRawAsync(Browser browser, string itemId, HttpContent body) => browser.SendAsync(HttpMethod.Put, $"{AdminItems}/{itemId}", body);

    /// <summary>項目を読み、決まったところだけを変えて送る。</summary>
    public static async Task<HttpResponseMessage> ChangeAsync(Browser admin, string itemId, Action<JsonObject> edit)
    {
        var body = PutBodyOf(await ReadItemAsync(admin, itemId));
        edit(body);
        return await admin.SendAsync(HttpMethod.Put, $"{AdminItems}/{itemId}", body);
    }

    public static Task<HttpResponseMessage> RenameAsync(Browser admin, string itemId, string name) => ChangeAsync(admin, itemId, b => b["name"] = name);

    public static async Task SetActiveAsync(Browser admin, string itemId, bool active) =>
        await ExpectAsync(await ChangeAsync(admin, itemId, b => b["active"] = active), HttpStatusCode.OK, active ? "「使う」に戻す" : "「使わない」にする");

    // ---------- 予診 ----------

    /// <summary>予診を開いた先（同じ患者・同じ受付）。</summary>
    public sealed record Visit(string PatientId, string EncounterId, DateTimeOffset At);

    public sealed record Taken(string Id, string VersionId, int Version, Visit Visit);

    public static JsonObject ValuesBody(Visit visit, params (string Item, string Unit, string Value)[] values) => new()
    {
        ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = visit.PatientId, ["measuredAt"] = visit.At.ToString("O", CultureInfo.InvariantCulture),
        ["measurements"] = new JsonArray(values.Select(v => (JsonNode?)new JsonObject
        {
            ["itemId"] = v.Item, ["unit"] = v.Unit, ["value"] = JsonNode.Parse(v.Value), ["confirmOutOfRange"] = false,
        }).ToArray()),
    };

    public static async Task<Taken> RecordAsync(Browser nurse, Visit visit, params (string Item, string Unit, string Value)[] values)
    {
        var json = await ExpectAsync(await nurse.PostAsync($"/api/encounters/{visit.EncounterId}/preinterviews", ValuesBody(visit, values)), HttpStatusCode.Created, "予診を記録する");
        return new Taken((string)json["preinterviewId"]!, (string)json["versionId"]!, 1, visit);
    }

    public static async Task<Taken> CorrectAsync(Browser nurse, Taken taken, params (string Item, string Unit, string Value)[] values)
    {
        var body = ValuesBody(taken.Visit, values);
        (body["encounterId"], body["expectedVersionNumber"], body["reason"]) = (taken.Visit.EncounterId, taken.Version, "測り直した（試験の理由）");
        var json = await ExpectAsync(await nurse.PostAsync($"/api/preinterviews/{taken.Id}/corrections", body), HttpStatusCode.OK, "予診を訂正する");
        return taken with { VersionId = (string)json["versionId"]!, Version = (int)json["versionNumber"]! };
    }

    public static async Task VoidAsync(Browser nurse, Taken taken) =>
        await ExpectAsync(await nurse.PostAsync($"/api/preinterviews/{taken.Id}/void", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = taken.Visit.PatientId, ["encounterId"] = taken.Visit.EncounterId, ["expectedVersionNumber"] = taken.Version,
            ["reason"] = "受付を誤った（試験の理由）",
        }), HttpStatusCode.OK, "予診を取消にする");

    // ---------- 表示（版ごとの「名前=値」） ----------

    /// <summary>版1つの測定値の「名前=値」を、並べ替えて返す。</summary>
    public static string[] Shown(JsonNode version) =>
        [.. version["measurements"]!.AsArray().Select(m => $"{(string)m!["itemName"]!}={(string)m["value"]!}").Order(StringComparer.Ordinal)];

    /// <summary>版の一覧の表示（版の番号 → 「名前=値」）。</summary>
    public static async Task<SortedDictionary<int, string[]>> VersionsShownAsync(Browser reader, Taken taken)
    {
        var json = await ExpectAsync(await reader.GetAsync($"/api/preinterviews/{taken.Id}/versions?patientId={taken.Visit.PatientId}&encounterId={taken.Visit.EncounterId}"), HttpStatusCode.OK);
        return new SortedDictionary<int, string[]>(json["versions"]!.AsArray().ToDictionary(v => (int)v!["versionNumber"]!, v => Shown(v!)));
    }

    /// <summary>受付ごとの読みの表示（予診の ID → 今の版の「名前=値」。取消した予診も含む）。</summary>
    public static async Task<Dictionary<string, string[]>> EncounterShownAsync(Browser reader, Visit visit) =>
        (await ExpectAsync(await reader.GetAsync($"/api/encounters/{visit.EncounterId}/preinterviews?patientId={visit.PatientId}"), HttpStatusCode.OK))["preinterviews"]!.AsArray()
            .ToDictionary(p => (string)p!["preinterviewId"]!, p => Shown(p!), StringComparer.Ordinal);

    /// <summary>時系列の表示（予診の ID → 今の版の「名前=値」。取消した予診も含めて頼む）。</summary>
    public static async Task<Dictionary<string, string[]>> TimelineShownAsync(Browser reader, string patientId) =>
        (await ExpectAsync(await reader.GetAsync($"/api/record-history/{patientId}?includeVoided=true"), HttpStatusCode.OK))["otherItems"]!.AsArray()
            .Where(r => (string)r!["recordType"]! == "preinterview").ToDictionary(r => (string)r!["preinterviewId"]!, r => Shown(r!), StringComparer.Ordinal);

    // ---------- DB（管理用の接続） ----------

    private static async Task<NpgsqlCommand> CommandAsync(NpgsqlConnection connection, string sql, (string Name, object Value)[] parameters)
    {
        await connection.OpenAsync(Ct);
        var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return command;
    }

    /// <summary>
    /// 「#1244 の前にできた状態」を作る：トリガーを外した管理用の接続で文を流す（設計メモ 17.6。名前を変えた後の状態は API では作れない）。
    /// 変わった行がなければ落とす（場面の作り方の誤りを先に見つける）。
    /// </summary>
    public static async Task AsBefore1244Async(TestDatabase database, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(database.AdminConnectionString);
        await using var command = await CommandAsync(connection, "SET session_replication_role = replica; " + sql, parameters);
        Assert.True(await command.ExecuteNonQueryAsync(Ct) > 0, "場面の準備で1行も変わらなかった");
    }

    /// <summary>名前を変えたことのある項目：項目の名前・revision と、変更の履歴の行をそろえる（#1244 の前の正しい操作と同じ行）。</summary>
    public static Task RenamedBefore1244Async(TestDatabase database, string itemId, string name, Guid by) => AsBefore1244Async(database, """
        UPDATE records.measurement_item SET name = @n, revision = revision + 1 WHERE id = @i;
        INSERT INTO records.measurement_item_change (id, tenant_id, item_id, kind, name, range_low, range_high, display_order, active, revision, changed_at, changed_by)
        SELECT gen_random_uuid(), tenant_id, id, 'updated', name, range_low, range_high, display_order, active, revision, now(), @b FROM records.measurement_item WHERE id = @i;
        """, ("i", Guid.Parse(itemId)), ("n", name), ("b", by));

    public static async Task<string> TextAsync(TestDatabase database, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(database.AdminConnectionString);
        await using var command = await CommandAsync(connection, sql, parameters);
        return Convert.ToString(await command.ExecuteScalarAsync(Ct), CultureInfo.InvariantCulture) ?? "";
    }

    public static Task<string> StoredNameAsync(TestDatabase database, string itemId) =>
        TextAsync(database, "SELECT name FROM records.measurement_item WHERE id = @i", ("i", Guid.Parse(itemId)));

    /// <summary>医療機関の項目と変更の履歴の全列と、項目の変更の監査の件数（「何も書かれない」を中身で比べる）。</summary>
    public static Task<string> ItemsPrintAsync(TestDatabase database, Guid tenant) => TextAsync(database, """
        SELECT (SELECT coalesce(string_agg(to_jsonb(i)::text, E'\n' ORDER BY i.id), '') FROM records.measurement_item i WHERE i.tenant_id = @t) || E'\n--\n'
            || (SELECT coalesce(string_agg(to_jsonb(c)::text, E'\n' ORDER BY c.id), '') FROM records.measurement_item_change c WHERE c.tenant_id = @t) || E'\n--\n'
            || (SELECT count(*) FROM audit.audit_entry a WHERE a.tenant_id = @t AND a.action = 'measurement_item.changed')
        """, ("t", tenant));

    /// <summary>項目の変更の履歴（revision の順の「種類:名前:revision」）。</summary>
    public static Task<string> HistoryAsync(TestDatabase database, string itemId) => TextAsync(database,
        "SELECT coalesce(string_agg(kind || ':' || name || ':' || revision, ',' ORDER BY revision), '') FROM records.measurement_item_change WHERE item_id = @i", ("i", Guid.Parse(itemId)));
}
