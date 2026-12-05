using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Npgsql;
using Xunit.Sdk;
using Zero.Api.Tests.Auth;
using Zero.Kernel.Identifiers;
using Zero.Modules.Tenancy;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 医療機関の分離（設計メモ 8節の 3〜6）と、細工した書き出し・壊れた書き出しの拒否（5.4節・8節の5）、二重の取り込み（13.1節）の受入試験（#274、リスクA）。
/// 実装より先に qa が書いた。実装前なので、すべて Status=Pending を付けている（外すのは実装の PR）。
/// 8節の 1・2（書き出しに他の医療機関が混ざらない・参照が閉じている）は TenantExportRoundTripTests。
/// </summary>
public sealed class TenantExportIsolationTests : TenantExportTestBase
{
    private const string Pending = "Pending";

    // ---- 8.3 取り込み先に他の医療機関が出ない ----

    [Fact]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-8.3")]
    public async Task Import_IntoAnEmptyDatabaseShowsOnlyTheImportedTenantAndNoRowOfAnotherTenant()
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var b = await SeedScenarioAsync("kakuu-02", "架空第二クリニック", MarkerB, 20);
        var expected = await CountsAsync(Root.Database, a.Tenant.Id);

        var (target, _) = await RoundTripAsync(a.Tenant);

        Assert.Equal([a.Tenant.Id.ToString()], await TenantsOfAsync(target.Database)); // 医療機関は A の1つだけ
        Assert.Equal(expected, await CountsAsync(target.Database, a.Tenant.Id));
        foreach (var (table, _, _, _) in InScope)
        {
            Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", b.Tenant.Id)));
        }

        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM patients.demographics_version WHERE address LIKE '%' || @m || '%' OR name LIKE '%' || @m || '%'", ("m", MarkerB)));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM records.record_version WHERE subjective LIKE '%' || @m || '%'", ("m", MarkerB)));
        foreach (var id in await TextsAsync(Root.Database, "SELECT id::text FROM patients.patient WHERE tenant_id = @t", ("t", b.Tenant.Id)))
        {
            Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM patients.patient WHERE id = @i", ("i", Guid.Parse(id))));
        }

        // 実行用の接続（行単位のセキュリティが効く）で、医療機関を B に設定すれば0行、A に設定すれば A の行数
        foreach (var (tenantId, wanted) in new[] { (b.Tenant.Id, 0L), (a.Tenant.Id, expected["patients.patient"]) })
        {
            await using var connection = new NpgsqlConnection(target.Database.ConnectionString);
            await connection.OpenAsync(Ct);
            await using var tx = await TenantIsolation.IsolationDb.BeginForAsync(connection, tenantId.ToString());
            await using var command = new NpgsqlCommand("SELECT count(*) FROM patients.patient", connection, tx);
            Assert.Equal(wanted, (long)(await command.ExecuteScalarAsync(Ct))!);
        }
    }

    // ---- 8.4 既にある医療機関に漏れない・混ざらない ----

    [Fact]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-8.4")]
    public async Task Import_IntoADatabaseWithAnotherTenant_LeavesItsRowsUnchangedAndDoesNotLeakInEitherDirection()
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var c = await SeedScenarioAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, await ExportOkAsync(c.Tenant)); // 取り込み先には、先に医療機関 C がある
        var cBefore = await SnapshotAsync(target.Database, c.Tenant.Id);
        var cAudit = await TextsAsync(target.Database, "SELECT chain_kind || chain_seq || encode(entry_hash,'hex') FROM audit.audit_entry WHERE tenant_id = @t ORDER BY 1", ("t", c.Tenant.Id));

        await ImportOkAsync(target, await ExportOkAsync(a.Tenant));

        AssertSnapshotsEqual(cBefore, await SnapshotAsync(target.Database, c.Tenant.Id), "A の取り込みの後の C");
        Assert.Equal(cAudit, await TextsAsync(target.Database, "SELECT chain_kind || chain_seq || encode(entry_hash,'hex') FROM audit.audit_entry WHERE tenant_id = @t ORDER BY 1", ("t", c.Tenant.Id)));
        AssertSnapshotsEqual(await SnapshotAsync(Root.Database, a.Tenant.Id), await SnapshotAsync(target.Database, a.Tenant.Id), "取り込んだ A");
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM patients.demographics_version WHERE tenant_id = @t AND (name LIKE '%' || @m || '%' OR address LIKE '%' || @m || '%')", ("t", a.Tenant.Id), ("m", MarkerC)));

        // API：C の職員で A の患者IDを開くと、存在しない ID と同じ応答（ADR-0015）。A の職員で C の患者を検索して0件、開くと同じ
        var (cAdmin, _) = await ReissueAndLoginAsync(target, c.Tenant, c.AdminStaff1.User.UserId, c.AdminStaff1.User.DisplayName);
        var (aAdmin, _) = await ReissueAndLoginAsync(target, a.Tenant, a.AdminStaff1.User.UserId, a.AdminStaff1.User.DisplayName);
        var nobody = Guid.NewGuid().ToString();
        foreach (var aPatient in a.PatientIds)
        {
            using var other = await cAdmin.GetAsync($"/api/patients/{aPatient}");
            using var missing = await cAdmin.GetAsync($"/api/patients/{nobody}");
            Assert.Equal(missing.StatusCode, other.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
            Assert.Equal(await JsonTypeAsync(missing), await JsonTypeAsync(other));
        }

        foreach (var cPatient in c.PatientIds)
        {
            using var other = await aAdmin.GetAsync($"/api/patients/{cPatient}");
            Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        }

        var found = await SearchOkAsync(aAdmin, new JsonObject { ["nameKanaPrefix"] = "カクウ" });
        var foundIds = found["results"]!.AsArray().Select(r => (string)r!["patientId"]!).Order().ToArray();
        Assert.Equal(a.PatientIds.Order().ToArray(), foundIds); // A の患者だけ。C の患者は出ない
    }

    private static async Task<string?> JsonTypeAsync(HttpResponseMessage response) => (string?)(await JsonOf(response))?["type"];

    // ---- 8.5 細工した書き出しを拒む ----

    [Theory]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-8.5")]
    [InlineData("a_encounter_patient_of_a_tenant_already_in_the_target")]
    [InlineData("b_row_with_a_tenantId_field")]
    [InlineData("c_manifest_with_a_second_tenant")]
    [InlineData("d_file_hash_mismatch")]
    [InlineData("e_format_version_2")]
    [InlineData("f_tenant_code_already_in_the_target_with_another_id")]
    [InlineData("g_record_patient_differs_from_the_encounter_patient")]
    [InlineData("h_demographics_version_of_another_patient")]
    [InlineData("i_attending_physician_without_the_physician_role_at_that_time")]
    [InlineData("j_no_admin_in_the_export")]
    [InlineData("k_finalizer_without_a_record_writing_role_at_that_time")]
    [InlineData("l_finalizer_not_in_the_export")]
    [InlineData("m_finalizer_is_a_staff_of_a_tenant_already_in_the_target")]
    [InlineData("n_draft_author_without_a_record_writing_role_at_that_time")]
    public async Task Import_RejectsATamperedExportWritesNothingAndLeavesTheTenantInactive(string tamper)
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);
        var target = await NewTargetAsync();
        var tampered = Clone(folder);
        Scenario? c = null;
        SortedDictionary<string, List<string>>? cBefore = null;
        Guid? sameCode = null;
        List<string>? sameCodeBefore = null;

        switch (tamper[0])
        {
            case 'a':
                c = await SeedScenarioAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);
                await ImportOkAsync(target, await ExportOkAsync(c.Tenant));
                cBefore = await SnapshotAsync(target.Database, c.Tenant.Id);
                // 参照の実在は、行単位のセキュリティの内側の公開メソッドで確かめるので、C の患者は「実在しない」と見えなければならない
                Rewrite(tampered, "reception/encounter.ndjson", rows => { rows[0]["patientId"] = c.PatientIds[0]; return rows; });
                break;
            case 'b':
                Rewrite(tampered, "patients/patient.ndjson", rows => { rows[0]["tenantId"] = Guid.NewGuid().ToString(); return rows; });
                break;
            case 'c':
                RewriteManifest(tampered, m =>
                {
                    var first = JsonNode.Parse(m["tenant"]!.ToJsonString())!;
                    m["tenant"] = new JsonArray(first, JsonNode.Parse("""{"id":"d0000000-0000-4000-8000-0000000000d1","code":"kakuu-77","displayName":"架空 他院","createdAt":"2026-01-01T00:00:00.000000Z"}"""));
                });
                break;
            case 'd':
                Rewrite(tampered, "patients/demographics_version.ndjson", rows => { rows[0]["address"] = "架空県の別の住所"; return rows; }, fixManifest: false);
                break;
            case 'e':
                RewriteManifest(tampered, m => m["formatVersion"] = 2);
                break;
            case 'f':
                sameCode = (await TenancyModule.CreateTenantAsync(target.Database.OwnerConnectionString, TenantCode.Parse(a.Tenant.Code), "架空 同じコードの別の医療機関", Ct)).Value;
                Assert.NotEqual(Guid.Empty, sameCode.Value);
                sameCodeBefore = await TextsAsync(target.Database, "SELECT row_to_json(t)::text FROM tenancy.tenant t WHERE id = @t", ("t", sameCode.Value));
                break;
            case 'g':
                {
                    var record = RowsOf(tampered, "records/clinical_record.ndjson")[0];
                    var recordId = (string)record["id"]!;
                    var x = (string)record["patientId"]!;
                    var y = RowsOf(tampered, "patients/patient.ndjson").Select(r => (string)r["id"]!).First(id => id != x);
                    Rewrite(tampered, "records/clinical_record.ndjson", rows => { rows.Single(r => (string)r["id"]! == recordId)["patientId"] = y; return rows; });
                    Rewrite(tampered, "records/record_version.ndjson", rows => { foreach (var r in rows.Where(r => (string)r["recordId"]! == recordId)) r["patientId"] = y; return rows; });
                    Rewrite(tampered, "records/record_draft.ndjson", rows => { foreach (var r in rows.Where(r => (string)r["recordId"]! == recordId)) r["patientId"] = y; return rows; });
                    break;
                }

            case 'h':
                {
                    // 基本情報が1版だけの患者の記録の版に、別の患者にだけある版の番号（その患者の版の数より大きい番号）を入れる
                    var versions = RowsOf(tampered, "patients/demographics_version.ndjson").GroupBy(r => (string)r["patientId"]!).ToDictionary(g => g.Key, g => g.Count());
                    var max = versions.Values.Max();
                    var victim = RowsOf(tampered, "records/record_version.ndjson").First(v => versions[(string)v["patientId"]!] < max);
                    var victimId = (string)victim["id"]!;
                    Rewrite(tampered, "records/record_version.ndjson", rows => { rows.Single(r => (string)r["id"]! == victimId)["patientDemographicsVersion"] = max; return rows; });
                    break;
                }

            case 'i':
                {
                    var staff = RowsOf(tampered, "access/staff.ndjson");
                    var notPhysician = staff.First(s => !s["roles"]!.AsArray().Any(r => (string?)r == "physician"));
                    var id = (string)notPhysician["id"]!;
                    Rewrite(tampered, "reception/encounter.ndjson", rows => { rows[0]["attendingPhysician"] = id; return rows; });
                    break;
                }

            case 'j':
                Rewrite(tampered, "access/staff.ndjson", rows =>
                {
                    foreach (var r in rows) r["roles"] = new JsonArray([.. r["roles"]!.AsArray().Where(x => (string?)x != "admin").Select(x => (JsonNode?)JsonValue.Create((string?)x))]);
                    return rows;
                });
                break;
            case 'k':
                {
                    // 3.3節の (B)：確定した版の確定者を、確定の時点で記録を書ける職種を持たない職員（受付の職種だけの職員）にする。
                    // 場面の受付の職員は、看護の職種を足して外した後に記録が確定されるので、確定の時点の職種は受付だけ
                    var clerkOnly = (string)RowsOf(tampered, "access/staff.ndjson")
                        .Single(s => s["roles"]!.AsArray().Select(r => (string?)r).SequenceEqual(["clerk"]))["id"]!;
                    Rewrite(tampered, "records/record_version.ndjson", rows => { rows[0]["finalizedBy"] = clerkOnly; return rows; });
                    break;
                }

            case 'l':
                // 3.3節の (A)：確定者を、書き出しのどの職員でもない UUID にする
                Rewrite(tampered, "records/record_version.ndjson", rows => { rows[0]["finalizedBy"] = "d0000000-0000-4000-8000-0000000000f1"; return rows; });
                break;
            case 'm':
                {
                    // 3.3節の (A) と医療機関の分離：確定者を、取り込み先に既にある医療機関 C の職員（医師の職種を持つ）にする。
                    // 職員の実在を行単位のセキュリティの内側で確かめないと、C の医師として通ってしまう
                    c = await SeedScenarioAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);
                    await ImportOkAsync(target, await ExportOkAsync(c.Tenant));
                    cBefore = await SnapshotAsync(target.Database, c.Tenant.Id);
                    var cPhysician = c.AdminStaff1.StaffId.ToString();
                    Rewrite(tampered, "records/record_version.ndjson", rows => { rows[0]["finalizedBy"] = cPhysician; return rows; });
                    break;
                }

            case 'n':
                {
                    // 3.3節の (B)：確定前の下書き（確定した版に結び付かないもの）の作成者を、受付の職種だけの職員にする
                    var clerkOnly = (string)RowsOf(tampered, "access/staff.ndjson")
                        .Single(s => s["roles"]!.AsArray().Select(r => (string?)r).SequenceEqual(["clerk"]))["id"]!;
                    Rewrite(tampered, "records/record_draft.ndjson", rows =>
                    {
                        rows.First(r => r["finalizedVersionId"] is null)["author"] = clerkOnly;
                        return rows;
                    });
                    break;
                }

            default:
                throw new InvalidOperationException(tamper);
        }

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.NotEqual(0, exit);
        await AssertNothingImportedAsync(target, a.Tenant, output);
        if (c is not null) AssertSnapshotsEqual(cBefore!, await SnapshotAsync(target.Database, c.Tenant.Id), "拒んだ取り込みの後の C");
        if (sameCode is not null) // (f)：取り込み先に先にあった同じコードの医療機関は、そのまま（有効で、ID・表示名も変わらない）
            Assert.Equal(sameCodeBefore!, await TextsAsync(target.Database, "SELECT row_to_json(t)::text FROM tenancy.tenant t WHERE id = @t", ("t", sameCode.Value)));
    }

    private static async Task AssertNothingImportedAsync(TargetSite target, TestTenant tenant, string output)
    {
        foreach (var (table, _, _, _) in InScope)
            Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", tenant.Id)));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t", ("t", tenant.Id)));
        // 無効のまま（または作られない）。(f) では試験が同じコードの別の医療機関を取り込み先に作るので、コードではなく取り込む医療機関の ID で確かめる
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t AND status = 'active'", ("t", tenant.Id)));
        Assert.NotEqual(tenant.Id, (await TenancyModule.FindActiveTenantAsync(target.Database.OwnerConnectionString, TenantCode.Parse(tenant.Code), Ct))?.Value);
        foreach (var fragment in new[] { "太郎", "太朗", "カクウ", "架空県", "000-0000-", "咳が続く", "夜に悪化" })
            Assert.DoesNotContain(fragment, output, StringComparison.Ordinal); // 失敗の理由に値を出さない（3.1節）
    }

    [Theory]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-5.4")]
    [InlineData("a_file_not_in_the_manifest")]
    [InlineData("b_file_in_the_manifest_but_missing")]
    [InlineData("c_count_differs_from_the_manifest")]
    [InlineData("d_unknown_item_type_file_listed_in_the_manifest")]
    [InlineData("e_item_missing_from_a_row")]
    [InlineData("f_manifest_is_missing")]
    [InlineData("g_audit_archive_chain_is_broken")]
    [InlineData("h_audit_archive_end_differs_from_the_manifest")]
    public async Task Import_RejectsAMalformedExportBeforeWritingAnything(string defect)
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);
        var target = await NewTargetAsync();
        var broken = Clone(folder);

        switch (defect[0])
        {
            case 'a':
                File.WriteAllText(Path.Combine(broken, "patients", "extra.ndjson"), "{}\n");
                break;
            case 'b':
                File.Delete(Path.Combine(broken, "reception", "encounter.ndjson"));
                break;
            case 'c':
                RewriteManifest(broken, m => m["files"]!.AsArray().Single(f => (string?)f!["path"] == "patients/patient.ndjson")!["count"] = 999);
                break;
            case 'd':
                File.WriteAllText(Path.Combine(broken, "patients", "unknown.ndjson"), "{}\n");
                RewriteManifest(broken, m => m["files"]!.AsArray().Add(JsonNode.Parse(
                    $$"""{"path":"patients/unknown.ndjson","itemType":"patients.unknown","count":1,"sha256":"{{Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(broken, "patients", "unknown.ndjson"))))}}"}""")));
                break;
            case 'e':
                Rewrite(broken, "patients/demographics_version.ndjson", rows => { rows[0].Remove("phone"); return rows; });
                break;
            case 'f':
                File.Delete(Path.Combine(broken, "manifest.json"));
                break;
            case 'g':
                Rewrite(broken, "audit/audit_entry.ndjson", rows => { rows[1]["prevHash"] = new string('a', 64); return rows; });
                break;
            case 'h':
                RewriteManifest(broken, m => m["auditArchive"]!["chains"]!.AsArray()[0]!["lastHash"] = new string('b', 64));
                break;
            default:
                throw new InvalidOperationException(defect);
        }

        var (exit, output) = await ImportAsync(target, broken);

        Assert.NotEqual(0, exit);
        await AssertNothingImportedAsync(target, a.Tenant, output);
    }

    // ---- 二重に送った場合（完了の定義のリスクA） ----

    [Fact]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-8.5-f")]
    public async Task Import_RejectsTheSameExportImportedTwice()
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);
        var snapshot = await SnapshotAsync(target.Database, a.Tenant.Id);
        var audit = await CountAsync(target.Database, "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t", ("t", a.Tenant.Id));

        var (exit, output) = await ImportAsync(target, folder);

        Assert.NotEqual(0, exit);
        AssertSnapshotsEqual(snapshot, await SnapshotAsync(target.Database, a.Tenant.Id), "2回目の取り込みの後");
        Assert.Equal(audit, await CountAsync(target.Database, "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t", ("t", a.Tenant.Id)));
        Assert.NotNull(await TenancyModule.FindActiveTenantAsync(target.Database.OwnerConnectionString, TenantCode.Parse(a.Tenant.Code), Ct)); // 1回目の取り込みは有効のまま
        Assert.DoesNotContain("太郎", output, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-8.5-f")]
    public async Task Import_TwoConcurrentImportsOfTheSameExportSucceedAtMostOnceAndLeaveOneCompleteCopy()
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);
        var target = await NewTargetAsync();

        var results = await Task.WhenAll(ImportAsync(target, folder), ImportAsync(target, folder));

        Assert.Equal(1, results.Count(r => r.Exit == 0));
        AssertSnapshotsEqual(await SnapshotAsync(Root.Database, a.Tenant.Id), await SnapshotAsync(target.Database, a.Tenant.Id), "同時の取り込みの後");
        Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'tenant_import'", ("t", a.Tenant.Id)));
    }

    // ---- 8.6 書き出しの口は医療機関を引数に取らない ----

    [Fact]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-8.6")]
    public void TenantPortableSection_ImplementationsNeverTakeATenantIdParameter()
    {
        // 書き出し・取り込みの口は ITenantContext からだけ医療機関を決める（m2-modules.md 4節）。口の型はまだないので、名前で探す
        foreach (var name in new[] { "Zero.Modules.Access", "Zero.Modules.Patients", "Zero.Modules.Reception", "Zero.Modules.Records", "Zero.Modules.Audit", "Zero.Modules.Tenancy" })
            Assembly.Load(name);
        var assemblies = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name?.StartsWith("Zero.", StringComparison.Ordinal) == true).ToList();
        var contract = assemblies.SelectMany(SafeTypes).SingleOrDefault(t => t.IsInterface && t.Name == "ITenantPortableSection");
        Assert.NotNull(contract); // 口の型が Kernel にある
        var implementations = assemblies.SelectMany(SafeTypes).Where(t => t.IsClass && !t.IsAbstract && contract!.IsAssignableFrom(t)).ToList();
        Assert.True(implementations.Count >= 5, $"項目の種類を受け持つ実装が {implementations.Count} 個（access・patients・reception・records・audit の5つが要る）");

        var offenders = new List<string>();
        foreach (var type in implementations.Append(contract!))
        {
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (method.GetParameters().Any(p => p.ParameterType == typeof(TenantId) || p.ParameterType == typeof(TenantId?) || string.Equals(p.Name, "tenantId", StringComparison.OrdinalIgnoreCase)))
                    offenders.Add($"{type.Name}.{method.Name}");
            }
        }

        Assert.Empty(offenders);
    }

    private static IEnumerable<Type> SafeTypes(Assembly assembly)
    {
        try { return assembly.GetTypes(); }
        catch (ReflectionTypeLoadException ex) { return ex.Types.Where(t => t is not null)!; }
    }

    // ---- 3.5 操作の順番を乱数（種を固定）で入れ替えても成り立つこと ----

    [Theory]
    [Trait("Status", Pending)]
    [Trait("Req", "#274-7.3-乱数")]
    [InlineData(20261205)]
    [InlineData(42)]
    [InlineData(7919)]
    public async Task RandomOperationOrder_AcrossTwoTenants_ExportThenImportKeepsRowsBytesAndIsolation(int seed)
    {
        var random = new Random(seed);
        var worlds = new[]
        {
            await NewWorldAsync("kakuu-01", "架空第一クリニック", "", 0),
            await NewWorldAsync("kakuu-02", "架空第二クリニック", MarkerB, 20),
        };
        var log = new List<string>();
        for (var step = 0; step < 36; step++)
        {
            var world = worlds[random.Next(worlds.Length)];
            var name = await world.StepAsync(random);
            log.Add($"{(world.Tenant.Code == "kakuu-01" ? "A" : "B")}:{name}");
        }

        var context = $"（種 {seed}、操作の列 [{string.Join(",", log)}]）";
        try
        {
            var a = worlds[0].Tenant;
            var original = await SnapshotAsync(Root.Database, a.Id);
            var folder = await ExportOkAsync(a);
            Assert.DoesNotContain(MarkerB, RawOf(folder), StringComparison.Ordinal);
            foreach (var id in await TextsAsync(Root.Database, "SELECT id::text FROM patients.patient WHERE tenant_id = @t", ("t", worlds[1].Tenant.Id)))
                Assert.DoesNotContain(id, RawOf(folder), StringComparison.Ordinal);
            TenantExportRoundTripTests.AssertReferencesClosed(folder);

            var target = await NewTargetAsync();
            await ImportOkAsync(target, folder);

            AssertSnapshotsEqual(original, await SnapshotAsync(target.Database, a.Id), "乱数の列の後の往復");
            Assert.Equal([a.Id.ToString()], await TenantsOfAsync(target.Database));
            var again = await ExportOkAsync(a, target.Database);
            foreach (var path in LinesOf(folder, "manifest.json").Length == 0 ? [] : FilesOf(folder).Where(p => p != "manifest.json" && !p.StartsWith("audit/", StringComparison.Ordinal)))
                Assert.True(File.ReadAllBytes(Path.Combine(folder, path)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(again, path))), $"書き出し直しで {path} が変わった");
        }
        catch (XunitException ex)
        {
            throw new XunitException(ex.Message + " " + context, ex);
        }
    }

    private async Task<World> NewWorldAsync(string code, string name, string marker, int slot)
    {
        var tenant = await CreateTenantAsync(code, name);
        var clerkStaff = await CreateStaffAsync(tenant, $"test-user-{slot + 1:D2}", $"架空 事務{marker}", Authorization.Role.Clerk);
        var clerk = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await clerk.LoginAsync(clerkStaff.User, Clock.GetUtcNow())).StatusCode);
        var physicianStaff = await CreateStaffAsync(tenant, $"test-user-{slot + 11:D2}", $"架空 医師{marker}", Authorization.Role.Physician);
        var physician = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await physician.LoginAsync(physicianStaff.User, Clock.GetUtcNow())).StatusCode);
        await CreateStaffAsync(tenant, $"test-admin-{slot + 1:D2}", $"試験 管理者{marker}", Authorization.Role.Admin); // 取り込みに管理者が要る（6.3.3）
        var internalId = await SeedDepartmentAsync(tenant, "01", "内科", 1);
        var diabetesId = await SeedDepartmentAsync(tenant, "03", "糖尿病内科", 2);
        return new World(tenant, marker, new Setup(tenant, clerk, physician, physicianStaff, internalId, diabetesId, clerkStaff.StaffId));
    }

    /// <summary>乱数の列で動かす医療機関 1 つ分。操作の名前だけを返し、氏名などの値は出さない。</summary>
    private sealed class World(TestTenant tenant, string marker, Setup setup)
    {
        private readonly List<string> _patients = [];
        private readonly Dictionary<string, List<(string Id, string Phase, string? RecordId, int Revision)>> _encounters = [];
        private int _next = 1;

        public TestTenant Tenant => tenant;

        public async Task<string> StepAsync(Random random)
        {
            var options = new List<string> { "register" };
            if (_patients.Count > 0) options.AddRange(["correct-contact", "correct-identity", "create-encounter"]);
            var all = _encounters.Values.SelectMany(x => x).ToList();
            if (all.Any(e => e.Phase == "accepted")) options.AddRange(["cancel", "start-and-draft"]);
            if (all.Any(e => e.Phase == "drafted")) options.AddRange(["save-draft", "finalize"]);
            var op = options[random.Next(options.Count)];
            var clerk = setup.Clerk;
            switch (op)
            {
                case "register":
                    {
                        var person = Person(_next++);
                        person["address"] = $"架空県架空市 {marker}";
                        _patients.Add((await RegisterOkAsync(clerk, person)).Id);
                        break;
                    }

                case "correct-contact":
                case "correct-identity":
                    {
                        var id = _patients[random.Next(_patients.Count)];
                        var opened = await OpenAsync(clerk, id);
                        using var response = op == "correct-contact"
                            ? await CorrectAsync(clerk, id, opened, phone: $"000-0000-{random.Next(1000, 9999)}")
                            : await CorrectAsync(clerk, id, opened, name: $"架空　次郎{marker}{random.Next(10)}", reason: "聞き間違い（試験の理由）");
                        Assert.True(response.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"訂正：{(int)response.StatusCode}"); // 同じ値の訂正は 200（変更なし）になりうる
                        break;
                    }

                case "create-encounter":
                    {
                        var candidates = _patients.Where(p => !_encounters.TryGetValue(p, out var list) || list.Count < 2).ToList();
                        if (candidates.Count == 0) return "create-encounter(skipped)";
                        var id = candidates[random.Next(candidates.Count)];
                        var list = _encounters.TryGetValue(id, out var existing) ? existing : _encounters[id] = [];
                        var body = list.Count == 0
                            ? CreateBody(id, setup)
                            : CreateBody(id, setup, department: setup.Diabetes, visitKind: "return", sameDayReason: "別の診療科の受診（試験）");
                        list.Add((await CreateOkAsync(clerk, body), "accepted", null, 0));
                        break;
                    }

                case "cancel":
                    {
                        var (patient, index) = Pick(random, "accepted");
                        var e = _encounters[patient][index];
                        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(clerk, e.Id, patient, "患者の都合（試験）")).StatusCode);
                        _encounters[patient][index] = e with { Phase = "cancelled" };
                        break;
                    }

                case "start-and-draft":
                    {
                        var (patient, index) = Pick(random, "accepted");
                        var e = _encounters[patient][index];
                        Assert.Equal(HttpStatusCode.OK, (await StartAsync(setup.Physician, e.Id, patient)).StatusCode);
                        var (recordId, revision) = await CreateDraftOkAsync(setup.Physician, e.Id, patient);
                        _encounters[patient][index] = e with { Phase = "drafted", RecordId = recordId, Revision = revision };
                        break;
                    }

                case "save-draft":
                    {
                        var (patient, index) = Pick(random, "drafted");
                        var e = _encounters[patient][index];
                        var revision = await SaveOkAsync(setup.Physician, e.RecordId!, patient, e.Id, e.Revision, $"咳\n{marker}", "所見", "評価", "計画");
                        _encounters[patient][index] = e with { Revision = revision };
                        break;
                    }

                case "finalize":
                    {
                        var (patient, index) = Pick(random, "drafted");
                        var e = _encounters[patient][index];
                        var revision = await SaveOkAsync(setup.Physician, e.RecordId!, patient, e.Id, e.Revision, $"咳\n{marker}", "所見", "評価", "計画");
                        using var response = await FinalizeAsync(setup.Physician, e.RecordId!, patient, e.Id, revision);
                        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                        _encounters[patient][index] = e with { Phase = "finalized", Revision = revision };
                        break;
                    }
            }

            return op;
        }

        private (string Patient, int Index) Pick(Random random, string phase)
        {
            var choices = _encounters.SelectMany(kv => kv.Value.Select((e, i) => (Patient: kv.Key, Index: i, e.Phase))).Where(x => x.Phase == phase).ToList();
            var pick = choices[random.Next(choices.Count)];
            return (pick.Patient, pick.Index);
        }
    }
}
