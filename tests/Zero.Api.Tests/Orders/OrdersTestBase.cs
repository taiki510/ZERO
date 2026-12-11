using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Records;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 処方の入力と確定（#421、リスクA）の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた。
/// 設計は docs/specs/prescriptions.md（5節の表、6節の手順、7節の API、9節、11.1）と ADR-0036。
/// Orders のモジュールの型は参照せず、HTTP の形と DB の表（設計メモ 5節の名前）だけを使う（実装前でも試験の部品全体がコンパイルできるように）。
///
/// 架空のマスタは、医療機関ごとに、所有者の接続（zero_owner）で直接 orders.master_release・drug・drug_unit・usage・master_current に入れる
/// （設計メモ 3.2：読み込みは所有者の接続。試験の期待値をマスタのファイルの中身に依存させないため。出典は「ZERO試験マスタ」で、開発の種まきの
/// 「ZERO架空マスタ」とぶつからない）。薬の名前は実在の製品名・会社名を使わない。
///
/// 設計メモが決めていなくて推測した点（実装のときに食い違えば、設計メモか試験のどちらかを直す。名前の合わせ込みはここだけで済むようにしてある）：
/// G1 409・403 の問題の type は、記録と同じ「urn:zero:problem:&lt;符号&gt;」の形（例 urn:zero:problem:prescription-context-mismatch）。
/// G2 400 の本文の errors は配列で、各要素が lineNo・field・code・allowedDecimals（7.2）。行に属さない誤りは lineNo が null か無い。
/// G3 一覧（7.3）の review は「行ごと」の配列で、各要素が lineNo を持つ。once・daily・ingredient は、変換できたときは amount・unitLabel を持つ物、
///    できないときは notConvertible（理由の符号の文字列）を持つ物。時点ごとの量の行の once は timed（timing・amount の配列）を持つ。
/// G4 量の値（amount）は読みで文字列か数値のどちらで返ってもよい（10進として比べる）。正規の10進の表記で末尾の0は付かない前提で "4.5" と比べない。
/// G5 確定の 409 master-entry-unavailable・400 prescription-incomplete・409 note-quantity-unacknowledged の本文は、行の番号を lines（数の配列）で返す。
///    行の番号の項目名は決まっていないので、本文の生の文字列に番号が出ていることまでは見ず、type だけを照らす。
/// G6 作成の 201 の本文は prescriptionId・revision（7.2）。版1の下書きの revision は 1。
/// G7 受付の状態は、記録の試験と同じく受付1件の応答（GET /api/encounters/{id}）の status で見る。
/// </summary>
public abstract class OrdersTestBase : RecordsTestBase
{
    protected const string Rx = "/api/prescriptions";
    protected const string Masters = "/api/order-masters";

    // ---------- 架空のマスタ（所有者の接続で入れる） ----------

    /// <summary>試験のマスタの1つの版。DrugRelease・UsageRelease は master_release の id。</summary>
    protected sealed record MasterIds(Guid DrugRelease, Guid UsageRelease);

    /// <summary>
    /// 試験のマスタの中身。どの版にも同じ符号で入れる（版ごとに行を持つ。3.2）。
    /// ZXT001 架空薬A錠 250：製剤の単位は錠（小数1桁）、含量 250mg/錠、成分量の単位 mg（小数0桁）。
    /// ZXN001 架空薬N錠：錠（小数1桁）、含量なし（成分量へ変換できない）。
    /// ZXI001 架空インスリン注：単位（小数0桁）、含量なし（時点ごとの量を使う）。
    /// ZXZ001 降圧薬Z錠：錠（小数1桁）、含量 5mg/錠（CASE-01 の降圧薬Z の役）。
    /// ZU0103 1日3回毎食後（朝・昼・夕、3回、日数）、ZU0101 1日1回朝食後（朝、1回、日数）、ZU0900 頓用（時点なし、回数なし、回数で出す）。
    /// </summary>
    protected const string DrugA = "ZXT001";
    protected const string DrugNoStrength = "ZXN001";
    protected const string DrugInsulin = "ZXI001";
    protected const string DrugZ = "ZXZ001";
    protected const string Tid = "ZU0103";
    protected const string Qd = "ZU0101";
    protected const string Prn = "ZU0900";
    protected const string DrugAName = "架空薬A錠 250";
    protected const string MasterSource = "ZERO試験マスタ";

    /// <summary>
    /// 医療機関に試験のマスタの1つの版を入れ、今の版にする。unavailableDrugs に挙げた薬は available = false で入れる。
    /// version は版の文字（同じ医療機関で版を重ねるときに変える）。
    /// </summary>
    protected async Task<MasterIds> SeedMastersAsync(TestTenant tenant, string version = "2026.12.1", params string[] unavailableDrugs)
    {
        var drugRelease = Guid.NewGuid();
        var usageRelease = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(Root.Database.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        async Task Exec(string sql, params (string Name, object? Value)[] parameters)
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(Ct);
        }

        await Exec("SELECT set_config('zero.tenant_id', @t, true)", ("t", tenant.Id.ToString()));
        foreach (var (id, kind) in new[] { (drugRelease, "drug"), (usageRelease, "usage") })
        {
            await Exec("""
                INSERT INTO orders.master_release (id, tenant_id, kind, source, version, published_on, content_sha256)
                VALUES (@id, @t, @k, @s, @v, DATE '2026-12-01', @sha)
                """, ("id", id), ("t", tenant.Id), ("k", kind), ("s", MasterSource), ("v", version), ("sha", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(id.ToByteArray()))));
        }

        var drugs = new (string Code, string Name, string Kana, string ProductUnit, decimal? Strength, string? StrengthUnit, (string Code, string Label, string Substance, short Decimals)[] Units)[]
        {
            (DrugA, DrugAName, "カクウヤクエージョウ", "tablet", 250m, "mg", [("tablet", "錠", "product", 1), ("mg", "mg", "ingredient", 0)]),
            (DrugNoStrength, "架空薬N錠", "カクウヤクエヌジョウ", "tablet", null, null, [("tablet", "錠", "product", 1)]),
            (DrugInsulin, "架空インスリン注", "カクウインスリンチュウ", "unit", null, null, [("unit", "単位", "product", 0)]),
            (DrugZ, "降圧薬Z錠", "コウアツヤクゼットジョウ", "tablet", 5m, "mg", [("tablet", "錠", "product", 1), ("mg", "mg", "ingredient", 1)]),
        };
        foreach (var d in drugs)
        {
            await Exec("""
                INSERT INTO orders.drug (tenant_id, release_id, release_kind, code, name, name_kana, product_unit, strength_amount, strength_unit, route, available)
                VALUES (@t, @r, 'drug', @c, @n, @k, @pu, @sa, @su, 'oral', @av)
                """, ("t", tenant.Id), ("r", drugRelease), ("c", d.Code), ("n", d.Name), ("k", d.Kana), ("pu", d.ProductUnit), ("sa", d.Strength), ("su", d.StrengthUnit), ("av", !unavailableDrugs.Contains(d.Code)));
            foreach (var u in d.Units)
            {
                await Exec("""
                    INSERT INTO orders.drug_unit (tenant_id, release_id, drug_code, unit_code, unit_label, substance, decimals)
                    VALUES (@t, @r, @c, @u, @l, @s, @d)
                    """, ("t", tenant.Id), ("r", drugRelease), ("c", d.Code), ("u", u.Code), ("l", u.Label), ("s", u.Substance), ("d", u.Decimals));
            }
        }

        var usages = new (string Code, string Name, string[] Timings, short? Times, string Kind)[]
        {
            (Tid, "1日3回 毎食後", ["morning", "noon", "evening"], 3, "days"),
            (Qd, "1日1回 朝食後", ["morning"], 1, "days"),
            (Prn, "頓用 痛いとき", [], null, "times"),
        };
        foreach (var u in usages)
        {
            await Exec("""
                INSERT INTO orders.usage (tenant_id, release_id, release_kind, code, name, timings, times_per_day, duration_kind, available)
                VALUES (@t, @r, 'usage', @c, @n, @tm, @x, @k, true)
                """, ("t", tenant.Id), ("r", usageRelease), ("c", u.Code), ("n", u.Name), ("tm", u.Timings), ("x", u.Times), ("k", u.Kind));
        }

        foreach (var (id, kind) in new[] { (drugRelease, "drug"), (usageRelease, "usage") })
        {
            await Exec("""
                INSERT INTO orders.master_current (tenant_id, kind, release_id) VALUES (@t, @k, @r)
                ON CONFLICT (tenant_id, kind) DO UPDATE SET release_id = EXCLUDED.release_id
                """, ("t", tenant.Id), ("k", kind), ("r", id));
        }

        await tx.CommitAsync(Ct);
        return new MasterIds(drugRelease, usageRelease);
    }

    // ---------- 本文の部品（7.2） ----------

    protected static JsonObject Uniform(string amount, string unit = "tablet", string per = "once", string substance = "product") => new()
    {
        ["mode"] = "uniform",
        ["amount"] = amount,
        ["unit"] = unit,
        ["per"] = per,
        ["substance"] = substance,
    };

    protected static JsonObject PerTiming(string unit, string substance, params (string Timing, string Amount)[] doses) => new()
    {
        ["mode"] = "per_timing",
        ["unit"] = unit,
        ["substance"] = substance,
        ["doses"] = new JsonArray(doses.Select(d => (JsonNode?)new JsonObject { ["timing"] = d.Timing, ["amount"] = d.Amount }).ToArray()),
    };

    /// <summary>行の1件。dose・usageCode・duration は null で省く（量がまだない行）。</summary>
    protected static JsonObject Line(MasterIds m, int lineNo, string drugCode = DrugA, JsonObject? dose = null, string? usageCode = Tid,
        string? days = "28", string durationKind = "days", string note = "", Guid? drugRelease = null, Guid? usageRelease = null)
    {
        var line = new JsonObject
        {
            ["lineNo"] = lineNo,
            ["drugReleaseId"] = (drugRelease ?? m.DrugRelease).ToString(),
            ["drugCode"] = drugCode,
            ["note"] = note,
        };
        if (dose is not null) line["dose"] = dose;
        if (usageCode is not null)
        {
            line["usageReleaseId"] = (usageRelease ?? m.UsageRelease).ToString();
            line["usageCode"] = usageCode;
        }

        if (days is not null) line["duration"] = new JsonObject { ["kind"] = durationKind, ["value"] = days };
        return line;
    }

    /// <summary>1.5錠を1回量・製剤量で、1日3回毎食後、28日（揃った行）。</summary>
    protected static JsonObject StandardLine(MasterIds m, int lineNo = 1, string amount = "1.5", string note = "") =>
        Line(m, lineNo, DrugA, Uniform(amount), Tid, "28", note: note);

    // ---------- 呼び出し（7.2〜7.4） ----------

    protected static Task<HttpResponseMessage> CreateRxAsync(Browser browser, string encounterId, string patientId, Guid? requestId = null,
        string? copyFromVersionId = null, string? dispensing = null)
    {
        var body = new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
        };
        if (dispensing is not null) body["dispensing"] = dispensing;
        if (copyFromVersionId is not null) body["copyFromVersionId"] = copyFromVersionId;
        return browser.PostAsync($"{Enc}/{encounterId}/prescriptions", body);
    }

    protected static async Task<(string PrescriptionId, int Revision)> CreateRxOkAsync(Browser browser, string encounterId, string patientId, string? copyFromVersionId = null)
    {
        var response = await CreateRxAsync(browser, encounterId, patientId, copyFromVersionId: copyFromVersionId);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = (await JsonOf(response))!;
        return ((string)json["prescriptionId"]!, (int)json["revision"]!);
    }

    protected static JsonObject RxSaveBody(string patientId, string encounterId, int expectedRevision, params JsonObject[] lines) => new()
    {
        ["patientId"] = patientId,
        ["encounterId"] = encounterId,
        ["expectedRevision"] = expectedRevision,
        ["dispensing"] = "outside",
        ["lines"] = new JsonArray(lines.Select(l => (JsonNode?)l).ToArray()),
    };

    protected static Task<HttpResponseMessage> SaveRxAsync(Browser browser, string prescriptionId, JsonObject body) =>
        browser.SendAsync(HttpMethod.Put, $"{Rx}/{prescriptionId}/draft", body);

    protected static async Task<int> SaveRxOkAsync(Browser browser, string prescriptionId, string patientId, string encounterId, int expectedRevision, params JsonObject[] lines)
    {
        var response = await SaveRxAsync(browser, prescriptionId, RxSaveBody(patientId, encounterId, expectedRevision, lines));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (int)(await JsonOf(response))!["revision"]!;
    }

    protected static Task<HttpResponseMessage> FinalizeRxAsync(Browser browser, string prescriptionId, string patientId, string encounterId, int expectedRevision,
        Guid? requestId = null, params int[] acknowledgedNoteLines) =>
        browser.PostAsync($"{Rx}/{prescriptionId}/finalize", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["expectedRevision"] = expectedRevision,
            ["acknowledgedNoteLines"] = new JsonArray(acknowledgedNoteLines.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray()),
        });

    /// <summary>確定して、版の ID を返す。</summary>
    protected static async Task<string> FinalizeRxOkAsync(Browser browser, string prescriptionId, string patientId, string encounterId, int expectedRevision, params int[] acknowledgedNoteLines)
    {
        var response = await FinalizeRxAsync(browser, prescriptionId, patientId, encounterId, expectedRevision, null, acknowledgedNoteLines);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (string)(await JsonOf(response))!["versionId"]!;
    }

    /// <summary>新しい処方（版1・試み1）の下書きの破棄。#540（prescriptions.md 15.6.4）で、破棄する下書きを本文の版・試みで指す形になった。</summary>
    protected static Task<HttpResponseMessage> DiscardRxAsync(Browser browser, string prescriptionId, string patientId, string encounterId, int expectedRevision) =>
        browser.PostAsync($"{Rx}/{prescriptionId}/discard", new JsonObject
        {
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["expectedRevision"] = expectedRevision,
            ["versionNumber"] = 1,
            ["attemptNumber"] = 1,
        });

    protected static Task<HttpResponseMessage> ListRxAsync(Browser browser, string encounterId) => browser.GetAsync($"{Enc}/{encounterId}/prescriptions");

    protected static async Task<JsonNode> ListRxOkAsync(Browser browser, string encounterId)
    {
        var response = await ListRxAsync(browser, encounterId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    protected static Task<HttpResponseMessage> SourcesAsync(Browser browser, string encounterId) => browser.GetAsync($"{Enc}/{encounterId}/prescription-sources");

    protected static async Task<JsonNode> SourcesOkAsync(Browser browser, string encounterId)
    {
        var response = await SourcesAsync(browser, encounterId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    /// <summary>写す元の候補の配列。応答が配列そのものでも、items などの包みでもよい（7.4 は項目だけを決めている）。</summary>
    protected static JsonArray SourceItems(JsonNode sources) =>
        sources as JsonArray ?? sources["items"]?.AsArray() ?? sources["sources"]?.AsArray() ?? sources["finalized"]?.AsArray()
        ?? throw new InvalidOperationException("写す元の候補の配列が見つからない（推測を直す）");

    protected static string ProblemOf(string code) => $"urn:zero:problem:{code}";

    /// <summary>400 の本文の errors の符号の一覧（G2）。</summary>
    protected static async Task<IReadOnlyList<(int? LineNo, string? Field, string Code, int? AllowedDecimals)>> ErrorsOf(HttpResponseMessage response)
    {
        var json = await JsonOf(response);
        var errors = json?["errors"] as JsonArray ?? [];
        return errors.Select(e => (
            e?["lineNo"] is JsonValue ln ? (int?)ln.GetValue<int>() : null,
            (string?)e?["field"],
            (string?)e?["code"] ?? "",
            e?["allowedDecimals"] is JsonValue ad ? (int?)ad.GetValue<int>() : null)).ToList();
    }

    /// <summary>JSON の量の値を10進で読む（文字列でも数値でもよい。G4）。</summary>
    protected static decimal Dec(JsonNode? node) =>
        node is null ? throw new InvalidOperationException("量がない")
        : decimal.Parse(node.GetValueKind() == System.Text.Json.JsonValueKind.String ? node.GetValue<string>() : node.ToJsonString(), NumberStyles.Number, CultureInfo.InvariantCulture);

    /// <summary>review の lineNo の行（G3）。</summary>
    protected static JsonNode ReviewLine(JsonNode draft, int lineNo)
    {
        var review = draft["review"] as JsonArray ?? draft["review"]?["lines"] as JsonArray
            ?? throw new InvalidOperationException("review の行の配列がない（推測 G3 を直す）");
        return review.Single(r => (int)r!["lineNo"]! == lineNo)!;
    }

    // ---------- DB を数える（管理用の接続。行単位のセキュリティを越える） ----------

    protected async Task<long> CountAsync(string sql, params (string Name, object Value)[] parameters) =>
        Convert.ToInt64(await ScalarAdminAsync(sql, parameters), CultureInfo.InvariantCulture);

    protected Task<long> CountPrescriptionsAsync(TestTenant tenant) =>
        CountAsync("SELECT count(*) FROM orders.prescription WHERE tenant_id = @t", ("t", tenant.Id));

    protected Task<long> CountRxVersionsAsync(TestTenant tenant) =>
        CountAsync("SELECT count(*) FROM orders.prescription_version WHERE tenant_id = @t", ("t", tenant.Id));

    protected Task<long> CountRxContentsAsync(TestTenant tenant) =>
        CountAsync("SELECT count(*) FROM orders.prescription_content WHERE tenant_id = @t", ("t", tenant.Id));

    /// <summary>その患者に属する処方・中身・下書き・版の行の数（取り違えで増えていないことを見る）。</summary>
    protected async Task<(long Prescriptions, long Contents, long Drafts, long Versions)> RowsOfPatientAsync(string patientId)
    {
        var p = Guid.Parse(patientId);
        return (
            await CountAsync("SELECT count(*) FROM orders.prescription WHERE patient_id = @p", ("p", p)),
            await CountAsync("SELECT count(*) FROM orders.prescription_content WHERE patient_id = @p", ("p", p)),
            await CountAsync("SELECT count(*) FROM orders.prescription_draft WHERE patient_id = @p", ("p", p)),
            await CountAsync("SELECT count(*) FROM orders.prescription_version WHERE patient_id = @p", ("p", p)));
    }

    /// <summary>その受付の処方・版の行の数。</summary>
    protected async Task<(long Prescriptions, long Versions)> RowsOfEncounterAsync(string encounterId)
    {
        var e = Guid.Parse(encounterId);
        return (
            await CountAsync("SELECT count(*) FROM orders.prescription WHERE encounter_id = @e", ("e", e)),
            await CountAsync("SELECT count(*) FROM orders.prescription_version v JOIN orders.prescription p ON p.tenant_id = v.tenant_id AND p.id = v.prescription_id WHERE p.encounter_id = @e", ("e", e)));
    }

    /// <summary>
    /// 中身（content）の行の指紋。行のすべての列（薬の版・コード・名前の写し、量の形・数値・単位・基準・製剤量か成分量か・桁、用法の版・コード、
    /// 日数の種類と値、補足）と、行ごとの時点ごとの量（prescription_line_timing_dose）を並べる。content_id は含めない（写した下書きの行が
    /// 元の版の行と同じかを比べるため。臨床安全のレビューの必須1：量の基準・単位・時点ごとの量が写すときに変わらないこと）。
    /// </summary>
    protected async Task<string> ContentLinesFingerprintAsync(Guid contentId) =>
        (string?)await ScalarAdminAsync("""
            SELECT coalesce(string_agg(
                l.line_no || ':' || l.drug_release_id || ':' || l.drug_code || ':' || l.drug_name || ':' ||
                coalesce(l.dose_mode, '-') || ':' || coalesce(l.dose_amount::text, '-') || ':' || coalesce(l.dose_unit, '-') || ':' ||
                coalesce(l.dose_per, '-') || ':' || coalesce(l.dose_substance, '-') || ':' || coalesce(l.dose_unit_decimals::text, '-') || ':' ||
                coalesce(l.usage_release_id::text, '-') || ':' || coalesce(l.usage_code, '-') || ':' ||
                coalesce(l.duration_kind, '-') || ':' || coalesce(l.duration_value::text, '-') || ':' || l.note || ':[' ||
                coalesce((SELECT string_agg(t.timing || '=' || t.amount::text, ';' ORDER BY t.timing)
                          FROM orders.prescription_line_timing_dose t
                          WHERE t.tenant_id = l.tenant_id AND t.content_id = l.content_id AND t.line_no = l.line_no), '') || ']',
                ',' ORDER BY l.line_no), '')
            FROM orders.prescription_line l
            WHERE l.content_id = @c
            """, ("c", contentId)) ?? "";

    /// <summary>
    /// 確定した版の指紋：版の行（中身・確定した人と時刻・元の下書きの revision・補足の量を確かめた行）と、中身の行の指紋（時点ごとの量を含む）。
    /// 確定した版の中身が変わらないこと（REQ-404 の2、REQ-403 の5、順番の試験の I3）を見る。
    /// </summary>
    protected async Task<string> VersionFingerprintAsync(string versionId)
    {
        var head = (string?)await ScalarAdminAsync("""
            SELECT v.content_id::text || '|' || v.version_number || '|' || v.finalized_by || '|' || v.finalized_at::text || '|' ||
                   v.finalized_from_revision || '|' || array_to_string(v.acknowledged_note_lines, ';')
            FROM orders.prescription_version v
            WHERE v.id = @v
            """, ("v", Guid.Parse(versionId))) ?? throw new InvalidOperationException("版がない");
        var contentId = (Guid)(await ScalarAdminAsync("SELECT content_id FROM orders.prescription_version WHERE id = @v", ("v", Guid.Parse(versionId))))!;
        return head + "|" + await ContentLinesFingerprintAsync(contentId);
    }

    /// <summary>処方の今の下書き（いちばん新しい版の下書き）の中身の ID。</summary>
    protected async Task<Guid> DraftContentIdAsync(string prescriptionId) =>
        (Guid)(await ScalarAdminAsync(
            "SELECT content_id FROM orders.prescription_draft WHERE prescription_id = @r ORDER BY version_number DESC LIMIT 1",
            ("r", Guid.Parse(prescriptionId))))!;

    /// <summary>
    /// 1人の患者の受付と、試験のマスタまで用意する。受付は「受付済み」（accepted）のまま（サーバーは accepted でも処方の作成を許す。設計メモ 3.3・6.2）。
    /// </summary>
    protected async Task<(Setup S, MasterIds M, string PatientId, string EncounterId)> OneEncounterAsync(int person = 1)
    {
        var s = await SetUpReceptionAsync();
        var m = await SeedMastersAsync(s.Tenant);
        var patient = await RegisterOkAsync(s.Clerk, Person(person));
        var encounterId = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        return (s, m, patient.Id, encounterId);
    }

    /// <summary>1人の患者の受付に、揃った1行の処方の下書きを1件作る。</summary>
    protected async Task<(Setup S, MasterIds M, string PatientId, string EncounterId, string PrescriptionId, int Revision)> OneRxDraftAsync(params JsonObject[] lines)
    {
        var (s, m, patientId, encounterId) = await OneEncounterAsync();
        var (rx, revision) = await CreateRxOkAsync(s.Physician, encounterId, patientId);
        revision = await SaveRxOkAsync(s.Physician, rx, patientId, encounterId, revision, lines.Length == 0 ? [StandardLine(m)] : lines);
        return (s, m, patientId, encounterId, rx, revision);
    }

    /// <summary>
    /// 同じ医療機関に、同じ読み（カクウ　タロウ）の2人の患者 P1・P1'（Person(1)・Person(2)）と、それぞれの受付を作る（HZ-001 の形の取り違えを試す）。
    /// </summary>
    protected async Task<(Setup S, MasterIds M, string P1, string E1, string P2, string E2)> TwoPatientsAsync()
    {
        var s = await SetUpReceptionAsync();
        var m = await SeedMastersAsync(s.Tenant);
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s));
        return (s, m, p1.Id, e1, p2.Id, e2);
    }

    /// <summary>その受付に、標準の1行の処方を作って確定し、(処方ID, 版ID) を返す。</summary>
    protected static async Task<(string PrescriptionId, string VersionId)> FinalizedRxAsync(Setup s, MasterIds m, string patientId, string encounterId, string amount = "1.5")
    {
        var (rx, revision) = await CreateRxOkAsync(s.Physician, encounterId, patientId);
        revision = await SaveRxOkAsync(s.Physician, rx, patientId, encounterId, revision, StandardLine(m, 1, amount));
        return (rx, await FinalizeRxOkAsync(s.Physician, rx, patientId, encounterId, revision));
    }
}
