using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 患者の背景の5表（件・アレルギーの版・既往歴の版・他院の処方薬の版・区分の台帳）を医療機関の書き出しに足す（#609、リスクA）受入試験の共通部分。
/// 実装より先に、実装者とは独立に qa が書いた。根拠は docs/specs/tenant-export.md 30節（PB-1〜PB-10）と、docs/specs/patient-background.md 4〜7節。
/// 実装の型は参照せず、運用者の手順・HTTP の API・DB の表・書き出しのファイルだけを使う。架空のデータだけを使う。
/// 設計メモの範囲で決めた点：
/// (1) 形の版は「<see cref="PreviousFormatVersion"/> より大きい」とだけ確かめる（30.6。この試験を書いた時点の main は版30なので、足すのは版31の見込み。先にほかの PR が上げたら実装の PR で合わせる）。
/// (2) 拒むときの行の番号は、細工した行が1つに決まるものだけを照らす。2つ以上の行のどちらで拒んでもよい細工（件と台帳の食い違いなど）は、5つのファイルのどれかの行を指すことだけを照らす。
/// </summary>
public abstract partial class Issue609PatientBackgroundExportTestBase : TenantExportTestBase
{
    /// <summary>5つのファイルがない、最後の形の版。</summary>
    protected const int PreviousFormatVersion = 30;

    protected const string EntryFile = "patients/background_entry.ndjson";
    protected const string AllergyFile = "patients/allergy_entry_version.ndjson";
    protected const string HistoryFile = "patients/medical_history_entry_version.ndjson";
    protected const string OutsideFile = "patients/outside_medication_entry_version.ndjson";
    protected const string LedgerFile = "patients/background_section_event.ndjson";

    protected const string Drug = "allergy_drug";
    protected const string Food = "allergy_food";
    protected const string Other = "allergy_other";
    protected const string History = "medical_history";
    protected const string Outside = "outside_medication";

    protected static readonly string[] Files = [EntryFile, AllergyFile, HistoryFile, OutsideFile, LedgerFile];
    protected static readonly string[] Sections = [Drug, Food, Other, History, Outside];

    protected static string TableOf(string file) => file[..^".ndjson".Length].Replace('/', '.');

    private static readonly string[] Kinds = ["allergies", "medical-background"];

    protected static bool IsAllergy(string section) => section.StartsWith("allergy_", StringComparison.Ordinal);

    protected static string VersionFileOf(string section) => section switch { History => HistoryFile, Outside => OutsideFile, _ => AllergyFile };

    // ======================= 操作（通常の API） =======================

    /// <summary>記録した件。Version は今の版の ID、Body は作成の本文（送り直しに使う）。</summary>
    protected sealed record Entry(string Patient, string Section, string Id, JsonObject Body)
    {
        public string FirstVersion { get; init; } = "";

        public string Version { get; set; } = "";
    }

    private static string CreatePath(string patient, string section) => section switch
    {
        History => $"{Api}/{patient}/medical-background/medical-history/entries",
        Outside => $"{Api}/{patient}/medical-background/outside-medications/entries",
        _ => $"{Api}/{patient}/allergies/entries",
    };

    protected static string EntryPath(string patient, string section, string id) =>
        $"{Api}/{patient}/{(IsAllergy(section) ? "allergies" : "medical-background")}/entries/{id}";

    protected static async Task<JsonNode> ReadOkAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == expected, $"{response.RequestMessage?.RequestUri?.AbsolutePath}：{(int)response.StatusCode} {text}");
            return JsonNode.Parse(text)!;
        }
    }

    protected static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string type) =>
        Assert.Equal("urn:zero:problem:" + type, (string?)(await ReadOkAsync(response, status))["type"]);

    /// <summary>アレルギーの内容。</summary>
    protected static JsonObject Allergy(string cause, string? symptom = null) => new() { ["cause"] = cause, ["symptom"] = symptom };

    protected static JsonObject Condition(string name, string? period, string? note, string source) => new()
    {
        ["conditionName"] = name, ["period"] = period, ["note"] = note, ["source"] = source,
    };

    /// <summary>他院の処方薬の内容。<paramref name="institution"/> が null なら市販薬・サプリメント。</summary>
    protected static JsonObject Medication(string drug, string? dosage, string? institution, string source) => new()
    {
        ["drugName"] = drug, ["dosage"] = dosage, ["source"] = source,
        ["prescriber"] = new JsonObject { ["kind"] = institution is null ? "otc_supplement" : "institution", ["name"] = institution },
    };

    protected static Task<HttpResponseMessage> SendCreateAsync(Browser b, string patient, string section, JsonObject body)
    {
        var copy = (JsonObject)body.DeepClone();
        copy["patientId"] = patient;
        return b.PostAsync(CreatePath(patient, section), copy);
    }

    protected static async Task<Entry> RecordAsync(Browser b, string patient, string section, JsonObject content)
    {
        var body = (JsonObject)content.DeepClone();
        if (IsAllergy(section)) body["category"] = section["allergy_".Length..];
        body["requestId"] = Guid.NewGuid().ToString();
        var json = await ReadOkAsync(await SendCreateAsync(b, patient, section, body), HttpStatusCode.Created);
        var version = (string)json["versionId"]!;
        return new Entry(patient, section, (string)json["entryId"]!, body) { FirstVersion = version, Version = version };
    }

    protected static Task<HttpResponseMessage> SendCorrectAsync(Browser b, Entry e, JsonObject content, string? expectedVersion = null, string? bodyPatient = null)
    {
        var body = (JsonObject)content.DeepClone();
        if (IsAllergy(e.Section)) body["category"] = e.Section["allergy_".Length..];
        else body["section"] = e.Section;
        return SendOperationAsync(b, e, "versions", body, expectedVersion, bodyPatient);
    }

    protected static Task<HttpResponseMessage> SendOperationAsync(Browser b, Entry e, string operation, JsonObject body, string? expectedVersion = null, string? bodyPatient = null)
    {
        body["patientId"] = bodyPatient ?? e.Patient;
        body["expectedVersionId"] = expectedVersion ?? e.Version;
        return b.PostAsync($"{EntryPath(e.Patient, e.Section, e.Id)}/{operation}", body);
    }

    private static async Task MoveAsync(Entry e, Task<HttpResponseMessage> sent) => e.Version = (string)(await ReadOkAsync(await sent, HttpStatusCode.Created))["versionId"]!;

    protected static Task CorrectOkAsync(Browser b, Entry e, JsonObject content) => MoveAsync(e, SendCorrectAsync(b, e, content));

    protected static Task RetractOkAsync(Browser b, Entry e, string reason) => MoveAsync(e, SendOperationAsync(b, e, "retraction", new JsonObject { ["reason"] = reason }));

    protected static Task DiscontinueOkAsync(Browser b, Entry e, string? endedPeriod) =>
        MoveAsync(e, SendOperationAsync(b, e, "discontinuation", new JsonObject { ["endedPeriod"] = endedPeriod }));

    protected static Task ReconfirmOkAsync(Browser b, Entry e) => MoveAsync(e, SendOperationAsync(b, e, "reconfirmation", []));

    /// <summary>「なし（確認済み）」（<paramref name="source"/> あり）か、その「変わりない」（null）を、今の台帳の先頭の次として送る。</summary>
    protected static async Task<HttpResponseMessage> SendNoneAsync(Browser b, TestDatabase db, string patient, string section, string? source)
    {
        var head = await TextsAsync(db, "SELECT id::text FROM patients.background_section_event WHERE patient_id = @p AND section = @s ORDER BY state_version DESC LIMIT 1",
            ("p", Guid.Parse(patient)), ("s", section));
        var body = new JsonObject { ["patientId"] = patient, ["expectedStateEventId"] = head.SingleOrDefault() };
        if (source is not null) body["source"] = source;
        var verb = source is null ? "none-reconfirmations" : "none-confirmations";
        return await b.PostAsync(IsAllergy(section)
            ? $"{Api}/{patient}/allergies/categories/{section["allergy_".Length..]}/{verb}"
            : $"{Api}/{patient}/medical-background/sections/{(section == History ? "medical-history" : "outside-medications")}/{verb}", body);
    }

    protected static async Task NoneOkAsync(Browser b, TestDatabase db, string patient, string section, string? source) =>
        await ReadOkAsync(await SendNoneAsync(b, db, patient, section, source), HttpStatusCode.Created);

    // ======================= 場面 =======================

    /// <summary>医療機関の職員。医師・管理栄養士・医事職員は、取り込み先で運用者の口から戻せるように管理者の職種も持つ（管理者の職種はアレルギーを読み書きできない）。</summary>
    protected sealed record Clinic(TestTenant Tenant, Browser Doctor, TestStaff DoctorStaff, Browser Nurse, TestStaff NurseStaff,
        Browser Dietitian, TestStaff DietitianStaff, Browser Clerk, TestStaff ClerkStaff);

    /// <summary>
    /// 患者5人。P1：どの区分も「あり」（件の全部の移り方）。P2：どの区分も「なし（確認済み）」。P3：記録なし。P4：どの区分も取り消しで件数0。
    /// P5：他院の処方薬が服用終了で件数0、薬のアレルギーは作成・作成・取り消し、食物は「なし」の後に件を作って取り消した（「なし」は効力を失った）。
    /// </summary>
    protected sealed record Scene(Clinic C, string P1, string P2, string P3, string P4, string P5, string Encounter,
        Entry A, Entry B, Entry Lone, Entry FoodEntry, Entry OtherEntry, Entry H1, Entry H2, Entry M1, Entry M2, Entry M3, Entry M4,
        Entry OrderA, Entry OrderB, Entry Ended)
    {
        public string[] Patients => [P1, P2, P3, P4, P5];

        public Entry[] Entries => [A, B, Lone, FoodEntry, OtherEntry, H1, H2, M1, M2, M3, M4, OrderA, OrderB, Ended];
    }

    protected async Task<Clinic> SeedClinicAsync(string code, int slot)
    {
        var tenant = await CreateTenantAsync(code, $"架空クリニック {code}");
        var (doctor, doctorStaff) = await LoginStaffAsync(tenant, $"test-doc-{slot + 1}", "架空 医師一", Role.Admin, Role.Physician);
        var (nurse, nurseStaff) = await LoginStaffAsync(tenant, $"test-nrs-{slot + 1}", "架空 看護一", Role.Nurse);
        var (dietitian, dietitianStaff) = await LoginStaffAsync(tenant, $"test-dtt-{slot + 1}", "架空 栄養一", Role.Admin, Role.Dietitian);
        var (clerk, clerkStaff) = await LoginStaffAsync(tenant, $"test-clk-{slot + 1}", "架空 事務一", Role.Admin, Role.Clerk);
        return new Clinic(tenant, doctor, doctorStaff, nurse, nurseStaff, dietitian, dietitianStaff, clerk, clerkStaff);
    }

    protected async Task<Scene> SeedAsync(string code = "kakuu-01", string marker = "架空A印PV5", int slot = 0)
    {
        var c = await SeedClinicAsync(code, slot);
        var (doctor, nurse, dietitian, db) = (c.Doctor, c.Nurse, c.Dietitian, Root.Database);
        var p = new string[6];
        for (var i = 1; i <= 5; i++) p[i] = (await RegisterOkAsync(c.Clerk, Person(i))).Id;

        // P1：薬。「なし」→ 甲・乙・丙を作る → 甲を2回直す → 乙を取り消す（台帳の最後の行は乙の取り消し）
        await NoneOkAsync(doctor, db, p[1], Drug, "self_report");
        var a = await RecordAsync(doctor, p[1], Drug, Allergy($"原因甲 {marker}", $"全身の発疹 {marker}"));
        var b = await RecordAsync(doctor, p[1], Drug, Allergy($"原因乙 {marker}", $"息苦しさ {marker}"));
        // 上限の200文字ちょうど。1文字が2つのコード単位になる文字で、長さをスカラー値で数えることも見る（30.4 の (E)）
        var single = await RecordAsync(nurse, p[1], Drug, Allergy(string.Concat(Enumerable.Repeat("𠮷", 200))));
        await CorrectOkAsync(nurse, a, Allergy($"原因甲の訂正 {marker}", $"全身の発疹 {marker}"));
        await CorrectOkAsync(doctor, a, Allergy($"原因甲の再訂正 {marker}"));
        await RetractOkAsync(doctor, b, $"別の患者の記録だった {marker}\n2行目の理由");
        var food = await RecordAsync(dietitian, p[1], Food, Allergy($"食品丁 {marker}", $"口のかゆみ {marker}"));
        var other = await RecordAsync(nurse, p[1], Other, Allergy($"物質戊 {marker}"));

        // P1：既往歴。「なし」→「変わりない」→ 己・庚を作る → 己を変わりない・訂正 → 庚を取り消す
        await NoneOkAsync(doctor, db, p[1], History, "online_eligibility");
        await NoneOkAsync(nurse, db, p[1], History, null);
        var h1 = await RecordAsync(doctor, p[1], History, Condition($"病名己 {marker}", $"2015年頃 {marker}", $"補足の文 {marker}", "referral_letter"));
        var h2 = await RecordAsync(nurse, p[1], History, Condition($"病名庚 {marker}", null, null, "family_report"));
        await ReconfirmOkAsync(nurse, h1);
        await CorrectOkAsync(doctor, h1, Condition($"病名己の訂正 {marker}", $"2016年頃 {marker}", null, "online_eligibility"));
        await RetractOkAsync(doctor, h2, $"聞き違い {marker}");

        // P1：他院の処方薬。薬一：作る → 変わりない → 服用終了 → 訂正 → 取り消し。薬四：服用中のまま取り消し。薬三：作る → 訂正。薬二：服用終了（時期なし。台帳の最後の行）
        var m1 = await RecordAsync(doctor, p[1], Outside, Medication($"薬一 {marker}", $"1日1回 {marker}", $"架空医院 {marker}", "medication_notebook"));
        var m2 = await RecordAsync(nurse, p[1], Outside, Medication($"薬二 {marker}", null, null, "other"));
        var m3 = await RecordAsync(nurse, p[1], Outside, Medication($"薬三 {marker}", null, $"架空薬局医院 {marker}", "self_report"));
        var m4 = await RecordAsync(doctor, p[1], Outside, Medication($"薬四 {marker}", $"1日2回 {marker}", null, "family_report"));
        await ReconfirmOkAsync(doctor, m1);
        await DiscontinueOkAsync(doctor, m1, $"2026年11月 {marker}");
        await CorrectOkAsync(nurse, m1, Medication($"薬一の訂正 {marker}", $"1日1回 {marker}", $"架空医院 {marker}", "medication_notebook"));
        await RetractOkAsync(doctor, m1, $"服用終了の誤り {marker}");
        await RetractOkAsync(nurse, m4, $"重複の記録 {marker}");
        await CorrectOkAsync(doctor, m3, Medication($"薬三の訂正 {marker}", $"寝る前 {marker}", $"架空薬局医院 {marker}", "referral_letter"));
        await DiscontinueOkAsync(nurse, m2, null);

        // P2：どの区分も「なし（確認済み）」（既往歴は「変わりない」つき）
        await NoneOkAsync(doctor, db, p[2], Drug, "family_report");
        await NoneOkAsync(dietitian, db, p[2], Food, "self_report");
        await NoneOkAsync(nurse, db, p[2], Other, "referral_letter");
        await NoneOkAsync(doctor, db, p[2], History, "other");
        await NoneOkAsync(nurse, db, p[2], History, null);
        await NoneOkAsync(nurse, db, p[2], Outside, "medication_notebook");

        // P4：どの区分も、作って取り消した
        foreach (var section in Sections)
        {
            var browser = section == Food ? dietitian : doctor;
            var gone = await RecordAsync(browser, p[4], section, ContentOf(section, $"取り消す記録 {marker}"));
            await RetractOkAsync(browser, gone, $"入力の誤り {marker}");
        }

        // P5
        var orderA = await RecordAsync(doctor, p[5], Drug, Allergy($"原因辛 {marker}"));
        var orderB = await RecordAsync(doctor, p[5], Drug, Allergy($"原因壬 {marker}"));
        await RetractOkAsync(doctor, orderB, $"重ねて記録した {marker}");
        await NoneOkAsync(dietitian, db, p[5], Food, "self_report");
        await RetractOkAsync(dietitian, await RecordAsync(dietitian, p[5], Food, Allergy($"食品癸 {marker}")), $"聞き違い {marker}");
        var ended = await RecordAsync(doctor, p[5], Outside, Medication($"薬五 {marker}", null, null, "self_report"));
        await DiscontinueOkAsync(doctor, ended, $"先月 {marker}");

        // 同一人物の疑いの印（読みの応答の「相手のアレルギー」が元と同じかを見る）と、受付1件（後ろの部分の取り込みで失敗させる試験に使う）
        using (var link = await LinkAsync(c.Clerk, p[1], p[2], "同一人物の疑い（試験の理由）")) Assert.Equal(HttpStatusCode.Created, link.StatusCode);
        var department = await SeedDepartmentAsync(c.Tenant, "01", "内科", 1);
        var setup = new Setup(c.Tenant, c.Clerk, doctor, c.DoctorStaff, department, department, c.ClerkStaff.StaffId);
        var encounter = await CreateOkAsync(c.Clerk, CreateBody(p[3], setup));

        return new Scene(c, p[1], p[2], p[3], p[4], p[5], encounter, a, b, single, food, other, h1, h2, m1, m2, m3, m4, orderA, orderB, ended);
    }

    protected static JsonObject ContentOf(string section, string text) => section switch
    {
        History => Condition(text, null, null, "self_report"),
        Outside => Medication(text, null, null, "self_report"),
        _ => Allergy(text),
    };

    // ======================= 書き出し・取り込み・比べ方 =======================

    /// <summary>書き出して、5つのファイルが目録とフォルダにあることを確かめる（実装前はここで落ちる）。</summary>
    protected async Task<string> ExportWithBackgroundAsync(TestTenant tenant, TestDatabase? from = null)
    {
        var folder = await ExportOkAsync(tenant, from);
        var listed = ManifestOf(folder)["files"]!.AsArray().Select(f => (string?)f!["path"]).ToHashSet();
        var missing = Files.Where(f => !listed.Contains(f) || !File.Exists(Path.Combine(folder, f))).ToList();
        Assert.True(missing.Count == 0, $"患者の背景が書き出しに入っていない（#609）：{string.Join("、", missing)}");
        return folder;
    }

    /// <summary>5表の、その医療機関の全部の行を、全部の列（医療機関の ID を除く）で比べられる文字列にして読む。</summary>
    protected static async Task<SortedDictionary<string, List<string>>> BackgroundRowsAsync(TestDatabase db, Guid tenant)
    {
        var result = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var table in Files.Select(TableOf))
            result[table] = await TextsAsync(db, $"SELECT (to_jsonb(r) - 'tenant_id')::text FROM {table} r WHERE tenant_id = @t ORDER BY 1", ("t", tenant));
        return result;
    }

    protected static async Task<long> BackgroundCountAsync(TestDatabase db, Guid tenant) => (await BackgroundRowsAsync(db, tenant)).Values.Sum(r => (long)r.Count);

    /// <summary>取り込みが拒まれた後に、その医療機関の行がどの表にもなく、有効な医療機関にもなっていない。</summary>
    protected static async Task<string?> FindRowLeftAsync(TestDatabase db, Guid tenant)
    {
        foreach (var (table, count) in await CountsAsync(db, tenant))
            if (count > 0) return table;
        if (await BackgroundCountAsync(db, tenant) > 0) return "患者の背景の5表";
        return await CountAsync(db, "SELECT count(*) FROM tenancy.tenant WHERE id = @t AND status = 'active'", ("t", tenant)) > 0 ? "tenancy.tenant" : null;
    }

    /// <summary>応答から、読むたびに変わる項目（読んだ時刻・読み直しの印・トレースID）を除く。状態の符号も含める。</summary>
    protected static async Task<string> StableBodyAsync(Browser b, string path)
    {
        using var response = await b.GetAsync(path);
        var text = await response.Content.ReadAsStringAsync(Ct);
        if (JsonNode.Parse(text) is JsonObject json)
        {
            json.Remove("readAt");
            json.Remove("openToken");
            json.Remove("traceId");
            text = json.ToJsonString(LineOptions);
        }

        return $"{path} {(int)response.StatusCode} {text}";
    }

    /// <summary>帯と欄・既往歴と他院の処方薬・履歴つきの読み・件ごとの内容を、患者と件の全部について読む。</summary>
    protected static async Task<List<string>> ReadAllAsync(Browser b, IEnumerable<string> patients, IEnumerable<Entry> entries)
    {
        var paths = patients.SelectMany(p => Kinds.SelectMany(k => new[] { $"{Api}/{p}/{k}", $"{Api}/{p}/{k}?include=history" }))
            .Concat(entries.Select(e => EntryPath(e.Patient, e.Section, e.Id)));
        var bodies = new List<string>();
        foreach (var path in paths) bodies.Add(await StableBodyAsync(b, path));
        return bodies;
    }

    protected async Task<Browser> ReturnAsync(TargetSite target, TestStaff staff) =>
        (await ReissueAndLoginAsync(target, staff.User.Tenant, staff.User.UserId, staff.User.DisplayName)).Browser;

    // ======================= 細工 =======================

    /// <summary>条件に合う行を書き換え、書き換えた行（ファイルと1からの行の番号）を返す。</summary>
    protected static List<(string File, int Line)> Edit(string folder, string file, Func<JsonObject, bool> when, Action<JsonObject> edit)
    {
        var lines = new List<(string, int)>();
        Rewrite(folder, file, rows =>
        {
            for (var i = 0; i < rows.Count; i++)
            {
                if (!when(rows[i])) continue;
                edit(rows[i]);
                lines.Add((file, i + 1));
            }

            return rows;
        });
        Assert.True(lines.Count > 0, $"{file} に細工の対象の行がない（試験の誤り）");
        return lines;
    }

    protected static void Remove(string folder, string file, Func<JsonObject, bool> when) => Rewrite(folder, file, rows =>
    {
        Assert.True(rows.RemoveAll(r => when(r)) > 0, $"{file} に除く行がない（試験の誤り）");
        return rows;
    });

    /// <summary>条件に合う行の写しを書き換えて足し、足した行を返す。並べ方は書き出しの決まり（30.3）にそろえる。</summary>
    protected static List<(string File, int Line)> AddCopy(string folder, string file, Func<JsonObject, bool> of, Action<JsonObject> edit)
    {
        var line = 0;
        Rewrite(folder, file, rows =>
        {
            var copy = (JsonObject)rows.Single(r => of(r)).DeepClone();
            edit(copy);
            var sorted = Sort(file, rows.Append(copy));
            line = sorted.IndexOf(copy) + 1;
            return sorted;
        });
        return [(file, line)];
    }

    protected static List<JsonObject> Sort(string file, IEnumerable<JsonObject> rows) => file switch
    {
        EntryFile => [.. rows.OrderBy(r => (string)r["id"]!, StringComparer.Ordinal)],
        LedgerFile => [.. rows.OrderBy(r => (string)r["patientId"]!, StringComparer.Ordinal).ThenBy(r => (string)r["section"]!, StringComparer.Ordinal).ThenBy(r => (int)r["stateVersion"]!)],
        _ => [.. rows.OrderBy(r => (string)r["entryId"]!, StringComparer.Ordinal).ThenBy(r => (int)r["version"]!)],
    };

    protected static Func<JsonObject, bool> VersionOf(Entry e, int version) => r => (string?)r["entryId"] == e.Id && (int)r["version"]! == version;

    protected static Func<JsonObject, bool> LedgerOf(string patient, string section, int stateVersion) =>
        r => (string?)r["patientId"] == patient && (string?)r["section"] == section && (int)r["stateVersion"]! == stateVersion;

    protected static Func<JsonObject, bool> LedgerOf(Entry e, string eventKind) => r => (string?)r["entryId"] == e.Id && (string?)r["eventKind"] == eventKind;

    /// <summary>その件・版・台帳の行の全部。</summary>
    protected static List<(string File, int Line)> EditWhole(string folder, Entry e, Action<string, JsonObject> edit) =>
    [
        .. Edit(folder, EntryFile, r => (string?)r["id"] == e.Id, r => edit(EntryFile, r)),
        .. Edit(folder, VersionFileOf(e.Section), r => (string?)r["entryId"] == e.Id, r => edit(VersionFileOf(e.Section), r)),
        .. Edit(folder, LedgerFile, r => (string?)r["entryId"] == e.Id, r => edit(LedgerFile, r)),
    ];

    /// <summary>細工。<see cref="Rule"/> は規則の符号（null は、拒まれることだけを確かめる）。<see cref="Apply"/> は、拒む行として認める行を返す（空なら、5つのファイルのどれかの行でよい）。</summary>
    protected sealed record Tamper(string Name, string? Rule, Func<string, List<(string File, int Line)>> Apply);

    protected static List<(string File, int Line)> AnyLine => [];

    private static readonly string[] SecretFields =
    [
        "id", "patientId", "entryId", "requestId", "createdBy", "recordedBy", "cause", "causeCodeSystem", "causeCode", "symptom", "conditionName", "period", "note",
        "codeSystem", "code", "drugName", "dosage", "prescriberName", "endedPeriod", "retractionReason",
    ];

    /// <summary>5つのファイルの、出力に出てはいけない値（自由記述・コード・ID）。細工の前と後の両方から集める。</summary>
    protected static HashSet<string> SecretsOf(string folder) =>
        [.. Files.SelectMany(f => RowsOf(folder, f)).SelectMany(r => SecretFields.Select(k => r[k] is { } v ? (string?)v : null)).OfType<string>().Where(v => !string.IsNullOrWhiteSpace(v))];

    [GeneratedRegex(@"取り込みを拒みました：(?<file>\S+) の (?<line>\d+) 行目(?: の項目 \S+)? が規則 (?<rule>\S+) に反しています")]
    private static partial Regex Refusal();

    /// <summary>
    /// 細工を1つずつ、正しい書き出しの写しに当てて取り込む。どれも、決まった符号と行で拒まれ、どの表にも行が増えず、出力に値が出ない。
    /// 拒まれた取り込みは、無効の医療機関の1行だけを残す（tenant-export.md 6.2節の4）。残したままだと次の細工が中身を見る前に tenant.already_exists で止まるので、
    /// ほかに行が残っていないことを確かめてからその1行を消し、取り込み先を使い回す。ほかの行が書かれてしまったら新しい取り込み先に替える。食い違いは全部を集めてから落とす。
    /// </summary>
    protected async Task AssertEachRefusedAsync(string folder, Guid tenant, IReadOnlyList<Tamper> tampers, TargetSite? into = null)
    {
        Assert.NotEmpty(tampers);
        var original = SecretsOf(folder);
        Assert.True(original.Count > 50, "出力に出ないことを照らす値が集まっていない（試験の誤り）");
        var target = into ?? await NewTargetAsync();
        var failures = new List<string>();
        foreach (var tamper in tampers)
        {
            var tampered = Clone(folder);
            var lines = tamper.Apply(tampered);
            var (exit, output) = await ImportAsync(target, tampered);
            if (exit == 0) failures.Add($"{tamper.Name}：拒まれずに取り込まれた");
            else if (tamper.Rule is not null)
            {
                var refusal = Refusal().Match(output);
                if (!refusal.Success) failures.Add($"{tamper.Name}：ファイル・行・規則を示して拒んでいない");
                else
                {
                    var at = (File: refusal.Groups["file"].Value, Line: int.Parse(refusal.Groups["line"].Value, System.Globalization.CultureInfo.InvariantCulture));
                    if (refusal.Groups["rule"].Value != tamper.Rule) failures.Add($"{tamper.Name}：規則 {tamper.Rule} のはずが {refusal.Groups["rule"].Value}");
                    if (lines.Count == 0 ? !Files.Contains(at.File) : !lines.Contains(at)) failures.Add($"{tamper.Name}：細工した行でない {at.File} の {at.Line} 行目を示した");
                }
            }

            if (original.Concat(SecretsOf(tampered)).Any(v => output.Contains(v, StringComparison.Ordinal))) failures.Add($"{tamper.Name}：出力に記録の値か ID が出た");
            if (await FindRowLeftAsync(target.Database, tenant) is not { } left)
            {
                // 台帳の1行だけを消す。tenancy.tenant を参照する外部キーはないので、ほかの表の行が連れて消えて見逃すことはない（残っていれば上で落ちる）
                await ExecAsync(target.Database, "DELETE FROM tenancy.tenant WHERE id = @t AND status <> 'active'", ("t", tenant));
                continue;
            }

            if (exit != 0) failures.Add($"{tamper.Name}：拒んだのに {left} に行が残った");
            Assert.True(into is null, $"{tamper.Name}：別の医療機関のある取り込み先に行が入った（{left}）。{string.Join("／", failures)}");
            target = await NewTargetAsync();
        }

        Assert.True(failures.Count == 0, $"{failures.Count} 件の食い違い：\n{string.Join("\n", failures)}");
    }
}
