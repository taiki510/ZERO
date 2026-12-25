using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.Orders;

namespace Zero.Api.Tests.Records;

/// <summary>
/// O欄に予診の値と検査結果を引用する（#535、M3-06、リスクA）の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた。
/// 設計は docs/specs/record-quotations.md（5節の表、6節の手順、7節の API、8節の監査、9節の書き出し、11.1 の QT-01〜QT-16）と ADR-0052。
/// Records・Orders の新しい型は参照せず、HTTP の形と DB の表（設計メモ 5節の名前）だけを使う（実装前でも全体がコンパイルできるように）。
///
/// 場面：同じ読み・違う生年月日の2人（P1・P1'。CASE-01-S1 の向き）と、それぞれの受付。検査結果は、指示なしの報告を医事職員が手で患者に結び付ける
/// （検査の指示とマスタを作らないので、書き出しの試験でも同じ準備を使える）。
///
/// 設計メモが決めていなくて推測した点（食い違えば、試験か設計メモのどちらかを直す。合わせ込みはこのファイルだけで済むようにした）：
/// T1 409・400・403 の type は「urn:zero:problem:&lt;符号&gt;」（記録・検査結果の API と同じ）。知らない種類・知らない項目の 400 は符号を問わず状態だけを見る。
/// T2 409 quotation-source-not-of-patient の positions と、quotation-source-not-current の items[].position は「送った一覧の中の位置」。0 始まりか 1 始まりかは設計メモにないので、
///    <see cref="FirstPosition"/> の1か所に置く（引用の行の position と同じ 1 始まりと推測）。
/// T3 409 の本文の状態の符号は 6.5 の sourceState と同じ文字（superseded・withdrawn）。
/// T4 受付ごとの一覧の引用は、下書きは myDrafts[]、版は finalizedVersions[] の各行の quotations。版の一覧は versions[] の各行の quotations、版の中身は応答の最上位の quotations。
/// T5 確定した版の封（5.1）の SQLSTATE は候補の ZR003。所有者のトリガーが返す符号は「ZR」で始まることだけを照らす。
/// T6 権限のない種類（7.1・7.2）は今の権限の表では起きない（医師はどちらも持つ）。職員の操作の口 IStaffDirectory（公開）を差し替えて起こす。実装が別の口で権限を見るなら、差し替えの側を合わせる。
/// </summary>
public abstract class Issue535QuotationTestBase : Issue534LabReviewTestBase
{
    protected const int FirstPosition = 1;
    protected const string Measurement = "preinterview_measurement";
    protected const string LabResult = "lab_result";
    protected const string DraftTable = "records.record_draft_quotation";
    protected const string VersionTable = "records.record_version_quotation";

    protected const string Sbp = "systolic_bp";
    protected const string Dbp = "diastolic_bp";
    protected const string Pulse = "pulse_rate";
    protected const string Weight = "body_weight";

    private static readonly Dictionary<string, string> UnitOf = new(StringComparer.Ordinal)
    {
        [Sbp] = "mm[Hg]", [Dbp] = "mm[Hg]", [Pulse] = "/min", [Weight] = "kg", ["body_height"] = "cm",
    };

    // ---------- 場面 ----------

    /// <summary>P1・P1'（<c>P2</c>）と受付、看護師・管理栄養士・管理者・2人目の医師、標準の測定の項目（<c>Items</c> は標準の種類 → 項目の ID）。</summary>
    protected sealed record QCtx(LvCtx V, TestStaff NurseStaff, IReadOnlyDictionary<string, string> Items)
    {
        public Setup S => V.S;
        public LrCtx C => V.C;
        public Browser Doctor => V.S.Physician;
        public Browser Nurse => V.Nurse;
        public string P1 => V.C.P1;
        public string E1 => V.C.E1;
        public string P2 => V.C.P2;
        public string E2 => V.C.E2;
        public Guid Tenant => V.S.Tenant.Id;
    }

    protected sealed record Pre(string Id, string VersionId, int VersionNumber, string PatientId, string EncounterId);

    protected sealed record Draft(string RecordId, string PatientId, string EncounterId, int Revision, int VersionNumber = 1, int AttemptNumber = 1);

    protected sealed record Src(string Kind, string Id)
    {
        public JsonObject ToJson() => new() { ["sourceKind"] = Kind, ["sourceId"] = Id };
    }

    /// <summary>引用の試験の準備。2つ目の医療機関を作るときは slot で職員の利用者IDをずらす（利用者IDは医療機関をまたいで一意）。</summary>
    protected async Task<QCtx> QSetupAsync(string code = "kakuu-01", string name = "架空第一クリニック", int slot = 0)
    {
        var s = slot == 0 ? await SetUpReceptionAsync(code, name) : await SetUpAtAsync(code, name, slot);
        var (doctorB, doctorBStaff) = await StaffOfAsync(s.Tenant, Role.Physician, slot + 41);
        var (nurse, nurseStaff) = await StaffOfAsync(s.Tenant, Role.Nurse, slot + 42);
        var (dietitian, _) = await StaffOfAsync(s.Tenant, Role.Dietitian, slot + 43);
        var (admin, adminStaff) = await StaffOfAsync(s.Tenant, Role.Admin, slot + 44);
        var source = await ReadAsync(await admin.PostAsync("/api/admin/lab-result-sources", new JsonObject
        {
            ["code"] = SourceCode, ["name"] = "架空検査センター", ["format"] = "zero-fictional-v1", ["active"] = true,
        }));
        var standard = await ReadAsync(await admin.PostAsync("/api/admin/measurement-items/standard", new JsonObject()));
        var items = standard["items"]!.AsArray().ToDictionary(i => (string)i!["standardKind"]!, i => (string)i!["itemId"]!, StringComparer.Ordinal);

        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s));
        var c = new LrCtx(s, new LabMaster(Guid.Empty), p1.Id, p1.Number, e1, p2.Id, p2.Number, e2, Guid.Parse((string)source["sourceId"]!), await TodayAsync(), "", "", "", "");
        return new QCtx(new LvCtx(c, doctorB, doctorBStaff, nurse, dietitian, admin, adminStaff), nurseStaff, items);
    }

    private async Task<Setup> SetUpAtAsync(string code, string name, int slot)
    {
        var tenant = await CreateTenantAsync(code, name);
        var (clerk, clerkStaff) = await LoginStaffAsync(tenant, $"test-user-{slot + 1}", "架空 事務一", Role.Clerk);
        var (physician, staff) = await LoginStaffAsync(tenant, $"test-user-{slot + 11}", "架空 医師一", Role.Physician);
        var internalId = await SeedDepartmentAsync(tenant, "01", "内科", 1);
        var diabetesId = await SeedDepartmentAsync(tenant, "03", "糖尿病内科", 2);
        return new Setup(tenant, clerk, physician, staff, internalId, diabetesId, clerkStaff.StaffId);
    }

    /// <summary>同じ患者の、同じ日の別の診療科の受付（前の受付の予診・別の記録を作るため）。</summary>
    protected static Task<string> SecondEncounterAsync(QCtx q, string patientId) =>
        CreateOkAsync(q.S.Clerk, CreateBody(patientId, q.S, department: q.S.Diabetes, visitKind: "return", sameDayReason: "別の診療科の受診（試験）"));

    // ---------- 応答 ----------

    /// <summary>成功（2xx）を確かめて本文を返す。落ちたら状態と本文を出す（架空のデータだけ）。</summary>
    protected static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri?.AbsolutePath} が {(int)response.StatusCode}：{text}");
            return text.Length == 0 ? new JsonObject() : JsonNode.Parse(text)!;
        }
    }

    /// <summary>失敗の状態と符号を確かめ、生の本文と、読んだ本文を返す。</summary>
    protected static async Task<(string Raw, JsonNode Json)> FailAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == status, $"{(int)status} {code} のはずが {(int)response.StatusCode}：{text}");
            var json = JsonNode.Parse(text)!;
            Assert.Equal(ProblemOf(code), (string?)json["type"]);
            return (text, json);
        }
    }

    // ---------- 予診 ----------

    private async Task<JsonObject> PreBodyAsync(QCtx q, string patientId, string encounterId, (string Kind, string Value)[] values) => new()
    {
        ["requestId"] = Guid.NewGuid().ToString(),
        ["patientId"] = patientId,
        ["measuredAt"] = (await AcceptedAtAsync(encounterId)).ToString("O", CultureInfo.InvariantCulture),
        ["measurements"] = new JsonArray(values.Select(v => (JsonNode?)new JsonObject
        {
            ["itemId"] = q.Items.TryGetValue(v.Kind, out var id) ? id : v.Kind,
            ["unit"] = UnitOf.TryGetValue(v.Kind, out var unit) ? unit : "mg/dL",
            ["value"] = decimal.Parse(v.Value, CultureInfo.InvariantCulture),
            ["confirmOutOfRange"] = false,
        }).ToArray()),
    };

    protected async Task<DateTimeOffset> AcceptedAtAsync(string encounterId) =>
        (DateTimeOffset)(DateTime)(await ScalarAdminAsync("SELECT accepted_at FROM reception.encounter WHERE id = @i", ("i", Guid.Parse(encounterId))))!;

    /// <summary>看護師が予診を記録する。値は (標準の種類か項目の ID, 値の文字)。</summary>
    protected async Task<Pre> PreinterviewAsync(QCtx q, string patientId, string encounterId, params (string Kind, string Value)[] values)
    {
        var json = await ReadAsync(await q.Nurse.PostAsync($"{Enc}/{encounterId}/preinterviews", await PreBodyAsync(q, patientId, encounterId, values)));
        return new Pre((string)json["preinterviewId"]!, (string)json["versionId"]!, 1, patientId, encounterId);
    }

    /// <summary>同じ看護師が予診を訂正する（次の版）。値の一覧にない項目は、次の版にない。</summary>
    protected async Task<Pre> CorrectPreAsync(QCtx q, Pre pre, params (string Kind, string Value)[] values)
    {
        var json = await ReadAsync(await q.Nurse.PostAsync($"/api/preinterviews/{pre.Id}/corrections", await CorrectPreBodyAsync(q, pre, values)));
        return pre with { VersionId = (string)json["versionId"]!, VersionNumber = (int)json["versionNumber"]! };
    }

    protected async Task<JsonObject> CorrectPreBodyAsync(QCtx q, Pre pre, params (string Kind, string Value)[] values)
    {
        var body = await PreBodyAsync(q, pre.PatientId, pre.EncounterId, values);
        body["encounterId"] = pre.EncounterId;
        body["expectedVersionNumber"] = pre.VersionNumber;
        body["reason"] = "測り直した（試験の理由）";
        return body;
    }

    protected static async Task VoidPreAsync(QCtx q, Pre pre) =>
        await ReadAsync(await q.Nurse.PostAsync($"/api/preinterviews/{pre.Id}/void", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = pre.PatientId, ["encounterId"] = pre.EncounterId,
            ["expectedVersionNumber"] = pre.VersionNumber, ["reason"] = "受付を誤った（試験の理由）",
        }));

    /// <summary>予診の版の、その項目の測定値を指す出所。</summary>
    protected async Task<Src> MeasuredAsync(Pre pre, string kind) =>
        new(Measurement, ((Guid)(await ScalarAdminAsync("""
            SELECT m.id FROM records.preinterview_measurement m JOIN records.measurement_item i ON i.tenant_id = m.tenant_id AND i.id = m.item_id
            WHERE m.version_id = @v AND (i.standard_kind = @k OR i.id::text = @k)
            """, ("v", Guid.Parse(pre.VersionId)), ("k", kind)))!).ToString());

    // ---------- 検査結果 ----------

    /// <summary>昨日の採取・昨日の報告日の2項目（HbA1c・空腹時血糖）を取り込み、手で患者に結び付ける。person は 1（P1）か 2（P1'）。</summary>
    protected async Task<string> LabAsync(QCtx q, string accession, int person = 1, string hba1c = "7.40", string fpg = "130")
    {
        var yesterday = Yesterday(q.C);
        await ImportOkAsync(q.S.Clerk, Batch(TwoItems(q.C, accession, person, hba1c, fpg, collected: yesterday, reported: yesterday, viaOrder: false)));
        var report = await ReportIdAsync(q.C, accession);
        var patient = person == 1 ? q.P1 : q.P2;
        AssertSuccess(await LinkSeeingUnlinksAsync(q.S.Clerk, report, patient, await DemographicsVersionOfAsync(q.S.Clerk, patient), reviewer: q.C.S.PhysicianStaff.StaffId));
        return report;
    }

    /// <summary>検査会社の訂正（同じ報告の番号で値を変えて取り込む）。値の変わった項目だけが次の版になる。</summary>
    protected byte[] LabCorrectionFile(QCtx q, string accession, int person = 1, string hba1c = "7.40", string fpg = "130") =>
        Batch(TwoItems(q.C, accession, person, hba1c, fpg, collected: Yesterday(q.C), reported: Yesterday(q.C), viaOrder: false));

    protected async Task CorrectLabAsync(QCtx q, string accession, int person = 1, string hba1c = "7.40", string fpg = "130") =>
        await ImportOkAsync(q.S.Clerk, LabCorrectionFile(q, accession, person, hba1c, fpg));

    protected async Task UnlinkOkAsync(QCtx q, string reportId, string patientId) =>
        AssertSuccess(await UnlinkAsync(q.S.Clerk, reportId, await LiveLinkNoAsync(reportId), patientId));

    protected async Task<Src> LabValueAsync(string reportId, string itemCode = "HBA1C", int version = 1) => new(LabResult, await ResultIdAsync(reportId, itemCode, version));

    // ---------- 候補・下書き・確定 ----------

    protected static Task<HttpResponseMessage> CandidatesRawAsync(Browser browser, string recordId, string patientId, string encounterId, string query = "") =>
        browser.GetAsync($"{Rec}/{recordId}/quotation-candidates?patientId={patientId}&encounterId={encounterId}{query}");

    protected static async Task<JsonNode> CandidatesAsync(Browser browser, Draft draft, string query = "")
    {
        var json = await ReadAsync(await CandidatesRawAsync(browser, draft.RecordId, draft.PatientId, draft.EncounterId, query));
        Assert.Equal(draft.PatientId, (string)json["patientId"]!);
        return json;
    }

    protected static string[] SourceIds(JsonNode node, string array) => node[array]!.AsArray().Select(x => (string)x!["sourceId"]!).Order(StringComparer.Ordinal).ToArray();

    protected static string[] Sorted(params Src[] sources) => sources.Select(x => x.Id).Order(StringComparer.Ordinal).ToArray();

    protected static async Task<Draft> NewDraftAsync(Browser doctor, string patientId, string encounterId)
    {
        var (record, revision) = await CreateDraftOkAsync(doctor, encounterId, patientId);
        return new Draft(record, patientId, encounterId, revision);
    }

    /// <summary>保存の本文。quotes が null なら quotations を送らない（引用を変えない）。</summary>
    protected async Task<JsonObject> QuoteBodyAsync(Draft draft, IEnumerable<Src>? quotes, string s = "架空の訴え", string o = "架空の所見", string? correctionReason = null)
    {
        var body = SaveBody(draft.PatientId, draft.EncounterId, draft.Revision, s, o, "架空の評価", "架空の計画", await AcceptedAtAsync(draft.EncounterId),
            draft.VersionNumber, draft.AttemptNumber);
        if (quotes is not null) body["quotations"] = new JsonArray(quotes.Select(x => (JsonNode?)x.ToJson()).ToArray());
        if (correctionReason is not null) body["correctionReason"] = correctionReason;
        return body;
    }

    protected async Task<HttpResponseMessage> QuoteRawAsync(Browser doctor, Draft draft, params Src[] quotes) =>
        await SaveAsync(doctor, draft.RecordId, await QuoteBodyAsync(draft, quotes));

    /// <summary>引用つきで保存する（引用の全部の一覧）。revision の進んだ下書きと、応答の本文を返す。</summary>
    protected async Task<(Draft Draft, JsonNode Json)> QuoteAsync(Browser doctor, Draft draft, params Src[] quotes)
    {
        var json = await ReadAsync(await QuoteRawAsync(doctor, draft, quotes));
        return (draft with { Revision = (int)json["revision"]! }, json);
    }

    protected static async Task<string> FinalizeOkAsync(Browser doctor, Draft draft) =>
        (string)(await ReadAsync(await FinalizeAsync(doctor, draft.RecordId, draft.PatientId, draft.EncounterId, draft.Revision,
            versionNumber: draft.VersionNumber, attemptNumber: draft.AttemptNumber)))["versionId"]!;

    protected static Task<HttpResponseMessage> StartCorrectionAsync(Browser doctor, Draft draft, string baseVersionId) =>
        doctor.PostAsync($"{Rec}/{draft.RecordId}/corrections", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = draft.PatientId, ["encounterId"] = draft.EncounterId, ["baseVersionId"] = baseVersionId,
        });

    protected static async Task<Draft> CorrectionDraftAsync(Browser doctor, Draft draft, string baseVersionId)
    {
        var json = await ReadAsync(await StartCorrectionAsync(doctor, draft, baseVersionId));
        return draft with { Revision = (int)json["revision"]!, VersionNumber = (int)json["versionNumber"]!, AttemptNumber = 1 };
    }

    protected static async Task VoidRecordAsync(Browser doctor, Draft draft, string versionId) =>
        await ReadAsync(await doctor.PostAsync($"{Rec}/{draft.RecordId}/void", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = draft.PatientId, ["encounterId"] = draft.EncounterId, ["versionId"] = versionId,
            ["reason"] = "架空の理由：別の患者の受付に書いた",
        }));

    protected static async Task DiscardDraftAsync(Browser doctor, Draft draft, int versionNumber, int attempt) =>
        await ReadAsync(await doctor.PostAsync($"{Rec}/{draft.RecordId}/discard", new JsonObject
        {
            ["patientId"] = draft.PatientId, ["encounterId"] = draft.EncounterId, ["versionNumber"] = versionNumber, ["attemptNumber"] = attempt,
            ["expectedRevision"] = draft.Revision, ["reason"] = "架空の理由：書き始めを誤った",
        }));

    protected static async Task<Draft> RewriteAsync(Browser doctor, string patientId, string encounterId, string rewriteOfRecordId)
    {
        var json = await ReadAsync(await doctor.PostAsync($"{Enc}/{encounterId}/records", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["recordType"] = "physician_soap", ["rewriteOfRecordId"] = rewriteOfRecordId,
        }));
        return new Draft((string)json["recordId"]!, patientId, encounterId, (int)json["revision"]!);
    }

    // ---------- 引用の読み（6.5・7.3） ----------

    /// <summary>1つの記録の引用を返す読みの場所（6.5 の表のうち、引用の一覧を返すもの）。</summary>
    protected static async Task<JsonNode[]> DraftQuotesAsync(Browser doctor, Draft draft)
    {
        var list = await ListRecordsOkAsync(doctor, draft.EncounterId);
        return QuotesOf(list["myDrafts"]!.AsArray().Single(r => (string)r!["recordId"]! == draft.RecordId)!);
    }

    protected static JsonNode[] QuotesOf(JsonNode row)
    {
        Assert.True(row["quotations"] is JsonArray, "応答に quotations の配列がない");
        return row["quotations"]!.AsArray().Select(x => x!).ToArray();
    }

    protected static JsonNode QuoteOf(IEnumerable<JsonNode> quotes, Src source) => quotes.Single(x => (string)x["sourceId"]! == source.Id);

    /// <summary>確定した版の引用を、3つの読み（受付ごとの一覧・版の一覧・版の中身）から読む。鍵は読みの名前。</summary>
    protected static async Task<Dictionary<string, JsonNode[]>> VersionQuotesEverywhereAsync(Browser doctor, Draft draft, string versionId)
    {
        var list = await ListRecordsOkAsync(doctor, draft.EncounterId);
        var versions = await ReadAsync(await doctor.GetAsync($"{Rec}/{draft.RecordId}/versions"));
        var one = await ReadAsync(await doctor.GetAsync($"{Rec}/{draft.RecordId}/versions/{versionId}"));
        return new Dictionary<string, JsonNode[]>(StringComparer.Ordinal)
        {
            ["受付ごとの一覧"] = QuotesOf(list["finalizedVersions"]!.AsArray().Single(r => (string)r!["versionId"]! == versionId)!),
            ["版の一覧"] = QuotesOf(versions["versions"]!.AsArray().Single(r => (string)r!["versionId"]! == versionId)!),
            ["版の中身"] = QuotesOf(one),
        };
    }

    // ---------- DB ----------

    /// <summary>記録の、外していない引用の出所 ID（下書きの最後の試み）。</summary>
    protected async Task<string[]> LiveDraftSourcesAsync(string recordId) =>
        ((string?)await ScalarAdminAsync($"""
            SELECT string_agg(x.source_id::text, ',' ORDER BY x.source_id::text) FROM {DraftTable} x
            WHERE x.record_id = @r AND x.removed_revision IS NULL AND (x.version_number, x.attempt_number) =
              (SELECT d.version_number, d.attempt_number FROM records.record_draft d WHERE d.record_id = @r ORDER BY d.version_number DESC, d.attempt_number DESC LIMIT 1)
            """, ("r", Guid.Parse(recordId))) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);

    protected async Task<string[]> VersionSourcesAsync(string versionId) =>
        ((string?)await ScalarAdminAsync($"SELECT string_agg(source_id::text, ',' ORDER BY source_id::text) FROM {VersionTable} WHERE version_id = @v", ("v", Guid.Parse(versionId))) ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries);

    protected async Task<JsonObject> QuoteRowAsync(string table, string sourceId, string? versionId = null) =>
        JsonNode.Parse((string)(await ScalarAdminAsync(
            $"SELECT to_jsonb(x)::text FROM {table} x WHERE x.source_id = @s{(versionId is null ? "" : " AND x.version_id = @v")}",
            versionId is null ? [("s", Guid.Parse(sourceId))] : [("s", Guid.Parse(sourceId)), ("v", Guid.Parse(versionId))]))!)!.AsObject();

    /// <summary>患者の記録・下書き・版と引用の全列（「何も書かれない」「書き換わらない」を中身で比べる）。</summary>
    protected async Task<string> RecordFingerprintAsync(string patientId)
    {
        var parts = new List<string>();
        foreach (var table in new[] { "records.clinical_record", "records.record_draft", "records.record_version", DraftTable, VersionTable })
            parts.Add($"{table}\n" + (string)(await ScalarAdminAsync(
                $"SELECT coalesce(string_agg(to_jsonb(x)::text, E'\\n' ORDER BY to_jsonb(x)::text), '') FROM {table} x WHERE x.patient_id = @p", ("p", Guid.Parse(patientId))))!);
        return string.Join("\n--\n", parts);
    }

    /// <summary>引用の拒否の記録（8節）の数。patient・record を渡せば、その患者・その記録を指すものだけ。</summary>
    protected async Task<long> QuotationDeniedAsync(QCtx q, string? patientId = null, string? recordId = null) =>
        await CountAsync("""
            SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = 'record.quotation_denied' AND outcome = 'denied'
              AND (@p::uuid IS NULL OR patient_id = @p::uuid) AND (@r::uuid IS NULL OR target_id = @r::uuid)
            """, ("t", q.Tenant), ("p", patientId is null ? DBNull.Value : Guid.Parse(patientId)), ("r", recordId is null ? DBNull.Value : Guid.Parse(recordId)));

    /// <summary>
    /// 拒否の確かめの形：操作の前後で、両方の患者の記録・引用の行が変わらず、記録の患者とその記録を指す引用の拒否の記録が <paramref name="denied"/> 件だけ増える。
    /// 操作は関数で受け取る（始まった要求を渡すと、前の数と競合するため）。
    /// </summary>
    protected async Task<T> UnchangedAsync<T>(QCtx q, Draft draft, int denied, Func<Task<T>> action)
    {
        var before = (await RecordFingerprintAsync(q.P1), await RecordFingerprintAsync(q.P2));
        var (all, own) = (await QuotationDeniedAsync(q), await QuotationDeniedAsync(q, draft.PatientId, draft.RecordId));
        var result = await action();
        Assert.Equal(before, (await RecordFingerprintAsync(q.P1), await RecordFingerprintAsync(q.P2)));
        Assert.Equal(own + denied, await QuotationDeniedAsync(q, draft.PatientId, draft.RecordId));
        Assert.Equal(all + denied, await QuotationDeniedAsync(q));
        return result;
    }

    /// <summary>管理用の接続で文を流す（場面の準備だけに使う）。</summary>
    protected async Task ExecAdminAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync(Ct);
    }
}
