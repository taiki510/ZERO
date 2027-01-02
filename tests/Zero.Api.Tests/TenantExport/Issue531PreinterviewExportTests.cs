using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 予診と測定の項目の書き出し・取り込み（#531、PI-17。docs/specs/preinterview.md 14節・11.1、tenant-export.md 18節）。
/// PR #593 のレビュー（臨床安全・セキュリティ・コードの必須）を受けて、実装と同じPRで開発担当が書いた（先行する受入テストはない）。
/// 6つの表と、予診済みを通った受付の遷移（予診済み → 診察終了、予診済み → 診察中 → 診察終了、予診済み → 取消（予診を取消した後））が往復して元と同じになることと、
/// 14節の表の細工（pi-a〜pi-g と、取消した受付の生きている予診・取消した職員）を、何も書かずに拒むことを確かめる。危険事象は HZ-135。
/// 出てくる患者・職員・値はすべて架空。
/// </summary>
[Trait("Issue", "531")]
public sealed class Issue531PreinterviewExportTests : TenantExportTestBase
{
    private const string Admin = "/api/admin/measurement-items";
    private const string Pre = "/api/preinterviews";
    private const string PreinterviewFile = "records/preinterview.ndjson";
    private const string VersionFile = "records/preinterview_version.ndjson";
    private const string MeasurementFile = "records/preinterview_measurement.ndjson";
    private const string VoidingFile = "records/preinterview_voiding.ndjson";
    private const string StatusChangeFile = "reception/encounter_status_change.ndjson";

    private static readonly string[] PreinterviewTables =
    [
        "records.measurement_item", "records.measurement_item_change", "records.preinterview", "records.preinterview_version",
        "records.preinterview_measurement", "records.preinterview_voiding",
    ];

    /// <summary>場面の中の ID（細工の試験が読む）。</summary>
    private sealed record PiScenario(
        TestTenant Tenant, string P1, string P2, string EncounterA, string EncounterB, string EncounterC,
        string PreA, string PreAVersion1, string PreAVersion2, string PreB, string PreBVersion1, string PreDietitian, string PreC,
        Guid NurseStaff, Guid PhysicianStaff, Guid ClerkStaff);

    private static JsonObject M(string itemId, string unit, string value, bool confirm = false) =>
        new() { ["itemId"] = itemId, ["unit"] = unit, ["value"] = JsonNode.Parse(value), ["confirmOutOfRange"] = confirm };

    private static JsonObject Body(string patientId, DateTimeOffset measuredAt, string? interview, params JsonObject[] measurements)
    {
        var body = new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = patientId,
            ["measuredAt"] = measuredAt.ToString("O", CultureInfo.InvariantCulture),
            ["measurements"] = new JsonArray([.. measurements]),
        };
        if (interview is not null) body["interview"] = interview;
        return body;
    }

    private static async Task<JsonNode> OkAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.Created)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{response.RequestMessage?.RequestUri}：{(int)response.StatusCode} {text}");
        return JsonNode.Parse(text)!;
    }

    /// <summary>
    /// 場面：管理者が標準の項目を入れ、体温に範囲を付け（変更の履歴 updated）、独自の項目を作る（created）。
    /// 受付A（P1）：看護師が予診（血圧・脈拍・体重・聞き取り）→ 予診済み、看護師が訂正（版2）、医師が診察を始めて記録を確定（予診済み → 診察中 → 診察終了）。
    /// 受付B（P2）：看護師が範囲の外の体温を確かめて予診 → 予診済み、管理栄養士が身長・体重だけの予診、医師が記録を確定（予診済み → 診察終了）。
    /// 受付C（P2 の同じ日の2件目）：看護師が予診 → 予診済み、取消して、受付を取消（予診済み → 取消）。
    /// 2つ目の医療機関を作るときは、slot で職員の利用者IDをずらし（利用者IDは医療機関をまたいで一意）、marker を聞き取り・理由の文に足す（分離の試験が探す目印）。
    /// </summary>
    private async Task<PiScenario> SeedAsync(string code = "kakuu-01", string name = "架空第一クリニック", int slot = 0, string marker = "")
    {
        var s = slot == 0 ? await SetUpReceptionAsync(code, name) : await SetUpReceptionAtAsync(code, name, slot);
        var (nurse, nurseStaff) = await LoginStaffAsync(s.Tenant, $"test-user-{slot + 21:D2}", "架空 看護一", Role.Nurse);
        var (dietitian, _) = await LoginStaffAsync(s.Tenant, $"test-user-{slot + 31:D2}", "架空 栄養一", Role.Dietitian);
        var (admin, _) = await LoginStaffAsync(s.Tenant, $"test-user-{slot + 91:D2}", "架空 管理一", Role.Admin);

        var standard = await OkAsync(await admin.PostAsync($"{Admin}/standard", new JsonObject()), HttpStatusCode.OK);
        var item = standard["items"]!.AsArray().ToDictionary(i => (string)i!["standardKind"]!, i => (string)i!["itemId"]!);
        await OkAsync(await admin.SendAsync(HttpMethod.Put, $"{Admin}/{item["body_temperature"]}", new JsonObject
        {
            ["name"] = "体温", ["displayOrder"] = 40, ["active"] = true, ["rangeLow"] = JsonNode.Parse("34.0"), ["rangeHigh"] = JsonNode.Parse("42.0"), ["expectedRevision"] = 1,
        }), HttpStatusCode.OK);
        var custom = await OkAsync(await admin.PostAsync(Admin, new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["code"] = "blood_glucose", ["name"] = "血糖（簡易）", ["unit"] = "mg/dL", ["decimalPlaces"] = 0, ["displayOrder"] = 90,
        }));
        var glucose = (string)custom["itemId"]!;

        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));

        // 受付A
        var eA = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        var atA = (await GetEncounterAsync(s.Clerk, eA))["acceptedAt"]!.GetValue<DateTimeOffset>();
        var preA = await OkAsync(await nurse.PostAsync($"{Enc}/{eA}/preinterviews", Body(p1.Id, atA, "低血糖の症状はなし。食事は間食が増えた" + marker,
            M(item["systolic_bp"], "mm[Hg]", "138"), M(item["diastolic_bp"], "mm[Hg]", "82"), M(item["pulse_rate"], "/min", "72"),
            M(item["body_weight"], "kg", "58.4"), M(glucose, "mg/dL", "126"))));
        var correction = Body(p1.Id, atA, "低血糖の症状はなし" + marker, M(item["systolic_bp"], "mm[Hg]", "136"), M(item["diastolic_bp"], "mm[Hg]", "80"),
            M(item["body_weight"], "kg", "58.4"));
        correction["encounterId"] = eA;
        correction["expectedVersionNumber"] = 1;
        correction["reason"] = "血圧を測り直した（試験の理由）" + marker;
        var corrected = await OkAsync(await nurse.PostAsync($"{Pre}/{preA["preinterviewId"]}/corrections", correction), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.OK, (await StartAsync(s.Physician, eA, p1.Id)).StatusCode);
        await FinalizeRecordAsync(s, p1.Id, eA);

        // 受付B
        var eB = await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s));
        var atB = (await GetEncounterAsync(s.Clerk, eB))["acceptedAt"]!.GetValue<DateTimeOffset>();
        var preB = await OkAsync(await nurse.PostAsync($"{Enc}/{eB}/preinterviews", Body(p2.Id, atB, marker.Length == 0 ? null : "体温を測り直した" + marker,
            M(item["body_temperature"], "Cel", "43.0", confirm: true), M(item["spo2"], "%", "97"))));
        var preDietitian = await OkAsync(await dietitian.PostAsync($"{Enc}/{eB}/preinterviews", Body(p2.Id, atB, null,
            M(item["body_height"], "cm", "160.0"), M(item["body_weight"], "kg", "61.2"))));
        await FinalizeRecordAsync(s, p2.Id, eB);

        // 受付C
        var eC = await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s, department: s.Diabetes, visitKind: "return", sameDayReason: "別の診療科の受診（試験）"));
        var atC = (await GetEncounterAsync(s.Clerk, eC))["acceptedAt"]!.GetValue<DateTimeOffset>();
        var preC = await OkAsync(await nurse.PostAsync($"{Enc}/{eC}/preinterviews", Body(p2.Id, atC, "受付を誤った（試験）" + marker, M(item["pulse_rate"], "/min", "80"))));
        await OkAsync(await nurse.PostAsync($"{Pre}/{preC["preinterviewId"]}/void", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p2.Id, ["encounterId"] = eC, ["expectedVersionNumber"] = 1, ["reason"] = "受付を誤った（試験の理由）" + marker,
        }), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, eC, p2.Id, "患者の都合（試験）")).StatusCode);

        return new PiScenario(s.Tenant, p1.Id, p2.Id, eA, eB, eC,
            (string)preA["preinterviewId"]!, (string)preA["versionId"]!, (string)corrected["versionId"]!,
            (string)preB["preinterviewId"]!, (string)preB["versionId"]!, (string)preDietitian["preinterviewId"]!, (string)preC["preinterviewId"]!,
            nurseStaff.StaffId, s.PhysicianStaff.StaffId, s.ClerkStaffId);
    }

    /// <summary>SetUpReceptionAsync と同じ準備を、職員の利用者IDを slot だけずらして行う（2つ目の医療機関）。</summary>
    private async Task<Setup> SetUpReceptionAtAsync(string code, string name, int slot)
    {
        var tenant = await CreateTenantAsync(code, name);
        var (clerk, clerkStaff) = await LoginStaffAsync(tenant, $"test-user-{slot + 1:D2}", "架空 事務一", Role.Clerk);
        var staff = await CreateStaffAsync(tenant, $"test-user-{slot + 11:D2}", "架空 医師一", Role.Physician);
        var physician = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await physician.LoginAsync(staff.User, Clock.GetUtcNow())).StatusCode);
        var internalId = await SeedDepartmentAsync(tenant, "01", "内科", 1);
        var diabetesId = await SeedDepartmentAsync(tenant, "03", "糖尿病内科", 2);
        return new Setup(tenant, clerk, physician, staff, internalId, diabetesId, clerkStaff.StaffId);
    }

    private static async Task FinalizeRecordAsync(Setup s, string patientId, string encounterId)
    {
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, encounterId, patientId);
        revision = await SaveOkAsync(s.Physician, recordId, patientId, encounterId, revision, "架空の訴え", "架空の所見", "架空の評価", "架空の計画");
        using var finalized = await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision);
        Assert.Equal(HttpStatusCode.OK, finalized.StatusCode);
    }

    /// <summary>予診の6表と、受付の遷移・いまの状態（その医療機関の全行、全部の列）。</summary>
    private static async Task<SortedDictionary<string, List<string>>> PreinterviewSnapshotAsync(TestDatabase db, Guid tenantId)
    {
        var result = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var table in PreinterviewTables.Append("reception.encounter_status_change").Append("reception.encounter_state"))
        {
            result[table] = await TextsAsync(db, $"SELECT (to_jsonb(t) - 'tenant_id')::text FROM {table} t WHERE t.tenant_id = @t ORDER BY 1", ("t", tenantId));
        }

        return result;
    }

    // ======================= 往復 =======================

    [Fact]
    [Trait("Req", "PI-17")]
    [Trait("Hazard", "HZ-135")]
    public async Task PI17_preinterviews_measurement_items_and_pre_examined_transitions_round_trip_unchanged()
    {
        var sc = await SeedAsync();
        var before = await PreinterviewSnapshotAsync(Root.Database, sc.Tenant.Id);
        // 場面に、6表のすべての行と、予診済みを通った3つの道がある（場面の作り方の誤りを先に落とす）
        foreach (var table in PreinterviewTables) Assert.True(before[table].Count > 0, $"場面に {table} の行がない");
        var paths = await TextsAsync(Root.Database, """
            SELECT string_agg(to_status, '>' ORDER BY sequence) FROM reception.encounter_status_change WHERE tenant_id = @t GROUP BY encounter_id ORDER BY 1
            """, ("t", sc.Tenant.Id));
        Assert.Equal(["accepted>pre_examined>cancelled", "accepted>pre_examined>examination_finished", "accepted>pre_examined>in_examination>examination_finished"], paths);
        Assert.Equal(1, await CountAsync(Root.Database, "SELECT count(*) FROM records.preinterview_measurement WHERE tenant_id = @t AND out_of_range_confirmed", ("t", sc.Tenant.Id)));
        Assert.Equal(1, await CountAsync(Root.Database, "SELECT count(*) FROM records.preinterview_version WHERE tenant_id = @t AND recorded_profession = 'dietitian'", ("t", sc.Tenant.Id)));

        var (target, folder) = await RoundTripAsync(sc.Tenant);

        AssertSnapshotsEqual(before, await PreinterviewSnapshotAsync(target.Database, sc.Tenant.Id), "予診の往復：");
        Assert.Equal(41, (int?)ManifestOf(folder)["formatVersion"]); // #1629（検査の依頼番号）で版41、#1635（診療科の版番号と変更の記録）で版40、#84 の実装C（職員を登録した人）で版39、#84 の実装B（申請と決定、承認）で版38、#550 の D（記録の版の印刷）で版37、#84（利用状態と変更の履歴）で版36、#550 の C（文書の印刷・交付・渡し方・設定）で版35、#550（文書と様式）で版34、#561（次回の目安による抽出の列）で版33、#557（台帳の登録の確かめと主担当の履歴）で版32、#609（患者の背景）で版31、#562（検査漏れの列）で版30、#535 で版29（O欄への引用）、#547 で版28（記録のひな形）、#541 で版27（処方箋の発行・交付・始末・出さないの記録）、#949 で版26（検査結果への対応）、#543 で版25（会計連携の検査・栄養指導の明細）、#546 で版24（問診）、#911 で版23（処方の行の投与総量）、#538 で版22（栄養指導の記録）、#545 で版21（手での戻しと受付の設定）、#910 で版20（医療機関の届け出た情報）、#539 で版19（次回の目安）、#534 で版18（検査結果の訂正・確認）、#470 で版17（病名の取消）、#733 で版16（検査）、#548 で版15（記録の追記）、#530 で版14（受付の保険の選択と資格確認）。#560 で版11（継続管理）、#540 で版12（処方の取消）、#612 で版13（保険）に上げた
        // 値は numeric(8,2) の文字列（小数点以下2桁）で書き、丸めない
        Assert.Contains(RowsOf(folder, MeasurementFile), r => (string?)r["value"] == "58.40" && (string?)r["unit"] == "kg");
        Assert.Contains(RowsOf(folder, MeasurementFile), r => (string?)r["value"] == "43.00" && (string?)r["rangeHigh"] == "42.00" && (bool?)r["outOfRangeConfirmed"] == true);
    }

    [Fact]
    [Trait("Req", "PI-17")]
    public async Task PI17_every_column_of_the_six_preinterview_tables_is_written_to_the_export()
    {
        // 表に列が足されたのに書き出しに入れ忘れたことを見つける（TenantExportRoundTripTests の 7.1 (2) と同じ形。予診の表は古い版の試験の場面に入れないので、ここで見る）
        var sc = await SeedAsync();
        var folder = await ExportOkAsync(sc.Tenant);
        foreach (var table in PreinterviewTables)
        {
            var parts = table.Split('.');
            var columns = await TextsAsync(Root.Database, "SELECT column_name FROM information_schema.columns WHERE table_schema = @s AND table_name = @n", ("s", parts[0]), ("n", parts[1]));
            var row = RowsOf(folder, $"records/{parts[1]}.ndjson").First();
            var exported = row.Select(p => System.Text.RegularExpressions.Regex.Replace(p.Key, "([A-Z])", m => "_" + m.Value.ToLowerInvariant())).ToList();
            var unassigned = columns.Where(c => c != "tenant_id" && !exported.Contains(c)).ToList();
            Assert.True(unassigned.Count == 0, $"{table} の列 {string.Join(",", unassigned)} が書き出しにない");
            Assert.DoesNotContain("tenant_id", exported);
        }
    }

    // ======================= 医療機関の分離 =======================

    [Fact]
    [Trait("Req", "PI-17")]
    [Trait("Req", "#274-8.1")]
    [Trait("Hazard", "HZ-135")]
    public async Task PI17_export_of_tenant_a_contains_no_preinterview_row_or_interview_text_of_tenant_b()
    {
        // 予診の6表は TenantExportRoundTripTests の共通の場面（SeedScenarioAsync）に入っていないので、書き出しの SQL の tenant 条件をここで確かめる（PR #593 のセキュリティ S4）
        var a = await SeedAsync();
        var b = await SeedAsync("kakuu-02", "架空第二クリニック", slot: 5, marker: MarkerB);
        foreach (var table in PreinterviewTables)
        {
            Assert.True(await CountAsync(Root.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", a.Tenant.Id)) > 0, $"A に {table} の行がない");
            Assert.True(await CountAsync(Root.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", b.Tenant.Id)) > 0, $"B に {table} の行がない");
        }

        Assert.True(await CountAsync(Root.Database, "SELECT count(*) FROM records.preinterview_version WHERE tenant_id = @t AND interview LIKE '%' || @m || '%'", ("t", b.Tenant.Id), ("m", MarkerB)) > 0, "B の聞き取りに目印がない");

        var folder = await ExportOkAsync(a.Tenant);
        var raw = RawOf(folder);

        Assert.DoesNotContain(MarkerB, raw, StringComparison.Ordinal);
        Assert.DoesNotContain(b.Tenant.Id.ToString(), raw, StringComparison.Ordinal);
        // B の6表の行にある UUID（行の id・予診・版・項目・患者・受付・職員）が、どのファイルの生のバイト列にも出ない
        var bIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var table in PreinterviewTables)
        {
            var values = await TextsAsync(Root.Database, $"SELECT j.value FROM {table} t, jsonb_each_text(to_jsonb(t) - 'tenant_id') j WHERE t.tenant_id = @t AND j.value IS NOT NULL", ("t", b.Tenant.Id));
            bIds.UnionWith(values.Where(v => Guid.TryParse(v, out _)));
        }

        Assert.NotEmpty(bIds);
        foreach (var id in bIds) Assert.DoesNotContain(id, raw, StringComparison.Ordinal);

        // A の行はそろって出ている（空の書き出しで通ってしまわないように）
        foreach (var table in PreinterviewTables)
        {
            var file = $"records/{table.Split('.')[1]}.ndjson";
            Assert.Equal(await CountAsync(Root.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", a.Tenant.Id)), RowsOf(folder, file).Count);
        }
    }

    // ======================= 細工の拒否（14節の表。件数とハッシュ値は書き直して目録の確かめを通す） =======================

    private async Task AssertRefusedAsync(PiScenario sc, string folder, string rule)
    {
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit != 0, $"細工した書き出しを受け入れた（規則 {rule}）：{output}");
        Assert.Contains(rule, output, StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM reception.encounter WHERE tenant_id = @t", ("t", sc.Tenant.Id)));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM records.preinterview WHERE tenant_id = @t", ("t", sc.Tenant.Id)));
    }

    private static void Set(string folder, string file, Func<JsonObject, bool> where, string field, JsonNode? value) =>
        Rewrite(folder, file, rows =>
        {
            foreach (var row in rows.Where(where)) row[field] = value?.DeepClone();
            return rows;
        });

    private static Func<JsonObject, bool> Is(string field, string value) => r => (string?)r[field] == value;

    [Fact]
    [Trait("Req", "PI-17")]
    [Trait("Hazard", "HZ-135")]
    public async Task PI17_pi_a_preinterview_moved_to_another_patient_of_the_same_tenant_is_refused()
    {
        var sc = await SeedAsync();
        var folder = Clone(await ExportOkAsync(sc.Tenant));
        // 予診A（P1 の受付A）の患者を P2 にする。版・測定値の患者もそろえて書き換え、DB の外部キーを通す（受付は元の患者のまま）
        var versionIds = RowsOf(folder, VersionFile).Where(Is("preinterviewId", sc.PreA)).Select(r => (string)r["id"]!).ToHashSet();
        Set(folder, PreinterviewFile, Is("id", sc.PreA), "patientId", sc.P2);
        Set(folder, VersionFile, Is("preinterviewId", sc.PreA), "patientId", sc.P2);
        Set(folder, MeasurementFile, r => versionIds.Contains((string)r["versionId"]!), "patientId", sc.P2);
        await AssertRefusedAsync(sc, folder, "reference.patient_mismatch");
    }

    [Fact]
    [Trait("Req", "PI-17")]
    public async Task PI17_pi_b_measured_at_on_another_day_than_the_service_date_is_refused()
    {
        var sc = await SeedAsync();
        var folder = Clone(await ExportOkAsync(sc.Tenant));
        var measured = RowsOf(folder, VersionFile).First(Is("id", sc.PreAVersion1))["measuredAt"]!.GetValue<string>();
        var nextDay = DateTime.Parse(measured, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal).AddDays(1);
        Set(folder, VersionFile, Is("id", sc.PreAVersion1), "measuredAt", nextDay.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture));
        await AssertRefusedAsync(sc, folder, "records.preinterview_measured_at_outside_service_date");
    }

    [Theory]
    [Trait("Req", "PI-17")]
    [InlineData("created")]
    [InlineData("voided")]
    public async Task PI17_pi_c_staff_not_in_the_export_is_refused(string which)
    {
        var sc = await SeedAsync();
        var folder = Clone(await ExportOkAsync(sc.Tenant));
        var ghost = Guid.NewGuid().ToString();
        if (which == "created")
        {
            // 予診の作成者・版の書き手・遷移の職員をそろえて、書き出しにない職員にする（書き手の一致の確かめを通し、職員の実在で拒ませる）
            Set(folder, PreinterviewFile, Is("id", sc.PreA), "createdBy", ghost);
            Set(folder, VersionFile, Is("preinterviewId", sc.PreA), "recordedBy", ghost);
        }
        else
        {
            Set(folder, PreinterviewFile, Is("id", sc.PreC), "createdBy", ghost);
            Set(folder, VersionFile, Is("preinterviewId", sc.PreC), "recordedBy", ghost);
            Set(folder, VoidingFile, Is("preinterviewId", sc.PreC), "voidedBy", ghost);
        }

        await AssertRefusedAsync(sc, folder, "reference.missing");
    }

    [Fact]
    [Trait("Req", "PI-17")]
    public async Task PI17_pi_d_recorded_by_staff_without_a_preinterview_role_at_the_time_is_refused()
    {
        var sc = await SeedAsync();
        var folder = Clone(await ExportOkAsync(sc.Tenant));
        var clerk = sc.ClerkStaff.ToString();
        Set(folder, PreinterviewFile, Is("id", sc.PreB), "createdBy", clerk);
        Set(folder, VersionFile, Is("preinterviewId", sc.PreB), "recordedBy", clerk);
        await AssertRefusedAsync(sc, folder, "role.not_held_at_time");
    }

    [Fact]
    [Trait("Req", "PI-17")]
    public async Task PI17_pi_e_recorded_profession_contradicting_the_role_at_the_time_is_refused()
    {
        var sc = await SeedAsync();
        var folder = Clone(await ExportOkAsync(sc.Tenant));
        Set(folder, VersionFile, Is("id", sc.PreAVersion1), "recordedProfession", "dietitian"); // 看護師の版を管理栄養士に
        await AssertRefusedAsync(sc, folder, "records.preinterview_profession_mismatch");
    }

    [Theory]
    [Trait("Req", "PI-17")]
    [InlineData("unknown")]
    [InlineData("other-encounter")]
    [InlineData("version-2")]
    public async Task PI17_pi_f_transition_source_not_the_first_version_of_a_preinterview_of_the_same_encounter_is_refused(string kind)
    {
        var sc = await SeedAsync();
        var folder = Clone(await ExportOkAsync(sc.Tenant));
        var source = kind switch
        {
            "unknown" => Guid.NewGuid().ToString(),
            "other-encounter" => sc.PreBVersion1, // 受付B の予診の版1
            _ => sc.PreAVersion2,                 // 同じ予診の版2
        };
        Set(folder, StatusChangeFile, r => (string?)r["encounterId"] == sc.EncounterA && (string?)r["cause"] == "preinterview_recorded", "sourceId", source);
        await AssertRefusedAsync(sc, folder, "records.status_source_mismatch");
    }

    [Fact]
    [Trait("Req", "PI-17")]
    public async Task PI17_pi_g_transition_changed_by_another_staff_than_the_first_version_author_is_refused()
    {
        var sc = await SeedAsync();
        var folder = Clone(await ExportOkAsync(sc.Tenant));
        // 医師は予診を記録できるので、受付の取り込みの職員の確かめは通る。Records が版1の書き手と違うことで拒む
        Set(folder, StatusChangeFile, r => (string?)r["encounterId"] == sc.EncounterA && (string?)r["cause"] == "preinterview_recorded", "changedBy", sc.PhysicianStaff.ToString());
        await AssertRefusedAsync(sc, folder, "records.status_changed_by_mismatch");
    }

    [Fact]
    [Trait("Req", "PI-17")]
    public async Task PI17_a_live_preinterview_on_a_cancelled_encounter_is_refused()
    {
        // 予診が残る受付は取り消せない（6.7）。取消の行を除いた書き出しは、元の DB では起きない形なので拒む
        var sc = await SeedAsync();
        var folder = Clone(await ExportOkAsync(sc.Tenant));
        Rewrite(folder, VoidingFile, rows => [.. rows.Where(r => (string?)r["preinterviewId"] != sc.PreC)]);
        await AssertRefusedAsync(sc, folder, "records.preinterview_on_cancelled_encounter");
    }

    [Fact]
    [Trait("Req", "PI-17")]
    public async Task PI17_voiding_by_another_staff_than_the_author_is_refused()
    {
        var sc = await SeedAsync();
        var folder = Clone(await ExportOkAsync(sc.Tenant));
        Set(folder, VoidingFile, Is("preinterviewId", sc.PreC), "voidedBy", sc.PhysicianStaff.ToString());
        await AssertRefusedAsync(sc, folder, "records.preinterview_voided_by_not_author");
    }

    [Fact]
    [Trait("Req", "PI-17")]
    public async Task PI17_a_measurement_value_with_more_places_than_the_item_or_not_a_decimal_string_is_refused()
    {
        // 値は小数点以下2桁の文字列だけを受ける。桁0の脈拍に 72.50 を入れると、DB の CHECK（項目の桁で丸めた値と同じ）が拒む
        var sc = await SeedAsync();
        var notDecimal = Clone(await ExportOkAsync(sc.Tenant));
        Set(notDecimal, MeasurementFile, r => (string?)r["value"] == "58.40", "value", "58.4");
        await AssertRefusedAsync(sc, notDecimal, "value.not_decimal");

        var number = Clone(await ExportOkAsync(sc.Tenant));
        Set(number, MeasurementFile, r => (string?)r["value"] == "58.40", "value", JsonValue.Create(58.4m)); // JSON の数（2進の浮動小数に丸めうる）
        await AssertRefusedAsync(sc, number, "value.not_text");

        var tooManyPlaces = Clone(await ExportOkAsync(sc.Tenant));
        Set(tooManyPlaces, MeasurementFile, r => (string?)r["value"] == "80.00", "value", "80.50");
        var target = await NewTargetAsync();
        var (exit, _) = await ImportAsync(target, tooManyPlaces);
        Assert.NotEqual(0, exit);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM records.preinterview WHERE tenant_id = @t", ("t", sc.Tenant.Id)));
    }
}
