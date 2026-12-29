using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 処方箋の発行・交付・始末・出さないの記録（#541、M3-12c、リスクA。REQ-511）の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた。
/// 設計は docs/specs/prescription-slips.md（3.6〜3.9・3.13・4.3・5.4〜5.6・5.8・6〜9・12.1・13節・17.7）と ADR-0056。
/// 実装の型は参照せず、HTTP の形と DB の表（設計メモ 5節の名前）だけを使う（実装前でも試験の部品全体がコンパイルできるように）。
/// 画面の試験（PS-42・PS-44・PS-48）は #996（M3-12d）の範囲なので、ここには置かない。
///
/// 設計メモが決めていなくて推測した点（実装で食い違えば、設計メモか試験のどちらかを直す。名前の合わせ込みはこのファイルで済むようにしてある）：
/// S1 409・403・400 の問題の type は、今の処方と同じ「urn:zero:problem:&lt;符号&gt;」の形。
/// S2 409 slip-not-printable の blockers と 8.1 の blockers は配列。各要素は、符号の文字列だけか、符号の文字列と行の番号（名前に "line" を含む項目。整数か整数の配列）を持つ物
///    （<see cref="BlockersOf"/>。項目名に頼らない）。
/// S3 8.3 の応答は配列そのものか、items の包み。紙の配列は slips。患者の表示の項目の入れ物の名前は決まっていないので、件の文字列の値をすべて集めて照らす（<see cref="TextsOf"/>）。
/// S4 409 slip-not-current の状態の符号（replaced・outdated・settled）は、本文のどこかの文字列の値に出る（項目名は決まっていない）。
/// S5 「今日」「発行した日」は、ほかの Orders・Reception の時刻と同じく DB の now() の東京の日付。日付を進める代わりに、DB の行を過去へずらす
///    （<see cref="AgeAsync"/>。Reception の既にある試験と同じ手）。TimeProvider で日付を決める実装なら、ここだけを直す。
/// S6 閲覧の理由の accessReason は、発行は本文、GET はクエリ（9.2）。符号は patients.md 5.4 の result_followup を使う。
/// S7 取り違えの未遂の拒否の記録は、監査の outcome = denied の行か access.authorization_denial の行が増えることで見る（操作の符号の値は決まっていないので照らさない）。
/// S8 監査の対象の種類（target_type）は、ほかの種類と同じ snake_case で prescription_slip・prescription_version、target_id は発行・版の行の id。
///    9.2 は「補足に版の ID・第N回・区分・outcome・reason」と書くが、今の監査の表に補足の欄がないので照らしていない（PR 本文に書いた）。
/// S9 量の名前と値の文字の間に空白を数えるか（6.7「合わせた」）は決まっていないので、分量の段の境目ちょうどの値は使わない。
/// </summary>
[Trait("Issue", "541")]
public abstract class Issue541SlipTestBase : Issue911TotalQuantityTestBase
{
    protected const string Slips = "/api/prescription-slips";
    protected const string AttentionPath = Slips + "/attention";
    protected const string AccessReason = "result_followup"; // S6

    /// <summary>処方箋の印刷を許す職種の設定（staff.prescription_print_roles）に渡す値。</summary>
    protected static readonly string[] NurseOnly = ["nurse"];

    /// <summary>看護師に処方箋の印刷を許す。権限の設定なので、別の管理者の承認を通す（#84 の実装F）。</summary>
    protected async Task LetNursesPrintAsync(World w) =>
        await ChangePermissionSettingAsync(w.Admin, await LoginAsync(w.Tenant, "test-admin-02", "試験 管理者二", Role.Admin), "staff.prescription_print_roles", NurseOnly);

    protected const string FacilityName = "架空内科クリニック";
    protected const string FacilityAddress = "架空県架空市架空町1-1";
    protected const string CorrectionReason = "架空の理由：量の入力の誤り";

    /// <summary>1つの医療機関の準備（受付の職員・医師・マスタ・管理者）。</summary>
    protected sealed record World(Setup S, MasterIds M, Browser Admin)
    {
        public TestTenant Tenant => S.Tenant;
        public Browser Clerk => S.Clerk;
        public Browser Physician => S.Physician;
    }

    /// <summary>1人の患者の1つの受付。</summary>
    protected sealed record Visit(string P, string Number, string E);

    /// <summary>1つの処方と、その受付。V は今の確定版の ID。</summary>
    protected sealed record RxOf(Visit At, string Rx, string V);

    /// <summary>1回の発行（紙）。Body は発行の応答。</summary>
    protected sealed record Slip(string Id, int IssueNumber, JsonNode Body)
    {
        public JsonNode Document => Body["document"]!;
    }

    protected sealed record Correcting(int VersionNumber, int AttemptNumber, int Revision);

    // ---------- 準備 ----------

    /// <summary>医療機関・職員・マスタを用意し、管理者が医療機関の情報を入れる（withFacility が false なら入れない）。</summary>
    protected async Task<World> WorldAsync(string code = "kakuu-01", string name = "架空第一クリニック", bool withFacility = true,
        string facilityName = FacilityName, string facilityAddress = FacilityAddress, (string Code, string Label)? extraInsulinTotal = null)
    {
        var s = await SetUpReceptionAsync(code, name);
        var m = await SeedTotalMastersAsync(s.Tenant, extraInsulinTotal: extraInsulinTotal);
        var admin = await LoginAsync(s.Tenant, "test-admin-01", "試験 管理者一", Role.Admin);
        if (withFacility) await RecordFacilityAsync(admin, 0, facilityName, facilityAddress);
        return new World(s, m, admin);
    }

    protected static async Task RecordFacilityAsync(Browser admin, int expectedVersion, string name = FacilityName, string address = FacilityAddress,
        string phone = "000-0000-0000", string prefecture = "13", string institution = "0000000")
    {
        var response = await admin.PostAsync("/api/facility-profile/versions", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["expectedVersion"] = expectedVersion,
            ["name"] = name,
            ["address"] = address,
            ["phone"] = phone,
            ["prefectureCode"] = prefecture,
            ["institutionCode"] = institution,
        });
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"医療機関の情報の記録が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    /// <summary>患者を登録し、受付を作る。既定では「保険なし」を選ぶ（保険を選んでいない受付の処方は刷れないため。3.9）。</summary>
    protected static async Task<Visit> VisitAsync(World w, int person = 1, bool selectNoInsurance = true, JsonObject? personBody = null)
    {
        var patient = await RegisterOkAsync(w.Clerk, personBody ?? Person(person));
        var e = await CreateOkAsync(w.Clerk, CreateBody(patient.Id, w.S));
        var visit = new Visit(patient.Id, patient.Number, e);
        if (selectNoInsurance) await SelectAsync(w, visit, null, [], null);
        return visit;
    }

    /// <summary>受付の保険を選ぶ（#530 の口）。選択の ID を返す（次の選択の expectedSelectionId に使う）。</summary>
    protected static async Task<string> SelectAsync(World w, Visit at, string? medical, string[] publics, string? expected)
    {
        var response = await w.Clerk.PostAsync($"{Enc}/{at.E}/insurance-selections", new JsonObject
        {
            ["patientId"] = at.P,
            ["requestId"] = Guid.NewGuid().ToString(),
            ["expectedSelectionId"] = expected,
            ["medical"] = medical,
            ["publicExpenses"] = new JsonArray(publics.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()),
        });
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"保険の選択が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return (string)(await JsonOf(response))!["selectionId"]!;
    }

    /// <summary>
    /// 確定した院外処方を1件作る。lines を渡さなければ、架空薬A錠を1回1錠・1日3回毎食後・28日の1行。
    /// 補足に量のある行はないので、確かめた行（acknowledgedNoteLines）は空で足りる。
    /// </summary>
    protected static async Task<RxOf> FinalizedAsync(World w, Visit at, params JsonObject[] lines)
    {
        var (rx, v) = await FinalizedWithAsync(w.S, at.P, at.E, lines.Length == 0 ? [StandardLine(w.M, 1, "1")] : lines);
        return new RxOf(at, rx, v);
    }

    /// <summary>院内処方を確定する。</summary>
    protected static async Task<RxOf> FinalizedInsideAsync(World w, Visit at)
    {
        var (rx, revision) = await CreateRxOkAsync(w.Physician, at.E, at.P);
        var body = RxSaveBody(at.P, at.E, revision, StandardLine(w.M, 1, "1"));
        body["dispensing"] = "inside";
        var saved = await SaveRxAsync(w.Physician, rx, body);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        return new RxOf(at, rx, await FinalizeRxOkAsync(w.Physician, rx, at.P, at.E, (int)(await JsonOf(saved))!["revision"]!));
    }

    // ---------- 訂正・取消（#540 の口。15.6 の形） ----------

    protected static async Task<Correcting> StartCorrectingAsync(World w, RxOf r)
    {
        var response = await w.Physician.PostAsync($"{Rx}/{r.Rx}/corrections", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = r.At.P, ["encounterId"] = r.At.E, ["baseVersionId"] = r.V,
        });
        var json = await OkAsync(response, HttpStatusCode.Created);
        return new Correcting((int)json["versionNumber"]!, (int?)json["attemptNumber"] ?? 1, (int)json["revision"]!);
    }

    protected static async Task DiscardCorrectingAsync(World w, RxOf r, Correcting c)
    {
        var response = await w.Physician.PostAsync($"{Rx}/{r.Rx}/discard", new JsonObject
        {
            ["patientId"] = r.At.P, ["encounterId"] = r.At.E, ["versionNumber"] = c.VersionNumber, ["attemptNumber"] = c.AttemptNumber, ["expectedRevision"] = c.Revision,
        });
        Assert.True(response.IsSuccessStatusCode, $"訂正の破棄が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    /// <summary>作った訂正の下書きを保存して確定する。(新しい版を指す処方, 確定の応答) を返す。</summary>
    protected static async Task<(RxOf Next, JsonNode Response)> FinishCorrectingAsync(World w, RxOf r, Correcting c, string dispensing = "outside", params JsonObject[] lines)
    {
        var body = RxSaveBody(r.At.P, r.At.E, c.Revision, lines.Length == 0 ? [StandardLine(w.M, 1, "2")] : lines);
        body["dispensing"] = dispensing;
        body["correctionReason"] = CorrectionReason;
        var saved = await OkAsync(await SaveRxAsync(w.Physician, r.Rx, body), HttpStatusCode.OK);
        var finalized = await OkAsync(await FinalizeRxAsync(w.Physician, r.Rx, r.At.P, r.At.E, (int)saved["revision"]!), HttpStatusCode.OK);
        return (r with { V = (string)finalized["versionId"]! }, finalized);
    }

    /// <summary>訂正を作って確定まで行う。lines を渡さなければ1回量を2錠にする。</summary>
    protected static async Task<(RxOf Next, JsonNode Response)> CorrectAsync(World w, RxOf r, string dispensing = "outside", params JsonObject[] lines) =>
        await FinishCorrectingAsync(w, r, await StartCorrectingAsync(w, r), dispensing, lines);

    protected static async Task<JsonNode> CancelRxAsync(World w, RxOf r) =>
        await OkAsync(await w.Physician.PostAsync($"{Rx}/{r.Rx}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = r.At.P, ["encounterId"] = r.At.E, ["versionId"] = r.V,
            ["cause"] = "other", ["reason"] = "架空の理由：重複して確定した",
        }), HttpStatusCode.OK, HttpStatusCode.Created);

    // ---------- 処方箋の口（8節） ----------

    protected static JsonObject IssueBody(RxOf r, Guid? requestId = null, string? cause = null, string? reason = null, bool? waiverAcknowledged = null, string? accessReason = null)
    {
        var body = new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = r.At.P,
            ["encounterId"] = r.At.E,
            ["versionId"] = r.V,
        };
        if (cause is not null)
        {
            var reissue = new JsonObject { ["cause"] = cause };
            if (reason is not null) reissue["reason"] = reason;
            body["reissue"] = reissue;
        }

        if (waiverAcknowledged is { } ack) body["waiverAcknowledged"] = ack;
        if (accessReason is not null) body["accessReason"] = accessReason;
        return body;
    }

    /// <summary>
    /// 発行の本文に previewDigest（窓で見た中身の要約値。7.1。#996 で必須になる）を付けて送るか。#996 の API が入る前は、知らない項目として 400 になるので false。
    /// #996 の実装の PR で true にする（Pending を外すのと同じ扱い。試験の中身は変わらない）。true にし忘れると、発行する試験が全部 400 で落ちる。
    /// </summary>
    protected static bool SendsPreviewDigest => true;

    /// <summary>形は正しい（小文字の16進64字）が、どの見本の値でもない要約値。</summary>
    protected static readonly string UnknownDigest = new('0', 64);

    /// <summary>
    /// 発行する。本文に previewDigest がなければ、画面と同じく、送る直前に 8.1 を読んだ値を付ける（<see cref="SendsPreviewDigest"/>）。
    /// 見本が読めない・刷れない（値が null）ときは <see cref="UnknownDigest"/> を付ける：照らしは他の止める理由より後（7.1 の手順6）なので、それぞれの試験が見ている理由で止まる。
    /// </summary>
    protected static async Task<HttpResponseMessage> IssueAsync(Browser browser, string rx, JsonObject body)
    {
        if (SendsPreviewDigest && !body.ContainsKey("previewDigest")) body["previewDigest"] = await DigestAsync(browser, rx, (string?)body["encounterId"]);
        return await PostIssueAsync(browser, rx, body);
    }

    /// <summary>本文をそのまま送る（previewDigest を足さない）。</summary>
    protected static Task<HttpResponseMessage> PostIssueAsync(Browser browser, string rx, JsonObject body) => browser.PostAsync($"{Rx}/{rx}/slips", body);

    /// <summary>8.1 で今の見本の要約値を読む。閲覧の理由が要る設定なら理由を付けて読む。</summary>
    protected static async Task<string> DigestAsync(Browser browser, string rx, string? encounterId)
    {
        if (encounterId is null) return UnknownDigest;
        var response = await SlipsOfAsync(browser, encounterId);
        if (response.StatusCode == HttpStatusCode.Forbidden) response = await SlipsOfAsync(browser, encounterId, AccessReason);
        if (response.StatusCode != HttpStatusCode.OK) return UnknownDigest;
        var entry = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!["prescriptions"]!.AsArray().SingleOrDefault(x => (string?)x!["prescriptionId"] == rx);
        return (string?)entry?["previewDigest"] ?? UnknownDigest;
    }

    /// <summary>送る直前の 8.1 の読みを数えたくない・待たせたくない試験のために、要約値を先に読んだ本文を作る（<see cref="SendsPreviewDigest"/> が false なら何も読まない）。</summary>
    protected static async Task<JsonObject> PreparedBodyAsync(Browser browser, RxOf r)
    {
        var body = IssueBody(r);
        if (SendsPreviewDigest) body["previewDigest"] = await DigestAsync(browser, r.Rx, r.At.E);
        return body;
    }

    protected static Task<HttpResponseMessage> IssueAsync(Browser browser, RxOf r, string? cause = null, string? reason = null, Guid? requestId = null, bool? waiverAcknowledged = null) =>
        IssueAsync(browser, r.Rx, IssueBody(r, requestId, cause, reason, waiverAcknowledged));

    /// <summary>発行して 201 を確かめる（職員は既定で医事職員）。</summary>
    protected static async Task<Slip> IssueOkAsync(World w, RxOf r, string? cause = null, string? reason = null, bool? waiverAcknowledged = null, Guid? requestId = null, Browser? by = null)
    {
        var json = await OkAsync(await IssueAsync(by ?? w.Clerk, r, cause, reason, requestId, waiverAcknowledged), HttpStatusCode.Created);
        return new Slip((string)json["slipId"]!, (int)json["issueNumber"]!, json);
    }

    protected static JsonObject SlipActionBody(Visit at, Guid? requestId = null) => new()
    {
        ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
        ["patientId"] = at.P,
        ["encounterId"] = at.E,
    };

    protected static Task<HttpResponseMessage> HandOverAsync(Browser browser, string slipId, Visit at, Guid? requestId = null) =>
        browser.PostAsync($"{Slips}/{slipId}/handover", SlipActionBody(at, requestId));

    protected static Task<HttpResponseMessage> SettleAsync(Browser browser, string slipId, Visit at, string outcome = "pharmacy_notified", string? note = null, Guid? requestId = null)
    {
        var body = SlipActionBody(at, requestId);
        body["outcome"] = outcome;
        if (note is not null) body["note"] = note;
        return browser.PostAsync($"{Slips}/{slipId}/settlement", body);
    }

    protected static Task<HttpResponseMessage> WaiveAsync(Browser browser, RxOf r, string reason = "pharmacy_inquiry", string? note = null, Guid? requestId = null)
    {
        var body = new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = r.At.P,
            ["encounterId"] = r.At.E,
            ["versionId"] = r.V,
            ["reason"] = reason,
        };
        if (note is not null) body["note"] = note;
        return browser.PostAsync($"{Rx}/{r.Rx}/slip-waivers", body);
    }

    protected static Task<HttpResponseMessage> SlipsOfAsync(Browser browser, string encounterId, string? accessReason = null) =>
        browser.GetAsync($"{Enc}/{encounterId}/prescription-slips" + (accessReason is null ? "" : $"?accessReason={accessReason}"));

    protected static async Task<JsonNode> SlipsOfOkAsync(Browser browser, string encounterId, string? accessReason = null) =>
        await OkAsync(await SlipsOfAsync(browser, encounterId, accessReason), HttpStatusCode.OK);

    /// <summary>8.1 の応答の中の、その処方の件。</summary>
    protected static JsonNode RxEntry(JsonNode list, string rx) =>
        list["prescriptions"]!.AsArray().Single(x => (string?)x!["prescriptionId"] == rx)!;

    protected static async Task<JsonNode> RxEntryAsync(World w, RxOf r) => RxEntry(await SlipsOfOkAsync(w.Clerk, r.At.E), r.Rx);

    protected static JsonNode SlipEntry(JsonNode rxEntry, string slipId) =>
        rxEntry["slips"]!.AsArray().Single(x => (string?)x!["slipId"] == slipId)!;

    protected static async Task<string> StatusOfSlipAsync(World w, RxOf r, string slipId) => (string)SlipEntry(await RxEntryAsync(w, r), slipId)["status"]!;

    protected static async Task<(bool Settlement, bool NewVersion)> FlagsAsync(World w, RxOf r)
    {
        var entry = await RxEntryAsync(w, r);
        return (entry["settlementRequired"]!.GetValue<bool>(), entry["newVersionPending"]!.GetValue<bool>());
    }

    /// <summary>受付一覧の行の2つの印（reissueRequired・settlementRequired）。</summary>
    protected static async Task<(bool Reissue, bool Settlement)> ListMarksAsync(World w, string encounterId)
    {
        var row = RowOf(await ListAsync(w.Clerk), encounterId) ?? throw new Xunit.Sdk.XunitException("受付一覧に行がない");
        return (row["prescriptionSlipReissueRequired"]!.GetValue<bool>(), row["prescriptionSlipSettlementRequired"]!.GetValue<bool>());
    }

    /// <summary>8.3 の一覧の件（S3）。</summary>
    protected static async Task<JsonArray> AttentionAsync(Browser browser)
    {
        var json = await OkAsync(await browser.GetAsync(AttentionPath), HttpStatusCode.OK);
        return json as JsonArray ?? json["items"]!.AsArray();
    }

    /// <summary>8.3 の一覧の、その処方の件。なければ null。</summary>
    protected static async Task<JsonNode?> AttentionOfAsync(World w, string rx) =>
        (await AttentionAsync(w.Clerk)).SingleOrDefault(x => (string?)x!["prescriptionId"] == rx);

    // ---------- 応答の読み ----------

    /// <summary>状態の符号を確かめて本文を返す（違えば本文つきで落とす）。</summary>
    protected static async Task<JsonNode> OkAsync(HttpResponseMessage response, params HttpStatusCode[] expected)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(expected.Contains(response.StatusCode), $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri?.AbsolutePath}：{(int)response.StatusCode} {text}");
        return string.IsNullOrWhiteSpace(text) ? new JsonObject() : JsonNode.Parse(text)!;
    }

    protected static async Task<JsonNode> ProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == status, $"{(int)status} {code} のはずが {(int)response.StatusCode}: {text}");
        var json = JsonNode.Parse(text)!;
        Assert.Equal(ProblemOf(code), (string?)json["type"]);
        return json;
    }

    /// <summary>blockers の (符号, 行の番号) の集まり。行の番号がない要素は null（S2）。</summary>
    protected static HashSet<(string Code, int? Line)> BlockersOf(JsonNode body)
    {
        var result = new HashSet<(string, int?)>();
        foreach (var item in body["blockers"]?.AsArray() ?? throw new Xunit.Sdk.XunitException("blockers がない"))
        {
            if (item is JsonValue only) { result.Add((only.GetValue<string>(), null)); continue; }
            var o = item!.AsObject();
            var code = o.Select(p => p.Value).OfType<JsonValue>().Where(v => v.GetValueKind() == JsonValueKind.String).Select(v => v.GetValue<string>()).First();
            var lines = o.Where(p => p.Key.Contains("line", StringComparison.OrdinalIgnoreCase)).SelectMany(p => p.Value switch
            {
                JsonArray a => a.Select(x => (int?)x!.GetValue<int>()),
                JsonValue v when v.GetValueKind() == JsonValueKind.Number => [v.GetValue<int>()],
                _ => Array.Empty<int?>(),
            }).ToList();
            if (lines.Count == 0) result.Add((code, null));
            foreach (var n in lines) result.Add((code, n));
        }

        return result;
    }

    /// <summary>409 slip-not-printable を確かめ、blockers を返す。</summary>
    protected static async Task<HashSet<(string Code, int? Line)>> NotPrintableAsync(HttpResponseMessage response) =>
        BlockersOf(await ProblemAsync(response, HttpStatusCode.Conflict, "slip-not-printable"));

    /// <summary>刷れない理由が、その1つだけであることを確かめる。</summary>
    protected static void AssertOnly(HashSet<(string Code, int? Line)> blockers, string code, int? line) =>
        Assert.Equal((code, line), Assert.Single(blockers));

    /// <summary>JSON の文字列・数の値をすべて集める（項目名は入れない）。</summary>
    protected static List<string> TextsOf(JsonNode? node)
    {
        var values = new List<string>();
        void Walk(JsonNode? n)
        {
            switch (n)
            {
                case JsonObject o: foreach (var (_, v) in o) Walk(v); break;
                case JsonArray a: foreach (var v in a) Walk(v); break;
                case JsonValue v: values.Add(v.ToString()); break;
            }
        }

        Walk(node);
        return values;
    }

    /// <summary>写しのすべてのページの行（ページの順）。</summary>
    protected static List<JsonNode> LinesOf(JsonNode document) => [.. document["pages"]!.AsArray().SelectMany(p => p!["lines"]!.AsArray()).Select(l => l!)];

    /// <summary>ページごとの行の番号（例 "1,2,3|4,5"）。割り方を比べる。</summary>
    protected static string LayoutOf(JsonNode documentOrPreview) =>
        string.Join("|", documentOrPreview["pages"]!.AsArray().Select(p => string.Join(",", p!["lines"]!.AsArray().Select(l => (int)l!["lineNo"]!))));

    /// <summary>8.1 の insurance の状態の符号（ok・no-insurance・not-selected・stale・too-many-public-expenses）。物の中の文字列の項目として読む（項目名は決まっていない）。</summary>
    protected static string InsuranceState(JsonNode list) =>
        list["insurance"] is JsonObject o
            ? o.Select(p => p.Value).OfType<JsonValue>().First(v => v.GetValueKind() == JsonValueKind.String).GetValue<string>()
            : list["insurance"]!.GetValue<string>();

    protected static void AssertNoStore(HttpResponseMessage response) =>
        Assert.True(response.Headers.CacheControl?.NoStore, $"Cache-Control: no-store がない：{response.RequestMessage?.RequestUri?.AbsolutePath}");

    // ---------- DB の読み（管理用の接続） ----------

    /// <summary>発行・交付・始末・出さないの記録の行の数（何も書かれていないことを見る）。</summary>
    protected async Task<long[]> SlipRowsAsync(TestTenant tenant) =>
    [
        await CountAsync("SELECT count(*) FROM orders.prescription_slip WHERE tenant_id = @t", ("t", tenant.Id)),
        await CountAsync("SELECT count(*) FROM orders.prescription_slip_handover WHERE tenant_id = @t", ("t", tenant.Id)),
        await CountAsync("SELECT count(*) FROM orders.prescription_slip_settlement WHERE tenant_id = @t", ("t", tenant.Id)),
        await CountAsync("SELECT count(*) FROM orders.prescription_slip_waiver WHERE tenant_id = @t", ("t", tenant.Id)),
    ];

    /// <summary>発行・交付・始末・出さないの記録の行の数を、4つとも確かめる。</summary>
    protected async Task AssertSlipRowsAsync(TestTenant tenant, long issued, long handedOver, long settled, long waived)
    {
        long[] expected = [issued, handedOver, settled, waived];
        Assert.Equal(expected, await SlipRowsAsync(tenant));
    }

    protected Task<long> SlipsOfPatientAsync(string patientId) =>
        CountAsync("SELECT count(*) FROM orders.prescription_slip WHERE patient_id = @p", ("p", Guid.Parse(patientId)));

    /// <summary>発行の行の1つの列を文字で読む。NULL は null。列の名前は試験の中の固定の文字だけを渡す。</summary>
    protected async Task<string?> SlipColumnAsync(string slipId, string column) =>
        (string?)await ScalarAdminAsync($"SELECT {column}::text FROM orders.prescription_slip WHERE id = @i", ("i", Guid.Parse(slipId)));

    /// <summary>拒否の記録の数（S7）。</summary>
    protected async Task<long> DenialsAsync(TestTenant tenant) =>
        await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND outcome = 'denied'", ("t", tenant.Id))
        + await CountAsync("SELECT count(*) FROM access.authorization_denial WHERE tenant_id = @t", ("t", tenant.Id));

    /// <summary>取り違えの未遂の数：その患者の監査の denied の行。権限のない職員の 403 の拒否の記録とは、患者の列があることで分ける。</summary>
    protected Task<long> MismatchDenialsAsync(TestTenant tenant) =>
        CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND outcome = 'denied' AND patient_id IS NOT NULL", ("t", tenant.Id));

    protected Task<long> AuditTargetAsync(TestTenant tenant, string action, string targetType, string targetId, string patientId) =>
        CountAsync("""
            SELECT count(*) FROM audit.audit_entry
            WHERE tenant_id = @t AND chain_kind = 'audit' AND action = @a AND outcome <> 'denied' AND target_type = @k AND target_id::text = @i AND patient_id = @p
            """, ("t", tenant.Id), ("a", action), ("k", targetType), ("i", targetId), ("p", Guid.Parse(patientId)));

    protected async Task<DateOnly> TodayAsync() =>
        DateOnly.ParseExact((string)(await ScalarAdminAsync("SELECT to_char(now() AT TIME ZONE 'Asia/Tokyo', 'YYYY-MM-DD')"))!, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>管理用の接続で、トリガーと外部キーの確かめを止めて文を流す（試験の準備だけ。確定版・追記だけの表の行を、時間がたった形にするため）。</summary>
    protected async Task ReplicaAsync(params (string Sql, (string Name, object? Value)[] Parameters)[] statements)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var replica = new NpgsqlCommand("SET LOCAL session_replication_role = replica", connection, tx)) await replica.ExecuteNonQueryAsync(Ct);
        foreach (var (sql, parameters) in statements)
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(Ct);
        }

        await tx.CommitAsync(Ct);
    }

    /// <summary>
    /// 医療機関の受付・処方の確定・発行・交付・始末・出さないの記録を days 日だけ過去にずらす（＝時計を days 日進めたのと同じ。S5）。
    /// 写し（content）の中の日付は書き換えない（要約値が変わるため）。発行の行の交付年月日を見る判定だけに使う。
    /// </summary>
    protected async Task AgeAsync(TestTenant tenant, int days)
    {
        (string, object?)[] p = [("t", tenant.Id), ("d", days)];
        await ReplicaAsync(
            ("UPDATE reception.encounter SET service_date = service_date - @d WHERE tenant_id = @t", p),
            ("UPDATE orders.prescription_version SET finalized_at = finalized_at - make_interval(days => @d) WHERE tenant_id = @t", p),
            ("UPDATE orders.prescription_cancellation SET cancelled_at = cancelled_at - make_interval(days => @d) WHERE tenant_id = @t", p),
            ("UPDATE orders.prescription_slip SET slip_date = slip_date - @d, prev_slip_date = prev_slip_date - @d, issued_at = issued_at - make_interval(days => @d) WHERE tenant_id = @t", p),
            ("UPDATE orders.prescription_slip_handover SET handed_at = handed_at - make_interval(days => @d) WHERE tenant_id = @t", p),
            ("UPDATE orders.prescription_slip_settlement SET settled_at = settled_at - make_interval(days => @d) WHERE tenant_id = @t", p),
            ("UPDATE orders.prescription_slip_waiver SET recorded_at = recorded_at - make_interval(days => @d) WHERE tenant_id = @t", p));
    }

    // ---------- 架空の薬を足す（段の数え方の試験。長い薬名） ----------

    /// <summary>今の版に、内服の架空の薬を1つ足す（錠・小数1桁）。薬名は段の境目を当てるために選ぶ。</summary>
    protected async Task AddOralDrugAsync(World w, string code, string name)
    {
        await using var connection = new NpgsqlConnection(Root.Database.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        foreach (var sql in new[]
                 {
                     "SELECT set_config('zero.tenant_id', @ts, true)",
                     """
                     INSERT INTO orders.drug (tenant_id, release_id, release_kind, code, name, name_kana, product_unit, strength_amount, strength_unit, route, available)
                     VALUES (@t, @r, 'drug', @c, @n, 'カクウ', 'tablet', NULL, NULL, 'oral', true)
                     """,
                     "INSERT INTO orders.drug_unit (tenant_id, release_id, drug_code, unit_code, unit_label, substance, decimals) VALUES (@t, @r, @c, 'tablet', '錠', 'product', 1)",
                 })
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            command.Parameters.AddWithValue("ts", w.Tenant.Id.ToString());
            command.Parameters.AddWithValue("t", w.Tenant.Id);
            command.Parameters.AddWithValue("r", w.M.DrugRelease);
            command.Parameters.AddWithValue("c", code);
            command.Parameters.AddWithValue("n", name);
            await command.ExecuteNonQueryAsync(Ct);
        }

        await tx.CommitAsync(Ct);
    }

    /// <summary>薬を選んで、1回1錠・1日3回毎食後・28日の行（用法及び用量の欄は1段）。</summary>
    protected static JsonObject OralLine(World w, int lineNo, string drug, string note = "") => Line(w.M, lineNo, drug, Uniform("1"), Tid, "28", note: note);

    // ---------- 保険（#90 の口。番号はすべて架空） ----------

    protected sealed record Ins(string InsuranceId, string VersionId);

    protected static JsonObject MedicalBody(string number = "1234", string? from = "2026-04-01", string? to = null) => new()
    {
        ["kind"] = "medical", ["insurerNumber"] = "06000003", ["insuredSymbol"] = "カクウ１", ["insuredNumber"] = number, ["insuredBranch"] = "00",
        ["insuredRelationship"] = "insured", ["validFrom"] = from, ["validTo"] = to,
    };

    protected static JsonObject PublicBody(int i) => new()
    {
        ["kind"] = "public_expense", ["payerNumber"] = $"540000{i:D2}", ["recipientNumber"] = $"{i:D7}", ["validFrom"] = null, ["validTo"] = null,
    };

    protected static async Task<Ins> RecordInsAsync(World w, Visit at, JsonObject content)
    {
        content["patientId"] = at.P;
        content["requestId"] = Guid.NewGuid().ToString();
        var j = await OkAsync(await w.Clerk.PostAsync($"/api/patients/{at.P}/insurances", content), HttpStatusCode.Created);
        return new Ins((string)j["insuranceId"]!, (string)j["version"]!["versionId"]!);
    }

    protected static async Task<string> UpdateInsAsync(World w, Visit at, Ins ins, JsonObject content)
    {
        content.Remove("kind");
        content["patientId"] = at.P;
        content["expectedVersionId"] = ins.VersionId;
        return (string)(await OkAsync(await w.Clerk.PostAsync($"/api/patients/{at.P}/insurances/{ins.InsuranceId}/versions", content), HttpStatusCode.Created))["version"]!["versionId"]!;
    }

    protected static async Task RetractInsAsync(World w, Visit at, Ins ins) =>
        await OkAsync(await w.Clerk.PostAsync($"/api/patients/{at.P}/insurances/{ins.InsuranceId}/retraction",
            new JsonObject { ["patientId"] = at.P, ["expectedVersionId"] = ins.VersionId, ["reason"] = "別の患者に記録した" }), HttpStatusCode.Created);
}
