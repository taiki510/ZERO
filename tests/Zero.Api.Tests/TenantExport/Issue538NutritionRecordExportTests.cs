using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 栄養指導の記録（#538、M3-09、リスクA）の書き出し・取り込みの受入試験（NG-14）。
/// 根拠：docs/specs/nutrition-records.md 10節（範囲に足すもの・入れる順・取り込みで確かめることの表・細工の試験）と 11.1 の NG-14、
/// docs/specs/tenant-export.md 23節（形の版22、ファイルと項目の名前、規則の符号）。
/// 実装の PR（#926）の上で qa が書いた（受入テストの PR #891 では未着手だった。実装の型は使わず、運用者の手順・HTTP の API・DB の表・書き出しのファイルだけを使う）。
///
/// 決まっていなくて推測した点（食い違えば、試験か設計メモのどちらかを直す）：
/// <list type="bullet">
/// <item>NX1 規則の符号は tenant-export.md 23節の表の符号。1つの行に符号が複数挙がっているもの（値の形の value.invalid・value.out_of_range・value.required など）は、
///    挙がっている符号のどれかで拒めばよいとし、試験の行に「|」で並べた。</item>
/// <item>NX2 モジュールをまたぐ規則（orders.nutrition_record_*）は、記録のファイル records/clinical_record.ndjson と符号だけを出す（23節）。行の番号は照らさない。</item>
/// <item>NX3 時点の職種の細工は、場面の最後に管理栄養士の職種を外して戻した間（<see cref="NgScenario.RoleGapAt"/>）に、ほかの行の時刻の順を崩さない葉の行
///    （下書きの破棄、依頼の取消の確かめ）の時刻をずらして作る（Issue733NutritionExportTests の RoleGapAt と同じ形）。</item>
/// <item>NX4 依頼の患者の細工（10節の「記録の patientId だけを…別の患者に書き換え」）は、記録・下書き・版の患者に加えて記録の受付も別の患者の受付に移す。
///    受付だけ元の患者のままだと、記録のモジュールの受付と患者の照らし（reference.patient_mismatch）が先に止め、依頼の患者の照らしまで届かないため。
///    版の基本情報の版は、移した先の患者の確定の時点の版にそろえる。</item>
/// </list>
/// 依頼の受付の診療日が記録の受付の診療日より後（orders.nutrition_record_before_request）は、共通の場面の受付がすべて同じ日なので、下の Theory でなく、
/// 受付を1つだけ前の日にずらした場面を別に作って確かめる（#929。NG14_import_refuses_a_record_of_an_earlier_day_… ）。
/// 架空のデータだけを使う。
/// </summary>
[Trait("Issue", "538")]
public sealed class Issue538NutritionRecordExportTests : TenantExportTestBase
{
    private const string Ts = "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'";
    private const string Nr = "/api/nutrition-requests";
    private const string NRec = "/api/nutrition-records";

    private const string RecordFile = "records/clinical_record.ndjson";
    private const string DraftFile = "records/record_draft.ndjson";
    private const string VersionFile = "records/record_version.ndjson";
    private const string VoidingFile = "records/record_voiding.ndjson";
    private const string DiscardFile = "records/record_draft_discard.ndjson";
    private const string ReadFile = "records/nutrition_record_read.ndjson";
    private const string VoidAckFile = "records/nutrition_record_void_ack.ndjson";
    private const string NrCancellationFile = "orders/nutrition_request_cancellation.ndjson";
    private const string NrAcceptanceFile = "orders/nutrition_request_acceptance.ndjson";
    private const string NrCancellationAckFile = "orders/nutrition_request_cancellation_ack.ndjson";

    /// <summary>行の比較の対象の表（記録の5表と新しい3表、依頼の取消・受け付け。tenant-export.md 23節）。</summary>
    private static readonly string[] Tables =
    [
        "records.clinical_record", "records.record_draft", "records.record_version", "records.record_voiding", "records.record_draft_discard",
        "records.nutrition_record_read", "records.nutrition_record_void_ack",
        "orders.nutrition_request_cancellation", "orders.nutrition_request_acceptance", "orders.nutrition_request_cancellation_ack",
    ];

    /// <summary>版22で足した3つのファイル（項目の種類は表の名前）。</summary>
    private static readonly (string File, string ItemType)[] NewFiles =
    [
        (ReadFile, "records.nutrition_record_read"), (VoidAckFile, "records.nutrition_record_void_ack"), (NrCancellationAckFile, "orders.nutrition_request_cancellation_ack"),
    ];

    // ======================= 場面（通常の API で作る） =======================

    /// <summary>
    /// 7.3節の共通の場面に、栄養指導の依頼と記録を足したもの。依頼する医師は管理者一（医師の職種も持つ。取り込み先で管理者だけで読めるように）。
    /// Q1（p1、eA）受け付けた。Q2（p2、eB）受け付けた。Q3（p1、eA）受け付けた後に取り消し、管理栄養士が取消を確かめた。Q4（p2、eB）受け付けた後に取り消した（確かめていない）。
    /// G1（p1、eA、Q1）確定 → 医師が版1を読む → 訂正（版2）→ 医師が版2を読む。G2（p1、eA、Q1）確定 → 医師が読む → 取消 → 医師が取消を確かめる。
    /// G3（p2、eB、Q2）確定（未読のまま）。G4（p2、eB、依頼なし）確定。G5（p1、eA、依頼なし）作って破棄。G6（p2、eB、Q2）保存だけの下書き。
    /// 最後に管理栄養士の職種を外して戻す（RoleGapAt はその間の時刻。NX3）。
    /// </summary>
    private sealed record NgScenario(
        Scenario S, TestStaff Dietitian, string EA, string EB,
        string Q1, string Q2, string Q3, string Q4,
        string G1, string G1V1, string G1V2, string G2, string G2V1, string G3, string G3V1, string G4, string G4V1, string G5, string G6,
        int P1DemographicsVersion, string RoleGapAt)
    {
        public string P1 => S.PatientIds[0];

        public string P2 => S.PatientIds[1];

        public string Requester => S.AdminStaff1.StaffId.ToString();
    }

    private static async Task<JsonNode> OkJsonAsync(HttpResponseMessage response)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage?.RequestUri}：{(int)response.StatusCode} {text}");
            return text.Length == 0 ? new JsonObject() : JsonNode.Parse(text)!;
        }
    }

    // ---- 依頼（#537 の API） ----

    private static async Task<(string Id, string VersionId)> FinalizedNrAsync(Browser doctor, string encounterId, string patientId)
    {
        var created = await OkJsonAsync(await doctor.PostAsync($"{Enc}/{encounterId}/nutrition-requests", new JsonObject
        { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId }));
        var id = (string)created["nutritionRequestId"]!;
        var revision = (int)(await OkJsonAsync(await doctor.SendAsync(HttpMethod.Put, $"{Nr}/{id}/draft", new JsonObject
        {
            ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedRevision"] = (int)created["revision"]!,
            ["purpose"] = "架空の依頼の目的：食事の量の見直し", ["requestedGuidance"] = "架空の指導してほしいこと", ["cautions"] = "架空の注意点",
        })))["revision"]!;
        var finalized = await OkJsonAsync(await doctor.PostAsync($"{Nr}/{id}/finalize", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedRevision"] = revision,
        }));
        return (id, (string)finalized["versionId"]!);
    }

    private static async Task AcceptNrAsync(Browser dietitian, string id, string patientId, string versionId) =>
        await OkJsonAsync(await dietitian.PostAsync($"{Nr}/{id}/accept", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["expectedVersionId"] = versionId,
        }));

    private static async Task CancelNrAsync(Browser doctor, string id, string patientId, string encounterId, string versionId) =>
        await OkJsonAsync(await doctor.PostAsync($"{Nr}/{id}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedVersionId"] = versionId,
            ["cause"] = "mixup", ["reason"] = "架空の取消の理由：受け付けた後に別の受診の依頼と分かった",
        }));

    // ---- 栄養指導の記録（nutrition-records.md 7.1・7.3） ----

    private async Task<string> AcceptedAtAsync(string encounterId) =>
        (await TextsAsync(Root.Database, """SELECT to_char(accepted_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"') FROM reception.encounter WHERE id = @e""",
            ("e", Guid.Parse(encounterId)))).Single();

    private static JsonObject NgSaveBody(string patientId, string encounterId, int revision, string clinicalAt, int? minutes, string? form, string subjective, string? reason = null,
        int versionNumber = 1)
    {
        var body = new JsonObject
        {
            ["patientId"] = patientId, ["encounterId"] = encounterId,
            ["versionNumber"] = versionNumber, ["attemptNumber"] = 1, ["expectedRevision"] = revision, ["clinicalAt"] = clinicalAt,
            ["guidanceMinutes"] = minutes, ["guidanceForm"] = form,
            ["subjective"] = subjective, ["objective"] = "架空の栄養指導の所見：体重 70.0kg", ["assessment"] = "架空の栄養指導の評価", ["plan"] = "架空の栄養指導の計画",
        };
        if (reason is not null) body["correctionReason"] = reason;
        return body;
    }

    private static async Task<(string Id, int Revision)> CreateNgAsync(Browser dietitian, string encounterId, string patientId, string? requestId)
    {
        var json = await OkJsonAsync(await dietitian.PostAsync($"{Enc}/{encounterId}/nutrition-records", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["nutritionRequestId"] = requestId,
        }));
        return ((string)json["recordId"]!, (int)json["revision"]!);
    }

    private static async Task<int> SaveNgAsync(Browser dietitian, string recordId, JsonObject body) =>
        (int)(await OkJsonAsync(await dietitian.SendAsync(HttpMethod.Put, $"{NRec}/{recordId}/draft", body)))["revision"]!;

    private static async Task<string> FinalizeNgAsync(Browser dietitian, string recordId, string patientId, string encounterId, int revision, int versionNumber = 1) =>
        (string)(await OkJsonAsync(await dietitian.PostAsync($"{NRec}/{recordId}/finalize", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId,
            ["versionNumber"] = versionNumber, ["attemptNumber"] = 1, ["expectedRevision"] = revision,
        })))["versionId"]!;

    private async Task<(string Id, string VersionId)> FinalizedNgAsync(Browser dietitian, string encounterId, string patientId, string? requestId, int minutes, string form, string subjective)
    {
        var (id, revision) = await CreateNgAsync(dietitian, encounterId, patientId, requestId);
        revision = await SaveNgAsync(dietitian, id, NgSaveBody(patientId, encounterId, revision, await AcceptedAtAsync(encounterId), minutes, form, subjective));
        return (id, await FinalizeNgAsync(dietitian, id, patientId, encounterId, revision));
    }

    private static async Task ReadNgAsync(Browser doctor, string recordId, string patientId, string versionId) =>
        await OkJsonAsync(await doctor.PostAsync($"{NRec}/{recordId}/reads", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["versionId"] = versionId,
        }));

    private async Task<NgScenario> SeedNgScenarioAsync(string code = "kakuu-01", string name = "架空第一クリニック", string marker = "", int slot = 0)
    {
        var s = await SeedScenarioAsync(code, name, marker, slot);
        var setup = s.Setup;
        var doc = s.Admin1; // 依頼する医師（管理者一。医師の職種も持つ）
        var (p1, p2) = (s.PatientIds[0], s.PatientIds[1]);

        var dietitian = await CreateStaffAsync(s.Tenant, $"test-user-{slot + 21:D2}", $"架空 栄養士{marker}", Role.Dietitian);
        var d = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await d.LoginAsync(dietitian.User, Clock.GetUtcNow())).StatusCode);

        // 同じ日の2件目以降の受付（理由つき。p2 は p4 と同一人物の疑いの印があるので、確かめた印を付ける）
        var eA = await CreateOkAsync(setup.Clerk, CreateBody(p1, setup, department: setup.Diabetes, visitKind: "return", sameDayReason: "別の診療科の受診（試験）"));
        var eB = await CreateOkAsync(setup.Clerk, CreateBody(p2, setup, department: setup.Diabetes, visitKind: "return", sameDayReason: "別の診療科の受診（試験）", acknowledged: true));

        // 依頼：4つとも受け付け、Q3・Q4 は受け付けた後に取り消す（記録より前）
        var (q1, q1v) = await FinalizedNrAsync(doc, eA, p1);
        await AcceptNrAsync(d, q1, p1, q1v);
        var (q2, q2v) = await FinalizedNrAsync(doc, eB, p2);
        await AcceptNrAsync(d, q2, p2, q2v);
        var (q3, q3v) = await FinalizedNrAsync(doc, eA, p1);
        await AcceptNrAsync(d, q3, p1, q3v);
        var (q4, q4v) = await FinalizedNrAsync(doc, eB, p2);
        await AcceptNrAsync(d, q4, p2, q4v);
        Clock.Advance(TimeSpan.FromSeconds(1));
        await CancelNrAsync(doc, q3, p1, eA, q3v);
        await CancelNrAsync(doc, q4, p2, eB, q4v);
        Clock.Advance(TimeSpan.FromSeconds(1));

        // G1：確定 → 版1を読む → 訂正（版2）→ 版2を読む（既読の版1・版2）
        var (g1, g1v1) = await FinalizedNgAsync(d, eA, p1, q1, 30, "individual", $"架空の栄養指導の聞き取り（版1）{marker}\n間食が多い");
        Clock.Advance(TimeSpan.FromSeconds(1));
        await ReadNgAsync(doc, g1, p1, g1v1);
        Clock.Advance(TimeSpan.FromSeconds(1));
        var correction = await OkJsonAsync(await d.PostAsync($"{NRec}/{g1}/corrections", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p1, ["encounterId"] = eA, ["baseVersionId"] = g1v1,
        }));
        var g1rev = await SaveNgAsync(d, g1, NgSaveBody(p1, eA, (int)correction["revision"]!, await AcceptedAtAsync(eA), 45, "individual", "架空の栄養指導の聞き取り（版2）", "架空の訂正の理由：時間の誤記", 2));
        var g1v2 = await FinalizeNgAsync(d, g1, p1, eA, g1rev, 2);
        Clock.Advance(TimeSpan.FromSeconds(1));
        await ReadNgAsync(doc, g1, p1, g1v2);

        // G2：確定 → 読む → 取消 → 取消を確かめる
        var (g2, g2v1) = await FinalizedNgAsync(d, eA, p1, q1, 20, "group", "架空の栄養指導の聞き取り（集団）");
        Clock.Advance(TimeSpan.FromSeconds(1));
        await ReadNgAsync(doc, g2, p1, g2v1);
        Clock.Advance(TimeSpan.FromSeconds(1));
        await OkJsonAsync(await d.PostAsync($"{NRec}/{g2}/void", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p1, ["encounterId"] = eA, ["versionId"] = g2v1, ["reason"] = "架空の取消の理由：別の患者の受付に書いた",
        }));
        Clock.Advance(TimeSpan.FromSeconds(1));
        await OkJsonAsync(await doc.PostAsync($"{NRec}/{g2}/void-acknowledgements", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p1 }));

        // G3（未読のまま）・G4（依頼なし）
        var (g3, g3v1) = await FinalizedNgAsync(d, eB, p2, q2, 30, "individual", "架空の栄養指導の聞き取り（未読）");
        var (g4, g4v1) = await FinalizedNgAsync(d, eB, p2, null, 30, "individual", "架空の栄養指導の聞き取り（依頼なし）");

        // G5：作って破棄。G6：保存だけの下書き
        var (g5, g5rev) = await CreateNgAsync(d, eA, p1, null);
        g5rev = await SaveNgAsync(d, g5, NgSaveBody(p1, eA, g5rev, await AcceptedAtAsync(eA), null, null, "架空の栄養指導の破棄する下書き"));
        Clock.Advance(TimeSpan.FromSeconds(1));
        await OkJsonAsync(await d.PostAsync($"{NRec}/{g5}/discard", new JsonObject
        {
            ["patientId"] = p1, ["encounterId"] = eA, ["versionNumber"] = 1, ["attemptNumber"] = 1, ["expectedRevision"] = g5rev, ["reason"] = "架空の理由：誤った受付で書き始めた",
        }));
        var (g6, g6rev) = await CreateNgAsync(d, eB, p2, q2);
        await SaveNgAsync(d, g6, NgSaveBody(p2, eB, g6rev, await AcceptedAtAsync(eB), 30, null, "架空の栄養指導の書きかけ"));

        // Q3 の取消を管理栄養士が確かめる
        Clock.Advance(TimeSpan.FromSeconds(1));
        await OkJsonAsync(await d.PostAsync($"{Nr}/{q3}/cancellation-acknowledgements", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p1 }));

        var p1Version = int.Parse((await TextsAsync(Root.Database, "SELECT max(version)::text FROM patients.demographics_version WHERE patient_id = @p", ("p", Guid.Parse(p1)))).Single(), CultureInfo.InvariantCulture);

        // 時点の職種の細工のため、管理栄養士が職種を持たなかった間を変更の履歴に作る（NX3。変更は管理者二）
        Clock.Advance(TimeSpan.FromMinutes(1));
        var gapStart = Clock.GetUtcNow();
        await PutRolesAsync(s.Admin2, dietitian.StaffId, "試験のため（管理栄養士の職種を外す）", Role.Clerk);
        Clock.Advance(TimeSpan.FromMinutes(1));
        await PutRolesAsync(s.Admin2, dietitian.StaffId, "試験のため（管理栄養士の職種を戻す）", Role.Dietitian);
        var roleGapAt = gapStart.AddSeconds(30).UtcDateTime.ToString(Ts, CultureInfo.InvariantCulture);

        return new NgScenario(s, dietitian, eA, eB, q1, q2, q3, q4, g1, g1v1, g1v2, g2, g2v1, g3, g3v1, g4, g4v1, g5, g6, p1Version, roleGapAt);
    }

    private static async Task<SortedDictionary<string, List<string>>> NgSnapshotAsync(TestDatabase db, Guid tenantId)
    {
        var result = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var table in Tables)
            result[table] = await TextsAsync(db, $"SELECT (to_jsonb(t) - 'tenant_id')::text FROM {table} t WHERE t.tenant_id = @t ORDER BY 1", ("t", tenantId));
        return result;
    }

    private static void AssertNgSnapshotsEqual(SortedDictionary<string, List<string>> expected, SortedDictionary<string, List<string>> actual, string because)
    {
        foreach (var (table, rows) in expected)
            Assert.True(rows.SequenceEqual(actual[table]), $"{because} 表 {table} の行が元と違う（元 {rows.Count} 行、取り込み先 {actual[table].Count} 行）");
    }

    // ======================= 1. 往復（NG-14 の前半） =======================

    [Fact]
    [Trait("Req", "M3-09")]
    [Trait("Req", "NG-14")]
    public async Task NG14_round_trip_keeps_nutrition_records_reads_void_acks_and_request_cancellation_acks_row_for_row_and_byte_for_byte()
    {
        var x = await SeedNgScenarioAsync();
        var db = Root.Database;
        var t = x.S.Tenant.Id;

        // 場面がそろったこと（依頼あり・なしの確定、訂正の版2、取消、破棄、開いた下書き、既読の版1・版2、取消の確かめ、依頼の取消の確かめ）
        Assert.Equal(6, await CountAsync(db, "SELECT count(*) FROM records.clinical_record WHERE tenant_id = @t AND record_type = 'nutrition_guidance'", ("t", t)));
        Assert.Equal(4, await CountAsync(db, "SELECT count(*) FROM records.clinical_record WHERE tenant_id = @t AND nutrition_request_id IS NOT NULL", ("t", t)));
        Assert.Equal(1, await CountAsync(db, "SELECT count(*) FROM records.record_version WHERE tenant_id = @t AND record_id = @r AND version_number = 2", ("t", t), ("r", Guid.Parse(x.G1))));
        Assert.Equal(3, await CountAsync(db, "SELECT count(*) FROM records.nutrition_record_read WHERE tenant_id = @t", ("t", t)));
        Assert.Equal(1, await CountAsync(db, "SELECT count(*) FROM records.nutrition_record_void_ack WHERE tenant_id = @t", ("t", t)));
        Assert.Equal(1, await CountAsync(db, "SELECT count(*) FROM orders.nutrition_request_cancellation_ack WHERE tenant_id = @t", ("t", t)));
        Assert.Equal(1, await CountAsync(db, "SELECT count(*) FROM records.record_draft_discard WHERE tenant_id = @t AND record_id = @r", ("t", t), ("r", Guid.Parse(x.G5))));

        var original = await NgSnapshotAsync(db, t);
        var originalAll = await SnapshotAsync(db, t);
        var (target, folder) = await RoundTripAsync(x.S.Tenant);

        // (1) 行の比較：記録の表と新しい3表、依頼の取消・受け付けのすべての列が元と同じ（範囲の全部も）
        AssertNgSnapshotsEqual(original, await NgSnapshotAsync(target.Database, t), "取り込み先");
        AssertSnapshotsEqual(originalAll, await SnapshotAsync(target.Database, t), "取り込み先（範囲の全部）");

        // (2) 目録：形の版22（はじめ版21で書いたが、#545 が先に版21を使ったので合わせた）の後、#911（処方の行の投与総量）が版23に、#546（問診）が版24に、#543（会計連携の検査・栄養指導の明細）が版25に、#949（検査結果への対応）が版26に、#541（処方箋の発行）が版27に、#547（記録のひな形）が版28に上げた（#911・#546・#543・#949・#547 の PR で合わせた）。
        // 新しい3つのファイルが項目の種類つきで files にあり、行の数が元と同じ。記録の新しい項目がファイルにある
        var manifest = ManifestOf(folder);
        Assert.Equal(41, (int?)manifest["formatVersion"]); // #1629（検査の依頼番号）で版41、#1635（診療科の版番号と変更の記録）で版40、#84 の実装C（職員を登録した人）で版39、#84 の実装B（申請と決定、承認）で版38、#550 の D（記録の版の印刷）で版37、#84（利用状態と変更の履歴）で版36、#550 の C（文書の印刷・交付・渡し方・設定）で版35、#550（文書と様式）で版34、#561（次回の目安による抽出の列）で版33、#557（台帳の登録の確かめと主担当の履歴）で版32、#609（患者の背景）で版31、#562（検査漏れの列）で版30、#949 で版26（検査結果への対応）、#541 で版27（処方箋の発行・交付・始末・出さないの記録）、#547 で版28（記録のひな形）、#535 で版29（O欄への引用）
        var listed = manifest["files"]!.AsArray().ToDictionary(f => (string)f!["path"]!, f => (string?)f!["itemType"]);
        foreach (var (file, itemType) in NewFiles)
        {
            Assert.True(listed.ContainsKey(file), $"目録の files に {file} がない");
            Assert.Equal(itemType, listed[file]);
            Assert.Equal(await CountAsync(db, $"SELECT count(*) FROM {itemType} WHERE tenant_id = @t", ("t", t)), RowsOf(folder, file).Count);
        }

        var g1Record = RowsOf(folder, RecordFile).Single(r => (string?)r["id"] == x.G1);
        Assert.Equal(x.Q1, (string?)g1Record["nutritionRequestId"]);
        Assert.Equal(x.Requester, (string?)g1Record["nutritionRequestedBy"]);
        var g1v2Row = RowsOf(folder, VersionFile).Single(r => (string?)r["id"] == x.G1V2);
        Assert.Equal((45, "individual"), ((int)g1v2Row["guidanceMinutes"]!, (string)g1v2Row["guidanceForm"]!));

        // (3) 書き出し直しのバイト一致
        var again = await ExportOkAsync(x.S.Tenant, target.Database);
        foreach (var file in new[] { RecordFile, DraftFile, VersionFile, VoidingFile, DiscardFile, ReadFile, VoidAckFile, NrCancellationAckFile })
            Assert.True(File.ReadAllBytes(Path.Combine(folder, file)).SequenceEqual(File.ReadAllBytes(Path.Combine(again, file))), $"{file} を書き出し直すと、バイト列が元の書き出しと違う");
    }

    [Fact]
    [Trait("Req", "M3-09")]
    [Trait("Req", "REQ-306-3")]
    [Trait("Req", "REQ-412-3")]
    public async Task NG14_round_trip_keeps_the_unread_list_the_worklist_the_request_lists_and_the_record_reads_and_the_requesting_physician_can_read_in_the_target()
    {
        var x = await SeedNgScenarioAsync();
        var adminUser = x.S.AdminStaff1.User; // 依頼した医師
        static string Normalize(string body) => WithoutServerNow(WithoutTrace(body));

        var paths = new List<string>
        {
            $"{NRec}/unread",                            // 未読の一覧（G3 が unread。G1 は読んだ版2、G2 は取消を確かめた）
            "/api/nutrition-worklist",                   // 管理栄養士の一覧（記録の状態、取消の印と取消の確かめ）
            $"{Enc}/{x.EA}/nutrition-requests",          // 医師の依頼の一覧（記録の要約と readStateForViewer）
            $"{Enc}/{x.EB}/nutrition-requests",
            $"{Enc}/{x.EA}/nutrition-records",           // 受付ごとの栄養指導の記録（7.2）
            $"{Enc}/{x.EB}/nutrition-records",
            $"/api/records/{x.G1}/versions",             // 版の一覧（current・superseded と依頼）
            $"/api/records/{x.G2}/versions",             // 取消した記録の版
        };
        var before = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in paths)
            before[path] = Normalize(await BodyOkAsync(x.S.Admin1, path));
        Assert.Contains(x.G3, before[$"{NRec}/unread"], StringComparison.Ordinal);
        Assert.DoesNotContain(x.G1, before[$"{NRec}/unread"], StringComparison.Ordinal);

        var (target, _) = await RoundTripAsync(x.S.Tenant);
        var (admin, _) = await ReissueAndLoginAsync(target, x.S.Tenant, adminUser.UserId, adminUser.DisplayName);
        foreach (var (path, body) in before)
            Assert.True(body == Normalize(await BodyOkAsync(admin, path)), $"{path} の本文が取り込み先で元と違う");

        // 状態の移り変わりが取り込み先で続く：依頼した医師が G3 を読むと未読の一覧から消える。読み終えた G1 の版1を読むと 409 version-not-latest
        await ReadNgAsync(admin, x.G3, x.P2, x.G3V1);
        Assert.DoesNotContain(x.G3, await BodyOkAsync(admin, $"{NRec}/unread"), StringComparison.Ordinal);
        using var stale = await admin.PostAsync($"{NRec}/{x.G1}/reads", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = x.P1, ["versionId"] = x.G1V1,
        });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("urn:zero:problem:version-not-latest", await stale.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "M3-09")]
    public async Task NG14_an_export_that_claims_version_21_but_carries_the_new_files_is_refused_and_writes_nothing()
    {
        // 版21以下を名乗りながら新しいファイルを持つ書き出しは、知らない項目の種類として拒む（tenant-export.md 23節の「古い版」、20.6）。
        // はじめ版20で書いたが、#545 が先に版21を使い、#538 は版22になったので、すぐ前の版21に合わせた（版20を名乗ると #545 の受付の設定のファイルでも拒まれ、
        // 栄養指導の記録のファイルで拒まれることを確かめなくなるため）
        var x = await SeedNgScenarioAsync();
        var folder = Clone(await ExportOkAsync(x.S.Tenant));
        // #546 が版24（問診）を足したので、問診のファイル（と #911 の版23の投与総量の項目）を先に外す（外さないと問診のファイルでも拒まれ、栄養指導の記録のファイルで拒まれることを確かめなくなる。#546 の PR で合わせた）
        Issue345FormatVersionTests.MakeVersion22(folder);
        RewriteManifest(folder, m => m["formatVersion"] = 21);
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, folder);

        Assert.True(exit != 0, $"版21を名乗る書き出しが拒まれなかった（出力：{output}）");
        await AssertNothingWrittenAsync(target, x.S.Tenant);
    }

    // ======================= 2. 細工を拒む（NG-14 の後半。10節の表の規則ごと） =======================

    [Theory]
    [Trait("Req", "M3-09")]
    [Trait("Req", "NG-14")]
    // (V) 値の形（Records）
    [InlineData("v1_nutrition_version_and_draft_minutes_601", "value.out_of_range|value.invalid")]
    [InlineData("v2_nutrition_version_and_draft_form_phone", "value.invalid")]
    [InlineData("v3_physician_soap_version_and_draft_with_minutes_and_form", "value.invalid|value.required")]
    [InlineData("v4_nutrition_version_and_draft_without_minutes", "value.required|value.invalid")]
    [InlineData("v5_physician_record_with_request_columns", "value.invalid|value.required")]
    [InlineData("v6_nutrition_record_with_only_the_request_and_no_requester", "value.invalid|value.required")]
    // 時点の職種（Records・Orders。NX3）
    [InlineData("r1_draft_discarded_while_the_dietitian_did_not_hold_the_role", "role.not_held_at_time")]
    [InlineData("r2_request_cancellation_acknowledged_while_the_dietitian_did_not_hold_the_role", "role.not_held_at_time")]
    // (O) 既読・取消の確かめ（Records）
    [InlineData("o1_read_by_a_physician_who_did_not_request", "records.nutrition_read_not_requester")]
    [InlineData("o2_void_acknowledgement_without_any_read", "records.nutrition_void_ack_without_read")]
    [InlineData("o3_read_before_the_version_was_finalized", "records.time_out_of_order")]
    [InlineData("o4_void_acknowledged_before_the_record_was_voided", "records.time_out_of_order")]
    [InlineData("o5_read_points_to_a_version_of_another_patients_record", "reference.missing|reference.patient_mismatch")]
    [InlineData("o6_version_minutes_differ_from_the_draft", "records.version_differs_from_draft")]
    // (A) モジュールをまたぐ（Orders が Records の公開の読みで照らす。NX2）
    [InlineData("a1_record_moved_to_another_patient_while_the_request_stays", "orders.nutrition_record_request_patient_mismatch")]
    [InlineData("a2_record_points_to_a_request_not_in_the_export", "orders.nutrition_record_request_missing")]
    [InlineData("a3_requester_is_not_the_author_of_the_request", "orders.nutrition_record_requester_mismatch")]
    [InlineData("a4_record_created_before_the_request_was_accepted", "orders.nutrition_record_before_acceptance")]
    // (O) 依頼（Orders）
    [InlineData("a5_live_record_on_a_cancelled_request", "orders.nutrition_request_cancelled_with_live_record")]
    [InlineData("c1_cancellation_acknowledgement_on_a_request_not_cancelled", "reference.missing")]
    [InlineData("c2_cancellation_acknowledged_before_the_cancellation", "orders.time_out_of_order")]
    public async Task NG14_import_refuses_each_tamper_for_the_intended_rule_and_writes_nothing(string tamper, string rule)
    {
        var x = await SeedNgScenarioAsync();
        var folder = await ExportOkAsync(x.S.Tenant);
        var target = await NewTargetAsync();
        var tampered = Clone(folder);
        var (files, values) = Tamper(tamper, x, tampered);

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.True(exit != 0, $"{tamper}：拒まれなかった");
        Assert.True(rule.Split('|').Any(r => output.Contains($"規則 {r} ", StringComparison.Ordinal)), $"{tamper}：規則 {rule} で拒まれなかった（出力：{output}）");
        Assert.True(files.Any(file => output.Contains(file, StringComparison.Ordinal)), $"{tamper}：ファイル {string.Join("・", files)} のどれも出ない（出力：{output}）");
        Assert.DoesNotContain("PostgresException", output, StringComparison.Ordinal); // DB の外部キー・CHECK・トリガーより先に、アプリの確かめが止める（20.8）
        await AssertNothingWrittenAsync(target, x.S.Tenant);
        AssertNoValues(output, x, values);
    }

    /// <summary>
    /// 日をまたぐ受付（#929）。p2 に、記録も依頼もない受付 eOld を足し、書き出しの中で eOld だけを1日前（受け付け・状態の変化の時刻と診療日をそろえて）にする。
    /// (1) ずらしただけの書き出しは取り込める（受付のファイルの規則に当たらない。細工が狙った規則まで届く前提）。
    /// (2) 依頼が前の日・記録が今日（正しい向き）は取り込める。(3) 依頼が今日・記録が前の日は orders.nutrition_record_before_request で拒み、何も書かない。
    /// </summary>
    [Fact]
    [Trait("Issue", "929")]
    [Trait("Req", "M3-09")]
    [Trait("Req", "NG-14")]
    public async Task NG14_import_refuses_a_record_of_an_earlier_day_than_its_requests_encounter_and_accepts_the_opposite_order()
    {
        var x = await SeedNgScenarioAsync();
        var setup = x.S.Setup;
        var eOld = await CreateOkAsync(setup.Clerk, CreateBody(x.P2, setup, visitKind: "return", sameDayReason: "別の用件の受診（試験）", acknowledged: true));
        var shifted = Clone(await ExportOkAsync(x.S.Tenant));
        Edit(shifted, "reception/encounter.ndjson", r => (string?)r["id"] == eOld, r =>
        {
            r["acceptedAt"] = Shift(r["acceptedAt"], -TimeSpan.TicksPerDay);
            r["serviceDate"] = DateOnly.ParseExact((string)r["serviceDate"]!, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        });
        Edit(shifted, "reception/encounter_status_change.ndjson", r => (string?)r["encounterId"] == eOld, r => r["changedAt"] = Shift(r["changedAt"], -TimeSpan.TicksPerDay));
        await ImportOkAsync(await NewTargetAsync(), shifted);

        // (2) 依頼 Q2 を前の日の受付に移す（Q2 の記録 G3・G6 は今日の受付 eB のまま）
        var requestEarlier = Clone(shifted);
        Edit(requestEarlier, "orders/nutrition_request.ndjson", r => (string?)r["id"] == x.Q2, r => r["encounterId"] = eOld);
        await ImportOkAsync(await NewTargetAsync(), requestEarlier);

        // (3) 記録 G3 を前の日の受付に移す（依頼 Q2 は今日の受付 eB のまま）。指導の日時も前の日にそろえる（受付の診療日の外だと記録の規則が先に止める）
        var recordEarlier = Clone(shifted);
        Edit(recordEarlier, RecordFile, r => (string?)r["id"] == x.G3, r => r["encounterId"] = eOld);
        foreach (var file in new[] { DraftFile, VersionFile })
            Edit(recordEarlier, file, r => (string?)r["recordId"] == x.G3, r => r["clinicalAt"] = Shift(r["clinicalAt"], -TimeSpan.TicksPerDay));
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, recordEarlier);

        Assert.True(exit != 0, "依頼の受付より前の日の受付の記録が拒まれなかった");
        Assert.True(output.Contains("規則 orders.nutrition_record_before_request ", StringComparison.Ordinal), $"狙った規則で拒まれなかった（出力：{output}）");
        Assert.Contains(RecordFile, output, StringComparison.Ordinal);
        Assert.DoesNotContain("PostgresException", output, StringComparison.Ordinal);
        await AssertNothingWrittenAsync(target, x.S.Tenant);
        AssertNoValues(output, x, [eOld]);
    }

    /// <summary>その医療機関の行（患者・記録・既読・取消の確かめ・依頼）が取り込み先になく、医療機関は有効でない。</summary>
    private static async Task AssertNothingWrittenAsync(TargetSite target, TestTenant tenant)
    {
        foreach (var table in Tables.Append("patients.patient").Append("orders.nutrition_request"))
            Assert.True(await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", tenant.Id)) == 0, $"{table} に行が入った");
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t AND status = 'active'", ("t", tenant.Id)));
    }

    /// <summary>拒んだときの出力に、氏名・記録と依頼の文字・場面の ID・細工で書き換えた値を出さない（20.8）。</summary>
    private static void AssertNoValues(string output, NgScenario x, IEnumerable<string> tampered)
    {
        foreach (var fragment in new[] { "太郎", "架空の栄養指導", "架空の依頼の目的", "架空の取消の理由", "架空の訂正の理由" })
            Assert.True(!output.Contains(fragment, StringComparison.Ordinal), $"出力に値が出た：{fragment}");
        var ids = new[]
        {
            x.EA, x.EB, x.Q1, x.Q2, x.Q3, x.Q4, x.G1, x.G1V1, x.G1V2, x.G2, x.G2V1, x.G3, x.G3V1, x.G4, x.G4V1, x.G5, x.G6,
            x.Dietitian.StaffId.ToString(), x.Requester, x.S.AdminStaff2.StaffId.ToString(),
        }.Concat(x.S.PatientIds).Concat(x.S.EncounterIds).Concat(x.S.RecordIds);
        foreach (var id in ids)
            Assert.True(!output.Contains(id, StringComparison.OrdinalIgnoreCase), $"出力に場面の ID が出た：{id}");
        foreach (var value in tampered.Where(v => v.Length >= 4))
            Assert.True(!output.Contains(value, StringComparison.Ordinal), $"出力に細工で書き換えた値が出た：{value}");
    }

    private static void Edit(string folder, string file, Func<JsonObject, bool> when, Action<JsonObject> edit) =>
        Rewrite(folder, file, rows =>
        {
            var hits = rows.Where(when).ToList();
            Assert.True(hits.Count > 0, $"{file} に細工の対象の行がない");
            foreach (var r in hits) edit(r);
            return rows;
        });

    private static string Shift(JsonNode? timestamp, long ticks) =>
        DateTime.ParseExact((string)timestamp!, Ts, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal).AddTicks(ticks).ToString(Ts, CultureInfo.InvariantCulture);

    /// <summary>細工を当て、(報告されるファイルの候補, 出力に出てはならない書き換えた値) を返す。</summary>
    private static (string[] Files, string[] Values) Tamper(string tamper, NgScenario x, string f)
    {
        static bool OfRecord(JsonObject r, string recordId) => (string?)r["recordId"] == recordId;
        var physicianRecord = x.S.RecordIds[1]; // 医師の SOAP（p1 の会計待ちの受付。確定した版1つ）
        var otherPhysician = x.S.AdminStaff2.StaffId.ToString(); // 医師の職種も持つが、依頼した医師ではない

        switch (tamper)
        {
            case "v1_nutrition_version_and_draft_minutes_601":
                // 版と下書きの両方に同じ値を入れる（下書きとの食い違いでなく、値の形で拒まれる）
                Edit(f, VersionFile, r => (string?)r["id"] == x.G4V1, r => r["guidanceMinutes"] = 601);
                Edit(f, DraftFile, r => OfRecord(r, x.G4), r => r["guidanceMinutes"] = 601);
                return ([VersionFile, DraftFile], []);
            case "v2_nutrition_version_and_draft_form_phone":
                Edit(f, VersionFile, r => (string?)r["id"] == x.G4V1, r => r["guidanceForm"] = "phone");
                Edit(f, DraftFile, r => OfRecord(r, x.G4), r => r["guidanceForm"] = "phone");
                return ([VersionFile, DraftFile], []);
            case "v3_physician_soap_version_and_draft_with_minutes_and_form":
                // 医師の SOAP の版と下書きに時間・形を入れた（DB のトリガー ZR002 でも止まるが、アプリが先に止める）
                Edit(f, VersionFile, r => OfRecord(r, physicianRecord), r => { r["guidanceMinutes"] = 30; r["guidanceForm"] = "individual"; });
                Edit(f, DraftFile, r => OfRecord(r, physicianRecord), r => { r["guidanceMinutes"] = 30; r["guidanceForm"] = "individual"; });
                return ([VersionFile, DraftFile], []);
            case "v4_nutrition_version_and_draft_without_minutes":
                // 栄養指導の確定した版に時間がない（下書きもそろえて空にする。下書きは空でよいので、版の値の形で拒まれる）
                Edit(f, VersionFile, r => (string?)r["id"] == x.G4V1, r => r["guidanceMinutes"] = null);
                Edit(f, DraftFile, r => OfRecord(r, x.G4), r => r["guidanceMinutes"] = null);
                return ([VersionFile, DraftFile], []);
            case "v5_physician_record_with_request_columns":
                // 医師の SOAP に依頼の2列を入れた（依頼の列は栄養指導の記録だけ。DB の CHECK でも止まる）
                Edit(f, RecordFile, r => (string?)r["id"] == physicianRecord, r => { r["nutritionRequestId"] = x.Q1; r["nutritionRequestedBy"] = x.Requester; });
                return ([RecordFile], []);
            case "v6_nutrition_record_with_only_the_request_and_no_requester":
                // 依頼の2列の片方だけ（依頼はあるが依頼した医師がない。G3 は既読がない）
                Edit(f, RecordFile, r => (string?)r["id"] == x.G3, r => r["nutritionRequestedBy"] = null);
                return ([RecordFile], []);

            case "r1_draft_discarded_while_the_dietitian_did_not_hold_the_role":
                // G5 の下書きの破棄を、管理栄養士が職種を持たなかった間にした（破棄は葉の行なので、ほかの時刻の順は崩れない）
                Edit(f, DiscardFile, r => OfRecord(r, x.G5), r => r["discardedAt"] = x.RoleGapAt);
                return ([DiscardFile], []);
            case "r2_request_cancellation_acknowledged_while_the_dietitian_did_not_hold_the_role":
                Edit(f, NrCancellationAckFile, r => (string?)r["nutritionRequestId"] == x.Q3, r => r["ackedAt"] = x.RoleGapAt);
                return ([NrCancellationAckFile], []);

            case "o1_read_by_a_physician_who_did_not_request":
                // G1 の既読（版1・版2）を、依頼していない医師が読んだことにした（DB の外部キー (記録, 依頼した医師) でも止まる）
                Edit(f, ReadFile, r => OfRecord(r, x.G1), r => r["readBy"] = otherPhysician);
                return ([ReadFile], []);
            case "o2_void_acknowledgement_without_any_read":
                // G2 の既読の行を除き、取消の確かめだけを残した（読む前に取消された記録には知らせを出さない。6.6）
                Rewrite(f, ReadFile, rows => rows.Where(r => !OfRecord(r, x.G2)).ToList());
                return ([VoidAckFile, ReadFile], []);
            case "o3_read_before_the_version_was_finalized":
                {
                    var finalized = RowsOf(f, VersionFile).Single(r => (string?)r["id"] == x.G2V1)["finalizedAt"];
                    Edit(f, ReadFile, r => OfRecord(r, x.G2), r => r["readAt"] = Shift(finalized, -10));
                    return ([ReadFile], []);
                }

            case "o4_void_acknowledged_before_the_record_was_voided":
                {
                    var voided = RowsOf(f, VoidingFile).Single(r => OfRecord(r, x.G2))["voidedAt"];
                    Edit(f, VoidAckFile, r => OfRecord(r, x.G2), r => r["ackedAt"] = Shift(voided, -10));
                    return ([VoidAckFile], []);
                }

            case "o5_read_points_to_a_version_of_another_patients_record":
                // G1 の版1の既読が、別の患者（p2）の記録 G3 の版（同じ版の番号1）を指す
                Edit(f, ReadFile, r => (string?)r["versionId"] == x.G1V1, r => r["versionId"] = x.G3V1);
                return ([ReadFile], []);
            case "o6_version_minutes_differ_from_the_draft":
                // G4 の確定した版の時間を、下書きの値（30）と違う値（範囲の中）にした
                Edit(f, VersionFile, r => (string?)r["id"] == x.G4V1, r => r["guidanceMinutes"] = 45);
                return ([VersionFile, DraftFile], []); // 下書きの finalizedVersionId の行で報告される（Issue733 の no5 と同じく両方を候補にする）

            case "a1_record_moved_to_another_patient_while_the_request_stays":
                // G3（p2 の受付 eB、依頼 Q2 は p2）を、記録・下書き・版の患者もそろえて p1 の受付 eA に移した。依頼 Q2 は p2 のまま（NX4。10節の細工の試験）
                Edit(f, RecordFile, r => (string?)r["id"] == x.G3, r => { r["patientId"] = x.P1; r["encounterId"] = x.EA; });
                Edit(f, DraftFile, r => OfRecord(r, x.G3), r => r["patientId"] = x.P1);
                Edit(f, VersionFile, r => OfRecord(r, x.G3), r => { r["patientId"] = x.P1; r["patientDemographicsVersion"] = x.P1DemographicsVersion; });
                return ([RecordFile], []);
            case "a2_record_points_to_a_request_not_in_the_export":
                {
                    var unknown = Guid.NewGuid().ToString();
                    Edit(f, RecordFile, r => (string?)r["id"] == x.G3, r => r["nutritionRequestId"] = unknown);
                    return ([RecordFile], [unknown]);
                }

            case "a3_requester_is_not_the_author_of_the_request":
                // G3（既読なし）の依頼した医師を、依頼の作成者でない医師にした
                Edit(f, RecordFile, r => (string?)r["id"] == x.G3, r => r["nutritionRequestedBy"] = otherPhysician);
                return ([RecordFile], []);
            case "a4_record_created_before_the_request_was_accepted":
                {
                    var accepted = RowsOf(f, NrAcceptanceFile).Single(r => (string?)r["nutritionRequestId"] == x.Q2)["acceptedAt"];
                    Edit(f, RecordFile, r => (string?)r["id"] == x.G3, r => r["createdAt"] = Shift(accepted, -10));
                    return ([RecordFile], []);
                }

            case "a5_live_record_on_a_cancelled_request":
                // G3（確定、生きている）を、受け付けた後に取り消した同じ患者・同じ医師の依頼 Q4 に結び付けた（受け付けは G3 の作成より前）
                Edit(f, RecordFile, r => (string?)r["id"] == x.G3, r => r["nutritionRequestId"] = x.Q4);
                return ([RecordFile, NrCancellationFile, "orders/nutrition_request.ndjson"], []); // Orders の規則なので、取り消した依頼の行で報告される
            case "c1_cancellation_acknowledgement_on_a_request_not_cancelled":
                // Q3 の取消の確かめが、取り消していない同じ患者の依頼 Q1 を指す（DB の外部キー（取消）でも止まる）
                Edit(f, NrCancellationAckFile, r => (string?)r["nutritionRequestId"] == x.Q3, r => r["nutritionRequestId"] = x.Q1);
                return ([NrCancellationAckFile], []);
            case "c2_cancellation_acknowledged_before_the_cancellation":
                {
                    var cancelled = RowsOf(f, NrCancellationFile).Single(r => (string?)r["nutritionRequestId"] == x.Q3)["cancelledAt"];
                    Edit(f, NrCancellationAckFile, r => (string?)r["nutritionRequestId"] == x.Q3, r => r["ackedAt"] = Shift(cancelled, -10));
                    return ([NrCancellationAckFile], []);
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(tamper), tamper, null);
        }
    }
}
