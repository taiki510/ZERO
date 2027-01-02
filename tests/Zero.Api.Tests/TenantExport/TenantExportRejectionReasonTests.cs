using System.Globalization;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 細工した書き出しが、狙った確かめで拒まれていること（#274、設計メモ docs/specs/tenant-export.md 3.3節・8節の5）。実装の PR で足した補いの試験。
/// qa の受入試験（<see cref="TenantExportIsolationTests"/>）は「拒まれる」ことだけを見るので、項目名の取り違いなどで別の理由（知らない項目・欠け）で
/// 拒まれても通ってしまう（PR #331 の臨床安全の推奨）。ここでは、拒んだ理由（ファイル・項目・規則）を出力で確かめ、確定者・作成者の確かめと、
/// 記録の受付と患者の組み合わせ・基本情報の版の確かめが、それぞれ効いていることを見る。出力に値が出ないことは受入試験が見る。
/// 架空のデータだけを使う。
/// </summary>
public sealed class TenantExportRejectionReasonTests : TenantExportTestBase
{
    [Theory]
    [Trait("Req", "#274-8.5")]
    [InlineData("a", "reception/encounter.ndjson", "patientId", "reference.missing")]
    [InlineData("b", "patients/patient.ndjson", null, "field.unknown")]
    [InlineData("c", "manifest.json", "tenant", "manifest.tenant_not_single")]
    [InlineData("d", "patients/demographics_version.ndjson", null, "file.hash_mismatch")]
    [InlineData("e", "manifest.json", "formatVersion", "manifest.unreadable_version")]
    [InlineData("f", "manifest.json", "tenant", "tenant.already_exists")]
    [InlineData("g", "records/clinical_record.ndjson", "patientId", "reference.patient_mismatch")]
    [InlineData("h", "records/record_version.ndjson", "patientDemographicsVersion", "reference.missing")]
    [InlineData("h2", "records/record_version.ndjson", "patientDemographicsVersion", "records.demographics_after_finalized")]
    [InlineData("i", "reception/encounter.ndjson", "attendingPhysician", "role.not_held_at_time")]
    [InlineData("j", "access/staff.ndjson", "roles", "access.no_admin")]
    [InlineData("k", "records/record_version.ndjson", "finalizedBy", "role.not_held_at_time")]
    [InlineData("l", "records/record_version.ndjson", "finalizedBy", "reference.missing")]
    [InlineData("m", "records/record_version.ndjson", "finalizedBy", "reference.missing")]
    [InlineData("n", "records/record_draft.ndjson", "author", "role.not_held_at_time")]
    [InlineData("o", "access/staff_role_change.ndjson", "rolesAfter", "access.role_history_inconsistent")]
    [InlineData("p", "reception/encounter.ndjson", "attendingPhysician", "role.not_held_at_time")]
    [InlineData("q", "records/record_draft.ndjson", "author", "role.not_held_at_time")]
    [InlineData("r", "records/clinical_record.ndjson", "author", "role.not_held_at_time")]
    public async Task Import_RejectsEachTamperForTheIntendedRule(string tamper, string path, string? field, string rule)
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);
        var target = await NewTargetAsync();
        var tampered = Clone(folder);
        string StaffWithRoles(params string[] roles) => (string)RowsOf(tampered, "access/staff.ndjson")
            .First(s => s["roles"]!.AsArray().Select(r => (string?)r).Order().SequenceEqual(roles.Order()))["id"]!;

        switch (tamper)
        {
            case "a":
                {
                    var c = await SeedScenarioAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);
                    await ImportOkAsync(target, await ExportOkAsync(c.Tenant));
                    Rewrite(tampered, "reception/encounter.ndjson", rows => { rows[0]["patientId"] = c.PatientIds[0]; return rows; });
                    break;
                }

            case "b":
                Rewrite(tampered, "patients/patient.ndjson", rows => { rows[0]["tenantId"] = Guid.NewGuid().ToString(); return rows; });
                break;
            case "c":
                RewriteManifest(tampered, m => m["tenant"] = new JsonArray(JsonNode.Parse(m["tenant"]!.ToJsonString()), JsonNode.Parse(m["tenant"]!.ToJsonString())));
                break;
            case "d":
                Rewrite(tampered, "patients/demographics_version.ndjson", rows => { rows[0]["address"] = "架空県の別の住所"; return rows; }, fixManifest: false);
                break;
            case "e":
                RewriteManifest(tampered, m => m["formatVersion"] = 99); // 読める版の一覧にない版（#345 で今の版が 2 になったので 2 から変えた）
                break;
            case "f":
                await Zero.Modules.Tenancy.TenancyModule.CreateTenantAsync(target.Database.OwnerConnectionString, Zero.Modules.Tenancy.TenantCode.Parse(a.Tenant.Code), "架空 同じコード", Ct);
                break;
            case "g":
                {
                    var record = RowsOf(tampered, "records/clinical_record.ndjson")[0];
                    var recordId = (string)record["id"]!;
                    var y = RowsOf(tampered, "patients/patient.ndjson").Select(r => (string)r["id"]!).First(id => id != (string)record["patientId"]!);
                    Rewrite(tampered, "records/clinical_record.ndjson", rows => { rows.Single(r => (string)r["id"]! == recordId)["patientId"] = y; return rows; });
                    Rewrite(tampered, "records/record_version.ndjson", rows => { foreach (var r in rows.Where(r => (string)r["recordId"]! == recordId)) r["patientId"] = y; return rows; });
                    Rewrite(tampered, "records/record_draft.ndjson", rows => { foreach (var r in rows.Where(r => (string)r["recordId"]! == recordId)) r["patientId"] = y; return rows; });
                    break;
                }

            case "h":
                {
                    var counts = RowsOf(tampered, "patients/demographics_version.ndjson").GroupBy(r => (string)r["patientId"]!).ToDictionary(g => g.Key, g => g.Count());
                    var victim = (string)RowsOf(tampered, "records/record_version.ndjson").First(v => counts[(string)v["patientId"]!] < counts.Values.Max())["id"]!;
                    Rewrite(tampered, "records/record_version.ndjson", rows => { rows.Single(r => (string)r["id"]! == victim)["patientDemographicsVersion"] = counts.Values.Max(); return rows; });
                    break;
                }

            case "h2":
                {
                    // 同じ患者の版だが、確定より後に記録された版を指す（確定した時点の版でない。臨床安全の推奨）。確定の日時を、その版の記録の直前にずらす。
                    var version = RowsOf(tampered, "records/record_version.ndjson").First();
                    var patient = (string)version["patientId"]!;
                    var pointed = (long)version["patientDemographicsVersion"]!;
                    var recordedAt = (string)RowsOf(tampered, "patients/demographics_version.ndjson")
                        .Single(d => (string)d["patientId"]! == patient && (long)d["version"]! == pointed)["recordedAt"]!;
                    var earlier = DateTime.ParseExact(recordedAt, "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal).AddTicks(-10);
                    Rewrite(tampered, "records/record_version.ndjson", rows =>
                    {
                        rows[0]["finalizedAt"] = earlier.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);
                        return rows;
                    });
                    break;
                }

            case "i":
                {
                    var clerk = StaffWithRoles("clerk");
                    Rewrite(tampered, "reception/encounter.ndjson", rows => { rows[0]["attendingPhysician"] = clerk; return rows; });
                    break;
                }

            case "j":
                Rewrite(tampered, "access/staff.ndjson", rows =>
                {
                    foreach (var r in rows) r["roles"] = new JsonArray([.. r["roles"]!.AsArray().Where(x => (string?)x != "admin").Select(x => (JsonNode?)JsonValue.Create((string?)x))]);
                    return rows;
                });
                break;
            case "k":
            case "n":
                {
                    var clerk = StaffWithRoles("clerk");
                    if (tamper == "k")
                        Rewrite(tampered, "records/record_version.ndjson", rows => { rows[0]["finalizedBy"] = clerk; return rows; });
                    else
                        Rewrite(tampered, "records/record_draft.ndjson", rows => { rows.First(r => r["finalizedVersionId"] is null)["author"] = clerk; return rows; });
                    break;
                }

            case "l":
                Rewrite(tampered, "records/record_version.ndjson", rows => { rows[0]["finalizedBy"] = "d0000000-0000-4000-8000-0000000000f1"; return rows; });
                break;
            case "m":
                {
                    var c = await SeedScenarioAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);
                    await ImportOkAsync(target, await ExportOkAsync(c.Tenant));
                    Rewrite(tampered, "records/record_version.ndjson", rows => { rows[0]["finalizedBy"] = c.AdminStaff1.StaffId.ToString(); return rows; });
                    break;
                }

            case "o":
                // 職種の変更の履歴が、いまの職種とつながらない（看護を足した変更の「後」から看護を消す）。時点の職種を履歴から決められなくなる
                Rewrite(tampered, "access/staff_role_change.ndjson", rows => { rows[0]["rolesAfter"] = new JsonArray("clerk"); return rows; });
                break;
            case "p":
                {
                    // 時点の職種：医師に、確定より後の日時の「看護から医師へ」の変更を作る（それより前は医師でなかったことにする）。
                    // いまの職種（医師）で確かめると通ってしまう。時点の職種で確かめていれば、最初に確かめる受付の担当医で拒む
                    var version = RowsOf(tampered, "records/record_version.ndjson")[0];
                    var physician = (string)version["finalizedBy"]!;
                    var admin = (string)RowsOf(tampered, "access/staff.ndjson").First(s => s["roles"]!.AsArray().Any(r => (string?)r == "admin"))["userId"]!;
                    var later = DateTime.ParseExact((string)version["finalizedAt"]!, "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal).AddMinutes(11); // 時計のずれの幅（10分。#1634）より後
                    Rewrite(tampered, "access/staff_role_change.ndjson", rows =>
                    {
                        rows.Add(new JsonObject
                        {
                            ["id"] = 900000, ["staffId"] = physician, ["changedBy"] = admin,
                            ["changedAt"] = later.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture),
                            ["rolesBefore"] = new JsonArray("nurse"), ["rolesAfter"] = new JsonArray("physician"), ["reason"] = "試験の細工",
                            ["changeRequestId"] = null, ["approvedBy"] = null, ["approvalKind"] = "before_approval",
                        });
                        return rows;
                    });
                    AddRolesRevision(tampered, physician, 1);
                    break;
                }

            case "q":
            case "r":
                {
                    // 時点の職種（記録の作成者・下書きの作成者。臨床安全の必須1）：下書きだけの記録（診察中の受付）を書いた医師に、
                    // 職種の履歴「医師→看護→医師」を作る。どちらも履歴がいまの職種（医師）とつながるので、履歴の食い違いでは拒まれない。
                    // 受付の遷移（診察の開始）の時点では医師なので受付の確かめは通り、Records が渡す日時で確かめたときだけ拒まれる。
                    //   q：幅を見込むと、記録の作成の後・下書きの最後の保存の前に看護になり、保存の後に医師に戻る → 下書きの author（lastDraftedAt）で拒む
                    //   r：幅を見込むと、記録の作成の直前に看護になり、作成の後・保存の前に医師に戻る → 記録の author（createdAt）で拒む
                    // #422 で場面に、作っただけで保存していない下書き（書き直し）と訂正の下書きが加わったので、保存した版1の下書き（r4）を名指しで選ぶ
                    var rewrites = RowsOf(tampered, "records/clinical_record.ndjson").Where(r => r["rewriteOfRecordId"] is not null).Select(r => (string)r["id"]!).ToHashSet();
                    var draft = RowsOf(tampered, "records/record_draft.ndjson")
                        .First(r => r["finalizedVersionId"] is null && (int)r["versionNumber"]! == 1 && !rewrites.Contains((string)r["recordId"]!));
                    var record = RowsOf(tampered, "records/clinical_record.ndjson").Single(r => (string)r["id"]! == (string)draft["recordId"]!);
                    var physician = (string)draft["author"]!;
                    Assert.Equal(physician, (string)record["author"]!);
                    var admin = (string)RowsOf(tampered, "access/staff.ndjson").First(s => s["roles"]!.AsArray().Any(r => (string?)r == "admin"))["userId"]!;
                    var createdAt = ParseTimestamp((string)record["createdAt"]!);
                    var draftedAt = ParseTimestamp((string)draft["lastDraftedAt"]!);
                    Assert.True(createdAt.AddTicks(20) < draftedAt, "記録の作成と下書きの保存の間に、職種を変える隙間がない");
                    var middle = createdAt.AddTicks((draftedAt - createdAt).Ticks / 2 / 10 * 10);
                    // 時計のずれの幅（前後10分。#1634、tenant-import-retry.md 7.2節）の分だけ、看護になるのを早く、医師に戻るのを遅くする。ただ間を広げると、
                    // 手前の確かめ（診察の開始、もう一方の作成者）で先に拒まれるので、境目をちょうど10分ずらす。
                    var width = TimeSpan.FromMinutes(10);
                    var (toNurse, toPhysician) = tamper == "q"
                        ? (createdAt.AddTicks(10) - width, draftedAt.AddTicks(10) + width)
                        : (createdAt.AddTicks(-10) - width, middle + width);
                    Rewrite(tampered, "access/staff_role_change.ndjson", rows =>
                    {
                        rows.Add(new JsonObject
                        {
                            ["id"] = 900000, ["staffId"] = physician, ["changedBy"] = admin, ["changedAt"] = FormatTimestamp(toNurse),
                            ["rolesBefore"] = new JsonArray("physician"), ["rolesAfter"] = new JsonArray("nurse"), ["reason"] = "試験の細工",
                            ["changeRequestId"] = null, ["approvedBy"] = null, ["approvalKind"] = "before_approval",
                        });
                        rows.Add(new JsonObject
                        {
                            ["id"] = 900001, ["staffId"] = physician, ["changedBy"] = admin, ["changedAt"] = FormatTimestamp(toPhysician),
                            ["rolesBefore"] = new JsonArray("nurse"), ["rolesAfter"] = new JsonArray("physician"), ["reason"] = "試験の細工",
                            ["changeRequestId"] = null, ["approvedBy"] = null, ["approvalKind"] = "before_approval",
                        });
                        return rows;
                    });
                    AddRolesRevision(tampered, physician, 2);
                    break;
                }

            default:
                throw new InvalidOperationException(tamper);
        }

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.NotEqual(0, exit);
        Assert.Contains($"規則 {rule} ", output, StringComparison.Ordinal);
        Assert.Contains(path, output, StringComparison.Ordinal);
        if (field is not null) Assert.Contains($"項目 {field} ", output, StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM patients.patient WHERE tenant_id = @t", ("t", a.Tenant.Id)));
    }

    private static DateTime ParseTimestamp(string value) =>
        DateTime.ParseExact(value, "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);

    private static string FormatTimestamp(DateTime value) => value.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);

    [Fact]
    [Trait("Req", "#274-6.2")]
    public async Task Import_AdvancesTheRoleChangeNumbersSoTheTargetCanChangeRolesAfterTheImport()
    {
        // 職種の変更の履歴の番号は書き出したまま入れる。取り込み先で次に職種を変えても番号がぶつからない（運用者の手順が番号を先に進める）
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var (target, _) = await RoundTripAsync(s.Tenant);
        var (admin1, _) = await ReissueAndLoginAsync(target, s.Tenant, s.AdminStaff1.User.UserId, s.AdminStaff1.User.DisplayName);

        await PutRolesAsync(admin1, s.Setup.ClerkStaffId, "取り込みの後の変更（試験）", Authorization.Role.Clerk, Authorization.Role.Nurse);

        Assert.Equal(3, await CountAsync(target.Database, "SELECT count(*) FROM access.staff_role_change WHERE tenant_id = @t", ("t", s.Tenant.Id)));
    }

    /// <summary>足した履歴の行の数だけ、職員の職種の版番号を進める（合わないと、時点の職種より前に、版番号の規則で拒まれる。#84）。</summary>
    private static void AddRolesRevision(string folder, string staffId, int added) => Rewrite(folder, "access/staff.ndjson", rows =>
    {
        var row = rows.Single(r => (string?)r["id"] == staffId);
        row["rolesRevision"] = (int)row["rolesRevision"]! + added;
        return rows;
    });
}
