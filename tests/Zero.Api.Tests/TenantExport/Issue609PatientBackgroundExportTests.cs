using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 患者の背景（アレルギー・既往歴・他院の処方薬）の書き出しと取り込みの受入試験（#609、リスクA）。docs/specs/tenant-export.md 30.8 の PB-1〜PB-4・PB-6〜PB-10。
/// 細工した書き出しを拒む試験（PB-5）は <see cref="Issue609PatientBackgroundTamperTests"/>。
/// </summary>
[Trait("Issue", "609")]
public sealed class Issue609PatientBackgroundExportTests : Issue609PatientBackgroundExportTestBase
{
    private static readonly string[] Common =
        ["id", "patientId", "entryId", "section", "version", "changeKind", "status", "prevVersion", "prevStatus", "retractionReason", "recordedAt", "recordedBy"];

    /// <summary>30.3 の項目の名前（tenant_id を除く表の全部の列）。</summary>
    private static readonly Dictionary<string, string[]> Fields = new()
    {
        [EntryFile] = ["id", "patientId", "section", "requestId", "createdAt", "createdBy"],
        [AllergyFile] = [.. Common, "cause", "causeCodeSystem", "causeCode", "symptom"],
        [HistoryFile] = [.. Common, "conditionName", "period", "note", "codeSystem", "code", "source"],
        [OutsideFile] = [.. Common, "drugName", "dosage", "prescriberKind", "prescriberName", "codeSystem", "code", "source", "endedPeriod"],
        [LedgerFile] =
        [
            "id", "patientId", "section", "stateVersion", "eventKind", "entryId", "prevStateVersion", "prevEventKind", "activeEntriesBefore", "activeEntriesAfter",
            "source", "recordedAt", "recordedBy",
        ],
    };

    private const string NotInExport = "patients.background_not_in_export";

    private static void AssertSameRows(SortedDictionary<string, List<string>> expected, SortedDictionary<string, List<string>> actual, string because = "") =>
        AssertSnapshotsEqual(expected, actual, because);

    // ======================= PB-1 =======================

    /// <summary>場面に、符号の全部の値が1回以上出ている（出ていない値は往復で確かめたことにならない）。</summary>
    private async Task AssertEveryKindIsSeededAsync(Guid tenant)
    {
        async Task Has(string column, string table, params string[] values) =>
            Assert.Equal(values.Order(StringComparer.Ordinal), (await TextsAsync(Root.Database, $"SELECT DISTINCT {column} FROM patients.{table} WHERE tenant_id = @t AND {column} IS NOT NULL", ("t", tenant)))
                .Order(StringComparer.Ordinal));

        string[] everySource = ["self_report", "family_report", "medication_notebook", "referral_letter", "online_eligibility", "other"];
        await Has("section", "background_entry", Sections);
        await Has("change_kind", "allergy_entry_version", "created", "corrected", "retracted");
        await Has("status", "allergy_entry_version", "active", "retracted");
        await Has("change_kind", "medical_history_entry_version", "created", "corrected", "reconfirmed", "retracted");
        await Has("change_kind", "outside_medication_entry_version", "created", "corrected", "reconfirmed", "discontinued", "retracted");
        await Has("change_kind || ':' || coalesce(prev_status, 'none')", "outside_medication_entry_version",
            "created:none", "corrected:active", "corrected:discontinued", "reconfirmed:active", "discontinued:active", "retracted:active", "retracted:discontinued");
        await Has("status", "outside_medication_entry_version", "active", "discontinued", "retracted");
        await Has("prescriber_kind", "outside_medication_entry_version", "institution", "otc_supplement");
        await Has("event_kind", "background_section_event", "entry_created", "entry_retracted", "entry_discontinued", "discontinued_entry_retracted", "none_confirmed", "none_reconfirmed");
        await Has("source", "background_section_event", everySource);
        Assert.Equal(everySource.Order(StringComparer.Ordinal), (await TextsAsync(Root.Database, """
            SELECT source FROM patients.medical_history_entry_version WHERE tenant_id = @t UNION SELECT source FROM patients.outside_medication_entry_version WHERE tenant_id = @t
            """, ("t", tenant))).Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Req", "PB-1")]
    [Trait("Hazard", "HZ-404")]
    public async Task PB1_All_columns_of_the_five_tables_survive_the_round_trip_and_the_second_export_is_byte_identical()
    {
        var s = await SeedAsync();
        await AssertEveryKindIsSeededAsync(s.C.Tenant.Id);
        var before = await BackgroundRowsAsync(Root.Database, s.C.Tenant.Id);

        var folder = await ExportWithBackgroundAsync(s.C.Tenant);
        var manifest = ManifestOf(folder);
        Assert.True((int)manifest["formatVersion"]! > PreviousFormatVersion, "形の版が上がっていない");
        Assert.Equal(["auth_history", "settings"], manifest["scope"]!["excluded"]!.AsArray().Select(e => (string)e!["area"]!).Order(StringComparer.Ordinal));
        foreach (var file in Files)
        {
            var rows = RowsOf(folder, file);
            Assert.Equal(before[TableOf(file)].Count, rows.Count);
            var item = manifest["files"]!.AsArray().Single(f => (string?)f!["path"] == file)!;
            Assert.Equal(file[..^".ndjson".Length].Replace('/', '.'), (string?)item["itemType"]);
            Assert.Equal(rows.Count, (int)item["count"]!);
            foreach (var row in rows) Assert.Equal(Fields[file].Order(StringComparer.Ordinal), row.Select(p => p.Key).Order(StringComparer.Ordinal));
            Assert.Equal(Sort(file, rows).Select(r => (string)r["id"]!), rows.Select(r => (string)r["id"]!)); // 並べ方（30.3）
        }

        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit == 0, output);
        Assert.DoesNotContain(NotInExport, output, StringComparison.Ordinal); // 今の版では、欠けた知らせを出さない（PB-7）
        AssertSameRows(before, await BackgroundRowsAsync(target.Database, s.C.Tenant.Id), "取り込み先の");

        var again = await ExportWithBackgroundAsync(s.C.Tenant, target.Database);
        foreach (var file in Files)
            Assert.True(File.ReadAllBytes(Path.Combine(folder, file)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(again, file))), $"{file} の書き出し直しがバイト単位で一致しない");
    }

    [Fact]
    [Trait("Req", "PB-1")]
    public async Task PB1_Importing_the_same_export_twice_is_refused_and_adds_no_rows()
    {
        var s = await SeedAsync();
        var folder = await ExportWithBackgroundAsync(s.C.Tenant);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);
        var once = await BackgroundRowsAsync(target.Database, s.C.Tenant.Id);

        var (exit, _) = await ImportAsync(target, folder);

        Assert.NotEqual(0, exit);
        AssertSameRows(once, await BackgroundRowsAsync(target.Database, s.C.Tenant.Id), "2回目の取り込みの後の");
    }

    [Fact]
    [Trait("Req", "PB-5")]
    public async Task PB5_A_failure_in_a_later_part_leaves_no_background_rows()
    {
        var s = await SeedAsync();
        var folder = Clone(await ExportWithBackgroundAsync(s.C.Tenant));
        // 患者の部分は正しく、後に取り込む受付の部分で失敗する（途中で止まる）
        Edit(folder, "reception/encounter.ndjson", r => (string?)r["id"] == s.Encounter, r => r["patientId"] = Guid.NewGuid().ToString());
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, folder);

        Assert.NotEqual(0, exit);
        Assert.Contains("reception/encounter.ndjson", output, StringComparison.Ordinal);
        Assert.Null(await FindRowLeftAsync(target.Database, s.C.Tenant.Id));
    }

    // ======================= PB-2・PB-3 =======================

    [Fact]
    [Trait("Req", "PB-2")]
    [Trait("Hazard", "HZ-404")]
    public async Task PB2_Physician_dietitian_and_clerk_read_the_same_background_and_keep_the_same_scope()
    {
        var s = await SeedAsync();
        var readers = new[] { (s.C.Doctor, s.C.DoctorStaff), (s.C.Dietitian, s.C.DietitianStaff), (s.C.Clerk, s.C.ClerkStaff) };
        var before = new List<List<string>>();
        foreach (var (browser, _) in readers) before.Add(await ReadAllAsync(browser, s.Patients, s.Entries));
        // 比べる元が空振りでない：医師は全部を読め、管理栄養士・医事職員の読める範囲は医師と違う
        Assert.All(before[0], b => Assert.Contains(" 200 ", b, StringComparison.Ordinal));
        Assert.Contains("食品丁", string.Concat(before[1]), StringComparison.Ordinal);
        Assert.DoesNotContain("原因甲", string.Concat(before[1]), StringComparison.Ordinal);
        Assert.NotEqual(before[0], before[2]);

        var folder = await ExportWithBackgroundAsync(s.C.Tenant);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);

        // 3人とも読み終えてから書く（先に書くと、後の人の読みが元と変わる）
        var there = new List<Browser>();
        foreach (var (_, staff) in readers) there.Add(await ReturnAsync(target, staff));
        for (var i = 0; i < readers.Length; i++) Assert.Equal(before[i], await ReadAllAsync(there[i], s.Patients, s.Entries));
        for (var i = 0; i < readers.Length; i++)
        {
            var drug = (JsonObject)s.A.Body.DeepClone();
            drug["requestId"] = Guid.NewGuid().ToString();
            using var written = await SendCreateAsync(there[i], s.P3, Drug, drug);
            Assert.Equal(i == 0 ? HttpStatusCode.Created : HttpStatusCode.Forbidden, written.StatusCode); // 薬のアレルギーを書けるのは、3人のうち医師だけ
        }
    }

    private static async Task<SortedDictionary<string, string>> StatesAsync(Browser b, string patient)
    {
        var allergies = await ReadOkAsync(await b.GetAsync($"{Api}/{patient}/allergies"), HttpStatusCode.OK);
        var background = await ReadOkAsync(await b.GetAsync($"{Api}/{patient}/medical-background"), HttpStatusCode.OK);
        var states = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            [History] = (string)background["medicalHistory"]!["status"]!,
            [Outside] = (string)background["outsideMedications"]!["status"]!,
        };
        foreach (var category in allergies["categories"]!.AsArray()) states["allergy_" + (string)category!["category"]!] = (string)category["status"]!;
        return states;
    }

    private static SortedDictionary<string, string> States(string drug, string food, string other, string history, string outside) =>
        new(StringComparer.Ordinal) { [Drug] = drug, [Food] = food, [Other] = other, [History] = history, [Outside] = outside };

    [Fact]
    [Trait("Req", "PB-3")]
    [Trait("Hazard", "HZ-401")]
    public async Task PB3_Present_none_confirmed_and_the_three_ways_of_unconfirmed_stay_as_they_were_with_the_same_dates()
    {
        const string None = "none_confirmed", Unknown = "unconfirmed";
        var s = await SeedAsync();
        var expected = new Dictionary<string, SortedDictionary<string, string>>
        {
            [s.P1] = States("present", "present", "present", "present", "active_present"),
            [s.P2] = States(None, None, None, None, None),
            [s.P3] = States(Unknown, Unknown, Unknown, Unknown, Unknown),            // 記録なし
            [s.P4] = States(Unknown, Unknown, Unknown, Unknown, Unknown),            // 取り消しで件数0
            [s.P5] = States("present", Unknown, Unknown, Unknown, Unknown),          // 食物は「なし」が効力を失い、他院の処方薬は服用終了で件数0
        };
        foreach (var (patient, states) in expected) Assert.Equal(states, await StatesAsync(s.C.Doctor, patient));
        var none = await ReadAllAsync(s.C.Doctor, [s.P2], []); // 「なし」の確認日・最後に確かめた日・出どころ・職員を含む本文
        Assert.Contains("confirmedAt", string.Concat(none), StringComparison.OrdinalIgnoreCase);

        var folder = await ExportWithBackgroundAsync(s.C.Tenant);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);
        var doctor = await ReturnAsync(target, s.C.DoctorStaff);

        foreach (var (patient, states) in expected) Assert.Equal(states, await StatesAsync(doctor, patient));
        Assert.Equal(none, await ReadAllAsync(doctor, [s.P2], []));
    }

    // ======================= PB-4 =======================

    [Fact]
    [Trait("Req", "PB-4")]
    [Trait("Hazard", "HZ-404")]
    public async Task PB4_Recording_continues_at_the_target_and_a_resent_request_does_not_make_a_second_entry()
    {
        var s = await SeedAsync();
        var folder = await ExportWithBackgroundAsync(s.C.Tenant);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);
        var doctor = await ReturnAsync(target, s.C.DoctorStaff);
        var imported = await BackgroundRowsAsync(target.Database, s.C.Tenant.Id);

        // 元で使った requestId の送り直しは、元の件を返すだけで増えない。別の患者での使い回しは断る
        var resent = await ReadOkAsync(await SendCreateAsync(doctor, s.P1, Drug, s.A.Body), HttpStatusCode.OK);
        Assert.Equal(s.A.Id, (string?)resent["entryId"]);
        await AssertProblemAsync(await SendCreateAsync(doctor, s.P2, Drug, s.A.Body), HttpStatusCode.Conflict, "request-id-reused");
        AssertSameRows(imported, await BackgroundRowsAsync(target.Database, s.C.Tenant.Id), "送り直しの後の");

        await CorrectOkAsync(doctor, s.A, Allergy("移した先での訂正", "移した先の症状"));
        await RetractOkAsync(doctor, s.OtherEntry, "移した先での取り消し");
        await ReconfirmOkAsync(doctor, s.H1);
        await CorrectOkAsync(doctor, s.M2, Medication("移した先での薬の訂正", null, null, "other")); // 服用終了の件の訂正
        await DiscontinueOkAsync(doctor, s.M3, "移した先での服用終了");
        await NoneOkAsync(doctor, target.Database, s.P3, Drug, "self_report");
        await NoneOkAsync(doctor, target.Database, s.P2, History, null);
        await NoneOkAsync(doctor, target.Database, s.P4, Food, "family_report");
        await RecordAsync(doctor, s.P2, Drug, Allergy("移した先での新しい記録"));

        Assert.Equal(States("present", "none_confirmed", "none_confirmed", "none_confirmed", "none_confirmed"), await StatesAsync(doctor, s.P2));
        Assert.Equal("none_confirmed", (await StatesAsync(doctor, s.P3))[Drug]);
        // 元の行は1つも変わらず、足した行だけが増える（件1＋版6＋台帳6）
        var after = await BackgroundRowsAsync(target.Database, s.C.Tenant.Id);
        foreach (var (table, rows) in imported) Assert.Empty(rows.Except(after[table]));
        Assert.Equal(imported.Values.Sum(r => r.Count) + 13, after.Values.Sum(r => r.Count));

        // 続きを書いた取り込み先も、もう一度移せる
        var second = await NewTargetAsync();
        await ImportOkAsync(second, await ExportWithBackgroundAsync(s.C.Tenant, target.Database));
        AssertSameRows(after, await BackgroundRowsAsync(second.Database, s.C.Tenant.Id), "2つ目の取り込み先の");
    }

    // ======================= PB-6 =======================

    [Fact]
    [Trait("Req", "PB-6")]
    [Trait("Hazard", "HZ-302")]
    public async Task PB6_The_export_holds_no_background_of_another_clinic_and_an_import_does_not_change_or_show_it()
    {
        var a = await SeedAsync();
        var c = await SeedAsync("kakuu-02", MarkerC, 10);
        var rowsOfC = await BackgroundRowsAsync(Root.Database, c.C.Tenant.Id);

        var folderA = await ExportWithBackgroundAsync(a.C.Tenant);
        var raw = RawOf(folderA);
        Assert.Contains(a.A.Id, raw, StringComparison.Ordinal); // 照らし方が空振りでない
        Assert.DoesNotContain(MarkerC, raw, StringComparison.Ordinal);
        foreach (var id in rowsOfC.Values.SelectMany(r => r).Select(r => JsonNode.Parse(r)!).SelectMany(r => new[] { r["id"], r["patient_id"], r["request_id"] }).OfType<JsonNode>().Select(v => (string)v!).Distinct())
            Assert.DoesNotContain(id, raw, StringComparison.Ordinal);

        var target = await NewTargetAsync();
        await ImportOkAsync(target, await ExportWithBackgroundAsync(c.C.Tenant));
        await ImportOkAsync(target, folderA);
        AssertSameRows(rowsOfC, await BackgroundRowsAsync(target.Database, c.C.Tenant.Id), "先に入れた医療機関の");
        AssertSameRows(await BackgroundRowsAsync(Root.Database, a.C.Tenant.Id), await BackgroundRowsAsync(target.Database, a.C.Tenant.Id), "後から入れた医療機関の");

        var doctorOfA = await ReturnAsync(target, a.C.DoctorStaff);
        foreach (var path in new[]
                 {
                     $"{Api}/{c.P1}/allergies", $"{Api}/{c.P1}/medical-background", EntryPath(c.P1, Drug, c.A.Id), EntryPath(a.P1, Drug, c.A.Id), EntryPath(a.P1, History, c.H1.Id),
                 })
        {
            using var response = await doctorOfA.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "PB-6")]
    [Trait("Hazard", "HZ-302")]
    [Trait("Hazard", "HZ-303")]
    public async Task PB6_Pointing_at_a_patient_an_entry_or_a_staff_of_another_clinic_already_at_the_target_is_refused_as_missing()
    {
        const string Missing = "reference.missing";
        var a = await SeedAsync();
        var c = await SeedAsync("kakuu-02", MarkerC, 10);
        var folder = await ExportWithBackgroundAsync(a.C.Tenant);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, await ExportWithBackgroundAsync(c.C.Tenant));
        var rowsOfC = await BackgroundRowsAsync(target.Database, c.C.Tenant.Id);
        var doctorOfC = c.C.DoctorStaff.StaffId.ToString();

        await AssertEachRefusedAsync(folder, a.C.Tenant.Id,
        [
            new("件・版・台帳をそろえて別の医療機関の患者に", Missing, f => EditWhole(f, a.Lone, (_, r) => r["patientId"] = c.P1)),
            new("「なし」の行を別の医療機関の患者に", Missing, f => Edit(f, LedgerFile, LedgerOf(a.P2, Drug, 1), r => r["patientId"] = c.P3)),
            new("版の件を別の医療機関の件に", Missing, f => Edit(f, AllergyFile, VersionOf(a.A, 2), r => r["entryId"] = c.A.Id)),
            new("台帳の行の件を別の医療機関の件に", Missing, f => Edit(f, LedgerFile, LedgerOf(a.Lone, "entry_created"), r => r["entryId"] = c.A.Id)),
            new("訂正の版の職員を別の医療機関の医師に", Missing, f => Edit(f, AllergyFile, VersionOf(a.A, 2), r => r["recordedBy"] = doctorOfC)),
            new("「なし」の職員を別の医療機関の医師に", Missing, f => Edit(f, LedgerFile, LedgerOf(a.P2, Drug, 1), r => r["recordedBy"] = doctorOfC)),
            new("件・版・台帳の職員をそろえて別の医療機関の医師に", Missing, f => EditWhole(f, a.Lone, (file, r) => r[file == EntryFile ? "createdBy" : "recordedBy"] = doctorOfC)),
        ], target);

        AssertSameRows(rowsOfC, await BackgroundRowsAsync(target.Database, c.C.Tenant.Id), "先に入れた医療機関の");
    }

    // ======================= PB-7 =======================

    [Fact]
    [Trait("Req", "PB-7")]
    [Trait("Hazard", "HZ-401")]
    public async Task PB7_An_export_of_the_previous_format_is_imported_without_background_with_a_notice_and_reads_as_unconfirmed()
    {
        var s = await SeedAsync();
        var old = Clone(await ExportWithBackgroundAsync(s.C.Tenant));
        Issue345FormatVersionTests.MakeVersion31(old); // 後の版で足した台帳の列とファイル（#557、版32）を先に除き、患者の背景の5つのファイルだけの違いにする（#557 の PR で足した）
        foreach (var file in Files) File.Delete(Path.Combine(old, file));
        RewriteManifest(old, m =>
        {
            m["formatVersion"] = PreviousFormatVersion;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => Files.Contains((string?)f!["path"])).ToList()) files.Remove(entry);
        });
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, old);

        Assert.True(exit == 0, output);
        Assert.Contains(NotInExport, output, StringComparison.Ordinal);
        Assert.Contains("patients.background_entry", output, StringComparison.Ordinal);
        Assert.Equal(0, await BackgroundCountAsync(target.Database, s.C.Tenant.Id));
        var doctor = await ReturnAsync(target, s.C.DoctorStaff);
        foreach (var patient in s.Patients) // 元で「なし（確認済み）」だった患者も、「なし」には見えない
        {
            Assert.Equal(States("unconfirmed", "unconfirmed", "unconfirmed", "unconfirmed", "unconfirmed"), await StatesAsync(doctor, patient));
            var allergies = await ReadOkAsync(await doctor.GetAsync($"{Api}/{patient}/allergies"), HttpStatusCode.OK);
            Assert.All(allergies["categories"]!.AsArray(), c => Assert.Null(c!["noneConfirmation"]));
            Assert.All(allergies["categories"]!.AsArray(), c => Assert.Empty(c!["entries"]!.AsArray()));
        }
    }

    [Fact]
    [Trait("Req", "PB-7")]
    [Trait("Hazard", "HZ-401")]
    public async Task PB7_The_format_version_and_the_five_files_must_agree()
    {
        var s = await SeedAsync();
        var folder = await ExportWithBackgroundAsync(s.C.Tenant);
        var target = await NewTargetAsync();
        var lying = Clone(folder);
        Issue345FormatVersionTests.MakeVersion31(lying); // 後の版で足した台帳の列とファイル（#557、版32）を先に除き、患者の背景の5つのファイルだけの違いにする（#557 の PR で足した）
        RewriteManifest(lying, m => m["formatVersion"] = PreviousFormatVersion); // 5つのファイルを持ったまま、1つ前の版を名乗る
        Assert.NotEqual(0, (await ImportAsync(target, lying)).Exit);
        Assert.Null(await FindRowLeftAsync(target.Database, s.C.Tenant.Id));

        foreach (var file in Files) // 今の版を名乗りながら、ファイルを1つ欠く（黙って欠けたまま入らない）
        {
            var lacking = Clone(folder);
            File.Delete(Path.Combine(lacking, file));
            RewriteManifest(lacking, m =>
            {
                var files = m["files"]!.AsArray();
                files.Remove(files.Single(f => (string?)f!["path"] == file));
            });
            Assert.True((await ImportAsync(target, lacking)).Exit != 0, $"{file} を欠く書き出しを受け付けた");
            Assert.Null(await FindRowLeftAsync(target.Database, s.C.Tenant.Id));
        }
    }

    // ======================= PB-8 =======================

    [Fact]
    [Trait("Req", "PB-8")]
    public async Task PB8_Entries_whose_order_and_time_are_reversed_are_not_refused()
    {
        var s = await SeedAsync();
        var first = await RecordAsync(s.C.Doctor, s.P3, Drug, Allergy("先に番号を取った記録"));
        var second = await RecordAsync(s.C.Doctor, s.P3, Drug, Allergy("後に番号を取った記録"));
        // 1つ目のトランザクションが後から始まった並び：1つ目の3行の日時を、2つ目より後にそろえる（番号の順はそのまま）
        foreach (var (table, column, key) in new[] { ("background_entry", "created_at", "id"), ("allergy_entry_version", "recorded_at", "entry_id"), ("background_section_event", "recorded_at", "entry_id") })
            Assert.Equal(1, await ExecAsync(Root.Database, $"UPDATE patients.{table} SET {column} = (SELECT created_at + interval '1 second' FROM patients.background_entry WHERE id = @o) WHERE {key} = @e",
                ("o", Guid.Parse(second.Id)), ("e", Guid.Parse(first.Id))));
        Assert.Equal(1, await CountAsync(Root.Database, """
            SELECT count(*) FROM patients.background_section_event a JOIN patients.background_section_event b USING (tenant_id, patient_id, section)
            WHERE a.entry_id = @e AND b.entry_id = @o AND a.state_version < b.state_version AND a.recorded_at > b.recorded_at
            """, ("e", Guid.Parse(first.Id)), ("o", Guid.Parse(second.Id))));

        await AssertImportedAsWrittenAsync(s);
    }

    [Fact]
    [Trait("Req", "PB-8")]
    public async Task PB8_A_nurse_who_left_the_role_after_recording_and_a_dietitian_who_recorded_a_food_allergy_are_not_refused()
    {
        var s = await SeedAsync();
        Assert.True(await CountAsync(Root.Database, "SELECT count(*) FROM patients.background_entry WHERE section = 'allergy_food' AND created_by = @d", ("d", s.C.DietitianStaff.StaffId)) > 0);
        Assert.True(await CountAsync(Root.Database, "SELECT count(*) FROM patients.background_entry WHERE section <> 'allergy_food' AND created_by = @n", ("n", s.C.NurseStaff.StaffId)) > 0);
        await PutRolesAsync(s.C.Doctor, s.C.NurseStaff.StaffId, "異動（試験の理由）", Role.Clerk);
        // 職種の変更の日時は試験の時計（2026-12-02 固定）で入り、背景の記録は DB の now() で入る。記録の後に外れた並びになるよう、変更の日時を DB の今にそろえる
        Assert.Equal(1, await ExecAsync(Root.Database, """
            UPDATE access.staff_role_change SET changed_at = now() WHERE id = (SELECT max(id) FROM access.staff_role_change WHERE staff_id = @n)
            """, ("n", s.C.NurseStaff.StaffId)));

        await AssertImportedAsWrittenAsync(s);
    }

    private async Task AssertImportedAsWrittenAsync(Scene s)
    {
        var folder = await ExportWithBackgroundAsync(s.C.Tenant);
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit == 0, output);
        AssertSameRows(await BackgroundRowsAsync(Root.Database, s.C.Tenant.Id), await BackgroundRowsAsync(target.Database, s.C.Tenant.Id));
        Assert.Equal(await ReadAllAsync(s.C.Doctor, s.Patients, s.Entries), await ReadAllAsync(await ReturnAsync(target, s.C.DoctorStaff), s.Patients, s.Entries));
    }

    // ======================= PB-9 =======================

    private sealed class Tracked(Entry entry)
    {
        public Entry Entry { get; } = entry;

        public string Status { get; set; } = "active";
    }

    /// <summary>医療機関1つぶんの、いま送れる操作（件の状態は試験の側で数える）。</summary>
    private sealed class Walk(Clinic clinic, string[] patients, string marker)
    {
        private readonly Dictionary<(string Patient, string Section), string?> _last = [];

        public Clinic Clinic { get; } = clinic;

        public string[] Patients { get; } = patients;

        public List<Tracked> Entries { get; } = [];

        public async Task StepAsync(Random random, TestDatabase db, List<string> log)
        {
            var at = random.Next(Patients.Length);
            var (patient, section) = (Patients[at], Sections[random.Next(Sections.Length)]);
            var here = Entries.Where(t => t.Entry.Patient == patient && t.Entry.Section == section).ToList();
            var live = here.Where(t => t.Status != "retracted").ToList();
            var active = here.Where(t => t.Status == "active").ToList();
            var operations = new List<string> { "create" };
            if (live.Count > 0) operations.AddRange(["correct", "retract", "retract"]);
            if (active.Count > 0 && !IsAllergy(section)) operations.Add("reconfirm");
            if (active.Count > 0 && section == Outside) operations.AddRange(["discontinue", "discontinue"]);
            if (active.Count == 0) operations.AddRange(["none", "none"]);
            if (!IsAllergy(section) && _last.GetValueOrDefault((patient, section)) == "none") operations.Add("none_again");
            var operation = operations[random.Next(operations.Count)];
            log.Add($"{Clinic.Tenant.Code}/患者{at + 1}/{section}/{operation}");

            var browser = section == Food && random.Next(2) == 0 ? Clinic.Dietitian : random.Next(2) == 0 ? Clinic.Doctor : Clinic.Nurse;
            var content = ContentOf(section, $"乱数の記録{random.Next(1000)} {marker}");
            var target = operation switch
            {
                "correct" or "retract" => live[random.Next(live.Count)],
                "reconfirm" or "discontinue" => active[random.Next(active.Count)],
                _ => null,
            };
            switch (operation)
            {
                case "create": Entries.Add(new Tracked(await RecordAsync(browser, patient, section, content))); break;
                case "correct": await CorrectOkAsync(browser, target!.Entry, content); break;
                case "reconfirm": await ReconfirmOkAsync(browser, target!.Entry); break;
                case "retract":
                    await RetractOkAsync(browser, target!.Entry, $"乱数の取り消し {marker}");
                    target.Status = "retracted";
                    break;
                case "discontinue":
                    await DiscontinueOkAsync(browser, target!.Entry, random.Next(2) == 0 ? null : $"乱数の時期 {marker}");
                    target.Status = "discontinued";
                    break;
                default: await NoneOkAsync(browser, db, patient, section, operation == "none" ? "self_report" : null); break;
            }

            if (operation is not ("correct" or "reconfirm")) _last[(patient, section)] = operation.StartsWith("none", StringComparison.Ordinal) ? "none" : operation;
        }
    }

    /// <summary>台帳の先頭の件数と、件の最新の版から数えた有効な件の数が違う区分の数。</summary>
    private const string LedgerDisagreements = """
        WITH head AS (SELECT DISTINCT ON (patient_id, section) patient_id, section, active_entries_after FROM patients.background_section_event
                      WHERE tenant_id = @t ORDER BY patient_id, section, state_version DESC),
             v AS (SELECT patient_id, section, entry_id, version, status FROM patients.allergy_entry_version WHERE tenant_id = @t
                   UNION ALL SELECT patient_id, section, entry_id, version, status FROM patients.medical_history_entry_version WHERE tenant_id = @t
                   UNION ALL SELECT patient_id, section, entry_id, version, status FROM patients.outside_medication_entry_version WHERE tenant_id = @t),
             latest AS (SELECT DISTINCT ON (entry_id) patient_id, section, status FROM v ORDER BY entry_id, version DESC),
             counted AS (SELECT patient_id, section, count(*) FILTER (WHERE status = 'active') AS n FROM latest GROUP BY patient_id, section)
        SELECT count(*) FROM head FULL JOIN counted USING (patient_id, section) WHERE coalesce(head.active_entries_after, -1) <> coalesce(counted.n, 0)
        """;

    [Theory]
    [Trait("Req", "PB-9")]
    [Trait("Hazard", "HZ-402")]
    [Trait("Hazard", "HZ-302")]
    [InlineData(60901)]
    [InlineData(60902)]
    [InlineData(60903)]
    public async Task PB9_Any_order_of_operations_in_two_clinics_survives_the_round_trip(int seed)
    {
        const int Steps = 50;
        var random = new Random(seed);
        var log = new List<string>();
        try
        {
            var walks = new List<Walk>();
            for (var i = 0; i < 2; i++)
            {
                var clinic = await SeedClinicAsync($"kakuu-0{i + 1}", i * 10);
                walks.Add(new Walk(clinic, [(await RegisterOkAsync(clinic.Clerk, Person(1))).Id, (await RegisterOkAsync(clinic.Clerk, Person(2))).Id], i == 0 ? MarkerB : MarkerC));
            }

            for (var step = 0; step < Steps; step++) await walks[random.Next(2)].StepAsync(random, Root.Database, log);

            var target = await NewTargetAsync();
            foreach (var walk in walks)
            {
                Assert.Equal(0, await CountAsync(Root.Database, LedgerDisagreements, ("t", walk.Clinic.Tenant.Id))); // 照らし方の確かめ：元は一致している
                var folder = await ExportWithBackgroundAsync(walk.Clinic.Tenant);
                Assert.DoesNotContain(walk == walks[0] ? MarkerC : MarkerB, RawOf(folder), StringComparison.Ordinal);
                await ImportOkAsync(target, folder);
            }

            foreach (var walk in walks)
            {
                var tenant = walk.Clinic.Tenant.Id;
                AssertSameRows(await BackgroundRowsAsync(Root.Database, tenant), await BackgroundRowsAsync(target.Database, tenant), walk.Clinic.Tenant.Code);
                Assert.Equal(0, await CountAsync(target.Database, LedgerDisagreements, ("t", tenant)));
                foreach (var t in walk.Entries) // 件は、記録したときの患者のまま
                    Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM patients.background_entry WHERE id = @e AND patient_id = @p AND tenant_id = @t",
                        ("e", Guid.Parse(t.Entry.Id)), ("p", Guid.Parse(t.Entry.Patient)), ("t", tenant)));
                var entries = walk.Entries.Select(t => t.Entry).ToList();
                Assert.Equal(await ReadAllAsync(walk.Clinic.Doctor, walk.Patients, entries), await ReadAllAsync(await ReturnAsync(target, walk.Clinic.DoctorStaff), walk.Patients, entries));
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new Xunit.Sdk.XunitException($"種 {seed}、操作の列：{string.Join(" → ", log)}\n{e}");
        }
    }

    // ======================= PB-10 =======================

    [Fact]
    [Trait("Req", "PB-10")]
    public async Task PB10_A_clinic_filled_by_the_synthetic_patient_generator_can_be_moved_with_its_allergies()
    {
        var c = await SeedClinicAsync("kakuu-01", 0); // 取り込みは、管理者のいる医療機関だけを受け付ける
        var (exit, output) = await RunAsync(Root.Database, "", "--generate-synthetic-patients", c.Tenant.Code, "60", "7");
        Assert.True(exit is 0 or 2, output); // 2 は、同じ読みの患者などで入れられなかった件があったとき（生成器の決まり）
        var before = await BackgroundRowsAsync(Root.Database, c.Tenant.Id);
        Assert.NotEmpty(before["patients.allergy_entry_version"]);

        var folder = await ExportWithBackgroundAsync(c.Tenant);
        var target = await NewTargetAsync();
        var (importExit, importOutput) = await ImportAsync(target, folder);

        Assert.True(importExit == 0, importOutput);
        AssertSameRows(before, await BackgroundRowsAsync(target.Database, c.Tenant.Id));
    }
}
