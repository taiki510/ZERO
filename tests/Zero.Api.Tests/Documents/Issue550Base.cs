using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.Orders;
using Zero.Api.Tests.Records;
using Zero.Api.Tests.TenantExport;
using Zero.Kernel.Identifiers;
using Zero.Modules.Orders;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 文書の作成と確定（#550、M3-20b の A 土台と様式・B 文書の作成と確定、リスクA）の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた。
/// 設計は docs/specs/documents.md（5節の表、6節の手順、7節の API、8節の権限、9節の監査、13.1 の DOC-xx）と ADR-0063。印刷・交付・件数・needsAttention・paper（C）と記録の版の印刷（D）は含めない。
/// Documents の型はまだないので参照せず、HTTP の形と DB の表（設計メモ 5節の名前）だけを使う（実装前でも全体がコンパイルできるように）。
///
/// 設計メモが決めていなくて推測した点（食い違えば、試験か設計メモのどちらかを直す。名前の合わせ込みはこのファイルだけで済むようにした）：
/// W1 問題の type は「urn:zero:problem:&lt;符号&gt;」（ほかの口と同じ）。
/// W2 様式の本文：requestId・kind・name・title・fields[]。欄は fieldKey・kind・label・role・required・unitText・valueOrigin・measurementItemId・labItems[{sourceId,itemCode}]・choices[{choiceKey,label}]
///    （5.2 の列の名前の camelCase。欄の番号 field_no は並びの順に1から）。版の追加は requestId・expectedVersion・title・fields[]。PATCH は expectedRevision と、変える項目（name・active・displayOrder）。
///    201 の本文は templateId・versionId・versionNumber。
/// W3 作成の 201 は documentId・revision。保存・写しは 200 で revision。確定は 200 で versionId。訂正の開始は 201 で versionNumber・attemptNumber・revision。破棄・取消・確かめは 200 か 201。
/// W4 保存の本文の欄は fields[]：fieldKey と、種類ごとに text／selected（choiceKey の配列）／checked／value・value2（血圧だけ）・valueDate・source／sources（一覧の欄）。
///    source は sourceKind・sourceId・source2Id（血圧だけ）。サーバーが入れる欄（氏名・記入日・医師など）は fields に入れない。planRound は kind・number。
/// W5 破棄の本文は versionNumber・attemptNumber・reason、取消は versionId・reason（6節の表の「中身が同じか」の比べの項目）。
/// W6 読みの応答：下書きは draft、版は versionId を持つ入れ物の中に、欄は fieldKey を持つ入れ物として並び、差し込みは sourceId と sourceState を持つ入れ物として並ぶ。
///    並びの名前と入れ子の深さは問わない（<see cref="Objects"/> で応答の全体から探す）。
/// W7 409 document-notices-unacknowledged・document-notices-changed の一覧は notices[]（fieldKey・kind・observedId）。acknowledged[] も同じ3つ。
/// W8 患者の一覧（7.1）は documents[]、その中に versions[]・draft・encounter。
/// W9 確定・保存の、値の欄の対応表の「上」「下」は source が収縮期、source2 が拡張期の測定値の ID。
/// </summary>
public abstract class Issue550Base : Issue535QuotationTestBase
{
    protected const string Docs = "/api/documents";
    protected const string Templates = "/api/document-templates";
    protected const string Height = "body_height";
    protected const string PreSource = "preinterview";
    protected const string LabSourceKind = "lab_result";
    protected const string DiseaseSource = "disease";
    protected const string RxSource = "prescription";

    /// <summary>A・B で作る、医療機関で分ける表（5.1。印刷・交付・渡し方・設定は C）。</summary>
    protected static readonly string[] DocumentTables =
    [
        "documents.document", "documents.document_draft", "documents.draft_field", "documents.draft_choice", "documents.draft_source",
        "documents.document_version", "documents.version_field", "documents.version_choice", "documents.version_source",
        "documents.draft_discard", "documents.document_cancellation", "documents.document_notice_ack",
    ];

    protected static readonly string[] TemplateTables =
    [
        "documents.template", "documents.template_version", "documents.template_field", "documents.template_choice", "documents.template_field_lab_item",
    ];

    // ---------- 場面 ----------

    /// <summary>
    /// 場面。P1・P1'（<c>P2</c>）は同じ読み・違う生年月日。Care は療養計画書、Referral は紹介状の様式の ID。Doctor は医師A（検査結果を確認する医師）、DoctorB は別の医師。
    /// Drugs は読み込んだ薬・用法のマスタの版、Tablet はその版にある錠剤（250mg/錠、小数1桁）の符号。
    /// </summary>
    protected sealed record World(QCtx Q, MasterIds Drugs, string Care, string Referral, string Tablet = DrugA)
    {
        public Browser Doctor => Q.Doctor;
        public Browser DoctorB => Q.V.DoctorB;
        public Browser Nurse => Q.Nurse;
        public Browser Dietitian => Q.V.Dietitian;
        public Browser Clerk => Q.S.Clerk;
        public Browser Admin => Q.V.Admin;
        public string P1 => Q.P1;
        public string E1 => Q.E1;
        public string P2 => Q.P2;
        public string E2 => Q.E2;
        public Guid Tenant => Q.Tenant;
        public string Today => Q.C.Today;
        public string DoctorId => Q.S.PhysicianStaff.StaffId.ToString();
        public string DoctorBId => Q.V.DoctorBStaff.StaffId.ToString();
    }

    /// <param name="catalogDrugs">
    /// 書き出し・取り込みの試験では true。薬のマスタを、取り込み先の ZERO も持つ「マスタの目録」の版にする（試験だけの出典の版を指す処方は、取り込みが正しく拒む。tenant-export.md 15.9）。
    /// </param>
    protected async Task<World> WorldAsync(string code = "kakuu-01", string name = "架空第一クリニック", int slot = 0, bool catalogDrugs = false)
    {
        var q = await QSetupAsync(code, name, slot);
        var drugs = catalogDrugs ? await CatalogMastersAsync(q.Tenant) : await SeedMastersAsync(q.S.Tenant);
        var care = await CreateTemplateOkAsync(q.V.Admin, "care_plan", "架空の療養計画書", CareFields(q));
        var referral = await CreateTemplateOkAsync(q.V.Admin, "referral", "架空の紹介状", ReferralFields());
        return new World(q, drugs, care, referral, catalogDrugs ? TenantExportTestBase.CatalogDrugA : DrugA);
    }

    private async Task<MasterIds> CatalogMastersAsync(Guid tenant)
    {
        const string version = TenantExportTestBase.CatalogDrugVersion2;
        await OrdersModule.LoadMasterAsync(Root.Database.OwnerConnectionString, new TenantId(tenant), TenantExportTestBase.CatalogMasterJson(version), Ct);
        var release = await TenantExportTestBase.CatalogReleaseOfAsync(Root.Database, tenant, version);
        return new MasterIds(release.DrugRelease, release.UsageRelease);
    }

    // ---------- 様式 ----------

    protected static JsonObject F(string key, string kind, string label, string? role = null, bool required = false) => new()
    {
        ["fieldKey"] = key, ["kind"] = kind, ["label"] = label, ["role"] = role, ["required"] = required,
    };

    protected static JsonObject With(JsonObject field, params (string Name, JsonNode? Value)[] more)
    {
        foreach (var (name, value) in more) field[name] = value;
        return field;
    }

    protected static JsonArray Choices(params (string Key, string Label)[] choices) =>
        new(choices.Select(c => (JsonNode?)new JsonObject { ["choiceKey"] = c.Key, ["label"] = c.Label }).ToArray());

    protected static JsonArray LabItems(params (string SourceId, string Code)[] items) =>
        new(items.Select(i => (JsonNode?)new JsonObject { ["sourceId"] = i.SourceId, ["itemCode"] = i.Code }).ToArray());

    /// <summary>予診の測定の項目を受ける値の欄。</summary>
    protected static JsonObject Measured(QCtx q, string key, string label, string item, string unit) =>
        With(F(key, "value", label), ("unitText", unit), ("valueOrigin", "preinterview"), ("measurementItemId", q.Items[item]));

    /// <summary>検査結果を受ける値の欄（この医療機関の検査会社 LABX の符号）。</summary>
    protected static JsonObject FromLab(QCtx q, string key, string label, string itemCode, string unit) =>
        With(F(key, "value", label), ("unitText", unit), ("valueOrigin", "lab"), ("labItems", LabItems((q.C.SourceId.ToString(), itemCode))));

    /// <summary>療養計画書の様式の欄。身長・体重・血圧は予診、HbA1c・血糖は検査結果、BMI は手で入れる。</summary>
    protected static JsonObject[] CareFields(QCtx q) =>
    [
        F("identity", "patient_identity", "患者"),
        F("entry", "entry_date", "記入日", required: true),
        F("round", "plan_round", "回"),
        With(F("main_disease", "single_choice", "主病", "primary_disease"), ("choices", Choices(("t2dm", "糖尿病"), ("htn", "高血圧症")))),
        With(F("focus", "multi_choice", "重点", "focus_area"), ("choices", Choices(("diet", "食事"), ("exercise", "運動"), ("drug", "服薬")))),
        Measured(q, "height", "身長", Height, "cm"),
        Measured(q, "weight", "体重", Weight, "kg"),
        With(F("bp", "blood_pressure", "血圧"), ("unitText", "mm[Hg]"), ("valueOrigin", "preinterview")),
        FromLab(q, "hba1c", "HbA1c", "HBA1C", "%"),
        FromLab(q, "fpg", "血糖", "FPG", "mg/dL"),
        With(F("bmi", "value", "BMI"), ("unitText", "kg/m2"), ("valueOrigin", "manual")),
        F("goal", "text", "目標", "goal", required: true),
        F("behavior", "text", "行動目標", "behavior_goal"),
        F("guidance", "text", "指導", "guidance"),
        F("achievement", "text", "達成の状況", "achievement"),
        F("understood", "understood_check", "説明して理解を確かめた"),
        F("signature", "patient_signature", "署名"),
        F("physician", "physician", "医師"),
    ];

    /// <summary>紹介状の様式の欄（記入日・回・医療機関の欄はない）。</summary>
    protected static JsonObject[] ReferralFields() =>
    [
        F("identity", "patient_identity", "患者"),
        F("purpose", "text", "紹介の目的", "general", required: true),
        F("diseases", "disease_list", "病名"),
        F("drugs", "prescription_list", "処方"),
        F("labs", "lab_list", "検査結果"),
        F("measurements", "measurement_list", "測定値"),
        F("physician", "physician", "医師"),
    ];

    protected static JsonObject TemplateBody(string kind, string name, IEnumerable<JsonObject> fields, Guid? requestId = null) => new()
    {
        ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(), ["kind"] = kind, ["name"] = name, ["title"] = name,
        ["fields"] = new JsonArray(fields.Select(f => (JsonNode?)f.DeepClone()).ToArray()),
    };

    protected static JsonObject TemplateVersionBody(int expectedVersion, string title, IEnumerable<JsonObject> fields, Guid? requestId = null) => new()
    {
        ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(), ["expectedVersion"] = expectedVersion, ["title"] = title,
        ["fields"] = new JsonArray(fields.Select(f => (JsonNode?)f.DeepClone()).ToArray()),
    };

    protected static async Task<string> CreateTemplateOkAsync(Browser admin, string kind, string name, params JsonObject[] fields)
    {
        var json = await ReadAsync(await admin.PostAsync(Templates, TemplateBody(kind, name, fields)));
        return (string)json["templateId"]!;
    }

    // ---------- 文書の状態（保存の本文のもと） ----------

    /// <summary>試験が持つ、開いている文書。欄は DB の下書きから読み直したもの（画面が読み直した下書きに当たる）。</summary>
    protected sealed class Doc(string id, string patientId, string encounterId)
    {
        public string Id { get; } = id;
        public string PatientId { get; } = patientId;
        public string EncounterId { get; } = encounterId;
        public int Revision { get; set; }
        public int Version { get; set; } = 1;
        public int Attempt { get; set; } = 1;
        public string? EntryDate { get; set; }
        public JsonObject? Round { get; set; }
        public string? CorrectionReason { get; set; }
        public List<JsonObject> Fields { get; set; } = [];

        /// <summary>同じ中身で、画面が開いている患者・受付だけを替えたもの（患者の照合の試験に使う）。</summary>
        public Doc As(string patientId, string encounterId) => new(Id, patientId, encounterId)
        {
            Revision = Revision, Version = Version, Attempt = Attempt, EntryDate = EntryDate, Round = Round?.DeepClone().AsObject(), CorrectionReason = CorrectionReason,
            Fields = [.. Fields.Select(f => f.DeepClone().AsObject())],
        };

        public JsonObject this[string key] => Fields.Single(f => (string)f["fieldKey"]! == key);

        public Doc Text(string key, string text) { this[key]["text"] = text; return this; }

        public Doc Check(string key, bool on = true) { this[key]["checked"] = on; return this; }

        public Doc Select(string key, params string[] choices) { this[key]["selected"] = new JsonArray(choices.Select(c => (JsonNode?)c).ToArray()); return this; }

        /// <summary>手で入れる・手で直す（差し込みはそのまま）。</summary>
        public Doc Value(string key, string? value, string? date = null, string? value2 = null)
        {
            var f = this[key];
            (f["value"], f["valueDate"]) = (value, date);
            if (f.ContainsKey("value2")) f["value2"] = value2;
            return this;
        }

        /// <summary>差し込みを入れる・入れ替える・外す（null）。値・日付は送らない（6.4 の3）。</summary>
        public Doc Source(string key, Src? source, string? source2 = null)
        {
            var f = this[key];
            foreach (var name in new[] { "value", "value2", "valueDate" }) f.Remove(name);
            f["source"] = source is null ? null : SourceJson(source, source2);
            return this;
        }

        public Doc List(string key, params Src[] sources)
        {
            this[key]["sources"] = new JsonArray(sources.Select(s => (JsonNode?)SourceJson(s, null)).ToArray());
            return this;
        }

        public static JsonObject SourceJson(Src source, string? source2)
        {
            var json = new JsonObject { ["sourceKind"] = source.Kind, ["sourceId"] = source.Id };
            if (source2 is not null) json["source2Id"] = source2;
            return json;
        }
    }

    protected const string DraftKey = "d.tenant_id = f.tenant_id AND d.document_id = f.document_id AND d.version_number = f.version_number AND d.attempt_number = f.attempt_number";

    /// <summary>生きている下書き（最後の版・試み）を DB から読み、保存の本文のもとを作る。</summary>
    protected async Task<Doc> LoadAsync(string documentId)
    {
        var text = (string?)await ScalarAdminAsync($"""
            SELECT jsonb_build_object('patientId', d.patient_id, 'encounterId', c.encounter_id, 'revision', d.revision, 'version', d.version_number, 'attempt', d.attempt_number,
              'entryDate', d.entry_date, 'roundKind', d.plan_round_kind, 'roundNumber', d.plan_round_number, 'reason', d.correction_reason,
              'fields', (SELECT jsonb_agg(jsonb_build_object('key', t.field_key, 'kind', f.kind, 'text', f.text, 'value', f.value_text, 'value2', f.value2_text, 'valueDate', f.value_date, 'checked', f.checked,
                  'selected', (SELECT coalesce(jsonb_agg(tc.choice_key ORDER BY tc.choice_no), '[]') FROM documents.draft_choice ch
                               JOIN documents.template_choice tc ON tc.tenant_id = d.tenant_id AND tc.version_id = d.template_version_id AND tc.field_no = ch.field_no AND tc.choice_no = ch.choice_no
                               WHERE ch.tenant_id = d.tenant_id AND ch.document_id = d.document_id AND ch.version_number = d.version_number AND ch.attempt_number = d.attempt_number
                                 AND ch.field_no = f.field_no AND ch.selected),
                  'sources', (SELECT coalesce(jsonb_agg(jsonb_build_object('kind', s.source_kind, 'id', s.source_id, 'id2', s.source2_id) ORDER BY s.position), '[]') FROM documents.draft_source s
                              WHERE s.tenant_id = d.tenant_id AND s.document_id = d.document_id AND s.version_number = d.version_number AND s.attempt_number = d.attempt_number
                                AND s.field_no = f.field_no AND s.removed_revision IS NULL)) ORDER BY f.field_no)
                FROM documents.draft_field f JOIN documents.template_field t ON t.tenant_id = f.tenant_id AND t.version_id = d.template_version_id AND t.field_no = f.field_no WHERE {DraftKey}))::text
            FROM documents.document_draft d JOIN documents.document c ON c.tenant_id = d.tenant_id AND c.id = d.document_id
            WHERE d.document_id = @d ORDER BY d.version_number DESC, d.attempt_number DESC LIMIT 1
            """, ("d", Guid.Parse(documentId))) ?? throw new InvalidOperationException("文書の下書きがない");
        var row = JsonNode.Parse(text)!;
        var doc = new Doc(documentId, (string)row["patientId"]!, (string)row["encounterId"]!)
        {
            Revision = (int)row["revision"]!,
            Version = (int)row["version"]!,
            Attempt = (int)row["attempt"]!,
            EntryDate = (string?)row["entryDate"],
            Round = row["roundKind"] is null ? null : new JsonObject { ["kind"] = (string)row["roundKind"]!, ["number"] = (int?)row["roundNumber"] },
            CorrectionReason = (string?)row["reason"],
        };
        foreach (var f in row["fields"]!.AsArray())
        {
            var json = new JsonObject { ["fieldKey"] = (string)f!["key"]! };
            var sources = f["sources"]!.AsArray();
            switch ((string)f["kind"]!)
            {
                case "text": json["text"] = (string?)f["text"] ?? ""; break;
                case "single_choice" or "multi_choice": json["selected"] = f["selected"]!.DeepClone(); break;
                case "understood_check": json["checked"] = (bool?)f["checked"] ?? false; break;
                case "value" or "blood_pressure":
                    json["value"] = (string?)f["value"];
                    if ((string)f["kind"]! == "blood_pressure") json["value2"] = (string?)f["value2"];
                    json["valueDate"] = (string?)f["valueDate"];
                    json["source"] = sources.Count == 0 ? null : Doc.SourceJson(new Src((string)sources[0]!["kind"]!, (string)sources[0]!["id"]!), (string?)sources[0]!["id2"]);
                    break;
                case "disease_list" or "prescription_list" or "lab_list" or "measurement_list":
                    json["sources"] = new JsonArray(sources.Select(s => (JsonNode?)Doc.SourceJson(new Src((string)s!["kind"]!, (string)s["id"]!), null)).ToArray());
                    break;
                default: continue; // サーバーが入れる欄
            }

            doc.Fields.Add(json);
        }

        return doc;
    }

    // ---------- 口 ----------

    protected static Task<HttpResponseMessage> CreateDocRawAsync(Browser browser, string encounterId, string patientId, string templateId, Guid? requestId = null) =>
        browser.PostAsync($"{Enc}/{encounterId}/documents", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(), ["patientId"] = patientId, ["templateId"] = templateId,
        });

    protected async Task<Doc> NewDocAsync(Browser doctor, string encounterId, string patientId, string templateId)
    {
        var json = await ReadAsync(await CreateDocRawAsync(doctor, encounterId, patientId, templateId));
        return await LoadAsync((string)json["documentId"]!);
    }

    protected static JsonObject SaveBodyOf(Doc doc)
    {
        var body = new JsonObject
        {
            ["patientId"] = doc.PatientId, ["encounterId"] = doc.EncounterId, ["expectedRevision"] = doc.Revision,
            ["entryDate"] = doc.EntryDate, ["planRound"] = doc.Round?.DeepClone(),
            ["fields"] = new JsonArray(doc.Fields.Select(f => (JsonNode?)f.DeepClone()).ToArray()),
        };
        if (doc.CorrectionReason is not null) body["correctionReason"] = doc.CorrectionReason;
        return Named(body, doc);
    }

    /// <summary>画面で見ている下書きの版・試みの番号を本文に入れる（#1306。6.4・6.5）。</summary>
    protected static JsonObject WithDraftNumbers(JsonObject body, Doc doc)
    {
        (body["versionNumber"], body["attemptNumber"]) = (doc.Version, doc.Attempt);
        return body;
    }

    /// <summary>保存・写し・確定の本文。番号を必ず求める実装（#1306）になったら番号を入れる（<see cref="DocumentDraftNumbers"/>）。</summary>
    private static JsonObject Named(JsonObject body, Doc doc) => DocumentDraftNumbers.InBodies ? WithDraftNumbers(body, doc) : body;

    protected static Task<HttpResponseMessage> SaveRawAsync(Browser browser, Doc doc, JsonObject? body = null) =>
        browser.SendAsync(HttpMethod.Put, $"{Docs}/{doc.Id}/draft", body ?? SaveBodyOf(doc));

    /// <summary>保存して、読み直した文書を返す。</summary>
    protected async Task<Doc> SaveDocAsync(Browser browser, Doc doc)
    {
        var json = await ReadAsync(await SaveRawAsync(browser, doc));
        Assert.Equal(doc.Revision + 1, (int)json["revision"]!);
        return await LoadAsync(doc.Id);
    }

    protected static JsonObject FinalizeBody(Doc doc, JsonArray? acknowledged = null, Guid? requestId = null) => Named(new()
    {
        ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(), ["patientId"] = doc.PatientId, ["encounterId"] = doc.EncounterId,
        ["expectedRevision"] = doc.Revision, ["acknowledged"] = acknowledged?.DeepClone() ?? new JsonArray(),
    }, doc);

    protected static Task<HttpResponseMessage> FinalizeRawAsync(Browser browser, Doc doc, JsonArray? acknowledged = null, Guid? requestId = null) =>
        browser.PostAsync($"{Docs}/{doc.Id}/finalize", FinalizeBody(doc, acknowledged, requestId));

    protected static async Task<string> FinalizeDocAsync(Browser browser, Doc doc, JsonArray? acknowledged = null) =>
        (string)(await ReadAsync(await FinalizeRawAsync(browser, doc, acknowledged)))["versionId"]!;

    /// <summary>409 の知らせの一覧を、そのまま確かめた一覧（acknowledged）にする。</summary>
    protected static JsonArray NoticesOf(JsonNode problem)
    {
        Assert.True(problem["notices"] is JsonArray { Count: > 0 }, "409 に知らせの一覧がない");
        return new JsonArray(problem["notices"]!.AsArray().Select(n => (JsonNode?)new JsonObject
        {
            ["fieldKey"] = (string)n!["fieldKey"]!, ["kind"] = (string)n["kind"]!, ["observedId"] = (string)n["observedId"]!,
        }).ToArray());
    }

    protected static Task<HttpResponseMessage> StartCorrectionRawAsync(Browser browser, Doc doc, string baseVersionId, Guid? requestId = null) =>
        browser.PostAsync($"{Docs}/{doc.Id}/corrections", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(), ["patientId"] = doc.PatientId, ["encounterId"] = doc.EncounterId, ["baseVersionId"] = baseVersionId,
        });

    protected async Task<Doc> CorrectAsync(Browser browser, Doc doc, string baseVersionId)
    {
        await ReadAsync(await StartCorrectionRawAsync(browser, doc, baseVersionId));
        return await LoadAsync(doc.Id);
    }

    protected static Task<HttpResponseMessage> DiscardRawAsync(Browser browser, Doc doc, string? reason = "架空の理由：書き始めを誤った", Guid? requestId = null) =>
        browser.PostAsync($"{Docs}/{doc.Id}/draft/discard", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(), ["patientId"] = doc.PatientId, ["encounterId"] = doc.EncounterId,
            ["versionNumber"] = doc.Version, ["attemptNumber"] = doc.Attempt, ["reason"] = reason,
        });

    protected static async Task DiscardDocAsync(Browser browser, Doc doc) => await ReadAsync(await DiscardRawAsync(browser, doc));

    protected static Task<HttpResponseMessage> CancelDocRawAsync(Browser browser, Doc doc, string versionId, string? reason = "架空の理由：別の患者の計画を書いた", Guid? requestId = null) =>
        browser.PostAsync($"{Docs}/{doc.Id}/cancellation", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(), ["patientId"] = doc.PatientId, ["encounterId"] = doc.EncounterId, ["versionId"] = versionId, ["reason"] = reason,
        });

    protected static async Task CancelDocAsync(Browser browser, Doc doc, string versionId) => await ReadAsync(await CancelDocRawAsync(browser, doc, versionId));

    protected static Task<HttpResponseMessage> CopyRawAsync(Browser browser, Doc doc, string sourceVersionId, string[] fieldKeys, params string[] overwrite) =>
        browser.PostAsync($"{Docs}/{doc.Id}/draft/copies", CopyBody(doc, sourceVersionId, fieldKeys, overwrite));

    protected static JsonObject CopyBody(Doc doc, string sourceVersionId, string[] fieldKeys, params string[] overwrite) => Named(new()
    {
        ["patientId"] = doc.PatientId, ["encounterId"] = doc.EncounterId, ["expectedRevision"] = doc.Revision, ["sourceVersionId"] = sourceVersionId,
        ["fieldKeys"] = new JsonArray(fieldKeys.Select(k => (JsonNode?)k).ToArray()), ["overwrite"] = new JsonArray(overwrite.Select(k => (JsonNode?)k).ToArray()),
    }, doc);

    protected async Task<Doc> CopyAsync(Browser browser, Doc doc, string sourceVersionId, string[] fieldKeys, params string[] overwrite)
    {
        await ReadAsync(await CopyRawAsync(browser, doc, sourceVersionId, fieldKeys, overwrite));
        return await LoadAsync(doc.Id);
    }

    protected static Task<HttpResponseMessage> AcknowledgeRawAsync(Browser browser, Doc doc, string versionId, JsonArray acknowledged, Guid? requestId = null) =>
        browser.PostAsync($"{Docs}/{doc.Id}/acknowledgements", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(), ["patientId"] = doc.PatientId, ["encounterId"] = doc.EncounterId, ["versionId"] = versionId,
            ["acknowledged"] = acknowledged.DeepClone(),
        });

    // ---------- 書き込みの口の表（7.1。作成を除く） ----------

    /// <summary>文書を指すすべての書き込みの口（A・B の分。印刷・交付は C）。患者の照合・二重送信・権限の試験が共有する。</summary>
    protected static readonly string[] WriteOps = ["save", "copies", "discard", "finalize", "corrections", "cancellation", "acknowledgements"];

    public static TheoryData<string> AllWriteOps() => [.. WriteOps];

    /// <summary>口がそのまま通る場面。Version は確定した版、Source は写す元の版、Notices は今の知らせの全部。</summary>
    protected sealed record Stage(string Op, Doc Doc, string Version = "", string Source = "", JsonArray? Notices = null);

    /// <summary>その口を医師A が正しく呼べば通る状態を作る。</summary>
    protected async Task<Stage> StageAsync(World w, string op)
    {
        switch (op)
        {
            case "save" or "discard" or "finalize": return new Stage(op, await PlanAsync(w));
            case "corrections" or "cancellation":
                {
                    var (doc, version) = await FinalPlanAsync(w);
                    return new Stage(op, doc, version);
                }
            case "copies":
                {
                    var (_, source) = await FinalPlanAsync(w, goal: "架空の前回の目標");
                    return new Stage(op, await NewDocAsync(w.Doctor, w.E1, w.P1, w.Care), Source: source);
                }
            case "acknowledgements":
                {
                    var (sourceDoc, source) = await FinalPlanAsync(w, goal: "架空の前回の目標");
                    var (doc, version) = await CopiedPlanAsync(w, source);
                    await CancelDocAsync(w.Doctor, sourceDoc, source);
                    return new Stage(op, doc, version, source, Notices(("goal", "copied_cancelled", source)));
                }
            default: throw new ArgumentException(op);
        }
    }

    /// <summary>その口の正しい本文。</summary>
    protected static (HttpMethod Method, string Url, JsonObject Body) RequestOf(Stage s, Guid? requestId = null)
    {
        var (doc, body) = (s.Doc, new JsonObject { ["patientId"] = s.Doc.PatientId, ["encounterId"] = s.Doc.EncounterId });
        if (s.Op is not ("save" or "copies")) body["requestId"] = (requestId ?? Guid.NewGuid()).ToString();
        switch (s.Op)
        {
            case "save": return (HttpMethod.Put, $"{Docs}/{doc.Id}/draft", SaveBodyOf(doc));
            case "copies":
                body["expectedRevision"] = doc.Revision;
                body["sourceVersionId"] = s.Source;
                body["fieldKeys"] = new JsonArray("goal");
                body["overwrite"] = new JsonArray();
                return (HttpMethod.Post, $"{Docs}/{doc.Id}/draft/copies", Named(body, doc));
            case "discard":
                body["versionNumber"] = doc.Version;
                body["attemptNumber"] = doc.Attempt;
                body["reason"] = "架空の理由：書き始めを誤った";
                return (HttpMethod.Post, $"{Docs}/{doc.Id}/draft/discard", body);
            case "finalize":
                body["expectedRevision"] = doc.Revision;
                body["acknowledged"] = s.Notices?.DeepClone() ?? new JsonArray();
                return (HttpMethod.Post, $"{Docs}/{doc.Id}/finalize", Named(body, doc));
            case "corrections":
                body["baseVersionId"] = s.Version;
                return (HttpMethod.Post, $"{Docs}/{doc.Id}/corrections", body);
            case "cancellation":
                body["versionId"] = s.Version;
                body["reason"] = "架空の理由：別の患者の計画を書いた";
                return (HttpMethod.Post, $"{Docs}/{doc.Id}/cancellation", body);
            case "acknowledgements":
                body["versionId"] = s.Version;
                body["acknowledged"] = s.Notices!.DeepClone();
                return (HttpMethod.Post, $"{Docs}/{doc.Id}/acknowledgements", body);
            default: throw new ArgumentException(s.Op);
        }
    }

    protected static Task<HttpResponseMessage> SendOpAsync(Browser browser, Stage s, Action<JsonObject>? edit = null, Guid? requestId = null)
    {
        var (method, url, body) = RequestOf(s, requestId);
        edit?.Invoke(body);
        return browser.SendAsync(method, url, body);
    }

    protected static JsonArray Notices(params (string FieldKey, string Kind, string ObservedId)[] notices) =>
        new(notices.Select(n => (JsonNode?)new JsonObject { ["fieldKey"] = n.FieldKey, ["kind"] = n.Kind, ["observedId"] = n.ObservedId }).ToArray());

    /// <summary>前の版から目標だけを写して確定した療養計画書。</summary>
    protected async Task<(Doc Doc, string Version)> CopiedPlanAsync(World w, string sourceVersion, string? encounterId = null, string? patientId = null, params string[] keys)
    {
        var doc = await CopiedDraftAsync(w, sourceVersion, encounterId, patientId, keys);
        return (doc, await FinalizeDocAsync(w.Doctor, doc));
    }

    /// <summary>前の版から写した（既定は目標だけ）、知らせがなければ確定できる下書き。</summary>
    protected async Task<Doc> CopiedDraftAsync(World w, string sourceVersion, string? encounterId = null, string? patientId = null, params string[] keys)
    {
        var doc = await NewDocAsync(w.Doctor, encounterId ?? w.E1, patientId ?? w.P1, w.Care);
        doc = await CopyAsync(w.Doctor, doc, sourceVersion, keys.Length == 0 ? ["goal"] : keys);
        (doc.EntryDate, doc.Round) = (w.Today, new JsonObject { ["kind"] = "continuation", ["number"] = 2 });
        return await SaveDocAsync(w.Doctor, doc);
    }

    /// <summary>文書を指すすべての読みの口（A・B の分。写す元の候補と候補は書き手の下書きが要る）。</summary>
    protected static string[] ReadTails(string versionId) => ["", "/source-candidates", "/copy-sources", "/versions", $"/versions/{versionId}"];

    protected static string At(Doc doc, string tail = "") => $"{Docs}/{doc.Id}{tail}?patientId={doc.PatientId}&encounterId={doc.EncounterId}";

    protected static async Task<JsonNode> GetDocAsync(Browser browser, Doc doc) => await ReadAsync(await browser.GetAsync(At(doc)));

    protected static async Task<JsonNode> GetVersionAsync(Browser browser, Doc doc, string versionId) => await ReadAsync(await browser.GetAsync(At(doc, $"/versions/{versionId}")));

    protected static async Task<JsonNode> CandidatesOfAsync(Browser browser, Doc doc) => await ReadAsync(await browser.GetAsync(At(doc, "/source-candidates")));

    protected static async Task<JsonNode> PatientDocsAsync(Browser browser, string patientId) => await ReadAsync(await browser.GetAsync($"{Api}/{patientId}/documents"));

    // ---------- 応答から探す（W6） ----------

    /// <summary>応答の中のすべての入れ物（深さを問わない）。</summary>
    protected static IEnumerable<JsonObject> Objects(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                yield return o;
                foreach (var child in o.Select(p => p.Value).SelectMany(Objects)) yield return child;
                break;
            case JsonArray a:
                foreach (var child in a.SelectMany(Objects)) yield return child;
                break;
        }
    }

    /// <summary>応答の中の、その ID の版の入れ物（versionNumber を持つもの）。</summary>
    protected static JsonObject VersionIn(JsonNode json, string versionId) =>
        Objects(json).FirstOrDefault(o => o.ContainsKey("versionNumber") && (string?)o["versionId"] == versionId)
        ?? throw new Xunit.Sdk.XunitException("応答に、その版の入れ物がない");

    protected static JsonObject FieldIn(JsonNode json, string fieldKey) =>
        Objects(json).FirstOrDefault(o => o["fieldKey"] is JsonValue v && v.ToString() == fieldKey) ?? throw new Xunit.Sdk.XunitException($"応答に欄 {fieldKey} がない");

    /// <summary>応答の中の、その出所の差し込みの状態（sourceState）。どこにもなければ落とす。複数の場所に出るときは、すべて同じであることも確かめる。</summary>
    protected static string StateIn(JsonNode json, string sourceId)
    {
        var states = Objects(json).Where(o => o["sourceState"] is JsonValue && (string?)o["sourceId"] == sourceId).Select(o => (string)o["sourceState"]!).Distinct(StringComparer.Ordinal).ToArray();
        return states.Length == 1 ? states[0] : throw new Xunit.Sdk.XunitException($"その差し込みの sourceState が1つに決まらない（{string.Join("・", states)}）");
    }

    protected static string? BlockOf(JsonNode version)
    {
        Assert.True(version.AsObject().ContainsKey("handoutBlock"), "確定した版の行に handoutBlock がない");
        return (string?)version["handoutBlock"];
    }

    protected static JsonObject DocRowIn(JsonNode list, string documentId) =>
        list["documents"]!.AsArray().Select(d => d!.AsObject()).SingleOrDefault(d => (string)d["documentId"]! == documentId)
        ?? throw new Xunit.Sdk.XunitException("患者の一覧に、その文書の行がない");

    // ---------- 出所 ----------

    protected async Task<Src> PreAsync(Pre pre, string kind) => new(PreSource, (await MeasuredAsync(pre, kind)).Id);

    protected async Task<Src> LabAsync(string report, string item = "HBA1C", int version = 1) => new(LabSourceKind, (await LabValueAsync(report, item, version)).Id);

    /// <summary>検査結果を取り込み、患者に結び付け、医師A が確認する。</summary>
    protected async Task<string> ReviewedLabAsync(World w, string accession, int person = 1, string hba1c = "7.40", string fpg = "130")
    {
        var report = await LabAsync(w.Q, accession, person, hba1c, fpg);
        await ReviewCurrentOkAsync(w.Doctor, report, person == 1 ? w.P1 : w.P2);
        return report;
    }

    /// <summary>1人の患者に付いた、差し込める出所の全部。</summary>
    protected sealed record Sources(Pre Pre, Src Height, Src Weight, Src Sbp, Src Dbp, string Accession, string Report, Src Hba1c, Src Fpg, string DiseaseId, Src Disease, string RxId, Src Rx)
    {
        public string[] Ids => [Pre.VersionId, Height.Id, Weight.Id, Sbp.Id, Dbp.Id, Report, Hba1c.Id, Fpg.Id, DiseaseId, Disease.Id, RxId, Rx.Id];
    }

    /// <summary>患者（person は 1 か 2）に、予診・確認済みの検査結果・病名・処方を1件ずつ付ける。</summary>
    protected async Task<Sources> SourcesAsync(World w, int person = 1)
    {
        var (patient, encounter, accession) = (person == 1 ? w.P1 : w.P2, person == 1 ? w.E1 : w.E2, $"SRC-{person}");
        var pre = await PreinterviewAsync(w.Q, patient, encounter, person == 1
            ? [(Height, "165.2"), (Weight, "72.5"), (Sbp, "152"), (Dbp, "94")]
            : [(Height, "171.8"), (Weight, "87.3"), (Sbp, "118"), (Dbp, "67")]);
        var report = await ReviewedLabAsync(w, accession, person, person == 1 ? "7.45" : "8.31", person == 1 ? "130" : "241");
        var (diseaseId, disease) = await DiseaseAsync(w, encounter, patient, person == 1 ? "架空の病名甲" : "架空の病名乙");
        var (rxId, rx) = await RxAsync(w, encounter, patient, person == 1 ? "1.5" : "2.5");
        return new Sources(pre, await PreAsync(pre, Height), await PreAsync(pre, Weight), await PreAsync(pre, Sbp), await PreAsync(pre, Dbp), accession, report,
            await LabAsync(report), await LabAsync(report, "FPG"), diseaseId, disease, rxId, rx);
    }

    /// <summary>出所を変える。戻り値は、差し込み直せる今の出所（なければ null）と、狙った欄の中の版の状態。</summary>
    protected async Task<(Src? Now, string State)> ChangeAsync(World w, Sources s, string change)
    {
        switch (change)
        {
            case "予診の訂正":
                return (await PreAsync(await CorrectPreAsync(w.Q, s.Pre, (Height, "165.2"), (Weight, "73.1"), (Sbp, "152"), (Dbp, "94")), Weight), "superseded");
            case "予診の取消": await VoidPreAsync(w.Q, s.Pre); return (null, "withdrawn");
            case "検査結果の訂正":
                await CorrectLabAsync(w.Q, s.Accession, hba1c: "7.95");
                await ReviewCurrentOkAsync(w.Doctor, s.Report, w.P1);
                return (await LabAsync(s.Report, version: 2), "superseded");
            case "結び付けの取消": await UnlinkOkAsync(w.Q, s.Report, w.P1); return (null, "unlinked");
            case "病名の訂正": return (await ChangeDiseaseAsync(w, w.E1, w.P1, s.DiseaseId, s.Disease.Id, "corrected", DiseaseOf("架空の病名丙")), "superseded");
            case "病名の取消": await CancelDiseaseAsync(w, w.E1, w.P1, s.DiseaseId, s.Disease.Id); return (null, "withdrawn");
            case "処方の訂正": return (await CorrectRxAsync(w, w.E1, w.P1, s.RxId, s.Rx.Id, "2"), "superseded");
            case "処方の取消": await CancelRxAsync(w, w.E1, w.P1, s.RxId, s.Rx.Id); return (null, "withdrawn");
            default: throw new ArgumentException(change);
        }
    }

    /// <summary>療養計画書の値の欄のすべてに、出所を差し込む（保存はしない）。</summary>
    protected static Doc WithValues(Doc doc, Sources s) =>
        doc.Source("height", s.Height).Source("weight", s.Weight).Source("bp", s.Sbp, s.Dbp.Id).Source("hba1c", s.Hba1c).Source("fpg", s.Fpg);

    /// <summary>紹介状の一覧の欄のすべてに、出所を差し込む（保存はしない）。</summary>
    protected static Doc WithLists(Doc doc, Sources s) =>
        doc.List("diseases", s.Disease).List("drugs", s.Rx).List("labs", s.Hba1c).List("measurements", s.Weight);

    /// <summary>
    /// 1つの予診（体重だけ）を、1日ずつ前の日に写して count 件に増やす（候補の上限の試験の準備。API で作ると600回の要求が要るため、管理用の接続で写す）。
    /// 測定値の ID → 測った日（日本の日付）を返す。元の予診も含む。
    /// </summary>
    protected async Task<Dictionary<string, string>> ManyPreinterviewsAsync(Pre pre, int count)
    {
        await ExecAdminAsync("""
            SET session_replication_role = replica;
            CREATE TEMP TABLE g AS SELECT n, gen_random_uuid() AS pid, gen_random_uuid() AS vid FROM generate_series(1, @n) n;
            INSERT INTO records.preinterview SELECT r.* FROM g, records.preinterview x,
              jsonb_populate_record(NULL::records.preinterview, to_jsonb(x) || jsonb_build_object('id', g.pid, 'create_request_id', gen_random_uuid())) r WHERE x.id = @p;
            INSERT INTO records.preinterview_version SELECT r.* FROM g, records.preinterview_version x,
              jsonb_populate_record(NULL::records.preinterview_version, to_jsonb(x) || jsonb_build_object('id', g.vid, 'preinterview_id', g.pid, 'request_id', gen_random_uuid(),
                'measured_at', x.measured_at - make_interval(days => g.n))) r WHERE x.id = @v;
            INSERT INTO records.preinterview_measurement SELECT r.* FROM g, records.preinterview_measurement x,
              jsonb_populate_record(NULL::records.preinterview_measurement, to_jsonb(x) || jsonb_build_object('id', gen_random_uuid(), 'version_id', g.vid)) r WHERE x.version_id = @v;
            """, ("n", count), ("p", Guid.Parse(pre.Id)), ("v", Guid.Parse(pre.VersionId)));
        var text = (string)(await ScalarAdminAsync("""
            SELECT json_object_agg(m.id, (v.measured_at AT TIME ZONE 'Asia/Tokyo')::date)::text FROM records.preinterview_measurement m
            JOIN records.preinterview_version v ON v.tenant_id = m.tenant_id AND v.id = m.version_id WHERE v.patient_id = @p
            """, ("p", Guid.Parse(pre.PatientId))))!;
        var days = JsonNode.Parse(text)!.AsObject().ToDictionary(x => x.Key, x => (string)x.Value!, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(count + 1, days.Count);
        return days;
    }

    /// <summary>管理者が医療機関の情報の版を足す（#910 の口）。</summary>
    protected static async Task RecordFacilityAsync(World w, int expectedVersion, string name) =>
        await ReadAsync(await w.Admin.PostAsync("/api/facility-profile/versions", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["expectedVersion"] = expectedVersion, ["name"] = name, ["address"] = "架空県架空市9-9-9", ["phone"] = "000-0000-0000",
            ["prefectureCode"] = "13", ["institutionCode"] = "0000000",
        }));

    protected async Task<string> RejectionIdAsync(string reportId) =>
        (string)(await ScalarAdminAsync("SELECT r.rejection_id::text FROM orders.lab_result_import_rejection_report r JOIN orders.lab_result_import_rejection j ON j.tenant_id = r.tenant_id AND j.id = r.rejection_id WHERE r.report_id = @r ORDER BY j.rejected_at DESC LIMIT 1", ("r", Guid.Parse(reportId))))!;

    /// <summary>検査会社の訂正のうち、患者の番号の欄が食い違って取り込めないもの（取り込めていない訂正。lab-results-review.md 6.10）。</summary>
    protected async Task BlockedCorrectionAsync(World w, string accession, string hba1c)
    {
        var rejected = await ImportAsync(w.Clerk, Batch(TwoItems(w.Q.C, accession, 1, hba1c, collected: Yesterday(w.Q.C), reported: Yesterday(w.Q.C), number: w.Q.C.N2, viaOrder: false)));
        Assert.Equal(HttpStatusCode.BadRequest, rejected.Status);
    }

    protected static JsonObject DiseaseOf(string name, bool suspected = false, string outcome = "none", string? on = null) => new()
    {
        ["name"] = new JsonObject { ["coded"] = false, ["text"] = name }, ["modifiers"] = new JsonArray(), ["startedOn"] = "2025-04-01", ["suspected"] = suspected, ["primary"] = false,
        ["outcome"] = on is null ? new JsonObject { ["kind"] = outcome } : new JsonObject { ["kind"] = outcome, ["on"] = on },
    };

    /// <summary>患者に未コード化の病名を付ける。(病名の ID, 版を指す出所)。</summary>
    protected static async Task<(string DiseaseId, Src Version)> DiseaseAsync(World w, string encounterId, string patientId, string name, bool suspected = false)
    {
        var json = await ReadAsync(await w.Doctor.PostAsync($"{Enc}/{encounterId}/diseases", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["disease"] = DiseaseOf(name, suspected),
        }));
        return ((string)json["diseaseId"]!, new Src(DiseaseSource, (string)json["versionId"]!));
    }

    protected static async Task<Src> ChangeDiseaseAsync(World w, string encounterId, string patientId, string diseaseId, string versionId, string change, JsonObject disease)
    {
        var body = new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedVersionId"] = versionId, ["changeKind"] = change, ["disease"] = disease,
        };
        if (change == "corrected") body["correctionReason"] = "架空の理由：病名の直し";
        return new Src(DiseaseSource, (string)(await ReadAsync(await w.Doctor.PostAsync($"/api/diseases/{diseaseId}/versions", body)))["versionId"]!);
    }

    protected static async Task CancelDiseaseAsync(World w, string encounterId, string patientId, string diseaseId, string versionId) =>
        await ReadAsync(await w.Doctor.PostAsync($"/api/diseases/{diseaseId}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["versionId"] = versionId, ["cause"] = "mixup", ["reason"] = "架空の理由：付け誤り",
        }));

    protected static async Task<(string Id, Src Version)> RxAsync(World w, string encounterId, string patientId, string amount = "1.5")
    {
        var (id, revision) = await CreateRxOkAsync(w.Doctor, encounterId, patientId);
        revision = await SaveRxOkAsync(w.Doctor, id, patientId, encounterId, revision, TabletLine(w, amount));
        return (id, new Src(RxSource, await FinalizeRxOkAsync(w.Doctor, id, patientId, encounterId, revision)));
    }

    /// <summary>1回量・製剤量で、1日3回毎食後、28日の錠剤1行（<see cref="OrdersTestBase.StandardLine"/> と同じ形）。</summary>
    private static JsonObject TabletLine(World w, string amount) => Line(w.Drugs, 1, w.Tablet, Uniform(amount), Tid, "28");

    protected static async Task<Src> CorrectRxAsync(World w, string encounterId, string patientId, string id, string versionId, string amount)
    {
        var started = await ReadAsync(await w.Doctor.PostAsync($"{Rx}/{id}/corrections", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["baseVersionId"] = versionId,
        }));
        var body = RxSaveBody(patientId, encounterId, (int)started["revision"]!, TabletLine(w, amount));
        body["correctionReason"] = "架空の理由：量の直し";
        var saved = await ReadAsync(await SaveRxAsync(w.Doctor, id, body));
        return new Src(RxSource, await FinalizeRxOkAsync(w.Doctor, id, patientId, encounterId, (int)saved["revision"]!));
    }

    protected static async Task CancelRxAsync(World w, string encounterId, string patientId, string id, string versionId) =>
        await ReadAsync(await w.Doctor.PostAsync($"{Rx}/{id}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["versionId"] = versionId, ["cause"] = "other", ["reason"] = "架空の理由：重複",
        }));

    /// <summary>検査結果の側を読めなくする・戻す（本物の読みの失敗。record-quotations.md の QT-08 と同じ形）。</summary>
    protected Task BreakLabReadsAsync() => ExecAdminAsync("REVOKE SELECT ON orders.lab_result FROM zero_app");

    protected Task RestoreLabReadsAsync() => ExecAdminAsync("GRANT SELECT ON orders.lab_result TO zero_app");

    // ---------- よく使う文書 ----------

    /// <summary>療養計画書の、差し込みのない確定できる下書き（目標・指導・重点・記入日・回が入っている）。</summary>
    protected async Task<Doc> PlanAsync(World w, Browser? doctor = null, string? encounterId = null, string? patientId = null, string goal = "架空の目標甲")
    {
        var browser = doctor ?? w.Doctor;
        var doc = await NewDocAsync(browser, encounterId ?? w.E1, patientId ?? w.P1, w.Care);
        (doc.EntryDate, doc.Round) = (w.Today, new JsonObject { ["kind"] = "initial", ["number"] = null });
        return await SaveDocAsync(browser, doc.Text("goal", goal).Text("guidance", "架空の指導甲").Text("achievement", "架空の達成甲").Select("focus", "diet").Select("main_disease", "t2dm"));
    }

    protected async Task<(Doc Doc, string Version)> FinalPlanAsync(World w, string? encounterId = null, string? patientId = null, string goal = "架空の目標甲")
    {
        var doc = await PlanAsync(w, null, encounterId, patientId, goal);
        return (doc, await FinalizeDocAsync(w.Doctor, doc));
    }

    /// <summary>紹介状の、目的だけを書いた下書き。</summary>
    protected async Task<Doc> LetterAsync(World w, string? encounterId = null, string? patientId = null) =>
        await SaveDocAsync(w.Doctor, (await NewDocAsync(w.Doctor, encounterId ?? w.E1, patientId ?? w.P1, w.Referral)).Text("purpose", "架空の紹介の目的"));

    // ---------- DB ----------

    /// <summary>その医療機関の、文書のすべての表の全列（「何も書かれない」を中身で比べる）。</summary>
    protected async Task<string> DocumentsFingerprintAsync(Guid tenant, params string[] tables)
    {
        var parts = new List<string>();
        foreach (var table in tables.Length == 0 ? DocumentTables : tables)
            parts.Add($"{table}\n" + (string)(await ScalarAdminAsync($"SELECT coalesce(string_agg(to_jsonb(x)::text, E'\\n' ORDER BY to_jsonb(x)::text), '') FROM {table} x WHERE x.tenant_id = @t", ("t", tenant)))!);
        return string.Join("\n--\n", parts);
    }

    /// <summary>確定した版の行と子の行（欄・選択・差し込み）の全列。</summary>
    protected async Task<string> VersionPrintAsync(string versionId)
    {
        var parts = new List<string> { (string?)await ScalarAdminAsync("SELECT to_jsonb(x)::text FROM documents.document_version x WHERE x.id = @v", ("v", Guid.Parse(versionId))) ?? throw new InvalidOperationException("版がない") };
        foreach (var table in new[] { "version_field", "version_choice", "version_source" })
            parts.Add((string)(await ScalarAdminAsync($"SELECT coalesce(string_agg(to_jsonb(x)::text, E'\\n' ORDER BY to_jsonb(x)::text), '') FROM documents.{table} x WHERE x.version_id = @v", ("v", Guid.Parse(versionId))))!);
        return string.Join("\n--\n", parts);
    }

    protected Task<long> DocVersionsAsync(World w) => CountAsync("SELECT count(*) FROM documents.document_version WHERE tenant_id = @t", ("t", w.Tenant));

    /// <summary>下書きの欄の行（最後の試み）。</summary>
    protected async Task<JsonObject> DraftFieldAsync(Doc doc, string key) =>
        JsonNode.Parse((string)(await ScalarAdminAsync("""
            SELECT to_jsonb(f)::text FROM documents.draft_field f JOIN documents.document_draft d
              ON d.tenant_id = f.tenant_id AND d.document_id = f.document_id AND d.version_number = f.version_number AND d.attempt_number = f.attempt_number
            JOIN documents.template_field t ON t.tenant_id = f.tenant_id AND t.version_id = d.template_version_id AND t.field_no = f.field_no
            WHERE f.document_id = @d AND t.field_key = @k ORDER BY f.version_number DESC, f.attempt_number DESC LIMIT 1
            """, ("d", Guid.Parse(doc.Id)), ("k", key)))!)!.AsObject();

    protected async Task<JsonObject> VersionFieldAsync(string versionId, string key) =>
        JsonNode.Parse((string)(await ScalarAdminAsync("""
            SELECT to_jsonb(f)::text FROM documents.version_field f JOIN documents.document_version v ON v.tenant_id = f.tenant_id AND v.id = f.version_id
            JOIN documents.template_field t ON t.tenant_id = f.tenant_id AND t.version_id = v.template_version_id AND t.field_no = f.field_no
            WHERE f.version_id = @v AND t.field_key = @k
            """, ("v", Guid.Parse(versionId)), ("k", key)))!)!.AsObject();

    /// <summary>出所の拒否の記録（9.2 の document.source_denied）の数。文書を渡せば、その文書とその患者を指すものだけ。</summary>
    protected async Task<long> SourceDeniedAsync(World w, Doc? doc = null) =>
        await CountAsync("""
            SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = 'document.source_denied' AND outcome = 'denied'
              AND (@d::uuid IS NULL OR (target_id = @d::uuid AND patient_id = @p::uuid))
            """, ("t", w.Tenant), ("d", doc is null ? DBNull.Value : Guid.Parse(doc.Id)), ("p", doc is null ? DBNull.Value : Guid.Parse(doc.PatientId)));

    /// <summary>
    /// 拒否の確かめの形：操作の前後で文書のどの行も変わらず、その文書とその患者を指す拒否の記録が <paramref name="denied"/> 件だけ増える。
    /// 操作は関数で受け取る（始まった要求を渡すと、前の数と競合するため）。
    /// </summary>
    protected async Task<(string Raw, JsonNode Json)> RefusedAsync(World w, Doc doc, int denied, HttpStatusCode status, string code, Func<Task<HttpResponseMessage>> action)
    {
        var before = await DocumentsFingerprintAsync(w.Tenant);
        var (all, own) = (await SourceDeniedAsync(w), await SourceDeniedAsync(w, doc));
        var result = await FailAsync(await action(), status, code);
        Assert.True(before == await DocumentsFingerprintAsync(w.Tenant), $"{code} で拒んだのに、文書の行が変わった");
        Assert.Equal(own + denied, await SourceDeniedAsync(w, doc));
        Assert.Equal(all + denied, await SourceDeniedAsync(w));
        return result;
    }

    /// <summary>成功した操作の監査の数（患者・対象つき）。</summary>
    protected async Task<long> DoneAsync(World w, string action, string? patientId = null, string? targetId = null) =>
        await CountAsync("""
            SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = @a AND outcome = 'succeeded'
              AND (@p::uuid IS NULL OR patient_id = @p::uuid) AND (@i::uuid IS NULL OR target_id = @i::uuid)
            """, ("t", w.Tenant), ("a", action), ("p", patientId is null ? DBNull.Value : Guid.Parse(patientId)), ("i", targetId is null ? DBNull.Value : Guid.Parse(targetId)));

    protected static string DaysFrom(string day, int days) => DateOnly.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    protected static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}
